using System;
using System.Text;

namespace RemoteDesk
{
    public class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message) { }
    }

    public sealed class PacketWriter
    {
        private byte[] _buf;
        private int _len;

        public PacketWriter(int capacity = 256)
        {
            _buf = new byte[Math.Max(16, capacity)];
        }

        public int Length => _len;
        public byte[] InternalBuffer => _buf;

        public void Reset() { _len = 0; }

        private void Ensure(int extra)
        {
            int need = _len + extra;
            if (need <= _buf.Length) return;
            int n = _buf.Length * 2;
            while (n < need) n *= 2;
            Array.Resize(ref _buf, n);
        }

        public PacketWriter WriteByte(byte v)
        {
            Ensure(1);
            _buf[_len++] = v;
            return this;
        }

        public PacketWriter WriteBool(bool v) => WriteByte(v ? (byte)1 : (byte)0);

        public PacketWriter WriteShort(short v) => WriteUShort((ushort)v);

        public PacketWriter WriteUShort(ushort v)
        {
            Ensure(2);
            _buf[_len++] = (byte)v;
            _buf[_len++] = (byte)(v >> 8);
            return this;
        }

        public PacketWriter WriteInt(int v) => WriteUInt((uint)v);

        public PacketWriter WriteUInt(uint v)
        {
            Ensure(4);
            _buf[_len++] = (byte)v;
            _buf[_len++] = (byte)(v >> 8);
            _buf[_len++] = (byte)(v >> 16);
            _buf[_len++] = (byte)(v >> 24);
            return this;
        }

        public PacketWriter WriteLong(long v) => WriteULong((ulong)v);

        public PacketWriter WriteULong(ulong v)
        {
            WriteUInt((uint)v);
            WriteUInt((uint)(v >> 32));
            return this;
        }

        public PacketWriter WriteDouble(double v) => WriteLong(BitConverter.DoubleToInt64Bits(v));

        public PacketWriter WriteRaw(byte[] data)
        {
            if (data != null) WriteRaw(data, 0, data.Length);
            return this;
        }

        public PacketWriter WriteRaw(byte[] data, int offset, int count)
        {
            if (count <= 0) return this;
            Ensure(count);
            Buffer.BlockCopy(data, offset, _buf, _len, count);
            _len += count;
            return this;
        }

        public PacketWriter WriteBytes(byte[] data)
        {
            if (data == null)
            {
                WriteInt(-1);
                return this;
            }
            return WriteBytes(data, 0, data.Length);
        }

        public PacketWriter WriteBytes(byte[] data, int offset, int count)
        {
            WriteInt(count);
            return WriteRaw(data, offset, count);
        }

        public PacketWriter WriteString(string s)
        {
            if (s == null)
            {
                WriteInt(-1);
                return this;
            }
            int max = Encoding.UTF8.GetMaxByteCount(s.Length);
            Ensure(4 + max);
            int n = Encoding.UTF8.GetBytes(s, 0, s.Length, _buf, _len + 4);
            WriteInt(n);
            _len += n;
            return this;
        }

        public byte[] ToArray()
        {
            var r = new byte[_len];
            Buffer.BlockCopy(_buf, 0, r, 0, _len);
            return r;
        }
    }

    public sealed class PacketReader
    {
        private readonly byte[] _buf;
        private readonly int _start;
        private readonly int _end;
        private int _pos;

        public PacketReader(byte[] data) : this(data, 0, data == null ? 0 : data.Length) { }

        public PacketReader(byte[] data, int offset, int count)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || count < 0 || offset + count > data.Length) throw new ArgumentOutOfRangeException(nameof(count));
            _buf = data;
            _start = offset;
            _pos = offset;
            _end = offset + count;
        }

        public byte[] Data => _buf;
        public int Start => _start;
        public int End => _end;
        public int Remaining => _end - _pos;

        public int Position
        {
            get => _pos;
            set
            {
                if (value < _start || value > _end) throw new ProtocolException("Invalid position");
                _pos = value;
            }
        }

        private void Need(int n)
        {
            if (n < 0 || _end - _pos < n) throw new ProtocolException("Packet truncated");
        }

        public byte ReadByte()
        {
            Need(1);
            return _buf[_pos++];
        }

        public bool ReadBool() => ReadByte() != 0;

        public ushort ReadUShort()
        {
            Need(2);
            ushort v = (ushort)(_buf[_pos] | (_buf[_pos + 1] << 8));
            _pos += 2;
            return v;
        }

        public short ReadShort() => (short)ReadUShort();

        public uint ReadUInt()
        {
            Need(4);
            uint v = (uint)(_buf[_pos] | (_buf[_pos + 1] << 8) | (_buf[_pos + 2] << 16) | (_buf[_pos + 3] << 24));
            _pos += 4;
            return v;
        }

        public int ReadInt() => (int)ReadUInt();

        public ulong ReadULong()
        {
            ulong lo = ReadUInt();
            ulong hi = ReadUInt();
            return lo | (hi << 32);
        }

        public long ReadLong() => (long)ReadULong();

        public double ReadDouble() => BitConverter.Int64BitsToDouble(ReadLong());

        public byte[] ReadRaw(int count)
        {
            Need(count);
            var r = new byte[count];
            Buffer.BlockCopy(_buf, _pos, r, 0, count);
            _pos += count;
            return r;
        }

        public void Skip(int count)
        {
            Need(count);
            _pos += count;
        }

        public byte[] ReadBytes()
        {
            int n = ReadInt();
            if (n == -1) return null;
            if (n < 0) throw new ProtocolException("Invalid length");
            return ReadRaw(n);
        }

        public ArraySegment<byte> ReadBytesSegment()
        {
            int n = ReadInt();
            if (n == -1) return new ArraySegment<byte>(_buf, _pos, 0);
            if (n < 0) throw new ProtocolException("Invalid length");
            Need(n);
            var seg = new ArraySegment<byte>(_buf, _pos, n);
            _pos += n;
            return seg;
        }

        public string ReadString()
        {
            int n = ReadInt();
            if (n == -1) return null;
            if (n < 0) throw new ProtocolException("Invalid length");
            Need(n);
            string s = Encoding.UTF8.GetString(_buf, _pos, n);
            _pos += n;
            return s;
        }

        public int ReadCount(int max)
        {
            int n = ReadInt();
            if (n < 0 || n > max) throw new ProtocolException("Invalid count");
            return n;
        }
    }
}
