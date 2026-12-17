using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class RemoteView
    {
        private const int RippleLeft = 0;
        private const int RippleRight = 1;
        private const int RippleTouch = 2;
        private const int RippleDurationMs = 420;
        private const int RingDelayMs = 150;
        private const int ToastFadeInMs = 150;
        private const int ToastFadeOutMs = 350;
        private const int ZoomIndicatorMs = 1300;
        private const int IndicatorFadeMs = 350;
        private const int RefineDelayMs = 180;
        private const int MotionWindowMs = 250;
        private const int InteractiveHoldMs = 120;
        private const int MaxToasts = 3;
        private static readonly IntPtr HgdiError = new IntPtr(-1);

        private IntPtr _frameDc;
        private IntPtr _frameDcDefaultBitmap;
        private IntPtr _backDc;
        private IntPtr _backBitmap;
        private IntPtr _backDefaultBitmap;
        private Graphics _backGraphics;
        private int _backW;
        private int _backH;
        private IntPtr _bgBrush;
        private IntPtr _paintRgn;
        private bool _paintRgnValid;
        private int _sizeSyncPosted;

        private long _lastLargePaintMs;
        private long _lastInteractiveMs;
        private long _interactiveUntilMs;
        private Rectangle _roughRect;
        private bool _refining;

        private readonly Ripple[] _ripples = new Ripple[12];
        private int _rippleCount;
        private readonly List<Toast> _toasts = new List<Toast>();
        private readonly List<KeyValuePair<string, int>> _pendingToasts = new List<KeyValuePair<string, int>>();

        private long _zoomIndicatorStartMs;
        private long _zoomIndicatorUntilMs;
        private string _zoomIndicatorText;
        private Rectangle _zoomIndicatorRect;
        private SizeF _zoomIndicatorTextSize;
        private GraphicsPath _zoomIndicatorPath;

        private bool _dragPillVisible;
        private Rectangle _dragPillRect;
        private SizeF _dragPillTextSize;
        private GraphicsPath _dragPillPath;

        private string _hintText;
        private bool _hintWarning;
        private Rectangle _hintRect;
        private SizeF _hintTextSize;
        private GraphicsPath _hintPath;

        private bool _ringActive;
        private PointF _ringCenter;
        private long _ringStartMs;
        private Rectangle _ringRect;

        private Rectangle _waitRect;
        private SizeF _waitTextSize;

        private SolidBrush _fillBrush;
        private SolidBrush _textBrush;
        private Pen _strokePen;
        private StringFormat _centerFormat;
        private Graphics _measureGraphics;
        private GraphicsPath _arrowPath;
        private readonly Rectangle[] _overlayRects = new Rectangle[32];
        private int _overlayCount;

        private Font _toastFont;
        private Font _pillFont;
        private Font _zoomFont;
        private Font _waitFont;

        private Font ToastFont => _toastFont ?? (_toastFont = Theme.Font(10.5f));
        private Font PillFont => _pillFont ?? (_pillFont = Theme.Font(9.5f, FontStyle.Bold));
        private Font ZoomFont => _zoomFont ?? (_zoomFont = Theme.Font(12f, FontStyle.Bold));
        private Font WaitFont => _waitFont ?? (_waitFont = Theme.Font(11f));

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _paintRgnValid = false;
            IntPtr hdc = e.Graphics.GetHdc();
            try { RenderToDc(hdc, e.ClipRectangle); }
            finally { e.Graphics.ReleaseHdc(hdc); }
        }

        private void PaintWindow(ref Message m)
        {
            IntPtr hwnd = m.HWnd;
            CapturePaintRegion();
            ViewNative.PAINTSTRUCT ps;
            IntPtr hdc = ViewNative.BeginPaint(hwnd, out ps);
            if (hdc == IntPtr.Zero)
            {
                _paintRgnValid = false;
                base.WndProc(ref m);
                return;
            }
            try
            {
                RenderToDc(hdc, Rectangle.FromLTRB(ps.rcPaint.Left, ps.rcPaint.Top, ps.rcPaint.Right, ps.rcPaint.Bottom));
            }
            finally
            {
                ViewNative.EndPaint(hwnd, ref ps);
                _paintRgnValid = false;
            }
            m.Result = IntPtr.Zero;
        }

        private void RenderToDc(IntPtr hdc, Rectangle clip)
        {
            Interlocked.Exchange(ref _fullInvalidatePending, 0);
            clip = Rectangle.Intersect(clip, ClientRectangle);
            if (clip.Width <= 0 || clip.Height <= 0) return;
            try
            {
                CollectOverlayRects();
                if (!OverlaysIntersect(clip))
                {
                    RenderScene(hdc, clip);
                    return;
                }
                var size = ClientSize;
                if (!EnsureBackBuffer(size.Width, size.Height))
                {
                    RenderScene(hdc, clip);
                    using (var direct = Graphics.FromHdc(hdc)) DrawOverlays(direct, clip);
                    return;
                }
                var g = _backGraphics;
                IntPtr back = g.GetHdc();
                try
                {
                    ViewNative.SelectClipRgn(back, _paintRgnValid ? _paintRgn : IntPtr.Zero);
                    ViewNative.IntersectClipRect(back, clip.Left, clip.Top, clip.Right, clip.Bottom);
                    RenderScene(back, clip);
                }
                finally
                {
                    ViewNative.SelectClipRgn(back, IntPtr.Zero);
                    g.ReleaseHdc(back);
                }
                g.SetClip(clip);
                try
                {
                    DrawOverlays(g, clip);
                    g.Flush(FlushIntention.Sync);
                }
                finally
                {
                    g.ResetClip();
                }
                ViewNative.BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, _backDc, clip.X, clip.Y, ViewNative.SRCCOPY);
            }
            catch (Exception ex)
            {
                LogThrottled("Lỗi vẽ màn hình điều khiển", ex);
            }
            finally
            {
                _refining = false;
            }
        }

        private void RenderScene(IntPtr hdc, Rectangle clip)
        {
            var xf = _xf;
            if (!xf.HasFrame || !_hasFrameContent || _decoder == null)
            {
                FillRectGdi(hdc, clip);
                return;
            }
            Rectangle content = xf.Content;
            FillOutside(hdc, clip, content);
            Rectangle area = Rectangle.Intersect(clip, content);
            if (area.Width <= 0 || area.Height <= 0) return;
            if (!BlitFrame(hdc, xf, area)) FillRectGdi(hdc, area);
        }

        private bool BlitFrame(IntPtr hdc, ViewXform xf, Rectangle area)
        {
            var decoder = _decoder;
            if (decoder == null) return false;
            if (_frameDc == IntPtr.Zero)
            {
                _frameDc = ViewNative.CreateCompatibleDC(IntPtr.Zero);
                if (_frameDc == IntPtr.Zero) return false;
            }
            long now = Clock.NowMs;
            lock (decoder.SyncRoot)
            {
                IntPtr bitmap = decoder.HBitmap;
                int w = decoder.Width, h = decoder.Height;
                if (bitmap == IntPtr.Zero || w <= 0 || h <= 0) return false;
                if (w != xf.FrameW || h != xf.FrameH)
                {
                    RequestFrameSizeSync();
                    return false;
                }
                IntPtr previous = ViewNative.SelectObject(_frameDc, bitmap);
                if (previous == IntPtr.Zero || previous == HgdiError) return false;
                if (_frameDcDefaultBitmap == IntPtr.Zero) _frameDcDefaultBitmap = previous;
                try
                {
                    if (xf.Cw == w && xf.Ch == h)
                    {
                        ViewNative.BitBlt(hdc, area.X, area.Y, area.Width, area.Height, _frameDc, area.X - xf.Cx, area.Y - xf.Cy, ViewNative.SRCCOPY);
                    }
                    else
                    {
                        AlignAxis(area.Left, area.Right, xf.Cx, xf.Cw, w, out int sx0, out int sx1, out int dx0, out int dx1);
                        AlignAxis(area.Top, area.Bottom, xf.Cy, xf.Ch, h, out int sy0, out int sy1, out int dy0, out int dy1);
                        bool downscale = xf.Cw < w || xf.Ch < h;
                        bool smooth = downscale && !UseFastStretch(area, xf, now);
                        ViewNative.SetStretchBltMode(hdc, smooth ? ViewNative.HALFTONE : ViewNative.COLORONCOLOR);
                        if (smooth) ViewNative.SetBrushOrgEx(hdc, 0, 0, IntPtr.Zero);
                        ViewNative.StretchBlt(hdc, dx0, dy0, dx1 - dx0, dy1 - dy0, _frameDc, sx0, sy0, sx1 - sx0, sy1 - sy0, ViewNative.SRCCOPY);
                    }
                    ViewNative.GdiFlush();
                }
                finally
                {
                    ViewNative.SelectObject(_frameDc, _frameDcDefaultBitmap);
                }
            }
            return true;
        }

        private bool UseFastStretch(Rectangle area, ViewXform xf, long now)
        {
            if (_refining) return false;
            long areaPx = (long)area.Width * area.Height;
            long contentPx = (long)xf.Cw * xf.Ch;
            bool large = areaPx >= 300000 && areaPx * 4 >= contentPx;
            bool fast = now < _interactiveUntilMs || (large && now - _lastLargePaintMs <= MotionWindowMs);
            if (large) _lastLargePaintMs = now;
            if (fast)
            {
                _roughRect = _roughRect.IsEmpty ? area : Rectangle.Union(_roughRect, area);
                EnsureAnim();
            }
            return fast;
        }

        private void MarkInteractive()
        {
            long now = Clock.NowMs;
            _lastInteractiveMs = now;
            _interactiveUntilMs = now + InteractiveHoldMs;
        }

        private bool StepRefine(long now)
        {
            if (_roughRect.IsEmpty) return false;
            long last = Math.Max(_lastLargePaintMs, _lastInteractiveMs);
            if (now - last < RefineDelayMs) return true;
            Rectangle r = _roughRect;
            _roughRect = Rectangle.Empty;
            _refining = true;
            InvalidateClient(r);
            return false;
        }

        private static void AlignAxis(int lo, int hi, int c0, int cLen, int sLen, out int s0, out int s1, out int d0, out int d1)
        {
            int g = Gcd(cLen, sLen);
            long stepS = sLen / g;
            long stepD = cLen / g;
            long a = FloorDiv((long)(lo - c0) * sLen, cLen) - 1;
            long b = CeilDiv((long)(hi - c0) * sLen, cLen) + 1;
            a = FloorDiv(a, stepS) * stepS;
            b = CeilDiv(b, stepS) * stepS;
            if (a < 0) a = 0;
            if (b > sLen) b = sLen;
            if (b <= a)
            {
                a = Math.Max(0, Math.Min(a, sLen - stepS));
                b = Math.Min(sLen, a + stepS);
            }
            s0 = (int)a;
            s1 = (int)b;
            d0 = c0 + (int)(a / stepS * stepD);
            d1 = c0 + (int)(b / stepS * stepD);
        }

        private static long FloorDiv(long a, long b)
        {
            long q = a / b;
            if (a % b != 0 && ((a < 0) != (b < 0))) q--;
            return q;
        }

        private static long CeilDiv(long a, long b) => -FloorDiv(-a, b);

        private static int Gcd(int a, int b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return Math.Max(1, a);
        }

        private void FillOutside(IntPtr hdc, Rectangle clip, Rectangle content)
        {
            if (clip.Top < content.Top) FillRectGdi(hdc, Rectangle.FromLTRB(clip.Left, clip.Top, clip.Right, Math.Min(clip.Bottom, content.Top)));
            if (clip.Bottom > content.Bottom) FillRectGdi(hdc, Rectangle.FromLTRB(clip.Left, Math.Max(clip.Top, content.Bottom), clip.Right, clip.Bottom));
            int top = Math.Max(clip.Top, content.Top), bottom = Math.Min(clip.Bottom, content.Bottom);
            if (bottom <= top) return;
            if (clip.Left < content.Left) FillRectGdi(hdc, Rectangle.FromLTRB(clip.Left, top, Math.Min(clip.Right, content.Left), bottom));
            if (clip.Right > content.Right) FillRectGdi(hdc, Rectangle.FromLTRB(Math.Max(clip.Left, content.Right), top, clip.Right, bottom));
        }

        private void FillRectGdi(IntPtr hdc, Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            if (_bgBrush == IntPtr.Zero) _bgBrush = ViewNative.CreateSolidBrush(ColorTranslator.ToWin32(BackColor));
            var rc = new ViewNative.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
            ViewNative.FillRect(hdc, ref rc, _bgBrush);
        }

        private bool EnsureBackBuffer(int w, int h)
        {
            if (w <= 0 || h <= 0) return false;
            if (_backDc != IntPtr.Zero && _backW >= w && _backH >= h) return true;
            FreeBackBuffer();
            int bw = (w + 63) & ~63;
            int bh = (h + 63) & ~63;
            IntPtr dc = ViewNative.CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr bmp = ViewNative.CreateDib32(bw, bh, true, out IntPtr bits);
            if (bmp == IntPtr.Zero || bits == IntPtr.Zero)
            {
                if (bmp != IntPtr.Zero) ViewNative.DeleteObject(bmp);
                ViewNative.DeleteDC(dc);
                return false;
            }
            _backDefaultBitmap = ViewNative.SelectObject(dc, bmp);
            _backDc = dc;
            _backBitmap = bmp;
            _backW = bw;
            _backH = bh;
            try
            {
                _backGraphics = Graphics.FromHdc(dc);
                _backGraphics.SmoothingMode = SmoothingMode.AntiAlias;
                _backGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                _backGraphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            }
            catch (Exception ex)
            {
                LogThrottled("Không tạo được bộ đệm vẽ", ex);
                FreeBackBuffer();
                return false;
            }
            return true;
        }

        private void FreeBackBuffer()
        {
            if (_backGraphics != null)
            {
                _backGraphics.Dispose();
                _backGraphics = null;
            }
            if (_backDc != IntPtr.Zero)
            {
                if (_backDefaultBitmap != IntPtr.Zero) ViewNative.SelectObject(_backDc, _backDefaultBitmap);
                ViewNative.DeleteDC(_backDc);
            }
            if (_backBitmap != IntPtr.Zero) ViewNative.DeleteObject(_backBitmap);
            _backDc = IntPtr.Zero;
            _backBitmap = IntPtr.Zero;
            _backDefaultBitmap = IntPtr.Zero;
            _backW = 0;
            _backH = 0;
        }

        private void ReleasePaintResources()
        {
            FreeBackBuffer();
            if (_frameDc != IntPtr.Zero)
            {
                if (_frameDcDefaultBitmap != IntPtr.Zero) ViewNative.SelectObject(_frameDc, _frameDcDefaultBitmap);
                ViewNative.DeleteDC(_frameDc);
            }
            _frameDc = IntPtr.Zero;
            _frameDcDefaultBitmap = IntPtr.Zero;
        }

        private void FreeBackgroundBrush()
        {
            if (_bgBrush != IntPtr.Zero) ViewNative.DeleteObject(_bgBrush);
            _bgBrush = IntPtr.Zero;
        }

        private void FreePaintRegion()
        {
            if (_paintRgn != IntPtr.Zero) ViewNative.DeleteObject(_paintRgn);
            _paintRgn = IntPtr.Zero;
            _paintRgnValid = false;
        }

        private void CapturePaintRegion()
        {
            _paintRgnValid = false;
            IntPtr h = Volatile.Read(ref _hwnd);
            if (h == IntPtr.Zero) return;
            if (_paintRgn == IntPtr.Zero) _paintRgn = ViewNative.CreateRectRgn(0, 0, 0, 0);
            if (_paintRgn == IntPtr.Zero) return;
            int kind = ViewNative.GetUpdateRgn(h, _paintRgn, false);
            _paintRgnValid = kind == ViewNative.SIMPLEREGION || kind == ViewNative.COMPLEXREGION;
        }

        private void RequestFrameSizeSync()
        {
            if (Interlocked.Exchange(ref _sizeSyncPosted, 1) != 0) return;
            if (!PostUi(SyncFrameSizeFromDecoder)) Interlocked.Exchange(ref _sizeSyncPosted, 0);
        }

        private void SyncFrameSizeFromDecoder()
        {
            Interlocked.Exchange(ref _sizeSyncPosted, 0);
            var decoder = _decoder;
            if (decoder == null || IsDisposed) return;
            int w, h;
            try
            {
                lock (decoder.SyncRoot)
                {
                    w = decoder.Width;
                    h = decoder.Height;
                }
            }
            catch (Exception ex)
            {
                LogThrottled("Không đọc được kích thước khung hình", ex);
                return;
            }
            if (w > 0 && h > 0 && (w != _frameW || h != _frameH || _xf.FrameW != w || _xf.FrameH != h)) ApplyFrameSize(w, h);
        }

        private void AddOverlay(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0 || _overlayCount >= _overlayRects.Length) return;
            _overlayRects[_overlayCount++] = r;
        }

        private void CollectOverlayRects()
        {
            _overlayCount = 0;
            if (GetCursorOverlay(out RectangleF cursorRect, out _))
            {
                Rectangle bounds = RoundOut(cursorRect, 2);
                if (bounds != _cursorOverlayRect)
                {
                    if (!_cursorOverlayRect.IsEmpty) InvalidateClient(_cursorOverlayRect);
                    InvalidateClient(bounds);
                    _cursorOverlayRect = bounds;
                }
                AddOverlay(bounds);
            }
            else if (!_cursorOverlayRect.IsEmpty)
            {
                InvalidateClient(_cursorOverlayRect);
                _cursorOverlayRect = Rectangle.Empty;
            }
            for (int i = 0; i < _rippleCount; i++) AddOverlay(RippleBounds(_ripples[i]));
            if (_ringActive) AddOverlay(_ringRect);
            if (_dragPillVisible) AddOverlay(_dragPillRect);
            if (_hintText != null) AddOverlay(_hintRect);
            if (_zoomIndicatorUntilMs != 0) AddOverlay(_zoomIndicatorRect);
            for (int i = 0; i < _toasts.Count; i++) AddOverlay(_toasts[i].Bounds);
            if (IsWaitingForFrame())
            {
                LayoutWaitRect();
                AddOverlay(_waitRect);
            }
        }

        private bool OverlaysIntersect(Rectangle clip)
        {
            for (int i = 0; i < _overlayCount; i++)
            {
                if (_overlayRects[i].IntersectsWith(clip)) return true;
            }
            return false;
        }

        private static Rectangle RoundOut(RectangleF r, int pad) =>
            Rectangle.FromLTRB((int)Math.Floor(r.Left) - pad, (int)Math.Floor(r.Top) - pad, (int)Math.Ceiling(r.Right) + pad, (int)Math.Ceiling(r.Bottom) + pad);

        private bool IsWaitingForFrame() => !_xf.HasFrame || !_hasFrameContent || _decoder == null;

        private void EnsureOverlayTools()
        {
            if (_fillBrush == null) _fillBrush = new SolidBrush(Color.Black);
            if (_textBrush == null) _textBrush = new SolidBrush(Color.White);
            if (_strokePen == null) _strokePen = new Pen(Color.White, 1f);
            if (_centerFormat == null)
            {
                _centerFormat = new StringFormat(StringFormat.GenericTypographic)
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisWord
                };
                _centerFormat.FormatFlags &= ~StringFormatFlags.LineLimit;
            }
            if (_measureGraphics == null)
            {
                _measureGraphics = Graphics.FromHwnd(IntPtr.Zero);
                _measureGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            }
        }

        private SizeF MeasureText(string text, Font font, int maxWidth)
        {
            EnsureOverlayTools();
            SizeF s = _measureGraphics.MeasureString(text, font, maxWidth, _centerFormat);
            return new SizeF((float)Math.Ceiling(s.Width) + 2f, (float)Math.Ceiling(s.Height) + 1f);
        }

        private void DisposeOverlayResources()
        {
            _fillBrush?.Dispose();
            _fillBrush = null;
            _textBrush?.Dispose();
            _textBrush = null;
            _strokePen?.Dispose();
            _strokePen = null;
            _centerFormat?.Dispose();
            _centerFormat = null;
            _measureGraphics?.Dispose();
            _measureGraphics = null;
            _arrowPath?.Dispose();
            _arrowPath = null;
            _zoomIndicatorPath?.Dispose();
            _zoomIndicatorPath = null;
            _dragPillPath?.Dispose();
            _dragPillPath = null;
            _hintPath?.Dispose();
            _hintPath = null;
            foreach (var t in _toasts) t.Dispose();
            _toasts.Clear();
        }

        private void DrawOverlays(Graphics g, Rectangle clip)
        {
            EnsureOverlayTools();
            long now = Clock.NowMs;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (IsWaitingForFrame() && _waitRect.IntersectsWith(clip)) DrawWaiting(g);
            DrawCursorOverlay(g, clip);
            DrawRipples(g, clip, now);
            DrawRing(g, clip, now);
            if (_dragPillVisible && _dragPillRect.IntersectsWith(clip)) DrawPill(g, _dragPillRect, _dragPillPath, _dragPillTextSize, "Đang kéo", Color.FromArgb(235, Theme.Accent), 1f);
            if (_hintText != null && _hintRect.IntersectsWith(clip)) DrawPill(g, _hintRect, _hintPath, _hintTextSize, _hintText, _hintWarning ? Color.FromArgb(240, Theme.Warning) : Color.FromArgb(235, Theme.Accent), 1f);
            if (_zoomIndicatorUntilMs != 0 && _zoomIndicatorRect.IntersectsWith(clip))
            {
                float a = FadeAlpha(now, _zoomIndicatorStartMs, _zoomIndicatorUntilMs, ToastFadeInMs, IndicatorFadeMs);
                if (a > 0f) DrawPill(g, _zoomIndicatorRect, _zoomIndicatorPath, _zoomIndicatorTextSize, _zoomIndicatorText, Color.FromArgb(215, 24, 26, 31), a, ZoomFont);
            }
            for (int i = 0; i < _toasts.Count; i++)
            {
                var t = _toasts[i];
                if (!t.Bounds.IntersectsWith(clip)) continue;
                float a = FadeAlpha(now, t.StartMs, t.EndMs, ToastFadeInMs, ToastFadeOutMs);
                if (a > 0f) DrawPill(g, t.Bounds, t.Path, t.TextSize, t.Text, Color.FromArgb(232, 28, 30, 36), a, ToastFont);
            }
        }

        private static float FadeAlpha(long now, long start, long end, int fadeIn, int fadeOut)
        {
            float a = 1f;
            if (now < start + fadeIn) a = Math.Max(0f, (now - start) / (float)fadeIn);
            if (now > end - fadeOut) a = Math.Min(a, Math.Max(0f, (end - now) / (float)fadeOut));
            return Math.Min(1f, a);
        }

        private void DrawPill(Graphics g, Rectangle bounds, GraphicsPath path, SizeF textSize, string text, Color back, float alpha, Font font = null)
        {
            if (path == null || string.IsNullOrEmpty(text)) return;
            _fillBrush.Color = Color.FromArgb((int)(back.A * alpha), back.R, back.G, back.B);
            g.TranslateTransform(bounds.X, bounds.Y);
            g.FillPath(_fillBrush, path);
            g.TranslateTransform(-bounds.X, -bounds.Y);
            _textBrush.Color = Color.FromArgb((int)(255 * alpha), 255, 255, 255);
            var layout = new RectangleF(bounds.X + (bounds.Width - textSize.Width) / 2f, bounds.Y + (bounds.Height - textSize.Height) / 2f, textSize.Width, textSize.Height);
            g.DrawString(text, font ?? PillFont, _textBrush, layout, _centerFormat);
        }

        private GraphicsPath BuildPillPath(GraphicsPath existing, Size size, float radius)
        {
            existing?.Dispose();
            return Theme.RoundRect(new RectangleF(0, 0, size.Width, size.Height), radius);
        }

        private void LayoutWaitRect()
        {
            const string text = "Đang chờ hình ảnh từ máy kia...";
            var size = ClientSize;
            if (_waitTextSize.IsEmpty) _waitTextSize = MeasureText(text, WaitFont, Theme.S(600));
            int w = (int)_waitTextSize.Width + Theme.S(8), h = (int)_waitTextSize.Height + Theme.S(8);
            _waitRect = new Rectangle((size.Width - w) / 2, (size.Height - h) / 2, w, h);
        }

        private void DrawWaiting(Graphics g)
        {
            const string text = "Đang chờ hình ảnh từ máy kia...";
            _textBrush.Color = Theme.DarkTextMuted;
            g.DrawString(text, WaitFont, _textBrush, new RectangleF(_waitRect.X, _waitRect.Y, _waitRect.Width, _waitRect.Height), _centerFormat);
        }

        private struct Ripple
        {
            public float X;
            public float Y;
            public long StartMs;
            public int Kind;
        }

        private void AddRipple(PointF p, int kind)
        {
            if (!IsHandleCreated) return;
            if (_rippleCount == _ripples.Length)
            {
                InvalidateClient(RippleBounds(_ripples[0]));
                Array.Copy(_ripples, 1, _ripples, 0, _ripples.Length - 1);
                _rippleCount--;
            }
            var r = new Ripple { X = p.X, Y = p.Y, StartMs = Clock.NowMs, Kind = kind };
            _ripples[_rippleCount++] = r;
            InvalidateClient(RippleBounds(r));
            EnsureAnim();
        }

        private static Rectangle RippleBounds(Ripple r)
        {
            int radius = Theme.S(36) + 3;
            return new Rectangle((int)r.X - radius, (int)r.Y - radius, radius * 2, radius * 2);
        }

        private bool StepRipples(long now)
        {
            for (int i = _rippleCount - 1; i >= 0; i--)
            {
                InvalidateClient(RippleBounds(_ripples[i]));
                if (now - _ripples[i].StartMs >= RippleDurationMs)
                {
                    if (i < _rippleCount - 1) Array.Copy(_ripples, i + 1, _ripples, i, _rippleCount - 1 - i);
                    _rippleCount--;
                }
            }
            return _rippleCount > 0;
        }

        private void DrawRipples(Graphics g, Rectangle clip, long now)
        {
            for (int i = 0; i < _rippleCount; i++)
            {
                var r = _ripples[i];
                if (!RippleBounds(r).IntersectsWith(clip)) continue;
                float p = Math.Min(1f, Math.Max(0f, (now - r.StartMs) / (float)RippleDurationMs));
                float eased = 1f - (1f - p) * (1f - p);
                float radius = Theme.S(10f) + (Theme.S(34f) - Theme.S(10f)) * eased;
                int alpha = (int)(210 * (1f - p));
                Color baseColor = r.Kind == RippleRight ? Theme.Warning : r.Kind == RippleTouch ? Color.FromArgb(120, 190, 255) : Color.White;
                _fillBrush.Color = Color.FromArgb(alpha / 4, baseColor);
                g.FillEllipse(_fillBrush, r.X - radius, r.Y - radius, radius * 2, radius * 2);
                _strokePen.Color = Color.FromArgb(alpha, baseColor);
                _strokePen.Width = Theme.S(2.5f);
                g.DrawEllipse(_strokePen, r.X - radius, r.Y - radius, radius * 2, radius * 2);
            }
        }

        private void StartRing(PointF center, long startMs)
        {
            StopRing();
            _ringActive = true;
            _ringCenter = center;
            _ringStartMs = startMs;
            int radius = Theme.S(34) + Theme.S(4) + 2;
            _ringRect = new Rectangle((int)center.X - radius, (int)center.Y - radius, radius * 2, radius * 2);
            EnsureAnim();
        }

        private void StopRing()
        {
            if (!_ringActive) return;
            _ringActive = false;
            InvalidateClient(_ringRect);
        }

        private void DrawRing(Graphics g, Rectangle clip, long now)
        {
            if (!_ringActive || !_ringRect.IntersectsWith(clip)) return;
            long elapsed = now - _ringStartMs;
            if (elapsed < RingDelayMs) return;
            float progress = Math.Min(1f, (elapsed - RingDelayMs) / (float)(LongPressMs - RingDelayMs));
            float radius = Theme.S(30f);
            var box = new RectangleF(_ringCenter.X - radius, _ringCenter.Y - radius, radius * 2, radius * 2);
            _fillBrush.Color = Color.FromArgb(70, 0, 0, 0);
            g.FillEllipse(_fillBrush, box);
            _strokePen.Width = Theme.S(4f);
            _strokePen.Color = Color.FromArgb(90, 255, 255, 255);
            g.DrawEllipse(_strokePen, box);
            _strokePen.Color = Color.FromArgb(240, Theme.Warning);
            if (progress > 0.001f) g.DrawArc(_strokePen, box, -90f, 360f * progress);
        }

        private void ShowDragPill(PointF anchor)
        {
            if (!IsHandleCreated) return;
            if (_dragPillPath == null || _dragPillTextSize.IsEmpty)
            {
                _dragPillTextSize = MeasureText("Đang kéo", PillFont, Theme.S(300));
                var s = new Size((int)_dragPillTextSize.Width + Theme.S(28), (int)_dragPillTextSize.Height + Theme.S(12));
                _dragPillPath = BuildPillPath(_dragPillPath, s, s.Height / 2f);
                _dragPillRect.Size = s;
            }
            var size = ClientSize;
            int w = _dragPillRect.Width, h = _dragPillRect.Height;
            int x = (int)anchor.X - w / 2;
            int y = (int)anchor.Y - Theme.S(70) - h / 2;
            if (y < Theme.S(6)) y = (int)anchor.Y + Theme.S(52);
            x = Math.Max(Theme.S(4), Math.Min(size.Width - w - Theme.S(4), x));
            y = Math.Max(Theme.S(4), Math.Min(size.Height - h - Theme.S(4), y));
            var r = new Rectangle(x, y, w, h);
            if (_dragPillVisible && r == _dragPillRect) return;
            if (_dragPillVisible) InvalidateClient(_dragPillRect);
            _dragPillRect = r;
            _dragPillVisible = true;
            InvalidateClient(r);
        }

        private void HideDragPill()
        {
            if (!_dragPillVisible) return;
            _dragPillVisible = false;
            InvalidateClient(_dragPillRect);
        }

        private void InvalidateHints()
        {
            if (!IsHandleCreated) return;
            string text = null;
            bool warning = false;
            if (_inputEnabled && _rightArmed)
            {
                text = _touchMode == TouchMode.Touchpad ? "Chạm một lần để nhấp chuột phải tại con trỏ" : "Chạm vào vị trí cần nhấp chuột phải";
                warning = true;
            }
            if (_inputEnabled && _leftLocked) text = text == null ? "Đang giữ chuột trái" : text + "  •  Đang giữ chuột trái";
            if (_hintText != null) InvalidateClient(_hintRect);
            _hintText = text;
            _hintWarning = warning;
            if (text == null) return;
            var size = ClientSize;
            _hintTextSize = MeasureText(text, PillFont, Math.Max(Theme.S(120), size.Width - Theme.S(48)));
            var s = new Size((int)_hintTextSize.Width + Theme.S(32), (int)_hintTextSize.Height + Theme.S(14));
            if (_hintPath == null || s != _hintRect.Size) _hintPath = BuildPillPath(_hintPath, s, s.Height / 2f);
            _hintRect = new Rectangle((size.Width - s.Width) / 2, size.Height - s.Height - Theme.S(20), s.Width, s.Height);
            InvalidateClient(_hintRect);
        }

        private string ZoomIndicatorText()
        {
            int pct = (int)Math.Round(ZoomFactor * 100);
            switch (_scaleMode)
            {
                case ViewScaleMode.Fit: return "Vừa khung · " + pct + "%";
                case ViewScaleMode.Actual: return "Kích thước thật · 100%";
                case ViewScaleMode.Stretch: return "Kéo giãn";
                default: return "Thu phóng · " + pct + "%";
            }
        }

        private void ShowZoomIndicator()
        {
            if (!IsHandleCreated || !_xf.HasFrame) return;
            long now = Clock.NowMs;
            if (_zoomIndicatorUntilMs == 0 || now >= _zoomIndicatorUntilMs) _zoomIndicatorStartMs = now;
            else if (now > _zoomIndicatorUntilMs - IndicatorFadeMs) _zoomIndicatorStartMs = now - ToastFadeInMs;
            _zoomIndicatorUntilMs = now + ZoomIndicatorMs;
            LayoutZoomIndicator();
            EnsureAnim();
        }

        private void LayoutZoomIndicator()
        {
            if (_zoomIndicatorUntilMs == 0) return;
            string text = ZoomIndicatorText();
            var size = ClientSize;
            if (text != _zoomIndicatorText || _zoomIndicatorPath == null)
            {
                _zoomIndicatorText = text;
                _zoomIndicatorTextSize = MeasureText(text, ZoomFont, Theme.S(500));
            }
            var s = new Size((int)_zoomIndicatorTextSize.Width + Theme.S(36), (int)_zoomIndicatorTextSize.Height + Theme.S(16));
            if (_zoomIndicatorPath == null || s != _zoomIndicatorRect.Size) _zoomIndicatorPath = BuildPillPath(_zoomIndicatorPath, s, s.Height / 2f);
            var r = new Rectangle((size.Width - s.Width) / 2, size.Height - s.Height - Theme.S(76), s.Width, s.Height);
            if (r != _zoomIndicatorRect) InvalidateClient(_zoomIndicatorRect);
            _zoomIndicatorRect = r;
            InvalidateClient(r);
        }

        private bool StepZoomIndicator(long now)
        {
            if (_zoomIndicatorUntilMs == 0) return false;
            if (now >= _zoomIndicatorUntilMs)
            {
                _zoomIndicatorUntilMs = 0;
                InvalidateClient(_zoomIndicatorRect);
                return false;
            }
            if (now < _zoomIndicatorStartMs + ToastFadeInMs || now > _zoomIndicatorUntilMs - IndicatorFadeMs) InvalidateClient(_zoomIndicatorRect);
            return true;
        }

        public void ShowToast(string text, int durationMs = 3000)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (durationMs < 800) durationMs = 800;
            if (IsHandleCreated && IsUiThread())
            {
                DrainPendingToasts();
                AddToast(text, durationMs);
                return;
            }
            lock (_pendingToasts)
            {
                _pendingToasts.Add(new KeyValuePair<string, int>(text, durationMs));
                if (_pendingToasts.Count > MaxToasts) _pendingToasts.RemoveAt(0);
            }
            if (IsHandleCreated) PostUi(DrainPendingToasts);
        }

        private void DrainPendingToasts()
        {
            KeyValuePair<string, int>[] items;
            lock (_pendingToasts)
            {
                if (_pendingToasts.Count == 0) return;
                items = _pendingToasts.ToArray();
                _pendingToasts.Clear();
            }
            foreach (var item in items) AddToast(item.Key, item.Value);
        }

        private void AddToast(string text, int durationMs)
        {
            if (IsDisposed) return;
            long now = Clock.NowMs;
            foreach (var existing in _toasts)
            {
                if (existing.Text != text) continue;
                existing.EndMs = Math.Max(existing.EndMs, now + durationMs);
                if (now > existing.StartMs + ToastFadeInMs) existing.StartMs = now - ToastFadeInMs;
                InvalidateClient(existing.Bounds);
                EnsureAnim();
                return;
            }
            while (_toasts.Count >= MaxToasts)
            {
                var old = _toasts[0];
                InvalidateClient(old.Bounds);
                old.Dispose();
                _toasts.RemoveAt(0);
            }
            _toasts.Add(new Toast { Text = text, StartMs = now, EndMs = now + durationMs });
            LayoutToasts();
            EnsureAnim();
        }

        private void LayoutToasts()
        {
            if (_toasts.Count == 0) return;
            var size = ClientSize;
            int maxText = Math.Max(Theme.S(120), Math.Min(Theme.S(560), size.Width - Theme.S(72)));
            int y = Theme.S(14);
            foreach (var t in _toasts)
            {
                if (t.Bounds.Width > 0) InvalidateClient(t.Bounds);
                if (t.TextSize.IsEmpty || t.MeasuredWidth != maxText)
                {
                    t.TextSize = MeasureText(t.Text, ToastFont, maxText);
                    t.MeasuredWidth = maxText;
                }
                var s = new Size((int)t.TextSize.Width + Theme.S(36), (int)t.TextSize.Height + Theme.S(18));
                if (t.Path == null || s != t.Bounds.Size) t.Path = BuildPillPath(t.Path, s, Math.Min(s.Height / 2f, Theme.S(18f)));
                t.Bounds = new Rectangle((size.Width - s.Width) / 2, y, s.Width, s.Height);
                InvalidateClient(t.Bounds);
                y += s.Height + Theme.S(8);
            }
        }

        private bool StepToasts(long now)
        {
            bool removed = false;
            for (int i = _toasts.Count - 1; i >= 0; i--)
            {
                var t = _toasts[i];
                if (now >= t.EndMs)
                {
                    InvalidateClient(t.Bounds);
                    t.Dispose();
                    _toasts.RemoveAt(i);
                    removed = true;
                    continue;
                }
                if (now < t.StartMs + ToastFadeInMs + 20 || now > t.EndMs - ToastFadeOutMs - 20) InvalidateClient(t.Bounds);
            }
            if (removed) LayoutToasts();
            return _toasts.Count > 0;
        }

        private sealed class Toast : IDisposable
        {
            public string Text;
            public long StartMs;
            public long EndMs;
            public SizeF TextSize;
            public int MeasuredWidth;
            public Rectangle Bounds;
            public GraphicsPath Path;

            public void Dispose()
            {
                Path?.Dispose();
                Path = null;
            }
        }
    }
}
