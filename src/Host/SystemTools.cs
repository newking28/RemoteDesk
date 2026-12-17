using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteDesk
{
    internal sealed class HostSystemTools
    {
        public const string DeniedText = "Máy kia không cho phép dùng công cụ hệ thống";
        public const string CtrlAltDelUnavailableText = "Cần cài đặt dịch vụ RemoteDesk trên máy được điều khiển để gửi Ctrl+Alt+Del. Có thể dùng Ctrl+Shift+Esc để mở Task Manager.";
        public const string UserIdentityFailedText = "Không lấy được quyền của người dùng đang đăng nhập trên máy kia";
        public const string NoUserKillText = "Chưa có người dùng nào đăng nhập trên máy kia nên không thể kết thúc tiến trình";

        private static readonly object StaticLock = new object();
        private static string _osDescription;
        private static string _cpuName;

        private readonly bool _agent;
        private readonly bool _asSystem;
        private Dictionary<int, CpuSample> _cpuSamples = new Dictionary<int, CpuSample>();
        private long _cpuSampleMs;

        private struct CpuSample
        {
            public long CreationTime;
            public long TotalTime;
        }

        public HostSystemTools(bool agentMode)
        {
            _agent = agentMode;
            _asSystem = RunsAsSystem(agentMode);
        }

        public static bool RunsAsSystem(bool agentMode)
        {
            if (agentMode) return true;
            try
            {
                return ServiceBridge.IsAgentProcess || ServiceBridge.IsLocalSystem;
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được tài khoản đang chạy RemoteDesk: " + ex.Message);
                return true;
            }
        }

        public static Func<Action, string> UserRunner(bool agentMode)
        {
            if (!RunsAsSystem(agentMode)) return null;
            HostImpersonationWarmup.Begin();
            return RunAsLoggedOnUser;
        }

        public static string RunAsLoggedOnUser(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            bool ran = false;
            bool ok;
            string error;
            HostImpersonationWarmup.Ensure();
            try
            {
                ok = ServiceBridge.RunAsActiveUser(() =>
                {
                    ran = true;
                    action();
                }, out error);
            }
            catch (Exception ex) when (!ran)
            {
                Log.Warn("Không chạy được thao tác bằng quyền của người dùng đang đăng nhập: " + ex.Message);
                return UserIdentityFailedText;
            }
            if (ok && ran) return null;
            return string.IsNullOrEmpty(error) ? UserIdentityFailedText : error;
        }

        public static string OsDescription()
        {
            lock (StaticLock)
            {
                if (_osDescription != null) return _osDescription;
                string text = null;
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default))
                    using (var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        if (key != null)
                        {
                            string product = (key.GetValue("ProductName") as string ?? "").Trim();
                            string display = (key.GetValue("DisplayVersion") as string ?? key.GetValue("ReleaseId") as string ?? "").Trim();
                            string build = (key.GetValue("CurrentBuild") as string ?? key.GetValue("CurrentBuildNumber") as string ?? "").Trim();
                            int ubr = key.GetValue("UBR") is int u ? u : 0;
                            if (int.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out int buildNumber) && buildNumber >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
                                product = "Windows 11" + product.Substring("Windows 10".Length);
                            var sb = new StringBuilder(product.Length > 0 ? product : "Windows");
                            if (display.Length > 0) sb.Append(' ').Append(display);
                            if (build.Length > 0)
                            {
                                sb.Append(" (build ").Append(build);
                                if (ubr > 0) sb.Append('.').Append(ubr.ToString(CultureInfo.InvariantCulture));
                                sb.Append(')');
                            }
                            text = sb.ToString();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được tên hệ điều hành: " + ex.Message);
                }
                if (string.IsNullOrWhiteSpace(text)) text = Environment.OSVersion.VersionString;
                _osDescription = text;
                return text;
            }
        }

        public static string CpuName()
        {
            lock (StaticLock)
            {
                if (_cpuName != null) return _cpuName;
                string text = "";
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default))
                    using (var key = root.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    {
                        text = key?.GetValue("ProcessorNameString") as string ?? "";
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được tên CPU: " + ex.Message);
                }
                text = CollapseSpaces(text);
                if (text.Length == 0) text = "Không rõ";
                _cpuName = text;
                return text;
            }
        }

        public static string InteractiveUserName(bool agentMode)
        {
            try
            {
                if (agentMode)
                {
                    string user = HostNative.QuerySessionString(HostNative.WtsCurrentSession, HostNative.WtsUserName);
                    if (string.IsNullOrEmpty(user)) return "(chưa đăng nhập)";
                    string domain = HostNative.QuerySessionString(HostNative.WtsCurrentSession, HostNative.WtsDomainName);
                    if (string.IsNullOrEmpty(domain) || string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return user;
                    return domain + "\\" + user;
                }
                string name = Environment.UserName;
                string userDomain = Environment.UserDomainName;
                if (string.IsNullOrEmpty(userDomain) || string.Equals(userDomain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return name;
                return userDomain + "\\" + name;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được tên người dùng: " + ex.Message);
                return Environment.UserName;
            }
        }

        private static string CollapseSpaces(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            bool space = false;
            foreach (char c in text.Trim())
            {
                if (char.IsWhiteSpace(c))
                {
                    if (!space) sb.Append(' ');
                    space = true;
                }
                else
                {
                    sb.Append(c);
                    space = false;
                }
            }
            return sb.ToString();
        }

        private static string Architecture()
        {
            try
            {
                if (HostNative.IsWow64Process2(HostNative.GetCurrentProcess(), out ushort _, out ushort native))
                {
                    switch (native)
                    {
                        case HostNative.MachineAmd64: return "64-bit (x64)";
                        case HostNative.MachineArm64: return "64-bit (ARM64)";
                        case HostNative.MachineI386: return "32-bit (x86)";
                        case HostNative.MachineArm: return "32-bit (ARM)";
                    }
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được kiến trúc máy: " + ex.Message);
            }
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            if (arch.Equals("ARM64", StringComparison.OrdinalIgnoreCase)) return "64-bit (ARM64)";
            return Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit (x86)";
        }

        private static string DurationText(TimeSpan t)
        {
            var parts = new List<string>(3);
            if (t.Days > 0) parts.Add(t.Days + " ngày");
            if (t.Hours > 0 || t.Days > 0) parts.Add(t.Hours + " giờ");
            parts.Add(t.Minutes + " phút");
            return string.Join(" ", parts);
        }

        private static string MacText(PhysicalAddress address)
        {
            byte[] bytes = address?.GetAddressBytes();
            if (bytes == null || bytes.Length == 0) return "";
            var sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append('-');
                sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public SysInfoResultMsg BuildSysInfo(int requestId)
        {
            var result = new SysInfoResultMsg { RequestId = requestId };
            var items = result.Items;
            void Add(string key, Func<string> value)
            {
                string text;
                try { text = value(); }
                catch (Exception ex) { text = "Không đọc được (" + ex.Message + ")"; }
                if (!string.IsNullOrEmpty(text)) items.Add(new InfoItem(key, text));
            }
            Add("Tên máy", () => Environment.MachineName);
            Add("Người dùng", () => InteractiveUserName(_agent));
            Add("Hệ điều hành", OsDescription);
            Add("Kiến trúc", Architecture);
            Add("CPU", CpuName);
            Add("Số luồng CPU", () => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
            var memory = new HostNative.MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(HostNative.MemoryStatusEx)) };
            bool hasMemory = false;
            try { hasMemory = HostNative.GlobalMemoryStatusEx(ref memory); } catch { }
            if (hasMemory)
            {
                Add("RAM tổng", () => Fmt.Bytes((long)memory.TotalPhys));
                Add("RAM còn trống", () => Fmt.Bytes((long)memory.AvailPhys) + " (đang dùng " + memory.MemoryLoad + "%)");
            }
            Add("Thời gian hoạt động", () => DurationText(TimeSpan.FromMilliseconds(HostNative.GetTickCount64())));
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                        string label = "";
                        try { label = drive.VolumeLabel; } catch { }
                        string format = "";
                        try { format = drive.DriveFormat; } catch { }
                        string key = "Ổ đĩa " + drive.Name + (string.IsNullOrWhiteSpace(label) ? "" : " (" + label.Trim() + ")");
                        string value = "Trống " + Fmt.Bytes(drive.AvailableFreeSpace) + " / " + Fmt.Bytes(drive.TotalSize) + (format.Length > 0 ? " · " + format : "");
                        items.Add(new InfoItem(key, value));
                    }
                    catch (Exception ex)
                    {
                        items.Add(new InfoItem("Ổ đĩa " + drive.Name, "Không đọc được (" + ex.Message + ")"));
                    }
                }
            }
            catch (Exception ex)
            {
                items.Add(new InfoItem("Ổ đĩa", "Không đọc được (" + ex.Message + ")"));
            }
            AddNetworkItems(items);
            Add("Màn hình", DescribeMonitors);
            Add("Pin", DescribeBattery);
            Add("Múi giờ", () => TimeZoneInfo.Local.DisplayName);
            Add("Giờ trên máy", () => DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture));
            Add("Phiên bản RemoteDesk", () => ProtocolInfo.AppVersion);
            Add(".NET Framework", () => Environment.Version.ToString());
            Add("Chế độ", () => _agent ? "Dịch vụ (hỗ trợ màn hình UAC, khóa máy, Ctrl+Alt+Del)" : "Ứng dụng");
            return result;
        }

        private static void AddNetworkItems(List<InfoItem> items)
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (nic.OperationalStatus != OperationalStatus.Up) continue;
                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                        var addresses = new List<string>();
                        foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                        {
                            if (unicast.Address.AddressFamily == AddressFamily.InterNetwork) addresses.Add(unicast.Address.ToString());
                        }
                        if (addresses.Count == 0) continue;
                        string mac = MacText(nic.GetPhysicalAddress());
                        string value = "IPv4 " + string.Join(", ", addresses) + (mac.Length > 0 ? " · MAC " + mac : "");
                        items.Add(new InfoItem("Mạng: " + nic.Name, value));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Không đọc được thông tin card mạng: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                items.Add(new InfoItem("Mạng", "Không đọc được (" + ex.Message + ")"));
            }
        }

        private static string DescribeMonitors()
        {
            var list = Monitors.Enumerate();
            var parts = new List<string>(list.Count);
            foreach (var m in list) parts.Add(m.Width + "x" + m.Height + (m.Primary ? " (chính)" : ""));
            return list.Count + " màn hình: " + string.Join(", ", parts);
        }

        private static string DescribeBattery()
        {
            var status = SystemInformation.PowerStatus;
            var charge = status.BatteryChargeStatus;
            if ((charge & BatteryChargeStatus.NoSystemBattery) != 0) return "Không có pin (dùng điện trực tiếp)";
            if (charge == BatteryChargeStatus.Unknown) return "Không rõ";
            var sb = new StringBuilder();
            float percent = status.BatteryLifePercent;
            if (percent >= 0f && percent <= 1f) sb.Append((int)Math.Round(percent * 100)).Append('%');
            else sb.Append("Không rõ mức pin");
            if ((charge & BatteryChargeStatus.Charging) != 0) sb.Append(" — đang sạc");
            else if (status.PowerLineStatus == PowerLineStatus.Online) sb.Append(" — đang cắm điện");
            else sb.Append(" — đang dùng pin");
            int remaining = status.BatteryLifeRemaining;
            if (remaining > 0 && status.PowerLineStatus != PowerLineStatus.Online)
            {
                var t = TimeSpan.FromSeconds(remaining);
                sb.Append(", còn khoảng ");
                if (t.TotalHours >= 1) sb.Append((int)t.TotalHours).Append(" giờ ");
                sb.Append(t.Minutes).Append(" phút");
            }
            return sb.ToString();
        }

        private static Dictionary<int, string> CollectWindowTitles()
        {
            var titles = new Dictionary<int, string>();
            var buffer = new StringBuilder(512);
            HostNative.EnumWindowsProc callback = (hwnd, lParam) =>
            {
                try
                {
                    if (!HostNative.IsWindowVisible(hwnd)) return true;
                    if (HostNative.GetWindow(hwnd, HostNative.GetWindowOwner) != IntPtr.Zero) return true;
                    int length = HostNative.GetWindowTextLength(hwnd);
                    if (length <= 0) return true;
                    HostNative.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == 0 || titles.ContainsKey((int)pid)) return true;
                    buffer.Clear();
                    buffer.EnsureCapacity(Math.Min(length + 1, 2048));
                    if (HostNative.GetWindowText(hwnd, buffer, buffer.Capacity) > 0) titles[(int)pid] = buffer.ToString();
                }
                catch
                {
                }
                return true;
            };
            try
            {
                HostNative.EnumWindows(callback, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Log.Warn("Không liệt kê được cửa sổ: " + ex.Message);
            }
            GC.KeepAlive(callback);
            return titles;
        }

        private static bool TryGetCpuTimes(int pid, out CpuSample sample)
        {
            sample = default(CpuSample);
            if (pid <= 0) return false;
            IntPtr handle = HostNative.OpenProcess(HostNative.ProcessQueryLimitedInformation, false, (uint)pid);
            if (handle == IntPtr.Zero) return false;
            try
            {
                if (!HostNative.GetProcessTimes(handle, out long creation, out long exit, out long kernel, out long user)) return false;
                sample.CreationTime = creation;
                sample.TotalTime = kernel + user;
                return true;
            }
            finally
            {
                HostNative.CloseHandle(handle);
            }
        }

        public ProcListResultMsg ListProcesses(int requestId)
        {
            var result = new ProcListResultMsg { RequestId = requestId };
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception ex)
            {
                result.Error = "Không lấy được danh sách tiến trình: " + ex.Message;
                return result;
            }
            var titles = CollectWindowTitles();
            long now = Clock.NowMs;
            double elapsedMs = _cpuSampleMs > 0 ? now - _cpuSampleMs : 0;
            int cpuCount = Math.Max(1, Environment.ProcessorCount);
            var samples = new Dictionary<int, CpuSample>(processes.Length);
            foreach (var process in processes)
            {
                try
                {
                    int pid = process.Id;
                    var info = new ProcInfo { Pid = pid };
                    try { info.Name = process.ProcessName ?? ""; } catch { info.Name = ""; }
                    if (pid == 0 && info.Name.Length == 0) info.Name = "Idle";
                    try { info.MemoryBytes = process.WorkingSet64; } catch { }
                    try { info.SessionId = process.SessionId; } catch { }
                    if (titles.TryGetValue(pid, out string title)) info.Title = title;
                    if (TryGetCpuTimes(pid, out CpuSample sample))
                    {
                        samples[pid] = sample;
                        if (elapsedMs > 0 && _cpuSamples.TryGetValue(pid, out CpuSample previous) && previous.CreationTime == sample.CreationTime && sample.TotalTime >= previous.TotalTime)
                        {
                            double percent = (sample.TotalTime - previous.TotalTime) / 10000.0 / elapsedMs / cpuCount * 100.0;
                            info.CpuPercent = Math.Round(Math.Max(0, Math.Min(100, percent)), 1);
                        }
                    }
                    result.Processes.Add(info);
                }
                catch (Exception)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
            _cpuSamples = samples;
            _cpuSampleMs = now;
            result.Processes.Sort((a, b) =>
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Pid.CompareTo(b.Pid);
            });
            return result;
        }

        public ActionResultMsg KillProcess(int requestId, int pid)
        {
            if (pid <= 4) return ActionResultMsg.Fail(requestId, "Không thể kết thúc tiến trình hệ thống này");
            int ownPid;
            using (var self = Process.GetCurrentProcess()) ownPid = self.Id;
            if (pid == ownPid) return ActionResultMsg.Fail(requestId, "Không thể kết thúc chính RemoteDesk từ xa");
            if (_asSystem) return KillAsLoggedOnUser(requestId, pid);
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    string name = "";
                    try { name = process.ProcessName; } catch { }
                    process.Kill();
                    process.WaitForExit(3000);
                    Log.Info("Đã kết thúc tiến trình " + name + " (PID " + pid + ") theo yêu cầu từ xa");
                    return ActionResultMsg.Success(requestId, "Đã kết thúc tiến trình " + name + " (PID " + pid + ")");
                }
            }
            catch (ArgumentException)
            {
                return ActionResultMsg.Fail(requestId, "Tiến trình không còn tồn tại");
            }
            catch (InvalidOperationException)
            {
                return ActionResultMsg.Fail(requestId, "Tiến trình đã kết thúc");
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 5) return ActionResultMsg.Fail(requestId, "Không đủ quyền để kết thúc tiến trình này");
                return ActionResultMsg.Fail(requestId, "Không kết thúc được tiến trình: " + ex.Message);
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(requestId, "Không kết thúc được tiến trình: " + ex.Message);
            }
        }

        private static ActionResultMsg KillAsLoggedOnUser(int requestId, int pid)
        {
            ActionResultMsg result = null;
            string note = null;
            bool ran;
            string error;
            try
            {
                HostImpersonationWarmup.Ensure();
                ran = ServiceBridge.RunAsActiveUser(() => result = KillWithCurrentIdentity(requestId, pid, out note), out error);
            }
            catch (Exception ex)
            {
                Log.Warn("Không kết thúc được tiến trình PID " + pid + " bằng quyền của người dùng đang đăng nhập: " + ex.Message);
                return ActionResultMsg.Fail(requestId, "Không kết thúc được tiến trình: " + ex.Message);
            }
            if (ran && result != null)
            {
                if (note != null)
                {
                    if (result.Ok) Log.Info(note);
                    else Log.Warn(note);
                }
                return result;
            }
            if (error == ServiceBridge.NoActiveUserText)
            {
                Log.Warn("Từ chối kết thúc tiến trình PID " + pid + " theo yêu cầu từ xa vì chưa có người dùng nào đăng nhập");
                return ActionResultMsg.Fail(requestId, NoUserKillText);
            }
            Log.Warn("Không lấy được quyền của người dùng đang đăng nhập để kết thúc tiến trình PID " + pid + ": " + error);
            return ActionResultMsg.Fail(requestId, string.IsNullOrEmpty(error) ? UserIdentityFailedText : error);
        }

        private static ActionResultMsg KillWithCurrentIdentity(int requestId, int pid, out string note)
        {
            note = null;
            IntPtr handle = HostNative.OpenProcess(HostNative.ProcessTerminate | HostNative.ProcessQueryLimitedInformation | HostNative.Synchronize, false, (uint)pid);
            if (handle == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == HostNative.ErrorInvalidParameter) return ActionResultMsg.Fail(requestId, "Tiến trình không còn tồn tại");
                if (code == HostNative.ErrorAccessDenied)
                {
                    note = "Từ chối kết thúc tiến trình PID " + pid + " theo yêu cầu từ xa vì người dùng đang đăng nhập không có quyền";
                    return ActionResultMsg.Fail(requestId, "Không đủ quyền để kết thúc tiến trình này");
                }
                return ActionResultMsg.Fail(requestId, "Không kết thúc được tiến trình: " + new Win32Exception(code).Message);
            }
            try
            {
                string name = "";
                int session;
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        try { name = process.ProcessName; } catch { }
                        session = process.SessionId;
                    }
                }
                catch (ArgumentException)
                {
                    return ActionResultMsg.Fail(requestId, "Tiến trình đã kết thúc");
                }
                catch (InvalidOperationException)
                {
                    return ActionResultMsg.Fail(requestId, "Tiến trình đã kết thúc");
                }
                if (!MayKillForUser(handle, session))
                {
                    note = "Từ chối kết thúc tiến trình " + name + " (PID " + pid + ") theo yêu cầu từ xa vì đây là tiến trình hệ thống hoặc của người dùng khác";
                    return ActionResultMsg.Fail(requestId, "Không thể kết thúc tiến trình hệ thống hoặc của người dùng khác");
                }
                if (!HostNative.TerminateProcess(handle, 1))
                {
                    int code = Marshal.GetLastWin32Error();
                    if (HostNative.WaitForSingleObject(handle, 0) == HostNative.WaitObject0) return ActionResultMsg.Fail(requestId, "Tiến trình đã kết thúc");
                    if (code == HostNative.ErrorAccessDenied) return ActionResultMsg.Fail(requestId, "Không đủ quyền để kết thúc tiến trình này");
                    return ActionResultMsg.Fail(requestId, "Không kết thúc được tiến trình: " + new Win32Exception(code).Message);
                }
                HostNative.WaitForSingleObject(handle, 3000);
                note = "Đã kết thúc tiến trình " + name + " (PID " + pid + ") theo yêu cầu từ xa bằng quyền của người dùng đang đăng nhập";
                return ActionResultMsg.Success(requestId, "Đã kết thúc tiến trình " + name + " (PID " + pid + ")");
            }
            finally
            {
                HostNative.CloseHandle(handle);
            }
        }

        private static bool MayKillForUser(IntPtr handle, int session)
        {
            try
            {
                int ownSession;
                using (var self = Process.GetCurrentProcess()) ownSession = self.SessionId;
                if (session != ownSession) return false;
                if (HostNative.IsCritical(handle)) return false;
                string sid = HostNative.GetProcessUserSid(handle);
                return sid != null && (sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-12-1-", StringComparison.Ordinal));
            }
            catch
            {
                return false;
            }
        }

        private static string Unquote(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length >= 2 && t[0] == '"' && t[t.Length - 1] == '"') t = t.Substring(1, t.Length - 2).Trim();
            return t;
        }

        public ActionResultMsg RunCommand(int requestId, string fileName, string arguments)
        {
            string file = Unquote(fileName);
            string args = (arguments ?? "").Trim();
            if (file.Length == 0) return ActionResultMsg.Fail(requestId, "Chưa nhập lệnh hoặc chương trình cần chạy");
            if (file.Length > 4096 || args.Length > 32000) return ActionResultMsg.Fail(requestId, "Lệnh quá dài");
            if (!_asSystem)
            {
                try { file = Environment.ExpandEnvironmentVariables(file); } catch { }
            }
            string shown = args.Length > 0 ? file + " " + args : file;
            if (_asSystem)
            {
                string error;
                bool ok;
                try
                {
                    HostImpersonationWarmup.Ensure();
                    ok = ServiceBridge.LaunchAsUser(file, args, null, true, out error);
                }
                catch (Exception ex)
                {
                    ok = false;
                    error = ex.Message;
                }
                if (ok)
                {
                    Log.Info("Đã chạy lệnh từ xa: " + file);
                    return ActionResultMsg.Success(requestId, "Đã chạy \"" + shown + "\" trên máy kia");
                }
                return ActionResultMsg.Fail(requestId, "Không chạy được \"" + shown + "\": " + (string.IsNullOrEmpty(error) ? "lỗi không xác định" : error));
            }
            try
            {
                var psi = new ProcessStartInfo(file, args) { UseShellExecute = true, ErrorDialog = false };
                try
                {
                    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(profile) && Directory.Exists(profile)) psi.WorkingDirectory = profile;
                }
                catch { }
                using (Process.Start(psi)) { }
                Log.Info("Đã chạy lệnh từ xa: " + file);
                return ActionResultMsg.Success(requestId, "Đã chạy \"" + shown + "\" trên máy kia");
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 2 || ex.NativeErrorCode == 3) return ActionResultMsg.Fail(requestId, "Không tìm thấy chương trình hoặc tệp \"" + file + "\"");
                if (ex.NativeErrorCode == 1223) return ActionResultMsg.Fail(requestId, "Người dùng máy kia đã hủy yêu cầu quyền quản trị");
                if (ex.NativeErrorCode == 1155) return ActionResultMsg.Fail(requestId, "Không có ứng dụng nào để mở \"" + file + "\"");
                return ActionResultMsg.Fail(requestId, "Không chạy được \"" + shown + "\": " + ex.Message);
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(requestId, "Không chạy được \"" + shown + "\": " + ex.Message);
            }
        }

        public bool SendCtrlAltDel(out string error)
        {
            if (!_agent)
            {
                error = CtrlAltDelUnavailableText;
                return false;
            }
            try
            {
                if (ServiceBridge.RequestSas(out error))
                {
                    Log.Info("Đã gửi Ctrl+Alt+Del theo yêu cầu từ xa");
                    error = null;
                    return true;
                }
                if (string.IsNullOrEmpty(error)) error = "Không gửi được Ctrl+Alt+Del";
                return false;
            }
            catch (Exception ex)
            {
                error = "Không gửi được Ctrl+Alt+Del: " + ex.Message;
                return false;
            }
        }

        public void ExecuteSystemAction(int requestId, byte action, Action<ActionResultMsg> reply, Action<string> reportFailure)
        {
            switch (action)
            {
                case SystemActionMsg.CtrlAltDel:
                    reply(SendCtrlAltDel(out string sasError) ? ActionResultMsg.Success(requestId, "Đã gửi Ctrl+Alt+Del") : ActionResultMsg.Fail(requestId, sasError));
                    return;
                case SystemActionMsg.Lock:
                    {
                        bool ok = HostNative.LockWorkStation();
                        int error = ok ? 0 : Marshal.GetLastWin32Error();
                        if (ok) Log.Info("Đã khóa máy theo yêu cầu từ xa");
                        reply(ok ? ActionResultMsg.Success(requestId, "Đã khóa máy kia") : ActionResultMsg.Fail(requestId, "Không khóa được máy (mã lỗi " + error + ")"));
                        return;
                    }
                case SystemActionMsg.Logoff:
                    {
                        reply(ActionResultMsg.Success(requestId, "Máy kia đang đăng xuất..."));
                        System.Threading.Thread.Sleep(800);
                        Log.Info("Đăng xuất theo yêu cầu từ xa");
                        bool ok;
                        int error;
                        if (_asSystem)
                        {
                            ok = HostNative.WTSLogoffSession(IntPtr.Zero, HostNative.WtsCurrentSession, false);
                        }
                        else
                        {
                            HostNative.EnableShutdownPrivilege();
                            ok = HostNative.ExitWindowsEx(HostNative.ExitWindowsLogoff | HostNative.ExitWindowsForceIfHung, HostNative.ShutdownReasonFlagPlanned);
                        }
                        error = ok ? 0 : Marshal.GetLastWin32Error();
                        if (!ok)
                        {
                            Log.Warn("Không đăng xuất được, mã lỗi " + error);
                            reportFailure?.Invoke("Không đăng xuất được máy kia (mã lỗi " + error + ")");
                        }
                        return;
                    }
                case SystemActionMsg.Restart:
                case SystemActionMsg.Shutdown:
                    reply(RunShutdown(requestId, action == SystemActionMsg.Restart));
                    return;
                case SystemActionMsg.Sleep:
                    {
                        reply(ActionResultMsg.Success(requestId, "Máy kia đang chuyển sang chế độ ngủ"));
                        System.Threading.Thread.Sleep(1000);
                        Log.Info("Chuyển sang chế độ ngủ theo yêu cầu từ xa");
                        bool ok = false;
                        try
                        {
                            HostNative.EnableShutdownPrivilege();
                            ok = Application.SetSuspendState(PowerState.Suspend, false, false);
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("Không chuyển được sang chế độ ngủ: " + ex.Message);
                        }
                        if (!ok) reportFailure?.Invoke("Máy kia không chuyển sang chế độ ngủ được");
                        return;
                    }
                default:
                    reply(ActionResultMsg.Fail(requestId, "Thao tác này không được hỗ trợ"));
                    return;
            }
        }

        private static ActionResultMsg RunShutdown(int requestId, bool restart)
        {
            string verb = restart ? "khởi động lại" : "tắt";
            try
            {
                string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
                var psi = new ProcessStartInfo(exe, restart ? "/r /t 5 /f" : "/s /t 5 /f")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var process = Process.Start(psi))
                {
                    if (process == null) return ActionResultMsg.Fail(requestId, "Không " + verb + " được máy kia");
                    if (process.WaitForExit(5000) && process.ExitCode != 0)
                        return ActionResultMsg.Fail(requestId, "Không " + verb + " được máy kia (mã lỗi " + process.ExitCode + ")");
                }
                Log.Info("Đã yêu cầu " + verb + " máy theo yêu cầu từ xa");
                return ActionResultMsg.Success(requestId, "Máy kia sẽ " + verb + " sau 5 giây");
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(requestId, "Không " + verb + " được máy kia: " + ex.Message);
            }
        }
    }
}
