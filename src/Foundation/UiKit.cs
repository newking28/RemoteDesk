using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteDesk
{
    public static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(0, 120, 212);
        public static readonly Color AccentHover = Color.FromArgb(24, 134, 224);
        public static readonly Color AccentPressed = Color.FromArgb(0, 92, 170);
        public static readonly Color AccentLight = Color.FromArgb(228, 239, 252);
        public static readonly Color Back = Color.FromArgb(243, 245, 248);
        public static readonly Color Surface = Color.White;
        public static readonly Color SurfaceAlt = Color.FromArgb(248, 249, 251);
        public static readonly Color Border = Color.FromArgb(218, 222, 228);
        public static readonly Color Text = Color.FromArgb(28, 30, 33);
        public static readonly Color TextMuted = Color.FromArgb(96, 103, 112);
        public static readonly Color Success = Color.FromArgb(22, 163, 74);
        public static readonly Color Warning = Color.FromArgb(217, 119, 6);
        public static readonly Color Danger = Color.FromArgb(220, 38, 38);
        public static readonly Color DarkBar = Color.FromArgb(30, 32, 38);
        public static readonly Color DarkBarHover = Color.FromArgb(52, 55, 64);
        public static readonly Color DarkBarPressed = Color.FromArgb(72, 76, 88);
        public static readonly Color DarkPanel = Color.FromArgb(40, 43, 50);
        public static readonly Color DarkKey = Color.FromArgb(58, 62, 72);
        public static readonly Color DarkKeyHover = Color.FromArgb(74, 79, 92);
        public static readonly Color DarkText = Color.FromArgb(236, 238, 242);
        public static readonly Color DarkTextMuted = Color.FromArgb(160, 166, 176);
        public const string FontFamilyName = "Segoe UI";

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        private static readonly object FontLock = new object();

        public static float DpiScale => Dpi.Scale;

        public static int S(int px) => (int)Math.Round(px * Dpi.Scale);
        public static float S(float px) => px * Dpi.Scale;
        public static Size S(int w, int h) => new Size(S(w), S(h));
        public static Padding SP(int all) => new Padding(S(all));
        public static Padding SP(int left, int top, int right, int bottom) => new Padding(S(left), S(top), S(right), S(bottom));

        public static Font Font(float sizePt, FontStyle style = FontStyle.Regular)
        {
            string key = FontFamilyName + "|" + sizePt + "|" + (int)style;
            lock (FontLock)
            {
                if (!Fonts.TryGetValue(key, out var f))
                {
                    f = new Font(FontFamilyName, sizePt, style, GraphicsUnit.Point);
                    Fonts[key] = f;
                }
                return f;
            }
        }

        public static Font GlyphFont(float sizePt)
        {
            string fam = Glyphs.FontFamilyName ?? FontFamilyName;
            string key = fam + "|g|" + sizePt;
            lock (FontLock)
            {
                if (!Fonts.TryGetValue(key, out var f))
                {
                    f = new Font(fam, sizePt, FontStyle.Regular, GraphicsUnit.Point);
                    Fonts[key] = f;
                }
                return f;
            }
        }

        public static Font Normal => Font(10f);
        public static Font Small => Font(9f);
        public static Font Medium => Font(11f);
        public static Font Large => Font(12f);
        public static Font Heading => Font(13f, FontStyle.Bold);
        public static Font Title => Font(16f, FontStyle.Bold);
        public static Font Huge => Font(26f, FontStyle.Bold);

        public static void ApplyForm(Form f)
        {
            f.AutoScaleMode = AutoScaleMode.None;
            f.Font = Normal;
            f.BackColor = Back;
            f.ForeColor = Text;
            try { f.Icon = AppIcon.Icon; } catch { }
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Max(0.1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            if (radius <= 0.5f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static ContextMenuStrip CreateMenu()
        {
            var m = new ContextMenuStrip
            {
                Renderer = new TouchMenuRenderer(),
                Font = Medium,
                ShowImageMargin = true,
                ImageScalingSize = new Size(S(20), S(20)),
                Padding = new Padding(S(2))
            };
            return m;
        }

        public static ToolStripMenuItem AddItem(ToolStripItemCollection items, string text, string glyph, Action onClick, string shortcutText = null)
        {
            var it = new ToolStripMenuItem(text)
            {
                Padding = new Padding(S(4), S(9), S(4), S(9)),
                ImageScaling = ToolStripItemImageScaling.SizeToFit
            };
            if (!string.IsNullOrEmpty(glyph)) it.Image = Glyphs.Bitmap(glyph, S(20), Text);
            if (!string.IsNullOrEmpty(shortcutText)) it.ShortcutKeyDisplayString = shortcutText;
            if (onClick != null) it.Click += (s, e) => onClick();
            items.Add(it);
            return it;
        }

        public static ToolStripMenuItem AddSubMenu(ToolStripItemCollection items, string text, string glyph)
        {
            var it = AddItem(items, text, glyph, null);
            var dd = it.DropDown as ToolStripDropDownMenu;
            if (dd != null)
            {
                dd.Renderer = new TouchMenuRenderer();
                dd.Font = Medium;
                dd.ImageScalingSize = new Size(S(20), S(20));
            }
            return it;
        }

        public static void AddSeparator(ToolStripItemCollection items) => items.Add(new ToolStripSeparator());

        public static Label MakeLabel(string text, Font font = null, Color? color = null)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = font ?? Normal,
                ForeColor = color ?? Text,
                BackColor = Color.Transparent
            };
        }
    }

    public sealed class TouchMenuRenderer : ToolStripProfessionalRenderer
    {
        public TouchMenuRenderer() : base(new TouchMenuColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled) e.TextColor = Color.FromArgb(160, 164, 170);
            base.OnRenderItemText(e);
        }

        private sealed class TouchMenuColors : ProfessionalColorTable
        {
            public override Color MenuItemSelected => Theme.AccentLight;
            public override Color MenuItemSelectedGradientBegin => Theme.AccentLight;
            public override Color MenuItemSelectedGradientEnd => Theme.AccentLight;
            public override Color MenuItemBorder => Color.FromArgb(180, 210, 245);
            public override Color MenuBorder => Theme.Border;
            public override Color ToolStripDropDownBackground => Color.White;
            public override Color ImageMarginGradientBegin => Color.White;
            public override Color ImageMarginGradientMiddle => Color.White;
            public override Color ImageMarginGradientEnd => Color.White;
            public override Color SeparatorDark => Theme.Border;
            public override Color SeparatorLight => Color.White;
            public override Color CheckBackground => Theme.AccentLight;
            public override Color CheckSelectedBackground => Color.FromArgb(200, 225, 250);
            public override Color CheckPressedBackground => Color.FromArgb(200, 225, 250);
            public override Color MenuItemPressedGradientBegin => Theme.AccentLight;
            public override Color MenuItemPressedGradientEnd => Theme.AccentLight;
        }
    }

    public static class Glyphs
    {
        public const string Hamburger = "";
        public const string Edit = "";
        public const string Add = "";
        public const string Close = "";
        public const string More = "";
        public const string Settings = "";
        public const string People = "";
        public const string Pin = "";
        public const string Stop = "";
        public const string Link = "";
        public const string Zoom = "";
        public const string ZoomOut = "";
        public const string Search = "";
        public const string Camera = "";
        public const string Send = "";
        public const string Forward = "";
        public const string Back = "";
        public const string Refresh = "";
        public const string Lock = "";
        public const string Star = "";
        public const string CheckMark = "";
        public const string ExitFullScreen = "";
        public const string FullScreen = "";
        public const string Up = "";
        public const string Down = "";
        public const string Delete = "";
        public const string Save = "";
        public const string CommandPrompt = "";
        public const string Keyboard = "";
        public const string Play = "";
        public const string Pause = "";
        public const string Contact = "";
        public const string Paste = "";
        public const string Redo = "";
        public const string Undo = "";
        public const string Eye = "";
        public const string Record = "";
        public const string Power = "";
        public const string Monitor = "";
        public const string Laptop = "";
        public const string History = "";
        public const string Download = "";
        public const string Upload = "";
        public const string ZoomIn = "";
        public const string OpenWindow = "";
        public const string SelectAll = "";
        public const string Folder = "";
        public const string Chat = "";
        public const string Cut = "";
        public const string Copy = "";
        public const string Document = "";
        public const string NewFolder = "";
        public const string Accept = "";
        public const string Tools = "";
        public const string Info = "";
        public const string Mouse = "";
        public const string Network = "";
        public const string Computer = "";
        public const string Shield = "";
        public const string Clipboard = "";

        private static bool _resolved;
        private static string _family;
        private static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();

        public static string FontFamilyName
        {
            get
            {
                Resolve();
                return _family;
            }
        }

        public static bool Available => FontFamilyName != null;

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                using (var fonts = new InstalledFontCollection())
                {
                    foreach (var fam in fonts.Families)
                    {
                        if (fam.Name == "Segoe Fluent Icons")
                        {
                            _family = fam.Name;
                            return;
                        }
                    }
                    foreach (var fam in fonts.Families)
                    {
                        if (fam.Name == "Segoe MDL2 Assets")
                        {
                            _family = fam.Name;
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        public static Bitmap Bitmap(string glyph, int sizePx, Color color)
        {
            string key = glyph + "|" + sizePx + "|" + color.ToArgb();
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
            }
            var bmp = new Bitmap(Math.Max(1, sizePx), Math.Max(1, sizePx), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            if (Available)
            {
                using (var g = Graphics.FromImage(bmp))
                using (var f = new Font(FontFamilyName, sizePx * 0.72f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(color))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(glyph, f, b, new RectangleF(0, 0, sizePx, sizePx), sf);
                }
            }
            lock (Cache) Cache[key] = bmp;
            return bmp;
        }
    }

    public enum FlatKind
    {
        Primary,
        Secondary,
        Danger,
        Success,
        Toolbar,
        Key,
        Ghost
    }

    public class FlatButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private bool _checked;
        private bool _suppressClick;
        private string _glyph;
        private string _badge;
        private FlatKind _kind = FlatKind.Secondary;
        private bool _glyphOnTop;
        private readonly Timer _repeat;
        private int _repeatCount;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hWnd, string lpString, IntPtr hData);

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
            Font = Theme.Normal;
            Size = Theme.S(110, 36);
            _repeat = new Timer();
            _repeat.Tick += (s, e) =>
            {
                _repeatCount++;
                _repeat.Interval = 55;
                _suppressClick = true;
                RaiseClickCore();
            };
        }

        public FlatKind Kind { get => _kind; set { _kind = value; Invalidate(); } }
        public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }
        public float GlyphSize { get; set; } = 14f;
        public bool GlyphOnTop { get => _glyphOnTop; set { _glyphOnTop = value; Invalidate(); } }
        public bool IsToggle { get; set; }
        public int Radius { get; set; } = 6;
        public bool RepeatOnHold { get; set; }
        public bool ShowDropArrow { get; set; }
        public ContextMenuStrip DropDownMenu { get; set; }
        public Color? CustomBackColor { get; set; }
        public Color? CustomForeColor { get; set; }
        public string Badge { get => _badge; set { _badge = value; Invalidate(); } }
        public object Tag2 { get; set; }

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler CheckedChanged;
        public event EventHandler Pressed;
        public event EventHandler Released;

        public override string Text
        {
            get => base.Text;
            set { base.Text = value; Invalidate(); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetProp(Handle, "MicrosoftTabletPenServiceProperty", new IntPtr(0x00010001 | 0x00000008 | 0x00000010)); } catch { }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                _pressed = true;
                _suppressClick = false;
                _repeatCount = 0;
                Invalidate();
                Pressed?.Invoke(this, EventArgs.Empty);
                if (RepeatOnHold)
                {
                    _repeat.Interval = 450;
                    _repeat.Start();
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _pressed)
            {
                _pressed = false;
                _repeat.Stop();
                Invalidate();
                Released?.Invoke(this, EventArgs.Empty);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_pressed && !Capture)
            {
                _pressed = false;
                _repeat.Stop();
                Invalidate();
                Released?.Invoke(this, EventArgs.Empty);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (_suppressClick)
            {
                _suppressClick = false;
                return;
            }
            RaiseClickCore();
        }

        private void RaiseClickCore()
        {
            if (!Enabled) return;
            if (IsToggle) Checked = !Checked;
            if (DropDownMenu != null)
            {
                DropDownMenu.Show(this, new Point(0, Height));
            }
            base.OnClick(EventArgs.Empty);
        }

        public void PerformClick() => RaiseClickCore();

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _repeat.Dispose();
            base.Dispose(disposing);
        }

        private void GetColors(out Color back, out Color fore, out Color border)
        {
            bool on = _checked;
            border = Color.Empty;
            switch (_kind)
            {
                case FlatKind.Primary:
                    back = _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
                    fore = Color.White;
                    break;
                case FlatKind.Danger:
                    back = _pressed ? Color.FromArgb(185, 28, 28) : _hover ? Color.FromArgb(234, 60, 60) : Theme.Danger;
                    fore = Color.White;
                    break;
                case FlatKind.Success:
                    back = _pressed ? Color.FromArgb(21, 128, 61) : _hover ? Color.FromArgb(34, 180, 90) : Theme.Success;
                    fore = Color.White;
                    break;
                case FlatKind.Toolbar:
                    back = on ? (_pressed ? Theme.AccentPressed : Theme.Accent) : _pressed ? Theme.DarkBarPressed : _hover ? Theme.DarkBarHover : Theme.DarkBar;
                    fore = Theme.DarkText;
                    break;
                case FlatKind.Key:
                    back = on ? Theme.Accent : _pressed ? Theme.AccentPressed : _hover ? Theme.DarkKeyHover : Theme.DarkKey;
                    fore = Color.White;
                    break;
                case FlatKind.Ghost:
                    back = _pressed ? Color.FromArgb(220, 228, 238) : _hover ? Color.FromArgb(234, 240, 247) : (Parent?.BackColor ?? Theme.Back);
                    fore = on ? Theme.Accent : Theme.Text;
                    break;
                default:
                    if (on)
                    {
                        back = _pressed ? Color.FromArgb(200, 225, 250) : Theme.AccentLight;
                        fore = Theme.Accent;
                        border = Theme.Accent;
                    }
                    else
                    {
                        back = _pressed ? Color.FromArgb(226, 231, 238) : _hover ? Color.FromArgb(240, 243, 247) : Color.White;
                        fore = Theme.Text;
                        border = Theme.Border;
                    }
                    break;
            }
            if (CustomBackColor.HasValue && !_pressed && !_hover && !on) back = CustomBackColor.Value;
            if (CustomForeColor.HasValue) fore = CustomForeColor.Value;
            if (!Enabled)
            {
                Color parentBack = Parent?.BackColor ?? Theme.Back;
                Color effectiveBack = MixColor(parentBack, back, 180 / 255.0);
                back = Color.FromArgb(180, back);
                if (!CustomForeColor.HasValue) fore = MixColor(fore, effectiveBack, 0.5);
            }
        }

        private static Color MixColor(Color from, Color to, double amount)
        {
            return Color.FromArgb(255,
                (int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color parentBack = Parent?.BackColor ?? Theme.Back;
            g.Clear(parentBack);
            GetColors(out var back, out var fore, out var border);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(rect, Theme.S((float)Radius)))
            {
                using (var b = new SolidBrush(back)) g.FillPath(b, path);
                if (!border.IsEmpty)
                {
                    using (var p = new Pen(border, 1f)) g.DrawPath(p, path);
                }
            }
            g.SmoothingMode = SmoothingMode.None;
            string text = Text ?? "";
            bool hasGlyph = !string.IsNullOrEmpty(_glyph) && Glyphs.Available;
            var flagsCenter = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int arrowW = ShowDropArrow ? Theme.S(12) : 0;
            if (hasGlyph && _glyphOnTop && text.Length > 0)
            {
                var gf = Theme.GlyphFont(GlyphSize);
                int gh = TextRenderer.MeasureText(g, _glyph, gf, Size.Empty, TextFormatFlags.NoPadding).Height;
                int th = TextRenderer.MeasureText(g, "Ag", Font, Size.Empty, TextFormatFlags.NoPadding).Height;
                int total = gh + th + Theme.S(2);
                int top = Math.Max(0, (Height - total) / 2);
                TextRenderer.DrawText(g, _glyph, gf, new Rectangle(0, top, Width - arrowW, gh), fore, flagsCenter);
                TextRenderer.DrawText(g, text, Font, new Rectangle(Theme.S(2), top + gh + Theme.S(2), Width - Theme.S(4), th), fore, flagsCenter);
            }
            else if (hasGlyph && text.Length > 0)
            {
                var gf = Theme.GlyphFont(GlyphSize);
                var gs = TextRenderer.MeasureText(g, _glyph, gf, Size.Empty, TextFormatFlags.NoPadding);
                var ts = TextRenderer.MeasureText(g, text, Font, Size.Empty, TextFormatFlags.NoPadding);
                int gap = Theme.S(8);
                int total = gs.Width + gap + ts.Width;
                int left = Math.Max(Theme.S(6), (Width - arrowW - total) / 2);
                TextRenderer.DrawText(g, _glyph, gf, new Rectangle(left, 0, gs.Width + Theme.S(2), Height), fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, text, Font, new Rectangle(left + gs.Width + gap, 0, Math.Max(1, Width - arrowW - (left + gs.Width + gap) - Theme.S(4)), Height), fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            else if (hasGlyph)
            {
                TextRenderer.DrawText(g, _glyph, Theme.GlyphFont(GlyphSize), new Rectangle(0, 0, Width - arrowW, Height), fore, flagsCenter);
            }
            else
            {
                TextRenderer.DrawText(g, text, Font, new Rectangle(Theme.S(4), 0, Width - Theme.S(8) - arrowW, Height), fore, flagsCenter);
            }
            if (ShowDropArrow)
            {
                int cx = Width - Theme.S(10);
                int cy = Height / 2;
                int a = Theme.S(3);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(fore))
                    g.FillPolygon(b, new[] { new Point(cx - a, cy - a / 2), new Point(cx + a, cy - a / 2), new Point(cx, cy + a) });
            }
            if (!string.IsNullOrEmpty(_badge))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var bf = Theme.Font(7.5f, FontStyle.Bold);
                var bs = TextRenderer.MeasureText(g, _badge, bf, Size.Empty, TextFormatFlags.NoPadding);
                int d = Math.Max(Theme.S(16), bs.Width + Theme.S(6));
                var br = new Rectangle(Width - d - Theme.S(2), Theme.S(2), d, Theme.S(16));
                using (var path = Theme.RoundRect(br, br.Height / 2f))
                using (var b = new SolidBrush(Theme.Danger)) g.FillPath(b, path);
                TextRenderer.DrawText(g, _badge, bf, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    public static class InputDialog
    {
        public static string Show(IWin32Window owner, string title, string prompt, string initial = "", bool multiline = false, bool password = false)
        {
            using (var f = new Form())
            {
                Theme.ApplyForm(f);
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                f.ClientSize = new Size(Theme.S(460), Theme.S(multiline ? 300 : 170));
                var lbl = new Label { Text = prompt, AutoSize = false, Left = Theme.S(16), Top = Theme.S(14), Width = Theme.S(428), Height = Theme.S(40), Font = Theme.Normal };
                var tb = new TextBox
                {
                    Left = Theme.S(16),
                    Top = Theme.S(56),
                    Width = Theme.S(428),
                    Font = Theme.Medium,
                    Text = initial ?? "",
                    Multiline = multiline,
                    ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                    AcceptsReturn = multiline,
                    UseSystemPasswordChar = password
                };
                if (multiline) tb.Height = Theme.S(170);
                var ok = new FlatButton { Text = "Đồng ý", Kind = FlatKind.Primary, Width = Theme.S(120), Height = Theme.S(38) };
                var cancel = new FlatButton { Text = "Hủy", Kind = FlatKind.Secondary, Width = Theme.S(100), Height = Theme.S(38) };
                ok.Left = f.ClientSize.Width - Theme.S(16) - ok.Width;
                cancel.Left = ok.Left - Theme.S(10) - cancel.Width;
                ok.Top = cancel.Top = f.ClientSize.Height - Theme.S(14) - ok.Height;
                string result = null;
                ok.Click += (s, e) =>
                {
                    result = tb.Text;
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                cancel.Click += (s, e) =>
                {
                    f.DialogResult = DialogResult.Cancel;
                    f.Close();
                };
                if (!multiline)
                {
                    tb.KeyDown += (s, e) =>
                    {
                        if (e.KeyCode == Keys.Enter)
                        {
                            e.SuppressKeyPress = true;
                            ok.PerformClick();
                        }
                        else if (e.KeyCode == Keys.Escape)
                        {
                            e.SuppressKeyPress = true;
                            cancel.PerformClick();
                        }
                    };
                }
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.Shown += (s, e) => tb.Focus();
                f.ShowDialog(owner);
                return result;
            }
        }
    }

    public static class AppIcon
    {
        private static Icon _icon;
        private static Bitmap _bitmap;

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Bitmap Render(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var r = new RectangleF(size * 0.04f, size * 0.04f, size * 0.92f, size * 0.92f);
                using (var path = Theme.RoundRect(r, size * 0.22f))
                using (var lg = new LinearGradientBrush(r, Color.FromArgb(32, 148, 243), Color.FromArgb(0, 84, 166), 60f))
                    g.FillPath(lg, path);
                float w = size * 0.6f;
                float h = size * 0.4f;
                float x = (size - w) / 2f;
                float y = size * 0.22f;
                using (var pen = new Pen(Color.White, Math.Max(1.5f, size * 0.07f)))
                {
                    using (var sp = Theme.RoundRect(new RectangleF(x, y, w, h), size * 0.05f)) g.DrawPath(pen, sp);
                    g.DrawLine(pen, size / 2f, y + h, size / 2f, y + h + size * 0.12f);
                    g.DrawLine(pen, size * 0.34f, y + h + size * 0.14f, size * 0.66f, y + h + size * 0.14f);
                }
                var arrow = new[]
                {
                    new PointF(size * 0.45f, size * 0.30f),
                    new PointF(size * 0.45f, size * 0.53f),
                    new PointF(size * 0.505f, size * 0.475f),
                    new PointF(size * 0.55f, size * 0.56f),
                    new PointF(size * 0.585f, size * 0.54f),
                    new PointF(size * 0.54f, size * 0.46f),
                    new PointF(size * 0.615f, size * 0.46f)
                };
                using (var b = new SolidBrush(Color.White)) g.FillPolygon(b, arrow);
            }
            return bmp;
        }

        public static Bitmap Bitmap64
        {
            get
            {
                if (_bitmap == null) _bitmap = Render(64);
                return _bitmap;
            }
        }

        public static Icon Icon
        {
            get
            {
                if (_icon != null) return _icon;
                using (var bmp = Render(Math.Max(32, Theme.S(32))))
                {
                    IntPtr h = bmp.GetHicon();
                    using (var tmp = System.Drawing.Icon.FromHandle(h)) _icon = (Icon)tmp.Clone();
                    DestroyIcon(h);
                }
                return _icon;
            }
        }
    }
}
