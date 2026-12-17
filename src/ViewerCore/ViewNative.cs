using System;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    internal static class ViewNative
    {
        public const int WM_PAINT = 0x000F;
        public const int WM_GETDLGCODE = 0x0087;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_CHAR = 0x0102;
        public const int WM_DEADCHAR = 0x0103;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WM_SYSCHAR = 0x0106;
        public const int WM_SYSDEADCHAR = 0x0107;
        public const int WM_MOUSEHWHEEL = 0x020E;
        public const int WM_POINTERUPDATE = 0x0245;
        public const int WM_POINTERDOWN = 0x0246;
        public const int WM_POINTERUP = 0x0247;
        public const int WM_POINTERENTER = 0x0249;
        public const int WM_POINTERLEAVE = 0x024A;
        public const int WM_POINTERCAPTURECHANGED = 0x024C;
        public const int WM_TABLET_QUERYSYSTEMGESTURESTATUS = 0x02CC;

        public const int DLGC_WANTARROWS = 0x0001;
        public const int DLGC_WANTTAB = 0x0002;
        public const int DLGC_WANTALLKEYS = 0x0004;
        public const int DLGC_WANTCHARS = 0x0080;

        public const int PT_TOUCH = 2;
        public const int PT_PEN = 3;

        public const uint POINTER_FLAG_INRANGE = 0x00000002;
        public const uint POINTER_FLAG_INCONTACT = 0x00000004;
        public const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
        public const uint POINTER_FLAG_SECONDBUTTON = 0x00000020;
        public const uint POINTER_FLAG_CANCELED = 0x00008000;

        public const int TabletDisableFlags = 0x00000001 | 0x00000008 | 0x00000010 | 0x00008000 | 0x00010000 | 0x00080000 | 0x00100000;

        public const int SRCCOPY = 0x00CC0020;
        public const int COLORONCOLOR = 3;
        public const int HALFTONE = 4;
        public const int SIMPLEREGION = 2;
        public const int COMPLEXREGION = 3;

        public const int WH_KEYBOARD_LL = 13;
        public const int HC_ACTION = 0;
        public const uint LLKHF_EXTENDED = 0x01;
        public const uint LLKHF_UP = 0x80;
        public const ushort VK_PACKET = 0xE7;
        public const ushort VK_PROCESSKEY = 0xE5;
        public const int VK_LBUTTON = 0x01;
        public const int VK_RBUTTON = 0x02;
        public const int VK_MBUTTON = 0x04;
        public const int VK_XBUTTON1 = 0x05;
        public const int VK_XBUTTON2 = 0x06;
        public const int SM_SWAPBUTTON = 23;
        public const uint GA_ROOT = 2;

        public const uint TouchSignatureMask = 0xFFFFFF00;
        public const uint TouchSignature = 0xFF515700;
        public const uint TouchSignatureTouchBit = 0x80;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PAINTSTRUCT
        {
            public IntPtr hdc;
            public int fErase;
            public RECT rcPaint;
            public int fRestore;
            public int fIncUpdate;
            public int Reserved0;
            public int Reserved1;
            public int Reserved2;
            public int Reserved3;
            public int Reserved4;
            public int Reserved5;
            public int Reserved6;
            public int Reserved7;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTER_INFO
        {
            public int pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public POINT ptPixelLocation;
            public POINT ptHimetricLocation;
            public POINT ptPixelLocationRaw;
            public POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int InputData;
            public uint dwKeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ICONINFO
        {
            [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerType(uint pointerId, out int pointerType);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerInfo(uint pointerId, out POINTER_INFO pointerInfo);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowFeedbackSetting(IntPtr hwnd, int feedback, uint flags, uint size, ref int configuration);

        [DllImport("user32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetMessageExtraInfo();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool SetProp(IntPtr hWnd, string lpString, IntPtr hData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr RemoveProp(IntPtr hWnd, string lpString);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        public static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern bool InvalidateRect(IntPtr hWnd, ref RECT lpRect, bool bErase);

        [DllImport("user32.dll")]
        public static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [DllImport("user32.dll")]
        public static extern int GetUpdateRgn(IntPtr hWnd, IntPtr hRgn, bool bErase);

        [DllImport("user32.dll")]
        public static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

        [DllImport("user32.dll")]
        public static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

        [DllImport("user32.dll")]
        public static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [DllImport("gdi32.dll")]
        public static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);

        [DllImport("gdi32.dll")]
        public static extern int SetStretchBltMode(IntPtr hdc, int mode);

        [DllImport("gdi32.dll")]
        public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateSolidBrush(int crColor);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        public static extern int SelectClipRgn(IntPtr hdc, IntPtr hrgn);

        [DllImport("gdi32.dll")]
        public static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        public static extern bool GdiFlush();

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] bits);

        private static int _pointerApi = -1;

        public static bool PointerApiAvailable
        {
            get
            {
                if (_pointerApi < 0)
                {
                    bool ok = false;
                    try
                    {
                        IntPtr user32 = GetModuleHandle("user32.dll");
                        ok = user32 != IntPtr.Zero && GetProcAddress(user32, "GetPointerInfo") != IntPtr.Zero && GetProcAddress(user32, "GetPointerType") != IntPtr.Zero;
                    }
                    catch
                    {
                        ok = false;
                    }
                    _pointerApi = ok ? 1 : 0;
                }
                return _pointerApi == 1;
            }
        }

        private static int _feedbackApi = -1;

        public static void DisableTouchFeedback(IntPtr hwnd)
        {
            if (_feedbackApi == 0 || hwnd == IntPtr.Zero) return;
            try
            {
                if (_feedbackApi < 0)
                {
                    IntPtr user32 = GetModuleHandle("user32.dll");
                    _feedbackApi = user32 != IntPtr.Zero && GetProcAddress(user32, "SetWindowFeedbackSetting") != IntPtr.Zero ? 1 : 0;
                    if (_feedbackApi == 0) return;
                }
                for (int feedback = 3; feedback <= 11; feedback++)
                {
                    int off = 0;
                    SetWindowFeedbackSetting(hwnd, feedback, 0, 4, ref off);
                }
            }
            catch (Exception ex)
            {
                _feedbackApi = 0;
                Log.Warn("Không tắt được hiệu ứng chạm của Windows: " + ex.Message);
            }
        }

        public static bool IsPromotedPointerMessage(out bool fromTouch)
        {
            uint extra = unchecked((uint)(long)GetMessageExtraInfo());
            fromTouch = (extra & TouchSignatureTouchBit) != 0;
            return (extra & TouchSignatureMask) == TouchSignature;
        }

        public static bool IsMouseButtonPhysicallyDown(byte remoteButton)
        {
            int vk;
            bool swapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
            switch (remoteButton)
            {
                case MouseMsg.ButtonLeft: vk = swapped ? VK_RBUTTON : VK_LBUTTON; break;
                case MouseMsg.ButtonRight: vk = swapped ? VK_LBUTTON : VK_RBUTTON; break;
                case MouseMsg.ButtonMiddle: vk = VK_MBUTTON; break;
                case MouseMsg.ButtonX1: vk = VK_XBUTTON1; break;
                case MouseMsg.ButtonX2: vk = VK_XBUTTON2; break;
                default: return false;
            }
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static IntPtr CreateDib32(int width, int height, bool topDown, out IntPtr bits)
        {
            var bmi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                biWidth = width,
                biHeight = topDown ? -height : height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            return CreateDIBSection(IntPtr.Zero, ref bmi, 0, out bits, IntPtr.Zero, 0);
        }
    }
}
