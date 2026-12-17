using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal enum MainMessageKind
    {
        Info,
        Question,
        Warning,
        Error
    }

    internal sealed class MainMessageButton
    {
        public MainMessageButton(string text, DialogResult result, FlatKind kind = FlatKind.Secondary, string glyph = null)
        {
            Text = text ?? "";
            Result = result == DialogResult.None ? DialogResult.OK : result;
            Kind = kind;
            Glyph = glyph;
        }

        public string Text { get; }
        public DialogResult Result { get; }
        public FlatKind Kind { get; }
        public string Glyph { get; }
    }

    internal sealed class MainMessageDialog : Form
    {
        public const string CloseText = "Đóng";
        public const string CancelText = "Hủy";
        public const int ButtonHeight = 46;

        internal static Func<MainMessageDialog, IWin32Window, DialogResult> ShowHook;

        private const int MinWidth = 400;
        private const int MaxWidth = 560;
        private const int ButtonMinWidth = 112;
        private const int Pad = 24;
        private const int BadgeSize = 44;
        private const int ButtonGap = 12;
        private const int StackGap = 10;
        private const int FooterPad = 16;
        private const int MaxHeadingChars = 300;
        private const int MaxMessageChars = 6000;

        private readonly MainMessageButton[] _choices;
        private readonly FlatButton[] _buttons;
        private readonly int _default;
        private readonly int _cancel;
        private readonly Panel _body;
        private readonly ButtonBar _footer;
        private readonly WrapText _heading;
        private readonly WrapText _message;
        private readonly KindBadge _badge;
        private readonly bool _hasHeading;
        private readonly bool _hasMessage;
        private int _current;
        private int _chosen = -1;

        public MainMessageDialog(string heading, string message, MainMessageKind kind, IList<MainMessageButton> buttons, int defaultIndex, int cancelIndex)
        {
            var list = new List<MainMessageButton>();
            if (buttons != null)
            {
                foreach (var b in buttons)
                {
                    if (b != null) list.Add(b);
                }
            }
            if (list.Count == 0) list.Add(new MainMessageButton(CloseText, DialogResult.OK, FlatKind.Primary));
            _choices = list.ToArray();
            _default = defaultIndex >= 0 && defaultIndex < _choices.Length ? defaultIndex : _choices.Length - 1;
            _cancel = cancelIndex >= 0 && cancelIndex < _choices.Length ? cancelIndex : _default;
            _current = _default;
            Kind = kind;
            HeadingText = MainChatInbox.Clip((heading ?? "").Trim(), MaxHeadingChars);
            MessageText = MainChatInbox.Clip((message ?? "").Trim(), MaxMessageChars);
            _hasHeading = HeadingText.Length > 0;
            _hasMessage = MessageText.Length > 0;
            MainDialogs.Prepare(this, "RemoteDesk", false);
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            AccessibleName = HeadingText.Length > 0 ? HeadingText : "RemoteDesk";
            _body = new Panel { BackColor = Theme.Surface, Location = Point.Empty };
            _badge = new KindBadge(kind) { Size = new Size(Theme.S(BadgeSize), Theme.S(BadgeSize)) };
            _heading = new WrapText(HeadingText, Theme.Font(13f, FontStyle.Bold), Theme.Text) { Visible = _hasHeading };
            _message = new WrapText(MessageText, Theme.Font(11f), Theme.Text) { Visible = _hasMessage };
            _body.Controls.Add(_badge);
            _body.Controls.Add(_heading);
            _body.Controls.Add(_message);
            _footer = new ButtonBar(this);
            _buttons = new FlatButton[_choices.Length];
            for (int i = 0; i < _choices.Length; i++)
            {
                var choice = _choices[i];
                var button = MainUiKit.Button(choice.Text, choice.Glyph, choice.Kind, ButtonHeight);
                button.Font = Theme.Font(10.5f);
                button.Width = Math.Max(Theme.S(ButtonMinWidth), MainUiKit.PreferredWidth(button));
                button.AccessibleName = choice.Text;
                int index = i;
                button.Click += (s, e) => Choose(index);
                _buttons[i] = button;
                _footer.Controls.Add(button);
            }
            Controls.Add(_body);
            Controls.Add(_footer);
            ArrangeLayout();
        }

        public string HeadingText { get; }
        public string MessageText { get; }
        public MainMessageKind Kind { get; }
        public int DefaultIndex => _default;
        public int CancelIndex => _cancel;
        public int CurrentIndex => _current;
        public int ChosenIndex => _chosen;
        public bool Stacked { get; private set; }
        public bool Ownerless { get; private set; }
        public IReadOnlyList<MainMessageButton> Choices => _choices;
        internal Control BodyPanel => _body;
        internal Control FooterPanel => _footer;
        internal Control HeadingControl => _heading;
        internal Control MessageControl => _message;
        internal Control Badge => _badge;

        public DialogResult Result => _chosen >= 0 ? _choices[_chosen].Result : _choices[_cancel].Result;

        internal FlatButton ButtonAt(int index) => index >= 0 && index < _buttons.Length ? _buttons[index] : null;

        public static DialogResult Show(IWin32Window owner, string heading, string message, MainMessageKind kind, IList<MainMessageButton> buttons, int defaultIndex, int cancelIndex)
        {
            MainMessageDialog dialog = null;
            try
            {
                dialog = new MainMessageDialog(heading, message, kind, buttons, defaultIndex, cancelIndex);
                var hook = ShowHook;
                return hook != null ? hook(dialog, owner) : dialog.ShowModal(owner);
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được hộp thoại \"" + (heading ?? "") + "\"", ex);
                return dialog != null ? dialog.Result : DialogResult.Cancel;
            }
            finally
            {
                dialog?.Dispose();
            }
        }

        public static void Notify(IWin32Window owner, string heading, string message, MainMessageKind kind)
        {
            Show(owner, heading, message, kind, new[] { new MainMessageButton(CloseText, DialogResult.OK, FlatKind.Primary) }, 0, 0);
        }

        public static bool Confirm(IWin32Window owner, string heading, string message, MainMessageKind kind, string confirmText, FlatKind confirmKind, bool confirmIsDefault, string cancelText = CancelText, FlatKind cancelKind = FlatKind.Secondary)
        {
            var buttons = new[]
            {
                new MainMessageButton(cancelText, DialogResult.Cancel, cancelKind),
                new MainMessageButton(confirmText, DialogResult.OK, confirmKind)
            };
            return Show(owner, heading, message, kind, buttons, confirmIsDefault ? 1 : 0, 0) == DialogResult.OK;
        }

        internal DialogResult ShowModal(IWin32Window owner)
        {
            var ownerForm = UsableOwner(owner);
            if (ownerForm != null)
            {
                Ownerless = false;
                MainDialogs.CenterOn(this, ownerForm);
                ShowDialog(ownerForm);
            }
            else
            {
                Ownerless = true;
                TopMost = true;
                ShowInTaskbar = true;
                MainDialogs.CenterOn(this, null);
                ShowDialog();
            }
            return Result;
        }

        internal static Form UsableOwner(IWin32Window owner)
        {
            var form = owner as Form;
            if (form == null && owner is Control control) form = control.FindForm();
            try
            {
                if (form == null || form.IsDisposed || !form.IsHandleCreated || !form.Visible || form.WindowState == FormWindowState.Minimized) return null;
            }
            catch
            {
                return null;
            }
            return form;
        }

        internal void Choose(int index)
        {
            if (index < 0 || index >= _choices.Length) return;
            _chosen = index;
            DialogResult = _choices[index].Result;
            if (!Modal && Visible) Close();
        }

        internal bool HandleKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Enter:
                case Keys.Space:
                    Choose(_current);
                    return true;
                case Keys.Escape:
                    Choose(_cancel);
                    return true;
                case Keys.Tab:
                case Keys.Right:
                case Keys.Down:
                    MoveCurrent(true);
                    return true;
                case Keys.Shift | Keys.Tab:
                case Keys.Left:
                case Keys.Up:
                    MoveCurrent(false);
                    return true;
                default:
                    return false;
            }
        }

        private void MoveCurrent(bool forward)
        {
            int count = _choices.Length;
            if (count < 2) return;
            int step = forward == Stacked ? count - 1 : 1;
            _current = (_current + step) % count;
            _footer.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Ownerless) MainNative.BringToForeground(Handle);
            if (MainForm.HeadlessMode) return;
            try
            {
                switch (Kind)
                {
                    case MainMessageKind.Error: SystemSounds.Hand.Play(); break;
                    case MainMessageKind.Warning: SystemSounds.Exclamation.Play(); break;
                    case MainMessageKind.Question: SystemSounds.Question.Play(); break;
                    default: SystemSounds.Asterisk.Play(); break;
                }
            }
            catch
            {
            }
        }

        private static Rectangle WorkArea()
        {
            try { return Screen.PrimaryScreen.WorkingArea; }
            catch { return new Rectangle(0, 0, Theme.S(1280), Theme.S(720)); }
        }

        private static int LongestLine(string text, Font font)
        {
            int widest = 0;
            if (string.IsNullOrEmpty(text)) return 0;
            foreach (string line in text.Split('\n')) widest = Math.Max(widest, MainPaint.TextWidth(line.TrimEnd('\r'), font));
            return widest;
        }

        private void ArrangeLayout()
        {
            var work = WorkArea();
            int pad = Theme.S(Pad);
            int badge = Theme.S(BadgeSize);
            int textLeft = pad + badge + Theme.S(16);
            int maxWidth = Math.Max(Theme.S(300), Math.Min(Theme.S(MaxWidth), work.Width * 9 / 10));
            int minWidth = Math.Min(Theme.S(MinWidth), maxWidth);
            int rowWidth = pad * 2 - Theme.S(ButtonGap);
            foreach (var button in _buttons) rowWidth += button.Width + Theme.S(ButtonGap);
            int textNeed = textLeft + Math.Max(LongestLine(HeadingText, _heading.Font), LongestLine(MessageText, _message.Font)) + pad + Theme.S(4);
            int width = Math.Max(minWidth, Math.Min(maxWidth, Math.Max(textNeed, rowWidth)));
            Stacked = rowWidth > width;
            int footerHeight = Stacked
                ? Theme.S(FooterPad) * 2 + _buttons.Length * Theme.S(ButtonHeight) + (_buttons.Length - 1) * Theme.S(StackGap)
                : Theme.S(FooterPad) * 2 + Theme.S(ButtonHeight);
            int maxHeight = Math.Max(Theme.S(240), work.Height * 9 / 10);
            int bodyHeight = LayoutBody(width - textLeft - pad, pad, textLeft);
            bool scroll = bodyHeight + footerHeight > maxHeight;
            if (scroll)
            {
                int scrollBar = SystemInformation.VerticalScrollBarWidth;
                if (width + scrollBar <= work.Width) width += scrollBar;
                bodyHeight = LayoutBody(width - textLeft - pad - scrollBar, pad, textLeft);
                _body.AutoScroll = true;
                _body.AutoScrollMinSize = new Size(0, bodyHeight);
            }
            int viewport = scroll ? Math.Max(Theme.S(120), maxHeight - footerHeight) : bodyHeight;
            _body.Bounds = new Rectangle(0, 0, width, viewport);
            _footer.Bounds = new Rectangle(0, viewport, width, footerHeight);
            ClientSize = new Size(width, viewport + footerHeight);
            LayoutButtons(width, footerHeight);
        }

        private int LayoutBody(int textWidth, int pad, int textLeft)
        {
            int badge = Theme.S(BadgeSize);
            textWidth = Math.Max(Theme.S(120), textWidth);
            _badge.Location = new Point(pad, pad);
            int y = pad;
            if (_hasHeading)
            {
                _heading.Width = textWidth;
                _heading.FitHeight();
                _heading.Location = new Point(textLeft, pad + Math.Max(0, (badge - _heading.Height) / 2));
                y = _heading.Bottom + Theme.S(8);
            }
            if (_hasMessage)
            {
                _message.Width = textWidth;
                _message.FitHeight();
                _message.Location = new Point(textLeft, _hasHeading ? y : pad + Math.Max(0, (badge - _message.Height) / 2));
                y = _message.Bottom;
            }
            return Math.Max(pad + badge, y) + pad;
        }

        private void LayoutButtons(int width, int footerHeight)
        {
            int pad = Theme.S(Pad);
            int top = Theme.S(FooterPad);
            if (Stacked)
            {
                int y = top;
                for (int i = _buttons.Length - 1; i >= 0; i--)
                {
                    _buttons[i].Bounds = new Rectangle(pad, y, width - pad * 2, Theme.S(ButtonHeight));
                    y += Theme.S(ButtonHeight) + Theme.S(StackGap);
                }
                return;
            }
            int right = width - pad;
            for (int i = _buttons.Length - 1; i >= 0; i--)
            {
                var button = _buttons[i];
                button.Bounds = new Rectangle(right - button.Width, (footerHeight - Theme.S(ButtonHeight)) / 2, button.Width, Theme.S(ButtonHeight));
                right = button.Left - Theme.S(ButtonGap);
            }
        }

        private sealed class WrapText : MainAutoHeightControl
        {
            public const TextFormatFlags Flags = MainPaint.WrapLeft | TextFormatFlags.TextBoxControl;

            private readonly Color _color;

            public WrapText(string text, Font font, Color color)
            {
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                _color = color;
                Font = font;
                Text = text ?? "";
                AccessibleRole = AccessibleRole.StaticText;
                AccessibleName = text ?? "";
            }

            protected override int MeasureHeight(int width)
            {
                return MainPaint.Measure(Text, Font, width, Flags).Height + Theme.S(2);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(MainPaint.ParentBack(this));
                MainPaint.Text(e.Graphics, Text, Font, new Rectangle(0, 0, Width, Height), _color, Flags);
            }
        }

        private sealed class KindBadge : Control
        {
            private readonly MainMessageKind _kind;

            public KindBadge(MainMessageKind kind)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                _kind = kind;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(MainPaint.ParentBack(this));
                Color fill;
                Color fore;
                string glyph;
                string fallback;
                switch (_kind)
                {
                    case MainMessageKind.Error:
                        fill = MainPaint.DangerLight;
                        fore = Theme.Danger;
                        glyph = "";
                        fallback = "×";
                        break;
                    case MainMessageKind.Warning:
                        fill = MainPaint.WarningLight;
                        fore = Theme.Warning;
                        glyph = "";
                        fallback = "!";
                        break;
                    case MainMessageKind.Question:
                        fill = Theme.AccentLight;
                        fore = Theme.Accent;
                        glyph = "";
                        fallback = "?";
                        break;
                    default:
                        fill = Theme.AccentLight;
                        fore = Theme.Accent;
                        glyph = Glyphs.Info;
                        fallback = "i";
                        break;
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
                g.SmoothingMode = SmoothingMode.None;
                var r = new Rectangle(0, 0, Width, Height);
                if (Glyphs.Available) MainPaint.Glyph(g, glyph, 16f, r, fore);
                else MainPaint.Text(g, fallback, Theme.Font(16f, FontStyle.Bold), r, fore, MainPaint.CenterMiddle);
            }
        }

        private sealed class ButtonBar : Control
        {
            private readonly MainMessageDialog _owner;

            public ButtonBar(MainMessageDialog owner)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                BackColor = Theme.SurfaceAlt;
                _owner = owner;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, 0, Width, 0);
                var button = _owner.ButtonAt(_owner.CurrentIndex);
                if (button == null || !button.Visible || _owner._buttons.Length < 2) return;
                var ring = Rectangle.Inflate(button.Bounds, Theme.S(3), Theme.S(3));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                MainPaint.StrokeRound(g, new RectangleF(ring.X + 0.5f, ring.Y + 0.5f, ring.Width - 1f, ring.Height - 1f), Theme.S(8f), Theme.Accent, Math.Max(1.5f, Theme.S(2f)));
                g.SmoothingMode = SmoothingMode.None;
            }
        }
    }
}
