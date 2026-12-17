using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal abstract class FilSource
    {
        public abstract bool IsRemote { get; }

        public abstract Task<FsListResultMsg> List(string path);

        public abstract Task<ActionResultMsg> Run(byte op, string path, string path2);

        public abstract string Describe(Exception ex);
    }

    internal sealed class FilLocalSource : FilSource
    {
        public const string RecycleFailed = "Không chuyển được vào Thùng rác";

        public override bool IsRemote => false;

        public override string Describe(Exception ex) => FilText.Describe(ex, null);

        public override Task<FsListResultMsg> List(string path) => Task.Run(() => ListCore(path));

        public override Task<ActionResultMsg> Run(byte op, string path, string path2)
        {
            if (op == FsOpMsg.OpDelete) return Recycle(path);
            return Task.Run(() => RunCore(op, path, path2));
        }

        public Task<ActionResultMsg> DeletePermanently(string path)
        {
            return Task.Run(() =>
            {
                try
                {
                    string full = FilPath.Normalize(path);
                    if (FilPath.IsRoot(full)) return ActionResultMsg.Fail(0, "Không thể xóa cả ổ đĩa");
                    FilFs.Delete(full);
                    return ActionResultMsg.Success(0, "Đã xóa " + FilPath.Leaf(full));
                }
                catch (Exception ex)
                {
                    return ActionResultMsg.Fail(0, FilText.Describe(ex, path));
                }
            });
        }

        public static string Expand(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf('%') < 0) return path ?? "";
            try { return Environment.ExpandEnvironmentVariables(path); }
            catch (Exception) { return path; }
        }

        private static FsListResultMsg ListCore(string path)
        {
            var result = new FsListResultMsg { Path = path ?? "" };
            try
            {
                FilNative.QuietCriticalErrors();
                if (string.IsNullOrWhiteSpace(path))
                {
                    result.Path = "";
                    result.Entries = FilFs.ListRoots(null);
                }
                else
                {
                    string full = FilPath.Normalize(Expand(path.Trim()));
                    result.Path = full;
                    result.Entries = FilFs.ListDirectory(full);
                }
            }
            catch (Exception ex)
            {
                result.Entries = new List<FsEntry>();
                result.Error = FilText.Describe(ex, path);
            }
            return result;
        }

        private static ActionResultMsg RunCore(byte op, string path, string path2)
        {
            try
            {
                switch (op)
                {
                    case FsOpMsg.OpMkDir:
                        {
                            string full = FilPath.Normalize(path);
                            if (FilPath.IsRoot(full)) return ActionResultMsg.Fail(0, "Đường dẫn thư mục không hợp lệ: " + full);
                            FilFs.EnsureDirectory(full);
                            return ActionResultMsg.Success(0, "Đã tạo thư mục " + FilPath.Leaf(full));
                        }
                    case FsOpMsg.OpRename:
                        {
                            string from = FilPath.Normalize(path);
                            string to = FilPath.Normalize(path2);
                            if (FilPath.IsRoot(from) || FilPath.IsRoot(to)) return ActionResultMsg.Fail(0, "Không thể đổi tên ổ đĩa");
                            FilFs.Move(from, to);
                            return ActionResultMsg.Success(0, "Đã đổi tên thành " + FilPath.Leaf(to));
                        }
                    case FsOpMsg.OpOpen:
                        {
                            string full = FilPath.Normalize(path);
                            if (!FilFs.Exists(full)) return ActionResultMsg.Fail(0, "Không tìm thấy: " + full);
                            var info = new ProcessStartInfo(full) { UseShellExecute = true };
                            string directory = FilPath.Parent(full);
                            if (!string.IsNullOrEmpty(directory) && FilFs.DirectoryExists(directory)) info.WorkingDirectory = directory;
                            using (Process.Start(info)) { }
                            return ActionResultMsg.Success(0, "Đã mở " + FilPath.Leaf(full));
                        }
                    default:
                        return ActionResultMsg.Fail(0, "Thao tác tệp không được hỗ trợ");
                }
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(0, FilText.Describe(ex, path));
            }
        }

        private static Task<ActionResultMsg> Recycle(string path)
        {
            var completion = new TaskCompletionSource<ActionResultMsg>();
            var thread = new Thread(() =>
            {
                try { completion.TrySetResult(RecycleCore(path)); }
                catch (Exception ex) { completion.TrySetResult(ActionResultMsg.Fail(0, FilText.Describe(ex, path))); }
            })
            {
                IsBackground = true,
                Name = "FilRecycle"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }

        private static ActionResultMsg RecycleCore(string path)
        {
            FilNative.QuietCriticalErrors();
            string full = FilPath.Normalize(path);
            if (FilPath.IsRoot(full)) return ActionResultMsg.Fail(0, "Không thể xóa cả ổ đĩa");
            if (!FilFs.Exists(full)) return ActionResultMsg.Fail(0, "Không tìm thấy: " + full);
            if (full.Length >= 248) return ActionResultMsg.Fail(0, RecycleFailed + " vì đường dẫn quá dài");
            ushort flags = (ushort)(FilNative.FofAllowUndo | FilNative.FofNoConfirmation | FilNative.FofSilent | FilNative.FofNoErrorUi);
            int code;
            bool aborted;
            if (IntPtr.Size == 8)
            {
                var operation = new FilNative.FileOperationWide { Function = FilNative.FoDelete, From = full + "\0", Flags = flags };
                code = FilNative.FileOperation(ref operation);
                aborted = operation.AnyOperationsAborted != 0;
            }
            else
            {
                var operation = new FilNative.FileOperationPacked { Function = FilNative.FoDelete, From = full + "\0", Flags = flags };
                code = FilNative.FileOperation(ref operation);
                aborted = operation.AnyOperationsAborted != 0;
            }
            if (code == 0 && !aborted && !FilFs.Exists(full)) return ActionResultMsg.Success(0, "Đã chuyển " + FilPath.Leaf(full) + " vào Thùng rác");
            return ActionResultMsg.Fail(0, RecycleFailed + (code != 0 ? " (mã lỗi " + code + ")" : ""));
        }
    }

    internal sealed class FilRemoteSource : FilSource
    {
        private readonly FileTransferManager _manager;

        public FilRemoteSource(FileTransferManager manager)
        {
            _manager = manager;
        }

        public override bool IsRemote => true;

        public override string Describe(Exception ex) => FilText.Remote(ex);

        public override Task<FsListResultMsg> List(string path) => _manager.ListRemote(path ?? "", false);

        public override Task<ActionResultMsg> Run(byte op, string path, string path2) => _manager.RemoteOp(op, path ?? "", path2 ?? "");
    }

    internal sealed class FilDragPayload
    {
        public const string Format = "RemoteDesk.FileTransfer.Entries";
        private static FilDragPayload _current;

        private FilDragPayload(FilPane source, List<FsEntry> entries)
        {
            Source = source;
            Entries = entries;
            Token = "RemoteDesk:" + IdGen.RandomHex(8);
        }

        public FilPane Source { get; }

        public List<FsEntry> Entries { get; }

        public string Token { get; }

        public static FilDragPayload Begin(FilPane source, List<FsEntry> entries)
        {
            var payload = new FilDragPayload(source, entries);
            _current = payload;
            return payload;
        }

        public static void End(FilDragPayload payload)
        {
            if (_current == payload) _current = null;
        }

        public static FilDragPayload From(IDataObject data)
        {
            if (data == null || !data.GetDataPresent(Format)) return null;
            string token;
            try { token = data.GetData(Format) as string; }
            catch (Exception) { return null; }
            var current = _current;
            return current != null && token != null && token == current.Token ? current : null;
        }
    }

    internal sealed class FilPane : Control
    {
        private const string GlyphOpenFolder = "\uE838";
        private readonly FilSource _source;
        private readonly FilIcons _icons;
        private readonly ToolTip _tips;
        private readonly Label _title;
        private readonly Label _subtitle;
        private readonly Label _banner;
        private readonly Label _status;
        private readonly Label _empty;
        private readonly FilPathBox _pathBox;
        private readonly FilListView _list;
        private readonly ColumnHeader _nameColumn;
        private readonly ColumnHeader _sizeColumn;
        private readonly ColumnHeader _dateColumn;
        private readonly FlatButton _placesButton;
        private readonly FlatButton _upButton;
        private readonly FlatButton _refreshButton;
        private readonly FlatButton _newFolderButton;
        private readonly FlatButton _renameButton;
        private readonly FlatButton _deleteButton;
        private readonly FlatButton _multiButton;
        private readonly FlatButton[] _tools;
        private readonly string[] _toolLabels;
        private readonly ContextMenuStrip _menu;
        private readonly ContextMenuStrip _placesMenu;
        private readonly System.Windows.Forms.Timer _noticeTimer;
        private List<FsEntry> _entries = new List<FsEntry>();
        private ListViewItem[] _cache = new ListViewItem[0];
        private List<FsEntry> _roots;
        private string _rootsError;
        private string _path;
        private int _navigation;
        private bool _loading;
        private bool _rootsLoading;
        private string _busyText;
        private string _notice;
        private string _persistentBanner;
        private bool _persistentBannerError;
        private string _transientBanner;
        private bool _transientBannerError;
        private bool _bannerShown;
        private bool _available = true;
        private bool _actionAllowed = true;
        private bool _selectionPending;
        private bool _hideTitleWhenTight;
        private bool _titleShown = true;
        private int _sortColumn;
        private bool _sortAscending = true;
        private int _folderCount;
        private int _fileCount;
        private Rectangle _listFrame;

        public FilPane(FilSource source, FilIcons icons, ToolTip tips, string title, string subtitle)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _source = source;
            _icons = icons;
            _tips = tips;
            BackColor = Theme.Surface;

            _title = new Label { Text = title, Font = Theme.Heading, ForeColor = Theme.Text, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            _subtitle = new Label { Text = subtitle ?? "", Font = Theme.Small, ForeColor = Theme.TextMuted, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            _banner = new Label { Font = Theme.Small, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Theme.S(10), 0, Theme.S(10), 0), Visible = false, UseMnemonic = false };
            _status = new Label { Font = Theme.Small, ForeColor = Theme.TextMuted, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            _empty = new Label { Font = Theme.Normal, ForeColor = Theme.TextMuted, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Visible = false, UseMnemonic = false };

            _placesButton = Tool(Glyphs.Computer, "Vị trí", IsRemote ? "Ổ đĩa và thư mục quen thuộc trên máy kia" : "Ổ đĩa và thư mục quen thuộc trên máy này");
            _placesButton.ShowDropArrow = true;
            _upButton = Tool(Glyphs.Up, "Lên", "Lên thư mục cha (Backspace)");
            _refreshButton = Tool(Glyphs.Refresh, "Làm mới", "Tải lại danh sách (F5)");
            _newFolderButton = Tool(Glyphs.NewFolder, "Thư mục mới", "Tạo thư mục mới tại đây");
            _renameButton = Tool(Glyphs.Edit, "Đổi tên", "Đổi tên mục đang chọn (F2)");
            _deleteButton = Tool(Glyphs.Delete, "Xóa", IsRemote ? "Xóa vĩnh viễn trên máy kia (Delete)" : "Chuyển vào Thùng rác (Delete)");
            _multiButton = Tool(Glyphs.SelectAll, "Chọn nhiều", "Bật để chạm chọn hoặc bỏ chọn từng mục, không cần giữ phím Ctrl");
            _multiButton.IsToggle = true;
            _tools = new[] { _placesButton, _upButton, _refreshButton, _newFolderButton, _renameButton, _deleteButton, _multiButton };
            _toolLabels = new[] { "Vị trí", "Lên", "Làm mới", "Thư mục mới", "Đổi tên", "Xóa", "Chọn nhiều" };

            _pathBox = new FilPathBox { Cue = IsRemote ? "Đường dẫn trên máy kia, ví dụ D:\\Tài liệu" : "Đường dẫn trên máy này, ví dụ D:\\Tài liệu" };
            _tips.SetToolTip(_pathBox.GoButton, "Mở đường dẫn");

            _list = new FilListView();
            _nameColumn = new ColumnHeader { Text = "Tên", Width = Theme.S(240) };
            _sizeColumn = new ColumnHeader { Text = "Kích thước", Width = Theme.S(104), TextAlign = HorizontalAlignment.Right };
            _dateColumn = new ColumnHeader { Text = "Ngày sửa", Width = Theme.S(140) };
            _list.Columns.AddRange(new[] { _nameColumn, _sizeColumn, _dateColumn });
            _list.SmallImageList = icons.List;
            _list.SetSortIndicator(0, true);

            ActionButton = new FlatButton
            {
                Kind = IsRemote ? FlatKind.Success : FlatKind.Primary,
                Glyph = IsRemote ? Glyphs.Download : Glyphs.Upload,
                GlyphSize = 14f,
                Font = Theme.Font(11f, FontStyle.Bold),
                Text = IsRemote ? "← Tải về máy này" : "Gửi sang máy kia →",
                Radius = 8
            };
            _tips.SetToolTip(ActionButton, IsRemote ? "Tải các mục đang chọn về thư mục đang mở ở ô Máy này" : "Gửi các mục đang chọn vào thư mục đang mở ở ô Máy kia");

            _menu = Theme.CreateMenu();
            _menu.Opening += OnMenuOpening;
            _placesMenu = Theme.CreateMenu();
            _placesMenu.Opening += (s, e) => BuildPlacesMenu();
            _placesButton.DropDownMenu = _placesMenu;
            _list.ContextMenuStrip = _menu;
            _noticeTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            _noticeTimer.Tick += (s, e) =>
            {
                _noticeTimer.Stop();
                _notice = null;
                UpdateStatus();
            };

            _upButton.Click += (s, e) => GoUp();
            _refreshButton.Click += (s, e) => RefreshList();
            _newFolderButton.Click += (s, e) => CreateFolder();
            _renameButton.Click += (s, e) => RenameSelected();
            _deleteButton.Click += (s, e) => DeleteSelected();
            _multiButton.CheckedChanged += (s, e) => OnMultiChanged();
            ActionButton.Click += (s, e) =>
            {
                if (ActionButton.Enabled) ActionRequested?.Invoke(this);
            };
            _pathBox.Submitted += text => Navigate(text);

            _list.RetrieveVirtualItem += OnRetrieveVirtualItem;
            _list.SelectedIndexChanged += (s, e) => ScheduleSelectionUpdate();
            _list.VirtualItemsSelectionRangeChanged += (s, e) => ScheduleSelectionUpdate();
            _list.ItemActivate += (s, e) => ActivateFocused();
            _list.ToggleDoubleTap += index => Activate(index);
            _list.ColumnClick += OnColumnClick;
            _list.KeyDown += OnListKeyDown;
            _list.ItemDrag += OnItemDrag;
            _list.DragEnter += OnListDragOver;
            _list.DragOver += OnListDragOver;
            _list.DragLeave += (s, e) => _list.SetDropHighlight(-1);
            _list.DragDrop += OnListDragDrop;
            _list.Resize += (s, e) =>
            {
                ResizeColumns();
                LayoutEmpty();
            };

            Controls.Add(_title);
            Controls.Add(_subtitle);
            foreach (var tool in _tools) Controls.Add(tool);
            Controls.Add(_pathBox);
            Controls.Add(_banner);
            Controls.Add(_list);
            Controls.Add(_empty);
            Controls.Add(_status);
            Controls.Add(ActionButton);
            _empty.BringToFront();
            UpdateButtons();
        }

        public bool IsRemote => _source.IsRemote;

        public FlatButton ActionButton { get; }

        public FilListView ListView => _list;

        public string CurrentPath => _path ?? "";

        public bool IsRootView => string.IsNullOrEmpty(_path);

        public bool IsReady => _path != null && !_loading;

        public bool IsAvailable => _available;

        public event Action<FilPane> ActionRequested;

        public event Action<FilPane> SelectionChanged;

        public event Action<FilPane> PathChanged;

        public event Action<string[], string> FilesDropped;

        public event Action<List<FsEntry>, string> EntriesDropped;

        public bool ActionAllowed
        {
            get => _actionAllowed;
            set
            {
                if (_actionAllowed == value) return;
                _actionAllowed = value;
                UpdateButtons();
            }
        }

        public void SetSubtitle(string text)
        {
            text = text ?? "";
            if (_subtitle.Text == text) return;
            _subtitle.Text = text;
            PerformLayout();
        }

        public void SetActionText(string text)
        {
            if (ActionButton.Text != text) ActionButton.Text = text;
        }

        public void SetAvailable(bool available, string reason)
        {
            _available = available;
            _pathBox.SetInputEnabled(available);
            SetPersistentBanner(available ? null : reason, true);
            UpdateButtons();
            UpdateStatus();
        }

        public void SetPersistentBanner(string text, bool error)
        {
            if (_persistentBanner == text && _persistentBannerError == error) return;
            _persistentBanner = text;
            _persistentBannerError = error;
            ApplyBanner();
        }

        public void ShowNotice(string text)
        {
            _notice = text;
            _noticeTimer.Stop();
            if (!string.IsNullOrEmpty(text)) _noticeTimer.Start();
            UpdateStatus();
        }

        public void FocusList()
        {
            if (_list.CanFocus) _list.Focus();
        }

        public List<FsEntry> SelectedEntries()
        {
            var result = new List<FsEntry>();
            if (!_list.IsHandleCreated || _list.VirtualListSize == 0) return result;
            foreach (int index in _list.SelectedIndices)
            {
                if (index >= 0 && index < _entries.Count) result.Add(_entries[index]);
            }
            return result;
        }

        public bool IsShowing(string directory)
        {
            if (_path == null || string.IsNullOrEmpty(directory)) return false;
            if (string.IsNullOrEmpty(_path)) return false;
            if (string.Equals(FilPath.TrimTrailingSeparator(directory), FilPath.TrimTrailingSeparator(_path), StringComparison.OrdinalIgnoreCase)) return true;
            return FilPath.TryRelative(_path, directory, out _);
        }

        public void RefreshList()
        {
            if (_path == null) Navigate("");
            else Navigate(_path);
        }

        public async void Navigate(string path, string selectName = null)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string, string>(Navigate), path, selectName); }
                catch (InvalidOperationException) { }
                return;
            }
            EnsureUiContext();
            string target = (path ?? "").Trim();
            if (!IsRemote) target = FilLocalSource.Expand(target);
            int navigation = ++_navigation;
            bool refresh = _path != null && string.Equals(target, _path, StringComparison.OrdinalIgnoreCase);
            SetLoading(true);
            FsListResultMsg result;
            try
            {
                result = await _source.List(target);
            }
            catch (Exception ex)
            {
                result = new FsListResultMsg { Path = target, Error = _source.Describe(ex) };
            }
            if (IsDisposed || navigation != _navigation) return;
            SetLoading(false);
            if (result == null) result = new FsListResultMsg { Path = target, Error = "Không đọc được danh sách" };
            var entries = result.Entries ?? new List<FsEntry>();
            bool failed = entries.Count == 0 && !string.IsNullOrEmpty(result.Error);
            if (failed)
            {
                if (refresh || _path == null)
                {
                    ShowListing(_path == null ? target : _path, new List<FsEntry>(), null, false);
                    SetTransientBanner(result.Error, true);
                }
                else
                {
                    SetTransientBanner(result.Error, true);
                    _pathBox.ShowPath(_path);
                    UpdateEmpty();
                }
                return;
            }
            if (string.IsNullOrEmpty(result.Path))
            {
                _roots = new List<FsEntry>(entries);
                _rootsError = null;
            }
            ShowListing(result.Path ?? target, entries, selectName, refresh);
            SetTransientBanner(result.Error, false);
        }

        private static void EnsureUiContext()
        {
            if (SynchronizationContext.Current is WindowsFormsSynchronizationContext) return;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        private void SetLoading(bool loading)
        {
            _loading = loading;
            UpdateEmpty();
            UpdateStatus();
            UpdateButtons();
            Cursor = loading && _entries.Count == 0 ? Cursors.AppStarting : Cursors.Default;
        }

        private void ShowListing(string path, List<FsEntry> entries, string selectName, bool keepView)
        {
            List<string> previous = null;
            int top = 0;
            if (keepView)
            {
                previous = new List<string>();
                foreach (var entry in SelectedEntries()) previous.Add(entry.Name);
                top = _list.TopIndex;
            }
            string oldPath = _path;
            _path = path ?? "";
            _entries = entries;
            SortEntries();
            _folderCount = 0;
            _fileCount = 0;
            foreach (var entry in _entries)
            {
                if (entry.Kind == FsEntry.KindFile) _fileCount++;
                else _folderCount++;
            }
            _cache = new ListViewItem[_entries.Count];
            if (selectName == null && !keepView && oldPath != null && oldPath.Length > 0 && string.Equals(FilPath.Parent(oldPath), _path, StringComparison.OrdinalIgnoreCase))
                selectName = FilPath.Leaf(oldPath);
            if (selectName == null && !keepView && oldPath != null && _path.Length == 0 && oldPath.Length > 0)
                selectName = FindRootName(oldPath);
            _list.BeginUpdate();
            try
            {
                _list.ClearSelection();
                _list.VirtualListSize = _entries.Count;
                if (_entries.Count > 0)
                {
                    int focus = -1;
                    if (selectName != null)
                    {
                        focus = IndexOfName(selectName);
                        if (focus >= 0) _list.SelectIndex(focus, true);
                    }
                    else if (previous != null)
                    {
                        foreach (var name in previous)
                        {
                            int index = IndexOfName(name);
                            if (index < 0) continue;
                            _list.SelectIndex(index, focus < 0);
                            if (focus < 0) focus = index;
                        }
                    }
                    if (keepView) _list.ScrollToTop(top);
                    else if (focus >= 0) _list.EnsureVisible(focus);
                    else _list.ScrollToTop(0);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            _pathBox.ShowPath(_path);
            ResizeColumns();
            UpdateEmpty();
            UpdateStatus();
            UpdateButtons();
            _list.Invalidate();
            PathChanged?.Invoke(this);
            ScheduleSelectionUpdate();
        }

        private string FindRootName(string oldPath)
        {
            if (_roots == null && _entries.Count == 0) return null;
            string best = null;
            int bestLength = -1;
            foreach (var entry in _entries)
            {
                if (string.IsNullOrEmpty(entry.FullPath)) continue;
                bool match = string.Equals(FilPath.TrimTrailingSeparator(entry.FullPath), FilPath.TrimTrailingSeparator(oldPath), StringComparison.OrdinalIgnoreCase) || FilPath.TryRelative(entry.FullPath, oldPath, out _);
                if (match && entry.FullPath.Length > bestLength)
                {
                    best = entry.Name;
                    bestLength = entry.FullPath.Length;
                }
            }
            return best;
        }

        private int IndexOfName(string name)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Name, name, StringComparison.Ordinal)) return i;
            }
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private void SortEntries()
        {
            if (IsRootView) return;
            int column = _sortColumn;
            int direction = _sortAscending ? 1 : -1;
            _entries.Sort((x, y) =>
            {
                bool cx = x.Kind != FsEntry.KindFile;
                bool cy = y.Kind != FsEntry.KindFile;
                if (cx != cy) return cx ? -1 : 1;
                int result = 0;
                if (column == 1 && !cx) result = x.Size.CompareTo(y.Size);
                else if (column == 2) result = x.ModifiedUtcTicks.CompareTo(y.ModifiedUtcTicks);
                if (result == 0) result = FilFs.CompareNames(x.Name, y.Name);
                return result * direction;
            });
        }

        private void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (IsRootView || _loading) return;
            if (_sortColumn == e.Column) _sortAscending = !_sortAscending;
            else
            {
                _sortColumn = e.Column;
                _sortAscending = e.Column == 0;
            }
            _list.SetSortIndicator(_sortColumn, _sortAscending);
            var selected = new List<string>();
            foreach (var entry in SelectedEntries()) selected.Add(entry.Name);
            SortEntries();
            _cache = new ListViewItem[_entries.Count];
            _list.BeginUpdate();
            try
            {
                _list.ClearSelection();
                int focus = -1;
                foreach (var name in selected)
                {
                    int index = IndexOfName(name);
                    if (index < 0) continue;
                    _list.SelectIndex(index, focus < 0);
                    if (focus < 0) focus = index;
                }
                if (focus >= 0) _list.EnsureVisible(focus);
            }
            finally
            {
                _list.EndUpdate();
            }
            _list.Invalidate();
        }

        private void OnRetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            int index = e.ItemIndex;
            if (index < 0 || index >= _entries.Count)
            {
                e.Item = new ListViewItem(new[] { "", "", "" });
                return;
            }
            if (_cache.Length != _entries.Count) _cache = new ListViewItem[_entries.Count];
            var item = _cache[index];
            if (item == null)
            {
                var entry = _entries[index];
                item = new ListViewItem(entry.Name ?? "", FilIcons.IndexFor(entry));
                item.SubItems.Add(SizeText(entry));
                item.SubItems.Add(DateText(entry));
                _cache[index] = item;
            }
            e.Item = item;
        }

        private static string SizeText(FsEntry entry)
        {
            switch (entry.Kind)
            {
                case FsEntry.KindFile: return Fmt.Bytes(entry.Size);
                case FsEntry.KindDrive: return entry.Size > 0 ? "Trống " + Fmt.Bytes(entry.Size) : "";
                default: return "";
            }
        }

        private static string DateText(FsEntry entry)
        {
            if (entry.Kind != FsEntry.KindFile && entry.Kind != FsEntry.KindDirectory) return "";
            if (!FilFs.IsValidTicks(entry.ModifiedUtcTicks)) return "";
            try { return new DateTime(entry.ModifiedUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm"); }
            catch (Exception) { return ""; }
        }

        private void ScheduleSelectionUpdate()
        {
            if (_selectionPending || !IsHandleCreated || IsDisposed) return;
            _selectionPending = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _selectionPending = false;
                    if (IsDisposed) return;
                    UpdateStatus();
                    UpdateButtons();
                    SelectionChanged?.Invoke(this);
                }));
            }
            catch (InvalidOperationException)
            {
                _selectionPending = false;
            }
        }

        private static bool IsEditable(FsEntry entry) => entry != null && (entry.Kind == FsEntry.KindFile || entry.Kind == FsEntry.KindDirectory);

        private bool Ready => _available && _busyText == null && _path != null;

        private static bool IsTransferable(FsEntry entry) => entry != null && entry.Kind != FsEntry.KindDrive && !string.IsNullOrEmpty(entry.FullPath);

        public void UpdateButtons()
        {
            int count = _list.SelectedCount;
            bool editable = false;
            bool transferable = false;
            if (count > 0)
            {
                editable = true;
                foreach (var entry in SelectedEntries())
                {
                    if (!IsEditable(entry)) editable = false;
                    if (IsTransferable(entry)) transferable = true;
                }
            }
            bool ready = Ready && !_loading;
            _placesButton.Enabled = _available && _busyText == null;
            _upButton.Enabled = ready && !IsRootView;
            _refreshButton.Enabled = _available && _busyText == null;
            _newFolderButton.Enabled = ready && !IsRootView;
            _renameButton.Enabled = ready && count == 1 && editable;
            _deleteButton.Enabled = ready && count > 0 && editable;
            ActionButton.Enabled = _available && _actionAllowed && _busyText == null && transferable;
        }

        private void UpdateStatus()
        {
            string text;
            if (_busyText != null) text = _busyText;
            else if (!string.IsNullOrEmpty(_notice)) text = _notice;
            else if (_loading && _entries.Count > 0) text = "Đang tải…";
            else if (_path == null) text = "";
            else if (IsRootView) text = _entries.Count == 0 ? "" : "Chạm hai lần vào ổ đĩa hoặc thư mục để mở";
            else
            {
                text = _folderCount + " thư mục, " + _fileCount + " tệp";
                int selected = _list.SelectedCount;
                if (selected > 0)
                {
                    long bytes = 0;
                    int files = 0;
                    if (selected <= 20000)
                    {
                        foreach (var entry in SelectedEntries())
                        {
                            if (entry.Kind != FsEntry.KindFile) continue;
                            files++;
                            bytes += entry.Size;
                        }
                    }
                    text += " · Đã chọn " + selected + " mục" + (files > 0 ? " (" + Fmt.Bytes(bytes) + ")" : "");
                }
                else if (_list.ToggleMode)
                {
                    text += " · Chạm vào từng mục để chọn";
                }
            }
            _status.ForeColor = _busyText != null || !string.IsNullOrEmpty(_notice) ? Theme.Accent : Theme.TextMuted;
            if (_status.Text != text) _status.Text = text;
        }

        private void UpdateEmpty()
        {
            string text = null;
            if (_entries.Count == 0)
            {
                if (_loading || _path == null) text = "Đang tải…";
                else if (!string.IsNullOrEmpty(_transientBanner) && _transientBannerError) text = "Không hiển thị được nội dung thư mục";
                else if (!_available) text = "Không có dữ liệu";
                else if (IsRootView) text = "Không tìm thấy ổ đĩa nào";
                else text = "Thư mục trống";
            }
            if (text != null && _empty.Text != text) _empty.Text = text;
            bool show = text != null;
            if (_empty.Tag as string != (show ? "1" : "0"))
            {
                _empty.Tag = show ? "1" : "0";
                _empty.Visible = show;
                if (show) _empty.BringToFront();
            }
        }

        private void SetTransientBanner(string text, bool error)
        {
            _transientBanner = string.IsNullOrEmpty(text) ? null : text;
            _transientBannerError = error;
            ApplyBanner();
            UpdateEmpty();
        }

        private void ApplyBanner()
        {
            string text = _persistentBanner ?? _transientBanner;
            bool error = _persistentBanner != null ? _persistentBannerError : _transientBannerError;
            bool show = !string.IsNullOrEmpty(text);
            if (show)
            {
                _banner.Text = text;
                _banner.BackColor = error ? Color.FromArgb(254, 236, 236) : Color.FromArgb(255, 247, 230);
                _banner.ForeColor = error ? Color.FromArgb(185, 28, 28) : Color.FromArgb(146, 84, 0);
            }
            if (show != _bannerShown)
            {
                _bannerShown = show;
                _banner.Visible = show;
            }
            PerformLayout();
            Invalidate();
        }

        private void SetBusy(string text)
        {
            _busyText = text;
            UpdateStatus();
            UpdateButtons();
        }

        private void OnMultiChanged()
        {
            _list.ToggleMode = _multiButton.Checked;
            UpdateStatus();
        }

        private FlatButton Tool(string glyph, string label, string tip)
        {
            var button = new FlatButton
            {
                Kind = FlatKind.Ghost,
                Glyph = glyph,
                GlyphSize = 15f,
                GlyphOnTop = true,
                Text = label,
                Font = Theme.Small,
                Radius = 8
            };
            _tips.SetToolTip(button, tip);
            return button;
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (_tools == null) return;
            int pad = Theme.S(12);
            int w = Width - 2 * pad;
            if (w <= 0 || Height <= 0) return;
            bool tight = Height < Theme.S(470);
            int y = tight ? Theme.S(8) : pad;
            bool showTitle = !(tight && _hideTitleWhenTight);
            if (showTitle != _titleShown)
            {
                _titleShown = showTitle;
                _title.Visible = showTitle;
                _subtitle.Visible = showTitle;
            }
            if (showTitle)
            {
                int titleHeight = Theme.S(tight ? 24 : 28);
                int titleWidth = Math.Min(w, TextRenderer.MeasureText(_title.Text, _title.Font).Width + Theme.S(6));
                _title.SetBounds(pad, y, titleWidth, titleHeight);
                _subtitle.SetBounds(pad + titleWidth + Theme.S(4), y + Theme.S(2), Math.Max(0, w - titleWidth - Theme.S(4)), titleHeight);
                y += titleHeight + Theme.S(tight ? 2 : 4);
            }
            y += LayoutTools(pad, y, w, tight) + Theme.S(tight ? 6 : 8);
            int pathHeight = Theme.S(tight ? 36 : 40);
            _pathBox.SetBounds(pad, y, w, pathHeight);
            y += pathHeight + Theme.S(tight ? 6 : 8);
            if (_bannerShown)
            {
                int textWidth = Math.Max(10, w - Theme.S(20));
                int bannerHeight = Math.Max(Theme.S(32), TextRenderer.MeasureText(_banner.Text ?? "", _banner.Font, new Size(textWidth, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + Theme.S(12));
                bannerHeight = Math.Min(bannerHeight, Theme.S(76));
                _banner.SetBounds(pad, y, w, bannerHeight);
                y += bannerHeight + Theme.S(6);
            }
            int actionHeight = Theme.S(tight ? 44 : 50);
            int statusHeight = Theme.S(tight ? 20 : 22);
            int bottomBlock = statusHeight + Theme.S(tight ? 4 : 6) + actionHeight;
            int listHeight = Math.Max(Theme.S(48), Height - (tight ? Theme.S(8) : pad) - bottomBlock - Theme.S(4) - y);
            _listFrame = new Rectangle(pad, y, w, listHeight);
            _list.SetBounds(pad + 1, y + 1, Math.Max(1, w - 2), Math.Max(1, listHeight - 2));
            _status.SetBounds(pad, _listFrame.Bottom + Theme.S(4), w, statusHeight);
            ActionButton.SetBounds(pad, _status.Bottom + Theme.S(tight ? 4 : 6), w, actionHeight);
            LayoutEmpty();
            ResizeColumns();
        }

        public bool HideTitleWhenTight
        {
            get => _hideTitleWhenTight;
            set
            {
                if (_hideTitleWhenTight == value) return;
                _hideTitleWhenTight = value;
                PerformLayout();
            }
        }

        private int LayoutTools(int x, int y, int width, bool tight)
        {
            int gap = Theme.S(2);
            var widths = new int[_tools.Length];
            int total = 0;
            for (int i = 0; i < _tools.Length; i++)
            {
                widths[i] = FilCard.ButtonWidth(_tools[i], _toolLabels[i], true);
                total += widths[i] + (i > 0 ? gap : 0);
            }
            bool compact = tight || total > width;
            int height = compact ? Theme.S(44) : Theme.S(54);
            if (compact)
            {
                for (int i = 0; i < _tools.Length; i++) widths[i] = Theme.S(44) + (_tools[i].ShowDropArrow ? Theme.S(12) : 0);
            }
            for (int i = 0; i < _tools.Length; i++)
            {
                var tool = _tools[i];
                string text = compact ? "" : _toolLabels[i];
                if (tool.Text != text) tool.Text = text;
                if (tool.GlyphOnTop == compact) tool.GlyphOnTop = !compact;
                tool.SetBounds(x, y, widths[i], height);
                x += widths[i] + gap;
            }
            return height;
        }

        private void LayoutEmpty()
        {
            if (_listFrame.Width <= 0) return;
            int header = _list.HeaderHeight;
            if (header <= 0) header = Theme.S(28);
            int top = _listFrame.Y + 1 + header;
            int height = Math.Max(1, _listFrame.Bottom - 1 - top);
            _empty.SetBounds(_listFrame.X + 1, top, Math.Max(1, _listFrame.Width - 2), height);
        }

        private void ResizeColumns()
        {
            if (_list.Width <= 0) return;
            int width = _list.ClientSize.Width;
            bool scrollShown = width < _list.Width - 2;
            if (!scrollShown) width -= SystemInformation.VerticalScrollBarWidth;
            bool narrow = width < Theme.S(440);
            bool roots = IsRootView && _path != null;
            int sizeWidth = roots ? Math.Min(Theme.S(160), Math.Max(Theme.S(86), width / 3)) : Theme.S(narrow ? 86 : 104);
            int dateWidth = narrow || roots ? 0 : Theme.S(142);
            int nameWidth = Math.Max(Theme.S(110), width - sizeWidth - dateWidth - 1);
            if (_nameColumn.Width != nameWidth) _nameColumn.Width = nameWidth;
            if (_sizeColumn.Width != sizeWidth) _sizeColumn.Width = sizeWidth;
            if (_dateColumn.Width != dateWidth) _dateColumn.Width = dateWidth;
            if (_list.IsHandleCreated && nameWidth + sizeWidth + dateWidth <= _list.ClientSize.Width && (FilNative.GetWindowLong(_list.Handle, FilNative.GwlStyle) & FilNative.WsHScroll) != 0)
            {
                _nameColumn.Width = nameWidth - 1;
                _nameColumn.Width = nameWidth;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            FilCard.Paint(e.Graphics, this, Theme.S(10));
            if (_listFrame.Width > 0)
            {
                using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, _listFrame.X, _listFrame.Y, _listFrame.Width - 1, _listFrame.Height - 1);
            }
        }

        private void GoUp()
        {
            if (!Ready || IsRootView) return;
            string parent = FilPath.Parent(_path);
            Navigate(parent ?? "");
        }

        private void ActivateFocused()
        {
            if (_list.ToggleMode && Control.MouseButtons != MouseButtons.None) return;
            int index = -1;
            var focused = _list.VirtualListSize > 0 ? _list.FocusedItem : null;
            if (focused != null) index = focused.Index;
            if (index < 0 && _list.SelectedCount > 0) index = _list.SelectedIndices[0];
            Activate(index);
        }

        private void Activate(int index)
        {
            if (!_available || index < 0 || index >= _entries.Count) return;
            var entry = _entries[index];
            if (entry.Kind != FsEntry.KindFile)
            {
                Navigate(entry.FullPath);
                return;
            }
            if (!_list.SelectedIndices.Contains(index))
            {
                _list.ClearSelection();
                _list.SelectIndex(index, true);
            }
            Rectangle bounds;
            try { bounds = _list.GetItemRect(index); }
            catch (Exception) { bounds = new Rectangle(0, 0, _list.Width, Theme.S(40)); }
            _menu.Show(_list, new Point(Math.Min(bounds.Left + Theme.S(48), Math.Max(0, _list.Width - Theme.S(60))), Math.Max(0, Math.Min(bounds.Bottom, _list.Height - Theme.S(8)))));
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Back && !e.Control)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                GoUp();
            }
            else if (e.KeyCode == Keys.Delete)
            {
                e.Handled = true;
                DeleteSelected();
            }
            else if (e.KeyCode == Keys.F2)
            {
                e.Handled = true;
                RenameSelected();
            }
            else if (e.KeyCode == Keys.F5)
            {
                e.Handled = true;
                RefreshList();
            }
            else if (e.KeyCode == Keys.A && e.Control)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                SelectAll();
            }
        }

        private void SelectAll()
        {
            _list.SelectAllItems();
            ScheduleSelectionUpdate();
        }

        private void ClearAllSelection()
        {
            _list.ClearSelection();
            ScheduleSelectionUpdate();
        }

        private void OnMenuOpening(object sender, CancelEventArgs e)
        {
            var items = _menu.Items;
            items.Clear();
            var selected = SelectedEntries();
            int count = selected.Count;
            bool editable = count > 0 && selected.TrueForAll(IsEditable);
            bool ready = Ready && !_loading;
            if (!_available)
            {
                Theme.AddItem(items, "Làm mới", Glyphs.Refresh, RefreshList, "F5");
                return;
            }
            if (count == 1)
            {
                var entry = selected[0];
                if (entry.Kind != FsEntry.KindFile) Theme.AddItem(items, "Mở", GlyphOpenFolder, () => Navigate(entry.FullPath), "Enter");
                else Theme.AddItem(items, IsRemote ? "Mở trên máy kia" : "Mở trên máy này", Glyphs.OpenWindow, () => OpenEntry(entry));
            }
            if (count > 0)
            {
                var action = Theme.AddItem(items, IsRemote ? "Tải về máy này" : "Gửi sang máy kia", IsRemote ? Glyphs.Download : Glyphs.Upload, () => ActionRequested?.Invoke(this));
                action.Enabled = _actionAllowed && selected.Exists(IsTransferable);
                action.Font = Theme.Font(11f, FontStyle.Bold);
                Theme.AddSeparator(items);
            }
            if (count == 1 && editable) Theme.AddItem(items, "Đổi tên", Glyphs.Edit, RenameSelected, "F2").Enabled = ready;
            if (editable) Theme.AddItem(items, "Xóa", Glyphs.Delete, DeleteSelected, "Del").Enabled = ready;
            if (!IsRootView && _path != null) Theme.AddItem(items, "Thư mục mới", Glyphs.NewFolder, CreateFolder).Enabled = ready;
            if (items.Count > 0 && !(items[items.Count - 1] is ToolStripSeparator)) Theme.AddSeparator(items);
            if (count > 0) Theme.AddItem(items, "Sao chép đường dẫn", Glyphs.Copy, CopyPaths);
            if (_entries.Count > 0) Theme.AddItem(items, "Chọn tất cả", Glyphs.SelectAll, SelectAll, "Ctrl+A");
            if (count > 0) Theme.AddItem(items, "Bỏ chọn", Glyphs.Close, ClearAllSelection);
            if (!IsRemote && !IsRootView && _path != null) Theme.AddItem(items, "Mở thư mục này trong Explorer", Glyphs.Folder, OpenInExplorer);
            Theme.AddItem(items, "Làm mới", Glyphs.Refresh, RefreshList, "F5");
        }

        private void BuildPlacesMenu()
        {
            var items = _placesMenu.Items;
            items.Clear();
            var computer = Theme.AddItem(items, IsRemote ? "Máy tính (tất cả ổ đĩa của máy kia)" : "Máy tính (tất cả ổ đĩa)", Glyphs.Computer, () => Navigate(""));
            computer.Font = Theme.Font(11f, FontStyle.Bold);
            Theme.AddSeparator(items);
            AddPlaces(items);
            LoadRoots();
        }

        private void AddPlaces(ToolStripItemCollection items)
        {
            var roots = _roots;
            if (roots == null || roots.Count == 0)
            {
                string text;
                if (!_rootsLoading && _rootsError != null) text = _rootsError;
                else text = _rootsLoading || roots == null ? "Đang tải danh sách ổ đĩa…" : "Không có ổ đĩa nào";
                var placeholder = Theme.AddItem(items, text.Replace("&", "&&"), null, null);
                placeholder.Enabled = false;
                return;
            }
            foreach (var root in roots)
            {
                var target = root;
                var item = Theme.AddItem(items, (target.Name ?? "").Replace("&", "&&"), null, () => Navigate(target.FullPath));
                item.Image = _icons.MenuImage(FilIcons.IndexFor(target));
                if (target.Kind == FsEntry.KindDrive && target.Size > 0) item.ShortcutKeyDisplayString = "Trống " + Fmt.Bytes(target.Size);
            }
        }

        private async void LoadRoots()
        {
            if (_rootsLoading || !_available) return;
            EnsureUiContext();
            _rootsLoading = true;
            try
            {
                FsListResultMsg result;
                try { result = await _source.List(""); }
                catch (Exception ex) { result = new FsListResultMsg { Error = _source.Describe(ex) }; }
                if (IsDisposed) return;
                if (result != null && result.Entries != null && result.Entries.Count > 0)
                {
                    bool changed = _roots == null || _roots.Count != result.Entries.Count;
                    _roots = result.Entries;
                    _rootsError = null;
                    if (changed && _placesMenu.Visible)
                    {
                        _rootsLoading = false;
                        RebuildVisiblePlaces();
                    }
                }
                else if (result != null && !string.IsNullOrEmpty(result.Error))
                {
                    _rootsError = result.Error;
                    if (_placesMenu.Visible && (_roots == null || _roots.Count == 0))
                    {
                        _rootsLoading = false;
                        RebuildVisiblePlaces();
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _rootsLoading = false;
            }
        }

        private void RebuildVisiblePlaces()
        {
            var items = _placesMenu.Items;
            while (items.Count > 2) items.RemoveAt(items.Count - 1);
            AddPlaces(items);
        }

        private async void OpenEntry(FsEntry entry)
        {
            if (entry == null || !_available) return;
            EnsureUiContext();
            var result = await RunBusy(IsRemote ? "Đang mở trên máy kia…" : "Đang mở…", () => _source.Run(FsOpMsg.OpOpen, entry.FullPath, ""));
            if (result == null || IsDisposed) return;
            if (result.Ok) ShowNotice(string.IsNullOrEmpty(result.Message) ? "Đã mở " + entry.Name : result.Message);
            else FilDialog.Info(FindForm(), "Mở tệp", result.Message, true);
        }

        private void OpenInExplorer()
        {
            if (IsRemote || string.IsNullOrEmpty(_path)) return;
            try
            {
                using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _path + "\"") { UseShellExecute = true })) { }
            }
            catch (Exception ex)
            {
                FilDialog.Info(FindForm(), "Mở thư mục", FilText.Describe(ex, _path), true);
            }
        }

        private void CopyPaths()
        {
            var selected = SelectedEntries();
            if (selected.Count == 0) return;
            var paths = new List<string>(selected.Count);
            foreach (var entry in selected) paths.Add(entry.FullPath);
            try
            {
                Clipboard.SetText(string.Join("\r\n", paths));
                ShowNotice(selected.Count == 1 ? "Đã sao chép đường dẫn" : "Đã sao chép " + selected.Count + " đường dẫn");
            }
            catch (Exception)
            {
                FilDialog.Info(FindForm(), "Sao chép", "Không truy cập được bộ nhớ tạm, vui lòng thử lại.", true);
            }
        }

        private async Task<ActionResultMsg> RunBusy(string text, Func<Task<ActionResultMsg>> action)
        {
            SetBusy(text);
            try
            {
                return await action();
            }
            catch (Exception ex)
            {
                return ActionResultMsg.Fail(0, _source.Describe(ex));
            }
            finally
            {
                if (!IsDisposed) SetBusy(null);
            }
        }

        private string SuggestFolderName()
        {
            string baseName = "Thư mục mới";
            if (IndexOfName(baseName) < 0) return baseName;
            for (int i = 2; i < 1000; i++)
            {
                string candidate = baseName + " (" + i + ")";
                if (IndexOfName(candidate) < 0) return candidate;
            }
            return baseName;
        }

        private async void CreateFolder()
        {
            if (!Ready || _loading || IsRootView) return;
            EnsureUiContext();
            string name = InputDialog.Show(FindForm(), "Thư mục mới", IsRemote ? "Tên thư mục mới trên máy kia:" : "Tên thư mục mới trên máy này:", SuggestFolderName());
            if (name == null || IsDisposed) return;
            name = name.Trim();
            if (!FilPath.IsValidName(name))
            {
                FilDialog.Info(FindForm(), "Thư mục mới", "Tên thư mục không hợp lệ. Tên không được để trống, không chứa các ký tự \\ / : * ? \" < > | và không kết thúc bằng dấu chấm hoặc khoảng trắng.", true);
                return;
            }
            if (IndexOfName(name) >= 0)
            {
                FilDialog.Info(FindForm(), "Thư mục mới", "Đã có tệp hoặc thư mục tên \"" + name + "\" ở đây.", true);
                return;
            }
            string directory = _path;
            var result = await RunBusy("Đang tạo thư mục…", () => _source.Run(FsOpMsg.OpMkDir, FilPath.Join(directory, name), ""));
            if (result == null || IsDisposed) return;
            if (!result.Ok)
            {
                FilDialog.Info(FindForm(), "Thư mục mới", result.Message, true);
                return;
            }
            if (string.Equals(directory, _path, StringComparison.OrdinalIgnoreCase)) Navigate(_path, name);
        }

        private async void RenameSelected()
        {
            if (!Ready || _loading) return;
            EnsureUiContext();
            var selected = SelectedEntries();
            if (selected.Count != 1 || !IsEditable(selected[0])) return;
            var entry = selected[0];
            string name = InputDialog.Show(FindForm(), "Đổi tên", "Tên mới cho \"" + (entry.Name ?? "").Replace("&", "&&") + "\":", entry.Name);
            if (name == null || IsDisposed) return;
            name = name.Trim();
            if (name == entry.Name) return;
            if (!FilPath.IsValidName(name))
            {
                FilDialog.Info(FindForm(), "Đổi tên", "Tên mới không hợp lệ. Tên không được để trống, không chứa các ký tự \\ / : * ? \" < > | và không kết thúc bằng dấu chấm hoặc khoảng trắng.", true);
                return;
            }
            if (!string.Equals(name, entry.Name, StringComparison.OrdinalIgnoreCase) && IndexOfName(name) >= 0)
            {
                FilDialog.Info(FindForm(), "Đổi tên", "Đã có tệp hoặc thư mục tên \"" + name + "\" ở đây.", true);
                return;
            }
            string directory = _path;
            string parent = FilPath.Parent(entry.FullPath);
            if (string.IsNullOrEmpty(parent)) parent = directory;
            var result = await RunBusy("Đang đổi tên…", () => _source.Run(FsOpMsg.OpRename, entry.FullPath, FilPath.Join(parent, name)));
            if (result == null || IsDisposed) return;
            if (!result.Ok)
            {
                FilDialog.Info(FindForm(), "Đổi tên", result.Message, true);
                return;
            }
            if (string.Equals(directory, _path, StringComparison.OrdinalIgnoreCase)) Navigate(_path, name);
        }

        private async void DeleteSelected()
        {
            if (!Ready || _loading) return;
            EnsureUiContext();
            var selected = SelectedEntries().FindAll(e => IsEditable(e));
            if (selected.Count == 0) return;
            string what = selected.Count == 1 ? "\"" + selected[0].Name + "\"" : selected.Count + " mục đã chọn";
            string message = IsRemote
                ? "Xóa " + what + " trên máy kia?\nCác mục sẽ bị xóa vĩnh viễn và không thể khôi phục."
                : "Chuyển " + what + " vào Thùng rác của máy này?";
            if (!FilDialog.Confirm(FindForm(), "Xác nhận xóa", message, "Xóa", true) || IsDisposed) return;
            string directory = _path;
            var errors = new List<string>();
            var notRecycled = new List<FsEntry>();
            try
            {
                for (int i = 0; i < selected.Count; i++)
                {
                    if (IsDisposed) return;
                    if (IsRemote && !_available)
                    {
                        errors.Add(FilText.Disconnected);
                        break;
                    }
                    SetBusy(selected.Count == 1 ? "Đang xóa…" : "Đang xóa " + (i + 1) + "/" + selected.Count + "…");
                    ActionResultMsg result;
                    try { result = await _source.Run(FsOpMsg.OpDelete, selected[i].FullPath, ""); }
                    catch (Exception ex) { result = ActionResultMsg.Fail(0, _source.Describe(ex)); }
                    if (IsDisposed) return;
                    if (result.Ok) continue;
                    if (!IsRemote && result.Message != null && result.Message.StartsWith(FilLocalSource.RecycleFailed, StringComparison.Ordinal)) notRecycled.Add(selected[i]);
                    else errors.Add(selected[i].Name + ": " + result.Message);
                }
                if (notRecycled.Count > 0 && _source is FilLocalSource local)
                {
                    SetBusy(null);
                    string question = (notRecycled.Count == 1 ? "\"" + notRecycled[0].Name + "\"" : notRecycled.Count + " mục") + " không thể chuyển vào Thùng rác. Xóa vĩnh viễn?";
                    if (FilDialog.Confirm(FindForm(), "Xóa vĩnh viễn", question, "Xóa vĩnh viễn", true) && !IsDisposed)
                    {
                        for (int i = 0; i < notRecycled.Count; i++)
                        {
                            SetBusy("Đang xóa vĩnh viễn " + (i + 1) + "/" + notRecycled.Count + "…");
                            var result = await local.DeletePermanently(notRecycled[i].FullPath);
                            if (IsDisposed) return;
                            if (!result.Ok) errors.Add(notRecycled[i].Name + ": " + result.Message);
                        }
                    }
                }
            }
            finally
            {
                if (!IsDisposed) SetBusy(null);
            }
            if (IsDisposed) return;
            if (string.Equals(directory, _path, StringComparison.OrdinalIgnoreCase)) RefreshList();
            if (errors.Count > 0)
            {
                var lines = new List<string>();
                for (int i = 0; i < errors.Count && i < 12; i++) lines.Add(errors[i]);
                if (errors.Count > 12) lines.Add("… và " + (errors.Count - 12) + " lỗi khác");
                FilDialog.Info(FindForm(), "Xóa", "Không xóa được " + errors.Count + " mục:\n" + string.Join("\n", lines), true);
            }
            else
            {
                ShowNotice(selected.Count == 1 ? "Đã xóa " + selected[0].Name : "Đã xóa " + selected.Count + " mục");
            }
        }

        private void OnItemDrag(object sender, ItemDragEventArgs e)
        {
            if (!_available || _busyText != null || e.Button != MouseButtons.Left) return;
            var entries = SelectedEntries().FindAll(x => IsEditable(x));
            if (entries.Count == 0) return;
            var payload = FilDragPayload.Begin(this, entries);
            try
            {
                var data = new DataObject();
                data.SetData(FilDragPayload.Format, payload.Token);
                if (!IsRemote)
                {
                    var paths = new string[entries.Count];
                    for (int i = 0; i < entries.Count; i++) paths[i] = entries[i].FullPath;
                    data.SetData(DataFormats.FileDrop, paths);
                }
                _list.DoDragDrop(data, DragDropEffects.Copy);
            }
            catch (Exception ex)
            {
                Log.Warn("Kéo thả tệp thất bại: " + ex.Message);
            }
            finally
            {
                FilDragPayload.End(payload);
            }
        }

        private string DropTarget(DragEventArgs e, out int folderIndex)
        {
            folderIndex = -1;
            if (!_available || _busyText != null || _path == null || _loading) return null;
            var payload = FilDragPayload.From(e.Data);
            if (payload != null && payload.Source == this) return null;
            bool accepts = IsRemote
                ? (payload == null || !payload.Source.IsRemote) && e.Data.GetDataPresent(DataFormats.FileDrop)
                : payload != null && payload.Source.IsRemote;
            if (!accepts) return null;
            int index = _list.IndexAt(_list.PointToClient(new Point(e.X, e.Y)));
            if (index >= 0 && index < _entries.Count && _entries[index].Kind != FsEntry.KindFile)
            {
                folderIndex = index;
                return _entries[index].FullPath;
            }
            return IsRootView ? null : _path;
        }

        private void OnListDragOver(object sender, DragEventArgs e)
        {
            string target = DropTarget(e, out int folder);
            e.Effect = target != null ? DragDropEffects.Copy : DragDropEffects.None;
            _list.SetDropHighlight(folder);
        }

        private void OnListDragDrop(object sender, DragEventArgs e)
        {
            string target = DropTarget(e, out _);
            _list.SetDropHighlight(-1);
            if (target == null) return;
            if (IsRemote)
            {
                string[] files;
                try { files = e.Data.GetData(DataFormats.FileDrop) as string[]; }
                catch (Exception) { files = null; }
                if (files == null || files.Length == 0) return;
                BeginInvoke(new Action(() => FilesDropped?.Invoke(files, target)));
            }
            else
            {
                var payload = FilDragPayload.From(e.Data);
                if (payload == null) return;
                var entries = new List<FsEntry>(payload.Entries);
                BeginInvoke(new Action(() => EntriesDropped?.Invoke(entries, target)));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _noticeTimer.Stop();
                _noticeTimer.Dispose();
                _list.ContextMenuStrip = null;
                _placesButton.DropDownMenu = null;
                _menu.Dispose();
                _placesMenu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
