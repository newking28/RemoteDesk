using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    public sealed class HostEngine : IHostController
    {
        private const int MaxSessions = 5;
        private const int MaxConcurrentHandshakes = 16;
        private const int MaxHandshakesPerAddress = 4;
        private const int IncomingLogBurst = 20;
        private const long IncomingLogWindowMs = 60000;
        private const int HandshakeTimeoutMs = 15000;
        private const int RejectTimeoutMs = 5000;
        private const int IpFailureLimit = 5;
        private const long IpFailureWindowMs = 5L * 60 * 1000;
        private const long IpLockoutMs = 5L * 60 * 1000;
        private const int GlobalFailureLimit = 30;
        private const long GlobalFailureWindowMs = 10L * 60 * 1000;
        private const long GlobalLockoutMs = 2L * 60 * 1000;
        private const int MaxTrackedAddresses = 4096;
        private const int MaxDisplayNameLength = 64;

        private readonly object _lock = new object();
        private readonly object _componentLock = new object();
        private readonly object _stateLock = new object();
        private readonly List<HostSession> _sessions = new List<HostSession>();
        private readonly HashSet<HostSession> _announced = new HashSet<HostSession>();
        private readonly Dictionary<string, FailureRecord> _failures = new Dictionary<string, FailureRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _pendingByAddress = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<long> _globalFailures = new Queue<long>();
        private readonly object _logLock = new object();
        private readonly HostWorker _events;
        private Timer _retryTimer;
        private int _retryAttempts;
        private long _incomingLogWindowMs = long.MinValue / 2;
        private int _incomingLogCount;
        private int _incomingLogSuppressed;
        private long _globalLockedUntilMs;
        private volatile HostSettings _settings;
        private volatile string _password;
        private volatile IReadOnlyList<HostSessionInfo> _snapshot;
        private volatile Func<IncomingRequest, bool> _confirmHandler;
        private volatile RelayHostClient _relay;
        private volatile DirectListener _direct;
        private volatile LanResponder _lan;
        private volatile string _relayError;
        private volatile string _directError;
        private volatile bool _started;
        private volatile bool _disposed;
        private HostNetState _netState = HostNetState.Starting;
        private string _statusText = "Đang khởi động...";
        private int _nextSessionId;
        private int _handshakes;
        private int _stateChangedQueued;
        private int _stateUpdateRequested;
        private int _stateUpdateRunning;

        private sealed class FailureRecord
        {
            public readonly Queue<long> Times = new Queue<long>();
            public long LockedUntilMs;
        }

        public HostEngine(HostSettings settings)
        {
            _settings = Normalize(settings?.Clone() ?? new HostSettings(), null);
            _password = IdGen.NewPassword(_settings.PasswordLength);
            _snapshot = new List<HostSessionInfo>().AsReadOnly();
            _events = new HostWorker("RemoteDesk Host Events", false, ThreadPriority.Normal);
        }

        public string Id => _settings.Id;

        public string Password => _password;

        public bool FixedPasswordActive
        {
            get
            {
                var s = _settings;
                return s.UseFixedPassword && IdGen.NormalizePassword(s.FixedPassword).Length > 0;
            }
        }

        public bool IsAgent => _settings.AgentMode;

        public HostNetState NetState
        {
            get { lock (_stateLock) return _netState; }
        }

        public string StatusText
        {
            get { lock (_stateLock) return _statusText; }
        }

        public HostSettings Settings => _settings.Clone();

        public IReadOnlyList<HostSessionInfo> Sessions => _snapshot;

        public Func<IncomingRequest, bool> ConfirmHandler
        {
            get => _confirmHandler;
            set => _confirmHandler = value;
        }

        internal HostSettings CurrentSettings => _settings;

        public event Action StateChanged;
        public event Action<HostSessionInfo> SessionStarted;
        public event Action<HostSessionInfo, string> SessionEnded;
        public event Action<HostSessionInfo, ChatMsg> ChatReceived;

        public void Start()
        {
            lock (_componentLock)
            {
                if (_disposed)
                {
                    Log.Warn("Máy chủ RemoteDesk đã dừng, không thể khởi động lại");
                    return;
                }
                if (_started) return;
                _started = true;
                var s = _settings;
                Log.Info("Khởi động máy chủ RemoteDesk, ID " + s.Id + (s.AgentMode ? " (chế độ dịch vụ)" : ""));
                ConfigureComponents(null, s);
                ScheduleRetryLocked(true);
            }
            UpdateNetState();
        }

        public void RegeneratePassword()
        {
            if (_disposed) return;
            _password = IdGen.NewPassword(_settings.PasswordLength);
            Log.Info("Đã tạo mật khẩu tạm mới");
            QueueStateChanged();
        }

        public bool SetTemporaryPassword(string password)
        {
            if (_disposed) return false;
            string normalized = IdGen.NormalizePassword(password);
            if (normalized.Length < 4 || normalized.Length > 64) return false;
            foreach (char c in normalized)
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            if (normalized == _password) return true;
            _password = normalized;
            QueueStateChanged();
            return true;
        }

        public void ApplySettings(HostSettings settings)
        {
            if (settings == null || _disposed) return;
            lock (_componentLock)
            {
                if (_disposed) return;
                var previous = _settings;
                var next = Normalize(settings.Clone(), previous);
                next.AgentMode = previous.AgentMode;
                _settings = next;
                if (previous.Id != next.Id) Log.Info("Đã đổi ID máy này từ " + previous.Id + " thành " + next.Id);
                if (previous.PasswordLength != next.PasswordLength) _password = IdGen.NewPassword(next.PasswordLength);
                if (_started)
                {
                    ConfigureComponents(previous, next);
                    ScheduleRetryLocked(true);
                }
            }
            Log.Info("Đã áp dụng cài đặt mới cho máy chủ RemoteDesk");
            foreach (var session in SnapshotSessions())
            {
                try { session.RefreshPermissions(); }
                catch (Exception ex) { Log.Error("Không cập nhật được quyền cho phiên #" + session.Info.SessionId, ex); }
            }
            UpdateNetState();
            QueueStateChanged();
        }

        public void DisconnectSession(int sessionId, string reason)
        {
            var session = Find(sessionId);
            if (session == null) return;
            string text = string.IsNullOrWhiteSpace(reason) ? "Người dùng máy kia đã ngắt kết nối" : reason;
            Log.Info("Ngắt phiên #" + sessionId + ": " + text);
            ThreadPool.QueueUserWorkItem(_ => session.DisconnectSafe(text));
        }

        public void DisconnectAll(string reason)
        {
            string text = string.IsNullOrWhiteSpace(reason) ? "Người dùng máy kia đã ngắt kết nối" : reason;
            var sessions = SnapshotSessions();
            if (sessions.Count > 0) Log.Info("Ngắt tất cả " + sessions.Count + " phiên: " + text);
            foreach (var s in sessions)
            {
                var session = s;
                ThreadPool.QueueUserWorkItem(_ => session.DisconnectSafe(text));
            }
        }

        public void SetControlAllowed(int sessionId, bool allowed)
        {
            HostSession session;
            lock (_lock)
            {
                session = FindLocked(sessionId);
                if (session == null || session.Info.ControlAllowed == allowed) return;
                session.Info.ControlAllowed = allowed;
                RebuildSnapshotLocked();
            }
            Log.Info("Phiên #" + sessionId + (allowed ? ": cho phép điều khiển trở lại" : ": tạm dừng quyền điều khiển"));
            try { session.RefreshPermissions(); }
            catch (Exception ex) { Log.Error("Không cập nhật được quyền điều khiển cho phiên #" + sessionId, ex); }
            QueueStateChanged();
        }

        public void SendChat(int sessionId, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var session = Find(sessionId);
            if (session == null)
            {
                Log.Warn("Không tìm thấy phiên #" + sessionId + " để gửi tin nhắn");
                return;
            }
            session.SendChatFromHost(text);
        }

        public void Dispose()
        {
            lock (_componentLock)
            {
                if (_disposed) return;
                _disposed = true;
                var retry = _retryTimer;
                _retryTimer = null;
                if (retry != null)
                {
                    try { retry.Dispose(); } catch { }
                }
                StopRelay();
                StopLan();
                StopDirect();
            }
            var sessions = SnapshotSessions();
            if (sessions.Count > 0)
            {
                long deadline = Clock.NowMs + 2500;
                var tasks = new List<Task>(sessions.Count);
                foreach (var s in sessions)
                {
                    var session = s;
                    tasks.Add(Task.Run(() => session.DisconnectSafe("Máy kia đã tắt RemoteDesk")));
                }
                try { Task.WaitAll(tasks.ToArray(), 2000); }
                catch (Exception ex) { Log.Warn("Lỗi khi ngắt các phiên lúc tắt: " + ex.Message); }
                while (Clock.NowMs < deadline)
                {
                    lock (_lock)
                    {
                        if (_sessions.Count == 0) break;
                    }
                    Thread.Sleep(20);
                }
            }
            lock (_stateLock)
            {
                _netState = HostNetState.Offline;
                _statusText = "RemoteDesk đã dừng nhận kết nối";
            }
            _events.Stop(false, 1000);
            Log.Info("Đã dừng máy chủ RemoteDesk");
        }

        private static bool IsHexSecret(string text)
        {
            if (text.Length < 16 || text.Length > 64) return false;
            foreach (char c in text)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static HostSettings Normalize(HostSettings s, HostSettings previous)
        {
            s.Id = IdGen.NormalizeId(s.Id) ?? previous?.Id ?? IdGen.MachineId();
            string secret = (s.RelaySecret ?? "").Trim();
            s.RelaySecret = IsHexSecret(secret) ? secret : previous?.RelaySecret ?? IdGen.RandomHex(16);
            string name = (s.DisplayName ?? "").Trim();
            if (name.Length == 0) name = Environment.MachineName;
            if (name.Length > MaxDisplayNameLength) name = HostSession.CutText(name, MaxDisplayNameLength).Trim();
            s.DisplayName = name;
            s.RelayServer = (s.RelayServer ?? "").Trim();
            if (s.DirectPort <= 0 || s.DirectPort > 65535) s.DirectPort = Endpoints.DirectPort;
            if (s.PasswordLength < 4 || s.PasswordLength > 32) s.PasswordLength = 6;
            s.FixedPassword = s.FixedPassword ?? "";
            if (IdGen.NormalizePassword(s.FixedPassword).Length == 0) s.UseFixedPassword = false;
            return s;
        }

        private List<HostSession> SnapshotSessions()
        {
            lock (_lock) return new List<HostSession>(_sessions);
        }

        private HostSession Find(int sessionId)
        {
            lock (_lock) return FindLocked(sessionId);
        }

        private HostSession FindLocked(int sessionId)
        {
            foreach (var s in _sessions)
            {
                if (s.Info.SessionId == sessionId) return s;
            }
            return null;
        }

        private void RebuildSnapshotLocked()
        {
            var list = new List<HostSessionInfo>(_announced.Count);
            foreach (var s in _sessions)
            {
                if (_announced.Contains(s)) list.Add(s.Info.Clone());
            }
            _snapshot = list.AsReadOnly();
        }

        private void PostEvent(Action action)
        {
            _events.Post(action);
        }

        private static void SafeInvoke(Delegate handlers, Action<Delegate> call, string what)
        {
            if (handlers == null) return;
            foreach (var handler in handlers.GetInvocationList())
            {
                try { call(handler); }
                catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện " + what, ex); }
            }
        }

        private void QueueStateChanged()
        {
            if (Interlocked.Exchange(ref _stateChangedQueued, 1) != 0) return;
            bool posted = _events.Post(() =>
            {
                Interlocked.Exchange(ref _stateChangedQueued, 0);
                SafeInvoke(StateChanged, d => ((Action)d)(), "trạng thái máy chủ");
            });
            if (!posted) Interlocked.Exchange(ref _stateChangedQueued, 0);
        }

        internal void OnSessionActivated(HostSession session)
        {
            lock (_lock)
            {
                if (!_sessions.Contains(session) || session.IsEnded) return;
                session.Info.StartedUtc = DateTime.UtcNow;
                _announced.Add(session);
                RebuildSnapshotLocked();
                var info = session.Info.Clone();
                PostEvent(() => SafeInvoke(SessionStarted, d => ((Action<HostSessionInfo>)d)(info), "bắt đầu phiên"));
            }
            QueueStateChanged();
        }

        internal void OnSessionEnded(HostSession session, string reason, bool wasActive)
        {
            lock (_lock)
            {
                if (!_sessions.Remove(session)) return;
                bool announced = _announced.Remove(session);
                RebuildSnapshotLocked();
                if (announced)
                {
                    var info = session.Info.Clone();
                    string text = string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason;
                    PostEvent(() => SafeInvoke(SessionEnded, d => ((Action<HostSessionInfo, string>)d)(info, text), "kết thúc phiên"));
                }
            }
            var settings = _settings;
            if (!_disposed && settings.RegeneratePasswordAfterSession)
            {
                _password = IdGen.NewPassword(settings.PasswordLength);
                Log.Info("Đã đổi mật khẩu tạm sau khi phiên #" + session.Info.SessionId + " kết thúc");
            }
            QueueStateChanged();
        }

        internal void OnChatReceived(HostSession session, ChatMsg message)
        {
            HostSessionInfo info;
            lock (_lock)
            {
                if (!_announced.Contains(session)) return;
                info = session.Info.Clone();
                PostEvent(() => SafeInvoke(ChatReceived, d => ((Action<HostSessionInfo, ChatMsg>)d)(info, message), "tin nhắn chat"));
            }
        }

        private static bool SafeListening(DirectListener listener)
        {
            try { return listener.Listening; }
            catch { return false; }
        }

        private static bool SafeRunning(LanResponder responder)
        {
            try { return responder.Running; }
            catch { return false; }
        }

        private static RelayState SafeRelayState(RelayHostClient relay)
        {
            try { return relay.State; }
            catch { return RelayState.Error; }
        }

        private static string SafeRelayError(RelayHostClient relay)
        {
            try { return relay.LastError; }
            catch (Exception ex) { return ex.Message; }
        }

        private void ConfigureComponents(HostSettings previous, HostSettings next)
        {
            bool directChanged = previous == null || previous.DirectEnabled != next.DirectEnabled || previous.DirectPort != next.DirectPort;
            if (!next.DirectEnabled)
            {
                StopDirect();
                _directError = null;
            }
            else if (directChanged || _direct == null || !SafeListening(_direct))
            {
                StopDirect();
                StartDirect(next.DirectPort, false);
            }
            bool lanWanted = next.DirectEnabled && next.LanDiscoverable;
            if (!lanWanted)
            {
                StopLan();
            }
            else if (_lan == null || !SafeRunning(_lan))
            {
                StopLan();
                StartLan(false);
            }
            bool relayChanged = previous == null || previous.RelayServer != next.RelayServer || previous.Id != next.Id ||
                                previous.RelaySecret != next.RelaySecret || previous.DisplayName != next.DisplayName;
            if (next.RelayServer.Length == 0)
            {
                StopRelay();
                _relayError = null;
            }
            else if (relayChanged || _relay == null)
            {
                StopRelay();
                StartRelay(next);
            }
        }

        private void StartDirect(int port, bool retry)
        {
            DirectListener listener = null;
            string previousError = _directError;
            try
            {
                listener = new DirectListener(port);
                var source = listener;
                listener.IncomingStream += (stream, description) => OnIncomingStream(source, stream, description);
                _direct = listener;
                listener.Start();
                if (SafeListening(listener))
                {
                    _directError = null;
                    Log.Info((retry ? "Đã mở lại được cổng kết nối trực tiếp " : "Đang chờ kết nối trực tiếp trên cổng ") + port);
                }
                else
                {
                    string error;
                    try { error = listener.LastError; }
                    catch (Exception ex) { error = ex.Message; }
                    _directError = string.IsNullOrEmpty(error) ? "cổng đang được dùng hoặc bị chặn" : error;
                    if (!retry || _directError != previousError) Log.Warn("Không mở được cổng kết nối trực tiếp " + port + ": " + _directError + " — sẽ tự thử lại");
                }
            }
            catch (Exception ex)
            {
                _directError = ex.Message;
                _direct = null;
                if (!retry || _directError != previousError) Log.Error("Không khởi động được kết nối trực tiếp trên cổng " + port, ex);
                if (listener != null)
                {
                    try { listener.Dispose(); } catch { }
                }
            }
        }

        private void StopDirect()
        {
            var listener = _direct;
            _direct = null;
            if (listener == null) return;
            try { listener.Dispose(); }
            catch (Exception ex) { Log.Warn("Lỗi khi đóng cổng kết nối trực tiếp: " + ex.Message); }
        }

        private void StartLan(bool retry)
        {
            LanResponder responder = null;
            try
            {
                responder = new LanResponder(DescribeSelf);
                responder.Start();
                _lan = responder;
                if (SafeRunning(responder))
                {
                    Log.Info(retry ? "Đã bật lại được chức năng cho phép tìm thấy máy này trong mạng LAN" : "Đã bật cho phép tìm thấy máy này trong mạng LAN");
                }
                else if (!retry)
                {
                    Log.Warn("Chưa bật được chức năng cho phép tìm thấy máy này trong mạng LAN — sẽ tự thử lại");
                }
            }
            catch (Exception ex)
            {
                if (!retry) Log.Error("Không bật được tìm kiếm trong mạng LAN", ex);
                if (responder != null)
                {
                    try { responder.Dispose(); } catch { }
                }
                _lan = null;
            }
        }

        private bool NeedsRetryLocked()
        {
            if (_disposed || !_started) return false;
            var s = _settings;
            if (!s.DirectEnabled) return false;
            var direct = _direct;
            if (direct == null || !SafeListening(direct)) return true;
            if (!s.LanDiscoverable) return false;
            var lan = _lan;
            return lan == null || !SafeRunning(lan);
        }

        private void ScheduleRetryLocked(bool reset)
        {
            if (reset) _retryAttempts = 0;
            if (!NeedsRetryLocked())
            {
                _retryAttempts = 0;
                _retryTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            int attempt = _retryAttempts;
            int delay = attempt == 0 ? 2000 : attempt == 1 ? 3000 : attempt < 12 ? 5000 : attempt < 50 ? 15000 : 30000;
            if (_retryTimer == null) _retryTimer = new Timer(_ => OnRetryTimer(), null, Timeout.Infinite, Timeout.Infinite);
            _retryTimer.Change(delay, Timeout.Infinite);
        }

        private void OnRetryTimer()
        {
            try
            {
                bool attempted = false;
                lock (_componentLock)
                {
                    if (_disposed || !_started) return;
                    var s = _settings;
                    if (s.DirectEnabled && (_direct == null || !SafeListening(_direct)))
                    {
                        StopDirect();
                        StartDirect(s.DirectPort, true);
                        attempted = true;
                    }
                    if (s.DirectEnabled && s.LanDiscoverable && (_lan == null || !SafeRunning(_lan)))
                    {
                        StopLan();
                        StartLan(true);
                        attempted = true;
                    }
                    if (attempted) _retryAttempts++;
                    ScheduleRetryLocked(false);
                }
                if (attempted) UpdateNetState();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi khi thử mở lại cổng kết nối", ex);
            }
        }

        private void StopLan()
        {
            var responder = _lan;
            _lan = null;
            if (responder == null) return;
            try { responder.Dispose(); }
            catch (Exception ex) { Log.Warn("Lỗi khi tắt tìm kiếm trong mạng LAN: " + ex.Message); }
        }

        private void StartRelay(HostSettings settings)
        {
            RelayHostClient client = null;
            try
            {
                client = new RelayHostClient(settings.RelayServer, settings.Id, settings.RelaySecret, settings.DisplayName);
                var source = client;
                client.IncomingStream += (stream, description) => OnIncomingStream(source, stream, description);
                client.StateChanged += () =>
                {
                    if (ReferenceEquals(source, _relay)) UpdateNetState();
                };
                _relay = client;
                _relayError = null;
                client.Start();
                Log.Info("Đang kết nối máy chủ trung gian " + settings.RelayServer);
            }
            catch (Exception ex)
            {
                _relayError = ex.Message;
                _relay = null;
                Log.Error("Không khởi động được kết nối máy chủ trung gian " + settings.RelayServer, ex);
                if (client != null)
                {
                    try { client.Dispose(); } catch { }
                }
            }
        }

        private void StopRelay()
        {
            var client = _relay;
            _relay = null;
            if (client == null) return;
            try { client.Dispose(); }
            catch (Exception ex) { Log.Warn("Lỗi khi ngắt máy chủ trung gian: " + ex.Message); }
        }

        private LanPeer DescribeSelf()
        {
            var s = _settings;
            var direct = _direct;
            int port = 0;
            if (!_disposed && direct != null && SafeListening(direct))
            {
                try { port = direct.Port; }
                catch { port = 0; }
            }
            return new LanPeer { Id = s.Id, Name = s.DisplayName, Port = port, Version = ProtocolInfo.AppVersion, LastSeenUtc = DateTime.UtcNow };
        }

        private void UpdateNetState()
        {
            Interlocked.Exchange(ref _stateUpdateRequested, 1);
            while (true)
            {
                if (Interlocked.CompareExchange(ref _stateUpdateRunning, 1, 0) != 0) return;
                try
                {
                    while (Interlocked.Exchange(ref _stateUpdateRequested, 0) == 1)
                    {
                        ComputeNetState(out HostNetState state, out string text);
                        bool changed;
                        lock (_stateLock)
                        {
                            changed = state != _netState || text != _statusText;
                            _netState = state;
                            _statusText = text;
                        }
                        if (changed)
                        {
                            Log.Info("Trạng thái máy chủ: " + text);
                            if (!_disposed) QueueStateChanged();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi cập nhật trạng thái máy chủ", ex);
                }
                finally
                {
                    Volatile.Write(ref _stateUpdateRunning, 0);
                }
                if (Volatile.Read(ref _stateUpdateRequested) == 0) return;
            }
        }

        private void ComputeNetState(out HostNetState state, out string text)
        {
            if (_disposed)
            {
                state = HostNetState.Offline;
                text = "RemoteDesk đã dừng nhận kết nối";
                return;
            }
            if (!_started)
            {
                state = HostNetState.Starting;
                text = "Đang khởi động...";
                return;
            }
            var settings = _settings;
            var direct = _direct;
            bool directListening = direct != null && SafeListening(direct);
            string lanSuffix = directListening ? " — vẫn có thể kết nối trong mạng LAN" : "";
            if (settings.RelayServer.Length > 0)
            {
                var relay = _relay;
                if (relay == null)
                {
                    state = directListening ? HostNetState.LanOnly : HostNetState.Offline;
                    text = "Lỗi máy chủ trung gian: " + (string.IsNullOrEmpty(_relayError) ? "không khởi động được" : _relayError) + lanSuffix;
                    return;
                }
                switch (SafeRelayState(relay))
                {
                    case RelayState.Online:
                        state = HostNetState.Online;
                        text = "Sẵn sàng — có thể kết nối qua Internet";
                        return;
                    case RelayState.Error:
                        {
                            string error = SafeRelayError(relay);
                            state = directListening ? HostNetState.LanOnly : HostNetState.Offline;
                            if (error == RelayHostClient.TakenMessage)
                            {
                                text = error + (directListening ? " Vẫn có thể kết nối trong mạng LAN." : "");
                                return;
                            }
                            text = "Lỗi máy chủ trung gian: " + (string.IsNullOrEmpty(error) ? "không kết nối được " + settings.RelayServer : error) + lanSuffix;
                            return;
                        }
                    default:
                        state = HostNetState.Starting;
                        text = "Đang kết nối máy chủ trung gian...";
                        return;
                }
            }
            if (directListening)
            {
                state = HostNetState.LanOnly;
                text = "Sẵn sàng trong mạng LAN (chưa cấu hình máy chủ trung gian)";
                return;
            }
            state = HostNetState.Offline;
            if (settings.DirectEnabled)
                text = "Không mở được cổng kết nối trực tiếp " + settings.DirectPort + (string.IsNullOrEmpty(_directError) ? "" : ": " + _directError);
            else
                text = "Chưa cấu hình máy chủ trung gian và đã tắt kết nối trực tiếp — máy này chưa thể được điều khiển";
        }

        private void OnIncomingStream(object source, Stream stream, string description)
        {
            if (stream == null) return;
            if (_disposed || !(ReferenceEquals(source, _direct) || ReferenceEquals(source, _relay)))
            {
                HostAddress.CloseQuietly(stream);
                return;
            }
            bool viaRelay = source is RelayHostClient;
            string address = HostAddress.StripRelayPrefix(description);
            if (address.Length == 0) address = viaRelay ? "qua máy chủ trung gian" : "không rõ địa chỉ";
            string ip = HostAddress.ExtractIp(address);
            string key = HostAddress.FailureKey(ip);
            if (!TryBeginHandshake(key))
            {
                WarnIncoming("Quá nhiều kết nối đang chờ xác thực, bỏ qua kết nối từ " + address);
                HostAddress.CloseQuietly(stream);
                return;
            }
            try
            {
                var thread = new Thread(() => RunHandshake(stream, address, ip, key, viaRelay))
                {
                    IsBackground = true,
                    Name = "RemoteDesk Incoming"
                };
                thread.Start();
            }
            catch (Exception ex)
            {
                EndHandshake(key);
                Log.Error("Không tạo được luồng xử lý kết nối đến", ex);
                HostAddress.CloseQuietly(stream);
            }
        }

        private bool TryBeginHandshake(string key)
        {
            lock (_lock)
            {
                if (_handshakes >= MaxConcurrentHandshakes) return false;
                _pendingByAddress.TryGetValue(key, out int pending);
                if (pending >= MaxHandshakesPerAddress) return false;
                _pendingByAddress[key] = pending + 1;
                _handshakes++;
                return true;
            }
        }

        private void EndHandshake(string key)
        {
            lock (_lock)
            {
                if (_handshakes > 0) _handshakes--;
                if (!_pendingByAddress.TryGetValue(key, out int pending)) return;
                if (pending <= 1) _pendingByAddress.Remove(key);
                else _pendingByAddress[key] = pending - 1;
            }
        }

        private void WarnIncoming(string text)
        {
            int suppressed = 0;
            lock (_logLock)
            {
                long now = Clock.NowMs;
                if (now - _incomingLogWindowMs >= IncomingLogWindowMs)
                {
                    suppressed = _incomingLogSuppressed;
                    _incomingLogWindowMs = now;
                    _incomingLogCount = 0;
                    _incomingLogSuppressed = 0;
                }
                if (_incomingLogCount >= IncomingLogBurst)
                {
                    _incomingLogSuppressed++;
                    return;
                }
                _incomingLogCount++;
            }
            if (suppressed > 0) Log.Warn("Đã bỏ qua " + suppressed + " thông báo tương tự về kết nối đến bị từ chối hoặc lỗi");
            Log.Warn(text);
        }

        private void RunHandshake(Stream stream, string address, string ip, string key, bool viaRelay)
        {
            try
            {
                HandleIncoming(stream, address, ip, key, viaRelay);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý kết nối đến từ " + address, ex);
                HostAddress.CloseQuietly(stream);
            }
            finally
            {
                EndHandshake(key);
            }
        }

        private void HandleIncoming(Stream stream, string address, string ip, string key, bool viaRelay)
        {
            string via = viaRelay ? "Relay" : (HostAddress.IsLocalNetwork(ip) ? "LAN" : "Trực tiếp");
            byte status = Admit(key);
            if (status != HandshakeStatus.Ok)
            {
                WarnIncoming("Từ chối kết nối từ " + address + " qua " + via + ": " + HandshakeStatus.Describe(status));
                try { SecureChannel.Reject(stream, status, RejectTimeoutMs); }
                catch (Exception ex) { WarnIncoming("Không gửi được lời từ chối tới " + address + ": " + ex.Message); }
                HostAddress.CloseQuietly(stream);
                return;
            }
            var settings = _settings;
            var passwords = new List<string>(2) { _password };
            if (settings.UseFixedPassword && IdGen.NormalizePassword(settings.FixedPassword).Length > 0) passwords.Add(settings.FixedPassword);
            SecureChannel channel;
            int matched;
            try
            {
                channel = SecureChannel.Accept(stream, passwords, address, via, HandshakeTimeoutMs, out matched);
            }
            catch (AuthFailedException)
            {
                RecordFailure(key);
                WarnIncoming("Sai mật khẩu từ " + address + " qua " + via);
                HostAddress.CloseQuietly(stream);
                return;
            }
            catch (ConnectRejectedException ex)
            {
                WarnIncoming("Từ chối kết nối từ " + address + " qua " + via + ": " + ex.Message);
                HostAddress.CloseQuietly(stream);
                return;
            }
            catch (Exception ex)
            {
                RecordFailure(key, false);
                WarnIncoming("Bắt tay bảo mật với " + address + " qua " + via + " không thành công: " + ex.Message);
                HostAddress.CloseQuietly(stream);
                return;
            }
            if (channel == null)
            {
                HostAddress.CloseQuietly(stream);
                return;
            }
            RecordSuccess(key);
            Log.Info("Xác thực thành công " + address + " qua " + via + (matched == 1 ? " bằng mật khẩu cố định" : " bằng mật khẩu tạm"));
            var info = new HostSessionInfo
            {
                SessionId = Interlocked.Increment(ref _nextSessionId),
                RemoteAddress = address,
                Via = via,
                StartedUtc = DateTime.UtcNow,
                ControlAllowed = true
            };
            HostSession session;
            try
            {
                session = new HostSession(this, channel, info);
            }
            catch (Exception ex)
            {
                Log.Error("Không tạo được phiên làm việc cho " + address, ex);
                try { channel.Close("Máy kia gặp lỗi khi bắt đầu phiên"); } catch { }
                return;
            }
            string rejectReason = null;
            lock (_lock)
            {
                if (_disposed) rejectReason = "Máy kia đã tắt RemoteDesk";
                else if (_sessions.Count >= MaxSessions) rejectReason = "Máy kia đang có quá nhiều phiên kết nối, vui lòng thử lại sau";
                else _sessions.Add(session);
            }
            if (rejectReason != null)
            {
                Log.Warn("Từ chối phiên từ " + address + ": " + rejectReason);
                session.Reject(rejectReason);
                return;
            }
            try
            {
                session.Begin();
            }
            catch (Exception ex)
            {
                Log.Error("Không khởi động được phiên #" + info.SessionId, ex);
                lock (_lock) _sessions.Remove(session);
                try { channel.Close("Máy kia gặp lỗi khi bắt đầu phiên"); } catch { }
            }
        }

        private byte Admit(string ip)
        {
            long now = Clock.NowMs;
            lock (_lock)
            {
                if (_disposed) return HandshakeStatus.Disabled;
                if (now < _globalLockedUntilMs) return HandshakeStatus.LockedOut;
                if (_failures.TryGetValue(ip, out FailureRecord record) && now < record.LockedUntilMs) return HandshakeStatus.LockedOut;
                if (_sessions.Count >= MaxSessions) return HandshakeStatus.Busy;
            }
            return HandshakeStatus.Ok;
        }

        private void RecordFailure(string ip) => RecordFailure(ip, true);

        private void RecordFailure(string ip, bool countGlobal)
        {
            long now = Clock.NowMs;
            lock (_lock)
            {
                if (!_failures.TryGetValue(ip, out FailureRecord record))
                {
                    if (_failures.Count >= MaxTrackedAddresses) PruneFailuresLocked(now);
                    record = new FailureRecord();
                    _failures[ip] = record;
                }
                record.Times.Enqueue(now);
                while (record.Times.Count > 0 && now - record.Times.Peek() > IpFailureWindowMs) record.Times.Dequeue();
                if (record.Times.Count >= IpFailureLimit)
                {
                    record.LockedUntilMs = now + IpLockoutMs;
                    record.Times.Clear();
                    Log.Warn("Tạm khóa địa chỉ " + ip + " trong 5 phút vì nhập sai mật khẩu hoặc bỏ dở xác thực nhiều lần");
                }
                if (!countGlobal) return;
                _globalFailures.Enqueue(now);
                while (_globalFailures.Count > 0 && now - _globalFailures.Peek() > GlobalFailureWindowMs) _globalFailures.Dequeue();
                if (_globalFailures.Count >= GlobalFailureLimit && now >= _globalLockedUntilMs)
                {
                    _globalLockedUntilMs = now + GlobalLockoutMs;
                    Log.Warn("Có quá nhiều lần xác thực không thành công, tạm từ chối mọi kết nối trong 2 phút");
                }
            }
        }

        private void RecordSuccess(string ip)
        {
            lock (_lock) _failures.Remove(ip);
        }

        private void PruneFailuresLocked(long now)
        {
            var stale = new List<string>();
            foreach (var pair in _failures)
            {
                var record = pair.Value;
                bool locked = now < record.LockedUntilMs;
                bool recent = record.Times.Count > 0 && now - record.Times.Peek() <= IpFailureWindowMs;
                if (!locked && !recent) stale.Add(pair.Key);
            }
            foreach (var key in stale) _failures.Remove(key);
            if (_failures.Count >= MaxTrackedAddresses)
            {
                string oldest = null;
                long oldestTime = long.MaxValue;
                foreach (var pair in _failures)
                {
                    long time = pair.Value.Times.Count > 0 ? pair.Value.Times.Peek() : pair.Value.LockedUntilMs;
                    if (time < oldestTime)
                    {
                        oldestTime = time;
                        oldest = pair.Key;
                    }
                }
                if (oldest != null) _failures.Remove(oldest);
            }
        }
    }
}
