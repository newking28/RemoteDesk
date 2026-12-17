using System;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    internal static class FeatNative
    {
        public const int WmPaint = 0x000F;
        public const int WmTimer = 0x0113;
        public const int WmClipboardUpdate = 0x031D;
        public const int WmApp = 0x8000;
        public const int EmGetMargins = 0x00D4;
        public const int EmGetRect = 0x00B2;
        public const int EmGetLineCount = 0x00BA;
        public const int WmPrintClient = 0x0318;
        public const int GwlStyle = -16;
        public const int WsVScroll = 0x00200000;
        public const int EmSetCueBanner = 0x1501;
        public const int LvmGetHeader = 0x101F;
        public const int HdmGetItemW = 0x120B;
        public const int HdmSetItemW = 0x120C;
        public const uint HdiFormat = 0x0004;
        public const int HdfSortDown = 0x0200;
        public const int HdfSortUp = 0x0400;
        public const uint CfBitmap = 2;
        public const uint CfDib = 8;
        public const uint CfUnicodeText = 13;
        public const uint CfHdrop = 15;
        public const uint CfDibV5 = 17;
        public const int SwShowNoActivate = 4;
        public const uint FlashwStop = 0;
        public const uint FlashwTray = 0x2;
        public const uint FlashwTimerNoForeground = 0xC;
        public const int TabletDisableAll = 0x00010001 | 0x00000008 | 0x00000010;
        public static readonly IntPtr HwndMessage = new IntPtr(-3);

        [StructLayout(LayoutKind.Sequential)]
        public struct FlashInfo
        {
            public uint Size;
            public IntPtr Hwnd;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GdiBitmap
        {
            public int Type;
            public int Width;
            public int Height;
            public int WidthBytes;
            public ushort Planes;
            public ushort BitsPixel;
            public IntPtr Bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HeaderItem
        {
            public uint Mask;
            public int Cxy;
            public IntPtr Text;
            public IntPtr Bitmap;
            public int TextMax;
            public int Format;
            public IntPtr Param;
            public int Image;
            public int Order;
            public uint FilterType;
            public IntPtr Filter;
            public uint State;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GestureConfig
        {
            public int Id;
            public int Want;
            public int Block;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetClipboardData(uint format);

        [DllImport("user32.dll")]
        public static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterClipboardFormat(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalLock(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalUnlock(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern UIntPtr GlobalSize(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint elapse, IntPtr callback);

        [DllImport("user32.dll")]
        public static extern bool KillTimer(IntPtr hwnd, UIntPtr id);

        [DllImport("user32.dll")]
        public static extern bool FlashWindowEx(ref FlashInfo info);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        public static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref HeaderItem lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref NativeRect lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetGestureConfig(IntPtr hwnd, int reserved, int count, [In] GestureConfig[] configs, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
        public static extern int GetObject(IntPtr handle, int size, out GdiBitmap bitmap);
    }
}
