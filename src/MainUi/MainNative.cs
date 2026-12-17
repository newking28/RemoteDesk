using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class MainNative
    {
        public const int WmLButtonDown = 0x0201;
        public const int WmLButtonDblClk = 0x0203;
        public const int WmRButtonDown = 0x0204;
        public const int WmMButtonDown = 0x0207;
        public const int WmNcLButtonDown = 0x00A1;
        public const int WmNcRButtonDown = 0x00A4;
        public const int WmMouseWheel = 0x020A;
        public const int WmPointerUpdate = 0x0245;
        public const int WmPointerDown = 0x0246;
        public const int WmPointerUp = 0x0247;
        public const int WmPointerCaptureChanged = 0x024C;
        public const int WmKeyDown = 0x0100;
        public const int WmSysKeyDown = 0x0104;
        public const int HtCaption = 2;
        public const int WsExTopmost = 0x00000008;
        public const int WsExToolWindow = 0x00000080;
        public const int WsExNoActivate = 0x08000000;
        public const int CsDropShadow = 0x00020000;
        public const int PtTouch = 2;
        public const int PtPen = 3;
        public const int PointerFlagInContact = 0x0004;
        public const int PointerFlagCanceled = 0x8000;

        private const int EmSetCueBanner = 0x1501;
        private const uint WdaExcludeFromCapture = 0x00000011;
        private const uint FlashAll = 0x00000003;
        private const uint FlashUntilForeground = 0x0000000C;
        private const int DwmWindowCornerPreference = 33;
        private const int DwmCornerRound = 2;
        private const int TabletGestureOptOut = 0x00000001 | 0x00000008 | 0x00000010 | 0x00010000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OsVersionInfoEx
        {
            public int Size;
            public int Major;
            public int Minor;
            public int Build;
            public int Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string ServicePack;
            public ushort ServicePackMajor;
            public ushort ServicePackMinor;
            public ushort SuiteMask;
            public byte ProductType;
            public byte Reserved;
        }

        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref OsVersionInfoEx info);

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessageString(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FlashInfo info);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetPointerType(uint pointerId, out int pointerType);

        [DllImport("user32.dll")]
        private static extern IntPtr GetMessageExtraInfo();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hWnd, string name, IntPtr data);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void SetCueBanner(TextBox box, string text)
        {
            if (box == null || box.IsDisposed || !box.IsHandleCreated || box.Multiline) return;
            try { SendMessageString(box.Handle, EmSetCueBanner, new IntPtr(1), text ?? ""); }
            catch { }
        }

        public static bool ExcludeFromCapture(IntPtr hwnd)
        {
            try { return SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture); }
            catch { return false; }
        }

        public static void Flash(IntPtr hwnd)
        {
            try
            {
                var info = new FlashInfo
                {
                    Size = (uint)Marshal.SizeOf(typeof(FlashInfo)),
                    Window = hwnd,
                    Flags = FlashAll | FlashUntilForeground,
                    Count = 5,
                    Timeout = 0
                };
                FlashWindowEx(ref info);
            }
            catch { }
        }

        public static void BringToForeground(IntPtr hwnd)
        {
            try { SetForegroundWindow(hwnd); }
            catch { }
        }

        public static bool TryGetPointerType(uint pointerId, out int pointerType)
        {
            pointerType = 0;
            try { return GetPointerType(pointerId, out pointerType); }
            catch { return false; }
        }

        public static bool IsTouchPromotedMouse()
        {
            try
            {
                long value = GetMessageExtraInfo().ToInt64();
                return (value & 0xFFFFFF00L) == 0xFF515700L;
            }
            catch
            {
                return false;
            }
        }

        public static void BeginWindowDrag(IntPtr hwnd)
        {
            try
            {
                ReleaseCapture();
                SendMessage(hwnd, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
            }
            catch { }
        }

        public static void RoundWindowCorners(IntPtr hwnd)
        {
            try
            {
                int value = DwmCornerRound;
                DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref value, sizeof(int));
            }
            catch { }
        }

        public static void DisableTabletGestures(IntPtr hwnd)
        {
            try { SetProp(hwnd, "MicrosoftTabletPenServiceProperty", new IntPtr(TabletGestureOptOut)); }
            catch { }
        }

        public static bool TryGetOsVersion(out int major, out int minor, out int build, out bool workstation)
        {
            major = 0;
            minor = 0;
            build = 0;
            workstation = true;
            try
            {
                var info = new OsVersionInfoEx { Size = Marshal.SizeOf(typeof(OsVersionInfoEx)) };
                if (RtlGetVersion(ref info) != 0 || info.Major <= 0) return false;
                major = info.Major;
                minor = info.Minor;
                build = info.Build;
                workstation = info.ProductType == 0 || info.ProductType == 1;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void PointerFromMessage(ref Message m, out uint pointerId, out int flags, out System.Drawing.Point screenPoint)
        {
            long wp = m.WParam.ToInt64();
            pointerId = (uint)(wp & 0xFFFF);
            flags = (int)((wp >> 16) & 0xFFFF);
            long lp = m.LParam.ToInt64();
            screenPoint = new System.Drawing.Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
        }
    }

    internal static class MainTouchState
    {
        private static long _lastTouchMs = -100000;

        public static void MarkTouch() => _lastTouchMs = Clock.NowMs;

        public static bool RecentlyTouched => Clock.NowMs - _lastTouchMs < 2000;
    }
}
