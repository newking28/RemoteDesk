using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    public static class Ui
    {
        private static Control _control;
        private static int _threadId = -1;

        public static bool IsInitialized => _control != null;

        public static void Init(Control marshal)
        {
            _control = marshal;
            _threadId = Thread.CurrentThread.ManagedThreadId;
            if (!marshal.IsHandleCreated) marshal.CreateControl();
            IntPtr unused = marshal.Handle;
        }

        public static bool IsUiThread => Thread.CurrentThread.ManagedThreadId == _threadId;

        private static int _dropReported;

        public static void Post(Action action)
        {
            TryPost(action);
        }

        public static bool TryPost(Action action)
        {
            if (action == null) return false;
            var c = _control;
            if (c == null || c.IsDisposed)
            {
                ReportDrop();
                return false;
            }
            try
            {
                c.BeginInvoke(new Action(() =>
                {
                    try { action(); }
                    catch (Exception ex) { Log.Error("Lỗi trên luồng giao diện", ex); }
                }));
                return true;
            }
            catch (InvalidOperationException)
            {
                ReportDrop();
                return false;
            }
        }

        private static void ReportDrop()
        {
            if (Interlocked.Exchange(ref _dropReported, 1) == 0) Log.Warn("Bỏ qua thao tác giao diện vì luồng giao diện không còn nhận lệnh");
        }

        public static void Invoke(Action action)
        {
            if (action == null) return;
            if (IsUiThread || _control == null)
            {
                action();
                return;
            }
            var c = _control;
            if (c.IsDisposed) return;
            try { c.Invoke(action); }
            catch (InvalidOperationException) { }
        }

        public static T Invoke<T>(Func<T> func)
        {
            if (IsUiThread || _control == null) return func();
            var c = _control;
            if (c.IsDisposed) return default(T);
            try { return (T)c.Invoke(func); }
            catch (InvalidOperationException) { return default(T); }
        }
    }

    public static class Clock
    {
        public static long NowMs => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
    }

    public static class Deflate
    {
        public static byte[] Compress(byte[] data, int offset, int count, CompressionLevel level = CompressionLevel.Fastest)
        {
            using (var ms = new MemoryStream(count / 2 + 64))
            {
                using (var ds = new DeflateStream(ms, level, true))
                {
                    if (count > 0) ds.Write(data, offset, count);
                }
                return ms.ToArray();
            }
        }

        public static byte[] Decompress(byte[] data, int offset, int count, int expectedLength)
        {
            if (expectedLength < 0) throw new ProtocolException("Invalid length");
            var result = new byte[expectedLength];
            if (expectedLength == 0) return result;
            using (var ms = new MemoryStream(data, offset, count, false))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            {
                int pos = 0;
                while (pos < expectedLength)
                {
                    int n = ds.Read(result, pos, expectedLength - pos);
                    if (n <= 0) break;
                    pos += n;
                }
                if (pos != expectedLength) throw new ProtocolException("Dữ liệu nén không hợp lệ");
            }
            return result;
        }
    }

    public static class IdGen
    {
        private const string PasswordAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";

        public static string MachineId() => MachineId(MachineIdentity.Current);

        internal static string MachineId(MachineIdentity machine)
        {
            string seed = null;
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    seed = k?.GetValue("MachineGuid") as string;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(seed)) seed = Environment.MachineName;
            string hardware = machine?.Seed ?? "";
            if (hardware.Length > 0) seed += "|" + hardware;
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes("RemoteDesk-ID|" + seed.ToLowerInvariant()));
                return IdFromNumber(BitConverter.ToUInt64(h, 0));
            }
        }

        public static string RandomId() => IdFromNumber(BitConverter.ToUInt64(RandomBytes(8), 0));

        private static string IdFromNumber(ulong number) => (100000000UL + number % 900000000UL).ToString(CultureInfo.InvariantCulture);

        public static byte[] RandomBytes(int count)
        {
            var b = new byte[count];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return b;
        }

        public static string RandomHex(int bytes)
        {
            var b = RandomBytes(bytes);
            var sb = new StringBuilder(bytes * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        public static string NewPassword(int length)
        {
            if (length < 4) length = 4;
            var sb = new StringBuilder(length);
            using (var rng = new RNGCryptoServiceProvider())
            {
                var one = new byte[1];
                int limit = 256 - 256 % PasswordAlphabet.Length;
                while (sb.Length < length)
                {
                    rng.GetBytes(one);
                    if (one[0] >= limit) continue;
                    sb.Append(PasswordAlphabet[one[0] % PasswordAlphabet.Length]);
                }
            }
            return sb.ToString();
        }

        public static string NormalizePassword(string password) => (password ?? "").Trim().ToLowerInvariant();

        public static string NormalizeId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if (c == ' ' || c == '-' || c == ' ') continue;
                if (c < '0' || c > '9') return null;
                sb.Append(c);
            }
            return sb.Length == 9 ? sb.ToString() : null;
        }

        public static string FormatId(string id)
        {
            string n = NormalizeId(id);
            if (n == null) return id ?? "";
            return n.Substring(0, 3) + " " + n.Substring(3, 3) + " " + n.Substring(6, 3);
        }
    }

    public sealed class MachineIdentity
    {
        private const uint RawSmbios = 0x52534D42;
        private const uint StorageQueryProperty = 0x002D1400;
        private const int MaxNetworkDigests = 8;

        private static readonly Guid[] PlaceholderBoardIds =
        {
            new Guid("03000200-0400-0500-0006-000700080009"),
            new Guid("00020003-0004-0005-0006-000700080009"),
            new Guid("12345678-1234-5678-90ab-cddeefaabbcc"),
            new Guid("03020100-0504-0706-0809-0a0b0c0d0e0f"),
            new Guid("00010203-0405-0607-0809-0a0b0c0d0e0f"),
            new Guid("10000000-0000-8000-0040-000000000000")
        };

        private static readonly string[] VirtualMacPrefixes = { "00155D", "005056", "000C29", "000569", "001C14", "080027", "00163E", "001C42", "0003FF", "00FF" };

        private static readonly string[] VirtualAdapterWords = { "virtual", "vpn", "tap-", "wintun", "wireguard", "fortinet", "anyconnect", "loopback" };

        private static readonly Lazy<MachineIdentity> Cached = new Lazy<MachineIdentity>(Read);

        private readonly string _board;
        private readonly string _disk;
        private readonly string[] _network;

        internal MachineIdentity(string board, string disk, string[] network)
        {
            _board = board ?? "";
            _disk = disk ?? "";
            _network = network ?? new string[0];
        }

        public static MachineIdentity Current => Cached.Value;

        public bool IsEmpty => _board.Length == 0 && _disk.Length == 0 && _network.Length == 0;

        internal string Seed => _board.Length == 0 && _disk.Length == 0 ? "" : _board + "|" + _disk;

        public override string ToString() => "b:" + _board + ";d:" + _disk + ";n:" + string.Join(",", _network);

        public static MachineIdentity Parse(string text)
        {
            string board = "";
            string disk = "";
            var network = new List<string>();
            foreach (string part in (text ?? "").Split(';'))
            {
                if (part.Length < 2 || part[1] != ':') continue;
                string value = part.Substring(2);
                if (part[0] == 'b' && IsDigest(value)) board = value;
                else if (part[0] == 'd' && IsDigest(value)) disk = value;
                else if (part[0] == 'n') network.AddRange(value.Split(',').Where(IsDigest).Take(MaxNetworkDigests));
            }
            return new MachineIdentity(board, disk, network.ToArray());
        }

        public bool IsOtherMachineThan(MachineIdentity stored)
        {
            bool board = _board.Length > 0 && stored._board.Length > 0;
            bool disk = _disk.Length > 0 && stored._disk.Length > 0;
            bool network = _network.Length > 0 && stored._network.Length > 0;
            if (board && _board == stored._board) return false;
            if (disk && _disk == stored._disk) return false;
            if (network && _network.Intersect(stored._network, StringComparer.Ordinal).Any()) return false;
            return board || (disk && network);
        }

        internal MachineIdentity MergedWith(MachineIdentity stored)
        {
            string[] network = _network.All(x => stored._network.Contains(x, StringComparer.Ordinal))
                ? stored._network
                : _network.Union(stored._network, StringComparer.Ordinal).Take(MaxNetworkDigests).ToArray();
            return new MachineIdentity(_board.Length > 0 ? _board : stored._board, _disk.Length > 0 ? _disk : stored._disk, network);
        }

        internal static string Digest(string kind, string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("RemoteDesk-HW|" + kind + "|" + value));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool IsDigest(string value) => value.Length == 16 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        private static MachineIdentity Read()
        {
            string board = Part("bo mạch", () => BoardId(ReadSmbios()));
            string disk = Part("ổ đĩa hệ thống", () => DiskId(ReadSystemDiskDescriptor()));
            string[] network = new string[0];
            try { network = ReadNetwork(); }
            catch (Exception ex) { Log.Warn("Không đọc được card mạng để nhận diện máy: " + ex.Message); }
            return new MachineIdentity(board.Length > 0 ? Digest("board", board) : "", disk.Length > 0 ? Digest("disk", disk) : "", network);
        }

        private static string Part(string name, Func<string> read)
        {
            try { return read() ?? ""; }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được " + name + " để nhận diện máy: " + ex.Message);
                return "";
            }
        }

        private static byte[] ReadSmbios()
        {
            uint size = GetSystemFirmwareTable(RawSmbios, 0, null, 0);
            if (size < 8 || size > 1 << 20) return null;
            var buffer = new byte[size];
            uint read = GetSystemFirmwareTable(RawSmbios, 0, buffer, size);
            return read >= 8 && read <= size ? buffer : null;
        }

        internal static string BoardId(byte[] raw)
        {
            if (raw == null || raw.Length < 8) return "";
            int end = (int)Math.Min(raw.Length, 8L + BitConverter.ToUInt32(raw, 4));
            int pos = 8;
            while (pos + 4 <= end)
            {
                int type = raw[pos];
                int length = raw[pos + 1];
                if (length < 4 || pos + length > end) return "";
                if (type == 1 && length >= 24)
                {
                    var bytes = new byte[16];
                    Buffer.BlockCopy(raw, pos + 8, bytes, 0, 16);
                    if (bytes.All(b => b == bytes[0])) return "";
                    var id = new Guid(bytes);
                    return PlaceholderBoardIds.Contains(id) ? "" : id.ToString("N");
                }
                pos += length;
                while (pos + 1 < end && (raw[pos] != 0 || raw[pos + 1] != 0)) pos++;
                pos += 2;
            }
            return "";
        }

        private static byte[] ReadSystemDiskDescriptor()
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return null;
            using (SafeFileHandle handle = CreateFile(@"\\.\" + root.Substring(0, 2), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (handle.IsInvalid) return null;
                var output = new byte[2048];
                if (!DeviceIoControl(handle, StorageQueryProperty, new byte[12], 12, output, output.Length, out int returned, IntPtr.Zero) || returned < 36) return null;
                Array.Resize(ref output, returned);
                return output;
            }
        }

        internal static string DiskId(byte[] descriptor)
        {
            if (descriptor == null || descriptor.Length < 36) return "";
            string serial = DescriptorText(descriptor, 24);
            if (serial.Length < 4 || serial.All(c => c == serial[0])) return "";
            return DescriptorText(descriptor, 16) + "|" + serial;
        }

        private static string DescriptorText(byte[] descriptor, int field)
        {
            int start = BitConverter.ToInt32(descriptor, field);
            if (start < 36 || start >= descriptor.Length) return "";
            int end = start;
            while (end < descriptor.Length && descriptor[end] != 0) end++;
            return Encoding.ASCII.GetString(descriptor, start, end - start).Trim();
        }

        private static string[] ReadNetwork()
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                switch (adapter.NetworkInterfaceType)
                {
                    case NetworkInterfaceType.Ethernet:
                    case NetworkInterfaceType.GigabitEthernet:
                    case NetworkInterfaceType.FastEthernetT:
                    case NetworkInterfaceType.FastEthernetFx:
                    case NetworkInterfaceType.Wireless80211:
                        break;
                    default:
                        continue;
                }
                string mac = adapter.GetPhysicalAddress().ToString();
                if (IsHardwareAdapter(mac, adapter.Description)) found.Add(Digest("mac", mac));
            }
            return found.Take(MaxNetworkDigests).ToArray();
        }

        internal static bool IsHardwareAdapter(string mac, string description)
        {
            if (mac == null || mac.Length != 12 || mac.All(c => c == mac[0])) return false;
            if (!byte.TryParse(mac.Substring(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte first) || (first & 3) != 0) return false;
            if (VirtualMacPrefixes.Any(p => mac.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
            return !VirtualAdapterWords.Any(w => (description ?? "").IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[] buffer, uint size);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
    }

    public static class SafeText
    {
        public static string Line(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, maxChars + 1));
            foreach (char c in text)
            {
                if (IsBidiControl(c)) continue;
                if (sb.Length == 0 && char.IsWhiteSpace(c)) continue;
                sb.Append(char.IsControl(c) ? ' ' : c);
                if (sb.Length > maxChars) break;
            }
            if (sb.Length > maxChars) sb.Length = char.IsHighSurrogate(sb[maxChars - 1]) ? maxChars - 1 : maxChars;
            return sb.ToString().Trim();
        }

        public static bool IsBidiControl(char c)
        {
            return c == '\u200E' || c == '\u200F' || c == '\u061C' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');
        }
    }

    public static class Fmt
    {
        public static string Bytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double v = bytes / 1024.0;
            if (v < 1024) return v.ToString("0.#") + " KB";
            v /= 1024;
            if (v < 1024) return v.ToString("0.#") + " MB";
            v /= 1024;
            return v.ToString("0.##") + " GB";
        }

        public static string Speed(double bytesPerSecond) => Bytes((long)bytesPerSecond) + "/s";

        public static string Duration(TimeSpan t)
        {
            if (t.TotalHours >= 1) return ((int)t.TotalHours).ToString("00") + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
            return t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
        }
    }

    public static class Dpapi
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RemoteDesk.v1");

        public static string Protect(string plain, bool machine)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, machine ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(data);
        }

        public static string Unprotect(string protectedText, bool machine)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, machine ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch (Exception ex)
            {
                Log.Warn("Không giải mã được dữ liệu bảo vệ: " + ex.Message);
                return null;
            }
        }
    }

    public static class Dpi
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static float _scale = -1;

        public static void Enable()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
            }
            catch { }
            try
            {
                if (SetProcessDpiAwareness(2) == 0) return;
            }
            catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        public static float Scale
        {
            get
            {
                if (_scale > 0) return _scale;
                try
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
                }
                catch
                {
                    _scale = 1f;
                }
                if (_scale < 1f) _scale = 1f;
                return _scale;
            }
        }
    }

    public sealed class RunningInstance
    {
        public int ProcessId;
        public string Path = "";
        public long FileTime;
        public bool Elevated;
        public bool CanExitOnRequest;
    }

    public static class SingleInstance
    {
        private const int InfoSize = 4096;
        private const int InfoMagic = 0x31494452;
        private const int InfoHeaderSize = 24;

        internal static string Scope = @"Local\RemoteDesk.";

        private static Mutex _mutex;
        private static EventWaitHandle _event;
        private static EventWaitHandle _exitEvent;
        private static MemoryMappedFile _info;

        private static string MutexName => Scope + "SingleInstance.v1";
        private static string EventName => Scope + "Activate.v1";
        private static string ExitEventName => Scope + "Exit.v1";
        private static string InfoName => Scope + "Instance.v1";

        public static bool TryAcquire(int waitMs = 0)
        {
            long deadline = Clock.NowMs + waitMs;
            while (true)
            {
                if (AcquireOnce()) return true;
                if (Clock.NowMs >= deadline) return false;
                Thread.Sleep(100);
            }
        }

        private static bool AcquireOnce()
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out bool created);
                if (!created)
                {
                    _mutex.Dispose();
                    _mutex = null;
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được bản RemoteDesk đang chạy: " + ex.Message);
                return true;
            }
            _event = CreateActivationEvent();
            try { _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName); }
            catch (Exception ex) { Log.Warn("Không tạo được tín hiệu đóng ứng dụng: " + ex.Message); }
            try { Publish(); }
            catch (Exception ex) { Log.Warn("Không ghi được thông tin bản đang chạy: " + ex.Message); }
            return true;
        }

        private static EventWaitHandle CreateActivationEvent()
        {
            IntPtr descriptor = IntPtr.Zero;
            try
            {
                string user;
                using (var identity = WindowsIdentity.GetCurrent()) user = identity.User.Value;
                string sddl = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;" + user + ")(A;;0x100002;;;IU)S:(ML;;NW;;;ME)";
                if (ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out descriptor, IntPtr.Zero))
                {
                    var attributes = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Descriptor = descriptor };
                    SafeWaitHandle handle = CreateEvent(ref attributes, false, false, EventName);
                    if (!handle.IsInvalid)
                    {
                        var result = new EventWaitHandle(false, EventResetMode.AutoReset);
                        result.SafeWaitHandle.Dispose();
                        result.SafeWaitHandle = handle;
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không đặt được quyền cho tín hiệu mở ứng dụng: " + ex.Message);
            }
            finally
            {
                if (descriptor != IntPtr.Zero) LocalFree(descriptor);
            }
            try { return new EventWaitHandle(false, EventResetMode.AutoReset, EventName); }
            catch (Exception ex)
            {
                Log.Warn("Không tạo được tín hiệu mở ứng dụng: " + ex.Message);
                return null;
            }
        }

        private static void Publish()
        {
            byte[] path = Encoding.UTF8.GetBytes(Application.ExecutablePath);
            if (path.Length > InfoSize - InfoHeaderSize) return;
            int processId;
            using (var self = Process.GetCurrentProcess()) processId = self.Id;
            bool elevated;
            SecurityIdentifier user;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                user = identity.User;
                elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            var security = new MemoryMappedFileSecurity();
            security.AddAccessRule(new AccessRule<MemoryMappedFileRights>(user, MemoryMappedFileRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new AccessRule<MemoryMappedFileRights>(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), MemoryMappedFileRights.Read, AccessControlType.Allow));
            _info = MemoryMappedFile.CreateNew(InfoName, InfoSize, MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, security, HandleInheritability.None);
            using (var view = _info.CreateViewAccessor(0, InfoSize))
            {
                view.Write(4, processId);
                view.Write(8, elevated ? 1 : 0);
                view.Write(12, path.Length);
                view.Write(16, FileTimeOf(Application.ExecutablePath));
                view.WriteArray(InfoHeaderSize, path, 0, path.Length);
                view.Flush();
                view.Write(0, InfoMagic);
            }
        }

        public static long FileTimeOf(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; }
            catch { return 0; }
        }

        public static RunningInstance ReadRunning()
        {
            try
            {
                using (var file = MemoryMappedFile.OpenExisting(InfoName, MemoryMappedFileRights.Read))
                using (var view = file.CreateViewAccessor(0, InfoSize, MemoryMappedFileAccess.Read))
                {
                    if (view.ReadInt32(0) != InfoMagic) return null;
                    int length = view.ReadInt32(12);
                    if (length <= 0 || length > InfoSize - InfoHeaderSize) return null;
                    var path = new byte[length];
                    view.ReadArray(InfoHeaderSize, path, 0, length);
                    return new RunningInstance { ProcessId = view.ReadInt32(4), Elevated = view.ReadInt32(8) != 0, Path = Encoding.UTF8.GetString(path), FileTime = view.ReadInt64(16), CanExitOnRequest = true };
                }
            }
            catch
            {
                return null;
            }
        }

        public static bool SignalExisting(int processId = 0)
        {
            if (processId > 0)
            {
                try { AllowSetForegroundWindow(processId); } catch { }
            }
            return Signal(EventName);
        }

        public static bool SignalExit(int processId)
        {
            try { AllowSetForegroundWindow(processId); } catch { }
            return Signal(ExitEventName);
        }

        private static bool Signal(string name)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (var e = EventWaitHandle.OpenExisting(name)) return e.Set();
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    Thread.Sleep(100);
                }
                catch (Exception ex)
                {
                    Log.Warn("Không gửi được tín hiệu tới bản RemoteDesk đang chạy: " + ex.Message);
                    return false;
                }
            }
            return false;
        }

        public static void ListenForActivation(Action onActivate) => Listen(_event, onActivate, "SingleInstanceListener");

        public static void ListenForExit(Action onExit) => Listen(_exitEvent, onExit, "SingleInstanceExitListener");

        private static void Listen(EventWaitHandle ev, Action action, string name)
        {
            if (ev == null) return;
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        ev.WaitOne();
                        Ui.Post(action);
                    }
                    catch
                    {
                        return;
                    }
                }
            })
            { IsBackground = true, Name = name };
            t.Start();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            public int InheritHandle;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW")]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateEventW")]
        private static extern SafeWaitHandle CreateEvent(ref SecurityAttributes attributes, bool manualReset, bool initialState, string name);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);
    }

    public static class FirewallHelper
    {
        public static bool AddRules()
        {
            try
            {
                string exe = Application.ExecutablePath;
                RunNetsh("advfirewall firewall delete rule name=\"RemoteDesk\"");
                bool a = RunNetsh("advfirewall firewall add rule name=\"RemoteDesk\" dir=in action=allow program=\"" + exe + "\" enable=yes profile=any protocol=TCP");
                bool b = RunNetsh("advfirewall firewall add rule name=\"RemoteDesk\" dir=in action=allow program=\"" + exe + "\" enable=yes profile=any protocol=UDP");
                return a && b;
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được tường lửa", ex);
                return false;
            }
        }

        public static bool RunElevated(string arguments, int timeoutMs = 60000)
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit(timeoutMs)) return false;
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không chạy được với quyền quản trị: " + ex.Message);
                return false;
            }
        }

        public static bool AddRulesElevated() => RunElevated("--add-firewall");

        private static bool RunNetsh(string args)
        {
            var psi = new ProcessStartInfo("netsh.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode == 0;
            }
        }
    }

    public static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "RemoteDesk";

        public static bool IsEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue(ValueName) != null;
            }
            catch { return false; }
        }

        public static void Set(bool enabled)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled) k.SetValue(ValueName, "\"" + Application.ExecutablePath + "\" --minimized");
                    else k.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không đặt được khởi động cùng Windows", ex);
            }
        }
    }
}
