using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    internal sealed class CapGdiCapturer : IScreenCapturer
    {
        private readonly Rectangle _bounds;
        private readonly CapturedFrame _frame = new CapturedFrame();
        private readonly int _sourceId = ScreenCapturerFactory.NextSourceId();
        private IntPtr _screenDc;
        private IntPtr _memoryDc;
        private IntPtr _dib;
        private IntPtr _bits;
        private IntPtr _previousBitmap;
        private int _desktopGeneration;
        private long _sequence;
        private bool _disposed;

        public CapGdiCapturer(Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentException("Vùng chụp màn hình không hợp lệ", nameof(bounds));
            _bounds = bounds;
            try
            {
                _dib = CapNative.CreateTopDownDib(bounds.Width, bounds.Height, out _bits);
                if (_dib == IntPtr.Zero) throw new OutOfMemoryException("Không tạo được bộ đệm chụp màn hình " + bounds.Width + "x" + bounds.Height);
                AcquireDcs();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public Rectangle Bounds => _bounds;

        public string Kind => "GDI";

        public CapturedFrame Capture(int timeoutMs)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CapGdiCapturer));
            if (_screenDc == IntPtr.Zero || _memoryDc == IntPtr.Zero || _desktopGeneration != DesktopSwitcher.ThreadGeneration) AcquireDcs();
            if (!Blit())
            {
                AcquireDcs();
                if (!Blit())
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException("Không chụp được màn hình bằng GDI (mã lỗi " + error + ")");
                }
            }
            _frame.Width = _bounds.Width;
            _frame.Height = _bounds.Height;
            _frame.Stride = _bounds.Width * 4;
            _frame.Data = _bits;
            _frame.Dirty = null;
            _frame.SourceId = _sourceId;
            _frame.Sequence = ++_sequence;
            return _frame;
        }

        private bool Blit()
        {
            if (_screenDc == IntPtr.Zero || _memoryDc == IntPtr.Zero) return false;
            bool ok = CapNative.BitBlt(_memoryDc, 0, 0, _bounds.Width, _bounds.Height, _screenDc, _bounds.X, _bounds.Y, CapNative.SrcCopy);
            CapNative.GdiFlush();
            return ok;
        }

        private void AcquireDcs()
        {
            ReleaseDcs();
            _desktopGeneration = DesktopSwitcher.ThreadGeneration;
            _screenDc = CapNative.GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero) throw new InvalidOperationException("Không lấy được ngữ cảnh vẽ của màn hình");
            _memoryDc = CapNative.CreateCompatibleDC(_screenDc);
            if (_memoryDc == IntPtr.Zero)
            {
                ReleaseDcs();
                throw new InvalidOperationException("Không tạo được ngữ cảnh vẽ trong bộ nhớ");
            }
            _previousBitmap = CapNative.SelectObject(_memoryDc, _dib);
        }

        private void ReleaseDcs()
        {
            if (_memoryDc != IntPtr.Zero)
            {
                if (_previousBitmap != IntPtr.Zero) CapNative.SelectObject(_memoryDc, _previousBitmap);
                CapNative.DeleteDC(_memoryDc);
                _memoryDc = IntPtr.Zero;
            }
            _previousBitmap = IntPtr.Zero;
            if (_screenDc != IntPtr.Zero)
            {
                CapNative.ReleaseDC(IntPtr.Zero, _screenDc);
                _screenDc = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                ReleaseDcs();
                if (_dib != IntPtr.Zero) CapNative.DeleteObject(_dib);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi giải phóng bộ chụp GDI", ex);
            }
            _dib = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _frame.Data = IntPtr.Zero;
        }
    }
}
