using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Threading.Timer;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    internal static class SvcMsg
    {
        public const int ProtocolVersion = 1;
        public const int MaxMessageBytes = 8 * 1024 * 1024;

        public const byte Hello = 0x01;
        public const byte GetState = 0x02;
        public const byte RegeneratePassword = 0x03;
        public const byte DisconnectSession = 0x04;
        public const byte DisconnectAll = 0x05;
        public const byte SetControlAllowed = 0x06;
        public const byte SendChat = 0x07;
        public const byte ApplySettings = 0x08;
        public const byte ConfirmReply = 0x09;
        public const byte Exit = 0x0A;

        public const byte State = 0x41;
        public const byte SessionStarted = 0x42;
        public const byte SessionEnded = 0x43;
        public const byte Chat = 0x44;
        public const byte ConfirmRequest = 0x45;
        public const byte Refused = 0x46;

        public const byte Sas = 0x61;
        public const byte Result = 0x62;

        public const string RoleGui = "gui";
        public const string RoleService = "service";
        public const string RoleBridge = "bridge";
    }

    internal sealed class SvcHello
    {
        public int Version = SvcMsg.ProtocolVersion;
        public string Role = SvcMsg.RoleGui;
        public int ProcessId;
        public string UserName = "";

        public void Write(PacketWriter w)
        {
            w.WriteInt(Version).WriteString(Role).WriteInt(ProcessId).WriteString(UserName);
        }

        public static SvcHello Read(PacketReader r) => new SvcHello
        {
            Version = r.ReadInt(),
            Role = r.ReadString() ?? "",
            ProcessId = r.ReadInt(),
            UserName = r.ReadString() ?? ""
        };

        public static SvcHello ForCurrentProcess(string role)
        {
            string user;
            try { user = Environment.UserName; }
            catch { user = ""; }
            return new SvcHello { Role = role, ProcessId = (int)SvcNative.GetCurrentProcessId(), UserName = user };
        }
    }

    internal static class SvcPaths
    {
        public const string ServicePipeName = "RemoteDeskSvc";
        public const string AgentPipePrefix = "RemoteDeskAgent-";
        public const string AgentMutexPrefix = @"Global\RemoteDeskAgent-";
        public const string FirewallRuleName = "RemoteDesk Service";
        public const string ServiceDisplayName = "RemoteDesk Service";
        public const string ExeName = "RemoteDesk.exe";

        public static string AgentPipeName(int sessionId) => AgentPipePrefix + sessionId.ToString(CultureInfo.InvariantCulture);

        public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RemoteDesk");

        public static string InstalledExe => Path.Combine(InstallDir, ExeName);

        public static string MachineDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RemoteDesk");

        public static string MachineLogDir => Path.Combine(MachineDir, "logs");

        public static string AgentIniPath => Path.Combine(MachineDir, "agent.ini");

        public static string CurrentExe
        {
            get
            {
                try
                {
                    string path = Application.ExecutablePath;
                    if (!string.IsNullOrEmpty(path)) return Path.GetFullPath(path);
                }
                catch
                {
                }
                using (var p = Process.GetCurrentProcess()) return p.MainModule.FileName;
            }
        }

        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class SvcPipeIO
    {
        public static byte[] Frame(byte type, Action<PacketWriter> writeBody)
        {
            var w = new PacketWriter(64);
            w.WriteInt(0).WriteByte(type);
            writeBody?.Invoke(w);
            byte[] frame = w.ToArray();
            int length = frame.Length - 4;
            if (length > SvcMsg.MaxMessageBytes) throw new ProtocolException("Thông điệp nội bộ quá lớn (" + length + " byte)");
            frame[0] = (byte)length;
            frame[1] = (byte)(length >> 8);
            frame[2] = (byte)(length >> 16);
            frame[3] = (byte)(length >> 24);
            return frame;
        }

        public static bool TryRead(Stream stream, out byte type, out PacketReader body) => TryRead(stream, SvcMsg.MaxMessageBytes, out type, out body);

        public static bool TryRead(Stream stream, int maxLength, out byte type, out PacketReader body)
        {
            type = 0;
            body = null;
            var header = new byte[4];
            if (!ReadExact(stream, header, 4)) return false;
            int length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
            int limit = Math.Min(Math.Max(1, maxLength), SvcMsg.MaxMessageBytes);
            if (length < 1 || length > limit) throw new ProtocolException("Độ dài thông điệp nội bộ không hợp lệ: " + length);
            var payload = new byte[length];
            if (!ReadExact(stream, payload, length)) return false;
            type = payload[0];
            body = new PacketReader(payload, 1, length - 1);
            return true;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }
    }

    internal sealed class SvcPipePeer
    {
        public const int MaxQueuedFrames = 4096;

        private readonly PipeStream _pipe;
        private readonly BlockingCollection<byte[]> _queue = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>());
        private readonly string _name;
        private int _closed;
        private Timer _forceCloseTimer;

        public SvcPipePeer(PipeStream pipe, string name)
        {
            _pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
            _name = name ?? "pipe";
            var writer = new Thread(WriteLoop) { IsBackground = true, Name = _name + " (ghi)" };
            writer.Start();
        }

        public PipeStream Pipe => _pipe;
        public string Name => _name;
        public bool IsOpen => Volatile.Read(ref _closed) == 0;
        public int QueuedCount => _queue.Count;

        public bool Send(byte[] frame)
        {
            if (frame == null || !IsOpen) return false;
            if (_queue.Count >= MaxQueuedFrames)
            {
                Log.Warn(_name + ": hàng đợi gửi bị đầy, đóng kết nối");
                Close();
                return false;
            }
            try
            {
                return _queue.TryAdd(frame);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        public void SendAndClose(byte[] frame, int forceCloseMs)
        {
            if (frame != null && IsOpen)
            {
                try { _queue.TryAdd(frame); }
                catch (InvalidOperationException) { }
            }
            try { _queue.CompleteAdding(); }
            catch (ObjectDisposedException) { }
            if (forceCloseMs > 0 && IsOpen)
            {
                var timer = new Timer(_ => Close(), null, Timeout.Infinite, Timeout.Infinite);
                Interlocked.Exchange(ref _forceCloseTimer, timer)?.Dispose();
                timer.Change(forceCloseMs, Timeout.Infinite);
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _queue.CompleteAdding(); }
            catch (ObjectDisposedException) { }
            try { _pipe.Dispose(); }
            catch (Exception ex) { Log.Warn(_name + ": lỗi khi đóng pipe: " + ex.Message); }
            var timer = Interlocked.Exchange(ref _forceCloseTimer, null);
            if (timer != null)
            {
                try { timer.Dispose(); } catch { }
            }
        }

        private void WriteLoop()
        {
            try
            {
                foreach (byte[] frame in _queue.GetConsumingEnumerable())
                {
                    if (!IsOpen) break;
                    _pipe.Write(frame, 0, frame.Length);
                }
            }
            catch (Exception ex)
            {
                if (IsOpen) Log.Warn(_name + ": lỗi ghi pipe: " + ex.Message);
            }
            finally
            {
                Close();
            }
        }
    }

    internal static class SvcPipeFactory
    {
        public const string AgentPipeSddl = "O:SYD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x0012019b;;;IU)";
        public const string ServicePipeSddl = "O:SYD:P(A;;FA;;;SY)";
        public const uint BufferSize = 65536;

        public static NamedPipeServerStream CreateServerInstance(string pipeName, string sddl, bool firstInstance)
        {
            IntPtr handle = CreateRaw(pipeName, sddl, firstInstance, out int error);
            if (handle == SvcNative.InvalidHandleValue && error == SvcNative.ErrorInvalidOwner && sddl.StartsWith("O:", StringComparison.Ordinal))
            {
                int dacl = sddl.IndexOf("D:", StringComparison.Ordinal);
                if (dacl > 0) handle = CreateRaw(pipeName, sddl.Substring(dacl), firstInstance, out error);
            }
            if (handle == SvcNative.InvalidHandleValue)
                throw new Win32Exception(error, "Không tạo được named pipe " + pipeName + ": " + SvcNative.DescribeError(error));
            var safe = new SafePipeHandle(handle, true);
            try
            {
                return new NamedPipeServerStream(PipeDirection.InOut, true, false, safe);
            }
            catch
            {
                safe.Dispose();
                throw;
            }
        }

        private static IntPtr CreateRaw(string pipeName, string sddl, bool firstInstance, out int error)
        {
            var descriptor = new RawSecurityDescriptor(sddl);
            var binary = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(binary, 0);
            var pin = GCHandle.Alloc(binary, GCHandleType.Pinned);
            try
            {
                var attributes = new SvcNative.SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SvcNative.SecurityAttributes)),
                    SecurityDescriptor = pin.AddrOfPinnedObject(),
                    InheritHandle = 0
                };
                uint openMode = SvcNative.PipeAccessDuplex | SvcNative.FileFlagOverlapped | (firstInstance ? SvcNative.FileFlagFirstPipeInstance : 0u);
                uint pipeMode = SvcNative.PipeTypeByte | SvcNative.PipeReadModeByte | SvcNative.PipeWait | SvcNative.PipeRejectRemoteClients;
                IntPtr handle = SvcNative.CreateNamedPipe(@"\\.\pipe\" + pipeName, openMode, pipeMode, SvcNative.PipeUnlimitedInstances, BufferSize, BufferSize, 0, ref attributes);
                error = handle == SvcNative.InvalidHandleValue ? Marshal.GetLastWin32Error() : 0;
                return handle;
            }
            finally
            {
                pin.Free();
            }
        }
    }

    internal sealed class SvcPipeListener
    {
        private readonly string _pipeName;
        private readonly string _sddl;
        private readonly Action<NamedPipeServerStream> _onConnected;
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
        private readonly object _lock = new object();
        private NamedPipeServerStream _listening;
        private Thread _thread;
        private volatile bool _stopping;
        private volatile bool _listeningNow;
        private int _liveInstances;

        public SvcPipeListener(string pipeName, string sddl, Action<NamedPipeServerStream> onConnected)
        {
            _pipeName = pipeName;
            _sddl = sddl;
            _onConnected = onConnected;
        }

        public string PipeName => _pipeName;
        public bool IsListening => _listeningNow;

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "Pipe " + _pipeName };
            _thread.Start();
        }

        public void Stop()
        {
            _stopping = true;
            try { _stopEvent.Set(); } catch (ObjectDisposedException) { }
            NamedPipeServerStream listening;
            lock (_lock)
            {
                listening = _listening;
                _listening = null;
            }
            if (listening != null)
            {
                try { listening.Dispose(); } catch { }
            }
            var t = _thread;
            if (t != null && t != Thread.CurrentThread) t.Join(3000);
        }

        private void AcceptLoop()
        {
            int failures = 0;
            while (!_stopping)
            {
                NamedPipeServerStream instance;
                try
                {
                    instance = SvcPipeFactory.CreateServerInstance(_pipeName, _sddl, Volatile.Read(ref _liveInstances) == 0);
                    Interlocked.Increment(ref _liveInstances);
                }
                catch (Exception ex)
                {
                    _listeningNow = false;
                    failures++;
                    if (failures == 1 || failures % 30 == 0) Log.Error("Không tạo được pipe " + _pipeName + " (lần " + failures + ")", ex);
                    if (_stopEvent.WaitOne(Math.Min(5000, 250 * failures))) break;
                    continue;
                }
                lock (_lock)
                {
                    if (_stopping)
                    {
                        Release(instance);
                        break;
                    }
                    _listening = instance;
                }
                if (failures > 0) Log.Info("Đã tạo được pipe " + _pipeName);
                failures = 0;
                _listeningNow = true;
                bool connected;
                try
                {
                    instance.WaitForConnection();
                    connected = true;
                }
                catch (Exception ex)
                {
                    connected = false;
                    if (!_stopping) Log.Warn("Lỗi chờ kết nối pipe " + _pipeName + ": " + ex.Message);
                }
                lock (_lock)
                {
                    if (_listening == instance) _listening = null;
                }
                if (!connected || _stopping)
                {
                    Release(instance);
                    if (!_stopping) _stopEvent.WaitOne(200);
                    continue;
                }
                var handlerThread = new Thread(() => RunHandler(instance)) { IsBackground = true, Name = "Pipe " + _pipeName + " client" };
                try
                {
                    handlerThread.Start();
                }
                catch (Exception ex)
                {
                    Log.Error("Không tạo được luồng xử lý pipe " + _pipeName, ex);
                    Release(instance);
                }
            }
            _listeningNow = false;
        }

        private void RunHandler(NamedPipeServerStream pipe)
        {
            try
            {
                _onConnected(pipe);
            }
            catch (Exception ex)
            {
                if (!_stopping) Log.Error("Lỗi xử lý kết nối pipe " + _pipeName, ex);
            }
            finally
            {
                Release(pipe);
            }
        }

        private void Release(NamedPipeServerStream pipe)
        {
            try { pipe.Dispose(); } catch { }
            Interlocked.Decrement(ref _liveInstances);
        }
    }

    internal static class SvcPipeClient
    {
        public static string FullName(string pipeName) => @"\\.\pipe\" + pipeName;

        public static bool PipeExists(string pipeName)
        {
            if (SvcNative.WaitNamedPipe(FullName(pipeName), 1)) return true;
            int error = Marshal.GetLastWin32Error();
            return error == SvcNative.ErrorSemTimeout || error == SvcNative.ErrorPipeBusy;
        }

        public static NamedPipeClientStream Connect(string pipeName, int timeoutMs, bool requireTrustedOwner, out string error)
        {
            error = null;
            if (!PipeExists(pipeName))
            {
                error = "Không tìm thấy pipe " + pipeName;
                return null;
            }
            var pipe = new NamedPipeClientStream(".", pipeName, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            try
            {
                pipe.Connect(Math.Max(1, timeoutMs));
                if (requireTrustedOwner && !HasTrustedOwner(pipe, out string ownerText))
                {
                    error = "Pipe " + pipeName + " không thuộc về dịch vụ RemoteDesk (chủ sở hữu " + ownerText + ")";
                    Log.Warn(error);
                    pipe.Dispose();
                    return null;
                }
                return pipe;
            }
            catch (TimeoutException)
            {
                error = "Hết thời gian chờ kết nối pipe " + pipeName;
            }
            catch (UnauthorizedAccessException)
            {
                error = "Không có quyền truy cập pipe " + pipeName;
            }
            catch (Exception ex)
            {
                error = "Không kết nối được pipe " + pipeName + ": " + ex.Message;
            }
            try { pipe.Dispose(); } catch { }
            return null;
        }

        public static bool HasTrustedOwner(PipeStream pipe, out string ownerText)
        {
            ownerText = "?";
            try
            {
                var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (owner == null) return false;
                ownerText = owner.Value;
                return owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
            }
            catch (Exception ex)
            {
                ownerText = ex.Message;
                return false;
            }
        }

        public static bool Exchange(string pipeName, int timeoutMs, byte requestType, Action<PacketWriter> writeBody, out byte replyType, out PacketReader reply, out string error)
        {
            replyType = 0;
            reply = null;
            var pipe = Connect(pipeName, Math.Min(timeoutMs, 3000), true, out error);
            if (pipe == null) return false;
            Timer watchdog = null;
            try
            {
                watchdog = new Timer(_ => { try { pipe.Dispose(); } catch { } }, null, timeoutMs, Timeout.Infinite);
                byte[] frame = SvcPipeIO.Frame(requestType, writeBody);
                pipe.Write(frame, 0, frame.Length);
                if (!SvcPipeIO.TryRead(pipe, out replyType, out reply))
                {
                    error = "Không nhận được phản hồi qua pipe " + pipeName;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Lỗi trao đổi qua pipe " + pipeName + ": " + ex.Message;
                return false;
            }
            finally
            {
                if (watchdog != null)
                {
                    try { watchdog.Dispose(); } catch { }
                }
                try { pipe.Dispose(); } catch { }
            }
        }
    }
}
