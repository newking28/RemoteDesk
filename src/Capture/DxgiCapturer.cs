using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    internal sealed unsafe class CapDxgiCapturer : IScreenCapturer
    {
        private const int MaxDirtyRects = 128;
        private const int MoveRectBytes = 24;
        private const int DirtyRectBytes = 16;
        private const int InitialFrameGraceMs = 100;

        private readonly Rectangle _bounds;
        private readonly int _width;
        private readonly int _height;
        private readonly int _sourceId = ScreenCapturerFactory.NextSourceId();
        private readonly CapturedFrame _frame = new CapturedFrame();
        private readonly Rectangle[][] _dirtyPool = new Rectangle[MaxDirtyRects + 1][];
        private Rectangle[] _rects = new Rectangle[64];
        private int _rectCount;
        private IntPtr _device;
        private IntPtr _context;
        private IntPtr _output1;
        private IntPtr _duplication;
        private IntPtr _staging;
        private IntPtr _buffer;
        private IntPtr _metadata;
        private int _metadataSize;
        private bool _needFull = true;
        private long _needFullSinceMs;
        private long _sequence;
        private bool _disposed;

        private CapDxgiCapturer(Rectangle bounds)
        {
            _bounds = bounds;
            _width = bounds.Width;
            _height = bounds.Height;
        }

        public Rectangle Bounds => _bounds;

        public string Kind => "DXGI";

        public bool InitialFrameFromGdi { get; private set; }

        public long FramesFromDuplication { get; private set; }

        public double LastProcessingMs { get; private set; }

        public int Format { get; private set; }

        public static CapDxgiCapturer TryCreate(Rectangle bounds, out string error)
        {
            error = null;
            long requestedMs = Clock.NowMs;
            var capturer = new CapDxgiCapturer(bounds);
            try
            {
                capturer.Initialize();
                capturer._needFullSinceMs = requestedMs;
                return capturer;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                capturer.Dispose();
                return null;
            }
        }

        private void Initialize()
        {
            IntPtr factory = IntPtr.Zero;
            IntPtr adapter = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;
            try
            {
                Guid iid = CapNative.IidDxgiFactory1;
                int hr;
                try
                {
                    hr = CapNative.CreateDXGIFactory1(ref iid, out factory);
                }
                catch (DllNotFoundException)
                {
                    throw new NotSupportedException("Hệ điều hành không có DXGI");
                }
                catch (EntryPointNotFoundException)
                {
                    throw new NotSupportedException("Hệ điều hành không hỗ trợ DXGI 1.1");
                }
                Check(hr, "CreateDXGIFactory1");
                if (!FindOutput(factory, out adapter, out output))
                    throw new InvalidOperationException("Không tìm thấy màn hình DXGI khớp với vùng " + ScreenCapturerFactory.Describe(_bounds) + " (hoặc màn hình đang xoay)");
                try
                {
                    hr = CapNative.D3D11CreateDevice(adapter, CapNative.D3DDriverTypeUnknown, IntPtr.Zero, CapNative.D3D11CreateDeviceBgraSupport, IntPtr.Zero, 0, CapNative.D3D11SdkVersion, out _device, out _, out _context);
                }
                catch (DllNotFoundException)
                {
                    throw new NotSupportedException("Hệ điều hành không có Direct3D 11");
                }
                Check(hr, "D3D11CreateDevice");
                Check(CapNative.QueryInterface(output, CapNative.IidDxgiOutput1, out _output1), "QueryInterface(IDXGIOutput1)");
                CreateDuplication();
                CreateStaging();
                long bytes = (long)_width * _height * 4;
                _buffer = Marshal.AllocHGlobal(new IntPtr(bytes));
                ZeroMemory((byte*)_buffer, bytes);
                EnsureMetadata(4096);
            }
            finally
            {
                CapNative.Release(ref output);
                CapNative.Release(ref adapter);
                CapNative.Release(ref factory);
            }
        }

        private bool FindOutput(IntPtr factory, out IntPtr adapter, out IntPtr output)
        {
            adapter = IntPtr.Zero;
            output = IntPtr.Zero;
            for (uint a = 0; a < 64; a++)
            {
                int hr = CapNative.FactoryEnumAdapters1(factory, a, out IntPtr candidateAdapter);
                if (hr == CapNative.DxgiErrorNotFound || hr < 0) break;
                for (uint o = 0; o < 64; o++)
                {
                    hr = CapNative.AdapterEnumOutputs(candidateAdapter, o, out IntPtr candidateOutput);
                    if (hr < 0) break;
                    CapNative.DxgiOutputDesc desc;
                    hr = CapNative.OutputGetDesc(candidateOutput, &desc);
                    var r = desc.DesktopCoordinates;
                    bool rotationOk = desc.Rotation == CapNative.DxgiRotationIdentity || desc.Rotation == CapNative.DxgiRotationUnspecified;
                    if (hr >= 0 && desc.AttachedToDesktop != 0 && rotationOk && r.Left == _bounds.X && r.Top == _bounds.Y && r.Right - r.Left == _bounds.Width && r.Bottom - r.Top == _bounds.Height)
                    {
                        adapter = candidateAdapter;
                        output = candidateOutput;
                        return true;
                    }
                    CapNative.Release(ref candidateOutput);
                }
                CapNative.Release(ref candidateAdapter);
            }
            return false;
        }

        private static bool IsCopyableFormat(int format) =>
            format == CapNative.DxgiFormatB8G8R8A8Unorm || format == CapNative.DxgiFormatB8G8R8A8UnormSrgb || format == CapNative.DxgiFormatUnknown;

        private static int DuplicationFormat(IntPtr duplication)
        {
            CapNative.DxgiOutduplDesc desc;
            CapNative.DuplicationGetDesc(duplication, &desc);
            return desc.Format;
        }

        private bool TryDuplicateOutput1(out IntPtr duplication)
        {
            duplication = IntPtr.Zero;
            if (CapNative.QueryInterface(_output1, CapNative.IidDxgiOutput5, out IntPtr output5) < 0) return false;
            try
            {
                int format = CapNative.DxgiFormatB8G8R8A8Unorm;
                if (CapNative.Output5DuplicateOutput1(output5, _device, 0, 1, &format, out duplication) < 0) return false;
                if (IsCopyableFormat(DuplicationFormat(duplication))) return true;
                CapNative.Release(ref duplication);
                return false;
            }
            finally
            {
                CapNative.Release(ref output5);
            }
        }

        private void CreateDuplication()
        {
            CapNative.Release(ref _duplication);
            int hr = CapNative.Output1DuplicateOutput(_output1, _device, out IntPtr duplication);
            if (hr >= 0 && !IsCopyableFormat(DuplicationFormat(duplication)))
            {
                CapNative.Release(ref duplication);
                hr = CapNative.DxgiErrorUnsupported;
            }
            if (hr == CapNative.DxgiErrorUnsupported && TryDuplicateOutput1(out IntPtr duplication1))
            {
                hr = 0;
                duplication = duplication1;
            }
            Check(hr, "DuplicateOutput");
            _duplication = duplication;
            CapNative.DxgiOutduplDesc desc;
            CapNative.DuplicationGetDesc(_duplication, &desc);
            Format = desc.Format;
            if (desc.Rotation != CapNative.DxgiRotationIdentity && desc.Rotation != CapNative.DxgiRotationUnspecified)
            {
                CapNative.Release(ref _duplication);
                throw new InvalidOperationException("Màn hình đang xoay, không dùng được DXGI");
            }
            if (desc.Width != (uint)_width || desc.Height != (uint)_height)
            {
                CapNative.Release(ref _duplication);
                throw new InvalidOperationException("Kích thước màn hình DXGI " + desc.Width + "x" + desc.Height + " khác vùng chụp " + _width + "x" + _height);
            }
            _needFull = true;
            _needFullSinceMs = Clock.NowMs;
        }

        private void CreateStaging()
        {
            var desc = new CapNative.D3D11Texture2DDesc
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = CapNative.DxgiFormatB8G8R8A8Unorm,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = CapNative.D3D11UsageStaging,
                BindFlags = 0,
                CpuAccessFlags = CapNative.D3D11CpuAccessRead,
                MiscFlags = 0
            };
            Check(CapNative.DeviceCreateTexture2D(_device, &desc, out _staging), "CreateTexture2D");
        }

        public CapturedFrame Capture(int timeoutMs)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CapDxgiCapturer));
            long deadline = Clock.NowMs + Math.Max(0, Math.Min(timeoutMs, 5000));
            bool recreated = false;
            while (true)
            {
                if (_duplication == IntPtr.Zero) CreateDuplication();
                uint wait = (uint)Math.Max(0, deadline - Clock.NowMs);
                CapNative.DxgiOutduplFrameInfo info;
                IntPtr resource = IntPtr.Zero;
                int hr = CapNative.DuplicationAcquireNextFrame(_duplication, wait, &info, &resource);
                if (hr == CapNative.DxgiErrorWaitTimeout) return NoNewFrame();
                if (hr == CapNative.DxgiErrorAccessLost || hr == CapNative.DxgiErrorInvalidCall)
                {
                    CapNative.Release(ref resource);
                    CapNative.Release(ref _duplication);
                    if (recreated) throw new InvalidOperationException("Mất quyền truy cập màn hình qua DXGI (màn hình bảo mật hoặc đổi chế độ hiển thị, mã " + CapNative.HResultText(hr) + ")");
                    CreateDuplication();
                    recreated = true;
                    continue;
                }
                if (hr < 0)
                {
                    CapNative.Release(ref resource);
                    throw new InvalidOperationException("Lỗi DXGI AcquireNextFrame " + CapNative.HResultText(hr));
                }
                bool imageUpdated = info.AccumulatedFrames > 0 && resource != IntPtr.Zero;
                try
                {
                    if (imageUpdated) return ProcessFrame(ref info, resource);
                    if (!_needFull) return null;
                }
                finally
                {
                    CapNative.Release(ref resource);
                    if (_duplication != IntPtr.Zero) CapNative.DuplicationReleaseFrame(_duplication);
                }
                if (Clock.NowMs >= deadline) return NoNewFrame();
            }
        }

        private CapturedFrame NoNewFrame()
        {
            if (_needFull && Clock.NowMs - _needFullSinceMs >= InitialFrameGraceMs) return CaptureInitialWithGdi();
            return null;
        }

        private CapturedFrame ProcessFrame(ref CapNative.DxgiOutduplFrameInfo info, IntPtr resource)
        {
            long started = Stopwatch.GetTimestamp();
            bool full = _needFull;
            bool hasRects = false;
            if (!full)
            {
                if (info.TotalMetadataBufferSize == 0) full = true;
                else hasRects = ReadMetadata((int)info.TotalMetadataBufferSize);
                if (!hasRects) full = true;
            }
            Check(CapNative.QueryInterface(resource, CapNative.IidD3D11Texture2D, out IntPtr texture), "QueryInterface(ID3D11Texture2D)");
            try
            {
                CapNative.ContextCopyResource(_context, _staging, texture);
            }
            finally
            {
                CapNative.Release(ref texture);
            }
            CapNative.D3D11MappedSubresource mapped;
            Check(CapNative.ContextMap(_context, _staging, 0, CapNative.D3D11MapRead, 0, &mapped), "Map");
            try
            {
                byte* source = (byte*)mapped.Data;
                int pitch = (int)mapped.RowPitch;
                if (source == null || pitch < _width * 4) throw new InvalidOperationException("Bộ đệm DXGI không hợp lệ");
                if (full) CopyAll(source, pitch);
                else CopyRects(source, pitch);
            }
            finally
            {
                CapNative.ContextUnmap(_context, _staging, 0);
            }
            _needFull = false;
            FramesFromDuplication++;
            LastProcessingMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            return Publish(full ? null : DirtyArray());
        }

        private CapturedFrame CaptureInitialWithGdi()
        {
            using (var gdi = new CapGdiCapturer(_bounds))
            {
                var shot = gdi.Capture(0);
                byte* source = (byte*)shot.Data;
                byte* target = (byte*)_buffer;
                int rowBytes = _width * 4;
                for (int y = 0; y < _height; y++)
                {
                    Buffer.MemoryCopy(source + (long)y * shot.Stride, target + (long)y * rowBytes, rowBytes, rowBytes);
                }
            }
            _needFull = false;
            InitialFrameFromGdi = true;
            return Publish(null);
        }

        private CapturedFrame Publish(Rectangle[] dirty)
        {
            _frame.Width = _width;
            _frame.Height = _height;
            _frame.Stride = _width * 4;
            _frame.Data = _buffer;
            _frame.Dirty = dirty;
            _frame.SourceId = _sourceId;
            _frame.Sequence = ++_sequence;
            return _frame;
        }

        private void CopyAll(byte* source, int pitch)
        {
            int rowBytes = _width * 4;
            byte* target = (byte*)_buffer;
            if (pitch == rowBytes)
            {
                long total = (long)rowBytes * _height;
                Buffer.MemoryCopy(source, target, total, total);
                return;
            }
            for (int y = 0; y < _height; y++)
            {
                Buffer.MemoryCopy(source + (long)y * pitch, target + (long)y * rowBytes, rowBytes, rowBytes);
            }
        }

        private void CopyRects(byte* source, int pitch)
        {
            int rowBytes = _width * 4;
            byte* target = (byte*)_buffer;
            long area = 0;
            for (int i = 0; i < _rectCount; i++) area += (long)_rects[i].Width * _rects[i].Height;
            if (area * 10 >= (long)_width * _height * 7)
            {
                CopyAll(source, pitch);
                return;
            }
            for (int i = 0; i < _rectCount; i++)
            {
                Rectangle r = _rects[i];
                int bytes = r.Width * 4;
                for (int y = r.Top; y < r.Bottom; y++)
                {
                    Buffer.MemoryCopy(source + (long)y * pitch + r.X * 4, target + (long)y * rowBytes + r.X * 4, bytes, bytes);
                }
            }
        }

        private bool ReadMetadata(int totalSize)
        {
            EnsureMetadata(totalSize);
            for (int round = 0; round < 4; round++)
            {
                uint moveRequired = 0;
                int hr = CapNative.DuplicationGetFrameMoveRects(_duplication, (uint)_metadataSize, (void*)_metadata, &moveRequired);
                if (hr == CapNative.DxgiErrorMoreData)
                {
                    EnsureMetadata((int)moveRequired + totalSize);
                    continue;
                }
                if (hr < 0) return false;
                int moveBytes = (int)moveRequired;
                if (moveBytes < 0 || moveBytes > _metadataSize) return false;
                uint dirtyRequired = 0;
                hr = CapNative.DuplicationGetFrameDirtyRects(_duplication, (uint)(_metadataSize - moveBytes), (byte*)_metadata + moveBytes, &dirtyRequired);
                if (hr == CapNative.DxgiErrorMoreData)
                {
                    EnsureMetadata(moveBytes + (int)dirtyRequired);
                    continue;
                }
                if (hr < 0) return false;
                int dirtyBytes = (int)dirtyRequired;
                if (dirtyBytes < 0 || moveBytes + dirtyBytes > _metadataSize) return false;
                _rectCount = 0;
                var moves = (CapNative.DxgiOutduplMoveRect*)_metadata;
                int moveCount = moveBytes / MoveRectBytes;
                for (int i = 0; i < moveCount; i++) AddRect(moves[i].Destination);
                var dirty = (CapNative.Rect*)((byte*)_metadata + moveBytes);
                int dirtyCount = dirtyBytes / DirtyRectBytes;
                for (int i = 0; i < dirtyCount; i++) AddRect(dirty[i]);
                return _rectCount > 0;
            }
            return false;
        }

        private void AddRect(CapNative.Rect r)
        {
            int left = Math.Max(0, r.Left);
            int top = Math.Max(0, r.Top);
            int right = Math.Min(_width, r.Right);
            int bottom = Math.Min(_height, r.Bottom);
            if (right <= left || bottom <= top) return;
            if (_rectCount == _rects.Length) Array.Resize(ref _rects, _rects.Length * 2);
            _rects[_rectCount++] = new Rectangle(left, top, right - left, bottom - top);
        }

        private Rectangle[] DirtyArray()
        {
            if (_rectCount <= 0 || _rectCount > MaxDirtyRects) return null;
            Rectangle[] array = _dirtyPool[_rectCount];
            if (array == null)
            {
                array = new Rectangle[_rectCount];
                _dirtyPool[_rectCount] = array;
            }
            Array.Copy(_rects, array, _rectCount);
            return array;
        }

        private void EnsureMetadata(int size)
        {
            if (size <= _metadataSize) return;
            int newSize = Math.Max(size, Math.Max(4096, _metadataSize * 2));
            if (_metadata != IntPtr.Zero) Marshal.FreeHGlobal(_metadata);
            _metadata = IntPtr.Zero;
            _metadataSize = 0;
            _metadata = Marshal.AllocHGlobal(newSize);
            _metadataSize = newSize;
        }

        private static void ZeroMemory(byte* p, long count)
        {
            long i = 0;
            for (; i + 8 <= count; i += 8) *(ulong*)(p + i) = 0;
            for (; i < count; i++) p[i] = 0;
        }

        private static void Check(int hr, string what)
        {
            if (hr < 0) throw new InvalidOperationException("Lỗi DXGI/Direct3D khi gọi " + what + " (" + CapNative.HResultText(hr) + ")");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                CapNative.Release(ref _staging);
                CapNative.Release(ref _duplication);
                CapNative.Release(ref _output1);
                CapNative.Release(ref _context);
                CapNative.Release(ref _device);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi giải phóng bộ chụp DXGI", ex);
            }
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
            if (_metadata != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_metadata);
                _metadata = IntPtr.Zero;
                _metadataSize = 0;
            }
            _frame.Data = IntPtr.Zero;
        }
    }
}
