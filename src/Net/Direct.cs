using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace RemoteDesk
{
    public sealed class DirectListener : IDisposable
    {
        private readonly int _requestedPort;
        private readonly bool _loopbackOnly;
        private readonly object _lock = new object();
        private readonly List<Socket> _sockets = new List<Socket>();
        private volatile bool _listening;
        private volatile bool _disposed;
        private volatile string _lastError = "";
        private bool _started;
        private int _port;

        public DirectListener(int port) : this(port, NetEnv.LoopbackOnly)
        {
        }

        public DirectListener(int port, bool loopbackOnly)
        {
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _requestedPort = port;
            _loopbackOnly = loopbackOnly;
        }

        public int Port => _port != 0 ? _port : _requestedPort;
        public bool Listening => _listening;
        public string LastError => _lastError;
        public event Action<Stream, string> IncomingStream;

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }
            var bound = new List<Socket>();
            try
            {
                if (_loopbackOnly)
                {
                    Socket v4 = Bind(AddressFamily.InterNetwork, IPAddress.Loopback, _requestedPort, false);
                    bound.Add(v4);
                    int port = ((IPEndPoint)v4.LocalEndPoint).Port;
                    if (Socket.OSSupportsIPv6)
                    {
                        try { bound.Add(Bind(AddressFamily.InterNetworkV6, IPAddress.IPv6Loopback, port, false)); }
                        catch (Exception ex) { Log.Info("Không mở được cổng IPv6 nội bộ " + port + ": " + ex.Message); }
                    }
                }
                else
                {
                    Socket dual = null;
                    if (Socket.OSSupportsIPv6)
                    {
                        try { dual = Bind(AddressFamily.InterNetworkV6, IPAddress.IPv6Any, _requestedPort, true); }
                        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied) { throw; }
                        catch (Exception ex) { Log.Info("Không dùng được IPv6 cho kết nối trực tiếp: " + ex.Message); }
                    }
                    bound.Add(dual ?? Bind(AddressFamily.InterNetwork, IPAddress.Any, _requestedPort, false));
                }
            }
            catch (Exception ex)
            {
                foreach (var s in bound) NetSockets.CloseQuietly(s);
                var se = NetErrors.FindSocketException(ex);
                _lastError = se != null && se.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? "Cổng " + _requestedPort + " đang được ứng dụng khác sử dụng"
                    : "Không mở được cổng kết nối trực tiếp " + _requestedPort + ": " + NetErrors.Describe(ex);
                _listening = false;
                Log.Warn(_lastError);
                return;
            }
            lock (_lock)
            {
                if (_disposed)
                {
                    foreach (var s in bound) NetSockets.CloseQuietly(s);
                    return;
                }
                _sockets.AddRange(bound);
                _port = ((IPEndPoint)bound[0].LocalEndPoint).Port;
                _lastError = "";
                _listening = true;
            }
            foreach (var socket in bound)
            {
                var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "NetDirectAccept" };
                thread.Start(socket);
            }
            Log.Info("Đang chờ kết nối trực tiếp trên cổng " + _port + (_loopbackOnly ? " (chỉ nội bộ)" : ""));
        }

        private static Socket Bind(AddressFamily family, IPAddress address, int port, bool dualMode)
        {
            var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (family == AddressFamily.InterNetworkV6)
                {
                    if (dualMode) socket.DualMode = true;
                    else socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true);
                }
                socket.Bind(new IPEndPoint(address, port));
                socket.Listen(64);
                return socket;
            }
            catch
            {
                NetSockets.CloseQuietly(socket);
                throw;
            }
        }

        private void AcceptLoop(object state)
        {
            var listener = (Socket)state;
            while (!_disposed)
            {
                Socket socket;
                try
                {
                    socket = listener.Accept();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (_disposed) break;
                    if (ex.SocketErrorCode == SocketError.ConnectionReset || ex.SocketErrorCode == SocketError.ConnectionAborted) continue;
                    Log.Warn("Lỗi nhận kết nối trực tiếp: " + ex.SocketErrorCode);
                    Thread.Sleep(100);
                    continue;
                }
                catch (Exception ex)
                {
                    if (_disposed) break;
                    Log.Error("Lỗi nhận kết nối trực tiếp", ex);
                    Thread.Sleep(200);
                    continue;
                }
                Dispatch(socket);
            }
            lock (_lock)
            {
                _sockets.Remove(listener);
                if (_sockets.Count == 0) _listening = false;
            }
        }

        private void Dispatch(Socket socket)
        {
            if (_disposed)
            {
                NetSockets.CloseQuietly(socket);
                return;
            }
            string description = NetSockets.RemoteEndPointOf(socket);
            try
            {
                SocketTuning.Apply(socket);
                var stream = new NetSocketStream(socket);
                var handler = IncomingStream;
                if (handler == null)
                {
                    NetSockets.CloseQuietly(stream);
                    return;
                }
                var thread = new Thread(() =>
                {
                    try
                    {
                        handler(stream, description);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Lỗi xử lý kết nối trực tiếp từ " + description, ex);
                        NetSockets.CloseQuietly(stream);
                    }
                }) { IsBackground = true, Name = "NetDirectIncoming" };
                thread.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Không nhận được kết nối trực tiếp từ " + description, ex);
                NetSockets.CloseQuietly(socket);
            }
        }

        public void Dispose()
        {
            List<Socket> sockets;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                sockets = new List<Socket>(_sockets);
                _sockets.Clear();
            }
            _listening = false;
            foreach (var s in sockets) NetSockets.CloseQuietly(s);
        }
    }

    public static class DirectConnector
    {
        public static Stream Connect(string host, int port, int timeoutMs, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Thiếu địa chỉ máy cần kết nối", nameof(host));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), "Cổng không hợp lệ");
            string target = host.Trim();
            if (target.StartsWith("[", StringComparison.Ordinal) && target.EndsWith("]", StringComparison.Ordinal)) target = target.Substring(1, target.Length - 2);
            Socket socket;
            try
            {
                socket = NetSockets.ConnectTcp(target, port, timeoutMs <= 0 ? 10000 : timeoutMs, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new IOException("Không kết nối được tới " + NetSockets.FormatHostPort(target, port) + ": " + NetErrors.Describe(ex), ex);
            }
            SocketTuning.Apply(socket);
            return new NetSocketStream(socket);
        }
    }

    public static class SocketTuning
    {
        public const int SendBufferBytes = 256 * 1024;
        public const int ReceiveBufferBytes = 512 * 1024;
        public const int KeepAliveIdleMs = 30000;
        public const int KeepAliveIntervalMs = 5000;

        public static void Apply(Socket socket)
        {
            if (socket == null) return;
            try { socket.NoDelay = true; } catch { }
            try { socket.SendBufferSize = SendBufferBytes; } catch { }
            try { socket.ReceiveBufferSize = ReceiveBufferBytes; } catch { }
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                var values = new byte[12];
                NetBytes.WriteUInt32LE(values, 0, 1);
                NetBytes.WriteUInt32LE(values, 4, KeepAliveIdleMs);
                NetBytes.WriteUInt32LE(values, 8, KeepAliveIntervalMs);
                socket.IOControl(IOControlCode.KeepAliveValues, values, null);
            }
            catch
            {
            }
        }
    }
}
