using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    public enum TransferStatus
    {
        Queued,
        Running,
        Completed,
        Failed,
        Cancelled,
        Skipped
    }

    public sealed class TransferItem
    {
        public int Id;
        public bool Upload;
        public string Name = "";
        public string LocalPath = "";
        public string RemotePath = "";
        public long Size;
        public long Done;
        public TransferStatus Status;
        public string Error;
        public double SpeedBps;
        public bool Retryable;

        public bool IsFinished => Status == TransferStatus.Completed || Status == TransferStatus.Failed || Status == TransferStatus.Cancelled || Status == TransferStatus.Skipped;
    }

    public sealed class FileTransferManager : IDisposable
    {
        private const int WindowBytes = 4 * 1024 * 1024;
        private const int AckIntervalBytes = 512 * 1024;
        private const int ReadyTimeoutMs = 30000;
        private const int StallTimeoutMs = 120000;
        private const int ListTimeoutMs = 30000;
        private const int RecursiveListTimeoutMs = 10 * 60 * 1000;
        private const int OperationTimeoutMs = 60000;
        private const int DeleteTimeoutMs = 10 * 60 * 1000;
        private const long MaxInboxBytes = 32L * 1024 * 1024;
        private const long MaxQueuedSendBytes = 16L * 1024 * 1024;
        private const int ProgressIntervalMs = 100;
        private const int SpeedSampleMs = 400;

        private readonly SessionBase _session;
        private readonly object _lock = new object();
        private readonly List<TransferItem> _items = new List<TransferItem>();
        private readonly LinkedList<Job> _queue = new LinkedList<Job>();
        private readonly Dictionary<int, Job> _jobs = new Dictionary<int, Job>();
        private readonly List<CancellationTokenSource> _batches = new List<CancellationTokenSource>();
        private readonly byte[] _buffer = new byte[FileChunkMsg.ChunkSize];
        private readonly FilWorker _planner = new FilWorker("FilTransferPlanner");
        private Thread _worker;
        private Active _active;
        private int _nextItemId;
        private int _nextTransferId;
        private int _planning;
        private int _version;
        private volatile byte _conflictMode = FileUploadMsg.ConflictRename;
        private volatile bool _disposed;
        private volatile string _endReason;

        private sealed class Job
        {
            public TransferItem Item;
            public LinkedListNode<Job> Node;
            public long LastRaiseMs;
            public volatile bool CancelRequested;
        }

        private sealed class Active
        {
            public readonly int TransferId;
            public readonly Job Job;
            public readonly long StartedMs;
            public long SampleMs;
            public long SampleBytes;
            public volatile bool Overflow;
            private readonly Queue<object> _inbox = new Queue<object>();
            private long _inboxBytes;
            private bool _closed;

            public Active(int transferId, Job job)
            {
                TransferId = transferId;
                Job = job;
                StartedMs = Clock.NowMs;
                SampleMs = StartedMs;
            }

            public void Post(object message, int bytes)
            {
                lock (_inbox)
                {
                    if (_closed) return;
                    _inbox.Enqueue(message);
                    _inboxBytes += bytes;
                    if (_inboxBytes > MaxInboxBytes) Overflow = true;
                    Monitor.PulseAll(_inbox);
                }
            }

            public void Wake()
            {
                lock (_inbox) Monitor.PulseAll(_inbox);
            }

            public object TryTake()
            {
                lock (_inbox) return _inbox.Count > 0 ? Dequeue() : null;
            }

            public object Take(int timeoutMs, Func<bool> stop)
            {
                long deadline = Clock.NowMs + Math.Max(0, timeoutMs);
                lock (_inbox)
                {
                    while (true)
                    {
                        if (stop()) return null;
                        if (_inbox.Count > 0) return Dequeue();
                        long left = deadline - Clock.NowMs;
                        if (left <= 0) return null;
                        Monitor.Wait(_inbox, (int)Math.Min(left, 1000));
                    }
                }
            }

            public void Close()
            {
                lock (_inbox)
                {
                    _closed = true;
                    _inbox.Clear();
                    _inboxBytes = 0;
                    Monitor.PulseAll(_inbox);
                }
            }

            private object Dequeue()
            {
                var message = _inbox.Dequeue();
                if (message is FileChunkMsg chunk) _inboxBytes -= chunk.DataCount;
                return message;
            }
        }

        public FileTransferManager(SessionBase session)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            var router = session.Router;
            router.On(MsgType.FileReady, OnFileReady);
            router.On(MsgType.FileChunk, OnFileChunk);
            router.On(MsgType.FileAck, OnFileAck);
            router.On(MsgType.FileDone, OnFileDone);
            router.On(MsgType.FileCancel, OnFileCancel);
            session.Ended += OnSessionEnded;
            if (session.IsEnded) OnSessionEnded(session.EndReason);
        }

        public SessionBase Session => _session;

        public byte ConflictMode
        {
            get => _conflictMode;
            set => _conflictMode = value <= FileUploadMsg.ConflictSkip ? value : FileUploadMsg.ConflictRename;
        }

        public IReadOnlyList<TransferItem> Items
        {
            get
            {
                lock (_lock) return _items.ToArray();
            }
        }

        public bool IsBusy
        {
            get
            {
                lock (_lock) return _planning > 0 || _queue.Count > 0 || _active != null;
            }
        }

        public bool IsConnected => !_disposed && _endReason == null && _session.Channel.IsOpen;

        public string DisconnectReason => _endReason;

        public int Version => Volatile.Read(ref _version);

        public event Action<TransferItem> ItemChanged;

        public event Action<string> Disconnected;

        public Task<FsListResultMsg> ListRemote(string path, bool recursive)
        {
            var request = new FsListMsg { Path = path ?? "", Recursive = recursive };
            return _session.Router.Request(request, FsListResultMsg.Read, recursive ? RecursiveListTimeoutMs : ListTimeoutMs);
        }

        public Task<ActionResultMsg> RemoteOp(byte op, string path, string path2)
        {
            var request = new FsOpMsg { Op = op, Path = path ?? "", Path2 = path2 ?? "" };
            return _session.Router.Request(request, ActionResultMsg.Read, op == FsOpMsg.OpDelete ? DeleteTimeoutMs : OperationTimeoutMs);
        }

        public void Upload(IEnumerable<string> localPaths, string remoteDir)
        {
            if (localPaths == null) return;
            var paths = new List<string>();
            foreach (var p in localPaths)
            {
                if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
            }
            if (paths.Count == 0) return;
            StartBatch(cancel => PlanUpload(paths, remoteDir, cancel), () =>
            {
                foreach (var p in paths) AddFailed(true, SafeLeaf(p), p, remoteDir, FilText.Disconnected);
            });
        }

        public void Download(IEnumerable<FsEntry> remoteEntries, string localDir)
        {
            if (remoteEntries == null) return;
            var entries = new List<FsEntry>();
            foreach (var e in remoteEntries)
            {
                if (e != null && !string.IsNullOrEmpty(e.FullPath)) entries.Add(e);
            }
            if (entries.Count == 0) return;
            StartBatch(cancel => PlanDownload(entries, localDir, cancel), () =>
            {
                foreach (var e in entries) AddFailed(false, e.Name, localDir, e.FullPath, FilText.Disconnected);
            });
        }

        public void Cancel(int id)
        {
            Job job;
            Active active = null;
            bool removedFromQueue = false;
            lock (_lock)
            {
                if (!_jobs.TryGetValue(id, out job)) return;
                job.CancelRequested = true;
                if (_active != null && _active.Job == job)
                {
                    active = _active;
                }
                else if (job.Item.Status == TransferStatus.Queued)
                {
                    if (job.Node != null && job.Node.List != null) _queue.Remove(job.Node);
                    _jobs.Remove(id);
                    job.Item.Status = TransferStatus.Cancelled;
                    job.Item.Error = null;
                    removedFromQueue = true;
                }
            }
            active?.Wake();
            if (removedFromQueue)
            {
                BumpVersion();
                Raise(job.Item);
            }
        }

        public void CancelAll()
        {
            var cancelled = new List<TransferItem>();
            Active active;
            lock (_lock)
            {
                foreach (var batch in _batches)
                {
                    try { batch.Cancel(); }
                    catch (Exception) { }
                }
                foreach (var job in _queue)
                {
                    job.CancelRequested = true;
                    job.Item.Status = TransferStatus.Cancelled;
                    job.Item.Error = null;
                    _jobs.Remove(job.Item.Id);
                    cancelled.Add(job.Item);
                }
                _queue.Clear();
                active = _active;
                if (active != null) active.Job.CancelRequested = true;
            }
            active?.Wake();
            BumpVersion();
            foreach (var item in cancelled) Raise(item);
        }

        public bool CanRetry(TransferItem item)
        {
            if (item == null || !item.Retryable) return false;
            if (item.Status != TransferStatus.Failed && item.Status != TransferStatus.Cancelled) return false;
            if (_disposed || _endReason != null) return false;
            lock (_lock) return !_jobs.ContainsKey(item.Id);
        }

        public bool Retry(int id)
        {
            TransferItem item = null;
            lock (_lock)
            {
                if (_disposed || _endReason != null || _jobs.ContainsKey(id)) return false;
                foreach (var candidate in _items)
                {
                    if (candidate.Id == id)
                    {
                        item = candidate;
                        break;
                    }
                }
                if (item == null || !item.Retryable) return false;
                if (item.Status != TransferStatus.Failed && item.Status != TransferStatus.Cancelled) return false;
                item.Status = TransferStatus.Queued;
                item.Error = null;
                item.Done = 0;
                item.SpeedBps = 0;
                var job = new Job { Item = item };
                job.Node = _queue.AddLast(job);
                _jobs[id] = job;
                EnsureWorker();
                Monitor.PulseAll(_lock);
            }
            BumpVersion();
            Raise(item);
            return true;
        }

        public void ClearFinished()
        {
            lock (_lock) _items.RemoveAll(i => i.IsFinished);
            BumpVersion();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelAll();
            Thread worker;
            lock (_lock)
            {
                worker = _worker;
                Monitor.PulseAll(_lock);
            }
            try { _session.Ended -= OnSessionEnded; }
            catch (Exception) { }
            if (worker != null && worker != Thread.CurrentThread)
            {
                try { worker.Join(3000); }
                catch (Exception) { }
            }
            _planner.Stop(null, 0);
        }

        private void StartBatch(Action<CancellationToken> plan, Action failAll)
        {
            if (_disposed) return;
            if (_endReason != null)
            {
                failAll();
                return;
            }
            var batch = new CancellationTokenSource();
            lock (_lock)
            {
                _batches.Add(batch);
                _planning++;
            }
            BumpVersion();
            bool posted = _planner.Post(() =>
            {
                try
                {
                    plan(batch.Token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi chuẩn bị danh sách truyền tệp", ex);
                }
                finally
                {
                    EndBatch(batch);
                }
            });
            if (!posted) EndBatch(batch);
        }

        private void EndBatch(CancellationTokenSource batch)
        {
            lock (_lock)
            {
                _batches.Remove(batch);
                if (_planning > 0) _planning--;
            }
            try { batch.Dispose(); }
            catch (Exception) { }
            BumpVersion();
        }

        private void PlanUpload(List<string> paths, string remoteDir, CancellationToken cancel)
        {
            string remoteRoot;
            try
            {
                remoteRoot = FilPath.Normalize(remoteDir);
            }
            catch (Exception)
            {
                foreach (var p in paths) AddFailed(true, SafeLeaf(p), p, remoteDir ?? "", "Thư mục đích trên máy kia không hợp lệ");
                return;
            }
            foreach (var rawPath in paths)
            {
                cancel.ThrowIfCancellationRequested();
                string local;
                try
                {
                    local = FilPath.Normalize(rawPath);
                }
                catch (Exception ex)
                {
                    AddFailed(true, SafeLeaf(rawPath), rawPath, remoteRoot, FilText.Describe(ex, rawPath));
                    continue;
                }
                string name = FilPath.Leaf(local);
                if (FilFs.FileExists(local))
                {
                    long size = 0;
                    try { size = new FileInfo(FilPath.Io(local)).Length; }
                    catch (Exception) { }
                    Enqueue(new List<TransferItem> { NewItem(true, name, local, FilPath.Join(remoteRoot, name), size) }, cancel);
                    continue;
                }
                if (!FilFs.DirectoryExists(local))
                {
                    AddFailed(true, name, local, remoteRoot, "Không tìm thấy: " + local);
                    continue;
                }
                if (FilPath.IsRoot(local))
                {
                    AddFailed(true, local, local, remoteRoot, "Không thể gửi cả ổ đĩa. Hãy mở ổ đĩa và chọn các thư mục, tệp cần gửi.");
                    continue;
                }
                string remoteFolder = FilPath.Join(remoteRoot, name);
                List<FsEntry> entries;
                string warning;
                try
                {
                    entries = FilFs.ListRecursive(local, int.MaxValue, long.MaxValue, cancel, out warning);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AddFailed(true, name, local, remoteFolder, FilText.Describe(ex, local));
                    continue;
                }
                var parentsWithChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in entries) parentsWithChildren.Add(FilPath.Parent(e.FullPath));
                var emptyRemoteFolders = new List<string>();
                if (!parentsWithChildren.Contains(local)) emptyRemoteFolders.Add(remoteFolder);
                var items = new List<TransferItem>();
                foreach (var e in entries)
                {
                    if (!FilPath.TryRelative(local, e.FullPath, out string relative)) continue;
                    string remotePath = FilPath.Join(remoteFolder, relative);
                    if (e.Kind == FsEntry.KindFile) items.Add(NewItem(true, FilPath.Join(name, relative), e.FullPath, remotePath, e.Size));
                    else if (!parentsWithChildren.Contains(e.FullPath)) emptyRemoteFolders.Add(remotePath);
                }
                foreach (var folder in emptyRemoteFolders)
                {
                    cancel.ThrowIfCancellationRequested();
                    string error = CreateRemoteFolder(folder, cancel);
                    if (error != null) AddFailed(true, FilPath.Leaf(folder), "", folder, "Không tạo được thư mục: " + error);
                }
                Enqueue(items, cancel);
                if (warning != null) AddFailed(true, name, local, remoteFolder, warning);
            }
        }

        private string CreateRemoteFolder(string remotePath, CancellationToken cancel)
        {
            try
            {
                var task = RemoteOp(FsOpMsg.OpMkDir, remotePath, "");
                if (!task.Wait(OperationTimeoutMs + 5000, cancel)) return FilText.NoResponse;
                return task.Result.Ok ? null : task.Result.Message;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return FilText.Remote(ex);
            }
        }

        private void PlanDownload(List<FsEntry> entries, string localDir, CancellationToken cancel)
        {
            string localRoot;
            try
            {
                localRoot = FilPath.Normalize(localDir);
                FilFs.EnsureDirectory(localRoot);
            }
            catch (Exception ex)
            {
                foreach (var e in entries) AddFailed(false, e.Name, localDir ?? "", e.FullPath, "Thư mục lưu không hợp lệ: " + FilText.Describe(ex, localDir));
                return;
            }
            foreach (var entry in entries)
            {
                cancel.ThrowIfCancellationRequested();
                string name = FilPath.IsValidName(entry.Name) ? entry.Name : FilPath.Leaf(entry.FullPath);
                if (entry.Kind == FsEntry.KindDrive)
                {
                    AddFailed(false, entry.Name, localRoot, entry.FullPath, "Không thể tải cả ổ đĩa. Hãy mở ổ đĩa và chọn các thư mục, tệp cần tải.");
                    continue;
                }
                if (!FilPath.IsValidName(name))
                {
                    AddFailed(false, entry.Name, localRoot, entry.FullPath, "Tên tệp không hợp lệ trên máy này: " + entry.Name);
                    continue;
                }
                string localTarget = FilPath.Join(localRoot, name);
                if (entry.Kind == FsEntry.KindFile)
                {
                    Enqueue(new List<TransferItem> { NewItem(false, name, localTarget, entry.FullPath, entry.Size) }, cancel);
                    continue;
                }
                FsListResultMsg listing;
                try
                {
                    var task = ListRemote(entry.FullPath, true);
                    if (!task.Wait(RecursiveListTimeoutMs + 5000, cancel)) throw new TimeoutException();
                    listing = task.Result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AddFailed(false, name, localTarget, entry.FullPath, FilText.Remote(ex));
                    continue;
                }
                var listed = listing.Entries ?? new List<FsEntry>();
                if (!string.IsNullOrEmpty(listing.Error) && listed.Count == 0)
                {
                    AddFailed(false, name, localTarget, entry.FullPath, listing.Error);
                    continue;
                }
                try
                {
                    FilFs.EnsureDirectory(localTarget);
                }
                catch (Exception ex)
                {
                    AddFailed(false, name, localTarget, entry.FullPath, FilText.Describe(ex, localTarget));
                    continue;
                }
                string remotePrefix = string.IsNullOrEmpty(listing.Path) ? entry.FullPath : listing.Path;
                var items = new List<TransferItem>();
                int invalid = 0;
                string folderError = null;
                foreach (var x in listed)
                {
                    if (!FilPath.TryRelative(remotePrefix, x.FullPath, out string relative))
                    {
                        invalid++;
                        continue;
                    }
                    string localPath;
                    try
                    {
                        localPath = FilPath.CombineRelative(localTarget, relative);
                    }
                    catch (Exception)
                    {
                        invalid++;
                        continue;
                    }
                    if (x.Kind == FsEntry.KindFile)
                    {
                        items.Add(NewItem(false, FilPath.Join(name, relative), localPath, x.FullPath, x.Size));
                    }
                    else
                    {
                        try { FilFs.EnsureDirectory(localPath); }
                        catch (Exception ex)
                        {
                            if (folderError == null) folderError = FilText.Describe(ex, localPath);
                        }
                    }
                }
                Enqueue(items, cancel);
                if (!string.IsNullOrEmpty(listing.Error)) AddFailed(false, name, localTarget, entry.FullPath, listing.Error);
                if (invalid > 0) AddFailed(false, name, localTarget, entry.FullPath, "Bỏ qua " + invalid + " mục có tên không hợp lệ trên máy này");
                if (folderError != null) AddFailed(false, name, localTarget, entry.FullPath, "Không tạo được thư mục: " + folderError);
            }
        }

        private TransferItem NewItem(bool upload, string name, string localPath, string remotePath, long size)
        {
            return new TransferItem
            {
                Id = Interlocked.Increment(ref _nextItemId),
                Upload = upload,
                Name = name ?? "",
                LocalPath = localPath ?? "",
                RemotePath = remotePath ?? "",
                Size = Math.Max(0, size),
                Status = TransferStatus.Queued,
                Retryable = true
            };
        }

        private void Enqueue(List<TransferItem> items, CancellationToken cancel)
        {
            if (items.Count == 0) return;
            bool cancelled = false;
            lock (_lock)
            {
                if (cancel.IsCancellationRequested || _disposed || _endReason != null)
                {
                    cancelled = true;
                }
                else
                {
                    foreach (var item in items)
                    {
                        var job = new Job { Item = item };
                        job.Node = _queue.AddLast(job);
                        _jobs[item.Id] = job;
                        _items.Add(item);
                    }
                    EnsureWorker();
                    Monitor.PulseAll(_lock);
                }
            }
            if (cancelled) return;
            BumpVersion();
            foreach (var item in items) Raise(item);
        }

        private void AddFailed(bool upload, string name, string localPath, string remotePath, string error)
        {
            var item = NewItem(upload, name, localPath, remotePath, 0);
            item.Retryable = false;
            item.Status = TransferStatus.Failed;
            item.Error = error;
            lock (_lock) _items.Add(item);
            BumpVersion();
            Raise(item);
        }

        private void EnsureWorker()
        {
            if (_worker != null) return;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "FilTransferWorker" };
            _worker.Start();
        }

        private void WorkerLoop()
        {
            FilNative.QuietCriticalErrors();
            while (true)
            {
                Job job;
                lock (_lock)
                {
                    while (!_disposed && _queue.Count == 0) Monitor.Wait(_lock);
                    if (_disposed) return;
                    job = _queue.First.Value;
                    _queue.RemoveFirst();
                    job.Node = null;
                    if (job.Item.Status != TransferStatus.Queued)
                    {
                        ForgetJob(job);
                        continue;
                    }
                }
                try
                {
                    RunJob(job);
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi luồng truyền tệp", ex);
                }
                finally
                {
                    lock (_lock) ForgetJob(job);
                }
            }
        }

        private void ForgetJob(Job job)
        {
            if (_jobs.TryGetValue(job.Item.Id, out var current) && current == job) _jobs.Remove(job.Item.Id);
        }

        private bool ShouldStop(Job job) => job.CancelRequested || _disposed || _endReason != null;

        private void RunJob(Job job)
        {
            var item = job.Item;
            if (_endReason != null)
            {
                Finish(job, TransferStatus.Failed, DisconnectedText());
                return;
            }
            if (job.CancelRequested)
            {
                Finish(job, TransferStatus.Cancelled, null);
                return;
            }
            var active = new Active(Interlocked.Increment(ref _nextTransferId), job);
            lock (_lock)
            {
                _active = active;
                item.Status = TransferStatus.Running;
                item.Error = null;
                item.Done = 0;
                item.SpeedBps = 0;
            }
            BumpVersion();
            Raise(item);
            try
            {
                if (item.Upload) RunUpload(active);
                else RunDownload(active);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi truyền tệp " + item.Name, ex);
                if (!item.IsFinished)
                {
                    SendCancel(active, "Máy điều khiển gặp lỗi khi truyền tệp");
                    Finish(job, TransferStatus.Failed, FilText.Describe(ex, item.LocalPath));
                }
            }
            finally
            {
                lock (_lock)
                {
                    if (_active == active) _active = null;
                }
                active.Close();
                if (!item.IsFinished) Finish(job, TransferStatus.Failed, "Truyền tệp bị gián đoạn");
            }
        }

        private void RunUpload(Active active)
        {
            var job = active.Job;
            var item = job.Item;
            FileStream source;
            long size;
            long modified;
            try
            {
                string io = FilPath.Io(item.LocalPath);
                source = new FileStream(io, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                size = source.Length;
                modified = FilFs.SafeTicks(File.GetLastWriteTimeUtc(io));
            }
            catch (Exception ex)
            {
                Finish(job, TransferStatus.Failed, FilText.Describe(ex, item.LocalPath));
                return;
            }
            using (source)
            {
                lock (_lock) item.Size = size;
                Send(new FileUploadMsg { TransferId = active.TransferId, RemotePath = item.RemotePath, Size = size, ModifiedUtcTicks = modified, Conflict = _conflictMode }, SendPriority.Normal);
                var ready = WaitReady(active);
                if (ready == null)
                {
                    Interrupted(active, FilText.NoResponse);
                    return;
                }
                if (!ready.Ok)
                {
                    Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(ready.Error) ? "Máy kia từ chối nhận tệp" : ready.Error);
                    return;
                }
                if (!string.IsNullOrEmpty(ready.ResolvedPath))
                {
                    lock (_lock) item.RemotePath = ready.ResolvedPath;
                }
                if (ready.Skipped)
                {
                    Finish(job, TransferStatus.Skipped, "Máy kia đã có tệp trùng tên");
                    return;
                }
                long sent = 0;
                long acked = 0;
                long lastActivityMs = Clock.NowMs;
                long lastBytesSent = _session.Channel.BytesSent;
                Func<bool> stop = () => ShouldStop(job);
                Func<bool> hardStop = () => _disposed || _endReason != null;
                while (true)
                {
                    bool canSend = sent < size && sent - acked < WindowBytes && _session.Channel.QueuedBytes <= MaxQueuedSendBytes;
                    bool committing = acked >= size;
                    object message = canSend ? active.TryTake() : active.Take(500, committing ? hardStop : stop);
                    if (message != null)
                    {
                        lastActivityMs = Clock.NowMs;
                        if (message is FileAckMsg ack)
                        {
                            long received = Math.Min(ack.Received, sent);
                            if (received > acked)
                            {
                                acked = received;
                                Progress(active, acked);
                            }
                            continue;
                        }
                        if (message is FileDoneMsg done)
                        {
                            if (done.Ok && sent == size) Complete(active, size);
                            else Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(done.Error) ? "Máy kia không lưu được tệp" : done.Error);
                            return;
                        }
                        if (message is FileCancelMsg remoteCancel)
                        {
                            Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(remoteCancel.Reason) ? "Máy kia đã dừng nhận tệp" : remoteCancel.Reason);
                            return;
                        }
                        continue;
                    }
                    if (committing ? hardStop() : stop())
                    {
                        Interrupted(active, null);
                        return;
                    }
                    if (canSend)
                    {
                        int want = (int)Math.Min(FileChunkMsg.ChunkSize, size - sent);
                        int got;
                        try
                        {
                            got = FilWire.ReadFully(source, _buffer, want);
                        }
                        catch (Exception ex)
                        {
                            SendCancel(active, "Máy gửi không đọc được tệp nguồn");
                            Finish(job, TransferStatus.Failed, FilText.Describe(ex, item.LocalPath));
                            return;
                        }
                        if (got < want)
                        {
                            SendCancel(active, "Tệp nguồn đã bị thay đổi");
                            Finish(job, TransferStatus.Failed, "Tệp nguồn đã bị thay đổi trong khi đang gửi");
                            return;
                        }
                        if (!FilWire.SendChunk(_session.Channel, active.TransferId, sent, _buffer, got))
                        {
                            Interrupted(active, FilText.Disconnected);
                            return;
                        }
                        sent += got;
                        continue;
                    }
                    long now = Clock.NowMs;
                    long bytesSent = _session.Channel.BytesSent;
                    if (bytesSent - lastBytesSent >= FileChunkMsg.ChunkSize)
                    {
                        lastBytesSent = bytesSent;
                        lastActivityMs = now;
                    }
                    if (now - lastActivityMs > StallTimeoutMs)
                    {
                        Interrupted(active, FilText.NoResponse);
                        return;
                    }
                    Progress(active, acked);
                }
            }
        }

        private void RunDownload(Active active)
        {
            var job = active.Job;
            var item = job.Item;
            FilWriteTarget target;
            try
            {
                target = FilWriteTarget.Open(item.LocalPath, _conflictMode, 0, out bool skipped, out string resolved);
                if (skipped)
                {
                    Finish(job, TransferStatus.Skipped, "Máy này đã có tệp trùng tên");
                    return;
                }
                lock (_lock) item.LocalPath = target.FinalPath;
            }
            catch (Exception ex)
            {
                Finish(job, TransferStatus.Failed, FilText.Describe(ex, item.LocalPath));
                return;
            }
            bool committed = false;
            try
            {
                Send(new FileDownloadMsg { TransferId = active.TransferId, RemotePath = item.RemotePath }, SendPriority.Normal);
                var ready = WaitReady(active);
                if (ready == null)
                {
                    Interrupted(active, FilText.NoResponse);
                    return;
                }
                if (!ready.Ok)
                {
                    Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(ready.Error) ? "Máy kia không gửi được tệp" : ready.Error);
                    return;
                }
                long size = ready.Size;
                if (size < 0)
                {
                    SendCancel(active, "Kích thước tệp không hợp lệ");
                    Finish(job, TransferStatus.Failed, "Máy kia gửi kích thước tệp không hợp lệ");
                    return;
                }
                lock (_lock) item.Size = size;
                try
                {
                    FilFs.EnsureSpace(FilPath.Parent(target.FinalPath), size);
                }
                catch (Exception ex)
                {
                    SendCancel(active, "Máy nhận không đủ dung lượng trống");
                    Finish(job, TransferStatus.Failed, FilText.Describe(ex, target.FinalPath));
                    return;
                }
                long received = 0;
                long lastAck = 0;
                long lastActivityMs = Clock.NowMs;
                while (true)
                {
                    if (active.Overflow)
                    {
                        SendCancel(active, "Dữ liệu gửi đến vượt quá giới hạn");
                        Finish(job, TransferStatus.Failed, "Máy kia gửi dữ liệu vượt quá giới hạn cho phép");
                        return;
                    }
                    object message = active.Take(500, () => ShouldStop(job));
                    if (message == null)
                    {
                        if (ShouldStop(job))
                        {
                            Interrupted(active, null);
                            return;
                        }
                        if (Clock.NowMs - lastActivityMs > StallTimeoutMs)
                        {
                            Interrupted(active, FilText.NoResponse);
                            return;
                        }
                        Progress(active, received);
                        continue;
                    }
                    lastActivityMs = Clock.NowMs;
                    if (message is FileChunkMsg chunk)
                    {
                        if (chunk.DataCount < 0 || chunk.Offset != received || received + chunk.DataCount > size)
                        {
                            SendCancel(active, "Dữ liệu tệp không hợp lệ");
                            Finish(job, TransferStatus.Failed, "Dữ liệu nhận được không hợp lệ");
                            return;
                        }
                        try
                        {
                            target.Write(chunk.Data, chunk.DataOffset, chunk.DataCount);
                        }
                        catch (Exception ex)
                        {
                            SendCancel(active, "Máy nhận không ghi được tệp");
                            Finish(job, TransferStatus.Failed, FilText.Describe(ex, target.FinalPath));
                            return;
                        }
                        received += chunk.DataCount;
                        if (received == size || received - lastAck >= AckIntervalBytes)
                        {
                            lastAck = received;
                            Send(new FileAckMsg { TransferId = active.TransferId, Received = received }, SendPriority.High);
                        }
                        Progress(active, received);
                        continue;
                    }
                    if (message is FileDoneMsg done)
                    {
                        if (!done.Ok)
                        {
                            Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(done.Error) ? "Máy kia không gửi được tệp" : done.Error);
                            return;
                        }
                        if (received != size)
                        {
                            Finish(job, TransferStatus.Failed, "Dữ liệu tải về không đầy đủ");
                            return;
                        }
                        target.Commit(ready.ModifiedUtcTicks);
                        committed = true;
                        Complete(active, size);
                        return;
                    }
                    if (message is FileCancelMsg remoteCancel)
                    {
                        Finish(job, TransferStatus.Failed, string.IsNullOrEmpty(remoteCancel.Reason) ? "Máy kia đã dừng gửi tệp" : remoteCancel.Reason);
                        return;
                    }
                }
            }
            finally
            {
                if (!committed) target.Abort();
            }
        }

        private FileReadyMsg WaitReady(Active active)
        {
            long deadline = Clock.NowMs + ReadyTimeoutMs;
            while (true)
            {
                long left = deadline - Clock.NowMs;
                if (left <= 0) return null;
                object message = active.Take((int)left, () => ShouldStop(active.Job));
                if (message == null) return null;
                if (message is FileReadyMsg ready) return ready;
                if (message is FileCancelMsg cancel)
                    return new FileReadyMsg { TransferId = active.TransferId, Ok = false, Error = string.IsNullOrEmpty(cancel.Reason) ? "Máy kia đã hủy" : cancel.Reason };
                if (message is FileDoneMsg done && !done.Ok)
                    return new FileReadyMsg { TransferId = active.TransferId, Ok = false, Error = string.IsNullOrEmpty(done.Error) ? "Máy kia báo lỗi" : done.Error };
            }
        }

        private void Interrupted(Active active, string failureText)
        {
            var job = active.Job;
            if (_endReason != null)
            {
                Finish(job, TransferStatus.Failed, DisconnectedText());
                return;
            }
            if (job.CancelRequested || _disposed)
            {
                SendCancel(active, FilText.UserCancelled);
                Finish(job, TransferStatus.Cancelled, null);
                return;
            }
            string text = failureText ?? FilText.NoResponse;
            SendCancel(active, text);
            Finish(job, TransferStatus.Failed, text);
        }

        private string DisconnectedText()
        {
            string reason = _endReason;
            return string.IsNullOrEmpty(reason) ? FilText.Disconnected : FilText.Disconnected + " (" + reason + ")";
        }

        private void Progress(Active active, long done)
        {
            var job = active.Job;
            var item = job.Item;
            long now = Clock.NowMs;
            item.Done = done;
            long elapsed = now - active.SampleMs;
            if (elapsed >= SpeedSampleMs)
            {
                double instant = (done - active.SampleBytes) * 1000.0 / elapsed;
                item.SpeedBps = item.SpeedBps <= 0 ? instant : item.SpeedBps * 0.7 + instant * 0.3;
                active.SampleMs = now;
                active.SampleBytes = done;
            }
            else if (item.SpeedBps <= 0 && done > 0 && now - active.StartedMs >= 150)
            {
                item.SpeedBps = done * 1000.0 / (now - active.StartedMs);
            }
            if (now - job.LastRaiseMs >= ProgressIntervalMs)
            {
                job.LastRaiseMs = now;
                BumpVersion();
                Raise(item);
            }
        }

        private void Complete(Active active, long size)
        {
            var item = active.Job.Item;
            double seconds = (Clock.NowMs - active.StartedMs) / 1000.0;
            item.SpeedBps = seconds > 0.05 ? size / seconds : 0;
            Finish(active.Job, TransferStatus.Completed, null);
        }

        private void Finish(Job job, TransferStatus status, string error)
        {
            var item = job.Item;
            lock (_lock)
            {
                item.Status = status;
                item.Error = error;
                if (status == TransferStatus.Completed) item.Done = item.Size;
                else item.SpeedBps = 0;
            }
            BumpVersion();
            Raise(item);
            if (status == TransferStatus.Failed) Log.Warn("Truyền tệp thất bại: " + item.Name + " — " + error);
        }

        private void SendCancel(Active active, string reason)
        {
            Send(new FileCancelMsg { TransferId = active.TransferId, Reason = reason ?? "" }, SendPriority.High);
        }

        private void Send(IMessage message, SendPriority priority)
        {
            try
            {
                if (_session.Channel.IsOpen) _session.Router.Send(message, priority);
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được yêu cầu truyền tệp: " + ex.Message);
            }
        }

        private void BumpVersion() => Interlocked.Increment(ref _version);

        private void Raise(TransferItem item)
        {
            var handler = ItemChanged;
            if (handler == null) return;
            try
            {
                handler(item);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý sự kiện truyền tệp", ex);
            }
        }

        private void OnFileReady(PacketReader reader)
        {
            var message = FileReadyMsg.Read(reader);
            if (!Deliver(message.TransferId, message, 0) && message.Ok && !message.Skipped)
                Send(new FileCancelMsg { TransferId = message.TransferId, Reason = FilText.UserCancelled }, SendPriority.High);
        }

        private void OnFileChunk(PacketReader reader)
        {
            var message = FileChunkMsg.Read(reader);
            Deliver(message.TransferId, message, message.DataCount);
        }

        private void OnFileAck(PacketReader reader)
        {
            var message = FileAckMsg.Read(reader);
            Deliver(message.TransferId, message, 0);
        }

        private void OnFileDone(PacketReader reader)
        {
            var message = FileDoneMsg.Read(reader);
            Deliver(message.TransferId, message, 0);
        }

        private void OnFileCancel(PacketReader reader)
        {
            var message = FileCancelMsg.Read(reader);
            Deliver(message.TransferId, message, 0);
        }

        private bool Deliver(int transferId, object message, int bytes)
        {
            if (_disposed) return false;
            Active active;
            lock (_lock) active = _active;
            if (active == null || active.TransferId != transferId) return false;
            active.Post(message, bytes);
            return true;
        }

        private void OnSessionEnded(string reason)
        {
            if (_endReason != null) return;
            _endReason = string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason;
            var failed = new List<TransferItem>();
            Active active;
            string text = DisconnectedText();
            lock (_lock)
            {
                foreach (var batch in _batches)
                {
                    try { batch.Cancel(); }
                    catch (Exception) { }
                }
                foreach (var job in _queue)
                {
                    job.Item.Status = TransferStatus.Failed;
                    job.Item.Error = text;
                    _jobs.Remove(job.Item.Id);
                    failed.Add(job.Item);
                }
                _queue.Clear();
                active = _active;
                Monitor.PulseAll(_lock);
            }
            active?.Wake();
            BumpVersion();
            foreach (var item in failed) Raise(item);
            try
            {
                Disconnected?.Invoke(_endReason);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý mất kết nối truyền tệp", ex);
            }
        }

        private static string SafeLeaf(string path)
        {
            try { return FilPath.Leaf(path ?? ""); }
            catch (Exception) { return path ?? ""; }
        }
    }
}
