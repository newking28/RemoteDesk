using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class VuiNative
    {
        private const int EmSetCueBanner = 0x1501;
        private const int DwmUseImmersiveDarkMode = 20;
        private const int DwmUseImmersiveDarkModeLegacy = 19;
        private const int TabletDisablePressAndHold = 0x00000001;
        private const int TabletDisablePenTapFeedback = 0x00000008;
        private const int TabletDisablePenBarrelFeedback = 0x00000010;
        private const int TabletDisableFlicks = 0x00010000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hWnd, string lpString, IntPtr hData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanExW")]
        private static extern short VkKeyScanEx(char ch, IntPtr layout);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint threadId);

        public static int ScanChar(char c)
        {
            try
            {
                return VkKeyScanEx(c, GetKeyboardLayout(0));
            }
            catch (DllNotFoundException)
            {
                return -1;
            }
            catch (EntryPointNotFoundException)
            {
                return -1;
            }
        }

        public static void SetCueBanner(TextBox box, string text)
        {
            if (box == null || !box.IsHandleCreated) return;
            try { SendMessage(box.Handle, EmSetCueBanner, new IntPtr(1), text ?? ""); }
            catch (Exception ex) { Log.Warn("Không đặt được gợi ý ô nhập: " + ex.Message); }
        }

        public static void UseDarkTitleBar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int enabled = 1;
                if (DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref enabled, 4) != 0)
                    DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeLegacy, ref enabled, 4);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        public static void DisableTabletGestures(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                SetProp(hwnd, "MicrosoftTabletPenServiceProperty",
                    new IntPtr(TabletDisablePressAndHold | TabletDisablePenTapFeedback | TabletDisablePenBarrelFeedback | TabletDisableFlicks));
            }
            catch (Exception ex)
            {
                Log.Warn("Không tắt được cử chỉ bút: " + ex.Message);
            }
        }
    }
}
