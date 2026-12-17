using System;
using System.IO;
using System.Threading;

namespace RemoteDesk
{
    public static class Connection
    {
        public const string NotFoundInLanText = "Không tìm thấy máy này trong mạng LAN. Để kết nối qua Internet, hai máy cần trực tuyến và điền cùng một máy chủ trung gian (Cài đặt → Kết nối).";
        private const int LanSearchMs = 700;
        private const int LanConnectMs = 5000;
        private const int RelayConnectMs = 25000;
        private const int DirectConnectMs = 10000;
        private const int HandshakeMs = 15000;

        public static SecureChannel ConnectViewer(string target, string password, string relayServer, Action<string> progress, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Vui lòng nhập ID hoặc địa chỉ IP của máy cần kết nối");
            string trimmed = target.Trim();
            string relay = (relayServer ?? "").Trim();
            ct.ThrowIfCancellationRequested();
            string id = IdGen.NormalizeId(trimmed);
            if (id != null)
            {
                Report(progress, "Đang tìm máy trong mạng LAN...");
                LanPeer peer = null;
                try
                {
                    peer = LanDiscovery.FindById(id, LanSearchMs);
                }
                catch (Exception ex)
                {
                    Log.Warn("Tìm kiếm LAN lỗi: " + ex.Message);
                }
                ct.ThrowIfCancellationRequested();
                Exception lanError = null;
                if (peer != null && peer.Port > 0)
                {
                    try
                    {
                        Log.Info("Tìm thấy máy " + id + " trong mạng LAN tại " + NetSockets.FormatHostPort(peer.Address, peer.Port));
                        Stream lanStream = DirectConnector.Connect(peer.Address, peer.Port, LanConnectMs, ct);
                        Report(progress, "Đang xác thực...");
                        return Authenticate(lanStream, password, "LAN " + peer.Address, "LAN", ct);
                    }
                    catch (AuthFailedException)
                    {
                        throw;
                    }
                    catch (ConnectRejectedException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lanError = ex;
                        Log.Warn("Kết nối LAN tới " + peer.Address + " thất bại, thử qua máy chủ trung gian: " + ex.Message);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (relay.Length == 0)
                {
                    if (lanError != null)
                    {
                        throw new IOException("Không kết nối được tới máy này trong mạng LAN (" + peer.Address + "): " + lanError.Message + ". Để kết nối qua Internet, hai máy cần trực tuyến và điền cùng một máy chủ trung gian (Cài đặt → Kết nối).", lanError);
                    }
                    throw new Exception(NotFoundInLanText);
                }
                Report(progress, "Đang kết nối qua máy chủ trung gian...");
                Stream relayStream = RelayConnector.ConnectToHost(relay, id, RelayConnectMs, ct);
                Report(progress, "Đang xác thực...");
                return Authenticate(relayStream, password, "Relay", "Relay", ct);
            }
            string host;
            int port;
            if (!Endpoints.TryParse(trimmed, Endpoints.DirectPort, out host, out port))
            {
                throw new ArgumentException("Địa chỉ không hợp lệ: " + trimmed + ". Hãy nhập ID 9 chữ số hoặc địa chỉ IP (ví dụ 192.168.1.5 hoặc 192.168.1.5:21801).");
            }
            string display = NetSockets.FormatHostPort(host, port);
            Report(progress, "Đang kết nối trực tiếp tới " + display + "...");
            Stream directStream = DirectConnector.Connect(host, port, DirectConnectMs, ct);
            Report(progress, "Đang xác thực...");
            return Authenticate(directStream, password, display, "Trực tiếp", ct);
        }

        private static SecureChannel Authenticate(Stream stream, string password, string description, string via, CancellationToken ct)
        {
            SecureChannel channel;
            using (ct.Register(() => NetSockets.CloseQuietly(stream)))
            {
                try
                {
                    channel = SecureChannel.Connect(stream, password ?? "", description, via, HandshakeMs);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    NetSockets.CloseQuietly(stream);
                    throw new OperationCanceledException(ct);
                }
            }
            if (ct.IsCancellationRequested)
            {
                channel.Close("Đã hủy kết nối");
                throw new OperationCanceledException(ct);
            }
            Log.Info("Đã xác thực với " + description + " qua " + via);
            return channel;
        }

        private static void Report(Action<string> progress, string text)
        {
            if (progress == null) return;
            try
            {
                progress(text);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi cập nhật tiến trình kết nối", ex);
            }
        }
    }
}
