using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    public sealed class EncoderSettings
    {
        public int JpegQuality = 70;
        public int MaxPaletteColors = 128;
        public bool Lossless;
        public bool Grayscale;
        public int ScalePercent = 100;
        public bool SharpText = true;

        public EncoderSettings Clone() => (EncoderSettings)MemberwiseClone();

        public static EncoderSettings FromPreset(QualityPreset preset)
        {
            switch (preset)
            {
                case QualityPreset.High:
                    return new EncoderSettings { JpegQuality = 85, MaxPaletteColors = 256 };
                case QualityPreset.Balanced:
                    return new EncoderSettings { JpegQuality = 70, MaxPaletteColors = 128 };
                case QualityPreset.Fast:
                    return new EncoderSettings { JpegQuality = 50, MaxPaletteColors = 32, SharpText = false };
                case QualityPreset.Lossless:
                    return new EncoderSettings { JpegQuality = 90, MaxPaletteColors = 256, Lossless = true };
                default:
                    return new EncoderSettings { JpegQuality = 65, MaxPaletteColors = 128 };
            }
        }
    }

    public sealed unsafe class FrameEncoder : IDisposable
    {
        private const int Tile = CapCodec.TileSize;
        private const byte KindUnchanged = 0;
        private const byte KindPending = 1;
        private const byte KindSolid = 2;
        private const byte KindPalette = 3;
        private const byte KindJpeg = 4;
        private const byte KindRaw = 5;
        private const byte QualityExact = 255;
        private const int QualityUpgradeStep = 15;
        private const int SharpTextMinPalette = 64;
        private const int MaxJpegTilesX = 32;
        private const int MaxJpegTilesY = 16;
        private const int SmoothStep = 4;
        private const int HashSize = 1024;
        private const int HashMask = HashSize - 1;
        private const int HashShift = 22;
        private const int WeightBits = 7;
        private const int WeightOne = 1 << WeightBits;
        private const ulong AlphaMask2 = 0xFF000000FF000000UL;

        private struct OutRect
        {
            public int TileX0;
            public int TileY0;
            public int TileX1;
            public int TileY1;
            public int X;
            public int Y;
            public int W;
            public int H;
            public byte Codec;
            public uint Color;
            public int Offset;
            public int Length;
        }

        private int _width;
        private int _height;
        private int _sourceWidth;
        private int _sourceHeight;
        private int _scale = 100;
        private bool _grayscale;
        private bool _initialized;
        private bool _needFull = true;
        private bool _disposed;
        private IntPtr _cur;
        private IntPtr _prev;
        private int _tilesX;
        private int _tilesY;
        private int _tileCount;
        private byte[] _candidate = new byte[0];
        private byte[] _forced = new byte[0];
        private byte[] _kind = new byte[0];
        private byte[] _tileQuality = new byte[0];
        private uint[] _solidColor = new uint[0];
        private int[] _payloadOffset = new int[0];
        private int[] _payloadLength = new int[0];
        private OutRect[] _rects = new OutRect[0];
        private int _rectCount;
        private int[] _openA = new int[0];
        private int[] _openB = new int[0];
        private byte[] _raw = new byte[64 * 1024];
        private int _rawLength;
        private byte[] _jpegData = new byte[64 * 1024];
        private int _jpegLength;
        private readonly MemoryStream _jpegStream = new MemoryStream(64 * 1024);
        private readonly MemoryStream _deflateStream = new MemoryStream(64 * 1024);
        private EncoderParameters _jpegParameters;
        private int _jpegParametersQuality = -1;
        private IntPtr _scratch;
        private uint* _hashKeys;
        private int* _hashStamps;
        private byte* _hashSlots;
        private byte* _indices;
        private uint* _palette;
        private int _stamp;
        private int _lastSourceId;
        private long _lastSequence;
        private bool _hasLastFrame;
        private int _lastQualitySignature = -1;
        private int[] _xStart = new int[0];
        private int[] _xCount = new int[0];
        private int[] _xWeights = new int[0];
        private int _xTaps;
        private int[] _yStart = new int[0];
        private int[] _yCount = new int[0];
        private int[] _yWeights = new int[0];
        private int _yTaps;
        private int _tapsSourceWidth;
        private int _tapsSourceHeight;
        private int _tapsWidth;
        private int _tapsHeight;
        private int _messageLimitBytes = ProtocolInfo.MaxMessageBytes;

        public FrameEncoder()
        {
            int bytes = HashSize * 4 + HashSize * 4 + HashSize + Tile * Tile + 256 * 4;
            _scratch = Marshal.AllocHGlobal(bytes);
            byte* p = (byte*)_scratch;
            for (int i = 0; i < bytes; i++) p[i] = 0;
            _hashKeys = (uint*)p;
            _hashStamps = (int*)(p + HashSize * 4);
            _hashSlots = p + HashSize * 8;
            _indices = p + HashSize * 9;
            _palette = (uint*)(p + HashSize * 9 + Tile * Tile);
        }

        ~FrameEncoder()
        {
            FreeNative();
        }

        public int FrameWidth => _width;

        public int FrameHeight => _height;

        public void Reset()
        {
            _needFull = true;
            _hasLastFrame = false;
        }

        public byte[] Encode(CapturedFrame frame, EncoderSettings settings, int frameId, bool forceFull)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FrameEncoder));
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Data == IntPtr.Zero || frame.Width <= 0 || frame.Height <= 0 || frame.Stride < frame.Width * 4)
                throw new ArgumentException("Khung hình chụp không hợp lệ", nameof(frame));
            var s = settings ?? EncoderSettings.FromPreset(QualityPreset.Auto);
            int scale = Clamp(s.ScalePercent, 25, 100);
            int fw;
            int fh;
            while (true)
            {
                fw = ScaledLength(frame.Width, scale);
                fh = ScaledLength(frame.Height, scale);
                if (fw <= 65535 && fh <= 65535 && (long)fw * fh <= CapCodec.MaxPixels) break;
                if (scale <= 1) throw new ArgumentException("Khung hình quá lớn để mã hóa: " + fw + "x" + fh, nameof(frame));
                scale--;
            }
            int quality = Clamp(s.JpegQuality, 1, 100);
            int paletteMax = Clamp(s.MaxPaletteColors, 0, 256);
            bool lossless = s.Lossless;
            bool sharpText = s.SharpText && !lossless && paletteMax >= SharpTextMinPalette;
            bool gray = s.Grayscale;
            bool sizeChanged = !_initialized || fw != _width || fh != _height;
            bool full = forceFull || _needFull || sizeChanged || gray != _grayscale || scale != _scale
                        || frame.Width != _sourceWidth || frame.Height != _sourceHeight;
            try
            {
                if (sizeChanged) AllocateSurfaces(fw, fh);
                if (scale < 100) EnsureTaps(frame.Width, frame.Height, fw, fh);
                _width = fw;
                _height = fh;
                _scale = scale;
                _grayscale = gray;
                _sourceWidth = frame.Width;
                _sourceHeight = frame.Height;
                bool allCandidates = MarkCandidates(frame, full, lossless, quality, scale);
                int changed = Produce(frame, full, scale, gray);
                if (changed == 0)
                {
                    _initialized = true;
                    RememberFrame(frame);
                    return null;
                }
                _rawLength = 0;
                _jpegLength = 0;
                _rectCount = 0;
                Classify(paletteMax, lossless, sharpText);
                BuildRects(quality);
                byte flags = full ? CapCodec.FlagKeyFrame : (byte)0;
                if (sizeChanged) flags |= CapCodec.FlagSizeChanged;
                byte[] message = Assemble(frameId, flags);
                if (message == null && lossless)
                {
                    ReclassifyLossy(paletteMax, quality);
                    message = Assemble(frameId, flags);
                }
                if (message == null) throw new InvalidOperationException("Khung hình mã hóa vượt quá kích thước cho phép");
                Commit(allCandidates, quality);
                _initialized = true;
                _needFull = false;
                RememberFrame(frame);
                return message;
            }
            catch
            {
                _needFull = true;
                _hasLastFrame = false;
                throw;
            }
        }

        private void RememberFrame(CapturedFrame frame)
        {
            _lastSourceId = frame.SourceId;
            _lastSequence = frame.Sequence;
            _hasLastFrame = true;
        }

        private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        private static int ScaledLength(int length, int scale) => scale >= 100 ? length : Math.Max(1, (int)(((long)length * scale + 50) / 100));

        internal int MessageLimitBytes
        {
            get => _messageLimitBytes;
            set => _messageLimitBytes = Math.Max(CapCodec.HeaderSize + 2, Math.Min(ProtocolInfo.MaxMessageBytes, value));
        }

        private void ReclassifyLossy(int paletteMax, int quality)
        {
            for (int t = 0; t < _tileCount; t++)
            {
                if (_kind[t] != KindUnchanged) _kind[t] = KindPending;
            }
            _rawLength = 0;
            _jpegLength = 0;
            _rectCount = 0;
            Classify(paletteMax, false, false);
            BuildRects(quality);
        }

        private void AllocateSurfaces(int fw, int fh)
        {
            _initialized = false;
            _hasLastFrame = false;
            FreeSurfaces();
            long bytes = (long)fw * fh * 4;
            _cur = Marshal.AllocHGlobal(new IntPtr(bytes));
            _prev = Marshal.AllocHGlobal(new IntPtr(bytes));
            _tilesX = (fw + Tile - 1) / Tile;
            _tilesY = (fh + Tile - 1) / Tile;
            _tileCount = _tilesX * _tilesY;
            _candidate = new byte[_tileCount];
            _forced = new byte[_tileCount];
            _kind = new byte[_tileCount];
            _tileQuality = new byte[_tileCount];
            _solidColor = new uint[_tileCount];
            _payloadOffset = new int[_tileCount];
            _payloadLength = new int[_tileCount];
            _rects = new OutRect[_tileCount];
            _openA = new int[_tilesX];
            _openB = new int[_tilesX];
        }

        private void EnsureTaps(int sourceWidth, int sourceHeight, int fw, int fh)
        {
            if (_tapsSourceWidth == sourceWidth && _tapsSourceHeight == sourceHeight && _tapsWidth == fw && _tapsHeight == fh) return;
            BuildTaps(sourceWidth, fw, out _xStart, out _xCount, out _xWeights, out _xTaps);
            BuildTaps(sourceHeight, fh, out _yStart, out _yCount, out _yWeights, out _yTaps);
            _tapsSourceWidth = sourceWidth;
            _tapsSourceHeight = sourceHeight;
            _tapsWidth = fw;
            _tapsHeight = fh;
        }

        private static void BuildTaps(int source, int target, out int[] start, out int[] count, out int[] weights, out int taps)
        {
            start = new int[target];
            count = new int[target];
            taps = 1;
            for (int d = 0; d < target; d++)
            {
                long a = (long)d * source;
                long b = (long)(d + 1) * source;
                int s0 = (int)(a / target);
                int s1 = (int)((b + target - 1) / target);
                if (s1 > source) s1 = source;
                if (s1 <= s0) s1 = Math.Min(source, s0 + 1);
                if (s1 <= s0) s0 = s1 - 1;
                start[d] = s0;
                count[d] = s1 - s0;
                if (s1 - s0 > taps) taps = s1 - s0;
            }
            weights = new int[target * taps];
            for (int d = 0; d < target; d++)
            {
                long a = (long)d * source;
                long b = (long)(d + 1) * source;
                int total = 0;
                int largest = 0;
                int largestWeight = -1;
                for (int k = 0; k < count[d]; k++)
                {
                    long cellStart = (long)(start[d] + k) * target;
                    long cellEnd = cellStart + target;
                    long overlap = Math.Min(b, cellEnd) - Math.Max(a, cellStart);
                    if (overlap < 0) overlap = 0;
                    int w = (int)((overlap * WeightOne * 2 + source) / (2L * source));
                    weights[d * taps + k] = w;
                    total += w;
                    if (w > largestWeight)
                    {
                        largestWeight = w;
                        largest = k;
                    }
                }
                weights[d * taps + largest] += WeightOne - total;
            }
        }

        private bool MarkCandidates(CapturedFrame frame, bool full, bool lossless, int quality, int scale)
        {
            int n = _tileCount;
            Array.Clear(_forced, 0, n);
            bool anyForced = false;
            int signature = lossless ? 1000 : quality;
            if (!full && signature != _lastQualitySignature)
            {
                for (int t = 0; t < n; t++)
                {
                    int q = _tileQuality[t];
                    if (q != QualityExact && (lossless || quality >= q + QualityUpgradeStep))
                    {
                        _forced[t] = 1;
                        anyForced = true;
                    }
                }
            }
            _lastQualitySignature = signature;
            var dirty = frame.Dirty;
            bool useHints = !full && dirty != null
                            && (frame.SourceId == 0 || (_hasLastFrame && frame.SourceId == _lastSourceId && frame.Sequence == _lastSequence + 1));
            if (!useHints)
            {
                for (int t = 0; t < n; t++) _candidate[t] = 1;
                return true;
            }
            Array.Clear(_candidate, 0, n);
            int sw = frame.Width;
            int sh = frame.Height;
            for (int i = 0; i < dirty.Length; i++)
            {
                Rectangle r = dirty[i];
                int x0 = Math.Max(0, r.X);
                int y0 = Math.Max(0, r.Y);
                int x1 = Math.Min(sw, r.Right);
                int y1 = Math.Min(sh, r.Bottom);
                if (x1 <= x0 || y1 <= y0) continue;
                if (scale < 100)
                {
                    x0 = (int)((long)x0 * _width / sw) - 1;
                    y0 = (int)((long)y0 * _height / sh) - 1;
                    x1 = (int)(((long)x1 * _width + sw - 1) / sw) + 1;
                    y1 = (int)(((long)y1 * _height + sh - 1) / sh) + 1;
                    if (x0 < 0) x0 = 0;
                    if (y0 < 0) y0 = 0;
                    if (x1 > _width) x1 = _width;
                    if (y1 > _height) y1 = _height;
                    if (x1 <= x0 || y1 <= y0) continue;
                }
                int tx0 = x0 / Tile;
                int tx1 = (x1 - 1) / Tile;
                int ty0 = y0 / Tile;
                int ty1 = (y1 - 1) / Tile;
                for (int ty = ty0; ty <= ty1; ty++)
                {
                    int row = ty * _tilesX;
                    for (int tx = tx0; tx <= tx1; tx++) _candidate[row + tx] = 1;
                }
            }
            if (anyForced)
            {
                for (int t = 0; t < n; t++)
                {
                    if (_forced[t] != 0) _candidate[t] = 1;
                }
            }
            for (int t = 0; t < n; t++)
            {
                if (_candidate[t] == 0) return false;
            }
            return true;
        }

        private int Produce(CapturedFrame frame, bool full, int scale, bool gray)
        {
            byte* src = (byte*)frame.Data;
            int srcStride = frame.Stride;
            uint* cur = (uint*)_cur;
            uint* prev = (uint*)_prev;
            int fw = _width;
            int fh = _height;
            bool half = scale < 100 && frame.Width == fw * 2 && frame.Height == fh * 2;
            int changed = 0;
            fixed (int* xs = _xStart, xc = _xCount, xw = _xWeights, ys = _yStart, yc = _yCount, yw = _yWeights)
            {
                for (int ty = 0; ty < _tilesY; ty++)
                {
                    int y0 = ty * Tile;
                    int h = Math.Min(Tile, fh - y0);
                    for (int tx = 0; tx < _tilesX; tx++)
                    {
                        int t = ty * _tilesX + tx;
                        if (_candidate[t] == 0)
                        {
                            _kind[t] = KindUnchanged;
                            continue;
                        }
                        int x0 = tx * Tile;
                        int w = Math.Min(Tile, fw - x0);
                        bool diff;
                        if (scale == 100) diff = gray ? CopyGray(src, srcStride, cur, prev, fw, x0, y0, w, h) : CopyDirect(src, srcStride, cur, prev, fw, x0, y0, w, h);
                        else if (half) diff = DownscaleHalf(src, srcStride, cur, prev, fw, x0, y0, w, h, gray);
                        else diff = DownscaleWeighted(src, srcStride, cur, prev, fw, x0, y0, w, h, gray, xs, xc, xw, _xTaps, ys, yc, yw, _yTaps);
                        if (diff || full || _forced[t] != 0)
                        {
                            _kind[t] = KindPending;
                            changed++;
                        }
                        else
                        {
                            _kind[t] = KindUnchanged;
                        }
                    }
                }
            }
            return changed;
        }

        private static bool CopyDirect(byte* src, int srcStride, uint* cur, uint* prev, int fw, int x0, int y0, int w, int h)
        {
            ulong acc = 0;
            for (int y = 0; y < h; y++)
            {
                uint* s = (uint*)(src + (long)(y0 + y) * srcStride) + x0;
                long offset = (long)(y0 + y) * fw + x0;
                uint* c = cur + offset;
                uint* p = prev + offset;
                int x = 0;
                for (; x + 8 <= w; x += 8)
                {
                    ulong v0 = *(ulong*)(s + x) | AlphaMask2;
                    ulong v1 = *(ulong*)(s + x + 2) | AlphaMask2;
                    ulong v2 = *(ulong*)(s + x + 4) | AlphaMask2;
                    ulong v3 = *(ulong*)(s + x + 6) | AlphaMask2;
                    *(ulong*)(c + x) = v0;
                    *(ulong*)(c + x + 2) = v1;
                    *(ulong*)(c + x + 4) = v2;
                    *(ulong*)(c + x + 6) = v3;
                    acc |= (v0 ^ *(ulong*)(p + x)) | (v1 ^ *(ulong*)(p + x + 2)) | (v2 ^ *(ulong*)(p + x + 4)) | (v3 ^ *(ulong*)(p + x + 6));
                }
                for (; x < w; x++)
                {
                    uint v = s[x] | 0xFF000000u;
                    c[x] = v;
                    acc |= v ^ p[x];
                }
            }
            return acc != 0;
        }

        private static uint ToGray(uint b, uint g, uint r)
        {
            uint l = (r * 77 + g * 150 + b * 29) >> 8;
            return 0xFF000000u | (l << 16) | (l << 8) | l;
        }

        private static bool CopyGray(byte* src, int srcStride, uint* cur, uint* prev, int fw, int x0, int y0, int w, int h)
        {
            uint acc = 0;
            for (int y = 0; y < h; y++)
            {
                uint* s = (uint*)(src + (long)(y0 + y) * srcStride) + x0;
                long offset = (long)(y0 + y) * fw + x0;
                uint* c = cur + offset;
                uint* p = prev + offset;
                for (int x = 0; x < w; x++)
                {
                    uint px = s[x];
                    uint v = ToGray(px & 0xFF, (px >> 8) & 0xFF, (px >> 16) & 0xFF);
                    c[x] = v;
                    acc |= v ^ p[x];
                }
            }
            return acc != 0;
        }

        private static bool DownscaleHalf(byte* src, int srcStride, uint* cur, uint* prev, int fw, int x0, int y0, int w, int h, bool gray)
        {
            uint acc = 0;
            for (int y = 0; y < h; y++)
            {
                int dy = y0 + y;
                uint* r0 = (uint*)(src + (long)(dy * 2) * srcStride);
                uint* r1 = (uint*)(src + (long)(dy * 2 + 1) * srcStride);
                long offset = (long)dy * fw;
                uint* c = cur + offset;
                uint* p = prev + offset;
                for (int dx = x0; dx < x0 + w; dx++)
                {
                    uint a = r0[dx * 2];
                    uint b = r0[dx * 2 + 1];
                    uint d = r1[dx * 2];
                    uint e = r1[dx * 2 + 1];
                    uint blue = ((a & 0xFF) + (b & 0xFF) + (d & 0xFF) + (e & 0xFF) + 2) >> 2;
                    uint green = (((a >> 8) & 0xFF) + ((b >> 8) & 0xFF) + ((d >> 8) & 0xFF) + ((e >> 8) & 0xFF) + 2) >> 2;
                    uint red = (((a >> 16) & 0xFF) + ((b >> 16) & 0xFF) + ((d >> 16) & 0xFF) + ((e >> 16) & 0xFF) + 2) >> 2;
                    uint v = gray ? ToGray(blue, green, red) : 0xFF000000u | (red << 16) | (green << 8) | blue;
                    c[dx] = v;
                    acc |= v ^ p[dx];
                }
            }
            return acc != 0;
        }

        private static bool DownscaleWeighted(byte* src, int srcStride, uint* cur, uint* prev, int fw, int x0, int y0, int w, int h, bool gray,
            int* xs, int* xc, int* xw, int xTaps, int* ys, int* yc, int* yw, int yTaps)
        {
            uint acc = 0;
            const int round = 1 << (WeightBits * 2 - 1);
            const int shift = WeightBits * 2;
            for (int y = 0; y < h; y++)
            {
                int dy = y0 + y;
                int sy = ys[dy];
                int rows = yc[dy];
                int* wy = yw + dy * yTaps;
                long offset = (long)dy * fw;
                uint* c = cur + offset;
                uint* p = prev + offset;
                for (int dx = x0; dx < x0 + w; dx++)
                {
                    int sx = xs[dx];
                    int cols = xc[dx];
                    int* wx = xw + dx * xTaps;
                    int sumB = 0;
                    int sumG = 0;
                    int sumR = 0;
                    for (int j = 0; j < rows; j++)
                    {
                        uint* row = (uint*)(src + (long)(sy + j) * srcStride) + sx;
                        int rb = 0;
                        int rg = 0;
                        int rr = 0;
                        for (int i = 0; i < cols; i++)
                        {
                            uint px = row[i];
                            int wi = wx[i];
                            rb += (int)(px & 0xFF) * wi;
                            rg += (int)((px >> 8) & 0xFF) * wi;
                            rr += (int)((px >> 16) & 0xFF) * wi;
                        }
                        int wj = wy[j];
                        sumB += rb * wj;
                        sumG += rg * wj;
                        sumR += rr * wj;
                    }
                    uint blue = (uint)((sumB + round) >> shift);
                    uint green = (uint)((sumG + round) >> shift);
                    uint red = (uint)((sumR + round) >> shift);
                    if (blue > 255) blue = 255;
                    if (green > 255) green = 255;
                    if (red > 255) red = 255;
                    uint v = gray ? ToGray(blue, green, red) : 0xFF000000u | (red << 16) | (green << 8) | blue;
                    c[dx] = v;
                    acc |= v ^ p[dx];
                }
            }
            return acc != 0;
        }

        private void Classify(int paletteMax, bool lossless, bool sharpText)
        {
            int limit = sharpText || lossless ? 256 : Math.Max(1, paletteMax);
            uint* cur = (uint*)_cur;
            int fw = _width;
            for (int ty = 0; ty < _tilesY; ty++)
            {
                int y0 = ty * Tile;
                int h = Math.Min(Tile, _height - y0);
                for (int tx = 0; tx < _tilesX; tx++)
                {
                    int t = ty * _tilesX + tx;
                    if (_kind[t] != KindPending) continue;
                    int x0 = tx * Tile;
                    int w = Math.Min(Tile, fw - x0);
                    uint* tile = cur + (long)y0 * fw + x0;
                    int count = CountColors(tile, fw, w, h, limit);
                    if (count == 1)
                    {
                        _kind[t] = KindSolid;
                        _solidColor[t] = _palette[0];
                    }
                    else if (count >= 2 && count <= paletteMax)
                    {
                        _kind[t] = KindPalette;
                        WritePalette(t, w, h, count);
                    }
                    else if (lossless || (sharpText && IsTextLike(tile, fw, w, h)))
                    {
                        if (count >= 2)
                        {
                            _kind[t] = KindPalette;
                            WritePalette(t, w, h, count);
                        }
                        else
                        {
                            _kind[t] = KindRaw;
                            WriteRaw(t, tile, fw, w, h);
                        }
                    }
                    else
                    {
                        _kind[t] = KindJpeg;
                    }
                }
            }
        }

        private static bool IsTextLike(uint* tile, int stride, int w, int h)
        {
            int total = w * h - 1;
            if (total <= 0) return false;
            int changed = 0;
            int smooth = 0;
            for (int y = 0; y < h; y++)
            {
                uint* row = tile + (long)y * stride;
                for (int x = 0; x < w; x++)
                {
                    uint neighbour;
                    if (x > 0) neighbour = row[x - 1];
                    else if (y > 0) neighbour = *(row - stride);
                    else continue;
                    uint c = row[x];
                    if (c == neighbour) continue;
                    if (++changed * 2 > total) return false;
                    int db = (int)(c & 0xFF) - (int)(neighbour & 0xFF);
                    int dg = (int)((c >> 8) & 0xFF) - (int)((neighbour >> 8) & 0xFF);
                    int dr = (int)((c >> 16) & 0xFF) - (int)((neighbour >> 16) & 0xFF);
                    if (db <= SmoothStep && db >= -SmoothStep && dg <= SmoothStep && dg >= -SmoothStep && dr <= SmoothStep && dr >= -SmoothStep && ++smooth * 5 > total) return false;
                }
            }
            return true;
        }

        private int CountColors(uint* tile, int stride, int w, int h, int limit)
        {
            int stamp = ++_stamp;
            if (stamp == int.MaxValue)
            {
                for (int i = 0; i < HashSize; i++) _hashStamps[i] = 0;
                _stamp = stamp = 1;
            }
            uint* keys = _hashKeys;
            int* stamps = _hashStamps;
            byte* slots = _hashSlots;
            byte* indices = _indices;
            uint* palette = _palette;
            int count = 0;
            uint last = tile[0] ^ 1u;
            byte lastIndex = 0;
            int o = 0;
            for (int y = 0; y < h; y++)
            {
                uint* row = tile + (long)y * stride;
                for (int x = 0; x < w; x++)
                {
                    uint c = row[x];
                    if (c != last)
                    {
                        uint slot = (c * 2654435761u) >> HashShift;
                        while (true)
                        {
                            if (stamps[slot] != stamp)
                            {
                                if (count >= limit) return -1;
                                stamps[slot] = stamp;
                                keys[slot] = c;
                                slots[slot] = (byte)count;
                                palette[count] = c;
                                lastIndex = (byte)count;
                                count++;
                                break;
                            }
                            if (keys[slot] == c)
                            {
                                lastIndex = slots[slot];
                                break;
                            }
                            slot = (slot + 1) & HashMask;
                        }
                        last = c;
                    }
                    indices[o++] = lastIndex;
                }
            }
            return count;
        }

        private void EnsureRaw(int extra)
        {
            int need = _rawLength + extra;
            if (need <= _raw.Length) return;
            int size = _raw.Length * 2;
            while (size < need) size *= 2;
            Array.Resize(ref _raw, size);
        }

        private void WritePalette(int t, int w, int h, int count)
        {
            int bits = CapCodec.PaletteBits(count);
            int rowBytes = CapCodec.PaletteRowBytes(w, bits);
            int length = 1 + count * 3 + rowBytes * h;
            EnsureRaw(length);
            int start = _rawLength;
            fixed (byte* rawBase = _raw)
            {
                byte* p = rawBase + start;
                p[0] = (byte)(count - 1);
                byte* pal = p + 1;
                for (int i = 0; i < count; i++)
                {
                    uint c = _palette[i];
                    pal[i * 3] = (byte)c;
                    pal[i * 3 + 1] = (byte)(c >> 8);
                    pal[i * 3 + 2] = (byte)(c >> 16);
                }
                byte* dst = pal + count * 3;
                byte* idx = _indices;
                if (bits == 8)
                {
                    long total = (long)w * h;
                    Buffer.MemoryCopy(idx, dst, total, total);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        byte* rowOut = dst + y * rowBytes;
                        byte* rowIn = idx + y * w;
                        int acc = 0;
                        int filled = 0;
                        int o = 0;
                        for (int x = 0; x < w; x++)
                        {
                            acc = (acc << bits) | rowIn[x];
                            filled += bits;
                            if (filled == 8)
                            {
                                rowOut[o++] = (byte)acc;
                                acc = 0;
                                filled = 0;
                            }
                        }
                        if (filled > 0) rowOut[o] = (byte)(acc << (8 - filled));
                    }
                }
            }
            _payloadOffset[t] = start;
            _payloadLength[t] = length;
            _rawLength += length;
        }

        private void WriteRaw(int t, uint* tile, int stride, int w, int h)
        {
            int length = w * h * 3;
            EnsureRaw(length);
            int start = _rawLength;
            fixed (byte* rawBase = _raw)
            {
                byte* p = rawBase + start;
                for (int y = 0; y < h; y++)
                {
                    uint* row = tile + (long)y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        uint c = row[x];
                        p[0] = (byte)c;
                        p[1] = (byte)(c >> 8);
                        p[2] = (byte)(c >> 16);
                        p += 3;
                    }
                }
            }
            _payloadOffset[t] = start;
            _payloadLength[t] = length;
            _rawLength += length;
        }

        private void BuildRects(int quality)
        {
            MergeTiles(KindSolid, true, CapCodec.CodecSolid, int.MaxValue, int.MaxValue);
            for (int t = 0; t < _tileCount; t++)
            {
                byte kind = _kind[t];
                if (kind != KindPalette && kind != KindRaw) continue;
                int tx = t % _tilesX;
                int ty = t / _tilesX;
                _rects[_rectCount++] = new OutRect
                {
                    TileX0 = tx,
                    TileY0 = ty,
                    TileX1 = tx + 1,
                    TileY1 = ty + 1,
                    Codec = kind == KindPalette ? CapCodec.CodecPalette : CapCodec.CodecRaw,
                    Offset = _payloadOffset[t],
                    Length = _payloadLength[t]
                };
            }
            int jpegStart = _rectCount;
            MergeTiles(KindJpeg, false, CapCodec.CodecJpeg, MaxJpegTilesX, MaxJpegTilesY);
            for (int i = 0; i < _rectCount; i++)
            {
                ref OutRect r = ref _rects[i];
                r.X = r.TileX0 * Tile;
                r.Y = r.TileY0 * Tile;
                r.W = Math.Min(_width, r.TileX1 * Tile) - r.X;
                r.H = Math.Min(_height, r.TileY1 * Tile) - r.Y;
            }
            for (int i = jpegStart; i < _rectCount; i++) EncodeJpeg(ref _rects[i], quality);
        }

        private void MergeTiles(byte kind, bool sameColor, byte codec, int maxRunTiles, int maxRowTiles)
        {
            int openCount = 0;
            for (int ty = 0; ty < _tilesY; ty++)
            {
                int nextCount = 0;
                int row = ty * _tilesX;
                int tx = 0;
                while (tx < _tilesX)
                {
                    if (_kind[row + tx] != kind)
                    {
                        tx++;
                        continue;
                    }
                    uint color = _solidColor[row + tx];
                    int start = tx;
                    tx++;
                    while (tx < _tilesX && tx - start < maxRunTiles && _kind[row + tx] == kind && (!sameColor || _solidColor[row + tx] == color)) tx++;
                    int found = -1;
                    for (int i = 0; i < openCount; i++)
                    {
                        int index = _openA[i];
                        if (_rects[index].TileX0 == start && _rects[index].TileX1 == tx && (!sameColor || _rects[index].Color == color)
                            && _rects[index].TileY1 - _rects[index].TileY0 < maxRowTiles)
                        {
                            found = index;
                            break;
                        }
                    }
                    if (found >= 0)
                    {
                        _rects[found].TileY1 = ty + 1;
                        _openB[nextCount++] = found;
                    }
                    else
                    {
                        int index = _rectCount++;
                        _rects[index] = new OutRect
                        {
                            TileX0 = start,
                            TileY0 = ty,
                            TileX1 = tx,
                            TileY1 = ty + 1,
                            Codec = codec,
                            Color = sameColor ? color : 0
                        };
                        _openB[nextCount++] = index;
                    }
                }
                int[] swap = _openA;
                _openA = _openB;
                _openB = swap;
                openCount = nextCount;
            }
        }

        private EncoderParameters JpegParameters(int quality)
        {
            if (_jpegParameters == null || _jpegParametersQuality != quality)
            {
                _jpegParameters?.Dispose();
                _jpegParameters = null;
                var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                _jpegParameters = parameters;
                _jpegParametersQuality = quality;
            }
            return _jpegParameters;
        }

        private void EncodeJpeg(ref OutRect r, int quality)
        {
            IntPtr scan0 = new IntPtr((byte*)_cur + ((long)r.Y * _width + r.X) * 4);
            _jpegStream.SetLength(0);
            using (var bitmap = new Bitmap(r.W, r.H, _width * 4, PixelFormat.Format32bppRgb, scan0))
            {
                bitmap.Save(_jpegStream, CapCodec.JpegCodec, JpegParameters(quality));
            }
            int length = (int)_jpegStream.Length;
            if (length <= 0) throw new InvalidOperationException("Mã hóa JPEG thất bại");
            int need = _jpegLength + length;
            if (need > _jpegData.Length)
            {
                int size = _jpegData.Length * 2;
                while (size < need) size *= 2;
                Array.Resize(ref _jpegData, size);
            }
            Buffer.BlockCopy(_jpegStream.GetBuffer(), 0, _jpegData, _jpegLength, length);
            r.Offset = _jpegLength;
            r.Length = length;
            _jpegLength += length;
        }

        private byte[] Assemble(int frameId, byte flags)
        {
            if (_rectCount > 65535) throw new InvalidOperationException("Quá nhiều vùng cập nhật trong một khung hình");
            int compressedLength = 0;
            byte[] compressed = null;
            if (_rawLength > 0)
            {
                _deflateStream.SetLength(0);
                using (var deflate = new DeflateStream(_deflateStream, CompressionLevel.Fastest, true))
                {
                    deflate.Write(_raw, 0, _rawLength);
                }
                compressed = _deflateStream.GetBuffer();
                compressedLength = (int)_deflateStream.Length;
            }
            long size = CapCodec.HeaderSize + compressedLength + 2;
            for (int i = 0; i < _rectCount; i++)
            {
                byte codec = _rects[i].Codec;
                size += 9;
                if (codec == CapCodec.CodecSolid) size += 4;
                else if (codec == CapCodec.CodecJpeg) size += 4 + _rects[i].Length;
                else size += 8;
            }
            if (size > _messageLimitBytes) return null;
            var message = new byte[size];
            fixed (byte* m = message)
            {
                byte* p = m;
                CapCodec.PutInt32(p, frameId);
                CapCodec.PutUInt16(p + 4, _width);
                CapCodec.PutUInt16(p + 6, _height);
                p[8] = flags;
                CapCodec.PutInt32(p + 9, _rawLength);
                CapCodec.PutInt32(p + 13, compressedLength);
                p += CapCodec.HeaderSize;
                if (compressedLength > 0)
                {
                    Marshal.Copy(compressed, 0, new IntPtr(p), compressedLength);
                    p += compressedLength;
                }
                CapCodec.PutUInt16(p, _rectCount);
                p += 2;
                fixed (byte* jpeg = _jpegData)
                {
                    for (int i = 0; i < _rectCount; i++)
                    {
                        ref OutRect r = ref _rects[i];
                        CapCodec.PutUInt16(p, r.X);
                        CapCodec.PutUInt16(p + 2, r.Y);
                        CapCodec.PutUInt16(p + 4, r.W);
                        CapCodec.PutUInt16(p + 6, r.H);
                        p[8] = r.Codec;
                        p += 9;
                        if (r.Codec == CapCodec.CodecSolid)
                        {
                            CapCodec.PutInt32(p, (int)r.Color);
                            p += 4;
                        }
                        else if (r.Codec == CapCodec.CodecJpeg)
                        {
                            CapCodec.PutInt32(p, r.Length);
                            p += 4;
                            Buffer.MemoryCopy(jpeg + r.Offset, p, r.Length, r.Length);
                            p += r.Length;
                        }
                        else
                        {
                            CapCodec.PutInt32(p, r.Offset);
                            CapCodec.PutInt32(p + 4, r.Length);
                            p += 8;
                        }
                    }
                }
                if (p - m != size) throw new InvalidOperationException("Lỗi nội bộ khi đóng gói khung hình");
            }
            return message;
        }

        private void Commit(bool allCandidates, int quality)
        {
            if (allCandidates)
            {
                IntPtr swap = _cur;
                _cur = _prev;
                _prev = swap;
            }
            uint* cur = (uint*)_cur;
            uint* prev = (uint*)_prev;
            int fw = _width;
            for (int t = 0; t < _tileCount; t++)
            {
                byte kind = _kind[t];
                if (kind == KindUnchanged) continue;
                _tileQuality[t] = kind == KindJpeg ? (byte)quality : QualityExact;
                if (allCandidates) continue;
                int tx = t % _tilesX;
                int ty = t / _tilesX;
                int x0 = tx * Tile;
                int y0 = ty * Tile;
                int w = Math.Min(Tile, fw - x0);
                int h = Math.Min(Tile, _height - y0);
                int bytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    long offset = (long)(y0 + y) * fw + x0;
                    Buffer.MemoryCopy(cur + offset, prev + offset, bytes, bytes);
                }
            }
        }

        private void FreeSurfaces()
        {
            if (_cur != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_cur);
                _cur = IntPtr.Zero;
            }
            if (_prev != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_prev);
                _prev = IntPtr.Zero;
            }
        }

        private void FreeNative()
        {
            FreeSurfaces();
            if (_scratch != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_scratch);
                _scratch = IntPtr.Zero;
                _hashKeys = null;
                _hashStamps = null;
                _hashSlots = null;
                _indices = null;
                _palette = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            FreeNative();
            _jpegParameters?.Dispose();
            _jpegParameters = null;
            _jpegParametersQuality = -1;
            _jpegStream.Dispose();
            _deflateStream.Dispose();
            _width = 0;
            _height = 0;
            GC.SuppressFinalize(this);
        }
    }
}
