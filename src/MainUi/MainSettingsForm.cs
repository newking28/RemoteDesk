using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal sealed class MainSettingsForm : Form
    {
        internal const int PageGeneral = 0;
        internal const int PageSecurity = 1;
        internal const int PageConnection = 2;
        internal const int PageControl = 3;
        internal const int PageShortcuts = 4;
        internal const int PageService = 5;
        private const int PageCount = 6;
        internal const string NewIdButtonText = "Tạo ID mới";
        internal const string NewIdQuestion = "ID mới sẽ thay cho ID hiện tại. Ai đã lưu ID cũ sẽ phải dùng ID mới. Tiếp tục?";
        internal const string ServiceOutdatedText = "Dịch vụ đang chạy một bản RemoteDesk khác với bản này. Bấm \"Cài đặt lại dịch vụ\" để cập nhật.";
        private const int MaxShortcuts = 40;
        private const int MinFixedPasswordLength = 6;
        private static readonly int[] ScaleChoices = { 100, 90, 80, 75, 66, 50, 33, 25 };
        private static readonly string[] TouchNotes =
        {
            "Chạm trực tiếp: chạm vào đâu thì nhấp chuột vào đó trên máy kia. Phù hợp với hầu hết các trường hợp.",
            "Touchpad: màn hình hoạt động như touchpad của laptop, kéo ngón tay để di chuyển con trỏ, chạm để nhấp.",
            "Cảm ứng gốc: gửi nguyên thao tác chạm và vuốt tới máy kia. Phù hợp khi máy kia cũng có màn hình cảm ứng."
        };

        private readonly MainForm _owner;
        private readonly AppConfig _config;
        private readonly MainNavBar _nav;
        private readonly Panel _content;
        private readonly Control[] _pages = new Control[PageCount];
        private readonly MainDialogFooter _footer;
        private readonly FlatButton _saveButton;
        private readonly Label _footerStatus;
        private readonly MainToast _toast;
        private readonly WinTimer _statusTimer;
        private readonly List<CustomShortcut> _shortcuts;
        private readonly List<MainInputBox> _inputs = new List<MainInputBox>();
        private MainConfigSnapshot _initial;
        private bool _closed;
        private bool _closeConfirmed;

        private MainBigText _idValue;
        private FlatButton _newIdButton;
        private MainInputBox _displayName;
        private MainToggleRow _startWithWindows;
        private MainToggleRow _startMinimized;
        private MainToggleRow _minimizeToTray;
        private MainInputBox _downloadFolder;

        private MainToggleRow _useFixed;
        private MainNote _fixedState;
        private MainInputBox _fixedPassword;
        private MainInputBox _fixedConfirm;
        private FlatButton _fixedEye;
        private MainStepper _passwordLength;
        private MainToggleRow _regenerate;
        private MainToggleRow _requireConfirm;
        private MainToggleRow _allowControl;
        private MainToggleRow _allowClipboard;
        private MainToggleRow _allowFiles;
        private MainToggleRow _allowTools;

        private MainInputBox _relayServer;
        private FlatButton _relayTest;
        private MainNote _relayTestResult;
        private int _relayTestGeneration;
        private MainToggleRow _directEnabled;
        private MainStepper _directPort;
        private FieldRow _directPortRow;
        private MainToggleRow _lanDiscoverable;
        private FlatButton _firewall;
        private MainNote _firewallResult;
        private bool _firewallRunning;
        private MainToggleRow _runRelay;
        private MainStepper _relayPort;
        private FieldRow _relayPortRow;
        private int _relayPortValue;
        private MainNote _relayStatus;
        private MainNote _relayHint;
        private FlatButton _useOwnRelay;

        private MainCombo _quality;
        private MainStepper _fps;
        private MainCombo _scale;
        private MainSegmented _touchMode;
        private MainNote _touchNote;
        private MainToggleRow _clipboardSync;
        private MainToggleRow _captureKeys;
        private MainToggleRow _showCursor;
        private MainToggleRow _preferDxgi;

        private Label _shortcutsHeading;
        private MainNote _shortcutsNote;
        private FlatButton _addShortcut;
        private Label _shortcutCount;
        private MainCardList _shortcutList;

        private MainNote _serviceState;
        private MainNote _serviceOutdated;
        private MainNote _serviceHostLine;
        private FlatButton _installService;
        private FlatButton _uninstallService;
        private FlatButton _refreshService;
        private BusyLine _serviceBusy;
        private MainNote _serviceResult;
        private bool _serviceQueried;
        private bool _serviceQueryRunning;
        private bool _serviceKnown;
        private bool _serviceInstalled;
        private bool _serviceRunning;
        private bool _serviceCopyDiffers;
        private bool _serviceOutdatedShown;
        private string _serviceError;
        private bool _serviceOperationRunning;

        public MainSettingsForm(MainForm owner, AppConfig config, int page)
        {
            _owner = owner;
            _config = config ?? throw new ArgumentNullException(nameof(config));
            MainDialogs.Prepare(this, "Cài đặt RemoteDesk", true);
            var work = WorkArea(owner);
            ClientSize = new Size(Math.Min(Theme.S(960), work.Width * 94 / 100), Math.Min(Theme.S(700), work.Height * 92 / 100));
            MinimumSize = new Size(Math.Min(Theme.S(660), work.Width), Math.Min(Theme.S(500), work.Height));
            bool autostart;
            try { autostart = Autostart.IsEnabled(); }
            catch { autostart = config.StartWithWindows; }
            _initial = MainConfigSnapshot.Capture(config, autostart);
            _shortcuts = MainConfigSnapshot.CopyShortcuts(config.CustomShortcuts);
            _footer = new MainDialogFooter();
            var cancel = _footer.AddButton("Hủy", null, FlatKind.Secondary);
            _saveButton = _footer.AddButton("Lưu cài đặt", Glyphs.Save, FlatKind.Primary, 150);
            cancel.Click += (s, e) => RequestCancel();
            _saveButton.Click += (s, e) => Save();
            _footerStatus = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Font(9.5f, FontStyle.Bold),
                ForeColor = Theme.TextMuted,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false,
                Height = Theme.S(46)
            };
            _footer.SetLeft(_footerStatus);
            _nav = new MainNavBar { Dock = DockStyle.Left, Width = Theme.S(224) };
            _nav.AddItem("Chung", Glyphs.Settings);
            _nav.AddItem("Bảo mật", Glyphs.Shield);
            _nav.AddItem("Kết nối", Glyphs.Network);
            _nav.AddItem("Điều khiển", Glyphs.Mouse);
            _nav.AddItem("Phím tắt tùy chỉnh", Glyphs.Keyboard);
            _nav.AddItem("Dịch vụ", Glyphs.Tools);
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            _pages[PageGeneral] = BuildGeneralPage();
            _pages[PageSecurity] = BuildSecurityPage();
            _pages[PageConnection] = BuildConnectionPage();
            _pages[PageControl] = BuildControlPage();
            _pages[PageShortcuts] = BuildShortcutsPage();
            _pages[PageService] = BuildServicePage();
            foreach (var p in _pages)
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                _content.Controls.Add(p);
            }
            _toast = new MainToast();
            Controls.Add(_content);
            Controls.Add(_nav);
            Controls.Add(_footer);
            Controls.Add(_toast);
            _nav.SelectedIndexChanged += (s, e) => ShowPage(_nav.SelectedIndex);
            _statusTimer = new WinTimer { Interval = 1000 };
            _statusTimer.Tick += (s, e) => OnStatusTick();
            int initialPage = page < 0 || page >= PageCount ? PageGeneral : page;
            _nav.SelectedIndex = initialPage;
            ShowPage(initialPage);
            UpdateFixedState();
            UpdateConnectionState();
            UpdateRelayHint();
            UpdateRelayStatus();
            RefreshShortcutList();
            UpdateServiceUi();
            Resize += (s, e) => AdjustNavWidth();
            AdjustNavWidth();
        }

        private static Rectangle WorkArea(Form owner)
        {
            try
            {
                if (owner != null && !owner.IsDisposed && owner.Visible) return Screen.FromControl(owner).WorkingArea;
                return Screen.PrimaryScreen.WorkingArea;
            }
            catch
            {
                return new Rectangle(0, 0, Theme.S(1280), Theme.S(720));
            }
        }

        private void AdjustNavWidth()
        {
            int width = ClientSize.Width < Theme.S(780) ? Theme.S(180) : Theme.S(224);
            if (_nav.Width != width) _nav.Width = width;
        }

        private MainStackPage NewPage() => new MainStackPage();

        private MainToggleRow AddToggle(MainStackPage page, string title, string description, bool value)
        {
            return page.Add(new MainToggleRow(title, description, value), 0, 2);
        }

        private MainNote AddNote(MainStackPage page, string text, Color color, Font font, int topGap = 0, int bottomGap = 8)
        {
            return page.Add(new MainNote(text, color, font), topGap, bottomGap);
        }

        private MainInputBox NewInput(float points, bool password, string placeholder, int maxLength)
        {
            var input = new MainInputBox(points, password) { Placeholder = placeholder ?? "" };
            input.Box.MaxLength = maxLength;
            _inputs.Add(input);
            return input;
        }

        private void AddKeypadButton(MainInputBox input, bool numeric)
        {
            input.AddButton(Glyphs.Keyboard, numeric ? "123" : "ABC", () =>
            {
                input.FocusBox(false);
                MainTouchKeypad.Toggle(input.Box, input, numeric, MainTouchKeypad.CloseCurrent);
            });
        }

        private Control BuildGeneralPage()
        {
            var page = NewPage();
            page.AddSection("Thông tin máy này", true);
            page.AddCaption("ID của máy này");
            _idValue = new MainBigText { MaxPoints = 18f, MinPoints = 11f, Height = Theme.S(44), Text = ShownId() };
            _newIdButton = MainUiKit.Button(NewIdButtonText, Glyphs.Refresh, FlatKind.Secondary, 44);
            _newIdButton.Click += (s, e) => RequestNewId();
            page.Add(new MainInlineRow(_idValue, _newIdButton), 0, 4);
            AddNote(page, "Chỉ cần tạo ID mới khi máy này bị trùng ID với một máy khác, ví dụ các máy được cài từ cùng một bản ghost.", Theme.TextMuted, Theme.Small);
            page.AddCaption("Tên hiển thị (người kết nối tới sẽ thấy tên này)");
            _displayName = page.Add(NewInput(12f, false, Environment.MachineName, 64), 0, 4);
            _displayName.Text = _initial.DisplayName ?? "";
            AddKeypadButton(_displayName, false);
            page.AddSection("Khởi động");
            _startWithWindows = AddToggle(page, "Khởi động cùng Windows", "Tự chạy RemoteDesk khi bạn đăng nhập để máy luôn sẵn sàng được hỗ trợ.", _initial.StartWithWindows);
            _startMinimized = AddToggle(page, "Luôn mở ở chế độ thu nhỏ", "Khi khởi động, RemoteDesk chỉ hiện biểu tượng ở khay hệ thống.", _initial.StartMinimized);
            _minimizeToTray = AddToggle(page, "Thu nhỏ xuống khay khi đóng cửa sổ", "Bấm nút đóng sẽ ẩn cửa sổ thay vì thoát, để người khác vẫn kết nối được tới máy này.", _initial.MinimizeToTray);
            page.AddSection("Thư mục tải về");
            _downloadFolder = NewInput(10.5f, false, DefaultDownloadFolder(), 260);
            _downloadFolder.Text = _initial.DownloadFolder ?? "";
            var browse = MainUiKit.Button("Chọn...", Glyphs.Folder, FlatKind.Secondary, 44);
            browse.Click += (s, e) => BrowseDownloadFolder();
            var open = MainUiKit.IconButton(Glyphs.OpenWindow, "Mở", FlatKind.Secondary);
            open.Size = new Size(Theme.S(48), Theme.S(44));
            open.Click += (s, e) => OpenDownloadFolder();
            page.Add(new MainInlineRow(_downloadFolder, browse, open), 0, 4);
            AddNote(page, "File nhận được từ máy khác sẽ được lưu vào thư mục này.", Theme.TextMuted, Theme.Small);
            string configPath = string.IsNullOrEmpty(_config.SourcePath) ? AppConfig.DefaultPath : _config.SourcePath;
            AddNote(page, "Tệp cấu hình: " + configPath, Theme.TextMuted, Theme.Small, 18, 4);
            return page;
        }

        private Control BuildSecurityPage()
        {
            var page = NewPage();
            page.AddSection("Mật khẩu cố định", true);
            _useFixed = AddToggle(page, "Dùng mật khẩu cố định", "Cho phép kết nối tới máy này bằng mật khẩu do bạn đặt, kể cả khi không có ai ngồi trước máy. Mật khẩu tạm thời vẫn dùng được như bình thường.", _initial.UseFixedPassword);
            _useFixed.CheckedChanged += (s, e) => UpdateFixedState();
            _fixedState = page.Add(new MainNote("", Theme.TextMuted, Theme.Small) { Glyph = Glyphs.Lock, Fill = Theme.SurfaceAlt }, 4, 8);
            page.AddCaption("Mật khẩu mới (ít nhất " + MinFixedPasswordLength + " ký tự)");
            _fixedPassword = page.Add(NewInput(12f, true, "", 64), 0, 4);
            _fixedEye = _fixedPassword.AddButton(Glyphs.Eye, "Hiện", ToggleFixedVisible);
            AddKeypadButton(_fixedPassword, false);
            page.AddCaption("Nhập lại mật khẩu mới");
            _fixedConfirm = page.Add(NewInput(12f, true, "", 64), 0, 4);
            AddKeypadButton(_fixedConfirm, false);
            page.AddSection("Mật khẩu tạm thời");
            _passwordLength = new MainStepper(4, 32, _initial.PasswordLength) { Size = new Size(Theme.S(190), Theme.S(44)) };
            page.Add(new FieldRow("Độ dài mật khẩu tạm thời", "Số ký tự của mật khẩu hiện trên màn hình chính.", _passwordLength), 0, 2);
            _regenerate = AddToggle(page, "Đổi mật khẩu sau mỗi phiên", "Tạo mật khẩu tạm thời mới ngay khi người điều khiển ngắt kết nối.", _initial.RegeneratePasswordAfterSession);
            page.AddSection("Khi có người kết nối");
            _requireConfirm = AddToggle(page, "Hỏi xác nhận trước khi cho phép kết nối", "Hiện hộp thoại để bạn Cho phép hoặc Từ chối mỗi yêu cầu (tự từ chối sau 30 giây nếu không trả lời).", _initial.RequireConfirmation);
            page.AddSection("Quyền của người điều khiển");
            _allowControl = AddToggle(page, "Cho phép điều khiển chuột và bàn phím", "Tắt để người kết nối chỉ xem được màn hình.", _initial.AllowControl);
            _allowClipboard = AddToggle(page, "Cho phép đồng bộ clipboard", "Sao chép và dán văn bản giữa hai máy.", _initial.AllowClipboard);
            _allowFiles = AddToggle(page, "Cho phép truyền file", "Gửi và nhận file với máy này.", _initial.AllowFileTransfer);
            _allowTools = AddToggle(page, "Cho phép dùng công cụ hệ thống", "Xem thông tin hệ thống, quản lý tiến trình, chạy lệnh, khóa máy, khởi động lại hoặc tắt máy.", _initial.AllowTools);
            return page;
        }

        private Control BuildConnectionPage()
        {
            var page = NewPage();
            page.AddSection("Máy chủ trung gian (kết nối qua Internet)", true);
            page.AddCaption("Địa chỉ máy chủ, dạng tên miền hoặc IP, có thể kèm cổng");
            _relayServer = NewInput(12f, false, "Ví dụ: relay.example.com:" + Endpoints.RelayPort, 255);
            _relayServer.Text = _initial.RelayServer ?? "";
            AddKeypadButton(_relayServer, false);
            _relayTest = MainUiKit.Button("Kiểm tra", Glyphs.Network, FlatKind.Secondary, 46);
            _relayTest.Width = Math.Max(_relayTest.Width, Theme.S(120));
            _relayTest.Click += (s, e) => TestRelay();
            page.Add(new MainInlineRow(_relayServer, _relayTest), 0, 4);
            _relayTestResult = page.Add(new MainNote("", Theme.TextMuted, Theme.Small) { Fill = Theme.SurfaceAlt, Visible = false }, 2, 4);
            AddNote(page, "Để trống nếu chỉ kết nối trong mạng LAN. Cổng mặc định là " + Endpoints.RelayPort + ".", Theme.TextMuted, Theme.Small);
            page.AddSection("Kết nối trực tiếp và mạng LAN");
            _directEnabled = AddToggle(page, "Cho phép kết nối trực tiếp", "Máy khác có thể kết nối thẳng tới máy này bằng địa chỉ IP, không cần máy chủ trung gian.", _initial.DirectEnabled);
            _directEnabled.CheckedChanged += (s, e) => UpdateConnectionState();
            _directPort = new MainStepper(1, 65535, _initial.DirectPort) { Size = new Size(Theme.S(210), Theme.S(44)) };
            _directPortRow = page.Add(new FieldRow("Cổng kết nối trực tiếp", "Mặc định " + Endpoints.DirectPort + ". Máy kết nối tới nhập IP:cổng nếu bạn đổi cổng.", _directPort), 0, 2);
            _lanDiscoverable = AddToggle(page, "Cho phép tìm thấy trong mạng LAN", "Máy khác trong cùng mạng sẽ thấy máy này ở thẻ Mạng LAN.", _initial.LanDiscoverable);
            _firewall = MainUiKit.Button("Mở tường lửa (cần quyền quản trị)", Glyphs.Shield, FlatKind.Secondary, 46);
            _firewall.Click += (s, e) => OpenFirewall();
            page.Add(new ButtonRow(_firewall), 8, 4);
            _firewallResult = page.Add(new MainNote("", Theme.TextMuted, Theme.Small) { Fill = Theme.SurfaceAlt, Visible = false }, 2, 4);
            AddNote(page, "Nếu máy khác không kết nối được, hãy mở tường lửa để Windows cho phép RemoteDesk nhận kết nối.", Theme.TextMuted, Theme.Small);
            page.AddSection("Máy chủ trung gian trên máy này");
            _runRelay = AddToggle(page, "Chạy máy chủ trung gian trên máy này", "Biến máy này thành máy chủ trung gian cho các máy khác. Để dùng qua Internet, máy cần IP công khai hoặc mở cổng trên router.", _initial.RunRelayServer);
            _runRelay.CheckedChanged += (s, e) =>
            {
                UpdateConnectionState();
                UpdateRelayStatus();
            };
            _relayPortValue = _initial.RelayServerPort;
            _relayPort = new MainStepper(1, 65535, _initial.RelayServerPort) { Size = new Size(Theme.S(210), Theme.S(44)) };
            _relayPort.ValueChanged += (s, e) =>
            {
                _relayPortValue = _relayPort.Value;
                UpdateRelayHint();
                UpdateRelayStatus();
            };
            _relayPortRow = page.Add(new FieldRow("Cổng máy chủ trung gian", "Mặc định " + Endpoints.RelayPort + " (TCP).", _relayPort), 0, 2);
            _relayStatus = page.Add(new MainNote("", Theme.TextMuted, Theme.Small) { Glyph = Glyphs.Info, Fill = Theme.SurfaceAlt }, 4, 6);
            _relayHint = AddNote(page, "", Theme.TextMuted, Theme.Small);
            _useOwnRelay = MainUiKit.Button("Dùng máy chủ này cho máy này", Glyphs.Link, FlatKind.Ghost, 44);
            _useOwnRelay.Click += (s, e) =>
            {
                _relayServer.Text = "127.0.0.1:" + _relayPortValue;
                _relayTestResult.Visible = false;
                ShowToastMessage("Đã điền địa chỉ máy chủ trung gian. Bấm Lưu để áp dụng.");
            };
            page.Add(new ButtonRow(_useOwnRelay), 0, 8);
            return page;
        }

        private Control BuildControlPage()
        {
            var page = NewPage();
            page.AddSection("Hình ảnh khi điều khiển máy khác", true);
            _quality = new MainCombo { Width = Theme.S(260) };
            for (int i = 0; i <= 4; i++) _quality.AddOption(ModeText.DescribeQuality((QualityPreset)i), i);
            _quality.SelectValue(_initial.DefaultQuality);
            page.Add(new FieldRow("Chất lượng mặc định", "Tự động sẽ điều chỉnh theo tốc độ mạng.", _quality), 0, 2);
            _fps = new MainStepper(1, 60, _initial.DefaultFps) { Size = new Size(Theme.S(190), Theme.S(44)) };
            page.Add(new FieldRow("Số khung hình mỗi giây (FPS)", "Cao hơn thì mượt hơn nhưng tốn băng thông hơn.", _fps), 0, 2);
            _scale = new MainCombo { Width = Theme.S(260) };
            bool scaleListed = false;
            foreach (int percent in ScaleChoices)
            {
                _scale.AddOption(ScaleText(percent), percent);
                if (percent == _initial.DefaultScalePercent) scaleListed = true;
            }
            if (!scaleListed) _scale.AddOption(ScaleText(_initial.DefaultScalePercent), _initial.DefaultScalePercent);
            _scale.SelectValue(_initial.DefaultScalePercent);
            page.Add(new FieldRow("Độ phân giải truyền", "Giảm độ phân giải giúp mượt hơn khi mạng yếu.", _scale), 0, 2);
            page.AddSection("Màn hình cảm ứng");
            page.AddCaption("Chế độ cảm ứng mặc định");
            _touchMode = new MainSegmented { Height = Theme.S(48), Font = Theme.Font(10.5f), TrackColor = MainPaint.SubtleFill };
            _touchMode.AddSegment("Chạm trực tiếp", Glyphs.Mouse);
            _touchMode.AddSegment("Touchpad", Glyphs.Laptop);
            _touchMode.AddSegment("Cảm ứng gốc", Glyphs.Computer);
            _touchMode.SelectedIndex = Math.Max(0, Math.Min(2, _initial.TouchMode));
            _touchMode.SelectedIndexChanged += (s, e) => _touchNote.Text = TouchNotes[Math.Max(0, Math.Min(2, _touchMode.SelectedIndex))];
            page.Add(_touchMode, 0, 6);
            _touchNote = AddNote(page, TouchNotes[Math.Max(0, Math.Min(2, _touchMode.SelectedIndex))], Theme.TextMuted, Theme.Small);
            page.AddSection("Trong phiên điều khiển");
            _clipboardSync = AddToggle(page, "Tự động đồng bộ clipboard", "Văn bản bạn sao chép ở máy này sẽ có ở máy kia và ngược lại.", _initial.AutoClipboardSync);
            _captureKeys = AddToggle(page, "Bắt phím hệ thống", "Gửi Alt+Tab, phím Windows và các phím tắt hệ thống sang máy kia khi cửa sổ điều khiển đang mở.", _initial.CaptureSystemKeys);
            _showCursor = AddToggle(page, "Hiện con trỏ chuột của máy kia", "Vẽ con trỏ của máy được điều khiển trên màn hình của bạn.", _initial.ShowRemoteCursor);
            page.AddSection("Khi máy này được điều khiển");
            _preferDxgi = AddToggle(page, "Dùng DXGI để chụp màn hình (nhanh hơn)", "Tắt nếu người điều khiển thấy màn hình đen hoặc nhấp nháy.", _initial.PreferDxgi);
            return page;
        }

        private static string ScaleText(int percent)
        {
            if (percent >= 100) return "100% (độ phân giải gốc)";
            if (percent <= 25) return percent + "% (mạng rất yếu)";
            if (percent <= 50) return percent + "% (tiết kiệm băng thông)";
            return percent + "%";
        }

        private Control BuildShortcutsPage()
        {
            var page = new Panel { BackColor = Theme.Surface };
            _shortcutsHeading = new Label
            {
                Text = "Phím tắt tùy chỉnh",
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Font(12f, FontStyle.Bold),
                ForeColor = Theme.Text,
                BackColor = Theme.Surface,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _shortcutsNote = new MainNote("Tạo sẵn các tổ hợp phím để bấm nhanh từ menu Phím tắt trong cửa sổ điều khiển. Rất tiện khi dùng máy cảm ứng hoặc máy không có bàn phím.", Theme.TextMuted, Theme.Small);
            _addShortcut = MainUiKit.Button("Thêm phím tắt", Glyphs.Add, FlatKind.Primary, 46);
            _addShortcut.Click += (s, e) => AddShortcut();
            _shortcutCount = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Normal,
                ForeColor = Theme.TextMuted,
                BackColor = Theme.Surface,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleRight
            };
            _shortcutList = new MainCardList
            {
                EmptyText = "Chưa có phím tắt nào. Bấm “Thêm phím tắt” để tạo tổ hợp phím của riêng bạn, ví dụ Ctrl + Shift + Esc.",
                EmptyGlyph = Glyphs.Keyboard
            };
            _shortcutList.ActionClicked += OnShortcutAction;
            _shortcutList.ItemActivated += item => EditShortcut(IndexOfShortcut(item));
            _shortcutList.ItemContextRequested += OnShortcutContext;
            page.Controls.Add(_shortcutsHeading);
            page.Controls.Add(_shortcutsNote);
            page.Controls.Add(_addShortcut);
            page.Controls.Add(_shortcutCount);
            page.Controls.Add(_shortcutList);
            page.Resize += (s, e) => LayoutShortcutsPage(page);
            return page;
        }

        private void LayoutShortcutsPage(Control page)
        {
            int padX = Theme.S(28);
            int inner = Math.Max(Theme.S(200), page.ClientSize.Width - padX * 2);
            int y = Theme.S(20);
            _shortcutsHeading.Bounds = new Rectangle(padX, y, inner, Theme.S(30));
            y += Theme.S(36);
            _shortcutsNote.Width = inner;
            _shortcutsNote.Location = new Point(padX, y);
            y = _shortcutsNote.Bottom + Theme.S(14);
            _addShortcut.Location = new Point(padX, y);
            int countLeft = _addShortcut.Right + Theme.S(12);
            _shortcutCount.Bounds = new Rectangle(countLeft, y, Math.Max(Theme.S(20), padX + inner - countLeft), _addShortcut.Height);
            y = _addShortcut.Bottom + Theme.S(14);
            _shortcutList.Bounds = new Rectangle(padX, y, inner, Math.Max(Theme.S(120), page.ClientSize.Height - y - Theme.S(16)));
        }

        private Control BuildServicePage()
        {
            var page = NewPage();
            page.AddSection("Dịch vụ RemoteDesk", true);
            AddNote(page, "Cài đặt RemoteDesk dưới dạng dịch vụ Windows để:", Theme.Text, Theme.Normal, 0, 4);
            AddNote(page, "•  Truy cập không cần người trực: máy luôn sẵn sàng, kể cả khi chưa có ai đăng nhập.\n•  Điều khiển được màn hình UAC, màn hình khóa máy và màn hình đăng nhập.\n•  Gửi Ctrl+Alt+Del tới máy này từ máy điều khiển.\n•  Tự chạy cùng Windows mà không cần mở ứng dụng.", Theme.Text, Theme.Normal, 0, 8);
            page.AddSection("Trạng thái");
            _serviceState = page.Add(new MainNote("Đang kiểm tra trạng thái dịch vụ...", Theme.TextMuted, Theme.Font(10.5f, FontStyle.Bold)) { Glyph = Glyphs.Shield, Fill = Theme.SurfaceAlt }, 0, 6);
            _serviceOutdated = page.Add(new MainNote(ServiceOutdatedText, Color.FromArgb(146, 64, 14), Theme.Normal) { Glyph = Glyphs.Refresh, Fill = MainPaint.WarningLight, Visible = false }, 0, 6);
            _serviceHostLine = AddNote(page, "", Theme.TextMuted, Theme.Small, 0, 10);
            _installService = MainUiKit.Button("Cài đặt dịch vụ", Glyphs.Shield, FlatKind.Primary, 46);
            _installService.Click += (s, e) => InstallService();
            _uninstallService = MainUiKit.Button("Gỡ dịch vụ", Glyphs.Delete, FlatKind.Danger, 46);
            _uninstallService.Click += (s, e) => UninstallService();
            _refreshService = MainUiKit.Button("Kiểm tra lại", Glyphs.Refresh, FlatKind.Ghost, 46);
            _refreshService.Click += (s, e) => QueryServiceStatus();
            page.Add(new ButtonRow(_installService, _uninstallService, _refreshService), 0, 8);
            _serviceBusy = page.Add(new BusyLine { Visible = false }, 0, 8);
            _serviceResult = page.Add(new MainNote("", Theme.TextMuted, Theme.Normal) { Fill = Theme.SurfaceAlt, Visible = false }, 0, 8);
            AddNote(page, "Cần quyền quản trị: Windows sẽ hỏi xác nhận (UAC). Dịch vụ dùng các cài đặt bảo mật đã lưu của bạn, gồm cả mật khẩu cố định. Các kết nối tới máy này sẽ bị ngắt trong lúc chuyển đổi.", Theme.TextMuted, Theme.Small, 6, 8);
            return page;
        }

        private void ShowPage(int index)
        {
            if (index < 0 || index >= PageCount) return;
            MainTouchKeypad.CloseCurrent();
            SuspendLayout();
            for (int i = 0; i < PageCount; i++)
            {
                if (i != index) _pages[i].Visible = false;
            }
            _pages[index].Visible = true;
            _pages[index].BringToFront();
            ResumeLayout(true);
            if (index == PageShortcuts) LayoutShortcutsPage(_pages[index]);
            if (index == PageService && !_serviceQueried) QueryServiceStatus();
            if (index == PageConnection) UpdateRelayHint();
        }

        private void SelectPage(int index)
        {
            if (index < 0 || index >= PageCount) return;
            if (_nav.SelectedIndex != index) _nav.SelectedIndex = index;
            else ShowPage(index);
        }

        internal void ShowRequestedPage(int index)
        {
            if (_closed || IsDisposed) return;
            SelectPage(index);
            try
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (Visible) Activate();
            }
            catch (Exception ex)
            {
                Log.Warn("Không đưa được cửa sổ cài đặt lên trước: " + ex.Message);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _statusTimer.Start();
            if (_nav.SelectedIndex == PageShortcuts) LayoutShortcutsPage(_pages[PageShortcuts]);
        }

        private void OnStatusTick()
        {
            if (_closed || IsDisposed) return;
            UpdateIdRow();
            UpdateRelayStatus();
            UpdateServiceUi();
        }

        private string ShownId()
        {
            string id = IdGen.NormalizeId(MyId());
            return id != null ? IdGen.FormatId(id) : "—";
        }

        private void UpdateIdRow()
        {
            if (_idValue == null) return;
            string text = ShownId();
            if (_idValue.Text != text) _idValue.Text = text;
        }

        private void RequestNewId()
        {
            if (_closed || IsDisposed) return;
            MainTouchKeypad.CloseCurrent();
            if (!MainMessageDialog.Confirm(this, NewIdButtonText + "?", NewIdQuestion, MainMessageKind.Warning, NewIdButtonText, FlatKind.Primary, false)) return;
            if (_closed || IsDisposed) return;
            string newId = NewRandomId(IdGen.NormalizeId(MyId()), IdGen.NormalizeId(_config.Id), IdGen.NormalizeId(_initial.Id));
            var before = _initial.Clone();
            var after = before.Clone();
            after.Id = newId;
            _config.Id = newId;
            _initial.Id = newId;
            try
            {
                if (_owner != null && !_owner.IsDisposed) _owner.ApplySettingsChange(before, after);
                else _config.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Không áp dụng được ID mới", ex);
                SetFooterStatus("Đã lưu ID mới nhưng chưa áp dụng được: " + ex.Message, true);
            }
            UpdateIdRow();
            ShowToastMessage("Đã đổi sang ID mới " + IdGen.FormatId(newId) + ".");
        }

        internal static string NewRandomId(params string[] avoid)
        {
            const ulong range = 900000000UL;
            ulong limit = ulong.MaxValue - ulong.MaxValue % range;
            for (int attempt = 0; attempt < 64; attempt++)
            {
                ulong value = BitConverter.ToUInt64(IdGen.RandomBytes(8), 0);
                if (value >= limit) continue;
                string id = (100000000UL + value % range).ToString(CultureInfo.InvariantCulture);
                if (avoid != null && Array.IndexOf(avoid, id) >= 0) continue;
                if (IdGen.NormalizeId(id) == id) return id;
            }
            throw new InvalidOperationException("Không tạo được ID mới. Vui lòng thử lại.");
        }

        private void ShowToastMessage(string text)
        {
            if (string.IsNullOrEmpty(text) || _closed || IsDisposed) return;
            _toast.ShowMessage(text, 3200);
        }

        private void SetFooterStatus(string text, bool error)
        {
            _footerStatus.Text = text ?? "";
            _footerStatus.ForeColor = error ? Theme.Danger : Theme.TextMuted;
        }

        private static string DefaultDownloadFolder()
        {
            try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
            catch { return ""; }
        }

        private void BrowseDownloadFolder()
        {
            MainTouchKeypad.CloseCurrent();
            try
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Chọn thư mục để lưu file nhận được từ máy khác";
                    dialog.ShowNewFolderButton = true;
                    string current = (_downloadFolder.Text ?? "").Trim();
                    if (current.Length > 0 && Directory.Exists(current)) dialog.SelectedPath = current;
                    if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath)) _downloadFolder.Text = dialog.SelectedPath;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được hộp thoại chọn thư mục: " + ex.Message);
                ShowToastMessage("Không mở được hộp thoại chọn thư mục.");
            }
        }

        private void OpenDownloadFolder()
        {
            string folder = (_downloadFolder.Text ?? "").Trim();
            if (folder.Length == 0) folder = DefaultDownloadFolder();
            try
            {
                if (!Directory.Exists(folder))
                {
                    ShowToastMessage("Thư mục này chưa tồn tại. Thư mục sẽ được tạo khi bạn lưu cài đặt.");
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được thư mục tải về: " + ex.Message);
                ShowToastMessage("Không mở được thư mục tải về.");
            }
        }

        private void ToggleFixedVisible()
        {
            bool show = _fixedPassword.Password;
            _fixedPassword.Password = !show;
            _fixedConfirm.Password = !show;
            _fixedEye.Checked = show;
            if (!Glyphs.Available) _fixedEye.Text = show ? "Ẩn" : "Hiện";
        }

        private bool HasStoredFixedPassword => !string.IsNullOrEmpty(_config.FixedPasswordProtected);

        private void UpdateFixedState()
        {
            if (_useFixed == null) return;
            bool on = _useFixed.Checked;
            _fixedPassword.Enabled = on;
            _fixedConfirm.Enabled = on;
            if (!on)
            {
                _fixedState.Text = HasStoredFixedPassword ? "Mật khẩu cố định đang tắt. Mật khẩu đã đặt trước đó vẫn được giữ lại để bạn bật lại khi cần." : "Mật khẩu cố định đang tắt. Chỉ dùng được mật khẩu tạm thời hiện trên màn hình chính.";
                _fixedState.TextColor = Theme.TextMuted;
                _fixedState.Fill = Theme.SurfaceAlt;
                _fixedPassword.Placeholder = "";
                _fixedConfirm.Placeholder = "";
                return;
            }
            if (HasStoredFixedPassword)
            {
                _fixedState.Text = "Đã đặt mật khẩu cố định. Để trống hai ô bên dưới nếu không muốn đổi.";
                _fixedState.TextColor = Theme.Success;
                _fixedState.Fill = MainPaint.SuccessLight;
                _fixedPassword.Placeholder = "Để trống để giữ mật khẩu hiện tại";
                _fixedConfirm.Placeholder = "Để trống để giữ mật khẩu hiện tại";
            }
            else
            {
                _fixedState.Text = "Hãy đặt mật khẩu cố định (ít nhất " + MinFixedPasswordLength + " ký tự) rồi bấm Lưu.";
                _fixedState.TextColor = Theme.Text;
                _fixedState.Fill = MainPaint.WarningLight;
                _fixedPassword.Placeholder = "Nhập mật khẩu cố định";
                _fixedConfirm.Placeholder = "Nhập lại để xác nhận";
            }
        }

        private void UpdateConnectionState()
        {
            if (_directPortRow != null) _directPortRow.Enabled = _directEnabled.Checked;
            if (_relayPortRow != null) _relayPortRow.Enabled = _runRelay.Checked;
            if (_useOwnRelay != null) _useOwnRelay.Enabled = _runRelay.Checked;
        }

        private void UpdateRelayHint()
        {
            if (_relayHint == null) return;
            int port = _relayPortValue;
            IList<string> addresses = null;
            try { addresses = _owner?.LocalAddresses; }
            catch { addresses = null; }
            string text;
            if (addresses != null && addresses.Count > 0)
            {
                var parts = new List<string>();
                foreach (var address in addresses)
                {
                    if (string.IsNullOrWhiteSpace(address)) continue;
                    parts.Add(address + ":" + port);
                    if (parts.Count >= 4) break;
                }
                text = "Máy khác trong mạng LAN nhập địa chỉ máy chủ trung gian: " + string.Join(" hoặc ", parts) + ". Để dùng qua Internet, hãy mở cổng " + port + " (TCP) trên router tới máy này.";
            }
            else
            {
                text = "Máy khác nhập địa chỉ IP của máy này kèm cổng " + port + " làm địa chỉ máy chủ trung gian. Để dùng qua Internet, hãy mở cổng " + port + " (TCP) trên router.";
            }
            if (_relayHint.Text != text) _relayHint.Text = text;
        }

        private void UpdateRelayStatus()
        {
            if (_relayStatus == null || _owner == null) return;
            string described;
            bool running;
            try
            {
                described = _owner.RelayServerStatusText();
                running = _owner.RelayServerRunning;
            }
            catch (Exception ex)
            {
                described = "không đọc được trạng thái (" + ex.Message + ")";
                running = false;
            }
            string text = "Trạng thái: " + described;
            bool pending = _runRelay.Checked != _config.RunRelayServer || (_runRelay.Checked && _relayPortValue != _config.RelayServerPort);
            if (pending) text += " Thay đổi sẽ được áp dụng sau khi bạn bấm Lưu.";
            Color color = running ? Theme.Success : (_config.RunRelayServer ? Theme.Danger : Theme.TextMuted);
            Color fill = running ? MainPaint.SuccessLight : (_config.RunRelayServer ? MainPaint.DangerLight : Theme.SurfaceAlt);
            if (_relayStatus.Text != text) _relayStatus.Text = text;
            if (_relayStatus.TextColor != color) _relayStatus.TextColor = color;
            if (!_relayStatus.Fill.HasValue || _relayStatus.Fill.Value != fill) _relayStatus.Fill = fill;
        }

        private string MyId()
        {
            try
            {
                string id = _owner != null && !_owner.IsDisposed ? _owner.CurrentId() : null;
                if (!string.IsNullOrEmpty(id)) return id;
            }
            catch
            {
            }
            return _config.Id ?? "";
        }

        private static bool TryParseRelay(string text, out string error)
        {
            error = null;
            if (text.IndexOf(' ') < 0 && text.IndexOf('/') < 0)
            {
                try
                {
                    if (Endpoints.TryParse(text, Endpoints.RelayPort, out string host, out int port) && !string.IsNullOrWhiteSpace(host) && port > 0 && port <= 65535) return true;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không phân tích được địa chỉ máy chủ trung gian: " + ex.Message);
                }
            }
            error = "Địa chỉ máy chủ trung gian không hợp lệ. Hãy nhập dạng tên miền hoặc IP, có thể kèm cổng, ví dụ relay.example.com:" + Endpoints.RelayPort + " hoặc 203.0.113.5.";
            return false;
        }

        private void SetNote(MainNote note, string text, Color color, Color fill)
        {
            note.Text = text;
            note.TextColor = color;
            note.Fill = fill;
            note.Visible = true;
        }

        private void TestRelay()
        {
            MainTouchKeypad.CloseCurrent();
            string server = (_relayServer.Text ?? "").Trim();
            if (server.Length == 0)
            {
                SetNote(_relayTestResult, "Hãy nhập địa chỉ máy chủ trung gian trước khi kiểm tra.", Theme.Danger, MainPaint.DangerLight);
                _relayServer.FocusBox(false);
                return;
            }
            if (!TryParseRelay(server, out string error))
            {
                SetNote(_relayTestResult, error, Theme.Danger, MainPaint.DangerLight);
                _relayServer.FocusBox(true);
                return;
            }
            string id = MyId();
            int generation = ++_relayTestGeneration;
            bool savedServer = string.Equals(server, (_config.RelayServer ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
            _relayTest.Enabled = false;
            SetNote(_relayTestResult, "Đang kiểm tra kết nối tới " + server + "...", Theme.TextMuted, Theme.SurfaceAlt);
            MainBackground.Run("kiểm tra máy chủ trung gian", () =>
            {
                Dictionary<string, bool> result = null;
                string failure = null;
                long started = Clock.NowMs;
                try { result = RelayConnector.QueryStatus(server, new[] { id }, 5000); }
                catch (Exception ex) { failure = ex.Message; }
                long elapsed = Math.Max(0, Clock.NowMs - started);
                Ui.Post(() =>
                {
                    if (_closed || IsDisposed || generation != _relayTestGeneration) return;
                    _relayTest.Enabled = true;
                    if (result == null || result.Count == 0)
                    {
                        string reason = string.IsNullOrWhiteSpace(failure) ? "" : " (" + failure + ")";
                        SetNote(_relayTestResult, "Không kết nối được tới máy chủ trung gian" + reason + ". Hãy kiểm tra địa chỉ, cổng và tường lửa của máy chủ.", Theme.Danger, MainPaint.DangerLight);
                        return;
                    }
                    bool online = result.TryGetValue(id, out bool value) && value;
                    string text = "Kết nối tới máy chủ trung gian thành công (" + elapsed + " ms).";
                    if (online) text += " Máy này đang trực tuyến trên máy chủ.";
                    else if (!savedServer) text += " Bấm Lưu để máy này bắt đầu dùng máy chủ này.";
                    else text += " Máy này chưa trực tuyến trên máy chủ, RemoteDesk đang tự kết nối lại.";
                    SetNote(_relayTestResult, text, Theme.Success, MainPaint.SuccessLight);
                });
            });
        }

        private void OpenFirewall()
        {
            if (_firewallRunning) return;
            _firewallRunning = true;
            _firewall.Enabled = false;
            SetNote(_firewallResult, "Đang chờ xác nhận quyền quản trị... Hãy chọn Có nếu Windows hỏi.", Theme.TextMuted, Theme.SurfaceAlt);
            MainBackground.StartThread("mở tường lửa", () =>
            {
                bool ok = false;
                try { ok = FirewallHelper.AddRulesElevated(); }
                catch (Exception ex) { Log.Warn("Không mở được tường lửa: " + ex.Message); }
                Ui.Post(() =>
                {
                    _firewallRunning = false;
                    if (_closed || IsDisposed)
                    {
                        _owner?.ShowToast(ok ? "Đã mở tường lửa cho RemoteDesk." : "Không mở được tường lửa cho RemoteDesk.");
                        return;
                    }
                    _firewall.Enabled = true;
                    if (ok) SetNote(_firewallResult, "Đã mở tường lửa cho RemoteDesk. Máy khác trong mạng có thể kết nối tới máy này.", Theme.Success, MainPaint.SuccessLight);
                    else SetNote(_firewallResult, "Không mở được tường lửa. Có thể bạn đã từ chối yêu cầu quyền quản trị.", Theme.Danger, MainPaint.DangerLight);
                });
            });
        }

        private int IndexOfShortcut(MainListItem item)
        {
            if (item == null) return -1;
            var shortcut = item.Tag as CustomShortcut;
            return shortcut == null ? -1 : _shortcuts.IndexOf(shortcut);
        }

        private void RefreshShortcutList()
        {
            if (_shortcutList == null) return;
            var items = new List<MainListItem>();
            for (int i = 0; i < _shortcuts.Count; i++)
            {
                var shortcut = _shortcuts[i];
                string combo = VirtualKey.ComboText(shortcut.Keys ?? new ushort[0]);
                var item = new MainListItem
                {
                    Key = "shortcut-" + i,
                    Title = string.IsNullOrWhiteSpace(shortcut.Label) ? combo : shortcut.Label.Trim(),
                    Subtitle = combo,
                    Glyph = Glyphs.Keyboard,
                    AvatarText = (i + 1).ToString(),
                    AvatarColor = Theme.Accent,
                    Tag = shortcut
                };
                item.AddAction("up", "Lên", Glyphs.Up, FlatKind.Ghost, i > 0);
                item.AddAction("down", "Xuống", Glyphs.Down, FlatKind.Ghost, i < _shortcuts.Count - 1);
                item.AddAction("edit", "Sửa", Glyphs.Edit, FlatKind.Secondary);
                item.AddAction("delete", "Xóa", Glyphs.Delete, FlatKind.Danger);
                items.Add(item);
            }
            _shortcutList.SetItems(items);
            _shortcutCount.Text = _shortcuts.Count == 0 ? "Chưa có phím tắt nào" : _shortcuts.Count + " / " + MaxShortcuts + " phím tắt";
            _addShortcut.Enabled = _shortcuts.Count < MaxShortcuts;
        }

        private bool IsDuplicateShortcut(CustomShortcut candidate, int ignoreIndex)
        {
            for (int i = 0; i < _shortcuts.Count; i++)
            {
                if (i == ignoreIndex) continue;
                var keys = _shortcuts[i].Keys ?? new ushort[0];
                var other = candidate.Keys ?? new ushort[0];
                if (keys.Length != other.Length) continue;
                bool same = true;
                for (int k = 0; k < keys.Length && same; k++) same = keys[k] == other[k];
                if (same) return true;
            }
            return false;
        }

        private void AddShortcut()
        {
            MainTouchKeypad.CloseCurrent();
            if (_shortcuts.Count >= MaxShortcuts)
            {
                ShowToastMessage("Bạn chỉ có thể tạo tối đa " + MaxShortcuts + " phím tắt.");
                return;
            }
            CustomShortcut result = null;
            using (var dialog = new MainShortcutDialog(null))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) result = dialog.Result;
            }
            if (result == null || _closed || IsDisposed) return;
            if (IsDuplicateShortcut(result, -1))
            {
                ShowToastMessage("Tổ hợp " + VirtualKey.ComboText(result.Keys) + " đã có trong danh sách.");
                return;
            }
            _shortcuts.Add(result);
            RefreshShortcutList();
            _shortcutList.SelectIndex(_shortcuts.Count - 1, true);
            ShowToastMessage("Đã thêm “" + result.Label + "”. Bấm Lưu để áp dụng.");
        }

        private void EditShortcut(int index)
        {
            if (index < 0 || index >= _shortcuts.Count) return;
            MainTouchKeypad.CloseCurrent();
            CustomShortcut result = null;
            using (var dialog = new MainShortcutDialog(_shortcuts[index]))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) result = dialog.Result;
            }
            if (result == null || _closed || IsDisposed || index >= _shortcuts.Count) return;
            if (IsDuplicateShortcut(result, index))
            {
                ShowToastMessage("Tổ hợp " + VirtualKey.ComboText(result.Keys) + " đã có trong danh sách.");
                return;
            }
            _shortcuts[index] = result;
            RefreshShortcutList();
            _shortcutList.SelectIndex(index, true);
        }

        private void MoveShortcut(int index, int delta)
        {
            int target = index + delta;
            if (index < 0 || index >= _shortcuts.Count || target < 0 || target >= _shortcuts.Count) return;
            var item = _shortcuts[index];
            _shortcuts.RemoveAt(index);
            _shortcuts.Insert(target, item);
            RefreshShortcutList();
            _shortcutList.SelectIndex(target, true);
        }

        private void DeleteShortcut(int index)
        {
            if (index < 0 || index >= _shortcuts.Count) return;
            var removed = _shortcuts[index];
            _shortcuts.RemoveAt(index);
            RefreshShortcutList();
            string name = string.IsNullOrWhiteSpace(removed.Label) ? VirtualKey.ComboText(removed.Keys ?? new ushort[0]) : removed.Label.Trim();
            ShowToastMessage("Đã xóa “" + name + "”. Bấm Hủy nếu muốn giữ lại.");
        }

        private void OnShortcutAction(MainListItem item, string action)
        {
            int index = IndexOfShortcut(item);
            if (index < 0) return;
            switch (action)
            {
                case "up":
                    MoveShortcut(index, -1);
                    break;
                case "down":
                    MoveShortcut(index, 1);
                    break;
                case "edit":
                    EditShortcut(index);
                    break;
                case "delete":
                    DeleteShortcut(index);
                    break;
            }
        }

        private void OnShortcutContext(MainListItem item, Point screen)
        {
            int index = IndexOfShortcut(item);
            if (index < 0) return;
            var menu = Theme.CreateMenu();
            Theme.AddItem(menu.Items, "Sửa", Glyphs.Edit, () => EditShortcut(index));
            var up = Theme.AddItem(menu.Items, "Chuyển lên", Glyphs.Up, () => MoveShortcut(index, -1));
            up.Enabled = index > 0;
            var down = Theme.AddItem(menu.Items, "Chuyển xuống", Glyphs.Down, () => MoveShortcut(index, 1));
            down.Enabled = index < _shortcuts.Count - 1;
            Theme.AddSeparator(menu.Items);
            Theme.AddItem(menu.Items, "Xóa", Glyphs.Delete, () => DeleteShortcut(index));
            menu.Closed += (s, e) => DisposeMenuLater(menu);
            menu.Show(screen);
        }

        private void DisposeMenuLater(ContextMenuStrip menu)
        {
            if (IsHandleCreated && !IsDisposed)
            {
                try
                {
                    BeginInvoke(new Action(menu.Dispose));
                    return;
                }
                catch (InvalidOperationException)
                {
                }
            }
            menu.Dispose();
        }

        private void QueryServiceStatus()
        {
            if (_serviceQueryRunning || _closed || IsDisposed) return;
            _serviceQueried = true;
            _serviceQueryRunning = true;
            UpdateServiceUi();
            MainBackground.Run("kiểm tra dịch vụ", () =>
            {
                bool installed = false;
                bool running = false;
                bool differs = false;
                string error = null;
                try
                {
                    installed = ServiceInstallerTool.IsInstalled();
                    running = installed && ServiceInstallerTool.IsRunning();
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                if (installed && error == null) differs = CheckInstalledCopy() == true;
                Ui.Post(() =>
                {
                    _serviceQueryRunning = false;
                    if (_closed || IsDisposed) return;
                    _serviceKnown = error == null;
                    _serviceError = error;
                    if (error == null)
                    {
                        _serviceInstalled = installed;
                        _serviceRunning = running;
                        _serviceCopyDiffers = installed && differs;
                    }
                    UpdateServiceUi();
                });
            });
        }

        private void UpdateServiceUi()
        {
            if (_serviceState == null) return;
            bool ownerBusy = false;
            bool agent = false;
            try
            {
                ownerBusy = _owner != null && _owner.ServiceOperationBusy;
                agent = _owner != null && _owner.HostIsAgent;
            }
            catch
            {
            }
            bool busy = ownerBusy || _serviceOperationRunning;
            string text;
            Color color;
            Color fill;
            if (!_serviceKnown && (_serviceQueryRunning || !_serviceQueried))
            {
                text = "Đang kiểm tra trạng thái dịch vụ...";
                color = Theme.TextMuted;
                fill = Theme.SurfaceAlt;
            }
            else if (!_serviceKnown)
            {
                text = "Không kiểm tra được trạng thái dịch vụ" + (string.IsNullOrWhiteSpace(_serviceError) ? "." : ": " + _serviceError);
                color = Theme.Text;
                fill = MainPaint.WarningLight;
            }
            else if (_serviceInstalled && _serviceRunning)
            {
                text = "Dịch vụ RemoteDesk đã được cài đặt và đang chạy.";
                color = Theme.Success;
                fill = MainPaint.SuccessLight;
            }
            else if (_serviceInstalled)
            {
                text = "Dịch vụ RemoteDesk đã được cài đặt nhưng đang dừng.";
                color = Theme.Text;
                fill = MainPaint.WarningLight;
            }
            else
            {
                text = "Chưa cài đặt dịch vụ RemoteDesk trên máy này.";
                color = Theme.TextMuted;
                fill = Theme.SurfaceAlt;
            }
            if (_serviceState.Text != text) _serviceState.Text = text;
            if (_serviceState.TextColor != color) _serviceState.TextColor = color;
            if (!_serviceState.Fill.HasValue || _serviceState.Fill.Value != fill) _serviceState.Fill = fill;
            bool outdated = _serviceKnown && _serviceInstalled && _serviceCopyDiffers;
            if (_serviceOutdatedShown != outdated)
            {
                _serviceOutdatedShown = outdated;
                _serviceOutdated.Visible = outdated;
            }
            string hostLine = agent ? "RemoteDesk đang dùng dịch vụ để cho phép điều khiển máy này (hỗ trợ màn hình UAC và màn hình khóa)." : "RemoteDesk đang tự cho phép điều khiển máy này dưới dạng ứng dụng thông thường.";
            if (_serviceHostLine.Text != hostLine) _serviceHostLine.Text = hostLine;
            string installText = _serviceKnown && _serviceInstalled ? "Cài đặt lại dịch vụ" : "Cài đặt dịch vụ";
            if (_installService.Text != installText)
            {
                _installService.Text = installText;
                _installService.Width = MainUiKit.PreferredWidth(_installService);
            }
            _installService.Enabled = !busy;
            _uninstallService.Enabled = !busy && (!_serviceKnown || _serviceInstalled || agent);
            _refreshService.Enabled = !_serviceQueryRunning;
            if (busy)
            {
                if (!_serviceBusy.Active) _serviceBusy.Start("Đang cấu hình dịch vụ RemoteDesk...");
            }
            else if (_serviceBusy.Active)
            {
                _serviceBusy.Stop();
            }
            bool saveEnabled = !ownerBusy;
            if (_saveButton.Enabled != saveEnabled) _saveButton.Enabled = saveEnabled;
        }

        private static bool? CheckInstalledCopy()
        {
            string current;
            string installed;
            try
            {
                current = SvcPaths.CurrentExe;
                installed = SvcPaths.InstalledExe;
            }
            catch (Exception ex)
            {
                Log.Warn("Không xác định được tệp của dịch vụ RemoteDesk: " + ex.Message);
                return null;
            }
            return InstalledCopyDiffers(current, installed);
        }

        internal static bool? InstalledCopyDiffers(string currentExe, string installedExe)
        {
            if (string.IsNullOrWhiteSpace(currentExe) || string.IsNullOrWhiteSpace(installedExe)) return null;
            if (SvcPaths.SamePath(currentExe, installedExe)) return false;
            byte[] mine = FileSha256(currentExe);
            if (mine == null) return null;
            byte[] theirs = FileSha256(installedExe);
            if (theirs == null) return null;
            if (mine.Length != theirs.Length) return true;
            for (int i = 0; i < mine.Length; i++)
            {
                if (mine[i] != theirs[i]) return true;
            }
            return false;
        }

        private static byte[] FileSha256(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan))
                using (var sha = SHA256.Create())
                    return sha.ComputeHash(stream);
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được " + path + " để so sánh với dịch vụ: " + ex.Message);
                return null;
            }
        }

        private string SessionWarning()
        {
            int incoming = 0;
            try { incoming = _owner != null ? _owner.IncomingSessionCount : 0; }
            catch { incoming = 0; }
            return incoming > 0 ? "\n\nĐang có " + incoming + " người kết nối tới máy này. Các kết nối này sẽ bị ngắt trong lúc chuyển đổi." : "";
        }

        private void InstallService()
        {
            if (_owner == null || _serviceOperationRunning) return;
            if (_owner.ServiceOperationBusy)
            {
                ShowToastMessage("Đang có một thao tác khác với dịch vụ. Vui lòng đợi.");
                return;
            }
            bool reinstall = _serviceKnown && _serviceInstalled;
            string text = "Windows sẽ hỏi quyền quản trị. Sau khi cài đặt, máy này có thể được điều khiển cả ở màn hình UAC, màn hình khóa và khi chưa đăng nhập." + SessionWarning();
            if (!MainMessageDialog.Confirm(this, reinstall ? "Cài đặt lại dịch vụ RemoteDesk?" : "Cài đặt dịch vụ RemoteDesk?", text, MainMessageKind.Question, reinstall ? "Cài đặt lại" : "Cài đặt", FlatKind.Primary, true)) return;
            if (!TryCommit()) return;
            BeginServiceOperation("Đang cài đặt dịch vụ... Hãy chọn Có nếu Windows hỏi quyền quản trị.");
            _owner.InstallService((ok, message) => OnServiceOperationDone(ok, message));
        }

        private void UninstallService()
        {
            if (_owner == null || _serviceOperationRunning) return;
            if (_owner.ServiceOperationBusy)
            {
                ShowToastMessage("Đang có một thao tác khác với dịch vụ. Vui lòng đợi.");
                return;
            }
            string text = "Máy này sẽ không còn điều khiển được ở màn hình UAC, màn hình khóa và khi chưa đăng nhập. RemoteDesk sẽ tiếp tục chạy dưới dạng ứng dụng." + SessionWarning();
            if (!MainMessageDialog.Confirm(this, "Gỡ dịch vụ RemoteDesk?", text, MainMessageKind.Warning, "Gỡ dịch vụ", FlatKind.Danger, false)) return;
            BeginServiceOperation("Đang gỡ dịch vụ... Hãy chọn Có nếu Windows hỏi quyền quản trị.");
            _owner.UninstallService((ok, message) => OnServiceOperationDone(ok, message));
        }

        private void BeginServiceOperation(string text)
        {
            _serviceOperationRunning = true;
            _serviceResult.Visible = false;
            _serviceBusy.Start(text);
            UpdateServiceUi();
        }

        private void OnServiceOperationDone(bool ok, string message)
        {
            _serviceOperationRunning = false;
            string text = string.IsNullOrWhiteSpace(message) ? (ok ? "Đã hoàn tất." : "Không thực hiện được thao tác với dịch vụ.") : message;
            if (_closed || IsDisposed)
            {
                _owner?.ShowToast(text);
                return;
            }
            _serviceBusy.Stop();
            SetNote(_serviceResult, text, ok ? Theme.Success : Theme.Danger, ok ? MainPaint.SuccessLight : MainPaint.DangerLight);
            UpdateServiceUi();
            QueryServiceStatus();
        }

        private MainConfigSnapshot ReadUi()
        {
            var s = _initial.Clone();
            string name = (_displayName.Text ?? "").Trim();
            s.DisplayName = name.Length > 0 ? name : Environment.MachineName;
            s.StartWithWindows = _startWithWindows.Checked;
            s.StartMinimized = _startMinimized.Checked;
            s.MinimizeToTray = _minimizeToTray.Checked;
            string folder = (_downloadFolder.Text ?? "").Trim();
            s.DownloadFolder = folder.Length > 0 ? folder : DefaultDownloadFolder();
            s.UseFixedPassword = _useFixed.Checked;
            s.PasswordLength = _passwordLength.Value;
            s.RegeneratePasswordAfterSession = _regenerate.Checked;
            s.RequireConfirmation = _requireConfirm.Checked;
            s.AllowControl = _allowControl.Checked;
            s.AllowClipboard = _allowClipboard.Checked;
            s.AllowFileTransfer = _allowFiles.Checked;
            s.AllowTools = _allowTools.Checked;
            s.RelayServer = (_relayServer.Text ?? "").Trim();
            s.DirectEnabled = _directEnabled.Checked;
            s.DirectPort = _directPort.Value;
            s.LanDiscoverable = _lanDiscoverable.Checked;
            s.RunRelayServer = _runRelay.Checked;
            s.RelayServerPort = _relayPort.Value;
            s.DefaultQuality = _quality.SelectedValueObject is int quality ? quality : _initial.DefaultQuality;
            s.DefaultFps = _fps.Value;
            s.DefaultScalePercent = _scale.SelectedValueObject is int scale ? scale : _initial.DefaultScalePercent;
            s.TouchMode = Math.Max(0, Math.Min(2, _touchMode.SelectedIndex));
            s.AutoClipboardSync = _clipboardSync.Checked;
            s.CaptureSystemKeys = _captureKeys.Checked;
            s.ShowRemoteCursor = _showCursor.Checked;
            s.PreferDxgi = _preferDxgi.Checked;
            s.CustomShortcuts = MainConfigSnapshot.CopyShortcuts(_shortcuts);
            return s;
        }

        private bool HasPendingChanges()
        {
            try
            {
                if (_useFixed.Checked && ((_fixedPassword.Text ?? "").Length > 0 || (_fixedConfirm.Text ?? "").Length > 0)) return true;
                return ReadUi().DiffersFrom(_initial);
            }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được thay đổi cài đặt: " + ex.Message);
                return false;
            }
        }

        private bool Fail(int page, string message, MainInputBox focus)
        {
            SelectPage(page);
            SetFooterStatus(message, true);
            ShowToastMessage(message);
            if (focus != null && focus.Enabled) focus.FocusBox(true);
            try { System.Media.SystemSounds.Beep.Play(); }
            catch { }
            return false;
        }

        private static string ValidateFolder(string folder, out string full)
        {
            full = folder;
            try
            {
                if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "Đường dẫn thư mục tải về có ký tự không hợp lệ.";
                if (!Path.IsPathRooted(folder)) return "Hãy nhập đường dẫn đầy đủ cho thư mục tải về, ví dụ C:\\Users\\Ten\\Downloads.";
                full = Path.GetFullPath(folder);
                return null;
            }
            catch (Exception ex)
            {
                return "Đường dẫn thư mục tải về không hợp lệ: " + ex.Message;
            }
        }

        private bool TryCommit()
        {
            MainTouchKeypad.CloseCurrent();
            SetFooterStatus("", false);
            var after = ReadUi();
            string folderError = ValidateFolder(after.DownloadFolder, out string fullFolder);
            if (folderError != null) return Fail(PageGeneral, folderError, _downloadFolder);
            after.DownloadFolder = fullFolder;
            string newPassword = null;
            if (after.UseFixedPassword)
            {
                string password = _fixedPassword.Text ?? "";
                string confirm = _fixedConfirm.Text ?? "";
                if (password.Length == 0 && confirm.Length == 0)
                {
                    if (!HasStoredFixedPassword) return Fail(PageSecurity, "Hãy đặt mật khẩu cố định (ít nhất " + MinFixedPasswordLength + " ký tự) hoặc tắt tùy chọn Dùng mật khẩu cố định.", _fixedPassword);
                }
                else
                {
                    if (password.Trim().Length < MinFixedPasswordLength) return Fail(PageSecurity, "Mật khẩu cố định phải có ít nhất " + MinFixedPasswordLength + " ký tự.", _fixedPassword);
                    if (!string.Equals(password, confirm, StringComparison.Ordinal)) return Fail(PageSecurity, "Hai lần nhập mật khẩu cố định không khớp. Vui lòng nhập lại.", _fixedConfirm);
                    newPassword = password;
                }
            }
            if (after.RelayServer.Length > 0 && !TryParseRelay(after.RelayServer, out string relayError)) return Fail(PageConnection, relayError, _relayServer);
            if (after.DirectEnabled && after.RunRelayServer && after.DirectPort == after.RelayServerPort) return Fail(PageConnection, "Cổng kết nối trực tiếp và cổng máy chủ trung gian phải khác nhau.", null);
            if (!Directory.Exists(after.DownloadFolder))
            {
                try { Directory.CreateDirectory(after.DownloadFolder); }
                catch (Exception ex) { return Fail(PageGeneral, "Không tạo được thư mục tải về: " + ex.Message, _downloadFolder); }
            }
            after.FixedPasswordProtected = _config.FixedPasswordProtected ?? "";
            if (newPassword != null)
            {
                string previous = _config.FixedPasswordProtected;
                try
                {
                    _config.SetFixedPassword(newPassword);
                    after.FixedPasswordProtected = _config.FixedPasswordProtected ?? "";
                }
                catch (Exception ex)
                {
                    _config.FixedPasswordProtected = previous;
                    Log.Error("Không mã hóa được mật khẩu cố định", ex);
                    return Fail(PageSecurity, "Không lưu được mật khẩu cố định trên máy này: " + ex.Message, _fixedPassword);
                }
            }
            var before = _initial;
            if (newPassword == null && !after.DiffersFrom(before)) return true;
            after.WriteTo(_config);
            try
            {
                if (_owner != null && !_owner.IsDisposed) _owner.ApplySettingsChange(before, after);
                else _config.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Không áp dụng được cài đặt", ex);
                SetFooterStatus("Đã lưu nhưng chưa áp dụng được: " + ex.Message, true);
            }
            _initial = after.Clone();
            _fixedPassword.Text = "";
            _fixedConfirm.Text = "";
            UpdateFixedState();
            UpdateRelayStatus();
            return true;
        }

        private void Save()
        {
            if (!_saveButton.Enabled) return;
            if (!TryCommit()) return;
            _closeConfirmed = true;
            DialogResult = DialogResult.OK;
            Close();
        }

        private bool ConfirmDiscard()
        {
            if (!HasPendingChanges()) return true;
            var buttons = new[]
            {
                new MainMessageButton(MainMessageDialog.CancelText, DialogResult.Cancel),
                new MainMessageButton("Không lưu", DialogResult.No),
                new MainMessageButton("Lưu", DialogResult.Yes, FlatKind.Primary, Glyphs.Save)
            };
            var answer = MainMessageDialog.Show(this, "Lưu thay đổi trước khi đóng?", "Bạn có thay đổi cài đặt chưa được lưu.", MainMessageKind.Question, buttons, 2, 0);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes) return TryCommit();
            return true;
        }

        private void RequestCancel()
        {
            MainTouchKeypad.CloseCurrent();
            if (!ConfirmDiscard()) return;
            _closeConfirmed = true;
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private MainInputBox FocusedInput()
        {
            foreach (var input in _inputs)
            {
                if (input.Box.Focused) return input;
            }
            return null;
        }

        private bool KeypadOpen()
        {
            foreach (var input in _inputs)
            {
                if (MainTouchKeypad.IsOpenFor(input.Box)) return true;
            }
            return false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape:
                    if (KeypadOpen())
                    {
                        MainTouchKeypad.CloseCurrent();
                        return true;
                    }
                    RequestCancel();
                    return true;
                case Keys.Control | Keys.S:
                    Save();
                    return true;
                case Keys.Control | Keys.Tab:
                    SelectPage((_nav.SelectedIndex + 1) % PageCount);
                    return true;
                case Keys.Control | Keys.Shift | Keys.Tab:
                    SelectPage((_nav.SelectedIndex + PageCount - 1) % PageCount);
                    return true;
                case Keys.Enter:
                    var input = FocusedInput();
                    if (input == null) break;
                    if (input == _relayServer) TestRelay();
                    else Save();
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            MainTouchKeypad.CloseCurrent();
            if (!_closeConfirmed && e.CloseReason == CloseReason.UserClosing && !ConfirmDiscard())
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            _statusTimer.Stop();
            _serviceBusy?.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _closed = true;
                _statusTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class FieldRow : MainAutoHeightControl
        {
            private readonly Control _field;
            private readonly string _description;

            public FieldRow(string title, string description, Control field)
            {
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                _description = description ?? "";
                _field = field;
                Controls.Add(field);
                field.SizeChanged += (s, e) =>
                {
                    FitHeight();
                    ArrangeChildren();
                };
                Font = Theme.Medium;
                Text = title ?? "";
            }

            private static int Indent => Theme.S(10);

            private bool Stacked(int width) => width - _field.Width - Theme.S(24) - Indent < Theme.S(220);

            private int TextWidth(int width) => Math.Max(Theme.S(60), Stacked(width) ? width - Indent * 2 : width - _field.Width - Theme.S(24) - Indent * 2);

            private void MeasureText(int width, out int titleHeight, out int descriptionHeight)
            {
                int textWidth = TextWidth(width);
                titleHeight = MainPaint.Measure(Text, Font, textWidth, MainPaint.WrapLeft).Height;
                descriptionHeight = _description.Length > 0 ? MainPaint.Measure(_description, Theme.Small, textWidth, MainPaint.WrapLeft).Height + Theme.S(3) : 0;
            }

            protected override int MeasureHeight(int width)
            {
                if (_field == null) return Theme.S(50);
                MeasureText(width, out int titleHeight, out int descriptionHeight);
                if (Stacked(width)) return Theme.S(10) + titleHeight + descriptionHeight + Theme.S(10) + _field.Height + Theme.S(10);
                return Math.Max(Theme.S(56), Math.Max(titleHeight + descriptionHeight + Theme.S(22), _field.Height + Theme.S(14)));
            }

            protected override void ArrangeChildren()
            {
                if (_field == null) return;
                if (Stacked(Width))
                {
                    MeasureText(Width, out int titleHeight, out int descriptionHeight);
                    _field.Location = new Point(Indent, Theme.S(10) + titleHeight + descriptionHeight + Theme.S(10));
                }
                else
                {
                    _field.Location = new Point(Width - _field.Width - Indent, (Height - _field.Height) / 2);
                }
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(MainPaint.ParentBack(this));
                if (_field == null) return;
                MeasureText(Width, out int titleHeight, out int descriptionHeight);
                int textWidth = TextWidth(Width);
                int top = Stacked(Width) ? Theme.S(10) : (Height - titleHeight - descriptionHeight) / 2;
                MainPaint.Text(g, Text, Font, new Rectangle(Indent, top, textWidth, titleHeight), Enabled ? Theme.Text : Theme.TextMuted, MainPaint.WrapLeft);
                if (descriptionHeight > 0) MainPaint.Text(g, _description, Theme.Small, new Rectangle(Indent, top + titleHeight + Theme.S(3), textWidth, descriptionHeight - Theme.S(3)), Theme.TextMuted, MainPaint.WrapLeft);
            }
        }

        private sealed class ButtonRow : MainAutoHeightControl
        {
            private readonly List<Control> _items = new List<Control>();

            public ButtonRow(params Control[] items)
            {
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                foreach (var item in items)
                {
                    if (item == null) continue;
                    _items.Add(item);
                    Controls.Add(item);
                    item.SizeChanged += (s, e) =>
                    {
                        FitHeight();
                        Arrange(Width, true);
                    };
                }
            }

            protected override int MeasureHeight(int width) => Arrange(width, false);

            protected override void ArrangeChildren()
            {
                Arrange(Width, true);
            }

            private int Arrange(int width, bool apply)
            {
                int gap = Theme.S(10);
                int x = 0;
                int y = 0;
                int rowHeight = 0;
                foreach (var item in _items)
                {
                    if (x > 0 && x + item.Width > width)
                    {
                        x = 0;
                        y += rowHeight + gap;
                        rowHeight = 0;
                    }
                    if (apply) item.Location = new Point(x, y);
                    x += item.Width + gap;
                    rowHeight = Math.Max(rowHeight, item.Height);
                }
                return Math.Max(Theme.S(10), y + rowHeight + Theme.S(2));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(MainPaint.ParentBack(this));
            }
        }

        private sealed class BusyLine : MainAutoHeightControl
        {
            private readonly MainSpinner _spinner;

            public BusyLine()
            {
                _spinner = new MainSpinner { Size = new Size(Theme.S(26), Theme.S(26)) };
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                BackColor = Theme.SurfaceAlt;
                Controls.Add(_spinner);
                Font = Theme.Normal;
            }

            private int TextLeft => Theme.S(50);

            public bool Active { get; private set; }

            public void Start(string text)
            {
                Active = true;
                Text = text ?? "";
                Visible = true;
                _spinner.Start();
                Invalidate();
            }

            public void Stop()
            {
                Active = false;
                _spinner.Stop();
                Visible = false;
            }

            protected override int MeasureHeight(int width)
            {
                int h = MainPaint.Measure(Text, Font, Math.Max(Theme.S(40), width - TextLeft - Theme.S(14)), MainPaint.WrapLeft).Height;
                return Math.Max(Theme.S(48), h + Theme.S(24));
            }

            protected override void ArrangeChildren()
            {
                if (_spinner != null) _spinner.Location = new Point(Theme.S(14), (Height - _spinner.Height) / 2);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(MainPaint.ParentBack(this));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                MainPaint.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.S(8f), BackColor);
                g.SmoothingMode = SmoothingMode.None;
                int textWidth = Math.Max(Theme.S(40), Width - TextLeft - Theme.S(14));
                int h = MainPaint.Measure(Text, Font, textWidth, MainPaint.WrapLeft).Height;
                MainPaint.Text(g, Text, Font, new Rectangle(TextLeft, Math.Max(0, (Height - h) / 2), textWidth, h), Theme.Text, MainPaint.WrapLeft);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _spinner?.Stop();
                base.Dispose(disposing);
            }
        }
    }
}
