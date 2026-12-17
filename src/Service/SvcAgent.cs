using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Threading.Timer;

namespace RemoteDesk
{
    public static class AgentHost
    {
        private const int ExitOk = 0;
        private const int ExitNotSystem = 1;
        private const int ExitStartupFailed = 2;
        private const int ExitAlreadyRunning = 3;
        private const int MutexWaitMs = 15000;
        private const int ForcedExitDelayMs = 20000;
        private const int MaxDisplayNameChars = 64;
        private const int MaxRelayServerChars = 300;

        private static readonly object StateLock = new object();
        private static readonly object ApplyLock = new object();
        private static ApplicationContext _context;
        private static HostEngine _engine;
        private static SvcAgentServer _server;
        private static AppConfig _config;
        private static int _sessionId;
        private static int _exitRequested;
        private static int _cleanedUp;
        private static int _forcedExitScheduled;

        public static int Run(string[] args)
        {
            ServiceBridge.MarkAgentProcess();
            _sessionId = SvcNative.CurrentSessionId;
            if (!SvcSecurity.IsLocalSystem())
            {
                Log.Error("Agent phải chạy dưới tài khoản SYSTEM, thoát");
                return ExitNotSystem;
            }
            bool directoriesSafe = SvcDirectoryGuard.PrepareMachineDirectories("agent");
            SvcNative.HardenDllSearch(true);
            Log.Info("Khởi động RemoteDesk agent " + ProtocolInfo.AppVersion + " trong phiên " + _sessionId + " (PID " + SvcNative.GetCurrentProcessId() + ")");
            if (!directoriesSafe)
            {
                Log.Error("Thư mục " + SvcPaths.MachineDir + " không an toàn, agent không chạy");
                return ExitStartupFailed;
            }
            try { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); }
            catch (Exception ex) { Log.Warn("Không đặt được chế độ xử lý lỗi giao diện: " + ex.Message); }
            Application.ThreadException += (s, e) => Log.Error("Lỗi trên luồng giao diện của agent", e.Exception);
            Mutex mutex = null;
            bool ownsMutex = false;
            int code = ExitStartupFailed;
            try
            {
                mutex = new Mutex(false, SvcPaths.AgentMutexPrefix + _sessionId.ToString(CultureInfo.InvariantCulture));
                try
                {
                    ownsMutex = mutex.WaitOne(MutexWaitMs);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
                if (!ownsMutex)
                {
                    Log.Warn("Một agent khác vẫn đang chạy trong phiên " + _sessionId + ", thoát");
                    code = ExitAlreadyRunning;
                    return code;
                }
                code = RunAgent(args);
                return code;
            }
            catch (Exception ex)
            {
                Log.Error("Agent gặp lỗi nghiêm trọng", ex);
                code = ExitStartupFailed;
                return code;
            }
            finally
            {
                Cleanup("Agent RemoteDesk đã dừng");
                if (mutex != null)
                {
                    if (ownsMutex)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
                Log.Info("Agent kết thúc với mã " + code);
                ScheduleForcedExit(code, 5000);
            }
        }

        private static int RunAgent(string[] args)
        {
            SvcNative.EnablePrivileges(SvcAgentLauncher.TcbPrivilege, SvcAgentLauncher.AssignPrimaryTokenPrivilege, SvcAgentLauncher.IncreaseQuotaPrivilege);
            var config = AppConfig.Load(SvcPaths.AgentIniPath, true);
            if (System.IO.File.Exists(SvcPaths.AgentIniPath)) SvcSecurity.SecurePrivateFile(SvcPaths.AgentIniPath);
            HostSettings settings = config.ToHostSettings();
            settings.AgentMode = true;
            Log.Info("Cấu hình agent: ID " + settings.Id + ", tên \"" + settings.DisplayName + "\", máy chủ trung gian \"" + settings.RelayServer + "\", kết nối trực tiếp " + (settings.DirectEnabled ? "cổng " + settings.DirectPort : "tắt") + ", mật khẩu cố định " + (settings.UseFixedPassword ? "bật" : "tắt"));

            using (var window = new SvcAgentWindow())
            {
                Ui.Init(window);
                DesktopSwitcher.Enabled = true;
                var context = new ApplicationContext();
                var engine = new HostEngine(settings);
                var server = new SvcAgentServer(engine, _sessionId, SvcPaths.AgentPipeName(_sessionId), SvcPipeFactory.AgentPipeSddl, true, ApplySettingsFromClient, RequestExit, AskWithMessageBox);
                lock (StateLock)
                {
                    _config = config;
                    _context = context;
                    _engine = engine;
                    _server = server;
                }
                engine.ConfirmHandler = server.AskConfirmation;
                engine.Start();
                server.Start();
                StartServiceWatch(args);
                Log.Info("Agent đã sẵn sàng: ID " + engine.Id + ", pipe \\\\.\\pipe\\" + SvcPaths.AgentPipeName(_sessionId));
                Application.Run(context);
            }
            return ExitOk;
        }

        internal static void RequestExit(string reason)
        {
            if (Interlocked.Exchange(ref _exitRequested, 1) != 0) return;
            Log.Info("Agent sẽ thoát: " + reason);
            ApplicationContext context;
            lock (StateLock) context = _context;
            Ui.Post(() =>
            {
                Cleanup(reason);
                context?.ExitThread();
            });
            ScheduleForcedExit(ExitOk, ForcedExitDelayMs);
        }

        internal static void OnEndSession()
        {
            Log.Info("Windows đang đăng xuất hoặc tắt máy, dừng agent");
            Cleanup("Máy kia đang đăng xuất hoặc tắt máy");
            RequestExit("Windows kết thúc phiên");
        }

        private static void Cleanup(string reason)
        {
            if (Interlocked.Exchange(ref _cleanedUp, 1) != 0) return;
            SvcAgentServer server;
            HostEngine engine;
            lock (StateLock)
            {
                server = _server;
                engine = _engine;
                _server = null;
                _engine = null;
            }
            if (server != null)
            {
                try { server.CancelConfirmations(); }
                catch (Exception ex) { Log.Error("Lỗi khi hủy các yêu cầu xác nhận", ex); }
            }
            if (engine != null)
            {
                try { engine.ConfirmHandler = null; } catch { }
                try { engine.Dispose(); }
                catch (Exception ex) { Log.Error("Lỗi khi dừng máy chủ điều khiển của agent", ex); }
            }
            if (server != null)
            {
                try
                {
                    server.WaitForQueuedMessages(500);
                    server.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi dừng pipe agent", ex);
                }
            }
            if (server != null || engine != null) Log.Info("Agent đã dừng các thành phần: " + reason);
        }

        private static void ScheduleForcedExit(int code, int delayMs)
        {
            if (Interlocked.Exchange(ref _forcedExitScheduled, 1) != 0) return;
            var t = new Thread(() =>
            {
                Thread.Sleep(delayMs);
                Log.Warn("Agent chưa thoát sau " + (delayMs / 1000) + " giây, buộc thoát");
                Environment.Exit(code);
            })
            { IsBackground = true, Name = "Buộc thoát agent" };
            t.Start();
        }

        private static void ApplySettingsFromClient(HostSettings incoming)
        {
            if (incoming == null) return;
            lock (ApplyLock)
            {
                HostEngine engine;
                AppConfig config;
                lock (StateLock)
                {
                    engine = _engine;
                    config = _config;
                }
                if (engine == null || config == null) return;
                HostSettings current = config.ToHostSettings();
                HostSettings merged = incoming.Clone();
                merged.AgentMode = true;
                merged.Id = IdGen.NormalizeId(merged.Id) ?? current.Id;
                merged.RelaySecret = KeepAgentRelaySecret(engine, current, merged.RelaySecret);
                merged.DisplayName = (merged.DisplayName ?? "").Trim();
                if (merged.DisplayName.Length > MaxDisplayNameChars) merged.DisplayName = SvcText.Clip(merged.DisplayName, MaxDisplayNameChars).Trim();
                if (merged.DisplayName.Length == 0) merged.DisplayName = current.DisplayName;
                merged.RelayServer = (merged.RelayServer ?? "").Trim();
                if (merged.RelayServer.Length > MaxRelayServerChars)
                {
                    Log.Warn("Địa chỉ máy chủ trung gian nhận từ ứng dụng quá dài, giữ địa chỉ hiện tại");
                    merged.RelayServer = current.RelayServer ?? "";
                }
                if (merged.UseFixedPassword && string.IsNullOrEmpty(merged.FixedPassword)) merged.FixedPassword = config.GetFixedPassword();
                if (merged.UseFixedPassword && string.IsNullOrEmpty(merged.FixedPassword)) merged.UseFixedPassword = false;
                if (merged.FixedPassword == null) merged.FixedPassword = "";
                if (merged.DirectPort <= 0 || merged.DirectPort > 65535) merged.DirectPort = current.DirectPort;
                if (merged.PasswordLength < 4 || merged.PasswordLength > 32) merged.PasswordLength = current.PasswordLength;
                config.ApplyHostSettings(merged);
                try
                {
                    config.Save();
                }
                catch (Exception ex)
                {
                    Log.Error("Không lưu được " + SvcPaths.AgentIniPath, ex);
                }
                engine.ApplySettings(merged);
                Log.Info("Agent đã áp dụng cấu hình mới: máy chủ trung gian \"" + merged.RelayServer + "\", kết nối trực tiếp " + (merged.DirectEnabled ? "cổng " + merged.DirectPort : "tắt") + ", mật khẩu cố định " + (merged.UseFixedPassword ? "bật" : "tắt") + ", hỏi xác nhận " + (merged.RequireConfirmation ? "bật" : "tắt"));
            }
        }

        private static string KeepAgentRelaySecret(HostEngine engine, HostSettings current, string offered)
        {
            string active = null;
            try { active = engine.Settings?.RelaySecret; }
            catch (Exception ex) { Log.Warn("Không đọc được khóa máy chủ trung gian đang dùng: " + ex.Message); }
            if (IsUsableSecret(active)) return active.Trim();
            if (IsUsableSecret(current.RelaySecret)) return current.RelaySecret.Trim();
            if (IsUsableSecret(offered)) return offered.Trim();
            return IdGen.RandomHex(16);
        }

        private static bool IsUsableSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return false;
            string text = secret.Trim();
            if (text.Length < 16 || text.Length > 64) return false;
            foreach (char c in text)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static bool AskWithMessageBox(IncomingRequest request, int timeoutSeconds)
        {
            string title = "RemoteDesk";
            string text = SvcText.DescribeRequest(request) + "\n\nBạn có cho phép không? (Tự động từ chối sau " + timeoutSeconds + " giây)";
            uint style = SvcNative.MessageBoxYesNo | SvcNative.MessageBoxIconQuestion | SvcNative.MessageBoxDefaultButton2 | SvcNative.MessageBoxTopMost | SvcNative.MessageBoxSetForeground;
            if (!SvcNative.WTSSendMessage(IntPtr.Zero, (uint)_sessionId, title, (uint)(title.Length * 2), text, (uint)(text.Length * 2), style, (uint)Math.Max(1, timeoutSeconds), out uint response, true))
            {
                Log.Warn("Không hiển thị được hộp thoại xác nhận trong phiên " + _sessionId + ": " + SvcNative.LastErrorText());
                return false;
            }
            bool allowed = response == SvcNative.DialogResultYes;
            Log.Info("Người dùng " + (allowed ? "đã cho phép" : "không cho phép") + " kết nối (mã phản hồi " + response + ")");
            return allowed;
        }

        private static void StartServiceWatch(string[] args)
        {
            int argumentPid = 0;
            if (args != null)
            {
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (string.Equals(args[i], "--svcpid", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out argumentPid);
                }
            }
            int pid = argumentPid;
            if (SvcNative.QueryService(ServiceHost.ServiceName, out bool installed, out uint state, out uint servicePid))
            {
                bool running = installed && (state == SvcNative.ServiceStateRunning || state == SvcNative.ServiceStateStartPending);
                if (!running && argumentPid > 0)
                {
                    RequestExit("Dịch vụ RemoteDesk không còn chạy");
                    return;
                }
                if (running)
                {
                    if (argumentPid > 0 && servicePid != 0 && servicePid != (uint)argumentPid)
                    {
                        RequestExit("Agent thuộc về một phiên bản dịch vụ cũ");
                        return;
                    }
                    if (pid <= 0) pid = (int)servicePid;
                }
            }
            if (pid <= 0)
            {
                Log.Warn("Không xác định được tiến trình dịch vụ RemoteDesk, agent chạy cho đến khi được yêu cầu dừng");
                return;
            }
            IntPtr handle = SvcNative.OpenProcess(SvcNative.Synchronize, false, (uint)pid);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == SvcNative.ErrorInvalidParameter)
                {
                    RequestExit("Dịch vụ RemoteDesk không còn chạy");
                    return;
                }
                Log.Warn("Không theo dõi được tiến trình dịch vụ PID " + pid + ": " + SvcNative.DescribeError(error));
                return;
            }
            var watcher = new Thread(() =>
            {
                IntPtr h = handle;
                try
                {
                    SvcNative.WaitForSingleObject(h, SvcNative.WaitInfinite);
                    RequestExit("Dịch vụ RemoteDesk đã dừng");
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi theo dõi tiến trình dịch vụ", ex);
                }
                finally
                {
                    SvcNative.CloseIfValid(ref h);
                }
            })
            { IsBackground = true, Name = "Theo dõi dịch vụ RemoteDesk" };
            watcher.Start();
            Log.Info("Agent theo dõi tiến trình dịch vụ PID " + pid);
        }
    }

    internal static class SvcText
    {
        public static string Clip(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0) return "";
            if (value.Length > maxChars)
            {
                int cut = maxChars;
                if (char.IsHighSurrogate(value[cut - 1])) cut--;
                value = value.Substring(0, cut);
            }
            char[] chars = null;
            for (int i = 0; i < value.Length; i++)
            {
                if (!char.IsControl(value[i])) continue;
                if (chars == null) chars = value.ToCharArray();
                chars[i] = ' ';
            }
            return chars == null ? value : new string(chars);
        }

        public static string DescribeRequest(IncomingRequest request)
        {
            if (request == null) return "Có người muốn kết nối tới máy tính của bạn.";
            string name = string.IsNullOrWhiteSpace(request.ViewerName) ? "Một người dùng" : request.ViewerName.Trim();
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(request.ViewerId)) details.Add("ID " + IdGen.FormatId(request.ViewerId));
            string via = !string.IsNullOrWhiteSpace(request.Via) ? request.Via : request.RemoteAddress;
            if (!string.IsNullOrWhiteSpace(via)) details.Add("qua " + via);
            string who = details.Count > 0 ? name + " (" + string.Join(", ", details) + ")" : name;
            return who + " " + DescribeIntent(request.Mode) + ".";
        }

        private static string DescribeIntent(ConnectMode mode)
        {
            switch (mode)
            {
                case ConnectMode.Control: return "muốn điều khiển máy tính của bạn";
                case ConnectMode.ViewOnly: return "muốn xem màn hình máy tính của bạn";
                case ConnectMode.FileTransfer: return "muốn truyền file với máy tính của bạn";
                case ConnectMode.Chat: return "muốn trò chuyện với bạn";
                default: return "muốn kết nối tới máy tính của bạn (" + ModeText.Describe(mode) + ")";
            }
        }
    }

    internal sealed class SvcAgentWindow : Form
    {
        private const int WindowMessageEndSession = 0x0016;
        private const int ExtendedStyleToolWindow = 0x00000080;
        private const int ExtendedStyleNoActivate = 0x08000000;

        public SvcAgentWindow()
        {
            Text = "RemoteDesk Agent";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= ExtendedStyleToolWindow | ExtendedStyleNoActivate;
                return parameters;
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WindowMessageEndSession && m.WParam != IntPtr.Zero)
            {
                try { AgentHost.OnEndSession(); }
                catch (Exception ex) { Log.Error("Lỗi khi kết thúc phiên", ex); }
            }
            base.WndProc(ref m);
        }
    }

    internal sealed class SvcAgentServer : IDisposable
    {
        private const int ConfirmBudgetMs = 57000;
        private const int MinFallbackSeconds = 5;
        private const int MaxEventClients = 16;
        private const int HelloTimeoutMs = 5000;
        private const int StateCoalesceMs = 30;
        private const int StatePeriodMs = 5000;
        private const int MaxHelloBytes = 16 * 1024;
        private const int MaxClientMessageBytes = 1024 * 1024;
        private const int MaxRoleChars = 32;
        private const int MaxUserNameChars = 128;
        private const int MaxReasonChars = 500;

        private sealed class Client
        {
            public SvcPipePeer Peer;
            public string Role = "";
            public bool Privileged;
            public uint SessionId;
            public uint ProcessId;
            public string UserName = "";
            public bool ReceivesEvents => Role == SvcMsg.RoleGui;
            public string Describe() => "PID " + ProcessId + ", phiên " + SessionId + ", " + (string.IsNullOrEmpty(UserName) ? "?" : UserName) + ", vai trò " + Role + (Privileged ? ", quản trị" : "");
        }

        private sealed class PendingConfirm
        {
            public long Token;
            public readonly HashSet<Client> Waiting = new HashSet<Client>();
            public bool Decided;
            public bool Allowed;
        }

        private readonly IHostController _engine;
        private readonly int _sessionId;
        private readonly bool _requireSameSession;
        private readonly SvcPipeListener _listener;
        private readonly Action<HostSettings> _applySettings;
        private readonly Action<string> _exitRequested;
        private readonly Func<IncomingRequest, int, bool> _fallbackConfirm;
        private readonly List<Client> _clients = new List<Client>();
        private readonly Dictionary<long, PendingConfirm> _pending = new Dictionary<long, PendingConfirm>();
        private readonly object _lock = new object();
        private readonly object _sendOrderLock = new object();
        private readonly AutoResetEvent _stateSignal = new AutoResetEvent(false);
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
        private Thread _statePump;
        private long _nextToken;
        private volatile bool _disposed;
        private volatile bool _confirmationsCancelled;
        private int _started;

        public SvcAgentServer(IHostController engine, int sessionId, string pipeName, string sddl, bool requireSameSession, Action<HostSettings> applySettings, Action<string> exitRequested, Func<IncomingRequest, int, bool> fallbackConfirm)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _sessionId = sessionId;
            _requireSameSession = requireSameSession;
            _applySettings = applySettings;
            _exitRequested = exitRequested;
            _fallbackConfirm = fallbackConfirm;
            _listener = new SvcPipeListener(pipeName, sddl, Serve);
        }

        public bool IsListening => _listener.IsListening;

        public int ClientCount
        {
            get
            {
                lock (_lock) return _clients.Count(c => c.ReceivesEvents);
            }
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            _engine.StateChanged += OnEngineStateChanged;
            _engine.SessionStarted += OnEngineSessionStarted;
            _engine.SessionEnded += OnEngineSessionEnded;
            _engine.ChatReceived += OnEngineChat;
            _statePump = new Thread(StatePumpLoop) { IsBackground = true, Name = "Agent trạng thái" };
            _statePump.Start();
            _listener.Start();
        }

        public void CancelConfirmations()
        {
            _confirmationsCancelled = true;
            List<PendingConfirm> pending;
            lock (_lock) pending = _pending.Values.ToList();
            foreach (var p in pending)
            {
                lock (p) Monitor.PulseAll(p);
            }
        }

        public void WaitForQueuedMessages(int timeoutMs)
        {
            long deadline = Clock.NowMs + timeoutMs;
            while (Clock.NowMs < deadline)
            {
                bool idle;
                lock (_lock) idle = _clients.All(c => !c.Peer.IsOpen || c.Peer.QueuedCount == 0);
                if (idle) return;
                Thread.Sleep(20);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _engine.StateChanged -= OnEngineStateChanged;
                _engine.SessionStarted -= OnEngineSessionStarted;
                _engine.SessionEnded -= OnEngineSessionEnded;
                _engine.ChatReceived -= OnEngineChat;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gỡ được sự kiện của máy chủ điều khiển: " + ex.Message);
            }
            try { _stopEvent.Set(); } catch (ObjectDisposedException) { }
            _listener.Stop();
            List<Client> clients;
            List<PendingConfirm> pending;
            lock (_lock)
            {
                clients = _clients.ToList();
                _clients.Clear();
                pending = _pending.Values.ToList();
            }
            foreach (var client in clients) client.Peer.Close();
            foreach (var p in pending)
            {
                lock (p) Monitor.PulseAll(p);
            }
            var pump = _statePump;
            if (pump != null && pump != Thread.CurrentThread) pump.Join(1000);
        }

        public bool AskConfirmation(IncomingRequest request)
        {
            if (request == null || _disposed || _confirmationsCancelled) return false;
            long started = Clock.NowMs;
            Log.Info("Yêu cầu xác nhận kết nối: " + SvcText.DescribeRequest(request));
            List<Client> targets;
            lock (_lock) targets = _clients.Where(c => c.ReceivesEvents && c.Peer.IsOpen).ToList();
            if (targets.Count > 0)
            {
                var pending = new PendingConfirm { Token = Interlocked.Increment(ref _nextToken) };
                byte[] frame = SvcPipeIO.Frame(SvcMsg.ConfirmRequest, w =>
                {
                    w.WriteLong(pending.Token);
                    request.Write(w);
                });
                lock (pending)
                {
                    foreach (var client in targets) pending.Waiting.Add(client);
                }
                lock (_lock) _pending[pending.Token] = pending;
                foreach (var client in targets)
                {
                    if (!client.Peer.Send(frame))
                    {
                        lock (pending)
                        {
                            pending.Waiting.Remove(client);
                            Monitor.PulseAll(pending);
                        }
                    }
                }
                bool decided;
                bool allowed;
                bool timedOut;
                try
                {
                    long deadline = started + ConfirmBudgetMs;
                    lock (pending)
                    {
                        while (!pending.Decided && pending.Waiting.Count > 0 && !_disposed && !_confirmationsCancelled)
                        {
                            long left = deadline - Clock.NowMs;
                            if (left <= 0) break;
                            Monitor.Wait(pending, (int)Math.Min(left, int.MaxValue));
                        }
                        decided = pending.Decided;
                        allowed = pending.Allowed;
                        timedOut = !decided && pending.Waiting.Count > 0;
                    }
                }
                finally
                {
                    lock (_lock) _pending.Remove(pending.Token);
                }
                if (decided)
                {
                    Log.Info("Ứng dụng RemoteDesk " + (allowed ? "đã cho phép" : "đã từ chối") + " kết nối");
                    return allowed;
                }
                if (timedOut || _disposed || _confirmationsCancelled)
                {
                    Log.Info("Hết thời gian chờ xác nhận, từ chối kết nối");
                    return false;
                }
            }
            int remainingSeconds = (int)((ConfirmBudgetMs - (Clock.NowMs - started)) / 1000);
            if (remainingSeconds < MinFallbackSeconds || _disposed || _confirmationsCancelled || _fallbackConfirm == null) return false;
            try
            {
                return _fallbackConfirm(request, remainingSeconds);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi khi hỏi xác nhận kết nối", ex);
                return false;
            }
        }

        private void Serve(NamedPipeServerStream pipe)
        {
            IntPtr handle = pipe.SafePipeHandle.DangerousGetHandle();
            if (!SvcNative.GetNamedPipeClientSessionId(handle, out uint clientSession)) clientSession = SvcNative.InvalidSessionId;
            if (!SvcNative.GetNamedPipeClientProcessId(handle, out uint clientPid)) clientPid = 0;
            var peer = new SvcPipePeer(pipe, "Agent pipe PID " + clientPid);
            Client client = null;
            try
            {
                SvcHello hello;
                using (new Timer(_ => peer.Close(), null, HelloTimeoutMs, Timeout.Infinite))
                {
                    if (!SvcPipeIO.TryRead(pipe, MaxHelloBytes, out byte firstType, out PacketReader firstBody)) return;
                    if (firstType != SvcMsg.Hello)
                    {
                        Log.Warn("Ứng dụng PID " + clientPid + " không gửi lời chào hợp lệ, đóng kết nối");
                        return;
                    }
                    hello = SvcHello.Read(firstBody);
                }
                bool privileged = IsPrivilegedClient(pipe);
                client = new Client
                {
                    Peer = peer,
                    Role = SvcText.Clip(hello.Role, MaxRoleChars),
                    Privileged = privileged,
                    SessionId = clientSession,
                    ProcessId = clientPid,
                    UserName = SvcText.Clip(hello.UserName, MaxUserNameChars)
                };
                if (hello.Version != SvcMsg.ProtocolVersion)
                    Log.Warn("Ứng dụng dùng giao thức nội bộ phiên bản " + hello.Version + ", agent dùng " + SvcMsg.ProtocolVersion + " (" + client.Describe() + ")");
                if (_requireSameSession && clientSession != (uint)_sessionId && !privileged)
                {
                    Log.Warn("Từ chối ứng dụng từ phiên khác: " + client.Describe());
                    RefuseDirect(pipe, "Ứng dụng RemoteDesk này thuộc phiên người dùng khác, không được điều khiển agent của phiên " + _sessionId);
                    client = null;
                    return;
                }
                lock (_sendOrderLock)
                {
                    lock (_lock)
                    {
                        if (_disposed)
                        {
                            client = null;
                            return;
                        }
                        if (client.ReceivesEvents && _clients.Count(c => c.ReceivesEvents) >= MaxEventClients)
                        {
                            Log.Warn("Quá nhiều ứng dụng kết nối tới agent, từ chối " + client.Describe());
                            client = null;
                        }
                        else
                        {
                            _clients.Add(client);
                        }
                    }
                    if (client != null && client.ReceivesEvents) client.Peer.Send(BuildStateFrameSafe());
                }
                if (client == null)
                {
                    RefuseDirect(pipe, "Có quá nhiều ứng dụng RemoteDesk đang kết nối tới agent");
                    return;
                }
                Log.Info("Ứng dụng đã kết nối tới agent: " + client.Describe());
                while (peer.IsOpen && !_disposed)
                {
                    if (!SvcPipeIO.TryRead(pipe, MaxClientMessageBytes, out byte type, out PacketReader body)) break;
                    HandleMessage(client, type, body);
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && peer.IsOpen) Log.Warn("Kết nối pipe agent (PID " + clientPid + ") bị lỗi: " + ex.Message);
            }
            finally
            {
                peer.Close();
                if (client != null)
                {
                    lock (_lock) _clients.Remove(client);
                    ReleaseClientFromPending(client);
                    Log.Info("Ứng dụng đã ngắt kết nối khỏi agent: " + client.Describe());
                }
            }
        }

        private void HandleMessage(Client client, byte type, PacketReader body)
        {
            try
            {
                switch (type)
                {
                    case SvcMsg.Hello:
                    case SvcMsg.GetState:
                        lock (_sendOrderLock) client.Peer.Send(BuildStateFrameSafe());
                        break;
                    case SvcMsg.RegeneratePassword:
                        _engine.RegeneratePassword();
                        Log.Info("Đổi mật khẩu tạm theo yêu cầu của " + client.Describe());
                        RequestStateBroadcast();
                        break;
                    case SvcMsg.DisconnectSession:
                        {
                            int id = body.ReadInt();
                            string reason = SvcText.Clip(body.ReadString(), MaxReasonChars).Trim();
                            _engine.DisconnectSession(id, string.IsNullOrEmpty(reason) ? "Người dùng máy kia đã ngắt kết nối" : reason);
                            RequestStateBroadcast();
                            break;
                        }
                    case SvcMsg.DisconnectAll:
                        {
                            string reason = SvcText.Clip(body.ReadString(), MaxReasonChars).Trim();
                            _engine.DisconnectAll(string.IsNullOrEmpty(reason) ? "Người dùng máy kia đã ngắt kết nối" : reason);
                            RequestStateBroadcast();
                            break;
                        }
                    case SvcMsg.SetControlAllowed:
                        {
                            int id = body.ReadInt();
                            bool allowed = body.ReadBool();
                            _engine.SetControlAllowed(id, allowed);
                            RequestStateBroadcast();
                            break;
                        }
                    case SvcMsg.SendChat:
                        {
                            int id = body.ReadInt();
                            string text = body.ReadString();
                            if (!string.IsNullOrEmpty(text)) _engine.SendChat(id, text);
                            break;
                        }
                    case SvcMsg.ApplySettings:
                        {
                            HostSettings settings = HostSettings.Read(body);
                            Log.Info("Nhận cấu hình mới từ " + client.Describe());
                            _applySettings?.Invoke(settings);
                            RequestStateBroadcast();
                            break;
                        }
                    case SvcMsg.ConfirmReply:
                        {
                            long token = body.ReadLong();
                            bool allow = body.ReadBool();
                            bool handled = body.Remaining <= 0 || body.ReadBool();
                            CompleteConfirm(client, token, allow, handled);
                            break;
                        }
                    case SvcMsg.Exit:
                        {
                            string reason = body.Remaining > 0 ? SvcText.Clip(body.ReadString(), MaxReasonChars) : null;
                            if (client.Privileged)
                                _exitRequested?.Invoke(string.IsNullOrEmpty(reason) ? "Có yêu cầu dừng agent" : reason);
                            else
                                Log.Warn("Từ chối lệnh dừng agent từ ứng dụng không có quyền quản trị: " + client.Describe());
                            break;
                        }
                    default:
                        Log.Warn("Agent nhận thông điệp không xác định 0x" + type.ToString("X2") + " từ " + client.Describe());
                        break;
                }
            }
            catch (ProtocolException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý lệnh 0x" + type.ToString("X2") + " từ " + client.Describe(), ex);
            }
        }

        private void CompleteConfirm(Client client, long token, bool allow, bool handled)
        {
            PendingConfirm pending;
            lock (_lock) _pending.TryGetValue(token, out pending);
            if (pending == null) return;
            lock (pending)
            {
                if (pending.Decided || !pending.Waiting.Contains(client)) return;
                if (handled)
                {
                    pending.Decided = true;
                    pending.Allowed = allow;
                }
                else
                {
                    pending.Waiting.Remove(client);
                }
                Monitor.PulseAll(pending);
            }
        }

        private void ReleaseClientFromPending(Client client)
        {
            List<PendingConfirm> pending;
            lock (_lock) pending = _pending.Values.ToList();
            foreach (var p in pending)
            {
                lock (p)
                {
                    if (p.Waiting.Remove(client)) Monitor.PulseAll(p);
                }
            }
        }

        private static void RefuseDirect(NamedPipeServerStream pipe, string message)
        {
            using (new Timer(_ => { try { pipe.Dispose(); } catch { } }, null, 2000, Timeout.Infinite))
            {
                try
                {
                    byte[] frame = SvcPipeIO.Frame(SvcMsg.Refused, w => w.WriteString(message));
                    pipe.Write(frame, 0, frame.Length);
                    pipe.WaitForPipeDrain();
                }
                catch (Exception ex)
                {
                    Log.Warn("Không gửi được thông báo từ chối: " + ex.Message);
                }
            }
        }

        private static bool IsPrivilegedClient(NamedPipeServerStream pipe)
        {
            bool privileged = false;
            try
            {
                pipe.RunAsClient(() =>
                {
                    if (!SvcNative.OpenThreadToken(SvcNative.GetCurrentThread(), SvcNative.TokenQuery, true, out IntPtr token)) return;
                    try
                    {
                        using (var identity = new WindowsIdentity(token))
                        {
                            privileged = identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                        }
                    }
                    finally
                    {
                        SvcNative.CloseHandle(token);
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được quyền của ứng dụng kết nối tới agent: " + ex.Message);
            }
            return privileged;
        }

        private void OnEngineStateChanged()
        {
            RequestStateBroadcast();
        }

        private void OnEngineSessionStarted(HostSessionInfo info)
        {
            try
            {
                var snapshot = info ?? new HostSessionInfo();
                Broadcast(SvcPipeIO.Frame(SvcMsg.SessionStarted, w => snapshot.Write(w)));
                RequestStateBroadcast();
            }
            catch (Exception ex)
            {
                Log.Error("Không chuyển được sự kiện bắt đầu phiên tới giao diện", ex);
            }
        }

        private void OnEngineSessionEnded(HostSessionInfo info, string reason)
        {
            try
            {
                var snapshot = info ?? new HostSessionInfo();
                Broadcast(SvcPipeIO.Frame(SvcMsg.SessionEnded, w =>
                {
                    snapshot.Write(w);
                    w.WriteString(reason ?? "");
                }));
                RequestStateBroadcast();
            }
            catch (Exception ex)
            {
                Log.Error("Không chuyển được sự kiện kết thúc phiên tới giao diện", ex);
            }
        }

        private void OnEngineChat(HostSessionInfo info, ChatMsg message)
        {
            if (message == null) return;
            try
            {
                var snapshot = info ?? new HostSessionInfo();
                Broadcast(SvcPipeIO.Frame(SvcMsg.Chat, w =>
                {
                    snapshot.Write(w);
                    message.Write(w);
                }));
            }
            catch (Exception ex)
            {
                Log.Error("Không chuyển được tin nhắn chat tới giao diện", ex);
            }
        }

        private void RequestStateBroadcast()
        {
            if (_disposed) return;
            try { _stateSignal.Set(); }
            catch (ObjectDisposedException) { }
        }

        private void Broadcast(byte[] frame)
        {
            if (frame == null) return;
            lock (_sendOrderLock)
            {
                List<Client> targets;
                lock (_lock) targets = _clients.Where(c => c.ReceivesEvents).ToList();
                foreach (var client in targets) client.Peer.Send(frame);
            }
        }

        private void StatePumpLoop()
        {
            var handles = new WaitHandle[] { _stopEvent, _stateSignal };
            while (!_disposed)
            {
                int index = WaitHandle.WaitAny(handles, StatePeriodMs);
                if (index == 0 || _disposed) break;
                if (index == 1 && _stopEvent.WaitOne(StateCoalesceMs)) break;
                try
                {
                    lock (_sendOrderLock)
                    {
                        bool any;
                        lock (_lock) any = _clients.Any(c => c.ReceivesEvents);
                        if (any) Broadcast(BuildStateFrame());
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Không gửi được trạng thái agent tới giao diện", ex);
                }
            }
        }

        private byte[] BuildStateFrameSafe()
        {
            try
            {
                return BuildStateFrame();
            }
            catch (Exception ex)
            {
                Log.Error("Không tạo được trạng thái agent", ex);
                return null;
            }
        }

        private byte[] BuildStateFrame()
        {
            string id = _engine.Id ?? "";
            string password = _engine.Password ?? "";
            bool fixedActive = _engine.FixedPasswordActive;
            HostNetState netState = _engine.NetState;
            string status = _engine.StatusText ?? "";
            HostSettings settings = (_engine.Settings ?? new HostSettings()).Clone();
            settings.FixedPassword = "";
            settings.RelaySecret = "";
            List<HostSessionInfo> sessions = SnapshotSessions();
            return SvcPipeIO.Frame(SvcMsg.State, w =>
            {
                w.WriteString(id).WriteString(password).WriteBool(fixedActive).WriteByte((byte)netState).WriteString(status);
                settings.Write(w);
                w.WriteInt(sessions.Count);
                foreach (var session in sessions) session.Write(w);
            });
        }

        private List<HostSessionInfo> SnapshotSessions()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var list = _engine.Sessions;
                    if (list == null) return new List<HostSessionInfo>();
                    var copy = new List<HostSessionInfo>(list.Count);
                    foreach (var s in list)
                    {
                        if (s != null) copy.Add(s.Clone());
                    }
                    return copy;
                }
                catch (InvalidOperationException)
                {
                }
            }
            return new List<HostSessionInfo>();
        }
    }
}
