using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class MainTouchKeypad : Form, IMessageFilter
    {
        private sealed class KeySpec
        {
            public string Label;
            public string Value;
            public float Units = 1f;
            public Action Command;
            public bool Accent;
            public bool Repeat;
            public string Glyph;
        }

        private const string ShiftedDigits = "!@#$%^&*()";
        private static MainTouchKeypad _current;

        private readonly TextBox _target;
        private readonly Control _anchor;
        private readonly Action _onEnter;
        private readonly List<FlatButton> _buttons = new List<FlatButton>();
        private readonly List<List<KeySpec>> _rows = new List<List<KeySpec>>();
        private readonly Form _ownerForm;
        private bool _numeric;
        private bool _shift;
        private bool _filterInstalled;
        private bool _closing;

        private MainTouchKeypad(TextBox target, Control anchor, bool numeric, Action onEnter)
        {
            _target = target;
            _anchor = anchor;
            _onEnter = onEnter;
            _numeric = numeric;
            _ownerForm = anchor?.FindForm();
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.DarkPanel;
            Font = Theme.Font(13f);
            KeyPreview = false;
            Text = "Bàn phím cảm ứng";
            BuildKeys();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= MainNative.WsExNoActivate | MainNative.WsExToolWindow | MainNative.WsExTopmost;
                cp.ClassStyle |= MainNative.CsDropShadow;
                return cp;
            }
        }

        public static bool IsOpenFor(TextBox target) => _current != null && !_current.IsDisposed && _current._target == target;

        public static void CloseCurrent()
        {
            var current = _current;
            _current = null;
            if (current != null && !current.IsDisposed) current.CloseKeypad();
        }

        public static void Toggle(TextBox target, Control anchor, bool numeric, Action onEnter)
        {
            if (target == null || target.IsDisposed) return;
            if (IsOpenFor(target))
            {
                CloseCurrent();
                return;
            }
            Open(target, anchor, numeric, onEnter);
        }

        public static void Open(TextBox target, Control anchor, bool numeric, Action onEnter)
        {
            if (target == null || target.IsDisposed) return;
            CloseCurrent();
            try
            {
                var keypad = new MainTouchKeypad(target, anchor ?? target, numeric, onEnter);
                _current = keypad;
                keypad.ShowNearAnchor();
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được bàn phím cảm ứng", ex);
            }
        }

        private void ShowNearAnchor()
        {
            ApplyLayoutSize();
            PlaceNearAnchor();
            if (_ownerForm != null && !_ownerForm.IsDisposed)
            {
                _ownerForm.Deactivate += OwnerChanged;
                _ownerForm.Move += OwnerChanged;
                _ownerForm.Resize += OwnerChanged;
                _ownerForm.VisibleChanged += OwnerChanged;
                _ownerForm.FormClosing += OwnerClosing;
                Show(_ownerForm);
            }
            else
            {
                Show();
            }
            Application.AddMessageFilter(this);
            _filterInstalled = true;
            if (_target.CanFocus && !_target.Focused) _target.Focus();
        }

        private void OwnerChanged(object sender, EventArgs e)
        {
            if (_closing || !IsHandleCreated) return;
            BeginInvoke(new Action(CloseKeypad));
        }

        private void OwnerClosing(object sender, FormClosingEventArgs e) => CloseKeypad();

        private void CloseKeypad()
        {
            if (_closing || IsDisposed) return;
            _closing = true;
            if (_current == this) _current = null;
            try { Close(); }
            catch (Exception ex) { Log.Warn("Không đóng được bàn phím cảm ứng: " + ex.Message); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closing = true;
            if (_current == this) _current = null;
            if (_filterInstalled)
            {
                Application.RemoveMessageFilter(this);
                _filterInstalled = false;
            }
            if (_ownerForm != null)
            {
                _ownerForm.Deactivate -= OwnerChanged;
                _ownerForm.Move -= OwnerChanged;
                _ownerForm.Resize -= OwnerChanged;
                _ownerForm.VisibleChanged -= OwnerChanged;
                _ownerForm.FormClosing -= OwnerClosing;
            }
            base.OnFormClosed(e);
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (_closing) return false;
            switch (m.Msg)
            {
                case MainNative.WmLButtonDown:
                case MainNative.WmRButtonDown:
                case MainNative.WmMButtonDown:
                case MainNative.WmNcLButtonDown:
                case MainNative.WmNcRButtonDown:
                case MainNative.WmPointerDown:
                    var control = Control.FromChildHandle(m.HWnd);
                    if (control == null || !IsInside(control))
                    {
                        if (IsHandleCreated) BeginInvoke(new Action(CloseKeypad));
                    }
                    break;
                case MainNative.WmKeyDown:
                    if (((Keys)(int)m.WParam.ToInt64() & Keys.KeyCode) == Keys.Escape && IsHandleCreated) BeginInvoke(new Action(CloseKeypad));
                    break;
            }
            return false;
        }

        private bool IsInside(Control control)
        {
            for (var c = control; c != null; c = c.Parent)
            {
                if (c == this || c == _target || c == _anchor) return true;
            }
            return false;
        }

        private void BuildKeys()
        {
            SuspendLayout();
            foreach (var b in _buttons)
            {
                Controls.Remove(b);
                b.Dispose();
            }
            _buttons.Clear();
            _rows.Clear();
            if (_numeric) BuildNumericRows();
            else BuildTextRows();
            foreach (var row in _rows)
            {
                foreach (var spec in row)
                {
                    var key = spec;
                    var b = new FlatButton
                    {
                        Kind = FlatKind.Key,
                        Text = key.Label,
                        Font = key.Label != null && key.Label.Length > 2 ? Theme.Font(10.5f) : Theme.Font(14f),
                        RepeatOnHold = key.Repeat,
                        Tag2 = key
                    };
                    if (!string.IsNullOrEmpty(key.Glyph) && Glyphs.Available)
                    {
                        b.Glyph = key.Glyph;
                        b.GlyphSize = 13f;
                        if (key.Label != null && key.Label.Length <= 1) b.Text = "";
                    }
                    if (key.Accent) b.CustomBackColor = Theme.Accent;
                    b.Click += (s, e) => Press(key);
                    _buttons.Add(b);
                    Controls.Add(b);
                }
            }
            ResumeLayout(false);
            if (IsHandleCreated) ApplyLayoutSize();
        }

        private void BuildNumericRows()
        {
            _rows.Add(new List<KeySpec> { Char("1"), Char("2"), Char("3"), Cmd("⌫", Backspace, 1f, glyph: Glyphs.Back, repeat: true) });
            _rows.Add(new List<KeySpec> { Char("4"), Char("5"), Char("6"), Char(".") });
            _rows.Add(new List<KeySpec> { Char("7"), Char("8"), Char("9"), Char(":") });
            _rows.Add(new List<KeySpec> { Cmd("ABC", SwitchLayout), Char("0"), Cmd("Xóa", ClearAll), Cmd("Xong", Commit, 1f, accent: true, glyph: null) });
        }

        private void BuildTextRows()
        {
            var digits = new List<KeySpec>();
            for (int i = 0; i < 10; i++)
            {
                string d = ((i + 1) % 10).ToString();
                digits.Add(_shift ? Char(ShiftedDigits[i].ToString()) : Char(d));
            }
            digits.Add(Cmd("⌫", Backspace, 1.4f, glyph: Glyphs.Back, repeat: true));
            _rows.Add(digits);
            _rows.Add(Letters("qwertyuiop"));
            var row2 = Letters("asdfghjkl");
            row2.Add(Cmd("Xong", Commit, 1.6f, accent: true));
            _rows.Add(row2);
            var row3 = new List<KeySpec> { Cmd(_shift ? "⇧ Hoa" : "⇧", ToggleShift, 1.4f) };
            row3.AddRange(Letters("zxcvbnm"));
            row3.Add(Char(_shift ? "?" : "."));
            row3.Add(Char(_shift ? "_" : "-"));
            _rows.Add(row3);
            _rows.Add(new List<KeySpec>
            {
                Cmd("123", SwitchLayout, 1.4f),
                Char("@"),
                new KeySpec { Label = "Dấu cách", Value = " ", Units = 4.4f },
                Char(":"),
                Char("/"),
                Cmd("Xóa hết", ClearAll, 1.6f),
                Cmd("Ẩn", CloseKeypad, 1.2f)
            });
        }

        private List<KeySpec> Letters(string letters)
        {
            var list = new List<KeySpec>();
            foreach (char c in letters)
            {
                string s = _shift ? char.ToUpperInvariant(c).ToString() : c.ToString();
                list.Add(Char(s));
            }
            return list;
        }

        private static KeySpec Char(string value) => new KeySpec { Label = value, Value = value };

        private static KeySpec Cmd(string label, Action command, float units = 1f, bool accent = false, string glyph = null, bool repeat = false)
        {
            return new KeySpec { Label = label, Command = command, Units = units, Accent = accent, Glyph = glyph, Repeat = repeat };
        }

        private void ApplyLayoutSize()
        {
            int keyH = Theme.S(_numeric ? 56 : 50);
            int unit = Theme.S(_numeric ? 74 : 50);
            int gap = Theme.S(6);
            int pad = Theme.S(10);
            float maxUnits = 0;
            foreach (var row in _rows)
            {
                float units = 0;
                foreach (var k in row) units += k.Units;
                maxUnits = Math.Max(maxUnits, units + (row.Count - 1) * gap / (float)unit);
            }
            int width = pad * 2 + (int)Math.Ceiling(maxUnits * unit);
            int height = pad * 2 + _rows.Count * keyH + (_rows.Count - 1) * gap;
            ClientSize = new Size(width, height);
            int y = pad;
            int index = 0;
            foreach (var row in _rows)
            {
                float units = 0;
                foreach (var k in row) units += k.Units;
                float available = width - pad * 2 - (row.Count - 1) * gap;
                float unitWidth = available / Math.Max(1f, units);
                float x = pad;
                foreach (var k in row)
                {
                    var b = _buttons[index++];
                    int w = (int)Math.Round(k.Units * unitWidth);
                    b.Bounds = new Rectangle((int)Math.Round(x), y, w, keyH);
                    x += w + gap;
                }
                y += keyH + gap;
            }
        }

        private void PlaceNearAnchor()
        {
            var anchor = _anchor ?? (Control)_target;
            Rectangle work;
            Point below;
            Point above;
            try
            {
                work = Screen.FromControl(anchor).WorkingArea;
                below = anchor.PointToScreen(new Point(0, anchor.Height + Theme.S(6)));
                above = anchor.PointToScreen(new Point(0, -Theme.S(6)));
            }
            catch
            {
                work = Screen.PrimaryScreen.WorkingArea;
                below = new Point(work.Left + (work.Width - Width) / 2, work.Bottom - Height - Theme.S(10));
                above = below;
            }
            int x = below.X + (anchor.Width - Width) / 2;
            x = Math.Max(work.Left + Theme.S(8), Math.Min(work.Right - Width - Theme.S(8), x));
            int y = below.Y;
            if (y + Height > work.Bottom - Theme.S(8))
            {
                int up = above.Y - Height;
                y = up >= work.Top + Theme.S(8) ? up : Math.Max(work.Top + Theme.S(8), work.Bottom - Height - Theme.S(8));
            }
            Location = new Point(x, y);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MainNative.RoundWindowCorners(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(70, 75, 86))) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void Press(KeySpec key)
        {
            if (_target == null || _target.IsDisposed)
            {
                CloseKeypad();
                return;
            }
            if (key.Command != null)
            {
                key.Command();
                return;
            }
            Insert(key.Value);
            if (_shift && !_numeric && key.Value != null && key.Value.Length == 1 && char.IsLetter(key.Value[0]))
            {
                _shift = false;
                BuildKeys();
            }
        }

        private void Insert(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_target.MaxLength > 0 && _target.TextLength - _target.SelectionLength + text.Length > _target.MaxLength) return;
            _target.SelectedText = text;
            if (_target.CanFocus && !_target.Focused) _target.Focus();
            _target.ScrollToCaret();
        }

        private void Backspace()
        {
            if (_target.SelectionLength > 0)
            {
                _target.SelectedText = "";
            }
            else if (_target.SelectionStart > 0)
            {
                int start = _target.SelectionStart;
                _target.Select(start - 1, 1);
                _target.SelectedText = "";
            }
            if (_target.CanFocus && !_target.Focused) _target.Focus();
        }

        private void ClearAll()
        {
            _target.Clear();
            if (_target.CanFocus && !_target.Focused) _target.Focus();
        }

        private void ToggleShift()
        {
            _shift = !_shift;
            BuildKeys();
        }

        private void SwitchLayout()
        {
            _numeric = !_numeric;
            _shift = false;
            BuildKeys();
            PlaceNearAnchor();
        }

        private void Commit()
        {
            var action = _onEnter;
            CloseKeypad();
            if (action == null) return;
            var marshal = _ownerForm != null && !_ownerForm.IsDisposed && _ownerForm.IsHandleCreated ? (Control)_ownerForm : null;
            if (marshal != null) marshal.BeginInvoke(action);
            else action();
        }
    }
}
