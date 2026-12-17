using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteDesk
{
    public sealed class CapturedFrame
    {
        public int Width;
        public int Height;
        public int Stride;
        public IntPtr Data;
        public Rectangle[] Dirty;
        public int SourceId;
        public long Sequence;
    }

    public interface IScreenCapturer : IDisposable
    {
        Rectangle Bounds { get; }
        string Kind { get; }
        CapturedFrame Capture(int timeoutMs);
    }

    public static class ScreenCapturerFactory
    {
        private static int _nextSourceId;
        private static volatile string _lastDxgiError;

        public static string LastDxgiError => _lastDxgiError;

        public static IScreenCapturer Create(Rectangle bounds, bool preferDxgi)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentException("Vùng chụp màn hình không hợp lệ: " + bounds, nameof(bounds));
            if (preferDxgi)
            {
                var dxgi = CapDxgiCapturer.TryCreate(bounds, out string error);
                if (dxgi != null)
                {
                    _lastDxgiError = null;
                    return dxgi;
                }
                _lastDxgiError = error;
                Log.Warn("Không dùng được DXGI Desktop Duplication cho vùng " + Describe(bounds) + ": " + error + ". Chuyển sang chụp bằng GDI.");
            }
            return new CapGdiCapturer(bounds);
        }

        internal static int NextSourceId()
        {
            int id = Interlocked.Increment(ref _nextSourceId);
            if (id == 0) id = Interlocked.Increment(ref _nextSourceId);
            return id;
        }

        internal static string Describe(Rectangle r) => r.Width + "x" + r.Height + " tại (" + r.X + ", " + r.Y + ")";
    }

    public static class Monitors
    {
        public static List<MonitorInfo> Enumerate()
        {
            var found = new List<MonitorInfo>();
            CapNative.MonitorEnumProc callback = (monitor, hdc, rect, data) =>
            {
                try
                {
                    var info = new CapNative.MonitorInfoEx { Size = Marshal.SizeOf(typeof(CapNative.MonitorInfoEx)) };
                    if (CapNative.GetMonitorInfo(monitor, ref info))
                    {
                        var r = info.Monitor;
                        if (r.Right > r.Left && r.Bottom > r.Top)
                        {
                            found.Add(new MonitorInfo
                            {
                                X = r.Left,
                                Y = r.Top,
                                Width = r.Right - r.Left,
                                Height = r.Bottom - r.Top,
                                Primary = (info.Flags & CapNative.MonitorInfoPrimary) != 0
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi đọc thông tin màn hình", ex);
                }
                return true;
            };
            try
            {
                CapNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Log.Error("Không liệt kê được màn hình", ex);
            }
            GC.KeepAlive(callback);
            if (found.Count == 0) found.Add(FallbackMonitor());
            found.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            bool hasPrimary = false;
            foreach (var m in found)
            {
                if (m.Primary && !hasPrimary) hasPrimary = true;
                else m.Primary = false;
            }
            if (!hasPrimary)
            {
                MonitorInfo pick = found.Find(m => m.X == 0 && m.Y == 0) ?? found[0];
                pick.Primary = true;
            }
            for (int i = 0; i < found.Count; i++)
            {
                var m = found[i];
                m.Index = i;
                m.Name = "Màn hình " + (i + 1) + (m.Primary ? " (chính)" : "");
            }
            return found;
        }

        public static Rectangle VirtualBounds()
        {
            var list = Enumerate();
            Rectangle union = list[0].Bounds;
            for (int i = 1; i < list.Count; i++) union = Rectangle.Union(union, list[i].Bounds);
            if (union.Width <= 0 || union.Height <= 0)
            {
                int x = CapNative.GetSystemMetrics(CapNative.SmXVirtualScreen);
                int y = CapNative.GetSystemMetrics(CapNative.SmYVirtualScreen);
                int w = CapNative.GetSystemMetrics(CapNative.SmCxVirtualScreen);
                int h = CapNative.GetSystemMetrics(CapNative.SmCyVirtualScreen);
                if (w > 0 && h > 0) union = new Rectangle(x, y, w, h);
            }
            return union;
        }

        public static MonitorInfo Primary(List<MonitorInfo> list)
        {
            if (list != null && list.Count > 0)
            {
                foreach (var m in list)
                {
                    if (m != null && m.Primary) return m;
                }
                foreach (var m in list)
                {
                    if (m != null) return m;
                }
            }
            var fallback = FallbackMonitor();
            fallback.Name = "Màn hình 1 (chính)";
            return fallback;
        }

        private static MonitorInfo FallbackMonitor()
        {
            int w = CapNative.GetSystemMetrics(CapNative.SmCxScreen);
            int h = CapNative.GetSystemMetrics(CapNative.SmCyScreen);
            if (w <= 0) w = 1024;
            if (h <= 0) h = 768;
            return new MonitorInfo { Index = 0, X = 0, Y = 0, Width = w, Height = h, Primary = true };
        }
    }
}
