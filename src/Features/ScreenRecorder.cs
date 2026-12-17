using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteDesk
{
    public sealed class ScreenRecorder : IDisposable
    {
        private const int JpegQuality = 75;
        private const int MaxRecordWidth = 2560;
        private const int MaxRecordHeight = 1600;
        private const long MaxFileBytes = 2040109465L;
        private const int HeaderRefreshMs = 5000;
        private const int FirstFramePollMs = 40;
        private const int StopTimeoutMs = 8000;
        private const int MaxCatchUpSeconds = 3;
        private const string LimitReason = "Đã đạt giới hạn kích thước tệp";

        private readonly FrameDecoder _decoder;
        private readonly string _path;
        private readonly int _fps;
        private readonly object _gate = new object();
        private readonly ManualResetEvent _stopSignal = new ManualResetEvent(false);
        private readonly Stopwatch _elapsed = new Stopwatch();
        private Thread _thread;
        private FileStream _file;
        private int _state;
        private volatile bool _recording;
        private volatile bool _stopRequested;
        private int _stoppedRaised;
        private bool _signalDisposed;
        private long _bytesWritten;
        private int _framesWritten;
        private string _stopReason;

        public ScreenRecorder(FrameDecoder decoder, string path, int fps)
        {
            _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Đường dẫn tệp video không hợp lệ", nameof(path));
            _path = Path.GetFullPath(path);
            _fps = Math.Max(1, Math.Min(60, fps));
        }

        public string FilePath => _path;
        public bool IsRecording => _recording;
        public TimeSpan Elapsed => _elapsed.Elapsed;
        public long BytesWritten => Interlocked.Read(ref _bytesWritten);
        public int FramesWritten => Volatile.Read(ref _framesWritten);
        public int Fps => _fps;
        public event Action<string> Stopped;

        public void Start()
        {
            lock (_gate)
            {
                if (_state == 1) return;
                if (_state == 2)
                {
                    Log.Warn("Bộ ghi hình đã dừng, không thể bắt đầu lại: " + _path);
                    return;
                }
                FileStream file;
                try
                {
                    string dir = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    file = new FileStream(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 18, FileOptions.None);
                }
                catch (Exception ex)
                {
                    Log.Error("Không tạo được tệp video " + _path, ex);
                    throw new IOException("Không tạo được tệp video: " + ex.Message, ex);
                }
                _file = file;
                _state = 1;
                _recording = true;
                _elapsed.Start();
                _thread = new Thread(RecordLoop) { IsBackground = true, Name = "RemoteDesk Recorder", Priority = ThreadPriority.BelowNormal };
                try
                {
                    _thread.Start();
                }
                catch
                {
                    _thread = null;
                    _state = 2;
                    _recording = false;
                    _elapsed.Stop();
                    try { file.Dispose(); } catch { }
                    try { File.Delete(_path); } catch { }
                    throw;
                }
                Log.Info("Bắt đầu ghi hình: " + _path + " (" + _fps + " khung hình/giây)");
            }
        }

        public void Stop()
        {
            Thread thread;
            lock (_gate)
            {
                if (_state == 0)
                {
                    _state = 2;
                    return;
                }
                if (_thread == null) return;
                _stopRequested = true;
                if (!_signalDisposed) _stopSignal.Set();
                thread = _thread;
            }
            if (thread != null && thread != Thread.CurrentThread && !thread.Join(StopTimeoutMs)) Log.Warn("Luồng ghi hình chưa dừng kịp thời: " + _path);
            string reason;
            lock (_gate) reason = _stopReason ?? "Đã dừng ghi hình";
            RaiseStopped(reason, false);
        }

        public void Dispose()
        {
            Stop();
            lock (_gate)
            {
                var thread = _thread;
                if (_signalDisposed || (thread != null && thread.IsAlive)) return;
                _signalDisposed = true;
            }
            try { _stopSignal.Dispose(); }
            catch (Exception ex) { Log.Warn("Không giải phóng được tín hiệu dừng ghi hình: " + ex.Message); }
        }

        private void RecordLoop()
        {
            string autoReason = null;
            FeatAviWriter writer = null;
            FrameGrabber grabber = null;
            try
            {
                grabber = new FrameGrabber(_decoder, MaxRecordWidth, MaxRecordHeight, JpegQuality);
                double interval = 1000.0 / _fps;
                var clock = Stopwatch.StartNew();
                long startMs = -1;
                long written = 0;
                long lastHeaderRefresh = 0;
                while (!_stopRequested)
                {
                    if (startMs < 0)
                    {
                        if (grabber.Capture())
                        {
                            writer = new FeatAviWriter(_file, grabber.Width, grabber.Height, _fps);
                            startMs = clock.ElapsedMilliseconds;
                            lastHeaderRefresh = startMs;
                            if (!WriteCurrentFrame(writer, grabber, ref autoReason)) break;
                            written = 1;
                            continue;
                        }
                        if (_stopSignal.WaitOne(FirstFramePollMs)) break;
                        continue;
                    }
                    long due = startMs + (long)Math.Round(written * interval);
                    long wait = due - clock.ElapsedMilliseconds;
                    if (wait > 0 && _stopSignal.WaitOne((int)Math.Min(wait, int.MaxValue))) break;
                    if (_stopRequested) break;
                    grabber.Capture();
                    if (!WriteCurrentFrame(writer, grabber, ref autoReason)) break;
                    written++;
                    long expected = (long)((clock.ElapsedMilliseconds - startMs) / interval) + 1;
                    long behind = expected - written;
                    if (behind > (long)_fps * MaxCatchUpSeconds)
                    {
                        written = expected;
                    }
                    else
                    {
                        bool ok = true;
                        for (long i = 0; i < behind && !_stopRequested; i++)
                        {
                            if (!WriteCurrentFrame(writer, grabber, ref autoReason))
                            {
                                ok = false;
                                break;
                            }
                            written++;
                        }
                        if (!ok) break;
                    }
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastHeaderRefresh >= HeaderRefreshMs)
                    {
                        writer.RefreshHeaders();
                        lastHeaderRefresh = now;
                    }
                }
            }
            catch (Exception ex)
            {
                autoReason = DescribeWriteError(ex);
                Log.Error("Ghi hình bị lỗi: " + _path, ex);
            }
            finally
            {
                FinishRecording(writer, grabber, autoReason);
            }
        }

        private bool WriteCurrentFrame(FeatAviWriter writer, FrameGrabber grabber, ref string autoReason)
        {
            int length = grabber.JpegLength;
            if (writer.WouldExceed(length, MaxFileBytes))
            {
                autoReason = LimitReason;
                return false;
            }
            writer.WriteFrame(grabber.JpegBuffer, 0, length);
            Interlocked.Exchange(ref _bytesWritten, writer.Length);
            Volatile.Write(ref _framesWritten, writer.FrameCount);
            return true;
        }

        private void FinishRecording(FeatAviWriter writer, FrameGrabber grabber, string autoReason)
        {
            bool hasFrames = writer != null && writer.FrameCount > 0;
            bool repair = false;
            if (writer != null)
            {
                try
                {
                    writer.Finish();
                    Interlocked.Exchange(ref _bytesWritten, writer.Length);
                }
                catch (Exception ex)
                {
                    Log.Error("Không hoàn tất được tệp video " + _path, ex);
                    if (autoReason == null) autoReason = "Không hoàn tất được tệp video: " + ex.Message;
                    repair = true;
                }
            }
            try { _file?.Dispose(); }
            catch (Exception ex) { Log.Error("Không đóng được tệp video", ex); }
            if (repair && hasFrames) hasFrames = TryRepair(writer);
            if (!hasFrames)
            {
                try { File.Delete(_path); } catch { }
                Interlocked.Exchange(ref _bytesWritten, 0);
                if (autoReason == null) autoReason = "Chưa có hình ảnh nào để ghi nên tệp video đã được hủy";
            }
            try { grabber?.Dispose(); }
            catch (Exception ex) { Log.Error("Không giải phóng được bộ đệm ghi hình", ex); }
            _recording = false;
            _elapsed.Stop();
            bool raiseNow;
            string reason;
            lock (_gate)
            {
                _state = 2;
                if (autoReason != null) _stopReason = autoReason;
                reason = _stopReason ?? "Đã dừng ghi hình";
                raiseNow = !_stopRequested;
                _stopRequested = true;
            }
            Log.Info("Kết thúc ghi hình: " + _path + " — " + reason + " (" + (writer?.FrameCount ?? 0) + " khung hình, " + Fmt.Bytes(BytesWritten) + ")");
            if (raiseNow) RaiseStopped(reason, true);
        }

        private bool TryRepair(FeatAviWriter writer)
        {
            try
            {
                long length;
                using (var file = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.None))
                {
                    length = writer.Salvage(file);
                }
                Interlocked.Exchange(ref _bytesWritten, length);
                Volatile.Write(ref _framesWritten, writer.FrameCount);
                Log.Info("Đã sửa tệp video sau lỗi ghi: " + _path + " (giữ lại " + writer.FrameCount + " khung hình)");
                return writer.FrameCount > 0;
            }
            catch (Exception ex)
            {
                Log.Error("Không sửa được tệp video sau lỗi ghi " + _path, ex);
                return true;
            }
        }

        private void RaiseStopped(string reason, bool asynchronous)
        {
            if (Interlocked.Exchange(ref _stoppedRaised, 1) != 0) return;
            var handler = Stopped;
            if (handler == null) return;
            if (asynchronous)
            {
                if (Ui.IsInitialized)
                {
                    Ui.Post(() => handler(reason));
                }
                else
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { handler(reason); }
                        catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện dừng ghi hình", ex); }
                    });
                }
                return;
            }
            try { handler(reason); }
            catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện dừng ghi hình", ex); }
        }

        private static string DescribeWriteError(Exception ex)
        {
            int code = ex.HResult & 0xFFFF;
            if (ex is IOException && (code == 0x70 || code == 0x27)) return "Ổ đĩa đã đầy, đã dừng ghi hình";
            if (ex is UnauthorizedAccessException) return "Không có quyền ghi tệp video";
            return "Lỗi khi ghi hình: " + ex.Message;
        }

        private sealed class FrameGrabber : IDisposable
        {
            private static ImageCodecInfo _jpegCodec;
            private readonly FrameDecoder _decoder;
            private readonly int _maxWidth;
            private readonly int _maxHeight;
            private readonly EncoderParameters _encoderParameters;
            private readonly MemoryStream _jpeg = new MemoryStream(1 << 20);
            private readonly ImageAttributes _attributes = new ImageAttributes();
            private IntPtr _recordBuffer;
            private Bitmap _recordBitmap;
            private Graphics _recordGraphics;
            private IntPtr _staging;
            private long _stagingCapacity;
            private int _stagingWidth;
            private int _stagingHeight;
            private Bitmap _stagingBitmap;
            private int _lastSourceWidth = -1;
            private int _lastSourceHeight = -1;
            private Rectangle _destination;
            private int _lastDecoded = int.MinValue;
            private bool _hasJpeg;

            public FrameGrabber(FrameDecoder decoder, int maxWidth, int maxHeight, int quality)
            {
                _decoder = decoder;
                _maxWidth = maxWidth;
                _maxHeight = maxHeight;
                if (_jpegCodec == null) _jpegCodec = FindCodec(ImageFormat.Jpeg.Guid);
                if (_jpegCodec == null) throw new InvalidOperationException("Không tìm thấy bộ mã hóa JPEG của hệ thống");
                _encoderParameters = new EncoderParameters(1);
                _encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                _attributes.SetWrapMode(WrapMode.TileFlipXY);
            }

            public int Width { get; private set; }
            public int Height { get; private set; }
            public byte[] JpegBuffer => _jpeg.GetBuffer();
            public int JpegLength => (int)_jpeg.Length;

            public bool Capture()
            {
                int decoded = ReadFramesDecoded();
                if (_hasJpeg && decoded != int.MinValue && decoded == _lastDecoded) return true;
                if (!CopyFromDecoder(out bool scaled, out int sourceWidth, out int sourceHeight)) return _hasJpeg;
                _lastDecoded = decoded;
                if (scaled) DrawScaled(sourceWidth, sourceHeight);
                _jpeg.SetLength(0);
                _jpeg.Position = 0;
                _recordBitmap.Save(_jpeg, _jpegCodec, _encoderParameters);
                _hasJpeg = _jpeg.Length > 0;
                return _hasJpeg;
            }

            private int ReadFramesDecoded()
            {
                try { return _decoder.FramesDecoded; }
                catch { return int.MinValue; }
            }

            private unsafe bool CopyFromDecoder(out bool scaled, out int sourceWidth, out int sourceHeight)
            {
                scaled = false;
                sourceWidth = 0;
                sourceHeight = 0;
                object syncRoot;
                try { syncRoot = _decoder.SyncRoot; }
                catch { return false; }
                if (syncRoot == null) return false;
                lock (syncRoot)
                {
                    int w, h, stride;
                    IntPtr bits, hbitmap;
                    try
                    {
                        w = _decoder.Width;
                        h = _decoder.Height;
                        stride = _decoder.Stride;
                        bits = _decoder.Bits;
                        hbitmap = _decoder.HBitmap;
                    }
                    catch
                    {
                        return false;
                    }
                    if (w <= 0 || h <= 0 || bits == IntPtr.Zero || stride < w * 4) return false;
                    if (hbitmap != IntPtr.Zero && !DibMatches(hbitmap, bits, w, h)) return false;
                    if (_recordBitmap == null) InitializeRecording(w, h);
                    sourceWidth = w;
                    sourceHeight = h;
                    byte* source = (byte*)bits;
                    if (w >= Width && h >= Height && w - Width <= 1 && h - Height <= 1)
                    {
                        long rowBytes = (long)Width * 4;
                        byte* target = (byte*)_recordBuffer;
                        if (stride == rowBytes)
                        {
                            long total = rowBytes * Height;
                            Buffer.MemoryCopy(source, target, total, total);
                        }
                        else
                        {
                            for (int y = 0; y < Height; y++) Buffer.MemoryCopy(source + (long)y * stride, target + y * rowBytes, rowBytes, rowBytes);
                        }
                        _lastSourceWidth = -1;
                        _lastSourceHeight = -1;
                        return true;
                    }
                    EnsureStaging(w, h);
                    long stagingRow = (long)w * 4;
                    byte* staging = (byte*)_staging;
                    if (stride == stagingRow)
                    {
                        long total = stagingRow * h;
                        Buffer.MemoryCopy(source, staging, total, total);
                    }
                    else
                    {
                        for (int y = 0; y < h; y++) Buffer.MemoryCopy(source + (long)y * stride, staging + y * stagingRow, stagingRow, stagingRow);
                    }
                    scaled = true;
                    return true;
                }
            }

            private static bool DibMatches(IntPtr hbitmap, IntPtr bits, int width, int height)
            {
                if (FeatNative.GetObject(hbitmap, Marshal.SizeOf(typeof(FeatNative.GdiBitmap)), out var info) == 0) return false;
                if (info.Bits != IntPtr.Zero && info.Bits != bits) return false;
                return info.Width == width && Math.Abs(info.Height) == height;
            }

            private unsafe void InitializeRecording(int sourceWidth, int sourceHeight)
            {
                double scale = Math.Min(1.0, Math.Min((double)_maxWidth / sourceWidth, (double)_maxHeight / sourceHeight));
                int w = scale < 1.0 ? (int)(sourceWidth * scale) : sourceWidth;
                int h = scale < 1.0 ? (int)(sourceHeight * scale) : sourceHeight;
                Width = Math.Max(2, w & ~1);
                Height = Math.Max(2, h & ~1);
                long bytes = (long)Width * Height * 4;
                _recordBuffer = Marshal.AllocHGlobal(new IntPtr(bytes));
                byte* p = (byte*)_recordBuffer;
                for (long i = 0; i < bytes; i += 8) *(ulong*)(p + i) = 0;
                _recordBitmap = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppRgb, _recordBuffer);
            }

            private void EnsureStaging(int width, int height)
            {
                if (width == _stagingWidth && height == _stagingHeight && _stagingBitmap != null) return;
                _stagingBitmap?.Dispose();
                _stagingBitmap = null;
                long needed = (long)width * height * 4;
                if (needed > _stagingCapacity)
                {
                    if (_staging != IntPtr.Zero) Marshal.FreeHGlobal(_staging);
                    _staging = IntPtr.Zero;
                    _stagingCapacity = 0;
                    _staging = Marshal.AllocHGlobal(new IntPtr(needed));
                    _stagingCapacity = needed;
                }
                _stagingBitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, _staging);
                _stagingWidth = width;
                _stagingHeight = height;
            }

            private void DrawScaled(int sourceWidth, int sourceHeight)
            {
                if (_recordGraphics == null)
                {
                    _recordGraphics = Graphics.FromImage(_recordBitmap);
                    _recordGraphics.CompositingMode = CompositingMode.SourceCopy;
                    _recordGraphics.CompositingQuality = CompositingQuality.HighSpeed;
                    _recordGraphics.PixelOffsetMode = PixelOffsetMode.Half;
                    _recordGraphics.SmoothingMode = SmoothingMode.None;
                }
                if (sourceWidth != _lastSourceWidth || sourceHeight != _lastSourceHeight)
                {
                    _recordGraphics.Clear(Color.Black);
                    double scale = Math.Min((double)Width / sourceWidth, (double)Height / sourceHeight);
                    int dw = Math.Max(1, Math.Min(Width, (int)Math.Round(sourceWidth * scale)));
                    int dh = Math.Max(1, Math.Min(Height, (int)Math.Round(sourceHeight * scale)));
                    _destination = new Rectangle((Width - dw) / 2, (Height - dh) / 2, dw, dh);
                    _lastSourceWidth = sourceWidth;
                    _lastSourceHeight = sourceHeight;
                }
                bool downscale = sourceWidth > _destination.Width || sourceHeight > _destination.Height;
                _recordGraphics.InterpolationMode = downscale ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
                _recordGraphics.DrawImage(_stagingBitmap, _destination, 0, 0, sourceWidth, sourceHeight, GraphicsUnit.Pixel, _attributes);
            }

            public void Dispose()
            {
                _recordGraphics?.Dispose();
                _recordGraphics = null;
                _recordBitmap?.Dispose();
                _recordBitmap = null;
                _stagingBitmap?.Dispose();
                _stagingBitmap = null;
                if (_recordBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_recordBuffer);
                _recordBuffer = IntPtr.Zero;
                if (_staging != IntPtr.Zero) Marshal.FreeHGlobal(_staging);
                _staging = IntPtr.Zero;
                _stagingCapacity = 0;
                _attributes.Dispose();
                _encoderParameters.Dispose();
                _jpeg.Dispose();
            }

            private static ImageCodecInfo FindCodec(Guid format)
            {
                foreach (var codec in ImageCodecInfo.GetImageEncoders())
                {
                    if (codec.FormatID == format) return codec;
                }
                return null;
            }
        }
    }

    internal sealed class FeatAviWriter
    {
        public const int HeaderBytes = 224;
        public const int MoviFourCcOffset = 220;
        private const int RiffSizeOffset = 4;
        private const int HdrlSize = 192;
        private const int StrlSize = 116;
        private const int AvihMaxBytesPerSecOffset = 36;
        private const int AvihFlagsOffset = 44;
        private const int AvihTotalFramesOffset = 48;
        private const int AvihSuggestedBufferOffset = 60;
        private const int StrhLengthOffset = 140;
        private const int StrhSuggestedBufferOffset = 144;
        private const int MoviSizeOffset = 216;
        private const uint AvifHasIndex = 0x10;
        private const uint AvifIsInterleaved = 0x100;
        private const uint AviifKeyFrame = 0x10;
        private const int IndexEntryBytes = 16;

        private readonly Stream _stream;
        private readonly int _fps;
        private readonly byte[] _scratch = new byte[16];
        private byte[] _index = new byte[IndexEntryBytes * 4096];
        private int _indexLength;
        private int _maxChunk;
        private long _position;
        private bool _finished;

        public FeatAviWriter(Stream stream, int width, int height, int fps)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (!stream.CanSeek || !stream.CanWrite) throw new ArgumentException("Luồng ghi video phải hỗ trợ ghi và tua", nameof(stream));
            if (width <= 0 || height <= 0 || width > 32767 || height > 32767) throw new ArgumentOutOfRangeException(nameof(width));
            if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
            Width = width;
            Height = height;
            _fps = fps;
            _stream.Position = 0;
            _stream.SetLength(0);
            var header = BuildHeader(width, height, fps);
            _stream.Write(header, 0, header.Length);
            _position = HeaderBytes;
        }

        public int Width { get; }
        public int Height { get; }
        public int FrameCount { get; private set; }
        public long Length => _finished ? _position + 8 + _indexLength : _position;

        public bool WouldExceed(int nextFrameBytes, long limit)
        {
            long chunk = 8L + nextFrameBytes + (nextFrameBytes & 1);
            long finalSize = _position + chunk + 8 + (long)(FrameCount + 1) * IndexEntryBytes;
            return finalSize > limit;
        }

        public void WriteFrame(byte[] data, int offset, int count)
        {
            if (_finished) throw new InvalidOperationException("Tệp video đã được đóng");
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (count <= 0 || offset < 0 || offset + count > data.Length) throw new ArgumentOutOfRangeException(nameof(count));
            long chunkStart = _position;
            PutFourCc(_scratch, 0, "00dc");
            PutUInt32(_scratch, 4, (uint)count);
            _stream.Write(_scratch, 0, 8);
            _stream.Write(data, offset, count);
            if ((count & 1) != 0) _stream.WriteByte(0);
            _position += 8L + count + (count & 1);
            AppendIndex(chunkStart - MoviFourCcOffset, count);
            FrameCount++;
            if (count > _maxChunk) _maxChunk = count;
        }

        public void RefreshHeaders()
        {
            if (_finished) return;
            PatchHeaders(_position - 8, _position - MoviFourCcOffset);
            _stream.Position = _position;
            _stream.Flush();
        }

        public void Finish()
        {
            if (_finished) return;
            _stream.Position = _position;
            PutFourCc(_scratch, 0, "idx1");
            PutUInt32(_scratch, 4, (uint)_indexLength);
            _stream.Write(_scratch, 0, 8);
            if (_indexLength > 0) _stream.Write(_index, 0, _indexLength);
            long end = _position + 8 + _indexLength;
            PatchHeaders(end - 8, _position - MoviFourCcOffset);
            _stream.Position = end;
            _stream.SetLength(end);
            _stream.Flush();
            _finished = true;
        }

        private void AppendIndex(long offset, int size)
        {
            if (_indexLength + IndexEntryBytes > _index.Length) Array.Resize(ref _index, _index.Length * 2);
            PutFourCc(_index, _indexLength, "00dc");
            PutUInt32(_index, _indexLength + 4, AviifKeyFrame);
            PutUInt32(_index, _indexLength + 8, (uint)offset);
            PutUInt32(_index, _indexLength + 12, (uint)size);
            _indexLength += IndexEntryBytes;
        }

        public long Salvage(Stream target)
        {
            if (target == null || !target.CanSeek || !target.CanWrite) throw new ArgumentException("Luồng sửa tệp video phải hỗ trợ ghi và tua", nameof(target));
            long length = target.Length;
            int frames = 0;
            int maxChunk = 0;
            long end = HeaderBytes;
            for (int i = 0; i + IndexEntryBytes <= _indexLength; i += IndexEntryBytes)
            {
                long chunkStart = MoviFourCcOffset + (long)ReadUInt32(_index, i + 8);
                uint size = ReadUInt32(_index, i + 12);
                long chunkEnd = chunkStart + 8 + size + (size & 1);
                if (chunkStart != end || chunkEnd > length) break;
                end = chunkEnd;
                frames++;
                if (size > maxChunk) maxChunk = (int)size;
            }
            _finished = true;
            FrameCount = frames;
            _maxChunk = maxChunk;
            _position = end;
            _indexLength = frames * IndexEntryBytes;
            if (frames == 0 || length < HeaderBytes) return 0;
            target.SetLength(end);
            bool indexed;
            try
            {
                target.Position = end;
                PutFourCc(_scratch, 0, "idx1");
                PutUInt32(_scratch, 4, (uint)_indexLength);
                target.Write(_scratch, 0, 8);
                target.Write(_index, 0, _indexLength);
                target.Flush();
                indexed = true;
            }
            catch (IOException)
            {
                target.SetLength(end);
                indexed = false;
            }
            long total = indexed ? end + 8 + _indexLength : end;
            PatchHeaders(target, total - 8, end - MoviFourCcOffset);
            if (!indexed) WriteUInt32At(target, AvihFlagsOffset, AvifIsInterleaved);
            target.Flush();
            if (!indexed) _indexLength = 0;
            return total;
        }

        private void PatchHeaders(long riffSize, long moviSize) => PatchHeaders(_stream, riffSize, moviSize);

        private void PatchHeaders(Stream stream, long riffSize, long moviSize)
        {
            uint suggested = (uint)((_maxChunk + 8 + 1023) & ~1023);
            uint maxBytesPerSecond = (uint)Math.Min(uint.MaxValue, (long)_maxChunk * _fps);
            WriteUInt32At(stream, RiffSizeOffset, (uint)riffSize);
            WriteUInt32At(stream, AvihMaxBytesPerSecOffset, maxBytesPerSecond);
            WriteUInt32At(stream, AvihTotalFramesOffset, (uint)FrameCount);
            WriteUInt32At(stream, AvihSuggestedBufferOffset, suggested);
            WriteUInt32At(stream, StrhLengthOffset, (uint)FrameCount);
            WriteUInt32At(stream, StrhSuggestedBufferOffset, suggested);
            WriteUInt32At(stream, MoviSizeOffset, (uint)moviSize);
        }

        private void WriteUInt32At(Stream stream, long position, uint value)
        {
            stream.Position = position;
            PutUInt32(_scratch, 0, value);
            stream.Write(_scratch, 0, 4);
        }

        private static uint ReadUInt32(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
        }

        private static byte[] BuildHeader(int width, int height, int fps)
        {
            var h = new byte[HeaderBytes];
            PutFourCc(h, 0, "RIFF");
            PutFourCc(h, 8, "AVI ");
            PutFourCc(h, 12, "LIST");
            PutUInt32(h, 16, HdrlSize);
            PutFourCc(h, 20, "hdrl");
            PutFourCc(h, 24, "avih");
            PutUInt32(h, 28, 56);
            PutUInt32(h, 32, (uint)(1000000 / fps));
            PutUInt32(h, 44, AvifHasIndex | AvifIsInterleaved);
            PutUInt32(h, 56, 1);
            PutUInt32(h, 64, (uint)width);
            PutUInt32(h, 68, (uint)height);
            PutFourCc(h, 88, "LIST");
            PutUInt32(h, 92, StrlSize);
            PutFourCc(h, 96, "strl");
            PutFourCc(h, 100, "strh");
            PutUInt32(h, 104, 56);
            PutFourCc(h, 108, "vids");
            PutFourCc(h, 112, "MJPG");
            PutUInt32(h, 128, 1);
            PutUInt32(h, 132, (uint)fps);
            PutUInt32(h, 148, 0xFFFFFFFFu);
            PutUInt16(h, 160, (ushort)width);
            PutUInt16(h, 162, (ushort)height);
            PutFourCc(h, 164, "strf");
            PutUInt32(h, 168, 40);
            PutUInt32(h, 172, 40);
            PutUInt32(h, 176, (uint)width);
            PutUInt32(h, 180, (uint)height);
            PutUInt16(h, 184, 1);
            PutUInt16(h, 186, 24);
            PutFourCc(h, 188, "MJPG");
            PutUInt32(h, 192, (uint)((long)width * height * 3));
            PutFourCc(h, 212, "LIST");
            PutUInt32(h, 216, 4);
            PutFourCc(h, 220, "movi");
            return h;
        }

        private static void PutFourCc(byte[] buffer, int offset, string code)
        {
            for (int i = 0; i < 4; i++) buffer[offset + i] = (byte)code[i];
        }

        private static void PutUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void PutUInt16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
        }
    }
}
