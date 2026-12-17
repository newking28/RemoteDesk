using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace RemoteDesk
{
    public sealed class FileServer : IDisposable
    {
        private const int WindowBytes = 4 * 1024 * 1024;
        private const int AckIntervalBytes = 512 * 1024;
        private const int MaxConcurrentTransfers = 16;
        private const long MaxBufferedUploadBytes = 24L * 1024 * 1024;
        private const long IdleTimeoutMs = 5 * 60 * 1000;
        private const long MaxListPayloadBytes = 48L * 1024 * 1024;
        private const int SweepIntervalMs = 30000;
        private const int MaxCancelledIds = 1024;
        private const long MaxBufferedTotalBytes = 64L * 1024 * 1024;
        private const long MaxQueuedSendBytes = 16L * 1024 * 1024;
        private const long MaxQueuedListBytes = 32L * 1024 * 1024;
        private const int ListSendWaitMs = 60000;
        private const int PumpRetryMs = 25;
        private const int MaxPendingCommands = 64;
        private const int MaxPendingStarts = 64;
        private const long TrustedRootsCacheMs = 60000;
        private const long ProfileRetryMs = 5000;
        private const string BusyText = "Máy kia đang bận xử lý quá nhiều yêu cầu, vui lòng thử lại sau";
        private const string NetworkPathText = "Không cho phép truy cập đường dẫn mạng từ xa: ";
        private const string RunAsUserFailedText = "Không truy cập được tệp bằng tài khoản người dùng trên máy kia";

        private readonly SessionBase _session;
        private readonly Func<bool> _allowed;
        private volatile string _userProfileDir;
        private long _profileRetryMs;
        private readonly FilWorker _commands = new FilWorker("FilServerCommands");
        private readonly FilWorker _io = new FilWorker("FilServerTransfers");
        private readonly object _lock = new object();
        private readonly Dictionary<int, Transfer> _transfers = new Dictionary<int, Transfer>();
        private readonly HashSet<int> _cancelledIds = new HashSet<int>();
        private readonly Queue<int> _cancelledOrder = new Queue<int>();
        private readonly byte[] _readBuffer = new byte[FileChunkMsg.ChunkSize];
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly Timer _sweepTimer;
        private readonly Timer _pumpRetryTimer;
        private readonly object _rootsLock = new object();
        private List<string> _trustedRoots;
        private long _trustedRootsMs;
        private long _bufferedTotal;
        private int _pumpRetryArmed;
        private int _pendingCommands;
        private int _pendingStarts;
        private int _stopped;

        private sealed class Transfer
        {
            public int Id;
            public bool IsUpload;
            public string Path = "";
            public long Size;
            public long ModifiedUtcTicks;
            public FilWriteTarget Target;
            public FileStream Source;
            public long Received;
            public long LastAckSent;
            public long Sent;
            public long Acked;
            public long Buffered;
            public bool Overflow;
            public bool DrainScheduled;
            public long AckReceived;
            public bool PumpScheduled;
            public volatile bool CancelRequested;
            public volatile bool Closed;
            public long LastActivityMs;
            public readonly Queue<FileChunkMsg> Chunks = new Queue<FileChunkMsg>();
        }

        public FileServer(SessionBase session, Func<bool> allowed, string userProfileDir)
            : this(session, allowed, userProfileDir, null, null)
        {
        }

        public FileServer(SessionBase session, Func<bool> allowed, string userProfileDir, Func<bool> openAllowed, Func<Action, string> runAsUser)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _allowed = allowed ?? (() => true);
            _userProfileDir = string.IsNullOrWhiteSpace(userProfileDir) ? null : userProfileDir.Trim();
            OpenAllowed = openAllowed;
            RunAsUser = runAsUser;
            var router = session.Router;
            router.On(MsgType.FsList, OnFsList);
            router.On(MsgType.FsOp, OnFsOp);
            router.On(MsgType.FileUpload, OnFileUpload);
            router.On(MsgType.FileDownload, OnFileDownload);
            router.On(MsgType.FileChunk, OnFileChunk);
            router.On(MsgType.FileAck, OnFileAck);
            router.On(MsgType.FileCancel, OnFileCancel);
            _sweepTimer = new Timer(_ => OnSweepTimer(), null, SweepIntervalMs, SweepIntervalMs);
            _pumpRetryTimer = new Timer(_ => OnPumpRetryTimer(), null, Timeout.Infinite, Timeout.Infinite);
            session.Ended += OnSessionEnded;
            if (session.IsEnded) Shutdown(false);
        }

        public bool IsActive => Volatile.Read(ref _stopped) == 0;

        public Func<bool> OpenAllowed { get; set; }

        public Func<Action, string> RunAsUser { get; set; }

        public Func<string> UserProfileSource { get; set; }

        public int ActiveTransfers
        {
            get { lock (_lock) return _transfers.Count; }
        }

        public void Dispose() => Shutdown(true);

        private void OnSessionEnded(string reason) => Shutdown(false);

        private void Shutdown(bool notifyViewer)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            try { _session.Ended -= OnSessionEnded; }
            catch (Exception) { }
            try { _sweepTimer.Dispose(); }
            catch (Exception) { }
            try { _pumpRetryTimer.Dispose(); }
            catch (Exception) { }
            try { _shutdown.Cancel(); }
            catch (Exception) { }
            _commands.Stop(null, 0);
            _io.Stop(() => CloseAll(notifyViewer), 3000);
        }

        private bool IsAllowed()
        {
            if (!IsActive) return false;
            try { return _allowed(); }
            catch (Exception ex)
            {
                Log.Error("Lỗi kiểm tra quyền truyền file", ex);
                return false;
            }
        }

        private string DeniedText() => IsActive ? FilText.NotAllowed : FilText.ServerStopped;

        private bool KnownFoldersAllowed => _userProfileDir != null || RunAsUser == null;

        private void RunFs(Action action)
        {
            var runAsUser = RunAsUser;
            if (runAsUser == null)
            {
                action();
                return;
            }
            bool ran = false;
            string error = runAsUser(() =>
            {
                ran = true;
                action();
            });
            if (error != null || !ran) throw new FilException(string.IsNullOrEmpty(error) ? RunAsUserFailedText : error);
        }

        private T RunFs<T>(Func<T> action)
        {
            T result = default(T);
            RunFs(() => { result = action(); });
            return result;
        }

        private void Send(IMessage message, SendPriority priority)
        {
            try
            {
                if (_session.Channel.IsOpen) _session.Router.Send(message, priority);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được phản hồi truyền file: " + ex.Message);
            }
        }

        private void OnFsList(PacketReader reader)
        {
            var request = FsListMsg.Read(reader);
            string refusal = PostLimited(true, () => HandleList(request));
            if (refusal != null)
                Send(new FsListResultMsg { RequestId = request.RequestId, Path = request.Path ?? "", Error = refusal }, SendPriority.Normal);
        }

        private void OnFsOp(PacketReader reader)
        {
            var request = FsOpMsg.Read(reader);
            string refusal = PostLimited(true, () => HandleOperation(request));
            if (refusal != null)
                Send(ActionResultMsg.Fail(request.RequestId, refusal), SendPriority.Normal);
        }

        private void OnFileUpload(PacketReader reader)
        {
            var request = FileUploadMsg.Read(reader);
            string refusal = PostLimited(false, () => StartUpload(request));
            if (refusal != null)
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = refusal }, SendPriority.High);
        }

        private void OnFileDownload(PacketReader reader)
        {
            var request = FileDownloadMsg.Read(reader);
            string refusal = PostLimited(false, () => StartDownload(request));
            if (refusal != null)
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = refusal }, SendPriority.High);
        }

        private string PostLimited(bool command, Action action)
        {
            if (!IsActive) return FilText.ServerStopped;
            int pending = command ? Interlocked.Increment(ref _pendingCommands) : Interlocked.Increment(ref _pendingStarts);
            if (pending > (command ? MaxPendingCommands : MaxPendingStarts))
            {
                ReleasePending(command);
                return BusyText;
            }
            var worker = command ? _commands : _io;
            bool posted = worker.Post(() =>
            {
                try { action(); }
                finally { ReleasePending(command); }
            });
            if (posted) return null;
            ReleasePending(command);
            return FilText.ServerStopped;
        }

        private void ReleasePending(bool command)
        {
            if (command) Interlocked.Decrement(ref _pendingCommands);
            else Interlocked.Decrement(ref _pendingStarts);
        }

        private void OnFileChunk(PacketReader reader)
        {
            var chunk = FileChunkMsg.Read(reader);
            Transfer transfer;
            bool schedule = false;
            lock (_lock)
            {
                if (!_transfers.TryGetValue(chunk.TransferId, out transfer) || !transfer.IsUpload || transfer.Closed || transfer.CancelRequested) return;
                if (!transfer.Overflow)
                {
                    long count = Math.Max(0, chunk.DataCount);
                    if (transfer.Buffered + count > MaxBufferedUploadBytes || _bufferedTotal + count > MaxBufferedTotalBytes)
                    {
                        transfer.Overflow = true;
                        ClearChunks(transfer);
                    }
                    else
                    {
                        transfer.Chunks.Enqueue(chunk);
                        transfer.Buffered += count;
                        _bufferedTotal += count;
                    }
                }
                if (!transfer.DrainScheduled)
                {
                    transfer.DrainScheduled = true;
                    schedule = true;
                }
            }
            if (schedule && !_io.Post(() => DrainUpload(transfer)))
            {
                lock (_lock) transfer.DrainScheduled = false;
            }
        }

        private void OnFileAck(PacketReader reader)
        {
            var ack = FileAckMsg.Read(reader);
            Transfer transfer;
            lock (_lock)
            {
                if (!_transfers.TryGetValue(ack.TransferId, out transfer) || transfer.IsUpload || transfer.Closed) return;
                if (ack.Received > transfer.AckReceived) transfer.AckReceived = ack.Received;
                if (transfer.PumpScheduled) return;
                transfer.PumpScheduled = true;
            }
            if (!_io.Post(() => PumpAfterAck(transfer)))
            {
                lock (_lock) transfer.PumpScheduled = false;
            }
        }

        private void PumpAfterAck(Transfer transfer)
        {
            long received;
            lock (_lock)
            {
                transfer.PumpScheduled = false;
                received = transfer.AckReceived;
            }
            if (transfer.Closed) return;
            received = Math.Min(received, transfer.Sent);
            if (received > transfer.Acked)
            {
                transfer.Acked = received;
                transfer.LastActivityMs = Clock.NowMs;
            }
            PumpDownload(transfer);
        }

        private void OnFileCancel(PacketReader reader)
        {
            var cancel = FileCancelMsg.Read(reader);
            Transfer transfer;
            lock (_lock)
            {
                RememberCancelled(cancel.TransferId);
                if (!_transfers.TryGetValue(cancel.TransferId, out transfer) || transfer.CancelRequested) return;
                transfer.CancelRequested = true;
                ClearChunks(transfer);
            }
            string reason = string.IsNullOrEmpty(cancel.Reason) ? "Máy điều khiển đã hủy" : cancel.Reason;
            _io.Post(() => Close(transfer, reason, false));
        }

        private void ClearChunks(Transfer transfer)
        {
            _bufferedTotal -= transfer.Buffered;
            if (_bufferedTotal < 0) _bufferedTotal = 0;
            transfer.Buffered = 0;
            transfer.Chunks.Clear();
        }

        private void RememberCancelled(int transferId)
        {
            if (!_cancelledIds.Add(transferId)) return;
            _cancelledOrder.Enqueue(transferId);
            while (_cancelledOrder.Count > MaxCancelledIds) _cancelledIds.Remove(_cancelledOrder.Dequeue());
        }

        private bool TryRegister(Transfer transfer)
        {
            lock (_lock)
            {
                if (_cancelledIds.Contains(transfer.Id) || !IsActive) return false;
                _transfers[transfer.Id] = transfer;
                return true;
            }
        }

        private void HandleList(FsListMsg request)
        {
            var result = new FsListResultMsg { RequestId = request.RequestId, Path = request.Path ?? "" };
            try
            {
                if (!IsAllowed())
                {
                    result.Error = DeniedText();
                }
                else if (string.IsNullOrWhiteSpace(request.Path))
                {
                    result.Path = "";
                    result.Entries = ListRoots();
                }
                else
                {
                    RunFs(() =>
                    {
                        string path = ResolvePath(request.Path);
                        result.Path = path;
                        if (request.Recursive)
                        {
                            result.Entries = FilFs.ListRecursive(path, FsListResultMsg.MaxEntries, MaxListPayloadBytes, _shutdown.Token, out string warning);
                            result.Error = warning;
                        }
                        else
                        {
                            result.Entries = FilFs.ListDirectory(path);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                result.Entries = new List<FsEntry>();
                result.Error = FilText.Describe(ex, request.Path);
            }
            if (!WaitForSendRoom(MaxQueuedListBytes, ListSendWaitMs))
            {
                if (!IsActive) return;
                result.Entries = new List<FsEntry>();
                result.Error = BusyText;
            }
            Send(result, SendPriority.Normal);
        }

        private void RefreshProfileDir()
        {
            if (_userProfileDir != null) return;
            var source = UserProfileSource;
            if (source == null) return;
            long now = Clock.NowMs;
            long last = Interlocked.Read(ref _profileRetryMs);
            if (last != 0 && now - last < ProfileRetryMs) return;
            Interlocked.Exchange(ref _profileRetryMs, now);
            string found;
            try
            {
                found = source();
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được thư mục của người dùng đang đăng nhập: " + ex.Message);
                return;
            }
            if (string.IsNullOrWhiteSpace(found)) return;
            _userProfileDir = found.Trim();
            lock (_rootsLock) _trustedRoots = null;
            Log.Info("Đã nhận thư mục của người dùng vừa đăng nhập");
        }

        private List<FsEntry> ListRoots()
        {
            RefreshProfileDir();
            string profile = _userProfileDir;
            var roots = KnownFoldersAllowed ? RunFs(() => FilFs.ListSpecial(profile)) : new List<FsEntry>();
            roots.AddRange(FilFs.ListDrives(RunFs));
            return roots;
        }

        private bool WaitForSendRoom(long limit, int timeoutMs)
        {
            var channel = _session.Channel;
            long deadline = Clock.NowMs + timeoutMs;
            while (channel.IsOpen && channel.QueuedBytes > limit)
            {
                if (Clock.NowMs > deadline) return false;
                if (_shutdown.Token.WaitHandle.WaitOne(20)) return false;
            }
            return true;
        }

        private string ResolvePath(string requested)
        {
            string path = FilPath.Normalize(requested);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) && !IsTrustedNetworkPath(path))
            {
                Log.Warn("Từ chối đường dẫn mạng từ máy điều khiển: " + path);
                throw new FilException(NetworkPathText + path);
            }
            return path;
        }

        private bool IsTrustedNetworkPath(string path)
        {
            foreach (var root in TrustedNetworkRoots())
            {
                if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase)) return true;
                if (path.Length > root.Length && path[root.Length] == '\\' && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private List<string> TrustedNetworkRoots()
        {
            lock (_rootsLock)
            {
                long now = Clock.NowMs;
                if (_trustedRoots != null && now - _trustedRootsMs < TrustedRootsCacheMs) return _trustedRoots;
                var roots = new List<string>();
                try
                {
                    if (KnownFoldersAllowed)
                    {
                        foreach (var folder in FilFs.SpecialFolderPaths(_userProfileDir))
                        {
                            string root = FilPath.TrimTrailingSeparator(folder);
                            if (root.StartsWith(@"\\", StringComparison.Ordinal)) roots.Add(root);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Không xác định được thư mục đặc biệt trên mạng: " + ex.Message);
                }
                _trustedRoots = roots;
                _trustedRootsMs = now;
                return roots;
            }
        }

        private void HandleOperation(FsOpMsg request)
        {
            ActionResultMsg result;
            try
            {
                if (!IsAllowed()) result = ActionResultMsg.Fail(request.RequestId, DeniedText());
                else result = ActionResultMsg.Success(request.RequestId, Execute(request));
            }
            catch (Exception ex)
            {
                result = ActionResultMsg.Fail(request.RequestId, FilText.Describe(ex, request.Path));
                Log.Warn("Thao tác tệp từ xa thất bại (" + request.Op + ") " + request.Path + ": " + result.Message);
            }
            Send(result, SendPriority.Normal);
        }

        private string Execute(FsOpMsg request)
        {
            switch (request.Op)
            {
                case FsOpMsg.OpMkDir:
                    {
                        string path = RunFs(() =>
                        {
                            string target = ResolvePath(request.Path);
                            if (FilPath.IsRoot(target)) throw new FilException("Đường dẫn thư mục không hợp lệ: " + target);
                            FilFs.EnsureDirectory(target);
                            return target;
                        });
                        Log.Info("Máy điều khiển tạo thư mục " + path);
                        return "Đã tạo thư mục " + FilPath.Leaf(path);
                    }
                case FsOpMsg.OpDelete:
                    {
                        RefreshProfileDir();
                        string path = RunFs(() =>
                        {
                            string target = ResolvePath(request.Path);
                            if (IsProtectedFolder(target)) throw new FilException("Đây là thư mục hệ thống quan trọng, không cho phép xóa từ xa: " + target);
                            FilFs.Delete(target);
                            return target;
                        });
                        Log.Info("Máy điều khiển xóa " + path);
                        return "Đã xóa " + FilPath.Leaf(path);
                    }
                case FsOpMsg.OpRename:
                    {
                        RefreshProfileDir();
                        string from = null;
                        string to = RunFs(() =>
                        {
                            from = ResolvePath(request.Path);
                            string target = ResolvePath(request.Path2);
                            if (IsProtectedFolder(from)) throw new FilException("Không thể đổi tên thư mục hệ thống quan trọng: " + from);
                            if (FilPath.IsRoot(target)) throw new FilException("Tên mới không hợp lệ");
                            FilFs.Move(from, target);
                            return target;
                        });
                        Log.Info("Máy điều khiển đổi tên " + from + " thành " + to);
                        return "Đã đổi tên thành " + FilPath.Leaf(to);
                    }
                case FsOpMsg.OpOpen:
                    {
                        if (!IsOpenAllowed()) throw new FilException("Máy kia không cho phép mở tệp từ xa");
                        string path = RunFs(() =>
                        {
                            string target = ResolvePath(request.Path);
                            if (!FilFs.Exists(target)) throw new FilException("Không tìm thấy: " + target);
                            return target;
                        });
                        OpenOnThisMachine(path);
                        Log.Info("Máy điều khiển mở " + path);
                        return "Đã mở " + FilPath.Leaf(path) + " trên máy kia";
                    }
                default:
                    throw new FilException("Thao tác tệp không được hỗ trợ");
            }
        }

        private bool IsOpenAllowed()
        {
            var check = OpenAllowed;
            if (check == null) return true;
            try { return check(); }
            catch (Exception ex)
            {
                Log.Error("Lỗi kiểm tra quyền mở tệp từ xa", ex);
                return false;
            }
        }

        private void OpenOnThisMachine(string path)
        {
            bool agent = RunAsUser != null;
            if (!agent)
            {
                try { agent = ServiceBridge.IsAgentProcess; }
                catch (Exception) { agent = DesktopSwitcher.Enabled; }
            }
            if (agent)
            {
                if (!ServiceBridge.LaunchAsUser(path, "", out string error))
                    throw new FilException(string.IsNullOrEmpty(error) ? "Không mở được tệp trên máy kia" : error);
                return;
            }
            string directory = FilPath.Parent(path);
            var info = new ProcessStartInfo(path) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(directory) && !FilFs.DirectoryExists(path)) info.WorkingDirectory = directory;
            using (Process.Start(info)) { }
        }

        private bool IsProtectedFolder(string path)
        {
            if (FilPath.IsRoot(path)) return true;
            foreach (var candidate in ProtectedFolders())
            {
                if (string.IsNullOrEmpty(candidate)) continue;
                if (string.Equals(FilPath.TrimTrailingSeparator(candidate), path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private IEnumerable<string> ProtectedFolders()
        {
            var folders = new List<string>();
            void Add(Func<string> get)
            {
                try
                {
                    string p = get();
                    if (!string.IsNullOrEmpty(p)) folders.Add(p);
                }
                catch (Exception) { }
            }
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.System));
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86));
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            Add(() => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            string profile = _userProfileDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                folders.Add(profile);
                Add(() => FilPath.Parent(FilPath.TrimTrailingSeparator(profile)));
            }
            return folders;
        }

        private void StartUpload(FileUploadMsg request)
        {
            if (!IsAllowed())
            {
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = DeniedText() }, SendPriority.High);
                return;
            }
            string refusal = CheckNewTransfer(request.TransferId);
            if (refusal == null && request.Size < 0) refusal = "Kích thước tệp không hợp lệ";
            if (refusal != null)
            {
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = refusal }, SendPriority.High);
                return;
            }
            FilWriteTarget target = null;
            bool skipped = false;
            string resolved = null;
            try
            {
                RunFs(() => target = FilWriteTarget.Open(ResolvePath(request.RemotePath), request.Conflict, request.Size, out skipped, out resolved));
                if (skipped)
                {
                    Send(new FileReadyMsg { TransferId = request.TransferId, Ok = true, Skipped = true, ResolvedPath = resolved ?? "", Size = request.Size, ModifiedUtcTicks = request.ModifiedUtcTicks }, SendPriority.High);
                    return;
                }
            }
            catch (Exception ex)
            {
                AbortTarget(target);
                string error = FilText.Describe(ex, request.RemotePath);
                Log.Warn("Từ chối nhận tệp " + request.RemotePath + ": " + error);
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = error }, SendPriority.High);
                return;
            }
            var transfer = new Transfer
            {
                Id = request.TransferId,
                IsUpload = true,
                Path = target.FinalPath,
                Size = request.Size,
                ModifiedUtcTicks = request.ModifiedUtcTicks,
                Target = target,
                LastActivityMs = Clock.NowMs
            };
            var ready = new FileReadyMsg { TransferId = request.TransferId, Ok = true, ResolvedPath = target.FinalPath, Size = request.Size, ModifiedUtcTicks = request.ModifiedUtcTicks };
            if (!TryRegister(transfer))
            {
                AbortTarget(target);
                if (!IsActive) Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = FilText.ServerStopped }, SendPriority.High);
                return;
            }
            Log.Info("Bắt đầu nhận tệp " + target.FinalPath + " (" + Fmt.Bytes(request.Size) + ")");
            Send(ready, SendPriority.High);
            if (request.Size == 0) CompleteUpload(transfer);
        }

        private string CheckNewTransfer(int transferId)
        {
            lock (_lock)
            {
                if (_cancelledIds.Contains(transferId)) return FilText.UserCancelled;
                if (_transfers.ContainsKey(transferId)) return "Mã truyền tệp bị trùng";
                if (_transfers.Count >= MaxConcurrentTransfers) return "Máy kia đang truyền quá nhiều tệp cùng lúc";
            }
            return null;
        }

        private void DrainUpload(Transfer transfer)
        {
            while (true)
            {
                FileChunkMsg chunk;
                bool overflow;
                lock (_lock)
                {
                    if (transfer.Closed || transfer.CancelRequested)
                    {
                        ClearChunks(transfer);
                        transfer.DrainScheduled = false;
                        return;
                    }
                    overflow = transfer.Overflow;
                    if (!overflow && transfer.Chunks.Count == 0)
                    {
                        transfer.DrainScheduled = false;
                        return;
                    }
                    chunk = overflow ? null : transfer.Chunks.Dequeue();
                    if (chunk != null)
                    {
                        long count = Math.Max(0, chunk.DataCount);
                        transfer.Buffered -= count;
                        _bufferedTotal -= count;
                        if (_bufferedTotal < 0) _bufferedTotal = 0;
                    }
                }
                if (overflow)
                {
                    Close(transfer, "Dữ liệu gửi đến vượt quá giới hạn cho phép", true);
                    return;
                }
                if (!IsAllowed())
                {
                    Close(transfer, DeniedText(), true);
                    return;
                }
                if (chunk.DataCount < 0 || chunk.Offset != transfer.Received || transfer.Received + chunk.DataCount > transfer.Size)
                {
                    Close(transfer, "Dữ liệu tệp nhận được không hợp lệ", true);
                    return;
                }
                try
                {
                    transfer.Target.Write(chunk.Data, chunk.DataOffset, chunk.DataCount);
                }
                catch (Exception ex)
                {
                    Close(transfer, FilText.Describe(ex, transfer.Path), true);
                    return;
                }
                transfer.Received += chunk.DataCount;
                transfer.LastActivityMs = Clock.NowMs;
                if (transfer.Received == transfer.Size || transfer.Received - transfer.LastAckSent >= AckIntervalBytes)
                {
                    transfer.LastAckSent = transfer.Received;
                    Send(new FileAckMsg { TransferId = transfer.Id, Received = transfer.Received }, SendPriority.High);
                }
                if (transfer.Received == transfer.Size)
                {
                    CompleteUpload(transfer);
                    return;
                }
            }
        }

        private void CompleteUpload(Transfer transfer)
        {
            lock (_lock)
            {
                transfer.Closed = true;
                if (_transfers.TryGetValue(transfer.Id, out var current) && current == transfer) _transfers.Remove(transfer.Id);
                ClearChunks(transfer);
                transfer.DrainScheduled = false;
            }
            try
            {
                RunFs(() => transfer.Target.Commit(transfer.ModifiedUtcTicks));
                Send(new FileDoneMsg { TransferId = transfer.Id, Ok = true }, SendPriority.High);
                Log.Info("Đã nhận xong tệp " + transfer.Path + " (" + Fmt.Bytes(transfer.Size) + ")");
            }
            catch (Exception ex)
            {
                string error = FilText.Describe(ex, transfer.Path);
                AbortTarget(transfer.Target);
                Send(new FileDoneMsg { TransferId = transfer.Id, Ok = false, Error = error }, SendPriority.High);
                Log.Warn("Không lưu được tệp " + transfer.Path + ": " + error);
            }
        }

        private void StartDownload(FileDownloadMsg request)
        {
            if (!IsAllowed())
            {
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = DeniedText() }, SendPriority.High);
                return;
            }
            string refusal = CheckNewTransfer(request.TransferId);
            if (refusal != null)
            {
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = refusal }, SendPriority.High);
                return;
            }
            string path = null;
            FileStream source = null;
            long size = 0;
            long modified = 0;
            try
            {
                RunFs(() =>
                {
                    path = ResolvePath(request.RemotePath);
                    string io = FilPath.Io(path);
                    if (Directory.Exists(io)) throw new FilException("Đây là thư mục, không phải tệp: " + path);
                    source = new FileStream(io, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                    size = source.Length;
                    modified = FilFs.SafeTicks(File.GetLastWriteTimeUtc(io));
                });
            }
            catch (Exception ex)
            {
                try { source?.Dispose(); }
                catch (Exception) { }
                string error = FilText.Describe(ex, request.RemotePath);
                Log.Warn("Từ chối gửi tệp " + request.RemotePath + ": " + error);
                Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = error }, SendPriority.High);
                return;
            }
            var transfer = new Transfer
            {
                Id = request.TransferId,
                IsUpload = false,
                Path = path,
                Size = size,
                ModifiedUtcTicks = modified,
                Source = source,
                LastActivityMs = Clock.NowMs
            };
            if (!TryRegister(transfer))
            {
                try { source.Dispose(); }
                catch (Exception) { }
                if (!IsActive) Send(new FileReadyMsg { TransferId = request.TransferId, Ok = false, Error = FilText.ServerStopped }, SendPriority.High);
                return;
            }
            Send(new FileReadyMsg { TransferId = request.TransferId, Ok = true, ResolvedPath = path, Size = size, ModifiedUtcTicks = modified }, SendPriority.High);
            Log.Info("Bắt đầu gửi tệp " + path + " (" + Fmt.Bytes(size) + ")");
            PumpDownload(transfer);
        }

        private void PumpDownload(Transfer transfer)
        {
            if (transfer.Closed || transfer.CancelRequested) return;
            if (!IsAllowed())
            {
                Close(transfer, DeniedText(), true);
                return;
            }
            var channel = _session.Channel;
            while (transfer.Sent < transfer.Size && transfer.Sent - transfer.Acked < WindowBytes)
            {
                if (transfer.CancelRequested || !channel.IsOpen) return;
                if (channel.QueuedBytes > MaxQueuedSendBytes)
                {
                    ArmPumpRetry();
                    return;
                }
                int want = (int)Math.Min(FileChunkMsg.ChunkSize, transfer.Size - transfer.Sent);
                int got;
                try
                {
                    got = FilWire.ReadFully(transfer.Source, _readBuffer, want);
                }
                catch (Exception ex)
                {
                    Close(transfer, FilText.Describe(ex, transfer.Path), true);
                    return;
                }
                if (got < want)
                {
                    Close(transfer, "Tệp nguồn đã bị thay đổi trong khi đang truyền", true);
                    return;
                }
                if (!FilWire.SendChunk(channel, transfer.Id, transfer.Sent, _readBuffer, got)) return;
                transfer.Sent += got;
                transfer.LastActivityMs = Clock.NowMs;
            }
            if (transfer.Sent >= transfer.Size)
            {
                lock (_lock)
                {
                    if (transfer.Closed) return;
                    transfer.Closed = true;
                    if (_transfers.TryGetValue(transfer.Id, out var current) && current == transfer) _transfers.Remove(transfer.Id);
                }
                try { transfer.Source.Dispose(); }
                catch (Exception) { }
                Send(new FileDoneMsg { TransferId = transfer.Id, Ok = true }, SendPriority.Low);
                Log.Info("Đã gửi xong tệp " + transfer.Path + " (" + Fmt.Bytes(transfer.Size) + ")");
            }
        }

        private void ArmPumpRetry()
        {
            if (Interlocked.Exchange(ref _pumpRetryArmed, 1) != 0) return;
            try { _pumpRetryTimer.Change(PumpRetryMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private void OnPumpRetryTimer()
        {
            try
            {
                if (!IsActive || !_io.Post(RetryPumps)) Interlocked.Exchange(ref _pumpRetryArmed, 0);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _pumpRetryArmed, 0);
                Log.Error("Lỗi tiếp tục gửi tệp", ex);
            }
        }

        private void RetryPumps()
        {
            Interlocked.Exchange(ref _pumpRetryArmed, 0);
            var downloads = new List<Transfer>();
            lock (_lock)
            {
                foreach (var transfer in _transfers.Values)
                {
                    if (!transfer.IsUpload && !transfer.Closed) downloads.Add(transfer);
                }
            }
            foreach (var transfer in downloads) PumpDownload(transfer);
        }

        private void Close(Transfer transfer, string reason, bool notifyViewer)
        {
            lock (_lock)
            {
                if (transfer.Closed) return;
                transfer.Closed = true;
                if (_transfers.TryGetValue(transfer.Id, out var current) && current == transfer) _transfers.Remove(transfer.Id);
                ClearChunks(transfer);
            }
            if (transfer.IsUpload)
            {
                AbortTarget(transfer.Target);
            }
            else
            {
                try { transfer.Source?.Dispose(); }
                catch (Exception) { }
            }
            if (notifyViewer) Send(new FileCancelMsg { TransferId = transfer.Id, Reason = reason ?? "" }, SendPriority.High);
            Log.Info("Dừng truyền tệp " + transfer.Path + ": " + reason);
        }

        private void AbortTarget(FilWriteTarget target)
        {
            if (target == null) return;
            string path = target.WritePath;
            string error;
            try { error = RunFs(target.Discard); }
            catch (Exception ex) { error = FilText.Describe(ex, path); }
            finally { target.Release(); }
            if (error != null) Log.Warn("Không xóa được tệp dở dang " + path + ": " + error);
        }

        private void CloseAll(bool notifyViewer)
        {
            List<Transfer> all;
            lock (_lock) all = new List<Transfer>(_transfers.Values);
            foreach (var transfer in all)
            {
                Close(transfer, notifyViewer ? FilText.ServerStopped : "Phiên làm việc đã kết thúc", notifyViewer);
            }
        }

        private void OnSweepTimer()
        {
            try
            {
                if (!IsActive) return;
                bool any;
                lock (_lock) any = _transfers.Count > 0;
                if (any) _io.Post(Sweep);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi kiểm tra truyền tệp", ex);
            }
        }

        private void Sweep()
        {
            long now = Clock.NowMs;
            List<Transfer> stale = null;
            lock (_lock)
            {
                foreach (var transfer in _transfers.Values)
                {
                    if (now - transfer.LastActivityMs > IdleTimeoutMs)
                    {
                        if (stale == null) stale = new List<Transfer>();
                        stale.Add(transfer);
                    }
                }
            }
            if (stale == null) return;
            foreach (var transfer in stale) Close(transfer, "Quá thời gian chờ dữ liệu", true);
        }
    }
}
