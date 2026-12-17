using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class SvcWindowsService : ServiceBase
    {
        private SvcSupervisor _supervisor;
        private SvcSasServer _sasServer;
        private int _stopped;

        public SvcWindowsService()
        {
            ServiceName = ServiceHost.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            CanPauseAndContinue = false;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            if (!SvcDirectoryGuard.PrepareMachineDirectories("service"))
            {
                Log.Error("Không khởi động dịch vụ RemoteDesk vì thư mục " + SvcPaths.MachineDir + " không an toàn");
                throw new InvalidOperationException("Thư mục " + SvcPaths.MachineDir + " không an toàn");
            }
            SvcNative.HardenDllSearch(true);
            try
            {
                string exe = SvcPaths.CurrentExe;
                Log.Info("Dịch vụ RemoteDesk " + ProtocolInfo.AppVersion + " đang khởi động (PID " + SvcNative.GetCurrentProcessId() + ", " + exe + ")");
                if (!SvcPaths.SamePath(exe, SvcPaths.InstalledExe))
                    Log.Warn("Dịch vụ không chạy từ thư mục cài đặt chuẩn " + SvcPaths.InstalledExe);
                SvcNative.EnablePrivileges(SvcAgentLauncher.TcbPrivilege, SvcAgentLauncher.AssignPrimaryTokenPrivilege, SvcAgentLauncher.IncreaseQuotaPrivilege);
                SvcSystemPolicy.EnsureSoftwareSas();
                _sasServer = new SvcSasServer();
                _sasServer.Start();
                _supervisor = new SvcSupervisor(exe, (int)SvcNative.GetCurrentProcessId());
                _supervisor.Start();
                Log.Info("Dịch vụ RemoteDesk đã khởi động");
            }
            catch (Exception ex)
            {
                Log.Error("Không khởi động được dịch vụ RemoteDesk", ex);
                throw;
            }
        }

        protected override void OnStop()
        {
            Shutdown("Dịch vụ RemoteDesk đã dừng");
        }

        protected override void OnShutdown()
        {
            Shutdown("Máy tính đang tắt");
            base.OnShutdown();
        }

        protected override void OnSessionChange(SessionChangeDescription changeDescription)
        {
            try
            {
                Log.Info("Sự kiện phiên " + changeDescription.SessionId + ": " + changeDescription.Reason);
                _supervisor?.Wake();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý sự kiện phiên", ex);
            }
        }

        private void Shutdown(string reason)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            Log.Info("Dịch vụ RemoteDesk đang dừng: " + reason);
            try { RequestAdditionalTime(20000); }
            catch (Exception) { }
            try { _supervisor?.Stop(reason); }
            catch (Exception ex) { Log.Error("Lỗi khi dừng các agent", ex); }
            try { _sasServer?.Stop(); }
            catch (Exception ex) { Log.Error("Lỗi khi dừng pipe dịch vụ", ex); }
            Log.Info("Dịch vụ RemoteDesk đã dừng hẳn");
        }
    }

    internal sealed class SvcSupervisor
    {
        private sealed class AgentProcess
        {
            public int SessionId;
            public IntPtr Handle;
            public int ProcessId;
            public long StartedMs;
        }

        private const int CheckIntervalMs = 2000;
        private const int GracefulStopMs = 4000;
        private const int StableRunMs = 60000;
        private static readonly int[] RestartDelaysMs = { 2000, 5000, 10000, 30000, 60000 };

        private readonly Dictionary<int, AgentProcess> _agents = new Dictionary<int, AgentProcess>();
        private readonly Dictionary<int, int> _failureCounts = new Dictionary<int, int>();
        private readonly Dictionary<int, long> _nextLaunchMs = new Dictionary<int, long>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly object _lock = new object();
        private readonly string _exePath;
        private readonly int _servicePid;
        private Thread _thread;
        private uint _lastConsoleSession = SvcNative.InvalidSessionId;

        public SvcSupervisor(string exePath, int servicePid)
        {
            _exePath = exePath;
            _servicePid = servicePid;
        }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Giám sát agent RemoteDesk" };
            _thread.Start();
        }

        public void Wake()
        {
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        public void Stop(string reason)
        {
            _stop.Set();
            var t = _thread;
            if (t != null && t != Thread.CurrentThread && !t.Join(10000)) Log.Warn("Luồng giám sát agent không dừng kịp");
            List<AgentProcess> agents;
            lock (_lock)
            {
                agents = _agents.Values.ToList();
                _agents.Clear();
            }
            StopAgents(agents, GracefulStopMs, reason);
        }

        private void Loop()
        {
            Log.Info("Bắt đầu giám sát phiên console");
            var handles = new WaitHandle[] { _stop, _wake };
            while (true)
            {
                try
                {
                    CheckOnce();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi giám sát agent", ex);
                }
                if (WaitHandle.WaitAny(handles, CheckIntervalMs) == 0) break;
            }
            Log.Info("Đã dừng giám sát phiên console");
        }

        private void CheckOnce()
        {
            lock (_lock)
            {
                if (_stop.WaitOne(0)) return;
                uint console = SvcNative.WTSGetActiveConsoleSessionId();
                bool consoleValid = console != SvcNative.InvalidSessionId && console != 0;
                if (console != _lastConsoleSession)
                {
                    Log.Info("Phiên console hiện tại: " + (console == SvcNative.InvalidSessionId ? "không có" : console.ToString(CultureInfo.InvariantCulture)));
                    _lastConsoleSession = console;
                }
                long now = Clock.NowMs;
                foreach (var agent in _agents.Values.ToList())
                {
                    if (!SvcNative.IsProcessAlive(agent.Handle))
                    {
                        string code = SvcNative.GetExitCodeProcess(agent.Handle, out uint exitCode) ? exitCode.ToString(CultureInfo.InvariantCulture) : "?";
                        long ranMs = now - agent.StartedMs;
                        Log.Warn("Agent của phiên " + agent.SessionId + " (PID " + agent.ProcessId + ") đã thoát với mã " + code + " sau " + (ranMs / 1000) + " giây");
                        SvcNative.CloseIfValid(ref agent.Handle);
                        _agents.Remove(agent.SessionId);
                        RegisterFailure(agent.SessionId, ranMs >= StableRunMs, now);
                        continue;
                    }
                    if (consoleValid && agent.SessionId != (int)console)
                    {
                        Log.Info("Phiên " + agent.SessionId + " không còn hiển thị trên màn hình chính, dừng agent PID " + agent.ProcessId);
                        _agents.Remove(agent.SessionId);
                        _failureCounts.Remove(agent.SessionId);
                        _nextLaunchMs.Remove(agent.SessionId);
                        StopAgents(new List<AgentProcess> { agent }, GracefulStopMs, "Máy kia đã chuyển sang phiên người dùng khác");
                    }
                }
                if (!consoleValid) return;
                int session = (int)console;
                if (_agents.ContainsKey(session)) return;
                if (_nextLaunchMs.TryGetValue(session, out long next) && now < next) return;
                string arguments = "--agent --svcpid " + _servicePid.ToString(CultureInfo.InvariantCulture);
                if (SvcAgentLauncher.LaunchInSession(session, _exePath, arguments, out IntPtr handle, out int pid, out string error))
                {
                    _agents[session] = new AgentProcess { SessionId = session, Handle = handle, ProcessId = pid, StartedMs = now };
                    Log.Info("Đã khởi chạy agent cho phiên " + session + " (PID " + pid + ")");
                }
                else
                {
                    Log.Error("Không khởi chạy được agent cho phiên " + session + ": " + error);
                    RegisterFailure(session, false, now);
                }
            }
        }

        private void RegisterFailure(int session, bool ranStably, long now)
        {
            int failures = ranStably ? 1 : (_failureCounts.TryGetValue(session, out int previous) ? previous + 1 : 1);
            _failureCounts[session] = failures;
            int delay = RestartDelaysMs[Math.Min(failures, RestartDelaysMs.Length) - 1];
            _nextLaunchMs[session] = now + delay;
            Log.Info("Sẽ khởi chạy lại agent cho phiên " + session + " sau " + (delay / 1000) + " giây");
        }

        private static void StopAgents(List<AgentProcess> agents, int gracefulMs, string reason)
        {
            if (agents.Count == 0) return;
            foreach (var agent in agents)
            {
                if (SvcNative.IsProcessAlive(agent.Handle)) SvcAgentControl.RequestExit(agent.SessionId, reason);
            }
            long deadline = Clock.NowMs + gracefulMs;
            foreach (var agent in agents)
            {
                long left = Math.Max(0, deadline - Clock.NowMs);
                if (agent.Handle != IntPtr.Zero && SvcNative.WaitForSingleObject(agent.Handle, (uint)left) != SvcNative.WaitObject0)
                {
                    Log.Warn("Agent PID " + agent.ProcessId + " không tự thoát, buộc dừng");
                    if (!SvcNative.TerminateProcess(agent.Handle, 1))
                        Log.Error("Không buộc dừng được agent PID " + agent.ProcessId + ": " + SvcNative.LastErrorText());
                    else
                        SvcNative.WaitForSingleObject(agent.Handle, 3000);
                }
                else
                {
                    Log.Info("Agent PID " + agent.ProcessId + " đã thoát");
                }
                SvcNative.CloseIfValid(ref agent.Handle);
            }
        }
    }

    internal static class SvcAgentLauncher
    {
        public const string TcbPrivilege = "SeTcbPrivilege";
        public const string AssignPrimaryTokenPrivilege = "SeAssignPrimaryTokenPrivilege";
        public const string IncreaseQuotaPrivilege = "SeIncreaseQuotaPrivilege";
        public const string InteractiveDesktop = @"winsta0\default";

        public static bool LaunchInSession(int sessionId, string exePath, string arguments, out IntPtr processHandle, out int processId, out string error)
        {
            processHandle = IntPtr.Zero;
            processId = 0;
            error = null;
            IntPtr selfToken = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            IntPtr desktop = IntPtr.Zero;
            try
            {
                if (!File.Exists(exePath))
                {
                    error = "Không tìm thấy " + exePath;
                    return false;
                }
                if (!SvcNative.OpenProcessToken(SvcNative.GetCurrentProcess(), SvcNative.TokenAllAccess, out selfToken))
                {
                    error = "OpenProcessToken: " + SvcNative.LastErrorText();
                    return false;
                }
                if (!SvcNative.DuplicateTokenEx(selfToken, SvcNative.TokenAllAccess, IntPtr.Zero, SvcNative.SecurityImpersonation, SvcNative.TokenTypePrimary, out token))
                {
                    error = "DuplicateTokenEx: " + SvcNative.LastErrorText();
                    return false;
                }
                uint session = (uint)sessionId;
                if (!SvcNative.SetTokenInformation(token, SvcNative.TokenInformationSessionId, ref session, sizeof(uint)))
                {
                    error = "SetTokenInformation(TokenSessionId): " + SvcNative.LastErrorText();
                    return false;
                }
                if (!SvcNative.CreateEnvironmentBlock(out environment, token, false))
                {
                    Log.Warn("CreateEnvironmentBlock cho agent thất bại, dùng môi trường của dịch vụ: " + SvcNative.LastErrorText());
                    environment = IntPtr.Zero;
                }
                desktop = Marshal.StringToHGlobalUni(InteractiveDesktop);
                var startup = new SvcNative.StartupInfo
                {
                    Size = Marshal.SizeOf(typeof(SvcNative.StartupInfo)),
                    Desktop = desktop
                };
                string line = "\"" + exePath + "\" " + arguments;
                var commandLine = new StringBuilder(line, line.Length + 16);
                uint flags = SvcNative.CreateNoWindow | SvcNative.CreateUnicodeEnvironment;
                if (!SvcNative.CreateProcessAsUser(token, exePath, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, environment, Path.GetDirectoryName(exePath), ref startup, out SvcNative.ProcessInformation info))
                {
                    error = "CreateProcessAsUser: " + SvcNative.LastErrorText();
                    return false;
                }
                SvcNative.CloseIfValid(ref info.Thread);
                processHandle = info.Process;
                processId = info.ProcessId;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Lỗi khi khởi chạy agent cho phiên " + sessionId, ex);
                return false;
            }
            finally
            {
                if (environment != IntPtr.Zero) SvcNative.DestroyEnvironmentBlock(environment);
                if (desktop != IntPtr.Zero) Marshal.FreeHGlobal(desktop);
                SvcNative.CloseIfValid(ref token);
                SvcNative.CloseIfValid(ref selfToken);
            }
        }
    }

    internal static class SvcAgentControl
    {
        public static bool RequestExit(int sessionId, string reason)
        {
            string pipeName = SvcPaths.AgentPipeName(sessionId);
            var pipe = SvcPipeClient.Connect(pipeName, 1500, true, out string error);
            if (pipe == null)
            {
                Log.Warn("Không gửi được lệnh dừng tới agent phiên " + sessionId + ": " + error);
                return false;
            }
            Timer watchdog = null;
            try
            {
                watchdog = new Timer(_ => { try { pipe.Dispose(); } catch { } }, null, 2000, Timeout.Infinite);
                byte[] hello = SvcPipeIO.Frame(SvcMsg.Hello, w => SvcHello.ForCurrentProcess(SvcMsg.RoleService).Write(w));
                byte[] exit = SvcPipeIO.Frame(SvcMsg.Exit, w => w.WriteString(reason ?? ""));
                pipe.Write(hello, 0, hello.Length);
                pipe.Write(exit, 0, exit.Length);
                pipe.WaitForPipeDrain();
                Log.Info("Đã yêu cầu agent phiên " + sessionId + " dừng");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Lỗi khi yêu cầu agent phiên " + sessionId + " dừng: " + ex.Message);
                return false;
            }
            finally
            {
                if (watchdog != null)
                {
                    try { watchdog.Dispose(); } catch { }
                }
                try { pipe.Dispose(); } catch { }
            }
        }
    }

    internal sealed class SvcSasServer
    {
        private const int RequestTimeoutMs = 10000;
        private const int MinIntervalMs = 1000;
        private readonly SvcPipeListener _listener;
        private readonly object _sasLock = new object();
        private long _lastSasMs = -MinIntervalMs;

        public SvcSasServer()
        {
            _listener = new SvcPipeListener(SvcPaths.ServicePipeName, SvcPipeFactory.ServicePipeSddl, Serve);
        }

        public void Start()
        {
            _listener.Start();
            Log.Info("Pipe dịch vụ \\\\.\\pipe\\" + SvcPaths.ServicePipeName + " đã sẵn sàng");
        }

        public void Stop() => _listener.Stop();

        private void Serve(NamedPipeServerStream pipe)
        {
            uint clientPid = 0;
            try { SvcNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out clientPid); }
            catch { }
            using (var watchdog = new Timer(_ => { try { pipe.Dispose(); } catch { } }, null, RequestTimeoutMs, Timeout.Infinite))
            {
                if (!SvcPipeIO.TryRead(pipe, out byte type, out PacketReader body)) return;
                bool ok;
                string message;
                if (type == SvcMsg.Sas)
                {
                    ok = PerformSas(clientPid, out message);
                }
                else
                {
                    ok = false;
                    message = "Yêu cầu không hợp lệ";
                    Log.Warn("Pipe dịch vụ nhận yêu cầu không hợp lệ 0x" + type.ToString("X2") + " từ PID " + clientPid);
                }
                byte[] reply = SvcPipeIO.Frame(SvcMsg.Result, w => w.WriteBool(ok).WriteString(message ?? ""));
                pipe.Write(reply, 0, reply.Length);
                try { pipe.WaitForPipeDrain(); }
                catch { }
            }
        }

        private bool PerformSas(uint clientPid, out string message)
        {
            lock (_sasLock)
            {
                long now = Clock.NowMs;
                if (now - _lastSasMs < MinIntervalMs)
                {
                    message = "OK";
                    Log.Info("Bỏ qua yêu cầu Ctrl+Alt+Del lặp lại quá nhanh từ PID " + clientPid);
                    return true;
                }
                _lastSasMs = now;
            }
            SvcSystemPolicy.EnsureSoftwareSas();
            try
            {
                SvcNative.SendSAS(false);
                Log.Info("Đã gửi Ctrl+Alt+Del theo yêu cầu của PID " + clientPid);
                message = "OK";
                return true;
            }
            catch (Exception ex)
            {
                message = SasFailureText(ex, false);
                Log.Warn(SasFailureText(ex, true));
                return false;
            }
        }

        internal static string SasFailureText(Exception ex, bool thisMachine)
        {
            string windows = thisMachine ? "Windows trên máy này" : "Windows trên máy kia";
            if (ex is DllNotFoundException) return windows + " không hỗ trợ gửi Ctrl+Alt+Del từ dịch vụ (thiếu sas.dll)";
            if (ex is EntryPointNotFoundException) return windows + " không hỗ trợ gửi Ctrl+Alt+Del từ dịch vụ";
            return "Không gửi được Ctrl+Alt+Del: " + (ex == null ? "lỗi không xác định" : ex.Message);
        }
    }
}
