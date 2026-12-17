using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    public sealed class ViewerSession : SessionBase
    {
        private const int DefaultOpenTimeoutMs = 30000;
        private const int PendingTimeoutMs = 90000;
        private const int ActionTimeoutMs = 20000;
        private const int FpsWindowMs = 1000;
        private const int FrameTimeSlots = 256;
        private const int MaxComboKeys = 16;

        private readonly object _gate = new object();
        private readonly object _fpsLock = new object();
        private readonly long[] _frameTimes = new long[FrameTimeSlots];
        private readonly PacketWriter _ackWriter = new PacketWriter(16);
        private readonly FrameAckMsg _ack = new FrameAckMsg();
        private int _frameTimeNext;
        private int _frameTimeCount;
        private volatile SessionInfoMsg _info;
        private volatile SessionOptionsMsg _options = new SessionOptionsMsg();
        private volatile List<MonitorInfo> _monitors = new List<MonitorInfo>();
        private volatile FrameDecoder _decoder;
        private volatile FileTransferManager _files;
        private volatile ClipboardSync _clipboard;
        private volatile uint _permissions;
        private ConnectMode _mode;
        private string _myName = "";
        private string _myId = "";
        private string _pendingText;
        private string _endReasonForOpen;
        private Exception _decoderError;
        private long _suppressClipboardUntil;
        private int _decodeFailed;
        private int _disposed;

        private ViewerSession(SecureChannel channel) : base(channel) { }

        public static ViewerSession Open(SecureChannel channel, ConnectMode mode, string myName, string myId, Action<string> progress, int timeoutMs)
        {
            if (channel == null) throw new ArgumentNullException(nameof(channel));
            var session = new ViewerSession(channel)
            {
                _mode = mode,
                _myName = myName ?? "",
                _myId = myId ?? ""
            };
            session._options = CreateDefaultOptions(0, mode);
            session.RegisterHandlers();
            try
            {
                session.StartSession();
                session.Router.Send(new SessionRequestMsg
                {
                    Mode = mode,
                    ViewerName = session._myName,
                    ViewerId = session._myId
                }, SendPriority.High);
                session.WaitForSessionInfo(progress, timeoutMs > 0 ? timeoutMs : DefaultOpenTimeoutMs);
                session.InitializeComponents();
                Log.Info("Đã mở phiên " + ModeText.Describe(mode) + " tới " + session.RouteDescription);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        public SessionInfoMsg Info => _info;
        public ConnectMode Mode => _mode;
        public uint Permissions => _permissions;
        public string MyName => _myName;
        public string MyId => _myId;
        public FrameDecoder Decoder => _decoder;
        public SessionOptionsMsg Options => _options;
        public FileTransferManager Files => _files;
        public ClipboardSync Clipboard => _clipboard;
        public List<MonitorInfo> MonitorList => _monitors;
        public uint Capabilities => _info?.Capabilities ?? 0u;
        public bool HasPermission(uint permission) => (_permissions & permission) == permission;
        public bool HasCapability(uint capability) => (Capabilities & capability) == capability;

        public double Fps
        {
            get
            {
                lock (_fpsLock)
                {
                    long now = Clock.NowMs;
                    int count = 0;
                    for (int i = 0; i < _frameTimeCount; i++)
                    {
                        if (now - _frameTimes[i] <= FpsWindowMs) count++;
                    }
                    return count;
                }
            }
        }

        public string RouteDescription
        {
            get
            {
                string via;
                string remote;
                try
                {
                    via = (Channel.Via ?? "").Trim();
                    remote = (Channel.RemoteDescription ?? "").Trim();
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được mô tả kết nối: " + ex.Message);
                    return "";
                }
                return DescribeRoute(via, remote);
            }
        }

        internal static string DescribeRoute(string via, string remote)
        {
            via = (via ?? "").Trim();
            remote = (remote ?? "").Trim();
            if (via.Length > 0 && remote.Length > via.Length && remote.StartsWith(via, StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(remote[via.Length]))
                remote = remote.Substring(via.Length).Trim();
            via = TranslateRoute(via);
            remote = TranslateRoute(remote);
            if (string.Equals(remote, via, StringComparison.OrdinalIgnoreCase)) remote = "";
            if (via.Length == 0) return remote;
            if (remote.Length == 0) return via;
            return via + " " + remote;
        }

        private static string TranslateRoute(string text)
        {
            return string.Equals(text, "Relay", StringComparison.OrdinalIgnoreCase) ? "Máy chủ trung gian" : text;
        }

        public event Action<FrameDecodeResult> FrameDecoded;
        public event Action<CursorShapeMsg> CursorShapeReceived;
        public event Action<CursorPosMsg> CursorPosReceived;
        public event Action<ChatMsg> ChatReceived;
        public event Action<NoticeMsg> NoticeReceived;
        public event Action<uint> PermissionsChanged;
        public event Action<List<MonitorInfo>> MonitorsChanged;

        public void ApplyOptions(SessionOptionsMsg options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var copy = options.Clone();
            if (copy.MaxFps < 1) copy.MaxFps = 1;
            if (copy.MaxFps > 60) copy.MaxFps = 60;
            if (copy.ScalePercent < 25) copy.ScalePercent = 25;
            if (copy.ScalePercent > 100) copy.ScalePercent = 100;
            if ((byte)copy.Quality > (byte)QualityPreset.Lossless) copy.Quality = QualityPreset.Auto;
            if (_mode == ConnectMode.ViewOnly) copy.ViewOnly = true;
            _options = copy;
            if (Channel.IsOpen) Router.Send(copy, SendPriority.High);
        }

        public void SendMouse(MouseMsg message)
        {
            if (message == null || !Channel.IsOpen) return;
            if (message.Kind == MouseMsg.KindMove) Router.SendCoalesced(CoalesceSlot.MouseMove, message);
            else Router.Send(message, SendPriority.High);
        }

        public void SendKey(KeyMsg message)
        {
            if (message == null || !Channel.IsOpen) return;
            Router.Send(message, SendPriority.High);
        }

        public void SendText(string text)
        {
            if (string.IsNullOrEmpty(text) || !Channel.IsOpen) return;
            Router.Send(new TextMsg { Text = text }, SendPriority.High);
        }

        public void SendCombo(params ushort[] keys)
        {
            if (keys == null || keys.Length == 0 || !Channel.IsOpen) return;
            if (IsCtrlAltDel(keys))
            {
                SendCtrlAltDel();
                return;
            }
            int count = Math.Min(keys.Length, MaxComboKeys);
            var copy = new ushort[count];
            Array.Copy(keys, copy, count);
            Router.Send(new KeyComboMsg { Keys = copy }, SendPriority.High);
        }

        public void SendTouch(TouchMsg message)
        {
            if (message == null || message.Contacts == null || message.Contacts.Count == 0 || !Channel.IsOpen) return;
            if (message.IsUpdateOnly) Router.SendCoalesced(CoalesceSlot.TouchMove, message);
            else Router.Send(message, SendPriority.High);
        }

        public void SendReleaseAll()
        {
            if (!Channel.IsOpen) return;
            Router.Send(new ReleaseAllMsg(), SendPriority.High);
        }

        public void RequestKeyFrame()
        {
            if (!Channel.IsOpen) return;
            Router.Send(new RequestKeyFrameMsg(), SendPriority.High);
        }

        public void SendChat(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || !Channel.IsOpen) return;
            Router.Send(new ChatMsg
            {
                Sender = _myName,
                Text = text,
                TimeUtcTicks = DateTime.UtcNow.Ticks
            }, SendPriority.Normal);
        }

        public Task<ActionResultMsg> SystemAction(byte action) => RequestAction(new SystemActionMsg { Action = action });

        public Task<ActionResultMsg> RunCommand(string fileName, string arguments) =>
            RequestAction(new RunCommandMsg { FileName = fileName ?? "", Arguments = arguments ?? "" });

        public void SuppressClipboardSync(int milliseconds)
        {
            long until = Clock.NowMs + Math.Max(0, milliseconds);
            long current = Interlocked.Read(ref _suppressClipboardUntil);
            if (until > current) Interlocked.Exchange(ref _suppressClipboardUntil, until);
        }

        public static bool IsCtrlAltDel(IList<ushort> keys)
        {
            if (keys == null) return false;
            bool ctrl = false, alt = false, del = false;
            foreach (ushort k in keys)
            {
                if (k == VirtualKey.Control || k == VirtualKey.LControl || k == VirtualKey.RControl) ctrl = true;
                else if (k == VirtualKey.Menu || k == VirtualKey.LMenu || k == VirtualKey.RMenu) alt = true;
                else if (k == VirtualKey.Delete) del = true;
            }
            return ctrl && alt && del;
        }

        public override void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { base.Dispose(); }
            catch (Exception ex) { Log.Error("Lỗi khi đóng phiên xem", ex); }
            var clipboard = _clipboard;
            if (clipboard != null)
            {
                try { clipboard.Dispose(); }
                catch (Exception ex) { Log.Error("Lỗi khi đóng đồng bộ clipboard", ex); }
            }
            var files = _files;
            if (files != null)
            {
                try { files.Dispose(); }
                catch (Exception ex) { Log.Error("Lỗi khi đóng trình truyền file", ex); }
            }
            var decoder = _decoder;
            if (decoder != null)
            {
                try { decoder.Dispose(); }
                catch (Exception ex) { Log.Error("Lỗi khi giải phóng bộ giải mã", ex); }
            }
            lock (_gate) System.Threading.Monitor.PulseAll(_gate);
        }

        protected override void OnEnded(string reason)
        {
            lock (_gate)
            {
                _endReasonForOpen = string.IsNullOrEmpty(reason) ? "Mất kết nối" : reason;
                System.Threading.Monitor.PulseAll(_gate);
            }
            Log.Info("Phiên xem kết thúc: " + _endReasonForOpen);
        }

        private static SessionOptionsMsg CreateDefaultOptions(int monitorIndex, ConnectMode mode) => new SessionOptionsMsg
        {
            MonitorIndex = monitorIndex,
            Quality = QualityPreset.Auto,
            MaxFps = 30,
            ScalePercent = 100,
            ViewOnly = mode == ConnectMode.ViewOnly,
            ClipboardSync = true,
            Grayscale = false
        };

        private void RegisterHandlers()
        {
            Router.On(MsgType.SessionInfo, OnSessionInfoMessage);
            Router.On(MsgType.SessionPending, OnSessionPendingMessage);
            Router.On(MsgType.Frame, OnFrameMessage);
            Router.On(MsgType.CursorShape, r => Raise(CursorShapeReceived, CursorShapeMsg.Read(r), "CursorShape"));
            Router.On(MsgType.CursorPos, r => Raise(CursorPosReceived, CursorPosMsg.Read(r), "CursorPos"));
            Router.On(MsgType.Chat, r => Raise(ChatReceived, ChatMsg.Read(r), "Chat"));
            Router.On(MsgType.Notice, r => Raise(NoticeReceived, NoticeMsg.Read(r), "Notice"));
            Router.On(MsgType.Permissions, OnPermissionsMessage);
            Router.On(MsgType.MonitorsChanged, OnMonitorsChangedMessage);
        }

        private static void Raise<T>(Action<T> handler, T argument, string what)
        {
            if (handler == null) return;
            try { handler(argument); }
            catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện phiên xem " + what, ex); }
        }

        private void WaitForSessionInfo(Action<string> progress, int timeoutMs)
        {
            long deadline = Clock.NowMs + timeoutMs;
            while (true)
            {
                bool ready;
                string ended;
                string pending;
                lock (_gate)
                {
                    if (_info == null && _endReasonForOpen == null && _pendingText == null && Volatile.Read(ref _disposed) == 0)
                    {
                        long remaining = deadline - Clock.NowMs;
                        if (remaining > 0) System.Threading.Monitor.Wait(_gate, (int)Math.Min(remaining, 500));
                    }
                    ready = _info != null;
                    ended = _endReasonForOpen;
                    pending = _pendingText;
                    _pendingText = null;
                }
                if (ended != null) throw new Exception(ended);
                if (Volatile.Read(ref _disposed) != 0) throw new Exception("Phiên đã bị hủy");
                if (ready)
                {
                    if (_decoderError != null) throw new Exception("Không khởi tạo được bộ giải mã hình ảnh: " + _decoderError.Message, _decoderError);
                    return;
                }
                if (pending != null)
                {
                    deadline = Math.Max(deadline, Clock.NowMs + PendingTimeoutMs);
                    if (progress != null)
                    {
                        try { progress(pending); }
                        catch (Exception ex) { Log.Error("Lỗi hiển thị tiến trình kết nối", ex); }
                    }
                    continue;
                }
                if (Clock.NowMs >= deadline)
                {
                    try { Disconnect("Máy kia không phản hồi"); }
                    catch (Exception ex) { Log.Warn("Không gửi được yêu cầu ngắt: " + ex.Message); }
                    throw new Exception("Máy kia không phản hồi");
                }
            }
        }

        private void InitializeComponents()
        {
            try
            {
                _files = new FileTransferManager(this);
            }
            catch (Exception ex)
            {
                Log.Error("Không khởi tạo được trình truyền file", ex);
                if (_mode == ConnectMode.FileTransfer) throw new Exception("Không khởi tạo được chức năng truyền file: " + ex.Message, ex);
            }
            if (_mode == ConnectMode.Control)
            {
                try
                {
                    _clipboard = new ClipboardSync(this, IsClipboardAutoSyncEnabled, IsClipboardAllowed);
                }
                catch (Exception ex)
                {
                    Log.Error("Không khởi tạo được đồng bộ clipboard", ex);
                }
            }
            if ((_mode == ConnectMode.Control || _mode == ConnectMode.ViewOnly) && Channel.IsOpen)
                Router.Send(_options, SendPriority.High);
        }

        private bool IsClipboardAutoSyncEnabled()
        {
            var options = _options;
            if (options == null || !options.ClipboardSync) return false;
            return Clock.NowMs >= Interlocked.Read(ref _suppressClipboardUntil);
        }

        private bool IsClipboardAllowed() => (_permissions & Perm.Clipboard) != 0 && _mode == ConnectMode.Control;

        private void OnSessionPendingMessage(PacketReader reader)
        {
            var message = SessionPendingMsg.Read(reader);
            lock (_gate)
            {
                _pendingText = string.IsNullOrEmpty(message.Text) ? "Đang chờ máy kia chấp nhận..." : message.Text;
                System.Threading.Monitor.PulseAll(_gate);
            }
        }

        private void OnSessionInfoMessage(PacketReader reader)
        {
            var info = SessionInfoMsg.Read(reader);
            var monitors = info.Monitors ?? new List<MonitorInfo>();
            bool first;
            lock (_gate) first = _info == null;
            if (first)
            {
                _permissions = info.Permissions;
                _monitors = monitors;
                _options = CreateDefaultOptions(info.ActiveMonitor, _mode);
                if (_mode == ConnectMode.Control || _mode == ConnectMode.ViewOnly)
                {
                    try
                    {
                        _decoder = new FrameDecoder();
                    }
                    catch (Exception ex)
                    {
                        _decoderError = ex;
                        Log.Error("Không tạo được bộ giải mã hình ảnh", ex);
                    }
                }
                lock (_gate)
                {
                    _info = info;
                    System.Threading.Monitor.PulseAll(_gate);
                }
                return;
            }
            _info = info;
            _monitors = monitors;
            if (_permissions != info.Permissions)
            {
                _permissions = info.Permissions;
                Raise(PermissionsChanged, info.Permissions, "Permissions");
            }
            Raise(MonitorsChanged, monitors, "Monitors");
        }

        private void OnPermissionsMessage(PacketReader reader)
        {
            var message = PermissionsMsg.Read(reader);
            _permissions = message.Permissions;
            Raise(PermissionsChanged, message.Permissions, "Permissions");
        }

        private void OnMonitorsChangedMessage(PacketReader reader)
        {
            var message = MonitorsChangedMsg.Read(reader);
            var list = message.Monitors ?? new List<MonitorInfo>();
            _monitors = list;
            var options = _options;
            if (options != null)
            {
                bool invalid = options.MonitorIndex >= 0 ? !ContainsMonitor(list, options.MonitorIndex) : list.Count <= 1;
                if (invalid)
                {
                    var updated = options.Clone();
                    updated.MonitorIndex = message.ActiveMonitor;
                    _options = updated;
                }
            }
            Raise(MonitorsChanged, list, "Monitors");
        }

        private static bool ContainsMonitor(List<MonitorInfo> list, int index)
        {
            foreach (var m in list)
            {
                if (m != null && m.Index == index) return true;
            }
            return false;
        }

        private void OnFrameMessage(PacketReader reader)
        {
            var decoder = _decoder;
            if (decoder == null || Volatile.Read(ref _decodeFailed) != 0 || Volatile.Read(ref _disposed) != 0) return;
            long started = Stopwatch.GetTimestamp();
            FrameDecodeResult result;
            try
            {
                result = decoder.Decode(reader.Data, reader.Position, reader.Remaining);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (IsEnded || Volatile.Read(ref _disposed) != 0) return;
                if (Interlocked.Exchange(ref _decodeFailed, 1) == 0)
                {
                    Log.Error("Lỗi giải mã khung hình", ex);
                    Disconnect("Lỗi giải mã hình ảnh");
                }
                return;
            }
            if (result == null) return;
            long elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000L / Stopwatch.Frequency;
            SendFrameAck(result.FrameId, elapsedMs);
            RecordFrameTime();
            var handler = FrameDecoded;
            if (handler == null) return;
            try { handler(result); }
            catch (Exception ex) { Log.Error("Lỗi xử lý khung hình đã giải mã", ex); }
        }

        private void SendFrameAck(int frameId, long decodeMs)
        {
            if (!Channel.IsOpen) return;
            _ack.FrameId = frameId;
            _ack.DecodeMs = (ushort)Math.Max(0, Math.Min(65535, decodeMs));
            _ackWriter.Reset();
            _ack.Write(_ackWriter);
            try
            {
                Channel.Send(_ack.MessageType, _ackWriter.ToArray(), SendPriority.High);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được xác nhận khung hình: " + ex.Message);
            }
        }

        private void RecordFrameTime()
        {
            lock (_fpsLock)
            {
                _frameTimes[_frameTimeNext] = Clock.NowMs;
                _frameTimeNext = (_frameTimeNext + 1) % FrameTimeSlots;
                if (_frameTimeCount < FrameTimeSlots) _frameTimeCount++;
            }
        }

        private void SendCtrlAltDel()
        {
            SystemAction(SystemActionMsg.CtrlAltDel).ContinueWith(task =>
            {
                var result = task.Status == TaskStatus.RanToCompletion ? task.Result : ActionResultMsg.Fail(0, "Không gửi được Ctrl+Alt+Del");
                string text;
                if (result.Ok) text = string.IsNullOrEmpty(result.Message) ? "Đã gửi Ctrl+Alt+Del sang máy kia" : result.Message;
                else text = string.IsNullOrEmpty(result.Message) ? "Không gửi được Ctrl+Alt+Del" : result.Message;
                Raise(NoticeReceived, new NoticeMsg { Level = result.Ok ? NoticeMsg.Info : NoticeMsg.Warning, Text = text }, "Notice");
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private async Task<ActionResultMsg> RequestAction(IRequest request)
        {
            if (IsEnded || !Channel.IsOpen) return ActionResultMsg.Fail(0, "Mất kết nối với máy kia");
            try
            {
                return await Router.Request<ActionResultMsg>(request, ActionResultMsg.Read, ActionTimeoutMs, SendPriority.High).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(request.RequestId, DescribeRequestError(ex));
            }
        }

        private string DescribeRequestError(Exception ex)
        {
            if (ex is AggregateException aggregate && aggregate.InnerException != null) ex = aggregate.InnerException;
            if (ex is TimeoutException) return "Máy kia không phản hồi (hết thời gian chờ)";
            if (ex is ProtocolException) return "Phản hồi từ máy kia không hợp lệ";
            if (ex is IOException) return string.IsNullOrEmpty(ex.Message) ? "Mất kết nối với máy kia" : ex.Message;
            return string.IsNullOrEmpty(ex.Message) ? "Lỗi không xác định" : ex.Message;
        }
    }
}
