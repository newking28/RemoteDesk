using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed class SysInfoForm : Form
    {
        private const int RequestTimeoutMs = 20000;
        private readonly SessionBase _session;
        private readonly FlatButton _refreshButton;
        private readonly FlatButton _copyButton;
        private readonly FeatListView _list;
        private readonly FeatStatusLabel _status;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _copyValueItem;
        private readonly ToolStripMenuItem _copyRowsItem;
        private readonly List<InfoItem> _items = new List<InfoItem>();
        private bool _loading;
        private bool _ended;

        public SysInfoForm(SessionBase session, string title)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            Theme.ApplyForm(this);
            Text = string.IsNullOrWhiteSpace(title) ? "Thông tin hệ thống" : title;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Theme.S(680, 640);
            MinimumSize = SizeFromClientSize(Theme.S(460, 420));

            var header = new FeatHeaderPanel
            {
                Title = "Thông tin hệ thống",
                Subtitle = "Phần cứng, hệ điều hành và mạng của máy kia",
                Glyph = Glyphs.Info
            };

            _refreshButton = FeatToolUi.MakeButton("Làm mới", Glyphs.Refresh, 128, FlatKind.Secondary);
            _refreshButton.Click += (s, e) => LoadInfo();
            _copyButton = FeatToolUi.MakeButton("Sao chép tất cả", Glyphs.Copy, 176, FlatKind.Secondary);
            _copyButton.Click += (s, e) => CopyAll();
            var toolbar = FeatToolUi.MakeToolbar();
            toolbar.Controls.Add(_refreshButton);
            toolbar.Controls.Add(_copyButton);

            _list = new FeatListView
            {
                Dock = DockStyle.Fill,
                MultiSelect = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                ShowItemToolTips = true,
                SmallImageList = FeatUi.CreateRowHeightImageList(Theme.S(34))
            };
            _list.Columns.Add("Thông tin", Theme.S(230));
            _list.Columns.Add("Giá trị", Theme.S(380));
            _list.ClientSizeChanged += (s, e) => FitValueColumn();
            _list.ItemSelectionChanged += (s, e) => UpdateButtons();

            _menu = Theme.CreateMenu();
            _copyValueItem = Theme.AddItem(_menu.Items, "Sao chép giá trị", Glyphs.Copy, CopySelectedValues);
            _copyRowsItem = Theme.AddItem(_menu.Items, "Sao chép dòng đã chọn", Glyphs.SelectAll, CopySelectedRows, "Ctrl + C");
            Theme.AddItem(_menu.Items, "Sao chép tất cả", Glyphs.Clipboard, CopyAll);
            Theme.AddSeparator(_menu.Items);
            Theme.AddItem(_menu.Items, "Làm mới", Glyphs.Refresh, LoadInfo, "F5");
            _menu.Opening += (s, e) =>
            {
                bool any = _list.SelectedIndices.Count > 0;
                _copyValueItem.Enabled = any;
                _copyRowsItem.Enabled = any;
            };
            _list.ContextMenuStrip = _menu;

            _status = new FeatStatusLabel();

            Controls.Add(FeatToolUi.WrapList(_list));
            Controls.Add(_status);
            Controls.Add(toolbar);
            Controls.Add(header);

            _session.Ended += OnSessionEnded;
            if (_session.IsEnded) _ended = true;
            UpdateButtons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitValueColumn();
            if (_ended) ShowEnded();
            else LoadInfo();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _session.Ended -= OnSessionEnded;
            base.OnFormClosed(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F5:
                    LoadInfo();
                    return true;
                case Keys.Control | Keys.C:
                    if (_list.SelectedIndices.Count > 0) CopySelectedRows();
                    else CopyAll();
                    return true;
                case Keys.Control | Keys.A:
                    _list.BeginUpdate();
                    foreach (ListViewItem item in _list.Items) item.Selected = true;
                    _list.EndUpdate();
                    return true;
                case Keys.Escape:
                    Close();
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _session.Ended -= OnSessionEnded;
                _menu.Dispose();
                _list.SmallImageList?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OnSessionEnded(string reason)
        {
            FeatToolUi.Post(this, () =>
            {
                _ended = true;
                ShowEnded();
            });
        }

        private void ShowEnded()
        {
            UpdateButtons();
            _status.SetMessage(FeatUi.SessionEndText(_session), FeatStatusKind.Error, 0);
        }

        private async void LoadInfo()
        {
            if (_loading || IsDisposed) return;
            if (_ended || !FeatUi.IsSessionUsable(_session))
            {
                _ended = true;
                ShowEnded();
                return;
            }
            _loading = true;
            UpdateButtons();
            _status.SetMessage("Đang tải thông tin hệ thống từ máy kia...", FeatStatusKind.Busy, 0);
            try
            {
                var reader = await _session.Router.Request(new SysInfoMsg(), RequestTimeoutMs);
                if (IsDisposed) return;
                if (FeatReply.TryParse(reader, SysInfoResultMsg.Read, out var result, out var error))
                {
                    Populate(result.Items);
                    _status.SetMessage("Cập nhật lúc " + DateTime.Now.ToString("HH:mm:ss") + " · " + _items.Count + " mục", FeatStatusKind.Normal, 0);
                }
                else
                {
                    _status.SetMessage(error, FeatStatusKind.Error, 0);
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                if (_session.IsEnded) _ended = true;
                _status.SetMessage("Không lấy được thông tin hệ thống: " + FeatUi.Describe(ex), FeatStatusKind.Error, 0);
            }
            finally
            {
                _loading = false;
                if (!IsDisposed) UpdateButtons();
            }
        }

        private void Populate(List<InfoItem> items)
        {
            _items.Clear();
            if (items != null)
            {
                foreach (var item in items)
                {
                    if (item == null) continue;
                    _items.Add(new InfoItem(item.Key ?? "", item.Value ?? ""));
                }
            }
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                foreach (var item in _items)
                {
                    string display = FeatToolUi.SingleLine(item.Value);
                    var row = new ListViewItem(new[] { item.Key, display })
                    {
                        Tag = item,
                        ToolTipText = item.Key + ": " + item.Value
                    };
                    _list.Items.Add(row);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            FitValueColumn();
            UpdateButtons();
        }

        private void FitValueColumn()
        {
            if (_list.Columns.Count < 2) return;
            int width = FeatUi.ListViewInnerWidth(_list) - _list.Columns[0].Width - 1;
            _list.Columns[1].Width = Math.Max(Theme.S(140), width);
        }

        private void UpdateButtons()
        {
            _refreshButton.Enabled = !_loading && !_ended;
            _refreshButton.Text = _loading ? "Đang tải..." : "Làm mới";
            _copyButton.Enabled = _items.Count > 0;
        }

        private IEnumerable<InfoItem> SelectedItems()
        {
            foreach (ListViewItem row in _list.SelectedItems)
            {
                if (row.Tag is InfoItem item) yield return item;
            }
        }

        private void CopySelectedValues()
        {
            var values = SelectedItems().Select(i => i.Value).ToList();
            if (values.Count == 0) return;
            CopyText(string.Join(Environment.NewLine, values), values.Count == 1 ? "Đã sao chép giá trị" : "Đã sao chép " + values.Count + " giá trị");
        }

        private void CopySelectedRows()
        {
            var rows = SelectedItems().Select(i => i.Key + ": " + i.Value).ToList();
            if (rows.Count == 0) return;
            CopyText(string.Join(Environment.NewLine, rows), "Đã sao chép " + rows.Count + " dòng");
        }

        private void CopyAll()
        {
            if (_items.Count == 0) return;
            var sb = new StringBuilder();
            sb.Append(Text).Append(" — ").AppendLine(DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss"));
            foreach (var item in _items) sb.Append(item.Key).Append(": ").AppendLine(item.Value);
            CopyText(sb.ToString(), "Đã sao chép toàn bộ thông tin vào clipboard");
        }

        private void CopyText(string text, string success)
        {
            if (FeatUi.CopyText(text)) _status.SetMessage(success, FeatStatusKind.Success, 3000);
            else _status.SetMessage("Không sao chép được vì clipboard đang bận, vui lòng thử lại", FeatStatusKind.Error, 4000);
        }
    }

    public sealed class ProcessForm : Form
    {
        private const int RefreshIntervalMs = 3000;
        private const int RequestTimeoutMs = 20000;
        private const int ColumnName = 0;
        private const int ColumnPid = 1;
        private const int ColumnCpu = 2;
        private const int ColumnMemory = 3;
        private const int ColumnTitle = 4;
        private const int ColumnSession = 5;
        private static readonly string[] BlankRow = { "", "", "", "", "", "" };

        private readonly SessionBase _session;
        private readonly FeatListView _list;
        private readonly TextBox _search;
        private readonly FlatButton _refreshButton;
        private readonly FlatButton _autoButton;
        private readonly FlatButton _runButton;
        private readonly FlatButton _killButton;
        private readonly FeatStatusLabel _status;
        private readonly Timer _timer;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _killItem;
        private readonly ToolStripMenuItem _copyNameItem;
        private readonly ToolStripMenuItem _copyPidItem;
        private readonly ToolStripMenuItem _copyRowItem;
        private readonly List<ProcInfo> _all = new List<ProcInfo>();
        private readonly List<ProcInfo> _view = new List<ProcInfo>();
        private ListViewItem[] _rows = new ListViewItem[0];
        private int _sortColumn = ColumnCpu;
        private bool _sortDescending = true;
        private bool _loading;
        private bool _busyAction;
        private bool _ended;
        private bool _hasData;
        private DateTime _lastUpdate;
        private string _lastRunInput = "";

        public ProcessForm(SessionBase session, string title)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            Theme.ApplyForm(this);
            Text = string.IsNullOrWhiteSpace(title) ? "Quản lý tiến trình" : title;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Theme.S(1000, 660);
            MinimumSize = SizeFromClientSize(Theme.S(620, 440));

            var header = new FeatHeaderPanel
            {
                Title = "Quản lý tiến trình",
                Subtitle = "Các chương trình đang chạy trên máy kia",
                Glyph = Glyphs.Tools
            };

            _search = new TextBox { Font = Theme.Medium, MaxLength = 200 };
            _search.HandleCreated += (s, e) => FeatUi.SetCueBanner(_search, "Tìm theo tên, PID hoặc tiêu đề cửa sổ...");
            _search.TextChanged += (s, e) => ApplyView();
            _search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && _search.TextLength > 0)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    _search.Clear();
                }
                else if (e.KeyCode == Keys.Down && _view.Count > 0)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    _list.Focus();
                    if (_list.SelectedIndices.Count == 0) _list.SelectedIndices.Add(0);
                }
            };
            var searchFrame = new FeatTextFrame(_search)
            {
                Width = Theme.S(300),
                Height = Theme.S(42),
                Margin = new Padding(0, 0, Theme.S(8), Theme.S(8))
            };

            _refreshButton = FeatToolUi.MakeButton("Làm mới", Glyphs.Refresh, 124, FlatKind.Secondary);
            _refreshButton.Click += (s, e) => RefreshList();
            _autoButton = FeatToolUi.MakeButton("Tự động làm mới (3 giây)", Glyphs.History, 236, FlatKind.Secondary);
            _autoButton.IsToggle = true;
            _autoButton.Checked = true;
            _autoButton.CheckedChanged += (s, e) =>
            {
                if (_autoButton.Checked && !_loading && !_ended) RefreshList();
            };
            _runButton = FeatToolUi.MakeButton("Chạy tác vụ mới...", Glyphs.OpenWindow, 190, FlatKind.Secondary);
            _runButton.Click += (s, e) => RunNewTask();
            _killButton = FeatToolUi.MakeButton("Kết thúc tiến trình", Glyphs.Stop, 196, FlatKind.Danger);
            _killButton.Click += (s, e) => KillSelected();

            var toolbar = FeatToolUi.MakeToolbar();
            toolbar.Controls.AddRange(new Control[] { searchFrame, _refreshButton, _autoButton, _runButton, _killButton });

            _list = new FeatListView
            {
                Dock = DockStyle.Fill,
                MultiSelect = true,
                VirtualMode = true,
                HeaderStyle = ColumnHeaderStyle.Clickable,
                SmallImageList = FeatUi.CreateRowHeightImageList(Theme.S(32))
            };
            _list.Columns.Add("Tên", Theme.S(230));
            _list.Columns.Add("PID", Theme.S(80), HorizontalAlignment.Right);
            _list.Columns.Add("CPU %", Theme.S(80), HorizontalAlignment.Right);
            _list.Columns.Add("RAM", Theme.S(110), HorizontalAlignment.Right);
            _list.Columns.Add("Tiêu đề cửa sổ", Theme.S(320));
            _list.Columns.Add("Phiên", Theme.S(70), HorizontalAlignment.Right);
            _list.RetrieveVirtualItem += OnRetrieveVirtualItem;
            _list.ColumnClick += OnColumnClick;
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.VirtualItemsSelectionRangeChanged += (s, e) => UpdateButtons();
            _list.ClientSizeChanged += (s, e) => FitTitleColumn();
            _list.HandleCreated += (s, e) => FeatUi.SetSortArrow(_list, _sortColumn, _sortDescending ? SortOrder.Descending : SortOrder.Ascending);

            _menu = Theme.CreateMenu();
            _killItem = Theme.AddItem(_menu.Items, "Kết thúc tiến trình", Glyphs.Stop, KillSelected, "Delete");
            Theme.AddSeparator(_menu.Items);
            _copyNameItem = Theme.AddItem(_menu.Items, "Sao chép tên tiến trình", Glyphs.Copy, () => CopySelected(p => p.Name, "tên"));
            _copyPidItem = Theme.AddItem(_menu.Items, "Sao chép PID", Glyphs.Copy, () => CopySelected(p => p.Pid.ToString(CultureInfo.InvariantCulture), "PID"));
            _copyRowItem = Theme.AddItem(_menu.Items, "Sao chép thông tin dòng", Glyphs.SelectAll, () => CopySelected(DescribeRow, "dòng"), "Ctrl + C");
            Theme.AddSeparator(_menu.Items);
            Theme.AddItem(_menu.Items, "Làm mới", Glyphs.Refresh, RefreshList, "F5");
            _menu.Opening += (s, e) =>
            {
                bool any = _list.SelectedIndices.Count > 0;
                _killItem.Enabled = any && !_ended && !_busyAction;
                _copyNameItem.Enabled = any;
                _copyPidItem.Enabled = any;
                _copyRowItem.Enabled = any;
            };
            _list.ContextMenuStrip = _menu;

            _status = new FeatStatusLabel();

            Controls.Add(FeatToolUi.WrapList(_list));
            Controls.Add(_status);
            Controls.Add(toolbar);
            Controls.Add(header);

            _timer = new Timer { Interval = RefreshIntervalMs };
            _timer.Tick += (s, e) => OnTimerTick();

            _session.Ended += OnSessionEnded;
            if (_session.IsEnded) _ended = true;
            UpdateButtons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitTitleColumn();
            FeatUi.SetSortArrow(_list, _sortColumn, _sortDescending ? SortOrder.Descending : SortOrder.Ascending);
            if (_ended)
            {
                ShowEnded();
                return;
            }
            _timer.Start();
            RefreshList();
            _search.Focus();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _session.Ended -= OnSessionEnded;
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                _session.Ended -= OnSessionEnded;
                _menu.Dispose();
                _list.SmallImageList?.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F5:
                    RefreshList();
                    return true;
                case Keys.Control | Keys.F:
                    _search.Focus();
                    _search.SelectAll();
                    return true;
                case Keys.Delete:
                    if (_list.Focused)
                    {
                        KillSelected();
                        return true;
                    }
                    break;
                case Keys.Control | Keys.C:
                    if (_list.Focused)
                    {
                        CopySelected(DescribeRow, "dòng");
                        return true;
                    }
                    break;
                case Keys.Control | Keys.A:
                    if (_list.Focused)
                    {
                        SelectAllRows();
                        return true;
                    }
                    break;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnSessionEnded(string reason)
        {
            FeatToolUi.Post(this, () =>
            {
                _ended = true;
                ShowEnded();
            });
        }

        private void ShowEnded()
        {
            _timer.Stop();
            UpdateButtons();
            _status.SetMessage(FeatUi.SessionEndText(_session), FeatStatusKind.Error, 0);
        }

        private void OnTimerTick()
        {
            if (!_autoButton.Checked || _loading || _busyAction || _ended) return;
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            if (_menu.Visible) return;
            RefreshList();
        }

        private async void RefreshList()
        {
            if (_loading || IsDisposed) return;
            if (_ended || !FeatUi.IsSessionUsable(_session))
            {
                _ended = true;
                ShowEnded();
                return;
            }
            _loading = true;
            UpdateButtons();
            if (!_hasData) _status.SetMessage("Đang tải danh sách tiến trình từ máy kia...", FeatStatusKind.Busy, 0);
            try
            {
                var reader = await _session.Router.Request(new ProcListMsg(), RequestTimeoutMs);
                if (IsDisposed) return;
                if (FeatReply.TryParse(reader, ProcListResultMsg.Read, out var result, out var error))
                {
                    if (result.Processes.Count == 0 && !string.IsNullOrWhiteSpace(result.Error))
                    {
                        _status.SetMessage("Không lấy được danh sách tiến trình: " + result.Error, FeatStatusKind.Error, 0);
                    }
                    else
                    {
                        _all.Clear();
                        foreach (var p in result.Processes)
                        {
                            if (p == null) continue;
                            if (p.Name == null) p.Name = "";
                            if (p.Title == null) p.Title = "";
                            _all.Add(p);
                        }
                        _hasData = true;
                        _lastUpdate = DateTime.Now;
                        ApplyView();
                        if (!string.IsNullOrWhiteSpace(result.Error)) _status.SetMessage(result.Error, FeatStatusKind.Error, 5000);
                    }
                }
                else
                {
                    _status.SetMessage(error, FeatStatusKind.Error, 0);
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                if (_session.IsEnded)
                {
                    _ended = true;
                    ShowEnded();
                }
                else
                {
                    _status.SetMessage("Không lấy được danh sách tiến trình: " + FeatUi.Describe(ex), FeatStatusKind.Error, 0);
                }
            }
            finally
            {
                _loading = false;
                if (!IsDisposed) UpdateButtons();
            }
        }

        private void ApplyView()
        {
            var selectedPids = new HashSet<int>(SelectedProcesses().Select(p => p.Pid));
            int focusedPid = -1;
            int focusedIndex = _list.FocusedItem?.Index ?? -1;
            if (focusedIndex >= 0 && focusedIndex < _view.Count) focusedPid = _view[focusedIndex].Pid;
            string filter = _search.Text.Trim();
            _view.Clear();
            foreach (var p in _all)
            {
                if (Matches(p, filter)) _view.Add(p);
            }
            _view.Sort(Compare);
            _rows = new ListViewItem[_view.Count];
            _list.BeginUpdate();
            try
            {
                bool live = _list.IsHandleCreated;
                if (live && _list.SelectedIndices.Count > 0) _list.SelectedIndices.Clear();
                _list.VirtualListSize = _view.Count;
                if (live && (selectedPids.Count > 0 || focusedPid >= 0))
                {
                    for (int i = 0; i < _view.Count; i++)
                    {
                        int pid = _view[i].Pid;
                        if (selectedPids.Contains(pid)) _list.SelectedIndices.Add(i);
                        if (pid == focusedPid) _list.Items[i].Focused = true;
                    }
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            _list.Invalidate();
            UpdateSummary();
            UpdateButtons();
        }

        private static bool Matches(ProcInfo p, string filter)
        {
            if (filter.Length == 0) return true;
            if (p.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            if (p.Title.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            return p.Pid.ToString(CultureInfo.InvariantCulture).StartsWith(filter, StringComparison.Ordinal);
        }

        private int Compare(ProcInfo a, ProcInfo b)
        {
            int r;
            switch (_sortColumn)
            {
                case ColumnName:
                    r = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                    break;
                case ColumnPid:
                    r = a.Pid.CompareTo(b.Pid);
                    break;
                case ColumnCpu:
                    r = a.CpuPercent.CompareTo(b.CpuPercent);
                    if (r == 0) r = a.MemoryBytes.CompareTo(b.MemoryBytes);
                    break;
                case ColumnMemory:
                    r = a.MemoryBytes.CompareTo(b.MemoryBytes);
                    break;
                case ColumnTitle:
                    r = CompareTitles(a.Title, b.Title);
                    break;
                default:
                    r = a.SessionId.CompareTo(b.SessionId);
                    break;
            }
            if (_sortDescending) r = -r;
            if (r == 0) r = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (r == 0) r = a.Pid.CompareTo(b.Pid);
            return r;
        }

        private int CompareTitles(string a, string b)
        {
            bool emptyA = string.IsNullOrEmpty(a);
            bool emptyB = string.IsNullOrEmpty(b);
            if (emptyA && emptyB) return 0;
            if (emptyA) return _sortDescending ? -1 : 1;
            if (emptyB) return _sortDescending ? 1 : -1;
            return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }

        private void OnRetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= _view.Count || e.ItemIndex >= _rows.Length)
            {
                e.Item = new ListViewItem(BlankRow);
                return;
            }
            var row = _rows[e.ItemIndex];
            if (row == null)
            {
                row = MakeRow(_view[e.ItemIndex]);
                _rows[e.ItemIndex] = row;
            }
            e.Item = row;
        }

        private static ListViewItem MakeRow(ProcInfo p)
        {
            var item = new ListViewItem(new[]
            {
                p.Name,
                p.Pid.ToString(CultureInfo.InvariantCulture),
                FormatCpu(p.CpuPercent),
                Fmt.Bytes(Math.Max(0, p.MemoryBytes)),
                FeatToolUi.SingleLine(p.Title),
                p.SessionId.ToString(CultureInfo.InvariantCulture)
            })
            {
                Tag = p,
                UseItemStyleForSubItems = false
            };
            if (p.CpuPercent >= 50) item.SubItems[ColumnCpu].ForeColor = Theme.Danger;
            else if (p.CpuPercent >= 15) item.SubItems[ColumnCpu].ForeColor = Theme.Warning;
            return item;
        }

        private static string FormatCpu(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.05) return "0";
            return value.ToString("0.0", CultureInfo.CurrentCulture);
        }

        private void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _sortColumn)
            {
                _sortDescending = !_sortDescending;
            }
            else
            {
                _sortColumn = e.Column;
                _sortDescending = e.Column == ColumnCpu || e.Column == ColumnMemory;
            }
            FeatUi.SetSortArrow(_list, _sortColumn, _sortDescending ? SortOrder.Descending : SortOrder.Ascending);
            ApplyView();
        }

        private void FitTitleColumn()
        {
            if (_list.Columns.Count <= ColumnTitle) return;
            int others = 0;
            for (int i = 0; i < _list.Columns.Count; i++)
            {
                if (i != ColumnTitle) others += _list.Columns[i].Width;
            }
            _list.Columns[ColumnTitle].Width = Math.Max(Theme.S(160), FeatUi.ListViewInnerWidth(_list) - others - 1);
        }

        private List<ProcInfo> SelectedProcesses()
        {
            var result = new List<ProcInfo>();
            foreach (int index in _list.SelectedIndices)
            {
                if (index >= 0 && index < _view.Count) result.Add(_view[index]);
            }
            return result;
        }

        private void SelectAllRows()
        {
            _list.BeginUpdate();
            try
            {
                for (int i = 0; i < _view.Count; i++)
                {
                    if (!_list.SelectedIndices.Contains(i)) _list.SelectedIndices.Add(i);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool any = _list.SelectedIndices.Count > 0;
            _refreshButton.Enabled = !_ended && !_loading;
            _runButton.Enabled = !_ended && !_busyAction;
            _killButton.Enabled = !_ended && !_busyAction && any;
            _autoButton.Enabled = !_ended;
            int count = _list.SelectedIndices.Count;
            _killButton.Text = count > 1 ? "Kết thúc " + count + " tiến trình" : "Kết thúc tiến trình";
        }

        private void UpdateSummary()
        {
            if (!_hasData) return;
            long memory = 0;
            foreach (var p in _all) memory += Math.Max(0, p.MemoryBytes);
            var sb = new StringBuilder();
            sb.Append(_all.Count).Append(" tiến trình");
            if (_view.Count != _all.Count) sb.Append(" (đang hiển thị ").Append(_view.Count).Append(')');
            sb.Append(" · Tổng RAM đang dùng ").Append(Fmt.Bytes(memory));
            sb.Append(" · Cập nhật lúc ").Append(_lastUpdate.ToString("HH:mm:ss"));
            _status.SetMessage(sb.ToString(), FeatStatusKind.Normal, -1);
        }

        private static string DescribeRow(ProcInfo p)
        {
            return p.Name + "\tPID " + p.Pid + "\tCPU " + FormatCpu(p.CpuPercent) + "%\tRAM " + Fmt.Bytes(Math.Max(0, p.MemoryBytes)) + "\tPhiên " + p.SessionId + (string.IsNullOrEmpty(p.Title) ? "" : "\t" + p.Title);
        }

        private void CopySelected(Func<ProcInfo, string> describe, string what)
        {
            var selected = SelectedProcesses();
            if (selected.Count == 0) return;
            string text = string.Join(Environment.NewLine, selected.Select(describe));
            if (FeatUi.CopyText(text)) _status.SetMessage("Đã sao chép " + what + " của " + selected.Count + " tiến trình", FeatStatusKind.Success, 3000);
            else _status.SetMessage("Không sao chép được vì clipboard đang bận, vui lòng thử lại", FeatStatusKind.Error, 4000);
        }

        private async void KillSelected()
        {
            var targets = SelectedProcesses();
            if (targets.Count == 0 || _busyAction || _ended) return;
            string message;
            if (targets.Count == 1)
            {
                var p = targets[0];
                message = "Kết thúc tiến trình \"" + p.Name + "\" (PID " + p.Pid + ") trên máy kia?" + Environment.NewLine + Environment.NewLine +
                          "Dữ liệu chưa lưu trong chương trình này có thể bị mất.";
            }
            else
            {
                var names = targets.Take(6).Select(p => "• " + p.Name + " (PID " + p.Pid + ")");
                message = "Kết thúc " + targets.Count + " tiến trình đã chọn trên máy kia?" + Environment.NewLine + Environment.NewLine +
                          string.Join(Environment.NewLine, names) + (targets.Count > 6 ? Environment.NewLine + "• ..." : "") + Environment.NewLine + Environment.NewLine +
                          "Dữ liệu chưa lưu trong các chương trình này có thể bị mất.";
            }
            bool confirmed;
            try
            {
                confirmed = FeatDialog.Confirm(this, "Kết thúc tiến trình", message, targets.Count == 1 ? "Kết thúc" : "Kết thúc tất cả", true);
            }
            catch (Exception ex)
            {
                Log.Warn("Không hiển thị được hộp thoại xác nhận: " + ex.Message);
                if (!IsDisposed) _status.SetMessage("Không hiển thị được hộp thoại xác nhận: " + ex.Message, FeatStatusKind.Error, 6000);
                return;
            }
            if (!confirmed || IsDisposed || _ended) return;
            _busyAction = true;
            UpdateButtons();
            _status.SetMessage(targets.Count == 1 ? "Đang kết thúc " + targets[0].Name + "..." : "Đang kết thúc " + targets.Count + " tiến trình...", FeatStatusKind.Busy, 0);
            int succeeded = 0;
            string lastError = null;
            try
            {
                foreach (var p in targets)
                {
                    try
                    {
                        var reader = await _session.Router.Request(new ProcKillMsg { Pid = p.Pid }, RequestTimeoutMs);
                        var result = ActionResultMsg.Read(reader);
                        if (result.Ok) succeeded++;
                        else lastError = string.IsNullOrWhiteSpace(result.Message) ? "Không kết thúc được " + p.Name : result.Message;
                    }
                    catch (Exception ex)
                    {
                        lastError = FeatUi.Describe(ex);
                        if (_session.IsEnded) break;
                    }
                    if (IsDisposed) return;
                }
            }
            finally
            {
                _busyAction = false;
            }
            if (IsDisposed) return;
            if (succeeded == targets.Count)
            {
                string done = targets.Count == 1 ? "Đã kết thúc " + targets[0].Name + " (PID " + targets[0].Pid + ")" : "Đã kết thúc " + succeeded + " tiến trình";
                _status.SetMessage(done, FeatStatusKind.Success, 4000);
            }
            else if (succeeded == 0)
            {
                _status.SetMessage(lastError ?? "Không kết thúc được tiến trình", FeatStatusKind.Error, 6000);
            }
            else
            {
                _status.SetMessage("Đã kết thúc " + succeeded + "/" + targets.Count + " tiến trình. Lỗi: " + lastError, FeatStatusKind.Error, 6000);
            }
            UpdateButtons();
            if (!_ended) RefreshList();
        }

        private async void RunNewTask()
        {
            if (_busyAction || _ended) return;
            string input;
            try
            {
                input = InputDialog.Show(this, "Chạy tác vụ mới",
                    "Nhập tên chương trình, lệnh hoặc địa chỉ web để mở trên máy kia (ví dụ: notepad, cmd, control, taskmgr hoặc một địa chỉ web bắt đầu bằng https):", _lastRunInput);
            }
            catch (Exception ex)
            {
                Log.Warn("Không hiển thị được hộp thoại chạy tác vụ: " + ex.Message);
                if (!IsDisposed) _status.SetMessage("Không hiển thị được hộp thoại chạy tác vụ: " + ex.Message, FeatStatusKind.Error, 6000);
                return;
            }
            if (string.IsNullOrWhiteSpace(input) || IsDisposed || _ended) return;
            if (!FeatCommandLine.Split(input, out string file, out string arguments)) return;
            _lastRunInput = input.Trim();
            _busyAction = true;
            UpdateButtons();
            _status.SetMessage("Đang chạy \"" + file + "\" trên máy kia...", FeatStatusKind.Busy, 0);
            bool started = false;
            try
            {
                var reader = await _session.Router.Request(new RunCommandMsg { FileName = file, Arguments = arguments }, RequestTimeoutMs);
                if (IsDisposed) return;
                var result = ActionResultMsg.Read(reader);
                started = result.Ok;
                if (result.Ok) _status.SetMessage(string.IsNullOrWhiteSpace(result.Message) ? "Đã chạy \"" + file + "\" trên máy kia" : result.Message, FeatStatusKind.Success, 4000);
                else _status.SetMessage(string.IsNullOrWhiteSpace(result.Message) ? "Không chạy được \"" + file + "\"" : result.Message, FeatStatusKind.Error, 6000);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                _status.SetMessage("Không chạy được lệnh: " + FeatUi.Describe(ex), FeatStatusKind.Error, 6000);
            }
            finally
            {
                _busyAction = false;
                if (!IsDisposed) UpdateButtons();
            }
            if (started)
            {
                try { await Task.Delay(1200); }
                catch (ObjectDisposedException) { return; }
                if (!IsDisposed && !_ended) RefreshList();
            }
        }
    }

    internal enum FeatStatusKind
    {
        Normal,
        Busy,
        Success,
        Error
    }

    internal sealed class FeatStatusLabel : Label
    {
        private readonly Timer _holdTimer = new Timer();
        private string _pendingText;
        private FeatStatusKind _pendingKind;
        private bool _holding;

        public FeatStatusLabel()
        {
            Dock = DockStyle.Bottom;
            Height = Theme.S(36);
            AutoSize = false;
            AutoEllipsis = true;
            UseMnemonic = false;
            TextAlign = ContentAlignment.MiddleLeft;
            Padding = new Padding(Theme.S(14), 0, Theme.S(14), 0);
            BackColor = Theme.SurfaceAlt;
            ForeColor = Theme.TextMuted;
            Font = Theme.Small;
            _holdTimer.Tick += (s, e) =>
            {
                _holdTimer.Stop();
                _holding = false;
                if (_pendingText != null) Apply(_pendingText, _pendingKind);
                _pendingText = null;
            };
        }

        public void SetMessage(string text, FeatStatusKind kind, int holdMs)
        {
            if (IsDisposed) return;
            if (holdMs < 0)
            {
                if (_holding)
                {
                    _pendingText = text;
                    _pendingKind = kind;
                    return;
                }
                Apply(text, kind);
                return;
            }
            _holdTimer.Stop();
            _pendingText = null;
            Apply(text, kind);
            _holding = holdMs > 0;
            if (_holding)
            {
                _holdTimer.Interval = holdMs;
                _holdTimer.Start();
            }
        }

        private void Apply(string text, FeatStatusKind kind)
        {
            Text = text ?? "";
            switch (kind)
            {
                case FeatStatusKind.Success:
                    ForeColor = Theme.Success;
                    break;
                case FeatStatusKind.Error:
                    ForeColor = Theme.Danger;
                    break;
                case FeatStatusKind.Busy:
                    ForeColor = Theme.Accent;
                    break;
                default:
                    ForeColor = Theme.TextMuted;
                    break;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _holdTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static class FeatToolUi
    {
        public static FlatButton MakeButton(string text, string glyph, int width, FlatKind kind)
        {
            return new FlatButton
            {
                Text = text,
                Glyph = glyph,
                Kind = kind,
                Width = Theme.S(width),
                Height = Theme.S(42),
                Margin = new Padding(0, 0, Theme.S(8), Theme.S(8))
            };
        }

        public static FlowLayoutPanel MakeToolbar()
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(Theme.S(12), Theme.S(12), Theme.S(4), Theme.S(4)),
                BackColor = Theme.Back
            };
        }

        public static Control WrapList(ListView list)
        {
            var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(12), Theme.S(4), Theme.S(12), Theme.S(12)), BackColor = Theme.Back };
            var border = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Theme.Border };
            border.Controls.Add(list);
            host.Controls.Add(border);
            return host;
        }

        public static string SingleLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0 && text.IndexOf('\t') < 0) return text;
            var parts = text.Replace("\t", " ").Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" · ", parts.Select(p => p.Trim()).Where(p => p.Length > 0));
        }

        public static void Post(Control control, Action action)
        {
            if (control == null || action == null || control.IsDisposed) return;
            try
            {
                if (control.IsHandleCreated)
                {
                    control.BeginInvoke(new Action(() =>
                    {
                        if (control.IsDisposed) return;
                        try { action(); }
                        catch (Exception ex) { Log.Error("Lỗi cập nhật giao diện", ex); }
                    }));
                }
                else if (Ui.IsInitialized)
                {
                    Ui.Post(() =>
                    {
                        if (!control.IsDisposed) action();
                    });
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
