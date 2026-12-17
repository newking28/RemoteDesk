using System;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    public sealed class KeyboardHook : IDisposable
    {
        internal const int ActionForward = 1;
        internal const int ActionSwallow = 2;
        private const byte StateForwardedDown = 1;
        private const byte StateLocalDown = 2;

        private readonly Func<bool> _shouldCapture;
        private readonly Action<KeyMsg> _onKey;
        private readonly ViewNative.LowLevelKeyboardProc _proc;
        private readonly byte[] _keyState = new byte[256];
        private IntPtr _hook;
        private bool _disposed;
        private long _lastErrorLogMs;

        public KeyboardHook(Func<bool> shouldCapture, Action<KeyMsg> onKey)
        {
            _shouldCapture = shouldCapture ?? throw new ArgumentNullException(nameof(shouldCapture));
            _onKey = onKey ?? throw new ArgumentNullException(nameof(onKey));
            _proc = HookProc;
            try
            {
                IntPtr module = ViewNative.GetModuleHandle(null);
                _hook = ViewNative.SetWindowsHookEx(ViewNative.WH_KEYBOARD_LL, _proc, module, 0);
                if (_hook == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    Log.Warn("Không cài được bộ bắt phím hệ thống (mã lỗi " + err + ")");
                }
            }
            catch (Exception ex)
            {
                _hook = IntPtr.Zero;
                Log.Error("Không cài được bộ bắt phím hệ thống", ex);
            }
        }

        public bool Installed => _hook != IntPtr.Zero && !_disposed;

        public static KeyMsg Translate(uint vkCode, uint scanCode, uint flags)
        {
            byte keyFlags = 0;
            if ((flags & ViewNative.LLKHF_UP) != 0) keyFlags |= KeyMsg.FlagUp;
            if ((flags & ViewNative.LLKHF_EXTENDED) != 0) keyFlags |= KeyMsg.FlagExtended;
            return new KeyMsg { Vk = (ushort)(vkCode & 0xFFFF), Scan = (ushort)(scanCode & 0xFFFF), Flags = keyFlags };
        }

        internal static int Classify(bool capture, bool up, ref byte state)
        {
            if (!up)
            {
                if (capture)
                {
                    state |= StateForwardedDown;
                    return ActionForward | ActionSwallow;
                }
                state |= StateLocalDown;
                return 0;
            }
            byte previous = state;
            state = 0;
            if ((previous & StateForwardedDown) == 0) return 0;
            return (previous & StateLocalDown) == 0 ? ActionForward | ActionSwallow : ActionForward;
        }

        private unsafe IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == ViewNative.HC_ACTION && !_disposed && lParam != IntPtr.Zero)
            {
                try
                {
                    var info = *(ViewNative.KBDLLHOOKSTRUCT*)lParam;
                    uint vk = info.vkCode;
                    if (vk != 0 && vk < 0xFF)
                    {
                        bool up = (info.flags & ViewNative.LLKHF_UP) != 0;
                        bool capture = !up && _shouldCapture();
                        int action = Classify(capture, up, ref _keyState[vk]);
                        if ((action & ActionForward) != 0) _onKey(Translate(info.vkCode, info.scanCode, info.flags));
                        if ((action & ActionSwallow) != 0) return new IntPtr(1);
                    }
                }
                catch (Exception ex)
                {
                    long now = Clock.NowMs;
                    if (now - _lastErrorLogMs > 5000)
                    {
                        _lastErrorLogMs = now;
                        Log.Error("Lỗi trong bộ bắt phím hệ thống", ex);
                    }
                }
            }
            return ViewNative.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IntPtr h = _hook;
            _hook = IntPtr.Zero;
            if (h != IntPtr.Zero)
            {
                try { ViewNative.UnhookWindowsHookEx(h); }
                catch (Exception ex) { Log.Error("Không gỡ được bộ bắt phím hệ thống", ex); }
            }
            GC.KeepAlive(_proc);
        }
    }
}
