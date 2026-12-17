using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    public static unsafe partial class CodecSelfTest
    {
        private static class CursorTestNative
        {
            public const int GdiObjects = 0;

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr CreateCursor(IntPtr instance, int hotX, int hotY, int width, int height, byte[] andPlane, byte[] xorPlane);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool DestroyCursor(IntPtr cursor);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr CreateIconIndirect(ref CapNative.IconInfo info);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool DestroyIcon(IntPtr icon);

            [DllImport("gdi32.dll")]
            public static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitCount, byte[] bits);

            [DllImport("user32.dll")]
            public static extern int GetGuiResources(IntPtr process, int flags);

            [DllImport("kernel32.dll")]
            public static extern IntPtr GetCurrentProcess();
        }

        private static void SetMonoBit(byte[] plane, int rowBytes, int x, int y, bool on)
        {
            int index = y * rowBytes + (x >> 3);
            byte mask = (byte)(0x80 >> (x & 7));
            if (on) plane[index] |= mask;
            else plane[index] &= (byte)~mask;
        }

        private static IntPtr MakeMonochromeCursor()
        {
            const int size = 32;
            const int rowBytes = 4;
            var andPlane = new byte[size * rowBytes];
            var xorPlane = new byte[size * rowBytes];
            for (int i = 0; i < andPlane.Length; i++) andPlane[i] = 0xFF;
            for (int y = 4; y < 28; y++) SetMonoBit(xorPlane, rowBytes, 15, y, true);
            SetMonoBit(andPlane, rowBytes, 3, 3, false);
            SetMonoBit(andPlane, rowBytes, 5, 3, false);
            SetMonoBit(xorPlane, rowBytes, 5, 3, true);
            IntPtr instance = Marshal.GetHINSTANCE(typeof(CodecSelfTest).Module);
            return CursorTestNative.CreateCursor(instance, 15, 16, size, size, andPlane, xorPlane);
        }

        private static IntPtr MakeColorCursor(int size, int hotX, int hotY, uint salt)
        {
            IntPtr color = CapNative.CreateTopDownDib(size, size, out IntPtr bits);
            IntPtr mask = CursorTestNative.CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]);
            try
            {
                if (color == IntPtr.Zero || mask == IntPtr.Zero) return IntPtr.Zero;
                uint* p = (uint*)bits;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        uint alpha = (uint)(x * 255 / (size - 1));
                        p[y * size + x] = (alpha << 24) | ((200u ^ (salt & 7u)) << 16) | (100u << 8) | 50u;
                    }
                }
                var info = new CapNative.IconInfo { IsIcon = 0, HotspotX = hotX, HotspotY = hotY, MaskBitmap = mask, ColorBitmap = color };
                return CursorTestNative.CreateIconIndirect(ref info);
            }
            finally
            {
                if (color != IntPtr.Zero) CapNative.DeleteObject(color);
                if (mask != IntPtr.Zero) CapNative.DeleteObject(mask);
            }
        }

        private static uint ShapePixel(CursorShapeMsg shape, int x, int y)
        {
            int i = (y * shape.Width + x) * 4;
            return (uint)(shape.Bgra[i] | (shape.Bgra[i + 1] << 8) | (shape.Bgra[i + 2] << 16) | (shape.Bgra[i + 3] << 24));
        }

        private static void CheckMonochromeShape(CursorShapeMsg shape, List<string> problems)
        {
            if (shape == null)
            {
                problems.Add("không trích được con trỏ đơn sắc");
                return;
            }
            if (shape.Width != 32 || shape.Height != 32 || shape.HotX != 15 || shape.HotY != 16) problems.Add("con trỏ đơn sắc sai kích thước/điểm nóng " + shape.Width + "x" + shape.Height + " (" + shape.HotX + ", " + shape.HotY + ")");
            if (ShapePixel(shape, 15, 10) != 0xFF000000u) problems.Add("điểm đảo màu (XOR) không thành đen đặc: " + ShapePixel(shape, 15, 10).ToString("X8"));
            if (ShapePixel(shape, 14, 10) != 0xFFFFFFFFu || ShapePixel(shape, 16, 10) != 0xFFFFFFFFu) problems.Add("thiếu viền trắng quanh nét đảo màu");
            if (ShapePixel(shape, 3, 3) != 0xFF000000u) problems.Add("điểm đen đặc sai: " + ShapePixel(shape, 3, 3).ToString("X8"));
            if (ShapePixel(shape, 5, 3) != 0xFFFFFFFFu) problems.Add("điểm trắng đặc sai: " + ShapePixel(shape, 5, 3).ToString("X8"));
            if ((ShapePixel(shape, 0, 0) >> 24) != 0 || (ShapePixel(shape, 28, 30) >> 24) != 0) problems.Add("vùng trong suốt bị phủ màu");
        }

        private static void CheckColorShape(CursorShapeMsg shape, int size, uint salt, List<string> problems)
        {
            if (shape == null)
            {
                problems.Add("không trích được con trỏ màu " + size + "px");
                return;
            }
            int expectedRed = (int)(200u ^ (salt & 7u));
            int worstAlpha = 0;
            int worstColor = 0;
            for (int x = 0; x < shape.Width; x++)
            {
                uint px = ShapePixel(shape, x, shape.Height / 2);
                int expectedAlpha = x * 255 / (shape.Width - 1);
                worstAlpha = Math.Max(worstAlpha, Math.Abs((int)(px >> 24) - expectedAlpha));
                if (expectedAlpha >= 96)
                {
                    worstColor = Math.Max(worstColor, Math.Abs((int)((px >> 16) & 0xFF) - expectedRed));
                    worstColor = Math.Max(worstColor, Math.Abs((int)((px >> 8) & 0xFF) - 100));
                    worstColor = Math.Max(worstColor, Math.Abs((int)(px & 0xFF) - 50));
                }
            }
            if (worstAlpha > 3 || worstColor > 4) problems.Add("con trỏ màu " + size + "px lệch alpha " + worstAlpha + ", lệch màu " + worstColor);
        }

        private static void TestCursorShapes(List<string> lines)
        {
            var problems = new List<string>();
            var cursors = new List<IntPtr>();
            IntPtr mono = MakeMonochromeCursor();
            IntPtr color48 = MakeColorCursor(48, 5, 7, 0);
            IntPtr color48Twin = MakeColorCursor(48, 5, 7, 0);
            IntPtr color256 = MakeColorCursor(256, 200, 3, 1);
            IntPtr color320 = MakeColorCursor(320, 160, 80, 2);
            cursors.Add(color48);
            cursors.Add(color48Twin);
            cursors.Add(color256);
            cursors.Add(color320);
            int gdiBefore = 0;
            int gdiAfter = 0;
            int distinctIds = 0;
            int maxCache = 0;
            try
            {
                if (mono == IntPtr.Zero || color48 == IntPtr.Zero || color48Twin == IntPtr.Zero || color256 == IntPtr.Zero || color320 == IntPtr.Zero)
                {
                    lines.Add("FAIL hình con trỏ tổng hợp: không tạo được con trỏ thử (mã lỗi " + Marshal.GetLastWin32Error() + ")");
                    return;
                }
                CheckMonochromeShape(CursorTracker.ExtractShape(mono), problems);
                var shape48 = CursorTracker.ExtractShape(color48);
                CheckColorShape(shape48, 48, 0, problems);
                if (shape48 != null && (shape48.HotX != 5 || shape48.HotY != 7)) problems.Add("điểm nóng con trỏ màu sai");
                var shape256 = CursorTracker.ExtractShape(color256);
                CheckColorShape(shape256, 256, 1, problems);
                if (shape256 != null && (shape256.Width != 256 || shape256.Height != 256 || shape256.HotX != 200)) problems.Add("con trỏ 256px sai kích thước");
                var shape320 = CursorTracker.ExtractShape(color320);
                if (shape320 == null || shape320.Width != 256 || shape320.Height != 256 || shape320.HotX != 128 || shape320.HotY != 64)
                    problems.Add("con trỏ 320px không được thu về 256px đúng điểm nóng");
                IntPtr process = CursorTestNative.GetCurrentProcess();
                gdiBefore = CursorTestNative.GetGuiResources(process, CursorTestNative.GdiObjects);
                for (int i = 0; i < 150; i++)
                {
                    CursorTracker.ExtractShape(mono);
                    CursorTracker.ExtractShape(color48);
                }
                gdiAfter = CursorTestNative.GetGuiResources(process, CursorTestNative.GdiObjects);
                if (gdiAfter - gdiBefore > 4) problems.Add("rò rỉ đối tượng GDI: " + gdiBefore + " → " + gdiAfter);
                using (var tracker = new CursorTracker())
                {
                    int first = tracker.ResolveShape(color48, out CursorShapeMsg firstShape);
                    int twin = tracker.ResolveShape(color48Twin, out CursorShapeMsg twinShape);
                    int repeat = tracker.ResolveShape(color48, out CursorShapeMsg repeatShape);
                    if (firstShape == null || first <= 0) problems.Add("lần đầu không gửi hình");
                    if (twin != first || twinShape != null) problems.Add("con trỏ khác handle nhưng cùng hình bị gửi lại");
                    if (repeat != first || repeatShape != null) problems.Add("con trỏ đã biết bị gửi lại");
                    var ids = new HashSet<int>();
                    for (int i = 0; i < 40; i++)
                    {
                        IntPtr extra = MakeColorCursor(32, i % 32, i / 32, (uint)i);
                        if (extra == IntPtr.Zero) continue;
                        cursors.Add(extra);
                        int id = tracker.ResolveShape(extra, out CursorShapeMsg extraShape);
                        if (extraShape == null || extraShape.ShapeId != id) problems.Add("con trỏ mới #" + i + " không gửi hình");
                        ids.Add(id);
                        maxCache = Math.Max(maxCache, tracker.CachedShapeCount);
                    }
                    distinctIds = ids.Count;
                    if (maxCache > 32) problems.Add("bộ nhớ đệm hình con trỏ vượt 32 mục (" + maxCache + ")");
                    tracker.ResendShape();
                    tracker.Poll(new System.Drawing.Rectangle(0, 0, 100, 100), 100, 100, out CursorPosMsg _, out CursorShapeMsg _);
                    int afterResend = tracker.ResolveShape(color48, out CursorShapeMsg resent);
                    if (resent == null || afterResend == first) problems.Add("ResendShape không làm gửi lại hình");
                }
            }
            finally
            {
                if (mono != IntPtr.Zero) CursorTestNative.DestroyCursor(mono);
                foreach (var c in cursors)
                {
                    if (c != IntPtr.Zero) CursorTestNative.DestroyIcon(c);
                }
            }
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " hình con trỏ tổng hợp: I-beam đơn sắc XOR → đen viền trắng, alpha 48/256px chính xác, 320px thu về 256px, GDI " + gdiBefore + " → " + gdiAfter
                      + " sau 300 lần trích, trùng hình không gửi lại, " + distinctIds + " hình mới với bộ đệm tối đa " + maxCache + " mục"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }
    }
}
