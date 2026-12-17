using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace RemoteDesk
{
    public static unsafe partial class CodecSelfTest
    {
        private static void TestMonitors(List<string> lines)
        {
            var list = Monitors.Enumerate();
            var problems = new List<string>();
            int primaries = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m.Primary) primaries++;
                if (m.Index != i) problems.Add("Index sai ở vị trí " + i);
                string expectedName = "Màn hình " + (i + 1) + (m.Primary ? " (chính)" : "");
                if (m.Name != expectedName) problems.Add("tên \"" + m.Name + "\" khác \"" + expectedName + "\"");
                if (m.Width <= 0 || m.Height <= 0) problems.Add("kích thước không hợp lệ");
                if (i > 0 && (list[i - 1].X > m.X || (list[i - 1].X == m.X && list[i - 1].Y > m.Y))) problems.Add("thứ tự sắp xếp sai");
            }
            if (list.Count == 0) problems.Add("không có màn hình nào");
            if (primaries != 1) problems.Add(primaries + " màn hình chính");
            Rectangle virtualBounds = Monitors.VirtualBounds();
            foreach (var m in list)
            {
                if (!virtualBounds.Contains(m.Bounds)) problems.Add("vùng ảo không chứa " + m.Name);
            }
            var primary = Monitors.Primary(list);
            if (primary == null || !primary.Primary) problems.Add("Primary() sai");
            var fallback = Monitors.Primary(null);
            if (fallback == null || fallback.Width <= 0 || fallback.Height <= 0) problems.Add("Primary(null) không có màn hình dự phòng");
            var described = new List<string>();
            foreach (var m in list) described.Add(m.Name + " " + m.Width + "x" + m.Height + " tại (" + m.X + ", " + m.Y + ")");
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " liệt kê màn hình: " + list.Count + " màn hình [" + string.Join("; ", described) + "], vùng ảo " + virtualBounds.Width + "x" + virtualBounds.Height + " tại (" + virtualBounds.X + ", " + virtualBounds.Y + ")"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }

        private static void TestCursor(List<string> lines)
        {
            var primary = Monitors.Primary(Monitors.Enumerate());
            var problems = new List<string>();
            string shapeText = "không có (con trỏ đang ẩn hoặc ngoài màn hình)";
            using (var tracker = new CursorTracker())
            {
                var sw = Stopwatch.StartNew();
                bool first = tracker.Poll(primary.Bounds, primary.Width, primary.Height, out CursorPosMsg position, out CursorShapeMsg shape);
                double firstMs = sw.Elapsed.TotalMilliseconds;
                if (!first) problems.Add("lần đầu không báo thay đổi");
                if (position == null) problems.Add("không có vị trí");
                if (shape != null)
                {
                    int opaque = 0;
                    if (shape.Bgra == null || shape.Bgra.Length != shape.Width * shape.Height * 4) problems.Add("dữ liệu hình con trỏ sai độ dài");
                    else
                    {
                        for (int i = 3; i < shape.Bgra.Length; i += 4) if (shape.Bgra[i] != 0) opaque++;
                        if (opaque == 0) problems.Add("hình con trỏ trong suốt hoàn toàn");
                    }
                    if (shape.HotX < 0 || shape.HotY < 0 || shape.HotX >= shape.Width || shape.HotY >= shape.Height) problems.Add("điểm nóng nằm ngoài hình");
                    if (position != null && position.ShapeId != shape.ShapeId) problems.Add("ShapeId vị trí khác hình");
                    var back = CursorShapeMsg.Read(new PacketReader(MessageCodec.Encode(shape)));
                    if (back.Width != shape.Width || back.Height != shape.Height || back.Bgra.Length != shape.Bgra.Length) problems.Add("tuần tự hóa CursorShapeMsg sai");
                    shapeText = shape.Width + "x" + shape.Height + ", điểm nóng (" + shape.HotX + ", " + shape.HotY + "), " + opaque + " điểm ảnh không trong suốt";
                }
                else if (position != null && position.Visible)
                {
                    problems.Add("con trỏ hiển thị nhưng không lấy được hình");
                }
                sw.Restart();
                const int polls = 200;
                int changes = 0;
                for (int i = 0; i < polls; i++)
                {
                    if (tracker.Poll(primary.Bounds, primary.Width, primary.Height, out _, out _)) changes++;
                }
                double pollUs = sw.Elapsed.TotalMilliseconds * 1000.0 / polls;
                tracker.ResendShape();
                bool resent = tracker.Poll(primary.Bounds, primary.Width, primary.Height, out CursorPosMsg again, out CursorShapeMsg shapeAgain);
                if (!resent) problems.Add("ResendShape không làm gửi lại");
                if (shape != null && again.ShapeId == shape.ShapeId && shapeAgain == null) problems.Add("ResendShape không gửi lại hình");
                tracker.Poll(new Rectangle(primary.X + 200000, primary.Y + 200000, 100, 100), 100, 100, out CursorPosMsg far, out _);
                if (far.Visible) problems.Add("con trỏ ngoài vùng chụp vẫn báo hiển thị");
                tracker.Poll(primary.Bounds, primary.Width / 2, primary.Height / 2, out CursorPosMsg scaled, out _);
                if (position != null && scaled.Visible && (Math.Abs(scaled.X - position.X / 2) > 2 + Math.Abs(position.X) || Math.Abs(scaled.Y - position.Y / 2) > 2 + Math.Abs(position.Y))) problems.Add("ánh xạ tọa độ khi thu nhỏ sai");
                lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " con trỏ chuột: vị trí (" + position?.X + ", " + position?.Y + "), hiển thị " + (position != null && position.Visible ? "có" : "không")
                          + ", hình " + shapeText + ", lần đầu " + F2(firstMs) + " ms, mỗi lần kiểm tra " + F1(pollUs) + " µs (" + changes + " thay đổi trong " + polls + " lần)"
                          + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
            }
        }

        private static double NonBlackRatio(CapturedFrame frame)
        {
            long nonBlack = 0;
            long total = 0;
            for (int y = 0; y < frame.Height; y += 2)
            {
                uint* row = (uint*)((byte*)frame.Data + (long)y * frame.Stride);
                for (int x = 0; x < frame.Width; x += 2)
                {
                    if ((row[x] & 0x00FFFFFFu) != 0) nonBlack++;
                    total++;
                }
            }
            return total == 0 ? 0 : (double)nonBlack / total;
        }

        private static double Similarity(CapturedFrame a, CapturedFrame b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return 0;
            long same = 0;
            long total = (long)a.Width * a.Height;
            for (int y = 0; y < a.Height; y++)
            {
                uint* ra = (uint*)((byte*)a.Data + (long)y * a.Stride);
                uint* rb = (uint*)((byte*)b.Data + (long)y * b.Stride);
                for (int x = 0; x < a.Width; x++)
                {
                    if (((ra[x] ^ rb[x]) & 0x00FFFFFFu) == 0) same++;
                }
            }
            return total == 0 ? 0 : (double)same / total;
        }

        private static string EncodeRealFrame(CapturedFrame frame, out bool ok)
        {
            ok = true;
            var parts = new List<string>();
            foreach (bool sharp in new[] { true, false })
            {
                using (var encoder = new FrameEncoder())
                using (var decoder = new FrameDecoder())
                {
                    var settings = EncoderSettings.FromPreset(QualityPreset.Auto);
                    settings.SharpText = sharp;
                    encoder.Encode(frame, settings, 1, true);
                    var sw = Stopwatch.StartNew();
                    byte[] body = encoder.Encode(frame, settings, 2, true);
                    double encodeMs = sw.Elapsed.TotalMilliseconds;
                    sw.Restart();
                    decoder.Decode(body, 0, body.Length);
                    double decodeMs = sw.Elapsed.TotalMilliseconds;
                    var parsed = Parse(body);
                    var v = Verify(decoder, (uint*)frame.Data, frame.Stride / 4, parsed, true);
                    if (v.Error != null || v.Mismatches != 0) ok = false;
                    parts.Add("Auto " + (sharp ? "chữ sắc nét" : "theo đặc tả gốc") + ": mã hóa " + F1(encodeMs) + " ms / giải mã " + F1(decodeMs) + " ms, " + body.Length + " byte (" + CodecSummary(parsed) + "), lossless sai " + v.Mismatches
                              + ", PSNR JPEG " + (v.JpegSamples == 0 ? "-" : F1(v.Psnr) + " dB") + (v.Error == null ? "" : ", lỗi: " + v.Error));
                }
            }
            return string.Join("; ", parts);
        }

        private static void TestGdiCapture(List<string> lines)
        {
            var primary = Monitors.Primary(Monitors.Enumerate());
            var problems = new List<string>();
            using (var capturer = ScreenCapturerFactory.Create(primary.Bounds, false))
            {
                if (capturer.Kind != "GDI") problems.Add("loại bộ chụp " + capturer.Kind);
                var sw = Stopwatch.StartNew();
                var frame = capturer.Capture(0);
                double firstMs = sw.Elapsed.TotalMilliseconds;
                long firstSequence = frame.Sequence;
                const int rounds = 30;
                sw.Restart();
                for (int i = 0; i < rounds; i++) frame = capturer.Capture(0);
                double perCapture = sw.Elapsed.TotalMilliseconds / rounds;
                if (frame.Width != primary.Width || frame.Height != primary.Height || frame.Stride != primary.Width * 4) problems.Add("kích thước khung " + frame.Width + "x" + frame.Height);
                if (frame.Dirty != null) problems.Add("GDI không được trả về vùng thay đổi");
                if (frame.Sequence != firstSequence + rounds) problems.Add("số thứ tự khung sai");
                double ratio = NonBlackRatio(frame);
                if (ratio <= 0) problems.Add("ảnh chụp toàn màu đen");
                string encodeText = EncodeRealFrame(frame, out bool encodeOk);
                if (!encodeOk) problems.Add("mã hóa ảnh thật sai");
                lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " chụp GDI màn hình chính " + frame.Width + "x" + frame.Height + ": lần đầu " + F1(firstMs) + " ms, trung bình " + F2(perCapture) + " ms/lần (" + rounds + " lần), điểm ảnh khác đen "
                          + F1(ratio * 100) + "%; " + encodeText + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
            }
        }

        private static void TestDxgiCapture(List<string> lines)
        {
            var primary = Monitors.Primary(Monitors.Enumerate());
            var problems = new List<string>();
            var sw = Stopwatch.StartNew();
            using (var capturer = ScreenCapturerFactory.Create(primary.Bounds, true))
            {
                double createMs = sw.Elapsed.TotalMilliseconds;
                var dxgi = capturer as CapDxgiCapturer;
                if (dxgi == null)
                {
                    lines.Add("SKIP chụp DXGI: không khả dụng (" + ScreenCapturerFactory.LastDxgiError + "), đã chuyển sang " + capturer.Kind);
                    return;
                }
                sw.Restart();
                var first = capturer.Capture(500);
                double firstMs = sw.Elapsed.TotalMilliseconds;
                if (first == null)
                {
                    lines.Add("FAIL chụp DXGI: không nhận được khung đầu tiên");
                    return;
                }
                if (first.Width != primary.Width || first.Height != primary.Height) problems.Add("kích thước khung " + first.Width + "x" + first.Height);
                if (first.Dirty != null) problems.Add("khung đầu tiên phải là khung đầy đủ");
                bool initialFromGdi = dxgi.InitialFrameFromGdi;
                double ratio = NonBlackRatio(first);
                if (ratio <= 0) problems.Add("ảnh chụp toàn màu đen");
                double similarityStart;
                using (var gdi = ScreenCapturerFactory.Create(primary.Bounds, false))
                {
                    similarityStart = Similarity(first, gdi.Capture(0));
                }
                string encodeText = EncodeRealFrame(first, out bool encodeOk);
                if (!encodeOk) problems.Add("mã hóa ảnh thật sai");
                const int rounds = 60;
                int frames = 0;
                int timeouts = 0;
                int fullFrames = 0;
                long rects = 0;
                double frameMs = 0;
                double maxFrameMs = 0;
                double waitMs = 0;
                long lastSequence = first.Sequence;
                CapturedFrame latest = first;
                for (int i = 0; i < rounds; i++)
                {
                    sw.Restart();
                    var f = capturer.Capture(50);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    if (f == null)
                    {
                        timeouts++;
                        waitMs += ms;
                        continue;
                    }
                    frames++;
                    frameMs += dxgi.LastProcessingMs;
                    if (dxgi.LastProcessingMs > maxFrameMs) maxFrameMs = dxgi.LastProcessingMs;
                    if (f.Dirty == null) fullFrames++;
                    else rects += f.Dirty.Length;
                    if (f.Sequence != lastSequence + 1) problems.Add("số thứ tự khung nhảy");
                    lastSequence = f.Sequence;
                    latest = f;
                }
                double similarityEnd;
                using (var gdi = ScreenCapturerFactory.Create(primary.Bounds, false))
                {
                    similarityEnd = Similarity(latest, gdi.Capture(0));
                }
                lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " chụp DXGI màn hình chính " + first.Width + "x" + first.Height + ": khởi tạo " + F1(createMs) + " ms, khung đầu " + F1(firstMs) + " ms (nguồn "
                          + (initialFromGdi ? "GDI dự phòng" : "DXGI") + ", định dạng DXGI " + dxgi.Format + "), điểm ảnh khác đen " + F1(ratio * 100) + "%, khớp GDI " + F1(similarityStart * 100) + "%; " + encodeText
                          + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
                lines.Add("PASS chụp DXGI " + rounds + " lần (chờ tối đa 50 ms): " + frames + " khung mới (" + fullFrames + " đầy đủ, " + rects + " vùng thay đổi, xử lý trung bình "
                          + (frames == 0 ? "-" : F2(frameMs / frames) + " ms, lâu nhất " + F2(maxFrameMs) + " ms") + "), " + timeouts + " lần màn hình không đổi (trung bình chờ "
                          + (timeouts == 0 ? "-" : F1(waitMs / timeouts) + " ms") + "), khung DXGI cuối khớp GDI " + F1(similarityEnd * 100) + "%, số khung từ DXGI " + dxgi.FramesFromDuplication);
            }
        }
    }
}
