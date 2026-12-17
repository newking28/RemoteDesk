using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class RemoteView
    {
        private const int MouseIdleMs = 2000;
        private const int PredictWindowMs = 400;
        private const int MaxCachedShapes = 48;
        private const int NoShape = int.MinValue;

        private readonly Dictionary<int, CursorShapeEntry> _shapes = new Dictionary<int, CursorShapeEntry>();
        private readonly List<CursorShapeMsg> _pendingShapes = new List<CursorShapeMsg>();
        private readonly object _cursorPosLock = new object();
        private int _pendingCursorX;
        private int _pendingCursorY;
        private int _pendingCursorShape;
        private bool _pendingCursorVisible;
        private bool _pendingCursorHas;
        private int _cursorPosPosted;
        private int _shapesPosted;

        private Point _remoteCursor;
        private bool _remoteCursorVisible = true;
        private int _remoteShapeId = NoShape;
        private long _remoteCursorMs;
        private Point _pointerFrame;
        private long _pointerFrameMs;
        private Point _lastMove;
        private bool _hasLastMove;

        private bool _mouseInside;
        private long _lastMouseMoveMs;
        private bool _localMouseMode;
        private Rectangle _cursorOverlayRect;
        private Cursor _appliedCursor;
        private bool _predictionSettled = true;

        public void OnCursorShape(CursorShapeMsg shape)
        {
            if (shape == null || IsDisposed) return;
            if (shape.Width == 0 || shape.Height == 0 || shape.Width > 256 || shape.Height > 256) return;
            if (shape.Bgra == null || shape.Bgra.Length < shape.Width * shape.Height * 4) return;
            lock (_pendingShapes)
            {
                for (int i = _pendingShapes.Count - 1; i >= 0; i--)
                {
                    if (_pendingShapes[i].ShapeId == shape.ShapeId) _pendingShapes.RemoveAt(i);
                }
                _pendingShapes.Add(shape);
                if (_pendingShapes.Count > MaxCachedShapes) _pendingShapes.RemoveAt(0);
            }
            if (IsUiThread())
            {
                DrainPendingShapes();
                return;
            }
            if (Interlocked.Exchange(ref _shapesPosted, 1) == 0 && !PostUi(DrainPendingShapes)) Interlocked.Exchange(ref _shapesPosted, 0);
        }

        public void OnCursorPos(CursorPosMsg position)
        {
            if (position == null || IsDisposed) return;
            lock (_cursorPosLock)
            {
                _pendingCursorX = position.X;
                _pendingCursorY = position.Y;
                _pendingCursorVisible = position.Visible;
                _pendingCursorShape = position.ShapeId;
                _pendingCursorHas = true;
            }
            if (IsUiThread())
            {
                ApplyPendingCursor();
                return;
            }
            if (Interlocked.Exchange(ref _cursorPosPosted, 1) == 0 && !PostUi(ApplyPendingCursor)) Interlocked.Exchange(ref _cursorPosPosted, 0);
        }

        private void DrainPendingShapes()
        {
            Interlocked.Exchange(ref _shapesPosted, 0);
            CursorShapeMsg[] items;
            lock (_pendingShapes)
            {
                if (_pendingShapes.Count == 0) return;
                items = _pendingShapes.ToArray();
                _pendingShapes.Clear();
            }
            bool currentChanged = false;
            foreach (var msg in items)
            {
                CursorShapeEntry entry;
                try
                {
                    entry = CursorShapeEntry.Create(msg);
                }
                catch (Exception ex)
                {
                    LogThrottled("Không tạo được hình con trỏ của máy kia", ex);
                    continue;
                }
                if (_shapes.TryGetValue(msg.ShapeId, out var old)) RetireShape(old);
                entry.LastUsedMs = Clock.NowMs;
                _shapes[msg.ShapeId] = entry;
                if (msg.ShapeId == _remoteShapeId) currentChanged = true;
            }
            TrimShapes();
            if (currentChanged)
            {
                UpdateLocalCursor();
                InvalidateCursorOverlay();
            }
        }

        private void ApplyPendingCursor()
        {
            Interlocked.Exchange(ref _cursorPosPosted, 0);
            int x, y, shape;
            bool visible;
            lock (_cursorPosLock)
            {
                if (!_pendingCursorHas) return;
                x = _pendingCursorX;
                y = _pendingCursorY;
                shape = _pendingCursorShape;
                visible = _pendingCursorVisible;
                _pendingCursorHas = false;
            }
            long now = Clock.NowMs;
            bool shapeChanged = shape != _remoteShapeId;
            _remoteCursor = new Point(x, y);
            _remoteCursorVisible = visible;
            _remoteShapeId = shape;
            _remoteCursorMs = now;
            if (_shapes.TryGetValue(shape, out var entry)) entry.LastUsedMs = now;
            if (shapeChanged) UpdateLocalCursor();
            InvalidateCursorOverlay();
            if (_touchMode == TouchMode.Touchpad) EnsureSlow();
        }

        private void TrimShapes()
        {
            while (_shapes.Count > MaxCachedShapes)
            {
                int victim = NoShape;
                long oldest = long.MaxValue;
                foreach (var pair in _shapes)
                {
                    if (pair.Key == _remoteShapeId) continue;
                    if (pair.Value.LastUsedMs < oldest)
                    {
                        oldest = pair.Value.LastUsedMs;
                        victim = pair.Key;
                    }
                }
                if (victim == NoShape) return;
                var entry = _shapes[victim];
                _shapes.Remove(victim);
                RetireShape(entry);
            }
        }

        private void RetireShape(CursorShapeEntry entry)
        {
            if (entry == null) return;
            if (entry.Owns(_appliedCursor))
            {
                _appliedCursor = Cursors.Default;
                if (!IsDisposed) Cursor = Cursors.Default;
            }
            entry.Dispose();
        }

        private void ClearCursorShapes()
        {
            if (_appliedCursor != null && !ReferenceEquals(_appliedCursor, Cursors.Default))
            {
                _appliedCursor = Cursors.Default;
                Cursor = Cursors.Default;
            }
            foreach (var entry in _shapes.Values) entry.Dispose();
            _shapes.Clear();
            lock (_pendingShapes) _pendingShapes.Clear();
        }

        private void UpdateLocalCursor()
        {
            if (IsDisposed) return;
            Cursor want = Cursors.Default;
            CursorShapeEntry entry = null;
            if (_inputEnabled && _showRemoteCursor && _shapes.TryGetValue(_remoteShapeId, out entry))
            {
                try
                {
                    want = entry.GetCursor(CursorScale()) ?? Cursors.Default;
                }
                catch (Exception ex)
                {
                    LogThrottled("Không tạo được con trỏ chuột cục bộ", ex);
                    want = Cursors.Default;
                }
            }
            if (!ReferenceEquals(_appliedCursor, want))
            {
                _appliedCursor = want;
                Cursor = want;
            }
            entry?.DestroyRetired();
        }

        private double CursorScale()
        {
            double s = ZoomFactor;
            if (double.IsNaN(s) || s <= 0) s = 1;
            if (s < 0.75) s = 0.75;
            if (s > 2.0) s = 2.0;
            return Math.Round(s * 8) / 8.0;
        }

        private Point BestKnownPointer()
        {
            var xf = _xf;
            if (!xf.HasFrame) return Point.Empty;
            Point p;
            long now = Clock.NowMs;
            if (_pointerFrameMs > 0 && (_remoteCursorMs == 0 || now - _pointerFrameMs <= PredictWindowMs || _pointerFrameMs >= _remoteCursorMs)) p = _pointerFrame;
            else if (_remoteCursorMs > 0) p = _remoteCursor;
            else p = new Point(xf.FrameW / 2, xf.FrameH / 2);
            return new Point(Math.Max(0, Math.Min(xf.FrameW - 1, p.X)), Math.Max(0, Math.Min(xf.FrameH - 1, p.Y)));
        }

        private bool OverlayPointer(out Point p)
        {
            long now = Clock.NowMs;
            if (_pointerFrameMs > 0 && now - _pointerFrameMs <= PredictWindowMs)
            {
                p = _pointerFrame;
                return _remoteCursorVisible || _remoteCursorMs == 0;
            }
            if (_remoteCursorMs > 0)
            {
                p = _remoteCursor;
                return _remoteCursorVisible;
            }
            p = Point.Empty;
            return false;
        }

        private bool GetCursorOverlay(out RectangleF dest, out CursorShapeEntry shape)
        {
            dest = RectangleF.Empty;
            shape = null;
            var xf = _xf;
            if (!xf.HasFrame || !_hasFrameContent) return false;
            double fx, fy;
            if (_touchMode == TouchMode.Touchpad && _inputEnabled && _vcInit)
            {
                fx = _vcX;
                fy = _vcY;
            }
            else
            {
                if (!_showRemoteCursor) return false;
                if (_localMouseMode && _inputEnabled && _mouseInside) return false;
                if (!OverlayPointer(out Point p)) return false;
                fx = p.X;
                fy = p.Y;
            }
            _shapes.TryGetValue(_remoteShapeId, out shape);
            PointF at = FrameToClient(fx, fy);
            if (shape != null)
            {
                double cs = CursorScale();
                float w = (float)(shape.Width * cs), h = (float)(shape.Height * cs);
                dest = new RectangleF(at.X - (float)(shape.HotX * cs), at.Y - (float)(shape.HotY * cs), w, h);
            }
            else
            {
                dest = new RectangleF(at.X, at.Y, Theme.S(13f), Theme.S(21f));
            }
            return true;
        }

        private void InvalidateCursorOverlay()
        {
            if (!IsHandleCreated) return;
            if (!_cursorOverlayRect.IsEmpty) InvalidateClient(_cursorOverlayRect);
            if (GetCursorOverlay(out RectangleF r, out _))
            {
                _cursorOverlayRect = RoundOut(r, 2);
                InvalidateClient(_cursorOverlayRect);
            }
            else
            {
                _cursorOverlayRect = Rectangle.Empty;
            }
        }

        private void DrawCursorOverlay(Graphics g, Rectangle clip)
        {
            if (!GetCursorOverlay(out RectangleF dest, out CursorShapeEntry shape)) return;
            Rectangle bounds = RoundOut(dest, 2);
            if (!bounds.IntersectsWith(clip)) return;
            if (shape != null && shape.Image != null)
            {
                var oldInterpolation = g.InterpolationMode;
                var oldOffset = g.PixelOffsetMode;
                bool unit = Math.Abs(dest.Width - shape.Width) < 0.01f && Math.Abs(dest.Height - shape.Height) < 0.01f;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                if (unit)
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImage(shape.Image, new Rectangle((int)Math.Round(dest.X), (int)Math.Round(dest.Y), shape.Width, shape.Height), 0, 0, shape.Width, shape.Height, GraphicsUnit.Pixel);
                }
                else
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(shape.Image, dest, new RectangleF(0, 0, shape.Width, shape.Height), GraphicsUnit.Pixel);
                }
                g.InterpolationMode = oldInterpolation;
                g.PixelOffsetMode = oldOffset;
                return;
            }
            DrawDefaultArrow(g, dest.X, dest.Y);
        }

        private void DrawDefaultArrow(Graphics g, float x, float y)
        {
            if (_arrowPath == null)
            {
                float s = Theme.S(1f);
                var path = new GraphicsPath();
                path.AddPolygon(new[]
                {
                    new PointF(0, 0), new PointF(0, 17 * s), new PointF(4.2f * s, 13 * s), new PointF(7.2f * s, 19.6f * s),
                    new PointF(9.8f * s, 18.4f * s), new PointF(6.9f * s, 12 * s), new PointF(12 * s, 12 * s)
                });
                _arrowPath = path;
            }
            g.TranslateTransform(x, y);
            _fillBrush.Color = Color.White;
            g.FillPath(_fillBrush, _arrowPath);
            _strokePen.Color = Color.Black;
            _strokePen.Width = Math.Max(1f, Theme.S(1f));
            g.DrawPath(_strokePen, _arrowPath);
            g.TranslateTransform(-x, -y);
        }

        private void NotePointerFrame(Point fp)
        {
            _pointerFrame = fp;
            _pointerFrameMs = Clock.NowMs;
            if (_predictionSettled)
            {
                _predictionSettled = false;
                EnsureSlow();
            }
        }

        private bool StepCursorPrediction(long now)
        {
            if (_predictionSettled) return false;
            if (_pointerFrameMs != 0 && now - _pointerFrameMs <= PredictWindowMs) return true;
            _predictionSettled = true;
            InvalidateCursorOverlay();
            return false;
        }

        private void MarkMouseActivity()
        {
            _lastMouseMoveMs = Clock.NowMs;
            _mouseInside = true;
            if (!_localMouseMode)
            {
                _localMouseMode = true;
                InvalidateCursorOverlay();
            }
            EnsureSlow();
        }

        private void MarkTouchActivity()
        {
            _lastMouseMoveMs = 0;
            StopAutoPan();
            if (_localMouseMode)
            {
                _localMouseMode = false;
                InvalidateCursorOverlay();
            }
        }

        private bool StepMouseIdle(long now)
        {
            bool want = _mouseInside && _lastMouseMoveMs > 0 && now - _lastMouseMoveMs < MouseIdleMs;
            if (want != _localMouseMode)
            {
                _localMouseMode = want;
                InvalidateCursorOverlay();
            }
            return _localMouseMode;
        }

        private sealed class CursorShapeEntry : IDisposable
        {
            public int Id;
            public int Width;
            public int Height;
            public int HotX;
            public int HotY;
            public Bitmap Image;
            public long LastUsedMs;
            private byte[] _straight;
            private IntPtr _handle;
            private Cursor _cursor;
            private double _cursorScale;
            private IntPtr _retiredHandle;
            private Cursor _retiredCursor;

            public static CursorShapeEntry Create(CursorShapeMsg m)
            {
                int w = m.Width, h = m.Height;
                byte[] pixels = WithUsableAlpha(m.Bgra, w * h * 4);
                var entry = new CursorShapeEntry
                {
                    Id = m.ShapeId,
                    Width = w,
                    Height = h,
                    HotX = Math.Max(0, Math.Min(w - 1, (int)m.HotX)),
                    HotY = Math.Max(0, Math.Min(h - 1, (int)m.HotY)),
                    _straight = pixels
                };
                entry.Image = BuildPremultiplied(pixels, w, h);
                return entry;
            }

            private static byte[] WithUsableAlpha(byte[] bgra, int length)
            {
                for (int i = 3; i < length; i += 4)
                {
                    if (bgra[i] != 0) return bgra;
                }
                var copy = new byte[length];
                for (int i = 0; i < length; i += 4)
                {
                    copy[i] = bgra[i];
                    copy[i + 1] = bgra[i + 1];
                    copy[i + 2] = bgra[i + 2];
                    copy[i + 3] = (bgra[i] | bgra[i + 1] | bgra[i + 2]) != 0 ? (byte)255 : (byte)0;
                }
                return copy;
            }

            public bool Owns(Cursor c) => c != null && (ReferenceEquals(c, _cursor) || ReferenceEquals(c, _retiredCursor));

            public Cursor GetCursor(double scale)
            {
                if (_cursor != null && Math.Abs(_cursorScale - scale) < 0.001) return _cursor;
                IntPtr handle = BuildCursorHandle(scale);
                if (handle == IntPtr.Zero) return _cursor;
                DestroyRetired();
                _retiredHandle = _handle;
                _retiredCursor = _cursor;
                _handle = handle;
                _cursor = new Cursor(handle);
                _cursorScale = scale;
                return _cursor;
            }

            public void DestroyRetired()
            {
                if (_retiredHandle != IntPtr.Zero) ViewNative.DestroyIcon(_retiredHandle);
                _retiredHandle = IntPtr.Zero;
                _retiredCursor = null;
            }

            private IntPtr BuildCursorHandle(double scale)
            {
                int sw = Math.Max(1, (int)Math.Round(Width * scale));
                int sh = Math.Max(1, (int)Math.Round(Height * scale));
                int hx = Math.Max(0, Math.Min(sw - 1, (int)Math.Round(HotX * scale)));
                int hy = Math.Max(0, Math.Min(sh - 1, (int)Math.Round(HotY * scale)));
                byte[] pixels = sw == Width && sh == Height ? _straight : ScaleStraight(sw, sh);
                IntPtr color = ViewNative.CreateDib32(sw, sh, false, out IntPtr bits);
                if (color == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    if (color != IntPtr.Zero) ViewNative.DeleteObject(color);
                    return IntPtr.Zero;
                }
                int rowBytes = ((sw + 15) / 16) * 2;
                var maskBits = new byte[rowBytes * sh];
                int stride = sw * 4;
                for (int y = 0; y < sh; y++)
                {
                    Marshal.Copy(pixels, y * stride, bits + (sh - 1 - y) * stride, stride);
                    int rowStart = y * stride;
                    for (int x = 0; x < sw; x++)
                    {
                        if (pixels[rowStart + x * 4 + 3] == 0) maskBits[y * rowBytes + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
                IntPtr mask = ViewNative.CreateBitmap(sw, sh, 1, 1, maskBits);
                if (mask == IntPtr.Zero)
                {
                    ViewNative.DeleteObject(color);
                    return IntPtr.Zero;
                }
                var info = new ViewNative.ICONINFO { fIcon = false, xHotspot = hx, yHotspot = hy, hbmMask = mask, hbmColor = color };
                IntPtr handle = ViewNative.CreateIconIndirect(ref info);
                ViewNative.DeleteObject(mask);
                ViewNative.DeleteObject(color);
                return handle;
            }

            private unsafe byte[] ScaleStraight(int sw, int sh)
            {
                var result = new byte[sw * sh * 4];
                using (var scaled = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (var attributes = new ImageAttributes())
                        {
                            attributes.SetWrapMode(WrapMode.TileFlipXY);
                            g.DrawImage(Image, new Rectangle(0, 0, sw, sh), 0, 0, Width, Height, GraphicsUnit.Pixel, attributes);
                        }
                    }
                    var data = scaled.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        fixed (byte* dst0 = result)
                        {
                            for (int y = 0; y < sh; y++)
                            {
                                byte* s = (byte*)data.Scan0 + y * data.Stride;
                                byte* d = dst0 + y * sw * 4;
                                for (int x = 0; x < sw; x++, s += 4, d += 4)
                                {
                                    int a = s[3];
                                    if (a == 0)
                                    {
                                        *(uint*)d = 0;
                                    }
                                    else if (a == 255)
                                    {
                                        *(uint*)d = *(uint*)s;
                                    }
                                    else
                                    {
                                        d[0] = (byte)Math.Min(255, (s[0] * 255 + a / 2) / a);
                                        d[1] = (byte)Math.Min(255, (s[1] * 255 + a / 2) / a);
                                        d[2] = (byte)Math.Min(255, (s[2] * 255 + a / 2) / a);
                                        d[3] = (byte)a;
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        scaled.UnlockBits(data);
                    }
                }
                return result;
            }

            private static unsafe Bitmap BuildPremultiplied(byte[] bgra, int w, int h)
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    fixed (byte* src0 = bgra)
                    {
                        for (int y = 0; y < h; y++)
                        {
                            byte* s = src0 + y * w * 4;
                            byte* d = (byte*)data.Scan0 + y * data.Stride;
                            for (int x = 0; x < w; x++, s += 4, d += 4)
                            {
                                int a = s[3];
                                if (a == 255)
                                {
                                    *(uint*)d = *(uint*)s;
                                }
                                else if (a == 0)
                                {
                                    *(uint*)d = 0;
                                }
                                else
                                {
                                    d[0] = (byte)((s[0] * a + 127) / 255);
                                    d[1] = (byte)((s[1] * a + 127) / 255);
                                    d[2] = (byte)((s[2] * a + 127) / 255);
                                    d[3] = (byte)a;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
                return bmp;
            }

            public void Dispose()
            {
                DestroyRetired();
                if (_handle != IntPtr.Zero) ViewNative.DestroyIcon(_handle);
                _handle = IntPtr.Zero;
                _cursor = null;
                Image?.Dispose();
                Image = null;
            }
        }
    }
}
