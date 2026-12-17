using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class HostSession : SessionBase
    {
        public const string FileDeniedText = "Máy kia không cho phép truyền file";

        private const string ToolsBusyText = "Máy kia đang bận xử lý các yêu cầu trước, vui lòng thử lại sau";
        private const int RequestTimeoutMs = 15000;
        private const int ConfirmTimeoutMs = 60000;
        private const int MaxTextChars = 100000;
        private const int MaxChatChars = 20000;
        private const int MaxPendingTools = 16;
        private const double ChatBurst = 20;
        private const double ChatPerSecond = 5;
        private const int PhaseWaiting = 0;
        private const int PhaseConfirming = 1;
        private const int PhaseActive = 2;
        private const int PhaseEnded = 3;
        private const int PhaseRejected = 4;

        private static readonly bool TouchInjectionSupported = Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version >= new Version(6, 2);

        private readonly HostEngine _engine;
        private readonly HostSessionInfo _info;
        private readonly object _sync = new object();
        private int _phase;
        private int _confirmDecided;
        private Timer _requestTimer;
        private Timer _confirmTimer;
        private volatile SessionOptionsMsg _options = new SessionOptionsMsg();
        private volatile uint _permissions;
        private volatile HostScreenMap _screenMap;
        private volatile HostCaptureLoop _capture;
        private volatile HostInputInjector _input;
        private ClipboardSync _clipboard;
        private FileServer _files;
        private HostWorker _toolsWorker;
        private HostSystemTools _tools;
        private int _toolsPending;
        private double _chatTokens = ChatBurst;
        private long _chatRefillMs;
        private bool _chatThrottled;
        private bool _agent;

        public HostSession(HostEngine engine, IMessageChannel channel, HostSessionInfo info) : base(channel)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _info = info ?? throw new ArgumentNullException(nameof(info));
            Handle(MsgType.SessionRequest, OnSessionRequest);
            Handle(MsgType.SessionOptions, OnSessionOptions);
            Handle(MsgType.FrameAck, r =>
            {
                var m = FrameAckMsg.Read(r);
                _capture?.OnFrameAck(m.FrameId);
            });
            Handle(MsgType.RequestKeyFrame, r => _capture?.RequestKeyFrame());
            Handle(MsgType.Mouse, r =>
            {
                var m = MouseMsg.Read(r);
                InputTarget()?.EnqueueMouse(m);
            });
            Handle(MsgType.Key, r =>
            {
                var m = KeyMsg.Read(r);
                InputTarget()?.EnqueueKey(m);
            });
            Handle(MsgType.Text, OnText);
            Handle(MsgType.KeyCombo, OnKeyCombo);
            Handle(MsgType.Touch, r =>
            {
                var m = TouchMsg.Read(r);
                InputTarget()?.EnqueueTouch(m);
            });
            Handle(MsgType.ReleaseAll, r => _input?.ReleaseAll(false));
            Handle(MsgType.Chat, OnChat);
            Handle(MsgType.SysInfo, OnSysInfo);
            Handle(MsgType.ProcList, OnProcList);
            Handle(MsgType.ProcKill, OnProcKill);
            Handle(MsgType.RunCommand, OnRunCommand);
            Handle(MsgType.SystemAction, OnSystemAction);
            Handle(MsgType.FsList, r =>
            {
                var m = FsListMsg.Read(r);
                Reply(new FsListResultMsg { RequestId = m.RequestId, Path = m.Path ?? "", Error = FileDeniedText });
            });
            Handle(MsgType.FsOp, r =>
            {
                var m = FsOpMsg.Read(r);
                Reply(ActionResultMsg.Fail(m.RequestId, FileDeniedText));
            });
            Handle(MsgType.FileUpload, r =>
            {
                var m = FileUploadMsg.Read(r);
                Reply(new FileReadyMsg { TransferId = m.TransferId, Ok = false, Error = FileDeniedText, ResolvedPath = m.RemotePath ?? "" });
            });
            Handle(MsgType.FileDownload, r =>
            {
                var m = FileDownloadMsg.Read(r);
                Reply(new FileReadyMsg { TransferId = m.TransferId, Ok = false, Error = FileDeniedText, ResolvedPath = m.RemotePath ?? "" });
            });
        }

        internal HostSessionInfo Info => _info;

        internal HostEngine Engine => _engine;

        internal bool IsActive => Volatile.Read(ref _phase) == PhaseActive && !IsEnded;

        internal HostScreenMap ScreenMap
        {
            get => _screenMap;
            set => _screenMap = value;
        }

        internal void Begin()
        {
            _requestTimer = new Timer(_ => OnRequestTimeout(), null, RequestTimeoutMs, Timeout.Infinite);
            StartSession();
        }

        internal void Reject(string reason)
        {
            Volatile.Write(ref _phase, PhaseRejected);
            try
            {
                StartSession();
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được kênh để từ chối phiên: " + ex.Message);
            }
            DisconnectSafe(reason);
        }

        internal void DisconnectSafe(string reason)
        {
            try
            {
                Disconnect(reason);
            }
            catch (Exception ex)
            {
                Log.Warn("Lỗi khi ngắt phiên #" + _info.SessionId + ": " + ex.Message);
                try { Channel.Close(reason); } catch { }
            }
        }

        internal void Notify(byte level, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                if (Channel.IsOpen) Send(new NoticeMsg { Level = level, Text = text }, SendPriority.High);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được thông báo tới máy điều khiển: " + ex.Message);
            }
        }

        internal bool SendChatFromHost(string text)
        {
            if (!IsActive || string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                string body = CutText(text, MaxChatChars);
                Send(new ChatMsg { Sender = _engine.CurrentSettings.DisplayName, Text = body, TimeUtcTicks = DateTime.UtcNow.Ticks }, SendPriority.Normal);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được tin nhắn chat: " + ex.Message);
                return false;
            }
        }

        internal void RefreshPermissions()
        {
            uint before;
            uint after;
            HostInputInjector input;
            lock (_sync)
            {
                if (Volatile.Read(ref _phase) != PhaseActive) return;
                before = _permissions;
                after = ComputePermissions(_engine.CurrentSettings);
                if (before == after) return;
                _permissions = after;
                input = _input;
            }
            Log.Info("Phiên #" + _info.SessionId + ": quyền truy cập thay đổi từ " + before + " thành " + after);
            try
            {
                if (Channel.IsOpen) Send(new PermissionsMsg { Permissions = after }, SendPriority.High);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được thông tin quyền: " + ex.Message);
            }
            Announce(before, after, Perm.Control, "Người dùng máy kia đã cho phép điều khiển trở lại", "Người dùng máy kia đã tạm dừng quyền điều khiển");
            Announce(before, after, Perm.Clipboard, "Máy kia đã cho phép đồng bộ clipboard", "Máy kia đã tắt đồng bộ clipboard");
            Announce(before, after, Perm.FileTransfer, "Máy kia đã cho phép truyền file", "Máy kia đã tắt quyền truyền file");
            Announce(before, after, Perm.Tools, "Máy kia đã cho phép dùng công cụ hệ thống", "Máy kia đã tắt quyền dùng công cụ hệ thống");
            if ((before & Perm.Control) != 0 && (after & Perm.Control) == 0) input?.ReleaseAll(true);
        }

        private void Announce(uint before, uint after, uint bit, string granted, string revoked)
        {
            bool had = (before & bit) != 0;
            bool has = (after & bit) != 0;
            if (had == has) return;
            Notify(has ? NoticeMsg.Info : NoticeMsg.Warning, has ? granted : revoked);
        }

        private uint ComputePermissions(HostSettings settings)
        {
            uint mask = settings.PermissionMask;
            var mode = _info.Mode;
            if (!_info.ControlAllowed || mode != ConnectMode.Control) mask &= ~Perm.Control;
            if (mode != ConnectMode.Control) mask &= ~Perm.Clipboard;
            if (mode != ConnectMode.Control && mode != ConnectMode.FileTransfer) mask &= ~Perm.FileTransfer;
            if (mode == ConnectMode.Chat) mask &= ~Perm.Tools;
            return mask;
        }

        private void Handle(byte type, Action<PacketReader> handler)
        {
            Router.On(type, reader =>
            {
                try
                {
                    handler(reader);
                }
                catch (ProtocolException ex)
                {
                    Log.Warn("Phiên #" + _info.SessionId + ": dữ liệu không hợp lệ (0x" + type.ToString("X2") + "): " + ex.Message);
                    DisconnectSafe("Dữ liệu từ máy kia không hợp lệ");
                }
            });
        }

        private void Reply(IMessage message)
        {
            try
            {
                if (Channel.IsOpen) Send(message, SendPriority.Normal);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được phản hồi tới máy điều khiển: " + ex.Message);
            }
        }

        private static void DisposeTimer(ref Timer timer)
        {
            var t = Interlocked.Exchange(ref timer, null);
            if (t == null) return;
            try { t.Dispose(); } catch { }
        }

        private static string Clean(string text, int maxLength, string fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var sb = new StringBuilder(Math.Min(text.Length, maxLength));
            foreach (char c in text.Trim())
            {
                if (sb.Length >= maxLength) break;
                if (IsBidiControl(c)) continue;
                sb.Append(char.IsControl(c) ? ' ' : c);
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--;
            string result = sb.ToString().Trim();
            return result.Length == 0 ? fallback : result;
        }

        private static bool IsBidiControl(char c)
        {
            return (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069') || c == '\u200E' || c == '\u200F' || c == '\u061C';
        }

        internal static string CutText(string text, int maxLength)
        {
            if (text.Length <= maxLength) return text;
            int cut = maxLength;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut);
        }

        private void OnRequestTimeout()
        {
            try
            {
                if (Volatile.Read(ref _phase) != PhaseWaiting || IsEnded) return;
                Log.Warn("Phiên #" + _info.SessionId + ": máy điều khiển không gửi yêu cầu phiên trong 15 giây");
                DisconnectSafe("Không nhận được yêu cầu phiên từ máy kia");
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi kiểm tra thời gian chờ phiên", ex);
            }
        }

        private void OnSessionRequest(PacketReader reader)
        {
            var request = SessionRequestMsg.Read(reader);
            if (Interlocked.CompareExchange(ref _phase, PhaseConfirming, PhaseWaiting) != PhaseWaiting) return;
            DisposeTimer(ref _requestTimer);
            if ((byte)request.Mode > (byte)ConnectMode.Chat)
            {
                Log.Warn("Phiên #" + _info.SessionId + ": chế độ kết nối không hợp lệ " + (byte)request.Mode);
                DisconnectSafe("Yêu cầu kết nối không hợp lệ");
                return;
            }
            _info.ViewerName = Clean(request.ViewerName, 64, "Không rõ tên");
            _info.ViewerId = IdGen.NormalizeId(request.ViewerId) ?? Clean(request.ViewerId, 32, "");
            _info.Mode = request.Mode;
            Log.Info("Phiên #" + _info.SessionId + ": " + _info.ViewerName + " (ID " + (_info.ViewerId.Length > 0 ? _info.ViewerId : "?") + ", " + _info.RemoteAddress + ", qua " + _info.Via + ") yêu cầu " + ModeText.Describe(request.Mode) + ", phiên bản " + Clean(request.ViewerVersion, 32, "?"));
            try
            {
                if (_engine.CurrentSettings.RequireConfirmation) BeginConfirmation();
                else Activate();
            }
            catch (Exception ex)
            {
                Log.Error("Không bắt đầu được phiên #" + _info.SessionId, ex);
                DisconnectSafe("Máy kia gặp lỗi khi bắt đầu phiên");
            }
        }

        private void BeginConfirmation()
        {
            Send(new SessionPendingMsg { Text = "Đang chờ người dùng máy kia chấp nhận..." }, SendPriority.High);
            var handler = _engine.ConfirmHandler;
            if (handler == null)
            {
                Log.Info("Phiên #" + _info.SessionId + ": không có giao diện để hỏi xác nhận, từ chối kết nối");
                CompleteConfirmation(false, false);
                return;
            }
            var request = new IncomingRequest
            {
                ViewerName = _info.ViewerName,
                ViewerId = _info.ViewerId,
                RemoteAddress = _info.RemoteAddress,
                Via = _info.Via,
                Mode = _info.Mode
            };
            _confirmTimer = new Timer(_ => CompleteConfirmation(false, true), null, ConfirmTimeoutMs, Timeout.Infinite);
            var thread = new Thread(() =>
            {
                bool allowed = false;
                try
                {
                    allowed = handler(request);
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi hỏi người dùng xác nhận kết nối", ex);
                }
                CompleteConfirmation(allowed, false);
            })
            {
                IsBackground = true,
                Name = "RemoteDesk Confirm #" + _info.SessionId
            };
            thread.SetApartmentState(ApartmentState.STA);
            try
            {
                thread.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được luồng hỏi xác nhận", ex);
                CompleteConfirmation(false, false);
            }
        }

        private void CompleteConfirmation(bool allowed, bool timedOut)
        {
            if (Interlocked.Exchange(ref _confirmDecided, 1) != 0) return;
            DisposeTimer(ref _confirmTimer);
            try
            {
                if (IsEnded || Volatile.Read(ref _phase) != PhaseConfirming) return;
                if (allowed)
                {
                    Log.Info("Phiên #" + _info.SessionId + ": người dùng đã cho phép kết nối");
                    Activate();
                    return;
                }
                Log.Info("Phiên #" + _info.SessionId + (timedOut ? ": hết thời gian chờ xác nhận, từ chối kết nối" : ": người dùng đã từ chối kết nối"));
                DisconnectSafe(timedOut ? "Người dùng máy kia không phản hồi yêu cầu kết nối" : "Người dùng máy kia đã từ chối kết nối");
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý xác nhận kết nối", ex);
                DisconnectSafe("Máy kia gặp lỗi khi bắt đầu phiên");
            }
        }

        private static List<MonitorInfo> SafeMonitors()
        {
            try
            {
                var list = Monitors.Enumerate();
                if (list != null && list.Count > 0) return list;
            }
            catch (Exception ex)
            {
                Log.Warn("Không liệt kê được màn hình: " + ex.Message);
            }
            int width = Math.Max(1, HostNative.GetSystemMetrics(HostNative.SmCxScreen));
            int height = Math.Max(1, HostNative.GetSystemMetrics(HostNative.SmCyScreen));
            return new List<MonitorInfo> { new MonitorInfo { Index = 0, Name = "Màn hình 1 (chính)", X = 0, Y = 0, Width = width, Height = height, Primary = true } };
        }

        private static string SafeProfileDir()
        {
            try
            {
                return ServiceBridge.ActiveUserProfileDir();
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được thư mục người dùng đang đăng nhập: " + ex.Message);
                return null;
            }
        }

        private void Activate()
        {
            var settings = _engine.CurrentSettings;
            bool agent = settings.AgentMode;
            var mode = _info.Mode;
            bool captureWanted = mode == ConnectMode.Control || mode == ConnectMode.ViewOnly;
            var monitors = SafeMonitors();
            int primaryIndex = 0;
            foreach (var m in monitors)
            {
                if (m.Primary)
                {
                    primaryIndex = m.Index;
                    break;
                }
            }
            var options = new SessionOptionsMsg
            {
                MonitorIndex = primaryIndex,
                Quality = QualityPreset.Auto,
                MaxFps = 30,
                ScalePercent = 100,
                ViewOnly = mode == ConnectMode.ViewOnly,
                ClipboardSync = true,
                Grayscale = false
            };
            string userName = HostSystemTools.InteractiveUserName(agent);
            string osName = HostSystemTools.OsDescription();
            uint capabilities = 0;
            if (TouchInjectionSupported) capabilities |= Caps.TouchInjection;
            if (monitors.Count > 1) capabilities |= Caps.MultiMonitor;
            if (agent) capabilities |= Caps.Sas | Caps.SecureDesktop;
            bool filesWanted = mode == ConnectMode.Control || mode == ConnectMode.FileTransfer;
            Func<Action, string> runAsUser = filesWanted ? HostSystemTools.UserRunner(agent) : null;
            string profileDir = filesWanted && (agent || runAsUser != null) ? SafeProfileDir() : null;
            lock (_sync)
            {
                if (IsEnded || Volatile.Read(ref _phase) != PhaseConfirming) return;
                Volatile.Write(ref _phase, PhaseActive);
                _agent = agent;
                _options = options;
                _permissions = ComputePermissions(settings);
                if (mode == ConnectMode.Control)
                {
                    try
                    {
                        _input = new HostInputInjector(() => _screenMap, Notify, agent, _info.SessionId, InputAllowed);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Không khởi động được bộ điều khiển chuột/bàn phím", ex);
                    }
                    try
                    {
                        _clipboard = new ClipboardSync(this, () => _options.ClipboardSync, () => (_permissions & Perm.Clipboard) != 0);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Không khởi động được đồng bộ clipboard", ex);
                    }
                }
                if (filesWanted)
                {
                    try
                    {
                        _files = new FileServer(this, () => (_permissions & Perm.FileTransfer) != 0, profileDir, () => (_permissions & (Perm.Control | Perm.Tools)) != 0, runAsUser);
                        if (profileDir == null && (agent || runAsUser != null)) _files.UserProfileSource = SafeProfileDir;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Không khởi động được dịch vụ truyền file", ex);
                    }
                }
                Send(new SessionInfoMsg
                {
                    HostId = settings.Id,
                    HostName = settings.DisplayName,
                    UserName = userName,
                    OsName = osName,
                    Monitors = monitors,
                    ActiveMonitor = primaryIndex,
                    Capabilities = capabilities,
                    Permissions = _permissions
                }, SendPriority.High);
                if (captureWanted)
                {
                    try
                    {
                        var capture = new HostCaptureLoop(this, agent, monitors, options);
                        capture.Start();
                        _capture = capture;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Không khởi động được luồng chụp màn hình", ex);
                        Notify(NoticeMsg.Error, "Máy kia không khởi động được chức năng chụp màn hình");
                    }
                }
            }
            Log.Info("Phiên #" + _info.SessionId + " bắt đầu: " + _info.ViewerName + " — " + ModeText.Describe(mode) + ", quyền " + _permissions);
            _engine.OnSessionActivated(this);
        }

        private bool InputAllowed() => IsActive && (_permissions & Perm.Control) != 0 && !_options.ViewOnly;

        private HostInputInjector InputTarget()
        {
            var input = _input;
            if (input == null || !InputAllowed()) return null;
            _capture?.NotifyActivity();
            return input;
        }

        private static SessionOptionsMsg Sanitize(SessionOptionsMsg m)
        {
            var o = m.Clone();
            if (o.MonitorIndex < -1) o.MonitorIndex = 0;
            if (o.Quality > QualityPreset.Lossless) o.Quality = QualityPreset.Auto;
            if (o.MaxFps < 1) o.MaxFps = 1;
            if (o.MaxFps > 60) o.MaxFps = 60;
            if (o.ScalePercent < 25) o.ScalePercent = 25;
            if (o.ScalePercent > 100) o.ScalePercent = 100;
            return o;
        }

        private void OnSessionOptions(PacketReader reader)
        {
            var options = Sanitize(SessionOptionsMsg.Read(reader));
            HostCaptureLoop capture;
            HostInputInjector input;
            bool becameViewOnly;
            lock (_sync)
            {
                if (_info.Mode == ConnectMode.ViewOnly) options.ViewOnly = true;
                var previous = _options;
                becameViewOnly = options.ViewOnly && !previous.ViewOnly;
                _options = options;
                capture = _capture;
                input = _input;
            }
            if (becameViewOnly) input?.ReleaseAll(true);
            capture?.UpdateOptions(options);
        }

        private void OnText(PacketReader reader)
        {
            var message = TextMsg.Read(reader);
            var input = InputTarget();
            if (input == null || string.IsNullOrEmpty(message.Text)) return;
            string text = message.Text;
            if (text.Length > MaxTextChars)
            {
                text = CutText(text, MaxTextChars);
                Notify(NoticeMsg.Warning, "Văn bản quá dài, máy kia chỉ gõ 100.000 ký tự đầu tiên");
            }
            input.EnqueueText(text);
        }

        private static bool IsCtrlAltDel(ushort[] keys)
        {
            bool ctrl = false;
            bool alt = false;
            bool del = false;
            foreach (var k in keys)
            {
                if (k == VirtualKey.Control || k == VirtualKey.LControl || k == VirtualKey.RControl) ctrl = true;
                else if (k == VirtualKey.Menu || k == VirtualKey.LMenu || k == VirtualKey.RMenu) alt = true;
                else if (k == VirtualKey.Delete || k == VirtualKey.Decimal) del = true;
            }
            return ctrl && alt && del;
        }

        private void OnKeyCombo(PacketReader reader)
        {
            var message = KeyComboMsg.Read(reader);
            var input = InputTarget();
            if (input == null || message.Keys == null || message.Keys.Length == 0) return;
            if (IsCtrlAltDel(message.Keys))
            {
                string failure = PostTool(tools =>
                {
                    if (!InputAllowed()) return;
                    if (tools.SendCtrlAltDel(out string error)) Notify(NoticeMsg.Info, "Đã gửi Ctrl+Alt+Del");
                    else Notify(NoticeMsg.Warning, error);
                });
                if (failure != null) Notify(NoticeMsg.Warning, failure == ToolsBusyText ? failure : HostSystemTools.CtrlAltDelUnavailableText);
                return;
            }
            input.EnqueueCombo(message.Keys);
        }

        private bool TakeChatToken()
        {
            long now = Clock.NowMs;
            if (_chatRefillMs != 0) _chatTokens = Math.Min(ChatBurst, _chatTokens + Math.Max(0, now - _chatRefillMs) * ChatPerSecond / 1000.0);
            _chatRefillMs = now;
            if (_chatTokens >= 1)
            {
                _chatTokens -= 1;
                _chatThrottled = false;
                return true;
            }
            if (!_chatThrottled)
            {
                _chatThrottled = true;
                Log.Warn("Phiên #" + _info.SessionId + ": máy điều khiển gửi tin nhắn quá nhanh, bỏ qua bớt tin nhắn");
                Notify(NoticeMsg.Warning, "Bạn gửi tin nhắn quá nhanh, một số tin nhắn đã bị bỏ qua");
            }
            return false;
        }

        private void OnChat(PacketReader reader)
        {
            var message = ChatMsg.Read(reader);
            if (!IsActive) return;
            string text = message.Text ?? "";
            if (text.Trim().Length == 0) return;
            if (!TakeChatToken()) return;
            text = CutText(text, MaxChatChars);
            long ticks = message.TimeUtcTicks;
            if (ticks <= DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay) ticks = DateTime.UtcNow.Ticks;
            var chat = new ChatMsg { Sender = Clean(message.Sender, 64, _info.ViewerName), Text = text, TimeUtcTicks = ticks };
            _engine.OnChatReceived(this, chat);
        }

        private bool ToolsAllowed() => IsActive && (_permissions & Perm.Tools) != 0;

        private string PostTool(Action<HostSystemTools> work)
        {
            HostWorker worker;
            HostSystemTools tools;
            lock (_sync)
            {
                if (Volatile.Read(ref _phase) != PhaseActive || IsEnded) return HostSystemTools.DeniedText;
                if (_toolsWorker == null)
                {
                    _tools = new HostSystemTools(_agent);
                    _toolsWorker = new HostWorker("RemoteDesk Tools #" + _info.SessionId, true, ThreadPriority.Normal);
                }
                worker = _toolsWorker;
                tools = _tools;
            }
            if (Interlocked.Increment(ref _toolsPending) > MaxPendingTools)
            {
                Interlocked.Decrement(ref _toolsPending);
                return ToolsBusyText;
            }
            bool posted = worker.Post(() =>
            {
                try
                {
                    if (!IsEnded) work(tools);
                }
                finally
                {
                    Interlocked.Decrement(ref _toolsPending);
                }
            });
            if (posted) return null;
            Interlocked.Decrement(ref _toolsPending);
            return HostSystemTools.DeniedText;
        }

        private string ToolsDenied() => ToolsAllowed() ? null : HostSystemTools.DeniedText;

        private static SysInfoResultMsg SysInfoError(int id, string error) => new SysInfoResultMsg { RequestId = id, Items = { new InfoItem("Lỗi", error) } };

        private void OnSysInfo(PacketReader reader)
        {
            var message = SysInfoMsg.Read(reader);
            int id = message.RequestId;
            string error = ToolsDenied() ?? PostTool(tools => Reply(ToolsAllowed() ? tools.BuildSysInfo(id) : SysInfoError(id, HostSystemTools.DeniedText)));
            if (error != null) Reply(SysInfoError(id, error));
        }

        private void OnProcList(PacketReader reader)
        {
            var message = ProcListMsg.Read(reader);
            int id = message.RequestId;
            string error = ToolsDenied() ?? PostTool(tools => Reply(ToolsAllowed() ? tools.ListProcesses(id) : new ProcListResultMsg { RequestId = id, Error = HostSystemTools.DeniedText }));
            if (error != null) Reply(new ProcListResultMsg { RequestId = id, Error = error });
        }

        private void OnProcKill(PacketReader reader)
        {
            var message = ProcKillMsg.Read(reader);
            int id = message.RequestId;
            int pid = message.Pid;
            string error = ToolsDenied() ?? PostTool(tools => Reply(ToolsAllowed() ? tools.KillProcess(id, pid) : ActionResultMsg.Fail(id, HostSystemTools.DeniedText)));
            if (error != null) Reply(ActionResultMsg.Fail(id, error));
        }

        private void OnRunCommand(PacketReader reader)
        {
            var message = RunCommandMsg.Read(reader);
            int id = message.RequestId;
            string file = message.FileName;
            string args = message.Arguments;
            string error = ToolsDenied() ?? PostTool(tools => Reply(ToolsAllowed() ? tools.RunCommand(id, file, args) : ActionResultMsg.Fail(id, HostSystemTools.DeniedText)));
            if (error != null) Reply(ActionResultMsg.Fail(id, error));
        }

        private bool SystemActionAllowed(byte action)
        {
            bool inputAction = action == SystemActionMsg.CtrlAltDel || action == SystemActionMsg.Lock;
            return IsActive && ((_permissions & Perm.Tools) != 0 || (inputAction && (_permissions & Perm.Control) != 0));
        }

        private void OnSystemAction(PacketReader reader)
        {
            var message = SystemActionMsg.Read(reader);
            int id = message.RequestId;
            byte action = message.Action;
            string error = !SystemActionAllowed(action) ? HostSystemTools.DeniedText : PostTool(tools =>
            {
                if (SystemActionAllowed(action)) tools.ExecuteSystemAction(id, action, Reply, text => Notify(NoticeMsg.Warning, text));
                else Reply(ActionResultMsg.Fail(id, HostSystemTools.DeniedText));
            });
            if (error != null) Reply(ActionResultMsg.Fail(id, error));
        }

        protected override void OnEnded(string reason)
        {
            bool wasActive;
            HostCaptureLoop capture;
            HostInputInjector input;
            ClipboardSync clipboard;
            FileServer files;
            HostWorker worker;
            lock (_sync)
            {
                wasActive = Volatile.Read(ref _phase) == PhaseActive;
                Volatile.Write(ref _phase, PhaseEnded);
                capture = _capture;
                _capture = null;
                input = _input;
                _input = null;
                clipboard = _clipboard;
                _clipboard = null;
                files = _files;
                _files = null;
                worker = _toolsWorker;
                _toolsWorker = null;
            }
            DisposeTimer(ref _requestTimer);
            DisposeTimer(ref _confirmTimer);
            try { input?.Dispose(); }
            catch (Exception ex) { Log.Error("Lỗi dừng bộ điều khiển", ex); }
            try { capture?.Stop(); }
            catch (Exception ex) { Log.Error("Lỗi dừng luồng chụp màn hình", ex); }
            try { files?.Dispose(); }
            catch (Exception ex) { Log.Error("Lỗi dừng dịch vụ truyền file", ex); }
            try { clipboard?.Dispose(); }
            catch (Exception ex) { Log.Error("Lỗi dừng đồng bộ clipboard", ex); }
            try { worker?.Stop(true, 500); }
            catch (Exception ex) { Log.Error("Lỗi dừng luồng công cụ", ex); }
            _screenMap = null;
            Log.Info("Phiên #" + _info.SessionId + (string.IsNullOrEmpty(_info.ViewerName) ? "" : " (" + _info.ViewerName + ")") + " kết thúc: " + reason);
            _engine.OnSessionEnded(this, reason, wasActive);
        }
    }
}
