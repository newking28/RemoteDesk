using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    public sealed class FrameDecodeResult
    {
        public int FrameId;
        public bool Resized;
        public bool KeyFrame;
        public Rectangle[] Dirty = new Rectangle[0];
        public int Width;
        public int Height;
    }

    public sealed unsafe class FrameDecoder : IDisposable
    {
        private const int MaxDirtyRects = 64;
        private const int MergeGrid = 4;
        private const int MaxOverdraw = 4;
        private const int DeflateMaxRatio = 1032;
        private const int DeflateSlack = 1024;
        private const int RawGrowthLimit = 16 * 1024 * 1024;

        private struct FrameHeader
        {
            public int FrameId;
            public int Width;
            public int Height;
            public byte Flags;
            public int RawLength;
            public int CompressedPos;
            public int CompressedLength;
            public int RectCount;
            public int RectsPos;
        }

        private readonly object _sync = new object();
        private readonly object _decodeGate = new object();
        private readonly List<IntPtr> _retired = new List<IntPtr>();
        private readonly uint[] _palette = new uint[256];
        private Rectangle[] _applied = new Rectangle[256];
        private byte[] _raw = new byte[64 * 1024];
        private int _width;
        private int _height;
        private IntPtr _hBitmap;
        private IntPtr _bits;
        private int _framesDecoded;
        private bool _disposed;

        public FrameDecoder()
        {
        }

        ~FrameDecoder()
        {
            ReleaseSurfaces();
        }

        public object SyncRoot => _sync;

        public int Width
        {
            get
            {
                lock (_sync) return _width;
            }
        }

        public int Height
        {
            get
            {
                lock (_sync) return _height;
            }
        }

        public IntPtr Bits
        {
            get
            {
                lock (_sync) return _bits;
            }
        }

        public int Stride
        {
            get
            {
                lock (_sync) return _width * 4;
            }
        }

        public IntPtr HBitmap
        {
            get
            {
                lock (_sync) return _hBitmap;
            }
        }

        internal int RawCapacity
        {
            get
            {
                lock (_decodeGate) return _raw.Length;
            }
        }

        public int FramesDecoded
        {
            get
            {
                lock (_sync) return _framesDecoded;
            }
        }

        public FrameDecodeResult Decode(byte[] body, int offset, int count)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (offset < 0 || count < 0 || offset > body.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
            lock (_decodeGate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(FrameDecoder));
                fixed (byte* basePtr = body)
                {
                    FrameHeader header = ReadHeader(basePtr, offset, offset + count);
                    if (header.RawLength > 0) Inflate(body, header.CompressedPos, header.CompressedLength, header.RawLength);
                    lock (_sync)
                    {
                        if (_disposed) throw new ObjectDisposedException(nameof(FrameDecoder));
                        DeleteRetired();
                        return ApplyRects(body, basePtr, ref header, offset + count);
                    }
                }
            }
        }

        private static Exception Malformed(string detail) => new ProtocolException("Dữ liệu hình ảnh không hợp lệ: " + detail);

        private static FrameHeader ReadHeader(byte* basePtr, int start, int end)
        {
            int pos = start;
            if (end - pos < CapCodec.HeaderSize) throw Malformed("thiếu phần đầu khung hình");
            byte* p = basePtr + pos;
            var header = new FrameHeader
            {
                FrameId = CapCodec.GetInt32(p),
                Width = CapCodec.GetUInt16(p + 4),
                Height = CapCodec.GetUInt16(p + 6),
                Flags = p[8],
                RawLength = CapCodec.GetInt32(p + 9),
                CompressedLength = CapCodec.GetInt32(p + 13)
            };
            pos += CapCodec.HeaderSize;
            int width = header.Width;
            int height = header.Height;
            if (width <= 0 || height <= 0) throw Malformed("kích thước khung hình bằng 0");
            if ((long)width * height > CapCodec.MaxPixels) throw Malformed("khung hình quá lớn (" + width + "x" + height + ")");
            if ((header.Flags & ~(CapCodec.FlagKeyFrame | CapCodec.FlagSizeChanged)) != 0) throw Malformed("cờ khung hình không hợp lệ");
            long maxRaw = (long)width * height * 3 + ((long)(width + CapCodec.TileSize - 1) / CapCodec.TileSize) * ((height + CapCodec.TileSize - 1) / CapCodec.TileSize) * 1024 + 4096;
            if (header.RawLength < 0 || header.RawLength > maxRaw) throw Malformed("độ dài dữ liệu thô không hợp lệ");
            if (header.CompressedLength < 0 || header.CompressedLength > end - pos) throw Malformed("độ dài dữ liệu nén không hợp lệ");
            if (header.RawLength > 0 && header.CompressedLength == 0) throw Malformed("thiếu dữ liệu nén");
            if (header.RawLength > (long)header.CompressedLength * DeflateMaxRatio + DeflateSlack) throw Malformed("tỉ lệ nén của dữ liệu thô không hợp lệ");
            header.CompressedPos = pos;
            pos += header.CompressedLength;
            if (end - pos < 2) throw Malformed("thiếu số vùng cập nhật");
            header.RectCount = CapCodec.GetUInt16(basePtr + pos);
            pos += 2;
            if ((long)header.RectCount * 13 > end - pos) throw Malformed("số vùng cập nhật vượt quá dữ liệu");
            header.RectsPos = pos;
            return header;
        }

        private FrameDecodeResult ApplyRects(byte[] body, byte* basePtr, ref FrameHeader header, int end)
        {
            int width = header.Width;
            int height = header.Height;
            int rawLength = header.RawLength;
            int rectCount = header.RectCount;
            int pos = header.RectsPos;
            bool resized = EnsureSurface(width, height);
            if (_applied.Length < rectCount) _applied = new Rectangle[Math.Max(rectCount, _applied.Length * 2)];
            long areaBudget = (long)width * height * MaxOverdraw;
            long painted = 0;
            uint* bits = (uint*)_bits;
            int stride32 = width;
            fixed (byte* raw = _raw)
            {
                for (int i = 0; i < rectCount; i++)
                {
                    if (end - pos < 9) throw Malformed("vùng cập nhật bị cắt cụt");
                    byte* r = basePtr + pos;
                    int x = CapCodec.GetUInt16(r);
                    int y = CapCodec.GetUInt16(r + 2);
                    int w = CapCodec.GetUInt16(r + 4);
                    int h = CapCodec.GetUInt16(r + 6);
                    byte codec = r[8];
                    pos += 9;
                    if (w <= 0 || h <= 0 || x + w > width || y + h > height) throw Malformed("vùng cập nhật nằm ngoài khung hình");
                    painted += (long)w * h;
                    if (painted > areaBudget) throw Malformed("tổng diện tích các vùng cập nhật vượt quá khung hình");
                    uint* target = bits + (long)y * stride32 + x;
                    switch (codec)
                    {
                        case CapCodec.CodecSolid:
                            {
                                if (end - pos < 4) throw Malformed("thiếu màu của vùng đơn sắc");
                                uint color = (uint)CapCodec.GetInt32(basePtr + pos) | 0xFF000000u;
                                pos += 4;
                                Fill(target, stride32, w, h, color);
                                break;
                            }
                        case CapCodec.CodecPalette:
                        case CapCodec.CodecRaw:
                            {
                                if (end - pos < 8) throw Malformed("thiếu vị trí dữ liệu thô");
                                int sliceOffset = CapCodec.GetInt32(basePtr + pos);
                                int sliceLength = CapCodec.GetInt32(basePtr + pos + 4);
                                pos += 8;
                                if (sliceOffset < 0 || sliceLength < 0 || sliceOffset > rawLength - sliceLength) throw Malformed("vị trí dữ liệu thô nằm ngoài phạm vi");
                                if (codec == CapCodec.CodecPalette) DecodePalette(raw + sliceOffset, sliceLength, target, stride32, w, h);
                                else DecodeRaw(raw + sliceOffset, sliceLength, target, stride32, w, h);
                                break;
                            }
                        case CapCodec.CodecJpeg:
                            {
                                if (end - pos < 4) throw Malformed("thiếu độ dài JPEG");
                                int length = CapCodec.GetInt32(basePtr + pos);
                                pos += 4;
                                if (length <= 0 || length > end - pos) throw Malformed("độ dài JPEG không hợp lệ");
                                DecodeJpeg(body, basePtr + pos, pos, length, target, stride32, w, h);
                                pos += length;
                                break;
                            }
                        default:
                            throw Malformed("kiểu mã hóa " + codec + " không được hỗ trợ");
                    }
                    _applied[i] = new Rectangle(x, y, w, h);
                }
            }
            if (pos != end) throw Malformed("dư dữ liệu ở cuối khung hình");
            _framesDecoded++;
            return new FrameDecodeResult
            {
                FrameId = header.FrameId,
                Resized = resized,
                KeyFrame = (header.Flags & CapCodec.FlagKeyFrame) != 0,
                Dirty = BuildDirty(rectCount, width, height),
                Width = width,
                Height = height
            };
        }

        private void EnsureRawCapacity(int needed)
        {
            if (_raw.Length >= needed) return;
            int doubled = (int)Math.Min((long)_raw.Length * 2, RawGrowthLimit);
            _raw = new byte[Math.Max(needed, doubled)];
        }

        private void Inflate(byte[] body, int offset, int count, int rawLength)
        {
            try
            {
                EnsureRawCapacity(rawLength);
                using (var input = new MemoryStream(body, offset, count, false))
                using (var inflater = new DeflateStream(input, CompressionMode.Decompress))
                {
                    int got = 0;
                    while (got < rawLength)
                    {
                        int n = inflater.Read(_raw, got, rawLength - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got != rawLength) throw Malformed("dữ liệu nén bị thiếu");
                }
            }
            catch (Exception ex) when (!(ex is ProtocolException))
            {
                throw Malformed("dữ liệu nén bị hỏng (" + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }

        private bool EnsureSurface(int width, int height)
        {
            if (_hBitmap != IntPtr.Zero && width == _width && height == _height) return false;
            IntPtr handle = CapNative.CreateTopDownDib(width, height, out IntPtr bits);
            if (handle == IntPtr.Zero) throw new ProtocolException("Không tạo được bộ đệm hình ảnh " + width + "x" + height);
            RetireSurface();
            _hBitmap = handle;
            _bits = bits;
            _width = width;
            _height = height;
            return true;
        }

        private void RetireSurface()
        {
            if (_hBitmap != IntPtr.Zero && !CapNative.DeleteObject(_hBitmap)) _retired.Add(_hBitmap);
            _hBitmap = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _width = 0;
            _height = 0;
        }

        private void DeleteRetired()
        {
            for (int i = _retired.Count - 1; i >= 0; i--)
            {
                if (CapNative.DeleteObject(_retired[i])) _retired.RemoveAt(i);
            }
        }

        private static void Fill(uint* target, int stride, int w, int h, uint color)
        {
            ulong pair = ((ulong)color << 32) | color;
            for (int y = 0; y < h; y++)
            {
                uint* row = target + (long)y * stride;
                int x = 0;
                if (((long)row & 7) != 0 && w > 0)
                {
                    row[0] = color;
                    x = 1;
                }
                for (; x + 2 <= w; x += 2) *(ulong*)(row + x) = pair;
                if (x < w) row[x] = color;
            }
        }

        private void DecodePalette(byte* data, int length, uint* target, int stride, int w, int h)
        {
            if (length < 1) throw Malformed("bảng màu rỗng");
            int count = data[0] + 1;
            int header = 1 + count * 3;
            if (header > length) throw Malformed("bảng màu bị cắt cụt");
            int bits = CapCodec.PaletteBits(count);
            int rowBytes = CapCodec.PaletteRowBytes(w, bits);
            if ((long)rowBytes * h > length - header) throw Malformed("chỉ số bảng màu bị cắt cụt");
            fixed (uint* palette = _palette)
            {
                byte* entries = data + 1;
                for (int i = 0; i < count; i++)
                {
                    palette[i] = 0xFF000000u | ((uint)entries[i * 3 + 2] << 16) | ((uint)entries[i * 3 + 1] << 8) | entries[i * 3];
                }
                byte* indices = data + header;
                int mask = (1 << bits) - 1;
                for (int y = 0; y < h; y++)
                {
                    byte* src = indices + (long)y * rowBytes;
                    uint* row = target + (long)y * stride;
                    if (bits == 8)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int index = src[x];
                            if (index >= count) throw Malformed("chỉ số bảng màu vượt phạm vi");
                            row[x] = palette[index];
                        }
                    }
                    else
                    {
                        int perByte = 8 / bits;
                        int x = 0;
                        for (int b = 0; b < rowBytes; b++)
                        {
                            int packed = src[b];
                            int shift = 8 - bits;
                            for (int k = 0; k < perByte && x < w; k++, x++)
                            {
                                int index = (packed >> shift) & mask;
                                if (index >= count) throw Malformed("chỉ số bảng màu vượt phạm vi");
                                row[x] = palette[index];
                                shift -= bits;
                            }
                        }
                    }
                }
            }
        }

        private static void DecodeRaw(byte* data, int length, uint* target, int stride, int w, int h)
        {
            if ((long)w * h * 3 != length) throw Malformed("độ dài dữ liệu điểm ảnh thô không khớp");
            byte* src = data;
            for (int y = 0; y < h; y++)
            {
                uint* row = target + (long)y * stride;
                for (int x = 0; x < w; x++)
                {
                    row[x] = 0xFF000000u | ((uint)src[2] << 16) | ((uint)src[1] << 8) | src[0];
                    src += 3;
                }
            }
        }

        private static void ValidateJpeg(byte* data, int length, int w, int h)
        {
            if (length < 4 || data[0] != 0xFF || data[1] != 0xD8) throw Malformed("ảnh JPEG thiếu dấu bắt đầu");
            int pos = 2;
            bool frameSeen = false;
            while (true)
            {
                while (length - pos >= 2 && data[pos] == 0xFF && data[pos + 1] == 0xFF) pos++;
                if (length - pos < 4) throw Malformed("ảnh JPEG bị cắt cụt");
                if (data[pos] != 0xFF) throw Malformed("cấu trúc ảnh JPEG không hợp lệ");
                int marker = data[pos + 1];
                if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9)) throw Malformed("cấu trúc ảnh JPEG không hợp lệ");
                int segment = (data[pos + 2] << 8) | data[pos + 3];
                if (segment < 2 || segment > length - pos - 2) throw Malformed("đoạn dữ liệu JPEG không hợp lệ");
                if (marker == 0xDA)
                {
                    if (!frameSeen) throw Malformed("ảnh JPEG thiếu thông tin khung");
                    return;
                }
                if (marker == 0xC0 || marker == 0xC1)
                {
                    if (frameSeen || segment < 8) throw Malformed("thông tin khung JPEG không hợp lệ");
                    byte* sof = data + pos + 4;
                    int precision = sof[0];
                    int height = (sof[1] << 8) | sof[2];
                    int width = (sof[3] << 8) | sof[4];
                    int components = sof[5];
                    if (precision != 8 || (components != 1 && components != 3) || segment != 8 + 3 * components) throw Malformed("định dạng JPEG không được hỗ trợ");
                    if (width != w || height != h) throw Malformed("kích thước ảnh JPEG không khớp vùng cập nhật");
                    frameSeen = true;
                }
                else if (marker >= 0xC2 && marker <= 0xCF && marker != 0xC4 && marker != 0xCC)
                {
                    throw Malformed("kiểu nén JPEG không được hỗ trợ");
                }
                pos += 2 + segment;
            }
        }

        private static void DecodeJpeg(byte[] body, byte* jpeg, int offset, int length, uint* target, int stride, int w, int h)
        {
            ValidateJpeg(jpeg, length, w, h);
            try
            {
                using (var stream = new MemoryStream(body, offset, length, false))
                using (var image = Image.FromStream(stream, false, false))
                {
                    if (image.Width != w || image.Height != h) throw Malformed("kích thước ảnh JPEG không khớp vùng cập nhật");
                    var bitmap = image as Bitmap;
                    if (bitmap == null) throw Malformed("ảnh JPEG không hợp lệ");
                    BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        byte* scan = (byte*)data.Scan0;
                        int srcStride = data.Stride;
                        for (int y = 0; y < h; y++)
                        {
                            byte* src = scan + (long)y * srcStride;
                            uint* row = target + (long)y * stride;
                            for (int x = 0; x < w; x++)
                            {
                                row[x] = 0xFF000000u | ((uint)src[2] << 16) | ((uint)src[1] << 8) | src[0];
                                src += 3;
                            }
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                }
            }
            catch (Exception ex) when (!(ex is ProtocolException))
            {
                throw Malformed("ảnh JPEG bị hỏng (" + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }

        private Rectangle[] BuildDirty(int count, int width, int height)
        {
            if (count <= MaxDirtyRects)
            {
                var exact = new Rectangle[count];
                Array.Copy(_applied, exact, count);
                return exact;
            }
            var cells = new Rectangle[MergeGrid * MergeGrid];
            var used = new bool[MergeGrid * MergeGrid];
            for (int i = 0; i < count; i++)
            {
                Rectangle r = _applied[i];
                int cx = Math.Min(MergeGrid - 1, (r.X + r.Width / 2) * MergeGrid / width);
                int cy = Math.Min(MergeGrid - 1, (r.Y + r.Height / 2) * MergeGrid / height);
                int c = cy * MergeGrid + cx;
                if (used[c]) cells[c] = Rectangle.Union(cells[c], r);
                else
                {
                    cells[c] = r;
                    used[c] = true;
                }
            }
            var merged = new List<Rectangle>(MergeGrid * MergeGrid);
            for (int c = 0; c < cells.Length; c++)
            {
                if (used[c]) merged.Add(cells[c]);
            }
            return merged.ToArray();
        }

        public Bitmap Snapshot()
        {
            lock (_sync)
            {
                if (_disposed || _bits == IntPtr.Zero || _width <= 0 || _height <= 0) return null;
                var bitmap = new Bitmap(_width, _height, PixelFormat.Format32bppRgb);
                try
                {
                    BitmapData data = bitmap.LockBits(new Rectangle(0, 0, _width, _height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        int rowBytes = _width * 4;
                        byte* src = (byte*)_bits;
                        byte* dst = (byte*)data.Scan0;
                        for (int y = 0; y < _height; y++)
                        {
                            Buffer.MemoryCopy(src + (long)y * rowBytes, dst + (long)y * data.Stride, rowBytes, rowBytes);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                    return bitmap;
                }
                catch
                {
                    bitmap.Dispose();
                    throw;
                }
            }
        }

        private void ReleaseSurfaces()
        {
            if (_hBitmap != IntPtr.Zero)
            {
                CapNative.DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
            }
            _bits = IntPtr.Zero;
            foreach (var h in _retired) CapNative.DeleteObject(h);
            _retired.Clear();
        }

        public void Dispose()
        {
            bool pending;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_hBitmap != IntPtr.Zero && !CapNative.DeleteObject(_hBitmap)) _retired.Add(_hBitmap);
                _hBitmap = IntPtr.Zero;
                _bits = IntPtr.Zero;
                _width = 0;
                _height = 0;
                DeleteRetired();
                pending = _retired.Count > 0;
            }
            if (pending) Log.Warn("Bộ đệm hình ảnh vẫn đang được chọn vào một DC, sẽ giải phóng sau");
            else GC.SuppressFinalize(this);
        }
    }
}
