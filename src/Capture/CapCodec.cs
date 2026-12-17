using System;
using System.Drawing.Imaging;

namespace RemoteDesk
{
    internal static class CapCodec
    {
        public const int TileSize = 64;
        public const int HeaderSize = 17;
        public const byte CodecSolid = 0;
        public const byte CodecPalette = 1;
        public const byte CodecJpeg = 2;
        public const byte CodecRaw = 3;
        public const byte FlagKeyFrame = 1;
        public const byte FlagSizeChanged = 2;
        public const long MaxPixels = 80L * 1024 * 1024;

        private static readonly object JpegLock = new object();
        private static ImageCodecInfo _jpegCodec;

        public static int PaletteBits(int count) => count <= 2 ? 1 : count <= 4 ? 2 : count <= 16 ? 4 : 8;

        public static int PaletteRowBytes(int width, int bits) => (width * bits + 7) >> 3;

        public static ImageCodecInfo JpegCodec
        {
            get
            {
                var codec = _jpegCodec;
                if (codec != null) return codec;
                lock (JpegLock)
                {
                    if (_jpegCodec == null)
                    {
                        foreach (var c in ImageCodecInfo.GetImageEncoders())
                        {
                            if (string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
                            {
                                _jpegCodec = c;
                                break;
                            }
                        }
                        if (_jpegCodec == null) throw new NotSupportedException("Không tìm thấy bộ mã hóa JPEG của hệ thống");
                    }
                    return _jpegCodec;
                }
            }
        }

        public static unsafe void PutUInt16(byte* p, int value)
        {
            p[0] = (byte)value;
            p[1] = (byte)(value >> 8);
        }

        public static unsafe void PutInt32(byte* p, int value)
        {
            p[0] = (byte)value;
            p[1] = (byte)(value >> 8);
            p[2] = (byte)(value >> 16);
            p[3] = (byte)(value >> 24);
        }

        public static unsafe int GetUInt16(byte* p) => p[0] | (p[1] << 8);

        public static unsafe int GetInt32(byte* p) => p[0] | (p[1] << 8) | (p[2] << 16) | (p[3] << 24);
    }
}
