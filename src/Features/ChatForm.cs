using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed class ChatForm : Form
    {
        private const int MaxInputChars = 20000;
        private const int MaxInputLines = 5;
        private const int EchoDedupMs = 4000;
        private const int MaxPendingEchoes = 16;
        private const int SoundIntervalMs = 3000;
        private const string PromptConnected = "Nhập tin nhắn... Enter để gửi, Shift+Enter để xuống dòng";
        private const string PromptDisconnected = "Đã ngắt kết nối, không thể gửi tin nhắn";
        private static readonly string[] QuickReplies = { "OK", "Chờ một chút", "Cảm ơn", "Bạn thấy màn hình chưa?", "Đã xong", "Vui lòng không dùng chuột" };

        private readonly string _myName;
        private readonly Action<string> _send;
        private readonly int _uiThreadId;
        private readonly SynchronizationContext _uiContext;
        private readonly FeatHeaderPanel _header;
        private readonly FlatButton _pinButton;
        private readonly FlatButton _moreButton;
        private readonly ContextMenuStrip _moreMenu;
        private readonly ToolStripMenuItem _topMostItem;
        private readonly ToolStripMenuItem _soundItem;
        private readonly ToolStripMenuItem _chipsItem;
        private readonly ToolTip _toolTip;
        private readonly FeatChatView _view;
        private readonly ChipPanel _chips;
        private readonly InputBar _inputBar;
        private readonly PromptBox _input;
        private readonly FeatTextFrame _inputFrame;
        private readonly FlatButton _sendButton;
        private readonly int _inputLineHeight;
        private int _unread;
        private bool _connected = true;
        private bool _active;
        private bool _allowClose;
        private bool _showNoActivate;
        private bool _saving;
        private bool _sound = true;
        private long _lastSoundMs = long.MinValue / 2;
        private bool _flashing;
        private readonly List<PendingEcho> _pendingEchoes = new List<PendingEcho>();
        private bool _inputSizing;
        private bool _inputSizeQueued;

        public ChatForm(string title, string myName, Action<string> send)
        {
            _myName = string.IsNullOrWhiteSpace(myName) ? "Bạn" : myName.Trim();
            _send = send;
            _uiThreadId = Thread.CurrentThread.ManagedThreadId;
            _uiContext = SynchronizationContext.Current;
            string caption = string.IsNullOrWhiteSpace(title) ? "Trò chuyện" : title.Trim();

            SuspendLayout();
            Theme.ApplyForm(this);
            Text = caption;
            BackColor = Theme.Surface;
            StartPosition = FormStartPosition.Manual;
            ClientSize = Theme.S(440, 640);
            MinimumSize = Theme.S(360, 440);
            KeyPreview = true;
            ShowInTaskbar = true;

            _toolTip = new ToolTip { ShowAlways = true, InitialDelay = 400 };

            _header = new FeatHeaderPanel
            {
                Title = caption,
                Glyph = Glyphs.Chat,
                Subtitle = "Đã kết nối",
                SubtitleColor = Theme.Success,
                BadgeColor = Theme.Accent,
                RightReserved = Theme.S(104)
            };
            _pinButton = new FlatButton
            {
                Kind = FlatKind.Ghost,
                Glyph = Glyphs.Pin,
                Text = Glyphs.Available ? "" : "Ghim",
                IsToggle = true,
                GlyphSize = 12f,
                Size = Glyphs.Available ? Theme.S(42, 42) : Theme.S(58, 42),
                Radius = 8
            };
            _moreButton = new FlatButton
            {
                Kind = FlatKind.Ghost,
                Glyph = Glyphs.More,
                Text = Glyphs.Available ? "" : "...",
                GlyphSize = 12f,
                Size = Theme.S(42, 42),
                Radius = 8
            };
            _toolTip.SetToolTip(_pinButton, "Luôn hiển thị trên cùng");
            _toolTip.SetToolTip(_moreButton, "Tùy chọn khác");
            _pinButton.CheckedChanged += (s, e) => SetTopMost(_pinButton.Checked);
            _header.Controls.Add(_pinButton);
            _header.Controls.Add(_moreButton);
            _header.Resize += (s, e) => PlaceHeaderButtons();

            _moreMenu = Theme.CreateMenu();
            Theme.AddItem(_moreMenu.Items, "Sao chép toàn bộ cuộc trò chuyện", Glyphs.Copy, () => _view.CopyAll());
            Theme.AddItem(_moreMenu.Items, "Lưu cuộc trò chuyện ra tệp...", Glyphs.Save, SaveConversation);
            Theme.AddItem(_moreMenu.Items, "Xóa lịch sử trò chuyện", Glyphs.Delete, ConfirmClearHistory);
            Theme.AddSeparator(_moreMenu.Items);
            _topMostItem = Theme.AddItem(_moreMenu.Items, "Luôn hiển thị trên cùng", null, () => SetTopMost(!TopMost));
            _soundItem = Theme.AddItem(_moreMenu.Items, "Phát âm thanh khi có tin nhắn mới", null, () => _sound = !_sound);
            _chipsItem = Theme.AddItem(_moreMenu.Items, "Hiện thanh trả lời nhanh", null, () => SetChipsVisible(!_chips.Visible));
            Theme.AddSeparator(_moreMenu.Items);
            Theme.AddItem(_moreMenu.Items, "Cuộn xuống tin nhắn mới nhất", Glyphs.Down, () => _view.ScrollToBottom(true));
            Theme.AddItem(_moreMenu.Items, "Ẩn cửa sổ trò chuyện", Glyphs.Close, () => Close());
            _moreMenu.Opening += (s, e) =>
            {
                _topMostItem.Checked = TopMost;
                _soundItem.Checked = _sound;
                _chipsItem.Checked = _chips.Visible;
            };
            _moreButton.DropDownMenu = _moreMenu;

            _view = new FeatChatView { Dock = DockStyle.Fill };

            _chips = new ChipPanel { Dock = DockStyle.Bottom };
            foreach (string reply in QuickReplies) _chips.AddChip(CreateChip(reply));

            var inputFont = Theme.Font(10.5f);
            _inputLineHeight = Math.Max(1, TextRenderer.MeasureText("Ag", inputFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Height);
            _input = new PromptBox
            {
                Multiline = true,
                AcceptsReturn = true,
                AcceptsTab = false,
                WordWrap = true,
                ScrollBars = ScrollBars.None,
                MaxLength = MaxInputChars,
                Font = inputFont,
                Prompt = PromptConnected
            };
            _inputFrame = new FeatTextFrame(_input);
            _sendButton = new FlatButton
            {
                Kind = FlatKind.Primary,
                Glyph = Glyphs.Send,
                Text = "Gửi",
                Size = Theme.S(92, 44),
                Radius = 8,
                Enabled = false
            };
            _toolTip.SetToolTip(_sendButton, "Gửi tin nhắn (Enter)");
            _inputBar = new InputBar(_inputFrame, _sendButton) { Dock = DockStyle.Bottom };
            _input.KeyDown += OnInputKeyDown;
            _input.TextChanged += (s, e) =>
            {
                UpdateSendEnabled();
                UpdateInputHeight();
            };
            _input.Resize += (s, e) => QueueInputHeight();
            _input.HandleCreated += (s, e) => QueueInputHeight();
            _sendButton.Click += (s, e) => SendFromInput();

            Controls.Add(_view);
            Controls.Add(_chips);
            Controls.Add(_inputBar);
            Controls.Add(_header);
            UpdateInputHeight();
            PlaceHeaderButtons();
            ResumeLayout(true);
        }

        public int UnreadCount => Volatile.Read(ref _unread);

        public event Action UnreadChanged;

        public bool HideOnClose { get; set; } = true;

        public bool IsConnected => _connected;

        protected override bool ShowWithoutActivation => _showNoActivate;

        private bool OnUiThread => Thread.CurrentThread.ManagedThreadId == _uiThreadId;

        private bool UserIsLooking => Visible && _active && WindowState != FormWindowState.Minimized;

        public void AddMessage(string sender, string text, DateTime timeLocal, bool mine)
        {
            if (!OnUiThread)
            {
                PostToUi(() => AddMessage(sender, text, timeLocal, mine));
                return;
            }
            if (IsDisposed || string.IsNullOrEmpty(text)) return;
            if (mine && IsEchoOfOwnMessage(text)) return;
            DateTime time = timeLocal == default(DateTime) ? DateTime.Now : timeLocal.Kind == DateTimeKind.Utc ? timeLocal.ToLocalTime() : timeLocal;
            string name = mine ? (string.IsNullOrWhiteSpace(sender) ? _myName : sender) : sender;
            _view.AddMessage(name, text, time, mine);
            if (!mine) OnIncomingMessage();
        }

        public void AddSystemMessage(string text)
        {
            if (!OnUiThread)
            {
                PostToUi(() => AddSystemMessage(text));
                return;
            }
            if (IsDisposed || string.IsNullOrWhiteSpace(text)) return;
            _view.AddSystem(text, DateTime.Now);
        }

        public void SetConnected(bool connected)
        {
            if (!OnUiThread)
            {
                PostToUi(() => SetConnected(connected));
                return;
            }
            if (IsDisposed || connected == _connected) return;
            _connected = connected;
            ApplyConnectionState();
            _view.AddSystem(connected ? "Đã kết nối lại với máy kia" : "Đã ngắt kết nối với máy kia. Không thể gửi tin nhắn mới.", DateTime.Now);
        }

        public void ShowNoActivate()
        {
            if (!OnUiThread)
            {
                PostToUi(ShowNoActivate);
                return;
            }
            if (IsDisposed) return;
            if (!Visible)
            {
                _showNoActivate = true;
                try { Show(); }
                finally { _showNoActivate = false; }
            }
            else if (WindowState == FormWindowState.Minimized && IsHandleCreated)
            {
                FeatNative.ShowWindow(Handle, FeatNative.SwShowNoActivate);
            }
        }

        public void ShowAndFocus()
        {
            if (!OnUiThread)
            {
                PostToUi(ShowAndFocus);
                return;
            }
            if (IsDisposed) return;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            FocusInput();
        }

        public void MarkAllRead()
        {
            if (!OnUiThread)
            {
                PostToUi(MarkAllRead);
                return;
            }
            ResetUnread();
        }

        public void ClearHistory()
        {
            if (!OnUiThread)
            {
                PostToUi(ClearHistory);
                return;
            }
            if (IsDisposed) return;
            _view.ClearAll();
            ResetUnread();
        }

        public void CloseAndDispose()
        {
            if (!OnUiThread)
            {
                PostToUi(CloseAndDispose);
                return;
            }
            if (IsDisposed) return;
            _allowClose = true;
            if (IsHandleCreated) Close();
            if (!IsDisposed) Dispose();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (StartPosition == FormStartPosition.Manual && Location == Point.Empty) PlaceWindow();
            PlaceHeaderButtons();
            UpdateInputHeight();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _view.ScrollToBottom(false);
            if (!_showNoActivate) FocusInput();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _active = true;
            ResetUnread();
            if (ActiveControl == null) FocusInput();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            _active = false;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (UserIsLooking) ResetUnread();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) _flashing = false;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (_header != null) _header.Title = Text;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            if (e.KeyCode == Keys.PageUp && !e.Control && !e.Alt)
            {
                _view.ScrollPage(-1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.PageDown && !e.Control && !e.Alt)
            {
                _view.ScrollPage(1);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            bool hide = !_allowClose && HideOnClose && e.CloseReason == CloseReason.UserClosing;
            if (hide) e.Cancel = true;
            base.OnFormClosing(e);
            if (hide && e.Cancel)
            {
                _active = false;
                Hide();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _moreMenu.Dispose();
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }

        private void PostToUi(Action action)
        {
            if (action == null) return;
            Action guarded = () =>
            {
                if (IsDisposed) return;
                try { action(); }
                catch (Exception ex) { Log.Error("Lỗi trong cửa sổ trò chuyện", ex); }
            };
            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke(guarded);
                    return;
                }
                if (_uiContext != null)
                {
                    _uiContext.Post(state => guarded(), null);
                    return;
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
            }
            Ui.Post(guarded);
        }

        private FlatButton CreateChip(string text)
        {
            var font = Theme.Font(9.5f);
            var chip = new FlatButton
            {
                Kind = FlatKind.Secondary,
                Text = text,
                Font = font,
                Radius = 17,
                CustomBackColor = Color.FromArgb(240, 246, 253),
                CustomForeColor = Theme.Accent,
                Height = Theme.S(36)
            };
            chip.Width = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(30);
            _toolTip.SetToolTip(chip, "Gửi ngay: " + text);
            chip.Click += (s, e) => SendQuickReply(text);
            return chip;
        }

        private void PlaceHeaderButtons()
        {
            if (_header == null) return;
            int gap = Theme.S(4);
            int right = _header.Width - Theme.S(12);
            _moreButton.Location = new Point(right - _moreButton.Width, (_header.Height - _moreButton.Height) / 2);
            _pinButton.Location = new Point(_moreButton.Left - gap - _pinButton.Width, (_header.Height - _pinButton.Height) / 2);
            _header.RightReserved = _header.Width - _pinButton.Left + Theme.S(4);
        }

        private void PlaceWindow()
        {
            try
            {
                Form owner = Owner;
                Screen screen = owner != null && !owner.IsDisposed ? Screen.FromControl(owner) : Screen.FromPoint(Cursor.Position);
                Rectangle area = screen.WorkingArea;
                int width = Math.Min(Width, area.Width);
                int height = Math.Min(Height, area.Height);
                if (width != Width || height != Height) Size = new Size(width, height);
                int margin = Theme.S(24);
                int x = Math.Max(area.Left, area.Right - width - margin);
                int y = Math.Max(area.Top, area.Bottom - height - margin);
                Location = new Point(x, y);
            }
            catch (Exception ex)
            {
                Log.Warn("Không đặt được vị trí cửa sổ trò chuyện: " + ex.Message);
            }
        }

        private void SetTopMost(bool value)
        {
            if (TopMost != value) TopMost = value;
            if (_pinButton.Checked != value) _pinButton.Checked = value;
        }

        private void SetChipsVisible(bool visible)
        {
            _chips.Visible = visible;
            _inputBar.TopBorder = !visible;
            _inputBar.Invalidate();
        }

        private void ApplyConnectionState()
        {
            _input.Enabled = _connected;
            _input.Prompt = _connected ? PromptConnected : PromptDisconnected;
            _chips.Enabled = _connected;
            _chips.SetActiveLook(_connected);
            UpdateSendEnabled();
            _header.Subtitle = _connected ? "Đã kết nối" : "Đã ngắt kết nối";
            _header.SubtitleColor = _connected ? Theme.Success : Theme.Danger;
            _header.BadgeColor = _connected ? Theme.Accent : Theme.TextMuted;
            _view.EmptySubtitle = _connected ? "Hãy gửi lời chào tới máy kia hoặc chọn một câu trả lời nhanh bên dưới." : "Phiên đã kết thúc nên không thể gửi tin nhắn.";
            if (_connected && UserIsLooking) FocusInput();
        }

        private void UpdateSendEnabled()
        {
            bool enabled = _connected && _input.TextLength > 0 && !string.IsNullOrWhiteSpace(_input.Text);
            if (_sendButton.Enabled != enabled) _sendButton.Enabled = enabled;
        }

        private void FocusInput()
        {
            if (IsDisposed || !_connected || !_input.Enabled) return;
            if (_input.CanFocus && !_input.Focused) _input.Focus();
        }

        private void QueueInputHeight()
        {
            if (_inputSizeQueued || IsDisposed || !IsHandleCreated) return;
            _inputSizeQueued = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _inputSizeQueued = false;
                    if (!IsDisposed) UpdateInputHeight();
                }));
            }
            catch (InvalidOperationException)
            {
                _inputSizeQueued = false;
            }
        }

        private void UpdateInputHeight()
        {
            if (_inputSizing || IsDisposed) return;
            _inputSizing = true;
            try
            {
                int lines = 1;
                if (_input.IsHandleCreated && _input.TextLength > 0)
                {
                    lines = FeatNative.SendMessage(_input.Handle, FeatNative.EmGetLineCount, IntPtr.Zero, IntPtr.Zero).ToInt32();
                }
                lines = Math.Max(1, Math.Min(MaxInputLines, lines));
                int textH = lines * _inputLineHeight;
                int frameH = Math.Max(Theme.S(44), textH + Theme.S(16));
                int top = (frameH - textH) / 2;
                var padding = new Padding(Theme.S(12), top, Theme.S(10), frameH - textH - top);
                if (_inputFrame.Padding != padding) _inputFrame.Padding = padding;
                int barH = frameH + _inputBar.Padding.Vertical;
                if (_inputBar.Height != barH) _inputBar.Height = barH;
            }
            finally
            {
                _inputSizing = false;
            }
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift && !e.Alt)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                SendFromInput();
            }
            else if (e.Control && !e.Alt && e.KeyCode == Keys.A)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                _input.SelectAll();
            }
            else if (e.Control && !e.Alt && e.KeyCode == Keys.Back)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                DeletePreviousWord();
            }
        }

        private void DeletePreviousWord()
        {
            if (_input.SelectionLength > 0)
            {
                _input.SelectedText = "";
                return;
            }
            int caret = _input.SelectionStart;
            if (caret <= 0) return;
            string text = _input.Text;
            int start = Math.Min(caret, text.Length);
            while (start > 0 && char.IsWhiteSpace(text[start - 1])) start--;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            _input.Select(start, caret - start);
            _input.SelectedText = "";
        }

        private void SendFromInput()
        {
            if (!_connected) return;
            string text = (_input.Text ?? "").TrimEnd().TrimStart('\r', '\n');
            if (text.Length == 0)
            {
                FocusInput();
                return;
            }
            if (TrySend(text))
            {
                _input.Clear();
                UpdateInputHeight();
            }
            FocusInput();
        }

        private void SendQuickReply(string text)
        {
            if (!_connected || IsDisposed) return;
            TrySend(text);
        }

        private bool TrySend(string text)
        {
            if (_send == null)
            {
                _view.AddSystem("Không gửi được tin nhắn: kênh trò chuyện chưa sẵn sàng", DateTime.Now);
                return false;
            }
            string echoText = text.Trim();
            long echoStamp = Clock.NowMs;
            RememberEcho(echoText, echoStamp);
            try
            {
                _send(text);
            }
            catch (Exception ex)
            {
                ForgetEcho(echoText, echoStamp);
                Log.Warn("Gửi tin nhắn trò chuyện thất bại: " + ex.Message);
                _view.AddSystem("Không gửi được tin nhắn: " + FeatUi.Describe(ex), DateTime.Now);
                return false;
            }
            if (IsDisposed) return true;
            _view.AddMessage(_myName, text, DateTime.Now, true);
            return true;
        }

        private void RememberEcho(string text, long stamp)
        {
            PruneEchoes(stamp);
            if (_pendingEchoes.Count >= MaxPendingEchoes) _pendingEchoes.RemoveAt(0);
            _pendingEchoes.Add(new PendingEcho { Text = text, Stamp = stamp });
        }

        private void ForgetEcho(string text, long stamp)
        {
            for (int i = _pendingEchoes.Count - 1; i >= 0; i--)
            {
                var echo = _pendingEchoes[i];
                if (echo.Stamp == stamp && ReferenceEquals(echo.Text, text))
                {
                    _pendingEchoes.RemoveAt(i);
                    return;
                }
            }
        }

        private void PruneEchoes(long now)
        {
            int expired = 0;
            while (expired < _pendingEchoes.Count && now - _pendingEchoes[expired].Stamp > EchoDedupMs) expired++;
            if (expired > 0) _pendingEchoes.RemoveRange(0, expired);
        }

        private bool IsEchoOfOwnMessage(string text)
        {
            if (_pendingEchoes.Count == 0) return false;
            PruneEchoes(Clock.NowMs);
            string trimmed = text.Trim();
            for (int i = 0; i < _pendingEchoes.Count; i++)
            {
                if (!string.Equals(_pendingEchoes[i].Text, trimmed, StringComparison.Ordinal)) continue;
                _pendingEchoes.RemoveAt(i);
                return true;
            }
            return false;
        }

        private void OnIncomingMessage()
        {
            if (UserIsLooking) return;
            Interlocked.Increment(ref _unread);
            RaiseUnreadChanged();
            if (Visible && IsHandleCreated && !_flashing)
            {
                _flashing = true;
                Flash(true);
            }
            PlayNotificationSound();
        }

        private void ResetUnread()
        {
            _flashing = false;
            if (IsHandleCreated) Flash(false);
            if (Interlocked.Exchange(ref _unread, 0) != 0) RaiseUnreadChanged();
        }

        private void RaiseUnreadChanged()
        {
            var handler = UnreadChanged;
            if (handler == null) return;
            try { handler(); }
            catch (Exception ex) { Log.Error("Lỗi khi cập nhật số tin nhắn chưa đọc", ex); }
        }

        private void Flash(bool start)
        {
            try
            {
                var info = new FeatNative.FlashInfo
                {
                    Size = (uint)Marshal.SizeOf(typeof(FeatNative.FlashInfo)),
                    Hwnd = Handle,
                    Flags = start ? FeatNative.FlashwTray | FeatNative.FlashwTimerNoForeground : FeatNative.FlashwStop,
                    Count = 0,
                    Timeout = 0
                };
                FeatNative.FlashWindowEx(ref info);
            }
            catch (Exception ex)
            {
                Log.Warn("Không nhấp nháy được cửa sổ trò chuyện: " + ex.Message);
            }
        }

        private void PlayNotificationSound()
        {
            if (!_sound) return;
            long now = Clock.NowMs;
            if (now - _lastSoundMs < SoundIntervalMs) return;
            _lastSoundMs = now;
            try { SystemSounds.Asterisk.Play(); }
            catch (Exception ex) { Log.Warn("Không phát được âm thanh thông báo: " + ex.Message); }
        }

        private void ConfirmClearHistory()
        {
            if (!_view.HasContent)
            {
                _view.ShowToast("Lịch sử trò chuyện đang trống");
                return;
            }
            bool confirmed;
            try
            {
                confirmed = FeatDialog.Confirm(this, "Xóa lịch sử trò chuyện", "Xóa toàn bộ tin nhắn đang hiển thị trong cửa sổ này? Thao tác này không ảnh hưởng tới máy kia và không thể hoàn tác.", "Xóa lịch sử", true);
            }
            catch (Exception ex)
            {
                Log.Warn("Không hiển thị được hộp thoại xác nhận xóa lịch sử: " + ex.Message);
                _view.ShowToast("Không mở được hộp thoại xác nhận");
                return;
            }
            if (confirmed && !IsDisposed) ClearHistory();
        }

        private void SaveConversation()
        {
            if (_saving)
            {
                _view.ShowToast("Đang lưu cuộc trò chuyện...");
                return;
            }
            if (!_view.HasContent)
            {
                _view.ShowToast("Chưa có nội dung để lưu");
                return;
            }
            string path;
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "Lưu cuộc trò chuyện";
                dialog.Filter = "Tệp văn bản (*.txt)|*.txt|Tất cả các tệp (*.*)|*.*";
                dialog.DefaultExt = "txt";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                dialog.FileName = SafeFileName("Trò chuyện - " + Text + " - " + DateTime.Now.ToString("yyyyMMdd_HHmm")) + ".txt";
                try { dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }
                catch (Exception ex) { Log.Warn("Không xác định được thư mục Tài liệu: " + ex.Message); }
                try
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không mở được hộp thoại lưu tệp: " + ex.Message);
                    _view.ShowToast("Không mở được hộp thoại lưu tệp");
                    return;
                }
                if (IsDisposed) return;
                path = dialog.FileName;
            }
            string content = "Cuộc trò chuyện: " + Text + Environment.NewLine
                + "Xuất lúc: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss") + Environment.NewLine + Environment.NewLine
                + _view.ExportText() + Environment.NewLine;
            _saving = true;
            Task.Run(() => File.WriteAllText(path, content, new UTF8Encoding(true))).ContinueWith(task =>
            {
                Exception error = task.Exception;
                PostToUi(() =>
                {
                    _saving = false;
                    if (error != null)
                    {
                        Log.Warn("Không lưu được cuộc trò chuyện: " + FeatUi.Describe(error));
                        _view.AddSystem("Không lưu được cuộc trò chuyện: " + FeatUi.Describe(error), DateTime.Now);
                    }
                    else
                    {
                        _view.ShowToast("Đã lưu cuộc trò chuyện");
                    }
                });
            }, TaskScheduler.Default);
        }

        private static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            string result = sb.ToString().Trim();
            if (result.Length > 120) result = result.Substring(0, 120).Trim();
            return result.Length == 0 ? "Tro-chuyen" : result;
        }

        private struct PendingEcho
        {
            public string Text;
            public long Stamp;
        }

        private sealed class PromptBox : TextBox
        {
            private string _prompt = "";

            public string Prompt
            {
                get => _prompt;
                set
                {
                    _prompt = value ?? "";
                    Invalidate();
                }
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                bool paint = m.Msg == FeatNative.WmPaint;
                bool print = m.Msg == FeatNative.WmPrintClient && m.WParam != IntPtr.Zero;
                if (!paint && !print) return;
                if (_prompt.Length == 0 || TextLength != 0) return;
                DrawPrompt(print ? m.WParam : IntPtr.Zero);
            }

            protected override void OnTextChanged(EventArgs e)
            {
                base.OnTextChanged(e);
                if (TextLength <= 1) Invalidate();
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                Invalidate();
            }

            protected override void OnGotFocus(EventArgs e)
            {
                base.OnGotFocus(e);
                Invalidate();
            }

            protected override void OnLostFocus(EventArgs e)
            {
                base.OnLostFocus(e);
                Invalidate();
            }

            private void DrawPrompt(IntPtr hdc)
            {
                if (!IsHandleCreated) return;
                try
                {
                    Rectangle rect = ClientRectangle;
                    var native = new FeatNative.NativeRect();
                    FeatNative.SendMessage(Handle, FeatNative.EmGetRect, IntPtr.Zero, ref native);
                    if (native.Right > native.Left && native.Bottom > native.Top) rect = Rectangle.FromLTRB(native.Left, native.Top, native.Right, native.Bottom);
                    using (var g = hdc == IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(hdc))
                    {
                        TextRenderer.DrawText(g, _prompt, Font, rect, Enabled ? Theme.TextMuted : Color.FromArgb(150, 156, 164),
                            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Không vẽ được gợi ý ô nhập tin nhắn: " + ex.Message);
                }
            }
        }

        private sealed class InputBar : Control
        {
            private readonly Control _frame;
            private readonly Control _button;
            private bool _topBorder;

            public InputBar(Control frame, Control button)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                _frame = frame ?? throw new ArgumentNullException(nameof(frame));
                _button = button ?? throw new ArgumentNullException(nameof(button));
                TabStop = false;
                BackColor = Theme.Surface;
                Padding = new Padding(Theme.S(12), Theme.S(8), Theme.S(12), Theme.S(12));
                Controls.Add(frame);
                Controls.Add(button);
            }

            public bool TopBorder
            {
                get => _topBorder;
                set => _topBorder = value;
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (_frame == null || _button == null) return;
                int gap = Theme.S(8);
                int frameW = Math.Max(Theme.S(60), Width - Padding.Horizontal - gap - _button.Width);
                int frameH = Math.Max(1, Height - Padding.Vertical);
                _frame.Bounds = new Rectangle(Padding.Left, Padding.Top, frameW, frameH);
                _button.Location = new Point(Padding.Left + frameW + gap, Padding.Top + frameH - _button.Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                if (!_topBorder) return;
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
            }
        }

        private sealed class ChipPanel : Control
        {
            private readonly List<FlatButton> _chips = new List<FlatButton>();
            private readonly List<FlatButton> _hidden = new List<FlatButton>();
            private readonly FlatButton _more;
            private readonly ContextMenuStrip _moreMenu;
            private bool _arranging;

            public ChipPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                BackColor = Theme.Surface;
                _moreMenu = Theme.CreateMenu();
                _moreMenu.Opening += OnMoreOpening;
                var font = Theme.Font(9.5f);
                _more = new FlatButton
                {
                    Kind = FlatKind.Secondary,
                    Text = "Thêm",
                    Font = font,
                    Radius = 17,
                    ShowDropArrow = true,
                    CustomBackColor = Color.FromArgb(240, 246, 253),
                    CustomForeColor = Theme.Accent,
                    Height = Theme.S(36),
                    DropDownMenu = _moreMenu,
                    Visible = false
                };
                _more.Width = TextRenderer.MeasureText("Thêm", font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Theme.S(46);
                Controls.Add(_more);
                Padding = new Padding(Theme.S(12), Theme.S(10), Theme.S(12), Theme.S(4));
                AutoSize = true;
            }

            public void SetActiveLook(bool active)
            {
                var back = active ? Color.FromArgb(240, 246, 253) : Theme.SurfaceAlt;
                var fore = active ? Theme.Accent : Color.FromArgb(150, 156, 164);
                foreach (var chip in _chips)
                {
                    chip.CustomBackColor = back;
                    chip.CustomForeColor = fore;
                    chip.Invalidate();
                }
                _more.CustomBackColor = back;
                _more.CustomForeColor = fore;
                _more.Invalidate();
            }

            public void AddChip(FlatButton chip)
            {
                if (chip == null) return;
                _chips.Add(chip);
                Controls.Add(chip);
                PerformLayout();
            }

            public override Size GetPreferredSize(Size proposedSize)
            {
                int width = proposedSize.Width > 1 && proposedSize.Width < int.MaxValue / 2 ? proposedSize.Width : Math.Max(Width, Theme.S(240));
                int rowH = _more.Height;
                for (int i = 0; i < _chips.Count; i++) rowH = Math.Max(rowH, _chips[i].Height);
                return new Size(width, _chips.Count == 0 ? 0 : Padding.Top + rowH + Padding.Bottom);
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (_arranging) return;
                _arranging = true;
                try { Arrange(); }
                finally { _arranging = false; }
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                for (int i = 0; i < Controls.Count; i++) Controls[i].Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _moreMenu.Opening -= OnMoreOpening;
                    ClearMenu();
                    _moreMenu.Dispose();
                }
                base.Dispose(disposing);
            }

            private void Arrange()
            {
                int gap = Theme.S(8);
                int left = Padding.Left;
                int right = Math.Max(left + 1, Width - Padding.Right);
                int y = Padding.Top;
                int total = 0;
                for (int i = 0; i < _chips.Count; i++) total += _chips[i].Width + (i > 0 ? gap : 0);
                bool overflow = left + total > right;
                int limit = overflow ? right - _more.Width - gap : right;
                int x = left;
                bool hiding = false;
                _hidden.Clear();
                for (int i = 0; i < _chips.Count; i++)
                {
                    var chip = _chips[i];
                    if (!hiding && (x + chip.Width <= limit || (i == 0 && !overflow)))
                    {
                        var location = new Point(x, y);
                        if (chip.Location != location) chip.Location = location;
                        chip.Visible = true;
                        x += chip.Width + gap;
                    }
                    else
                    {
                        hiding = true;
                        chip.Visible = false;
                        _hidden.Add(chip);
                    }
                }
                if (_hidden.Count > 0)
                {
                    var location = new Point(x, y);
                    if (_more.Location != location) _more.Location = location;
                    _more.Visible = true;
                }
                else
                {
                    _more.Visible = false;
                }
            }

            private void OnMoreOpening(object sender, CancelEventArgs e)
            {
                ClearMenu();
                if (_hidden.Count == 0 || !Enabled)
                {
                    e.Cancel = true;
                    return;
                }
                foreach (var chip in _hidden)
                {
                    var target = chip;
                    Theme.AddItem(_moreMenu.Items, target.Text, Glyphs.Send, () => target.PerformClick());
                }
            }

            private void ClearMenu()
            {
                var items = new List<ToolStripItem>();
                foreach (ToolStripItem item in _moreMenu.Items) items.Add(item);
                _moreMenu.Items.Clear();
                foreach (var item in items) item.Dispose();
            }
        }
    }
}
