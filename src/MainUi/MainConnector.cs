using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class MainConnectRequest
    {
        public string Target = "";
        public string Password = "";
        public ConnectMode Mode;
        public string Label;
        public bool SaveToBook;
        public bool UsedSavedPassword;
    }

    internal static class MainConnector
    {
        public const int SessionOpenTimeoutMs = 30000;
        private const string ReachFailureKey = "RemoteDesk.ReachFailure";

        public static ViewerSession Connect(string target, string password, ConnectMode mode, string relayServer, string myName, string myId, Action<string> progress, CancellationToken ct)
        {
            Action<string> report = text =>
            {
                if (progress == null || string.IsNullOrEmpty(text)) return;
                try { progress(text); }
                catch (Exception ex) { Log.Warn("Lỗi hiển thị tiến trình kết nối: " + ex.Message); }
            };
            ct.ThrowIfCancellationRequested();
            report("Đang chuẩn bị kết nối...");
            SecureChannel channel;
            try
            {
                channel = Connection.ConnectViewer(target, password, relayServer ?? "", report, ct);
            }
            catch (Exception ex)
            {
                MarkReachFailure(ex);
                throw;
            }
            if (channel == null) throw new IOException("Không kết nối được tới máy kia");
            try
            {
                ct.ThrowIfCancellationRequested();
                ViewerSession session;
                using (ct.Register(() => CloseQuietly(channel, "Đã hủy kết nối")))
                {
                    session = ViewerSession.Open(channel, mode, myName ?? "", myId ?? "", report, SessionOpenTimeoutMs);
                }
                if (session == null) throw new IOException("Máy kia không phản hồi");
                if (ct.IsCancellationRequested)
                {
                    DisposeQuietly(session, "Đã hủy kết nối");
                    throw new OperationCanceledException(ct);
                }
                return session;
            }
            catch
            {
                CloseQuietly(channel, "Đã hủy kết nối");
                throw;
            }
        }

        internal static void MarkReachFailure(Exception error)
        {
            if (error == null) return;
            try { error.Data[ReachFailureKey] = true; }
            catch (Exception ex) { Log.Warn("Không đánh dấu được lỗi kết nối: " + ex.Message); }
        }

        internal static bool IsReachFailure(Exception error)
        {
            if (error == null) return false;
            try { return error.Data.Contains(ReachFailureKey); }
            catch { return false; }
        }

        public static bool SuggestsConnectionSettings(Exception error, string target, string relayServer)
        {
            var ex = Unwrap(error);
            switch (ex)
            {
                case null:
                    return false;
                case RelayException relay:
                    string code = (relay.Code ?? "").Trim().ToUpperInvariant();
                    return code == "OFFLINE" || code == "UNREACHABLE";
                case AuthFailedException _:
                case ConnectRejectedException _:
                case OperationCanceledException _:
                case ArgumentException _:
                    return false;
            }
            if (IdGen.NormalizeId(target) == null || !string.IsNullOrWhiteSpace(relayServer)) return false;
            return IsReachFailure(ex) || IsReachFailure(error);
        }

        public static Exception Unwrap(Exception error)
        {
            var ex = error;
            for (int guard = 0; guard < 10 && ex != null; guard++)
            {
                if (ex is AggregateException agg && agg.InnerExceptions.Count >= 1)
                {
                    ex = agg.InnerExceptions[0];
                    continue;
                }
                if (ex is TargetInvocationException tie && tie.InnerException != null)
                {
                    ex = tie.InnerException;
                    continue;
                }
                break;
            }
            return ex;
        }

        public static bool HasVietnameseText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
            {
                if (c > 0x7F) return true;
            }
            return false;
        }

        public static string Describe(Exception error)
        {
            var ex = Unwrap(error);
            switch (ex)
            {
                case null:
                    return "Không kết nối được tới máy kia.";
                case AuthFailedException _:
                    return "Sai mật khẩu. Vui lòng kiểm tra lại.";
                case ConnectRejectedException rejected:
                    return DescribeRejected(rejected);
                case RelayException relay:
                    return DescribeRelay(relay);
                case OperationCanceledException _:
                    return "Đã hủy kết nối.";
                case ArgumentException argument:
                    return DescribeArgument(argument);
                case SocketException socket:
                    return DescribeSocket(socket);
                case TimeoutException timeout:
                    return HasVietnameseText(timeout.Message) ? EndSentence(timeout.Message) : "Hết thời gian chờ phản hồi từ máy kia. Vui lòng thử lại.";
                case ProtocolException _:
                    return "Dữ liệu nhận được từ máy kia không hợp lệ. Hai máy có thể đang dùng phiên bản RemoteDesk khác nhau.";
                case IOException io:
                    if (io.InnerException is SocketException inner) return DescribeSocket(inner);
                    return HasVietnameseText(io.Message) ? EndSentence(io.Message) : "Mất kết nối mạng trong khi kết nối. Vui lòng thử lại.";
                case UnauthorizedAccessException _:
                    return "Không đủ quyền để thực hiện kết nối.";
                default:
                    return HasVietnameseText(ex.Message) ? EndSentence(ex.Message) : "Không kết nối được tới máy kia.\n\nChi tiết: " + ex.Message;
            }
        }

        private static string DescribeRejected(ConnectRejectedException rejected)
        {
            byte status = rejected.Status;
            switch (status)
            {
                case HandshakeStatus.Busy:
                    return EndSentence(HandshakeStatus.Describe(status)) + " Vui lòng thử lại sau.";
                case HandshakeStatus.VersionMismatch:
                    return EndSentence(HandshakeStatus.Describe(status)) + " Hãy cập nhật RemoteDesk trên cả hai máy lên cùng phiên bản.";
                case HandshakeStatus.Ok:
                    return HasVietnameseText(rejected.Message) ? EndSentence(rejected.Message) : "Máy kia từ chối kết nối.";
                default:
                    return EndSentence(HandshakeStatus.Describe(status));
            }
        }

        private static string DescribeRelay(RelayException relay)
        {
            string code = (relay.Code ?? "").Trim().ToUpperInvariant();
            string message = (relay.Message ?? "").Trim();
            switch (code)
            {
                case "OFFLINE":
                    return "Không tìm thấy máy có ID này trên máy chủ trung gian. Hãy kiểm tra ID, xem RemoteDesk trên máy kia đã mở chưa và hai máy có điền cùng một máy chủ trung gian không (Cài đặt → Kết nối).";
                case "TIMEOUT":
                    return "Máy kia không phản hồi qua máy chủ trung gian. Vui lòng thử lại sau ít phút.";
                case "BUSY":
                    return "Máy chủ trung gian đang bận. Vui lòng thử lại sau ít phút.";
                case "BADREQ":
                    return "Máy chủ trung gian không hiểu yêu cầu kết nối. Hãy kiểm tra máy chủ trung gian và hai máy đang dùng cùng phiên bản RemoteDesk.";
                case "UNREACHABLE":
                    return (HasVietnameseText(message) ? EndSentence(message) : "Không kết nối được máy chủ trung gian.") + " Hãy kiểm tra kết nối mạng và địa chỉ máy chủ trung gian (Cài đặt → Kết nối).";
                default:
                    if (HasVietnameseText(message)) return EndSentence(message);
                    return code.Length > 0 ? "Máy chủ trung gian báo lỗi (" + code + ")." : "Lỗi máy chủ trung gian.";
            }
        }

        private static string DescribeArgument(ArgumentException argument)
        {
            string message = argument.Message ?? "";
            int lineBreak = message.IndexOfAny(new[] { '\r', '\n' });
            if (lineBreak >= 0) message = message.Substring(0, lineBreak);
            message = message.Trim();
            if (HasVietnameseText(message)) return EndSentence(message);
            return "Địa chỉ máy cần kết nối không hợp lệ. Hãy nhập ID 9 chữ số hoặc địa chỉ IP (ví dụ 192.168.1.5 hoặc 192.168.1.5:21801).";
        }

        private static string EndSentence(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return t;
            char last = t[t.Length - 1];
            return last == '.' || last == '!' || last == '?' || last == '…' ? t : t + ".";
        }

        private static string DescribeSocket(SocketException socket)
        {
            switch (socket.SocketErrorCode)
            {
                case SocketError.ConnectionRefused:
                    return "Máy kia từ chối kết nối. Hãy kiểm tra RemoteDesk đang chạy trên máy đó và đã cho phép kết nối trực tiếp.";
                case SocketError.TimedOut:
                    return "Hết thời gian chờ kết nối tới máy kia. Hãy kiểm tra địa chỉ và tường lửa.";
                case SocketError.HostNotFound:
                case SocketError.NoData:
                case SocketError.TryAgain:
                    return "Không tìm thấy địa chỉ máy kia. Hãy kiểm tra lại tên máy hoặc địa chỉ IP.";
                case SocketError.NetworkUnreachable:
                case SocketError.HostUnreachable:
                case SocketError.NetworkDown:
                    return "Không có đường mạng tới máy kia. Hãy kiểm tra kết nối mạng.";
                case SocketError.ConnectionReset:
                case SocketError.ConnectionAborted:
                case SocketError.Shutdown:
                    return "Kết nối bị ngắt giữa chừng. Vui lòng thử lại.";
                case SocketError.AddressNotAvailable:
                case SocketError.AddressFamilyNotSupported:
                    return "Địa chỉ máy kia không hợp lệ.";
                default:
                    return "Lỗi mạng khi kết nối tới máy kia (" + socket.SocketErrorCode + ").";
            }
        }

        public static string ValidateTarget(string text, out string normalized)
        {
            normalized = null;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return "Vui lòng nhập ID đối tác hoặc địa chỉ IP.";
            string id = IdGen.NormalizeId(t);
            if (id != null)
            {
                normalized = id;
                return null;
            }
            if (LooksLikeId(t)) return "ID phải gồm đúng 9 chữ số (ví dụ: 123 456 789).";
            bool valid;
            try
            {
                valid = Endpoints.TryParse(t, Endpoints.DirectPort, out string host, out int port) && !string.IsNullOrWhiteSpace(host) && port > 0 && port <= 65535;
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được địa chỉ: " + ex.Message);
                valid = t.IndexOf(' ') < 0;
            }
            if (!valid) return "Địa chỉ không hợp lệ. Hãy nhập ID 9 chữ số, hoặc địa chỉ IP / tên máy (có thể kèm cổng, ví dụ 192.168.1.5:21801).";
            normalized = t;
            return null;
        }

        private static bool LooksLikeId(string text)
        {
            int digits = 0;
            foreach (char c in text)
            {
                if (char.IsDigit(c)) digits++;
                else if (c != ' ' && c != '-' && c != ' ') return false;
            }
            return digits > 0;
        }

        public static void CloseQuietly(IMessageChannel channel, string reason)
        {
            if (channel == null) return;
            try { channel.Close(reason); }
            catch (Exception ex) { Log.Warn("Không đóng được kênh: " + ex.Message); }
        }

        public static void DisposeQuietly(SessionBase session, string reason)
        {
            if (session == null) return;
            try
            {
                if (!session.IsEnded) session.Disconnect(reason);
            }
            catch (Exception ex)
            {
                Log.Warn("Không ngắt được phiên: " + ex.Message);
            }
            try { session.Dispose(); }
            catch (Exception ex) { Log.Warn("Không giải phóng được phiên: " + ex.Message); }
        }

        public static void DisposeSessionAsync(SessionBase session, string reason)
        {
            if (session == null) return;
            MainBackground.Run("đóng phiên", () => DisposeQuietly(session, reason));
        }

        public static void DisconnectAsync(SessionBase session, string reason)
        {
            if (session == null) return;
            MainBackground.Run("ngắt phiên", () =>
            {
                if (!session.IsEnded) session.Disconnect(reason);
            });
        }
    }

    internal static class MainBackground
    {
        public static void Run(string name, Action action)
        {
            if (action == null) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Lỗi tác vụ nền: " + name, ex); }
            });
        }

        public static Thread StartThread(string name, Action action)
        {
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Lỗi luồng nền: " + name, ex); }
            })
            {
                IsBackground = true,
                Name = name
            };
            thread.Start();
            return thread;
        }
    }

    internal sealed class MainSerialQueue : IDisposable
    {
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();
        private readonly string _name;
        private bool _running;
        private bool _disposed;

        public MainSerialQueue(string name)
        {
            _name = name;
        }

        public void Post(Action action)
        {
            if (action == null) return;
            lock (_lock)
            {
                if (_disposed) return;
                _queue.Enqueue(action);
                if (_running) return;
                _running = true;
            }
            ThreadPool.QueueUserWorkItem(_ => Drain());
        }

        private void Drain()
        {
            while (true)
            {
                Action next;
                lock (_lock)
                {
                    if (_disposed || _queue.Count == 0)
                    {
                        _running = false;
                        return;
                    }
                    next = _queue.Dequeue();
                }
                try { next(); }
                catch (Exception ex) { Log.Error("Lỗi tác vụ nền: " + _name, ex); }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _queue.Clear();
            }
        }
    }

    internal static class MainText
    {
        private const int MaxReasonChars = 400;

        public static string DisplayTarget(string target)
        {
            string id = IdGen.NormalizeId(target);
            return id != null ? IdGen.FormatId(id) : (target ?? "").Trim();
        }

        public static string TargetKey(string target)
        {
            return IdGen.NormalizeId(target) ?? (target ?? "").Trim().ToLowerInvariant();
        }

        public static bool SameTarget(string a, string b)
        {
            string ka = TargetKey(a);
            return ka.Length > 0 && ka == TargetKey(b);
        }

        public static string Relative(long utcTicks)
        {
            if (utcTicks <= 0) return "";
            DateTime local;
            try { local = new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime(); }
            catch { return ""; }
            var now = DateTime.Now;
            var diff = now - local;
            if (diff.TotalSeconds < 60 && diff.TotalSeconds > -60) return "Vừa xong";
            if (diff.TotalMinutes < 60 && diff.TotalMinutes > 0) return (int)diff.TotalMinutes + " phút trước";
            if (local.Date == now.Date) return "Hôm nay " + local.ToString("HH:mm");
            if (local.Date == now.Date.AddDays(-1)) return "Hôm qua " + local.ToString("HH:mm");
            return local.ToString("dd/MM/yyyy HH:mm");
        }

        public static string Via(string via)
        {
            if (string.IsNullOrWhiteSpace(via)) return "";
            string v = via.Trim();
            if (v.Equals("Relay", StringComparison.OrdinalIgnoreCase)) return "máy chủ trung gian";
            if (v.Equals("LAN", StringComparison.OrdinalIgnoreCase)) return "mạng LAN";
            if (v.Equals("Trực tiếp", StringComparison.OrdinalIgnoreCase) || v.Equals("Direct", StringComparison.OrdinalIgnoreCase)) return "kết nối trực tiếp";
            return v;
        }

        public static string ModeVerb(ConnectMode mode)
        {
            switch (mode)
            {
                case ConnectMode.Control: return "điều khiển máy tính của bạn";
                case ConnectMode.ViewOnly: return "xem màn hình máy tính của bạn";
                case ConnectMode.FileTransfer: return "truyền file với máy tính của bạn";
                case ConnectMode.Chat: return "trò chuyện với bạn";
                default: return "kết nối tới máy tính của bạn";
            }
        }

        public static string Fold(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (c == 'đ' || c == 'Đ')
                {
                    sb.Append('d');
                    continue;
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static string PersonName(string name)
        {
            string clean = StripBidi(name);
            return string.IsNullOrWhiteSpace(clean) ? "Máy không tên" : clean.Trim();
        }

        public static string MachineName(string name)
        {
            string clean = StripBidi(name).Trim();
            int cut = clean.IndexOfAny(new[] { '\r', '\n' });
            if (cut >= 0) clean = clean.Substring(0, cut).Trim();
            return MainChatInbox.Clip(clean, MainChatInbox.MaxSenderChars);
        }

        public static string Reason(string reason)
        {
            return MainChatInbox.Clip((reason ?? "").Trim(), MaxReasonChars);
        }

        public static string SessionEndedText(HostSessionInfo info, string reason, bool endedHere)
        {
            return endedHere ? "Đã ngắt kết nối với " + ViewerLabel(info) + "." : ViewerLabel(info) + " đã ngắt kết nối" + EndCause(reason);
        }

        public static string ChatEndedText(string reason, bool endedHere)
        {
            return endedHere ? "Bạn đã ngắt kết nối phiên này." : "Phiên kết nối đã kết thúc" + EndCause(reason);
        }

        private static string EndCause(string reason)
        {
            string cause = Reason(reason);
            bool repeats = cause.IndexOf(',') < 0 && cause.TrimEnd('.').EndsWith("đã ngắt kết nối", StringComparison.OrdinalIgnoreCase);
            return cause.Length == 0 || repeats ? "." : ": " + cause;
        }

        public static string StripBidi(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (IsBidiControl(c))
                {
                    if (sb == null) sb = new StringBuilder(text, 0, i, text.Length);
                    continue;
                }
                sb?.Append(c);
            }
            return sb == null ? text : sb.ToString();
        }

        public static bool IsBidiControl(char c)
        {
            return c == '\u200E' || c == '\u200F' || c == '\u061C' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');
        }

        public static string ViewerLabel(HostSessionInfo info)
        {
            if (info == null) return "";
            string id = IdGen.NormalizeId(info.ViewerId);
            return PersonName(info.ViewerName) + (id != null ? " (ID " + IdGen.FormatId(id) + ")" : "");
        }

        public static string Elapsed(DateTime startedUtc)
        {
            if (startedUtc == default(DateTime)) return "00:00";
            var span = DateTime.UtcNow - (startedUtc.Kind == DateTimeKind.Local ? startedUtc.ToUniversalTime() : startedUtc);
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            return Fmt.Duration(span);
        }
    }
}
