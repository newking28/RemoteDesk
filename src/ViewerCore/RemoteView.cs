using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class RemoteView : Control
    {
        private static readonly Color ViewBackColor = Color.FromArgb(18, 19, 23);
        private const double MaxZoomScale = 8.0;
        private const double ZoomStepFactor = 1.25;
        private const string TabletPenProperty = "MicrosoftTabletPenServiceProperty";

        private FrameDecoder _decoder;
        private ViewScaleMode _scaleMode = ViewScaleMode.Fit;
        private TouchMode _touchMode = TouchMode.DirectMouse;
        private bool _inputEnabled = true;
        private bool _showRemoteCursor = true;
        private bool _captureSystemKeys;
        private bool _leftLocked;
        private bool _rightArmed;

        private int _frameW;
        private int _frameH;
        private double _scaleX = 1;
        private double _scaleY = 1;
        private double _offX;
        private double _offY;
        private double _zoomScale = 1;
        private volatile ViewXform _xf = ViewXform.Empty;
        private volatile bool _hasFrameContent;
        private IntPtr _hwnd;
        private int _fullInvalidatePending;

        private float _lastRaisedZoom = -1f;
        private float _lastRaisedZoomY = -1f;
        private int _lastRaisedMode = -1;
        private long _lastViewChangedMs;
        private bool _viewChangedPending;

        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly System.Windows.Forms.Timer _slowTimer;
        private readonly int _slop;
        private Form _form;
        private long _lastErrorLogMs;
        private readonly int _uiThreadId = Thread.CurrentThread.ManagedThreadId;
        private readonly Action<Action> _runPosted;

        public RemoteView()
        {
            _runPosted = RunPosted;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.Selectable, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.DoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, false);
            TabStop = true;
            ImeMode = ImeMode.Disable;
            BackColor = ViewBackColor;
            ForeColor = Theme.DarkText;
            _slop = Math.Max(4, Theme.S(10));
            for (int i = 0; i < _touch.Length; i++) _touch[i] = new TouchPoint();
            _animTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _animTimer.Tick += OnAnimTick;
            _slowTimer = new System.Windows.Forms.Timer { Interval = 200 };
            _slowTimer.Tick += OnSlowTick;
        }

        public event Action<MouseMsg> MouseInput;
        public event Action<KeyMsg> KeyInput;
        public event Action<TouchMsg> TouchInput;
        public event Action ActionPerformed;
        public event Action ThreeFingerTap;
        public event Action ViewChanged;
        public event Action<string> TextInput;
        public event Action InputStateChanged;

        protected override ImeMode DefaultImeMode => ImeMode.Disable;

        protected override Size DefaultSize => new Size(Theme.S(640), Theme.S(400));

        public FrameDecoder Decoder
        {
            get => _decoder;
            set
            {
                if (ReferenceEquals(_decoder, value)) return;
                _decoder = value;
                _hasFrameContent = false;
                if (value != null)
                {
                    int w = 0, h = 0, frames = 0;
                    try
                    {
                        lock (value.SyncRoot)
                        {
                            w = value.Width;
                            h = value.Height;
                            frames = value.FramesDecoded;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Không đọc được kích thước khung hình", ex);
                    }
                    if (w > 0 && h > 0)
                    {
                        _hasFrameContent = frames > 0;
                        ApplyFrameSize(w, h);
                    }
                }
                InvalidateAll();
            }
        }

        public ViewScaleMode ScaleMode
        {
            get => _scaleMode;
            set => SetScaleMode(value, true);
        }

        public float ZoomFactor
        {
            get
            {
                var xf = _xf;
                if (xf.HasFrame) return (float)xf.Cw / xf.FrameW;
                return (float)_scaleX;
            }
        }

        public float ZoomFactorY
        {
            get
            {
                var xf = _xf;
                if (xf.HasFrame) return (float)xf.Ch / xf.FrameH;
                return (float)_scaleY;
            }
        }

        public bool HasFrame => HasFrameIn(_xf);

        public Size FrameSize
        {
            get
            {
                var xf = _xf;
                return HasFrameIn(xf) ? new Size(xf.FrameW, xf.FrameH) : Size.Empty;
            }
        }

        public Rectangle ContentBounds
        {
            get
            {
                var xf = _xf;
                return HasFrameIn(xf) && xf.HasFrame ? xf.Content : Rectangle.Empty;
            }
        }

        private bool HasFrameIn(ViewXform xf) => _decoder != null && _hasFrameContent && xf.FrameW > 0 && xf.FrameH > 0;

        public TouchMode TouchMode
        {
            get => _touchMode;
            set
            {
                if (_touchMode == value) return;
                CancelAllTouches();
                _touchMode = value;
                _vcInit = false;
                if (value == TouchMode.Touchpad) EnsureVirtualCursor();
                UpdateLocalCursor();
                InvalidateHints();
                InvalidateAll();
            }
        }

        public bool InputEnabled
        {
            get => _inputEnabled;
            set
            {
                if (_inputEnabled == value) return;
                if (!value)
                {
                    ReleaseAllInput();
                    _rightArmed = false;
                }
                else
                {
                    CancelAllTouches();
                    CancelPen();
                }
                _inputEnabled = value;
                UpdateHook();
                UpdateLocalCursor();
                InvalidateAll();
                RaiseInputStateChanged();
            }
        }

        public bool ShowRemoteCursor
        {
            get => _showRemoteCursor;
            set
            {
                if (_showRemoteCursor == value) return;
                InvalidateCursorOverlay();
                _showRemoteCursor = value;
                UpdateLocalCursor();
                InvalidateCursorOverlay();
            }
        }

        public bool CaptureSystemKeys
        {
            get => _captureSystemKeys;
            set
            {
                if (_captureSystemKeys == value) return;
                _captureSystemKeys = value;
                UpdateHook();
            }
        }

        public bool LeftButtonLocked
        {
            get => _leftLocked;
            set
            {
                if (_leftLocked == value) return;
                if (value)
                {
                    if (!_inputEnabled || !_xf.HasFrame) return;
                    if (!TakeOverLeftButton())
                    {
                        Point at = RemoteCursorPosition;
                        SendMove(at);
                        SendButton(MouseMsg.KindDown, MouseMsg.ButtonLeft, at);
                    }
                    _leftLocked = true;
                }
                else
                {
                    _leftLocked = false;
                    if (_inputEnabled)
                    {
                        Point at = RemoteCursorPosition;
                        SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, at);
                        RaiseActionPerformed();
                    }
                }
                InvalidateHints();
                RaiseInputStateChanged();
            }
        }

        public bool RightClickArmed => _rightArmed;

        public Point RemoteCursorPosition
        {
            get
            {
                if (_touchMode == TouchMode.Touchpad && _inputEnabled)
                {
                    if (!_vcInit && IsUiThread()) EnsureVirtualCursor();
                    if (_vcInit) return VirtualCursorFrame();
                }
                return BestKnownPointer();
            }
        }

        public void ZoomIn()
        {
            if (!IsUiThread())
            {
                PostUi(ZoomIn);
                return;
            }
            if (!_xf.HasFrame) return;
            var size = ClientSize;
            ZoomAround(CurrentUniformScale() * ZoomStepFactor, size.Width / 2.0, size.Height / 2.0, false);
        }

        public void ZoomOut()
        {
            if (!IsUiThread())
            {
                PostUi(ZoomOut);
                return;
            }
            if (!_xf.HasFrame) return;
            double target = CurrentUniformScale() / ZoomStepFactor;
            if (target <= FitScale() * 1.001)
            {
                SetScaleMode(ViewScaleMode.Fit, true);
                return;
            }
            var size = ClientSize;
            ZoomAround(target, size.Width / 2.0, size.Height / 2.0, false);
        }

        public void SetZoom(float scale)
        {
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f) return;
            if (!IsUiThread())
            {
                PostUi(() => SetZoom(scale));
                return;
            }
            if (!_xf.HasFrame)
            {
                bool changed = _scaleMode != ViewScaleMode.Zoom;
                _scaleMode = ViewScaleMode.Zoom;
                _zoomScale = Math.Min(MaxZoomScale, scale);
                RaiseViewChangedIfNeeded(changed);
                return;
            }
            if (scale <= FitScale() * 1.001)
            {
                SetScaleMode(ViewScaleMode.Fit, true);
                return;
            }
            var size = ClientSize;
            ZoomAround(scale, size.Width / 2.0, size.Height / 2.0, false);
        }

        public void ResetView()
        {
            if (!IsUiThread())
            {
                PostUi(ResetView);
                return;
            }
            if (_scaleMode == ViewScaleMode.Fit)
            {
                UpdateLayout();
                InvalidateAll();
                ShowZoomIndicator();
                return;
            }
            SetScaleMode(ViewScaleMode.Fit, true);
        }

        public void ArmRightClick()
        {
            if (!IsUiThread())
            {
                PostUi(ArmRightClick);
                return;
            }
            if (!_inputEnabled) return;
            if (_rightArmed) return;
            _rightArmed = true;
            InvalidateHints();
            RaiseInputStateChanged();
        }

        public void DisarmRightClick()
        {
            if (!IsUiThread())
            {
                PostUi(DisarmRightClick);
                return;
            }
            if (!_rightArmed) return;
            _rightArmed = false;
            InvalidateHints();
            RaiseInputStateChanged();
        }

        public void ClickAtCursor(byte button, bool doubleClick)
        {
            if (button > MouseMsg.ButtonX2) return;
            if (!IsUiThread())
            {
                PostUi(() => ClickAtCursor(button, doubleClick));
                return;
            }
            if (!_inputEnabled || !_xf.HasFrame) return;
            Point at = RemoteCursorPosition;
            SendMove(at);
            int count = doubleClick ? 2 : 1;
            bool unlocked = false;
            if (button == MouseMsg.ButtonLeft && _leftLocked)
            {
                _leftLocked = false;
                unlocked = true;
                SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, at);
                count--;
            }
            else if (DetachHeldButton(button))
            {
                SendButton(MouseMsg.KindUp, button, at);
                count--;
            }
            for (int i = 0; i < count; i++)
            {
                SendButton(MouseMsg.KindDown, button, at);
                SendButton(MouseMsg.KindUp, button, at);
            }
            if (button == MouseMsg.ButtonRight && _rightArmed) DisarmRightClick();
            if (unlocked)
            {
                InvalidateHints();
                RaiseInputStateChanged();
            }
            AddRipple(FrameToClient(at.X + 0.5, at.Y + 0.5), button == MouseMsg.ButtonRight ? RippleRight : RippleLeft);
            RaiseActionPerformed();
        }

        public void ScrollAtCursor(int delta, bool horizontal)
        {
            if (delta == 0) return;
            if (!IsUiThread())
            {
                PostUi(() => ScrollAtCursor(delta, horizontal));
                return;
            }
            if (!_inputEnabled || !_xf.HasFrame) return;
            Point at = RemoteCursorPosition;
            SendMove(at);
            SendWheel(horizontal ? MouseMsg.KindHWheel : MouseMsg.KindWheel, delta, at);
        }

        public void ReleaseAllInput()
        {
            if (!IsUiThread())
            {
                PostUi(ReleaseAllInput);
                return;
            }
            ReleasePhysicalKeys();
            ReleasePhysicalButtons();
            CancelAllTouches();
            CancelPen();
            if (_leftLocked)
            {
                _leftLocked = false;
                if (_inputEnabled)
                {
                    SendButton(MouseMsg.KindUp, MouseMsg.ButtonLeft, RemoteCursorPosition);
                    RaiseActionPerformed();
                }
                InvalidateHints();
                RaiseInputStateChanged();
            }
        }

        private bool TakeOverLeftButton() => DetachHeldButton(MouseMsg.ButtonLeft);

        private bool DetachHeldButton(byte button)
        {
            bool held = false;
            int bit = 1 << button;
            if ((_physButtons & bit) != 0)
            {
                _physButtons &= ~bit;
                if (button == MouseMsg.ButtonRight) _armedLeftAsRight = false;
                held = true;
            }
            if (button == MouseMsg.ButtonLeft && _gButtonHeld)
            {
                _gButtonHeld = false;
                held = true;
            }
            if (_penActive && _penButton == button)
            {
                _penButton = NoButton;
                held = true;
            }
            return held;
        }

        public void OnFrameDecoded(FrameDecodeResult result)
        {
            if (result == null || IsDisposed) return;
            var xf = _xf;
            if (result.Resized || result.Width != xf.FrameW || result.Height != xf.FrameH)
            {
                int w = result.Width, h = result.Height;
                _hasFrameContent = w > 0 && h > 0;
                if (IsUiThread()) ApplyFrameSize(w, h);
                else PostUi(() => ApplyFrameSize(w, h));
                InvalidateAll();
                return;
            }
            if (!_hasFrameContent)
            {
                _hasFrameContent = true;
                InvalidateAll();
                return;
            }
            if (Volatile.Read(ref _fullInvalidatePending) != 0) return;
            IntPtr hwnd = Volatile.Read(ref _hwnd);
            if (hwnd == IntPtr.Zero || !xf.HasFrame) return;
            var dirty = result.Dirty;
            if (dirty == null || dirty.Length == 0)
            {
                if (result.KeyFrame) InvalidateAll();
                return;
            }
            if (dirty.Length > 48)
            {
                int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
                for (int i = 0; i < dirty.Length; i++)
                {
                    var d = dirty[i];
                    if (d.Width <= 0 || d.Height <= 0) continue;
                    if (d.Left < l) l = d.Left;
                    if (d.Top < t) t = d.Top;
                    if (d.Right > r) r = d.Right;
                    if (d.Bottom > b) b = d.Bottom;
                }
                if (r > l && b > t) InvalidateFrameRect(hwnd, xf, l, t, r, b);
                return;
            }
            for (int i = 0; i < dirty.Length; i++)
            {
                var d = dirty[i];
                if (d.Width <= 0 || d.Height <= 0) continue;
                InvalidateFrameRect(hwnd, xf, d.Left, d.Top, d.Right, d.Bottom);
            }
        }

        private static void InvalidateFrameRect(IntPtr hwnd, ViewXform xf, int left, int top, int right, int bottom)
        {
            var rc = new ViewNative.RECT
            {
                Left = xf.Cx + (int)((long)left * xf.Cw / xf.FrameW) - 2,
                Top = xf.Cy + (int)((long)top * xf.Ch / xf.FrameH) - 2,
                Right = xf.Cx + (int)(((long)right * xf.Cw + xf.FrameW - 1) / xf.FrameW) + 2,
                Bottom = xf.Cy + (int)(((long)bottom * xf.Ch + xf.FrameH - 1) / xf.FrameH) + 2
            };
            ViewNative.InvalidateRect(hwnd, ref rc, false);
        }

        private void ApplyFrameSize(int w, int h)
        {
            if (IsDisposed) return;
            if (w <= 0 || h <= 0)
            {
                InvalidateAll();
                return;
            }
            if (w == _frameW && h == _frameH && _xf.FrameW == w && _xf.FrameH == h)
            {
                InvalidateAll();
                return;
            }
            if (_frameW > 0 && _frameH > 0 && _vcInit)
            {
                _vcX = _vcX * w / _frameW;
                _vcY = _vcY * h / _frameH;
            }
            if (_frameW > 0 && _frameH > 0 && (_scaleMode == ViewScaleMode.Zoom || _scaleMode == ViewScaleMode.Actual))
            {
                var size = ClientSize;
                double fx = (size.Width / 2.0 - _offX) / _scaleX * w / _frameW;
                double fy = (size.Height / 2.0 - _offY) / _scaleY * h / _frameH;
                double s = _scaleMode == ViewScaleMode.Actual ? 1.0 : _zoomScale;
                _offX = size.Width / 2.0 - fx * s;
                _offY = size.Height / 2.0 - fy * s;
            }
            _frameW = w;
            _frameH = h;
            _hasLastMove = false;
            _pointerFrameMs = 0;
            bool modeChanged = false;
            if (_scaleMode == ViewScaleMode.Zoom && _zoomScale <= FitScale() * 1.001)
            {
                _scaleMode = ViewScaleMode.Fit;
                modeChanged = true;
            }
            LayoutChanged(modeChanged);
        }

        private void SetScaleMode(ViewScaleMode mode, bool indicator)
        {
            if (mode == _scaleMode)
            {
                if (indicator && _xf.HasFrame) ShowZoomIndicator();
                return;
            }
            var size = ClientSize;
            double cx = size.Width / 2.0, cy = size.Height / 2.0;
            double fx = _scaleX > 0 ? (cx - _offX) / _scaleX : 0;
            double fy = _scaleY > 0 ? (cy - _offY) / _scaleY : 0;
            var previous = _scaleMode;
            _scaleMode = mode;
            if (mode == ViewScaleMode.Zoom && previous != ViewScaleMode.Zoom) _zoomScale = CurrentUniformScale();
            if (mode == ViewScaleMode.Actual || mode == ViewScaleMode.Zoom)
            {
                double s = mode == ViewScaleMode.Actual ? 1.0 : ClampZoom(_zoomScale);
                _offX = cx - fx * s;
                _offY = cy - fy * s;
            }
            LayoutChanged(true);
            if (indicator && _xf.HasFrame) ShowZoomIndicator();
        }

        private double CurrentUniformScale()
        {
            if (_scaleMode == ViewScaleMode.Stretch) return Math.Min(_scaleX, _scaleY);
            return _scaleX;
        }

        private double FitScale()
        {
            if (_frameW <= 0 || _frameH <= 0) return 1.0;
            var size = ClientSize;
            int vw = Math.Max(1, size.Width), vh = Math.Max(1, size.Height);
            return Math.Min((double)vw / _frameW, (double)vh / _frameH);
        }

        private double MaxZoom() => Math.Max(MaxZoomScale, FitScale());

        private double ClampZoom(double s)
        {
            if (double.IsNaN(s) || s <= 0) s = FitScale();
            return Math.Max(FitScale(), Math.Min(MaxZoom(), s));
        }

        private void ZoomAround(double newScale, double focusX, double focusY, bool interactive)
        {
            ZoomMove(newScale, focusX, focusY, focusX, focusY, interactive);
        }

        private void ZoomMove(double newScale, double fromX, double fromY, double toX, double toY, bool interactive)
        {
            if (_frameW <= 0 || _frameH <= 0 || _scaleX <= 0 || _scaleY <= 0) return;
            newScale = ClampZoom(newScale);
            double frameX = (fromX - _offX) / _scaleX;
            double frameY = (fromY - _offY) / _scaleY;
            bool modeChanged = _scaleMode != ViewScaleMode.Zoom;
            _scaleMode = ViewScaleMode.Zoom;
            _zoomScale = newScale;
            _scaleX = newScale;
            _scaleY = newScale;
            _offX = toX - frameX * newScale;
            _offY = toY - frameY * newScale;
            if (interactive) MarkInteractive();
            LayoutChanged(modeChanged, interactive);
            ShowZoomIndicator();
        }

        private bool PanBy(double dx, double dy)
        {
            if (_scaleMode != ViewScaleMode.Zoom && _scaleMode != ViewScaleMode.Actual) return false;
            if (!_xf.HasFrame) return false;
            var before = _xf;
            _offX += dx;
            _offY += dy;
            UpdateLayout();
            var after = _xf;
            if (after.Cx == before.Cx && after.Cy == before.Cy) return false;
            MarkInteractive();
            InvalidateAll();
            OnTransformChanged();
            return true;
        }

        private void UpdateLayout()
        {
            var size = ClientSize;
            int vw = Math.Max(0, size.Width), vh = Math.Max(0, size.Height);
            int fw = _frameW, fh = _frameH;
            if (fw <= 0 || fh <= 0 || vw <= 0 || vh <= 0)
            {
                _xf = new ViewXform(fw, fh, 0, 0, 0, 0);
                return;
            }
            int cw, ch, cx, cy;
            switch (_scaleMode)
            {
                case ViewScaleMode.Stretch:
                    _scaleX = (double)vw / fw;
                    _scaleY = (double)vh / fh;
                    _offX = 0;
                    _offY = 0;
                    cw = vw;
                    ch = vh;
                    cx = 0;
                    cy = 0;
                    break;
                case ViewScaleMode.Actual:
                case ViewScaleMode.Zoom:
                    {
                        double s = _scaleMode == ViewScaleMode.Actual ? 1.0 : (_zoomScale = ClampZoom(_zoomScale));
                        _scaleX = s;
                        _scaleY = s;
                        double cwD = fw * s, chD = fh * s;
                        _offX = cwD <= vw ? (vw - cwD) / 2 : Math.Min(0, Math.Max(vw - cwD, _offX));
                        _offY = chD <= vh ? (vh - chD) / 2 : Math.Min(0, Math.Max(vh - chD, _offY));
                        cw = Math.Max(1, (int)Math.Round(cwD));
                        ch = Math.Max(1, (int)Math.Round(chD));
                        cx = cw <= vw ? (vw - cw) / 2 : Math.Min(0, Math.Max(vw - cw, (int)Math.Round(_offX)));
                        cy = ch <= vh ? (vh - ch) / 2 : Math.Min(0, Math.Max(vh - ch, (int)Math.Round(_offY)));
                        break;
                    }
                default:
                    {
                        double s = Math.Min((double)vw / fw, (double)vh / fh);
                        _scaleX = s;
                        _scaleY = s;
                        cw = Math.Max(1, Math.Min(vw, (int)Math.Round(fw * s)));
                        ch = Math.Max(1, Math.Min(vh, (int)Math.Round(fh * s)));
                        cx = (vw - cw) / 2;
                        cy = (vh - ch) / 2;
                        _offX = cx;
                        _offY = cy;
                        break;
                    }
            }
            _xf = new ViewXform(fw, fh, cx, cy, cw, ch);
        }

        private void LayoutChanged(bool modeChanged, bool interactive = false)
        {
            UpdateLayout();
            InvalidateAll();
            OnTransformChanged();
            RaiseViewChangedIfNeeded(modeChanged, interactive);
        }

        private void OnTransformChanged()
        {
            UpdateLocalCursor();
        }

        private void RaiseViewChangedIfNeeded(bool force, bool throttle = false)
        {
            float zoom = ZoomFactor;
            float zoomY = ZoomFactorY;
            int mode = (int)_scaleMode;
            if (!force && mode == _lastRaisedMode && Math.Abs(zoom - _lastRaisedZoom) < 0.0005f && Math.Abs(zoomY - _lastRaisedZoomY) < 0.0005f) return;
            long now = Clock.NowMs;
            if (throttle && !force && now - _lastViewChangedMs < 60)
            {
                _viewChangedPending = true;
                EnsureAnim();
                return;
            }
            RaiseViewChangedNow(now);
        }

        private void RaiseViewChangedNow(long now)
        {
            _viewChangedPending = false;
            _lastViewChangedMs = now;
            _lastRaisedZoom = ZoomFactor;
            _lastRaisedZoomY = ZoomFactorY;
            _lastRaisedMode = (int)_scaleMode;
            var h = ViewChanged;
            if (h == null) return;
            try { h(); }
            catch (Exception ex) { Log.Error("Lỗi xử lý thay đổi thu phóng", ex); }
        }

        private Point ClientToFrame(double x, double y)
        {
            var xf = _xf;
            if (!xf.HasFrame) return Point.Empty;
            double fx = (x - xf.Cx) * xf.FrameW / xf.Cw;
            double fy = (y - xf.Cy) * xf.FrameH / xf.Ch;
            int ix = fx <= 0 ? 0 : fx >= xf.FrameW - 1 ? xf.FrameW - 1 : (int)fx;
            int iy = fy <= 0 ? 0 : fy >= xf.FrameH - 1 ? xf.FrameH - 1 : (int)fy;
            return new Point(ix, iy);
        }

        private Point ClientToFrame(PointF p) => ClientToFrame(p.X, p.Y);

        public Point ClientToFrame(Point client) => ClientToFrame(client.X + 0.5, client.Y + 0.5);

        public Point FrameToClient(Point frame)
        {
            var xf = _xf;
            if (!xf.HasFrame) return Point.Empty;
            double x = xf.Cx + (frame.X + 0.5) * xf.Cw / xf.FrameW;
            double y = xf.Cy + (frame.Y + 0.5) * xf.Ch / xf.FrameH;
            return new Point((int)Math.Floor(x), (int)Math.Floor(y));
        }

        private PointF FrameToClient(double fx, double fy)
        {
            var xf = _xf;
            if (!xf.HasFrame) return PointF.Empty;
            return new PointF((float)(xf.Cx + fx * xf.Cw / xf.FrameW), (float)(xf.Cy + fy * xf.Ch / xf.FrameH));
        }

        private static PointF PixelCenter(int x, int y) => new PointF(x + 0.5f, y + 0.5f);

        private void InvalidateAll()
        {
            Interlocked.Exchange(ref _fullInvalidatePending, 1);
            IntPtr h = Volatile.Read(ref _hwnd);
            if (h != IntPtr.Zero) ViewNative.InvalidateRect(h, IntPtr.Zero, false);
        }

        private void InvalidateClient(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            IntPtr h = Volatile.Read(ref _hwnd);
            if (h == IntPtr.Zero) return;
            var rc = new ViewNative.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
            ViewNative.InvalidateRect(h, ref rc, false);
        }

        private void InvalidateClient(RectangleF r, int pad)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            InvalidateClient(Rectangle.FromLTRB((int)Math.Floor(r.Left) - pad, (int)Math.Floor(r.Top) - pad, (int)Math.Ceiling(r.Right) + pad, (int)Math.Ceiling(r.Bottom) + pad));
        }

        private bool PostUi(Action action)
        {
            if (action == null || IsDisposed || Disposing || !IsHandleCreated) return false;
            try
            {
                BeginInvoke(_runPosted, action);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void RunPosted(Action action)
        {
            if (IsDisposed) return;
            try { action(); }
            catch (Exception ex) { LogThrottled("Lỗi xử lý tác vụ trên màn hình điều khiển", ex); }
        }

        private bool IsUiThread()
        {
            if (IsHandleCreated) return !InvokeRequired;
            return Thread.CurrentThread.ManagedThreadId == _uiThreadId;
        }

        private void LogThrottled(string message, Exception ex)
        {
            long now = Clock.NowMs;
            if (now - _lastErrorLogMs < 5000) return;
            _lastErrorLogMs = now;
            Log.Error(message, ex);
        }

        private void RaiseMouse(MouseMsg m)
        {
            if (!_inputEnabled) return;
            var h = MouseInput;
            if (h == null) return;
            try { h(m); }
            catch (Exception ex) { LogThrottled("Lỗi gửi thao tác chuột", ex); }
        }

        private void RaiseKey(KeyMsg k)
        {
            if (!_inputEnabled) return;
            var h = KeyInput;
            if (h == null) return;
            try { h(k); }
            catch (Exception ex) { LogThrottled("Lỗi gửi phím", ex); }
        }

        private void RaiseTouch(TouchMsg t)
        {
            if (!_inputEnabled) return;
            var h = TouchInput;
            if (h == null) return;
            try { h(t); }
            catch (Exception ex) { LogThrottled("Lỗi gửi thao tác cảm ứng", ex); }
        }

        private void RaiseText(string text)
        {
            if (!_inputEnabled || string.IsNullOrEmpty(text)) return;
            var h = TextInput;
            if (h == null) return;
            try { h(text); }
            catch (Exception ex) { LogThrottled("Lỗi gửi văn bản", ex); }
        }

        private void RaiseActionPerformed()
        {
            if (!_inputEnabled) return;
            var h = ActionPerformed;
            if (h == null) return;
            try { h(); }
            catch (Exception ex) { LogThrottled("Lỗi xử lý sau thao tác", ex); }
        }

        private void RaiseThreeFingerTap()
        {
            var h = ThreeFingerTap;
            if (h == null) return;
            try { h(); }
            catch (Exception ex) { LogThrottled("Lỗi xử lý chạm ba ngón", ex); }
        }

        private void RaiseInputStateChanged()
        {
            var h = InputStateChanged;
            if (h == null) return;
            try { h(); }
            catch (Exception ex) { LogThrottled("Lỗi cập nhật trạng thái chuột", ex); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            IntPtr h = Handle;
            Volatile.Write(ref _hwnd, h);
            ViewNative.SetProp(h, TabletPenProperty, new IntPtr(ViewNative.TabletDisableFlags));
            ViewNative.DisableTouchFeedback(h);
            AttachForm();
            UpdateLayout();
            SyncFrameSizeFromDecoder();
            DrainPendingShapes();
            ApplyPendingCursor();
            DrainPendingToasts();
            InvalidateHints();
            UpdateHook();
            InvalidateAll();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { ReleaseTransientInput(); }
            catch (Exception ex) { Log.Error("Lỗi nhả phím khi đóng màn hình điều khiển", ex); }
            IntPtr h = Volatile.Read(ref _hwnd);
            Volatile.Write(ref _hwnd, IntPtr.Zero);
            DisposeHook();
            _animTimer.Stop();
            _slowTimer.Stop();
            if (h != IntPtr.Zero) ViewNative.RemoveProp(h, TabletPenProperty);
            ReleasePaintResources();
            base.OnHandleDestroyed(e);
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            AttachForm();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            AttachForm();
            if (!Visible) ReleaseTransientInput();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateLayout();
            InvalidateAll();
            OnTransformChanged();
            LayoutToasts();
            InvalidateHints();
            LayoutZoomIndicator();
            if (_touchMode == TouchMode.Touchpad && _vcInit && _inputEnabled) EnsureVirtualCursorVisible();
            RaiseViewChangedIfNeeded(false);
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            FreeBackgroundBrush();
            InvalidateAll();
        }

        private void AttachForm()
        {
            Form f = FindForm();
            if (ReferenceEquals(f, _form)) return;
            if (_form != null) _form.Deactivate -= OnFormDeactivate;
            _form = f;
            if (_form != null) _form.Deactivate += OnFormDeactivate;
        }

        private void OnFormDeactivate(object sender, EventArgs e)
        {
            try { ReleaseTransientInput(); }
            catch (Exception ex) { Log.Error("Lỗi nhả phím khi chuyển cửa sổ", ex); }
        }

        private void ReleaseTransientInput()
        {
            ReleasePhysicalKeys();
            ReleasePhysicalButtons();
            CancelAllTouches();
            CancelPen();
            StopAutoPan();
        }

        private void EnsureAnim()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_animTimer.Enabled) _animTimer.Start();
        }

        private void EnsureSlow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_slowTimer.Enabled) _slowTimer.Start();
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            try
            {
                long now = Clock.NowMs;
                bool active = false;
                active |= StepRipples(now);
                active |= StepLongPress(now);
                active |= StepToasts(now);
                active |= StepZoomIndicator(now);
                active |= StepAutoPan(now);
                active |= StepInertia(now);
                active |= StepRefine(now);
                if (_viewChangedPending)
                {
                    if (now - _lastViewChangedMs >= 60) RaiseViewChangedNow(now);
                    else active = true;
                }
                if (!active) _animTimer.Stop();
            }
            catch (Exception ex)
            {
                _animTimer.Stop();
                LogThrottled("Lỗi hoạt ảnh màn hình điều khiển", ex);
            }
        }

        private void OnSlowTick(object sender, EventArgs e)
        {
            try
            {
                long now = Clock.NowMs;
                bool active = false;
                active |= StepMouseIdle(now);
                active |= StepPhysicalButtons();
                active |= StepVirtualCursorSync(now);
                active |= StepCursorPrediction(now);
                if (!active) _slowTimer.Stop();
            }
            catch (Exception ex)
            {
                _slowTimer.Stop();
                LogThrottled("Lỗi kiểm tra trạng thái chuột", ex);
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case ViewNative.WM_PAINT:
                    if (m.WParam == IntPtr.Zero)
                    {
                        PaintWindow(ref m);
                        return;
                    }
                    _paintRgnValid = false;
                    break;
                case ViewNative.WM_KEYDOWN:
                case ViewNative.WM_KEYUP:
                case ViewNative.WM_SYSKEYDOWN:
                case ViewNative.WM_SYSKEYUP:
                    if (HandleKeyMessage(ref m)) return;
                    break;
                case ViewNative.WM_CHAR:
                case ViewNative.WM_SYSCHAR:
                case ViewNative.WM_DEADCHAR:
                case ViewNative.WM_SYSDEADCHAR:
                    if (HandleCharMessage(ref m)) return;
                    break;
                case ViewNative.WM_GETDLGCODE:
                    if (_inputEnabled)
                    {
                        m.Result = new IntPtr(ViewNative.DLGC_WANTALLKEYS | ViewNative.DLGC_WANTARROWS | ViewNative.DLGC_WANTTAB | ViewNative.DLGC_WANTCHARS);
                        return;
                    }
                    break;
                case ViewNative.WM_MOUSEHWHEEL:
                    if (HandleHorizontalWheel(ref m)) return;
                    break;
                case ViewNative.WM_POINTERDOWN:
                case ViewNative.WM_POINTERUPDATE:
                case ViewNative.WM_POINTERUP:
                case ViewNative.WM_POINTERCAPTURECHANGED:
                case ViewNative.WM_POINTERENTER:
                case ViewNative.WM_POINTERLEAVE:
                    if (HandlePointerMessage(ref m)) return;
                    break;
                case ViewNative.WM_TABLET_QUERYSYSTEMGESTURESTATUS:
                    m.Result = new IntPtr(ViewNative.TabletDisableFlags);
                    return;
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { ReleaseAllInput(); }
                catch (Exception ex) { Log.Error("Lỗi nhả phím khi đóng màn hình điều khiển", ex); }
                _animTimer.Stop();
                _animTimer.Dispose();
                _slowTimer.Stop();
                _slowTimer.Dispose();
                DisposeHook();
                if (_form != null)
                {
                    _form.Deactivate -= OnFormDeactivate;
                    _form = null;
                }
                DisposeOverlayResources();
                ClearCursorShapes();
            }
            ReleasePaintResources();
            FreeBackgroundBrush();
            FreePaintRegion();
            base.Dispose(disposing);
        }

        private sealed class ViewXform
        {
            public static readonly ViewXform Empty = new ViewXform(0, 0, 0, 0, 0, 0);
            public readonly int FrameW;
            public readonly int FrameH;
            public readonly int Cx;
            public readonly int Cy;
            public readonly int Cw;
            public readonly int Ch;

            public ViewXform(int frameW, int frameH, int cx, int cy, int cw, int ch)
            {
                FrameW = frameW;
                FrameH = frameH;
                Cx = cx;
                Cy = cy;
                Cw = cw;
                Ch = ch;
            }

            public bool HasFrame => FrameW > 0 && FrameH > 0 && Cw > 0 && Ch > 0;

            public Rectangle Content => new Rectangle(Cx, Cy, Cw, Ch);
        }
    }
}
