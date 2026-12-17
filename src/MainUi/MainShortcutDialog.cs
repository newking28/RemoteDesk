using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class MainShortcutDialog : Form
    {
        private static readonly ushort[] ModifierCodes = { VirtualKey.Control, VirtualKey.Menu, VirtualKey.Shift, VirtualKey.LWin };
        private static readonly string[] ModifierTexts = { "Ctrl", "Alt", "Shift", "Win" };
        private static readonly string[] GroupNames = { "Chữ cái", "Chữ số", "Phím đặc biệt và điều hướng", "Phím chức năng", "Ký hiệu", "Bàn phím số", "Âm thanh và đa phương tiện", "Phím khác" };

        private readonly Panel _body;
        private readonly Label _heading;
        private readonly Label _labelCaption;
        private readonly MainInputBox _label;
        private readonly Label _modifierCaption;
        private readonly FlatButton[] _modifiers = new FlatButton[4];
        private readonly FlatButton _record;
        private readonly Label _keysCaption;
        private readonly Panel _keysHost;
        private readonly FlowLayoutPanel _keys;
        private readonly Dictionary<ushort, FlatButton> _keyButtons = new Dictionary<ushort, FlatButton>();
        private readonly List<Label> _groupCaptions = new List<Label>();
        private readonly PreviewStrip _preview;
        private readonly MainNote _notice;
        private readonly MainNote _error;
        private FlatButton _selectedKey;
        private bool _noticeShown;
        private bool _errorShown;

        public MainShortcutDialog(CustomShortcut existing)
        {
            MainDialogs.Prepare(this, existing == null ? "Thêm phím tắt tùy chỉnh" : "Sửa phím tắt tùy chỉnh", true);
            var work = WorkArea();
            ClientSize = new Size(Math.Min(Theme.S(700), work.Width * 92 / 100), Math.Min(Theme.S(700), work.Height * 90 / 100));
            MinimumSize = new Size(Math.Min(Theme.S(540), work.Width), Math.Min(Theme.S(540), work.Height));
            _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, AutoScroll = true };
            var footer = new MainDialogFooter();
            var cancel = footer.AddButton("Hủy", null, FlatKind.Secondary);
            var save = footer.AddButton("Lưu phím tắt", Glyphs.Save, FlatKind.Primary, 150);
            cancel.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            save.Click += (s, e) => Save();
            _heading = MainDialogs.Heading(existing == null ? "Tạo tổ hợp phím của riêng bạn" : "Sửa tổ hợp phím", Theme.Surface);
            _body.Controls.Add(_heading);
            _labelCaption = MainDialogs.FieldCaption("Tên hiển thị trên menu phím tắt", Theme.Surface);
            _body.Controls.Add(_labelCaption);
            _label = new MainInputBox(12f);
            _label.Box.MaxLength = 60;
            _label.AddButton(Glyphs.Keyboard, "ABC", () =>
            {
                _label.FocusBox(false);
                MainTouchKeypad.Toggle(_label.Box, _label, false, Save);
            });
            _body.Controls.Add(_label);
            _modifierCaption = MainDialogs.FieldCaption("Phím bổ trợ (chạm để bật hoặc tắt)", Theme.Surface);
            _body.Controls.Add(_modifierCaption);
            for (int i = 0; i < ModifierCodes.Length; i++)
            {
                var modifier = new FlatButton
                {
                    Text = ModifierTexts[i],
                    Kind = FlatKind.Secondary,
                    IsToggle = true,
                    Font = Theme.Font(11f, FontStyle.Bold),
                    Size = new Size(Theme.S(100), Theme.S(48)),
                    Tag2 = ModifierCodes[i]
                };
                modifier.CheckedChanged += (s, e) => OnModifierChanged((FlatButton)s);
                _modifiers[i] = modifier;
                _body.Controls.Add(modifier);
            }
            _record = MainUiKit.Button("Ghi từ bàn phím", Glyphs.Keyboard, FlatKind.Ghost, 48);
            _record.IsToggle = true;
            _record.CheckedChanged += (s, e) => UpdateRecordState();
            _body.Controls.Add(_record);
            _keysCaption = MainDialogs.FieldCaption("Phím chính (chạm để chọn, chạm lần nữa để bỏ chọn)", Theme.Surface);
            _body.Controls.Add(_keysCaption);
            _keysHost = new Panel { AutoScroll = true, BackColor = Theme.SurfaceAlt };
            _keys = new FlowLayoutPanel
            {
                BackColor = Theme.SurfaceAlt,
                Padding = new Padding(Theme.S(10), Theme.S(6), Theme.S(10), Theme.S(10)),
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight
            };
            BuildKeyGrid(existing);
            _keysHost.Controls.Add(_keys);
            _body.Controls.Add(_keysHost);
            _preview = new PreviewStrip();
            _body.Controls.Add(_preview);
            _notice = new MainNote("", Theme.Text, Theme.Small) { Glyph = Glyphs.Info, Fill = MainPaint.WarningLight, Visible = false };
            _body.Controls.Add(_notice);
            _error = new MainNote("", Theme.Danger, Theme.Font(9.5f, FontStyle.Bold)) { Fill = MainPaint.DangerLight, Visible = false };
            _body.Controls.Add(_error);
            Controls.Add(_body);
            Controls.Add(footer);
            if (existing != null) LoadExisting(existing);
            _body.Resize += (s, e) => LayoutBody();
            UpdatePreview();
            LayoutBody();
        }

        public CustomShortcut Result { get; private set; }

        private static Rectangle WorkArea()
        {
            try { return Screen.PrimaryScreen.WorkingArea; }
            catch { return new Rectangle(0, 0, Theme.S(1280), Theme.S(720)); }
        }

        private static int GroupOf(ushort vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return 0;
            if (vk >= 0x30 && vk <= 0x39) return 1;
            if (vk >= 0x70 && vk <= 0x87) return 3;
            if (vk >= 0x60 && vk <= 0x6F) return 5;
            if (vk >= 0xAD && vk <= 0xB7) return 6;
            if (vk >= 0xBA && vk <= 0xE2) return 4;
            return 2;
        }

        private void BuildKeyGrid(CustomShortcut existing)
        {
            var groups = new List<ushort>[GroupNames.Length];
            for (int i = 0; i < groups.Length; i++) groups[i] = new List<ushort>();
            var known = new HashSet<ushort>();
            foreach (ushort vk in VirtualKey.SelectableKeys)
            {
                if (VirtualKey.IsModifier(vk) || !known.Add(vk)) continue;
                groups[GroupOf(vk)].Add(vk);
            }
            if (existing != null && existing.Keys != null)
            {
                foreach (ushort vk in existing.Keys)
                {
                    if (vk == 0 || VirtualKey.IsModifier(vk) || !known.Add(vk)) continue;
                    groups[groups.Length - 1].Add(vk);
                }
            }
            _keys.SuspendLayout();
            var captionFont = Theme.Font(9.5f, FontStyle.Bold);
            int captionHeight = TextRenderer.MeasureText("Ág", captionFont).Height + Theme.S(2);
            for (int g = 0; g < groups.Length; g++)
            {
                if (groups[g].Count == 0) continue;
                var caption = new Label
                {
                    Text = GroupNames[g],
                    AutoSize = false,
                    AutoEllipsis = true,
                    Font = captionFont,
                    ForeColor = Theme.TextMuted,
                    BackColor = Theme.SurfaceAlt,
                    UseMnemonic = false,
                    TextAlign = ContentAlignment.BottomLeft,
                    Size = new Size(Theme.S(200), captionHeight),
                    Margin = new Padding(Theme.S(4), Theme.S(10), Theme.S(4), Theme.S(4))
                };
                _keys.Controls.Add(caption);
                _groupCaptions.Add(caption);
                foreach (ushort vk in groups[g])
                {
                    string name = VirtualKey.Name(vk);
                    var key = new FlatButton
                    {
                        Text = name,
                        Kind = FlatKind.Secondary,
                        Font = Theme.Font(10.5f, FontStyle.Bold),
                        Height = Theme.S(46),
                        Margin = new Padding(Theme.S(4)),
                        Tag2 = vk
                    };
                    key.Width = Math.Max(Theme.S(56), MainPaint.TextWidth(name, key.Font) + Theme.S(26));
                    key.Click += (s, e) => SelectKey((FlatButton)s, true);
                    _keys.Controls.Add(key);
                    _keyButtons[vk] = key;
                }
            }
            _keys.ResumeLayout(true);
        }

        private void FitKeyGrid()
        {
            int gridWidth = Math.Max(Theme.S(100), _keysHost.Width - SystemInformation.VerticalScrollBarWidth);
            int available = gridWidth - _keys.Padding.Horizontal - Theme.S(2);
            _keys.SuspendLayout();
            try
            {
                foreach (var caption in _groupCaptions)
                {
                    int width = Math.Max(Theme.S(60), available - caption.Margin.Horizontal);
                    if (caption.Width != width) caption.Width = width;
                }
                if (_keys.Width != gridWidth) _keys.Width = gridWidth;
            }
            finally
            {
                _keys.ResumeLayout(true);
            }
            int gridHeight = _keys.GetPreferredSize(new Size(gridWidth, 0)).Height;
            if (_keys.Height != gridHeight) _keys.Height = gridHeight;
        }

        private void LoadExisting(CustomShortcut existing)
        {
            _label.Text = existing.Label ?? "";
            int lost = 0;
            bool mainChosen = false;
            foreach (ushort vk in existing.Keys ?? new ushort[0])
            {
                int modifier = ModifierIndex(vk);
                if (modifier >= 0)
                {
                    if (_modifiers[modifier].Checked) lost++;
                    _modifiers[modifier].Checked = true;
                    continue;
                }
                if (!mainChosen && _keyButtons.TryGetValue(vk, out var key))
                {
                    SelectKey(key, false);
                    mainChosen = true;
                }
                else
                {
                    lost++;
                }
            }
            if (lost > 0)
            {
                _notice.Text = "Phím tắt cũ (" + VirtualKey.ComboText(existing.Keys) + ") có nhiều phím hơn mức chỉnh được ở đây. Khi lưu, phím tắt sẽ được thay bằng tổ hợp đang chọn.";
                _notice.Visible = true;
                _noticeShown = true;
            }
        }

        private static int ModifierIndex(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.Control:
                case 0xA2:
                case 0xA3:
                    return 0;
                case VirtualKey.Menu:
                case 0xA4:
                case 0xA5:
                    return 1;
                case VirtualKey.Shift:
                case 0xA0:
                case 0xA1:
                    return 2;
                case VirtualKey.LWin:
                case VirtualKey.RWin:
                    return 3;
                default:
                    return -1;
            }
        }

        private void LayoutBody()
        {
            if (_body == null || _keys == null || _preview == null) return;
            int needed;
            _body.SuspendLayout();
            try { needed = ArrangeBody(_body.AutoScrollPosition.Y); }
            finally { _body.ResumeLayout(false); }
            var minSize = needed > _body.ClientSize.Height ? new Size(0, needed) : Size.Empty;
            if (_body.AutoScrollMinSize != minSize) _body.AutoScrollMinSize = minSize;
            else _body.PerformLayout();
        }

        private int ArrangeBody(int offset)
        {
            int pad = Theme.S(24);
            int inner = Math.Max(Theme.S(260), _body.ClientSize.Width - pad * 2);
            int y = offset + Theme.S(16);
            _heading.Bounds = new Rectangle(pad, y, inner, Theme.S(34));
            y += Theme.S(42);
            _labelCaption.Bounds = new Rectangle(pad, y, inner, Theme.S(22));
            y += Theme.S(26);
            _label.Bounds = new Rectangle(pad, y, inner, Theme.S(46));
            y += Theme.S(46) + Theme.S(14);
            _modifierCaption.Bounds = new Rectangle(pad, y, inner, Theme.S(22));
            y += Theme.S(26);
            int gap = Theme.S(10);
            int recordWidth = Math.Max(MainUiKit.PreferredWidth(_record), Theme.S(140));
            int modifierWidth = Theme.S(100);
            bool recordInline = inner >= modifierWidth * 4 + gap * 4 + recordWidth;
            if (!recordInline) modifierWidth = Math.Max(Theme.S(56), Math.Min(Theme.S(100), (inner - gap * 3) / 4));
            int x = pad;
            foreach (var modifier in _modifiers)
            {
                modifier.Bounds = new Rectangle(x, y, modifierWidth, Theme.S(48));
                x += modifierWidth + gap;
            }
            if (recordInline)
            {
                _record.Bounds = new Rectangle(pad + inner - recordWidth, y, recordWidth, Theme.S(48));
                y += Theme.S(48) + Theme.S(14);
            }
            else
            {
                y += Theme.S(48) + Theme.S(8);
                _record.Bounds = new Rectangle(pad, y, Math.Min(inner, recordWidth), Theme.S(44));
                y += Theme.S(44) + Theme.S(12);
            }
            _keysCaption.Bounds = new Rectangle(pad, y, inner, Theme.S(22));
            y += Theme.S(26);
            int below = Theme.S(12) + Theme.S(54);
            if (_noticeShown)
            {
                _notice.Width = inner;
                below += Theme.S(8) + _notice.Height;
            }
            if (_errorShown)
            {
                _error.Width = inner;
                below += Theme.S(8) + _error.Height;
            }
            int keysHeight = Math.Max(Theme.S(110), _body.ClientSize.Height - (y - offset) - below - Theme.S(14));
            _keysHost.Bounds = new Rectangle(pad, y, inner, keysHeight);
            FitKeyGrid();
            y = _keysHost.Bottom + Theme.S(12);
            _preview.Bounds = new Rectangle(pad, y, inner, Theme.S(54));
            y = _preview.Bottom;
            if (_noticeShown)
            {
                _notice.Location = new Point(pad, y + Theme.S(8));
                y = _notice.Bottom;
            }
            if (_errorShown)
            {
                _error.Location = new Point(pad, y + Theme.S(8));
                y = _error.Bottom;
            }
            return y - offset + Theme.S(14);
        }

        private void OnModifierChanged(FlatButton modifier)
        {
            modifier.Kind = modifier.Checked ? FlatKind.Primary : FlatKind.Secondary;
            UpdatePreview();
        }

        private void SelectKey(FlatButton key, bool allowToggleOff)
        {
            if (key == null) return;
            if (_selectedKey == key)
            {
                if (!allowToggleOff) return;
                key.Kind = FlatKind.Secondary;
                _selectedKey = null;
            }
            else
            {
                if (_selectedKey != null) _selectedKey.Kind = FlatKind.Secondary;
                _selectedKey = key;
                key.Kind = FlatKind.Primary;
                if (_keysHost.IsHandleCreated) _keysHost.ScrollControlIntoView(key);
            }
            UpdatePreview();
        }

        private List<ushort> CurrentKeys()
        {
            var keys = new List<ushort>();
            foreach (var modifier in _modifiers)
            {
                if (modifier.Checked && modifier.Tag2 is ushort code) keys.Add(code);
            }
            if (_selectedKey != null && _selectedKey.Tag2 is ushort vk) keys.Add(vk);
            return keys;
        }

        private void UpdatePreview()
        {
            if (_preview == null || _label == null) return;
            var keys = CurrentKeys();
            bool empty = keys.Count == 0;
            string combo = empty ? "" : VirtualKey.ComboText(keys);
            _preview.Empty = empty;
            _preview.Text = empty ? "Chưa chọn phím nào" : "Tổ hợp: " + combo;
            _label.Placeholder = empty ? "Ví dụ: Mở Task Manager" : "Để trống sẽ hiển thị “" + combo + "”";
            if (_errorShown && !empty)
            {
                _errorShown = false;
                _error.Visible = false;
                LayoutBody();
            }
        }

        private void UpdateRecordState()
        {
            _record.Text = _record.Checked ? "Hãy bấm tổ hợp phím..." : "Ghi từ bàn phím";
            _record.Kind = _record.Checked ? FlatKind.Primary : FlatKind.Ghost;
            if (_record.Checked) MainTouchKeypad.CloseCurrent();
            LayoutBody();
        }

        private static bool IsCtrlCode(Keys code) => code == Keys.ControlKey || code == Keys.LControlKey || code == Keys.RControlKey;

        private static bool IsAltCode(Keys code) => code == Keys.Menu || code == Keys.LMenu || code == Keys.RMenu;

        private static bool IsShiftCode(Keys code) => code == Keys.ShiftKey || code == Keys.LShiftKey || code == Keys.RShiftKey;

        private bool HandleRecordedKey(Keys keyData)
        {
            var code = keyData & Keys.KeyCode;
            var mods = keyData & Keys.Modifiers;
            _modifiers[0].Checked = (mods & Keys.Control) != 0 || IsCtrlCode(code);
            _modifiers[1].Checked = (mods & Keys.Alt) != 0 || IsAltCode(code);
            _modifiers[2].Checked = (mods & Keys.Shift) != 0 || IsShiftCode(code);
            if (code == Keys.LWin || code == Keys.RWin)
            {
                _modifiers[3].Checked = true;
                return true;
            }
            if (IsCtrlCode(code) || IsAltCode(code) || IsShiftCode(code)) return true;
            ushort vk = (ushort)((int)code & 0xFF);
            if (_keyButtons.TryGetValue(vk, out var key))
            {
                SelectKey(key, false);
                _record.Checked = false;
            }
            else
            {
                ShowError("Phím này không dùng được cho phím tắt tùy chỉnh. Hãy chọn phím khác.");
            }
            return true;
        }

        private void ShowError(string text)
        {
            _error.Text = text;
            _error.Visible = true;
            _errorShown = true;
            LayoutBody();
            if (_body.IsHandleCreated) _body.ScrollControlIntoView(_error);
        }

        private void Save()
        {
            MainTouchKeypad.CloseCurrent();
            var keys = CurrentKeys();
            if (keys.Count == 0)
            {
                ShowError("Hãy chọn ít nhất một phím cho phím tắt.");
                return;
            }
            string label = (_label.Text ?? "").Trim();
            Result = new CustomShortcut
            {
                Label = label.Length > 0 ? label : VirtualKey.ComboText(keys),
                Keys = keys.ToArray()
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutBody();
            if (_selectedKey != null && _keysHost.IsHandleCreated) _keysHost.ScrollControlIntoView(_selectedKey);
            if (!MainTouchState.RecentlyTouched) _label.FocusBox(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_record.Checked && (msg.Msg == MainNative.WmKeyDown || msg.Msg == MainNative.WmSysKeyDown)) return HandleRecordedKey(keyData);
            if (keyData == Keys.Escape)
            {
                if (MainTouchKeypad.IsOpenFor(_label.Box))
                {
                    MainTouchKeypad.CloseCurrent();
                    return true;
                }
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            if (keyData == Keys.Enter)
            {
                Save();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            MainTouchKeypad.CloseCurrent();
            base.OnFormClosing(e);
        }

        private sealed class PreviewStrip : Control
        {
            private bool _empty = true;

            public PreviewStrip()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                Font = Theme.Font(13f, FontStyle.Bold);
            }

            public bool Empty
            {
                get => _empty;
                set
                {
                    if (_empty == value) return;
                    _empty = value;
                    Invalidate();
                }
            }

            protected override void OnTextChanged(EventArgs e)
            {
                base.OnTextChanged(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(MainPaint.ParentBack(this));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                MainPaint.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(10f), _empty ? Theme.SurfaceAlt : Theme.AccentLight);
                g.SmoothingMode = SmoothingMode.None;
                var color = _empty ? Theme.TextMuted : Theme.Accent;
                int x = Theme.S(16);
                if (Glyphs.Available)
                {
                    MainPaint.Glyph(g, Glyphs.Keyboard, 15f, new Rectangle(x, 0, Theme.S(28), Height), color);
                    x += Theme.S(40);
                }
                MainPaint.Text(g, Text, Font, new Rectangle(x, 0, Math.Max(1, Width - x - Theme.S(16)), Height), color, MainPaint.LeftMiddle);
            }
        }
    }
}
