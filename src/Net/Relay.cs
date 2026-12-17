using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    public static class Endpoints
    {
        public const int RelayPort = 21800;
        public const int DirectPort = 21801;
        public const int DiscoveryPort = 21802;

        public static bool TryParse(string text, int defaultPort, out string host, out int port)
        {
            host = null;
            port = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            s = s.TrimEnd('/');
            if (s.Length == 0) return false;
            string h;
            string portText = null;
            IPAddress literal;
            if (s[0] == '[')
            {
                int close = s.IndexOf(']');
                if (close < 0) return false;
                h = s.Substring(1, close - 1);
                string rest = s.Substring(close + 1);
                if (rest.Length > 0)
                {
                    if (rest[0] != ':') return false;
                    portText = rest.Substring(1);
                }
                if (!IPAddress.TryParse(h, out literal) || literal.AddressFamily != AddressFamily.InterNetworkV6) return false;
            }
            else
            {
                int first = s.IndexOf(':');
                int last = s.LastIndexOf(':');
                if (first < 0)
                {
                    h = s;
                }
                else if (first == last)
                {
                    h = s.Substring(0, first);
                    portText = s.Substring(first + 1);
                }
                else
                {
                    if (!IPAddress.TryParse(s, out literal) || literal.AddressFamily != AddressFamily.InterNetworkV6) return false;
                    h = s;
                }
            }
            int p = defaultPort;
            if (portText != null)
            {
                if (portText.Length == 0 || portText.Length > 5) return false;
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out p)) return false;
            }
            if (p < 1 || p > 65535) return false;
            if (!IsValidHost(h)) return false;
            host = h;
            port = p;
            return true;
        }

        private static bool IsValidHost(string h)
        {
            if (string.IsNullOrEmpty(h) || h.Length > 253) return false;
            foreach (char c in h)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            }
            IPAddress literal;
            if (h.IndexOf(':') >= 0) return IPAddress.TryParse(h, out literal);
            bool numeric = true;
            foreach (char c in h)
            {
                if (!(char.IsDigit(c) || c == '.'))
                {
                    numeric = false;
                    break;
                }
            }
            if (numeric)
            {
                string[] parts = h.Split('.');
                if (parts.Length != 4) return false;
                foreach (string part in parts)
                {
                    int v;
                    if (part.Length == 0 || part.Length > 3 || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out v) || v > 255) return false;
                }
                return true;
            }
            return Uri.CheckHostName(h) == UriHostNameType.Dns;
        }
    }

    public enum RelayState
    {
        Disabled,
        Connecting,
        Online,
        Error
    }

    public class RelayException : Exception
    {
        public string Code { get; }
        public RelayException(string code, string message) : base(message) { Code = code; }
    }

    public sealed class RelayHostClient : IDisposable
    {
        public const string TakenMessage = "ID này đang được dùng trên một máy khác (thường gặp khi máy được ghost hoặc nhân bản). Vào Cài đặt → Chung → Tạo ID mới.";
        private static readonly int[] BackoffSeconds = { 2, 5, 10, 20, 30 };
        private const int ConnectTimeoutMs = 10000;
        private const int ReplyTimeoutMs = 10000;
        private const int PingIntervalMs = 20000;
        private const int SilenceLimitMs = 60000;
        private const int TakenRetryMs = 30000;
        private const int ReconnectAfterDropMs = 1000;
        private const int StableOnlineMs = 10000;
        private const int MaxNameChars = 64;
        private const int MaxConcurrentCalls = 16;

        private readonly string _server;
        private readonly string _id;
        private readonly string _secret;
        private readonly string _displayName;
        private readonly object _lock = new object();
        private readonly object _writeLock = new object();
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private volatile RelayState _state = RelayState.Disabled;
        private volatile string _lastError = "";
        private volatile bool _disposed;
        private bool _started;
        private Socket _control;
        private long _lastReceiveMs;
        private int _activeCalls;

        private enum Outcome
        {
            Dropped,
            Taken,
            Failed,
            Fatal
        }

        private sealed class ControlLink
        {
            public Socket Socket;
            public Stream Stream;
        }

        public RelayHostClient(string server, string id, string secret, string displayName)
        {
            _server = (server ?? "").Trim();
            _id = IdGen.NormalizeId(id) ?? (id ?? "").Trim();
            _secret = (secret ?? "").Trim().ToLowerInvariant();
            string name = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Trim();
            _displayName = name.Length > MaxNameChars ? name.Substring(0, MaxNameChars) : name;
        }

        public RelayState State => _state;
        public string LastError => _lastError;
        public string Server => _server;
        public event Action<Stream, string> IncomingStream;
        public event Action StateChanged;

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }
            SetState(RelayState.Connecting, null);
            var thread = new Thread(Run) { IsBackground = true, Name = "NetRelayHost" };
            thread.Start();
        }

        private void Run()
        {
            try
            {
                string host;
                int port;
                if (!Endpoints.TryParse(_server, Endpoints.RelayPort, out host, out port))
                {
                    SetState(RelayState.Error, "Địa chỉ máy chủ trung gian không hợp lệ: " + _server);
                    return;
                }
                if (!NetLines.IsId(_id) || !NetLines.IsHex(_secret, 16, 64))
                {
                    SetState(RelayState.Error, "ID hoặc khóa đăng ký với máy chủ trung gian không hợp lệ");
                    return;
                }
                int failures = 0;
                while (!_disposed)
                {
                    SetState(RelayState.Connecting, null);
                    string error;
                    long onlineMs;
                    Outcome outcome = Session(host, port, out error, out onlineMs);
                    if (_disposed) break;
                    int waitMs;
                    switch (outcome)
                    {
                        case Outcome.Dropped:
                            SetState(RelayState.Connecting, error);
                            if (onlineMs >= StableOnlineMs)
                            {
                                failures = 0;
                                waitMs = ReconnectAfterDropMs;
                            }
                            else
                            {
                                waitMs = BackoffSeconds[Math.Min(failures, BackoffSeconds.Length - 1)] * 1000;
                                failures++;
                            }
                            break;
                        case Outcome.Taken:
                            SetState(RelayState.Error, TakenMessage);
                            waitMs = TakenRetryMs;
                            break;
                        case Outcome.Fatal:
                            SetState(RelayState.Error, error);
                            return;
                        default:
                            SetState(RelayState.Error, error);
                            waitMs = BackoffSeconds[Math.Min(failures, BackoffSeconds.Length - 1)] * 1000;
                            failures++;
                            break;
                    }
                    if (_stop.WaitOne(waitMs)) break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi luồng kết nối máy chủ trung gian", ex);
                SetState(RelayState.Error, "Lỗi kết nối máy chủ trung gian: " + ex.Message);
            }
        }

        private Outcome Session(string host, int port, out string error, out long onlineMs)
        {
            error = null;
            onlineMs = 0;
            bool online = false;
            long onlineSince = 0;
            Socket socket;
            try
            {
                socket = NetSockets.ConnectTcp(host, port, ConnectTimeoutMs, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                error = "Đã dừng";
                return Outcome.Dropped;
            }
            catch (Exception ex)
            {
                error = "Không kết nối được máy chủ trung gian " + _server + " (" + NetErrors.Describe(ex) + ")";
                return Outcome.Failed;
            }
            lock (_lock)
            {
                if (_disposed)
                {
                    NetSockets.CloseQuietly(socket);
                    return Outcome.Dropped;
                }
                _control = socket;
            }
            Timer pingTimer = null;
            try
            {
                SocketTuning.Apply(socket);
                var stream = new NetSocketStream(socket);
                string reply;
                var deadline = new NetDeadline(socket, ReplyTimeoutMs, CancellationToken.None);
                try
                {
                    lock (_writeLock) NetLines.Write(stream, "REG " + _id + " " + _secret + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_displayName)));
                    reply = NetLines.Read(stream);
                }
                catch (Exception ex)
                {
                    bool expired = deadline.Expired;
                    deadline.Dispose();
                    error = expired ? "Máy chủ trung gian " + _server + " không phản hồi" : "Mất kết nối với máy chủ trung gian " + _server + " (" + NetErrors.Describe(ex) + ")";
                    return Outcome.Failed;
                }
                if (!deadline.Complete())
                {
                    error = "Máy chủ trung gian " + _server + " không phản hồi";
                    return Outcome.Failed;
                }
                if (reply == null)
                {
                    error = "Máy chủ trung gian " + _server + " đã đóng kết nối";
                    return Outcome.Failed;
                }
                if (reply == "ERR TAKEN") return Outcome.Taken;
                if (reply == "ERR FULL")
                {
                    error = "Máy chủ trung gian đã đầy, vui lòng thử lại sau";
                    return Outcome.Failed;
                }
                if (reply == "ERR BADREQ")
                {
                    error = "Máy chủ trung gian từ chối yêu cầu đăng ký";
                    return Outcome.Failed;
                }
                if (reply != "OK")
                {
                    error = "Máy chủ trung gian trả lời không hợp lệ: " + NetLines.Printable(reply, 40);
                    return Outcome.Failed;
                }
                Volatile.Write(ref _lastReceiveMs, Clock.NowMs);
                SetState(RelayState.Online, "");
                online = true;
                onlineSince = Clock.NowMs;
                Log.Info("Đã đăng ký ID " + _id + " với máy chủ trung gian " + _server);
                pingTimer = new Timer(PingTick, new ControlLink { Socket = socket, Stream = stream }, PingIntervalMs, PingIntervalMs);
                while (!_disposed)
                {
                    string line = NetLines.Read(stream);
                    if (line == null) break;
                    Volatile.Write(ref _lastReceiveMs, Clock.NowMs);
                    if (line == "PONG") continue;
                    if (line.StartsWith("CALL ", StringComparison.Ordinal)) HandleCall(host, port, line);
                }
                error = "Mất kết nối với máy chủ trung gian, đang kết nối lại...";
                onlineMs = Clock.NowMs - onlineSince;
                return Outcome.Dropped;
            }
            catch (Exception ex)
            {
                if (online) onlineMs = Clock.NowMs - onlineSince;
                error = _state == RelayState.Online
                    ? "Mất kết nối với máy chủ trung gian, đang kết nối lại..."
                    : "Lỗi kết nối máy chủ trung gian " + _server + " (" + NetErrors.Describe(ex) + ")";
                return _state == RelayState.Online ? Outcome.Dropped : Outcome.Failed;
            }
            finally
            {
                try { pingTimer?.Dispose(); } catch { }
                lock (_lock)
                {
                    if (ReferenceEquals(_control, socket)) _control = null;
                }
                NetSockets.CloseQuietly(socket);
                if (_state == RelayState.Online && !_disposed) Log.Info("Mất kết nối với máy chủ trung gian " + _server);
            }
        }

        private void PingTick(object state)
        {
            var link = (ControlLink)state;
            try
            {
                if (_disposed) return;
                if (Clock.NowMs - Volatile.Read(ref _lastReceiveMs) > SilenceLimitMs)
                {
                    Log.Warn("Máy chủ trung gian không phản hồi quá 60 giây, kết nối lại");
                    NetSockets.CloseQuietly(link.Socket);
                    return;
                }
                lock (_writeLock) NetLines.Write(link.Stream, "PING");
            }
            catch (Exception)
            {
                NetSockets.CloseQuietly(link.Socket);
            }
        }

        private void HandleCall(string host, int port, string line)
        {
            string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return;
            string token = parts[1];
            if (!NetLines.IsHex(token, 32, 32)) return;
            string viewer = parts.Length > 2 ? NetLines.Printable(parts[2], 64) : "?";
            if (Interlocked.Increment(ref _activeCalls) > MaxConcurrentCalls)
            {
                Interlocked.Decrement(ref _activeCalls);
                Log.Warn("Bỏ qua yêu cầu kết nối từ " + viewer + ": quá nhiều yêu cầu cùng lúc");
                return;
            }
            try
            {
                var thread = new Thread(() =>
                {
                    try { AnswerCall(host, port, token.ToLowerInvariant(), viewer); }
                    finally { Interlocked.Decrement(ref _activeCalls); }
                }) { IsBackground = true, Name = "NetRelayCall" };
                thread.Start();
            }
            catch (Exception ex)
            {
                Interlocked.Decrement(ref _activeCalls);
                Log.Error("Không tạo được luồng trả lời yêu cầu kết nối từ " + viewer, ex);
            }
        }

        private void AnswerCall(string host, int port, string token, string viewer)
        {
            Socket socket = null;
            Stream handedOff = null;
            try
            {
                socket = NetSockets.ConnectTcp(host, port, ConnectTimeoutMs, _cts.Token);
                SocketTuning.Apply(socket);
                var stream = new NetSocketStream(socket);
                string reply;
                using (var deadline = new NetDeadline(socket, ReplyTimeoutMs, _cts.Token))
                {
                    NetLines.Write(stream, "ACCEPT " + token);
                    reply = NetLines.Read(stream);
                    if (!deadline.Complete()) reply = null;
                }
                if (reply != "OK")
                {
                    Log.Warn("Máy chủ trung gian không ghép nối được yêu cầu từ " + viewer + ": " + NetLines.Printable(reply ?? "không phản hồi", 40));
                    return;
                }
                var handler = IncomingStream;
                if (_disposed || handler == null) return;
                handedOff = stream;
                socket = null;
                handler(stream, "relay:" + viewer);
                handedOff = null;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Warn("Không trả lời được yêu cầu kết nối qua máy chủ trung gian từ " + viewer + ": " + NetErrors.Describe(ex));
            }
            finally
            {
                NetSockets.CloseQuietly(socket);
                if (handedOff != null) NetSockets.CloseQuietly(handedOff);
            }
        }

        private void SetState(RelayState state, string error)
        {
            bool changed;
            lock (_lock)
            {
                if (_disposed) return;
                changed = _state != state;
                if (error != null && error != _lastError)
                {
                    _lastError = error;
                    changed = true;
                }
                _state = state;
            }
            if (changed) RaiseStateChanged();
        }

        private void RaiseStateChanged()
        {
            var handler = StateChanged;
            if (handler == null) return;
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý thay đổi trạng thái máy chủ trung gian", ex);
            }
        }

        public void Dispose()
        {
            Socket control;
            bool changed;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                control = _control;
                _control = null;
                changed = _state != RelayState.Disabled;
                _state = RelayState.Disabled;
            }
            try { _stop.Set(); } catch { }
            try { _cts.Cancel(); } catch { }
            NetSockets.CloseQuietly(control);
            if (changed) ThreadPool.QueueUserWorkItem(_ => RaiseStateChanged());
        }
    }

    public static class RelayConnector
    {
        public const int MaxStatIds = 200;
        private const int StatIdsPerLine = (NetLines.MaxLineBytes - 4) / 10;

        public static Stream ConnectToHost(string server, string targetId, int timeoutMs, CancellationToken ct)
        {
            string id = IdGen.NormalizeId(targetId);
            if (id == null) throw new ArgumentException("ID máy cần kết nối không hợp lệ", nameof(targetId));
            string host;
            int port;
            string display = (server ?? "").Trim();
            if (!Endpoints.TryParse(display, Endpoints.RelayPort, out host, out port))
            {
                throw new RelayException("UNREACHABLE", "Địa chỉ máy chủ trung gian không hợp lệ: " + display);
            }
            if (timeoutMs <= 0) timeoutMs = 25000;
            long deadlineMs = Clock.NowMs + timeoutMs;
            Socket socket;
            try
            {
                socket = NetSockets.ConnectTcp(host, port, Math.Min(10000, timeoutMs), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn("Không kết nối được máy chủ trung gian " + display + ": " + NetErrors.Describe(ex));
                throw new RelayException("UNREACHABLE", "Không kết nối được máy chủ trung gian " + display);
            }
            bool success = false;
            var watch = new NetDeadline(socket, (int)Math.Max(1000, deadlineMs - Clock.NowMs), ct);
            try
            {
                SocketTuning.Apply(socket);
                var stream = new NetSocketStream(socket);
                string reply;
                try
                {
                    NetLines.Write(stream, "CONN " + id);
                    reply = NetLines.Read(stream);
                }
                catch (Exception)
                {
                    if (watch.Cancelled || ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    if (watch.Expired) throw new RelayException("TIMEOUT", "Máy kia không phản hồi");
                    throw new RelayException("UNREACHABLE", "Mất kết nối với máy chủ trung gian " + display);
                }
                if (!watch.Complete())
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    throw new RelayException("TIMEOUT", "Máy kia không phản hồi");
                }
                if (reply == null) throw new RelayException("UNREACHABLE", "Máy chủ trung gian " + display + " đã đóng kết nối");
                if (reply == "OK")
                {
                    success = true;
                    return stream;
                }
                throw MapError(reply, display);
            }
            finally
            {
                watch.Dispose();
                if (!success) NetSockets.CloseQuietly(socket);
            }
        }

        private static RelayException MapError(string reply, string server)
        {
            string code = reply.StartsWith("ERR ", StringComparison.Ordinal) ? reply.Substring(4).Trim() : NetLines.Printable(reply, 32);
            switch (code)
            {
                case "OFFLINE": return new RelayException("OFFLINE", "Máy có ID này hiện không trực tuyến");
                case "TIMEOUT": return new RelayException("TIMEOUT", "Máy kia không phản hồi");
                case "BUSY": return new RelayException("BUSY", "Máy chủ trung gian đang bận, vui lòng thử lại");
                case "BADREQ": return new RelayException("BADREQ", "Máy chủ trung gian không hiểu yêu cầu kết nối");
                default: return new RelayException(code, "Máy chủ trung gian " + server + " báo lỗi: " + code);
            }
        }

        public static Dictionary<string, bool> QueryStatus(string server, IEnumerable<string> ids, int timeoutMs)
        {
            var result = new Dictionary<string, bool>(StringComparer.Ordinal);
            try
            {
                string host;
                int port;
                if (ids == null || !Endpoints.TryParse(server, Endpoints.RelayPort, out host, out port)) return result;
                if (timeoutMs <= 0) timeoutMs = 5000;
                var originals = new List<KeyValuePair<string, string>>();
                var unique = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string raw in ids)
                {
                    string id = IdGen.NormalizeId(raw);
                    if (id == null) continue;
                    originals.Add(new KeyValuePair<string, string>(raw, id));
                    if (seen.Add(id)) unique.Add(id);
                }
                if (unique.Count == 0) return result;
                long deadline = Clock.NowMs + timeoutMs;
                var online = new Dictionary<string, bool>(StringComparer.Ordinal);
                int perBatch = Math.Min(MaxStatIds, StatIdsPerLine);
                for (int start = 0; start < unique.Count; start += perBatch)
                {
                    int remaining = (int)(deadline - Clock.NowMs);
                    if (remaining <= 0) break;
                    var batch = unique.GetRange(start, Math.Min(perBatch, unique.Count - start));
                    if (!QueryBatch(host, port, batch, remaining, online)) break;
                }
                foreach (var pair in originals)
                {
                    bool value;
                    if (!online.TryGetValue(pair.Value, out value)) continue;
                    result[pair.Value] = value;
                    if (pair.Key != null) result[pair.Key] = value;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không truy vấn được trạng thái từ máy chủ trung gian: " + ex.Message);
            }
            return result;
        }

        private static bool QueryBatch(string host, int port, List<string> batch, int timeoutMs, Dictionary<string, bool> output)
        {
            Socket socket = null;
            try
            {
                socket = NetSockets.ConnectTcp(host, port, timeoutMs, CancellationToken.None);
                string reply;
                using (var watch = new NetDeadline(socket, timeoutMs, CancellationToken.None))
                {
                    var stream = new NetSocketStream(socket);
                    NetLines.Write(stream, "STAT " + string.Join(",", batch));
                    reply = NetLines.Read(stream);
                    if (!watch.Complete()) return false;
                }
                if (reply == null || !reply.StartsWith("STAT", StringComparison.Ordinal)) return false;
                string rest = reply.Substring(4).Trim();
                string[] values = rest.Length == 0 ? new string[0] : rest.Split(',');
                if (values.Length != batch.Count) return false;
                for (int i = 0; i < values.Length; i++) output[batch[i]] = values[i].Trim() == "1";
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Truy vấn trạng thái thất bại: " + NetErrors.Describe(ex));
                return false;
            }
            finally
            {
                NetSockets.CloseQuietly(socket);
            }
        }
    }
}
