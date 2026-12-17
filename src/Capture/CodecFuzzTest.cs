using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Security;

namespace RemoteDesk
{
    public static unsafe partial class CodecSelfTest
    {
        private const int FuzzIterations = 30000;

        private static readonly int[] InterestingValues = { 0, 1, 2, 3, 7, 8, 15, 16, 63, 64, 65, 127, 128, 255, 256, 4095, 4096, 0x7FFF, 0x8000, 0xFFFF, 0x10000, 0x7FFFFFFF, int.MinValue, -1, -2 };

        private sealed class FuzzSeed
        {
            public string Name;
            public byte[] Body;
            public ParsedFrame Parsed;
            public byte[] Raw;
        }

        private static FuzzSeed MakeSeed(string name, byte[] body)
        {
            var parsed = Parse(body);
            byte[] raw = parsed.RawLength > 0 ? Deflate.Decompress(body, CapCodec.HeaderSize, parsed.CompressedLength, parsed.RawLength) : new byte[0];
            return new FuzzSeed { Name = name, Body = body, Parsed = parsed, Raw = raw };
        }

        private static byte[] PaletteBody(int w, int h, int colors, uint seed)
        {
            int bits = CapCodec.PaletteBits(colors);
            int rowBytes = CapCodec.PaletteRowBytes(w, bits);
            var raw = new byte[1 + colors * 3 + rowBytes * h];
            raw[0] = (byte)(colors - 1);
            uint state = seed | 1u;
            for (int i = 1; i < 1 + colors * 3; i++) raw[i] = (byte)NextRandom(ref state);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int index = (int)(NextRandom(ref state) % (uint)colors);
                    int bitPos = x * bits;
                    raw[1 + colors * 3 + y * rowBytes + (bitPos >> 3)] |= (byte)(index << (8 - bits - (bitPos & 7)));
                }
            }
            return BuildBody(w, h, 1, raw, wr => wr.WriteUShort(0).WriteUShort(0).WriteUShort((ushort)w).WriteUShort((ushort)h).WriteByte(CapCodec.CodecPalette).WriteInt(0).WriteInt(raw.Length), 1);
        }

        private static List<FuzzSeed> BuildFuzzCorpus()
        {
            var seeds = new List<FuzzSeed>();
            using (var mixed = MakeMixed(300, 200, 91))
            using (var photo = MakePhoto(150, 90, 92))
            {
                using (var encoder = new FrameEncoder())
                {
                    seeds.Add(MakeSeed("Auto", encoder.Encode(mixed.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true)));
                    using (var changed = mixed.Clone())
                    {
                        PaintChange(changed, new Rectangle(70, 40, 90, 60), 93);
                        byte[] delta = encoder.Encode(changed.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 2, false);
                        if (delta != null) seeds.Add(MakeSeed("Auto từng phần", delta));
                    }
                }
                using (var encoder = new FrameEncoder())
                {
                    seeds.Add(MakeSeed("Lossless", encoder.Encode(mixed.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 1, true)));
                }
                using (var encoder = new FrameEncoder())
                {
                    var gray = EncoderSettings.FromPreset(QualityPreset.Fast);
                    gray.Grayscale = true;
                    gray.ScalePercent = 50;
                    seeds.Add(MakeSeed("Fast đen trắng 50%", encoder.Encode(mixed.Frame(), gray, 1, true)));
                }
                using (var encoder = new FrameEncoder())
                {
                    seeds.Add(MakeSeed("Ảnh chụp High", encoder.Encode(photo.Frame(), EncoderSettings.FromPreset(QualityPreset.High), 1, true)));
                }
                using (var encoder = new FrameEncoder())
                {
                    seeds.Add(MakeSeed("Ảnh chụp Lossless", encoder.Encode(photo.Frame(), EncoderSettings.FromPreset(QualityPreset.Lossless), 1, true)));
                }
            }
            seeds.Add(MakeSeed("Bảng màu 2", PaletteBody(13, 7, 2, 94)));
            seeds.Add(MakeSeed("Bảng màu 4", PaletteBody(11, 5, 4, 95)));
            seeds.Add(MakeSeed("Bảng màu 16", PaletteBody(9, 9, 16, 96)));
            seeds.Add(MakeSeed("Bảng màu 200", PaletteBody(17, 6, 200, 97)));
            using (var tiny = new TestImage(1, 1))
            using (var encoder = new FrameEncoder())
            {
                tiny.Pixels[0] = 0x00123456;
                seeds.Add(MakeSeed("1x1", encoder.Encode(tiny.Frame(), EncoderSettings.FromPreset(QualityPreset.Auto), 1, true)));
            }
            return seeds;
        }

        private static int Pick(ref uint state, int max) => max <= 0 ? 0 : (int)(NextRandom(ref state) % (uint)max);

        private static int Interesting(ref uint state, int related)
        {
            int choice = Pick(ref state, InterestingValues.Length + 4);
            if (choice < InterestingValues.Length) return InterestingValues[choice];
            return related + choice - InterestingValues.Length - 2;
        }

        private static void Put16(byte[] data, int offset, int value)
        {
            if (offset < 0 || offset + 2 > data.Length) return;
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
        }

        private static void Put32(byte[] data, int offset, int value)
        {
            if (offset < 0 || offset + 4 > data.Length) return;
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static int Get32(byte[] data, int offset) => data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

        private static byte[] RebuildWithRaw(FuzzSeed seed, byte[] raw, int declaredRawLength)
        {
            byte[] packed = raw.Length > 0 ? Deflate.Compress(raw, 0, raw.Length) : new byte[0];
            int tailStart = CapCodec.HeaderSize + seed.Parsed.CompressedLength;
            int tailLength = seed.Body.Length - tailStart;
            var body = new byte[CapCodec.HeaderSize + packed.Length + tailLength];
            Buffer.BlockCopy(seed.Body, 0, body, 0, CapCodec.HeaderSize);
            Put32(body, 9, declaredRawLength);
            Put32(body, 13, packed.Length);
            Buffer.BlockCopy(packed, 0, body, CapCodec.HeaderSize, packed.Length);
            Buffer.BlockCopy(seed.Body, tailStart, body, CapCodec.HeaderSize + packed.Length, tailLength);
            return body;
        }

        private static byte[] MutateRaw(FuzzSeed seed, ref uint state, out string description)
        {
            if (seed.Raw.Length == 0)
            {
                description = "không có dữ liệu thô";
                return (byte[])seed.Body.Clone();
            }
            byte[] raw = (byte[])seed.Raw.Clone();
            int mode = Pick(ref state, 4);
            if (mode == 0)
            {
                int count = 1 + Pick(ref state, 8);
                for (int i = 0; i < count; i++) raw[Pick(ref state, raw.Length)] = (byte)NextRandom(ref state);
                description = "sửa " + count + " byte dữ liệu thô";
            }
            else if (mode == 1)
            {
                var slices = seed.Parsed.Rects.FindAll(r => r.Codec == CapCodec.CodecPalette);
                if (slices.Count > 0)
                {
                    int sliceOffset = Get32(seed.Body, slices[Pick(ref state, slices.Count)].DataOffset);
                    raw[sliceOffset] = (byte)NextRandom(ref state);
                    description = "đổi số màu của bảng màu";
                }
                else
                {
                    raw[Pick(ref state, raw.Length)] ^= 0xFF;
                    description = "đảo một byte dữ liệu thô";
                }
            }
            else if (mode == 2)
            {
                int keep = Pick(ref state, raw.Length);
                raw = Sub(raw, keep);
                description = "cắt dữ liệu thô còn " + keep + " byte";
            }
            else
            {
                var longer = new byte[raw.Length + 1 + Pick(ref state, 512)];
                Buffer.BlockCopy(raw, 0, longer, 0, raw.Length);
                for (int i = raw.Length; i < longer.Length; i++) longer[i] = (byte)NextRandom(ref state);
                raw = longer;
                description = "kéo dài dữ liệu thô thành " + raw.Length + " byte";
            }
            bool consistent = Pick(ref state, 3) != 0;
            if (!consistent) description += ", giữ rawLength cũ";
            return RebuildWithRaw(seed, raw, consistent ? raw.Length : seed.Parsed.RawLength);
        }

        private static byte[] MutateBytes(byte[] body, ref uint state, out string description)
        {
            if (body.Length == 0)
            {
                description = "khung rỗng";
                return body;
            }
            int op = Pick(ref state, 4);
            if (op == 0)
            {
                int flips = 1 + Pick(ref state, 4);
                for (int i = 0; i < flips; i++) body[Pick(ref state, body.Length)] ^= (byte)(1 << Pick(ref state, 8));
                description = "đảo " + flips + " bit";
            }
            else if (op == 1)
            {
                int count = 1 + Pick(ref state, 6);
                for (int i = 0; i < count; i++) body[Pick(ref state, body.Length)] = (byte)NextRandom(ref state);
                description = "ghi " + count + " byte ngẫu nhiên";
            }
            else if (op == 2)
            {
                int at = Pick(ref state, body.Length - 1);
                int v = Interesting(ref state, body.Length);
                Put16(body, at, v);
                description = "ghi số 16 bit " + v + " tại " + at;
            }
            else
            {
                int at = Pick(ref state, body.Length - 3);
                int v = Interesting(ref state, body.Length);
                Put32(body, at, v);
                description = "ghi số 32 bit " + v + " tại " + at;
            }
            return body;
        }

        private static byte[] Mutate(FuzzSeed seed, List<FuzzSeed> corpus, ref uint state, out string description)
        {
            byte[] body = (byte[])seed.Body.Clone();
            var parsed = seed.Parsed;
            int op = Pick(ref state, 11);
            if (op == 0) return MutateBytes(body, ref state, out description);
            if (op == 1)
            {
                int length = Pick(ref state, body.Length);
                description = "cắt còn " + length + " byte";
                return Sub(body, length);
            }
            if (op == 2)
            {
                var tail = new byte[1 + Pick(ref state, 64)];
                for (int i = 0; i < tail.Length; i++) tail[i] = (byte)NextRandom(ref state);
                description = "thêm " + tail.Length + " byte";
                return Append(body, tail);
            }
            if (op == 3)
            {
                int field = Pick(ref state, 5);
                int v = Interesting(ref state, field == 3 ? parsed.RawLength : field == 4 ? parsed.CompressedLength : field == 0 ? parsed.Width : parsed.Height);
                if (field == 0) Put16(body, 4, v);
                else if (field == 1) Put16(body, 6, v);
                else if (field == 2) body[8] = (byte)v;
                else Put32(body, field == 3 ? 9 : 13, v);
                description = "sửa trường đầu khung #" + field + " = " + v;
                return body;
            }
            if ((op == 4 || op == 5) && parsed.Rects.Count > 0)
            {
                var r = parsed.Rects[Pick(ref state, parsed.Rects.Count)];
                if (op == 4)
                {
                    int field = Pick(ref state, 5);
                    if (field == 4)
                    {
                        body[r.HeaderOffset + 8] = (byte)Pick(ref state, 6);
                        description = "đổi kiểu mã hóa vùng thành " + body[r.HeaderOffset + 8];
                    }
                    else
                    {
                        int v = Interesting(ref state, field == 0 ? parsed.Width - r.W : field == 1 ? parsed.Height - r.H : field == 2 ? r.W : r.H);
                        Put16(body, r.HeaderOffset + field * 2, v);
                        description = "sửa đầu vùng #" + field + " = " + v;
                    }
                }
                else
                {
                    int field = Pick(ref state, 2);
                    int v = Interesting(ref state, field == 0 ? r.DataLength : parsed.RawLength);
                    Put32(body, r.DataOffset + field * 4, v);
                    description = "sửa dữ liệu vùng kiểu " + r.Codec + " #" + field + " = " + v;
                }
                return body;
            }
            if (op == 6 || op == 7) return MutateRaw(seed, ref state, out description);
            if (op == 8)
            {
                var jpeg = parsed.Rects.Find(x => x.Codec == CapCodec.CodecJpeg);
                if (jpeg.HeaderOffset > 0 && jpeg.DataLength > 0)
                {
                    int start = jpeg.DataOffset + 4;
                    int span = Pick(ref state, 3) == 0 ? jpeg.DataLength : Math.Min(jpeg.DataLength, 700);
                    int count = 1 + Pick(ref state, 4);
                    for (int i = 0; i < count; i++)
                    {
                        int at = start + Pick(ref state, span);
                        body[at] = Pick(ref state, 2) == 0 ? (byte)NextRandom(ref state) : (byte)(body[at] ^ (1 << Pick(ref state, 8)));
                    }
                    description = "sửa " + count + " byte trong JPEG";
                    return body;
                }
            }
            if (op == 9)
            {
                var other = corpus[Pick(ref state, corpus.Count)];
                int from = Pick(ref state, other.Body.Length);
                int length = 1 + Pick(ref state, Math.Min(256, other.Body.Length - from));
                int to = Pick(ref state, body.Length);
                int copy = Math.Min(length, body.Length - to);
                Buffer.BlockCopy(other.Body, from, body, to, copy);
                description = "ghép " + copy + " byte từ mẫu " + other.Name;
                return body;
            }
            return MutateBytes(body, ref state, out description);
        }

        [HandleProcessCorruptedStateExceptions]
        [SecurityCritical]
        private static void TestFuzz(List<string> lines)
        {
            var corpus = BuildFuzzCorpus();
            uint state = 0x9E3779B9u;
            int accepted = 0;
            int rejected = 0;
            int controls = 0;
            int unexpected = 0;
            var failures = new List<string>();
            double slowestMs = 0;
            string slowest = "";
            var total = Stopwatch.StartNew();
            var one = new Stopwatch();
            FrameDecoder decoder = new FrameDecoder();
            try
            {
                for (int i = 0; i < FuzzIterations; i++)
                {
                    if (i % 500 == 0)
                    {
                        decoder.Dispose();
                        decoder = new FrameDecoder();
                    }
                    var seed = corpus[Pick(ref state, corpus.Count)];
                    byte[] body = Mutate(seed, corpus, ref state, out string description);
                    if (Pick(ref state, 4) == 0)
                    {
                        body = MutateBytes(body, ref state, out string extra);
                        description += " + " + extra;
                    }
                    one.Restart();
                    try
                    {
                        decoder.Decode(body, 0, body.Length);
                        accepted++;
                    }
                    catch (ProtocolException)
                    {
                        rejected++;
                    }
                    catch (Exception ex)
                    {
                        unexpected++;
                        if (failures.Count < 6) failures.Add(seed.Name + " / " + description + ": " + ex.GetType().Name + ": " + ex.Message);
                    }
                    double ms = one.Elapsed.TotalMilliseconds;
                    if (ms > slowestMs)
                    {
                        slowestMs = ms;
                        slowest = seed.Name + " / " + description;
                    }
                    if (i % 97 == 0)
                    {
                        var control = corpus[Pick(ref state, corpus.Count)];
                        try
                        {
                            decoder.Decode(control.Body, 0, control.Body.Length);
                            controls++;
                        }
                        catch (Exception ex)
                        {
                            unexpected++;
                            if (failures.Count < 6) failures.Add("khung hợp lệ " + control.Name + " bị từ chối sau dữ liệu hỏng: " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                    if (i % 5000 == 4999) GC.Collect();
                }
            }
            finally
            {
                decoder.Dispose();
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            bool ok = unexpected == 0 && rejected > FuzzIterations / 2 && controls > 0;
            lines.Add((ok ? "PASS" : "FAIL") + " fuzz bộ giải mã: " + FuzzIterations + " khung biến đổi từ " + corpus.Count + " mẫu trong " + F1(total.Elapsed.TotalSeconds) + " s, " + rejected + " bị từ chối bằng ProtocolException, "
                      + accepted + " vẫn hợp lệ, " + controls + " khung đối chứng giải mã đúng, " + unexpected + " lỗi khác loại; chậm nhất " + F1(slowestMs) + " ms (" + slowest + ")"
                      + (failures.Count == 0 ? "" : " | " + string.Join("; ", failures)));
        }
    }
}
