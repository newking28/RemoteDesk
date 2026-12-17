using System;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class RemoteView
    {
        private const int MaxContacts = 10;
        private const int DoubleTapMs = 400;
        private const int LongPressMs = 550;
        private const int TwoFingerTapMs = 250;
        private const int ThreeFingerTapMs = 350;
        private const int TouchpadTapMs = 350;
        private const double TouchpadGain = 1.4;
        private const double InertiaTimeConstantMs = 325.0;
        private const int VelocitySamples = 8;
        private const int PalmRejectMs = 300;

        private enum GestureKind
        {
            None,
            Pending,
            Drag,
            Hold,
            PanOne,
            CursorMove,
            Multi,
            Pinch,
            Scroll,
            Three,
            Ended
        }

        private sealed class TouchPoint
        {
            public uint Id;
            public bool Active;
            public PointF Start;
            public PointF Cur;
            public PointF Prev;
            public long DownMs;
            public Point LastFrame;
            public bool HasLastFrame;
            public float MaxTravel;
        }

        private readonly TouchPoint[] _touch = new TouchPoint[MaxContacts];
        private int _touchCount;
        private ViewNative.POINTER_INFO _pointerInfo;

        private GestureKind _gKind;
        private int _gMax;
        private long _gStartMs;
        private long _gSecondMs;
        private long _gThirdMs;
        private long _gFirstUpMs;
        private float _gMaxTravel;
        private PointF _gC0;
        private PointF _gCPrev;
        private double _gD0;
        private double _gDPrev;
        private int _gAxis;
        private double _gAccX;
        private double _gAccY;
        private Point _gAnchor;
        private Point _gTapFrame;
        private bool _gSecondTap;
        private bool _gLongPress;
        private bool _gButtonHeld;
        private bool _gTpSecond;
        private long _gLastMoveMs;
        private long _lastTapUpMs;
        private PointF _lastTapClient;
        private Point _lastTapFrame;

        private readonly long[] _sampleT = new long[VelocitySamples];
        private readonly double[] _sampleX = new double[VelocitySamples];
        private readonly double[] _sampleY = new double[VelocitySamples];
        private int _sampleCount;
        private int _sampleHead;
        private double _scrollPosX;
        private double _scrollPosY;

        private bool _scrollActionPending;
        private bool _nativeActionPending;
        private bool _inertiaActive;
        private double _inertiaVx;
        private double _inertiaVy;
        private long _inertiaLastMs;
        private Point _inertiaAnchor;
        private int _inertiaAxis;
        private double _inertiaAccX;
        private double _inertiaAccY;

        private bool _penActive;
        private long _lastPenMs;
        private uint _penId;
        private byte _penButton = NoButton;
        private PointF _penStart;
        private float _penTravel;

        private double _vcX;
        private double _vcY;
        private bool _vcInit;
        private long _vcLastUserMs;
        private long _vcSyncedMs;

        private bool UseNativeTouch => _touchMode == TouchMode.NativeTouch && _inputEnabled;

        private static float Distance(PointF a, PointF b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private bool HandlePointerMessage(ref Message m)
        {
            if (!ViewNative.PointerApiAvailable) return false;
            uint id = (uint)((long)m.WParam & 0xFFFF);
            if (!ViewNative.GetPointerType(id, out int type))
            {
                if (FindContact(id) != null) type = ViewNative.PT_TOUCH;
                else if (_penActive && _penId == id) type = ViewNative.PT_PEN;
                else return false;
            }
            if (type != ViewNative.PT_TOUCH && type != ViewNative.PT_PEN) return false;
            PointF p;
            uint flags = 0;
            if (ViewNative.GetPointerInfo(id, out _pointerInfo))
            {
                var pt = _pointerInfo.ptPixelLocation;
                ViewNative.ScreenToClient(_hwnd, ref pt);
                p = PixelCenter(pt.X, pt.Y);
                flags = _pointerInfo.pointerFlags;
            }
            else
            {
                long lp = (long)m.LParam;
                var pt = new ViewNative.POINT { X = (short)(lp & 0xFFFF), Y = (short)((lp >> 16) & 0xFFFF) };
                ViewNative.ScreenToClient(_hwnd, ref pt);
                p = PixelCenter(pt.X, pt.Y);
                if (m.Msg != ViewNative.WM_POINTERUP && m.Msg != ViewNative.WM_POINTERCAPTURECHANGED) flags = ViewNative.POINTER_FLAG_INCONTACT;
            }
            try
            {
                if (RouteToPen(id, type)) HandlePenPointer(m.Msg, id, p, flags);
                else HandleTouchPointer(m.Msg, id, p, flags);
            }
            catch (Exception ex)
            {
                LogThrottled("Lỗi xử lý thao tác cảm ứng", ex);
            }
            m.Result = IntPtr.Zero;
            return true;
        }

        private bool RouteToPen(uint id, int type)
        {
            if (FindContact(id) != null) return false;
            if (_penActive && _penId == id) return true;
            return type == ViewNative.PT_PEN && _inputEnabled;
        }

        private void HandleTouchPointer(int msg, uint id, PointF p, uint flags)
        {
            switch (msg)
            {
                case ViewNative.WM_POINTERDOWN:
                    TouchDown(id, p);
                    if (_touchCount == 1 && FindContact(id) != null) RaiseLocalPointerEvent(true, p, MouseButtons.Left);
                    break;
                case ViewNative.WM_POINTERUPDATE:
                    if ((flags & ViewNative.POINTER_FLAG_CANCELED) != 0) EndTouchPointer(id, p, true);
                    else if ((flags & ViewNative.POINTER_FLAG_INCONTACT) != 0) TouchMove(id, p);
                    break;
                case ViewNative.WM_POINTERUP:
                case ViewNative.WM_POINTERCAPTURECHANGED:
                    EndTouchPointer(id, p, msg == ViewNative.WM_POINTERCAPTURECHANGED || (flags & ViewNative.POINTER_FLAG_CANCELED) != 0);
                    break;
            }
        }

        private void EndTouchPointer(uint id, PointF p, bool canceled)
        {
            bool tracked = FindContact(id) != null;
            TouchUp(id, p, canceled);
            if (tracked && _touchCount == 0) RaiseLocalPointerEvent(false, p, MouseButtons.Left);
        }

        private void HandlePenPointer(int msg, uint id, PointF p, uint flags)
        {
            switch (msg)
            {
                case ViewNative.WM_POINTERDOWN:
                    {
                        _penId = id;
                        bool barrel = (flags & ViewNative.POINTER_FLAG_SECONDBUTTON) != 0;
                        PenDown(p, barrel);
                        RaiseLocalPointerEvent(true, p, barrel ? MouseButtons.Right : MouseButtons.Left);
                        break;
                    }
                case ViewNative.WM_POINTERUPDATE:
                    if (_penActive && id != _penId) break;
                    if ((flags & ViewNative.POINTER_FLAG_CANCELED) != 0)
                    {
                        if (_penActive)
                        {
                            PenUp(p, true);
                            RaiseLocalPointerEvent(false, p, MouseButtons.Left);
                        }
                        break;
                    }
                    if (!_penActive && (flags & ViewNative.POINTER_FLAG_INCONTACT) != 0) break;
                    PenMove(p);
                    break;
                case ViewNative.WM_POINTERUP:
                case ViewNative.WM_POINTERCAPTURECHANGED:
                    if (id == _penId && _penActive)
                    {
                        bool canceled = msg == ViewNative.WM_POINTERCAPTURECHANGED || (flags & ViewNative.POINTER_FLAG_CANCELED) != 0;
                        PenUp(p, canceled);
                        RaiseLocalPointerEvent(false, p, MouseButtons.Left);
                    }
                    break;
            }
        }

        private void RaiseLocalPointerEvent(bool down, PointF p, MouseButtons button)
        {
            try
            {
                var args = new MouseEventArgs(button, down ? 1 : 0, (int)Math.Floor(p.X), (int)Math.Floor(p.Y), 0);
                if (down) base.OnMouseDown(args);
                else base.OnMouseUp(args);
            }
            catch (Exception ex)
            {
                LogThrottled("Lỗi xử lý sự kiện chạm", ex);
            }
        }

        private TouchPoint FindContact(uint id)
        {
            for (int i = 0; i < _touch.Length; i++)
            {
                var t = _touch[i];
                if (t.Active && t.Id == id) return t;
            }
            return null;
        }

        private TouchPoint AllocContact(uint id)
        {
            for (int i = 0; i < _touch.Length; i++)
            {
                var t = _touch[i];
                if (t.Active) continue;
                t.Active = true;
                t.Id = id;
                t.HasLastFrame = false;
                t.MaxTravel = 0;
                _touchCount++;
                return t;
            }
            return null;
        }

        private void FreeContact(TouchPoint t)
        {
            if (!t.Active) return;
            t.Active = false;
            _touchCount = Math.Max(0, _touchCount - 1);
        }

        private PointF Centroid()
        {
            float sx = 0, sy = 0;
            int n = 0;
            for (int i = 0; i < _touch.Length; i++)
            {
                var t = _touch[i];
                if (!t.Active) continue;
                sx += t.Cur.X;
                sy += t.Cur.Y;
                n++;
            }
            return n == 0 ? PointF.Empty : new PointF(sx / n, sy / n);
        }

        private double Spread(PointF center)
        {
            double sum = 0;
            int n = 0;
            for (int i = 0; i < _touch.Length; i++)
            {
                var t = _touch[i];
                if (!t.Active) continue;
                sum += Distance(t.Cur, center);
                n++;
            }
            return n < 2 ? 0 : sum / n * 2;
        }

        private void TouchDown(uint id, PointF p)
        {
            if (_penActive || (_lastPenMs != 0 && Clock.NowMs - _lastPenMs < PalmRejectMs)) return;
            if (FindContact(id) != null)
            {
                TouchMove(id, p);
                return;
            }
            var c = AllocContact(id);
            if (c == null) return;
            long now = Clock.NowMs;
            c.Start = p;
            c.Cur = p;
            c.Prev = p;
            c.DownMs = now;
            StopInertia();
            MarkTouchActivity();
            if (!Focused) Focus();
            if (UseNativeTouch)
            {
                EmitTouch(c, TouchContact.FlagDown);
                AddRipple(p, RippleTouch);
                return;
            }
            if (_touchCount == 1) BeginGesture(c, now);
            else AddFinger(now);
        }

        private void TouchMove(uint id, PointF p)
        {
            var c = FindContact(id);
            if (c == null) return;
            if (p.X == c.Cur.X && p.Y == c.Cur.Y) return;
            c.Prev = c.Cur;
            c.Cur = p;
            float travel = Distance(c.Cur, c.Start);
            if (travel > c.MaxTravel) c.MaxTravel = travel;
            if (travel > _gMaxTravel) _gMaxTravel = travel;
            if (UseNativeTouch)
            {
                EmitTouch(c, TouchContact.FlagUpdate);
                return;
            }
            long now = Clock.NowMs;
            switch (_gKind)
            {
                case GestureKind.Pending:
                    if (travel > _slop) BeginSingleMove(c, now);
                    break;
                case GestureKind.Drag:
                    if (_touchMode == TouchMode.Touchpad && _inputEnabled) MoveVirtualBy(c.Cur.X - c.Prev.X, c.Cur.Y - c.Prev.Y, now);
                    else DragTo(c.Cur);
                    break;
                case GestureKind.CursorMove:
                    MoveVirtualBy(c.Cur.X - c.Prev.X, c.Cur.Y - c.Prev.Y, now);
                    break;
                case GestureKind.PanOne:
                    PanBy(c.Cur.X - c.Prev.X, c.Cur.Y - c.Prev.Y);
                    break;
                case GestureKind.Multi:
                    ClassifyMulti(now);
                    break;
                case GestureKind.Pinch:
                    PinchStep();
                    break;
                case GestureKind.Scroll:
                    ScrollStep(now);
                    break;
                case GestureKind.Three:
                    ThreeStep();
                    break;
            }
        }

        private void TouchUp(uint id, PointF p, bool canceled)
        {
            var c = FindContact(id);
            if (c == null) return;
            if (!canceled) TouchMove(id, p);
            long now = Clock.NowMs;
            if (UseNativeTouch)
            {
                EmitTouch(c, canceled ? (byte)(TouchContact.FlagUp | TouchContact.FlagCancel) : TouchContact.FlagUp);
                FreeContact(c);
                if (_touchCount == 0) FinishNativeAction();
                return;
            }
            if (_gFirstUpMs == 0) _gFirstUpMs = now;
            FreeContact(c);
            if (canceled)
            {
                CancelGesture();
                if (_touchCount == 0) ResetGesture();
                return;
            }
            if (_touchCount > 0)
            {
                FingerLifted(now);
                return;
            }
            EndGesture(c, now);
        }

        private void BeginGesture(TouchPoint c, long now)
        {
            ResetGesture();
            _gKind = GestureKind.Pending;
            _gMax = 1;
            _gStartMs = now;
            if (!_inputEnabled || !_xf.HasFrame) return;
            if (_touchMode == TouchMode.Touchpad)
            {
                EnsureVirtualCursor();
                _gTpSecond = !_leftLocked && _lastTapUpMs > 0 && now - _lastTapUpMs <= DoubleTapMs;
                _gLastMoveMs = now;
                return;
            }
            _gSecondTap = _lastTapUpMs > 0 && now - _lastTapUpMs <= DoubleTapMs && Distance(c.Start, _lastTapClient) <= _slop * 2;
            _gTapFrame = _gSecondTap ? _lastTapFrame : ClientToFrame(c.Start);
            SendMove(_gTapFrame);
            if (!_leftLocked)
            {
                _gLongPress = true;
                StartRing(c.Start, now);
            }
        }

        private void AddFinger(long now)
        {
            if (_touchCount > _gMax) _gMax = _touchCount;
            if (_gLongPress)
            {
                _gLongPress = false;
                StopRing();
            }
            if (_gButtonHeld)
            {
                SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, _pointerFrame);
                _gButtonHeld = false;
                RaiseActionPerformed();
            }
            HideDragPill();
            switch (_gKind)
            {
                case GestureKind.Hold:
                case GestureKind.Ended:
                    _gKind = GestureKind.Ended;
                    return;
                case GestureKind.Scroll:
                    FinishScrollAction();
                    if (_touchCount < 3)
                    {
                        _gKind = GestureKind.Ended;
                        return;
                    }
                    _gKind = GestureKind.Three;
                    _gThirdMs = now;
                    break;
                case GestureKind.Pinch:
                    if (_touchCount >= 3)
                    {
                        _gKind = GestureKind.Three;
                        _gThirdMs = now;
                    }
                    break;
                case GestureKind.Three:
                    break;
                default:
                    if (_touchCount == 2)
                    {
                        _gKind = GestureKind.Multi;
                        _gSecondMs = now;
                    }
                    else
                    {
                        _gKind = GestureKind.Three;
                        _gThirdMs = now;
                    }
                    break;
            }
            Rebaseline();
        }

        private void Rebaseline()
        {
            PointF c = Centroid();
            double d = Spread(c);
            _gC0 = c;
            _gCPrev = c;
            _gD0 = d;
            _gDPrev = d;
        }

        private void FingerLifted(long now)
        {
            switch (_gKind)
            {
                case GestureKind.Scroll:
                    StartInertiaIfFlick(now);
                    _gKind = GestureKind.Ended;
                    FinishScrollAction();
                    break;
                case GestureKind.Pinch:
                case GestureKind.Three:
                    Rebaseline();
                    break;
            }
        }

        private void EndGesture(TouchPoint last, long now)
        {
            var kind = _gKind;
            _gLongPress = false;
            StopRing();
            switch (kind)
            {
                case GestureKind.Pending:
                    TapEnd(last, now);
                    break;
                case GestureKind.Drag:
                    if (_gButtonHeld)
                    {
                        Point at = _touchMode == TouchMode.Touchpad ? VirtualCursorFrame() : ClientToFrame(last.Cur);
                        SendMove(at);
                        SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, at);
                        _gButtonHeld = false;
                        RaiseActionPerformed();
                    }
                    _lastTapUpMs = 0;
                    break;
                case GestureKind.Multi:
                    if (_gMax == 2 && _gMaxTravel <= _slop * 1.5f && _gFirstUpMs - _gSecondMs <= TwoFingerTapMs && _gFirstUpMs - _gStartMs <= TwoFingerTapMs + 250) TwoFingerTap();
                    break;
                case GestureKind.Three:
                    if (_gMax >= 3 && _gMaxTravel <= _slop * 1.5f && _gFirstUpMs - _gThirdMs <= ThreeFingerTapMs) RaiseThreeFingerTap();
                    break;
                case GestureKind.Pinch:
                    FinishPinch();
                    break;
                case GestureKind.Scroll:
                    StartInertiaIfFlick(now);
                    break;
            }
            HideDragPill();
            _gKind = GestureKind.None;
            FinishScrollAction();
        }

        private void ResetGesture()
        {
            _gKind = GestureKind.None;
            _gMax = 0;
            _gStartMs = 0;
            _gSecondMs = 0;
            _gThirdMs = 0;
            _gFirstUpMs = 0;
            _gMaxTravel = 0;
            _gAxis = 0;
            _gAccX = 0;
            _gAccY = 0;
            _gSecondTap = false;
            _gTpSecond = false;
            _gLongPress = false;
            _gButtonHeld = false;
            _sampleCount = 0;
            _scrollPosX = 0;
            _scrollPosY = 0;
            StopRing();
            HideDragPill();
        }

        private void CancelGesture()
        {
            if (_gButtonHeld)
            {
                SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, _pointerFrame);
                _gButtonHeld = false;
                RaiseActionPerformed();
            }
            _gLongPress = false;
            StopRing();
            HideDragPill();
            if (_gKind == GestureKind.Pinch) FinishPinch();
            if (_gKind != GestureKind.None) _gKind = GestureKind.Ended;
            FinishScrollAction();
        }

        private void CancelAllTouches()
        {
            StopInertia();
            if (_touchCount > 0)
            {
                if (UseNativeTouch)
                {
                    var msg = new TouchMsg();
                    for (int i = 0; i < _touch.Length; i++)
                    {
                        var t = _touch[i];
                        if (!t.Active || !t.HasLastFrame) continue;
                        msg.Contacts.Add(new TouchContact { Id = t.Id, X = t.LastFrame.X, Y = t.LastFrame.Y, Flags = (byte)(TouchContact.FlagUp | TouchContact.FlagCancel) });
                    }
                    if (msg.Contacts.Count > 0) RaiseTouch(msg);
                }
                for (int i = 0; i < _touch.Length; i++) _touch[i].Active = false;
                _touchCount = 0;
            }
            FinishNativeAction();
            if (_gKind != GestureKind.None || _gButtonHeld) CancelGesture();
            ResetGesture();
        }

        private void FinishNativeAction()
        {
            if (!_nativeActionPending) return;
            _nativeActionPending = false;
            RaiseActionPerformed();
        }

        private void FinishScrollAction()
        {
            if (!_scrollActionPending || _inertiaActive) return;
            _scrollActionPending = false;
            RaiseActionPerformed();
        }

        private void BeginSingleMove(TouchPoint c, long now)
        {
            if (_gLongPress)
            {
                _gLongPress = false;
                StopRing();
            }
            if (!_inputEnabled || !_xf.HasFrame)
            {
                _gKind = GestureKind.PanOne;
                PanBy(c.Cur.X - c.Start.X, c.Cur.Y - c.Start.Y);
                return;
            }
            if (_touchMode == TouchMode.Touchpad)
            {
                bool pressAfterMove = _gTpSecond && !_leftLocked;
                _gKind = pressAfterMove || _leftLocked ? GestureKind.Drag : GestureKind.CursorMove;
                _lastTapUpMs = 0;
                _gLastMoveMs = now - 16;
                MoveVirtualBy(c.Cur.X - c.Start.X, c.Cur.Y - c.Start.Y, now);
                if (pressAfterMove)
                {
                    Point at = VirtualCursorFrame();
                    SendMove(at);
                    SendButton(MouseMsg.KindDown, MouseMsg.ButtonLeft, at);
                    _gButtonHeld = true;
                }
                return;
            }
            if (!_leftLocked)
            {
                SendMove(_gTapFrame);
                SendButton(MouseMsg.KindDown, MouseMsg.ButtonLeft, _gTapFrame);
                _gButtonHeld = true;
            }
            _gKind = GestureKind.Drag;
            _lastTapUpMs = 0;
            DragTo(c.Cur);
        }

        private void DragTo(PointF p)
        {
            SendMove(ClientToFrame(p));
            ShowDragPill(p);
        }

        private void TapEnd(TouchPoint c, long now)
        {
            if (!_inputEnabled || !_xf.HasFrame) return;
            if (_touchMode == TouchMode.Touchpad)
            {
                if (now - _gStartMs > TouchpadTapMs || _leftLocked)
                {
                    _lastTapUpMs = 0;
                    return;
                }
                Point at = VirtualCursorFrame();
                byte button = MouseMsg.ButtonLeft;
                if (_rightArmed && !_gTpSecond)
                {
                    button = MouseMsg.ButtonRight;
                    DisarmRightClick();
                }
                SendClick(button, at);
                AddRipple(VirtualCursorClient(), button == MouseMsg.ButtonRight ? RippleRight : RippleLeft);
                _lastTapUpMs = button == MouseMsg.ButtonLeft ? now : 0;
                RaiseActionPerformed();
                return;
            }
            if (_leftLocked)
            {
                _lastTapUpMs = 0;
                return;
            }
            byte b = MouseMsg.ButtonLeft;
            if (_rightArmed)
            {
                b = MouseMsg.ButtonRight;
                DisarmRightClick();
            }
            SendClick(b, _gTapFrame);
            AddRipple(FrameToClient(_gTapFrame.X + 0.5, _gTapFrame.Y + 0.5), b == MouseMsg.ButtonRight ? RippleRight : RippleLeft);
            if (b == MouseMsg.ButtonLeft)
            {
                _lastTapUpMs = now;
                if (!_gSecondTap)
                {
                    _lastTapClient = c.Start;
                    _lastTapFrame = _gTapFrame;
                }
            }
            else
            {
                _lastTapUpMs = 0;
            }
            RaiseActionPerformed();
        }

        private void TwoFingerTap()
        {
            if (!_inputEnabled || !_xf.HasFrame) return;
            Point at = _touchMode == TouchMode.Touchpad ? VirtualCursorFrame() : ClientToFrame(_gC0);
            SendClick(MouseMsg.ButtonRight, at);
            if (_rightArmed) DisarmRightClick();
            AddRipple(FrameToClient(at.X + 0.5, at.Y + 0.5), RippleRight);
            _lastTapUpMs = 0;
            RaiseActionPerformed();
        }

        private bool StepLongPress(long now)
        {
            if (!_gLongPress) return false;
            if (_gKind != GestureKind.Pending || _touchCount != 1 || !_inputEnabled || !_xf.HasFrame || _leftLocked)
            {
                _gLongPress = false;
                StopRing();
                return false;
            }
            long elapsed = now - _gStartMs;
            if (elapsed >= LongPressMs)
            {
                _gLongPress = false;
                StopRing();
                _gKind = GestureKind.Hold;
                if (_rightArmed) DisarmRightClick();
                SendClick(MouseMsg.ButtonRight, _gTapFrame);
                AddRipple(FrameToClient(_gTapFrame.X + 0.5, _gTapFrame.Y + 0.5), RippleRight);
                _lastTapUpMs = 0;
                RaiseActionPerformed();
                return false;
            }
            if (elapsed >= RingDelayMs - 20) InvalidateClient(_ringRect);
            return true;
        }

        private void ClassifyMulti(long now)
        {
            if (_touchCount < 2) return;
            PointF c = Centroid();
            double d = Spread(c);
            double distanceChange = Math.Abs(d - _gD0);
            double midpointMove = Distance(c, _gC0);
            if (Math.Max(distanceChange, midpointMove) <= _slop) return;
            if (distanceChange > midpointMove || !_inputEnabled || !_xf.HasFrame)
            {
                _gKind = GestureKind.Pinch;
                _gCPrev = _gC0;
                _gDPrev = _gD0;
                PinchStep();
                return;
            }
            _gKind = GestureKind.Scroll;
            double mx = Math.Abs(c.X - _gC0.X), my = Math.Abs(c.Y - _gC0.Y);
            _gAxis = mx > my * 2 ? 1 : my > mx * 2 ? 2 : 0;
            _gAnchor = _touchMode == TouchMode.Touchpad ? VirtualCursorFrame() : ClientToFrame(_gC0);
            SendMove(_gAnchor);
            _gAccX = 0;
            _gAccY = 0;
            _gCPrev = _gC0;
            _scrollPosX = 0;
            _scrollPosY = 0;
            _sampleCount = 0;
            AddScrollSample(now);
            ScrollStep(now);
        }

        private void PinchStep()
        {
            PointF c = Centroid();
            double d = Spread(c);
            bool zoomed = false;
            if (_touchCount >= 2 && _gDPrev > 1 && d > 1)
            {
                double factor = d / _gDPrev;
                bool atFit = _scaleMode == ViewScaleMode.Fit && factor <= 1;
                if (!atFit && Math.Abs(factor - 1) > 0.0005)
                {
                    ZoomMove(CurrentUniformScale() * factor, _gCPrev.X, _gCPrev.Y, c.X, c.Y, true);
                    zoomed = true;
                }
            }
            if (!zoomed) PanBy(c.X - _gCPrev.X, c.Y - _gCPrev.Y);
            _gCPrev = c;
            _gDPrev = d;
        }

        private void FinishPinch()
        {
            MarkInteractive();
            if (_scaleMode == ViewScaleMode.Zoom && _zoomScale <= FitScale() * 1.01)
            {
                SetScaleMode(ViewScaleMode.Fit, true);
                return;
            }
            RaiseViewChangedIfNeeded(false);
        }

        private void ScrollStep(long now)
        {
            PointF c = Centroid();
            double dx = c.X - _gCPrev.X, dy = c.Y - _gCPrev.Y;
            _gCPrev = c;
            if (dx == 0 && dy == 0) return;
            _scrollPosX += dx;
            _scrollPosY += dy;
            AddScrollSample(now);
            ApplyScroll(dx, dy, _gAxis, _gAnchor, ref _gAccX, ref _gAccY);
        }

        private void ApplyScroll(double dx, double dy, int axis, Point anchor, ref double accX, ref double accY)
        {
            double unitsPerPixel = 2.0 / Math.Max(0.5, Theme.DpiScale);
            if (axis != 1) accY += dy * unitsPerPixel;
            if (axis != 2) accX -= dx * unitsPerPixel;
            int ny = (int)accY;
            if (ny != 0)
            {
                accY -= ny;
                SendWheel(MouseMsg.KindWheel, ny, anchor);
                _scrollActionPending = true;
            }
            int nx = (int)accX;
            if (nx != 0)
            {
                accX -= nx;
                SendWheel(MouseMsg.KindHWheel, nx, anchor);
                _scrollActionPending = true;
            }
        }

        private void AddScrollSample(long now)
        {
            _sampleHead = (_sampleHead + 1) % VelocitySamples;
            _sampleT[_sampleHead] = now;
            _sampleX[_sampleHead] = _scrollPosX;
            _sampleY[_sampleHead] = _scrollPosY;
            if (_sampleCount < VelocitySamples) _sampleCount++;
        }

        private bool ComputeScrollVelocity(long now, out double vx, out double vy)
        {
            vx = 0;
            vy = 0;
            if (_sampleCount < 2) return false;
            long newestT = _sampleT[_sampleHead];
            if (now - newestT > 80) return false;
            int oldest = _sampleHead;
            for (int k = 1; k < _sampleCount; k++)
            {
                int idx = (_sampleHead - k + VelocitySamples) % VelocitySamples;
                if (newestT - _sampleT[idx] > 120) break;
                oldest = idx;
            }
            long span = newestT - _sampleT[oldest];
            if (span < 12) return false;
            vx = (_sampleX[_sampleHead] - _sampleX[oldest]) / span;
            vy = (_sampleY[_sampleHead] - _sampleY[oldest]) / span;
            return true;
        }

        private void StartInertiaIfFlick(long now)
        {
            if (!_inputEnabled || !_xf.HasFrame) return;
            if (!ComputeScrollVelocity(now, out double vx, out double vy)) return;
            if (_gAxis == 1) vy = 0;
            if (_gAxis == 2) vx = 0;
            double speed = Math.Sqrt(vx * vx + vy * vy) / Math.Max(0.5, Theme.DpiScale);
            if (speed < 0.5) return;
            _inertiaActive = true;
            _inertiaVx = vx;
            _inertiaVy = vy;
            _inertiaLastMs = now;
            _inertiaAnchor = _gAnchor;
            _inertiaAxis = _gAxis;
            _inertiaAccX = _gAccX;
            _inertiaAccY = _gAccY;
            EnsureAnim();
        }

        private void StopInertia()
        {
            _inertiaActive = false;
            _inertiaVx = 0;
            _inertiaVy = 0;
            FinishScrollAction();
        }

        private bool StepInertia(long now)
        {
            if (!_inertiaActive) return false;
            if (!_inputEnabled || !_xf.HasFrame)
            {
                StopInertia();
                return false;
            }
            double dt = Math.Min(50, Math.Max(1, now - _inertiaLastMs));
            _inertiaLastMs = now;
            double dx = _inertiaVx * dt, dy = _inertiaVy * dt;
            double decay = Math.Exp(-dt / InertiaTimeConstantMs);
            _inertiaVx *= decay;
            _inertiaVy *= decay;
            ApplyScroll(dx, dy, _inertiaAxis, _inertiaAnchor, ref _inertiaAccX, ref _inertiaAccY);
            double speed = Math.Sqrt(_inertiaVx * _inertiaVx + _inertiaVy * _inertiaVy) / Math.Max(0.5, Theme.DpiScale);
            if (speed < 0.03)
            {
                StopInertia();
                return false;
            }
            return true;
        }

        private void ThreeStep()
        {
            PointF c = Centroid();
            PanBy(c.X - _gCPrev.X, c.Y - _gCPrev.Y);
            _gCPrev = c;
        }

        private void EmitTouch(TouchPoint changed, byte flag)
        {
            bool layout = _xf.HasFrame;
            if (!layout && ((flag & TouchContact.FlagUp) == 0 || !changed.HasLastFrame)) return;
            if (!changed.HasLastFrame)
            {
                if (flag != TouchContact.FlagDown && flag != TouchContact.FlagUpdate) return;
                flag = TouchContact.FlagDown;
            }
            Point fp = layout ? ClientToFrame(changed.Cur) : changed.LastFrame;
            if (flag == TouchContact.FlagUpdate && fp == changed.LastFrame) return;
            var msg = new TouchMsg();
            for (int i = 0; i < _touch.Length && msg.Contacts.Count < MaxContacts; i++)
            {
                var t = _touch[i];
                if (!t.Active) continue;
                bool isChanged = ReferenceEquals(t, changed);
                if (!isChanged && !t.HasLastFrame) continue;
                Point tp = isChanged ? fp : layout ? ClientToFrame(t.Cur) : t.LastFrame;
                msg.Contacts.Add(new TouchContact { Id = t.Id, X = tp.X, Y = tp.Y, Flags = isChanged ? flag : TouchContact.FlagUpdate });
                t.LastFrame = tp;
                t.HasLastFrame = true;
            }
            if (msg.Contacts.Count == 0) return;
            NotePointerFrame(fp);
            RaiseTouch(msg);
            _nativeActionPending = true;
            InvalidateCursorOverlay();
        }

        private void PenDown(PointF p, bool barrel)
        {
            _lastPenMs = Clock.NowMs;
            MarkTouchActivity();
            StopInertia();
            if (!Focused) Focus();
            if (_touchCount > 0) CancelAllTouches();
            _penActive = true;
            _penButton = NoButton;
            _penStart = p;
            _penTravel = 0;
            if (!_inputEnabled || !_xf.HasFrame) return;
            Point fp = ClientToFrame(p);
            SyncVirtualCursorToMouse(fp);
            SendMove(fp);
            byte button = barrel ? MouseMsg.ButtonRight : MouseMsg.ButtonLeft;
            if (_rightArmed)
            {
                button = MouseMsg.ButtonRight;
                DisarmRightClick();
            }
            if (button == MouseMsg.ButtonLeft && _leftLocked) return;
            _penButton = button;
            SendButton(MouseMsg.KindDown, button, fp);
        }

        private void PenMove(PointF p)
        {
            _lastPenMs = Clock.NowMs;
            if (_penActive)
            {
                float travel = Distance(p, _penStart);
                if (travel > _penTravel) _penTravel = travel;
            }
            if (!_inputEnabled || !_xf.HasFrame) return;
            MarkTouchActivity();
            Point fp = ClientToFrame(p);
            SyncVirtualCursorToMouse(fp);
            SendMove(fp);
        }

        private void PenUp(PointF p, bool canceled)
        {
            if (!_penActive) return;
            _penActive = false;
            _lastPenMs = Clock.NowMs;
            byte button = _penButton;
            _penButton = NoButton;
            if (button == NoButton || !_inputEnabled) return;
            if (!_xf.HasFrame) canceled = true;
            Point fp = canceled ? _pointerFrame : ClientToFrame(p);
            if (!canceled) SendMove(fp);
            SendButton(MouseMsg.KindUp, button, fp);
            if (!canceled && _penTravel <= _slop) AddRipple(p, button == MouseMsg.ButtonRight ? RippleRight : RippleLeft);
            RaiseActionPerformed();
        }

        private void CancelPen()
        {
            if (_penActive) PenUp(PointF.Empty, true);
        }

        private void EnsureVirtualCursor()
        {
            if (_vcInit) return;
            var xf = _xf;
            if (!xf.HasFrame) return;
            Point p = BestKnownPointer();
            _vcX = p.X;
            _vcY = p.Y;
            _vcInit = true;
            _vcLastUserMs = 0;
            _vcSyncedMs = _remoteCursorMs;
        }

        private Point VirtualCursorFrame()
        {
            var xf = _xf;
            if (!xf.HasFrame) return Point.Empty;
            int x = (int)Math.Floor(_vcX), y = (int)Math.Floor(_vcY);
            return new Point(Math.Max(0, Math.Min(xf.FrameW - 1, x)), Math.Max(0, Math.Min(xf.FrameH - 1, y)));
        }

        private PointF VirtualCursorClient() => FrameToClient(_vcX, _vcY);

        private void MoveVirtualBy(double dx, double dy, long now)
        {
            var xf = _xf;
            if (!xf.HasFrame || (dx == 0 && dy == 0)) return;
            EnsureVirtualCursor();
            double dt = Math.Max(1, now - _gLastMoveMs);
            _gLastMoveMs = now;
            double dpi = Math.Max(0.5, Theme.DpiScale);
            double speed = Math.Sqrt(dx * dx + dy * dy) / dpi / dt;
            double acceleration = 1.0 + Math.Min(0.8, Math.Max(0, (speed - 0.3) * 0.6));
            double sx = (double)xf.Cw / xf.FrameW, sy = (double)xf.Ch / xf.FrameH;
            _vcX = Math.Max(0, Math.Min(xf.FrameW - 1, _vcX + dx * TouchpadGain * acceleration / sx));
            _vcY = Math.Max(0, Math.Min(xf.FrameH - 1, _vcY + dy * TouchpadGain * acceleration / sy));
            _vcLastUserMs = now;
            EnsureVirtualCursorVisible();
            SendMove(VirtualCursorFrame());
            InvalidateCursorOverlay();
            if (_gKind == GestureKind.Drag) ShowDragPill(VirtualCursorClient());
        }

        private void EnsureVirtualCursorVisible()
        {
            if (_scaleMode != ViewScaleMode.Zoom && _scaleMode != ViewScaleMode.Actual) return;
            var size = ClientSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            PointF c = VirtualCursorClient();
            float margin = Math.Min(Theme.S(48f), Math.Min(size.Width, size.Height) / 4f);
            double dx = 0, dy = 0;
            if (c.X < margin) dx = margin - c.X;
            else if (c.X > size.Width - margin) dx = size.Width - margin - c.X;
            if (c.Y < margin) dy = margin - c.Y;
            else if (c.Y > size.Height - margin) dy = size.Height - margin - c.Y;
            if (dx != 0 || dy != 0) PanBy(dx, dy);
        }

        private void SyncVirtualCursorToMouse(Point fp)
        {
            if (_touchMode != TouchMode.Touchpad || !_vcInit) return;
            if ((int)Math.Floor(_vcX) == fp.X && (int)Math.Floor(_vcY) == fp.Y) return;
            _vcX = fp.X;
            _vcY = fp.Y;
            _vcLastUserMs = Clock.NowMs;
            InvalidateCursorOverlay();
        }

        private bool StepVirtualCursorSync(long now)
        {
            if (_touchMode != TouchMode.Touchpad || !_vcInit || !_inputEnabled) return false;
            if (_touchCount > 0 || _gButtonHeld || _inertiaActive) return true;
            if (_remoteCursorMs == 0 || _remoteCursorMs <= _vcSyncedMs) return false;
            if (VirtualCursorFrame() == _remoteCursor)
            {
                _vcSyncedMs = _remoteCursorMs;
                return false;
            }
            if (now - _vcLastUserMs < 900 || now - _pointerFrameMs < 900 || now - _remoteCursorMs < 400) return true;
            _vcSyncedMs = _remoteCursorMs;
            _vcX = _remoteCursor.X;
            _vcY = _remoteCursor.Y;
            InvalidateCursorOverlay();
            return false;
        }
    }
}
