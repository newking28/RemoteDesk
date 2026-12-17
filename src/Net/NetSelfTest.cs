using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace RemoteDesk
{
    public static class NetSelfTest
    {
        private const double ThroughputTargetMBps = 150;
        private static int _idSeed = Environment.TickCount ^ Process.GetCurrentProcess().Id;

        public static string Run()
        {
            var report = new Report();
            bool savedLoopback = NetEnv.LoopbackOnly;
            int savedDiscoveryPort = NetEnv.DiscoveryPort;
            NetEnv.LoopbackOnly = true;
            try
            {
                report.Info("Bộ kiểm thử mạng RemoteDesk " + ProtocolInfo.AppVersion + " (chỉ dùng loopback)");
                CryptoTests(report);
                HandshakeTests(report);
                ChannelTests(report);
                using (var relay = new RelayServer(0, true))
                {
                    relay.Start();
                    if (!relay.Running)
                    {
                        report.Fail("Relay C#: khởi động", relay.LastError);
                    }
                    else
                    {
                        report.Pass("Relay C#: khởi động", "cổng " + relay.Port);
                        RelaySuite(report, "127.0.0.1:" + relay.Port, relay);
                    }
                }
                RelayResilienceTests(report);
                DirectTests(report);
                LanTests(report);
                ConnectionTests(report);
                EndpointTests(report);
            }
            catch (Exception ex)
            {
                report.Fail("Bộ kiểm thử mạng", Describe(ex));
            }
            finally
            {
                NetEnv.LoopbackOnly = savedLoopback;
                NetEnv.DiscoveryPort = savedDiscoveryPort;
            }
            return report.ToString();
        }

        public static string RunAgainstRelay(string server)
        {
            var report = new Report();
            bool savedLoopback = NetEnv.LoopbackOnly;
            NetEnv.LoopbackOnly = true;
            try
            {
                string host;
                int port;
                if (!Endpoints.TryParse(server, Endpoints.RelayPort, out host, out port))
                {
                    report.Fail("Địa chỉ máy chủ trung gian", "không hợp lệ: " + server);
                    return report.ToString();
                }
                string normalized = NetSockets.FormatHostPort(host, port);
                report.Info("Kiểm thử máy chủ trung gian bên ngoài: " + normalized);
                RelaySuite(report, normalized, null);
            }
            catch (Exception ex)
            {
                report.Fail("Bộ kiểm thử máy chủ trung gian", Describe(ex));
            }
            finally
            {
                NetEnv.LoopbackOnly = savedLoopback;
            }
            return report.ToString();
        }

        private static void CryptoTests(Report report)
        {
            report.Step("SPAKE2: p và q là số nguyên tố (Miller–Rabin 16 vòng)", () =>
            {
                Check(NetSpake2.PrimeHex.Length == 512, "p phải dài 2048 bit");
                Check(NetSpake2.ToBigEndian(NetSpake2.P, 256)[0] == 0xFF, "byte đầu của p");
                var sw = Stopwatch.StartNew();
                Check(NetSpake2.IsProbablePrime(NetSpake2.P, 16), "p không phải số nguyên tố");
                Check(NetSpake2.IsProbablePrime(NetSpake2.Q, 16), "q không phải số nguyên tố");
                Check(NetSpake2.IsProbablePrime(new BigInteger(1000003), 16), "1000003 phải là số nguyên tố");
                Check(!NetSpake2.IsProbablePrime(new BigInteger(561), 16), "561 là hợp số Carmichael");
                Check(!NetSpake2.IsProbablePrime(new BigInteger(1000003) * 1000033, 16), "tích hai số nguyên tố");
                Check(!NetSpake2.IsProbablePrime(NetSpake2.P * 3, 16), "3p là hợp số");
                return "2048 bit, " + sw.ElapsedMilliseconds + " ms";
            });

            report.Step("SPAKE2: chuyển đổi số lớn big-endian không dấu", () =>
            {
                Check(NetSpake2.FromBigEndian(new byte[] { 0x80 }, 0, 1) == 128, "0x80 phải là 128");
                Check(NetSpake2.FromBigEndian(new byte[] { 0x01, 0x00 }, 0, 2) == 256, "0x0100 phải là 256");
                byte[] encoded = NetSpake2.ToBigEndian(NetSpake2.P - 2, 256);
                Check(encoded.Length == 256 && encoded[0] == 0xFF && encoded[255] == 0xFD, "mã hóa p-2");
                Check(NetSpake2.FromBigEndian(encoded, 0, 256) == NetSpake2.P - 2, "giải mã p-2");
                byte[] small = NetSpake2.Encode(new BigInteger(2));
                Check(small[255] == 2 && small[254] == 0 && small[0] == 0, "mã hóa 2");
                var rng = new Random(7);
                for (int i = 0; i < 50; i++)
                {
                    var raw = new byte[256];
                    rng.NextBytes(raw);
                    BigInteger v = NetSpake2.FromBigEndian(raw, 0, raw.Length) % NetSpake2.P;
                    Check(NetSpake2.FromBigEndian(NetSpake2.Encode(v), 0, 256) == v, "khứ hồi giá trị ngẫu nhiên");
                }
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(NetSpake2.Encode(BigInteger.One)), "phần tử 1 phải bị từ chối");
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(NetSpake2.Encode(NetSpake2.P - 1)), "phần tử p-1 phải bị từ chối");
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(new byte[255]), "độ dài sai phải bị từ chối");
                return "OK";
            });

            report.Step("SPAKE2: M, N hợp lệ, thặng dư bậc hai, nghịch đảo modulo", () =>
            {
                BigInteger m = NetSpake2.M;
                BigInteger n = NetSpake2.N;
                Check(NetSpake2.IsValidElement(m) && NetSpake2.IsValidElement(n), "M, N ngoài khoảng");
                Check(m != n, "M trùng N");
                Check(BigInteger.ModPow(m, NetSpake2.Q, NetSpake2.P).IsOne, "M không thuộc nhóm con bậc q");
                Check(BigInteger.ModPow(n, NetSpake2.Q, NetSpake2.P).IsOne, "N không thuộc nhóm con bậc q");
                Check(NetSpake2.HashToGroup("RemoteDesk SPAKE2 M") == m, "H2G không ổn định");
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 10; i++)
                {
                    BigInteger a = NetSpake2.RandomScalar() * 7919 % NetSpake2.P;
                    if (a.IsZero) continue;
                    Check((a * NetSpake2.ModInverse(a) % NetSpake2.P).IsOne, "nghịch đảo sai");
                }
                Check((new BigInteger(2) * NetSpake2.ModInverse(2) % NetSpake2.P).IsOne, "nghịch đảo của 2");
                string k1, k2;
                Check(NetSpake2.PasswordScalar("  AbC123 ", out k1) == NetSpake2.PasswordScalar("abc123", out k2) && k1 == k2, "chuẩn hóa mật khẩu");
                return "10 nghịch đảo trong " + sw.ElapsedMilliseconds + " ms";
            });

            report.Step("SPAKE2: chỉ nhận phần tử thuộc nhóm con bậc q (ký hiệu Jacobi)", () =>
            {
                int[] primes = { 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43, 47, 53, 59, 61, 67, 71, 73, 79, 83, 89, 97 };
                foreach (int prime in primes)
                {
                    var squares = new bool[prime];
                    for (int v = 1; v < prime; v++) squares[v * v % prime] = true;
                    for (int a = -prime; a < 2 * prime; a++)
                    {
                        int r = ((a % prime) + prime) % prime;
                        int expected = r == 0 ? 0 : squares[r] ? 1 : -1;
                        Check(NetSpake2.Jacobi(a, prime) == expected, "Jacobi(" + a + ", " + prime + ")");
                    }
                }
                for (int a = 0; a < 300; a++)
                {
                    int product = NetSpake2.Jacobi(a, 3) * NetSpake2.Jacobi(a, 5) * NetSpake2.Jacobi(a, 7) * NetSpake2.Jacobi(a, 11);
                    Check(NetSpake2.Jacobi(a, 1155) == product, "Jacobi(" + a + ", 1155)");
                    Check(NetSpake2.Jacobi(a, 45) == NetSpake2.Jacobi(a, 3) * NetSpake2.Jacobi(a, 3) * NetSpake2.Jacobi(a, 5), "Jacobi(" + a + ", 45)");
                }
                var sw = Stopwatch.StartNew();
                var rng = new Random(13);
                int residues = 0;
                for (int i = 0; i < 12; i++)
                {
                    var raw = new byte[256];
                    rng.NextBytes(raw);
                    BigInteger v = NetSpake2.FromBigEndian(raw, 0, raw.Length) % NetSpake2.P;
                    bool euler = BigInteger.ModPow(v, NetSpake2.Q, NetSpake2.P).IsOne;
                    Check(NetSpake2.IsInSubgroup(v) == (euler && NetSpake2.IsValidElement(v)), "kiểm tra nhóm con khác tiêu chuẩn Euler");
                    if (euler) residues++;
                }
                long eulerMs = sw.ElapsedMilliseconds;
                Check(NetSpake2.IsInSubgroup(NetSpake2.G) && NetSpake2.IsInSubgroup(NetSpake2.M) && NetSpake2.IsInSubgroup(NetSpake2.N), "g, M, N phải thuộc nhóm con");
                Check(NetSpake2.Decode(NetSpake2.Encode(NetSpake2.M)) == NetSpake2.M, "M phải được chấp nhận");
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(NetSpake2.Encode(NetSpake2.P - NetSpake2.M)), "p - M (ngoài nhóm con) phải bị từ chối");
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(NetSpake2.Encode(NetSpake2.P - 2)), "p - 2 (ngoài nhóm con) phải bị từ chối");
                ExpectThrows<ProtocolException>(() => NetSpake2.Decode(NetSpake2.Encode(NetSpake2.P)), "p phải bị từ chối");
                sw.Restart();
                for (int i = 0; i < 100; i++) NetSpake2.IsInSubgroup(NetSpake2.M + i);
                return residues + "/12 giá trị ngẫu nhiên là thặng dư, Euler " + eulerMs + " ms, 100 lần Jacobi " + sw.ElapsedMilliseconds + " ms";
            });

            report.Step("AES-256-CTR + HMAC-SHA256: đối chiếu với cài đặt tham chiếu", () =>
            {
                var rng = new Random(11);
                var encKey = new byte[32];
                var macKey = new byte[32];
                rng.NextBytes(encKey);
                rng.NextBytes(macKey);
                int[] sizes = { 0, 1, 14, 15, 16, 17, 31, 4095, 65535, 65536, 65537, 131071, 200003 };
                using (var sender = new NetCipher(encKey, macKey))
                using (var receiver = new NetCipher(encKey, macKey))
                {
                    ulong n = 0;
                    foreach (int size in sizes)
                    {
                        var body = new byte[size];
                        rng.NextBytes(body);
                        byte type = (byte)rng.Next(256);
                        var sealedBuffer = new byte[size + 1 + NetCipher.TagBytes];
                        sender.Seal(type, body, 0, size, sealedBuffer, 0);
                        byte[] reference = ReferenceSeal(encKey, macKey, n, type, body);
                        Check(NetBytes.FixedTimeEquals(reference, sealedBuffer), "bản mã khác tham chiếu ở kích thước " + size);
                        Check(receiver.Verify(sealedBuffer, 0, size + 1), "xác minh thẻ thất bại ở kích thước " + size);
                        byte openedType;
                        byte[] opened = receiver.Open(sealedBuffer, 0, size + 1, out openedType);
                        Check(openedType == type && NetBytes.FixedTimeEquals(opened, body), "giải mã sai ở kích thước " + size);
                        n++;
                    }
                    var tampered = new byte[100 + 1 + NetCipher.TagBytes];
                    sender.Seal(1, new byte[100], 0, 100, tampered, 0);
                    tampered[50] ^= 1;
                    Check(!receiver.Verify(tampered, 0, 101), "không phát hiện bản mã bị sửa");
                }
                return sizes.Length + " kích thước";
            });
        }

        private static byte[] ReferenceSeal(byte[] encKey, byte[] macKey, ulong n, byte type, byte[] body)
        {
            int length = body.Length + 1;
            var plain = new byte[length];
            plain[0] = type;
            Buffer.BlockCopy(body, 0, plain, 1, body.Length);
            var output = new byte[length + NetCipher.TagBytes];
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.None;
                aes.Key = encKey;
                using (var ecb = aes.CreateEncryptor())
                {
                    var block = new byte[16];
                    var ks = new byte[16];
                    for (int j = 0; j * 16 < length; j++)
                    {
                        NetBytes.WriteUInt64BE(block, 0, n);
                        NetBytes.WriteUInt64BE(block, 8, (ulong)j);
                        ecb.TransformBlock(block, 0, 16, ks, 0);
                        for (int k = 0; k < 16 && j * 16 + k < length; k++) output[j * 16 + k] = (byte)(plain[j * 16 + k] ^ ks[k]);
                    }
                }
            }
            var header = new byte[12];
            NetBytes.WriteUInt64BE(header, 0, n);
            NetBytes.WriteUInt32BE(header, 8, (uint)length);
            var cipherText = new byte[length];
            Buffer.BlockCopy(output, 0, cipherText, 0, length);
            byte[] tag = NetBytes.HmacSha256(macKey, header, cipherText);
            Buffer.BlockCopy(tag, 0, output, length, NetCipher.TagBytes);
            return output;
        }

        private static void HandshakeTests(Report report)
        {
            report.Step("SPAKE2: đúng mật khẩu", () =>
            {
                Pair pair = MakePair(new[] { "abc234" }, "abc234");
                try
                {
                    pair.ThrowIfFailed();
                    Check(pair.Matched == 0, "chỉ số khớp " + pair.Matched);
                    Check(pair.Viewer.Via == "Thử" && pair.Host.RemoteDescription == "máy xem thử", "mô tả kênh");
                    return "xác thực trong " + pair.ElapsedMs + " ms";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("SPAKE2: sai mật khẩu (cả hai phía báo AuthFailed)", () =>
            {
                Pair pair = MakePair(new[] { "abc234" }, "abc235");
                try
                {
                    Check(pair.Viewer == null && pair.Host == null, "lẽ ra không được tạo kênh");
                    Check(pair.ViewerError is AuthFailedException && pair.ViewerError.Message == "Sai mật khẩu", "phía xem: " + Describe(pair.ViewerError));
                    Check(pair.HostError is AuthFailedException, "phía máy chủ: " + Describe(pair.HostError));
                    return "OK";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("SPAKE2: hai mật khẩu, mật khẩu cố định khớp chỉ số 1", () =>
            {
                Pair pair = MakePair(new[] { "tmp789", "CoDinh2024" }, "  codinh2024 ");
                try
                {
                    pair.ThrowIfFailed();
                    Check(pair.Matched == 1, "chỉ số khớp " + pair.Matched);
                    return "xác thực trong " + pair.ElapsedMs + " ms";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("SPAKE2: chỉ số khớp trả về đúng mật khẩu sau khi xáo trộn thứ tự", () =>
            {
                string[] guesses = { "CoDinh2024", "tmp789", " codinh2024", "TMP789", "CoDinh2024", "tmp789" };
                int[] expected = { 1, 0, 1, 0, 1, 0 };
                var seen = new List<string>();
                for (int i = 0; i < guesses.Length; i++)
                {
                    Pair pair = MakePair(new[] { "tmp789", "CoDinh2024" }, guesses[i]);
                    try
                    {
                        pair.ThrowIfFailed();
                        Check(pair.Matched == expected[i], "lần " + (i + 1) + ": chỉ số khớp " + pair.Matched + ", cần " + expected[i]);
                        seen.Add(pair.Matched.ToString());
                    }
                    finally
                    {
                        pair.Dispose();
                    }
                }
                return string.Join(" ", seen);
            });

            report.Step("SPAKE2: phía xem ngắt sau khi nhận dữ liệu thử mật khẩu bị tính là sai mật khẩu", () =>
            {
                int matched, count;
                Exception hostError = RawProbe(new[] { "dungroi1" }, "dungroi1", out matched, out count);
                Check(count == 1 && matched == 0, "phía xem thô phải tự kiểm tra được mật khẩu đúng (" + matched + "/" + count + ")");
                Check(hostError is AuthFailedException && hostError.Message == SecureChannel.AbortedAuthText, "phía máy chủ (đoán đúng): " + Describe(hostError));
                Exception wrongError = RawProbe(new[] { "dungroi1" }, "doanbua2", out matched, out count);
                Check(matched == -1, "mật khẩu sai không được khớp");
                Check(wrongError is AuthFailedException, "phía máy chủ (đoán sai): " + Describe(wrongError));
                using (var listener = new LoopbackListener())
                {
                    Exception early = null;
                    var hostThread = StartThread(() =>
                    {
                        try
                        {
                            int idx;
                            SecureChannel.Accept(new NetSocketStream(listener.Accept(5000)), new[] { "dungroi1" }, "x", "y", 5000, out idx).Dispose();
                        }
                        catch (Exception ex)
                        {
                            early = ex;
                        }
                    });
                    using (var client = new TcpClient()) client.Connect(IPAddress.Loopback, listener.Port);
                    Check(hostThread.Join(5000), "máy chủ không dừng khi phía xem ngắt sớm");
                    Check(early != null && !(early is AuthFailedException), "ngắt trước khi gửi lời chào không được tính là sai mật khẩu: " + Describe(early));
                }
                return hostError.Message;
            });

            report.Step("SPAKE2: thứ tự mật khẩu thử được xáo trộn (không lộ mật khẩu nào khớp)", () =>
            {
                var positions = new int[2];
                for (int trial = 0; trial < 20; trial++)
                {
                    int matched, count;
                    RawProbe(new[] { "tam123", "CoDinh456" }, "codinh456", out matched, out count);
                    Check(count == 2 && matched >= 0, "lần " + (trial + 1) + ": khớp " + matched + "/" + count);
                    positions[matched]++;
                }
                Check(positions[0] > 0 && positions[1] > 0, "mật khẩu cố định luôn ở vị trí " + (positions[0] > 0 ? 0 : 1));
                return "mật khẩu cố định ở vị trí 0: " + positions[0] + " lần, vị trí 1: " + positions[1] + " lần";
            });

            report.Step("SPAKE2: phía xem từ chối lời chào có quá 2 mật khẩu thử", () =>
            {
                using (var listener = new LoopbackListener())
                {
                    var hostThread = StartThread(() =>
                    {
                        Socket socket = listener.Accept(5000);
                        using (var ns = new NetworkStream(socket, true))
                        {
                            ns.ReadTimeout = 5000;
                            ReadRawFrame(ns);
                            var reply = new PacketWriter(2048);
                            reply.WriteRaw(Ascii("RDSK")).WriteInt(ProtocolInfo.Version).WriteByte(HandshakeStatus.Ok).WriteRaw(new byte[16]).WriteInt(3);
                            for (int i = 0; i < 3; i++) reply.WriteBytes(NetSpake2.Encode(NetSpake2.M)).WriteBytes(new byte[32]);
                            WriteRawFrame(ns, reply);
                            var sink = new byte[64];
                            try
                            {
                                while (ns.Read(sink, 0, sink.Length) > 0) { }
                            }
                            catch
                            {
                            }
                        }
                    });
                    try
                    {
                        Stream stream = DirectConnector.Connect("127.0.0.1", listener.Port, 3000, CancellationToken.None);
                        SecureChannel.Connect(stream, "abc234", "x", "y", 5000).Dispose();
                        throw new TestFailure("lẽ ra phải từ chối 3 mật khẩu thử");
                    }
                    catch (ProtocolException)
                    {
                    }
                    Check(hostThread.Join(5000), "máy chủ giả không kết thúc");
                    return "OK";
                }
            });

            report.Step("SPAKE2: từ chối kết nối trả đúng trạng thái", () =>
            {
                byte[] statuses = { HandshakeStatus.Busy, HandshakeStatus.LockedOut, HandshakeStatus.Disabled };
                foreach (byte status in statuses)
                {
                    using (var listener = new LoopbackListener())
                    {
                        byte s = status;
                        var hostThread = StartThread(() =>
                        {
                            Socket accepted = listener.Accept(5000);
                            SecureChannel.Reject(new NetSocketStream(accepted), s, 5000);
                        });
                        try
                        {
                            Stream stream = DirectConnector.Connect("127.0.0.1", listener.Port, 3000, CancellationToken.None);
                            SecureChannel.Connect(stream, "abc", "x", "y", 5000);
                            throw new TestFailure("lẽ ra phải bị từ chối với trạng thái " + status);
                        }
                        catch (ConnectRejectedException ex)
                        {
                            Check(ex.Status == status && ex.Message == HandshakeStatus.Describe(status), "trạng thái " + ex.Status + ": " + ex.Message);
                        }
                        hostThread.Join(5000);
                    }
                }
                return "Busy, LockedOut, Disabled";
            });

            report.Step("SPAKE2: khác phiên bản giao thức", () =>
            {
                using (var listener = new LoopbackListener())
                {
                    Exception hostError = null;
                    var hostThread = StartThread(() =>
                    {
                        try
                        {
                            int idx;
                            SecureChannel.Accept(new NetSocketStream(listener.Accept(5000)), new[] { "abc" }, "x", "y", 5000, out idx);
                        }
                        catch (Exception ex)
                        {
                            hostError = ex;
                        }
                    });
                    using (var client = new TcpClient())
                    {
                        client.Connect(IPAddress.Loopback, listener.Port);
                        NetworkStream ns = client.GetStream();
                        ns.ReadTimeout = 5000;
                        var hello = new PacketWriter(320);
                        hello.WriteRaw(Encoding.ASCII.GetBytes("RDSK")).WriteInt(999).WriteBytes(NetSpake2.Encode(NetSpake2.M)).WriteRaw(new byte[16]);
                        WriteRawFrame(ns, hello);
                        PacketReader reply = ReadRawFrame(ns);
                        Check(Encoding.ASCII.GetString(reply.ReadRaw(4)) == "RDSK", "magic");
                        reply.ReadInt();
                        byte status = reply.ReadByte();
                        reply.ReadRaw(16);
                        int count = reply.ReadInt();
                        Check(status == HandshakeStatus.VersionMismatch && count == 0, "trạng thái " + status + ", số ứng viên " + count);
                    }
                    hostThread.Join(5000);
                    Check(hostError is ConnectRejectedException && ((ConnectRejectedException)hostError).Status == HandshakeStatus.VersionMismatch, "phía máy chủ: " + Describe(hostError));
                    return HandshakeStatus.Describe(HandshakeStatus.VersionMismatch);
                }
            });

            report.Step("SPAKE2: dữ liệu rác bị từ chối", () =>
            {
                using (var listener = new LoopbackListener())
                {
                    Exception hostError = null;
                    var sw = Stopwatch.StartNew();
                    var hostThread = StartThread(() =>
                    {
                        try
                        {
                            int idx;
                            SecureChannel.Accept(new NetSocketStream(listener.Accept(5000)), new[] { "abc" }, "x", "y", 5000, out idx);
                        }
                        catch (Exception ex)
                        {
                            hostError = ex;
                        }
                    });
                    using (var client = new TcpClient())
                    {
                        client.Connect(IPAddress.Loopback, listener.Port);
                        byte[] garbage = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: x\r\n\r\n");
                        client.GetStream().Write(garbage, 0, garbage.Length);
                        Check(hostThread.Join(4000), "máy chủ không dừng xác thực");
                    }
                    Check(hostError is ProtocolException, "lỗi: " + Describe(hostError));
                    return "từ chối sau " + sw.ElapsedMilliseconds + " ms";
                }
            });

            report.Step("SPAKE2: hết thời gian xác thực", () =>
            {
                using (var listener = new LoopbackListener())
                {
                    Exception hostError = null;
                    var sw = Stopwatch.StartNew();
                    var hostThread = StartThread(() =>
                    {
                        try
                        {
                            int idx;
                            SecureChannel.Accept(new NetSocketStream(listener.Accept(5000)), new[] { "abc" }, "x", "y", 800, out idx);
                        }
                        catch (Exception ex)
                        {
                            hostError = ex;
                        }
                    });
                    using (var client = new TcpClient())
                    {
                        client.Connect(IPAddress.Loopback, listener.Port);
                        Check(hostThread.Join(4000), "máy chủ không hết thời gian chờ");
                    }
                    Check(hostError is TimeoutException, "lỗi: " + Describe(hostError));
                    return "dừng sau " + sw.ElapsedMilliseconds + " ms";
                }
            });
        }

        private static void ChannelTests(Report report)
        {
            report.Step("Kênh mã hóa: 2.000 message ngẫu nhiên (tới 5 MB) đúng nội dung và thứ tự, hai chiều", () =>
            {
                Pair pair = MakePair(new[] { "kenh01" }, "kenh01");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    var viewerIn = new Collector(pair.Viewer);
                    pair.Host.Start();
                    pair.Viewer.Start();
                    const int forward = 2000;
                    const int backward = 300;
                    var sw = Stopwatch.StartNew();
                    Thread s1 = StartThread(() => SendSeries(pair.Viewer, 1, forward));
                    Thread s2 = StartThread(() => SendSeries(pair.Host, 2, backward));
                    long bytes = 0;
                    Exception backError = null;
                    Thread verifyBack = StartThread(() =>
                    {
                        try { VerifySeries(viewerIn, 2, backward); }
                        catch (Exception ex) { backError = ex; }
                    });
                    bytes += VerifySeries(hostIn, 1, forward);
                    Check(verifyBack.Join(30000), "chiều ngược lại chưa xong");
                    if (backError != null) throw backError;
                    s1.Join(5000);
                    s2.Join(5000);
                    Check(pair.Viewer.IsOpen && pair.Host.IsOpen, "kênh bị đóng bất ngờ: " + pair.Viewer.CloseReason + " / " + pair.Host.CloseReason);
                    Check(WaitUntil(() => pair.Viewer.QueuedBytes == 0, 3000), "QueuedBytes chưa về 0");
                    Check(WaitUntil(() => pair.Viewer.BytesSent > bytes && pair.Host.BytesReceived == pair.Viewer.BytesSent && pair.Viewer.BytesReceived == pair.Host.BytesSent, 3000),
                        "đếm byte: xem gửi " + pair.Viewer.BytesSent + ", máy chủ nhận " + pair.Host.BytesReceived + "; máy chủ gửi " + pair.Host.BytesSent + ", xem nhận " + pair.Viewer.BytesReceived);
                    return forward + "+" + backward + " message, " + Fmt.Bytes(bytes) + " trong " + sw.ElapsedMilliseconds + " ms";
                }
                finally
                {
                    pair.Dispose();
                }
            }, 120000);

            report.Step("Kênh mã hóa: không phát sự kiện trước Start", () =>
            {
                Pair pair = MakePair(new[] { "kenh02" }, "kenh02");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    pair.Viewer.Start();
                    for (int i = 0; i < 3; i++) pair.Viewer.Send(0x41, new byte[] { (byte)i }, SendPriority.Normal);
                    Thread.Sleep(400);
                    Check(hostIn.Count == 0, "đã nhận " + hostIn.Count + " message trước Start");
                    pair.Host.Start();
                    for (int i = 0; i < 3; i++)
                    {
                        var m = hostIn.Next(3000);
                        Check(m.Key == 0x41 && m.Value.Length == 1 && m.Value[0] == i, "message " + i);
                    }
                    return "OK";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: ưu tiên High > Normal > Low", () =>
            {
                Pair pair = MakePair(new[] { "kenh03" }, "kenh03");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    pair.Viewer.Send(0x01, Ascii("L1"), SendPriority.Low);
                    pair.Viewer.Send(0x01, Ascii("N1"), SendPriority.Normal);
                    pair.Viewer.Send(0x01, Ascii("H1"), SendPriority.High);
                    pair.Viewer.Send(0x01, Ascii("L2"), SendPriority.Low);
                    pair.Viewer.Send(0x01, Ascii("N2"), SendPriority.Normal);
                    pair.Viewer.Send(0x01, Ascii("H2"), SendPriority.High);
                    Check(pair.Viewer.QueuedBytes > 0, "QueuedBytes phải lớn hơn 0 khi còn message chờ");
                    pair.Host.Start();
                    pair.Viewer.Start();
                    string order = ReadOrder(hostIn, 6);
                    Check(order == "H1 H2 N1 N2 L1 L2", "thứ tự " + order);
                    return order;
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: gộp message (coalesce) và niêm phong bởi message High", () =>
            {
                Pair pair = MakePair(new[] { "kenh04" }, "kenh04");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    var v = pair.Viewer;
                    v.SendCoalesced(1, 0x01, Ascii("m1"));
                    v.SendCoalesced(1, 0x01, Ascii("m2"));
                    v.Send(0x01, Ascii("click"), SendPriority.High);
                    v.SendCoalesced(1, 0x01, Ascii("m3"));
                    v.SendCoalesced(1, 0x01, Ascii("m4"));
                    v.SendCoalesced(2, 0x01, Ascii("c1"));
                    v.SendCoalesced(2, 0x01, Ascii("c2"));
                    v.Send(0x01, Ascii("n"), SendPriority.Normal);
                    v.SendCoalesced(1, 0x01, Ascii("m5"));
                    pair.Host.Start();
                    v.Start();
                    string order = ReadOrder(hostIn, 5);
                    Check(order == "m2 click m5 c2 n", "thứ tự " + order);
                    Thread.Sleep(200);
                    Check(hostIn.Count == 0, "có message thừa");
                    v.SendCoalesced(1, 0x01, Ascii("sau"));
                    Check(ReadOrder(hostIn, 1) == "sau", "message gộp sau khi đã gửi");
                    return order;
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: phát hiện dữ liệu bị sửa (relay ở giữa)", () =>
            {
                TamperProxy proxy = null;
                Pair pair = MakePair(new[] { "kenh05" }, "kenh05", hostPort =>
                {
                    proxy = new TamperProxy(hostPort);
                    return proxy.Port;
                });
                try
                {
                    pair.ThrowIfFailed();
                    var viewerIn = new Collector(pair.Viewer);
                    var hostIn = new Collector(pair.Host);
                    pair.Host.Start();
                    pair.Viewer.Start();
                    pair.Host.Send(0x50, Encoding.UTF8.GetBytes("trước khi sửa"), SendPriority.Normal);
                    var first = viewerIn.Next(3000);
                    Check(first.Key == 0x50 && Encoding.UTF8.GetString(first.Value) == "trước khi sửa", "message đầu không đúng");
                    proxy.FlipOffset = 10;
                    pair.Host.Send(0x50, new byte[1000], SendPriority.Normal);
                    Check(viewerIn.WaitClosed(5000), "kênh không đóng khi dữ liệu bị sửa");
                    Check(viewerIn.Reason == SecureChannel.ReasonTampered, "lý do: " + viewerIn.Reason);
                    Check(viewerIn.Count == 0, "message bị sửa vẫn được giao");
                    Check(proxy.Flipped, "proxy chưa sửa byte nào");
                    Check(hostIn.WaitClosed(5000), "phía bên kia không được đóng theo");
                    return "lý do: " + viewerIn.Reason;
                }
                finally
                {
                    pair.Dispose();
                    proxy?.Dispose();
                }
            });

            report.Step("Kênh mã hóa: Close gửi hết message High/Normal đang chờ rồi mới đóng", () =>
            {
                Pair pair = MakePair(new[] { "kenh06" }, "kenh06");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    var viewerIn = new Collector(pair.Viewer);
                    pair.Host.Start();
                    pair.Viewer.Start();
                    var payload = new byte[10 * 1024];
                    new Random(3).NextBytes(payload);
                    for (int i = 0; i < 200; i++) pair.Viewer.Send(0x30, payload, SendPriority.Normal);
                    for (int i = 0; i < 50; i++) pair.Viewer.Send(0x31, Ascii("h" + i), SendPriority.High);
                    for (int i = 0; i < 20; i++) pair.Viewer.Send(0x32, payload, SendPriority.Low);
                    pair.Viewer.Close("Thử đóng kênh");
                    Check(!pair.Viewer.IsOpen, "IsOpen vẫn true sau Close");
                    pair.Viewer.Send(0x33, Ascii("sau khi đóng"), SendPriority.High);
                    pair.Viewer.Close("Gọi Close lần hai");
                    Check(viewerIn.WaitClosed(5000), "phía đóng không phát Closed");
                    Check(viewerIn.Reason == "Thử đóng kênh", "lý do phía đóng: " + viewerIn.Reason);
                    Check(hostIn.WaitClosed(5000), "phía kia không phát Closed");
                    Check(hostIn.Reason == SecureChannel.ReasonRemoteClosed, "lý do phía kia: " + hostIn.Reason);
                    int normal = 0, high = 0, after = 0;
                    KeyValuePair<byte, byte[]> m;
                    while (hostIn.TryNext(0, out m))
                    {
                        if (m.Key == 0x30) normal++;
                        else if (m.Key == 0x31) high++;
                        else if (m.Key == 0x33) after++;
                    }
                    Check(normal == 200 && high == 50 && after == 0, "nhận " + normal + " Normal, " + high + " High, " + after + " sau khi đóng");
                    Thread.Sleep(300);
                    Check(viewerIn.ClosedCount == 1 && hostIn.ClosedCount == 1, "Closed phát " + viewerIn.ClosedCount + "/" + hostIn.ClosedCount + " lần");
                    return "200 Normal + 50 High đã giao, Closed phát đúng một lần";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: đóng khi không nhận được dữ liệu quá lâu", () =>
            {
                Pair pair = MakePair(new[] { "kenh07" }, "kenh07");
                try
                {
                    pair.ThrowIfFailed();
                    var viewerIn = new Collector(pair.Viewer);
                    pair.Viewer.InactivityTimeoutMs = 1500;
                    var sw = Stopwatch.StartNew();
                    pair.Host.Start();
                    pair.Viewer.Start();
                    Check(viewerIn.WaitClosed(6000), "kênh không đóng");
                    Check(viewerIn.Reason == SecureChannel.ReasonInactivity, "lý do: " + viewerIn.Reason);
                    return "đóng sau " + sw.ElapsedMilliseconds + " ms";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: Close trước Start vẫn phát Closed sau khi Start", () =>
            {
                Pair pair = MakePair(new[] { "kenh08" }, "kenh08");
                try
                {
                    pair.ThrowIfFailed();
                    var viewerIn = new Collector(pair.Viewer);
                    pair.Viewer.Close("Đóng sớm");
                    Thread.Sleep(300);
                    Check(viewerIn.ClosedCount == 0, "Closed phát trước Start");
                    pair.Viewer.Start();
                    Check(viewerIn.WaitClosed(3000) && viewerIn.Reason == "Đóng sớm", "Closed sau Start: " + viewerIn.Reason);
                    return "OK";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: message Low vẫn được gửi khi Normal dồn liên tục", () =>
            {
                Pair pair = MakePair(new[] { "kenh10" }, "kenh10");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    var chunk = new byte[64 * 1024];
                    for (int i = 0; i < 40; i++) pair.Viewer.Send(0x60, chunk, SendPriority.Normal);
                    pair.Viewer.Send(0x61, Ascii("L1"), SendPriority.Low);
                    pair.Viewer.Send(0x61, Ascii("L2"), SendPriority.Low);
                    for (int i = 0; i < 40; i++) pair.Viewer.Send(0x60, chunk, SendPriority.Normal);
                    pair.Viewer.Send(0x62, Ascii("H"), SendPriority.High);
                    pair.Host.Start();
                    pair.Viewer.Start();
                    var lows = new List<int>();
                    int highAt = -1;
                    for (int i = 0; i < 83; i++)
                    {
                        var m = hostIn.Next(10000);
                        if (m.Key == 0x61) lows.Add(i);
                        else if (m.Key == 0x62) highAt = i;
                    }
                    Check(highAt == 0, "message High ở vị trí " + highAt);
                    Check(lows.Count == 2 && lows[0] <= 8 && lows[1] <= 16 && lows[1] > lows[0], "vị trí message Low: " + string.Join(", ", lows));
                    return "High ở vị trí 0, Low ở vị trí " + string.Join(" và ", lows) + " trong 83 message";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: message 20 MB (bộ đệm nhận tăng dần)", () =>
            {
                Pair pair = MakePair(new[] { "kenh11" }, "kenh11");
                try
                {
                    pair.ThrowIfFailed();
                    var hostIn = new Collector(pair.Host);
                    var big = new byte[20 * 1024 * 1024 + 7];
                    new Random(21).NextBytes(big);
                    pair.Host.Start();
                    pair.Viewer.Start();
                    var sw = Stopwatch.StartNew();
                    pair.Viewer.Send(0x70, big, SendPriority.Normal);
                    pair.Viewer.Send(0x71, Ascii("sau"), SendPriority.Normal);
                    var first = hostIn.Next(30000);
                    Check(first.Key == 0x70 && SameBytes(first.Value, big), "nội dung message lớn sai (" + first.Value.Length + " byte)");
                    var second = hostIn.Next(5000);
                    Check(second.Key == 0x71 && Encoding.ASCII.GetString(second.Value) == "sau", "message sau message lớn");
                    return Fmt.Bytes(big.Length) + " trong " + sw.ElapsedMilliseconds + " ms";
                }
                finally
                {
                    pair.Dispose();
                }
            });

            report.Step("Kênh mã hóa: thông lượng loopback", () =>
            {
                Pair pair = MakePair(new[] { "kenh09" }, "kenh09");
                try
                {
                    pair.ThrowIfFailed();
                    var body = new byte[1 << 20];
                    new Random(5).NextBytes(body);
                    const int warmup = 16;
                    const int count = 384;
                    long received = 0;
                    int messages = 0;
                    var done = new ManualResetEventSlim(false);
                    var warm = new ManualResetEventSlim(false);
                    pair.Host.MessageReceived += (t, b) =>
                    {
                        int k = ++messages;
                        if (k <= warmup)
                        {
                            if (k == warmup) warm.Set();
                            return;
                        }
                        received += b.Length;
                        if (k == warmup + count) done.Set();
                    };
                    pair.Host.Start();
                    pair.Viewer.Start();
                    for (int i = 0; i < warmup; i++) pair.Viewer.Send(0x10, body, SendPriority.Normal);
                    Check(warm.Wait(15000), "khởi động quá lâu");
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < count; i++)
                    {
                        while (pair.Viewer.QueuedBytes > 32L * 1024 * 1024) Thread.Sleep(0);
                        pair.Viewer.Send(0x10, body, SendPriority.Normal);
                    }
                    Check(done.Wait(60000), "chưa nhận đủ");
                    double seconds = sw.Elapsed.TotalSeconds;
                    double mbps = received / 1048576.0 / seconds;

                    int smallCount = 50000;
                    int smallReceived = 0;
                    var smallDone = new ManualResetEventSlim(false);
                    var small = new byte[64];
                    pair.Viewer.MessageReceived += (t, b) =>
                    {
                        if (Interlocked.Increment(ref smallReceived) == smallCount) smallDone.Set();
                    };
                    var sw2 = Stopwatch.StartNew();
                    for (int i = 0; i < smallCount; i++) pair.Host.Send(0x11, small, SendPriority.Normal);
                    Check(smallDone.Wait(60000), "chưa nhận đủ message nhỏ");
                    double perSecond = smallCount / sw2.Elapsed.TotalSeconds;
                    string detail = mbps.ToString("0") + " MB/s (message 1 MB), " + perSecond.ToString("0") + " message 64 byte/giây";
                    Check(mbps >= ThroughputTargetMBps, "thông lượng " + detail + " thấp hơn mục tiêu " + ThroughputTargetMBps + " MB/s");
                    return detail;
                }
                finally
                {
                    pair.Dispose();
                }
            }, 180000);
        }

        private static void SendSeries(SecureChannel channel, int stream, int count)
        {
            for (int i = 0; i < count; i++)
            {
                while (channel.QueuedBytes > 16L * 1024 * 1024 && channel.IsOpen) Thread.Sleep(1);
                channel.Send(TypeFor(stream, i), BodyFor(stream, i), SendPriority.Normal);
            }
        }

        private static long VerifySeries(Collector collector, int stream, int count)
        {
            long bytes = 0;
            for (int i = 0; i < count; i++)
            {
                var m = collector.Next(30000);
                byte[] expected = BodyFor(stream, i);
                Check(m.Key == TypeFor(stream, i), "sai loại message thứ " + i);
                Check(m.Value.Length == expected.Length && SameBytes(m.Value, expected), "sai nội dung message thứ " + i + " (" + m.Value.Length + "/" + expected.Length + " byte)");
                bytes += expected.Length;
            }
            return bytes;
        }

        private static int SizeFor(int index)
        {
            if (index == 0) return 0;
            if (index == 1) return 1;
            if (index == 1234) return 5 * 1024 * 1024;
            var r = new Random(index * 7919 + 17);
            int bucket = r.Next(100);
            if (bucket < 60) return r.Next(0, 2048);
            if (bucket < 90) return r.Next(2048, 65536);
            if (bucket < 99) return r.Next(65536, 512 * 1024);
            return r.Next(512 * 1024, 2 * 1024 * 1024);
        }

        private static byte[] BodyFor(int stream, int index)
        {
            var body = new byte[SizeFor(index)];
            new Random(stream * 1000003 + index).NextBytes(body);
            return body;
        }

        private static byte TypeFor(int stream, int index) => (byte)((stream * 31 + index * 7) & 0xFF);

        private static string ReadOrder(Collector collector, int count)
        {
            var parts = new List<string>();
            for (int i = 0; i < count; i++) parts.Add(Encoding.ASCII.GetString(collector.Next(3000).Value));
            return string.Join(" ", parts);
        }

        private static void RelaySuite(Report report, string server, RelayServer local)
        {
            string pw = "Mk" + IdGen.NewPassword(6);
            string idA = RandomId();
            string idOffline = RandomId();
            string idReplace = RandomId();
            string idSilent = RandomId();
            string idBusy = RandomId();
            string secretA = IdGen.RandomHex(16);
            var incoming = new BlockingCollection<KeyValuePair<Stream, string>>();
            RelayHostClient hostA = null;
            try
            {
                report.Step("Relay: đăng ký máy (REG) và trực tuyến", () =>
                {
                    int changes = 0;
                    hostA = new RelayHostClient(server, idA, secretA, "Máy thử Relay Đông Á");
                    hostA.StateChanged += () => Interlocked.Increment(ref changes);
                    hostA.IncomingStream += (s, d) => incoming.Add(new KeyValuePair<Stream, string>(s, d));
                    hostA.Start();
                    Check(WaitUntil(() => hostA.State == RelayState.Online, 8000), "trạng thái " + hostA.State + ": " + hostA.LastError);
                    if (local != null) Check(WaitUntil(() => local.OnlineHosts >= 1, 3000), "OnlineHosts = " + local.OnlineHosts);
                    return "ID " + idA + ", " + Volatile.Read(ref changes) + " lần đổi trạng thái";
                });

                report.Step("Relay: ghép nối CONN/ACCEPT và SecureChannel đầu-cuối", () =>
                {
                    Check(hostA != null && hostA.State == RelayState.Online, "máy A chưa trực tuyến");
                    SecureChannel hostChannel = null;
                    Exception hostError = null;
                    string description = null;
                    var hostThread = StartThread(() =>
                    {
                        try
                        {
                            KeyValuePair<Stream, string> item;
                            if (!incoming.TryTake(out item, 20000)) throw new TestFailure("máy A không nhận được kết nối qua relay");
                            description = item.Value;
                            int idx;
                            hostChannel = SecureChannel.Accept(item.Key, new[] { pw }, item.Value, "Relay", 10000, out idx);
                        }
                        catch (Exception ex)
                        {
                            hostError = ex;
                        }
                    });
                    var sw = Stopwatch.StartNew();
                    Stream viewerStream = RelayConnector.ConnectToHost(server, IdGen.FormatId(idA), 20000, CancellationToken.None);
                    long pairedMs = sw.ElapsedMilliseconds;
                    SecureChannel viewer = SecureChannel.Connect(viewerStream, pw, "Relay", "Relay", 10000);
                    try
                    {
                        Check(hostThread.Join(15000), "máy A chưa hoàn tất xác thực");
                        if (hostError != null) throw hostError;
                        Check(description != null && Regex.IsMatch(description, local != null ? "^relay:127\\.0\\.0\\.1:[0-9]+$" : "^relay:\\S+:[0-9]+$"), "mô tả: " + description);
                        if (local != null) Check(WaitUntil(() => local.ActivePairs == 1, 3000), "ActivePairs = " + local.ActivePairs);
                        var viewerIn = new Collector(viewer);
                        var hostIn = new Collector(hostChannel);
                        long exchanged = Exchange(viewer, viewerIn, hostChannel, hostIn, 40, 1 << 20);
                        viewer.Close("Kết thúc thử nghiệm");
                        Check(hostIn.WaitClosed(8000), "máy A không nhận được tín hiệu đóng qua relay");
                        Check(hostIn.Reason == SecureChannel.ReasonRemoteClosed, "lý do: " + hostIn.Reason);
                        if (local != null) Check(WaitUntil(() => local.ActivePairs == 0, 8000), "ActivePairs chưa về 0");
                        return "ghép nối " + pairedMs + " ms, trao đổi " + Fmt.Bytes(exchanged) + ", " + description;
                    }
                    finally
                    {
                        viewer.Dispose();
                        hostChannel?.Dispose();
                    }
                });

                report.Step("Relay: STAT trạng thái trực tuyến", () =>
                {
                    Dictionary<string, bool> map = RelayConnector.QueryStatus(server, new[] { idA, idOffline, "abc", IdGen.FormatId(idA) }, 5000);
                    bool value;
                    Check(map.TryGetValue(idA, out value) && value, "máy A phải trực tuyến");
                    Check(map.TryGetValue(idOffline, out value) && !value, "máy không đăng ký phải ngoại tuyến");
                    Check(map.TryGetValue(IdGen.FormatId(idA), out value) && value, "khóa dạng có dấu cách");
                    Check(!map.ContainsKey("abc"), "ID không hợp lệ phải bị bỏ qua");
                    using (var raw = new RawClient(server))
                    {
                        string reply = raw.Exchange("STAT");
                        Check(reply == "STAT", "STAT rỗng trả về: " + reply);
                    }
                    Dictionary<string, bool> unreachable = RelayConnector.QueryStatus("127.0.0.1:1", new[] { idA }, 1500);
                    Check(unreachable.Count == 0, "máy chủ không tồn tại phải trả về rỗng");
                    return "OK";
                });

                report.Step("Relay: OFFLINE và UNREACHABLE", () =>
                {
                    try
                    {
                        RelayConnector.ConnectToHost(server, idOffline, 10000, CancellationToken.None).Dispose();
                        throw new TestFailure("lẽ ra phải báo OFFLINE");
                    }
                    catch (RelayException ex)
                    {
                        Check(ex.Code == "OFFLINE" && ex.Message == "Máy có ID này hiện không trực tuyến", ex.Code + ": " + ex.Message);
                    }
                    try
                    {
                        RelayConnector.ConnectToHost("127.0.0.1:1", idOffline, 3000, CancellationToken.None).Dispose();
                        throw new TestFailure("lẽ ra phải báo UNREACHABLE");
                    }
                    catch (RelayException ex)
                    {
                        Check(ex.Code == "UNREACHABLE" && ex.Message == "Không kết nối được máy chủ trung gian 127.0.0.1:1", ex.Code + ": " + ex.Message);
                    }
                    return "OK";
                });

                report.Step("Relay: TAKEN khi ID đang được máy khác dùng", () =>
                {
                    using (var other = new RelayHostClient(server, idA, IdGen.RandomHex(16), "Máy giả mạo"))
                    {
                        other.Start();
                        Check(WaitUntil(() => other.State == RelayState.Error && other.LastError == RelayHostClient.TakenMessage, 8000), "trạng thái " + other.State + ": " + other.LastError);
                    }
                    using (var raw = new RawClient(server))
                    {
                        string reply = raw.Exchange("REG " + idA + " " + IdGen.RandomHex(16) + " " + B64("Khác"));
                        Check(reply == "ERR TAKEN", "trả về " + reply);
                    }
                    Thread.Sleep(200);
                    Check(hostA.State == RelayState.Online, "máy A bị ảnh hưởng: " + hostA.State);
                    return RelayHostClient.TakenMessage;
                });

                report.Step("Relay: REG lại cùng khóa thay thế kết nối cũ", () =>
                {
                    string secret = IdGen.RandomHex(20);
                    using (var first = new RawClient(server))
                    using (var second = new RawClient(server))
                    {
                        Check(first.Exchange("REG " + idReplace + " " + secret + " " + B64("Lần 1")) == "OK", "lần đăng ký đầu");
                        Check(second.Exchange("REG " + idReplace + " " + secret.ToUpperInvariant() + " " + B64("Lần 2")) == "OK", "lần đăng ký hai");
                        Check(first.WaitClosed(5000), "kết nối cũ chưa bị đóng");
                        Check(second.Exchange("PING") == "PONG", "PING/PONG");
                        Dictionary<string, bool> map = RelayConnector.QueryStatus(server, new[] { idReplace }, 5000);
                        bool online;
                        Check(map.TryGetValue(idReplace, out online) && online, "máy thay thế phải trực tuyến");
                    }
                    return "OK";
                });

                report.Step("Relay: ACCEPT sai mã → NOTFOUND, lệnh sai → BADREQ", () =>
                {
                    using (var raw = new RawClient(server)) Check(raw.Exchange("ACCEPT " + IdGen.RandomHex(16)) == "ERR NOTFOUND", "ACCEPT");
                    using (var raw = new RawClient(server)) Check(raw.Exchange("HELLO") == "ERR BADREQ", "lệnh lạ");
                    using (var raw = new RawClient(server)) Check(raw.Exchange("REG 12345 abc") == "ERR BADREQ", "REG sai");
                    using (var raw = new RawClient(server)) Check(raw.Exchange("REG " + RandomId() + " xyz " + B64("a")) == "ERR BADREQ", "khóa không phải hex");
                    using (var raw = new RawClient(server)) Check(raw.Exchange("CONN 12x") == "ERR BADREQ", "CONN sai");
                    using (var raw = new RawClient(server))
                    {
                        raw.Send(new string('A', 600));
                        Check(raw.WaitClosed(5000), "dòng quá dài phải bị đóng");
                    }
                    return "OK";
                });

                report.Step("Relay: TIMEOUT khi máy không trả lời trong 15 giây", () =>
                {
                    using (var silent = new RawClient(server))
                    {
                        Check(silent.Exchange("REG " + idSilent + " " + IdGen.RandomHex(16) + " " + B64("Im lặng")) == "OK", "đăng ký");
                        string callLine = null;
                        Thread reader = StartThread(() =>
                        {
                            try { callLine = silent.Read(); } catch { }
                        });
                        var sw = Stopwatch.StartNew();
                        try
                        {
                            RelayConnector.ConnectToHost(server, idSilent, 25000, CancellationToken.None).Dispose();
                            throw new TestFailure("lẽ ra phải báo TIMEOUT");
                        }
                        catch (RelayException ex)
                        {
                            Check(ex.Code == "TIMEOUT" && ex.Message == "Máy kia không phản hồi", ex.Code + ": " + ex.Message);
                        }
                        long ms = sw.ElapsedMilliseconds;
                        Check(ms >= 13000 && ms <= 22000, "thời gian chờ " + ms + " ms");
                        reader.Join(2000);
                        Check(callLine != null && Regex.IsMatch(callLine, "^CALL [0-9a-f]{32} \\S+$"), "dòng CALL: " + callLine);
                        return "TIMEOUT sau " + ms + " ms, máy nhận: " + callLine.Substring(0, 13) + "...";
                    }
                }, 60000);

                report.Step("Relay: giới hạn tần suất CONN → BUSY", () =>
                {
                    int offline = 0;
                    string last = null;
                    string message = null;
                    for (int i = 0; i < 21 && last != "BUSY"; i++)
                    {
                        try
                        {
                            RelayConnector.ConnectToHost(server, idBusy, 5000, CancellationToken.None).Dispose();
                            last = "OK";
                        }
                        catch (RelayException ex)
                        {
                            if (ex.Code == "OFFLINE") offline++;
                            last = ex.Code;
                            message = ex.Message;
                        }
                    }
                    Check(last == "BUSY" && message == "Máy chủ trung gian đang bận, vui lòng thử lại", offline + " lần OFFLINE, lần cuối " + last);
                    Check(offline <= 20, "giới hạn 20 yêu cầu/phút cho mỗi máy không được áp dụng (" + offline + " lần OFFLINE)");
                    return offline + " lần OFFLINE rồi BUSY" + (offline < 20 ? " (máy chủ đã nhận yêu cầu khác từ địa chỉ này trong phút vừa qua)" : "");
                });

                report.Step("Relay: STAT 150 ID (tự chia thành nhiều dòng không quá 512 byte)", () =>
                {
                    var ids = new List<string> { idA };
                    for (int i = 0; i < 149; i++) ids.Add(RandomId());
                    Dictionary<string, bool> map = RelayConnector.QueryStatus(server, ids, 8000);
                    int online = 0;
                    foreach (string id in ids)
                    {
                        bool value;
                        Check(map.TryGetValue(id, out value), "thiếu kết quả cho " + id + " (" + map.Count + "/" + ids.Count + ")");
                        if (value) online++;
                    }
                    bool first;
                    Check(map.TryGetValue(idA, out first) && first, "máy A phải trực tuyến");
                    return map.Count + " kết quả, " + online + " trực tuyến";
                });

                report.Step("Relay: giới hạn 32 kết nối chưa gửi lệnh từ một địa chỉ", () =>
                {
                    var idle = new List<RawClient>();
                    string detail;
                    try
                    {
                        for (int i = 0; i < 32; i++) idle.Add(new RawClient(server));
                        Thread.Sleep(500);
                        var sw = Stopwatch.StartNew();
                        using (var extra = new RawClient(server))
                        {
                            Check(extra.WaitClosed(4000), "kết nối thứ 33 chưa gửi lệnh không bị từ chối");
                        }
                        long refusedMs = sw.ElapsedMilliseconds;
                        string reply = idle[0].Exchange("STAT " + idA);
                        Check(reply != null && reply.StartsWith("STAT", StringComparison.Ordinal), "kết nối đang chờ phải vẫn dùng được: " + reply);
                        using (var next = new RawClient(server))
                        {
                            reply = next.Exchange("STAT " + idA);
                            Check(reply != null && reply.StartsWith("STAT", StringComparison.Ordinal), "chỗ trống vừa giải phóng phải dùng được: " + reply);
                        }
                        detail = "kết nối thứ 33 bị đóng sau " + refusedMs + " ms";
                    }
                    finally
                    {
                        foreach (RawClient raw in idle) raw.Dispose();
                    }
                    Check(WaitUntil(() => StatWorks(server, idA), 5000), "máy chủ không nhận kết nối mới sau khi các kết nối chờ đã đóng");
                    return detail;
                });

                report.Step("Relay: giới hạn 200 máy đăng ký từ một địa chỉ", () =>
                {
                    var hosts = new List<RawClient>();
                    int ok = 0;
                    string refusal = null;
                    try
                    {
                        for (int i = 0; i < 210 && refusal == null; i++)
                        {
                            var raw = new RawClient(server);
                            hosts.Add(raw);
                            string reply = raw.Exchange("REG " + RandomId() + " " + IdGen.RandomHex(16) + " " + B64("Máy số " + i));
                            if (reply == "OK") ok++;
                            else if (reply != "ERR TAKEN") refusal = reply;
                        }
                        Check(refusal == "ERR FULL", "không bị giới hạn sau " + ok + " máy (trả về " + (refusal ?? "không có") + ")");
                        Check(ok >= 190 && ok <= 200, "số máy được đăng ký: " + ok);
                        Check(hostA.State == RelayState.Online, "máy A bị ảnh hưởng: " + hostA.State);
                    }
                    finally
                    {
                        foreach (RawClient raw in hosts) raw.Dispose();
                    }
                    Check(WaitUntil(() => RegisterWorks(server), 8000), "không đăng ký được máy mới sau khi các máy cũ đã ngắt");
                    return ok + " máy được đăng ký rồi ERR FULL";
                }, 120000);
            }
            finally
            {
                hostA?.Dispose();
                KeyValuePair<Stream, string> leftover;
                while (incoming.TryTake(out leftover)) NetSockets.CloseQuietly(leftover.Key);
            }
        }

        private static void RelayResilienceTests(Report report)
        {
            report.Step("Relay: máy tự đăng ký lại khi máy chủ trung gian khởi động lại", () =>
            {
                var first = new RelayServer(0, true);
                first.Start();
                Check(first.Running, first.LastError);
                int port = first.Port;
                using (var client = new RelayHostClient("127.0.0.1:" + port, RandomId(), IdGen.RandomHex(16), "Máy thử kết nối lại"))
                {
                    client.Start();
                    Check(WaitUntil(() => client.State == RelayState.Online, 5000), "lần đầu: " + client.State + " " + client.LastError);
                    first.Dispose();
                    Check(WaitUntil(() => client.State != RelayState.Online, 5000), "không phát hiện mất kết nối");
                    var sw = Stopwatch.StartNew();
                    using (var second = new RelayServer(port, true))
                    {
                        second.Start();
                        Check(second.Running, "không mở lại được cổng: " + second.LastError);
                        Check(WaitUntil(() => client.State == RelayState.Online, 15000), "không tự kết nối lại: " + client.State + " " + client.LastError);
                        return "trực tuyến lại sau " + sw.ElapsedMilliseconds + " ms";
                    }
                }
            }, 40000);

            report.Step("Relay: địa chỉ máy chủ sai báo lỗi rõ ràng", () =>
            {
                using (var client = new RelayHostClient("máy chủ sai:abc", RandomId(), IdGen.RandomHex(16), "x"))
                {
                    client.Start();
                    Check(WaitUntil(() => client.State == RelayState.Error, 3000), "trạng thái " + client.State);
                    Check(client.LastError.StartsWith("Địa chỉ máy chủ trung gian không hợp lệ", StringComparison.Ordinal), client.LastError);
                    return client.LastError;
                }
            });
        }

        private static long Exchange(SecureChannel a, Collector aIn, SecureChannel b, Collector bIn, int count, int maxSize)
        {
            a.Start();
            b.Start();
            Thread sa = StartThread(() =>
            {
                for (int i = 0; i < count; i++) a.Send((byte)(i & 0x7F), SizedBody(3, i, maxSize), SendPriority.Normal);
            });
            Thread sb = StartThread(() =>
            {
                for (int i = 0; i < count; i++) b.Send((byte)(0x80 | (i & 0x7F)), SizedBody(4, i, maxSize), SendPriority.Normal);
            });
            long bytes = 0;
            for (int i = 0; i < count; i++)
            {
                var m = bIn.Next(20000);
                byte[] expected = SizedBody(3, i, maxSize);
                Check(m.Key == (byte)(i & 0x7F) && SameBytes(m.Value, expected), "chiều đi, message " + i);
                bytes += expected.Length;
            }
            for (int i = 0; i < count; i++)
            {
                var m = aIn.Next(20000);
                byte[] expected = SizedBody(4, i, maxSize);
                Check(m.Key == (byte)(0x80 | (i & 0x7F)) && SameBytes(m.Value, expected), "chiều về, message " + i);
                bytes += expected.Length;
            }
            sa.Join(5000);
            sb.Join(5000);
            return bytes;
        }

        private static byte[] SizedBody(int stream, int index, int maxSize)
        {
            int size = index == 0 ? 0 : index == 1 ? maxSize : (int)((index * 7919L * stream) % maxSize);
            var body = new byte[size];
            new Random(stream * 7 + index * 131).NextBytes(body);
            return body;
        }

        private static void DirectTests(Report report)
        {
            report.Step("Kết nối trực tiếp: DirectListener + DirectConnector + SecureChannel", () =>
            {
                using (var listener = new DirectListener(0, true))
                {
                    var incoming = new BlockingCollection<KeyValuePair<Stream, string>>();
                    listener.IncomingStream += (s, d) => incoming.Add(new KeyValuePair<Stream, string>(s, d));
                    listener.Start();
                    Check(listener.Listening && listener.Port > 0, "không lắng nghe được: " + listener.LastError);
                    string note = RunDirectPair(listener, incoming, "127.0.0.1");
                    string v6;
                    try
                    {
                        RunDirectPair(listener, incoming, "::1");
                        v6 = "IPv6 ::1 OK";
                    }
                    catch (IOException ex)
                    {
                        v6 = "IPv6 không khả dụng (" + ex.Message + ")";
                    }
                    return "cổng " + listener.Port + ", " + note + ", " + v6;
                }
            });

            report.Step("Kết nối trực tiếp: cổng đã bị chiếm → Listening = false", () =>
            {
                using (var a = new DirectListener(0, true))
                {
                    a.Start();
                    Check(a.Listening, a.LastError);
                    using (var b = new DirectListener(a.Port, true))
                    {
                        b.Start();
                        Check(!b.Listening && !string.IsNullOrEmpty(b.LastError), "lẽ ra không mở được cổng " + a.Port);
                        return b.LastError;
                    }
                }
            });

            report.Step("Kết nối trực tiếp: cổng đóng báo lỗi tiếng Việt", () =>
            {
                int port = FreeTcpPort();
                var sw = Stopwatch.StartNew();
                try
                {
                    DirectConnector.Connect("127.0.0.1", port, 3000, CancellationToken.None).Dispose();
                    throw new TestFailure("lẽ ra phải lỗi");
                }
                catch (IOException ex)
                {
                    Check(ex.Message.StartsWith("Không kết nối được tới 127.0.0.1:" + port, StringComparison.Ordinal), ex.Message);
                    return ex.Message + " (" + sw.ElapsedMilliseconds + " ms)";
                }
            });

            report.Step("SocketTuning: NoDelay, bộ đệm 256/512 KB, keep-alive", () =>
            {
                using (var listener = new LoopbackListener())
                using (var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    client.Connect(IPAddress.Loopback, listener.Port);
                    using (Socket server = listener.Accept(3000))
                    {
                        SocketTuning.Apply(client);
                        Check(client.NoDelay, "NoDelay");
                        Check(client.SendBufferSize >= SocketTuning.SendBufferBytes, "SendBufferSize " + client.SendBufferSize);
                        Check(client.ReceiveBufferSize >= SocketTuning.ReceiveBufferBytes, "ReceiveBufferSize " + client.ReceiveBufferSize);
                        Check((int)client.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive) != 0, "KeepAlive");
                    }
                }
                return "OK";
            });
        }

        private static string RunDirectPair(DirectListener listener, BlockingCollection<KeyValuePair<Stream, string>> incoming, string address)
        {
            Stream viewerStream = DirectConnector.Connect(address, listener.Port, 3000, CancellationToken.None);
            KeyValuePair<Stream, string> item;
            Check(incoming.TryTake(out item, 5000), "không có IncomingStream");
            SecureChannel host = null;
            Exception hostError = null;
            Thread hostThread = StartThread(() =>
            {
                try
                {
                    int idx;
                    host = SecureChannel.Accept(item.Key, new[] { "tructiep" }, item.Value, "Trực tiếp", 10000, out idx);
                }
                catch (Exception ex)
                {
                    hostError = ex;
                }
            });
            SecureChannel viewer = SecureChannel.Connect(viewerStream, "tructiep", address, "Trực tiếp", 10000);
            try
            {
                Check(hostThread.Join(10000), "máy chủ chưa xác thực xong");
                if (hostError != null) throw hostError;
                string expectedPrefix = address.IndexOf(':') >= 0 ? "[::1]:" : "127.0.0.1:";
                Check(item.Value.StartsWith(expectedPrefix, StringComparison.Ordinal), "mô tả " + item.Value);
                Exchange(viewer, new Collector(viewer), host, new Collector(host), 10, 200000);
                return "mô tả " + item.Value;
            }
            finally
            {
                viewer.Dispose();
                host?.Dispose();
            }
        }

        private static void LanTests(Report report)
        {
            report.Step("LAN: trả lời tìm kiếm, FindById và Search (loopback)", () =>
            {
                NetEnv.DiscoveryPort = FreeUdpPort();
                string id = RandomId();
                const string name = "Máy thử LAN Đức Trọng";
                using (var responder = new LanResponder(() => new LanPeer { Id = id, Name = name, Port = 23456, Version = "9.9.9" }))
                {
                    responder.Start();
                    if (!responder.Running) return "SKIP không mở được cổng UDP " + NetEnv.DiscoveryPort;
                    var sw = Stopwatch.StartNew();
                    LanPeer peer = LanDiscovery.FindById(IdGen.FormatId(id), 1500);
                    long findMs = sw.ElapsedMilliseconds;
                    Check(peer != null, "không tìm thấy máy theo ID");
                    Check(peer.Id == id && peer.Name == name && peer.Port == 23456 && peer.Version == "9.9.9" && peer.Address == "127.0.0.1", "thông tin sai: " + peer.Id + " " + peer.Name + " " + peer.Address + ":" + peer.Port + " " + peer.Version);
                    List<LanPeer> all = LanDiscovery.Search(800);
                    Check(all.Exists(p => p.Id == id), "Search không thấy máy");
                    Check(LanDiscovery.FindById(RandomId(), 400) == null, "tìm ID khác phải trả về null");
                    Check(LanDiscovery.FindById("không phải id", 100) == null, "ID không hợp lệ phải trả về null");
                    return "tìm thấy sau " + findMs + " ms, Search thấy " + all.Count + " máy";
                }
            });
            report.Skip("LAN: quảng bá (broadcast) trên mạng thật", "chỉ kiểm tra loopback để không mở cổng ra mạng (tránh hộp thoại tường lửa)");
            report.Step("LAN: danh sách địa chỉ IPv4 của máy", () =>
            {
                List<string> addresses = LanDiscovery.LocalAddresses();
                foreach (string a in addresses)
                {
                    IPAddress parsed;
                    Check(IPAddress.TryParse(a, out parsed) && parsed.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(parsed), "địa chỉ " + a);
                }
                return addresses.Count + " địa chỉ";
            });
        }

        private static void ConnectionTests(Report report)
        {
            const string pw = "ketnoi9";
            var channels = new ConcurrentBag<SecureChannel>();
            var hostErrors = new ConcurrentQueue<Exception>();
            Action<Stream, string, string> accept = (stream, description, via) =>
            {
                try
                {
                    int idx;
                    channels.Add(SecureChannel.Accept(stream, new[] { pw }, description, via, 10000, out idx));
                }
                catch (Exception ex)
                {
                    hostErrors.Enqueue(ex);
                }
            };
            NetEnv.DiscoveryPort = FreeUdpPort();
            string idLan = RandomId();
            string idRelay = RandomId();
            using (var listener = new DirectListener(0, true))
            using (var relay = new RelayServer(0, true))
            {
                listener.IncomingStream += (s, d) => accept(s, d, "Trực tiếp");
                listener.Start();
                relay.Start();
                string relayAddress = "127.0.0.1:" + relay.Port;
                using (var responder = new LanResponder(() => new LanPeer { Id = idLan, Name = "Máy LAN", Port = listener.Port }))
                using (var relayHost = new RelayHostClient(relayAddress, idRelay, IdGen.RandomHex(16), "Máy qua relay"))
                {
                    responder.Start();
                    relayHost.IncomingStream += (s, d) => accept(s, d, "Relay");
                    relayHost.Start();
                    try
                    {
                        report.Step("Connection: kết nối trực tiếp theo địa chỉ IP:cổng", () =>
                        {
                            Check(listener.Listening, listener.LastError);
                            var progress = new List<string>();
                            using (SecureChannel ch = Connection.ConnectViewer("127.0.0.1:" + listener.Port, pw, "", p => progress.Add(p), CancellationToken.None))
                            {
                                Check(ch.Via == "Trực tiếp" && ch.RemoteDescription == "127.0.0.1:" + listener.Port, ch.Via + " / " + ch.RemoteDescription);
                                Check(!ch.IsStarted && ch.IsOpen, "kênh trả về phải mở và chưa Start");
                                Check(progress.Count == 2 && progress[0] == "Đang kết nối trực tiếp tới 127.0.0.1:" + listener.Port + "..." && progress[1] == "Đang xác thực...", string.Join(" | ", progress));
                                return ch.Via + " " + ch.RemoteDescription;
                            }
                        });

                        report.Step("Connection: tìm thấy theo ID trong LAN", () =>
                        {
                            Check(responder.Running, "LanResponder không chạy");
                            var progress = new List<string>();
                            using (SecureChannel ch = Connection.ConnectViewer(IdGen.FormatId(idLan), pw, "", p => progress.Add(p), CancellationToken.None))
                            {
                                Check(ch.Via == "LAN" && ch.RemoteDescription == "LAN 127.0.0.1", ch.Via + " / " + ch.RemoteDescription);
                                Check(progress.Count == 2 && progress[0] == "Đang tìm máy trong mạng LAN..." && progress[1] == "Đang xác thực...", string.Join(" | ", progress));
                                return ch.Via + " " + ch.RemoteDescription;
                            }
                        });

                        report.Step("Connection: không có trong LAN → qua máy chủ trung gian", () =>
                        {
                            Check(WaitUntil(() => relayHost.State == RelayState.Online, 8000), "máy relay chưa trực tuyến: " + relayHost.LastError);
                            var progress = new List<string>();
                            using (SecureChannel ch = Connection.ConnectViewer(idRelay, pw, relayAddress, p => progress.Add(p), CancellationToken.None))
                            {
                                Check(ch.Via == "Relay" && ch.RemoteDescription == "Relay", ch.Via + " / " + ch.RemoteDescription);
                                Check(progress.Count == 3 && progress[0] == "Đang tìm máy trong mạng LAN..." && progress[1] == "Đang kết nối qua máy chủ trung gian..." && progress[2] == "Đang xác thực...", string.Join(" | ", progress));
                                return string.Join(" → ", progress);
                            }
                        });

                        report.Step("Connection: không có trong LAN và chưa cấu hình máy chủ trung gian", () =>
                        {
                            try
                            {
                                Connection.ConnectViewer(RandomId(), pw, "  ", null, CancellationToken.None).Dispose();
                                throw new TestFailure("lẽ ra phải báo lỗi");
                            }
                            catch (TestFailure)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                Check(ex.Message == Connection.NotFoundInLanText, ex.Message);
                                return ex.Message;
                            }
                        });

                        report.Step("Connection: sai mật khẩu báo AuthFailed", () =>
                        {
                            try
                            {
                                Connection.ConnectViewer("127.0.0.1:" + listener.Port, "saimatkhau", "", null, CancellationToken.None).Dispose();
                                throw new TestFailure("lẽ ra phải sai mật khẩu");
                            }
                            catch (AuthFailedException ex)
                            {
                                return ex.Message;
                            }
                        });

                        report.Step("Connection: máy LAN sai mật khẩu không chuyển sang relay", () =>
                        {
                            var progress = new List<string>();
                            try
                            {
                                Connection.ConnectViewer(idLan, "saimatkhau", relayAddress, p => progress.Add(p), CancellationToken.None).Dispose();
                                throw new TestFailure("lẽ ra phải sai mật khẩu");
                            }
                            catch (AuthFailedException)
                            {
                                Check(!progress.Contains("Đang kết nối qua máy chủ trung gian..."), "không được thử relay khi sai mật khẩu");
                                return "OK";
                            }
                        });

                        report.Step("Connection: hủy giữa chừng bằng CancellationToken", () =>
                        {
                            using (var silent = new LoopbackListener())
                            using (var cts = new CancellationTokenSource())
                            {
                                Thread acceptor = StartThread(() =>
                                {
                                    try { silent.Accept(5000); } catch { }
                                });
                                cts.CancelAfter(300);
                                var sw = Stopwatch.StartNew();
                                try
                                {
                                    Connection.ConnectViewer("127.0.0.1:" + silent.Port, pw, "", null, cts.Token).Dispose();
                                    throw new TestFailure("lẽ ra phải bị hủy");
                                }
                                catch (OperationCanceledException)
                                {
                                    Check(sw.ElapsedMilliseconds < 3000, "hủy quá chậm: " + sw.ElapsedMilliseconds + " ms");
                                }
                                acceptor.Join(1000);
                                return "hủy sau " + sw.ElapsedMilliseconds + " ms";
                            }
                        });

                        report.Step("Connection: địa chỉ không hợp lệ", () =>
                        {
                            try
                            {
                                Connection.ConnectViewer("abc def:99999", pw, "", null, CancellationToken.None).Dispose();
                                throw new TestFailure("lẽ ra phải báo lỗi");
                            }
                            catch (ArgumentException ex)
                            {
                                Check(ex.Message.StartsWith("Địa chỉ không hợp lệ", StringComparison.Ordinal), ex.Message);
                                return ex.Message;
                            }
                        });
                    }
                    finally
                    {
                        SecureChannel ch;
                        while (channels.TryTake(out ch)) ch.Dispose();
                    }
                }
            }
        }

        private static void EndpointTests(Report report)
        {
            report.Step("Endpoints.TryParse: IPv4, tên miền, [IPv6]:cổng", () =>
            {
                var cases = new (string Text, bool Ok, string Host, int Port)[]
                {
                    ("1.2.3.4", true, "1.2.3.4", 21800),
                    ("1.2.3.4:99", true, "1.2.3.4", 99),
                    (" relay.example.com:21900 ", true, "relay.example.com", 21900),
                    ("relay.example.com", true, "relay.example.com", 21800),
                    ("[::1]:5000", true, "::1", 5000),
                    ("[2001:db8::1]", true, "2001:db8::1", 21800),
                    ("::1", true, "::1", 21800),
                    ("tcp://10.0.0.1:1234/", true, "10.0.0.1", 1234),
                    ("localhost:1", true, "localhost", 1),
                    ("", false, null, 0),
                    ("   ", false, null, 0),
                    ("host:0", false, null, 0),
                    ("host:70000", false, null, 0),
                    ("host:abc", false, null, 0),
                    ("host:", false, null, 0),
                    ("[::1", false, null, 0),
                    ("[::1]x", false, null, 0),
                    ("a b", false, null, 0),
                    ("1.2.3.999", false, null, 0),
                    ("1.2.3", false, null, 0),
                    ("[1.2.3.4]:80", false, null, 0)
                };
                foreach (var c in cases)
                {
                    string host;
                    int port;
                    bool ok = Endpoints.TryParse(c.Text, 21800, out host, out port);
                    Check(ok == c.Ok, "'" + c.Text + "' → " + ok);
                    if (ok) Check(host == c.Host && port == c.Port, "'" + c.Text + "' → " + host + " " + port);
                }
                return cases.Length + " trường hợp";
            });
        }

        private static Pair MakePair(IList<string> hostPasswords, string viewerPassword, Func<int, int> route = null)
        {
            var pair = new Pair();
            using (var listener = new LoopbackListener())
            {
                int connectPort = route == null ? listener.Port : route(listener.Port);
                Thread hostThread = StartThread(() =>
                {
                    try
                    {
                        Socket socket = listener.Accept(10000);
                        SocketTuning.Apply(socket);
                        int idx;
                        pair.Host = SecureChannel.Accept(new NetSocketStream(socket), hostPasswords, "máy xem thử", "Thử", 10000, out idx);
                        pair.Matched = idx;
                    }
                    catch (Exception ex)
                    {
                        pair.HostError = ex;
                    }
                });
                var sw = Stopwatch.StartNew();
                try
                {
                    Stream stream = DirectConnector.Connect("127.0.0.1", connectPort, 5000, CancellationToken.None);
                    pair.Viewer = SecureChannel.Connect(stream, viewerPassword, "máy chủ thử", "Thử", 10000);
                }
                catch (Exception ex)
                {
                    pair.ViewerError = ex;
                }
                hostThread.Join(15000);
                pair.ElapsedMs = sw.ElapsedMilliseconds;
            }
            return pair;
        }

        private static void WriteRawFrame(Stream stream, PacketWriter writer)
        {
            var frame = new byte[4 + writer.Length];
            NetBytes.WriteUInt32LE(frame, 0, (uint)writer.Length);
            Buffer.BlockCopy(writer.InternalBuffer, 0, frame, 4, writer.Length);
            stream.Write(frame, 0, frame.Length);
        }

        private static PacketReader ReadRawFrame(Stream stream)
        {
            var header = ReadExactly(stream, 4);
            int length = (int)NetBytes.ReadUInt32LE(header, 0);
            Check(length > 0 && length <= 65536, "độ dài khung " + length);
            return new PacketReader(ReadExactly(stream, length));
        }

        private static byte[] ReadExactly(Stream stream, int count)
        {
            var buffer = new byte[count];
            int got = 0;
            while (got < count)
            {
                int n = stream.Read(buffer, got, count - got);
                if (n <= 0) throw new EndOfStreamException();
                got += n;
            }
            return buffer;
        }

        private static bool StatWorks(string server, string id)
        {
            try
            {
                using (var raw = new RawClient(server))
                {
                    string reply = raw.Exchange("STAT " + id);
                    return reply != null && reply.StartsWith("STAT", StringComparison.Ordinal);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool RegisterWorks(string server)
        {
            try
            {
                using (var raw = new RawClient(server))
                {
                    return raw.Exchange("REG " + RandomId() + " " + IdGen.RandomHex(16) + " " + B64("Máy kiểm tra")) == "OK";
                }
            }
            catch
            {
                return false;
            }
        }

        private static Exception RawProbe(IList<string> hostPasswords, string guess, out int matched, out int count)
        {
            Exception hostError = null;
            using (var listener = new LoopbackListener())
            {
                var hostThread = StartThread(() =>
                {
                    try
                    {
                        int idx;
                        SecureChannel.Accept(new NetSocketStream(listener.Accept(5000)), hostPasswords, "máy dò thử", "Thử", 5000, out idx).Dispose();
                    }
                    catch (Exception ex)
                    {
                        hostError = ex;
                    }
                });
                using (var client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, listener.Port);
                    NetworkStream ns = client.GetStream();
                    ns.ReadTimeout = 5000;
                    BigInteger x;
                    byte[] encX;
                    byte[] nonceV;
                    WriteRawHello(ns, guess, out x, out encX, out nonceV);
                    matched = MatchRawCandidate(ReadRawFrame(ns), guess, x, encX, nonceV, out count);
                }
                Check(hostThread.Join(5000), "máy chủ không dừng xác thực sau khi phía xem ngắt");
            }
            return hostError;
        }

        private static void WriteRawHello(Stream stream, string password, out BigInteger x, out byte[] encX, out byte[] nonceV)
        {
            NetSpake2.PasswordElements pe = NetSpake2.ForPassword(password);
            x = NetSpake2.RandomScalar();
            encX = NetSpake2.Encode(BigInteger.ModPow(NetSpake2.G, x, NetSpake2.P) * pe.Mw % NetSpake2.P);
            nonceV = IdGen.RandomBytes(16);
            var hello = new PacketWriter(320);
            hello.WriteRaw(Ascii("RDSK")).WriteInt(ProtocolInfo.Version).WriteBytes(encX).WriteRaw(nonceV);
            WriteRawFrame(stream, hello);
        }

        private static int MatchRawCandidate(PacketReader reply, string password, BigInteger x, byte[] encX, byte[] nonceV, out int count)
        {
            Check(Encoding.ASCII.GetString(reply.ReadRaw(4)) == "RDSK", "magic");
            Check(reply.ReadInt() == ProtocolInfo.Version, "phiên bản");
            Check(reply.ReadByte() == HandshakeStatus.Ok, "trạng thái");
            byte[] nonceH = reply.ReadRaw(16);
            count = reply.ReadInt();
            NetSpake2.PasswordElements pe = NetSpake2.ForPassword(password);
            int matched = -1;
            for (int i = 0; i < count; i++)
            {
                byte[] encY = reply.ReadBytes();
                byte[] confirmH = reply.ReadBytes();
                BigInteger k = BigInteger.ModPow(NetSpake2.Decode(encY) * pe.NwInverse % NetSpake2.P, x, NetSpake2.P);
                var index = new byte[4];
                NetBytes.WriteUInt32BE(index, 0, (uint)i);
                var transcript = new MemoryStream();
                foreach (byte[] part in new[] { Ascii("RDSK2"), index, encX, encY, nonceV, nonceH }) transcript.Write(part, 0, part.Length);
                byte[] t = transcript.ToArray();
                byte[] km = NetBytes.Sha256(t, NetSpake2.Encode(k));
                byte[] expected = NetBytes.HmacSha256(km, Ascii("host"), NetBytes.Sha256(t));
                if (matched < 0 && SameBytes(expected, confirmH)) matched = i;
            }
            return matched;
        }

        private static string RandomId()
        {
            int seed = Interlocked.Increment(ref _idSeed);
            byte[] r = IdGen.RandomBytes(4);
            uint v = (uint)(r[0] | (r[1] << 8) | (r[2] << 16) | (r[3] << 24)) ^ (uint)seed;
            return (100000000 + v % 900000000).ToString();
        }

        private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

        private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

        private static int FreeTcpPort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static int FreeUdpPort()
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return ((IPEndPoint)s.LocalEndPoint).Port;
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static bool WaitUntil(Func<bool> condition, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (condition()) return true;
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(20);
            }
        }

        private static Thread StartThread(Action action)
        {
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { Log.Warn("Luồng kiểm thử: " + ex.Message); }
            }) { IsBackground = true, Name = "NetSelfTestWorker" };
            thread.Start();
            return thread;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new TestFailure(message);
        }

        private static void ExpectThrows<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new TestFailure(message);
        }

        private static string Describe(Exception ex)
        {
            if (ex == null) return "không có lỗi";
            string text = ex.GetType().Name + ": " + ex.Message;
            if (ex.InnerException != null) text += " ← " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message;
            return text;
        }

        private sealed class TestFailure : Exception
        {
            public TestFailure(string message) : base(message) { }
        }

        private sealed class Report
        {
            private readonly StringBuilder _text = new StringBuilder();
            private readonly object _lock = new object();

            public void Info(string text)
            {
                lock (_lock) _text.AppendLine("INFO " + text);
            }

            public void Pass(string name, string detail) => Line("PASS", name, detail);
            public void Fail(string name, string detail) => Line("FAIL", name, detail);
            public void Skip(string name, string detail) => Line("SKIP", name, detail);

            private void Line(string status, string name, string detail)
            {
                lock (_lock) _text.AppendLine(status + " " + name + (string.IsNullOrEmpty(detail) ? "" : " — " + detail.Replace("\r", " ").Replace("\n", " ")));
            }

            public void Step(string name, Func<string> body, int timeoutMs = 60000)
            {
                string detail = null;
                Exception error = null;
                var sw = Stopwatch.StartNew();
                var thread = new Thread(() =>
                {
                    try { detail = body(); }
                    catch (Exception ex) { error = ex; }
                }) { IsBackground = true, Name = "NetSelfTestStep" };
                thread.Start();
                if (!thread.Join(timeoutMs))
                {
                    Fail(name, "quá thời gian " + timeoutMs + " ms");
                    return;
                }
                if (error != null)
                {
                    Fail(name, (error is TestFailure ? error.Message : Describe(error)) + " [" + sw.ElapsedMilliseconds + " ms]");
                    return;
                }
                if (detail != null && detail.StartsWith("SKIP", StringComparison.Ordinal))
                {
                    Skip(name, detail.Substring(4).Trim());
                    return;
                }
                Pass(name, (detail ?? "") + " [" + sw.ElapsedMilliseconds + " ms]");
            }

            public override string ToString()
            {
                lock (_lock) return _text.ToString().TrimEnd();
            }
        }

        private sealed class Pair
        {
            public SecureChannel Viewer;
            public SecureChannel Host;
            public Exception ViewerError;
            public Exception HostError;
            public int Matched = -1;
            public long ElapsedMs;

            public void ThrowIfFailed()
            {
                if (ViewerError != null) throw new TestFailure("phía xem: " + Describe(ViewerError));
                if (HostError != null) throw new TestFailure("phía máy chủ: " + Describe(HostError));
                if (Viewer == null || Host == null) throw new TestFailure("không tạo được cặp kênh");
            }

            public void Dispose()
            {
                Viewer?.Dispose();
                Host?.Dispose();
            }
        }

        private sealed class Collector
        {
            private readonly BlockingCollection<KeyValuePair<byte, byte[]>> _messages = new BlockingCollection<KeyValuePair<byte, byte[]>>();
            private readonly ManualResetEventSlim _closed = new ManualResetEventSlim(false);
            private int _closedCount;

            public Collector(SecureChannel channel)
            {
                channel.MessageReceived += (t, b) => _messages.Add(new KeyValuePair<byte, byte[]>(t, b));
                channel.Closed += r =>
                {
                    Reason = r;
                    Interlocked.Increment(ref _closedCount);
                    _closed.Set();
                };
            }

            public string Reason { get; private set; }
            public int Count => _messages.Count;
            public int ClosedCount => Volatile.Read(ref _closedCount);

            public KeyValuePair<byte, byte[]> Next(int timeoutMs)
            {
                KeyValuePair<byte, byte[]> m;
                if (!_messages.TryTake(out m, timeoutMs)) throw new TestFailure("không nhận được message trong " + timeoutMs + " ms");
                return m;
            }

            public bool TryNext(int timeoutMs, out KeyValuePair<byte, byte[]> m) => _messages.TryTake(out m, timeoutMs);

            public bool WaitClosed(int timeoutMs) => _closed.Wait(timeoutMs);
        }

        private sealed class LoopbackListener : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);

            public LoopbackListener()
            {
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            }

            public int Port { get; }

            public Socket Accept(int timeoutMs)
            {
                if (!_listener.Server.Poll(timeoutMs * 1000, SelectMode.SelectRead)) throw new TimeoutException("không có kết nối đến");
                return _listener.AcceptSocket();
            }

            public void Dispose()
            {
                try { _listener.Stop(); } catch { }
            }
        }

        private sealed class RawClient : IDisposable
        {
            private readonly Socket _socket;
            private readonly Stream _stream;

            public RawClient(string server)
            {
                string host;
                int port;
                if (!Endpoints.TryParse(server, Endpoints.RelayPort, out host, out port)) throw new TestFailure("địa chỉ " + server);
                _socket = NetSockets.ConnectTcp(host, port, 5000, CancellationToken.None);
                _socket.ReceiveTimeout = 30000;
                _stream = new NetSocketStream(_socket);
            }

            public void Send(string line) => NetLines.Write(_stream, line);

            public string Read() => NetLines.Read(_stream);

            public string Exchange(string line)
            {
                Send(line);
                return Read();
            }

            public bool WaitClosed(int timeoutMs)
            {
                _socket.ReceiveTimeout = timeoutMs;
                var buffer = new byte[256];
                try
                {
                    while (true)
                    {
                        if (_socket.Receive(buffer) <= 0) return true;
                    }
                }
                catch (SocketException ex)
                {
                    return ex.SocketErrorCode != SocketError.TimedOut;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
            }

            public void Dispose() => NetSockets.CloseQuietly(_socket);
        }

        private sealed class TamperProxy : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly int _targetPort;
            private Socket _client;
            private Socket _target;
            private volatile int _flipOffset = -1;
            private volatile bool _flipped;

            public TamperProxy(int targetPort)
            {
                _targetPort = targetPort;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                StartThread(Run);
            }

            public int Port { get; }

            public int FlipOffset
            {
                get => _flipOffset;
                set => _flipOffset = value;
            }

            public bool Flipped => _flipped;

            private void Run()
            {
                _client = _listener.AcceptSocket();
                _target = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _target.Connect(IPAddress.Loopback, _targetPort);
                _client.NoDelay = true;
                _target.NoDelay = true;
                StartThread(() => Pump(_client, _target, false));
                Pump(_target, _client, true);
            }

            private void Pump(Socket from, Socket to, bool tamper)
            {
                var buffer = new byte[65536];
                try
                {
                    while (true)
                    {
                        int n = from.Receive(buffer);
                        if (n <= 0) break;
                        if (tamper)
                        {
                            int offset = _flipOffset;
                            if (offset >= 0 && offset < n)
                            {
                                buffer[offset] ^= 0x5A;
                                _flipOffset = -1;
                                _flipped = true;
                            }
                        }
                        int sent = 0;
                        while (sent < n) sent += to.Send(buffer, sent, n - sent, SocketFlags.None);
                    }
                }
                catch
                {
                }
                try { to.Shutdown(SocketShutdown.Send); } catch { }
            }

            public void Dispose()
            {
                try { _listener.Stop(); } catch { }
                NetSockets.CloseQuietly(_client);
                NetSockets.CloseQuietly(_target);
            }
        }
    }
}
