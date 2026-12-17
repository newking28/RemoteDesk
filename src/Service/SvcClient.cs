using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RemoteDesk
{
    public sealed class AgentHostClient : IHostController
    {
        private const int MinConnectMs = 300;
        private const int ReconnectAttemptMs = 3000;
        private const int ReconnectIntervalMs = 1000;
        private const int ReconnectGiveUpMs = 30000;
        private const int PipePollMs = 50;
        private const string ConnectionLostReason = "Mất kết nối với dịch vụ RemoteDesk";

        private sealed class Mirror
        {
            public string Id = "";
            public string Password = "";
            public bool FixedPasswordActive;
            public HostNetState NetState = HostNetState.Starting;
            public string StatusText = "";
            public HostSettings Settings = new HostSettings();
            public IReadOnlyList<HostSessionInfo> Sessions = EmptySessions;

            public Mirror Copy() => (Mirror)MemberwiseClone();
        }

        private static readonly IReadOnlyList<HostSessionInfo> EmptySessions = new List<HostSessionInfo>().AsReadOnly();

        private readonly object _lock = new object();
        private readonly int _sessionId;
        private readonly string _pipeName;
        private readonly bool _verifyOwner;
        private readonly AutoResetEvent _reconnectSignal = new AutoResetEvent(false);
        private readonly ManualResetEvent _disposedEvent = new ManualResetEvent(false);
        private volatile Mirror _mirror = new Mirror { StatusText = "Đang kết nối dịch vụ RemoteDesk..." };
        private volatile Func<IncomingRequest, bool> _confirmHandler;
        private volatile bool _connected;
        private volatile bool _disposed;
        private SvcPipePeer _peer;
        private HostSettings _pendingSettings;
        private ManualResetEvent _firstStateEvent;
        private bool _awaitingFirstState;
        private string _refusedText;
        private byte[] _lastStateBytes;
        private bool _everConnected;
        private int _disconnectedRaised;
        private Thread _monitor;

        private AgentHostClient(int sessionId, string pipeName, bool verifyOwner)
        {
            _sessionId = sessionId;
            _pipeName = pipeName;
            _verifyOwner = verifyOwner;
        }

        public static AgentHostClient TryConnect(int timeoutMs)
        {
            long deadline = Clock.NowMs + Math.Max(0, timeoutMs);
            try
            {
                int session = SvcNative.CurrentSessionId;
                string pipeName = SvcPaths.AgentPipeName(session);
                if (!SvcPipeClient.PipeExists(pipeName) && !WaitForAgentPipe(pipeName, session, deadline)) return null;
                return ConnectToPipe(pipeName, session, (int)Math.Max(MinConnectMs, deadline - Clock.NowMs), true);
            }
            catch (Exception ex)
            {
                Log.Warn("Không kết nối được agent RemoteDesk: " + ex.Message);
                return null;
            }
        }

        internal static AgentHostClient ConnectToPipe(string pipeName, int sessionId, int timeoutMs, bool verifyOwner)
        {
            var client = new AgentHostClient(sessionId, pipeName, verifyOwner);
            if (!client.ConnectOnce(Math.Max(MinConnectMs, timeoutMs), out string error))
            {
                Log.Warn("Không kết nối được agent RemoteDesk qua pipe " + pipeName + ": " + error);
                client.Dispose();
                return null;
            }
            lock (client._lock) client._everConnected = true;
            client._monitor = new Thread(client.MonitorLoop) { IsBackground = true, Name = "AgentHostClient giám sát" };
            client._monitor.Start();
            Log.Info("Đã kết nối agent RemoteDesk qua pipe " + pipeName + " (ID " + client.Id + ")");
            return client;
        }

        private static bool WaitForAgentPipe(string pipeName, int session, long deadline)
        {
            if (!SvcNative.QueryService(ServiceHost.ServiceName, out bool installed, out uint state, out _) || !installed) return false;
            if (state != SvcNative.ServiceStateRunning && state != SvcNative.ServiceStateStartPending) return false;
            if (SvcNative.WTSGetActiveConsoleSessionId() != (uint)session) return false;
            while (true)
            {
                long left = deadline - Clock.NowMs;
                if (left <= 0) return false;
                Thread.Sleep((int)Math.Min(PipePollMs, left));
                if (SvcPipeClient.PipeExists(pipeName)) return true;
            }
        }

        public bool Connected => _connected && !_disposed;

        public event Action Disconnected;

        public string Id => _mirror.Id;

        public string Password => _mirror.Password;

        public bool FixedPasswordActive => _mirror.FixedPasswordActive;

        public bool IsAgent => true;

        public HostNetState NetState => _mirror.NetState;

        public string StatusText => _mirror.StatusText;

        public HostSettings Settings => _mirror.Settings.Clone();

        public IReadOnlyList<HostSessionInfo> Sessions => _mirror.Sessions;

        public Func<IncomingRequest, bool> ConfirmHandler
        {
            get => _confirmHandler;
            set => _confirmHandler = value;
        }

        public event Action StateChanged;
        public event Action<HostSessionInfo> SessionStarted;
        public event Action<HostSessionInfo, string> SessionEnded;
        public event Action<HostSessionInfo, ChatMsg> ChatReceived;

        public void RegeneratePassword()
        {
            SendCommand(SvcMsg.RegeneratePassword, null, "đổi mật khẩu");
        }

        public void ApplySettings(HostSettings settings)
        {
            if (settings == null || _disposed) return;
            var copy = settings.Clone();
            bool sent;
            lock (_lock)
            {
                _pendingSettings = copy;
                sent = TrySendPendingSettingsLocked();
            }
            if (!sent) Log.Warn("Chưa gửi được cấu hình tới dịch vụ RemoteDesk, sẽ gửi khi kết nối lại");
        }

        private bool TrySendPendingSettingsLocked()
        {
            var pending = _pendingSettings;
            if (pending == null) return true;
            var peer = _connected ? _peer : null;
            if (peer == null || !peer.IsOpen || _disposed) return false;
            byte[] frame;
            try
            {
                frame = SvcPipeIO.Frame(SvcMsg.ApplySettings, w => pending.Write(w));
            }
            catch (Exception ex)
            {
                _pendingSettings = null;
                Log.Error("Không tạo được lệnh áp dụng cấu hình gửi tới agent", ex);
                return true;
            }
            if (!peer.Send(frame)) return false;
            _pendingSettings = null;
            return true;
        }

        public void DisconnectSession(int sessionId, string reason)
        {
            SendCommand(SvcMsg.DisconnectSession, w => w.WriteInt(sessionId).WriteString(reason ?? ""), "ngắt phiên");
        }

        public void DisconnectAll(string reason)
        {
            SendCommand(SvcMsg.DisconnectAll, w => w.WriteString(reason ?? ""), "ngắt tất cả phiên");
        }

        public void SetControlAllowed(int sessionId, bool allowed)
        {
            SendCommand(SvcMsg.SetControlAllowed, w => w.WriteInt(sessionId).WriteBool(allowed), "đổi quyền điều khiển");
        }

        public void SendChat(int sessionId, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            SendCommand(SvcMsg.SendChat, w => w.WriteInt(sessionId).WriteString(text), "gửi tin nhắn");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connected = false;
            try { _disposedEvent.Set(); } catch (ObjectDisposedException) { }
            SvcPipePeer peer;
            ManualResetEvent first;
            lock (_lock)
            {
                peer = _peer;
                _peer = null;
                first = _firstStateEvent;
            }
            peer?.Close();
            try { first?.Set(); } catch (ObjectDisposedException) { }
        }

        private bool ConnectOnce(int timeoutMs, out string error)
        {
            long deadline = Clock.NowMs + timeoutMs;
            var pipe = SvcPipeClient.Connect(_pipeName, timeoutMs, _verifyOwner, out error);
            if (pipe == null) return false;
            if (!SvcNative.GetNamedPipeServerSessionId(pipe.SafePipeHandle.DangerousGetHandle(), out uint serverSession) || serverSession != (uint)_sessionId)
            {
                error = "Agent không thuộc phiên " + _sessionId;
                try { pipe.Dispose(); } catch { }
                return false;
            }
            var peer = new SvcPipePeer(pipe, "Kết nối agent");
            var firstState = new ManualResetEvent(false);
            lock (_lock)
            {
                if (_disposed)
                {
                    peer.Close();
                    firstState.Dispose();
                    error = "Đã đóng";
                    return false;
                }
                _peer = peer;
                _firstStateEvent = firstState;
                _awaitingFirstState = true;
                _refusedText = null;
            }
            var reader = new Thread(() => ReadLoop(peer)) { IsBackground = true, Name = "AgentHostClient đọc" };
            reader.Start();
            peer.Send(SvcPipeIO.Frame(SvcMsg.Hello, w => SvcHello.ForCurrentProcess(SvcMsg.RoleGui).Write(w)));
            bool gotState = firstState.WaitOne((int)Math.Max(1, deadline - Clock.NowMs));
            string refused;
            bool awaiting;
            bool connected = false;
            bool pendingSent = true;
            lock (_lock)
            {
                refused = _refusedText;
                awaiting = _awaitingFirstState;
                if (_firstStateEvent == firstState) _firstStateEvent = null;
                if (!gotState || awaiting || refused != null || !peer.IsOpen || _disposed)
                {
                    if (_peer == peer) _peer = null;
                    _awaitingFirstState = false;
                }
                else
                {
                    connected = _peer == peer;
                    if (connected) _connected = true;
                    if (connected && _pendingSettings != null)
                    {
                        pendingSent = TrySendPendingSettingsLocked();
                        if (pendingSent) Log.Info("Đã gửi cấu hình đang chờ tới agent RemoteDesk");
                    }
                }
            }
            firstState.Dispose();
            if (!pendingSent) Log.Warn("Chưa gửi được cấu hình đang chờ tới agent RemoteDesk");
            if (connected) return true;
            error = refused ?? (gotState ? "Kết nối tới agent bị đóng" : "Agent không gửi trạng thái kịp thời");
            peer.Close();
            return false;
        }

        private void ReadLoop(SvcPipePeer peer)
        {
            try
            {
                while (peer.IsOpen)
                {
                    if (!SvcPipeIO.TryRead(peer.Pipe, out byte type, out PacketReader body)) break;
                    HandleMessage(peer, type, body);
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && peer.IsOpen) Log.Warn("Lỗi đọc dữ liệu từ agent: " + ex.Message);
            }
            finally
            {
                peer.Close();
                OnPeerClosed(peer);
            }
        }

        private void HandleMessage(SvcPipePeer peer, byte type, PacketReader body)
        {
            switch (type)
            {
                case SvcMsg.State:
                    HandleState(peer, body);
                    break;
                case SvcMsg.SessionStarted:
                    {
                        var info = HostSessionInfo.Read(body);
                        if (!IsCurrent(peer)) return;
                        UpdateSessions(list =>
                        {
                            list.RemoveAll(s => s.SessionId == info.SessionId);
                            list.Add(info);
                        });
                        Raise(() => SessionStarted?.Invoke(info), "bắt đầu phiên");
                        break;
                    }
                case SvcMsg.SessionEnded:
                    {
                        var info = HostSessionInfo.Read(body);
                        string reason = body.ReadString() ?? "";
                        if (!IsCurrent(peer)) return;
                        UpdateSessions(list => list.RemoveAll(s => s.SessionId == info.SessionId));
                        Raise(() => SessionEnded?.Invoke(info, reason), "kết thúc phiên");
                        break;
                    }
                case SvcMsg.Chat:
                    {
                        var info = HostSessionInfo.Read(body);
                        var message = ChatMsg.Read(body);
                        if (!IsCurrent(peer)) return;
                        Raise(() => ChatReceived?.Invoke(info, message), "tin nhắn chat");
                        break;
                    }
                case SvcMsg.ConfirmRequest:
                    {
                        long token = body.ReadLong();
                        var request = IncomingRequest.Read(body);
                        if (!IsCurrent(peer)) return;
                        AnswerConfirmation(peer, token, request);
                        break;
                    }
                case SvcMsg.Refused:
                    {
                        string text = body.ReadString();
                        Log.Warn("Agent từ chối kết nối: " + text);
                        lock (_lock) _refusedText = string.IsNullOrEmpty(text) ? "Agent từ chối kết nối" : text;
                        peer.Close();
                        break;
                    }
                default:
                    Log.Warn("Nhận thông điệp không xác định 0x" + type.ToString("X2") + " từ agent");
                    break;
            }
        }

        private void HandleState(SvcPipePeer peer, PacketReader body)
        {
            var raw = new byte[body.End - body.Position];
            Buffer.BlockCopy(body.Data, body.Position, raw, 0, raw.Length);
            var next = new Mirror
            {
                Id = body.ReadString() ?? "",
                Password = body.ReadString() ?? "",
                FixedPasswordActive = body.ReadBool(),
                NetState = (HostNetState)body.ReadByte(),
                StatusText = body.ReadString() ?? "",
                Settings = HostSettings.Read(body)
            };
            int count = body.ReadCount(10000);
            var sessions = new List<HostSessionInfo>(count);
            for (int i = 0; i < count; i++) sessions.Add(HostSessionInfo.Read(body));
            next.Sessions = sessions.AsReadOnly();
            bool first;
            bool changed;
            ManualResetEvent firstEvent;
            List<HostSessionInfo> appeared = null;
            lock (_lock)
            {
                if (_peer != peer) return;
                first = _awaitingFirstState;
                firstEvent = _firstStateEvent;
                changed = first || _lastStateBytes == null || !SameBytes(_lastStateBytes, raw);
                _lastStateBytes = raw;
                if (first)
                {
                    _awaitingFirstState = false;
                    if (_everConnected)
                    {
                        var known = new HashSet<int>(_mirror.Sessions.Select(s => s.SessionId));
                        appeared = sessions.Where(s => !known.Contains(s.SessionId)).ToList();
                    }
                }
                _mirror = next;
            }
            if (first)
            {
                try { firstEvent?.Set(); } catch (ObjectDisposedException) { }
            }
            if (appeared != null)
            {
                foreach (var info in appeared) Raise(() => SessionStarted?.Invoke(info), "bắt đầu phiên");
            }
            if (changed) Raise(() => StateChanged?.Invoke(), "đổi trạng thái");
        }

        private void AnswerConfirmation(SvcPipePeer peer, long token, IncomingRequest request)
        {
            var handler = _confirmHandler;
            var worker = new Thread(() =>
            {
                bool handled = false;
                bool allowed = false;
                if (handler != null)
                {
                    try
                    {
                        allowed = handler(request);
                        handled = true;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Lỗi khi hỏi người dùng xác nhận kết nối", ex);
                    }
                }
                try
                {
                    peer.Send(SvcPipeIO.Frame(SvcMsg.ConfirmReply, w => w.WriteLong(token).WriteBool(allowed).WriteBool(handled)));
                }
                catch (Exception ex)
                {
                    Log.Error("Không gửi được câu trả lời xác nhận tới agent", ex);
                }
            })
            { IsBackground = true, Name = "AgentHostClient xác nhận" };
            try { worker.SetApartmentState(ApartmentState.STA); } catch { }
            worker.Start();
        }

        private void OnPeerClosed(SvcPipePeer peer)
        {
            bool wasCurrent;
            bool awaiting;
            ManualResetEvent firstEvent;
            List<HostSessionInfo> ended = null;
            lock (_lock)
            {
                wasCurrent = _peer == peer;
                awaiting = _awaitingFirstState;
                firstEvent = _firstStateEvent;
                if (wasCurrent)
                {
                    _peer = null;
                    if (!awaiting && !_disposed)
                    {
                        ended = _mirror.Sessions.ToList();
                        var next = _mirror.Copy();
                        next.Sessions = EmptySessions;
                        next.NetState = HostNetState.Starting;
                        next.StatusText = "Đang kết nối lại dịch vụ RemoteDesk...";
                        _mirror = next;
                        _lastStateBytes = null;
                    }
                }
            }
            if (!wasCurrent) return;
            if (awaiting)
            {
                try { firstEvent?.Set(); } catch (ObjectDisposedException) { }
                return;
            }
            if (_disposed) return;
            _connected = false;
            Log.Warn("Mất kết nối với agent RemoteDesk, đang thử kết nối lại");
            if (ended != null)
            {
                foreach (var info in ended) Raise(() => SessionEnded?.Invoke(info, ConnectionLostReason), "kết thúc phiên");
            }
            Raise(() => StateChanged?.Invoke(), "đổi trạng thái");
            try { _reconnectSignal.Set(); } catch (ObjectDisposedException) { }
        }

        private void MonitorLoop()
        {
            var handles = new WaitHandle[] { _disposedEvent, _reconnectSignal };
            while (!_disposed && Volatile.Read(ref _disconnectedRaised) == 0)
            {
                int index;
                try { index = WaitHandle.WaitAny(handles); }
                catch (ObjectDisposedException) { return; }
                if (index == 0 || _disposed) return;
                try
                {
                    ReconnectUntilDone();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi kết nối lại agent RemoteDesk", ex);
                    RaiseDisconnected("Không kết nối lại được dịch vụ RemoteDesk");
                }
            }
        }

        private void ReconnectUntilDone()
        {
            long usedMs = 0;
            long lastTick = Clock.NowMs;
            while (!_disposed && !_connected)
            {
                long now = Clock.NowMs;
                if (SvcNative.QueryService(ServiceHost.ServiceName, out bool installed, out uint state, out _) &&
                    (!installed || (state != SvcNative.ServiceStateRunning && state != SvcNative.ServiceStateStartPending)))
                {
                    RaiseDisconnected("Dịch vụ RemoteDesk đã dừng");
                    return;
                }
                bool consoleIsOurs = SvcNative.WTSGetActiveConsoleSessionId() == (uint)_sessionId;
                if (!consoleIsOurs)
                {
                    lastTick = now;
                    SetLocalStatus(HostNetState.Offline, "Dịch vụ RemoteDesk đang phục vụ phiên người dùng khác trên máy này");
                }
                else
                {
                    usedMs += now - lastTick;
                    lastTick = now;
                    if (usedMs > ReconnectGiveUpMs)
                    {
                        RaiseDisconnected("Không kết nối lại được dịch vụ RemoteDesk");
                        return;
                    }
                    SetLocalStatus(HostNetState.Starting, "Đang kết nối lại dịch vụ RemoteDesk...");
                    if (SvcPipeClient.PipeExists(_pipeName))
                    {
                        if (ConnectOnce(ReconnectAttemptMs, out string error))
                        {
                            Log.Info("Đã kết nối lại agent RemoteDesk");
                            return;
                        }
                        Log.Warn("Kết nối lại agent thất bại: " + error);
                    }
                }
                try
                {
                    if (_disposedEvent.WaitOne(ReconnectIntervalMs)) return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private void RaiseDisconnected(string reason)
        {
            if (Interlocked.Exchange(ref _disconnectedRaised, 1) != 0) return;
            _connected = false;
            Log.Warn("Ngừng dùng dịch vụ RemoteDesk: " + reason);
            SetLocalStatus(HostNetState.Offline, reason);
            if (_disposed) return;
            Raise(() => Disconnected?.Invoke(), "mất dịch vụ");
        }

        private void SetLocalStatus(HostNetState state, string text)
        {
            bool changed = false;
            lock (_lock)
            {
                if (_connected) return;
                var current = _mirror;
                if (current.NetState != state || current.StatusText != text)
                {
                    var next = current.Copy();
                    next.NetState = state;
                    next.StatusText = text;
                    _mirror = next;
                    changed = true;
                }
            }
            if (changed && !_disposed) Raise(() => StateChanged?.Invoke(), "đổi trạng thái");
        }

        private void SendCommand(byte type, Action<PacketWriter> writeBody, string description)
        {
            if (_disposed) return;
            SvcPipePeer peer;
            lock (_lock) peer = _connected ? _peer : null;
            if (peer == null || !peer.IsOpen)
            {
                Log.Warn("Chưa kết nối được dịch vụ RemoteDesk, bỏ qua lệnh " + description);
                return;
            }
            byte[] frame;
            try
            {
                frame = SvcPipeIO.Frame(type, writeBody);
            }
            catch (Exception ex)
            {
                Log.Error("Không tạo được lệnh " + description + " gửi tới agent", ex);
                return;
            }
            if (!peer.Send(frame)) Log.Warn("Không gửi được lệnh " + description + " tới agent");
        }

        private bool IsCurrent(SvcPipePeer peer)
        {
            lock (_lock) return _peer == peer && !_disposed;
        }

        private void UpdateSessions(Action<List<HostSessionInfo>> change)
        {
            lock (_lock)
            {
                var list = _mirror.Sessions.ToList();
                change(list);
                var next = _mirror.Copy();
                next.Sessions = list.AsReadOnly();
                _mirror = next;
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static void Raise(Action action, string what)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi trong xử lý sự kiện " + what + " của dịch vụ RemoteDesk", ex);
            }
        }
    }
}
