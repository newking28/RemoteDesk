using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    public static class DesktopSwitcher
    {
        private const uint MaximumAllowed = 0x02000000;
        private const int UoiName = 2;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetThreadDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetThreadDesktop(uint dwThreadId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

        private static volatile bool _enabled;

        [ThreadStatic] private static IntPtr _current;
        [ThreadStatic] private static IntPtr _original;
        [ThreadStatic] private static string _currentName;
        [ThreadStatic] private static int _generation;

        public static bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public static int ThreadGeneration => _generation;

        public static string ThreadDesktopName
        {
            get
            {
                if (_currentName != null) return _currentName;
                return GetName(GetThreadDesktop(GetCurrentThreadId()));
            }
        }

        public static string InputDesktopName()
        {
            IntPtr h = OpenInputDesktop(0, false, MaximumAllowed);
            if (h == IntPtr.Zero) return null;
            try { return GetName(h); }
            finally { CloseDesktop(h); }
        }

        public static bool IsInputDesktopAccessible()
        {
            string n = InputDesktopName();
            return n != null && n.Equals("Default", StringComparison.OrdinalIgnoreCase);
        }

        public static bool SyncThread()
        {
            if (!_enabled) return false;
            IntPtr h = OpenInputDesktop(0, false, MaximumAllowed);
            if (h == IntPtr.Zero) return false;
            string name = GetName(h);
            string current = _currentName ?? GetName(GetThreadDesktop(GetCurrentThreadId()));
            if (name != null && string.Equals(name, current, StringComparison.OrdinalIgnoreCase))
            {
                CloseDesktop(h);
                return false;
            }
            if (_original == IntPtr.Zero) _original = GetThreadDesktop(GetCurrentThreadId());
            if (SetThreadDesktop(h))
            {
                if (_current != IntPtr.Zero) CloseDesktop(_current);
                _current = h;
                _currentName = name;
                _generation++;
                Log.Info("Chuyển luồng " + Thread.CurrentThread.ManagedThreadId + " sang desktop " + name);
                return true;
            }
            CloseDesktop(h);
            return false;
        }

        public static void ReleaseThread()
        {
            if (_current == IntPtr.Zero) return;
            try
            {
                if (_original != IntPtr.Zero && SetThreadDesktop(_original))
                {
                    CloseDesktop(_current);
                    _current = IntPtr.Zero;
                    _currentName = null;
                }
            }
            catch
            {
            }
        }

        private static string GetName(IntPtr desktop)
        {
            if (desktop == IntPtr.Zero) return null;
            var sb = new StringBuilder(256);
            if (GetUserObjectInformation(desktop, UoiName, sb, sb.Capacity * 2, out _)) return sb.ToString();
            return null;
        }
    }
}
