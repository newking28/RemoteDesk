using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    public static class ServiceHost
    {
        public const string ServiceName = "RemoteDeskService";

        public static void RunService()
        {
            if (Environment.UserInteractive)
            {
                Log.Warn("Tham số --service chỉ dùng khi Windows khởi động dịch vụ RemoteDesk, bỏ qua");
                return;
            }
            try
            {
                ServiceBase.Run(new SvcWindowsService());
            }
            catch (Exception ex)
            {
                Log.Error("Dịch vụ RemoteDesk gặp lỗi nghiêm trọng", ex);
                throw;
            }
        }
    }

    public static class ServiceBridge
    {
        public const string NoActiveUserText = "Chưa có người dùng nào đăng nhập trên máy kia";

        private static readonly Lazy<bool> ProcessIsSystem = new Lazy<bool>(SvcSecurity.IsLocalSystemProcess);
        private static volatile bool _agentProcess;
        private static readonly Lazy<bool> StartedAsAgent = new Lazy<bool>(() =>
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                return args.Length > 1 && string.Equals(args[1], "--agent", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        });

        public static bool IsAgentProcess => _agentProcess || StartedAsAgent.Value;

        public static bool IsLocalSystem => ProcessIsSystem.Value;

        internal static void MarkAgentProcess() => _agentProcess = true;

        public static bool RequestSas(out string error)
        {
            error = null;
            try
            {
                if (!SvcPipeClient.PipeExists(SvcPaths.ServicePipeName))
                {
                    error = "Dịch vụ RemoteDesk không chạy nên không gửi được Ctrl+Alt+Del";
                    Log.Warn(error);
                    return false;
                }
                if (!SvcPipeClient.Exchange(SvcPaths.ServicePipeName, 8000, SvcMsg.Sas, null, out byte replyType, out PacketReader reply, out string pipeError))
                {
                    error = "Không liên lạc được với dịch vụ RemoteDesk để gửi Ctrl+Alt+Del: " + pipeError;
                    Log.Warn(error);
                    return false;
                }
                if (replyType != SvcMsg.Result)
                {
                    error = "Dịch vụ RemoteDesk trả lời không hợp lệ";
                    Log.Warn(error);
                    return false;
                }
                bool ok = reply.ReadBool();
                string message = reply.ReadString();
                if (!ok)
                {
                    error = string.IsNullOrEmpty(message) ? "Dịch vụ RemoteDesk không gửi được Ctrl+Alt+Del" : message;
                    Log.Warn(error);
                    return false;
                }
                Log.Info("Đã yêu cầu dịch vụ gửi Ctrl+Alt+Del");
                return true;
            }
            catch (Exception ex)
            {
                error = "Không gửi được Ctrl+Alt+Del: " + ex.Message;
                Log.Error("Gửi Ctrl+Alt+Del thất bại", ex);
                return false;
            }
        }

        public static bool LaunchAsUser(string fileName, string arguments, out string error) => LaunchAsUser(fileName, arguments, null, false, out error);

        public static bool LaunchAsUser(string fileName, string arguments, string workingDirectory, bool expandEnvironment, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                error = "Chưa nhập lệnh hoặc tên chương trình cần chạy";
                return false;
            }
            string file = fileName.Trim();
            string args = (arguments ?? "").Trim();
            string directory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory.Trim();
            try
            {
                if (IsAgentProcess || IsLocalSystem) return SvcUserLauncher.Launch(file, args, directory, expandEnvironment, out error);
                return SvcUserLauncher.LaunchDirect(file, args, directory, expandEnvironment, out error);
            }
            catch (Exception ex)
            {
                error = "Không chạy được \"" + file + "\": " + ex.Message;
                Log.Error("Chạy chương trình thất bại: " + file, ex);
                return false;
            }
        }

        public static string ActiveUserProfileDir()
        {
            if (!IsAgentProcess && !IsLocalSystem) return null;
            try
            {
                return SvcUserLauncher.ProfileDirectoryOfSession((uint)SvcNative.CurrentSessionId);
            }
            catch (Exception ex)
            {
                Log.Warn("Không lấy được thư mục người dùng của phiên: " + ex.Message);
                return null;
            }
        }

        public static bool RunAsActiveUser(Action action, out string error)
        {
            error = null;
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (!IsAgentProcess && !IsLocalSystem)
            {
                action();
                return true;
            }
            IntPtr userToken = IntPtr.Zero;
            try
            {
                int code = SvcUserLauncher.AcquireUserToken((uint)SvcNative.CurrentSessionId, out userToken);
                if (code != 0)
                {
                    error = code == SvcNative.ErrorNoToken
                        ? NoActiveUserText
                        : "Không lấy được quyền của người dùng đang đăng nhập: " + SvcNative.DescribeError(code);
                    return false;
                }
                if (!SvcUserLauncher.RunAsUserToken(userToken, action, out int duplicateError))
                {
                    error = "Không tạo được quyền của người dùng đang đăng nhập: " + SvcNative.DescribeError(duplicateError);
                    return false;
                }
                return true;
            }
            finally
            {
                SvcNative.CloseIfValid(ref userToken);
            }
        }
    }

    internal static class SvcUserLauncher
    {
        internal delegate int UserTokenSource(uint sessionId, out IntPtr token);

        private const int MaxExpandedChars = 32768;

        internal static UserTokenSource UserToken = QuerySessionUserToken;

        private static int QuerySessionUserToken(uint sessionId, out IntPtr token)
        {
            if (SvcNative.WTSQueryUserToken(sessionId, out token)) return 0;
            int code = Marshal.GetLastWin32Error();
            token = IntPtr.Zero;
            return code == 0 ? SvcNative.ErrorNoToken : code;
        }

        internal static int AcquireUserToken(uint sessionId, out IntPtr token)
        {
            UserTokenSource source = UserToken;
            if (source == null) source = QuerySessionUserToken;
            IntPtr result = IntPtr.Zero;
            int code = SvcNative.ErrorNoToken;
            RunAsSelf(() => code = source(sessionId, out result));
            if (code != 0) SvcNative.CloseIfValid(ref result);
            token = result;
            return code;
        }

        internal static void RunAsSelf(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (!IsImpersonating())
            {
                action();
                return;
            }
            WindowsIdentity.RunImpersonated(SafeAccessTokenHandle.InvalidHandle, action);
        }

        private static bool IsImpersonating()
        {
            if (SvcNative.OpenThreadToken(SvcNative.GetCurrentThread(), SvcNative.TokenQuery, true, out IntPtr token))
            {
                SvcNative.CloseIfValid(ref token);
                return true;
            }
            return Marshal.GetLastWin32Error() != SvcNative.ErrorNoToken;
        }

        internal static bool RunAsUserToken(IntPtr userToken, Action action, out int error)
        {
            error = 0;
            IntPtr impersonation = IntPtr.Zero;
            try
            {
                if (!SvcNative.DuplicateTokenEx(userToken, SvcNative.MaximumAllowed, IntPtr.Zero, SvcNative.SecurityImpersonation, SvcNative.TokenTypeImpersonation, out impersonation))
                {
                    error = Marshal.GetLastWin32Error();
                    impersonation = IntPtr.Zero;
                    return false;
                }
                using (var handle = new SafeAccessTokenHandle(impersonation))
                {
                    impersonation = IntPtr.Zero;
                    WindowsIdentity.RunImpersonated(handle, action);
                }
                return true;
            }
            finally
            {
                SvcNative.CloseIfValid(ref impersonation);
            }
        }

        public static string ProfileDirectoryOfSession(uint sessionId)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                int error = AcquireUserToken(sessionId, out token);
                if (error != 0)
                {
                    if (error != SvcNative.ErrorNoToken) Log.Warn("WTSQueryUserToken(" + sessionId + "): " + SvcNative.DescribeError(error));
                    return null;
                }
                return ProfileDirectoryOfToken(token);
            }
            finally
            {
                SvcNative.CloseIfValid(ref token);
            }
        }

        private static string ProfileDirectoryOfToken(IntPtr token)
        {
            uint size = 260;
            var buffer = new StringBuilder((int)size);
            if (SvcNative.GetUserProfileDirectory(token, buffer, ref size)) return buffer.ToString();
            int error = Marshal.GetLastWin32Error();
            if (error == SvcNative.ErrorInsufficientBuffer && size > 0 && size < 32768)
            {
                buffer = new StringBuilder((int)size);
                if (SvcNative.GetUserProfileDirectory(token, buffer, ref size)) return buffer.ToString();
                error = Marshal.GetLastWin32Error();
            }
            Log.Warn("GetUserProfileDirectory: " + SvcNative.DescribeError(error));
            return null;
        }

        internal static string ExpandForUser(IntPtr token, string text, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(text) || text.IndexOf('%') < 0) return text ?? "";
            int size = Math.Min(MaxExpandedChars, Math.Max(260, text.Length * 2 + 1));
            while (true)
            {
                var buffer = new StringBuilder(size);
                if (SvcNative.ExpandEnvironmentStringsForUser(token, text, buffer, (uint)size)) return buffer.ToString();
                int code = Marshal.GetLastWin32Error();
                if (code == SvcNative.ErrorInsufficientBuffer && size < MaxExpandedChars)
                {
                    size = Math.Min(MaxExpandedChars, size * 2);
                    continue;
                }
                error = code == SvcNative.ErrorInsufficientBuffer
                    ? "Lệnh quá dài sau khi thay biến môi trường của người dùng"
                    : "Không thay được biến môi trường của người dùng đang đăng nhập: " + SvcNative.DescribeError(code);
                return null;
            }
        }

        private static bool ExpandLaunchStrings(IntPtr token, ref string target, ref string args, ref string workDir, out string error)
        {
            string expandedTarget = ExpandForUser(token, target, out error);
            if (expandedTarget == null) return false;
            string expandedArgs = ExpandForUser(token, args, out error);
            if (expandedArgs == null) return false;
            string expandedDir = workDir;
            if (!string.IsNullOrEmpty(workDir))
            {
                expandedDir = ExpandForUser(token, workDir, out error);
                if (expandedDir == null) return false;
            }
            target = expandedTarget;
            args = expandedArgs;
            workDir = expandedDir;
            return true;
        }

        internal static bool CreateUserEnvironment(IntPtr token, out IntPtr environment, out string error)
        {
            error = null;
            if (SvcNative.CreateEnvironmentBlock(out environment, token, false) && environment != IntPtr.Zero) return true;
            int code = Marshal.GetLastWin32Error();
            environment = IntPtr.Zero;
            error = "Không tạo được môi trường của người dùng đang đăng nhập để chạy chương trình: " + SvcNative.DescribeError(code);
            return false;
        }

        private static string ExpandCurrent(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('%') < 0) return text;
            try
            {
                return Environment.ExpandEnvironmentVariables(text);
            }
            catch
            {
                return text;
            }
        }

        public static bool LaunchDirect(string file, string arguments, string workingDirectory, bool expandEnvironment, out string error)
        {
            error = null;
            string target = file.Trim('"');
            string args = arguments ?? "";
            string directory = workingDirectory;
            if (expandEnvironment)
            {
                target = ExpandCurrent(target);
                args = ExpandCurrent(args);
                directory = ExpandCurrent(directory);
            }
            var psi = new ProcessStartInfo(target, args) { UseShellExecute = true };
            try
            {
                psi.WorkingDirectory = string.IsNullOrEmpty(directory) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : directory;
            }
            catch
            {
            }
            try
            {
                using (Process.Start(psi)) { }
                Log.Info("Đã chạy \"" + target + "\" " + args);
                return true;
            }
            catch (Win32Exception ex)
            {
                error = "Không chạy được \"" + file + "\": " + ex.Message;
            }
            catch (Exception ex)
            {
                error = "Không chạy được \"" + file + "\": " + ex.Message;
            }
            Log.Warn(error);
            return false;
        }

        public static bool Launch(string file, string arguments, string workingDirectory, bool expandEnvironment, out string error)
        {
            bool ok = false;
            string failure = null;
            RunAsSelf(() => ok = LaunchInSession(file, arguments ?? "", workingDirectory, expandEnvironment, out failure));
            error = failure;
            return ok;
        }

        private static bool LaunchInSession(string file, string arguments, string workingDirectory, bool expandEnvironment, out string error)
        {
            error = null;
            uint session = (uint)SvcNative.CurrentSessionId;
            IntPtr userToken = IntPtr.Zero;
            IntPtr primary = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            try
            {
                int code = AcquireUserToken(session, out userToken);
                if (code != 0)
                {
                    error = code == SvcNative.ErrorNoToken
                        ? "Chưa có người dùng nào đăng nhập trên máy kia nên chưa chạy được chương trình"
                        : "Không lấy được phiên người dùng để chạy chương trình: " + SvcNative.DescribeError(code);
                    Log.Warn(error);
                    return false;
                }
                if (!SvcNative.DuplicateTokenEx(userToken, SvcNative.MaximumAllowed, IntPtr.Zero, SvcNative.SecurityImpersonation, SvcNative.TokenTypePrimary, out primary))
                {
                    error = "Không tạo được quyền người dùng để chạy chương trình: " + SvcNative.LastErrorText();
                    Log.Warn(error);
                    return false;
                }
                if (!CreateUserEnvironment(primary, out environment, out error))
                {
                    Log.Warn(error);
                    return false;
                }
                string target = file.Trim('"');
                string args = arguments;
                string workDir = workingDirectory;
                if (expandEnvironment && !ExpandLaunchStrings(primary, ref target, ref args, ref workDir, out error))
                {
                    Log.Warn(error);
                    return false;
                }
                if (target.Trim().Length == 0)
                {
                    error = "Chưa nhập lệnh hoặc tên chương trình cần chạy";
                    return false;
                }
                if (string.IsNullOrEmpty(workDir))
                {
                    workDir = ProfileDirectoryOfToken(primary);
                    if (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) workDir = null;
                }
                if (!IsShellTargetForUser(userToken, target))
                {
                    string line = "\"" + target + "\"" + (args.Length > 0 ? " " + args : "");
                    int launchError = StartProcess(primary, environment, workDir, null, line, SvcNative.CreateNewConsole, SvcNative.ShowWindowNormal);
                    if (launchError == 0)
                    {
                        Log.Info("Đã chạy \"" + target + "\" " + args + " trong phiên người dùng " + session);
                        return true;
                    }
                    Log.Info("Chạy trực tiếp \"" + target + "\" thất bại (" + SvcNative.DescribeError(launchError) + "), thử qua shell");
                }
                return StartViaShell(primary, environment, workDir, target, args, session, out error);
            }
            finally
            {
                if (environment != IntPtr.Zero) SvcNative.DestroyEnvironmentBlock(environment);
                SvcNative.CloseIfValid(ref primary);
                SvcNative.CloseIfValid(ref userToken);
            }
        }

        private static bool StartViaShell(IntPtr token, IntPtr environment, string workDir, string target, string arguments, uint session, out string error)
        {
            error = null;
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            string line = "\"" + cmd + "\" /d /c start \"\" \"" + target + "\"" + (arguments.Length > 0 ? " " + arguments : "");
            int code = StartProcess(token, environment, workDir, cmd, line, SvcNative.CreateNoWindow, SvcNative.ShowWindowHide);
            if (code == 0)
            {
                Log.Info("Đã mở \"" + target + "\" " + arguments + " qua shell trong phiên người dùng " + session);
                return true;
            }
            error = "Không chạy được \"" + target + "\": " + SvcNative.DescribeError(code);
            Log.Warn(error);
            return false;
        }

        private static int StartProcess(IntPtr token, IntPtr environment, string workDir, string applicationName, string commandLine, uint extraFlags, short showWindow)
        {
            if (environment == IntPtr.Zero) return SvcNative.ErrorInvalidParameter;
            IntPtr desktop = Marshal.StringToHGlobalUni(SvcAgentLauncher.InteractiveDesktop);
            try
            {
                var startup = new SvcNative.StartupInfo
                {
                    Size = Marshal.SizeOf(typeof(SvcNative.StartupInfo)),
                    Desktop = desktop,
                    Flags = SvcNative.StartfUseShowWindow,
                    ShowWindow = showWindow
                };
                uint flags = extraFlags | SvcNative.CreateUnicodeEnvironment;
                var line = new StringBuilder(commandLine, commandLine.Length + 16);
                if (!SvcNative.CreateProcessAsUser(token, applicationName, line, IntPtr.Zero, IntPtr.Zero, false, flags, environment, workDir, ref startup, out SvcNative.ProcessInformation info))
                    return Marshal.GetLastWin32Error();
                SvcNative.CloseIfValid(ref info.Thread);
                SvcNative.CloseIfValid(ref info.Process);
                return 0;
            }
            finally
            {
                Marshal.FreeHGlobal(desktop);
            }
        }

        private static bool IsShellTargetForUser(IntPtr userToken, string target)
        {
            bool shell = false;
            try
            {
                if (RunAsUserToken(userToken, () => shell = IsShellTarget(target), out int code)) return shell;
                Log.Warn("Không kiểm tra được \"" + target + "\" bằng quyền người dùng: " + SvcNative.DescribeError(code));
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được \"" + target + "\" bằng quyền người dùng: " + ex.Message);
            }
            return false;
        }

        private static bool IsShellTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return false;
            if (target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal))
                return !target.StartsWith(@"\\?\", StringComparison.Ordinal) || target.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
            int colon = target.IndexOf(':');
            if (colon > 1)
            {
                bool scheme = char.IsLetter(target[0]);
                for (int i = 1; i < colon && scheme; i++)
                {
                    char c = target[i];
                    scheme = char.IsLetterOrDigit(c) || c == '+' || c == '-' || c == '.';
                }
                if (scheme) return true;
            }
            bool localDrivePath = target.Length >= 3 && char.IsLetter(target[0]) && target[1] == ':' && (target[2] == '\\' || target[2] == '/');
            if (!localDrivePath) return false;
            try
            {
                if (Directory.Exists(target)) return true;
                if (File.Exists(target))
                {
                    string extension = (Path.GetExtension(target) ?? "").ToLowerInvariant();
                    return extension != ".exe" && extension != ".com";
                }
            }
            catch
            {
            }
            return false;
        }
    }
}
