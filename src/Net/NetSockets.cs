using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    internal static class NetEnv
    {
        private static volatile bool _loopbackOnly;
        private static int _discoveryPort = Endpoints.DiscoveryPort;

        public static bool LoopbackOnly
        {
            get => _loopbackOnly;
            set => _loopbackOnly = value;
        }

        public static int DiscoveryPort
        {
            get => Volatile.Read(ref _discoveryPort);
            set => Volatile.Write(ref _discoveryPort, value);
        }
    }

    internal sealed class NetSocketStream : NetworkStream
    {
        public NetSocketStream(Socket socket) : base(socket, true)
        {
        }

        public Socket RawSocket => base.Socket;
    }

    internal static class NetSockets
    {
        private static PropertyInfo _networkStreamSocket;

        public static Socket TryGetSocket(Stream stream)
        {
            if (stream is NetSocketStream own) return own.RawSocket;
            if (stream is NetworkStream ns)
            {
                try
                {
                    var prop = _networkStreamSocket;
                    if (prop == null)
                    {
                        prop = typeof(NetworkStream).GetProperty("Socket", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        _networkStreamSocket = prop;
                    }
                    return prop?.GetValue(ns, null) as Socket;
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        public static void CloseQuietly(Socket socket)
        {
            if (socket == null) return;
            try { socket.Close(); } catch { }
        }

        public static void CloseQuietly(Stream stream)
        {
            if (stream == null) return;
            try { stream.Close(); } catch { }
        }

        public static void DisableUdpConnectionReset(Socket socket)
        {
            try { socket.IOControl(NetNative.SioUdpConnReset, new byte[4], null); } catch { }
        }

        public static IPAddress Normalize(IPAddress address)
        {
            if (address == null) return null;
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            return address;
        }

        public static string FormatAddress(IPAddress address)
        {
            address = Normalize(address);
            if (address == null) return "?";
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var copy = new IPAddress(address.GetAddressBytes());
                return copy.ToString();
            }
            return address.ToString();
        }

        public static string FormatEndPoint(EndPoint endPoint)
        {
            var ip = endPoint as IPEndPoint;
            if (ip == null) return endPoint?.ToString() ?? "?";
            return FormatHostPort(FormatAddress(ip.Address), ip.Port);
        }

        public static string RemoteAddressOf(Socket socket)
        {
            try
            {
                var ip = socket.RemoteEndPoint as IPEndPoint;
                return ip == null ? "?" : FormatAddress(ip.Address);
            }
            catch
            {
                return "?";
            }
        }

        public static string RemoteEndPointOf(Socket socket)
        {
            try { return FormatEndPoint(socket.RemoteEndPoint); }
            catch { return "?"; }
        }

        public static string AddressKeyOf(Socket socket)
        {
            try
            {
                var ip = socket.RemoteEndPoint as IPEndPoint;
                return ip == null ? "?" : AddressKey(ip.Address);
            }
            catch
            {
                return "?";
            }
        }

        public static string AddressKey(IPAddress address)
        {
            address = Normalize(address);
            if (address == null) return "?";
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
            byte[] bytes = address.GetAddressBytes();
            var sb = new StringBuilder(32);
            for (int i = 0; i < 8; i += 2)
            {
                sb.Append(((bytes[i] << 8) | bytes[i + 1]).ToString("x", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(':');
            }
            sb.Append(":/64");
            return sb.ToString();
        }

        public static string FormatHostPort(string host, int port)
        {
            if (host != null && host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal)) return "[" + host + "]:" + port;
            return host + ":" + port;
        }

        public static Socket ConnectTcp(string host, int port, int timeoutMs, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("host");
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            if (timeoutMs <= 0) timeoutMs = 10000;
            ct.ThrowIfCancellationRequested();
            long deadline = Clock.NowMs + timeoutMs;
            IPAddress[] addresses = Resolve(host, deadline, ct);
            Exception last = null;
            foreach (var address in Order(addresses))
            {
                int remaining = (int)(deadline - Clock.NowMs);
                if (remaining <= 0) break;
                Socket socket = null;
                try
                {
                    socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    IAsyncResult ar = socket.BeginConnect(new IPEndPoint(address, port), null, null);
                    int signalled = ct.CanBeCanceled
                        ? WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, ct.WaitHandle }, remaining)
                        : (ar.AsyncWaitHandle.WaitOne(remaining) ? 0 : WaitHandle.WaitTimeout);
                    if (signalled == 1)
                    {
                        CloseQuietly(socket);
                        throw new OperationCanceledException(ct);
                    }
                    if (signalled == WaitHandle.WaitTimeout)
                    {
                        CloseQuietly(socket);
                        last = new SocketException((int)SocketError.TimedOut);
                        continue;
                    }
                    socket.EndConnect(ar);
                    return socket;
                }
                catch (OperationCanceledException)
                {
                    CloseQuietly(socket);
                    throw;
                }
                catch (Exception ex)
                {
                    CloseQuietly(socket);
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    last = ex;
                }
            }
            throw last ?? new SocketException((int)SocketError.TimedOut);
        }

        private static IPAddress[] Resolve(string host, long deadline, CancellationToken ct)
        {
            string h = host.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal)) h = h.Substring(1, h.Length - 2);
            IPAddress literal;
            if (IPAddress.TryParse(h, out literal)) return new[] { literal };
            IAsyncResult ar = Dns.BeginGetHostAddresses(h, null, null);
            int remaining = (int)Math.Max(1, deadline - Clock.NowMs);
            int signalled = ct.CanBeCanceled
                ? WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, ct.WaitHandle }, remaining)
                : (ar.AsyncWaitHandle.WaitOne(remaining) ? 0 : WaitHandle.WaitTimeout);
            if (signalled == 1) throw new OperationCanceledException(ct);
            if (signalled == WaitHandle.WaitTimeout) throw new SocketException((int)SocketError.TimedOut);
            IPAddress[] list = Dns.EndGetHostAddresses(ar);
            if (list == null || list.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            return list;
        }

        private static IEnumerable<IPAddress> Order(IPAddress[] addresses)
        {
            var v4 = new List<IPAddress>();
            var v6 = new List<IPAddress>();
            foreach (var a in addresses)
            {
                if (a.AddressFamily == AddressFamily.InterNetwork) v4.Add(a);
                else if (a.AddressFamily == AddressFamily.InterNetworkV6 && Socket.OSSupportsIPv6) v6.Add(a);
            }
            v4.AddRange(v6);
            return v4;
        }

        public static void Observe(Task task)
        {
            if (task == null) return;
            task.ContinueWith(t =>
            {
                var ignored = t.Exception;
            }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    internal sealed class NetDeadline : IDisposable
    {
        private readonly Socket _socket;
        private readonly Timer _timer;
        private readonly CancellationTokenRegistration _registration;
        private int _state;

        public NetDeadline(Socket socket, int timeoutMs, CancellationToken ct)
        {
            _socket = socket;
            _timer = new Timer(_ => Fire(2), null, Math.Max(1, timeoutMs), Timeout.Infinite);
            if (ct.CanBeCanceled) _registration = ct.Register(() => Fire(3));
        }

        public bool Expired => Volatile.Read(ref _state) == 2;
        public bool Cancelled => Volatile.Read(ref _state) == 3;

        private void Fire(int state)
        {
            if (Interlocked.CompareExchange(ref _state, state, 0) == 0) NetSockets.CloseQuietly(_socket);
        }

        public bool Complete()
        {
            bool ok = Interlocked.CompareExchange(ref _state, 1, 0) == 0;
            Dispose();
            return ok;
        }

        public void Dispose()
        {
            try { _timer.Dispose(); } catch { }
            try { _registration.Dispose(); } catch { }
        }
    }

    internal static class NetLines
    {
        public const int MaxLineBytes = 512;

        public static void Write(Stream stream, string line)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
        }

        public static string Read(Stream stream)
        {
            var buffer = new byte[MaxLineBytes + 1];
            var one = new byte[1];
            int count = 0;
            while (true)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return null;
                byte b = one[0];
                if (b == (byte)'\n')
                {
                    if (count > 0 && buffer[count - 1] == (byte)'\r') count--;
                    return Encoding.ASCII.GetString(buffer, 0, count);
                }
                if (count >= MaxLineBytes) throw new ProtocolException("Dòng lệnh quá dài");
                buffer[count++] = b;
            }
        }

        public static bool IsHex(string text, int minLength, int maxLength)
        {
            if (text == null || text.Length < minLength || text.Length > maxLength) return false;
            foreach (char c in text)
            {
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        public static bool IsId(string text)
        {
            if (text == null || text.Length != 9) return false;
            foreach (char c in text)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        public static string Printable(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, maxLength));
            foreach (char c in text)
            {
                if (sb.Length >= maxLength) break;
                sb.Append(char.IsControl(c) ? '?' : c);
            }
            return sb.ToString();
        }
    }

    internal static class NetErrors
    {
        public static string Describe(Exception ex)
        {
            if (ex == null) return "lỗi không xác định";
            if (ex is OperationCanceledException) return "đã hủy";
            if (ex is TimeoutException) return "hết thời gian chờ";
            var se = FindSocketException(ex);
            if (se != null) return Describe(se.SocketErrorCode);
            if (ex is EndOfStreamException) return "kết nối bị đóng";
            if (ex is ObjectDisposedException) return "kết nối đã bị đóng";
            return ex.Message;
        }

        public static string Describe(SocketError error)
        {
            switch (error)
            {
                case SocketError.ConnectionRefused: return "máy kia từ chối kết nối (chưa bật RemoteDesk, sai cổng hoặc bị tường lửa chặn)";
                case SocketError.TimedOut: return "hết thời gian chờ phản hồi";
                case SocketError.HostNotFound:
                case SocketError.NoData:
                case SocketError.TryAgain: return "không tìm thấy địa chỉ máy";
                case SocketError.NetworkUnreachable:
                case SocketError.HostUnreachable:
                case SocketError.HostDown:
                case SocketError.NetworkDown: return "không có đường mạng tới máy kia";
                case SocketError.ConnectionReset:
                case SocketError.ConnectionAborted:
                case SocketError.Shutdown: return "kết nối bị ngắt đột ngột";
                case SocketError.AddressNotAvailable:
                case SocketError.AddressFamilyNotSupported: return "địa chỉ không hợp lệ";
                case SocketError.AddressAlreadyInUse: return "cổng đang được ứng dụng khác sử dụng";
                case SocketError.AccessDenied: return "không có quyền mở cổng";
                default: return "lỗi mạng (" + error + ")";
            }
        }

        public static SocketException FindSocketException(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is SocketException se) return se;
            }
            return null;
        }

        public static bool IsTransport(Exception ex)
        {
            return ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is TimeoutException;
        }
    }
}
