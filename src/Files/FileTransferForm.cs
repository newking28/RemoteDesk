using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed class FileTransferForm : Form
    {
        private const string GlyphOpenFolder = "";
        private const int LayoutSideBySide = 0;
        private const int LayoutStacked = 1;
        private const int LayoutTabs = 2;
        private readonly FileTransferManager _manager;
        private readonly string _baseTitle;
        private readonly string _localStart;
        private readonly FilIcons _icons;
        private readonly ToolTip _tips;
        private readonly FilPane _local;
        private readonly FilPane _remote;
        private readonly FilSplitter _splitter;
        private readonly FilTransferPanel _transfers;
        private readonly FlatButton _localTab;
        private readonly FlatButton _remoteTab;
        private readonly ContextMenuStrip _conflictMenu;
        private readonly ContextMenuStrip _transferMenu;
        private readonly Timer _timer;
        private readonly HashSet<int> _seenCompleted = new HashSet<int>();
        private TransferItem[] _snapshot = new TransferItem[0];
        private ViewerSession _viewer;
        private bool _permissionsReadable;
        private uint _permissions = uint.MaxValue;
        private int _lastVersion = int.MinValue;
        private bool _started;
        private bool _connected = true;
        private bool _firstSnapshot = true;
        private bool _wasBusy;
        private string _pendingRemotePath;
        private int _transferHeight;
        private int _dragStartHeight;
        private int _layoutMode = -1;
        private bool _remoteTabActive;
        private long _localDirtySince;
        private long _remoteDirtySince;
        private int _followId = -1;

        public FileTransferForm(FileTransferManager manager, string title, string localStartDir)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _baseTitle = string.IsNullOrWhiteSpace(title) ? "Truyền file" : title.Trim();
            _localStart = string.IsNullOrWhiteSpace(localStartDir) ? null : localStartDir.Trim();
            Theme.ApplyForm(this);
            Text = _baseTitle;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle area;
            try { area = Screen.FromPoint(Cursor.Position).WorkingArea; }
            catch (Exception) { area = new Rectangle(0, 0, 1280, 800); }
            Size = new Size(Math.Max(320, Math.Min(Theme.S(1200), area.Width - Theme.S(24))), Math.Max(320, Math.Min(Theme.S(820), area.Height - Theme.S(24))));
            MinimumSize = new Size(Math.Min(Theme.S(640), area.Width), Math.Min(Theme.S(560), area.Height));

            _tips = new ToolTip { AutomaticDelay = 400, AutoPopDelay = 8000 };
            _icons = new FilIcons(Theme.S(40));
            string remoteName = ResolveRemoteName();
            _local = new FilPane(new FilLocalSource(), _icons, _tips, "Máy này", Environment.MachineName);
            _remote = new FilPane(new FilRemoteSource(manager), _icons, _tips, "Máy kia", remoteName ?? "");
            _splitter = new FilSplitter();
            _transfers = new FilTransferPanel(_tips);
            _localTab = new FlatButton { Kind = FlatKind.Secondary, Text = "Máy này", Glyph = Glyphs.Computer, Font = Theme.Medium, Radius = 8, Visible = false };
            _remoteTab = new FlatButton { Kind = FlatKind.Secondary, Text = "Máy kia", Glyph = Glyphs.Network, Font = Theme.Medium, Radius = 8, Visible = false };
            _conflictMenu = Theme.CreateMenu();
            _transferMenu = Theme.CreateMenu();
            _timer = new Timer { Interval = 150 };

            _local.ActionRequested += pane => SendSelected();
            _remote.ActionRequested += pane => DownloadSelected();
            _remote.FilesDropped += (files, target) => UploadPaths(files, target);
            _local.EntriesDropped += (entries, target) => DownloadEntries(entries, target);
            _localTab.Click += (s, e) => SelectTab(false);
            _remoteTab.Click += (s, e) => SelectTab(true);
            _splitter.DragStarted += () => _dragStartHeight = _transfers.Height;
            _splitter.Dragging += delta =>
            {
                _transferHeight = Math.Max(Theme.S(130), _dragStartHeight - delta);
                PerformLayout();
            };
            _transfers.List.ButtonGlyph = TransferButtonGlyph;
            _transfers.List.ButtonClicked += OnTransferButton;
            _transfers.List.ItemActivated += OnTransferActivated;
            _transfers.List.MenuRequested += ShowTransferMenu;
            _transfers.List.SelectionChanged += UpdateTransferButtons;
            _transfers.List.EmptyText = "Chưa có tệp nào. Chọn tệp ở ô Máy này rồi bấm \"Gửi sang máy kia\", chọn tệp ở ô Máy kia rồi bấm \"Tải về máy này\", hoặc kéo thả tệp từ Explorer vào ô Máy kia.";
            _transfers.CancelButton.Click += (s, e) => CancelSelectedTransfer();
            _transfers.CancelAllButton.Click += (s, e) => CancelAll(true);
            _transfers.ClearButton.Click += (s, e) => _manager.ClearFinished();
            _transfers.ConflictButton.DropDownMenu = _conflictMenu;
            _conflictMenu.Opening += (s, e) => BuildConflictMenu();
            _transfers.SetConflictLabel("Khi trùng tên: " + ConflictName(_manager.ConflictMode));
            _timer.Tick += OnTick;

            Controls.Add(_local);
            Controls.Add(_remote);
            Controls.Add(_localTab);
            Controls.Add(_remoteTab);
            Controls.Add(_splitter);
            Controls.Add(_transfers);
            UpdateTransferButtons();
        }

        public void NavigateRemote(string path)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(NavigateRemote), path); }
                catch (InvalidOperationException) { }
                return;
            }
            if (!_started)
            {
                _pendingRemotePath = path ?? "";
                return;
            }
            _remote.Navigate(path ?? "");
            if (_layoutMode == LayoutTabs) SelectTab(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_started) return;
            _started = true;
            InitPermissions();
            ApplyConnection(_manager.IsConnected);
            _local.Navigate(ResolveLocalStart());
            string remote = _pendingRemotePath ?? "";
            _pendingRemotePath = null;
            _remote.Navigate(remote);
            _timer.Start();
            OnTick(this, EventArgs.Empty);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _local.FocusList();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!e.Cancel && _manager.IsBusy)
            {
                if (e.CloseReason == CloseReason.UserClosing && _manager.IsConnected)
                {
                    int pending = PendingCount();
                    string message = pending > 0
                        ? "Vẫn còn " + pending + " tệp đang truyền hoặc đang chờ. Đóng cửa sổ sẽ hủy các tệp này.\nBạn có chắc muốn đóng?"
                        : "Đang chuẩn bị danh sách tệp để truyền. Đóng cửa sổ sẽ hủy việc truyền.\nBạn có chắc muốn đóng?";
                    if (!FilDialog.Confirm(this, "Đóng cửa sổ truyền file", message, "Hủy truyền và đóng", true)) e.Cancel = true;
                }
                if (!e.Cancel) _manager.CancelAll();
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Stop();
                _timer?.Dispose();
                if (_transfers != null) _transfers.ConflictButton.DropDownMenu = null;
                _conflictMenu?.Dispose();
                _transferMenu?.Dispose();
                _tips?.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) _icons?.Dispose();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_transfers == null || _local == null) return;
            int pad = Theme.S(12);
            var client = ClientRectangle;
            int width = client.Width - 2 * pad;
            int height = client.Height - 2 * pad;
            if (width <= 0 || height <= 0) return;
            int splitterHeight = Theme.S(12);
            int minTransfer = Theme.S(130);
            if (_transferHeight <= 0) _transferHeight = Math.Max(Theme.S(210), height * 28 / 100);
            int mode = width >= Theme.S(880) ? LayoutSideBySide : height - splitterHeight - Theme.S(160) >= Theme.S(860) ? LayoutStacked : LayoutTabs;
            int minPanes = mode == LayoutStacked ? Theme.S(860) : mode == LayoutTabs ? Theme.S(390) : Theme.S(340);
            int maxTransfer = Math.Max(minTransfer, height - splitterHeight - minPanes);
            int transferHeight = Math.Max(minTransfer, Math.Min(_transferHeight, maxTransfer));
            int panesHeight = Math.Max(1, height - splitterHeight - transferHeight);
            LayoutPanes(mode, new Rectangle(pad, pad, width, panesHeight));
            _splitter.SetBounds(pad, pad + panesHeight, width, splitterHeight);
            _transfers.SetBounds(pad, pad + panesHeight + splitterHeight, width, Math.Max(1, transferHeight));
        }

        private void LayoutPanes(int mode, Rectangle area)
        {
            int gap = Theme.S(12);
            if (mode != _layoutMode)
            {
                _layoutMode = mode;
                _local.SetActionText(mode == LayoutStacked ? "Gửi sang máy kia ↓" : "Gửi sang máy kia →");
                _remote.SetActionText(mode == LayoutStacked ? "↑ Tải về máy này" : "← Tải về máy này");
                _localTab.Visible = mode == LayoutTabs;
                _remoteTab.Visible = mode == LayoutTabs;
                _local.HideTitleWhenTight = mode == LayoutTabs;
                _remote.HideTitleWhenTight = mode == LayoutTabs;
                ApplyTabVisibility();
            }
            switch (mode)
            {
                case LayoutSideBySide:
                    {
                        int half = (area.Width - gap) / 2;
                        _local.SetBounds(area.X, area.Y, half, area.Height);
                        _remote.SetBounds(area.X + half + gap, area.Y, area.Width - half - gap, area.Height);
                        break;
                    }
                case LayoutStacked:
                    {
                        int top = (area.Height - gap) / 2;
                        _local.SetBounds(area.X, area.Y, area.Width, top);
                        _remote.SetBounds(area.X, area.Y + top + gap, area.Width, area.Height - top - gap);
                        break;
                    }
                default:
                    {
                        int tabHeight = Theme.S(44);
                        int tabGap = Theme.S(8);
                        int tabWidth = (area.Width - tabGap) / 2;
                        _localTab.SetBounds(area.X, area.Y, tabWidth, tabHeight);
                        _remoteTab.SetBounds(area.X + tabWidth + tabGap, area.Y, area.Width - tabWidth - tabGap, tabHeight);
                        var paneBounds = new Rectangle(area.X, area.Y + tabHeight + tabGap, area.Width, Math.Max(1, area.Height - tabHeight - tabGap));
                        _local.Bounds = paneBounds;
                        _remote.Bounds = paneBounds;
                        break;
                    }
            }
        }

        private void SelectTab(bool remote)
        {
            _remoteTabActive = remote;
            ApplyTabVisibility();
            (remote ? _remote : _local).FocusList();
        }

        private void ApplyTabVisibility()
        {
            bool tabs = _layoutMode == LayoutTabs;
            _local.Visible = !tabs || !_remoteTabActive;
            _remote.Visible = !tabs || _remoteTabActive;
            _localTab.Checked = !_remoteTabActive;
            _remoteTab.Checked = _remoteTabActive;
        }

        private string ResolveRemoteName()
        {
            try
            {
                _viewer = _manager.Session as ViewerSession;
                var info = _viewer?.Info;
                if (info == null) return null;
                string name = string.IsNullOrWhiteSpace(info.HostName) ? null : info.HostName.Trim();
                string id = string.IsNullOrWhiteSpace(info.HostId) ? null : IdGen.FormatId(info.HostId);
                if (name != null && id != null) return name + " (" + id + ")";
                return name ?? id;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void InitPermissions()
        {
            _permissionsReadable = false;
            if (_viewer == null) return;
            try
            {
                _permissions = _viewer.Permissions;
                _permissionsReadable = true;
            }
            catch (Exception)
            {
                _permissionsReadable = false;
            }
        }

        private void PollPermissions()
        {
            if (!_permissionsReadable) return;
            uint value;
            try { value = _viewer.Permissions; }
            catch (Exception)
            {
                _permissionsReadable = false;
                return;
            }
            if (value == _permissions) return;
            _permissions = value;
            ApplyPermissionBanner();
        }

        private void ApplyPermissionBanner()
        {
            if (!_connected) return;
            bool allowed = !_permissionsReadable || (_permissions & Perm.FileTransfer) != 0;
            _remote.SetPersistentBanner(allowed ? null : "Máy kia đang tắt quyền truyền file. Hãy nhờ người dùng máy kia bật lại quyền này.", false);
        }

        private string ResolveLocalStart()
        {
            if (_localStart == null) return "";
            try
            {
                string path = FilPath.Normalize(FilLocalSource.Expand(_localStart));
                return FilFs.DirectoryExists(path) ? path : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private string DefaultDownloadFolder()
        {
            if (_localStart != null) return FilLocalSource.Expand(_localStart);
            try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
            catch (Exception) { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        private void ApplyConnection(bool connected)
        {
            _connected = connected;
            string reason = _manager.DisconnectReason;
            _remote.SetAvailable(connected, connected ? null : "Mất kết nối với máy kia" + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")") + ". Không thể duyệt hoặc truyền tệp nữa.");
            _local.ActionAllowed = connected;
            _remote.ActionAllowed = connected;
            if (connected) ApplyPermissionBanner();
            _transfers.List.Invalidate();
            UpdateTransferButtons();
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            bool connected = _manager.IsConnected;
            if (connected != _connected) ApplyConnection(connected);
            PollPermissions();
            int version = _manager.Version;
            if (version != _lastVersion)
            {
                _lastVersion = version;
                var items = _manager.Items;
                var array = items as TransferItem[];
                if (array == null)
                {
                    array = new TransferItem[items.Count];
                    for (int i = 0; i < array.Length; i++) array[i] = items[i];
                }
                _snapshot = array;
                _transfers.List.SetItems(array);
                TrackCompleted(array);
                UpdateSummary(array);
                UpdateTransferButtons();
            }
            FollowRunning();
            RefreshDirtyPanes();
        }

        private void TrackCompleted(TransferItem[] items)
        {
            if (_firstSnapshot)
            {
                _firstSnapshot = false;
                foreach (var item in items)
                {
                    if (item.Status == TransferStatus.Completed) _seenCompleted.Add(item.Id);
                }
                return;
            }
            long now = Clock.NowMs;
            foreach (var item in items)
            {
                if (item.Status != TransferStatus.Completed || !_seenCompleted.Add(item.Id)) continue;
                if (item.Upload)
                {
                    if (_remoteDirtySince == 0 && _remote.IsShowing(FilPath.Parent(item.RemotePath))) _remoteDirtySince = now;
                }
                else
                {
                    if (_localDirtySince == 0 && _local.IsShowing(FilPath.Parent(item.LocalPath))) _localDirtySince = now;
                }
            }
            if (_seenCompleted.Count > items.Length * 2 + 1024)
            {
                var alive = new HashSet<int>();
                foreach (var item in items) alive.Add(item.Id);
                _seenCompleted.IntersectWith(alive);
            }
        }

        private void RefreshDirtyPanes()
        {
            long now = Clock.NowMs;
            bool busy = _manager.IsBusy;
            if (busy != _wasBusy)
            {
                _wasBusy = busy;
                if (!busy)
                {
                    if (_remoteDirtySince == 0 && !_remote.IsRootView) _remoteDirtySince = now;
                    if (_localDirtySince == 0 && !_local.IsRootView) _localDirtySince = now;
                }
            }
            long delay = busy ? 2000 : 250;
            if (_remoteDirtySince != 0 && now - _remoteDirtySince >= delay && _remote.IsReady)
            {
                _remoteDirtySince = 0;
                if (_remote.IsAvailable) _remote.RefreshList();
            }
            if (_localDirtySince != 0 && now - _localDirtySince >= delay && _local.IsReady)
            {
                _localDirtySince = 0;
                _local.RefreshList();
            }
        }

        private void FollowRunning()
        {
            TransferItem running = null;
            foreach (var item in _snapshot)
            {
                if (item.Status == TransferStatus.Running)
                {
                    running = item;
                    break;
                }
            }
            if (running == null)
            {
                _followId = -1;
                return;
            }
            if (running.Id == _followId) return;
            if (Clock.NowMs - _transfers.List.LastUserScrollMs < 5000) return;
            _followId = running.Id;
            _transfers.List.EnsureVisible(running.Id);
        }

        private int PendingCount()
        {
            int count = 0;
            foreach (var item in _manager.Items)
            {
                if (!item.IsFinished) count++;
            }
            return count;
        }

        private void UpdateSummary(TransferItem[] items)
        {
            int completed = 0, failed = 0, cancelled = 0, skipped = 0, waiting = 0;
            long remaining = 0;
            TransferItem running = null;
            foreach (var item in items)
            {
                switch (item.Status)
                {
                    case TransferStatus.Completed: completed++; break;
                    case TransferStatus.Failed: failed++; break;
                    case TransferStatus.Cancelled: cancelled++; break;
                    case TransferStatus.Skipped: skipped++; break;
                    case TransferStatus.Running:
                        running = item;
                        remaining += Math.Max(0, item.Size - item.Done);
                        break;
                    default:
                        waiting++;
                        remaining += Math.Max(0, item.Size);
                        break;
                }
            }
            string text;
            if (running != null || waiting > 0)
            {
                int left = waiting + (running != null ? 1 : 0);
                text = "Còn " + left + " tệp" + (remaining > 0 ? " (" + Fmt.Bytes(remaining) + ")" : "");
                double speed = running != null ? running.SpeedBps : 0;
                if (speed > 1)
                {
                    text += " · " + Fmt.Speed(speed);
                    double seconds = remaining / speed;
                    if (remaining > 0 && seconds < 360000) text += " · khoảng " + Fmt.Duration(TimeSpan.FromSeconds(Math.Ceiling(seconds)));
                }
            }
            else if (_manager.IsBusy)
            {
                text = "Đang chuẩn bị danh sách tệp…";
            }
            else if (items.Length == 0)
            {
                text = "";
            }
            else
            {
                var parts = new List<string>();
                if (completed > 0) parts.Add(completed + " hoàn tất");
                if (failed > 0) parts.Add(failed + " lỗi");
                if (cancelled > 0) parts.Add(cancelled + " đã hủy");
                if (skipped > 0) parts.Add(skipped + " bỏ qua");
                text = "Đã xong: " + string.Join(" · ", parts);
            }
            _transfers.SetSummary(text);
            string title = running != null && running.Size > 0 ? FilTransferList.Percent(running) + "% · " + _baseTitle : _baseTitle;
            if (Text != title) Text = title;
        }

        private void UpdateTransferButtons()
        {
            var selected = _transfers.List.SelectedItem;
            _transfers.CancelButton.Enabled = selected != null && !selected.IsFinished;
            _transfers.CancelAllButton.Enabled = _manager.IsBusy;
            bool anyFinished = false;
            foreach (var item in _snapshot)
            {
                if (item.IsFinished)
                {
                    anyFinished = true;
                    break;
                }
            }
            _transfers.ClearButton.Enabled = anyFinished;
        }

        private bool CheckConnected(string title)
        {
            if (_manager.IsConnected) return true;
            FilDialog.Info(this, title, "Đã mất kết nối với máy kia nên không thể truyền tệp.", true);
            return false;
        }

        private void SendSelected()
        {
            var entries = _local.SelectedEntries();
            var paths = new List<string>();
            bool drive = false;
            foreach (var entry in entries)
            {
                if (entry.Kind == FsEntry.KindDrive)
                {
                    drive = true;
                    continue;
                }
                paths.Add(entry.FullPath);
            }
            if (paths.Count == 0)
            {
                FilDialog.Info(this, "Gửi tệp", drive ? "Không thể gửi cả ổ đĩa. Hãy mở ổ đĩa rồi chọn các thư mục, tệp cần gửi." : "Hãy chọn tệp hoặc thư mục ở ô Máy này.", false);
                return;
            }
            UploadPaths(paths, _remote.IsRootView ? null : _remote.CurrentPath);
        }

        private void UploadPaths(IList<string> paths, string target)
        {
            if (paths == null || paths.Count == 0) return;
            if (!CheckConnected("Gửi tệp")) return;
            if (string.IsNullOrEmpty(target))
            {
                FilDialog.Info(this, "Gửi tệp", "Hãy mở thư mục đích ở ô Máy kia (ví dụ Desktop hoặc một ổ đĩa) trước khi gửi.", false);
                if (_layoutMode == LayoutTabs) SelectTab(true);
                return;
            }
            _manager.Upload(paths, target);
            _transfers.List.Focus();
        }

        private void DownloadSelected()
        {
            var entries = _remote.SelectedEntries();
            var list = new List<FsEntry>();
            bool drive = false;
            foreach (var entry in entries)
            {
                if (entry.Kind == FsEntry.KindDrive)
                {
                    drive = true;
                    continue;
                }
                list.Add(entry);
            }
            if (list.Count == 0)
            {
                FilDialog.Info(this, "Tải tệp", drive ? "Không thể tải cả ổ đĩa. Hãy mở ổ đĩa rồi chọn các thư mục, tệp cần tải." : "Hãy chọn tệp hoặc thư mục ở ô Máy kia.", false);
                return;
            }
            DownloadEntries(list, _local.IsRootView ? DefaultDownloadFolder() : _local.CurrentPath);
        }

        private void DownloadEntries(List<FsEntry> entries, string target)
        {
            if (entries == null || entries.Count == 0) return;
            if (!CheckConnected("Tải tệp")) return;
            if (string.IsNullOrEmpty(target)) target = DefaultDownloadFolder();
            _manager.Download(entries, target);
            _transfers.List.Focus();
        }

        private string TransferButtonGlyph(TransferItem item)
        {
            switch (item.Status)
            {
                case TransferStatus.Queued:
                case TransferStatus.Running:
                    return Glyphs.Close;
                case TransferStatus.Completed:
                case TransferStatus.Skipped:
                    return item.Upload && !_connected ? null : GlyphOpenFolder;
                case TransferStatus.Cancelled:
                    return _manager.CanRetry(item) ? Glyphs.Refresh : null;
                case TransferStatus.Failed:
                    return _manager.CanRetry(item) ? Glyphs.Refresh : Glyphs.Info;
                default:
                    return null;
            }
        }

        private void OnTransferButton(TransferItem item)
        {
            if (item == null) return;
            switch (item.Status)
            {
                case TransferStatus.Queued:
                case TransferStatus.Running:
                    _manager.Cancel(item.Id);
                    break;
                case TransferStatus.Completed:
                case TransferStatus.Skipped:
                    ShowItemLocation(item);
                    break;
                case TransferStatus.Failed:
                case TransferStatus.Cancelled:
                    if (_manager.CanRetry(item)) _manager.Retry(item.Id);
                    else if (item.Status == TransferStatus.Failed) ShowError(item);
                    break;
            }
        }

        private void OnTransferActivated(TransferItem item)
        {
            if (item == null) return;
            if (item.Status == TransferStatus.Completed || item.Status == TransferStatus.Skipped) ShowItemLocation(item);
            else if (item.Status == TransferStatus.Failed) ShowError(item);
        }

        private void CancelSelectedTransfer()
        {
            var item = _transfers.List.SelectedItem;
            if (item != null && !item.IsFinished) _manager.Cancel(item.Id);
        }

        private void CancelAll(bool confirm)
        {
            if (!_manager.IsBusy) return;
            int pending = PendingCount();
            if (confirm && pending > 1 && !FilDialog.Confirm(this, "Hủy tất cả", "Hủy " + pending + " tệp đang truyền và đang chờ?", "Hủy tất cả", true)) return;
            _manager.CancelAll();
        }

        private void ShowItemLocation(TransferItem item)
        {
            if (item.Upload)
            {
                if (!CheckConnected("Xem tệp")) return;
                string folder = FilPath.Parent(item.RemotePath);
                if (string.IsNullOrEmpty(folder)) return;
                _remote.Navigate(folder, FilPath.Leaf(item.RemotePath));
                if (_layoutMode == LayoutTabs) SelectTab(true);
                return;
            }
            string path = item.LocalPath;
            try
            {
                if (FilFs.FileExists(path))
                {
                    using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true })) { }
                    return;
                }
                string folder = FilPath.Parent(path);
                if (!string.IsNullOrEmpty(folder) && FilFs.DirectoryExists(folder))
                {
                    using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true })) { }
                    return;
                }
                FilDialog.Info(this, "Mở thư mục", "Không tìm thấy tệp: " + path, true);
            }
            catch (Exception ex)
            {
                FilDialog.Info(this, "Mở thư mục", FilText.Describe(ex, path), true);
            }
        }

        private void ShowInLocalPane(TransferItem item)
        {
            string folder = FilPath.Parent(item.LocalPath);
            if (string.IsNullOrEmpty(folder)) return;
            _local.Navigate(folder, FilPath.Leaf(item.LocalPath));
            if (_layoutMode == LayoutTabs) SelectTab(false);
        }

        private void OpenLocalFile(string path)
        {
            try
            {
                if (!FilFs.FileExists(path))
                {
                    FilDialog.Info(this, "Mở tệp", "Không tìm thấy tệp: " + path, true);
                    return;
                }
                var info = new ProcessStartInfo(path) { UseShellExecute = true };
                string folder = FilPath.Parent(path);
                if (!string.IsNullOrEmpty(folder)) info.WorkingDirectory = folder;
                using (Process.Start(info)) { }
            }
            catch (Exception ex)
            {
                FilDialog.Info(this, "Mở tệp", FilText.Describe(ex, path), true);
            }
        }

        private void ShowError(TransferItem item)
        {
            string from = item.Upload ? "Máy này: " + item.LocalPath : "Máy kia: " + item.RemotePath;
            string to = item.Upload ? "Máy kia: " + item.RemotePath : "Máy này: " + item.LocalPath;
            FilDialog.Info(this, "Chi tiết lỗi", item.Name + "\n\n" + (string.IsNullOrEmpty(item.Error) ? "Truyền tệp thất bại" : item.Error) + "\n\nTừ " + from + "\nĐến " + to, true);
        }

        private void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (Exception) { FilDialog.Info(this, "Sao chép", "Không truy cập được bộ nhớ tạm, vui lòng thử lại.", true); }
        }

        private void ShowTransferMenu(TransferItem item, Point location)
        {
            var items = _transferMenu.Items;
            items.Clear();
            if (item != null)
            {
                if (!item.IsFinished) Theme.AddItem(items, "Hủy tệp này", Glyphs.Close, () => _manager.Cancel(item.Id));
                if (_manager.CanRetry(item)) Theme.AddItem(items, "Thử lại", Glyphs.Refresh, () => _manager.Retry(item.Id));
                if (item.Status == TransferStatus.Completed || item.Status == TransferStatus.Skipped)
                {
                    if (item.Upload)
                    {
                        Theme.AddItem(items, "Hiện trong ô Máy kia", GlyphOpenFolder, () => ShowItemLocation(item)).Enabled = _connected;
                    }
                    else
                    {
                        if (item.Status == TransferStatus.Completed) Theme.AddItem(items, "Mở tệp", Glyphs.OpenWindow, () => OpenLocalFile(item.LocalPath));
                        Theme.AddItem(items, "Mở thư mục chứa tệp", GlyphOpenFolder, () => ShowItemLocation(item));
                        Theme.AddItem(items, "Hiện trong ô Máy này", Glyphs.Folder, () => ShowInLocalPane(item));
                    }
                }
                if (item.Status == TransferStatus.Failed) Theme.AddItem(items, "Xem chi tiết lỗi", Glyphs.Info, () => ShowError(item));
                string path = item.Upload ? item.RemotePath : item.LocalPath;
                if (!string.IsNullOrEmpty(path)) Theme.AddItem(items, "Sao chép đường dẫn", Glyphs.Copy, () => CopyText(path));
                Theme.AddSeparator(items);
            }
            Theme.AddItem(items, "Hủy tất cả", Glyphs.Stop, () => CancelAll(true)).Enabled = _manager.IsBusy;
            Theme.AddItem(items, "Xóa các tệp đã xong khỏi danh sách", Glyphs.Delete, () => _manager.ClearFinished()).Enabled = _transfers.ClearButton.Enabled;
            _transferMenu.Show(_transfers.List, location);
        }

        private void BuildConflictMenu()
        {
            var items = _conflictMenu.Items;
            items.Clear();
            AddConflict(items, "Tự đổi tên tệp mới, ví dụ \"Báo cáo (1).docx\"", FileUploadMsg.ConflictRename);
            AddConflict(items, "Ghi đè tệp đã có", FileUploadMsg.ConflictOverwrite);
            AddConflict(items, "Bỏ qua, giữ nguyên tệp đã có", FileUploadMsg.ConflictSkip);
        }

        private void AddConflict(ToolStripItemCollection items, string text, byte mode)
        {
            var item = Theme.AddItem(items, text, null, () => SetConflict(mode));
            item.Checked = _manager.ConflictMode == mode;
        }

        private void SetConflict(byte mode)
        {
            _manager.ConflictMode = mode;
            _transfers.SetConflictLabel("Khi trùng tên: " + ConflictName(_manager.ConflictMode));
        }

        private static string ConflictName(byte mode)
        {
            switch (mode)
            {
                case FileUploadMsg.ConflictOverwrite: return "Ghi đè";
                case FileUploadMsg.ConflictSkip: return "Bỏ qua";
                default: return "Tự đổi tên";
            }
        }
    }
}
