using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal static class MainPaint
    {
        public const TextFormatFlags Preserve = TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
        public const TextFormatFlags LeftMiddle = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | Preserve;
        public const TextFormatFlags CenterMiddle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | Preserve;
        public const TextFormatFlags RightMiddle = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | Preserve;
        public const TextFormatFlags WrapLeft = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | Preserve;
        public const TextFormatFlags WrapCenter = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | Preserve;

        public static readonly Color SubtleFill = Color.FromArgb(236, 239, 244);
        public static readonly Color StrongBorder = Color.FromArgb(198, 204, 213);
        public static readonly Color PresenceOffline = Color.FromArgb(160, 166, 176);
        public static readonly Color DangerLight = Color.FromArgb(253, 236, 236);
        public static readonly Color SuccessLight = Color.FromArgb(230, 246, 236);
        public static readonly Color WarningLight = Color.FromArgb(253, 243, 226);

        private static readonly Color[] Palette =
        {
            Color.FromArgb(0, 120, 212),
            Color.FromArgb(16, 124, 16),
            Color.FromArgb(202, 80, 16),
            Color.FromArgb(136, 23, 152),
            Color.FromArgb(0, 153, 188),
            Color.FromArgb(194, 57, 179),
            Color.FromArgb(78, 82, 94),
            Color.FromArgb(0, 99, 177),
            Color.FromArgb(142, 86, 47),
            Color.FromArgb(73, 130, 5)
        };

        public static Color Blend(Color from, Color to, float amount)
        {
            if (amount <= 0f) return from;
            if (amount >= 1f) return to;
            return Color.FromArgb(
                (int)(from.A + (to.A - from.A) * amount),
                (int)(from.R + (to.R - from.R) * amount),
                (int)(from.G + (to.G - from.G) * amount),
                (int)(from.B + (to.B - from.B) * amount));
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var path = Theme.RoundRect(r, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void StrokeRound(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var path = Theme.RoundRect(r, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        public static Color AvatarColor(string seed)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in seed ?? "")
                {
                    hash ^= c;
                    hash *= 16777619;
                }
                return Palette[hash % (uint)Palette.Length];
            }
        }

        public static string Initials(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "?";
            string source;
            try { source = text.Normalize(System.Text.NormalizationForm.FormC); }
            catch (ArgumentException) { source = text; }
            string firstOuter = null, lastOuter = null, firstAny = null, lastAny = null;
            int depth = 0;
            bool inWord = false;
            var elements = StringInfo.GetTextElementEnumerator(source);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (string.IsNullOrEmpty(element)) continue;
                if (inWord && (element == "'" || element == "’")) continue;
                if (element == "(" || element == "[" || element == "{") depth++;
                else if ((element == ")" || element == "]" || element == "}") && depth > 0) depth--;
                bool wordChar = char.IsLetterOrDigit(element, 0);
                if (wordChar && !inWord)
                {
                    if (firstAny == null) firstAny = element;
                    else lastAny = element;
                    if (depth == 0)
                    {
                        if (firstOuter == null) firstOuter = element;
                        else lastOuter = element;
                    }
                }
                inWord = wordChar;
            }
            string first = firstOuter ?? firstAny;
            if (first == null) return "?";
            string last = firstOuter != null ? lastOuter : lastAny;
            return (first + (last ?? "")).ToUpper(CultureInfo.CurrentCulture);
        }

        public static Size Measure(string text, Font font, int width, TextFormatFlags flags)
        {
            return TextRenderer.MeasureText(string.IsNullOrEmpty(text) ? " " : text, font, new Size(Math.Max(1, width), int.MaxValue), flags & ~Preserve);
        }

        public static int TextWidth(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        }

        public static void Glyph(Graphics g, string glyph, float sizePoints, Rectangle r, Color color)
        {
            if (string.IsNullOrEmpty(glyph) || !Glyphs.Available || r.Width <= 0 || r.Height <= 0) return;
            TextRenderer.DrawText(g, glyph, Theme.GlyphFont(sizePoints), r, color, CenterMiddle);
        }

        public static void Text(Graphics g, string text, Font font, Rectangle r, Color color, TextFormatFlags flags)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 0 || r.Height <= 0) return;
            TextRenderer.DrawText(g, text, font, r, color, flags);
        }

        public static Color ParentBack(Control c)
        {
            var p = c.Parent;
            while (p != null && p.BackColor.A < 255) p = p.Parent;
            return p?.BackColor ?? Theme.Back;
        }
    }

    internal static class MainUiKit
    {
        public static FlatButton IconButton(string glyph, string fallbackText, FlatKind kind)
        {
            var b = new FlatButton { Kind = kind, GlyphSize = 13f, Size = new Size(Theme.S(40), Theme.S(40)) };
            if (Glyphs.Available) b.Glyph = glyph;
            else
            {
                b.Text = fallbackText;
                b.Font = Theme.Small;
            }
            return b;
        }

        public static FlatButton Button(string text, string glyph, FlatKind kind, int height = 40)
        {
            var b = new FlatButton { Text = text, Kind = kind, Glyph = glyph, GlyphSize = 12f, Height = Theme.S(height) };
            b.Width = PreferredWidth(b);
            return b;
        }

        public static int PreferredWidth(FlatButton b)
        {
            int w = MainPaint.TextWidth(b.Text, b.Font);
            if (!string.IsNullOrEmpty(b.Glyph) && Glyphs.Available) w += Theme.S(string.IsNullOrEmpty(b.Text) ? 20 : 28);
            if (b.ShowDropArrow) w += Theme.S(14);
            return w + Theme.S(32);
        }

        public static Label Caption(string text, Color? back = null)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = Theme.Small,
                ForeColor = Theme.TextMuted,
                BackColor = back ?? Theme.Surface,
                UseMnemonic = false
            };
        }

        public static Label Line(string text, Font font, Color color, Color back)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                AutoEllipsis = true,
                Font = font,
                ForeColor = color,
                BackColor = back,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        public static bool CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(text, true, 4, 60);
                    return true;
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    System.Threading.Thread.Sleep(50);
                }
                catch (Exception ex)
                {
                    Log.Warn("Không sao chép được vào clipboard: " + ex.Message);
                    return false;
                }
            }
            return false;
        }
    }

    internal abstract class MainAutoHeightControl : Control
    {
        private int _fittedWidth = -1;

        protected MainAutoHeightControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected abstract int MeasureHeight(int width);

        public void FitHeight()
        {
            _fittedWidth = Width;
            if (Width <= 0) return;
            int h = MeasureHeight(Width);
            if (h > 0 && h != Height) Height = h;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width != _fittedWidth) FitHeight();
            ArrangeChildren();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            ArrangeChildren();
        }

        protected virtual void ArrangeChildren()
        {
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            FitHeight();
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            FitHeight();
            Invalidate();
        }
    }

    internal sealed class MainNote : MainAutoHeightControl
    {
        private string _glyph;
        private Color _textColor;
        private Color? _fill;

        public MainNote(string text, Color? color = null, Font font = null)
        {
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            _textColor = color ?? Theme.TextMuted;
            Font = font ?? Theme.Normal;
            Text = text ?? "";
        }

        public string Glyph
        {
            get => _glyph;
            set
            {
                _glyph = value;
                FitHeight();
                Invalidate();
            }
        }

        public Color TextColor
        {
            get => _textColor;
            set
            {
                _textColor = value;
                Invalidate();
            }
        }

        public Color? Fill
        {
            get => _fill;
            set
            {
                _fill = value;
                FitHeight();
                Invalidate();
            }
        }

        private Padding Inner => _fill.HasValue ? new Padding(Theme.S(14), Theme.S(10), Theme.S(14), Theme.S(10)) : Padding.Empty;

        private int GlyphSpace => string.IsNullOrEmpty(_glyph) || !Glyphs.Available ? 0 : Theme.S(28);

        protected override int MeasureHeight(int width)
        {
            var inner = Inner;
            int textWidth = width - inner.Horizontal - GlyphSpace;
            int h = MainPaint.Measure(Text, Font, textWidth, MainPaint.WrapLeft).Height;
            if (GlyphSpace > 0) h = Math.Max(h, Theme.S(20));
            return h + inner.Vertical;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(MainPaint.ParentBack(this));
            var inner = Inner;
            if (_fill.HasValue)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                MainPaint.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.S(8f), _fill.Value);
                g.SmoothingMode = SmoothingMode.None;
            }
            int x = inner.Left;
            if (GlyphSpace > 0)
            {
                MainPaint.Glyph(g, _glyph, 12f, new Rectangle(x, inner.Top, Theme.S(20), Theme.S(20)), _textColor);
                x += GlyphSpace;
            }
            MainPaint.Text(g, Text, Font, new Rectangle(x, inner.Top, Width - x - inner.Right, Height - inner.Vertical), _textColor, MainPaint.WrapLeft);
        }
    }

    internal class MainCard : Control
    {
        private string _title;
        private string _titleGlyph;

        public MainCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Surface;
        }

        public string Title
        {
            get => _title;
            set
            {
                _title = value;
                Invalidate();
            }
        }

        public string TitleGlyph
        {
            get => _titleGlyph;
            set
            {
                _titleGlyph = value;
                Invalidate();
            }
        }

        public float Radius { get; set; } = 12f;

        private static readonly float[] TitleSizes = { 13f, 12f, 11f, 10.5f };
        private Font _titleFont;

        public Font TitleFont
        {
            get => _titleFont ?? Theme.Heading;
            set
            {
                if (ReferenceEquals(_titleFont, value)) return;
                _titleFont = value;
                Invalidate();
            }
        }

        private int TitleLeft => ContentLeft + (!string.IsNullOrEmpty(_titleGlyph) && Glyphs.Available ? Theme.S(38) : 0);

        private int TitleRoom => Width - TitleLeft - Theme.S(16);

        private bool TitleFits(Font font) => string.IsNullOrEmpty(_title) || MainPaint.TextWidth(_title, font) <= TitleRoom;

        public static void FitTitles(MainCard first, MainCard second)
        {
            if (first == null || second == null) return;
            Font chosen = null;
            foreach (float size in TitleSizes)
            {
                var font = Theme.Font(size, FontStyle.Bold);
                chosen = font;
                if (first.TitleFits(font) && second.TitleFits(font)) break;
            }
            first.TitleFont = chosen;
            second.TitleFont = chosen;
        }

        public int ContentLeft => Theme.S(20);

        public int ContentTop => string.IsNullOrEmpty(_title) ? Theme.S(16) : Theme.S(58);

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintParentBackground(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float radius = Theme.S(Radius);
            MainPaint.FillRound(g, r, radius, Theme.Surface);
            MainPaint.StrokeRound(g, r, radius, Theme.Border, 1f);
            if (!string.IsNullOrEmpty(_title))
            {
                int x = ContentLeft;
                if (!string.IsNullOrEmpty(_titleGlyph) && Glyphs.Available)
                {
                    var gr = new Rectangle(x, Theme.S(17), Theme.S(28), Theme.S(28));
                    MainPaint.FillRound(g, gr, Theme.S(8f), Theme.AccentLight);
                    g.SmoothingMode = SmoothingMode.None;
                    MainPaint.Glyph(g, _titleGlyph, 11f, gr, Theme.Accent);
                    x += Theme.S(38);
                }
                g.SmoothingMode = SmoothingMode.None;
                MainPaint.Text(g, _title, TitleFont, new Rectangle(x, Theme.S(14), Width - x - Theme.S(16), Theme.S(34)), Theme.Text, MainPaint.LeftMiddle);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        private void PaintParentBackground(Graphics g)
        {
            var parent = Parent;
            if (parent == null)
            {
                g.Clear(Theme.Back);
                return;
            }
            var state = g.Save();
            bool failed = false;
            try
            {
                g.TranslateTransform(-Left, -Top);
                var args = new PaintEventArgs(g, Bounds);
                InvokePaintBackground(parent, args);
                InvokePaint(parent, args);
            }
            catch
            {
                failed = true;
            }
            finally
            {
                g.Restore(state);
            }
            if (failed) g.Clear(MainPaint.ParentBack(this));
        }
    }

    internal sealed class MainSurface : Panel
    {
        public MainSurface()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Back;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (Control c in Controls)
            {
                if (c.Visible && c is MainCard card) PaintShadow(g, card.Bounds, Theme.S(card.Radius));
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        public static void PaintShadow(Graphics g, Rectangle bounds, float radius)
        {
            for (int i = 1; i <= 5; i++)
            {
                var r = new RectangleF(bounds.X - i + 1, bounds.Y - i + 3, bounds.Width + 2 * i - 2, bounds.Height + 2 * i - 2);
                int alpha = 14 - i * 2;
                MainPaint.FillRound(g, r, radius + i, Color.FromArgb(alpha, 16, 24, 40));
            }
        }
    }

    internal sealed class MainHeaderBar : Control
    {
        private Bitmap _icon;

        public MainHeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Surface;
            Height = Theme.S(60);
        }

        public static Font TitleFont => Theme.Font(15f, FontStyle.Bold);

        public int TitleRight => Theme.S(62) + MainPaint.TextWidth(Text, TitleFont);

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_icon == null) _icon = AppIcon.Render(Theme.S(34));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_icon, Theme.S(18), (Height - _icon.Height) / 2, _icon.Width, _icon.Height);
            MainPaint.Text(g, Text, TitleFont, new Rectangle(Theme.S(62), 0, Math.Max(1, Width - Theme.S(62)), Height), Theme.Text, MainPaint.LeftMiddle);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _icon?.Dispose();
                _icon = null;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class MainChip : Control
    {
        private Color _color = Theme.TextMuted;

        public MainChip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = Theme.Font(9.5f, FontStyle.Bold);
            Height = Theme.S(30);
            Cursor = Cursors.Hand;
        }

        public Color DotColor
        {
            get => _color;
            set
            {
                if (_color == value) return;
                _color = value;
                Invalidate();
            }
        }

        public int PreferredWidth => MainPaint.TextWidth(Text, Font) + Theme.S(38);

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
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            MainPaint.FillRound(g, r, r.Height / 2f, MainPaint.Blend(Color.White, _color, 0.12f));
            MainPaint.StrokeRound(g, r, r.Height / 2f, MainPaint.Blend(Color.White, _color, 0.38f), 1f);
            float d = Theme.S(8f);
            float cx = Theme.S(15f);
            float cy = Height / 2f;
            using (var b = new SolidBrush(_color)) g.FillEllipse(b, cx - d / 2f, cy - d / 2f, d, d);
            g.SmoothingMode = SmoothingMode.None;
            MainPaint.Text(g, Text, Font, new Rectangle(Theme.S(26), 0, Math.Max(1, Width - Theme.S(32)), Height), MainPaint.Blend(_color, Color.Black, 0.38f), MainPaint.LeftMiddle);
        }
    }

    internal sealed class MainBigText : Control
    {
        private string _cacheKey;
        private Font _cacheFont;
        private Color _textColor = Theme.Text;

        public MainBigText()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }

        public float MaxPoints { get; set; } = 26f;
        public float MinPoints { get; set; } = 12f;
        public FontStyle TextStyle { get; set; } = FontStyle.Bold;
        public int LetterSpacing { get; set; }

        public Color TextColor
        {
            get => _textColor;
            set
            {
                if (_textColor == value) return;
                _textColor = value;
                Invalidate();
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        private int MeasureSpaced(Graphics g, string text, Font font)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            if (LetterSpacing <= 0) return TextRenderer.MeasureText(g, text, font, Size.Empty, flags).Width;
            int width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                width += TextRenderer.MeasureText(g, text[i].ToString(), font, Size.Empty, flags).Width;
                if (i > 0) width += LetterSpacing;
            }
            return width;
        }

        private Font PickFont(Graphics g, string text)
        {
            string key = text + "|" + Width + "|" + LetterSpacing + "|" + MaxPoints + "|" + MinPoints + "|" + (int)TextStyle;
            if (key == _cacheKey && _cacheFont != null) return _cacheFont;
            Font chosen = Theme.Font(MinPoints, TextStyle);
            for (float pt = MaxPoints; pt >= MinPoints; pt -= 1f)
            {
                var f = Theme.Font(pt, TextStyle);
                if (MeasureSpaced(g, text, f) <= Width - 2)
                {
                    chosen = f;
                    break;
                }
            }
            _cacheKey = key;
            _cacheFont = chosen;
            return chosen;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(MainPaint.ParentBack(this));
            string text = Text;
            if (string.IsNullOrEmpty(text) || Width <= 2) return;
            var font = PickFont(g, text);
            var color = Enabled ? _textColor : Theme.TextMuted;
            if (LetterSpacing <= 0)
            {
                TextRenderer.DrawText(g, text, font, ClientRectangle, color, MainPaint.LeftMiddle);
                return;
            }
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int x = 0;
            int h = font.Height;
            int y = (Height - h) / 2;
            for (int i = 0; i < text.Length; i++)
            {
                string ch = text[i].ToString();
                int w = TextRenderer.MeasureText(g, ch, font, Size.Empty, flags).Width;
                if (x + w > Width) break;
                TextRenderer.DrawText(g, ch, font, new Rectangle(x, y, w + 2, h), color, flags | TextFormatFlags.Left | TextFormatFlags.Top | MainPaint.Preserve);
                x += w + LetterSpacing;
            }
        }
    }

    internal sealed class MainSegmented : Control
    {
        private sealed class Segment
        {
            public string Text;
            public string Glyph;
            public string Badge;
            public int TextWidth;
            public int BadgeWidth;
            public int Need;
        }

        private readonly List<Segment> _segments = new List<Segment>();
        private int[] _edges = new int[0];
        private int _selected = -1;
        private int _hover = -1;
        private int _glyphThreshold = 128;
        private int _layoutWidth = -1;
        private int _layoutScale = -1;
        private bool _showGlyphs;

        public MainSegmented()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Font = Theme.Font(10f);
            Height = Theme.S(40);
            Cursor = Cursors.Hand;
        }

        public event EventHandler SelectedIndexChanged;

        public Color TrackColor { get; set; } = MainPaint.SubtleFill;

        public int GlyphThreshold
        {
            get => _glyphThreshold;
            set
            {
                if (_glyphThreshold == value) return;
                _glyphThreshold = value;
                InvalidateSegments();
            }
        }

        public int Count => _segments.Count;

        public void AddSegment(string text, string glyph)
        {
            _segments.Add(new Segment { Text = text ?? "", Glyph = glyph });
            if (_selected < 0) _selected = 0;
            InvalidateSegments();
        }

        public void SetText(int index, string text)
        {
            if (text == null) text = "";
            if (index < 0 || index >= _segments.Count || _segments[index].Text == text) return;
            _segments[index].Text = text;
            InvalidateSegments();
        }

        public void SetBadge(int index, string badge)
        {
            if (index < 0 || index >= _segments.Count) return;
            if (string.IsNullOrEmpty(badge)) badge = null;
            if (_segments[index].Badge == badge) return;
            _segments[index].Badge = badge;
            InvalidateSegments();
        }

        private void InvalidateSegments()
        {
            _layoutWidth = -1;
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            InvalidateSegments();
        }

        private void EnsureLayout()
        {
            int n = _segments.Count;
            int scale = Theme.S(100);
            if (_layoutWidth == Width && _layoutScale == scale && _edges.Length == n + 1) return;
            _layoutWidth = Width;
            _layoutScale = scale;
            if (_edges.Length != n + 1) _edges = new int[n + 1];
            int pad = Theme.S(3);
            int inner = Math.Max(0, Width - pad * 2);
            _edges[0] = pad;
            if (n == 0) return;
            var badgeFont = Theme.Font(8f, FontStyle.Bold);
            foreach (var seg in _segments)
            {
                seg.TextWidth = MainPaint.TextWidth(seg.Text, Font);
                seg.BadgeWidth = seg.Badge == null ? 0 : Math.Max(Theme.S(18), MainPaint.TextWidth(seg.Badge, badgeFont) + Theme.S(8)) + Theme.S(6);
            }
            _showGlyphs = Glyphs.Available && Width / n >= Theme.S(_glyphThreshold);
            int sum = MeasureNeeds();
            if (_showGlyphs && sum > inner)
            {
                _showGlyphs = false;
                sum = MeasureNeeds();
            }
            int equal = inner / n;
            bool equalFits = true;
            foreach (var seg in _segments)
            {
                if (seg.Need > equal) equalFits = false;
            }
            if (equalFits || sum <= 0)
            {
                for (int i = 1; i <= n; i++) _edges[i] = pad + (int)((long)inner * i / n);
            }
            else if (sum <= inner)
            {
                int extra = inner - sum;
                int acc = 0;
                for (int i = 1; i <= n; i++)
                {
                    acc += _segments[i - 1].Need;
                    _edges[i] = pad + acc + (int)((long)extra * i / n);
                }
            }
            else
            {
                long acc = 0;
                for (int i = 1; i <= n; i++)
                {
                    acc += _segments[i - 1].Need;
                    _edges[i] = pad + (int)(inner * acc / sum);
                }
            }
            _edges[n] = pad + inner;
        }

        private int MeasureNeeds()
        {
            int glyphW = Theme.S(24);
            int padding = Theme.S(22);
            int sum = 0;
            foreach (var seg in _segments)
            {
                seg.Need = seg.TextWidth + seg.BadgeWidth + padding + (_showGlyphs && !string.IsNullOrEmpty(seg.Glyph) ? glyphW : 0);
                sum += seg.Need;
            }
            return sum;
        }

        public int SelectedIndex
        {
            get => _selected;
            set
            {
                if (value < 0 || value >= _segments.Count || value == _selected) return;
                _selected = value;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private Rectangle SegmentBounds(int index)
        {
            EnsureLayout();
            int pad = Theme.S(3);
            if (index < 0 || index + 1 >= _edges.Length) return Rectangle.Empty;
            return new Rectangle(_edges[index], pad, Math.Max(0, _edges[index + 1] - _edges[index]), Math.Max(0, Height - pad * 2));
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _segments.Count; i++)
            {
                if (SegmentBounds(i).Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            int i = HitTest(e.Location);
            if (i >= 0) SelectedIndex = i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = HitTest(e.Location);
            if (i == _hover) return;
            _hover = i;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover == -1) return;
            _hover = -1;
            Invalidate();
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
            EnsureLayout();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = Theme.S(10f);
            MainPaint.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius, TrackColor);
            int n = _segments.Count;
            var badgeFont = Theme.Font(8f, FontStyle.Bold);
            for (int i = 0; i < n; i++)
            {
                var seg = _segments[i];
                var b = SegmentBounds(i);
                if (b.Width <= 0 || b.Height <= 0) continue;
                bool selected = i == _selected;
                bool hover = i == _hover && !selected && Enabled;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (selected)
                {
                    var fill = Enabled ? Theme.Accent : MainPaint.Blend(Theme.Accent, Color.White, 0.45f);
                    MainPaint.FillRound(g, b, radius - Theme.S(2f), fill);
                }
                else if (hover)
                {
                    MainPaint.FillRound(g, b, radius - Theme.S(2f), MainPaint.Blend(TrackColor, Color.Black, 0.06f));
                }
                g.SmoothingMode = SmoothingMode.None;
                Color fore = selected ? Color.White : (Enabled ? Theme.Text : Theme.TextMuted);
                int textW = seg.TextWidth;
                int glyphW = _showGlyphs && !string.IsNullOrEmpty(seg.Glyph) ? Theme.S(24) : 0;
                int badgeW = seg.BadgeWidth;
                int total = glyphW + textW + badgeW;
                int avail = b.Width - Theme.S(12);
                if (total > avail)
                {
                    textW = Math.Max(Theme.S(20), avail - glyphW - badgeW);
                    total = glyphW + textW + badgeW;
                }
                int x = b.X + (b.Width - total) / 2;
                if (glyphW > 0)
                {
                    MainPaint.Glyph(g, seg.Glyph, 11f, new Rectangle(x, b.Y, Theme.S(18), b.Height), fore);
                    x += glyphW;
                }
                MainPaint.Text(g, seg.Text, Font, new Rectangle(x, b.Y, textW + 2, b.Height), fore, MainPaint.LeftMiddle);
                x += textW;
                if (seg.Badge != null)
                {
                    int bw = badgeW - Theme.S(6);
                    var br = new Rectangle(x + Theme.S(6), b.Y + (b.Height - Theme.S(18)) / 2, bw, Theme.S(18));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    MainPaint.FillRound(g, br, br.Height / 2f, selected ? Color.White : Theme.Accent);
                    g.SmoothingMode = SmoothingMode.None;
                    MainPaint.Text(g, seg.Badge, badgeFont, br, selected ? Theme.Accent : Color.White, MainPaint.CenterMiddle);
                }
            }
        }
    }

    internal sealed class MainInputBox : Control
    {
        private readonly TextBox _box;
        private readonly List<FlatButton> _buttons = new List<FlatButton>();
        private readonly bool _multiline;
        private string _placeholder = "";
        private bool _focused;

        public MainInputBox(float fontPoints = 12f, bool password = false, bool multiline = false)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Surface;
            _multiline = multiline;
            _box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Font = Theme.Font(fontPoints),
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                UseSystemPasswordChar = password,
                Multiline = multiline,
                AcceptsReturn = multiline,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                WordWrap = true
            };
            _box.GotFocus += (s, e) =>
            {
                _focused = true;
                Invalidate();
            };
            _box.LostFocus += (s, e) =>
            {
                _focused = false;
                Invalidate();
            };
            _box.HandleCreated += (s, e) => MainNative.SetCueBanner(_box, _placeholder);
            _box.MouseDown += (s, e) =>
            {
                if (MainNative.IsTouchPromotedMouse()) MainTouchState.MarkTouch();
            };
            Controls.Add(_box);
            Height = multiline ? Theme.S(100) : Theme.S(46);
            Cursor = Cursors.IBeam;
        }

        public TextBox Box => _box;

        public override string Text
        {
            get => _box.Text;
            set => _box.Text = value ?? "";
        }

        public string Placeholder
        {
            get => _placeholder;
            set
            {
                _placeholder = value ?? "";
                MainNative.SetCueBanner(_box, _placeholder);
            }
        }

        public bool Password
        {
            get => _box.UseSystemPasswordChar;
            set => _box.UseSystemPasswordChar = value;
        }

        public FlatButton AddButton(string glyph, string fallbackText, Action onClick)
        {
            var b = MainUiKit.IconButton(glyph, fallbackText, FlatKind.Ghost);
            b.Size = new Size(Theme.S(40), Theme.S(36));
            if (onClick != null) b.Click += (s, e) => onClick();
            _buttons.Add(b);
            Controls.Add(b);
            PerformLayout();
            return b;
        }

        public void FocusBox(bool selectAll)
        {
            if (!_box.CanFocus) return;
            _box.Focus();
            if (selectAll) _box.SelectAll();
            else _box.SelectionStart = _box.TextLength;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Theme.S(12);
            int right = Width - Theme.S(4);
            for (int i = _buttons.Count - 1; i >= 0; i--)
            {
                var b = _buttons[i];
                if (!b.Visible) continue;
                b.Location = new Point(right - b.Width, (Height - b.Height) / 2);
                right = b.Left - Theme.S(1);
            }
            int width = Math.Max(Theme.S(20), right - pad - Theme.S(4));
            if (_multiline) _box.Bounds = new Rectangle(pad, Theme.S(9), width, Math.Max(Theme.S(20), Height - Theme.S(18)));
            else _box.Bounds = new Rectangle(pad, Math.Max(0, (Height - _box.Height) / 2), width, _box.Height);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) PerformLayout();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (MainNative.IsTouchPromotedMouse()) MainTouchState.MarkTouch();
            if (Enabled && _box.CanFocus) _box.Focus();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            _box.BackColor = Enabled ? Theme.Surface : Theme.SurfaceAlt;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(MainPaint.ParentBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = Theme.S(9f);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            MainPaint.FillRound(g, r, radius, Enabled ? Theme.Surface : Theme.SurfaceAlt);
            if (_focused && Enabled)
            {
                float w = Math.Max(1.5f, Theme.S(2f));
                MainPaint.StrokeRound(g, new RectangleF(w / 2f, w / 2f, Width - w - 0.5f, Height - w - 0.5f), radius, Theme.Accent, w);
            }
            else
            {
                MainPaint.StrokeRound(g, r, radius, MainPaint.StrongBorder, 1f);
            }
            g.SmoothingMode = SmoothingMode.None;
        }
    }

    internal sealed class MainToggleRow : MainAutoHeightControl
    {
        private readonly WinTimer _animation;
        private bool _checked;
        private float _knob;
        private bool _hover;
        private string _description;

        public MainToggleRow(string title, string description, bool initial)
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            _description = description ?? "";
            _checked = initial;
            _knob = initial ? 1f : 0f;
            _animation = new WinTimer { Interval = 15 };
            _animation.Tick += (s, e) => StepAnimation();
            Font = Theme.Medium;
            Text = title ?? "";
        }

        public event EventHandler CheckedChanged;

        public string Description
        {
            get => _description;
            set
            {
                _description = value ?? "";
                FitHeight();
                Invalidate();
            }
        }

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                if (IsHandleCreated && Visible) _animation.Start();
                else _knob = value ? 1f : 0f;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private int SwitchWidth => Theme.S(46);
        private int SwitchHeight => Theme.S(26);
        private int TextWidthAvailable(int width) => Math.Max(Theme.S(60), width - SwitchWidth - Theme.S(30));

        protected override int MeasureHeight(int width)
        {
            int textW = TextWidthAvailable(width);
            int h = MainPaint.Measure(Text, Font, textW, MainPaint.WrapLeft).Height;
            if (_description.Length > 0) h += Theme.S(3) + MainPaint.Measure(_description, Theme.Small, textW, MainPaint.WrapLeft).Height;
            return Math.Max(Theme.S(50), h + Theme.S(22));
        }

        private void StepAnimation()
        {
            float target = _checked ? 1f : 0f;
            const float step = 0.2f;
            if (Math.Abs(_knob - target) <= step)
            {
                _knob = target;
                _animation.Stop();
            }
            else
            {
                _knob += _knob < target ? step : -step;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var back = MainPaint.ParentBack(this);
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if ((_hover || (Focused && ShowFocusCues)) && Enabled)
                MainPaint.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Theme.S(8f), MainPaint.Blend(back, Theme.Accent, 0.06f));
            g.SmoothingMode = SmoothingMode.None;
            int textW = TextWidthAvailable(Width);
            int titleH = MainPaint.Measure(Text, Font, textW, MainPaint.WrapLeft).Height;
            int descH = _description.Length > 0 ? MainPaint.Measure(_description, Theme.Small, textW, MainPaint.WrapLeft).Height + Theme.S(3) : 0;
            int top = (Height - titleH - descH) / 2;
            int x = Theme.S(10);
            MainPaint.Text(g, Text, Font, new Rectangle(x, top, textW, titleH), Enabled ? Theme.Text : Theme.TextMuted, MainPaint.WrapLeft);
            if (descH > 0) MainPaint.Text(g, _description, Theme.Small, new Rectangle(x, top + titleH + Theme.S(3), textW, descH), Theme.TextMuted, MainPaint.WrapLeft);
            int sx = Width - SwitchWidth - Theme.S(10);
            int sy = (Height - SwitchHeight) / 2;
            var off = Color.FromArgb(196, 202, 211);
            var track = MainPaint.Blend(off, Theme.Accent, _knob);
            if (!Enabled) track = MainPaint.Blend(track, Color.White, 0.5f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            MainPaint.FillRound(g, new RectangleF(sx, sy, SwitchWidth, SwitchHeight), SwitchHeight / 2f, track);
            float d = SwitchHeight - Theme.S(6f);
            float kx = sx + Theme.S(3f) + (SwitchWidth - Theme.S(6f) - d) * _knob;
            float ky = sy + Theme.S(3f);
            using (var shadow = new SolidBrush(Color.FromArgb(45, 0, 0, 0))) g.FillEllipse(shadow, kx, ky + 1f, d, d);
            using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, kx, ky, d, d);
            g.SmoothingMode = SmoothingMode.None;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location)) Checked = !Checked;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space && Enabled)
            {
                Checked = !Checked;
                e.Handled = true;
            }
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

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _animation.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class MainCheck : Control
    {
        private bool _checked;
        private bool _hover;

        public MainCheck(string text, bool initial)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.Hand;
            Font = Theme.Normal;
            Text = text ?? "";
            _checked = initial;
            Height = Theme.S(42);
        }

        public event EventHandler CheckedChanged;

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

        public int PreferredWidth => Theme.S(38) + MainPaint.TextWidth(Text, Font) + Theme.S(8);

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location)) Checked = !Checked;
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
            int box = Theme.S(22);
            var r = new RectangleF(Theme.S(2), (Height - box) / 2f, box, box);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_checked)
            {
                MainPaint.FillRound(g, r, Theme.S(5f), Enabled ? Theme.Accent : MainPaint.Blend(Theme.Accent, Color.White, 0.5f));
                using (var pen = new Pen(Color.White, Math.Max(2f, Theme.S(2.2f))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.52f),
                        new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.71f),
                        new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f)
                    });
                }
            }
            else
            {
                MainPaint.FillRound(g, r, Theme.S(5f), _hover && Enabled ? Theme.AccentLight : Theme.Surface);
                MainPaint.StrokeRound(g, r, Theme.S(5f), _hover && Enabled ? Theme.Accent : MainPaint.StrongBorder, Math.Max(1f, Theme.S(1.5f)));
            }
            g.SmoothingMode = SmoothingMode.None;
            int tx = Theme.S(2) + box + Theme.S(10);
            MainPaint.Text(g, Text, Font, new Rectangle(tx, 0, Math.Max(1, Width - tx), Height), Enabled ? Theme.Text : Theme.TextMuted, MainPaint.LeftMiddle);
        }
    }

    internal sealed class MainStepper : Control
    {
        private readonly FlatButton _minus;
        private readonly FlatButton _plus;
        private readonly TextBox _box;
        private readonly int _min;
        private readonly int _max;
        private int _value;

        public MainStepper(int min, int max, int value)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            _min = min;
            _max = Math.Max(min, max);
            _value = Clamp(value);
            _minus = new FlatButton { Text = "−", Kind = FlatKind.Secondary, RepeatOnHold = true, Font = Theme.Font(14f, FontStyle.Bold), Size = new Size(Theme.S(44), Theme.S(42)) };
            _plus = new FlatButton { Text = "+", Kind = FlatKind.Secondary, RepeatOnHold = true, Font = Theme.Font(14f, FontStyle.Bold), Size = new Size(Theme.S(44), Theme.S(42)) };
            _box = new TextBox
            {
                BorderStyle = BorderStyle.None,
                TextAlign = HorizontalAlignment.Center,
                Font = Theme.Font(13f),
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Text = _value.ToString(CultureInfo.InvariantCulture),
                MaxLength = 6
            };
            _minus.Click += (s, e) => Value = _value - 1;
            _plus.Click += (s, e) => Value = _value + 1;
            _box.KeyPress += (s, e) =>
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
            };
            _box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Commit();
                }
            };
            _box.Leave += (s, e) => Commit();
            Controls.Add(_minus);
            Controls.Add(_box);
            Controls.Add(_plus);
            Size = new Size(Theme.S(200), Theme.S(44));
        }

        public event EventHandler ValueChanged;

        public int Value
        {
            get
            {
                if (_box.Focused) Commit();
                return _value;
            }
            set
            {
                int v = Clamp(value);
                if (v == _value)
                {
                    SyncText();
                    return;
                }
                _value = v;
                SyncText();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private int Clamp(int v) => v < _min ? _min : v > _max ? _max : v;

        private void SyncText()
        {
            string t = _value.ToString(CultureInfo.InvariantCulture);
            if (_box.Text != t) _box.Text = t;
        }

        private void Commit()
        {
            if (int.TryParse(_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) Value = v;
            else SyncText();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            _minus.Location = new Point(0, (Height - _minus.Height) / 2);
            _plus.Location = new Point(Width - _plus.Width, (Height - _plus.Height) / 2);
            int left = _minus.Right + Theme.S(12);
            int right = _plus.Left - Theme.S(12);
            _box.Bounds = new Rectangle(left, Math.Max(0, (Height - _box.Height) / 2), Math.Max(Theme.S(20), right - left), _box.Height);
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
            var r = new RectangleF(_minus.Right + Theme.S(4) + 0.5f, 0.5f, _plus.Left - _minus.Right - Theme.S(8) - 1f, Height - 1.5f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            MainPaint.FillRound(g, r, Theme.S(8f), Enabled ? Theme.Surface : Theme.SurfaceAlt);
            MainPaint.StrokeRound(g, r, Theme.S(8f), MainPaint.StrongBorder, 1f);
            g.SmoothingMode = SmoothingMode.None;
        }
    }

    internal sealed class MainComboOption
    {
        public MainComboOption(string text, object value)
        {
            Text = text;
            Value = value;
        }

        public string Text { get; }
        public object Value { get; }

        public override string ToString() => Text;
    }

    internal sealed class MainCombo : Control
    {
        private const string ChevronGlyph = "\uE70D";
        private readonly List<MainComboOption> _options = new List<MainComboOption>();
        private int _selected = -1;
        private bool _hover;
        private bool _pressed;
        private bool _menuOpen;
        private long _menuClosedMs;

        public MainCombo()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Theme.Medium;
            Size = new Size(Theme.S(240), Theme.S(44));
        }

        public event EventHandler SelectedIndexChanged;

        public int Count => _options.Count;

        public int SelectedIndex
        {
            get => _selected;
            set
            {
                int index = value < 0 || value >= _options.Count ? -1 : value;
                if (index == _selected) return;
                _selected = index;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public MainComboOption SelectedItem => _selected >= 0 && _selected < _options.Count ? _options[_selected] : null;

        public object SelectedValueObject => SelectedItem?.Value;

        public void AddOption(string text, object value)
        {
            _options.Add(new MainComboOption(text ?? "", value));
            if (_selected < 0) _selected = 0;
            Invalidate();
        }

        public void SelectValue(object value)
        {
            for (int i = 0; i < _options.Count; i++)
            {
                if (Equals(_options[i].Value, value))
                {
                    SelectedIndex = i;
                    return;
                }
            }
            if (_options.Count > 0 && _selected < 0) SelectedIndex = 0;
        }

        private void OpenMenu()
        {
            if (_options.Count == 0 || _menuOpen || !Enabled) return;
            if (Clock.NowMs - _menuClosedMs < 300) return;
            var menu = Theme.CreateMenu();
            for (int i = 0; i < _options.Count; i++)
            {
                int index = i;
                bool current = i == _selected;
                var item = Theme.AddItem(menu.Items, _options[i].Text, current && Glyphs.Available ? Glyphs.CheckMark : null, () => SelectedIndex = index);
                if (current)
                {
                    item.Font = Theme.Font(11f, FontStyle.Bold);
                    if (!Glyphs.Available) item.Checked = true;
                }
            }
            menu.MinimumSize = new Size(Width, 0);
            menu.Closed += (s, e) =>
            {
                _menuOpen = false;
                _menuClosedMs = Clock.NowMs;
                Invalidate();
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
            };
            _menuOpen = true;
            Invalidate();
            menu.Show(this, new Point(0, Height + Theme.S(2)));
        }

        private void Step(int delta)
        {
            if (_options.Count == 0) return;
            int index = _selected < 0 ? 0 : Math.Max(0, Math.Min(_options.Count - 1, _selected + delta));
            SelectedIndex = index;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Left:
                case Keys.Right:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode)
            {
                case Keys.Up:
                case Keys.Left:
                    if (e.Alt) OpenMenu();
                    else Step(-1);
                    e.Handled = true;
                    break;
                case Keys.Down:
                case Keys.Right:
                    if (e.Alt) OpenMenu();
                    else Step(1);
                    e.Handled = true;
                    break;
                case Keys.Home:
                    if (_options.Count > 0) SelectedIndex = 0;
                    e.Handled = true;
                    break;
                case Keys.End:
                    if (_options.Count > 0) SelectedIndex = _options.Count - 1;
                    e.Handled = true;
                    break;
                case Keys.Space:
                case Keys.F4:
                    OpenMenu();
                    e.Handled = true;
                    break;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            _pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            _pressed = true;
            if (CanFocus && !MainNative.IsTouchPromotedMouse()) Focus();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool open = _pressed && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location);
            _pressed = false;
            Invalidate();
            if (open) OpenMenu();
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

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(MainPaint.ParentBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = Theme.S(9f);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill;
            if (!Enabled) fill = Theme.SurfaceAlt;
            else if (_pressed || _menuOpen) fill = MainPaint.Blend(Theme.Surface, Theme.Accent, 0.10f);
            else if (_hover) fill = MainPaint.Blend(Theme.Surface, Theme.Accent, 0.05f);
            else fill = Theme.Surface;
            MainPaint.FillRound(g, r, radius, fill);
            if (Enabled && (_menuOpen || (Focused && ShowFocusCues)))
            {
                float w = Math.Max(1.5f, Theme.S(2f));
                MainPaint.StrokeRound(g, new RectangleF(w / 2f, w / 2f, Width - w - 0.5f, Height - w - 0.5f), radius, Theme.Accent, w);
            }
            else
            {
                MainPaint.StrokeRound(g, r, radius, MainPaint.StrongBorder, 1f);
            }
            g.SmoothingMode = SmoothingMode.None;
            int arrowWidth = Theme.S(36);
            var textRect = new Rectangle(Theme.S(12), 0, Math.Max(1, Width - Theme.S(12) - arrowWidth), Height);
            var item = SelectedItem;
            MainPaint.Text(g, item != null ? item.Text : "", Font, textRect, Enabled ? Theme.Text : Theme.TextMuted, MainPaint.LeftMiddle);
            var arrowRect = new Rectangle(Width - arrowWidth, 0, arrowWidth - Theme.S(6), Height);
            if (Glyphs.Available) MainPaint.Glyph(g, ChevronGlyph, 10f, arrowRect, Enabled ? Theme.TextMuted : MainPaint.StrongBorder);
            else MainPaint.Text(g, "▾", Font, arrowRect, Theme.TextMuted, MainPaint.CenterMiddle);
        }
    }

    internal sealed class MainNavBar : Control
    {
        private sealed class NavItem
        {
            public string Text;
            public string Glyph;
        }

        private readonly List<NavItem> _items = new List<NavItem>();
        private int _selected;
        private int _hover = -1;

        public MainNavBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Surface;
            Font = Theme.Medium;
            Cursor = Cursors.Hand;
        }

        public event EventHandler SelectedIndexChanged;

        public int ItemHeight => Theme.S(50);

        public void AddItem(string text, string glyph)
        {
            _items.Add(new NavItem { Text = text, Glyph = glyph });
            Invalidate();
        }

        public int SelectedIndex
        {
            get => _selected;
            set
            {
                if (value < 0 || value >= _items.Count || value == _selected) return;
                _selected = value;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private Rectangle ItemBounds(int index) => new Rectangle(Theme.S(10), Theme.S(12) + index * (ItemHeight + Theme.S(4)), Width - Theme.S(20), ItemHeight);

        private int HitTest(Point p)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (ItemBounds(i).Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int i = HitTest(e.Location);
            if (i >= 0) SelectedIndex = i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = HitTest(e.Location);
            if (i == _hover) return;
            _hover = i;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var r = ItemBounds(i);
                bool selected = i == _selected;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (selected)
                {
                    MainPaint.FillRound(g, r, Theme.S(8f), Theme.AccentLight);
                    MainPaint.FillRound(g, new RectangleF(r.X, r.Y + Theme.S(12), Theme.S(4), r.Height - Theme.S(24)), Theme.S(2f), Theme.Accent);
                }
                else if (i == _hover)
                {
                    MainPaint.FillRound(g, r, Theme.S(8f), Theme.SurfaceAlt);
                }
                g.SmoothingMode = SmoothingMode.None;
                var color = selected ? Theme.Accent : Theme.Text;
                int x = r.X + Theme.S(14);
                if (Glyphs.Available && !string.IsNullOrEmpty(item.Glyph))
                {
                    MainPaint.Glyph(g, item.Glyph, 12f, new Rectangle(x, r.Y, Theme.S(22), r.Height), color);
                    x += Theme.S(34);
                }
                var font = selected ? Theme.Font(11f, FontStyle.Bold) : Font;
                var textRect = new Rectangle(x, r.Y, r.Right - x - Theme.S(6), r.Height);
                if (textRect.Width <= 0) continue;
                if (MainPaint.TextWidth(item.Text, font) <= textRect.Width)
                {
                    MainPaint.Text(g, item.Text, font, textRect, color, MainPaint.LeftMiddle);
                    continue;
                }
                var wrapped = MainPaint.Measure(item.Text, font, textRect.Width, MainPaint.WrapLeft);
                if (wrapped.Height <= textRect.Height - Theme.S(4))
                {
                    var wrapRect = new Rectangle(textRect.X, textRect.Y + (textRect.Height - wrapped.Height) / 2, textRect.Width, wrapped.Height + 1);
                    MainPaint.Text(g, item.Text, font, wrapRect, color, MainPaint.WrapLeft);
                }
                else
                {
                    MainPaint.Text(g, item.Text, font, textRect, color, MainPaint.LeftMiddle);
                }
            }
        }
    }

    internal sealed class MainToast : Control
    {
        private readonly WinTimer _timer;
        private Region _region;

        public MainToast()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Visible = false;
            Font = Theme.Font(10.5f);
            BackColor = Color.FromArgb(38, 42, 50);
            Cursor = Cursors.Hand;
            _timer = new WinTimer();
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                Visible = false;
            };
        }

        public void ShowMessage(string text, int durationMs = 2600)
        {
            var parent = Parent;
            if (parent == null || string.IsNullOrEmpty(text)) return;
            Text = text;
            int maxWidth = Math.Max(Theme.S(160), Math.Min(Theme.S(560), parent.ClientSize.Width - Theme.S(60)));
            var size = MainPaint.Measure(text, Font, maxWidth - Theme.S(40), MainPaint.WrapCenter);
            Width = Math.Min(maxWidth, size.Width + Theme.S(44));
            Height = Math.Max(Theme.S(42), size.Height + Theme.S(22));
            Left = (parent.ClientSize.Width - Width) / 2;
            Top = parent.ClientSize.Height - Height - Theme.S(22);
            using (var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Math.Min(Height / 2f, Theme.S(21f))))
            {
                var old = _region;
                _region = new Region(path);
                Region = _region;
                old?.Dispose();
            }
            Visible = true;
            BringToFront();
            Invalidate();
            _timer.Stop();
            _timer.Interval = Math.Max(800, durationMs);
            _timer.Start();
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            _timer.Stop();
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var r = new Rectangle(Theme.S(20), Theme.S(11), Width - Theme.S(40), Height - Theme.S(22));
            MainPaint.Text(g, Text, Font, r, Color.White, MainPaint.WrapCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _region?.Dispose();
                _region = null;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class MainSpinner : Control
    {
        private readonly WinTimer _timer;
        private float _angle;
        private long _lastMs;

        public MainSpinner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            _timer = new WinTimer { Interval = 16 };
            _timer.Tick += (s, e) =>
            {
                long now = Clock.NowMs;
                float dt = _lastMs == 0 ? 16f : Math.Min(100f, now - _lastMs);
                _lastMs = now;
                _angle = (_angle + dt * 0.36f) % 360f;
                Invalidate();
            };
        }

        public void Start()
        {
            _lastMs = 0;
            _timer.Start();
        }

        public void Stop() => _timer.Stop();

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(MainPaint.ParentBack(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Math.Max(3f, Theme.S(4.5f));
            var r = new RectangleF(w, w, Width - 2 * w - 1, Height - 2 * w - 1);
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var track = new Pen(Theme.AccentLight, w)) g.DrawEllipse(track, r);
            float sweep = 100f + 40f * (float)Math.Sin(_angle * Math.PI / 180.0);
            using (var arc = new Pen(Theme.Accent, w) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(arc, r, _angle, sweep);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class MainStackPage : FlowLayoutPanel
    {
        public const string FixedWidthTag = "main-fixed-width";

        private readonly Panel _tail;

        public MainStackPage()
        {
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            AutoScroll = true;
            BackColor = Theme.Surface;
            Padding = new Padding(Theme.S(28), Theme.S(20), Theme.S(28), Theme.S(28));
            DoubleBuffered = true;
            _tail = new Panel { Size = new Size(1, Padding.Vertical), Margin = Padding.Empty, BackColor = BackColor, Tag = FixedWidthTag };
            Controls.Add(_tail);
        }

        private int AvailableWidth => Math.Max(Theme.S(220), ClientSize.Width - Padding.Horizontal - Theme.S(2));

        public T Add<T>(T control, int topGap = 0, int bottomGap = 8) where T : Control
        {
            control.Margin = new Padding(0, Theme.S(topGap), 0, Theme.S(bottomGap));
            Controls.Add(control);
            Controls.SetChildIndex(_tail, Controls.Count - 1);
            FitChild(control);
            return control;
        }

        public Label AddSection(string text, bool first = false)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                Font = Theme.Font(12f, FontStyle.Bold),
                ForeColor = Theme.Text,
                BackColor = BackColor,
                UseMnemonic = false
            };
            label.Tag = FixedWidthTag;
            return Add(label, first ? 0 : 18, 6);
        }

        public Label AddCaption(string text)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                Font = Theme.Normal,
                ForeColor = Theme.Text,
                BackColor = BackColor,
                UseMnemonic = false,
                Tag = FixedWidthTag
            };
            return Add(label, 6, 4);
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            FitChildren();
        }

        public void FitChildren()
        {
            SuspendLayout();
            try
            {
                foreach (Control c in Controls) FitChild(c);
            }
            finally
            {
                ResumeLayout(false);
            }
            PerformLayout();
        }

        private void FitChild(Control c)
        {
            if (c.Tag is string tag && tag == FixedWidthTag) return;
            int w = AvailableWidth;
            if (c.Width != w) c.Width = w;
        }
    }

    internal sealed class MainInlineRow : Control
    {
        private readonly Control _fill;
        private readonly List<Control> _fixed = new List<Control>();

        public MainInlineRow(Control fill, params Control[] trailing)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            _fill = fill;
            if (fill != null) Controls.Add(fill);
            foreach (var c in trailing)
            {
                if (c == null) continue;
                _fixed.Add(c);
                Controls.Add(c);
            }
            int h = fill?.Height ?? 0;
            foreach (var c in _fixed) h = Math.Max(h, c.Height);
            Height = Math.Max(h, Theme.S(40));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int right = Width;
            for (int i = _fixed.Count - 1; i >= 0; i--)
            {
                var c = _fixed[i];
                if (!c.Visible) continue;
                c.Location = new Point(right - c.Width, (Height - c.Height) / 2);
                right = c.Left - Theme.S(8);
            }
            if (_fill != null) _fill.Bounds = new Rectangle(0, (Height - _fill.Height) / 2, Math.Max(Theme.S(40), right), _fill.Height);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) PerformLayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(MainPaint.ParentBack(this));
        }
    }
}
