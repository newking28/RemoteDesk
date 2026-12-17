using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteDesk
{
    public sealed unsafe class CursorTracker : IDisposable
    {
        private const int MaxShapeSize = 256;
        private const int MaxCachedShapes = 32;

        private readonly Dictionary<IntPtr, int> _shapeIds = new Dictionary<IntPtr, int>();
        private readonly Dictionary<ulong, int> _shapeIdsByContent = new Dictionary<ulong, int>();
        private int _nextShapeId;
        private int _resendRequested;
        private bool _hasLast;
        private int _lastX;
        private int _lastY;
        private bool _lastVisible;
        private int _lastShapeId;
        private CursorPosMsg _lastMessage = new CursorPosMsg();
        private bool _disposed;

        public CursorTracker()
        {
        }

        public bool Poll(Rectangle captureBounds, int frameWidth, int frameHeight, out CursorPosMsg position, out CursorShapeMsg newShape)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CursorTracker));
            newShape = null;
            if (Interlocked.Exchange(ref _resendRequested, 0) != 0)
            {
                ForgetShapes();
                _hasLast = false;
            }
            var info = new CapNative.CursorInfo { Size = Marshal.SizeOf(typeof(CapNative.CursorInfo)) };
            bool ok = CapNative.GetCursorInfo(ref info);
            bool showing = ok && (info.Flags & CapNative.CursorShowing) != 0 && info.Cursor != IntPtr.Zero;
            int x = _lastX;
            int y = _lastY;
            bool geometryOk = captureBounds.Width > 0 && captureBounds.Height > 0 && frameWidth > 0 && frameHeight > 0;
            if (ok && geometryOk)
            {
                x = MapCoordinate(info.ScreenPos.X - captureBounds.X, frameWidth, captureBounds.Width);
                y = MapCoordinate(info.ScreenPos.Y - captureBounds.Y, frameHeight, captureBounds.Height);
            }
            bool inside = geometryOk && x >= 0 && y >= 0 && x < frameWidth && y < frameHeight;
            bool visible = showing && inside;
            int shapeId = _lastShapeId;
            if (showing) shapeId = ResolveShape(info.Cursor, out newShape);
            bool changed = !_hasLast || x != _lastX || y != _lastY || visible != _lastVisible || shapeId != _lastShapeId || newShape != null;
            if (changed)
            {
                _lastMessage = new CursorPosMsg { X = x, Y = y, Visible = visible, ShapeId = shapeId };
                _lastX = x;
                _lastY = y;
                _lastVisible = visible;
                _lastShapeId = shapeId;
                _hasLast = true;
            }
            position = _lastMessage;
            return changed;
        }

        public void ResendShape()
        {
            Interlocked.Exchange(ref _resendRequested, 1);
        }

        internal int CachedShapeCount => _shapeIds.Count;

        internal int ResolveShape(IntPtr cursor, out CursorShapeMsg newShape)
        {
            newShape = null;
            if (_shapeIds.TryGetValue(cursor, out int shapeId)) return shapeId;
            CursorShapeMsg shape = null;
            try
            {
                shape = ExtractShape(cursor);
            }
            catch (Exception ex)
            {
                Log.Error("Không đọc được hình con trỏ chuột", ex);
            }
            if (_shapeIds.Count >= MaxCachedShapes) ForgetShapes();
            if (shape != null)
            {
                ulong key = ContentKey(shape);
                if (!_shapeIdsByContent.TryGetValue(key, out shapeId))
                {
                    shapeId = NextShapeId();
                    shape.ShapeId = shapeId;
                    newShape = shape;
                    _shapeIdsByContent[key] = shapeId;
                }
            }
            else
            {
                shapeId = 0;
            }
            _shapeIds[cursor] = shapeId;
            return shapeId;
        }

        private void ForgetShapes()
        {
            _shapeIds.Clear();
            _shapeIdsByContent.Clear();
        }

        private static ulong ContentKey(CursorShapeMsg shape)
        {
            const ulong prime = 1099511628211UL;
            ulong hash = 14695981039346656037UL;
            hash = (hash ^ ((uint)shape.Width | ((uint)shape.Height << 16))) * prime;
            hash = (hash ^ ((uint)(ushort)shape.HotX | ((uint)(ushort)shape.HotY << 16))) * prime;
            byte[] data = shape.Bgra;
            if (data == null) return hash;
            fixed (byte* p = data)
            {
                uint* words = (uint*)p;
                int count = data.Length / 4;
                for (int i = 0; i < count; i++) hash = (hash ^ words[i]) * prime;
            }
            return hash;
        }

        private int NextShapeId()
        {
            _nextShapeId++;
            if (_nextShapeId <= 0) _nextShapeId = 1;
            return _nextShapeId;
        }

        private static int MapCoordinate(int offset, int frameSize, int boundsSize)
        {
            long scaled = (long)offset * frameSize;
            long result = scaled >= 0 ? scaled / boundsSize : -((-scaled + boundsSize - 1) / boundsSize);
            if (result > int.MaxValue) return int.MaxValue;
            if (result < int.MinValue) return int.MinValue;
            return (int)result;
        }

        internal static CursorShapeMsg ExtractShape(IntPtr cursor)
        {
            if (!CapNative.GetIconInfo(cursor, out CapNative.IconInfo icon)) return null;
            IntPtr memoryDc = IntPtr.Zero;
            IntPtr blackDib = IntPtr.Zero;
            IntPtr whiteDib = IntPtr.Zero;
            try
            {
                int width;
                int height;
                int headerSize = Marshal.SizeOf(typeof(CapNative.BitmapHeader));
                if (icon.ColorBitmap != IntPtr.Zero && CapNative.GetObjectBitmap(icon.ColorBitmap, headerSize, out CapNative.BitmapHeader color) != 0)
                {
                    width = color.Width;
                    height = color.Height;
                }
                else if (icon.MaskBitmap != IntPtr.Zero && CapNative.GetObjectBitmap(icon.MaskBitmap, headerSize, out CapNative.BitmapHeader mask) != 0)
                {
                    width = mask.Width;
                    height = icon.ColorBitmap == IntPtr.Zero ? mask.Height / 2 : mask.Height;
                }
                else
                {
                    return null;
                }
                if (width <= 0 || height <= 0) return null;
                int hotX = icon.HotspotX;
                int hotY = icon.HotspotY;
                if (width > MaxShapeSize || height > MaxShapeSize)
                {
                    double factor = (double)MaxShapeSize / Math.Max(width, height);
                    width = Math.Max(1, Math.Min(MaxShapeSize, (int)Math.Round(width * factor)));
                    height = Math.Max(1, Math.Min(MaxShapeSize, (int)Math.Round(height * factor)));
                    hotX = (int)Math.Round(hotX * factor);
                    hotY = (int)Math.Round(hotY * factor);
                }
                hotX = Math.Max(0, Math.Min(width - 1, hotX));
                hotY = Math.Max(0, Math.Min(height - 1, hotY));
                blackDib = CapNative.CreateTopDownDib(width, height, out IntPtr blackBits);
                whiteDib = CapNative.CreateTopDownDib(width, height, out IntPtr whiteBits);
                if (blackDib == IntPtr.Zero || whiteDib == IntPtr.Zero) return null;
                memoryDc = CapNative.CreateCompatibleDC(IntPtr.Zero);
                if (memoryDc == IntPtr.Zero) return null;
                int pixels = width * height;
                uint* black = (uint*)blackBits;
                uint* white = (uint*)whiteBits;
                for (int i = 0; i < pixels; i++)
                {
                    black[i] = 0xFF000000u;
                    white[i] = 0xFFFFFFFFu;
                }
                IntPtr previous = CapNative.SelectObject(memoryDc, blackDib);
                bool drawnBlack = CapNative.DrawIconEx(memoryDc, 0, 0, cursor, width, height, 0, IntPtr.Zero, CapNative.DiNormal);
                CapNative.SelectObject(memoryDc, whiteDib);
                bool drawnWhite = CapNative.DrawIconEx(memoryDc, 0, 0, cursor, width, height, 0, IntPtr.Zero, CapNative.DiNormal);
                CapNative.SelectObject(memoryDc, previous);
                CapNative.GdiFlush();
                if (!drawnBlack || !drawnWhite) return null;
                var bgra = new byte[pixels * 4];
                bool anyInverted = false;
                var inverted = new bool[pixels];
                fixed (byte* output = bgra)
                {
                    uint* result = (uint*)output;
                    for (int i = 0; i < pixels; i++)
                    {
                        uint b = black[i];
                        uint w = white[i];
                        int bb = (int)(b & 0xFF);
                        int bg = (int)((b >> 8) & 0xFF);
                        int br = (int)((b >> 16) & 0xFF);
                        int wb = (int)(w & 0xFF);
                        int wg = (int)((w >> 8) & 0xFF);
                        int wr = (int)((w >> 16) & 0xFF);
                        int db = wb - bb;
                        int dg = wg - bg;
                        int dr = wr - br;
                        if (db < 0 || dg < 0 || dr < 0)
                        {
                            inverted[i] = true;
                            anyInverted = true;
                            result[i] = 0xFF000000u;
                            continue;
                        }
                        int diff = Math.Max(db, Math.Max(dg, dr));
                        int alpha = 255 - diff;
                        if (alpha <= 0)
                        {
                            result[i] = 0;
                            continue;
                        }
                        uint cb = (uint)Math.Min(255, (bb * 255 + alpha / 2) / alpha);
                        uint cg = (uint)Math.Min(255, (bg * 255 + alpha / 2) / alpha);
                        uint cr = (uint)Math.Min(255, (br * 255 + alpha / 2) / alpha);
                        result[i] = ((uint)alpha << 24) | (cr << 16) | (cg << 8) | cb;
                    }
                    if (anyInverted) OutlineInverted(result, inverted, width, height);
                }
                return new CursorShapeMsg
                {
                    HotX = (short)hotX,
                    HotY = (short)hotY,
                    Width = (ushort)width,
                    Height = (ushort)height,
                    Bgra = bgra
                };
            }
            finally
            {
                if (memoryDc != IntPtr.Zero) CapNative.DeleteDC(memoryDc);
                if (blackDib != IntPtr.Zero) CapNative.DeleteObject(blackDib);
                if (whiteDib != IntPtr.Zero) CapNative.DeleteObject(whiteDib);
                if (icon.MaskBitmap != IntPtr.Zero) CapNative.DeleteObject(icon.MaskBitmap);
                if (icon.ColorBitmap != IntPtr.Zero) CapNative.DeleteObject(icon.ColorBitmap);
            }
        }

        private static void OutlineInverted(uint* pixels, bool[] inverted, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (inverted[i] || (pixels[i] >> 24) != 0) continue;
                    bool touches = false;
                    for (int dy = -1; dy <= 1 && !touches; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= width || (dx == 0 && dy == 0)) continue;
                            if (inverted[ny * width + nx])
                            {
                                touches = true;
                                break;
                            }
                        }
                    }
                    if (touches) pixels[i] = 0xFFFFFFFFu;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ForgetShapes();
        }
    }
}
