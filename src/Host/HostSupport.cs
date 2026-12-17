using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class HostWorker
    {
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();
        private readonly Thread _thread;
        private readonly string _name;
        private bool _stopping;

        public HostWorker(string name, bool sta, ThreadPriority priority)
        {
            _name = name;
            _thread = new Thread(Run) { IsBackground = true, Name = name, Priority = priority };
            if (sta) _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public bool Post(Action action)
        {
            if (action == null) return false;
            lock (_lock)
            {
                if (_stopping) return false;
                _queue.Enqueue(action);
                Monitor.Pulse(_lock);
            }
            return true;
        }

        public void Stop(bool discardPending, int waitMs)
        {
            lock (_lock)
            {
                _stopping = true;
                if (discardPending) _queue.Clear();
                Monitor.PulseAll(_lock);
            }
            if (Thread.CurrentThread != _thread && waitMs > 0)
            {
                try { _thread.Join(waitMs); } catch { }
            }
        }

        private void Run()
        {
            while (true)
            {
                Action action;
                lock (_lock)
                {
                    while (_queue.Count == 0 && !_stopping) Monitor.Wait(_lock);
                    if (_queue.Count == 0) return;
                    action = _queue.Dequeue();
                }
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi trong luồng " + _name, ex);
                }
            }
        }
    }

    internal static class HostTimerResolution
    {
        private static readonly object Lock = new object();
        private static int _references;

        public static void Acquire()
        {
            lock (Lock)
            {
                if (_references++ != 0) return;
                try
                {
                    if (!HostNative.SetPowerThrottling(HostNative.PowerThrottlingIgnoreTimerResolution | HostNative.PowerThrottlingExecutionSpeed, 0))
                        HostNative.SetPowerThrottling(HostNative.PowerThrottlingExecutionSpeed, 0);
                }
                catch (Exception ex) { Log.Warn("Không tắt được chế độ tiết kiệm năng lượng khi chia sẻ màn hình: " + ex.Message); }
                try { HostNative.timeBeginPeriod(1); }
                catch (Exception ex) { Log.Warn("Không tăng được độ phân giải bộ định thời: " + ex.Message); }
            }
        }

        public static void Release()
        {
            lock (Lock)
            {
                if (_references == 0) return;
                if (--_references != 0) return;
                try { HostNative.timeEndPeriod(1); }
                catch (Exception ex) { Log.Warn("Không trả lại độ phân giải bộ định thời: " + ex.Message); }
                try { HostNative.SetPowerThrottling(0, 0); }
                catch (Exception ex) { Log.Warn("Không trả lại chế độ tiết kiệm năng lượng: " + ex.Message); }
            }
        }
    }

    internal sealed class HostScreenMap
    {
        public readonly Rectangle Bounds;
        public readonly int FrameWidth;
        public readonly int FrameHeight;

        public HostScreenMap(Rectangle bounds, int frameWidth, int frameHeight)
        {
            Bounds = bounds;
            FrameWidth = Math.Max(1, frameWidth);
            FrameHeight = Math.Max(1, frameHeight);
        }

        public bool Matches(Rectangle bounds, int frameWidth, int frameHeight) =>
            Bounds == bounds && FrameWidth == frameWidth && FrameHeight == frameHeight;

        public void ToScreen(int frameX, int frameY, out int screenX, out int screenY)
        {
            double x = Bounds.X + (frameX + 0.5) * Bounds.Width / FrameWidth;
            double y = Bounds.Y + (frameY + 0.5) * Bounds.Height / FrameHeight;
            screenX = ClampToRange(x, Bounds.X, Bounds.Right - 1);
            screenY = ClampToRange(y, Bounds.Y, Bounds.Bottom - 1);
        }

        private static int ClampToRange(double value, int min, int max)
        {
            if (max < min) max = min;
            if (double.IsNaN(value) || value <= min) return min;
            if (value >= max) return max;
            return (int)Math.Floor(value);
        }

        public static int ScaledLength(int length, int scalePercent)
        {
            int scale = Math.Max(25, Math.Min(100, scalePercent));
            return Math.Max(1, (int)(((long)length * scale + 50) / 100));
        }
    }

    internal static class HostAddress
    {
        private const string RelayPrefix = "relay:";

        public static string StripRelayPrefix(string description)
        {
            string text = (description ?? "").Trim();
            if (text.StartsWith(RelayPrefix, StringComparison.OrdinalIgnoreCase)) text = text.Substring(RelayPrefix.Length).Trim();
            return text;
        }

        public static string ExtractIp(string endpoint)
        {
            string text = (endpoint ?? "").Trim();
            if (text.Length == 0) return "không-rõ";
            string host = text;
            if (text[0] == '[')
            {
                int end = text.IndexOf(']');
                host = end > 1 ? text.Substring(1, end - 1) : text.Substring(1);
            }
            else
            {
                int first = text.IndexOf(':');
                int last = text.LastIndexOf(':');
                if (first >= 0 && first == last) host = text.Substring(0, first);
            }
            if (IPAddress.TryParse(host, out IPAddress address)) return Canonical(address);
            int lastColon = host.LastIndexOf(':');
            if (lastColon > 0 && IPAddress.TryParse(host.Substring(0, lastColon), out address)) return Canonical(address);
            return host.ToLowerInvariant();
        }

        public static string FailureKey(string ip)
        {
            string text = ip ?? "";
            if (!IPAddress.TryParse(text, out IPAddress address)) return text;
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
            byte[] bytes = address.GetAddressBytes();
            for (int i = 8; i < bytes.Length; i++) bytes[i] = 0;
            return new IPAddress(bytes).ToString() + "/64";
        }

        private static string Canonical(IPAddress address)
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily == AddressFamily.InterNetworkV6) address.ScopeId = 0;
            return address.ToString();
        }

        public static bool IsLocalNetwork(string ip)
        {
            if (!IPAddress.TryParse(ip ?? "", out IPAddress address)) return false;
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = address.GetAddressBytes();
                if (b[0] == 10) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                return false;
            }
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;
                byte[] b = address.GetAddressBytes();
                return (b[0] & 0xFE) == 0xFC;
            }
            return false;
        }

        public static void CloseQuietly(Stream stream)
        {
            if (stream == null) return;
            try { stream.Dispose(); } catch { }
        }
    }

    internal static class HostElevation
    {
        private static readonly object Lock = new object();
        private static int _ownIntegrity = int.MinValue;
        private static uint _ownProcessId;

        public static int OwnIntegrity
        {
            get
            {
                lock (Lock)
                {
                    if (_ownIntegrity == int.MinValue)
                    {
                        _ownIntegrity = HostNative.GetProcessIntegrity(HostNative.GetCurrentProcess());
                        try
                        {
                            using (var self = Process.GetCurrentProcess()) _ownProcessId = (uint)self.Id;
                        }
                        catch { }
                    }
                    return _ownIntegrity;
                }
            }
        }

        public static bool IsForegroundOutOfReach()
        {
            try
            {
                int own = OwnIntegrity;
                if (own < 0 || own >= HostNative.IntegrityHigh) return false;
                IntPtr window = HostNative.GetForegroundWindow();
                if (window == IntPtr.Zero) return false;
                HostNative.GetWindowThreadProcessId(window, out uint pid);
                if (pid == 0 || pid == _ownProcessId) return false;
                IntPtr process = HostNative.OpenProcess(HostNative.ProcessQueryLimitedInformation, false, pid);
                if (process == IntPtr.Zero) return false;
                try
                {
                    int integrity = HostNative.GetProcessIntegrity(process);
                    if (integrity < 0) return true;
                    return integrity > own;
                }
                finally
                {
                    HostNative.CloseHandle(process);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được quyền của cửa sổ đang hoạt động: " + ex.Message);
                return false;
            }
        }
    }
}
