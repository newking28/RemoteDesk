using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO.Compression;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteDesk
{
    public static unsafe partial class CodecSelfTest
    {
        private sealed class TestImage : IDisposable
        {
            public readonly int Width;
            public readonly int Height;
            public IntPtr Data;

            public TestImage(int width, int height)
            {
                Width = width;
                Height = height;
                Data = Marshal.AllocHGlobal(new IntPtr((long)width * height * 4));
            }

            public uint* Pixels => (uint*)Data;

            public int Stride => Width * 4;

            public CapturedFrame Frame(Rectangle[] dirty = null, int sourceId = 0, long sequence = 0) => new CapturedFrame
            {
                Width = Width,
                Height = Height,
                Stride = Stride,
                Data = Data,
                Dirty = dirty,
                SourceId = sourceId,
                Sequence = sequence
            };

            public TestImage Clone()
            {
                var copy = new TestImage(Width, Height);
                long bytes = (long)Width * Height * 4;
                Buffer.MemoryCopy((void*)Data, (void*)copy.Data, bytes, bytes);
                return copy;
            }

            public void Dispose()
            {
                if (Data != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(Data);
                    Data = IntPtr.Zero;
                }
            }
        }

        private struct ParsedRect
        {
            public int X;
            public int Y;
            public int W;
            public int H;
            public byte Codec;
            public int HeaderOffset;
            public int DataOffset;
            public int DataLength;
        }

        private sealed class ParsedFrame
        {
            public int FrameId;
            public int Width;
            public int Height;
            public byte Flags;
            public int RawLength;
            public int CompressedLength;
            public int RectCountOffset;
            public readonly List<ParsedRect> Rects = new List<ParsedRect>();

            public int Count(byte codec)
            {
                int n = 0;
                foreach (var r in Rects) if (r.Codec == codec) n++;
                return n;
            }
        }

        private sealed class Verification
        {
            public long Mismatches;
            public double SquaredError;
            public long JpegSamples;
            public string Error;

            public double Psnr => JpegSamples == 0 ? 99.0 : SquaredError <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / (SquaredError / JpegSamples));
        }

        private static readonly QualityPreset[] AllPresets = { QualityPreset.Auto, QualityPreset.High, QualityPreset.Balanced, QualityPreset.Fast, QualityPreset.Lossless };

        public static string Run()
        {
            var lines = new List<string>();
            Step(lines, "cấu hình chất lượng", TestPresets);
            Step(lines, "liệt kê màn hình", TestMonitors);
            Step(lines, "mã hóa/giải mã khứ hồi", TestRoundTrips);
            Step(lines, "cập nhật từng phần", TestIncremental);
            Step(lines, "gợi ý vùng thay đổi", TestDirtyHints);
            Step(lines, "thu nhỏ độ phân giải", TestScaling);
            Step(lines, "đen trắng", TestGrayscale);
            Step(lines, "nâng chất lượng vùng JPEG", TestQualityUpgrade);
            Step(lines, "chữ sắc nét", TestSharpText);
            Step(lines, "dữ liệu hỏng", TestMalformed);
            Step(lines, "dữ liệu tấn công", TestAdversarial);
            Step(lines, "fuzz bộ giải mã", TestFuzz);
            Step(lines, "bộ giải mã", TestDecoderSurface);
            Step(lines, "giải phóng bộ giải mã khi đang dùng", TestDecoderDisposeRace);
            Step(lines, "giới hạn bộ mã hóa", TestEncoderLimits);
            Step(lines, "hình con trỏ tổng hợp", TestCursorShapes);
            Step(lines, "đo tốc độ", TestTimings);
            Step(lines, "con trỏ chuột", TestCursor);
            Step(lines, "chụp màn hình GDI", TestGdiCapture);
            Step(lines, "chụp màn hình DXGI", TestDxgiCapture);
            return string.Join(Environment.NewLine, lines);
        }

        private static void Step(List<string> lines, string name, Action<List<string>> test)
        {
            int before = lines.Count;
            try
            {
                test(lines);
                if (lines.Count == before) lines.Add("FAIL " + name + ": không có kết quả");
            }
            catch (Exception ex)
            {
                lines.Add("FAIL " + name + ": " + ex.GetType().Name + ": " + ex.Message.Replace("\r", " ").Replace("\n", " ") + " @ " + FirstFrame(ex));
            }
        }

        private static string FirstFrame(Exception ex)
        {
            string trace = ex.StackTrace ?? "";
            int end = trace.IndexOf('\n');
            return (end > 0 ? trace.Substring(0, end) : trace).Trim();
        }

        private static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

        private static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        private static void TestPresets(List<string> lines)
        {
            var expected = new[]
            {
                (QualityPreset.Auto, 65, 128, false),
                (QualityPreset.High, 85, 256, false),
                (QualityPreset.Balanced, 70, 128, false),
                (QualityPreset.Fast, 50, 32, false),
                (QualityPreset.Lossless, -1, 256, true)
            };
            var sb = new StringBuilder();
            bool ok = true;
            foreach (var e in expected)
            {
                var s = EncoderSettings.FromPreset(e.Item1);
                bool match = (e.Item2 < 0 || s.JpegQuality == e.Item2) && s.MaxPaletteColors == e.Item3 && s.Lossless == e.Item4 && s.ScalePercent == 100 && !s.Grayscale;
                ok &= match;
                sb.Append(e.Item1).Append("=q").Append(s.JpegQuality).Append("/p").Append(s.MaxPaletteColors).Append(s.Lossless ? "/lossless" : "").Append(' ');
            }
            var clone = EncoderSettings.FromPreset(QualityPreset.High).Clone();
            clone.JpegQuality = 10;
            ok &= EncoderSettings.FromPreset(QualityPreset.High).JpegQuality == 85;
            lines.Add((ok ? "PASS" : "FAIL") + " cấu hình chất lượng: " + sb.ToString().Trim());
        }

        private static uint NextRandom(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        private static void FillRect(TestImage img, int x, int y, int w, int h, uint color)
        {
            int x0 = Math.Max(0, x);
            int y0 = Math.Max(0, y);
            int x1 = Math.Min(img.Width, x + w);
            int y1 = Math.Min(img.Height, y + h);
            for (int yy = y0; yy < y1; yy++)
            {
                uint* row = img.Pixels + (long)yy * img.Width;
                for (int xx = x0; xx < x1; xx++) row[xx] = color;
            }
        }

        private static void SetPixel(TestImage img, int x, int y, uint color)
        {
            if (x >= 0 && y >= 0 && x < img.Width && y < img.Height) img.Pixels[(long)y * img.Width + x] = color;
        }

        private static void DrawGlyph(TestImage img, int x, int y, uint pattern, uint ink, uint smooth)
        {
            for (int gy = 0; gy < 11; gy++)
            {
                for (int gx = 0; gx < 7; gx++)
                {
                    bool on = ((pattern & 1) != 0 && gx == 1) || ((pattern & 2) != 0 && gx == 5) || ((pattern & 4) != 0 && gy == 0 && gx > 0 && gx < 6)
                              || ((pattern & 8) != 0 && gy == 5 && gx > 0 && gx < 6) || ((pattern & 16) != 0 && gy == 10 && gx > 0 && gx < 6)
                              || ((pattern & 32) != 0 && gx == 3 && gy > 2);
                    if (on)
                    {
                        SetPixel(img, x + gx, y + gy, ink);
                        if ((pattern & 64) != 0) SetPixel(img, x + gx + 1, y + gy, smooth);
                    }
                }
            }
        }

        private static int AlignTile(int value) => value / CapCodec.TileSize * CapCodec.TileSize;

        private static void PaintSmall(TestImage img, uint seed)
        {
            int w = img.Width;
            int h = img.Height;
            PaintPhoto(img, new Rectangle(0, 0, Math.Min(w, CapCodec.TileSize), Math.Min(h, CapCodec.TileSize)), seed);
            uint state = seed | 1u;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (x < CapCodec.TileSize && y < CapCodec.TileSize) continue;
                    uint r = NextRandom(ref state);
                    SetPixel(img, x, y, (r & 3) == 0 ? 0x00202020u : (r & 3) == 1 ? 0x009A9A9Au : 0x00FFFFFFu);
                }
            }
        }

        private static void PaintUi(TestImage img, uint seed)
        {
            int w = img.Width;
            int h = img.Height;
            if (w < 192 || h < 192)
            {
                PaintSmall(img, seed);
                return;
            }
            FillRect(img, 0, 0, w, h, 0x00F3F3F3);
            FillRect(img, 0, 0, w, 32, 0x002B579A);
            FillRect(img, 0, 32, Math.Min(220, w), h - 32, 0x00E6E6E6);
            FillRect(img, 240, 50, w - 260, h - 70, 0x00FFFFFF);
            FillRect(img, 240, 50, w - 260, 1, 0x00C8C8C8);
            FillRect(img, 240, h - 21, w - 260, 1, 0x00C8C8C8);
            uint state = seed | 1u;
            for (int i = 0; i < 12; i++)
            {
                int by = 48 + i * 36;
                FillRect(img, 12, by, 196, 28, i == 2 ? 0x00CCE4F7u : 0x00E6E6E6u);
                for (int k = 0; k < 14; k++) DrawGlyph(img, 20 + k * 9, by + 8, NextRandom(ref state), 0x00303030, 0x00A8A8A8);
            }
            for (int ty = 62; ty + 12 < h - 24; ty += 22)
            {
                int length = 120 + (int)(NextRandom(ref state) % (uint)Math.Max(1, w - 520));
                bool link = (NextRandom(ref state) & 7) == 0;
                uint ink = link ? 0x000066CCu : 0x00202020u;
                uint smooth = link ? 0x0080B3E6u : 0x009A9A9Au;
                for (int tx = 252; tx + 8 < Math.Min(w - 30, 252 + length); tx += 9)
                {
                    uint pattern = NextRandom(ref state);
                    if ((pattern & 0x700) == 0) continue;
                    DrawGlyph(img, tx, ty, pattern, ink, smooth);
                }
            }
            for (int b = 0; b < 4; b++)
            {
                int bx = w - 140 - b * 130;
                FillRect(img, bx, h - 60, 120, 32, b == 0 ? 0x000078D4u : 0x00FDFDFDu);
                FillRect(img, bx, h - 60, 120, 1, 0x00B0B0B0);
            }
            int gx = AlignTile(w / 12);
            int gy = AlignTile(h / 2);
            int gw = Math.Max(CapCodec.TileSize, AlignTile(w / 3));
            int gh = Math.Max(CapCodec.TileSize, AlignTile(h / 5));
            for (int y = gy; y < Math.Min(h, gy + gh); y++)
            {
                for (int x = gx; x < Math.Min(w, gx + gw); x++)
                {
                    uint r = (uint)((x - gx) * 255 / gw);
                    uint g = (uint)((y - gy) * 255 / gh);
                    SetPixel(img, x, y, (r << 16) | (g << 8) | 160u);
                }
            }
            int bandY = gy + gh;
            for (int y = bandY; y < Math.Min(h, bandY + CapCodec.TileSize); y++)
            {
                for (int x = gx; x < Math.Min(w, gx + gw); x++)
                {
                    uint v = (uint)((x - gx) * 255 / gw);
                    SetPixel(img, x, y, (v << 16) | (v << 8) | v);
                }
            }
            PaintPhoto(img, new Rectangle(AlignTile(w / 2), AlignTile(h / 3), Math.Max(CapCodec.TileSize, AlignTile(w / 3)), Math.Max(CapCodec.TileSize, AlignTile(h / 2))), seed * 7 + 3);
            FillRect(img, w - 90, 40, 70, 70, 0x00D13438);
            FillRect(img, w - 180, 40, 70, 70, 0x00107C10);
        }

        private static void PaintClearTypeText(TestImage img, Rectangle area, uint seed, uint[] inks)
        {
            uint state = seed | 1u;
            FillRect(img, area.X, area.Y, area.Width, area.Height, 0x00FFFFFF);
            for (int ty = area.Y + 3; ty + 8 < area.Bottom; ty += 16)
            {
                for (int tx = area.X + 2; tx + 7 < area.Right; tx += 7)
                {
                    uint pattern = NextRandom(ref state);
                    if ((pattern & 0x700) == 0) continue;
                    uint ink = inks[(pattern >> 12) % (uint)inks.Length];
                    for (int gy = 0; gy < 7; gy++)
                    {
                        for (int gx = 0; gx < 5; gx++)
                        {
                            if (!TextGlyphPixel(pattern, gx, gy)) continue;
                            SetPixel(img, tx + gx, ty + gy, ink);
                            if (!TextGlyphPixel(pattern, gx - 1, gy)) SetPixel(img, tx + gx - 1, ty + gy, SubpixelFringe(ink, ref state));
                            if (!TextGlyphPixel(pattern, gx + 1, gy)) SetPixel(img, tx + gx + 1, ty + gy, SubpixelFringe(ink, ref state));
                        }
                    }
                }
            }
        }

        private static bool TextGlyphPixel(uint pattern, int gx, int gy)
        {
            if (gx < 0 || gx > 4 || gy < 0 || gy > 6) return false;
            return ((pattern & 1) != 0 && gx == 0) || ((pattern & 2) != 0 && gx == 4) || ((pattern & 4) != 0 && gy == 0)
                   || ((pattern & 8) != 0 && gy == 3) || ((pattern & 16) != 0 && gy == 6) || ((pattern & 32) != 0 && gx == 2 && gy > 1);
        }

        private static uint SubpixelFringe(uint ink, ref uint state)
        {
            uint v = NextRandom(ref state);
            uint r = BlendTowardWhite((ink >> 16) & 0xFF, v % 6u);
            uint g = BlendTowardWhite((ink >> 8) & 0xFF, (v >> 8) % 6u);
            uint b = BlendTowardWhite(ink & 0xFF, (v >> 16) % 6u);
            return (r << 16) | (g << 8) | b;
        }

        private static uint BlendTowardWhite(uint ink, uint level) => 255u - (255u - ink) * level / 5u;

        private static double RegionPsnr(FrameDecoder decoder, uint* expected, int expectedWidth, Rectangle area)
        {
            uint* bits = (uint*)decoder.Bits;
            int stride = decoder.Stride / 4;
            double error = 0;
            long samples = 0;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                for (int x = area.Left; x < area.Right; x++)
                {
                    uint e = expected[(long)y * expectedWidth + x];
                    uint d = bits[(long)y * stride + x];
                    int db = (int)(e & 0xFF) - (int)(d & 0xFF);
                    int dg = (int)((e >> 8) & 0xFF) - (int)((d >> 8) & 0xFF);
                    int dr = (int)((e >> 16) & 0xFF) - (int)((d >> 16) & 0xFF);
                    error += db * db + dg * dg + dr * dr;
                    samples += 3;
                }
            }
            return samples == 0 || error <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / (error / samples));
        }

        private static long JpegPixelsIn(ParsedFrame parsed, Rectangle area)
        {
            long pixels = 0;
            foreach (var r in parsed.Rects)
            {
                if (r.Codec != CapCodec.CodecJpeg) continue;
                var inter = Rectangle.Intersect(new Rectangle(r.X, r.Y, r.W, r.H), area);
                pixels += (long)inter.Width * inter.Height;
            }
            return pixels;
        }

        private static void TestSharpText(List<string> lines)
        {
            var mono = new Rectangle(0, 0, 256, 256);
            var colorful = new Rectangle(256, 0, 256, 256);
            var gradient = new Rectangle(512, 0, 256, 256);
            using (var img = new TestImage(768, 256))
            {
                PaintClearTypeText(img, mono, 91, new uint[] { 0x00000000 });
                PaintClearTypeText(img, colorful, 92, new uint[] { 0x000000FF, 0x00A31515, 0x00008000, 0x00AF00DB, 0x00795E26 });
                for (int y = 0; y < 256; y++)
                {
                    for (int x = gradient.Left; x < gradient.Right; x++)
                    {
                        uint r = (uint)(x - gradient.Left);
                        uint g = (uint)y;
                        uint b = (uint)((x - gradient.Left + y) * 255 / 510);
                        SetPixel(img, x, y, (r << 16) | (g << 8) | b);
                    }
                }
                var problems = new List<string>();
                var results = new List<string>();
                foreach (bool sharp in new[] { true, false })
                {
                    using (var encoder = new FrameEncoder())
                    using (var decoder = new FrameDecoder())
                    {
                        var settings = EncoderSettings.FromPreset(QualityPreset.Auto);
                        settings.SharpText = sharp;
                        byte[] body = encoder.Encode(img.Frame(), settings, 1, false);
                        decoder.Decode(body, 0, body.Length);
                        var parsed = Parse(body);
                        var v = Verify(decoder, img.Pixels, img.Width, parsed, true);
                        string mode = sharp ? "bật" : "tắt";
                        if (v.Error != null || v.Mismatches != 0) problems.Add("giải mã sai khi SharpText " + mode + (v.Error == null ? "" : ": " + v.Error));
                        long monoJpeg = JpegPixelsIn(parsed, mono);
                        long colorfulJpeg = JpegPixelsIn(parsed, colorful);
                        long gradientJpeg = JpegPixelsIn(parsed, gradient);
                        if (sharp && monoJpeg != 0) problems.Add("chữ đơn sắc vẫn bị mã hóa JPEG khi bật SharpText");
                        if (!sharp && monoJpeg == 0) problems.Add("mẫu chữ đơn sắc không đủ nhiều màu để kiểm tra");
                        if (sharp && colorfulJpeg != 0) problems.Add("chữ nhiều màu vẫn bị mã hóa JPEG khi bật SharpText");
                        if (sharp && parsed.Count(CapCodec.CodecRaw) == 0) problems.Add("chữ trên 256 màu mỗi ô không được gửi dạng thô");
                        if (!sharp && colorfulJpeg != (long)colorful.Width * colorful.Height) problems.Add("chữ nhiều màu không dùng JPEG khi tắt SharpText");
                        if (gradientJpeg != (long)gradient.Width * gradient.Height) problems.Add("vùng chuyển màu không dùng JPEG khi SharpText " + mode);
                        double monoPsnr = RegionPsnr(decoder, img.Pixels, img.Width, mono);
                        double colorfulPsnr = RegionPsnr(decoder, img.Pixels, img.Width, colorful);
                        double gradientPsnr = RegionPsnr(decoder, img.Pixels, img.Width, gradient);
                        if (gradientPsnr < 30) problems.Add("PSNR vùng chuyển màu " + F1(gradientPsnr) + " dB khi SharpText " + mode);
                        if (sharp && (monoPsnr < 99 || colorfulPsnr < 99)) problems.Add("vùng chữ bị sai khác khi bật SharpText");
                        results.Add("SharpText " + mode + " " + body.Length + " byte (" + CodecSummary(parsed) + "; chữ đơn sắc " + (monoPsnr >= 99 ? "chính xác" : F1(monoPsnr) + " dB")
                                    + ", chữ nhiều màu " + (colorfulPsnr >= 99 ? "chính xác" : F1(colorfulPsnr) + " dB") + ", chuyển màu " + F1(gradientPsnr) + " dB)");
                    }
                }
                lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " chữ sắc nét: ô chữ đến 256 màu gửi bảng màu, ô chữ nhiều màu hơn gửi thô, vùng chuyển màu dùng JPEG; "
                          + string.Join("; ", results) + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
            }
        }

        private static void PaintPhoto(TestImage img, Rectangle area, uint seed)
        {
            uint state = seed | 1u;
            int x0 = Math.Max(0, area.X);
            int y0 = Math.Max(0, area.Y);
            int x1 = Math.Min(img.Width, area.Right);
            int y1 = Math.Min(img.Height, area.Bottom);
            for (int y = y0; y < y1; y++)
            {
                uint* row = img.Pixels + (long)y * img.Width;
                double fy = y * 0.017;
                for (int x = x0; x < x1; x++)
                {
                    double fx = x * 0.021;
                    int noise = (int)(NextRandom(ref state) % 7) - 3;
                    int r = (int)(128 + 70 * Math.Sin(fx + 0.7 * fy) + 30 * Math.Sin(3.1 * fy)) + noise;
                    int g = (int)(120 + 60 * Math.Sin(1.3 * fx - fy + 1) + 35 * Math.Cos(2.2 * fx)) + noise;
                    int b = (int)(110 + 80 * Math.Cos(0.8 * fx + 1.6 * fy)) + noise;
                    r = r < 0 ? 0 : r > 255 ? 255 : r;
                    g = g < 0 ? 0 : g > 255 ? 255 : g;
                    b = b < 0 ? 0 : b > 255 ? 255 : b;
                    uint alpha = (uint)((x * 31 + y * 17) & 0xFF) << 24;
                    row[x] = alpha | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
                }
            }
        }

        private static TestImage MakeMixed(int w, int h, uint seed)
        {
            var img = new TestImage(w, h);
            PaintUi(img, seed);
            return img;
        }

        private static TestImage MakePhoto(int w, int h, uint seed)
        {
            var img = new TestImage(w, h);
            PaintPhoto(img, new Rectangle(0, 0, w, h), seed);
            return img;
        }

        private static ParsedFrame Parse(byte[] body)
        {
            var reader = new PacketReader(body);
            var f = new ParsedFrame
            {
                FrameId = reader.ReadInt(),
                Width = reader.ReadUShort(),
                Height = reader.ReadUShort(),
                Flags = reader.ReadByte(),
                RawLength = reader.ReadInt(),
                CompressedLength = reader.ReadInt()
            };
            reader.Skip(f.CompressedLength);
            f.RectCountOffset = reader.Position;
            int count = reader.ReadUShort();
            for (int i = 0; i < count; i++)
            {
                var r = new ParsedRect { HeaderOffset = reader.Position };
                r.X = reader.ReadUShort();
                r.Y = reader.ReadUShort();
                r.W = reader.ReadUShort();
                r.H = reader.ReadUShort();
                r.Codec = reader.ReadByte();
                r.DataOffset = reader.Position;
                switch (r.Codec)
                {
                    case CapCodec.CodecSolid:
                        reader.ReadUInt();
                        break;
                    case CapCodec.CodecPalette:
                    case CapCodec.CodecRaw:
                        reader.ReadInt();
                        r.DataLength = reader.ReadInt();
                        break;
                    case CapCodec.CodecJpeg:
                        r.DataLength = reader.ReadInt();
                        reader.Skip(r.DataLength);
                        break;
                    default:
                        throw new InvalidOperationException("Kiểu mã hóa lạ " + r.Codec);
                }
                f.Rects.Add(r);
            }
            if (reader.Remaining != 0) throw new InvalidOperationException("Dư " + reader.Remaining + " byte");
            return f;
        }

        private static Verification Verify(FrameDecoder decoder, uint* expected, int expectedWidth, ParsedFrame parsed, bool fullCoverage, Rectangle? allowedArea = null)
        {
            var v = new Verification();
            int w = parsed.Width;
            int h = parsed.Height;
            if (decoder.Width != w || decoder.Height != h)
            {
                v.Error = "kích thước giải mã " + decoder.Width + "x" + decoder.Height + " khác " + w + "x" + h;
                return v;
            }
            byte[] coverage = fullCoverage ? new byte[(long)w * h] : null;
            uint* bits = (uint*)decoder.Bits;
            int stride = decoder.Stride / 4;
            foreach (var r in parsed.Rects)
            {
                if (allowedArea.HasValue && !allowedArea.Value.Contains(new Rectangle(r.X, r.Y, r.W, r.H)))
                {
                    v.Error = "vùng " + r.X + "," + r.Y + " " + r.W + "x" + r.H + " nằm ngoài vùng thay đổi";
                    return v;
                }
                for (int y = r.Y; y < r.Y + r.H; y++)
                {
                    for (int x = r.X; x < r.X + r.W; x++)
                    {
                        if (coverage != null) coverage[(long)y * w + x]++;
                        uint e = expected[(long)y * expectedWidth + x] | 0xFF000000u;
                        uint d = bits[(long)y * stride + x];
                        if (r.Codec == CapCodec.CodecJpeg)
                        {
                            int db = (int)(e & 0xFF) - (int)(d & 0xFF);
                            int dg = (int)((e >> 8) & 0xFF) - (int)((d >> 8) & 0xFF);
                            int dr = (int)((e >> 16) & 0xFF) - (int)((d >> 16) & 0xFF);
                            v.SquaredError += db * db + dg * dg + dr * dr;
                            v.JpegSamples += 3;
                        }
                        else if (e != d)
                        {
                            v.Mismatches++;
                        }
                    }
                }
            }
            if (coverage != null)
            {
                for (long i = 0; i < coverage.LongLength; i++)
                {
                    if (coverage[i] != 1)
                    {
                        v.Error = "điểm ảnh (" + (i % w) + ", " + (i / w) + ") được phủ " + coverage[i] + " lần";
                        return v;
                    }
                }
            }
            return v;
        }

        private static long CompareAll(FrameDecoder decoder, uint* expected, int width, int height)
        {
            uint* bits = (uint*)decoder.Bits;
            int stride = decoder.Stride / 4;
            long mismatches = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if ((expected[(long)y * width + x] | 0xFF000000u) != bits[(long)y * stride + x]) mismatches++;
                }
            }
            return mismatches;
        }

        private static string CodecSummary(ParsedFrame p) => p.Count(CapCodec.CodecSolid) + " đơn sắc/" + p.Count(CapCodec.CodecPalette) + " bảng màu/" + p.Count(CapCodec.CodecJpeg) + " JPEG/" + p.Count(CapCodec.CodecRaw) + " thô";

        private static void TestRoundTrips(List<string> lines)
        {
            var sizes = new[] { new Size(1, 1), new Size(65, 65), new Size(1366, 768), new Size(1920, 1080), new Size(3840, 2160) };
            uint seed = 11;
            foreach (var size in sizes)
            {
                using (var img = MakeMixed(size.Width, size.Height, seed++))
                {
                    foreach (var preset in AllPresets)
                    {
                        using (var encoder = new FrameEncoder())
                        using (var decoder = new FrameDecoder())
                        {
                            var settings = EncoderSettings.FromPreset(preset);
                            var sw = Stopwatch.StartNew();
                            byte[] body = encoder.Encode(img.Frame(), settings, 41, true);
                            double encodeMs = sw.Elapsed.TotalMilliseconds;
                            sw.Restart();
                            var result = decoder.Decode(body, 0, body.Length);
                            double decodeMs = sw.Elapsed.TotalMilliseconds;
                            var parsed = Parse(body);
                            var v = Verify(decoder, img.Pixels, img.Width, parsed, true);
                            var problems = new List<string>();
                            if (v.Error != null) problems.Add(v.Error);
                            if (v.Mismatches != 0) problems.Add(v.Mismatches + " điểm ảnh lossless sai");
                            if (v.Psnr < 30) problems.Add("PSNR " + F1(v.Psnr) + " dB < 30");
                            if (result.FrameId != 41 || !result.KeyFrame || !result.Resized || result.Width != size.Width || result.Height != size.Height) problems.Add("kết quả giải mã sai");
                            if (parsed.Flags != (CapCodec.FlagKeyFrame | CapCodec.FlagSizeChanged)) problems.Add("cờ " + parsed.Flags);
                            if (encoder.FrameWidth != size.Width || encoder.FrameHeight != size.Height) problems.Add("FrameWidth/FrameHeight sai");
                            if (preset == QualityPreset.Lossless && parsed.Count(CapCodec.CodecJpeg) != 0) problems.Add("lossless nhưng có JPEG");
                            if (preset == QualityPreset.Lossless && CompareAll(decoder, img.Pixels, img.Width, img.Height) != 0) problems.Add("lossless không khớp tuyệt đối");
                            if (encoder.Encode(img.Frame(), settings, 42, false) != null) problems.Add("khung không đổi vẫn sinh dữ liệu");
                            byte[] again = encoder.Encode(img.Frame(), settings, 43, true);
                            if (again == null || Parse(again).Flags != CapCodec.FlagKeyFrame) problems.Add("khung bắt buộc thứ hai sai cờ");
                            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " khứ hồi " + size.Width + "x" + size.Height + " " + preset + ": " + body.Length + " byte, "
                                      + CodecSummary(parsed) + ", PSNR JPEG " + (v.JpegSamples == 0 ? "-" : F1(v.Psnr) + " dB") + ", mã hóa " + F1(encodeMs) + " ms, giải mã " + F1(decodeMs) + " ms"
                                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
                        }
                    }
                }
            }
        }

        private static void PaintChange(TestImage img, Rectangle area, uint seed)
        {
            uint state = seed | 1u;
            FillRect(img, area.X, area.Y, area.Width, area.Height, 0x00FFF4CE);
            for (int x = area.X + 1; x + 7 < area.Right; x += 8) DrawGlyph(img, x, area.Y + 1, NextRandom(ref state), 0x00C50F1F, 0x00E8A0A8);
        }

        private static Rectangle TileUnion(Rectangle change, int width, int height)
        {
            int t = CapCodec.TileSize;
            int x0 = change.X / t * t;
            int y0 = change.Y / t * t;
            int x1 = Math.Min(width, (change.Right + t - 1) / t * t);
            int y1 = Math.Min(height, (change.Bottom + t - 1) / t * t);
            return new Rectangle(x0, y0, x1 - x0, y1 - y0);
        }

        private static void TestIncremental(List<string> lines)
        {
            var change = new Rectangle(120, 60, 20, 10);
            foreach (var preset in new[] { QualityPreset.Lossless, QualityPreset.Auto })
            {
                using (var img = MakeMixed(1920, 1080, 5))
                using (var encoder = new FrameEncoder())
                using (var decoder = new FrameDecoder())
                {
                    var settings = EncoderSettings.FromPreset(preset);
                    byte[] first = encoder.Encode(img.Frame(), settings, 1, false);
                    decoder.Decode(first, 0, first.Length);
                    PaintChange(img, change, 99);
                    byte[] second = encoder.Encode(img.Frame(), settings, 2, false);
                    var problems = new List<string>();
                    if (second == null)
                    {
                        lines.Add("FAIL cập nhật từng phần " + preset + ": không phát hiện thay đổi");
                        continue;
                    }
                    var parsed = Parse(second);
                    var result = decoder.Decode(second, 0, second.Length);
                    Rectangle allowed = TileUnion(change, 1920, 1080);
                    var v = Verify(decoder, img.Pixels, img.Width, parsed, false, allowed);
                    if (v.Error != null) problems.Add(v.Error);
                    long area = 0;
                    foreach (var r in parsed.Rects) area += (long)r.W * r.H;
                    if (area != (long)allowed.Width * allowed.Height) problems.Add("diện tích cập nhật " + area + " khác " + ((long)allowed.Width * allowed.Height));
                    if (parsed.Flags != 0 || result.KeyFrame || result.Resized) problems.Add("khung cập nhật bị đánh dấu khung khóa");
                    if (result.Dirty.Length != parsed.Rects.Count) problems.Add("Dirty có " + result.Dirty.Length + " vùng");
                    if (v.Mismatches != 0) problems.Add(v.Mismatches + " điểm ảnh sai");
                    if (preset == QualityPreset.Lossless)
                    {
                        long all = CompareAll(decoder, img.Pixels, img.Width, img.Height);
                        if (all != 0) problems.Add(all + " điểm ảnh sai trên toàn khung");
                    }
                    if (encoder.Encode(img.Frame(), settings, 3, false) != null) problems.Add("khung không đổi vẫn sinh dữ liệu");
                    lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " cập nhật từng phần " + preset + ": thay đổi 20x10 → " + parsed.Rects.Count + " vùng (" + CodecSummary(parsed) + "), " + second.Length + " byte, phủ đúng " + allowed.Width + "x" + allowed.Height
                              + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
                }
            }
        }

        private static void TestDirtyHints(List<string> lines)
        {
            var settings = EncoderSettings.FromPreset(QualityPreset.Lossless);
            var problems = new List<string>();
            using (var img = MakeMixed(1366, 768, 21))
            using (var encoder = new FrameEncoder())
            using (var reference = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                byte[] first = encoder.Encode(img.Frame(null, 7, 1), settings, 1, false);
                reference.Encode(img.Frame(), settings, 1, false);
                decoder.Decode(first, 0, first.Length);
                var change = new Rectangle(700, 300, 90, 40);
                PaintChange(img, change, 5);
                byte[] hinted = encoder.Encode(img.Frame(new[] { change }, 7, 2), settings, 2, false);
                byte[] plain = reference.Encode(img.Frame(), settings, 2, false);
                if (hinted == null || plain == null) problems.Add("không phát hiện thay đổi");
                else
                {
                    var a = Parse(hinted);
                    var b = Parse(plain);
                    if (a.Rects.Count != b.Rects.Count || hinted.Length != plain.Length) problems.Add("kết quả có gợi ý khác không gợi ý");
                    decoder.Decode(hinted, 0, hinted.Length);
                    long bad = CompareAll(decoder, img.Pixels, img.Width, img.Height);
                    if (bad != 0) problems.Add(bad + " điểm ảnh sai sau khi dùng gợi ý");
                }
                PaintChange(img, new Rectangle(100, 600, 40, 20), 6);
                byte[] trusted = encoder.Encode(img.Frame(new Rectangle[0], 7, 3), settings, 3, false);
                if (trusted != null) problems.Add("gợi ý liên tục không được tin cậy");
                byte[] gap = encoder.Encode(img.Frame(new Rectangle[0], 7, 5), settings, 4, false);
                if (gap == null) problems.Add("bỏ sót thay đổi khi số thứ tự khung bị nhảy");
                else
                {
                    decoder.Decode(gap, 0, gap.Length);
                    long bad = CompareAll(decoder, img.Pixels, img.Width, img.Height);
                    if (bad != 0) problems.Add(bad + " điểm ảnh sai sau khi bỏ qua gợi ý");
                }
                PaintChange(img, new Rectangle(1300, 700, 60, 60), 8);
                byte[] otherSource = encoder.Encode(img.Frame(new Rectangle[0], 9, 6), settings, 5, false);
                if (otherSource == null) problems.Add("bỏ sót thay đổi khi đổi nguồn chụp");
            }
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " gợi ý vùng thay đổi: dùng khi liên tục, bỏ qua khi nhảy số thứ tự/đổi nguồn"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }

        private static void ReferenceHalf(TestImage src, uint* dst, int dw, int dh, bool gray)
        {
            for (int y = 0; y < dh; y++)
            {
                for (int x = 0; x < dw; x++)
                {
                    uint a = src.Pixels[(long)(2 * y) * src.Width + 2 * x];
                    uint b = src.Pixels[(long)(2 * y) * src.Width + 2 * x + 1];
                    uint c = src.Pixels[(long)(2 * y + 1) * src.Width + 2 * x];
                    uint d = src.Pixels[(long)(2 * y + 1) * src.Width + 2 * x + 1];
                    uint bl = ((a & 0xFF) + (b & 0xFF) + (c & 0xFF) + (d & 0xFF) + 2) >> 2;
                    uint gr = (((a >> 8) & 0xFF) + ((b >> 8) & 0xFF) + ((c >> 8) & 0xFF) + ((d >> 8) & 0xFF) + 2) >> 2;
                    uint rd = (((a >> 16) & 0xFF) + ((b >> 16) & 0xFF) + ((c >> 16) & 0xFF) + ((d >> 16) & 0xFF) + 2) >> 2;
                    if (gray)
                    {
                        uint l = (rd * 77 + gr * 150 + bl * 29) >> 8;
                        bl = gr = rd = l;
                    }
                    dst[(long)y * dw + x] = 0xFF000000u | (rd << 16) | (gr << 8) | bl;
                }
            }
        }

        private static double AreaReferencePsnr(TestImage src, FrameDecoder decoder, int dw, int dh)
        {
            double sx = (double)src.Width / dw;
            double sy = (double)src.Height / dh;
            uint* bits = (uint*)decoder.Bits;
            int stride = decoder.Stride / 4;
            double err = 0;
            long samples = 0;
            for (int y = 0; y < dh; y++)
            {
                double ya = y * sy;
                double yb = ya + sy;
                for (int x = 0; x < dw; x++)
                {
                    double xa = x * sx;
                    double xb = xa + sx;
                    double r = 0;
                    double g = 0;
                    double b = 0;
                    double total = 0;
                    for (int iy = (int)ya; iy < Math.Min(src.Height, (int)Math.Ceiling(yb)); iy++)
                    {
                        double wy = Math.Min(yb, iy + 1) - Math.Max(ya, iy);
                        if (wy <= 0) continue;
                        for (int ix = (int)xa; ix < Math.Min(src.Width, (int)Math.Ceiling(xb)); ix++)
                        {
                            double wx = Math.Min(xb, ix + 1) - Math.Max(xa, ix);
                            if (wx <= 0) continue;
                            uint p = src.Pixels[(long)iy * src.Width + ix];
                            double wgt = wx * wy;
                            b += (p & 0xFF) * wgt;
                            g += ((p >> 8) & 0xFF) * wgt;
                            r += ((p >> 16) & 0xFF) * wgt;
                            total += wgt;
                        }
                    }
                    uint d = bits[(long)y * stride + x];
                    double eb = b / total - (d & 0xFF);
                    double eg = g / total - ((d >> 8) & 0xFF);
                    double er = r / total - ((d >> 16) & 0xFF);
                    err += eb * eb + eg * eg + er * er;
                    samples += 3;
                }
            }
            return err <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / (err / samples));
        }

        private static void TestScaling(List<string> lines)
        {
            using (var img = MakeMixed(1920, 1080, 31))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                var settings = EncoderSettings.FromPreset(QualityPreset.Lossless);
                settings.ScalePercent = 50;
                var sw = Stopwatch.StartNew();
                byte[] body = encoder.Encode(img.Frame(), settings, 1, false);
                double ms = sw.Elapsed.TotalMilliseconds;
                var result = decoder.Decode(body, 0, body.Length);
                var problems = new List<string>();
                if (result.Width != 960 || result.Height != 540) problems.Add("kích thước " + result.Width + "x" + result.Height);
                IntPtr expected = Marshal.AllocHGlobal(960 * 540 * 4);
                try
                {
                    ReferenceHalf(img, (uint*)expected, 960, 540, false);
                    long bad = CompareAll(decoder, (uint*)expected, 960, 540);
                    if (bad != 0) problems.Add(bad + " điểm ảnh khác ảnh tham chiếu 2x2");
                    var change = new Rectangle(1001, 333, 37, 51);
                    PaintChange(img, change, 77);
                    byte[] delta = encoder.Encode(img.Frame(new[] { change }), settings, 2, false);
                    if (delta == null) problems.Add("không phát hiện thay đổi ở 50%");
                    else
                    {
                        decoder.Decode(delta, 0, delta.Length);
                        ReferenceHalf(img, (uint*)expected, 960, 540, false);
                        bad = CompareAll(decoder, (uint*)expected, 960, 540);
                        if (bad != 0) problems.Add(bad + " điểm ảnh sai sau cập nhật ở 50%");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(expected);
                }
                lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " thu nhỏ 50%: 1920x1080 → " + result.Width + "x" + result.Height + ", khớp tuyệt đối ảnh tham chiếu, " + body.Length + " byte, mã hóa " + F1(ms) + " ms"
                          + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
            }
            foreach (int percent in new[] { 75, 33, 25 })
            {
                using (var img = MakeMixed(1366, 768, 32))
                using (var encoder = new FrameEncoder())
                using (var decoder = new FrameDecoder())
                {
                    var settings = EncoderSettings.FromPreset(QualityPreset.Lossless);
                    settings.ScalePercent = percent;
                    var sw = Stopwatch.StartNew();
                    byte[] body = encoder.Encode(img.Frame(), settings, 1, false);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    var result = decoder.Decode(body, 0, body.Length);
                    int ew = (1366 * percent + 50) / 100;
                    int eh = (768 * percent + 50) / 100;
                    double psnr = AreaReferencePsnr(img, decoder, ew, eh);
                    bool ok = result.Width == ew && result.Height == eh && psnr >= 40;
                    lines.Add((ok ? "PASS" : "FAIL") + " thu nhỏ " + percent + "%: 1366x768 → " + result.Width + "x" + result.Height + " (mong đợi " + ew + "x" + eh + "), PSNR so với lọc vùng chính xác " + F1(psnr) + " dB, mã hóa " + F1(ms) + " ms");
                }
            }
        }

        private static void TestGrayscale(List<string> lines)
        {
            foreach (var preset in new[] { QualityPreset.Lossless, QualityPreset.Auto })
            {
                using (var img = MakeMixed(1366, 768, 41))
                using (var gray = new TestImage(1366, 768))
                using (var encoder = new FrameEncoder())
                using (var decoder = new FrameDecoder())
                {
                    for (long i = 0; i < (long)img.Width * img.Height; i++)
                    {
                        uint p = img.Pixels[i];
                        uint l = (((p >> 16) & 0xFF) * 77 + ((p >> 8) & 0xFF) * 150 + (p & 0xFF) * 29) >> 8;
                        gray.Pixels[i] = (l << 16) | (l << 8) | l;
                    }
                    var settings = EncoderSettings.FromPreset(preset);
                    settings.Grayscale = true;
                    byte[] body = encoder.Encode(img.Frame(), settings, 1, false);
                    decoder.Decode(body, 0, body.Length);
                    var parsed = Parse(body);
                    var v = Verify(decoder, gray.Pixels, gray.Width, parsed, true);
                    bool ok = v.Error == null && v.Mismatches == 0 && v.Psnr >= 30;
                    settings.Grayscale = false;
                    byte[] color = encoder.Encode(img.Frame(), settings, 2, false);
                    bool switched = color != null && (Parse(color).Flags & CapCodec.FlagKeyFrame) != 0;
                    lines.Add((ok && switched ? "PASS" : "FAIL") + " đen trắng " + preset + ": " + body.Length + " byte, " + CodecSummary(parsed) + ", lệch lossless " + v.Mismatches + ", PSNR JPEG " + (v.JpegSamples == 0 ? "-" : F1(v.Psnr) + " dB")
                              + ", tắt đen trắng → khung khóa " + (switched ? "có" : "không") + (v.Error == null ? "" : " | " + v.Error));
                }
            }
        }

        private static void TestQualityUpgrade(List<string> lines)
        {
            using (var img = MakePhoto(640, 360, 51))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                byte[] low = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Fast), 1, false);
                decoder.Decode(low, 0, low.Length);
                byte[] same = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Fast), 2, false);
                byte[] upgrade = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 3, false);
                bool ok = same == null && upgrade != null;
                long bad = -1;
                if (upgrade != null)
                {
                    decoder.Decode(upgrade, 0, upgrade.Length);
                    bad = CompareAll(decoder, img.Pixels, img.Width, img.Height);
                    ok &= bad == 0;
                }
                byte[] steady = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 4, false);
                ok &= steady == null;
                lines.Add((ok ? "PASS" : "FAIL") + " nâng chất lượng: chuyển Tốc độ → Lossless gửi lại vùng JPEG (" + (upgrade == null ? 0 : upgrade.Length) + " byte), sai khác sau nâng cấp " + bad + " điểm ảnh");
            }
        }

        private static byte[] BuildBody(int width, int height, byte flags, byte[] raw, Action<PacketWriter> writeRects, int rectCount)
        {
            var w = new PacketWriter(256);
            w.WriteInt(7).WriteUShort((ushort)width).WriteUShort((ushort)height).WriteByte(flags);
            if (raw != null && raw.Length > 0)
            {
                byte[] packed = Deflate.Compress(raw, 0, raw.Length);
                w.WriteInt(raw.Length).WriteInt(packed.Length).WriteRaw(packed);
            }
            else
            {
                w.WriteInt(0).WriteInt(0);
            }
            w.WriteUShort((ushort)rectCount);
            writeRects(w);
            return w.ToArray();
        }

        private static byte[] Patch(byte[] body, int offset, params byte[] values)
        {
            var copy = (byte[])body.Clone();
            for (int i = 0; i < values.Length; i++) copy[offset + i] = values[i];
            return copy;
        }

        private static void TestMalformed(List<string> lines)
        {
            byte[] valid;
            byte[] validLossless;
            using (var img = MakeMixed(300, 200, 61))
            using (var encoder = new FrameEncoder())
            using (var lossless = new FrameEncoder())
            {
                valid = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true);
                validLossless = lossless.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 1, true);
            }
            var parsed = Parse(valid);
            var parsedLossless = Parse(validLossless);
            ParsedRect firstPalette = parsed.Rects.Find(r => r.Codec == CapCodec.CodecPalette);
            ParsedRect firstJpeg = parsed.Rects.Find(r => r.Codec == CapCodec.CodecJpeg);
            ParsedRect firstRaw = parsedLossless.Rects.Find(r => r.Codec == CapCodec.CodecRaw);
            var cases = new List<(string, byte[])>
            {
                ("rỗng", new byte[0]),
                ("cắt phần đầu", Sub(valid, 10)),
                ("cắt byte cuối", Sub(valid, valid.Length - 1)),
                ("dư byte cuối", Append(valid, 1, 2, 3)),
                ("chiều rộng 0", Patch(valid, 4, 0, 0)),
                ("quá lớn", Patch(valid, 4, 0xFF, 0xFF, 0xFF, 0xFF)),
                ("cờ lạ", Patch(valid, 8, 0x80)),
                ("rawLength âm", Patch(valid, 9, 0xFF, 0xFF, 0xFF, 0xFF)),
                ("rawLength dài hơn thực tế", Patch(valid, 9, Le(parsed.RawLength + 1000))),
                ("compressedLength vượt dữ liệu", Patch(valid, 13, Le(valid.Length))),
                ("dữ liệu nén hỏng", Fill(valid, CapCodec.HeaderSize, Math.Min(parsed.CompressedLength, 64), 0xFF)),
                ("số vùng quá lớn", Patch(valid, parsed.RectCountOffset, 0xFF, 0xFF)),
                ("vùng ngoài khung", Patch(valid, parsed.Rects[0].HeaderOffset, 0xF0, 0xFF)),
                ("vùng rộng 0", Patch(valid, parsed.Rects[0].HeaderOffset + 4, 0, 0)),
                ("kiểu mã hóa lạ", Patch(valid, parsed.Rects[0].HeaderOffset + 8, 9)),
                ("bảng màu ngoài phạm vi", Patch(valid, firstPalette.DataOffset, Le(parsed.RawLength))),
                ("bảng màu độ dài âm", Patch(valid, firstPalette.DataOffset + 4, 0xFF, 0xFF, 0xFF, 0xFF)),
                ("JPEG hỏng", Fill(valid, firstJpeg.DataOffset + 4, firstJpeg.DataLength, 0x5A)),
                ("JPEG sai kích thước", Patch(valid, firstJpeg.HeaderOffset + 4, (byte)(firstJpeg.W - 1), (byte)((firstJpeg.W - 1) >> 8))),
                ("JPEG độ dài vượt", Patch(valid, firstJpeg.DataOffset, Le(valid.Length))),
                ("thô sai độ dài", Patch(validLossless, firstRaw.DataOffset + 4, Le(firstRaw.DataLength - 3))),
                ("chỉ số bảng màu vượt", BuildBody(2, 1, 1, new byte[] { 0, 10, 20, 30, 0xC0 }, w => w.WriteUShort(0).WriteUShort(0).WriteUShort(2).WriteUShort(1).WriteByte(CapCodec.CodecPalette).WriteInt(0).WriteInt(5), 1)),
                ("bảng màu cắt cụt", BuildBody(16, 4, 1, new byte[] { 3, 1, 2, 3, 4, 5, 6 }, w => w.WriteUShort(0).WriteUShort(0).WriteUShort(16).WriteUShort(4).WriteByte(CapCodec.CodecPalette).WriteInt(0).WriteInt(7), 1)),
                ("thiếu dữ liệu nén", BuildBody(4, 4, 1, null, w => w.WriteUShort(0).WriteUShort(0).WriteUShort(4).WriteUShort(4).WriteByte(CapCodec.CodecRaw).WriteInt(0).WriteInt(48), 1))
            };
            if (firstPalette.HeaderOffset == 0 || firstJpeg.HeaderOffset == 0 || firstRaw.HeaderOffset == 0)
            {
                lines.Add("FAIL dữ liệu hỏng: khung mẫu thiếu vùng bảng màu/JPEG/thô");
                return;
            }
            var failures = new List<string>();
            foreach (var c in cases)
            {
                using (var decoder = new FrameDecoder())
                {
                    try
                    {
                        decoder.Decode(c.Item2, 0, c.Item2.Length);
                        failures.Add(c.Item1 + ": không báo lỗi");
                    }
                    catch (ProtocolException)
                    {
                    }
                    catch (Exception ex)
                    {
                        failures.Add(c.Item1 + ": " + ex.GetType().Name);
                    }
                }
            }
            using (var decoder = new FrameDecoder())
            {
                try
                {
                    decoder.Decode(valid, 0, valid.Length);
                }
                catch (Exception ex)
                {
                    failures.Add("khung hợp lệ bị từ chối: " + ex.Message);
                }
            }
            lines.Add((failures.Count == 0 ? "PASS" : "FAIL") + " dữ liệu hỏng: " + (cases.Count - failures.Count) + "/" + cases.Count + " trường hợp ném ProtocolException"
                      + (failures.Count == 0 ? "" : " | " + string.Join("; ", failures)));
        }

        private static byte[] Le(int value) => new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) };

        private static byte[] Sub(byte[] data, int length)
        {
            var r = new byte[length];
            Buffer.BlockCopy(data, 0, r, 0, length);
            return r;
        }

        private static byte[] Append(byte[] data, params byte[] extra)
        {
            var r = new byte[data.Length + extra.Length];
            Buffer.BlockCopy(data, 0, r, 0, data.Length);
            Buffer.BlockCopy(extra, 0, r, data.Length, extra.Length);
            return r;
        }

        private static byte[] Fill(byte[] data, int offset, int count, byte value)
        {
            var r = (byte[])data.Clone();
            for (int i = 0; i < count && offset + i < r.Length; i++) r[offset + i] = value;
            return r;
        }

        private static void TestDecoderSurface(List<string> lines)
        {
            var problems = new List<string>();
            using (var decoder = new FrameDecoder())
            using (var encoder = new FrameEncoder())
            {
                if (decoder.Snapshot() != null) problems.Add("Snapshot trước khung đầu tiên phải trả về null");
                if (decoder.HBitmap != IntPtr.Zero) problems.Add("HBitmap phải bằng 0 khi chưa có khung");
                using (var a = MakeMixed(320, 200, 71))
                using (var b = MakeMixed(400, 250, 72))
                {
                    var settings = EncoderSettings.FromPreset(QualityPreset.Lossless);
                    byte[] first = encoder.Encode(a.Frame(), settings, 1, false);
                    var r1 = decoder.Decode(first, 0, first.Length);
                    IntPtr handle1 = decoder.HBitmap;
                    if (!r1.Resized || handle1 == IntPtr.Zero || decoder.Stride != 320 * 4) problems.Add("bề mặt đầu tiên sai");
                    using (Bitmap snap = decoder.Snapshot())
                    {
                        if (snap == null || snap.Width != 320 || snap.Height != 200) problems.Add("Snapshot sai kích thước");
                        else
                        {
                            Color c = snap.GetPixel(300, 20);
                            uint e = a.Pixels[20 * 320 + 300];
                            if (c.R != ((e >> 16) & 0xFF) || c.G != ((e >> 8) & 0xFF) || c.B != (e & 0xFF)) problems.Add("Snapshot sai màu");
                        }
                    }
                    byte[] second = encoder.Encode(b.Frame(), settings, 2, false);
                    var r2 = decoder.Decode(second, 0, second.Length);
                    if (!r2.Resized || decoder.Width != 400 || decoder.Height != 250 || decoder.HBitmap == IntPtr.Zero) problems.Add("đổi kích thước sai");
                    if (CompareAll(decoder, b.Pixels, 400, 250) != 0) problems.Add("nội dung sau đổi kích thước sai");
                    if (decoder.FramesDecoded != 2) problems.Add("FramesDecoded = " + decoder.FramesDecoded);
                    byte[] third = encoder.Encode(b.Frame(), settings, 3, true);
                    var r3 = decoder.Decode(third, 0, third.Length);
                    if (r3.Resized || !r3.KeyFrame) problems.Add("khung khóa cùng kích thước bị báo đổi kích thước");
                }
            }
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " bộ giải mã: DIB top-down 32-bpp, đổi kích thước, Snapshot, đếm khung"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }

        private static void TestTimings(List<string> lines)
        {
            var settings = EncoderSettings.FromPreset(QualityPreset.Auto);
            using (var ui = MakeMixed(1920, 1080, 81))
            {
                FillRect(ui, ui.Width / 2, ui.Height / 3, ui.Width / 3, ui.Height / 2, 0x00FFFFFF);
                MeasureFull(lines, "khung giao diện 1080p", ui, settings);
            }
            using (var photo = MakePhoto(1920, 1080, 82))
            {
                MeasureFull(lines, "khung ảnh chụp 1080p", photo, settings);
            }
            using (var img = MakeMixed(1920, 1080, 83))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                byte[] first = encoder.Encode(img.Frame(), settings, 1, false);
                decoder.Decode(first, 0, first.Length);
                double encodeTotal = 0;
                double decodeTotal = 0;
                long bytes = 0;
                int frames = 0;
                long wrong = 0;
                double worstPsnr = 99;
                const int rounds = 30;
                for (int i = 0; i < rounds; i++)
                {
                    var change = new Rectangle(300 + (i * 37) % 1200, 200 + (i * 53) % 700, 60, 14);
                    PaintChange(img, change, (uint)(i + 1));
                    var sw = Stopwatch.StartNew();
                    byte[] body = encoder.Encode(img.Frame(), settings, i + 2, false);
                    encodeTotal += sw.Elapsed.TotalMilliseconds;
                    if (body == null) continue;
                    sw.Restart();
                    decoder.Decode(body, 0, body.Length);
                    decodeTotal += sw.Elapsed.TotalMilliseconds;
                    bytes += body.Length;
                    frames++;
                    var v = Verify(decoder, img.Pixels, img.Width, Parse(body), false, TileUnion(change, img.Width, img.Height));
                    if (v.Error != null) wrong += 1000000;
                    wrong += v.Mismatches;
                    worstPsnr = Math.Min(worstPsnr, v.Psnr);
                }
                bool ok = frames == rounds && wrong == 0 && worstPsnr >= 25;
                lines.Add((ok ? "PASS" : "FAIL") + " tốc độ thay đổi nhỏ 1080p (so sánh toàn khung): mã hóa " + F2(encodeTotal / rounds) + " ms, giải mã " + F2(decodeTotal / Math.Max(1, frames)) + " ms, "
                          + (bytes / Math.Max(1, frames)) + " byte/khung, chỉ gửi ô bị đổi, sai khác lossless " + wrong + ", PSNR thấp nhất " + (worstPsnr >= 99 ? "-" : F1(worstPsnr) + " dB"));
            }
            using (var img = MakeMixed(1920, 1080, 84))
            using (var encoder = new FrameEncoder())
            {
                encoder.Encode(img.Frame(null, 3, 1), settings, 1, false);
                double total = 0;
                const int rounds = 30;
                for (int i = 0; i < rounds; i++)
                {
                    var change = new Rectangle(300 + (i * 37) % 1200, 200 + (i * 53) % 700, 60, 14);
                    PaintChange(img, change, (uint)(i + 1));
                    var sw = Stopwatch.StartNew();
                    encoder.Encode(img.Frame(new[] { change }, 3, i + 2), settings, i + 2, false);
                    total += sw.Elapsed.TotalMilliseconds;
                }
                lines.Add("PASS tốc độ thay đổi nhỏ 1080p có gợi ý vùng (như DXGI): mã hóa " + F2(total / rounds) + " ms");
            }
            using (var img = MakeMixed(1920, 1080, 85))
            using (var encoder = new FrameEncoder())
            {
                var half = EncoderSettings.FromPreset(QualityPreset.Auto);
                half.ScalePercent = 50;
                encoder.Encode(img.Frame(), half, 1, false);
                var sw = Stopwatch.StartNew();
                const int rounds = 10;
                long bytes = 0;
                for (int i = 0; i < rounds; i++) bytes += encoder.Encode(img.Frame(), half, i + 2, true).Length;
                lines.Add("PASS tốc độ khung đầy đủ 1080p thu nhỏ 50%: mã hóa " + F2(sw.Elapsed.TotalMilliseconds / rounds) + " ms, " + (bytes / rounds) + " byte/khung");
            }
            using (var img = MakeMixed(1920, 1080, 86))
            using (var encoder = new FrameEncoder())
            {
                encoder.Encode(img.Frame(), settings, 1, false);
                var sw = Stopwatch.StartNew();
                const int rounds = 30;
                for (int i = 0; i < rounds; i++) encoder.Encode(img.Frame(), settings, i + 2, false);
                lines.Add("PASS tốc độ khung không đổi 1080p (so sánh toàn khung): " + F2(sw.Elapsed.TotalMilliseconds / rounds) + " ms");
            }
        }

        private static void MeasureFull(List<string> lines, string name, TestImage img, EncoderSettings settings)
        {
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                byte[] warm = encoder.Encode(img.Frame(), settings, 1, true);
                decoder.Decode(warm, 0, warm.Length);
                const int rounds = 8;
                double encodeTotal = 0;
                double decodeTotal = 0;
                byte[] body = null;
                for (int i = 0; i < rounds; i++)
                {
                    var sw = Stopwatch.StartNew();
                    body = encoder.Encode(img.Frame(), settings, i + 2, true);
                    encodeTotal += sw.Elapsed.TotalMilliseconds;
                    sw.Restart();
                    decoder.Decode(body, 0, body.Length);
                    decodeTotal += sw.Elapsed.TotalMilliseconds;
                }
                var parsed = Parse(body);
                var v = Verify(decoder, img.Pixels, img.Width, parsed, true);
                bool ok = v.Error == null && v.Mismatches == 0 && v.Psnr >= 30;
                lines.Add((ok ? "PASS" : "FAIL") + " tốc độ " + name + " (Auto, toàn khung): mã hóa " + F2(encodeTotal / rounds) + " ms, giải mã " + F2(decodeTotal / rounds) + " ms, " + body.Length + " byte, " + CodecSummary(parsed)
                          + ", PSNR " + (v.JpegSamples == 0 ? "-" : F1(v.Psnr) + " dB") + (v.Error == null ? "" : " | " + v.Error));
            }
        }
    }
}
