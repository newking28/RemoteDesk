using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    public static class IntegrationTest
    {
        public static string Run()
        {
            var sb = new StringBuilder();
            void Pass(string m) => sb.AppendLine("PASS " + m);
            void Fail(string m) => sb.AppendLine("FAIL " + m);
            void Info(string m) => sb.AppendLine("INFO " + m);
            bool savedLoopback = NetEnv.LoopbackOnly;
            NetEnv.LoopbackOnly = true;
            int port = FreePort();
            string tempRoot = Path.Combine(Path.GetTempPath(), "RemoteDesk-it-" + IdGen.RandomHex(4));
            Directory.CreateDirectory(tempRoot);
            var settings = new HostSettings
            {
                Id = "123456789",
                RelaySecret = IdGen.RandomHex(16),
                DisplayName = "IT-Host",
                RelayServer = "",
                DirectEnabled = true,
                DirectPort = port,
                LanDiscoverable = false,
                UseFixedPassword = true,
                FixedPassword = "fixed-pass-123",
                PasswordLength = 6,
                AllowControl = true,
                AllowClipboard = true,
                AllowFileTransfer = true,
                AllowTools = true,
                PreferDxgi = true
            };
            HostEngine host = null;
            var started = new List<HostSessionInfo>();
            var ended = new List<string>();
            var hostChats = new List<string>();
            try
            {
                host = new HostEngine(settings);
                host.SessionStarted += i => { lock (started) started.Add(i); };
                host.SessionEnded += (i, r) => { lock (ended) ended.Add(r); };
                host.ChatReceived += (i, m) => { lock (hostChats) hostChats.Add(m.Text); };
                host.Start();
                Thread.Sleep(500);
                Info("host state " + host.NetState + " / " + host.StatusText);
                string target = "127.0.0.1:" + port;

                try
                {
                    var bad = Connection.ConnectViewer(target, "sai-mat-khau", "", null, CancellationToken.None);
                    bad.Close("x");
                    Fail("wrong password was accepted");
                }
                catch (AuthFailedException) { Pass("wrong password rejected"); }
                catch (Exception ex) { Fail("wrong password: unexpected " + ex.GetType().Name + ": " + ex.Message); }

                ViewerSession vs = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    var ch = Connection.ConnectViewer(target, host.Password.ToUpperInvariant() + " ", "", null, CancellationToken.None);
                    Pass("authenticated with temporary password (case/space-insensitive) in " + sw.ElapsedMilliseconds + " ms");
                    vs = ViewerSession.Open(ch, ConnectMode.ViewOnly, "IT-Viewer", "987654321", null, 20000);
                    Pass("view-only session opened in " + sw.ElapsedMilliseconds + " ms; host=" + vs.Info.HostName + " monitors=" + vs.Info.Monitors.Count + " route=" + vs.RouteDescription);
                    FrameDecodeResult last = null;
                    int frames = 0;
                    var gotFrame = new ManualResetEventSlim();
                    vs.FrameDecoded += r => { last = r; Interlocked.Increment(ref frames); gotFrame.Set(); };
                    vs.RequestKeyFrame();
                    if (gotFrame.Wait(10000) || (vs.Decoder != null && vs.Decoder.FramesDecoded > 0))
                    {
                        Thread.Sleep(200);
                        Pass("frames arriving: decoder " + vs.Decoder.Width + "x" + vs.Decoder.Height + " after " + sw.ElapsedMilliseconds + " ms");
                        using (var snap = vs.Decoder.Snapshot())
                        {
                            long nonBlack = 0, total = 0;
                            for (int y = 0; y < snap.Height; y += 7)
                                for (int x = 0; x < snap.Width; x += 7)
                                {
                                    var c = snap.GetPixel(x, y);
                                    total++;
                                    if (c.R + c.G + c.B > 30) nonBlack++;
                                }
                            if (total > 0 && nonBlack * 100 / total > 5) Pass("decoded image has content (" + (nonBlack * 100 / total) + "% non-black samples)");
                            else Fail("decoded image looks black (" + (total == 0 ? 0 : nonBlack * 100 / total) + "% non-black)");
                        }
                    }
                    else Fail("no frame within 10 s");

                    int f0 = frames;
                    long b0 = vs.Channel.BytesReceived;
                    Thread.Sleep(3000);
                    Info("idle 3 s: " + (frames - f0) + " frames, " + Fmt.Bytes(vs.Channel.BytesReceived - b0) + " received, latency " + vs.LatencyMs + " ms");

                    var keyStart = Stopwatch.StartNew();
                    gotFrame.Reset();
                    vs.RequestKeyFrame();
                    if (gotFrame.Wait(5000)) Pass("key frame round trip " + keyStart.ElapsedMilliseconds + " ms (" + last.Dirty.Length + " rects)");
                    else Fail("key frame request not answered");

                    int fullW = vs.Decoder.Width;
                    var opts = vs.Options.Clone();
                    opts.ScalePercent = 50;
                    gotFrame.Reset();
                    vs.ApplyOptions(opts);
                    var waitScale = Stopwatch.StartNew();
                    bool scaled = false;
                    while (waitScale.ElapsedMilliseconds < 8000)
                    {
                        if (vs.Decoder.Width > 0 && Math.Abs(vs.Decoder.Width - fullW / 2) <= 2) { scaled = true; break; }
                        Thread.Sleep(50);
                    }
                    if (scaled) Pass("scale 50% applied: " + vs.Decoder.Width + "x" + vs.Decoder.Height);
                    else Fail("scale 50% not applied (width " + vs.Decoder.Width + ", full " + fullW + ")");

                    try
                    {
                        var info = vs.Router.Request(new SysInfoMsg(), SysInfoResultMsg.Read, 10000).Result;
                        if (info.Items.Count >= 5) Pass("system info: " + info.Items.Count + " items, first '" + info.Items[0].Key + " = " + info.Items[0].Value + "'");
                        else Fail("system info too short: " + info.Items.Count);
                    }
                    catch (Exception ex) { Fail("system info: " + Flatten(ex)); }

                    try
                    {
                        var procs = vs.Router.Request(new ProcListMsg(), ProcListResultMsg.Read, 15000).Result;
                        if (procs.Processes.Count > 10) Pass("process list: " + procs.Processes.Count + " processes");
                        else Fail("process list too short: " + procs.Processes.Count + " " + procs.Error);
                    }
                    catch (Exception ex) { Fail("process list: " + Flatten(ex)); }

                    var viewerChats = new List<string>();
                    vs.ChatReceived += m => { lock (viewerChats) viewerChats.Add(m.Text); };
                    vs.SendChat("xin chào từ máy điều khiển");
                    if (WaitFor(() => { lock (hostChats) return hostChats.Contains("xin chào từ máy điều khiển"); }, 5000)) Pass("chat viewer → host"); else Fail("chat viewer → host not received");
                    HostSessionInfo si = null;
                    lock (started) si = started.LastOrDefault();
                    if (si != null)
                    {
                        if (si.Mode == ConnectMode.ViewOnly && si.ViewerName == "IT-Viewer") Pass("host sees session " + si.SessionId + " mode " + si.Mode); else Fail("host session info mismatch: " + si.Mode + " " + si.ViewerName);
                        host.SendChat(si.SessionId, "chào bạn");
                        if (WaitFor(() => { lock (viewerChats) return viewerChats.Contains("chào bạn"); }, 5000)) Pass("chat host → viewer"); else Fail("chat host → viewer not received");
                        if (host.Sessions.Count == 1) Pass("host lists 1 active session"); else Fail("host lists " + host.Sessions.Count + " sessions");
                    }
                    else Fail("host did not raise SessionStarted");

                    int endedBefore;
                    lock (ended) endedBefore = ended.Count;
                    string viewerEnd = null;
                    vs.Ended += r => viewerEnd = r;
                    vs.Disconnect("Kiểm thử xong");
                    if (WaitFor(() => { lock (ended) return ended.Count > endedBefore; }, 5000)) Pass("host noticed disconnect: " + ended.Last()); else Fail("host did not notice disconnect");
                    if (WaitFor(() => viewerEnd != null, 3000)) Pass("viewer session ended: " + viewerEnd); else Fail("viewer Ended not raised");
                    if (WaitFor(() => host.Sessions.Count == 0, 3000)) Pass("host session list empty after disconnect"); else Fail("host still lists sessions after disconnect");
                }
                catch (Exception ex) { Fail("view-only session: " + Flatten(ex)); try { vs?.Disconnect("lỗi"); } catch { } }

                try
                {
                    var ch2 = Connection.ConnectViewer(target, "fixed-pass-123", "", null, CancellationToken.None);
                    var fs = ViewerSession.Open(ch2, ConnectMode.FileTransfer, "IT-Files", "987654321", null, 20000);
                    Pass("file-transfer session opened with fixed password");
                    var roots = fs.Files.ListRemote("", false).Result;
                    if (roots.Entries.Count > 0 && string.IsNullOrEmpty(roots.Error)) Pass("remote roots: " + string.Join(", ", roots.Entries.Select(e => e.Name).Take(6)));
                    else Fail("remote roots empty: " + roots.Error);

                    string srcDir = Path.Combine(tempRoot, "nguồn");
                    string nested = Path.Combine(srcDir, "thư mục con");
                    Directory.CreateDirectory(nested);
                    var rnd = new Random(1234);
                    var files = new Dictionary<string, byte[]>
                    {
                        { Path.Combine(srcDir, "rong.bin"), new byte[0] },
                        { Path.Combine(srcDir, "mot.txt"), Encoding.UTF8.GetBytes("Tiếng Việt có dấu") },
                        { Path.Combine(nested, "lon.bin"), RandomBytes(rnd, 3 * 1024 * 1024 + 17) },
                        { Path.Combine(nested, "vua.bin"), RandomBytes(rnd, 65536) }
                    };
                    foreach (var kv in files) File.WriteAllBytes(kv.Key, kv.Value);
                    string dstDir = Path.Combine(tempRoot, "đích");
                    Directory.CreateDirectory(dstDir);
                    var up = Stopwatch.StartNew();
                    fs.Files.Upload(new[] { srcDir }, dstDir);
                    WaitFor(() => !fs.Files.IsBusy && fs.Files.Items.Count >= files.Count && fs.Files.Items.All(i => i.Status != TransferStatus.Queued && i.Status != TransferStatus.Running), 30000);
                    var upFailed = fs.Files.Items.Where(i => i.Status != TransferStatus.Completed).ToList();
                    if (upFailed.Count == 0) Pass("upload of " + fs.Files.Items.Count + " files done in " + up.ElapsedMilliseconds + " ms");
                    else Fail("upload failures: " + string.Join("; ", upFailed.Select(i => i.Name + "=" + i.Status + " " + i.Error)));
                    string uploadedRoot = Path.Combine(dstDir, "nguồn");
                    bool same = files.All(kv => File.Exists(kv.Key.Replace(srcDir, uploadedRoot)) && File.ReadAllBytes(kv.Key.Replace(srcDir, uploadedRoot)).SequenceEqual(kv.Value));
                    if (same) Pass("uploaded content identical (incl. empty file and nested folder)"); else Fail("uploaded content differs or missing");

                    fs.Files.ClearFinished();
                    string backDir = Path.Combine(tempRoot, "tải về");
                    Directory.CreateDirectory(backDir);
                    var listing = fs.Files.ListRemote(dstDir, false).Result;
                    var down = Stopwatch.StartNew();
                    fs.Files.Download(listing.Entries, backDir);
                    WaitFor(() => !fs.Files.IsBusy && fs.Files.Items.Count >= files.Count && fs.Files.Items.All(i => i.Status != TransferStatus.Queued && i.Status != TransferStatus.Running), 30000);
                    var downFailed = fs.Files.Items.Where(i => i.Status != TransferStatus.Completed).ToList();
                    if (downFailed.Count == 0) Pass("download of " + fs.Files.Items.Count + " files done in " + down.ElapsedMilliseconds + " ms");
                    else Fail("download failures: " + string.Join("; ", downFailed.Select(i => i.Name + "=" + i.Status + " " + i.Error)));
                    string downloadedRoot = Path.Combine(backDir, "nguồn");
                    bool same2 = files.All(kv => File.Exists(kv.Key.Replace(srcDir, downloadedRoot)) && File.ReadAllBytes(kv.Key.Replace(srcDir, downloadedRoot)).SequenceEqual(kv.Value));
                    if (same2) Pass("downloaded content identical"); else Fail("downloaded content differs or missing");

                    var mk = fs.Files.RemoteOp(FsOpMsg.OpMkDir, Path.Combine(dstDir, "mới tạo"), null).Result;
                    if (mk.Ok && Directory.Exists(Path.Combine(dstDir, "mới tạo"))) Pass("remote mkdir"); else Fail("remote mkdir: " + mk.Message);
                    var rn = fs.Files.RemoteOp(FsOpMsg.OpRename, Path.Combine(dstDir, "mới tạo"), Path.Combine(dstDir, "đổi tên")).Result;
                    if (rn.Ok && Directory.Exists(Path.Combine(dstDir, "đổi tên"))) Pass("remote rename"); else Fail("remote rename: " + rn.Message);
                    var del = fs.Files.RemoteOp(FsOpMsg.OpDelete, uploadedRoot, null).Result;
                    if (del.Ok && !Directory.Exists(uploadedRoot)) Pass("remote recursive delete"); else Fail("remote delete: " + del.Message);
                    fs.Disconnect("xong");
                }
                catch (Exception ex) { Fail("file-transfer session: " + Flatten(ex)); }

                try
                {
                    var ch3 = Connection.ConnectViewer(target, host.Password, "", null, CancellationToken.None);
                    var cs = ViewerSession.Open(ch3, ConnectMode.Chat, "IT-Chat", "987654321", null, 20000);
                    if (cs.Decoder == null || cs.Decoder.FramesDecoded == 0) Pass("chat-only session opened without screen stream"); else Info("chat-only session has a decoder");
                    cs.SendChat("chỉ chat");
                    if (WaitFor(() => { lock (hostChats) return hostChats.Contains("chỉ chat"); }, 5000)) Pass("chat-only message delivered"); else Fail("chat-only message not delivered");
                    cs.Disconnect("xong");
                }
                catch (Exception ex) { Fail("chat-only session: " + Flatten(ex)); }

                try
                {
                    string old = host.Password;
                    host.RegeneratePassword();
                    if (host.Password != old && host.Password.Length == settings.PasswordLength) Pass("password regenerated"); else Fail("password not regenerated");
                    try
                    {
                        var stale = Connection.ConnectViewer(target, old, "", null, CancellationToken.None);
                        stale.Close("x");
                        Fail("old password still accepted");
                    }
                    catch (AuthFailedException) { Pass("old password rejected after regeneration"); }
                }
                catch (Exception ex) { Fail("password regeneration: " + Flatten(ex)); }
            }
            catch (Exception ex)
            {
                Fail("integration: " + Flatten(ex));
            }
            finally
            {
                try { host?.Dispose(); Pass("host disposed"); } catch (Exception ex) { Fail("host dispose: " + Flatten(ex)); }
                try { Directory.Delete(tempRoot, true); } catch { }
                NetEnv.LoopbackOnly = savedLoopback;
            }
            return sb.ToString();
        }

        private static bool WaitFor(Func<bool> condition, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try { if (condition()) return true; } catch { }
                Thread.Sleep(30);
            }
            try { return condition(); } catch { return false; }
        }

        private static byte[] RandomBytes(Random r, int n)
        {
            var b = new byte[n];
            r.NextBytes(b);
            return b;
        }

        private static string Flatten(Exception ex)
        {
            if (ex is AggregateException ae && ae.InnerException != null) ex = ae.InnerException;
            return ex.GetType().Name + ": " + ex.Message;
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }
    }
}
