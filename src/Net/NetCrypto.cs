using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    internal static class NetBytes
    {
        public static readonly byte[] Empty = new byte[0];

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static bool FixedTimeEquals(byte[] a, int aOffset, byte[] b, int bOffset, int length)
        {
            if (a == null || b == null || length < 0) return false;
            if (aOffset < 0 || bOffset < 0 || aOffset + length > a.Length || bOffset + length > b.Length) return false;
            int diff = 0;
            for (int i = 0; i < length; i++) diff |= a[aOffset + i] ^ b[bOffset + i];
            return diff == 0;
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            return FixedTimeEquals(a, 0, b, 0, a.Length);
        }

        public static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            return FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong ToBigEndian(ulong value)
        {
            if (!BitConverter.IsLittleEndian) return value;
            value = ((value & 0x00000000FFFFFFFFUL) << 32) | ((value & 0xFFFFFFFF00000000UL) >> 32);
            value = ((value & 0x0000FFFF0000FFFFUL) << 16) | ((value & 0xFFFF0000FFFF0000UL) >> 16);
            value = ((value & 0x00FF00FF00FF00FFUL) << 8) | ((value & 0xFF00FF00FF00FF00UL) >> 8);
            return value;
        }

        public static void WriteUInt64BE(byte[] buffer, int offset, ulong value)
        {
            for (int i = 7; i >= 0; i--)
            {
                buffer[offset + i] = (byte)value;
                value >>= 8;
            }
        }

        public static void WriteUInt32BE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        public static void WriteUInt32LE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        public static uint ReadUInt32LE(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
        }

        public static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            foreach (var p in parts) total += p == null ? 0 : p.Length;
            var result = new byte[total];
            int pos = 0;
            foreach (var p in parts)
            {
                if (p == null || p.Length == 0) continue;
                Buffer.BlockCopy(p, 0, result, pos, p.Length);
                pos += p.Length;
            }
            return result;
        }

        public static byte[] Sha256(params byte[][] parts)
        {
            using (var sha = SHA256.Create())
            {
                foreach (var p in parts)
                {
                    if (p != null && p.Length > 0) sha.TransformBlock(p, 0, p.Length, null, 0);
                }
                sha.TransformFinalBlock(Empty, 0, 0);
                return sha.Hash;
            }
        }

        public static byte[] HmacSha256(byte[] key, params byte[][] parts)
        {
            using (var mac = new HMACSHA256(key))
            {
                foreach (var p in parts)
                {
                    if (p != null && p.Length > 0) mac.TransformBlock(p, 0, p.Length, null, 0);
                }
                mac.TransformFinalBlock(Empty, 0, 0);
                return mac.Hash;
            }
        }

        public static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

        public static unsafe void Xor(byte* destination, byte* source, byte* key, int count)
        {
            int i = 0;
            for (; i + 32 <= count; i += 32)
            {
                *(ulong*)(destination + i) = *(ulong*)(source + i) ^ *(ulong*)(key + i);
                *(ulong*)(destination + i + 8) = *(ulong*)(source + i + 8) ^ *(ulong*)(key + i + 8);
                *(ulong*)(destination + i + 16) = *(ulong*)(source + i + 16) ^ *(ulong*)(key + i + 16);
                *(ulong*)(destination + i + 24) = *(ulong*)(source + i + 24) ^ *(ulong*)(key + i + 24);
            }
            for (; i + 8 <= count; i += 8)
            {
                *(ulong*)(destination + i) = *(ulong*)(source + i) ^ *(ulong*)(key + i);
            }
            for (; i < count; i++)
            {
                destination[i] = (byte)(source[i] ^ key[i]);
            }
        }
    }

    internal sealed unsafe class NetHmac : IDisposable
    {
        public const int DigestBytes = 32;
        private static readonly object AlgorithmLock = new object();
        private static IntPtr _algorithm;
        private static int _algorithmReady;
        private static int _reusableSupport;

        private readonly byte[] _key;
        private readonly byte[] _digest = new byte[DigestBytes];
        private NetHashHandle _reusable;
        private HMACSHA256 _managed;
        private bool _disposed;

        public NetHmac(byte[] key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            _key = (byte[])key.Clone();
            IntPtr algorithm = Algorithm();
            if (algorithm == IntPtr.Zero)
            {
                _managed = new HMACSHA256(_key);
                return;
            }
            if (Volatile.Read(ref _reusableSupport) >= 0)
            {
                NetHashHandle handle = null;
                int status;
                try
                {
                    status = NetNative.BCryptCreateHash(algorithm, out handle, IntPtr.Zero, 0, _key, _key.Length, NetNative.BcryptHashReusableFlag);
                }
                catch (Exception)
                {
                    status = -1;
                }
                if (status == 0 && handle != null && !handle.IsInvalid)
                {
                    _reusable = handle;
                    Volatile.Write(ref _reusableSupport, 1);
                }
                else
                {
                    handle?.Dispose();
                    Volatile.Write(ref _reusableSupport, -1);
                }
            }
        }

        public byte[] Digest => _digest;

        public void Compute(byte[] first, int firstOffset, int firstCount, byte[] second, int secondOffset, int secondCount)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NetHmac));
            if (_managed != null)
            {
                _managed.Initialize();
                if (firstCount > 0) _managed.TransformBlock(first, firstOffset, firstCount, null, 0);
                if (secondCount > 0) _managed.TransformBlock(second, secondOffset, secondCount, null, 0);
                _managed.TransformFinalBlock(NetBytes.Empty, 0, 0);
                Buffer.BlockCopy(_managed.Hash, 0, _digest, 0, DigestBytes);
                return;
            }
            if (_reusable != null)
            {
                Run(_reusable, first, firstOffset, firstCount, second, secondOffset, secondCount);
                return;
            }
            NetHashHandle handle;
            int status = NetNative.BCryptCreateHash(Algorithm(), out handle, IntPtr.Zero, 0, _key, _key.Length, 0);
            if (status != 0 || handle == null || handle.IsInvalid)
            {
                handle?.Dispose();
                throw new CryptographicException(status);
            }
            using (handle)
            {
                Run(handle, first, firstOffset, firstCount, second, secondOffset, secondCount);
            }
        }

        private void Run(NetHashHandle handle, byte[] first, int firstOffset, int firstCount, byte[] second, int secondOffset, int secondCount)
        {
            fixed (byte* pFirst = first)
            fixed (byte* pSecond = second)
            fixed (byte* pDigest = _digest)
            {
                int status = 0;
                if (firstCount > 0) status = NetNative.BCryptHashData(handle, pFirst + firstOffset, firstCount, 0);
                if (status == 0 && secondCount > 0) status = NetNative.BCryptHashData(handle, pSecond + secondOffset, secondCount, 0);
                if (status == 0) status = NetNative.BCryptFinishHash(handle, pDigest, DigestBytes, 0);
                if (status != 0) throw new CryptographicException(status);
            }
        }

        private static IntPtr Algorithm()
        {
            if (Volatile.Read(ref _algorithmReady) != 0) return _algorithm;
            lock (AlgorithmLock)
            {
                if (_algorithmReady != 0) return _algorithm;
                try
                {
                    IntPtr handle;
                    if (NetNative.BCryptOpenAlgorithmProvider(out handle, "SHA256", null, NetNative.BcryptAlgHandleHmacFlag) == 0) _algorithm = handle;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không dùng được BCrypt, chuyển sang HMAC dự phòng: " + ex.Message);
                }
                Volatile.Write(ref _algorithmReady, 1);
                return _algorithm;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _reusable?.Dispose();
            _managed?.Dispose();
        }
    }

    internal sealed unsafe class NetCipher : IDisposable
    {
        public const int TagBytes = 16;
        public const int KeyBytes = 32;
        private const int ChunkBytes = 64 * 1024;

        private readonly SymmetricAlgorithm _aes;
        private readonly ICryptoTransform _ecb;
        private readonly NetHmac _mac;
        private readonly byte[] _counterBlocks = new byte[ChunkBytes];
        private readonly byte[] _keystream = new byte[ChunkBytes];
        private readonly byte[] _macHeader = new byte[12];
        private ulong _counter;
        private bool _disposed;

        public NetCipher(byte[] encryptionKey, byte[] macKey)
        {
            if (encryptionKey == null || encryptionKey.Length != KeyBytes) throw new ArgumentException("encryptionKey");
            if (macKey == null || macKey.Length != KeyBytes) throw new ArgumentException("macKey");
            _aes = Aes.Create();
            _aes.KeySize = 256;
            _aes.Mode = CipherMode.ECB;
            _aes.Padding = PaddingMode.None;
            _aes.Key = encryptionKey;
            _ecb = _aes.CreateEncryptor();
            _mac = new NetHmac(macKey);
        }

        public ulong Counter => _counter;

        public void Seal(byte type, byte[] body, int bodyOffset, int bodyCount, byte[] output, int outputOffset)
        {
            int length = bodyCount + 1;
            ulong n = _counter;
            fixed (byte* pBody = body)
            fixed (byte* pOut = output)
            fixed (byte* pKs = _keystream)
            {
                for (int done = 0; done < length;)
                {
                    int take = Math.Min(ChunkBytes, length - done);
                    GenerateKeystream(n, done >> 4, (take + 15) >> 4);
                    byte* destination = pOut + outputOffset + done;
                    if (done == 0)
                    {
                        destination[0] = (byte)(type ^ pKs[0]);
                        if (take > 1) NetBytes.Xor(destination + 1, pBody + bodyOffset, pKs + 1, take - 1);
                    }
                    else
                    {
                        NetBytes.Xor(destination, pBody + bodyOffset + done - 1, pKs, take);
                    }
                    done += take;
                }
            }
            ComputeTag(n, output, outputOffset, length);
            Buffer.BlockCopy(_mac.Digest, 0, output, outputOffset + length, TagBytes);
            _counter = n + 1;
        }

        public bool Verify(byte[] data, int offset, int length)
        {
            ComputeTag(_counter, data, offset, length);
            return NetBytes.FixedTimeEquals(_mac.Digest, 0, data, offset + length, TagBytes);
        }

        public byte[] Open(byte[] data, int offset, int length, out byte type)
        {
            ulong n = _counter;
            var body = new byte[length - 1];
            type = 0;
            fixed (byte* pIn = data)
            fixed (byte* pBody = body)
            fixed (byte* pKs = _keystream)
            {
                for (int done = 0; done < length;)
                {
                    int take = Math.Min(ChunkBytes, length - done);
                    GenerateKeystream(n, done >> 4, (take + 15) >> 4);
                    byte* source = pIn + offset + done;
                    if (done == 0)
                    {
                        type = (byte)(source[0] ^ pKs[0]);
                        if (take > 1) NetBytes.Xor(pBody, source + 1, pKs + 1, take - 1);
                    }
                    else
                    {
                        NetBytes.Xor(pBody + done - 1, source, pKs, take);
                    }
                    done += take;
                }
            }
            _counter = n + 1;
            return body;
        }

        private void GenerateKeystream(ulong n, int firstBlock, int blocks)
        {
            ulong nonce = NetBytes.ToBigEndian(n);
            fixed (byte* pCounter = _counterBlocks)
            {
                ulong* q = (ulong*)pCounter;
                for (int i = 0; i < blocks; i++)
                {
                    q[0] = nonce;
                    q[1] = NetBytes.ToBigEndian((ulong)(firstBlock + i));
                    q += 2;
                }
            }
            int bytes = blocks << 4;
            int produced = _ecb.TransformBlock(_counterBlocks, 0, bytes, _keystream, 0);
            if (produced != bytes) throw new CryptographicException("AES keystream");
        }

        private void ComputeTag(ulong n, byte[] data, int offset, int length)
        {
            NetBytes.WriteUInt64BE(_macHeader, 0, n);
            NetBytes.WriteUInt32BE(_macHeader, 8, (uint)length);
            _mac.Compute(_macHeader, 0, _macHeader.Length, data, offset, length);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _ecb.Dispose(); } catch { }
            try { _aes.Dispose(); } catch { }
            try { _mac.Dispose(); } catch { }
        }
    }

    internal static class NetSpake2
    {
        public const int ElementBytes = 256;
        public const int ScalarSourceBytes = 40;
        public const string PrimeHex =
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
            "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
            "15728E5A8AACAA68FFFFFFFFFFFFFFFF";

        public static readonly BigInteger P = FromBigEndian(HexToBytes(PrimeHex), 0, PrimeHex.Length / 2);
        public static readonly BigInteger Q = (P - BigInteger.One) / 2;
        public static readonly BigInteger G = new BigInteger(2);
        private static readonly BigInteger PMinusOne = P - BigInteger.One;

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, PasswordElements> Cache = new Dictionary<string, PasswordElements>(StringComparer.Ordinal);
        private static BigInteger _m;
        private static BigInteger _n;
        private static bool _ready;

        public sealed class PasswordElements
        {
            public BigInteger W;
            public BigInteger Mw;
            public BigInteger Nw;
            public BigInteger MwInverse;
            public BigInteger NwInverse;
        }

        public static BigInteger M
        {
            get
            {
                EnsureGenerators();
                return _m;
            }
        }

        public static BigInteger N
        {
            get
            {
                EnsureGenerators();
                return _n;
            }
        }

        private static void EnsureGenerators()
        {
            if (Volatile.Read(ref _ready)) return;
            lock (Sync)
            {
                if (_ready) return;
                _m = HashToGroup("RemoteDesk SPAKE2 M");
                _n = HashToGroup("RemoteDesk SPAKE2 N");
                Volatile.Write(ref _ready, true);
            }
        }

        public static BigInteger HashToGroup(string label)
        {
            byte[] labelBytes = Encoding.ASCII.GetBytes(label);
            var input = new byte[labelBytes.Length + 1];
            Buffer.BlockCopy(labelBytes, 0, input, 0, labelBytes.Length);
            var all = new byte[5 * 64];
            using (var sha = SHA512.Create())
            {
                for (int i = 0; i < 5; i++)
                {
                    input[labelBytes.Length] = (byte)i;
                    byte[] digest = sha.ComputeHash(input);
                    Buffer.BlockCopy(digest, 0, all, i * 64, 64);
                }
            }
            BigInteger v = FromBigEndian(all, 0, all.Length) % P;
            return v * v % P;
        }

        public static BigInteger PasswordScalar(string password, out string cacheKey)
        {
            byte[] digest;
            using (var sha = SHA256.Create())
            {
                digest = sha.ComputeHash(Encoding.UTF8.GetBytes("RemoteDesk-SPAKE2-pw|" + IdGen.NormalizePassword(password)));
            }
            cacheKey = Convert.ToBase64String(digest);
            BigInteger w = FromBigEndian(digest, 0, digest.Length) % Q;
            return w.IsZero ? BigInteger.One : w;
        }

        public static PasswordElements ForPassword(string password)
        {
            string key;
            BigInteger w = PasswordScalar(password, out key);
            lock (Sync)
            {
                PasswordElements cached;
                if (Cache.TryGetValue(key, out cached)) return cached;
            }
            var e = new PasswordElements { W = w };
            e.Mw = BigInteger.ModPow(M, w, P);
            e.Nw = BigInteger.ModPow(N, w, P);
            e.MwInverse = ModInverse(e.Mw);
            e.NwInverse = ModInverse(e.Nw);
            lock (Sync)
            {
                if (Cache.Count >= 16) Cache.Clear();
                Cache[key] = e;
            }
            return e;
        }

        public static BigInteger RandomScalar()
        {
            while (true)
            {
                byte[] bytes = IdGen.RandomBytes(ScalarSourceBytes);
                BigInteger v = FromBigEndian(bytes, 0, bytes.Length) % Q;
                if (!v.IsZero) return v;
            }
        }

        public static BigInteger ModInverse(BigInteger a)
        {
            BigInteger value = a % P;
            if (value.Sign < 0) value += P;
            if (value.IsZero) throw new ProtocolException("Không có nghịch đảo");
            BigInteger t = BigInteger.Zero;
            BigInteger newT = BigInteger.One;
            BigInteger r = P;
            BigInteger newR = value;
            while (!newR.IsZero)
            {
                BigInteger remainder;
                BigInteger quotient = BigInteger.DivRem(r, newR, out remainder);
                BigInteger nextT = t - quotient * newT;
                t = newT;
                newT = nextT;
                r = newR;
                newR = remainder;
            }
            if (!r.IsOne) throw new ProtocolException("Không có nghịch đảo");
            if (t.Sign < 0) t += P;
            return t;
        }

        public static bool IsValidElement(BigInteger e) => e > BigInteger.One && e < PMinusOne;

        public static bool IsInSubgroup(BigInteger e) => IsValidElement(e) && Jacobi(e, P) == 1;

        public static int Jacobi(BigInteger a, BigInteger n)
        {
            if (n.Sign <= 0 || n.IsEven) throw new ArgumentOutOfRangeException(nameof(n));
            a = BigInteger.Remainder(a, n);
            if (a.Sign < 0) a += n;
            int result = 1;
            while (!a.IsZero)
            {
                int zeros = TrailingZeroBits(a);
                if (zeros > 0)
                {
                    a >>= zeros;
                    int nMod8 = (int)(n & 7);
                    if ((zeros & 1) == 1 && (nMod8 == 3 || nMod8 == 5)) result = -result;
                }
                BigInteger swap = a;
                a = n;
                n = swap;
                if ((int)(a & 3) == 3 && (int)(n & 3) == 3) result = -result;
                a = BigInteger.Remainder(a, n);
            }
            return n.IsOne ? result : 0;
        }

        private static int TrailingZeroBits(BigInteger value)
        {
            int zeros = 0;
            while (true)
            {
                ulong low = (ulong)(value & ulong.MaxValue);
                if (low != 0)
                {
                    while ((low & 1UL) == 0)
                    {
                        low >>= 1;
                        zeros++;
                    }
                    return zeros;
                }
                value >>= 64;
                zeros += 64;
            }
        }

        public static byte[] Encode(BigInteger e) => ToBigEndian(e, ElementBytes);

        public static BigInteger Decode(byte[] data)
        {
            if (data == null || data.Length != ElementBytes) throw new ProtocolException("Phần tử nhóm không hợp lệ");
            BigInteger e = FromBigEndian(data, 0, data.Length);
            if (!IsInSubgroup(e)) throw new ProtocolException("Phần tử nhóm không hợp lệ");
            return e;
        }

        public static BigInteger FromBigEndian(byte[] data, int offset, int count)
        {
            var little = new byte[count + 1];
            for (int i = 0; i < count; i++) little[i] = data[offset + count - 1 - i];
            return new BigInteger(little);
        }

        public static byte[] ToBigEndian(BigInteger value, int size)
        {
            if (value.Sign < 0) throw new ArgumentOutOfRangeException(nameof(value));
            byte[] little = value.ToByteArray();
            int n = little.Length;
            while (n > 0 && little[n - 1] == 0) n--;
            if (n > size) throw new ArgumentOutOfRangeException(nameof(value));
            var result = new byte[size];
            for (int i = 0; i < n; i++) result[size - 1 - i] = little[i];
            return result;
        }

        public static byte[] HexToBytes(string hex)
        {
            var clean = new StringBuilder(hex.Length);
            foreach (char c in hex)
            {
                if (!char.IsWhiteSpace(c)) clean.Append(c);
            }
            if (clean.Length % 2 != 0) throw new FormatException("hex");
            var result = new byte[clean.Length / 2];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = (byte)((HexValue(clean[2 * i]) << 4) | HexValue(clean[2 * i + 1]));
            }
            return result;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            throw new FormatException("hex");
        }

        public static bool IsProbablePrime(BigInteger n, int rounds)
        {
            if (n < 2) return false;
            int[] small = { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43, 47 };
            foreach (int s in small)
            {
                if (n == s) return true;
                if ((n % s).IsZero) return false;
            }
            BigInteger d = n - 1;
            int r = 0;
            while (d.IsEven)
            {
                d >>= 1;
                r++;
            }
            int byteLength = n.ToByteArray().Length;
            BigInteger range = n - 3;
            for (int round = 0; round < rounds; round++)
            {
                byte[] raw = IdGen.RandomBytes(byteLength + 8);
                BigInteger a = FromBigEndian(raw, 0, raw.Length) % range + 2;
                BigInteger x = BigInteger.ModPow(a, d, n);
                if (x.IsOne || x == n - 1) continue;
                bool witness = true;
                for (int i = 1; i < r; i++)
                {
                    x = BigInteger.ModPow(x, 2, n);
                    if (x == n - 1)
                    {
                        witness = false;
                        break;
                    }
                }
                if (witness) return false;
            }
            return true;
        }
    }
}
