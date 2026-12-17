using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    public sealed partial class MainForm : Form
    {
        internal static bool HeadlessMode;

        private readonly AppConfig _config;
        private readonly IHostController _originalHost;
        private readonly MainSerialQueue _commands = new MainSerialQueue("lệnh máy chủ");
        private readonly MainRelayHost _relayHost = new MainRelayHost();
        private readonly ToolTip _toolTip;
        private volatile bool _exiting;
        private bool _shutdownDone;
        private bool _allowVisible;
        private bool _trayHintShown;
        private bool _layingOut;
        private bool _showFixedLine;
        private bool _showServiceLine;
        private bool _passwordHidden;
        private int _clockTicks;
        private string _relaySnapshot = "";
        private string _nameSnapshot = "";
        private string _idSnapshot = "";
        private List<string> _localAddresses = new List<string>();
        private bool _addressQueryRunning;
        private bool _addressQueryPending;
        private bool _addressesKnown;
        private bool _networkHandlerAttached;
        private MainSettingsForm _settingsForm;

        private MainHeaderBar _header;
        private MainChip _statusChip;
        private FlatButton _settingsButton;
        private FlatButton _aboutButton;
        private MainSurface _surface;
        private MainCard _hostCard;
        private MainCard _connectCard;
        private Label _idCaption;
        private MainBigText _idText;
        private FlatButton _copyIdButton;
        private Label _passwordCaption;
        private MainBigText _passwordText;
        private FlatButton _regenerateButton;
        private FlatButton _revealButton;
        private MainNote _fixedPasswordLine;
        private MainNote _lanLine;
        private MainNote _serviceLine;
        private FlatButton _copyBothButton;
        private MainInputBox _targetInput;
        private MainInputBox _passwordInput;
        private FlatButton _passwordEyeButton;
        private MainSegmented _modeSelector;
        private MainCheck _saveToBookCheck;
        private FlatButton _connectButton;
        private MainSegmented _tabs;
        private MainCardList _list;
        private MainInputBox _searchBox;
        private FlatButton _addContactButton;
        private FlatButton _clearRecentButton;
        private FlatButton _lanRefreshButton;
        private Label _lanStatusLabel;
        private FlatButton _disconnectAllButton;
        private MainToast _toast;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private ToolStripItem _trayDisconnectItem;
        private ToolStripItem _trayDisconnectSeparator;
        private WinTimer _clockTimer;
        private WinTimer _presenceTimer;
        private WinTimer _probeTimer;
        private WinTimer _saveTimer;
        private WinTimer _addressTimer;

        public MainForm(AppConfig config, IHostController host, bool startMinimized)
        {
            _config = config ?? AppConfig.Load();
            _originalHost = host;
            _hostChatInbox = new MainChatInbox("phiên điều khiển máy này", DeliverHostChats);
            _allowVisible = !startMinimized;
            if (!Ui.IsInitialized)
            {
                var marshal = new Control();
                marshal.CreateControl();
                Ui.Init(marshal);
            }
            Theme.ApplyForm(this);
            Text = "RemoteDesk";
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            _toolTip = new ToolTip { InitialDelay = 450, ReshowDelay = 150, AutoPopDelay = 10000, ShowAlways = true };
            BuildInterface();
            ApplyInitialBounds();
            CreateTrayIcon();
            CreateTimers();
            UpdateSnapshots();
            if (!string.IsNullOrWhiteSpace(_config.LastTarget)) _targetInput.Text = MainText.DisplayTarget(_config.LastTarget);
            _tabs.SelectedIndex = _config.AddressBook.Count == 0 && _config.Recent.Count > 0 ? 1 : 0;
            if (host != null) AttachHost(host, false);
            else
            {
                RefreshHostState();
                EnsureHostRunning();
            }
            RebuildList();
            UpdateToolbarState();
            LayoutHeader();
            LayoutSurface();
            RefreshLocalAddresses();
            try
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
                _networkHandlerAttached = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Không theo dõi được thay đổi mạng: " + ex.Message);
            }
            if (!HeadlessMode)
            {
                SingleInstance.ListenForActivation(ActivateFromAnotherInstance);
                SingleInstance.ListenForExit(ExitForAnotherInstance);
            }
            if (_config.RunRelayServer) _relayHost.Apply(true, _config.RelayServerPort);
            Ui.Post(() =>
            {
                if (_exiting) return;
                QueryPresence();
            });
        }

        private void BuildInterface()
        {
            SuspendLayout();
            _header = new MainHeaderBar { Text = "RemoteDesk", Dock = DockStyle.Top };
            _statusChip = new MainChip { Text = "Đang khởi động...", DotColor = Theme.Warning };
            _statusChip.Click += (s, e) => ShowStatusDetails();
            _settingsButton = MainUiKit.Button("Cài đặt", Glyphs.Settings, FlatKind.Ghost, 40);
            _settingsButton.Click += (s, e) => OpenSettings(0);
            _aboutButton = MainUiKit.Button("Giới thiệu", Glyphs.Info, FlatKind.Ghost, 40);
            _aboutButton.Click += (s, e) => OpenAbout();
            _header.Controls.Add(_statusChip);
            _header.Controls.Add(_settingsButton);
            _header.Controls.Add(_aboutButton);
            _header.Resize += (s, e) => LayoutHeader();
            _surface = new MainSurface { Dock = DockStyle.Fill, AutoScroll = true };
            BuildHostCard();
            BuildConnectCard();
            BuildTabsArea();
            _surface.Controls.Add(_hostCard);
            _surface.Controls.Add(_connectCard);
            _surface.Controls.Add(_tabs);
            _surface.Controls.Add(_searchBox);
            _surface.Controls.Add(_addContactButton);
            _surface.Controls.Add(_clearRecentButton);
            _surface.Controls.Add(_lanStatusLabel);
            _surface.Controls.Add(_lanRefreshButton);
            _surface.Controls.Add(_disconnectAllButton);
            _surface.Controls.Add(_list);
            _surface.Resize += (s, e) => LayoutSurface();
            _toast = new MainToast();
            Controls.Add(_surface);
            Controls.Add(_header);
            Controls.Add(_toast);
            _toast.BringToFront();
            ResumeLayout(false);
        }

        private void BuildHostCard()
        {
            _hostCard = new MainCard { Title = "Cho phép điều khiển máy này", TitleGlyph = Glyphs.Shield };
            _idCaption = MainUiKit.Caption("ID của bạn");
            _idText = new MainBigText { MaxPoints = 28f, MinPoints = 13f, LetterSpacing = Theme.S(1), Text = "—", Cursor = Cursors.Hand, BackColor = Theme.Surface };
            _idText.Click += (s, e) => CopyId();
            _toolTip.SetToolTip(_idText, "Chạm để sao chép ID");
            _copyIdButton = MainUiKit.IconButton(Glyphs.Copy, "Chép", FlatKind.Ghost);
            _copyIdButton.Click += (s, e) => CopyId();
            _toolTip.SetToolTip(_copyIdButton, "Sao chép ID");
            _passwordCaption = MainUiKit.Caption("Mật khẩu");
            _passwordText = new MainBigText { MaxPoints = 22f, MinPoints = 11f, LetterSpacing = Theme.S(1), Text = "—", TextColor = Theme.Accent, BackColor = Theme.Surface };
            _regenerateButton = MainUiKit.IconButton(Glyphs.Refresh, "Đổi", FlatKind.Ghost);
            _regenerateButton.Click += (s, e) => RegeneratePassword();
            _toolTip.SetToolTip(_regenerateButton, "Đổi mật khẩu");
            _revealButton = MainUiKit.IconButton(Glyphs.Eye, "Ẩn", FlatKind.Ghost);
            _revealButton.Click += (s, e) => TogglePasswordHidden();
            _toolTip.SetToolTip(_revealButton, "Hiện/ẩn mật khẩu");
            _fixedPasswordLine = new MainNote("Mật khẩu cố định: đang bật", Theme.Success, Theme.Font(9.5f, FontStyle.Bold)) { Glyph = Glyphs.Lock, Visible = false };
            _lanLine = new MainNote("IP trong LAN: đang kiểm tra...", Theme.TextMuted, Theme.Small) { Glyph = Glyphs.Network };
            _serviceLine = new MainNote("Đang chạy dưới dạng dịch vụ — hỗ trợ màn hình UAC/khóa máy", Theme.Accent, Theme.Small) { Glyph = Glyphs.Shield, Visible = false };
            _copyBothButton = MainUiKit.Button("Sao chép ID và mật khẩu", Glyphs.Copy, FlatKind.Secondary, 42);
            _copyBothButton.Click += (s, e) => CopyIdAndPassword();
            _hostCard.Controls.Add(_idCaption);
            _hostCard.Controls.Add(_idText);
            _hostCard.Controls.Add(_copyIdButton);
            _hostCard.Controls.Add(_passwordCaption);
            _hostCard.Controls.Add(_passwordText);
            _hostCard.Controls.Add(_regenerateButton);
            _hostCard.Controls.Add(_revealButton);
            _hostCard.Controls.Add(_fixedPasswordLine);
            _hostCard.Controls.Add(_lanLine);
            _hostCard.Controls.Add(_serviceLine);
            _hostCard.Controls.Add(_copyBothButton);
        }

        private void BuildConnectCard()
        {
            _connectCard = new MainCard { Title = "Điều khiển máy tính khác", TitleGlyph = Glyphs.Laptop };
            _targetInput = new MainInputBox(15f) { Placeholder = "ID đối tác hoặc địa chỉ IP", Height = Theme.S(52) };
            _targetInput.Box.MaxLength = 255;
            var dropButton = _targetInput.AddButton(Glyphs.Down, "▾", ShowTargetMenu);
            _toolTip.SetToolTip(dropButton, "Chọn máy đã kết nối gần đây hoặc trong danh bạ");
            var targetPad = _targetInput.AddButton(Glyphs.Keyboard, "123", () => ToggleKeypad(_targetInput, true));
            _toolTip.SetToolTip(targetPad, "Bàn phím số trên màn hình");
            _targetInput.Box.TextChanged += (s, e) => OnTargetTextChanged();
            _targetInput.Box.Leave += (s, e) => FormatTargetInput();
            _passwordInput = new MainInputBox(13f, true) { Placeholder = "Mật khẩu của đối tác", Height = Theme.S(48) };
            _passwordInput.Box.MaxLength = 128;
            _passwordEyeButton = _passwordInput.AddButton(Glyphs.Eye, "Hiện", TogglePartnerPasswordVisible);
            _toolTip.SetToolTip(_passwordEyeButton, "Hiện/ẩn mật khẩu");
            var passwordPad = _passwordInput.AddButton(Glyphs.Keyboard, "ABC", () => ToggleKeypad(_passwordInput, false));
            _toolTip.SetToolTip(passwordPad, "Bàn phím trên màn hình");
            _modeSelector = new MainSegmented { Height = Theme.S(42), GlyphThreshold = 112 };
            _modeSelector.AddSegment("Điều khiển", Glyphs.Mouse);
            _modeSelector.AddSegment("Chỉ xem", Glyphs.Eye);
            _modeSelector.AddSegment("Truyền file", Glyphs.Folder);
            _modeSelector.AddSegment("Chat", Glyphs.Chat);
            _saveToBookCheck = new MainCheck("Lưu vào danh bạ", false) { BackColor = Theme.Surface };
            _connectButton = new FlatButton
            {
                Text = "Kết nối",
                Kind = FlatKind.Primary,
                Glyph = Glyphs.Forward,
                GlyphSize = 13f,
                Font = Theme.Font(12f, FontStyle.Bold),
                Height = Theme.S(50),
                Radius = 10
            };
            _connectButton.Click += (s, e) => ConnectFromInputs();
            _connectCard.Controls.Add(_targetInput);
            _connectCard.Controls.Add(_passwordInput);
            _connectCard.Controls.Add(_modeSelector);
            _connectCard.Controls.Add(_saveToBookCheck);
            _connectCard.Controls.Add(_connectButton);
        }

        private void BuildTabsArea()
        {
            _tabs = new MainSegmented { Height = Theme.S(44), GlyphThreshold = 132, TrackColor = Color.FromArgb(226, 230, 237) };
            _tabs.AddSegment("Danh bạ", Glyphs.Contact);
            _tabs.AddSegment("Gần đây", Glyphs.History);
            _tabs.AddSegment("Mạng LAN", Glyphs.Network);
            _tabs.AddSegment("Phiên đang mở", Glyphs.People);
            _tabs.SelectedIndexChanged += (s, e) => OnTabChanged();
            _list = new MainCardList { BackColor = Theme.Back };
            _list.ItemActivated += OnListItemActivated;
            _list.ActionClicked += OnListActionClicked;
            _list.ItemContextRequested += OnListContextRequested;
            _searchBox = new MainInputBox(10.5f) { Placeholder = "Tìm kiếm...", Height = Theme.S(40) };
            _searchBox.Box.TextChanged += (s, e) => RebuildList();
            _addContactButton = MainUiKit.Button("Thêm", Glyphs.Add, FlatKind.Primary, 40);
            _addContactButton.Click += (s, e) => AddContact(null, null);
            _clearRecentButton = MainUiKit.Button("Xóa lịch sử", Glyphs.Delete, FlatKind.Secondary, 40);
            _clearRecentButton.Click += (s, e) => ClearRecent();
            _lanRefreshButton = MainUiKit.Button("Làm mới", Glyphs.Refresh, FlatKind.Secondary, 40);
            _lanRefreshButton.Click += (s, e) => SearchLan(true);
            _lanStatusLabel = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Small,
                ForeColor = Theme.TextMuted,
                BackColor = Theme.Back,
                TextAlign = ContentAlignment.MiddleRight,
                UseMnemonic = false
            };
            _disconnectAllButton = MainUiKit.Button("Ngắt tất cả", Glyphs.Close, FlatKind.Danger, 40);
            _disconnectAllButton.Click += (s, e) => DisconnectEverything();
        }

        private void ApplyInitialBounds()
        {
            Rectangle work;
            try { work = Screen.PrimaryScreen.WorkingArea; }
            catch { work = new Rectangle(0, 0, Theme.S(1280), Theme.S(720)); }
            int minWidth = Math.Min(Theme.S(720), work.Width);
            int minHeight = Math.Min(Theme.S(520), work.Height);
            MinimumSize = new Size(minWidth, minHeight);
            int width = Math.Max(minWidth, Math.Min(Theme.S(980), work.Width * 94 / 100));
            int height = Math.Max(minHeight, Math.Min(Theme.S(690), work.Height * 94 / 100));
            Size = new Size(width, height);
            Location = new Point(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2);
        }

        private void CreateTimers()
        {
            _clockTimer = new WinTimer { Interval = 1000 };
            _clockTimer.Tick += (s, e) => OnClockTick();
            _clockTimer.Start();
            _presenceTimer = new WinTimer { Interval = 30000 };
            _presenceTimer.Tick += (s, e) => QueryPresence();
            _presenceTimer.Start();
            _probeTimer = new WinTimer { Interval = 20000 };
            _probeTimer.Tick += (s, e) => ProbeAgent();
            _probeTimer.Start();
            _saveTimer = new WinTimer { Interval = 450 };
            _saveTimer.Tick += (s, e) =>
            {
                _saveTimer.Stop();
                SaveConfigNow();
            };
            _addressTimer = new WinTimer { Interval = 1500 };
            _addressTimer.Tick += (s, e) =>
            {
                _addressTimer.Stop();
                RefreshLocalAddresses();
            };
        }

        private void CreateTrayIcon()
        {
            if (HeadlessMode) return;
            _trayMenu = Theme.CreateMenu();
            var open = Theme.AddItem(_trayMenu.Items, "Mở RemoteDesk", Glyphs.OpenWindow, ShowMainWindow);
            open.Font = Theme.Font(11f, FontStyle.Bold);
            Theme.AddItem(_trayMenu.Items, "Sao chép ID", Glyphs.Copy, CopyId);
            Theme.AddItem(_trayMenu.Items, "Sao chép ID và mật khẩu", Glyphs.Copy, CopyIdAndPassword);
            _trayDisconnectSeparator = new ToolStripSeparator();
            _trayMenu.Items.Add(_trayDisconnectSeparator);
            _trayDisconnectItem = Theme.AddItem(_trayMenu.Items, "Ngắt tất cả phiên", Glyphs.Close, DisconnectEverything);
            Theme.AddSeparator(_trayMenu.Items);
            Theme.AddItem(_trayMenu.Items, "Thoát", Glyphs.Power, RequestExit);
            _trayMenu.Opening += (s, e) =>
            {
                bool any = ActiveSessionCount() > 0;
                _trayDisconnectItem.Visible = any;
                _trayDisconnectSeparator.Visible = any;
            };
            _tray = new NotifyIcon { Text = "RemoteDesk", ContextMenuStrip = _trayMenu };
            try { _tray.Icon = AppIcon.Icon; }
            catch (Exception ex) { Log.Warn("Không tạo được biểu tượng khay: " + ex.Message); }
            _tray.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowMainWindow();
            };
            _tray.BalloonTipClicked += (s, e) => ShowMainWindow();
            _tray.Visible = true;
        }

        private void UpdateSnapshots()
        {
            Volatile.Write(ref _relaySnapshot, (_config.RelayServer ?? "").Trim());
            Volatile.Write(ref _nameSnapshot, _config.DisplayName ?? "");
            Volatile.Write(ref _idSnapshot, CurrentId() ?? _config.Id ?? "");
        }

        private void LayoutHeader()
        {
            if (_header == null || _aboutButton == null) return;
            int h = _header.Height;
            int right = _header.Width - Theme.S(14);
            _aboutButton.Location = new Point(right - _aboutButton.Width, (h - _aboutButton.Height) / 2);
            _settingsButton.Location = new Point(_aboutButton.Left - Theme.S(4) - _settingsButton.Width, (h - _settingsButton.Height) / 2);
            int chipLeft = _header.TitleRight + Theme.S(14);
            int chipMax = _settingsButton.Left - Theme.S(12) - chipLeft;
            int chipWidth = Math.Min(_statusChip.PreferredWidth, chipMax);
            _statusChip.Visible = chipWidth >= Theme.S(64);
            _statusChip.Bounds = new Rectangle(chipLeft, (h - _statusChip.Height) / 2, Math.Max(Theme.S(64), chipWidth), _statusChip.Height);
        }

        private void LayoutSurface()
        {
            if (_layingOut || _surface == null || _list == null || _surface.Width <= 0 || _surface.Height <= 0) return;
            _layingOut = true;
            _surface.SuspendLayout();
            try
            {
                int fullWidth = _surface.Width;
                int viewport = _surface.Height;
                int needed = ArrangeSurface(fullWidth, viewport, Point.Empty);
                bool scroll = needed > viewport;
                int width = scroll ? fullWidth - SystemInformation.VerticalScrollBarWidth : fullWidth;
                var minSize = scroll ? new Size(0, ArrangeSurface(width, viewport, Point.Empty)) : Size.Empty;
                if (_surface.AutoScrollMinSize != minSize) _surface.AutoScrollMinSize = minSize;
                ArrangeSurface(width, viewport, _surface.AutoScrollPosition);
                MainCard.FitTitles(_hostCard, _connectCard);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi sắp xếp giao diện", ex);
            }
            finally
            {
                _surface.ResumeLayout(true);
                _layingOut = false;
            }
            _surface.Invalidate();
        }

        private int ArrangeSurface(int width, int viewport, Point origin)
        {
            int pad = Theme.S(20);
            int gap = Theme.S(16);
            int contentWidth = Math.Max(Theme.S(320), width - pad * 2);
            bool stacked = contentWidth < Theme.S(640);
            int y = pad;
            if (stacked)
            {
                int hostHeight = ArrangeHostCard(contentWidth, -1);
                ArrangeHostCard(contentWidth, hostHeight);
                _hostCard.Bounds = new Rectangle(origin.X + pad, origin.Y + y, contentWidth, hostHeight);
                y += hostHeight + gap;
                int connectHeight = ArrangeConnectCard(contentWidth);
                _connectCard.Bounds = new Rectangle(origin.X + pad, origin.Y + y, contentWidth, connectHeight);
                y += connectHeight + gap;
            }
            else
            {
                int hostWidth = (contentWidth - gap) * 46 / 100;
                int connectWidth = contentWidth - gap - hostWidth;
                int hostHeight = ArrangeHostCard(hostWidth, -1);
                int connectHeight = ArrangeConnectCard(connectWidth);
                int rowHeight = Math.Max(hostHeight, connectHeight);
                ArrangeHostCard(hostWidth, rowHeight);
                _hostCard.Bounds = new Rectangle(origin.X + pad, origin.Y + y, hostWidth, rowHeight);
                _connectCard.Bounds = new Rectangle(origin.X + pad + hostWidth + gap, origin.Y + y, connectWidth, rowHeight);
                y += rowHeight + gap + Theme.S(4);
            }
            int rowH = Theme.S(44);
            var tools = ToolbarControls();
            int toolsWidth = 0;
            foreach (var tool in tools) toolsWidth += ToolWidth(tool) + Theme.S(8);
            int tabsWidth = contentWidth - toolsWidth - Theme.S(8);
            bool twoRows = tools.Count > 0 && tabsWidth < Theme.S(430);
            if (twoRows || tools.Count == 0) tabsWidth = Math.Min(contentWidth, Theme.S(680));
            else tabsWidth = Math.Min(tabsWidth, Theme.S(680));
            _tabs.Bounds = new Rectangle(origin.X + pad, origin.Y + y, tabsWidth, rowH);
            int toolsTop = twoRows ? y + rowH + Theme.S(10) : y;
            int right = pad + contentWidth;
            int leftLimit = twoRows ? pad : pad + tabsWidth + Theme.S(12);
            for (int i = tools.Count - 1; i >= 0; i--)
            {
                var tool = tools[i];
                int w = ToolWidth(tool);
                if (tool == _searchBox) w = Math.Max(Theme.S(120), Math.Min(twoRows ? right - leftLimit : w, right - leftLimit));
                int h = tool.Height;
                int left = Math.Max(leftLimit, right - w);
                tool.Bounds = new Rectangle(origin.X + left, origin.Y + toolsTop + (rowH - h) / 2, Math.Max(Theme.S(40), right - left), h);
                right = left - Theme.S(8);
            }
            int listTop = (twoRows ? toolsTop + rowH : y + rowH) + Theme.S(12);
            int listHeight = Math.Max(Theme.S(150), viewport - listTop - pad);
            _list.Bounds = new Rectangle(origin.X + pad, origin.Y + listTop, contentWidth, listHeight);
            return listTop + listHeight + pad;
        }

        private int ArrangeHostCard(int width, int height)
        {
            int x = _hostCard.ContentLeft;
            int inner = Math.Max(Theme.S(150), width - x * 2);
            int button = Theme.S(40);
            int y = _hostCard.ContentTop - Theme.S(4);
            _idCaption.Location = new Point(x, y);
            y += Theme.S(22);
            _copyIdButton.Size = new Size(button, button);
            _idText.Bounds = new Rectangle(x, y, Math.Max(Theme.S(60), inner - button - Theme.S(6)), Theme.S(48));
            _copyIdButton.Location = new Point(x + inner - button, y + (Theme.S(48) - button) / 2);
            y += Theme.S(48) + Theme.S(8);
            _passwordCaption.Location = new Point(x, y);
            y += Theme.S(22);
            _revealButton.Size = new Size(button, button);
            _regenerateButton.Size = new Size(button, button);
            _revealButton.Location = new Point(x + inner - button, y);
            _regenerateButton.Location = new Point(_revealButton.Left - Theme.S(4) - button, y);
            _passwordText.Bounds = new Rectangle(x, y, Math.Max(Theme.S(60), _regenerateButton.Left - Theme.S(6) - x), button);
            y += button + Theme.S(12);
            if (_showFixedLine)
            {
                _fixedPasswordLine.Width = inner;
                _fixedPasswordLine.Location = new Point(x, y);
                y += _fixedPasswordLine.Height + Theme.S(6);
            }
            _lanLine.Width = inner;
            _lanLine.Location = new Point(x, y);
            y += _lanLine.Height + Theme.S(6);
            if (_showServiceLine)
            {
                _serviceLine.Width = inner;
                _serviceLine.Location = new Point(x, y);
                y += _serviceLine.Height + Theme.S(6);
            }
            y += Theme.S(6);
            int copyHeight = Theme.S(42);
            int copyTop = height > 0 ? Math.Max(y, height - Theme.S(20) - copyHeight) : y;
            _copyBothButton.Bounds = new Rectangle(x, copyTop, inner, copyHeight);
            return y + copyHeight + Theme.S(20);
        }

        private int ArrangeConnectCard(int width)
        {
            int x = _connectCard.ContentLeft;
            int inner = Math.Max(Theme.S(180), width - x * 2);
            int y = _connectCard.ContentTop - Theme.S(2);
            _targetInput.Bounds = new Rectangle(x, y, inner, Theme.S(52));
            y += Theme.S(52) + Theme.S(12);
            _passwordInput.Bounds = new Rectangle(x, y, inner, Theme.S(48));
            y += Theme.S(48) + Theme.S(12);
            _modeSelector.Bounds = new Rectangle(x, y, inner, Theme.S(42));
            y += Theme.S(42) + Theme.S(14);
            int buttonWidth = Math.Max(Theme.S(150), Math.Min(Theme.S(230), inner * 46 / 100));
            int checkWidth = _saveToBookCheck.PreferredWidth;
            int rowHeight = Theme.S(50);
            if (checkWidth + Theme.S(12) + buttonWidth <= inner)
            {
                _saveToBookCheck.Bounds = new Rectangle(x, y + (rowHeight - _saveToBookCheck.Height) / 2, checkWidth, _saveToBookCheck.Height);
                _connectButton.Bounds = new Rectangle(x + inner - buttonWidth, y, buttonWidth, rowHeight);
                y += rowHeight;
            }
            else
            {
                _saveToBookCheck.Bounds = new Rectangle(x, y, Math.Min(checkWidth, inner), _saveToBookCheck.Height);
                y += _saveToBookCheck.Height + Theme.S(6);
                _connectButton.Bounds = new Rectangle(x, y, inner, rowHeight);
                y += rowHeight;
            }
            return y + Theme.S(20);
        }

        private List<Control> ToolbarControls()
        {
            var list = new List<Control>();
            switch (_tabs.SelectedIndex)
            {
                case 0:
                    list.Add(_searchBox);
                    list.Add(_addContactButton);
                    break;
                case 1:
                    list.Add(_searchBox);
                    if (_config.Recent.Count > 0) list.Add(_clearRecentButton);
                    break;
                case 2:
                    list.Add(_lanStatusLabel);
                    list.Add(_lanRefreshButton);
                    break;
                case 3:
                    if (ActiveSessionCount() > 0) list.Add(_disconnectAllButton);
                    break;
            }
            return list;
        }

        private int ToolWidth(Control control)
        {
            if (control == _searchBox) return Theme.S(240);
            if (control == _lanStatusLabel) return Math.Min(Theme.S(280), MainPaint.TextWidth(_lanStatusLabel.Text, _lanStatusLabel.Font) + Theme.S(10));
            if (control is FlatButton button) return MainUiKit.PreferredWidth(button);
            return control.Width;
        }

        private void UpdateToolbarState()
        {
            var visible = ToolbarControls();
            Control[] all = { _searchBox, _addContactButton, _clearRecentButton, _lanStatusLabel, _lanRefreshButton, _disconnectAllButton };
            foreach (var control in all)
            {
                bool show = visible.Contains(control);
                control.Visible = show;
            }
            _lanStatusLabel.Height = Theme.S(40);
            LayoutSurface();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && !_allowVisible)
            {
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutHeader();
            LayoutSurface();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && !_exiting)
            {
                LayoutSurface();
                RebuildList();
                if (_tabs.SelectedIndex == 2) SearchLan(false);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) MainTouchKeypad.CloseCurrent();
        }

        internal void ShowMainWindow()
        {
            if (_exiting || IsDisposed) return;
            _allowVisible = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (IsHandleCreated) MainNative.BringToForeground(Handle);
        }

        private void ActivateFromAnotherInstance()
        {
            if (_exiting || IsDisposed) return;
            ShowMainWindow();
        }

        private void ExitForAnotherInstance()
        {
            if (_exiting || IsDisposed) return;
            Log.Info("Một bản RemoteDesk khác được mở và yêu cầu thay bản này");
            RequestExit();
        }

        private void HideToTray()
        {
            MainTouchKeypad.CloseCurrent();
            Hide();
            if (!_trayHintShown && _tray != null)
            {
                _trayHintShown = true;
                try { _tray.ShowBalloonTip(4000, "RemoteDesk", "RemoteDesk vẫn chạy nền để bạn có thể được hỗ trợ", ToolTipIcon.Info); }
                catch (Exception ex) { Log.Warn("Không hiện được thông báo: " + ex.Message); }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter)
            {
                if (_targetInput.Box.Focused)
                {
                    FocusPasswordOrConnect();
                    return true;
                }
                if (_passwordInput.Box.Focused)
                {
                    ConnectFromInputs();
                    return true;
                }
            }
            else if (keyData == Keys.Escape)
            {
                if (MainTouchKeypad.IsOpenFor(_targetInput.Box) || MainTouchKeypad.IsOpenFor(_passwordInput.Box) || MainTouchKeypad.IsOpenFor(_searchBox.Box))
                {
                    MainTouchKeypad.CloseCurrent();
                    return true;
                }
                if (_searchBox.Box.Focused && _searchBox.Text.Length > 0)
                {
                    _searchBox.Text = "";
                    return true;
                }
            }
            else if (keyData == Keys.F5)
            {
                RefreshCurrentTab();
                return true;
            }
            else if (keyData == (Keys.Control | Keys.F))
            {
                if (_tabs.SelectedIndex > 1) _tabs.SelectedIndex = 0;
                _searchBox.FocusBox(true);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ToggleKeypad(MainInputBox input, bool numeric)
        {
            if (input == null || !input.Enabled) return;
            input.FocusBox(false);
            Action onEnter;
            if (input == _targetInput) onEnter = FocusPasswordOrConnect;
            else if (input == _passwordInput) onEnter = ConnectFromInputs;
            else onEnter = MainTouchKeypad.CloseCurrent;
            MainTouchKeypad.Toggle(input.Box, input, numeric, onEnter);
        }

        internal void ShowToast(string text)
        {
            if (string.IsNullOrEmpty(text) || _exiting || IsDisposed) return;
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                _toast.ShowMessage(text, 2800);
                return;
            }
            ShowBalloon(text, ToolTipIcon.Info);
        }

        private void ShowBalloon(string text, ToolTipIcon icon)
        {
            if (_tray == null || string.IsNullOrEmpty(text) || _exiting) return;
            try { _tray.ShowBalloonTip(4000, "RemoteDesk", text, icon); }
            catch (Exception ex) { Log.Warn("Không hiện được thông báo: " + ex.Message); }
        }

        private void ShowStatusDetails()
        {
            string status = CurrentStatusText();
            if (string.IsNullOrWhiteSpace(status)) status = _statusChip.Text;
            int page = StatusHelpPage(_chipLanOnly, status);
            if (page < 0)
            {
                _toast.ShowMessage(status, 4200);
                return;
            }
            bool open;
            if (page == MainSettingsForm.PageGeneral)
            {
                open = OfferSettings("ID của máy này đang bị trùng", status, MainMessageKind.Warning, OpenGeneralSettingsText);
            }
            else
            {
                string text = EndSentence(status) + "\n\nĐể kết nối qua Internet, máy này và máy kia cần trực tuyến và điền cùng một máy chủ trung gian (Cài đặt → Kết nối).";
                open = OfferSettings("Chỉ kết nối được trong mạng LAN", text, MainMessageKind.Info, OpenConnectionSettingsText);
            }
            if (open) OpenSettings(page);
        }

        internal static int StatusHelpPage(bool lanOnly, string status)
        {
            if (!string.IsNullOrEmpty(status) && status.IndexOf(MainSettingsForm.NewIdButtonText, StringComparison.Ordinal) >= 0) return MainSettingsForm.PageGeneral;
            return lanOnly ? MainSettingsForm.PageConnection : -1;
        }

        private static string EndSentence(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return t;
            char last = t[t.Length - 1];
            return last == '.' || last == '!' || last == '?' || last == '…' ? t : t + ".";
        }

        private void OpenAbout()
        {
            if (_exiting) return;
            MainTouchKeypad.CloseCurrent();
            try
            {
                using (var about = new MainAboutForm()) about.ShowDialog(this);
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được hộp thoại giới thiệu", ex);
            }
        }

        internal void OpenSettings(int page)
        {
            if (_exiting) return;
            var open = _settingsForm;
            if (open != null && !open.IsDisposed)
            {
                open.ShowRequestedPage(page);
                return;
            }
            ShowMainWindow();
            MainTouchKeypad.CloseCurrent();
            try
            {
                using (var settings = new MainSettingsForm(this, _config, page))
                {
                    _settingsForm = settings;
                    try { settings.ShowDialog(this); }
                    finally
                    {
                        if (_settingsForm == settings) _settingsForm = null;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cài đặt", ex);
                MainMessageDialog.Notify(this, "Không mở được cửa sổ cài đặt", "Chi tiết: " + ex.Message, MainMessageKind.Error);
            }
        }

        private void OnClockTick()
        {
            if (_exiting) return;
            _clockTicks++;
            CheckAgentLink();
            RevealHeldHostChats();
            FlushHostPanelRefresh();
            if (_hostPanel != null && !_hostPanel.IsDisposed) _hostPanel.UpdateDurations();
            if (!Visible) return;
            if (_tabs.SelectedIndex == 3 && ActiveSessionCount() > 0) RebuildList();
            else if (_clockTicks % 30 == 0 && _tabs.SelectedIndex <= 1) RebuildList();
        }

        private void OnNetworkAddressChanged(object sender, EventArgs e)
        {
            Ui.Post(() =>
            {
                if (_exiting || IsDisposed) return;
                _addressTimer.Stop();
                _addressTimer.Start();
            });
        }

        private void RefreshLocalAddresses()
        {
            if (_exiting) return;
            if (_addressQueryRunning)
            {
                _addressQueryPending = true;
                return;
            }
            _addressQueryRunning = true;
            MainBackground.Run("địa chỉ LAN", () =>
            {
                List<string> addresses = null;
                try { addresses = LanDiscovery.LocalAddresses(); }
                catch (Exception ex) { Log.Warn("Không lấy được địa chỉ LAN: " + ex.Message); }
                Ui.Post(() =>
                {
                    _addressQueryRunning = false;
                    if (_exiting || IsDisposed) return;
                    _addressesKnown = addresses != null;
                    _localAddresses = addresses ?? new List<string>();
                    UpdateLanLine();
                    if (_addressQueryPending)
                    {
                        _addressQueryPending = false;
                        RefreshLocalAddresses();
                    }
                });
            });
        }

        private void UpdateLanLine()
        {
            string text;
            if (!_addressesKnown) text = "IP trong LAN: không xác định";
            else if (_localAddresses.Count == 0) text = "IP trong LAN: chưa có kết nối mạng";
            else text = "IP trong LAN: " + string.Join(", ", _localAddresses);
            if (_lanLine.Text == text) return;
            _lanLine.Text = text;
            LayoutSurface();
        }

        internal IList<string> LocalAddresses => _localAddresses.AsReadOnly();

        private void SaveConfigSoon()
        {
            if (_exiting)
            {
                SaveConfigNow();
                return;
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        internal void SaveConfigNow()
        {
            _saveTimer?.Stop();
            try { _config.Save(); }
            catch (Exception ex)
            {
                Log.Error("Không lưu được cấu hình", ex);
                ShowToast("Không lưu được cấu hình: " + ex.Message);
            }
        }

        private int ActiveSessionCount() => _hostSessions.Count + _outgoing.Count;

        private bool ConfirmExitIfBusy()
        {
            int incoming = _hostSessions.Count;
            int outgoing = _outgoing.Count;
            if (incoming + outgoing == 0) return true;
            ShowMainWindow();
            var parts = new List<string>();
            if (incoming > 0) parts.Add(incoming + " người đang kết nối tới máy này");
            if (outgoing > 0) parts.Add(outgoing + " phiên bạn đang điều khiển máy khác");
            string text = "Hiện có " + string.Join(" và ", parts) + ". Thoát RemoteDesk sẽ ngắt tất cả các kết nối.";
            return MainMessageDialog.Confirm(this, "Thoát RemoteDesk?", text, MainMessageKind.Warning, "Thoát", FlatKind.Danger, false);
        }

        private void RequestExit()
        {
            if (_exiting) return;
            if (!ConfirmExitIfBusy()) return;
            ShutdownEverything();
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting)
            {
                bool userClosing = e.CloseReason == CloseReason.UserClosing;
                if (userClosing && _config.MinimizeToTray && _tray != null)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                if (userClosing && !ConfirmExitIfBusy())
                {
                    e.Cancel = true;
                    return;
                }
                ShutdownEverything();
            }
            base.OnFormClosing(e);
        }

        private void ShutdownEverything()
        {
            if (_shutdownDone) return;
            _exiting = true;
            _shutdownDone = true;
            foreach (var timer in new[] { _clockTimer, _presenceTimer, _probeTimer, _addressTimer })
            {
                try { timer?.Stop(); } catch { }
            }
            MainTouchKeypad.CloseCurrent();
            CancelCurrentAttempt();
            CloseIncomingForms();
            if (_networkHandlerAttached)
            {
                try { NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged; } catch { }
                _networkHandlerAttached = false;
            }
            try { Hide(); } catch { }
            foreach (var outgoing in _outgoing.ToArray()) CloseOutgoingWindow(outgoing);
            var host = DetachHost();
            if (host != null && host != _originalHost)
            {
                try { host.Dispose(); }
                catch (Exception ex) { Log.Warn("Không đóng được máy chủ: " + ex.Message); }
            }
            _hostChatInbox.Dispose();
            DisposeHostUi();
            try { _relayHost.Dispose(); }
            catch (Exception ex) { Log.Warn("Không dừng được máy chủ trung gian: " + ex.Message); }
            _commands.Dispose();
            if (_tray != null)
            {
                try
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                }
                catch { }
                _tray = null;
            }
            SaveConfigNow();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ShutdownEverything();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ShutdownEverything();
                foreach (var timer in new[] { _clockTimer, _presenceTimer, _probeTimer, _saveTimer, _addressTimer })
                {
                    try { timer?.Dispose(); } catch { }
                }
                try { _trayMenu?.Dispose(); } catch { }
                try { _toolTip?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
