using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;

namespace RemoteDesk
{
    public static unsafe partial class CodecSelfTest
    {
        private static int FindMarker(byte[] body, int start, int length, byte marker)
        {
            for (int i = start; i + 1 < start + length; i++)
            {
                if (body[i] == 0xFF && body[i + 1] == marker) return i;
            }
            return -1;
        }

        private static byte[] ReplaceJpeg(byte[] body, ParsedRect rect, byte[] payload)
        {
            int start = rect.DataOffset + 4;
            var result = new byte[body.Length - rect.DataLength + payload.Length];
            Buffer.BlockCopy(body, 0, result, 0, rect.DataOffset);
            result[rect.DataOffset] = (byte)payload.Length;
            result[rect.DataOffset + 1] = (byte)(payload.Length >> 8);
            result[rect.DataOffset + 2] = (byte)(payload.Length >> 16);
            result[rect.DataOffset + 3] = (byte)(payload.Length >> 24);
            Buffer.BlockCopy(payload, 0, result, start, payload.Length);
            Buffer.BlockCopy(body, start + rect.DataLength, result, start + payload.Length, body.Length - start - rect.DataLength);
            return result;
        }

        private static byte[] EncodeImage(int w, int h, ImageFormat format)
        {
            using (var bitmap = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, format);
                return stream.ToArray();
            }
        }

        private static void ExpectRejected(FrameDecoder decoder, List<string> problems, string name, byte[] body, double maxMs)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                decoder.Decode(body, 0, body.Length);
                problems.Add(name + ": không báo lỗi");
            }
            catch (ProtocolException)
            {
            }
            catch (Exception ex)
            {
                problems.Add(name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
            if (sw.Elapsed.TotalMilliseconds > maxMs) problems.Add(name + ": mất " + F1(sw.Elapsed.TotalMilliseconds) + " ms");
        }

        private static void TestAdversarial(List<string> lines)
        {
            var problems = new List<string>();
            byte[] valid;
            using (var img = MakeMixed(300, 200, 61))
            using (var encoder = new FrameEncoder())
            {
                valid = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true);
            }
            var parsed = Parse(valid);
            ParsedRect jpeg = parsed.Rects.Find(r => r.Codec == CapCodec.CodecJpeg);
            if (jpeg.HeaderOffset == 0)
            {
                lines.Add("FAIL dữ liệu tấn công: khung mẫu không có vùng JPEG");
                return;
            }
            int jpegStart = jpeg.DataOffset + 4;
            int sof = FindMarker(valid, jpegStart, jpeg.DataLength, 0xC0);
            int sos = FindMarker(valid, jpegStart, jpeg.DataLength, 0xDA);
            if (sof < 0 || sos < 0)
            {
                lines.Add("FAIL dữ liệu tấn công: không tìm thấy SOF0/SOS trong JPEG mẫu");
                return;
            }
            const int overdrawRects = 65535;
            byte[] overdraw = BuildBody(64, 64, 1, null, w =>
            {
                for (int i = 0; i < overdrawRects; i++) w.WriteUShort(0).WriteUShort(0).WriteUShort(64).WriteUShort(64).WriteByte(CapCodec.CodecSolid).WriteUInt(0xFF00FFu);
            }, overdrawRects);
            var bomb = new PacketWriter(64);
            bomb.WriteInt(1).WriteUShort(4000).WriteUShort(4000).WriteByte(1).WriteInt(40000000).WriteInt(100).WriteRaw(new byte[100]).WriteUShort(0);
            byte[] headerOnly = new byte[sos - jpegStart + 2];
            Buffer.BlockCopy(valid, jpegStart, headerOnly, 0, sos - jpegStart);
            headerOnly[headerOnly.Length - 2] = 0xFF;
            headerOnly[headerOnly.Length - 1] = 0xD9;
            byte[] longSegment = Sub(valid, valid.Length);
            longSegment[jpegStart + 4] = 0x7F;
            longSegment[jpegStart + 5] = 0xFF;
            var cases = new List<(string, byte[], double)>
            {
                ("65535 vùng chồng lên nhau", overdraw, 250),
                ("tỉ lệ nén phi lý (40 MB từ 100 byte)", bomb.ToArray(), 50),
                ("JPEG lũy tiến (SOF2)", Patch(valid, sof + 1, 0xC2), 50),
                ("JPEG số học (SOF9)", Patch(valid, sof + 1, 0xC9), 50),
                ("JPEG 12 bit", Patch(valid, sof + 4, 12), 50),
                ("JPEG 4 thành phần", Patch(valid, sof + 9, 4), 50),
                ("JPEG khai báo kích thước khác vùng", Patch(valid, sof + 5, (byte)((jpeg.H + 1) >> 8), (byte)(jpeg.H + 1)), 50),
                ("JPEG không có SOS", ReplaceJpeg(valid, jpeg, headerOnly), 50),
                ("JPEG có đoạn dài vượt dữ liệu", longSegment, 50),
                ("PNG đặt trong vùng JPEG", ReplaceJpeg(valid, jpeg, EncodeImage(jpeg.W, jpeg.H, ImageFormat.Png)), 50),
                ("BMP đặt trong vùng JPEG", ReplaceJpeg(valid, jpeg, EncodeImage(jpeg.W, jpeg.H, ImageFormat.Bmp)), 50),
                ("GIF đặt trong vùng JPEG", ReplaceJpeg(valid, jpeg, EncodeImage(jpeg.W, jpeg.H, ImageFormat.Gif)), 50)
            };
            long rawBefore;
            long rawAfter;
            using (var decoder = new FrameDecoder())
            {
                decoder.Decode(valid, 0, valid.Length);
                rawBefore = decoder.RawCapacity;
                foreach (var c in cases) ExpectRejected(decoder, problems, c.Item1, c.Item2, c.Item3);
                rawAfter = decoder.RawCapacity;
                try
                {
                    decoder.Decode(valid, 0, valid.Length);
                }
                catch (Exception ex)
                {
                    problems.Add("khung hợp lệ bị từ chối sau dữ liệu tấn công: " + ex.Message);
                }
            }
            if (rawAfter > Math.Max(rawBefore, 1 << 20)) problems.Add("bộ đệm dữ liệu thô bị phình lên " + rawAfter + " byte");
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " dữ liệu tấn công: " + (cases.Count - problems.Count) + "/" + cases.Count
                      + " trường hợp bị từ chối nhanh bằng ProtocolException (chồng vùng, bom nén, JPEG lũy tiến/số học/12 bit/sai kích thước, ảnh không phải JPEG), bộ đệm thô " + rawAfter + " byte"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }

        private static void TestDecoderDisposeRace(List<string> lines)
        {
            var problems = new List<string>();
            byte[] body;
            using (var img = MakeMixed(640, 360, 101))
            using (var encoder = new FrameEncoder())
            {
                body = encoder.Encode(img.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 1, true);
            }
            const int rounds = 25;
            long totalDecodes = 0;
            long totalReads = 0;
            for (int round = 0; round < rounds && problems.Count == 0; round++)
            {
                var decoder = new FrameDecoder();
                decoder.Decode(body, 0, body.Length);
                int stop = 0;
                long decodes = 0;
                long reads = 0;
                Exception decodeError = null;
                Exception readError = null;
                var decodeThread = new Thread(() =>
                {
                    try
                    {
                        while (Volatile.Read(ref stop) == 0)
                        {
                            decoder.Decode(body, 0, body.Length);
                            decodes++;
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    catch (Exception ex)
                    {
                        decodeError = ex;
                    }
                }) { IsBackground = true };
                var readThread = new Thread(() =>
                {
                    try
                    {
                        while (Volatile.Read(ref stop) == 0)
                        {
                            lock (decoder.SyncRoot)
                            {
                                IntPtr bits = decoder.Bits;
                                int w = decoder.Width;
                                int h = decoder.Height;
                                if (bits != IntPtr.Zero && w > 0 && h > 0)
                                {
                                    uint* p = (uint*)bits;
                                    if (((p[0] ^ p[(long)w * h - 1]) & 0xFF000000u) != 0) readError = new InvalidOperationException("kênh alpha không nhất quán");
                                    reads++;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        readError = ex;
                    }
                }) { IsBackground = true };
                decodeThread.Start();
                readThread.Start();
                Thread.Sleep(3 + round % 7);
                decoder.Dispose();
                lock (decoder.SyncRoot)
                {
                    if (decoder.Bits != IntPtr.Zero || decoder.HBitmap != IntPtr.Zero || decoder.Width != 0 || decoder.Height != 0 || decoder.Stride != 0)
                        problems.Add("sau Dispose vẫn còn bộ đệm (vòng " + round + ")");
                }
                Thread.Sleep(3);
                Volatile.Write(ref stop, 1);
                if (!decodeThread.Join(10000) || !readThread.Join(10000)) problems.Add("luồng thử không dừng (vòng " + round + ")");
                if (decodeError != null) problems.Add("luồng giải mã: " + decodeError.GetType().Name + ": " + decodeError.Message);
                if (readError != null) problems.Add("luồng đọc: " + readError.GetType().Name + ": " + readError.Message);
                if (decoder.Snapshot() != null) problems.Add("Snapshot sau Dispose phải trả về null");
                try
                {
                    decoder.Decode(body, 0, body.Length);
                    problems.Add("Decode sau Dispose không báo lỗi");
                }
                catch (ObjectDisposedException)
                {
                }
                totalDecodes += decodes;
                totalReads += reads;
            }
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " giải phóng bộ giải mã khi đang dùng: " + rounds + " vòng, " + totalDecodes + " lần giải mã và " + totalReads + " lần đọc song song, sau Dispose Bits/HBitmap/Width/Height = 0"
                      + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }

        private static void TestEncoderLimits(List<string> lines)
        {
            var problems = new List<string>();
            var parts = new List<string>();
            using (var photo = MakePhoto(3840, 2160, 111))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                var sw = Stopwatch.StartNew();
                byte[] body = encoder.Encode(photo.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true);
                double encodeMs = sw.Elapsed.TotalMilliseconds;
                var parsed = Parse(body);
                int jpegs = 0;
                int maxW = 0;
                int maxH = 0;
                foreach (var r in parsed.Rects)
                {
                    if (r.Codec != CapCodec.CodecJpeg) continue;
                    jpegs++;
                    maxW = Math.Max(maxW, r.W);
                    maxH = Math.Max(maxH, r.H);
                }
                sw.Restart();
                decoder.Decode(body, 0, body.Length);
                double decodeMs = sw.Elapsed.TotalMilliseconds;
                var v = Verify(decoder, photo.Pixels, photo.Width, parsed, true);
                if (jpegs == 0 || maxW > 2048 || maxH > 1024) problems.Add("vùng JPEG quá lớn " + maxW + "x" + maxH);
                if (v.Error != null || v.Mismatches != 0 || v.Psnr < 30) problems.Add("ảnh 4K sai: " + v.Error + " PSNR " + F1(v.Psnr));
                parts.Add("ảnh 4K: " + jpegs + " vùng JPEG, lớn nhất " + maxW + "x" + maxH + ", PSNR " + F1(v.Psnr) + " dB, mã hóa " + F1(encodeMs) + " ms, giải mã " + F1(decodeMs) + " ms, " + body.Length + " byte");
            }
            using (var photo = MakePhoto(640, 480, 112))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                var settings = EncoderSettings.FromPreset(QualityPreset.Lossless);
                byte[] normal;
                using (var reference = new FrameEncoder())
                {
                    normal = reference.Encode(photo.Frame(), settings, 1, true);
                }
                int limit = normal.Length / 2;
                encoder.MessageLimitBytes = limit;
                byte[] body = encoder.Encode(photo.Frame(), settings, 1, true);
                var parsed = Parse(body);
                decoder.Decode(body, 0, body.Length);
                var v = Verify(decoder, photo.Pixels, photo.Width, parsed, true);
                if (body.Length > limit || parsed.Count(CapCodec.CodecJpeg) == 0) problems.Add("Lossless vượt giới hạn không chuyển sang JPEG (" + body.Length + "/" + limit + " byte)");
                if (v.Error != null || v.Mismatches != 0 || v.Psnr < 30) problems.Add("Lossless hạ cấp giải mã sai: " + v.Error + " PSNR " + F1(v.Psnr));
                byte[] again = encoder.Encode(photo.Frame(), settings, 2, false);
                if (again != null) problems.Add("khung không đổi sau khi hạ cấp vẫn gửi " + again.Length + " byte");
                parts.Add("Lossless vượt giới hạn " + limit + " byte → " + body.Length + " byte (" + CodecSummary(parsed) + "), PSNR " + F1(v.Psnr) + " dB");
            }
            using (var wide = new TestImage(70000, 2))
            using (var encoder = new FrameEncoder())
            using (var decoder = new FrameDecoder())
            {
                PaintPhoto(wide, new Rectangle(0, 0, wide.Width, wide.Height), 113);
                byte[] body = encoder.Encode(wide.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true);
                var result = decoder.Decode(body, 0, body.Length);
                if (encoder.FrameWidth > 65535 || encoder.FrameWidth < 60000 || result.Width != encoder.FrameWidth || result.Height != encoder.FrameHeight)
                    problems.Add("khung quá rộng: " + encoder.FrameWidth + "x" + encoder.FrameHeight + " / giải mã " + result.Width + "x" + result.Height);
                parts.Add("khung 70000x2 tự thu nhỏ thành " + encoder.FrameWidth + "x" + encoder.FrameHeight);
            }
            lines.Add((problems.Count == 0 ? "PASS" : "FAIL") + " giới hạn bộ mã hóa: " + string.Join("; ", parts) + (problems.Count == 0 ? "" : " | " + string.Join("; ", problems)));
        }
    }
}
