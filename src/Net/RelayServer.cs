using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    public sealed class RelayServer : IDisposable
    {
        private const int MaxHosts = 5000;
        private const int MaxConnections = 20000;
        private const int FirstLineTimeoutMs = 10000;
        private const int HostSilenceMs = 60000;
        private const int CallTimeoutMs = 15000;
        private const int WriteTimeoutMs = 10000;
        private const int HalfCloseGraceMs = 5000;
        private const int MaxStatIds = 200;
        private const int ConnPerIpPerMinute = 30;
        private const int ConnPerIdPerMinute = 20;
        private const int MaxPendingPerHost = 10;
        private const int PipeBufferBytes = 64 * 1024;
        private const int SweepIntervalMs = 5000;
        private const int MaxTrackedRateKeys = 100000;
        private const int MaxHostsPerAddress = 200;
        private const int MaxPendingPerAddress = 32;
        private const int PendingWarnIntervalMs = 10000;

        private readonly int _requestedPort;
        private readonly bool _loopbackOnly;
        private readonly object _lock = new object();
        private readonly Dictionary<string, HostEntry> _hosts = new Dictionary<string, HostEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingCall> _calls = new Dictionary<string, PendingCall>(StringComparer.Ordinal);
        private readonly Dictionary<string, RateWindow> _ipRate = new Dictionary<string, RateWindow>(StringComparer.Ordinal);
        private readonly Dictionary<string, RateWindow> _idRate = new Dictionary<string, RateWindow>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pendingByAddress = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _hostsByAddress = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<Socket> _live = new HashSet<Socket>();
        private long _lastPendingWarnMs = long.MinValue / 2;
        private readonly List<Socket> _listeners = new List<Socket>();
        private Timer _sweepTimer;
        private volatile bool _running;
        private volatile bool _disposed;
        private bool _started;
        private int _port;
        private int _pairs;
        private volatile string _lastError = "";

        private sealed class HostEntry
        {
            public string Id;
            public string Secret;
            public string Name;
            public string Address;
            public string AddressKey;
            public Socket Socket;
            public NetSocketStream Stream;
            public readonly SemaphoreSlim WriteLock = new SemaphoreSlim(1, 1);
            public long LastSeenMs;
            public int PendingCalls;
        }

        private sealed class PendingCall
        {
            public string Token;
            public HostEntry Host;
            public readonly TaskCompletionSource<Accepted> Accepted = new TaskCompletionSource<Accepted>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class Accepted
        {
            public Socket Socket;
            public NetSocketStream Stream;
        }

        private sealed class RateWindow
        {
            private readonly Queue<long> _hits = new Queue<long>();
            private bool _rejectionReported;

            public bool TryHit(long now, int limit, out bool firstRejection)
            {
                Trim(now);
                if (_hits.Count >= limit)
                {
                    firstRejection = !_rejectionReported;
                    _rejectionReported = true;
                    return false;
                }
                _hits.Enqueue(now);
                _rejectionReported = false;
                firstRejection = false;
                return true;
            }

            public bool Trim(long now)
            {
                while (_hits.Count > 0 && now - _hits.Peek() >= 60000) _hits.Dequeue();
                return _hits.Count == 0;
            }
        }

        public RelayServer(int port) : this(port, NetEnv.LoopbackOnly)
        {
        }

        public RelayServer(int port, bool loopbackOnly)
        {
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _requestedPort = port;
            _loopbackOnly = loopbackOnly;
        }

        public int Port => _port != 0 ? _port : _requestedPort;
        public bool Running => _running;
        public string LastError => _lastError;
        public int ActivePairs => Volatile.Read(ref _pairs);

        public int OnlineHosts
        {
            get
            {
                lock (_lock) return _hosts.Count;
            }
        }

        public event Action<string> LogMessage;

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }
            var bound = new List<Socket>();
            int port = _requestedPort;
            string firstError = null;
            Socket v4 = TryBind(AddressFamily.InterNetwork, _loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port, out firstError);
            if (v4 != null)
            {
                bound.Add(v4);
                port = ((IPEndPoint)v4.LocalEndPoint).Port;
            }
            if (Socket.OSSupportsIPv6)
            {
                string v6Error;
                Socket v6 = TryBind(AddressFamily.InterNetworkV6, _loopbackOnly ? IPAddress.IPv6Loopback : IPAddress.IPv6Any, port, out v6Error);
                if (v6 != null)
                {
                    bound.Add(v6);
                    if (port == 0) port = ((IPEndPoint)v6.LocalEndPoint).Port;
                }
                else if (v4 != null)
                {
                    Log.Info("Máy chủ trung gian không mở được IPv6: " + v6Error);
                }
            }
            if (bound.Count == 0)
            {
                _lastError = "Không mở được cổng " + _requestedPort + ": " + (firstError ?? "lỗi không xác định");
                Emit(_lastError);
                return;
            }
            lock (_lock)
            {
                if (_disposed)
                {
                    foreach (var s in bound) NetSockets.CloseQuietly(s);
                    return;
                }
                _listeners.AddRange(bound);
                _port = port;
                _running = true;
                _lastError = "";
                _sweepTimer = new Timer(Sweep, null, SweepIntervalMs, SweepIntervalMs);
            }
            foreach (var listener in bound)
            {
                var l = listener;
                NetSockets.Observe(Task.Run(() => AcceptLoopAsync(l)));
            }
            Emit("Máy chủ trung gian đang lắng nghe trên cổng " + port + (_loopbackOnly ? " (chỉ nội bộ)" : ""));
        }

        private static Socket TryBind(AddressFamily family, IPAddress address, int port, out string error)
        {
            error = null;
            Socket socket = null;
            try
            {
                socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp);
                if (family == AddressFamily.InterNetworkV6) socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true);
                socket.Bind(new IPEndPoint(address, port));
                socket.Listen(512);
                return socket;
            }
            catch (SocketException ex)
            {
                error = NetErrors.Describe(ex.SocketErrorCode);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            NetSockets.CloseQuietly(socket);
            return null;
        }

        private async Task AcceptLoopAsync(Socket listener)
        {
            while (!_disposed)
            {
                Socket socket;
                try
                {
                    socket = await Task.Factory.FromAsync<Socket>(listener.BeginAccept, listener.EndAccept, null).ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (_disposed) break;
                    if (ex.SocketErrorCode != SocketError.ConnectionReset) Log.Warn("Máy chủ trung gian: lỗi nhận kết nối " + ex.SocketErrorCode);
                    await Task.Delay(50).ConfigureAwait(false);
                    continue;
                }
                catch (Exception ex)
                {
                    if (_disposed) break;
                    Log.Error("Máy chủ trung gian: lỗi nhận kết nối", ex);
                    await Task.Delay(200).ConfigureAwait(false);
                    continue;
                }
                if (!Track(socket))
                {
                    NetSockets.CloseQuietly(socket);
                    continue;
                }
                NetSockets.Observe(HandleClientAsync(socket));
            }
        }

        private bool Track(Socket socket)
        {
            lock (_lock)
            {
                if (_disposed || _live.Count >= MaxConnections) return false;
                _live.Add(socket);
                return true;
            }
        }

        private void Release(Socket socket)
        {
            if (socket == null) return;
            lock (_lock) _live.Remove(socket);
            NetSockets.CloseQuietly(socket);
        }

        private async Task HandleClientAsync(Socket socket)
        {
            bool handedOff = false;
            bool pending = false;
            string remote = NetSockets.RemoteEndPointOf(socket);
            string addressKey = NetSockets.AddressKeyOf(socket);
            try
            {
                pending = EnterPending(addressKey);
                if (!pending) return;
                try { socket.NoDelay = true; } catch { }
                var stream = new NetSocketStream(socket);
                string line;
                int lineState = 0;
                using (new Timer(_ =>
                {
                    if (Interlocked.CompareExchange(ref lineState, 2, 0) == 0) NetSockets.CloseQuietly(socket);
                }, null, FirstLineTimeoutMs, Timeout.Infinite))
                {
                    line = await ReadFirstLineAsync(stream).ConfigureAwait(false);
                }
                LeavePending(addressKey);
                pending = false;
                if (Interlocked.CompareExchange(ref lineState, 1, 0) != 0 || line == null) return;
                string trimmed = line.Trim();
                int space = trimmed.IndexOf(' ');
                string command = (space < 0 ? trimmed : trimmed.Substring(0, space)).ToUpperInvariant();
                string argument = space < 0 ? "" : trimmed.Substring(space + 1).Trim();
                string[] args = argument.Length == 0 ? new string[0] : argument.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                switch (command)
                {
                    case "REG":
                        await HandleRegisterAsync(socket, stream, args, remote).ConfigureAwait(false);
                        break;
                    case "CONN":
                        handedOff = await HandleConnectAsync(socket, stream, args, remote).ConfigureAwait(false);
                        break;
                    case "ACCEPT":
                        handedOff = await HandleAcceptAsync(socket, stream, args, remote).ConfigureAwait(false);
                        break;
                    case "STAT":
                        await HandleStatusAsync(socket, stream, argument).ConfigureAwait(false);
                        break;
                    default:
                        await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && !NetErrors.IsTransport(ex) && !(ex is ProtocolException)) Log.Error("Máy chủ trung gian: lỗi xử lý kết nối " + remote, ex);
            }
            finally
            {
                if (pending) LeavePending(addressKey);
                if (!handedOff) Release(socket);
            }
        }

        private bool EnterPending(string addressKey)
        {
            bool warn = false;
            lock (_lock)
            {
                int count;
                _pendingByAddress.TryGetValue(addressKey, out count);
                if (count < MaxPendingPerAddress)
                {
                    _pendingByAddress[addressKey] = count + 1;
                    return true;
                }
                long now = Clock.NowMs;
                if (now - _lastPendingWarnMs >= PendingWarnIntervalMs)
                {
                    _lastPendingWarnMs = now;
                    warn = true;
                }
            }
            if (warn) Emit("Từ chối kết nối từ " + addressKey + ": quá " + MaxPendingPerAddress + " kết nối chưa gửi lệnh (các lần từ chối tiếp theo trong 10 giây sẽ không ghi nhật ký)");
            return false;
        }

        private void LeavePending(string addressKey)
        {
            lock (_lock)
            {
                int count;
                if (!_pendingByAddress.TryGetValue(addressKey, out count)) return;
                if (count <= 1) _pendingByAddress.Remove(addressKey);
                else _pendingByAddress[addressKey] = count - 1;
            }
        }

        private static void AdjustCount(Dictionary<string, int> table, string key, int delta)
        {
            int count;
            table.TryGetValue(key, out count);
            count += delta;
            if (count <= 0) table.Remove(key);
            else table[key] = count;
        }

        private static async Task<string> ReadFirstLineAsync(Stream stream)
        {
            var buffer = new byte[NetLines.MaxLineBytes + 1];
            var one = new byte[1];
            int count = 0;
            while (true)
            {
                int n = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);
                if (n <= 0) return null;
                byte b = one[0];
                if (b == (byte)'\n')
                {
                    if (count > 0 && buffer[count - 1] == (byte)'\r') count--;
                    return Encoding.ASCII.GetString(buffer, 0, count);
                }
                if (count >= NetLines.MaxLineBytes) throw new ProtocolException("Dòng lệnh quá dài");
                buffer[count++] = b;
            }
        }

        private static async Task WriteLineAsync(Socket socket, Stream stream, string line)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(line + "\n");
            Task write = stream.WriteAsync(bytes, 0, bytes.Length);
            using (var cts = new CancellationTokenSource())
            {
                Task finished = await Task.WhenAny(write, Task.Delay(WriteTimeoutMs, cts.Token)).ConfigureAwait(false);
                if (finished != write)
                {
                    NetSockets.Observe(write);
                    NetSockets.CloseQuietly(socket);
                    throw new TimeoutException("Ghi dữ liệu quá thời gian");
                }
                cts.Cancel();
            }
            await write.ConfigureAwait(false);
        }

        private static async Task<bool> TrySendToHostAsync(HostEntry host, string line)
        {
            await host.WriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await WriteLineAsync(host.Socket, host.Stream, line).ConfigureAwait(false);
                return true;
            }
            catch
            {
                NetSockets.CloseQuietly(host.Socket);
                return false;
            }
            finally
            {
                host.WriteLock.Release();
            }
        }

        private async Task HandleRegisterAsync(Socket socket, NetSocketStream stream, string[] args, string remote)
        {
            if (args.Length < 2 || args.Length > 3 || !NetLines.IsId(args[0]) || !NetLines.IsHex(args[1], 16, 64))
            {
                await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                return;
            }
            string id = args[0];
            string secret = args[1].ToLowerInvariant();
            string name = "";
            if (args.Length == 3)
            {
                try
                {
                    name = NetLines.Printable(Encoding.UTF8.GetString(Convert.FromBase64String(args[2])), 64);
                }
                catch (FormatException)
                {
                    await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                    return;
                }
            }
            var entry = new HostEntry
            {
                Id = id,
                Secret = secret,
                Name = name,
                Address = remote,
                AddressKey = NetSockets.AddressKeyOf(socket),
                Socket = socket,
                Stream = stream,
                LastSeenMs = Clock.NowMs
            };
            await entry.WriteLock.WaitAsync().ConfigureAwait(false);
            HostEntry old = null;
            string refusal = null;
            string why = null;
            try
            {
                lock (_lock)
                {
                    _hosts.TryGetValue(id, out old);
                    int fromAddress;
                    _hostsByAddress.TryGetValue(entry.AddressKey, out fromAddress);
                    if (old != null && !NetBytes.FixedTimeEquals(old.Secret, secret))
                    {
                        refusal = "ERR TAKEN";
                        why = "ID đang được dùng bởi máy khác";
                    }
                    else if (old == null && _hosts.Count >= MaxHosts)
                    {
                        refusal = "ERR FULL";
                        why = "đã đạt giới hạn " + MaxHosts + " máy";
                    }
                    else if ((old == null || old.AddressKey != entry.AddressKey) && fromAddress >= MaxHostsPerAddress)
                    {
                        refusal = "ERR FULL";
                        why = "địa chỉ " + entry.AddressKey + " đã đăng ký " + MaxHostsPerAddress + " máy";
                    }
                    else
                    {
                        if (old != null) AdjustCount(_hostsByAddress, old.AddressKey, -1);
                        AdjustCount(_hostsByAddress, entry.AddressKey, 1);
                        _hosts[id] = entry;
                    }
                }
                if (refusal != null)
                {
                    await WriteLineAsync(socket, stream, refusal).ConfigureAwait(false);
                    Emit("Từ chối đăng ký ID " + id + " từ " + remote + ": " + why);
                    return;
                }
                if (old != null)
                {
                    NetSockets.CloseQuietly(old.Socket);
                    Emit("Máy " + id + " đăng ký lại từ " + remote + ", thay thế kết nối cũ");
                }
                await WriteLineAsync(socket, stream, "OK").ConfigureAwait(false);
            }
            catch
            {
                RemoveHost(entry);
                throw;
            }
            finally
            {
                entry.WriteLock.Release();
            }
            Emit("Máy " + id + (name.Length > 0 ? " (" + name + ")" : "") + " trực tuyến từ " + remote);
            try
            {
                await ControlLoopAsync(entry).ConfigureAwait(false);
            }
            finally
            {
                bool removed = RemoveHost(entry);
                if (removed && !_disposed) Emit("Máy " + id + " ngoại tuyến");
            }
        }

        private bool RemoveHost(HostEntry entry)
        {
            bool removed = false;
            lock (_lock)
            {
                HostEntry current;
                if (_hosts.TryGetValue(entry.Id, out current) && ReferenceEquals(current, entry))
                {
                    _hosts.Remove(entry.Id);
                    AdjustCount(_hostsByAddress, entry.AddressKey, -1);
                    removed = true;
                }
            }
            NetSockets.CloseQuietly(entry.Socket);
            return removed;
        }

        private async Task ControlLoopAsync(HostEntry entry)
        {
            var buffer = new byte[2048];
            int length = 0;
            while (!_disposed)
            {
                int n = await entry.Stream.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
                if (n <= 0) return;
                Volatile.Write(ref entry.LastSeenMs, Clock.NowMs);
                length += n;
                int start = 0;
                for (int i = 0; i < length; i++)
                {
                    if (buffer[i] != (byte)'\n') continue;
                    int end = i;
                    if (end > start && buffer[end - 1] == (byte)'\r') end--;
                    string line = Encoding.ASCII.GetString(buffer, start, end - start).Trim();
                    start = i + 1;
                    if (string.Equals(line, "PING", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!await TrySendToHostAsync(entry, "PONG").ConfigureAwait(false)) return;
                    }
                }
                if (start > 0)
                {
                    Buffer.BlockCopy(buffer, start, buffer, 0, length - start);
                    length -= start;
                }
                if (length > NetLines.MaxLineBytes) return;
            }
        }

        private async Task<bool> HandleConnectAsync(Socket socket, NetSocketStream stream, string[] args, string remote)
        {
            if (args.Length != 1 || !NetLines.IsId(args[0]))
            {
                await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                return false;
            }
            string id = args[0];
            string ip = NetSockets.AddressKeyOf(socket);
            string refusal = null;
            string why = null;
            bool report = true;
            HostEntry host = null;
            PendingCall call = null;
            lock (_lock)
            {
                long now = Clock.NowMs;
                if (!Hit(_ipRate, ip, ConnPerIpPerMinute, now, out report))
                {
                    refusal = "ERR BUSY";
                    why = "quá " + ConnPerIpPerMinute + " yêu cầu/phút từ " + ip;
                }
                else if (!Hit(_idRate, id, ConnPerIdPerMinute, now, out report))
                {
                    refusal = "ERR BUSY";
                    why = "quá " + ConnPerIdPerMinute + " yêu cầu/phút tới máy " + id;
                }
                else if (!_hosts.TryGetValue(id, out host))
                {
                    refusal = "ERR OFFLINE";
                }
                else if (host.PendingCalls >= MaxPendingPerHost)
                {
                    refusal = "ERR BUSY";
                    why = "máy " + id + " có quá nhiều yêu cầu đang chờ";
                    report = true;
                }
                else
                {
                    host.PendingCalls++;
                    call = new PendingCall { Token = IdGen.RandomHex(16), Host = host };
                    _calls[call.Token] = call;
                }
            }
            if (refusal != null)
            {
                if (why == null) Emit(remote + " yêu cầu kết nối tới máy " + id + " nhưng máy này không trực tuyến");
                else if (report) Emit("Từ chối " + remote + " → " + id + ": " + why + " (các yêu cầu bị từ chối tiếp theo sẽ không ghi nhật ký)");
                await WriteLineAsync(socket, stream, refusal).ConfigureAwait(false);
                return false;
            }
            if (!await TrySendToHostAsync(host, "CALL " + call.Token + " " + remote).ConfigureAwait(false))
            {
                if (TakeCall(call))
                {
                    await WriteLineAsync(socket, stream, "ERR OFFLINE").ConfigureAwait(false);
                    return false;
                }
            }
            Emit(remote + " yêu cầu kết nối tới máy " + id);
            using (var cts = new CancellationTokenSource())
            {
                Task finished = await Task.WhenAny(call.Accepted.Task, Task.Delay(CallTimeoutMs, cts.Token)).ConfigureAwait(false);
                cts.Cancel();
                if (finished != call.Accepted.Task && TakeCall(call))
                {
                    Emit("Máy " + id + " không trả lời yêu cầu từ " + remote);
                    await WriteLineAsync(socket, stream, "ERR TIMEOUT").ConfigureAwait(false);
                    return false;
                }
            }
            Accepted accepted;
            try
            {
                accepted = await call.Accepted.Task.ConfigureAwait(false);
            }
            catch (Exception)
            {
                return false;
            }
            await PairAsync(socket, stream, accepted.Socket, accepted.Stream, remote, id).ConfigureAwait(false);
            return true;
        }

        private bool TakeCall(PendingCall call)
        {
            lock (_lock)
            {
                PendingCall current;
                if (!_calls.TryGetValue(call.Token, out current) || !ReferenceEquals(current, call)) return false;
                _calls.Remove(call.Token);
                call.Host.PendingCalls--;
                return true;
            }
        }

        private async Task<bool> HandleAcceptAsync(Socket socket, NetSocketStream stream, string[] args, string remote)
        {
            if (args.Length != 1)
            {
                await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                return false;
            }
            string token = args[0].ToLowerInvariant();
            PendingCall call = null;
            lock (_lock)
            {
                if (_calls.TryGetValue(token, out call))
                {
                    _calls.Remove(token);
                    call.Host.PendingCalls--;
                }
            }
            if (call == null)
            {
                await WriteLineAsync(socket, stream, "ERR NOTFOUND").ConfigureAwait(false);
                return false;
            }
            call.Accepted.TrySetResult(new Accepted { Socket = socket, Stream = stream });
            return true;
        }

        private async Task HandleStatusAsync(Socket socket, NetSocketStream stream, string argument)
        {
            string[] ids = argument.Length == 0 ? new string[0] : argument.Split(',');
            if (ids.Length > MaxStatIds)
            {
                await WriteLineAsync(socket, stream, "ERR BADREQ").ConfigureAwait(false);
                return;
            }
            var values = new string[ids.Length];
            lock (_lock)
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    string id = ids[i].Trim();
                    values[i] = NetLines.IsId(id) && _hosts.ContainsKey(id) ? "1" : "0";
                }
            }
            await WriteLineAsync(socket, stream, values.Length == 0 ? "STAT" : "STAT " + string.Join(",", values)).ConfigureAwait(false);
        }

        private async Task PairAsync(Socket viewerSocket, NetSocketStream viewerStream, Socket hostSocket, NetSocketStream hostStream, string viewerAddress, string id)
        {
            try
            {
                await WriteLineAsync(hostSocket, hostStream, "OK").ConfigureAwait(false);
                await WriteLineAsync(viewerSocket, viewerStream, "OK").ConfigureAwait(false);
            }
            catch
            {
                Release(viewerSocket);
                Release(hostSocket);
                return;
            }
            int active = Interlocked.Increment(ref _pairs);
            Emit("Đã ghép nối " + viewerAddress + " với máy " + id + " (đang có " + active + " phiên)");
            long startMs = Clock.NowMs;
            var counters = new long[2];
            try
            {
                Task<bool> up = PumpAsync(viewerStream, hostSocket, hostStream, counters, 0);
                Task<bool> down = PumpAsync(hostStream, viewerSocket, viewerStream, counters, 1);
                Task<bool> first = await Task.WhenAny(up, down).ConfigureAwait(false);
                Task<bool> second = ReferenceEquals(first, up) ? down : up;
                if (!first.Result)
                {
                    NetSockets.CloseQuietly(viewerSocket);
                    NetSockets.CloseQuietly(hostSocket);
                }
                else
                {
                    using (var cts = new CancellationTokenSource())
                    {
                        Task done = await Task.WhenAny(second, Task.Delay(HalfCloseGraceMs, cts.Token)).ConfigureAwait(false);
                        cts.Cancel();
                        if (done != second)
                        {
                            NetSockets.CloseQuietly(viewerSocket);
                            NetSockets.CloseQuietly(hostSocket);
                        }
                    }
                }
                try { await second.ConfigureAwait(false); } catch { }
            }
            finally
            {
                Release(viewerSocket);
                Release(hostSocket);
                Interlocked.Decrement(ref _pairs);
                if (!_disposed)
                {
                    Emit("Kết thúc phiên " + viewerAddress + " ↔ máy " + id + " sau " + Fmt.Duration(TimeSpan.FromMilliseconds(Clock.NowMs - startMs)) +
                         " (gửi " + Fmt.Bytes(Interlocked.Read(ref counters[0])) + ", nhận " + Fmt.Bytes(Interlocked.Read(ref counters[1])) + ")");
                }
            }
        }

        private static async Task<bool> PumpAsync(Stream from, Socket toSocket, Stream to, long[] counters, int index)
        {
            var buffer = new byte[PipeBufferBytes];
            try
            {
                while (true)
                {
                    int n = await from.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (n <= 0)
                    {
                        try { toSocket.Shutdown(SocketShutdown.Send); } catch { }
                        return true;
                    }
                    await to.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                    Interlocked.Add(ref counters[index], n);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool Hit(Dictionary<string, RateWindow> table, string key, int limit, long now, out bool firstRejection)
        {
            RateWindow window;
            if (!table.TryGetValue(key, out window))
            {
                if (table.Count >= MaxTrackedRateKeys) table.Clear();
                window = new RateWindow();
                table[key] = window;
            }
            return window.TryHit(now, limit, out firstRejection);
        }

        private void Sweep(object state)
        {
            try
            {
                long now = Clock.NowMs;
                var stale = new List<HostEntry>();
                lock (_lock)
                {
                    foreach (var host in _hosts.Values)
                    {
                        if (now - Volatile.Read(ref host.LastSeenMs) > HostSilenceMs) stale.Add(host);
                    }
                    TrimRates(_ipRate, now);
                    TrimRates(_idRate, now);
                }
                foreach (var host in stale)
                {
                    Emit("Máy " + host.Id + " im lặng quá " + HostSilenceMs / 1000 + " giây, đóng kết nối");
                    NetSockets.CloseQuietly(host.Socket);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Máy chủ trung gian: lỗi dọn dẹp", ex);
            }
        }

        private static void TrimRates(Dictionary<string, RateWindow> table, long now)
        {
            List<string> empty = null;
            foreach (var pair in table)
            {
                if (pair.Value.Trim(now)) (empty ?? (empty = new List<string>())).Add(pair.Key);
            }
            if (empty == null) return;
            foreach (var key in empty) table.Remove(key);
        }

        private void Emit(string message)
        {
            Log.Info("[Relay] " + message);
            var handler = LogMessage;
            if (handler == null) return;
            try
            {
                handler(message);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý nhật ký máy chủ trung gian", ex);
            }
        }

        public void Dispose()
        {
            List<Socket> sockets;
            List<PendingCall> calls;
            Timer timer;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                sockets = new List<Socket>(_listeners);
                sockets.AddRange(_live);
                calls = new List<PendingCall>(_calls.Values);
                _listeners.Clear();
                _live.Clear();
                _calls.Clear();
                _hosts.Clear();
                _hostsByAddress.Clear();
                _pendingByAddress.Clear();
                timer = _sweepTimer;
                _sweepTimer = null;
            }
            bool wasRunning = _running;
            _running = false;
            try { timer?.Dispose(); } catch { }
            foreach (var call in calls) call.Accepted.TrySetCanceled();
            foreach (var socket in sockets) NetSockets.CloseQuietly(socket);
            if (wasRunning) Emit("Máy chủ trung gian đã dừng");
        }

        public static int RunConsole(string[] args)
        {
            int port = Endpoints.RelayPort;
            var console = NetConsole.Open();
            if (console.Allocated)
            {
                try { NetNative.SetConsoleTitle("RemoteDesk Relay"); } catch { }
            }
            if (args != null && args.Length > 1)
            {
                int parsed;
                if (!int.TryParse(args[1], out parsed) || parsed < 1 || parsed > 65535)
                {
                    console.WriteLine("Cổng không hợp lệ: " + args[1] + ". Cách dùng: RemoteDesk.exe --relay [cổng]");
                    return 1;
                }
                port = parsed;
            }
            using (var stop = new ManualResetEvent(false))
            using (var stopped = new ManualResetEvent(false))
            {
                NetNative.ConsoleCtrlHandler handler = type =>
                {
                    try { stop.Set(); } catch { }
                    try { stopped.WaitOne(3000); } catch { }
                    return true;
                };
                NetConsole.KeepAlive(handler);
                try { NetNative.SetConsoleCtrlHandler(handler, true); } catch { }
                try
                {
                    using (var server = new RelayServer(port))
                    {
                        server.LogMessage += message => console.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message);
                        server.Start();
                        if (!server.Running)
                        {
                            console.WriteLine("Lỗi: " + server.LastError);
                            return 1;
                        }
                        console.WriteLine("RemoteDesk Relay đang chạy trên cổng " + server.Port);
                        console.WriteLine("Nhấn Ctrl+C để dừng.");
                        stop.WaitOne();
                        console.WriteLine("Đang dừng máy chủ trung gian...");
                    }
                    return 0;
                }
                finally
                {
                    try { stopped.Set(); } catch { }
                }
            }
        }
    }

    internal sealed class NetConsole
    {
        private static readonly object KeepAliveLock = new object();
        private static readonly List<Delegate> KeptDelegates = new List<Delegate>();
        private readonly object _lock = new object();
        private readonly IntPtr _console;
        private readonly IntPtr _redirected;

        private NetConsole(IntPtr console, IntPtr redirected, bool allocated)
        {
            _console = console;
            _redirected = redirected;
            Allocated = allocated;
        }

        public bool Allocated { get; }

        public static void KeepAlive(Delegate d)
        {
            lock (KeepAliveLock) KeptDelegates.Add(d);
        }

        public static NetConsole Open()
        {
            IntPtr redirected = IntPtr.Zero;
            try
            {
                IntPtr std = NetNative.GetStdHandle(NetNative.StdOutputHandle);
                if (std != IntPtr.Zero && std != new IntPtr(-1))
                {
                    int type = NetNative.GetFileType(std);
                    if (type == NetNative.FileTypeDisk || type == NetNative.FileTypePipe) redirected = std;
                }
            }
            catch
            {
            }
            IntPtr console = IntPtr.Zero;
            bool allocated = false;
            try
            {
                bool attached = NetNative.AttachConsole(NetNative.AttachParentProcess);
                if (!attached && redirected == IntPtr.Zero) allocated = NetNative.AllocConsole();
                if (redirected == IntPtr.Zero && (attached || allocated))
                {
                    IntPtr handle = NetNative.CreateFile("CONOUT$", NetNative.GenericRead | NetNative.GenericWrite, NetNative.FileShareRead | NetNative.FileShareWrite, IntPtr.Zero, NetNative.OpenExisting, 0, IntPtr.Zero);
                    if (handle != IntPtr.Zero && handle != new IntPtr(-1)) console = handle;
                }
            }
            catch
            {
            }
            return new NetConsole(console, redirected, allocated);
        }

        public void WriteLine(string text)
        {
            string line = (text ?? "") + "\r\n";
            lock (_lock)
            {
                try
                {
                    if (_redirected != IntPtr.Zero)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(line);
                        int written;
                        NetNative.WriteFile(_redirected, bytes, bytes.Length, out written, IntPtr.Zero);
                    }
                    else if (_console != IntPtr.Zero)
                    {
                        int written;
                        NetNative.WriteConsoleW(_console, line, line.Length, out written, IntPtr.Zero);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
