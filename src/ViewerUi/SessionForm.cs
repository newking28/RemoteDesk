using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class SessionForm : Form
    {
        private const string ShortcutGlyph = "";
        private const string QualityGlyph = "";
        private const string ProcessGlyph = "";
        private const string OpenAppGlyph = "";
        private const string ChevronUpGlyph = "";
        private const string ChevronDownGlyph = "";
        private const string SleepGlyph = "";
        private const string HelpGlyph = "";
        private const int ToolbarConcealDelayMs = 1500;
        private const int EdgeDwellMs = 200;
        private const int PullTabWidth = 112;
        private const int PullTabHeight = 34;
        private const int MonitorPriority = 45;
        private const int MultiMonitorPriority = 72;

        private static readonly Color ViewBackColor = Color.FromArgb(18, 19, 22);

        private readonly AppConfig _config;
        private readonly AppConfig _settings;
        private readonly string _targetLabel;
        private readonly RemoteView _view;
        private readonly VuiToolbar _toolbar;
        private readonly VuiStatusBar _status;
        private readonly VuiKeyboardPanel _keyboard;
        private readonly VuiModifierStrip _modifiers;
        private readonly VuiEndOverlay _overlay;
        private readonly FlatButton _pullTab;
        private readonly VuiKeySender _keys;
        private readonly ToolTip _tips;
        private readonly VuiShortcutActions _shortcutActions;
        private readonly System.Windows.Forms.Timer _statusTimer;
        private readonly System.Windows.Forms.Timer _slideTimer;
        private readonly System.Windows.Forms.Timer _edgeTimer;
        private readonly System.Windows.Forms.Timer _chatTimer;
        private readonly Action<Action> _runPosted;
        private readonly StringBuilder _statusText = new StringBuilder(192);
        private volatile ViewerSession _session;
        private volatile bool _closed;
        private Func<CancellationToken, ViewerSession> _reconnectHandler;
        private VuiToolbarEntry _shortcutsEntry;
        private VuiToolbarEntry _modifierEntry;
        private VuiToolbarEntry _keyboardEntry;
        private VuiToolbarEntry _mouseEntry;
        private VuiToolbarEntry _clipboardEntry;
        private VuiToolbarEntry _monitorEntry;
        private VuiToolbarEntry _qualityEntry;
        private VuiToolbarEntry _zoomEntry;
        private VuiToolbarEntry _filesEntry;
        private VuiToolbarEntry _chatEntry;
        private VuiToolbarEntry _toolsEntry;
        private VuiToolbarEntry _snapshotEntry;
        private VuiToolbarEntry _recordEntry;
        private VuiToolbarEntry _fullscreenEntry;
        private VuiToolbarEntry _disconnectEntry;
        private VuiToolbarEntry _hideEntry;
        private bool _ready;
        private bool _arranging;
        private bool _keyboardVisible;
        private bool _toolbarHidden;
        private bool _fullscreen;
        private bool _toolbarRevealed = true;
        private int _toolbarOffset;
        private long _edgeSinceMs;
        private long _toolbarActiveMs;
        private FormBorderStyle _savedBorder = FormBorderStyle.Sizable;
        private FormWindowState _savedState = FormWindowState.Normal;
        private Rectangle _savedBounds;
        private bool _closeConfirmed;
        private bool _shutdown;
        private bool _overlayShown;
        private string _zoomText = "";

        public SessionForm(ViewerSession session, AppConfig config, string targetLabel)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _config = config;
            _settings = config ?? new AppConfig();
            if (_settings.CustomShortcuts == null) _settings.CustomShortcuts = new List<CustomShortcut>();
            _targetLabel = (targetLabel ?? "").Trim();
            _runPosted = RunPosted;
            Theme.ApplyForm(this);
            SuspendLayout();
            BackColor = ViewBackColor;
            ForeColor = Theme.DarkText;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(Theme.S(440), Theme.S(320));
            AllowDrop = true;
            _tips = new ToolTip { InitialDelay = 700, ReshowDelay = 250, AutoPopDelay = 9000 };
            _keys = new VuiKeySender(() => _session, InputBlockedReason);
            _keys.Toast += OnKeysToast;
            _keys.LockRequested += OnKeysLockRequested;
            _shortcutActions = new VuiShortcutActions
            {
                Run = keys => _keys.Shortcut(keys),
                Tap = TapKey,
                Custom = () => _settings.CustomShortcuts,
                AddCustom = AddCustomShortcut,
                RemoveCustom = RemoveCustomShortcut,
                ReleaseHeld = () => _keys.ReleaseAll(true),
                HeldText = () => _keys.HeldText(),
                Wrap = Wrap
            };
            _view = new RemoteView { AllowDrop = true, BackColor = ViewBackColor };
            _toolbar = new VuiToolbar();
            _modifiers = new VuiModifierStrip(_keys);
            _keyboard = new VuiKeyboardPanel(_keys) { Visible = false };
            _status = new VuiStatusBar();
            _overlay = new VuiEndOverlay { Visible = false };
            _pullTab = new FlatButton
            {
                Kind = FlatKind.Toolbar,
                Glyph = ChevronDownGlyph,
                GlyphSize = 11f,
                Text = "",
                Radius = 8,
                Visible = false,
                Size = new Size(Theme.S(PullTabWidth), Theme.S(PullTabHeight))
            };
            _pullTab.Click += (s, e) => Guard(ShowToolbarFromTab);
            BuildToolbar();
            Controls.Add(_view);
            Controls.Add(_status);
            Controls.Add(_keyboard);
            Controls.Add(_toolbar);
            Controls.Add(_pullTab);
            Controls.Add(_overlay);
            _view.SendToBack();
            _toolbar.BringToFront();
            _pullTab.BringToFront();
            _overlay.BringToFront();
            _statusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _statusTimer.Tick += OnStatusTick;
            _slideTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _slideTimer.Tick += OnSlideTick;
            _edgeTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _edgeTimer.Tick += OnEdgeTick;
            _chatTimer = new System.Windows.Forms.Timer { Interval = ChatDrainIntervalMs };
            _chatTimer.Tick += OnChatTimerTick;
            WireView();
            WireKeyboard();
            WireDragDrop();
            _toolbar.MenuOpened += OnToolbarMenuOpened;
            _toolbar.MenuClosed += OnToolbarMenuClosed;
            AttachToolTips();
            try
            {
                Bind(session);
                ApplyModeVisibility(session);
                UpdateMonitorPriority();
                ApplyInitialSettings(session);
                UpdateTitle();
                PlaceInitially(session);
                _ready = true;
                ResumeLayout(false);
                ArrangeChildren();
                UpdateZoomLabel();
                UpdateUiState();
                UpdateStatus();
                _statusTimer.Start();
            }
            catch
            {
                _closed = true;
                _shutdown = true;
                Unbind();
                try { _view.Decoder = null; }
                catch (Exception ex) { Log.Warn("Không gỡ được bộ giải mã khỏi khung xem: " + ex.Message); }
                try { Dispose(); }
                catch (Exception ex) { Log.Warn("Không dọn được cửa sổ phiên lỗi: " + ex.Message); }
                throw;
            }
        }

        public ViewerSession Session => _session;

        public Func<CancellationToken, ViewerSession> ReconnectHandler
        {
            get => _reconnectHandler;
            set
            {
                _reconnectHandler = value;
                if (_ready && _ended && _reconnect == null && !_closed && !IsDisposed) ShowEndedOverlay();
            }
        }

        private string DisplayName
        {
            get
            {
                var info = _session?.Info;
                if (info != null && !string.IsNullOrWhiteSpace(info.HostName)) return info.HostName.Trim();
                return _targetLabel.Length > 0 ? _targetLabel : "Máy kia";
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            VuiNative.UseDarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ArrangeChildren();
            FocusViewSoon();
            if (!_ended) ShowToast("Đã kết nối tới " + DisplayName, 2500);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            FocusViewSoon();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            SendMenuMaskIfHeld();
            base.OnDeactivate(e);
            if (!_ready || _closed || IsDisposed) return;
            ReleaseInputOnFocusLoss();
        }

        private void SendMenuMaskIfHeld()
        {
            bool menuKeysHeld = _physicalMenuKeys != 0;
            _physicalMenuKeys = 0;
            if (!menuKeysHeld || !_ready || _closed || IsDisposed || !_inputAllowed || _ended) return;
            try { _keys.SendMenuMask(); }
            catch (Exception ex) { Log.Warn("Không gửi được phím chặn menu: " + ex.Message); }
        }

        private void ReleaseInputOnFocusLoss()
        {
            var session = _session;
            bool alive = session != null && !session.IsEnded && !_ended;
            try { _keyboard.ReleaseHeldKey(); }
            catch (Exception ex) { Log.Warn("Không nhả được phím đang giữ trên bàn phím ảo: " + ex.Message); }
            try { if (_view.LeftButtonLocked) _view.LeftButtonLocked = false; }
            catch (Exception ex) { Log.Warn("Không nhả được chuột trái: " + ex.Message); }
            try { _keys.ReleaseAll(alive); }
            catch (Exception ex) { Log.Warn("Không nhả được phím giữ khi cửa sổ mất tiêu điểm: " + ex.Message); }
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            ArrangeChildren();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closeConfirmed && _recorder != null && e.CloseReason == CloseReason.UserClosing)
            {
                bool stop = VuiConfirm.Ask(this, "Đang ghi hình", "Bạn đang ghi hình phiên làm việc này. Dừng ghi hình và đóng cửa sổ?", "Dừng và đóng", true);
                if (!stop)
                {
                    e.Cancel = true;
                    base.OnFormClosing(e);
                    return;
                }
                _closeConfirmed = true;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Shutdown();
            base.OnFormClosed(e);
        }

        private void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            _closed = true;
            _statusTimer.Stop();
            _slideTimer.Stop();
            _edgeTimer.Stop();
            _chatTimer.Stop();
            ClearPendingChats();
            AbandonReconnect();
            StopRecording(null);
            var session = _session;
            try
            {
                if (session != null && !session.IsEnded && _inputAllowed)
                {
                    _keys.ReleaseAll(true);
                    session.SendReleaseAll();
                }
                else
                {
                    _keys.ReleaseAll(false);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không nhả được phím khi đóng: " + ex.Message);
            }
            UnwireView();
            CloseChildForms(true);
            Unbind();
            try { _view.Decoder = null; }
            catch (Exception ex) { Log.Warn("Không gỡ được bộ giải mã khỏi khung xem: " + ex.Message); }
            if (session != null) DisposeSessionInBackground(session, "Người điều khiển đã đóng phiên");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { Shutdown(); }
                catch (Exception ex) { Log.Error("Lỗi khi dọn dẹp cửa sổ phiên", ex); }
                _closed = true;
                _statusTimer?.Dispose();
                _slideTimer?.Dispose();
                _edgeTimer?.Dispose();
                _chatTimer?.Dispose();
                _tips?.Dispose();
                if (_keys != null)
                {
                    _keys.Toast -= OnKeysToast;
                    _keys.LockRequested -= OnKeysLockRequested;
                }
                var chat = _chat;
                _chat = null;
                if (chat != null && !chat.IsDisposed)
                {
                    try { chat.Dispose(); }
                    catch (Exception ex) { Log.Warn("Không đóng được cửa sổ chat: " + ex.Message); }
                }
            }
            base.Dispose(disposing);
        }

        private void BuildToolbar()
        {
            _shortcutsEntry = _toolbar.AddDropDown("Phím tắt", ShortcutGlyph, 100, items => VuiShortcuts.BuildMenu(items, _shortcutActions));
            _modifierEntry = _toolbar.AddCustom(_modifiers, VuiModifierStrip.StripWidth, 92, "Phím giữ (Ctrl, Alt, Shift, Win)", Glyphs.Keyboard, BuildModifierMenu);
            _keyboardEntry = _toolbar.AddButton("Bàn phím", Glyphs.Keyboard, 96, () => Guard(ToggleKeyboard));
            _keyboardEntry.IsChecked = () => _keyboardVisible;
            _mouseEntry = _toolbar.AddDropDown("Chuột", Glyphs.Mouse, 85, BuildMouseMenu);
            _clipboardEntry = _toolbar.AddDropDown("Clipboard", Glyphs.Clipboard, 60, BuildClipboardMenu);
            _monitorEntry = _toolbar.AddDropDown("Màn hình", Glyphs.Monitor, MonitorPriority, BuildMonitorMenu);
            _qualityEntry = _toolbar.AddDropDown("Chất lượng", QualityGlyph, 40, BuildQualityMenu);
            _zoomEntry = _toolbar.AddDropDown("Thu phóng", Glyphs.Zoom, 70, BuildZoomMenu);
            _zoomEntry.Width = ZoomButtonWidth();
            _zoomEntry.MenuText = () => string.IsNullOrEmpty(_zoomText) ? "Thu phóng" : "Thu phóng (" + _zoomText + ")";
            _filesEntry = _toolbar.AddButton("Truyền file", Glyphs.Folder, 55, () => Guard(ShowFileTransfer));
            _chatEntry = _toolbar.AddButton("Chat", Glyphs.Chat, 65, () => Guard(ShowChat));
            _toolsEntry = _toolbar.AddDropDown("Công cụ", Glyphs.Tools, 50, BuildToolsMenu);
            _snapshotEntry = _toolbar.AddButton("Chụp ảnh", Glyphs.Camera, 30, () => Guard(TakeSnapshot));
            _recordEntry = _toolbar.AddButton("Ghi hình", Glyphs.Record, 35, () => Guard(ToggleRecording));
            _recordEntry.IsChecked = () => _recorder != null;
            _fullscreenEntry = _toolbar.AddButton("Toàn màn hình", Glyphs.FullScreen, 75, () => Guard(ToggleFullscreen));
            _fullscreenEntry.IsChecked = () => _fullscreen;
            _disconnectEntry = _toolbar.AddButton("Ngắt kết nối", Glyphs.Close, 0, DisconnectClicked, true);
            _disconnectEntry.Button.Kind = FlatKind.Danger;
            _hideEntry = _toolbar.AddButton("Ẩn", ChevronUpGlyph, 0, () => Guard(HideToolbar), true);
        }

        private static int ZoomButtonWidth()
        {
            int width = VuiToolbar.MeasureButtonWidth("Thu phóng", true);
            width = Math.Max(width, VuiToolbar.MeasureButtonWidth("Vừa 100%", true));
            width = Math.Max(width, VuiToolbar.MeasureButtonWidth("Kéo giãn", true));
            width = Math.Max(width, VuiToolbar.MeasureButtonWidth("800%", true));
            return width;
        }

        private void AttachToolTips()
        {
            SetTip(_shortcutsEntry, "Menu phím tắt: sao chép, dán, Alt+Tab, Ctrl+Alt+Del, phím Windows...");
            SetTip(_keyboardEntry, "Hiện hoặc ẩn bàn phím ảo (chạm 3 ngón tay vào màn hình để bật nhanh)");
            SetTip(_mouseEntry, MouseTip);
            SetTip(_clipboardEntry, "Đồng bộ và gửi clipboard giữa hai máy");
            SetTip(_monitorEntry, "Chọn màn hình của máy kia");
            SetTip(_qualityEntry, "Chất lượng hình ảnh, tốc độ khung hình, độ phân giải");
            SetTip(_zoomEntry, "Thu phóng hình ảnh (có thể chụm hai ngón tay để phóng to)");
            SetTip(_filesEntry, "Truyền file giữa hai máy (có thể kéo thả file vào cửa sổ này)");
            SetTip(_chatEntry, "Trò chuyện với người dùng máy kia");
            SetTip(_toolsEntry, "Thông tin hệ thống, tiến trình, chạy lệnh, khóa hoặc tắt máy");
            SetTip(_snapshotEntry, "Chụp ảnh màn hình máy kia (lưu vào thư mục Ảnh và sao chép vào clipboard)");
            SetTip(_recordEntry, "Ghi hình phiên làm việc thành video");
            SetTip(_fullscreenEntry, "Toàn màn hình (đưa chuột lên mép trên để hiện thanh công cụ)");
            SetTip(_disconnectEntry, "Ngắt kết nối và đóng cửa sổ");
            SetTip(_hideEntry, "Ẩn thanh công cụ");
            _tips.SetToolTip(_pullTab, "Hiện thanh công cụ");
            _modifiers.AttachToolTips(_tips);
            _keyboard.AttachToolTips(_tips);
        }

        private void SetTip(VuiToolbarEntry entry, string text)
        {
            if (entry?.Button != null) _tips.SetToolTip(entry.Button, text);
        }

        private void ApplyModeVisibility(ViewerSession session)
        {
            bool control = session.Mode == ConnectMode.Control;
            _toolbar.SetEntryHidden(_shortcutsEntry, !control);
            _toolbar.SetEntryHidden(_modifierEntry, !control);
            _toolbar.SetEntryHidden(_keyboardEntry, !control);
            _toolbar.SetEntryHidden(_clipboardEntry, !control);
            _toolbar.SetEntryHidden(_filesEntry, session.Mode == ConnectMode.ViewOnly);
            if (!control && _keyboardVisible) SetKeyboardVisible(false, false);
        }

        private void UpdateMonitorPriority()
        {
            var monitors = _session?.MonitorList;
            int count = 0;
            if (monitors != null)
            {
                foreach (var monitor in monitors)
                {
                    if (monitor != null) count++;
                }
            }
            _toolbar.SetEntryPriority(_monitorEntry, count > 1 ? MultiMonitorPriority : MonitorPriority);
        }

        private void ApplyInitialSettings(ViewerSession session)
        {
            var options = (session.Options ?? new SessionOptionsMsg()).Clone();
            options.Quality = (QualityPreset)ClampInt(_settings.DefaultQuality, (int)QualityPreset.Auto, (int)QualityPreset.Lossless);
            options.MaxFps = (byte)ClampInt(_settings.DefaultFps <= 0 ? 30 : _settings.DefaultFps, 1, 60);
            options.ScalePercent = (byte)ClampInt(_settings.DefaultScalePercent <= 0 ? 100 : _settings.DefaultScalePercent, 25, 100);
            options.ClipboardSync = _settings.AutoClipboardSync;
            options.ViewOnly = session.Mode == ConnectMode.ViewOnly;
            TryApplyOptions(session, options);
            var touch = (TouchMode)ClampInt(_settings.TouchMode, (int)TouchMode.DirectMouse, (int)TouchMode.NativeTouch);
            if (touch == TouchMode.NativeTouch && !session.HasCapability(Caps.TouchInjection)) touch = TouchMode.DirectMouse;
            try
            {
                _view.ScaleMode = ViewScaleMode.Fit;
                _view.TouchMode = touch;
                _view.ShowRemoteCursor = _settings.ShowRemoteCursor;
                _view.CaptureSystemKeys = _settings.CaptureSystemKeys;
            }
            catch (Exception ex)
            {
                Log.Error("Không áp dụng được cài đặt khung xem", ex);
            }
            _keyboard.SetCustomShortcuts(_settings.CustomShortcuts);
            _keyboardVisible = _settings.KeyboardPanelVisible && session.Mode == ConnectMode.Control;
            if (_keyboardEntry.Button != null) _keyboardEntry.Button.Checked = _keyboardVisible;
        }

        private static int ClampInt(int value, int min, int max) => value < min ? min : value > max ? max : value;

        private static void TryApplyOptions(ViewerSession session, SessionOptionsMsg options)
        {
            if (session == null || options == null) return;
            try { session.ApplyOptions(options); }
            catch (Exception ex) { Log.Warn("Không gửi được tùy chọn phiên: " + ex.Message); }
        }

        private void UpdateTitle()
        {
            var info = _session?.Info;
            string name = DisplayName;
            string id = info != null && !string.IsNullOrWhiteSpace(info.HostId) ? IdGen.FormatId(info.HostId) : "";
            string title = id.Length > 0 ? name + " (" + id + ") — RemoteDesk" : name + " — RemoteDesk";
            if (Text != title) Text = title;
        }

        private void PlaceInitially(ViewerSession session)
        {
            Screen screen;
            try { screen = Screen.FromPoint(Control.MousePosition); }
            catch (Exception) { screen = Screen.PrimaryScreen; }
            Rectangle work = screen.WorkingArea;
            Size frame = EstimateFrameSize(session);
            bool maximize = !frame.IsEmpty && (frame.Width > work.Width * 0.8 || frame.Height > work.Height * 0.8);
            Size outer;
            if (frame.IsEmpty || maximize)
            {
                outer = new Size(work.Width * 3 / 4, work.Height * 3 / 4);
            }
            else
            {
                int extra = VuiToolbar.BarHeight + VuiStatusBar.BarHeight;
                if (_keyboardVisible) extra += _keyboard.GetPreferredHeight(Math.Max(frame.Width, Theme.S(640)));
                outer = SizeFromClientSize(new Size(frame.Width, frame.Height + extra));
            }
            outer = new Size(
                ClampInt(outer.Width, MinimumSize.Width, Math.Max(MinimumSize.Width, work.Width)),
                ClampInt(outer.Height, MinimumSize.Height, Math.Max(MinimumSize.Height, work.Height)));
            Bounds = new Rectangle(
                work.Left + Math.Max(0, (work.Width - outer.Width) / 2),
                work.Top + Math.Max(0, (work.Height - outer.Height) / 2),
                outer.Width,
                outer.Height);
            if (maximize) WindowState = FormWindowState.Maximized;
        }

        private static Size EstimateFrameSize(ViewerSession session)
        {
            try
            {
                var decoder = session.Decoder;
                if (decoder != null && decoder.Width > 0 && decoder.Height > 0) return new Size(decoder.Width, decoder.Height);
            }
            catch (ObjectDisposedException)
            {
                return Size.Empty;
            }
            var monitors = session.MonitorList;
            var options = session.Options;
            int index = options != null ? options.MonitorIndex : 0;
            Rectangle bounds = Rectangle.Empty;
            if (monitors != null)
            {
                foreach (var monitor in monitors)
                {
                    if (monitor == null) continue;
                    if (index < 0)
                    {
                        bounds = bounds.IsEmpty ? monitor.Bounds : Rectangle.Union(bounds, monitor.Bounds);
                    }
                    else if (monitor.Index == index)
                    {
                        bounds = monitor.Bounds;
                        break;
                    }
                }
                if (bounds.IsEmpty && monitors.Count > 0 && monitors[0] != null) bounds = monitors[0].Bounds;
            }
            if (bounds.Width <= 0 || bounds.Height <= 0) return Size.Empty;
            int scale = options != null && options.ScalePercent > 0 ? options.ScalePercent : 100;
            return new Size(Math.Max(1, bounds.Width * scale / 100), Math.Max(1, bounds.Height * scale / 100));
        }

        private void ArrangeChildren()
        {
            if (!_ready || _arranging || IsDisposed || WindowState == FormWindowState.Minimized) return;
            _arranging = true;
            try
            {
                var client = ClientRectangle;
                int width = Math.Max(0, client.Width);
                int height = Math.Max(0, client.Height);
                int barHeight = VuiToolbar.BarHeight;
                int top = 0;
                if (_fullscreen)
                {
                    _toolbar.SetBounds(0, _toolbarOffset, width, barHeight);
                    _toolbar.Visible = _toolbarOffset > -barHeight;
                }
                else if (_toolbarHidden)
                {
                    _toolbar.Visible = false;
                    _toolbar.SetBounds(0, 0, width, barHeight);
                }
                else
                {
                    _toolbar.SetBounds(0, 0, width, barHeight);
                    _toolbar.Visible = true;
                    top = barHeight;
                }
                int bottom = height;
                bool statusVisible = !_fullscreen;
                _status.Visible = statusVisible;
                if (statusVisible)
                {
                    int statusHeight = Math.Min(VuiStatusBar.BarHeight, Math.Max(0, height - top));
                    _status.SetBounds(0, height - statusHeight, width, statusHeight);
                    bottom -= statusHeight;
                }
                if (_keyboardVisible)
                {
                    int available = Math.Max(0, bottom - top);
                    int panelHeight = _keyboard.GetPreferredHeight(width);
                    panelHeight = Math.Min(panelHeight, Math.Max(VuiKeyboardPanel.HeaderHeight, available - Theme.S(150)));
                    panelHeight = Math.Min(panelHeight, available);
                    if (panelHeight > 0)
                    {
                        _keyboard.SetBounds(0, bottom - panelHeight, width, panelHeight);
                        _keyboard.Visible = true;
                        bottom -= panelHeight;
                    }
                    else
                    {
                        _keyboard.Visible = false;
                    }
                }
                else
                {
                    _keyboard.Visible = false;
                }
                _view.SetBounds(0, top, width, Math.Max(0, bottom - top));
                bool showTab = _fullscreen ? _toolbarOffset <= -barHeight : _toolbarHidden;
                if (showTab)
                {
                    int tabWidth = Math.Min(Theme.S(PullTabWidth), Math.Max(Theme.S(40), width));
                    _pullTab.SetBounds(Math.Max(0, (width - tabWidth) / 2), 0, tabWidth, Theme.S(PullTabHeight));
                    _pullTab.Visible = true;
                }
                else
                {
                    _pullTab.Visible = false;
                }
                if (_overlayShown)
                {
                    var card = _overlay.MeasureCard(Math.Max(Theme.S(300), _view.Width));
                    int x = _view.Left + Math.Max(0, (_view.Width - card.Width) / 2);
                    int y = _view.Top + Math.Max(0, (_view.Height - card.Height) / 2);
                    _overlay.SetBounds(x, y, card.Width, card.Height);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi sắp xếp giao diện phiên", ex);
            }
            finally
            {
                _arranging = false;
            }
        }

        private void HideToolbar()
        {
            if (_fullscreen)
            {
                ConcealToolbar(true);
                return;
            }
            _toolbarHidden = true;
            ArrangeChildren();
            ShowToast("Chạm nút nhỏ ở mép trên để hiện lại thanh công cụ", 3500);
        }

        private void ShowToolbarFromTab()
        {
            if (_fullscreen)
            {
                RevealToolbar();
                return;
            }
            _toolbarHidden = false;
            ArrangeChildren();
        }

        private void ToggleFullscreen() => SetFullscreen(!_fullscreen);

        private void SetFullscreen(bool on)
        {
            if (_fullscreen == on) return;
            if (on)
            {
                _savedBorder = FormBorderStyle;
                _savedState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
                _savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Screen screen;
                try { screen = Screen.FromControl(this); }
                catch (Exception) { screen = Screen.PrimaryScreen; }
                _fullscreen = true;
                _toolbarRevealed = true;
                _toolbarOffset = 0;
                _toolbarActiveMs = Clock.NowMs + 1500;
                _edgeSinceMs = 0;
                SuspendLayout();
                try
                {
                    if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                    FormBorderStyle = FormBorderStyle.None;
                    Bounds = screen.Bounds;
                }
                finally
                {
                    ResumeLayout(false);
                }
                _edgeTimer.Start();
                ShowToast("Đưa chuột lên mép trên hoặc chạm nút nhỏ ở mép trên để hiện thanh công cụ", 3500);
            }
            else
            {
                _fullscreen = false;
                _edgeTimer.Stop();
                _slideTimer.Stop();
                _toolbarOffset = 0;
                _toolbarRevealed = true;
                SuspendLayout();
                try
                {
                    FormBorderStyle = _savedBorder;
                    WindowState = FormWindowState.Normal;
                    if (_savedBounds.Width > 0 && _savedBounds.Height > 0) Bounds = _savedBounds;
                    if (_savedState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
                }
                finally
                {
                    ResumeLayout(false);
                }
            }
            if (_fullscreenEntry.Button != null) _fullscreenEntry.Button.Glyph = _fullscreen ? Glyphs.ExitFullScreen : Glyphs.FullScreen;
            _fullscreenEntry.Glyph = _fullscreen ? Glyphs.ExitFullScreen : Glyphs.FullScreen;
            _toolbar.SetEntryText(_fullscreenEntry, _fullscreen ? "Thoát toàn màn hình" : "Toàn màn hình", true);
            SetTip(_fullscreenEntry, _fullscreen ? "Thoát chế độ toàn màn hình" : "Toàn màn hình (đưa chuột lên mép trên để hiện thanh công cụ)");
            ArrangeChildren();
        }

        private void RevealToolbar()
        {
            if (!_fullscreen) return;
            _toolbarRevealed = true;
            _toolbarActiveMs = Clock.NowMs;
            StartSlide();
        }

        private void ConcealToolbar(bool force)
        {
            if (!_fullscreen || !_toolbarRevealed) return;
            if (!force && (_toolbar.AnyMenuOpen || _overlayShown)) return;
            _toolbarRevealed = false;
            StartSlide();
        }

        private void ConcealOnViewInteraction()
        {
            if (_fullscreen && _toolbarRevealed && !_toolbar.AnyMenuOpen && !_overlayShown) ConcealToolbar(false);
        }

        private void StartSlide()
        {
            int target = _toolbarRevealed ? 0 : -VuiToolbar.BarHeight;
            if (_toolbarOffset == target)
            {
                _slideTimer.Stop();
                ArrangeChildren();
                return;
            }
            if (_toolbarRevealed) _toolbar.BringToFront();
            if (!_slideTimer.Enabled) _slideTimer.Start();
        }

        private void OnSlideTick(object sender, EventArgs e)
        {
            int target = _toolbarRevealed ? 0 : -VuiToolbar.BarHeight;
            int step = Math.Max(1, VuiToolbar.BarHeight / 5);
            if (_toolbarOffset < target) _toolbarOffset = Math.Min(target, _toolbarOffset + step);
            else if (_toolbarOffset > target) _toolbarOffset = Math.Max(target, _toolbarOffset - step);
            if (_toolbarOffset == target) _slideTimer.Stop();
            ArrangeChildren();
            if (_pullTab.Visible) _pullTab.BringToFront();
            if (_overlayShown) _overlay.BringToFront();
        }

        private void OnEdgeTick(object sender, EventArgs e)
        {
            if (!_fullscreen || IsDisposed || !IsHandleCreated) return;
            long now = Clock.NowMs;
            Point p;
            try { p = PointToClient(Control.MousePosition); }
            catch (Exception) { return; }
            bool inside = ClientRectangle.Contains(p);
            if (!_toolbarRevealed)
            {
                if (inside && p.Y <= Theme.S(2) && Form.ActiveForm == this)
                {
                    if (_edgeSinceMs == 0)
                    {
                        _edgeSinceMs = now;
                    }
                    else if (now - _edgeSinceMs >= EdgeDwellMs)
                    {
                        _edgeSinceMs = 0;
                        RevealToolbar();
                    }
                }
                else
                {
                    _edgeSinceMs = 0;
                }
                return;
            }
            _edgeSinceMs = 0;
            bool overBar = inside && p.Y < VuiToolbar.BarHeight + Theme.S(12);
            if (overBar || _toolbar.AnyMenuOpen || _overlayShown)
            {
                if (_toolbarActiveMs < now) _toolbarActiveMs = now;
                return;
            }
            if (now - _toolbarActiveMs > ToolbarConcealDelayMs) ConcealToolbar(false);
        }

        private void OnToolbarMenuOpened()
        {
            _toolbarActiveMs = Clock.NowMs;
        }

        private void OnToolbarMenuClosed()
        {
            _toolbarActiveMs = Clock.NowMs;
            FocusViewSoon();
        }

        private void DisconnectClicked()
        {
            try { Close(); }
            catch (Exception ex) { Log.Error("Không đóng được cửa sổ phiên", ex); }
        }

        private Action Wrap(Action action)
        {
            if (action == null) return null;
            return () => Guard(action);
        }

        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi thao tác trong cửa sổ điều khiển", ex);
                ShowToast("Có lỗi xảy ra: " + ex.Message, 6000);
            }
            finally
            {
                FocusViewSoon();
            }
        }

        private void FocusViewSoon()
        {
            if (_closed || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(_runPosted, new object[] { (Action)FocusViewIfAppropriate }); }
            catch (InvalidOperationException) { }
        }

        private void FocusViewIfAppropriate()
        {
            if (_closed || IsDisposed || _view.IsDisposed) return;
            if (Form.ActiveForm != this) return;
            if (_keyboard.Visible && _keyboard.InputFocused) return;
            if (!_view.Focused && _view.CanFocus) _view.Focus();
        }

        private bool PostUi(Action action)
        {
            if (action == null || _closed || IsDisposed) return false;
            try
            {
                if (!IsHandleCreated) return Ui.TryPost(() => RunPosted(action));
                BeginInvoke(_runPosted, new object[] { action });
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void RunPosted(Action action)
        {
            if (_closed || IsDisposed) return;
            try { action(); }
            catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện của phiên", ex); }
        }

        private void ShowToast(string text, int durationMs)
        {
            if (string.IsNullOrEmpty(text) || _view.IsDisposed) return;
            try { _view.ShowToast(text, durationMs); }
            catch (Exception ex) { Log.Warn("Không hiển thị được thông báo: " + ex.Message); }
        }

        private void OnKeysToast(string text, int durationMs)
        {
            if (!IsHandleCreated || InvokeRequired) PostUi(() => ShowToast(text, durationMs));
            else ShowToast(text, durationMs);
        }

        private void DisposeSessionInBackground(ViewerSession session, string reason)
        {
            if (session == null) return;
            var recorderStop = _recorderStopTask;
            Task.Run(() =>
            {
                try
                {
                    if (recorderStop != null && !recorderStop.IsCompleted) recorderStop.Wait(15000);
                }
                catch (Exception ex)
                {
                    Log.Warn("Chờ dừng ghi hình thất bại: " + ex.Message);
                }
                try
                {
                    if (!session.IsEnded && !string.IsNullOrEmpty(reason)) session.Disconnect(reason);
                }
                catch (Exception ex)
                {
                    Log.Warn("Không gửi được yêu cầu ngắt kết nối: " + ex.Message);
                }
                try
                {
                    session.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi khi đóng phiên", ex);
                }
            });
        }
    }
}
