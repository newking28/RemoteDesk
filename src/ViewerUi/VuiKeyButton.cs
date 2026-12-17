using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class VuiKeyButton : FlatButton
    {
        private static readonly Color LockedBack = Color.FromArgb(0, 84, 166);
        private static readonly Color LockedBar = Color.FromArgb(255, 196, 64);
        private bool _hot;
        private bool _down;
        private string _legend = "";
        private string _caption;
        private VuiModifierMode _highlight;
        private bool _onDarkBar;

        public VuiKeyButton()
        {
            Kind = FlatKind.Key;
            Radius = 5;
        }

        public ushort KeyCode { get; set; }
        public string NormalLegend { get; set; }
        public string ShiftedLegend { get; set; }
        public bool IsLetter { get; set; }
        public bool AutoRepeat { get; set; }
        public int PreferredWidth { get; set; }
        public ushort[] Combo { get; set; }
        public Font CaptionFont { get; set; }

        public string Legend
        {
            get => _legend;
            set
            {
                string v = value ?? "";
                if (_legend == v) return;
                _legend = v;
                Text = v;
                Invalidate();
            }
        }

        public string Caption
        {
            get => _caption;
            set
            {
                if (_caption == value) return;
                _caption = value;
                Invalidate();
            }
        }

        public VuiModifierMode Highlight
        {
            get => _highlight;
            set
            {
                if (_highlight == value) return;
                _highlight = value;
                Invalidate();
            }
        }

        public bool OnDarkBar
        {
            get => _onDarkBar;
            set
            {
                if (_onDarkBar == value) return;
                _onDarkBar = value;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hot = true;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hot = false;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled) _down = true;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _down = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) _down = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color parentBack = Parent?.BackColor ?? Theme.DarkPanel;
            g.Clear(parentBack);
            Color back;
            Color fore = Color.White;
            Color captionColor = Theme.DarkTextMuted;
            switch (_highlight)
            {
                case VuiModifierMode.OneShot:
                    back = _down ? Theme.AccentPressed : Theme.Accent;
                    captionColor = Color.FromArgb(220, 235, 255);
                    break;
                case VuiModifierMode.Locked:
                    back = _down ? Theme.AccentPressed : LockedBack;
                    captionColor = LockedBar;
                    break;
                default:
                    if (_down) back = Theme.AccentPressed;
                    else if (_hot) back = Theme.DarkKeyHover;
                    else back = _onDarkBar ? Theme.DarkBarHover : Theme.DarkKey;
                    break;
            }
            if (!Enabled)
            {
                back = Blend(back, parentBack, 0.55f);
                fore = Color.FromArgb(130, 136, 146);
                captionColor = fore;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(rect, Theme.S((float)Radius)))
            using (var brush = new SolidBrush(back))
            {
                g.FillPath(brush, path);
            }
            if (_highlight == VuiModifierMode.Locked && Enabled)
            {
                int barH = Math.Max(2, Theme.S(3));
                using (var bar = new SolidBrush(LockedBar))
                    g.FillRectangle(bar, Theme.S(6), Height - barH - Theme.S(3), Math.Max(1, Width - Theme.S(12)), barH);
            }
            g.SmoothingMode = SmoothingMode.None;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            string caption = _caption;
            if (_highlight != VuiModifierMode.Off && string.IsNullOrEmpty(caption) && _onDarkBar) caption = VuiKeySender.DescribeMode(_highlight);
            if (!string.IsNullOrEmpty(caption))
            {
                var captionFont = CaptionFont ?? Theme.Font(7.5f);
                int legendH = TextRenderer.MeasureText(g, "Ag", Font, Size.Empty, TextFormatFlags.NoPadding).Height;
                int captionH = TextRenderer.MeasureText(g, "Ag", captionFont, Size.Empty, TextFormatFlags.NoPadding).Height;
                int total = legendH + captionH + Theme.S(1);
                int top = Math.Max(0, (Height - total) / 2);
                TextRenderer.DrawText(g, _legend, Font, new Rectangle(Theme.S(2), top, Math.Max(1, Width - Theme.S(4)), legendH), fore, flags);
                TextRenderer.DrawText(g, caption, captionFont, new Rectangle(Theme.S(2), top + legendH + Theme.S(1), Math.Max(1, Width - Theme.S(4)), captionH), captionColor, flags);
            }
            else
            {
                TextRenderer.DrawText(g, _legend, Font, new Rectangle(Theme.S(2), 0, Math.Max(1, Width - Theme.S(4)), Height), fore, flags);
            }
            if (_highlight == VuiModifierMode.Locked && Enabled)
            {
                int size = Theme.S(12);
                var lockRect = new Rectangle(Width - size - Theme.S(3), Theme.S(3), size, size);
                if (Glyphs.Available)
                    TextRenderer.DrawText(g, Glyphs.Lock, Theme.GlyphFont(7f), lockRect, LockedBar, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                else
                    DrawPadlock(g, lockRect, LockedBar);
            }
        }

        private static void DrawPadlock(Graphics g, Rectangle r, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, Math.Max(1f, Theme.S(1.5f))))
            using (var brush = new SolidBrush(color))
            {
                int bodyH = r.Height / 2;
                var body = new Rectangle(r.X + r.Width / 6, r.Bottom - bodyH, r.Width * 2 / 3, bodyH);
                g.FillRectangle(brush, body);
                g.DrawArc(pen, r.X + r.Width / 4, r.Y + 1, r.Width / 2, r.Height / 2 + 1, 180, 180);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        private static Color Blend(Color a, Color b, float amountOfB)
        {
            float t = Math.Max(0f, Math.Min(1f, amountOfB));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }
}
