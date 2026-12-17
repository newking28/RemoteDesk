using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class RemoteView
    {
        private const int MaxPressedKeys = 48;
        private const byte NoButton = 255;
        private const int AutoPanDelayMs = 180;
        private const uint LegacyTouchId = 0x7FFF0001;

        private readonly PressedKey[] _pressed = new PressedKey[MaxPressedKeys];
        private int _pressedCount;
        private KeyboardHook _hook;
        private bool _packetPending;
        private char _pendingHighSurrogate;
        private int _physButtons;
        private bool _armedLeftAsRight;
        private Point _lastMouseClient = new Point(int.MinValue, int.MinValue);

        private bool _autoPanActive;
        private long _autoPanZoneSinceMs;
        private long _autoPanLastMs;
        private Point _autoPanMouse;

        private static Func<bool> _menuModeProbe;
        private static bool _menuModeProbeResolved;

        private struct PressedKey
        {
            public ushort Vk;
            public ushort Scan;
            public bool Extended;
        }

        protected override bool IsInputKey(Keys keyData) => _inputEnabled || base.IsInputKey(keyData);

        protected override bool IsInputChar(char charCode) => _inputEnabled || base.IsInputChar(charCode);

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_inputEnabled && Focused) return false;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (_inputEnabled && Focused) return false;
            return base.ProcessDialogKey(keyData);
        }

        protected override bool ProcessDialogChar(char charCode)
        {
            if (_inputEnabled && Focused) return false;
            return base.ProcessDialogChar(charCode);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            UpdateHook();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            ReleasePhysicalKeys();
            _packetPending = false;
            _pendingHighSurrogate = '\0';
            UpdateHook();
        }

        public bool KeyboardHookActive
        {
            get
            {
                var hook = _hook;
                return hook != null && hook.Installed;
            }
        }

        public void ReleasePhysicalKeys()
        {
            if (!IsUiThread())
            {
                PostUi(ReleasePhysicalKeys);
                return;
            }
            if (_pressedCount == 0) return;
            int count = _pressedCount;
            _pressedCount = 0;
            for (int i = count - 1; i >= 0; i--)
            {
                var k = _pressed[i];
                SendKeyMsg(k.Vk, k.Scan, k.Extended, true);
            }
        }

        private bool HandleKeyMessage(ref Message m)
        {
            if (!_inputEnabled) return false;
            bool up = m.Msg == ViewNative.WM_KEYUP || m.Msg == ViewNative.WM_SYSKEYUP;
            ushort vk = (ushort)((long)m.WParam & 0xFFFF);
            long lp = (long)m.LParam;
            ushort scan = (ushort)((lp >> 16) & 0xFF);
            bool extended = ((lp >> 24) & 1) != 0;
            m.Result = IntPtr.Zero;
            if (vk == ViewNative.VK_PACKET)
            {
                _packetPending = !up;
                return true;
            }
            _packetPending = false;
            if (vk == ViewNative.VK_PROCESSKEY) return true;
            ProcessKey(vk, scan, extended, up);
            return true;
        }

        private bool HandleCharMessage(ref Message m)
        {
            if (!_inputEnabled) return false;
            m.Result = IntPtr.Zero;
            if (m.Msg == ViewNative.WM_CHAR && _packetPending)
            {
                EmitTextChar((char)((long)m.WParam & 0xFFFF));
            }
            return true;
        }

        private void EmitTextChar(char c)
        {
            if (char.IsHighSurrogate(c))
            {
                _pendingHighSurrogate = c;
                return;
            }
            if (char.IsLowSurrogate(c))
            {
                char high = _pendingHighSurrogate;
                _pendingHighSurrogate = '\0';
                if (high == '\0') return;
                RaiseText(new string(new[] { high, c }));
                RaiseActionPerformed();
                return;
            }
            _pendingHighSurrogate = '\0';
            if (c == '\0') return;
            RaiseText(c.ToString());
            RaiseActionPerformed();
        }

        private void OnHookKey(KeyMsg k)
        {
            if (k.Vk == ViewNative.VK_PACKET)
            {
                if (!k.IsUp) EmitTextChar((char)k.Scan);
                return;
            }
            if (k.Vk == ViewNative.VK_PROCESSKEY) return;
            ProcessKey(NormalizeModifier(k.Vk), (ushort)(k.Scan & 0xFF), k.IsExtended, k.IsUp);
        }

        private static ushort NormalizeModifier(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.LShift:
                case VirtualKey.RShift:
                    return VirtualKey.Shift;
                case VirtualKey.LControl:
                case VirtualKey.RControl:
                    return VirtualKey.Control;
                case VirtualKey.LMenu:
                case VirtualKey.RMenu:
                    return VirtualKey.Menu;
                default:
                    return vk;
            }
        }

        private void ProcessKey(ushort vk, ushort scan, bool extended, bool up)
        {
            if (!_inputEnabled || vk == 0) return;
            int index = FindPressed(vk, scan, extended);
            if (up)
            {
                if (index < 0)
                {
                    if (vk == VirtualKey.Snapshot)
                    {
                        SendKeyMsg(vk, scan, extended, false);
                        SendKeyMsg(vk, scan, extended, true);
                        RaiseActionPerformed();
                    }
                    return;
                }
                RemovePressedAt(index);
                SendKeyMsg(vk, scan, extended, true);
                return;
            }
            if (index < 0 && _pressedCount < _pressed.Length)
            {
                _pressed[_pressedCount++] = new PressedKey { Vk = vk, Scan = scan, Extended = extended };
            }
            SendKeyMsg(vk, scan, extended, false);
            if (!VirtualKey.IsModifier(vk)) RaiseActionPerformed();
        }

        private int FindPressed(ushort vk, ushort scan, bool extended)
        {
            for (int i = 0; i < _pressedCount; i++)
            {
                var k = _pressed[i];
                if (k.Vk == vk && k.Scan == scan && k.Extended == extended) return i;
            }
            return -1;
        }

        private void RemovePressedAt(int index)
        {
            if (index < _pressedCount - 1) Array.Copy(_pressed, index + 1, _pressed, index, _pressedCount - 1 - index);
            _pressedCount--;
        }

        private void SendKeyMsg(ushort vk, ushort scan, bool extended, bool up)
        {
            byte flags = 0;
            if (up) flags |= KeyMsg.FlagUp;
            if (extended) flags |= KeyMsg.FlagExtended;
            RaiseKey(new KeyMsg { Vk = vk, Scan = scan, Flags = flags });
        }

        private void UpdateHook()
        {
            if (IsDisposed || Disposing)
            {
                DisposeHook();
                return;
            }
            bool want = _captureSystemKeys && _inputEnabled && IsHandleCreated && Focused;
            if (want)
            {
                if (_hook != null) return;
                var hook = new KeyboardHook(ShouldCaptureKeys, OnHookKey);
                if (hook.Installed) _hook = hook;
                else hook.Dispose();
            }
            else
            {
                DisposeHook();
            }
        }

        private void DisposeHook()
        {
            var hook = _hook;
            _hook = null;
            hook?.Dispose();
        }

        private bool ShouldCaptureKeys()
        {
            if (!_captureSystemKeys || !_inputEnabled || IsDisposed) return false;
            IntPtr h = _hwnd;
            if (h == IntPtr.Zero || ViewNative.GetFocus() != h) return false;
            IntPtr root = ViewNative.GetAncestor(h, ViewNative.GA_ROOT);
            if (root == IntPtr.Zero || ViewNative.GetForegroundWindow() != root) return false;
            return !IsMenuModeActive();
        }

        private static bool IsMenuModeActive()
        {
            if (!_menuModeProbeResolved)
            {
                _menuModeProbeResolved = true;
                try
                {
                    var filterType = typeof(ToolStripManager).GetNestedType("ModalMenuFilter", BindingFlags.NonPublic | BindingFlags.Public);
                    var property = filterType?.GetProperty("InMenuMode", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    var getter = property?.GetGetMethod(true);
                    if (getter != null && getter.ReturnType == typeof(bool)) _menuModeProbe = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
                }
                catch (Exception ex)
                {
                    Log.Warn("Không kiểm tra được trạng thái menu: " + ex.Message);
                    _menuModeProbe = null;
                }
            }
            var probe = _menuModeProbe;
            if (probe == null) return false;
            try
            {
                return probe();
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static byte MapButton(MouseButtons b)
        {
            switch (b)
            {
                case MouseButtons.Left: return MouseMsg.ButtonLeft;
                case MouseButtons.Right: return MouseMsg.ButtonRight;
                case MouseButtons.Middle: return MouseMsg.ButtonMiddle;
                case MouseButtons.XButton1: return MouseMsg.ButtonX1;
                case MouseButtons.XButton2: return MouseMsg.ButtonX2;
                default: return NoButton;
            }
        }

        private void SendMove(Point fp)
        {
            if (!_inputEnabled || !_xf.HasFrame) return;
            NotePointerFrame(fp);
            if (_hasLastMove && fp == _lastMove) return;
            _lastMove = fp;
            _hasLastMove = true;
            RaiseMouse(new MouseMsg { Kind = MouseMsg.KindMove, X = fp.X, Y = fp.Y });
            InvalidateCursorOverlay();
        }

        private void SendButton(byte kind, byte button, Point fp)
        {
            if (!_inputEnabled) return;
            var xf = _xf;
            if (!xf.HasFrame)
            {
                if (kind != MouseMsg.KindUp || xf.FrameW <= 0 || xf.FrameH <= 0) return;
                fp = new Point(Math.Max(0, Math.Min(xf.FrameW - 1, _pointerFrame.X)), Math.Max(0, Math.Min(xf.FrameH - 1, _pointerFrame.Y)));
            }
            RaiseMouse(new MouseMsg { Kind = kind, Button = button, X = fp.X, Y = fp.Y });
        }

        private void SendClick(byte button, Point fp)
        {
            SendMove(fp);
            SendButton(MouseMsg.KindDown, button, fp);
            SendButton(MouseMsg.KindUp, button, fp);
        }

        private void SendWheel(byte kind, int delta, Point fp)
        {
            if (!_inputEnabled || !_xf.HasFrame) return;
            while (delta != 0)
            {
                int part = Math.Max(-32000, Math.Min(32000, delta));
                delta -= part;
                RaiseMouse(new MouseMsg { Kind = kind, X = fp.X, Y = fp.Y, Delta = (short)part });
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mouseInside = false;
            _lastMouseClient = new Point(int.MinValue, int.MinValue);
            if (_localMouseMode)
            {
                _localMouseMode = false;
                InvalidateCursorOverlay();
            }
            if (_physButtons == 0) StopAutoPan();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (ViewNative.IsPromotedPointerMessage(out bool fromTouch))
            {
                if (!ViewNative.PointerApiAvailable) LegacyPointerMove(e, fromTouch);
                return;
            }
            if (e.Location == _lastMouseClient) return;
            _lastMouseClient = e.Location;
            MarkMouseActivity();
            UpdateAutoPan(e.Location);
            if (!_inputEnabled || !_xf.HasFrame) return;
            Point fp = ClientToFrame(e.Location);
            SyncVirtualCursorToMouse(fp);
            SendMove(fp);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (ViewNative.IsPromotedPointerMessage(out bool fromTouch))
            {
                if (!ViewNative.PointerApiAvailable) LegacyPointerDown(e, fromTouch);
                return;
            }
            if (!Focused) Focus();
            _lastMouseClient = e.Location;
            MarkMouseActivity();
            StopInertia();
            if (!_inputEnabled || !_xf.HasFrame) return;
            byte button = MapButton(e.Button);
            if (button == NoButton) return;
            Point fp = ClientToFrame(e.Location);
            SyncVirtualCursorToMouse(fp);
            if (button == MouseMsg.ButtonLeft && _leftLocked)
            {
                _leftLocked = false;
                InvalidateHints();
                RaiseInputStateChanged();
                _physButtons |= 1 << button;
                SendMove(fp);
                EnsureSlow();
                return;
            }
            if (button == MouseMsg.ButtonLeft && _rightArmed)
            {
                _rightArmed = false;
                InvalidateHints();
                RaiseInputStateChanged();
                _armedLeftAsRight = true;
                button = MouseMsg.ButtonRight;
            }
            if ((_physButtons & (1 << button)) != 0) return;
            _physButtons |= 1 << button;
            SendMove(fp);
            SendButton(MouseMsg.KindDown, button, fp);
            EnsureSlow();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (ViewNative.IsPromotedPointerMessage(out bool fromTouch))
            {
                if (!ViewNative.PointerApiAvailable) LegacyPointerUp(e, fromTouch);
                return;
            }
            byte button = MapButton(e.Button);
            if (button == NoButton) return;
            if (button == MouseMsg.ButtonLeft && _armedLeftAsRight)
            {
                _armedLeftAsRight = false;
                button = MouseMsg.ButtonRight;
            }
            if ((_physButtons & (1 << button)) == 0) return;
            _physButtons &= ~(1 << button);
            if (button == MouseMsg.ButtonRight) _armedLeftAsRight = false;
            if (!_inputEnabled) return;
            Point fp = ClientToFrame(e.Location);
            SendMove(fp);
            SendButton(MouseMsg.KindUp, button, fp);
            RaiseActionPerformed();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_physButtons == 0) return;
            IntPtr capture = ViewNative.GetCapture();
            if (capture != IntPtr.Zero && capture != _hwnd) ReleasePhysicalButtons();
            else EnsureSlow();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            if (e.Delta == 0) return;
            MarkMouseActivity();
            StopInertia();
            if (!_inputEnabled)
            {
                ViewOnlyWheel(e.Location, e.Delta, false);
                return;
            }
            if (!_xf.HasFrame) return;
            Point fp = ClientToFrame(e.Location);
            SendMove(fp);
            SendWheel(MouseMsg.KindWheel, e.Delta, fp);
        }

        private bool HandleHorizontalWheel(ref Message m)
        {
            int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
            long lp = (long)m.LParam;
            var pt = new ViewNative.POINT { X = (short)(lp & 0xFFFF), Y = (short)((lp >> 16) & 0xFFFF) };
            if (_hwnd != IntPtr.Zero) ViewNative.ScreenToClient(_hwnd, ref pt);
            m.Result = new IntPtr(1);
            if (delta == 0) return true;
            MarkMouseActivity();
            StopInertia();
            if (!_inputEnabled)
            {
                ViewOnlyWheel(new Point(pt.X, pt.Y), delta, true);
                return true;
            }
            if (!_xf.HasFrame) return true;
            Point fp = ClientToFrame(new Point(pt.X, pt.Y));
            SendMove(fp);
            SendWheel(MouseMsg.KindHWheel, delta, fp);
            return true;
        }

        private void ViewOnlyWheel(Point p, int delta, bool horizontal)
        {
            if (!_xf.HasFrame) return;
            if (!horizontal && (ModifierKeys & Keys.Control) != 0)
            {
                double target = CurrentUniformScale() * Math.Pow(1.2, delta / 120.0);
                if (target <= FitScale() * 1.001)
                {
                    SetScaleMode(ViewScaleMode.Fit, true);
                    return;
                }
                ZoomAround(target, p.X, p.Y, false);
                return;
            }
            double step = delta / 120.0 * Theme.S(90);
            if (horizontal) PanBy(-step, 0);
            else if ((ModifierKeys & Keys.Shift) != 0) PanBy(step, 0);
            else PanBy(0, step);
        }

        private bool StepPhysicalButtons()
        {
            if (_physButtons == 0) return false;
            for (byte b = 0; b <= MouseMsg.ButtonX2; b++)
            {
                if ((_physButtons & (1 << b)) == 0) continue;
                byte physical = b == MouseMsg.ButtonRight && _armedLeftAsRight ? MouseMsg.ButtonLeft : b;
                if (!ViewNative.IsMouseButtonPhysicallyDown(physical)) ReleasePhysicalButton(b);
            }
            return _physButtons != 0;
        }

        private void ReleasePhysicalButtons()
        {
            if (_physButtons == 0) return;
            for (byte b = 0; b <= MouseMsg.ButtonX2; b++)
            {
                if ((_physButtons & (1 << b)) != 0) ReleasePhysicalButton(b);
            }
            _physButtons = 0;
        }

        private void ReleasePhysicalButton(byte button)
        {
            _physButtons &= ~(1 << button);
            if (button == MouseMsg.ButtonRight) _armedLeftAsRight = false;
            if (_inputEnabled)
            {
                SendButton(MouseMsg.KindUp, button, BestKnownPointer());
                RaiseActionPerformed();
            }
        }

        private void UpdateAutoPan(Point p)
        {
            _autoPanMouse = p;
            if (AutoPanVector(p, out _, out _))
            {
                if (_autoPanZoneSinceMs == 0)
                {
                    _autoPanZoneSinceMs = Clock.NowMs;
                    _autoPanLastMs = _autoPanZoneSinceMs;
                }
                _autoPanActive = true;
                EnsureAnim();
            }
            else
            {
                StopAutoPan();
            }
        }

        private bool AutoPanVector(Point p, out double vx, out double vy)
        {
            vx = 0;
            vy = 0;
            if (_scaleMode != ViewScaleMode.Zoom && _scaleMode != ViewScaleMode.Actual) return false;
            var xf = _xf;
            if (!xf.HasFrame) return false;
            var size = ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return false;
            int zone = Math.Max(4, Theme.S(24));
            if (xf.Cw > size.Width)
            {
                if (p.X < zone && xf.Cx < 0) vx = 1.0 - Math.Max(0, p.X) / (double)zone;
                else if (p.X >= size.Width - zone && xf.Cx + xf.Cw > size.Width) vx = -(1.0 - Math.Max(0, size.Width - 1 - p.X) / (double)zone);
            }
            if (xf.Ch > size.Height)
            {
                if (p.Y < zone && xf.Cy < 0) vy = 1.0 - Math.Max(0, p.Y) / (double)zone;
                else if (p.Y >= size.Height - zone && xf.Cy + xf.Ch > size.Height) vy = -(1.0 - Math.Max(0, size.Height - 1 - p.Y) / (double)zone);
            }
            return vx != 0 || vy != 0;
        }

        private bool StepAutoPan(long now)
        {
            if (!_autoPanActive) return false;
            if (!_mouseInside && _physButtons == 0)
            {
                StopAutoPan();
                return false;
            }
            if (!AutoPanVector(_autoPanMouse, out double vx, out double vy))
            {
                StopAutoPan();
                return false;
            }
            long dt = Math.Min(50, Math.Max(1, now - _autoPanLastMs));
            _autoPanLastMs = now;
            if (now - _autoPanZoneSinceMs < AutoPanDelayMs) return true;
            double speed = Theme.S(1.4f) * dt;
            double dx = Math.Sign(vx) * Math.Pow(Math.Abs(vx), 1.5) * speed;
            double dy = Math.Sign(vy) * Math.Pow(Math.Abs(vy), 1.5) * speed;
            if (PanBy(dx, dy) && _inputEnabled && _xf.HasFrame)
            {
                Point fp = ClientToFrame(_autoPanMouse);
                SyncVirtualCursorToMouse(fp);
                SendMove(fp);
            }
            return true;
        }

        private void StopAutoPan()
        {
            _autoPanActive = false;
            _autoPanZoneSinceMs = 0;
        }

        private void LegacyPointerDown(MouseEventArgs e, bool fromTouch)
        {
            if (fromTouch)
            {
                if (e.Button == MouseButtons.Left) TouchDown(LegacyTouchId, PixelCenter(e.X, e.Y));
                return;
            }
            PenDown(PixelCenter(e.X, e.Y), e.Button == MouseButtons.Right);
        }

        private void LegacyPointerMove(MouseEventArgs e, bool fromTouch)
        {
            if (fromTouch)
            {
                if (FindContact(LegacyTouchId) != null) TouchMove(LegacyTouchId, PixelCenter(e.X, e.Y));
                return;
            }
            PenMove(PixelCenter(e.X, e.Y));
        }

        private void LegacyPointerUp(MouseEventArgs e, bool fromTouch)
        {
            if (fromTouch)
            {
                TouchUp(LegacyTouchId, PixelCenter(e.X, e.Y), false);
                return;
            }
            PenUp(PixelCenter(e.X, e.Y), false);
        }
    }
}
