using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    public sealed class LanPeer
    {
        public string Id = "";
        public string Name = "";
        public string Address = "";
        public int Port;
        public string Version = "";
        public DateTime LastSeenUtc;
    }

    public sealed class LanResponder : IDisposable
    {
        private const int MaxRepliesPerSecond = 50;
        private const int MaxNameChars = 64;
        private readonly Func<LanPeer> _describeSelf;
        private readonly object _lock = new object();
        private Socket _socket;
        private volatile bool _running;
        private volatile bool _disposed;
        private bool _started;
        private long _windowStartMs;
        private int _windowReplies;

        public LanResponder(Func<LanPeer> describeSelf)
        {
            _describeSelf = describeSelf ?? throw new ArgumentNullException(nameof(describeSelf));
        }

        public bool Running => _running;

        public void Start()
        {
            lock (_lock)
            {
                if (_started || _disposed) return;
                _started = true;
            }
            Socket socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.EnableBroadcast = true;
                NetSockets.DisableUdpConnectionReset(socket);
                socket.Bind(new IPEndPoint(NetEnv.LoopbackOnly ? IPAddress.Loopback : IPAddress.Any, NetEnv.DiscoveryPort));
            }
            catch (Exception ex)
            {
                NetSockets.CloseQuietly(socket);
                Log.Warn("Không mở được cổng tìm kiếm trong mạng LAN " + NetEnv.DiscoveryPort + ": " + NetErrors.Describe(ex));
                return;
            }
            lock (_lock)
            {
                if (_disposed)
                {
                    NetSockets.CloseQuietly(socket);
                    return;
                }
                _socket = socket;
                _running = true;
            }
            var thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "NetLanResponder" };
            thread.Start(socket);
        }

        private void ReceiveLoop(object state)
        {
            var socket = (Socket)state;
            var buffer = new byte[512];
            try
            {
                while (!_disposed)
                {
                    EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                    int n;
                    try
                    {
                        n = socket.ReceiveFrom(buffer, ref sender);
                    }
                    catch (SocketException ex)
                    {
                        if (_disposed) break;
                        if (ex.SocketErrorCode == SocketError.ConnectionReset || ex.SocketErrorCode == SocketError.MessageSize) continue;
                        Log.Warn("Lỗi nhận gói tìm kiếm LAN: " + ex.SocketErrorCode);
                        Thread.Sleep(200);
                        continue;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    try
                    {
                        HandleProbe(socket, buffer, n, sender as IPEndPoint);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Lỗi trả lời tìm kiếm LAN", ex);
                    }
                }
            }
            finally
            {
                _running = false;
            }
        }

        private void HandleProbe(Socket socket, byte[] buffer, int count, IPEndPoint sender)
        {
            if (sender == null || count < 5 || count > 64) return;
            string text = Encoding.ASCII.GetString(buffer, 0, count).Trim();
            if (!text.StartsWith("RDSK?", StringComparison.Ordinal)) return;
            string wanted = text.Substring(5).Trim();
            LanPeer self = _describeSelf();
            if (self == null || self.Port <= 0 || self.Port > 65535) return;
            string selfId = IdGen.NormalizeId(self.Id);
            if (selfId == null) return;
            if (wanted.Length > 0 && IdGen.NormalizeId(wanted) != selfId) return;
            long now = Clock.NowMs;
            if (now - _windowStartMs >= 1000)
            {
                _windowStartMs = now;
                _windowReplies = 0;
            }
            if (++_windowReplies > MaxRepliesPerSecond) return;
            string name = string.IsNullOrEmpty(self.Name) ? Environment.MachineName : self.Name;
            if (name.Length > MaxNameChars) name = name.Substring(0, MaxNameChars);
            string version = string.IsNullOrEmpty(self.Version) ? ProtocolInfo.AppVersion : NetLines.Printable(self.Version.Replace("|", ""), 32);
            string reply = "RDSK!|" + selfId + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(name)) + "|" + self.Port.ToString(CultureInfo.InvariantCulture) + "|" + version;
            byte[] bytes = Encoding.ASCII.GetBytes(reply);
            socket.SendTo(bytes, sender);
        }

        public void Dispose()
        {
            Socket socket;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                socket = _socket;
                _socket = null;
            }
            _running = false;
            NetSockets.CloseQuietly(socket);
        }
    }

    public static class LanDiscovery
    {
        private static readonly int[] ResendScheduleMs = { 0, 250, 700, 1500 };

        public static List<LanPeer> Search(int timeoutMs) => Probe(null, timeoutMs, false);

        public static LanPeer FindById(string id, int timeoutMs)
        {
            string normalized = IdGen.NormalizeId(id);
            if (normalized == null) return null;
            List<LanPeer> found = Probe(normalized, timeoutMs, true);
            return found.Count > 0 ? found[0] : null;
        }

        public static List<string> LocalAddresses()
        {
            var ranked = new List<KeyValuePair<int, string>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        IPInterfaceProperties props = ni.GetIPProperties();
                        bool hasGateway = false;
                        foreach (var gw in props.GatewayAddresses)
                        {
                            if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                            {
                                hasGateway = true;
                                break;
                            }
                        }
                        foreach (var ua in props.UnicastAddresses)
                        {
                            IPAddress a = ua.Address;
                            if (a.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a)) continue;
                            string text = a.ToString();
                            if (!seen.Add(text)) continue;
                            byte[] b = a.GetAddressBytes();
                            int rank = hasGateway ? 0 : 1;
                            if (b[0] == 169 && b[1] == 254) rank = 2;
                            ranked.Add(new KeyValuePair<int, string>(rank, text));
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được địa chỉ mạng: " + ex.Message);
            }
            var result = new List<string>(ranked.Count);
            for (int rank = 0; rank <= 2; rank++)
            {
                foreach (var pair in ranked)
                {
                    if (pair.Key == rank) result.Add(pair.Value);
                }
            }
            return result;
        }

        private static List<IPEndPoint> ProbeTargets()
        {
            int port = NetEnv.DiscoveryPort;
            var targets = new List<IPEndPoint>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Add(IPAddress address)
            {
                if (seen.Add(address.ToString())) targets.Add(new IPEndPoint(address, port));
            }
            Add(IPAddress.Loopback);
            if (NetEnv.LoopbackOnly) return targets;
            Add(IPAddress.Broadcast);
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address)) continue;
                            byte[] mask = MaskOf(ua);
                            if (mask == null) continue;
                            byte[] address = ua.Address.GetAddressBytes();
                            var broadcast = new byte[4];
                            for (int i = 0; i < 4; i++) broadcast[i] = (byte)(address[i] | ~mask[i]);
                            Add(new IPAddress(broadcast));
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return targets;
        }

        private static byte[] MaskOf(UnicastIPAddressInformation ua)
        {
            try
            {
                IPAddress mask = ua.IPv4Mask;
                if (mask != null && !mask.Equals(IPAddress.Any))
                {
                    byte[] bytes = mask.GetAddressBytes();
                    if (bytes.Length == 4) return bytes;
                }
            }
            catch
            {
            }
            try
            {
                int prefix = ua.PrefixLength;
                if (prefix > 0 && prefix <= 32)
                {
                    uint bits = prefix == 32 ? 0xFFFFFFFFu : ~(0xFFFFFFFFu >> prefix);
                    return new[] { (byte)(bits >> 24), (byte)(bits >> 16), (byte)(bits >> 8), (byte)bits };
                }
            }
            catch
            {
            }
            return null;
        }

        private static List<LanPeer> Probe(string id, int timeoutMs, bool stopOnFirst)
        {
            var result = new List<LanPeer>();
            var byId = new Dictionary<string, LanPeer>(StringComparer.Ordinal);
            Socket socket = null;
            try
            {
                if (timeoutMs < 50) timeoutMs = 50;
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.EnableBroadcast = true;
                NetSockets.DisableUdpConnectionReset(socket);
                socket.Bind(new IPEndPoint(NetEnv.LoopbackOnly ? IPAddress.Loopback : IPAddress.Any, 0));
                byte[] probe = Encoding.ASCII.GetBytes("RDSK?" + (id ?? ""));
                List<IPEndPoint> targets = ProbeTargets();
                var buffer = new byte[1024];
                long start = Clock.NowMs;
                long deadline = start + timeoutMs;
                int sendIndex = 0;
                while (true)
                {
                    long now = Clock.NowMs;
                    if (sendIndex < ResendScheduleMs.Length && now >= start + ResendScheduleMs[sendIndex])
                    {
                        foreach (var target in targets)
                        {
                            try { socket.SendTo(probe, target); } catch { }
                        }
                        sendIndex++;
                    }
                    long remaining = deadline - now;
                    if (remaining <= 0) break;
                    long wait = remaining;
                    if (sendIndex < ResendScheduleMs.Length) wait = Math.Min(wait, Math.Max(1, start + ResendScheduleMs[sendIndex] - now));
                    if (!socket.Poll((int)Math.Min(wait, 1000) * 1000, SelectMode.SelectRead)) continue;
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    int n;
                    try
                    {
                        n = socket.ReceiveFrom(buffer, ref from);
                    }
                    catch (SocketException)
                    {
                        continue;
                    }
                    LanPeer peer = Parse(buffer, n, from as IPEndPoint);
                    if (peer == null) continue;
                    if (id != null && peer.Id != id) continue;
                    LanPeer existing;
                    if (byId.TryGetValue(peer.Id, out existing))
                    {
                        if (existing.Address == "127.0.0.1" && peer.Address != "127.0.0.1") existing.Address = peer.Address;
                        existing.LastSeenUtc = peer.LastSeenUtc;
                        continue;
                    }
                    byId[peer.Id] = peer;
                    result.Add(peer);
                    if (stopOnFirst) break;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không tìm kiếm được trong mạng LAN: " + NetErrors.Describe(ex));
            }
            finally
            {
                NetSockets.CloseQuietly(socket);
            }
            return result;
        }

        private static LanPeer Parse(byte[] buffer, int count, IPEndPoint from)
        {
            if (from == null || count <= 6) return null;
            string text;
            try
            {
                text = Encoding.ASCII.GetString(buffer, 0, count);
            }
            catch
            {
                return null;
            }
            string[] parts = text.Split('|');
            if (parts.Length < 5 || parts[0] != "RDSK!") return null;
            string id = IdGen.NormalizeId(parts[1]);
            if (id == null) return null;
            int port;
            if (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) return null;
            string name;
            try
            {
                name = NetLines.Printable(Encoding.UTF8.GetString(Convert.FromBase64String(parts[2])), 64);
            }
            catch (FormatException)
            {
                name = "";
            }
            return new LanPeer
            {
                Id = id,
                Name = name,
                Address = NetSockets.FormatAddress(from.Address),
                Port = port,
                Version = NetLines.Printable(parts[4], 32),
                LastSeenUtc = DateTime.UtcNow
            };
        }
    }
}
