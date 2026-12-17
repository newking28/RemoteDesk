using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class VuiKeyboardPanel : Control
    {
        private sealed class KeyDef
        {
            public KeyDef(ushort vk, string normal, string shifted, float units, float gapBefore, bool letter)
            {
                Vk = vk;
                Normal = normal;
                Shifted = shifted;
                Units = units;
                GapBefore = gapBefore;
                Letter = letter;
            }

            public ushort Vk { get; }
            public string Normal { get; }
            public string Shifted { get; }
            public float Units { get; }
            public float GapBefore { get; }
            public bool Letter { get; }
        }

        private sealed class QuickDef
        {
            public QuickDef(string legend, string caption, bool singleKey, params ushort[] keys)
            {
                Legend = legend;
                Caption = caption;
                SingleKey = singleKey;
                Keys = keys;
            }

            public string Legend { get; }
            public string Caption { get; }
            public bool SingleKey { get; }
            public ushort[] Keys { get; }
        }

        private const float KeyboardUnits = 18.25f;
        private static readonly Color DisabledText = Color.FromArgb(150, 156, 168);

        private static readonly QuickDef[] QuickDefs =
        {
            new QuickDef("Ctrl+C", "Sao chép", false, VirtualKey.Control, VirtualKey.C),
            new QuickDef("Ctrl+V", "Dán", false, VirtualKey.Control, VirtualKey.V),
            new QuickDef("Ctrl+X", "Cắt", false, VirtualKey.Control, VirtualKey.X),
            new QuickDef("Ctrl+Z", "Hoàn tác", false, VirtualKey.Control, VirtualKey.Z),
            new QuickDef("Ctrl+Y", "Làm lại", false, VirtualKey.Control, VirtualKey.Y),
            new QuickDef("Ctrl+A", "Chọn tất cả", false, VirtualKey.Control, VirtualKey.A),
            new QuickDef("Ctrl+S", "Lưu", false, VirtualKey.Control, VirtualKey.S),
            new QuickDef("Ctrl+F", "Tìm", false, VirtualKey.Control, VirtualKey.F),
            new QuickDef("Alt+Tab", "Chuyển cửa sổ", false, VirtualKey.Menu, VirtualKey.Tab),
            new QuickDef("Alt+F4", "Đóng cửa sổ", false, VirtualKey.Menu, VirtualKey.F4),
            new QuickDef("Win", "Menu Start", false, VirtualKey.LWin),
            new QuickDef("Win+D", "Màn hình nền", false, VirtualKey.LWin, VirtualKey.D),
            new QuickDef("Ctrl+Alt+Del", "Bảo mật", false, VirtualKey.Control, VirtualKey.Menu, VirtualKey.Delete),
            new QuickDef("Ctrl+Shift+Esc", "Task Manager", false, VirtualKey.Control, VirtualKey.Shift, VirtualKey.Escape),
            new QuickDef("Esc", "Thoát", true, VirtualKey.Escape),
            new QuickDef("Enter", "Xác nhận", true, VirtualKey.Return),
            new QuickDef("Tab", "Chuyển ô", true, VirtualKey.Tab),
            new QuickDef("Backspace", "Xóa lùi", true, VirtualKey.Back),
            new QuickDef("Delete", "Xóa", true, VirtualKey.Delete),
            new QuickDef("←", "Trái", true, VirtualKey.Left),
            new QuickDef("↑", "Lên", true, VirtualKey.Up),
            new QuickDef("→", "Phải", true, VirtualKey.Right),
            new QuickDef("↓", "Xuống", true, VirtualKey.Down),
            new QuickDef("Home", "Đầu dòng", true, VirtualKey.Home),
            new QuickDef("End", "Cuối dòng", true, VirtualKey.End),
            new QuickDef("PgUp", "Lên trang", true, VirtualKey.Prior),
            new QuickDef("PgDn", "Xuống trang", true, VirtualKey.Next)
        };

        private static readonly KeyDef[][] Rows = BuildRows();

        private readonly VuiKeySender _keys;
        private readonly FlatButton _tabQuick;
        private readonly FlatButton _tabFull;
        private readonly FlatButton _send;
        private readonly FlatButton _sendEnter;
        private readonly FlatButton _close;
        private readonly TextBox _input;
        private readonly Panel _quickHost;
        private readonly Panel _fullHost;
        private readonly List<VuiKeyButton> _quickButtons = new List<VuiKeyButton>();
        private readonly List<VuiKeyButton> _fullKeys = new List<VuiKeyButton>();
        private readonly List<KeyDef> _fullDefs = new List<KeyDef>();
        private readonly System.Windows.Forms.Timer _repeatTimer;
        private readonly Action _stateChangedHandler;
        private VuiKeyButton _heldButton;
        private bool _repeating;
        private bool _fullMode;
        private bool _keysEnabled = true;
        private bool _arranging;
        private bool _initialized;
        private bool _layingOutQuick;
        private bool _layingOutFull;
        private bool _narrowHeader;
        private string _customSignature;
        private Font _letterFont;
        private Font _specialFont;

        public VuiKeyboardPanel(VuiKeySender keys)
        {
            _keys = keys ?? throw new ArgumentNullException(nameof(keys));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.DarkPanel;
            ForeColor = Theme.DarkText;
            Font = Theme.Normal;

            _tabQuick = MakeHeaderButton("Phím tắt nhanh", Glyphs.Star);
            _tabQuick.Click += (s, e) => SetFullMode(false, true);
            _tabFull = MakeHeaderButton("Bàn phím đầy đủ", Glyphs.Keyboard);
            _tabFull.Click += (s, e) => SetFullMode(true, true);

            _input = new TextBox
            {
                Font = Theme.Medium,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                MaxLength = 1000000
            };
            _input.HandleCreated += (s, e) => VuiNative.SetCueBanner(_input, "Nhập văn bản để gửi (hỗ trợ tiếng Việt)...");
            _input.KeyDown += OnInputKeyDown;

            _send = new FlatButton { Text = "Gửi", Kind = FlatKind.Primary, Glyph = Glyphs.Send, GlyphSize = 11f, Font = Theme.Normal };
            _send.Click += (s, e) => SubmitText(false);
            _sendEnter = new FlatButton { Text = "Gửi + Enter", Kind = FlatKind.Toolbar, Font = Theme.Normal, CustomBackColor = Theme.DarkKey };
            _sendEnter.Click += (s, e) => SubmitText(true);
            _close = new FlatButton { Kind = FlatKind.Toolbar, Glyph = Glyphs.Down, GlyphSize = 13f, CustomBackColor = Theme.DarkPanel };
            _close.Click += (s, e) => CloseRequested?.Invoke();

            _quickHost = new Panel { AutoScroll = true, BackColor = Theme.DarkPanel, TabStop = false };
            _quickHost.Layout += (s, e) => LayoutQuickButtons();
            _fullHost = new Panel { BackColor = Theme.DarkPanel, TabStop = false, Visible = false };
            _fullHost.Layout += (s, e) => LayoutFullKeyboard();

            Controls.Add(_tabQuick);
            Controls.Add(_tabFull);
            Controls.Add(_input);
            Controls.Add(_send);
            Controls.Add(_sendEnter);
            Controls.Add(_close);
            Controls.Add(_quickHost);
            Controls.Add(_fullHost);

            _repeatTimer = new System.Windows.Forms.Timer();
            _repeatTimer.Tick += OnRepeatTick;

            BuildQuickButtons(null);
            _stateChangedHandler = RefreshModifierVisuals;
            _keys.StateChanged += _stateChangedHandler;
            UpdateTabs();
            _initialized = true;
            ArrangeHeaderAndContent();
        }

        public event Action CloseRequested;
        public event Action ModeChanged;
        public event Action FocusViewRequested;
        public event Action<int, bool> TextSent;

        public bool FullMode => _fullMode;

        public bool InputFocused => _input.Focused;

        public ToolTip ToolTips { get; set; }

        public static int HeaderHeight => Theme.S(48);

        public void AttachToolTips(ToolTip tips)
        {
            ToolTips = tips;
            if (tips == null) return;
            tips.SetToolTip(_tabQuick, "Các phím tắt hay dùng: sao chép, dán, hoàn tác, chuyển cửa sổ...");
            tips.SetToolTip(_tabFull, "Bàn phím đầy đủ (giữ phím để lặp lại)");
            tips.SetToolTip(_send, "Gửi văn bản sang máy kia (Enter)");
            tips.SetToolTip(_sendEnter, "Gửi văn bản rồi nhấn Enter trên máy kia (Ctrl+Enter)");
            tips.SetToolTip(_close, "Ẩn bàn phím");
        }

        public void SetFullMode(bool full, bool raiseEvent)
        {
            if (full && _fullKeys.Count == 0) BuildFullKeyboard();
            bool changed = _fullMode != full;
            _fullMode = full;
            ReleaseHeldKey();
            UpdateTabs();
            _quickHost.Visible = !full;
            _fullHost.Visible = full;
            ArrangeHeaderAndContent();
            if (changed && raiseEvent) ModeChanged?.Invoke();
        }

        public int GetPreferredHeight(int width)
        {
            int header = HeaderHeight;
            if (_fullMode) return header + FullKeyboardHeight(width) + Theme.S(6);
            int content = MeasureQuickContent(Math.Max(Theme.S(120), width - SystemInformation.VerticalScrollBarWidth));
            int total = header + content + Theme.S(4);
            return Math.Max(Theme.S(120), Math.Min(Theme.S(270), total));
        }

        public void SetKeysEnabled(bool enabled)
        {
            if (_keysEnabled == enabled) return;
            _keysEnabled = enabled;
            if (!enabled) ReleaseHeldKey();
            foreach (var b in _quickButtons) b.Enabled = enabled;
            foreach (var b in _fullKeys) b.Enabled = enabled;
            _input.Enabled = enabled;
            _send.Enabled = enabled;
            _sendEnter.Enabled = enabled;
            _send.CustomForeColor = enabled ? (Color?)null : DisabledText;
            _sendEnter.CustomForeColor = enabled ? (Color?)null : DisabledText;
            _send.Invalidate();
            _sendEnter.Invalidate();
        }

        public void SetCustomShortcuts(IList<CustomShortcut> shortcuts)
        {
            string signature = BuildSignature(shortcuts);
            if (signature == _customSignature) return;
            BuildQuickButtons(shortcuts);
            _customSignature = signature;
        }

        public void ReleaseHeldKey()
        {
            var held = _heldButton;
            _heldButton = null;
            _repeatTimer.Stop();
            _repeating = false;
            if (held != null) _keys.ReleaseKey(held.KeyCode);
        }

        public void FocusInput()
        {
            if (_input.CanFocus) _input.Focus();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            ArrangeHeaderAndContent();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (var pen = new Pen(Theme.DarkBar, Math.Max(1, Theme.S(1))))
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _keys.StateChanged -= _stateChangedHandler;
                _repeatTimer.Stop();
                _repeatTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private static FlatButton MakeHeaderButton(string text, string glyph)
        {
            return new FlatButton
            {
                Text = text,
                Glyph = glyph,
                GlyphSize = 11f,
                Kind = FlatKind.Toolbar,
                Font = Theme.Normal,
                CustomBackColor = Theme.DarkKey
            };
        }

        private void UpdateTabs()
        {
            _tabQuick.Checked = !_fullMode;
            _tabFull.Checked = _fullMode;
        }

        private void ArrangeHeaderAndContent()
        {
            if (!_initialized) return;
            if (_arranging) return;
            _arranging = true;
            try
            {
                int width = Width;
                int pad = Theme.S(8);
                int header = HeaderHeight;
                int buttonH = Theme.S(36);
                int top = (header - buttonH) / 2 + Theme.S(1);
                bool narrow = width < Theme.S(760);
                if (narrow != _narrowHeader || _tabQuick.Width == 0)
                {
                    _narrowHeader = narrow;
                    _tabQuick.Text = narrow ? "Nhanh" : "Phím tắt nhanh";
                    _tabFull.Text = narrow ? "Đầy đủ" : "Bàn phím đầy đủ";
                    _sendEnter.Text = narrow ? "Gửi+Enter" : "Gửi + Enter";
                }
                int tabW = narrow ? Theme.S(84) : Theme.S(156);
                int sendW = Theme.S(78);
                int sendEnterW = narrow ? Theme.S(92) : Theme.S(118);
                int closeW = Theme.S(42);
                int x = pad;
                _tabQuick.SetBounds(x, top, tabW, buttonH);
                x += tabW + Theme.S(4);
                _tabFull.SetBounds(x, top, tabW, buttonH);
                x += tabW + Theme.S(12);
                int right = width - pad;
                _close.SetBounds(right - closeW, top, closeW, buttonH);
                right -= closeW + Theme.S(8);
                _sendEnter.SetBounds(right - sendEnterW, top, sendEnterW, buttonH);
                right -= sendEnterW + Theme.S(6);
                _send.SetBounds(right - sendW, top, sendW, buttonH);
                right -= sendW + Theme.S(8);
                int inputW = right - x;
                if (inputW < Theme.S(90))
                {
                    _sendEnter.Visible = false;
                    inputW += sendEnterW + Theme.S(6);
                    _send.Left += sendEnterW + Theme.S(6);
                }
                else
                {
                    _sendEnter.Visible = true;
                }
                inputW = Math.Max(Theme.S(60), inputW);
                int inputH = _input.PreferredHeight;
                _input.SetBounds(x, top + (buttonH - inputH) / 2, inputW, inputH);
                var content = new Rectangle(0, header, width, Math.Max(1, Height - header));
                _quickHost.Bounds = content;
                _fullHost.Bounds = content;
            }
            finally
            {
                _arranging = false;
            }
        }

        private int FullKeyboardHeight(int width)
        {
            int preferred = (int)(width * 0.16f);
            return Math.Max(Theme.S(214), Math.Min(Theme.S(288), preferred));
        }

        private int MeasureQuickContent(int width) => LayoutQuick(width, false);

        private void LayoutQuickButtons()
        {
            if (!_initialized) return;
            if (_quickButtons.Count == 0 || _layingOutQuick) return;
            _layingOutQuick = true;
            try { LayoutQuick(_quickHost.ClientSize.Width, true); }
            finally { _layingOutQuick = false; }
        }

        private int LayoutQuick(int width, bool apply)
        {
            int pad = Theme.S(8);
            int gap = Theme.S(6);
            int rowH = Theme.S(50);
            int x = pad;
            int y = Theme.S(4);
            var scroll = apply ? _quickHost.AutoScrollPosition : Point.Empty;
            int usable = Math.Max(Theme.S(60), width - pad * 2);
            foreach (var b in _quickButtons)
            {
                int w = Math.Min(b.PreferredWidth, usable);
                if (x > pad && x + w > width - pad)
                {
                    x = pad;
                    y += rowH + gap;
                }
                if (apply) b.SetBounds(x + scroll.X, y + scroll.Y, w, rowH);
                x += w + gap;
            }
            return y + rowH + Theme.S(6);
        }

        private void LayoutFullKeyboard()
        {
            if (!_initialized) return;
            if (_fullKeys.Count == 0 || _layingOutFull) return;
            _layingOutFull = true;
            try { LayoutFullKeys(); }
            finally { _layingOutFull = false; }
        }

        private void LayoutFullKeys()
        {
            var area = _fullHost.ClientRectangle;
            int padX = Theme.S(8);
            int padY = Theme.S(4);
            int rowGap = Theme.S(4);
            int keyGap = Theme.S(4);
            int availableW = Math.Max(Theme.S(100), area.Width - padX * 2);
            int availableH = Math.Max(Theme.S(60), area.Height - padY * 2);
            int keyH = Math.Max(Theme.S(18), (availableH - rowGap * (Rows.Length - 1)) / Rows.Length);
            float unit = Math.Min(availableW / KeyboardUnits, keyH * 1.9f);
            float left = padX + (availableW - unit * KeyboardUnits) / 2f;
            bool compact = unit < Theme.S(40);
            var letterFont = compact ? Theme.Font(9.5f) : Theme.Font(11.5f);
            var specialFont = compact ? Theme.Font(7.5f) : Theme.Font(9f);
            bool fontsChanged = letterFont != _letterFont || specialFont != _specialFont;
            _letterFont = letterFont;
            _specialFont = specialFont;
            int index = 0;
            for (int r = 0; r < Rows.Length; r++)
            {
                float units = 0f;
                int y = padY + r * (keyH + rowGap);
                foreach (var def in Rows[r])
                {
                    units += def.GapBefore;
                    int x0 = (int)Math.Round(left + units * unit);
                    int x1 = (int)Math.Round(left + (units + def.Units) * unit);
                    units += def.Units;
                    if (index >= _fullKeys.Count) return;
                    var key = _fullKeys[index++];
                    key.SetBounds(x0 + keyGap / 2, y, Math.Max(1, x1 - x0 - keyGap), keyH);
                    if (fontsChanged) key.Font = UsesLargeFont(def) ? letterFont : specialFont;
                }
            }
        }

        private static bool UsesLargeFont(KeyDef def)
        {
            string text = def.Normal ?? "";
            return def.Letter || text.Length <= 1;
        }

        private void BuildQuickButtons(IList<CustomShortcut> shortcuts)
        {
            ReleaseHeldKey();
            _quickHost.SuspendLayout();
            foreach (var old in _quickButtons)
            {
                _quickHost.Controls.Remove(old);
                old.Dispose();
            }
            _quickButtons.Clear();
            foreach (var def in QuickDefs)
            {
                var b = CreateQuickButton(def.Legend, def.Caption);
                if (def.SingleKey)
                {
                    b.KeyCode = def.Keys[0];
                    b.AutoRepeat = true;
                    b.Pressed += OnKeyPressed;
                    b.Released += OnKeyReleased;
                }
                else
                {
                    b.Combo = def.Keys;
                    b.Click += OnComboClicked;
                }
                _quickButtons.Add(b);
            }
            if (shortcuts != null)
            {
                foreach (var custom in shortcuts)
                {
                    if (custom == null || custom.Keys == null || custom.Keys.Length == 0) continue;
                    string combo = VirtualKey.ComboText(custom.Keys);
                    string label = string.IsNullOrWhiteSpace(custom.Label) ? combo : custom.Label.Trim();
                    var b = CreateQuickButton(label, label == combo ? "Tùy chỉnh" : combo);
                    b.Combo = (ushort[])custom.Keys.Clone();
                    b.Click += OnComboClicked;
                    _quickButtons.Add(b);
                }
            }
            foreach (var b in _quickButtons)
            {
                b.Enabled = _keysEnabled;
                _quickHost.Controls.Add(b);
            }
            _quickHost.ResumeLayout(false);
            LayoutQuickButtons();
        }

        private VuiKeyButton CreateQuickButton(string legend, string caption)
        {
            var b = new VuiKeyButton
            {
                Legend = legend,
                Caption = caption,
                Font = Theme.Font(10.5f, FontStyle.Bold),
                CaptionFont = Theme.Font(8f)
            };
            int legendW = TextRenderer.MeasureText(legend ?? "", b.Font).Width;
            int captionW = string.IsNullOrEmpty(caption) ? 0 : TextRenderer.MeasureText(caption, b.CaptionFont).Width;
            b.PreferredWidth = Math.Max(Theme.S(74), Math.Max(legendW, captionW) + Theme.S(22));
            if (ToolTips != null && !string.IsNullOrEmpty(caption)) ToolTips.SetToolTip(b, caption);
            return b;
        }

        private void BuildFullKeyboard()
        {
            _fullHost.SuspendLayout();
            foreach (var row in Rows)
            {
                foreach (var def in row)
                {
                    var key = new VuiKeyButton
                    {
                        KeyCode = def.Vk,
                        NormalLegend = def.Normal,
                        ShiftedLegend = def.Shifted,
                        IsLetter = def.Letter,
                        Legend = def.Normal,
                        Font = UsesLargeFont(def) ? Theme.Font(11.5f) : Theme.Font(9f),
                        Enabled = _keysEnabled,
                        AutoRepeat = IsRepeatable(def.Vk)
                    };
                    if (VuiKeySender.ModifierIndexOf(def.Vk) >= 0)
                    {
                        key.Click += OnModifierKeyClicked;
                    }
                    else
                    {
                        key.Pressed += OnKeyPressed;
                        key.Released += OnKeyReleased;
                    }
                    _fullKeys.Add(key);
                    _fullDefs.Add(def);
                    _fullHost.Controls.Add(key);
                }
            }
            _fullHost.ResumeLayout(false);
            RefreshModifierVisuals();
        }

        private static bool IsRepeatable(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.Capital:
                case VirtualKey.NumLock:
                case VirtualKey.Scroll:
                case VirtualKey.Snapshot:
                case VirtualKey.Pause:
                case VirtualKey.Apps:
                case VirtualKey.Escape:
                    return false;
            }
            return VuiKeySender.ModifierIndexOf(vk) < 0;
        }

        private void RefreshModifierVisuals()
        {
            if (IsDisposed) return;
            bool shift = _keys.ShiftHeld;
            bool caps = _keys.CapsOn;
            for (int i = 0; i < _fullKeys.Count; i++)
            {
                var key = _fullKeys[i];
                int modifier = VuiKeySender.ModifierIndexOf(key.KeyCode);
                if (modifier >= 0) key.Highlight = _keys.ModeOf(modifier);
                else if (key.KeyCode == VirtualKey.Capital) key.Highlight = caps ? VuiModifierMode.OneShot : VuiModifierMode.Off;
                if (key.IsLetter)
                {
                    string normal = key.NormalLegend ?? "";
                    key.Legend = shift ^ caps ? normal.ToUpperInvariant() : normal;
                }
                else if (key.ShiftedLegend != null)
                {
                    key.Legend = shift ? key.ShiftedLegend : key.NormalLegend;
                }
            }
        }

        private void OnModifierKeyClicked(object sender, EventArgs e)
        {
            if (sender is VuiKeyButton key) _keys.TapModifier(VuiKeySender.ModifierIndexOf(key.KeyCode));
        }

        private void OnComboClicked(object sender, EventArgs e)
        {
            if (sender is VuiKeyButton key && key.Combo != null) _keys.Shortcut(key.Combo);
        }

        private void OnKeyPressed(object sender, EventArgs e)
        {
            if (!(sender is VuiKeyButton key)) return;
            if (_heldButton != null && _heldButton != key) ReleaseHeldKey();
            _heldButton = key;
            _repeating = false;
            _keys.PressKey(key.KeyCode);
            if (key.AutoRepeat)
            {
                _repeatTimer.Stop();
                _repeatTimer.Interval = 450;
                _repeatTimer.Start();
            }
        }

        private void OnKeyReleased(object sender, EventArgs e)
        {
            if (sender is VuiKeyButton key && _heldButton == key) ReleaseHeldKey();
        }

        private void OnRepeatTick(object sender, EventArgs e)
        {
            var key = _heldButton;
            if (key == null || !key.Enabled || key.IsDisposed)
            {
                _repeatTimer.Stop();
                return;
            }
            if (!_repeating)
            {
                _repeating = true;
                _repeatTimer.Interval = 50;
            }
            _keys.RepeatKey(key.KeyCode);
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                SubmitText(e.Control || e.Shift);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                FocusViewRequested?.Invoke();
            }
        }

        private void SubmitText(bool pressEnter)
        {
            string text = _input.Text ?? "";
            if (text.Length == 0 && !pressEnter)
            {
                FocusInput();
                return;
            }
            if (text.Length > VuiKeySender.LargeTextThreshold)
            {
                string limit = text.Length > VuiKeySender.MaxTextChars ? " Máy kia chỉ nhận tối đa 100.000 ký tự đầu tiên." : "";
                bool proceed = VuiConfirm.Ask(FindForm(), "Gửi văn bản dài",
                    "Văn bản có " + text.Length.ToString("N0") + " ký tự. Việc gõ sang máy kia có thể mất khá lâu." + limit + " Bạn vẫn muốn gửi?",
                    "Gửi", false);
                if (!proceed) return;
            }
            if (_keys.SendText(text, pressEnter))
            {
                _input.Clear();
                TextSent?.Invoke(_keys.LastTextChars, pressEnter);
            }
        }

        private static string BuildSignature(IList<CustomShortcut> shortcuts)
        {
            if (shortcuts == null || shortcuts.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var s in shortcuts)
            {
                if (s == null) continue;
                sb.Append(s.Label).Append('\u0001');
                if (s.Keys != null)
                {
                    foreach (ushort k in s.Keys) sb.Append(k).Append(',');
                }
                sb.Append('\u0002');
            }
            return sb.ToString();
        }

        private static KeyDef[][] BuildRows()
        {
            KeyDef K(ushort vk, string normal, float units = 1f, float gap = 0f) => new KeyDef(vk, normal, null, units, gap, false);
            KeyDef S(ushort vk, string normal, string shifted) => new KeyDef(vk, normal, shifted, 1f, 0f, false);
            KeyDef L(char c) => new KeyDef((ushort)char.ToUpperInvariant(c), c.ToString(), c.ToString().ToUpperInvariant(), 1f, 0f, true);

            var row0 = new List<KeyDef> { K(VirtualKey.Escape, "Esc") };
            for (int i = 0; i < 12; i++)
            {
                float gap = i == 0 ? 1f : (i == 4 || i == 8 ? 0.5f : 0f);
                row0.Add(K((ushort)(VirtualKey.F1 + i), "F" + (i + 1), 1f, gap));
            }
            row0.Add(K(VirtualKey.Snapshot, "PrtSc", 1f, 0.25f));
            row0.Add(K(VirtualKey.Scroll, "ScrLk"));
            row0.Add(K(VirtualKey.Pause, "Pause"));

            var row1 = new List<KeyDef>
            {
                S(VirtualKey.Oem3, "`", "~"),
                S((ushort)(VirtualKey.D0 + 1), "1", "!"),
                S((ushort)(VirtualKey.D0 + 2), "2", "@"),
                S((ushort)(VirtualKey.D0 + 3), "3", "#"),
                S((ushort)(VirtualKey.D0 + 4), "4", "$"),
                S((ushort)(VirtualKey.D0 + 5), "5", "%"),
                S((ushort)(VirtualKey.D0 + 6), "6", "^"),
                S((ushort)(VirtualKey.D0 + 7), "7", "&"),
                S((ushort)(VirtualKey.D0 + 8), "8", "*"),
                S((ushort)(VirtualKey.D0 + 9), "9", "("),
                S(VirtualKey.D0, "0", ")"),
                S(VirtualKey.OemMinus, "-", "_"),
                S(VirtualKey.OemPlus, "=", "+"),
                K(VirtualKey.Back, "Backspace", 2f),
                K(VirtualKey.Insert, "Ins", 1f, 0.25f),
                K(VirtualKey.Home, "Home"),
                K(VirtualKey.Prior, "PgUp")
            };

            var row2 = new List<KeyDef> { K(VirtualKey.Tab, "Tab", 1.5f) };
            foreach (char c in "qwertyuiop") row2.Add(L(c));
            row2.Add(S(VirtualKey.Oem4, "[", "{"));
            row2.Add(S(VirtualKey.Oem6, "]", "}"));
            row2.Add(new KeyDef(VirtualKey.Oem5, "\\", "|", 1.5f, 0f, false));
            row2.Add(K(VirtualKey.Delete, "Del", 1f, 0.25f));
            row2.Add(K(VirtualKey.End, "End"));
            row2.Add(K(VirtualKey.Next, "PgDn"));

            var row3 = new List<KeyDef> { K(VirtualKey.Capital, "Caps", 1.75f) };
            foreach (char c in "asdfghjkl") row3.Add(L(c));
            row3.Add(S(VirtualKey.Oem1, ";", ":"));
            row3.Add(S(VirtualKey.Oem7, "'", "\""));
            row3.Add(K(VirtualKey.Return, "Enter", 2.25f));

            var row4 = new List<KeyDef> { K(VirtualKey.LShift, "Shift", 2.25f) };
            foreach (char c in "zxcvbnm") row4.Add(L(c));
            row4.Add(S(VirtualKey.OemComma, ",", "<"));
            row4.Add(S(VirtualKey.OemPeriod, ".", ">"));
            row4.Add(S(VirtualKey.Oem2, "/", "?"));
            row4.Add(K(VirtualKey.RShift, "Shift", 2.75f));
            row4.Add(K(VirtualKey.Up, "↑", 1f, 1.25f));

            var row5 = new List<KeyDef>
            {
                K(VirtualKey.LControl, "Ctrl", 1.5f),
                K(VirtualKey.LWin, "Win", 1.25f),
                K(VirtualKey.LMenu, "Alt", 1.25f),
                K(VirtualKey.Space, "Space", 6.25f),
                K(VirtualKey.RMenu, "Alt", 1.25f),
                K(VirtualKey.Apps, "Menu", 1.25f),
                K(VirtualKey.RControl, "Ctrl", 2.25f),
                K(VirtualKey.Left, "←", 1f, 0.25f),
                K(VirtualKey.Down, "↓"),
                K(VirtualKey.Right, "→")
            };

            return new[] { row0.ToArray(), row1.ToArray(), row2.ToArray(), row3.ToArray(), row4.ToArray(), row5.ToArray() };
        }
    }
}
