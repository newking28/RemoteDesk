using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;

namespace RemoteDesk
{
    public static class HandshakeStatus
    {
        public const byte Ok = 0;
        public const byte Busy = 1;
        public const byte LockedOut = 2;
        public const byte VersionMismatch = 3;
        public const byte Disabled = 4;

        public static string Describe(byte status)
        {
            switch (status)
            {
                case Ok: return "OK";
                case Busy: return "Máy kia đang bận";
                case LockedOut: return "Nhập sai mật khẩu quá nhiều lần, vui lòng thử lại sau ít phút";
                case VersionMismatch: return "Phiên bản phần mềm hai máy không tương thích";
                case Disabled: return "Máy kia đang tắt chức năng cho phép điều khiển";
                default: return "Máy kia từ chối kết nối (" + status + ")";
            }
        }
    }

    public class AuthFailedException : Exception
    {
        public AuthFailedException(string message) : base(message) { }
        public AuthFailedException(string message, Exception inner) : base(message, inner) { }
    }

    public class ConnectRejectedException : Exception
    {
        public byte Status { get; }
        public ConnectRejectedException(byte status, string message) : base(message) { Status = status; }
    }

    public sealed class SecureChannel : IMessageChannel, IDisposable
    {
        public const string ReasonRemoteClosed = "Máy kia đã ngắt kết nối";
        public const string ReasonNetworkLost = "Mất kết nối mạng";
        public const string ReasonInactivity = "Mất kết nối (quá thời gian chờ)";
        public const string ReasonTampered = "Dữ liệu bị lỗi hoặc bị can thiệp, đã ngắt kết nối";
        public const string ReasonLocalClose = "Đã ngắt kết nối";
        public const string WrongPasswordText = "Sai mật khẩu";
        public const string AbortedAuthText = "Máy kia ngắt kết nối giữa chừng khi đang xác thực mật khẩu";

        private const int MaxHandshakeFrame = 65536;
        private const int MaxCandidates = 2;
        private const int NonceBytes = 16;
        private const int DigestBytes = 32;
        private const int FrameOverhead = 4 + NetCipher.TagBytes;
        private const int FlushTimeoutMs = 300;
        private const int GracefulCloseWaitMs = 1000;
        private const int ThreadJoinMs = 1000;
        private const int DefaultInactivityMs = 30000;
        private const int InitialBufferBytes = 64 * 1024;
        private const int RetainedBufferLimit = 4 * 1024 * 1024;
        private const int MaxPooledMessages = 256;
        private const long LowShareBytes = 256 * 1024;

        private static readonly byte[] Magic = { (byte)'R', (byte)'D', (byte)'S', (byte)'K' };
        private static readonly byte[] TranscriptLabel = { (byte)'R', (byte)'D', (byte)'S', (byte)'K', (byte)'2' };

        private readonly Stream _stream;
        private readonly NetCipher _sendCipher;
        private readonly NetCipher _receiveCipher;
        private readonly object _lifeLock = new object();
        private readonly object _queueLock = new object();
        private readonly Queue<OutMessage>[] _queues = { new Queue<OutMessage>(), new Queue<OutMessage>(), new Queue<OutMessage>() };
        private readonly Dictionary<int, OutMessage> _slots = new Dictionary<int, OutMessage>();
        private readonly Stack<OutMessage> _pool = new Stack<OutMessage>();
        private readonly ManualResetEventSlim _senderExited = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _receiverExited = new ManualResetEventSlim(false);
        private readonly byte[] _headerBuffer = new byte[4];
        private byte[] _sendBuffer = new byte[InitialBufferBytes];
        private byte[] _receiveBuffer = new byte[InitialBufferBytes];
        private Thread _sendThread;
        private Thread _receiveThread;
        private Timer _inactivityTimer;
        private bool _started;
        private bool _closeDone;
        private volatile bool _closing;
        private int _closedRaised;
        private string _closeReason;
        private long _bytesSent;
        private long _bytesReceived;
        private long _queuedBytes;
        private long _normalBytesSinceLow;
        private long _lastReceiveMs;
        private int _inactivityTimeoutMs = DefaultInactivityMs;

        private sealed class OutMessage
        {
            public byte Type;
            public byte[] Body;
            public bool Coalesced;
            public int Slot;
            public int WireBytes;
        }

        private SecureChannel(Stream stream, string remoteDescription, string via, byte[] sendEncKey, byte[] sendMacKey, byte[] receiveEncKey, byte[] receiveMacKey, long handshakeSent, long handshakeReceived)
        {
            _stream = stream;
            RemoteDescription = remoteDescription ?? "";
            Via = via ?? "";
            _sendCipher = new NetCipher(sendEncKey, sendMacKey);
            _receiveCipher = new NetCipher(receiveEncKey, receiveMacKey);
            _bytesSent = handshakeSent;
            _bytesReceived = handshakeReceived;
            _lastReceiveMs = Clock.NowMs;
        }

        public string RemoteDescription { get; }
        public string Via { get; }
        public bool IsOpen => !_closing;
        public bool IsStarted
        {
            get
            {
                lock (_lifeLock) return _started;
            }
        }
        public string CloseReason => _closeReason;
        public long BytesSent => Interlocked.Read(ref _bytesSent);
        public long BytesReceived => Interlocked.Read(ref _bytesReceived);
        public long QueuedBytes => Math.Max(0L, Interlocked.Read(ref _queuedBytes));

        public int InactivityTimeoutMs
        {
            get => Volatile.Read(ref _inactivityTimeoutMs);
            set => Volatile.Write(ref _inactivityTimeoutMs, value < 1000 ? 1000 : value);
        }

        public event Action<byte, byte[]> MessageReceived;
        public event Action<string> Closed;

        public static SecureChannel Connect(Stream stream, string password, string remoteDescription, string via, int timeoutMs)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            var hs = new Handshake(stream, timeoutMs);
            try
            {
                NetSpake2.PasswordElements pe = NetSpake2.ForPassword(password);
                BigInteger x = NetSpake2.RandomScalar();
                BigInteger bigX = BigInteger.ModPow(NetSpake2.G, x, NetSpake2.P) * pe.Mw % NetSpake2.P;
                byte[] encX = NetSpake2.Encode(bigX);
                byte[] nonceV = IdGen.RandomBytes(NonceBytes);

                var hello = new PacketWriter(320);
                hello.WriteRaw(Magic).WriteInt(ProtocolInfo.Version).WriteBytes(encX).WriteRaw(nonceV);
                hs.WriteFrame(hello);

                PacketReader reply = hs.ReadFrame();
                ExpectMagic(reply);
                int hostVersion = reply.ReadInt();
                byte status = reply.ReadByte();
                byte[] nonceH = reply.ReadRaw(NonceBytes);
                int count = reply.ReadCount(MaxCandidates);
                if (status != HandshakeStatus.Ok) throw new ConnectRejectedException(status, HandshakeStatus.Describe(status));
                if (hostVersion != ProtocolInfo.Version) throw new ConnectRejectedException(HandshakeStatus.VersionMismatch, HandshakeStatus.Describe(HandshakeStatus.VersionMismatch));

                int matched = -1;
                byte[] matchedKm = null;
                byte[] matchedTranscriptHash = null;
                for (int i = 0; i < count; i++)
                {
                    byte[] encY = reply.ReadBytes();
                    byte[] confirmH = reply.ReadBytes();
                    if (encY == null || encY.Length != NetSpake2.ElementBytes || confirmH == null || confirmH.Length != DigestBytes)
                    {
                        throw new ProtocolException("Dữ liệu xác thực không hợp lệ");
                    }
                    if (matched >= 0) continue;
                    BigInteger bigY = NetSpake2.Decode(encY);
                    BigInteger k = BigInteger.ModPow(bigY * pe.NwInverse % NetSpake2.P, x, NetSpake2.P);
                    byte[] transcript = Transcript(i, encX, encY, nonceV, nonceH);
                    byte[] km = NetBytes.Sha256(transcript, NetSpake2.Encode(k));
                    byte[] th = NetBytes.Sha256(transcript);
                    byte[] expected = NetBytes.HmacSha256(km, NetBytes.Ascii("host"), th);
                    if (NetBytes.FixedTimeEquals(expected, confirmH))
                    {
                        matched = i;
                        matchedKm = km;
                        matchedTranscriptHash = th;
                    }
                }

                var confirm = new PacketWriter(64);
                if (matched < 0)
                {
                    confirm.WriteInt(-1).WriteBytes(NetBytes.Empty);
                    try { hs.WriteFrame(confirm); } catch { }
                    throw new AuthFailedException(WrongPasswordText);
                }
                byte[] confirmV = NetBytes.HmacSha256(matchedKm, NetBytes.Ascii("view"), matchedTranscriptHash);
                confirm.WriteInt(matched).WriteBytes(confirmV);
                hs.WriteFrame(confirm);

                PacketReader result = hs.ReadFrame();
                if (result.ReadByte() != 1) throw new AuthFailedException(WrongPasswordText);
                hs.Complete();

                return new SecureChannel(stream, remoteDescription, via,
                    NetBytes.HmacSha256(matchedKm, NetBytes.Ascii("enc-v2h")),
                    NetBytes.HmacSha256(matchedKm, NetBytes.Ascii("mac-v2h")),
                    NetBytes.HmacSha256(matchedKm, NetBytes.Ascii("enc-h2v")),
                    NetBytes.HmacSha256(matchedKm, NetBytes.Ascii("mac-h2v")),
                    hs.Sent, hs.Received);
            }
            catch (Exception ex)
            {
                hs.Abort();
                Exception translated = hs.Translate(ex);
                if (ReferenceEquals(translated, ex)) throw;
                throw translated;
            }
        }

        public static SecureChannel Accept(Stream stream, IList<string> passwords, string remoteDescription, string via, int timeoutMs, out int matchedIndex)
        {
            matchedIndex = -1;
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (passwords == null || passwords.Count == 0)
            {
                NetSockets.CloseQuietly(stream);
                throw new ArgumentException("Cần ít nhất một mật khẩu", nameof(passwords));
            }
            var hs = new Handshake(stream, timeoutMs);
            bool offered = false;
            bool verified = false;
            try
            {
                PacketReader hello = hs.ReadFrame();
                ExpectMagic(hello);
                int viewerVersion = hello.ReadInt();
                byte[] nonceH = IdGen.RandomBytes(NonceBytes);
                if (viewerVersion != ProtocolInfo.Version)
                {
                    var refuse = new PacketWriter(64);
                    refuse.WriteRaw(Magic).WriteInt(ProtocolInfo.Version).WriteByte(HandshakeStatus.VersionMismatch).WriteRaw(nonceH).WriteInt(0);
                    try { hs.WriteFrame(refuse); } catch { }
                    hs.CloseGracefully();
                    throw new ConnectRejectedException(HandshakeStatus.VersionMismatch, HandshakeStatus.Describe(HandshakeStatus.VersionMismatch));
                }
                byte[] encX = hello.ReadBytes();
                BigInteger bigX = NetSpake2.Decode(encX);
                byte[] nonceV = hello.ReadRaw(NonceBytes);

                int count = Math.Min(passwords.Count, MaxCandidates);
                int[] order = CandidateOrder(count);
                var kms = new byte[count][];
                var transcriptHashes = new byte[count][];
                var serverHello = new PacketWriter(64 + count * (NetSpake2.ElementBytes + DigestBytes + 8));
                serverHello.WriteRaw(Magic).WriteInt(ProtocolInfo.Version).WriteByte(HandshakeStatus.Ok).WriteRaw(nonceH).WriteInt(count);
                for (int i = 0; i < count; i++)
                {
                    NetSpake2.PasswordElements pe = NetSpake2.ForPassword(passwords[order[i]]);
                    BigInteger y = NetSpake2.RandomScalar();
                    BigInteger bigY = BigInteger.ModPow(NetSpake2.G, y, NetSpake2.P) * pe.Nw % NetSpake2.P;
                    BigInteger k = BigInteger.ModPow(bigX * pe.MwInverse % NetSpake2.P, y, NetSpake2.P);
                    byte[] encY = NetSpake2.Encode(bigY);
                    byte[] transcript = Transcript(i, encX, encY, nonceV, nonceH);
                    kms[i] = NetBytes.Sha256(transcript, NetSpake2.Encode(k));
                    transcriptHashes[i] = NetBytes.Sha256(transcript);
                    byte[] confirmH = NetBytes.HmacSha256(kms[i], NetBytes.Ascii("host"), transcriptHashes[i]);
                    serverHello.WriteBytes(encY).WriteBytes(confirmH);
                }
                offered = true;
                hs.WriteFrame(serverHello);

                PacketReader confirm = hs.ReadFrame();
                int index = confirm.ReadInt();
                byte[] confirmV = confirm.ReadBytes();
                bool ok = index >= 0 && index < count && confirmV != null && confirmV.Length == DigestBytes &&
                          NetBytes.FixedTimeEquals(NetBytes.HmacSha256(kms[index], NetBytes.Ascii("view"), transcriptHashes[index]), confirmV);
                var result = new PacketWriter(8);
                result.WriteByte(ok ? (byte)1 : (byte)0);
                if (!ok)
                {
                    try
                    {
                        hs.WriteFrame(result);
                        hs.CloseGracefully();
                    }
                    catch { }
                    throw new AuthFailedException(WrongPasswordText);
                }
                verified = true;
                hs.WriteFrame(result);
                hs.Complete();
                matchedIndex = order[index];
                byte[] keyMaterial = kms[index];
                return new SecureChannel(stream, remoteDescription, via,
                    NetBytes.HmacSha256(keyMaterial, NetBytes.Ascii("enc-h2v")),
                    NetBytes.HmacSha256(keyMaterial, NetBytes.Ascii("mac-h2v")),
                    NetBytes.HmacSha256(keyMaterial, NetBytes.Ascii("enc-v2h")),
                    NetBytes.HmacSha256(keyMaterial, NetBytes.Ascii("mac-v2h")),
                    hs.Sent, hs.Received);
            }
            catch (Exception ex)
            {
                hs.Abort();
                if (offered && !verified && !(ex is AuthFailedException))
                {
                    Log.Warn("Máy " + (remoteDescription ?? "?") + " dừng xác thực sau khi đã nhận dữ liệu thử mật khẩu, tính là một lần nhập sai: " + NetErrors.Describe(ex));
                    throw new AuthFailedException(AbortedAuthText, ex);
                }
                Exception translated = hs.Translate(ex);
                if (ReferenceEquals(translated, ex)) throw;
                throw translated;
            }
        }

        private static int[] CandidateOrder(int count)
        {
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = i;
            if (count < 2) return order;
            byte[] random = IdGen.RandomBytes(count * 4);
            for (int i = count - 1; i > 0; i--)
            {
                uint value = (uint)(random[i * 4] | (random[i * 4 + 1] << 8) | (random[i * 4 + 2] << 16) | (random[i * 4 + 3] << 24));
                int j = (int)(value % (uint)(i + 1));
                int swap = order[i];
                order[i] = order[j];
                order[j] = swap;
            }
            return order;
        }

        public static void Reject(Stream stream, byte status, int timeoutMs)
        {
            if (stream == null) return;
            var hs = new Handshake(stream, timeoutMs);
            try
            {
                PacketReader hello = hs.ReadFrame();
                ExpectMagic(hello);
                var reply = new PacketWriter(64);
                reply.WriteRaw(Magic).WriteInt(ProtocolInfo.Version).WriteByte(status).WriteRaw(IdGen.RandomBytes(NonceBytes)).WriteInt(0);
                hs.WriteFrame(reply);
                hs.CloseGracefully();
            }
            catch (Exception ex)
            {
                Log.Info("Từ chối kết nối (" + HandshakeStatus.Describe(status) + "): " + NetErrors.Describe(ex));
            }
            finally
            {
                hs.Abort();
            }
        }

        private static void ExpectMagic(PacketReader reader)
        {
            if (reader.Remaining < Magic.Length) throw new ProtocolException("Dữ liệu xác thực không hợp lệ");
            byte[] magic = reader.ReadRaw(Magic.Length);
            if (!NetBytes.FixedTimeEquals(magic, Magic)) throw new ProtocolException("Máy kia không phải RemoteDesk");
        }

        private static byte[] Transcript(int index, byte[] encX, byte[] encY, byte[] nonceV, byte[] nonceH)
        {
            var t = new byte[TranscriptLabel.Length + 4 + encX.Length + encY.Length + nonceV.Length + nonceH.Length];
            int pos = 0;
            Buffer.BlockCopy(TranscriptLabel, 0, t, pos, TranscriptLabel.Length);
            pos += TranscriptLabel.Length;
            NetBytes.WriteUInt32BE(t, pos, (uint)index);
            pos += 4;
            Buffer.BlockCopy(encX, 0, t, pos, encX.Length);
            pos += encX.Length;
            Buffer.BlockCopy(encY, 0, t, pos, encY.Length);
            pos += encY.Length;
            Buffer.BlockCopy(nonceV, 0, t, pos, nonceV.Length);
            pos += nonceV.Length;
            Buffer.BlockCopy(nonceH, 0, t, pos, nonceH.Length);
            return t;
        }

        public void Start()
        {
            lock (_lifeLock)
            {
                if (_started) return;
                _started = true;
                if (_closing)
                {
                    if (_closeDone) ThreadPool.QueueUserWorkItem(_ => RaiseClosed());
                    return;
                }
                Volatile.Write(ref _lastReceiveMs, Clock.NowMs);
                _receiveThread = new Thread(ReceiveLoop) { IsBackground = true, Name = "NetReceive" };
                _sendThread = new Thread(SendLoop) { IsBackground = true, Name = "NetSend" };
                _receiveThread.Start();
                _sendThread.Start();
                _inactivityTimer = new Timer(CheckInactivity, null, 1000, 1000);
            }
        }

        public void Send(byte type, byte[] body, SendPriority priority)
        {
            if (body == null) body = NetBytes.Empty;
            if (body.Length > ProtocolInfo.MaxMessageBytes) throw new ArgumentException("Dữ liệu gửi quá lớn (" + body.Length + " byte)", nameof(body));
            int queue = priority == SendPriority.High ? 0 : priority == SendPriority.Low ? 2 : 1;
            lock (_queueLock)
            {
                if (_closing) return;
                OutMessage m = Rent();
                m.Type = type;
                m.Body = body;
                m.Coalesced = false;
                m.Slot = 0;
                m.WireBytes = body.Length + 1 + FrameOverhead;
                _queues[queue].Enqueue(m);
                if (queue == 0 && _slots.Count > 0) _slots.Clear();
                Interlocked.Add(ref _queuedBytes, m.WireBytes);
                Monitor.Pulse(_queueLock);
            }
        }

        public void SendCoalesced(int slot, byte type, byte[] body)
        {
            if (body == null) body = NetBytes.Empty;
            if (body.Length > ProtocolInfo.MaxMessageBytes) throw new ArgumentException("Dữ liệu gửi quá lớn (" + body.Length + " byte)", nameof(body));
            int wire = body.Length + 1 + FrameOverhead;
            lock (_queueLock)
            {
                if (_closing) return;
                OutMessage m;
                if (_slots.TryGetValue(slot, out m))
                {
                    Interlocked.Add(ref _queuedBytes, wire - m.WireBytes);
                    m.Type = type;
                    m.Body = body;
                    m.WireBytes = wire;
                    return;
                }
                m = Rent();
                m.Type = type;
                m.Body = body;
                m.Coalesced = true;
                m.Slot = slot;
                m.WireBytes = wire;
                _queues[0].Enqueue(m);
                _slots[slot] = m;
                Interlocked.Add(ref _queuedBytes, wire);
                Monitor.Pulse(_queueLock);
            }
        }

        public void Close(string reason)
        {
            lock (_lifeLock)
            {
                if (_closing) return;
                _closeReason = string.IsNullOrEmpty(reason) ? ReasonLocalClose : reason;
                _closing = true;
            }
            lock (_queueLock)
            {
                Queue<OutMessage> low = _queues[2];
                while (low.Count > 0)
                {
                    OutMessage m = low.Dequeue();
                    Interlocked.Add(ref _queuedBytes, -m.WireBytes);
                    Recycle(m);
                }
                Monitor.PulseAll(_queueLock);
            }
            ThreadPool.QueueUserWorkItem(_ => FinishClose());
        }

        public void Dispose()
        {
            Close(ReasonLocalClose);
        }

        private OutMessage Rent()
        {
            return _pool.Count > 0 ? _pool.Pop() : new OutMessage();
        }

        private void Recycle(OutMessage m)
        {
            m.Body = null;
            if (_pool.Count < MaxPooledMessages) _pool.Push(m);
        }

        private bool NextMessage(out byte type, out byte[] body)
        {
            lock (_queueLock)
            {
                while (true)
                {
                    int queue = -1;
                    bool lowWaiting = !_closing && _queues[2].Count > 0;
                    if (_queues[0].Count > 0) queue = 0;
                    else if (_queues[1].Count > 0) queue = lowWaiting && _normalBytesSinceLow >= LowShareBytes ? 2 : 1;
                    else if (lowWaiting) queue = 2;
                    if (queue >= 0)
                    {
                        OutMessage m = _queues[queue].Dequeue();
                        if (queue == 2) _normalBytesSinceLow = 0;
                        else if (queue == 1 && lowWaiting) _normalBytesSinceLow += m.WireBytes;
                        if (m.Coalesced)
                        {
                            OutMessage current;
                            if (_slots.TryGetValue(m.Slot, out current) && ReferenceEquals(current, m)) _slots.Remove(m.Slot);
                        }
                        Interlocked.Add(ref _queuedBytes, -m.WireBytes);
                        type = m.Type;
                        body = m.Body;
                        Recycle(m);
                        return true;
                    }
                    if (_closing)
                    {
                        type = 0;
                        body = null;
                        return false;
                    }
                    Monitor.Wait(_queueLock);
                }
            }
        }

        private void SendLoop()
        {
            try
            {
                byte type;
                byte[] body;
                while (NextMessage(out type, out body))
                {
                    WriteMessage(type, body);
                }
            }
            catch (Exception ex)
            {
                if (!_closing)
                {
                    Log.Warn("Lỗi gửi dữ liệu tới " + RemoteDescription + ": " + NetErrors.Describe(ex));
                    Close(ReasonNetworkLost);
                }
            }
            finally
            {
                _senderExited.Set();
                _sendCipher.Dispose();
            }
        }

        private void WriteMessage(byte type, byte[] body)
        {
            int length = body.Length + 1;
            int total = length + FrameOverhead;
            byte[] buffer = RentBuffer(ref _sendBuffer, total);
            NetBytes.WriteUInt32LE(buffer, 0, (uint)length);
            _sendCipher.Seal(type, body, 0, body.Length, buffer, 4);
            _stream.Write(buffer, 0, total);
            Interlocked.Add(ref _bytesSent, total);
        }

        private static byte[] RentBuffer(ref byte[] retained, int size)
        {
            if (retained.Length >= size) return retained;
            if (size > RetainedBufferLimit) return new byte[size];
            int capacity = retained.Length;
            while (capacity < size) capacity *= 2;
            if (capacity > RetainedBufferLimit) capacity = RetainedBufferLimit;
            retained = new byte[capacity];
            return retained;
        }

        private void ReceiveLoop()
        {
            string reason = null;
            try
            {
                while (true)
                {
                    if (!ReadFully(_headerBuffer, 0, 4))
                    {
                        reason = ReasonRemoteClosed;
                        break;
                    }
                    uint length = NetBytes.ReadUInt32LE(_headerBuffer, 0);
                    if (length < 1 || length > (uint)ProtocolInfo.MaxMessageBytes + 1)
                    {
                        reason = ReasonTampered;
                        break;
                    }
                    int total = (int)length + NetCipher.TagBytes;
                    byte[] buffer;
                    bool complete;
                    if (total <= RetainedBufferLimit)
                    {
                        buffer = RentBuffer(ref _receiveBuffer, total);
                        complete = ReadFully(buffer, 0, total);
                    }
                    else
                    {
                        complete = ReadGrowing(total, out buffer);
                    }
                    if (!complete)
                    {
                        reason = ReasonRemoteClosed;
                        break;
                    }
                    if (_closing) continue;
                    if (!_receiveCipher.Verify(buffer, 0, (int)length))
                    {
                        reason = ReasonTampered;
                        break;
                    }
                    byte type;
                    byte[] body = _receiveCipher.Open(buffer, 0, (int)length, out type);
                    if (_closing) continue;
                    Deliver(type, body);
                }
            }
            catch (Exception ex)
            {
                if (!_closing)
                {
                    if (!NetErrors.IsTransport(ex)) Log.Error("Lỗi nhận dữ liệu từ " + RemoteDescription, ex);
                    reason = ReasonNetworkLost;
                }
            }
            finally
            {
                _receiverExited.Set();
                _receiveCipher.Dispose();
            }
            if (reason != null)
            {
                if (reason == ReasonTampered) Log.Warn("Phát hiện dữ liệu bị lỗi hoặc bị can thiệp từ " + RemoteDescription);
                Close(reason);
            }
        }

        private bool ReadGrowing(int total, out byte[] buffer)
        {
            buffer = RentBuffer(ref _receiveBuffer, RetainedBufferLimit);
            int got = 0;
            while (true)
            {
                int target = Math.Min(buffer.Length, total);
                if (!ReadFully(buffer, got, target - got)) return false;
                got = target;
                if (got >= total) return true;
                var grown = new byte[(int)Math.Min((long)buffer.Length * 2, total)];
                Buffer.BlockCopy(buffer, 0, grown, 0, got);
                buffer = grown;
            }
        }

        private bool ReadFully(byte[] buffer, int offset, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = _stream.Read(buffer, offset + got, count - got);
                if (n <= 0) return false;
                got += n;
                Interlocked.Add(ref _bytesReceived, n);
                Volatile.Write(ref _lastReceiveMs, Clock.NowMs);
            }
            return true;
        }

        private void Deliver(byte type, byte[] body)
        {
            var handler = MessageReceived;
            if (handler == null) return;
            try
            {
                handler(type, body);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý dữ liệu nhận được (0x" + type.ToString("X2") + ")", ex);
            }
        }

        private void CheckInactivity(object state)
        {
            try
            {
                if (_closing) return;
                if (Clock.NowMs - Volatile.Read(ref _lastReceiveMs) > InactivityTimeoutMs)
                {
                    Log.Warn("Không nhận được dữ liệu từ " + RemoteDescription + " trong " + InactivityTimeoutMs / 1000 + " giây");
                    Close(ReasonInactivity);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi kiểm tra kết nối", ex);
            }
        }

        private void FinishClose()
        {
            try
            {
                Thread sender;
                Thread receiver;
                Timer timer;
                lock (_lifeLock)
                {
                    sender = _sendThread;
                    receiver = _receiveThread;
                    timer = _inactivityTimer;
                    _inactivityTimer = null;
                }
                try { timer?.Dispose(); } catch { }
                bool flushed = sender == null || _senderExited.Wait(FlushTimeoutMs);
                if (receiver != null && flushed)
                {
                    Socket socket = NetSockets.TryGetSocket(_stream);
                    if (socket != null)
                    {
                        try { socket.Shutdown(SocketShutdown.Send); } catch { }
                        _receiverExited.Wait(GracefulCloseWaitMs);
                    }
                }
                NetSockets.CloseQuietly(_stream);
                if (receiver != null) _receiverExited.Wait(ThreadJoinMs);
                if (sender != null) _senderExited.Wait(ThreadJoinMs);
                if (sender == null) _sendCipher.Dispose();
                if (receiver == null) _receiveCipher.Dispose();
                lock (_queueLock)
                {
                    foreach (var q in _queues)
                    {
                        while (q.Count > 0) Recycle(q.Dequeue());
                    }
                    _slots.Clear();
                    Interlocked.Exchange(ref _queuedBytes, 0);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi khi đóng kênh", ex);
            }
            bool raise;
            lock (_lifeLock)
            {
                _closeDone = true;
                raise = _started;
            }
            if (raise) RaiseClosed();
        }

        private void RaiseClosed()
        {
            if (Interlocked.Exchange(ref _closedRaised, 1) != 0) return;
            var handler = Closed;
            if (handler == null) return;
            try
            {
                handler(_closeReason);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý sự kiện đóng kênh", ex);
            }
        }

        private sealed class Handshake
        {
            private const string TimeoutText = "Hết thời gian chờ xác thực với máy kia";
            private readonly Stream _stream;
            private readonly Timer _timer;
            private int _state;

            public long Sent;
            public long Received;

            public Handshake(Stream stream, int timeoutMs)
            {
                _stream = stream;
                if (timeoutMs <= 0) timeoutMs = 15000;
                try
                {
                    if (stream.CanTimeout)
                    {
                        stream.ReadTimeout = timeoutMs;
                        stream.WriteTimeout = timeoutMs;
                    }
                }
                catch
                {
                }
                _timer = new Timer(_ => Expire(), null, timeoutMs, Timeout.Infinite);
            }

            public bool TimedOut => Volatile.Read(ref _state) == 2;

            private void Expire()
            {
                if (Interlocked.CompareExchange(ref _state, 2, 0) == 0) NetSockets.CloseQuietly(_stream);
            }

            public void WriteFrame(PacketWriter writer)
            {
                int n = writer.Length;
                var frame = new byte[4 + n];
                NetBytes.WriteUInt32LE(frame, 0, (uint)n);
                Buffer.BlockCopy(writer.InternalBuffer, 0, frame, 4, n);
                _stream.Write(frame, 0, frame.Length);
                _stream.Flush();
                Sent += frame.Length;
            }

            public PacketReader ReadFrame()
            {
                var header = new byte[4];
                ReadExact(header, 4);
                uint length = NetBytes.ReadUInt32LE(header, 0);
                if (length == 0 || length > MaxHandshakeFrame) throw new ProtocolException("Khung xác thực không hợp lệ");
                var payload = new byte[length];
                ReadExact(payload, (int)length);
                return new PacketReader(payload);
            }

            private void ReadExact(byte[] buffer, int count)
            {
                int got = 0;
                while (got < count)
                {
                    int n = _stream.Read(buffer, got, count - got);
                    if (n <= 0) throw new EndOfStreamException();
                    got += n;
                    Received += n;
                }
            }

            public void Complete()
            {
                try { _timer.Dispose(); } catch { }
                if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) throw new TimeoutException(TimeoutText);
                try
                {
                    if (_stream.CanTimeout)
                    {
                        _stream.ReadTimeout = Timeout.Infinite;
                        _stream.WriteTimeout = Timeout.Infinite;
                    }
                }
                catch
                {
                }
            }

            public void CloseGracefully()
            {
                Socket socket = NetSockets.TryGetSocket(_stream);
                if (socket == null) return;
                try { socket.Shutdown(SocketShutdown.Send); } catch { }
                try
                {
                    var sink = new byte[256];
                    long until = Clock.NowMs + 500;
                    while (Clock.NowMs < until)
                    {
                        if (!socket.Poll(50 * 1000, SelectMode.SelectRead)) continue;
                        if (socket.Available == 0) break;
                        if (socket.Receive(sink) <= 0) break;
                    }
                }
                catch
                {
                }
            }

            public void Abort()
            {
                Interlocked.CompareExchange(ref _state, 3, 0);
                try { _timer.Dispose(); } catch { }
                NetSockets.CloseQuietly(_stream);
            }

            public Exception Translate(Exception ex)
            {
                if (ex is AuthFailedException || ex is ConnectRejectedException || ex is ArgumentException) return ex;
                var se = NetErrors.FindSocketException(ex);
                if (TimedOut || ex is TimeoutException || (se != null && se.SocketErrorCode == SocketError.TimedOut)) return new TimeoutException(TimeoutText, ex);
                if (ex is ProtocolException)
                {
                    Log.Warn("Lỗi giao thức khi xác thực: " + ex.Message);
                    return new ProtocolException("Dữ liệu xác thực không hợp lệ — máy kia có thể không phải RemoteDesk hoặc khác phiên bản");
                }
                if (ex is EndOfStreamException) return new IOException("Máy kia đã đóng kết nối trong lúc xác thực", ex);
                if (NetErrors.IsTransport(ex)) return new IOException("Mất kết nối trong lúc xác thực: " + NetErrors.Describe(ex), ex);
                return ex;
            }
        }
    }
}
