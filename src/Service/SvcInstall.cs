using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    public static class ServiceInstallerTool
    {
        private const int ExitOk = 0;
        private const int ExitFailed = 1;
        private const int ExitNotAdmin = 5;
        private const int ExitCopyFailed = 10;
        private const int ExitConfigFailed = 11;
        private const int ExitCreateFailed = 12;
        private const int ExitStartFailed = 13;
        private const int ExitDeleteFailed = 21;
        private const int ElevatedTimeoutMs = 120000;
        private const int ServiceWaitMs = 30000;
        private const string ServiceDescription = "Cho phép điều khiển máy tính này từ xa bằng RemoteDesk, kể cả màn hình đăng nhập, màn hình khóa và hộp thoại UAC.";

        public static int Install(string[] args)
        {
            SvcNative.HardenDllSearch(false);
            string settingsPath = args != null && args.Length > 1 ? args[1] : null;
            string resultPath = string.IsNullOrEmpty(settingsPath) ? null : settingsPath + ".result";
            int code;
            string error;
            try
            {
                code = InstallCore(settingsPath, out error);
            }
            catch (Exception ex)
            {
                code = ExitFailed;
                error = "Lỗi khi cài đặt dịch vụ: " + ex.Message;
                Log.Error("Cài đặt dịch vụ thất bại", ex);
            }
            if (code != ExitOk) Log.Error("Cài đặt dịch vụ thất bại (mã " + code + "): " + error);
            SvcSettingsFile.WriteResult(resultPath, code, error);
            return code;
        }

        public static int Uninstall(string[] args)
        {
            SvcNative.HardenDllSearch(false);
            string resultPath = args != null && args.Length > 1 ? args[1] : null;
            int code;
            string error;
            try
            {
                code = UninstallCore(out error);
            }
            catch (Exception ex)
            {
                code = ExitFailed;
                error = "Lỗi khi gỡ dịch vụ: " + ex.Message;
                Log.Error("Gỡ dịch vụ thất bại", ex);
            }
            if (code != ExitOk) Log.Error("Gỡ dịch vụ thất bại (mã " + code + "): " + error);
            SvcSettingsFile.WriteResult(resultPath, code, error);
            return code;
        }

        public static bool IsInstalled()
        {
            try
            {
                using (var controller = new ServiceController(ServiceHost.ServiceName))
                {
                    var status = controller.Status;
                    return true;
                }
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được dịch vụ RemoteDesk: " + ex.Message);
                return false;
            }
        }

        public static bool IsRunning()
        {
            try
            {
                using (var controller = new ServiceController(ServiceHost.ServiceName))
                {
                    return controller.Status == ServiceControllerStatus.Running;
                }
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được trạng thái dịch vụ RemoteDesk: " + ex.Message);
                return false;
            }
        }

        public static bool RequestInstall(AppConfig config, out string error)
        {
            error = null;
            if (config == null)
            {
                error = "Không có cấu hình để cài đặt dịch vụ";
                return false;
            }
            string settingsPath = null;
            try
            {
                HostSettings settings = config.ToHostSettings();
                settings.AgentMode = true;
                settingsPath = SvcSettingsFile.WritePrivateTemp(settings);
                Log.Info("Yêu cầu cài đặt dịch vụ RemoteDesk với quyền quản trị");
                int code = SvcElevation.Run("--install-service \"" + settingsPath + "\"", ElevatedTimeoutMs, out string runError);
                if (code == ExitOk)
                {
                    Log.Info("Cài đặt dịch vụ RemoteDesk thành công");
                    return true;
                }
                error = SvcSettingsFile.ReadResult(settingsPath + ".result") ?? runError ?? DescribeExitCode(code, true);
                Log.Warn("Cài đặt dịch vụ không thành công: " + error);
                return false;
            }
            catch (Exception ex)
            {
                error = "Không cài đặt được dịch vụ: " + ex.Message;
                Log.Error("Yêu cầu cài đặt dịch vụ thất bại", ex);
                return false;
            }
            finally
            {
                if (settingsPath != null)
                {
                    SvcFiles.TryDelete(settingsPath);
                    SvcFiles.TryDelete(settingsPath + ".result");
                }
            }
        }

        public static bool RequestUninstall(out string error)
        {
            error = null;
            string resultPath = null;
            try
            {
                resultPath = SvcSettingsFile.NewTempPath(".result");
                Log.Info("Yêu cầu gỡ dịch vụ RemoteDesk với quyền quản trị");
                int code = SvcElevation.Run("--uninstall-service \"" + resultPath + "\"", ElevatedTimeoutMs, out string runError);
                if (code == ExitOk)
                {
                    Log.Info("Gỡ dịch vụ RemoteDesk thành công");
                    return true;
                }
                error = SvcSettingsFile.ReadResult(resultPath) ?? runError ?? DescribeExitCode(code, false);
                Log.Warn("Gỡ dịch vụ không thành công: " + error);
                return false;
            }
            catch (Exception ex)
            {
                error = "Không gỡ được dịch vụ: " + ex.Message;
                Log.Error("Yêu cầu gỡ dịch vụ thất bại", ex);
                return false;
            }
            finally
            {
                if (resultPath != null) SvcFiles.TryDelete(resultPath);
            }
        }

        private static string DescribeExitCode(int code, bool install)
        {
            string verb = install ? "cài đặt" : "gỡ";
            switch (code)
            {
                case ExitNotAdmin: return "Cần quyền quản trị để " + verb + " dịch vụ RemoteDesk";
                case ExitCopyFailed: return "Không sao chép được RemoteDesk vào thư mục Program Files";
                case ExitConfigFailed: return "Không tạo được tệp cấu hình của dịch vụ RemoteDesk";
                case ExitCreateFailed: return "Không đăng ký được dịch vụ Windows cho RemoteDesk";
                case ExitStartFailed: return "Đã cài dịch vụ RemoteDesk nhưng không khởi động được";
                case ExitDeleteFailed: return "Không xóa được dịch vụ RemoteDesk";
                default: return "Không " + verb + " được dịch vụ RemoteDesk (mã lỗi " + code + ")";
            }
        }

        private static int InstallCore(string settingsPath, out string error)
        {
            error = null;
            if (!SvcSecurity.IsElevatedAdministrator())
            {
                error = "Cần quyền quản trị để cài đặt dịch vụ RemoteDesk";
                return ExitNotAdmin;
            }
            if (!SvcDirectoryGuard.PrepareMachineDirectories("install"))
            {
                error = "Thư mục " + SvcPaths.MachineDir + " không an toàn hoặc không dùng được, hãy xóa thư mục này rồi cài đặt lại";
                return ExitConfigFailed;
            }
            byte[] settingsData = SvcSettingsFile.TakeTemp(settingsPath, out string settingsProblem);
            HostSettings settings = null;
            if (settingsData != null)
            {
                try
                {
                    settings = SvcSettingsFile.Parse(settingsData);
                    Log.Info("Đã đọc cấu hình máy chủ từ tệp tạm (ID " + settings.Id + ")");
                }
                catch (Exception ex)
                {
                    Log.Error("Tệp cấu hình tạm " + settingsPath + " không hợp lệ, dùng cấu hình dịch vụ hiện có", ex);
                }
            }
            else if (!string.IsNullOrEmpty(settingsPath))
            {
                Log.Warn("Không dùng được tệp cấu hình tạm " + settingsPath + " (" + settingsProblem + "), dùng cấu hình dịch vụ hiện có");
            }

            string source = SvcPaths.CurrentExe;
            string target = SvcPaths.InstalledExe;
            Log.Info("Cài đặt dịch vụ RemoteDesk: " + source + " -> " + target);

            if (IsInstalled() && !StopService(ServiceWaitMs, out string stopError))
                Log.Warn("Không dừng được dịch vụ cũ: " + stopError);

            try
            {
                CopyProgramFiles(source, target);
            }
            catch (Exception ex)
            {
                error = "Không sao chép được RemoteDesk vào " + SvcPaths.InstallDir + ": " + ex.Message;
                Log.Error(error, ex);
                return ExitCopyFailed;
            }

            try
            {
                WriteAgentConfig(settings);
            }
            catch (Exception ex)
            {
                error = "Không tạo được tệp cấu hình dịch vụ " + SvcPaths.AgentIniPath + ": " + ex.Message;
                Log.Error(error, ex);
                return ExitConfigFailed;
            }

            if (!RegisterService(target, out error)) return ExitCreateFailed;

            SvcSystemPolicy.EnsureSoftwareSas();
            AddFirewallRules(target);

            if (!StartService(ServiceWaitMs, out error)) return ExitStartFailed;
            Log.Info("Đã cài đặt và khởi động dịch vụ RemoteDesk");
            return ExitOk;
        }

        private static int UninstallCore(out string error)
        {
            error = null;
            if (!SvcSecurity.IsElevatedAdministrator())
            {
                error = "Cần quyền quản trị để gỡ dịch vụ RemoteDesk";
                return ExitNotAdmin;
            }
            SvcDirectoryGuard.PrepareMachineDirectories("install");
            Log.Info("Gỡ dịch vụ RemoteDesk");
            if (IsInstalled())
            {
                if (!StopService(ServiceWaitMs, out string stopError)) Log.Warn("Không dừng được dịch vụ: " + stopError);
                string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
                int code = SvcProcessRunner.Run(sc, "delete " + ServiceHost.ServiceName, ServiceWaitMs, out string output);
                if (code != 0 && code != SvcNative.ErrorServiceDoesNotExist && code != SvcNative.ErrorServiceMarkedForDelete)
                {
                    error = "Không xóa được dịch vụ RemoteDesk (sc.exe trả về " + code + "): " + output;
                    Log.Error(error);
                    return ExitDeleteFailed;
                }
                Log.Info("Đã xóa dịch vụ " + ServiceHost.ServiceName);
            }
            RemoveFirewallRules();
            RemoveInstalledFiles();
            Log.Info("Đã gỡ dịch vụ RemoteDesk (giữ lại " + SvcPaths.AgentIniPath + ")");
            return ExitOk;
        }

        private static void CopyProgramFiles(string source, string target)
        {
            string installDir = Path.GetDirectoryName(target);
            var notes = new List<string>();
            bool directorySafe = SvcDirectoryGuard.EnsureDirectory(installDir, SvcSecurity.BuildDirectorySecurity(true), SvcDirectoryGuard.IsTrustedOwner, notes);
            foreach (string note in notes) Log.Warn(note);
            if (!directorySafe) throw new IOException("Thư mục cài đặt " + installDir + " không an toàn hoặc không dùng được");
            if (SvcPaths.SamePath(source, target))
            {
                Log.Info("Đang chạy từ thư mục cài đặt, không cần sao chép");
            }
            else
            {
                SvcFiles.ReplaceFile(source, target);
                Log.Info("Đã sao chép " + source + " -> " + target);
            }
            string sourceConfig = source + ".config";
            string targetConfig = target + ".config";
            if (File.Exists(sourceConfig) && !SvcPaths.SamePath(sourceConfig, targetConfig))
            {
                try { SvcFiles.ReplaceFile(sourceConfig, targetConfig); }
                catch (Exception ex) { Log.Warn("Không sao chép được " + sourceConfig + ": " + ex.Message); }
            }
            SvcNative.DeleteFile(target + ":Zone.Identifier");
            if (!SvcDirectoryGuard.SecureExistingFile(target, SvcSecurity.BuildProgramFileSecurity(), out string problem))
                throw new IOException("Không bảo vệ được " + target + ": " + problem);
            if (!SvcDirectoryGuard.SecureExistingFile(targetConfig, SvcSecurity.BuildProgramFileSecurity(), out problem))
                Log.Warn("Không bảo vệ được " + targetConfig + ": " + problem);
        }

        private static void WriteAgentConfig(HostSettings settings)
        {
            var config = AppConfig.Load(SvcPaths.AgentIniPath, true);
            if (settings != null) config.ApplyHostSettings(settings);
            config.Save();
            SvcSecurity.SecurePrivateFile(SvcPaths.AgentIniPath);
            Log.Info("Đã ghi cấu hình dịch vụ " + SvcPaths.AgentIniPath + " (ID " + config.Id + ", mật khẩu cố định: " + (config.UseFixedPassword ? "bật" : "tắt") + ")");
        }

        private static bool RegisterService(string exePath, out string error)
        {
            error = null;
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            string binPath = "\"\\\"" + exePath + "\\\" --service\"";
            string options = " binPath= " + binPath + " start= auto DisplayName= \"" + SvcPaths.ServiceDisplayName + "\"";
            bool exists = IsInstalled();
            int code = SvcProcessRunner.Run(sc, (exists ? "config " : "create ") + ServiceHost.ServiceName + options, ServiceWaitMs, out string output);
            if (!exists && code == SvcNative.ErrorServiceExists)
                code = SvcProcessRunner.Run(sc, "config " + ServiceHost.ServiceName + options, ServiceWaitMs, out output);
            if (code != 0)
            {
                error = "Không đăng ký được dịch vụ Windows (sc.exe trả về " + code + "): " + output;
                Log.Error(error);
                return false;
            }
            Log.Info((exists ? "Đã cập nhật" : "Đã tạo") + " dịch vụ " + ServiceHost.ServiceName);
            int descriptionCode = SvcProcessRunner.Run(sc, "description " + ServiceHost.ServiceName + " \"" + ServiceDescription + "\"", ServiceWaitMs, out output);
            if (descriptionCode != 0) Log.Warn("Không đặt được mô tả dịch vụ (" + descriptionCode + "): " + output);
            int failureCode = SvcProcessRunner.Run(sc, "failure " + ServiceHost.ServiceName + " reset= 86400 actions= restart/5000/restart/10000/restart/30000", ServiceWaitMs, out output);
            if (failureCode != 0) Log.Warn("Không đặt được chế độ tự khởi động lại dịch vụ (" + failureCode + "): " + output);
            return true;
        }

        private static void AddFirewallRules(string exePath)
        {
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            SvcProcessRunner.Run(netsh, "advfirewall firewall delete rule name=\"" + SvcPaths.FirewallRuleName + "\"", ServiceWaitMs, out _);
            foreach (string protocol in new[] { "TCP", "UDP" })
            {
                int code = SvcProcessRunner.Run(netsh, "advfirewall firewall add rule name=\"" + SvcPaths.FirewallRuleName + "\" dir=in action=allow program=\"" + exePath + "\" enable=yes profile=any protocol=" + protocol, ServiceWaitMs, out string output);
                if (code == 0) Log.Info("Đã mở tường lửa " + protocol + " cho " + exePath);
                else Log.Warn("Không mở được tường lửa " + protocol + " (" + code + "): " + output);
            }
        }

        private static void RemoveFirewallRules()
        {
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            int code = SvcProcessRunner.Run(netsh, "advfirewall firewall delete rule name=\"" + SvcPaths.FirewallRuleName + "\"", ServiceWaitMs, out string output);
            if (code == 0) Log.Info("Đã xóa quy tắc tường lửa " + SvcPaths.FirewallRuleName);
            else Log.Warn("Không xóa được quy tắc tường lửa (" + code + "): " + output);
        }

        private static void RemoveInstalledFiles()
        {
            string dir = SvcPaths.InstallDir;
            if (!Directory.Exists(dir)) return;
            var files = new List<string> { SvcPaths.InstalledExe, SvcPaths.InstalledExe + ".config" };
            try
            {
                files.AddRange(Directory.GetFiles(dir, SvcPaths.ExeName + ".old-*"));
                files.AddRange(Directory.GetFiles(dir, SvcPaths.ExeName + ".config.old-*"));
            }
            catch (Exception ex)
            {
                Log.Warn("Không liệt kê được " + dir + ": " + ex.Message);
            }
            bool scheduled = false;
            string self = SvcPaths.CurrentExe;
            foreach (string file in files)
            {
                int waitMs = SvcPaths.SamePath(file, self) ? 0 : 6000;
                if (!SvcFiles.DeleteOrSchedule(file, waitMs)) scheduled = true;
            }
            try
            {
                if (Directory.GetFileSystemEntries(dir).Length == 0)
                {
                    Directory.Delete(dir);
                    Log.Info("Đã xóa thư mục " + dir);
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không xóa được thư mục " + dir + ": " + ex.Message);
            }
            if (scheduled && !SvcNative.MoveFileEx(dir, null, SvcNative.MoveFileDelayUntilReboot))
                Log.Warn("Không hẹn xóa được thư mục " + dir + ": " + SvcNative.LastErrorText());
        }

        internal static bool StartService(int timeoutMs, out string error)
        {
            error = null;
            try
            {
                using (var controller = new ServiceController(ServiceHost.ServiceName))
                {
                    controller.Refresh();
                    if (controller.Status == ServiceControllerStatus.Running) return true;
                    if (controller.Status != ServiceControllerStatus.StartPending) controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(timeoutMs));
                    Log.Info("Dịch vụ RemoteDesk đã chạy");
                    return true;
                }
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                error = "Dịch vụ RemoteDesk không khởi động kịp trong " + (timeoutMs / 1000) + " giây";
            }
            catch (Exception ex)
            {
                error = "Không khởi động được dịch vụ RemoteDesk: " + (ex.InnerException?.Message ?? ex.Message);
            }
            Log.Error(error);
            return false;
        }

        internal static bool StopService(int timeoutMs, out string error)
        {
            error = null;
            try
            {
                using (var controller = new ServiceController(ServiceHost.ServiceName))
                {
                    controller.Refresh();
                    if (controller.Status == ServiceControllerStatus.Stopped) return true;
                    if (controller.Status != ServiceControllerStatus.StopPending) controller.Stop();
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMilliseconds(timeoutMs));
                    Log.Info("Đã dừng dịch vụ RemoteDesk");
                    return true;
                }
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                error = "Dịch vụ RemoteDesk không dừng kịp trong " + (timeoutMs / 1000) + " giây";
            }
            catch (Exception ex)
            {
                error = "Không dừng được dịch vụ RemoteDesk: " + (ex.InnerException?.Message ?? ex.Message);
            }
            return false;
        }
    }

    internal static class SvcElevation
    {
        public static int Run(string arguments, int timeoutMs, out string error)
        {
            error = null;
            var psi = new ProcessStartInfo(SvcPaths.CurrentExe, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Environment.SystemDirectory
            };
            try
            {
                using (var process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        error = "Không khởi chạy được tiến trình quản trị";
                        return -1;
                    }
                    if (!process.WaitForExit(timeoutMs))
                    {
                        error = "Quá thời gian chờ tiến trình quản trị hoàn tất";
                        return -1;
                    }
                    return process.ExitCode;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == SvcNative.ErrorCancelled)
            {
                error = "Bạn đã hủy yêu cầu quyền quản trị";
                return -1;
            }
            catch (Exception ex)
            {
                error = "Không chạy được với quyền quản trị: " + ex.Message;
                Log.Warn(error);
                return -1;
            }
        }
    }

    internal static class SvcProcessRunner
    {
        public static int Run(string fileName, string arguments, int timeoutMs, out string output)
        {
            output = "";
            var text = new StringBuilder();
            object gate = new object();
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Environment.SystemDirectory
                };
                using (var process = new Process { StartInfo = psi })
                {
                    DataReceivedEventHandler collect = (s, e) =>
                    {
                        if (string.IsNullOrWhiteSpace(e.Data)) return;
                        lock (gate) text.Append(e.Data.Trim()).Append(' ');
                    };
                    process.OutputDataReceived += collect;
                    process.ErrorDataReceived += collect;
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try { process.Kill(); } catch { }
                        lock (gate) output = text.ToString().Trim();
                        Log.Warn("Quá thời gian chờ " + Path.GetFileName(fileName) + " " + arguments);
                        return -1;
                    }
                    process.WaitForExit();
                    lock (gate) output = text.ToString().Trim();
                    Log.Info(Path.GetFileName(fileName) + " " + arguments + " => " + process.ExitCode + (output.Length > 0 ? " | " + output : ""));
                    return process.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                Log.Error("Không chạy được " + fileName + " " + arguments, ex);
                return -2;
            }
        }
    }

    internal static class SvcFiles
    {
        public static void TryDelete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                Log.Warn("Không xóa được " + path + ": " + ex.Message);
            }
        }

        public static void ReplaceFile(string source, string target)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    File.Copy(source, target, true);
                    return;
                }
                catch (IOException ex)
                {
                    last = ex;
                }
                catch (UnauthorizedAccessException ex)
                {
                    last = ex;
                }
                Thread.Sleep(500);
            }
            if (!File.Exists(target)) throw last ?? new IOException("Không sao chép được " + source);
            string old = target + ".old-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            Log.Warn("Tệp " + target + " đang bị khóa (" + last?.Message + "), đổi tên thành " + old);
            File.Move(target, old);
            if (!SvcNative.MoveFileEx(old, null, SvcNative.MoveFileDelayUntilReboot))
                Log.Warn("Không hẹn xóa được " + old + ": " + SvcNative.LastErrorText());
            File.Copy(source, target, false);
        }

        public static bool DeleteOrSchedule(string path, int waitMs)
        {
            if (!File.Exists(path)) return true;
            long deadline = Clock.NowMs + waitMs;
            Exception last = null;
            while (true)
            {
                try
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    Log.Info("Đã xóa " + path);
                    return true;
                }
                catch (IOException ex)
                {
                    last = ex;
                }
                catch (UnauthorizedAccessException ex)
                {
                    last = ex;
                }
                if (Clock.NowMs >= deadline) break;
                Thread.Sleep(500);
            }
            if (SvcNative.MoveFileEx(path, null, SvcNative.MoveFileDelayUntilReboot))
                Log.Warn("Tệp " + path + " đang được dùng (" + last?.Message + "), sẽ xóa khi khởi động lại máy");
            else
                Log.Warn("Không xóa được " + path + ": " + last?.Message + "; không hẹn xóa được: " + SvcNative.LastErrorText());
            return false;
        }
    }

    internal static class SvcSettingsFile
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RDSVC1");
        private const string TempPrefix = "RemoteDesk-svc-";

        public static string NewTempPath(string extension) => Path.Combine(Path.GetTempPath(), TempPrefix + IdGen.RandomHex(8) + extension);

        public static byte[] Serialize(HostSettings settings)
        {
            var w = new PacketWriter(512);
            w.WriteRaw(Magic);
            settings.Write(w);
            return w.ToArray();
        }

        public static HostSettings Parse(byte[] data)
        {
            if (data == null || data.Length < Magic.Length) throw new ProtocolException("Tệp cấu hình tạm không hợp lệ");
            for (int i = 0; i < Magic.Length; i++)
                if (data[i] != Magic[i]) throw new ProtocolException("Tệp cấu hình tạm không đúng định dạng");
            return HostSettings.Read(new PacketReader(data, Magic.Length, data.Length - Magic.Length));
        }

        public static string WritePrivateTemp(HostSettings settings)
        {
            string path = NewTempPath(".tmp");
            byte[] data = Serialize(settings);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (identity.User != null)
                    security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new FileSystemAccessRule(SvcSecurity.AdministratorsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(SvcSecurity.SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, security))
            {
                stream.Write(data, 0, data.Length);
            }
            return path;
        }

        public const int MaxTempBytes = 1 << 20;

        public static bool IsTempName(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                string name = Path.GetFileName(path);
                string dir = Path.GetDirectoryName(path);
                return !string.IsNullOrEmpty(name) && name.StartsWith(TempPrefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dir) && Path.IsPathRooted(path);
            }
            catch
            {
                return false;
            }
        }

        public static byte[] TakeTemp(string path, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(path)) return null;
            if (!IsTempName(path))
            {
                problem = "tên tệp không đúng định dạng";
                return null;
            }
            try
            {
                return SvcSafeFile.ReadAndDelete(path, MaxTempBytes, out problem);
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                return null;
            }
        }

        public static void WriteResult(string path, int code, string message)
        {
            if (!IsTempName(path)) return;
            try
            {
                if (!Directory.Exists(Path.GetDirectoryName(path))) return;
                byte[] content = new UTF8Encoding(false).GetBytes(code.ToString(CultureInfo.InvariantCulture) + "\n" + (message ?? ""));
                if (!SvcSafeFile.WriteNew(path, content, out string problem))
                    Log.Warn("Không ghi được kết quả vào " + path + ": " + problem);
            }
            catch (Exception ex)
            {
                Log.Warn("Không ghi được kết quả vào " + path + ": " + ex.Message);
            }
        }

        public static string ReadResult(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                string text = File.ReadAllText(path, Encoding.UTF8);
                int newline = text.IndexOf('\n');
                string message = newline >= 0 ? text.Substring(newline + 1).Trim() : "";
                return message.Length > 0 ? message : null;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được kết quả từ " + path + ": " + ex.Message);
                return null;
            }
        }
    }

    internal static class SvcSafeFile
    {
        public static byte[] ReadAndDelete(string path, int maxBytes, out string problem)
        {
            problem = null;
            uint access = SvcNative.GenericRead | SvcNative.DeleteAccess | SvcNative.FileReadAttributes;
            using (var handle = SvcNative.CreateFile(path, access, SvcNative.FileShareRead | SvcNative.FileShareDelete, IntPtr.Zero, SvcNative.OpenExisting, SvcNative.FileFlagOpenReparsePoint, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    problem = "không mở được tệp: " + SvcNative.LastErrorText();
                    return null;
                }
                if (!Verify(handle, path, out SvcNative.ByHandleFileInformation info, out problem)) return null;
                long size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
                if (size > maxBytes)
                {
                    problem = "tệp quá lớn (" + size + " byte)";
                    return null;
                }
                byte delete = 1;
                if (!SvcNative.SetFileInformationByHandle(handle, SvcNative.FileDispositionInfoClass, ref delete, 1))
                    Log.Warn("Không xóa được tệp tạm " + path + ": " + SvcNative.LastErrorText());
                var data = new byte[size];
                using (var stream = new FileStream(handle, FileAccess.Read, 4096, false))
                {
                    int offset = 0;
                    while (offset < data.Length)
                    {
                        int n = stream.Read(data, offset, data.Length - offset);
                        if (n <= 0) break;
                        offset += n;
                    }
                    if (offset != data.Length)
                    {
                        problem = "tệp bị thay đổi trong lúc đọc";
                        return null;
                    }
                }
                return data;
            }
        }

        public static bool WriteNew(string path, byte[] content, out string problem)
        {
            problem = null;
            uint access = SvcNative.GenericWrite | SvcNative.DeleteAccess | SvcNative.FileReadAttributes;
            using (var handle = SvcNative.CreateFile(path, access, 0, IntPtr.Zero, SvcNative.CreateNew, SvcNative.FileFlagOpenReparsePoint | SvcNative.FileAttributeNormal, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    problem = "không tạo được tệp: " + SvcNative.LastErrorText();
                    return false;
                }
                if (!Verify(handle, path, out _, out problem))
                {
                    byte delete = 1;
                    SvcNative.SetFileInformationByHandle(handle, SvcNative.FileDispositionInfoClass, ref delete, 1);
                    return false;
                }
                using (var stream = new FileStream(handle, FileAccess.Write, 4096, false))
                {
                    stream.Write(content, 0, content.Length);
                    stream.Flush();
                }
                return true;
            }
        }

        private static bool Verify(SafeFileHandle handle, string path, out SvcNative.ByHandleFileInformation info, out string problem)
        {
            problem = null;
            if (!SvcNative.GetFileInformationByHandle(handle, out info))
            {
                problem = "không đọc được thuộc tính tệp: " + SvcNative.LastErrorText();
                return false;
            }
            var attributes = (FileAttributes)info.FileAttributes;
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                problem = "không phải tệp thông thường";
                return false;
            }
            if (info.NumberOfLinks != 1)
            {
                problem = "tệp có " + info.NumberOfLinks + " liên kết cứng";
                return false;
            }
            string final = FinalPath(handle);
            if (final == null)
            {
                problem = "không xác định được vị trí thực của tệp";
                return false;
            }
            if (!string.Equals(Path.GetFileName(final), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            {
                problem = "tệp bị chuyển hướng tới " + final;
                return false;
            }
            return true;
        }

        private static string FinalPath(SafeFileHandle handle)
        {
            var buffer = new StringBuilder(1024);
            uint length = SvcNative.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length >= buffer.Capacity && length < 32768)
            {
                buffer = new StringBuilder((int)length + 1);
                length = SvcNative.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            }
            if (length == 0 || length >= buffer.Capacity) return null;
            string path = buffer.ToString();
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            return path;
        }
    }

    internal static class SvcSecurity
    {
        public static SecurityIdentifier SystemSid => new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        public static SecurityIdentifier AdministratorsSid => new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        public static SecurityIdentifier UsersSid => new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        public static bool IsLocalSystem()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent()) return identity.IsSystem;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsLocalSystemProcess()
        {
            try
            {
                bool system = false;
                SvcUserLauncher.RunAsSelf(() => system = IsLocalSystem());
                return system;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsElevatedAdministrator()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static DirectorySecurity BuildDirectorySecurity(bool usersCanReadContents)
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, usersCanReadContents ? inherit : InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            return security;
        }

        public static FileSecurity BuildPrivateFileSecurity()
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            return security;
        }

        public static FileSecurity BuildProgramFileSecurity()
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            return security;
        }

        public static void SecurePrivateFile(string path)
        {
            if (!SvcDirectoryGuard.SecureExistingFile(path, BuildPrivateFileSecurity(), out string problem) && problem != null)
                Log.Warn("Không bảo vệ được tệp " + path + ": " + problem);
        }
    }

    internal static class SvcDirectoryGuard
    {
        private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        private const int MaxAttempts = 4;

        private enum Verdict
        {
            Secured,
            Missing,
            Untrusted,
            Failed
        }

        public static bool PrepareMachineDirectories(string logPrefix)
        {
            var notes = new List<string>();
            bool ok;
            try
            {
                ok = EnsureDirectory(SvcPaths.MachineDir, SvcSecurity.BuildDirectorySecurity(false), IsTrustedOwner, notes) &&
                     EnsureDirectory(SvcPaths.MachineLogDir, SvcSecurity.BuildDirectorySecurity(true), IsTrustedOwner, notes) &&
                     EnsureExistingFile(SvcPaths.AgentIniPath + ".tmp", SvcSecurity.BuildPrivateFileSecurity(), IsTrustedOwner, notes) &&
                     EnsureExistingFile(SvcPaths.AgentIniPath, SvcSecurity.BuildPrivateFileSecurity(), IsTrustedOwner, notes);
            }
            catch (Exception ex)
            {
                notes.Add("Lỗi khi kiểm tra thư mục " + SvcPaths.MachineDir + ": " + ex.Message);
                ok = false;
            }
            if (!ok)
            {
                Log.Init(Log.DefaultUserDir, string.IsNullOrEmpty(logPrefix) ? "service" : logPrefix);
                Log.Error("Thư mục " + SvcPaths.MachineDir + " không an toàn hoặc không dùng được, nhật ký được ghi vào " + Log.DefaultUserDir);
            }
            foreach (string note in notes)
            {
                if (ok) Log.Warn(note);
                else Log.Error(note);
            }
            return ok;
        }

        public static bool IsTrustedOwner(SecurityIdentifier owner)
        {
            if (owner == null) return false;
            if (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return true;
            if (string.Equals(owner.Value, TrustedInstallerSid, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity.User == null || !identity.User.Equals(owner)) return false;
                    return identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool EnsureDirectory(string path, DirectorySecurity security, Func<SecurityIdentifier, bool> trustedOwner, List<string> notes)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                if (!EntryExists(path))
                {
                    try
                    {
                        Directory.CreateDirectory(path, security);
                    }
                    catch (Exception ex)
                    {
                        notes.Add("Không tạo được thư mục " + path + ": " + ex.Message);
                        return false;
                    }
                }
                switch (InspectAndSecure(path, true, security, trustedOwner, out string problem))
                {
                    case Verdict.Secured:
                        return true;
                    case Verdict.Missing:
                        continue;
                    case Verdict.Untrusted:
                        notes.Add(problem);
                        if (!RemoveUntrusted(path, notes)) return false;
                        continue;
                    default:
                        notes.Add(problem);
                        return false;
                }
            }
            notes.Add("Không chuẩn bị được thư mục an toàn " + path);
            return false;
        }

        public static bool EnsureExistingFile(string path, FileSecurity security, Func<SecurityIdentifier, bool> trustedOwner, List<string> notes)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                if (!EntryExists(path)) return true;
                switch (InspectAndSecure(path, false, security, trustedOwner, out string problem))
                {
                    case Verdict.Secured:
                    case Verdict.Missing:
                        return true;
                    case Verdict.Untrusted:
                        notes.Add(problem);
                        if (!RemoveUntrusted(path, notes)) return false;
                        continue;
                    default:
                        notes.Add(problem);
                        return false;
                }
            }
            notes.Add("Không gỡ được tệp không an toàn " + path);
            return false;
        }

        public static bool SecureExistingFile(string path, FileSecurity security, out string problem)
        {
            problem = null;
            if (!EntryExists(path)) return true;
            Verdict verdict = InspectAndSecure(path, false, security, null, out problem);
            return verdict == Verdict.Secured || verdict == Verdict.Missing;
        }

        private static bool EntryExists(string path) => SvcNative.GetFileAttributes(path) != SvcNative.InvalidFileAttributes;

        private static Verdict InspectAndSecure(string path, bool directory, ObjectSecurity security, Func<SecurityIdentifier, bool> trustedOwner, out string problem)
        {
            problem = null;
            uint access = SvcNative.ReadControl | SvcNative.WriteDac | SvcNative.WriteOwner | SvcNative.FileReadAttributes;
            uint flags = SvcNative.FileFlagOpenReparsePoint | SvcNative.FileFlagBackupSemantics;
            using (var handle = SvcNative.CreateFile(path, access, SvcNative.FileShareAll, IntPtr.Zero, SvcNative.OpenExisting, flags, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == SvcNative.ErrorFileNotFound || error == SvcNative.ErrorPathNotFound) return Verdict.Missing;
                    problem = "Không mở được " + path + ": " + SvcNative.DescribeError(error);
                    return error == SvcNative.ErrorAccessDenied ? Verdict.Untrusted : Verdict.Failed;
                }
                if (!SvcNative.GetFileInformationByHandle(handle, out SvcNative.ByHandleFileInformation info))
                {
                    problem = "Không đọc được thuộc tính của " + path + ": " + SvcNative.LastErrorText();
                    return Verdict.Failed;
                }
                var attributes = (FileAttributes)info.FileAttributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    problem = path + " là một liên kết (junction/symlink), không an toàn";
                    return Verdict.Untrusted;
                }
                if (((attributes & FileAttributes.Directory) != 0) != directory)
                {
                    problem = path + (directory ? " không phải là thư mục" : " không phải là tệp");
                    return Verdict.Untrusted;
                }
                if (!directory && info.NumberOfLinks > 1)
                {
                    problem = path + " có " + info.NumberOfLinks + " liên kết cứng, không an toàn";
                    return Verdict.Untrusted;
                }
                SecurityIdentifier owner = QueryOwner(handle, out int ownerError);
                if (owner == null)
                {
                    problem = "Không đọc được chủ sở hữu của " + path + ": " + SvcNative.DescribeError(ownerError);
                    return Verdict.Failed;
                }
                if (trustedOwner != null && !trustedOwner(owner))
                {
                    problem = path + " thuộc sở hữu của " + DescribeSid(owner) + ", không an toàn";
                    return Verdict.Untrusted;
                }
                if (SvcNative.SetKernelObjectSecurity(handle, SvcNative.OwnerSecurityInformation | SvcNative.DaclSecurityInformation, DescriptorBytes(security, SvcSecurity.AdministratorsSid)))
                    return Verdict.Secured;
                int setError = Marshal.GetLastWin32Error();
                if (setError == SvcNative.ErrorInvalidOwner || setError == SvcNative.ErrorAccessDenied)
                {
                    if (SvcNative.SetKernelObjectSecurity(handle, SvcNative.DaclSecurityInformation, DescriptorBytes(security, null)))
                        return Verdict.Secured;
                    setError = Marshal.GetLastWin32Error();
                }
                problem = "Không đặt được quyền truy cập cho " + path + ": " + SvcNative.DescribeError(setError);
                return Verdict.Failed;
            }
        }

        private static SecurityIdentifier QueryOwner(SafeFileHandle handle, out int error)
        {
            error = 0;
            SvcNative.GetKernelObjectSecurity(handle, SvcNative.OwnerSecurityInformation, null, 0, out uint needed);
            if (needed == 0 || needed > 65536)
            {
                error = Marshal.GetLastWin32Error();
                return null;
            }
            var buffer = new byte[needed];
            if (!SvcNative.GetKernelObjectSecurity(handle, SvcNative.OwnerSecurityInformation, buffer, needed, out needed))
            {
                error = Marshal.GetLastWin32Error();
                return null;
            }
            return new RawSecurityDescriptor(buffer, 0).Owner;
        }

        private static byte[] DescriptorBytes(ObjectSecurity security, SecurityIdentifier owner)
        {
            var raw = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0)
            {
                Owner = owner,
                Group = null
            };
            var bytes = new byte[raw.BinaryLength];
            raw.GetBinaryForm(bytes, 0);
            return bytes;
        }

        private static bool RemoveUntrusted(string path, List<string> notes)
        {
            uint attributes = SvcNative.GetFileAttributes(path);
            if (attributes == SvcNative.InvalidFileAttributes) return true;
            bool isDirectory = (attributes & (uint)FileAttributes.Directory) != 0;
            bool isLink = (attributes & (uint)FileAttributes.ReparsePoint) != 0;
            if (isLink || !isDirectory)
            {
                bool removed = isDirectory ? SvcNative.RemoveDirectory(path) : SvcNative.DeleteFile(path);
                if (removed)
                {
                    notes.Add("Đã xóa " + path);
                    return true;
                }
            }
            string aside = path + ".untrusted-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            if (SvcNative.MoveFileEx(path, aside, 0))
            {
                notes.Add("Đã chuyển " + path + " sang " + aside);
                return true;
            }
            int error = Marshal.GetLastWin32Error();
            if (error == SvcNative.ErrorFileNotFound || error == SvcNative.ErrorPathNotFound) return true;
            notes.Add("Không gỡ được " + path + ": " + SvcNative.DescribeError(error));
            return false;
        }

        private static string DescribeSid(SecurityIdentifier sid)
        {
            try
            {
                return ((NTAccount)sid.Translate(typeof(NTAccount))).Value + " (" + sid.Value + ")";
            }
            catch
            {
                return sid.Value;
            }
        }
    }

    internal static class SvcSystemPolicy
    {
        private const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        private const string SoftwareSasValue = "SoftwareSASGeneration";

        public static bool EnsureSoftwareSas()
        {
            try
            {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = machine.CreateSubKey(PolicyKey))
                {
                    if (key == null) return false;
                    object value = key.GetValue(SoftwareSasValue);
                    int current = value is int number ? number : 0;
                    if (current == 1 || current == 3) return true;
                    key.SetValue(SoftwareSasValue, 3, RegistryValueKind.DWord);
                    Log.Info("Đã bật " + SoftwareSasValue + " = 3 để dịch vụ gửi được Ctrl+Alt+Del");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không bật được chính sách " + SoftwareSasValue, ex);
                return false;
            }
        }
    }
}
