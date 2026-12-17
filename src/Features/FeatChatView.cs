using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed partial class FeatChatView : Control
    {
        private const int MaxEntries = 1500;
        private const int TrimBatch = 150;
        private const int MaxStoredChars = 1000000;
        private const long MaxTotalChars = 4000000;
        private const int MaxDisplayChars = 12000;
        private const int MaxUrlScanChars = 100000;
        private static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(3);
        private static readonly Size MaxSize = new Size(int.MaxValue, int.MaxValue);
        private static readonly Regex UrlPattern = new Regex(@"(?:https?:/{2}|www\.)[^\s<>""'`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly CultureInfo ViCulture = CreateCulture();

        private const TextFormatFlags WrapFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.ExpandTabs;
        private const TextFormatFlags NaturalFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.ExpandTabs;
        private const TextFormatFlags CenterWrapFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.ExpandTabs;
        private const TextFormatFlags LineFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private const TextFormatFlags CenterLineFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private const TextFormatFlags GlyphFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private const TextFormatFlags TimeFlags = TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private enum EntryKind
        {
            Message,
            System,
            Date
        }

        private sealed class Entry
        {
            public EntryKind Kind;
            public string Sender = "";
            public string Text = "";
            public string Display = "";
            public DateTime Time;
            public string TimeText = "";
            public bool Mine;
            public bool GroupStart;
            public string Url;
            public int Top;
            public int Height;
            public int Gap;
            public int HeaderHeight;
            public int BoxWidth;
            public int BoxHeight;
            public int Wrap = -1;
            public Size Natural = new Size(-1, -1);
            public Size TextSize;
            public bool InlineTime;
            public GraphicsPath Path;
            public int PathWidth;
            public int PathHeight;
            public string DateLabel;
            public DateTime DateLabelToday;
            public int DateLabelWidth;
        }

        private sealed class Shape : IDisposable
        {
            private GraphicsPath _path;
            private int _width = -1;
            private int _height = -1;
            private float _radius = -1f;

            public GraphicsPath Get(int width, int height, float radius)
            {
                if (_path != null && width == _width && height == _height && Math.Abs(radius - _radius) < 0.01f) return _path;
                _path?.Dispose();
                _path = BuildPath(width, height, radius, radius, radius, radius);
                _width = width;
                _height = height;
                _radius = radius;
                return _path;
            }

            public void Dispose()
            {
                _path?.Dispose();
                _path = null;
            }
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private long _storedChars;
        private readonly Font _textFont = Theme.Font(10.5f);
        private readonly Font _senderFont = Theme.Font(8.5f, FontStyle.Bold);
        private readonly Font _timeFont = Theme.Font(8f);
        private readonly Font _systemFont = Theme.Font(9f);
        private readonly Font _dateFont = Theme.Font(8.5f, FontStyle.Bold);
        private readonly Font _pillFont = Theme.Font(9f, FontStyle.Bold);
        private readonly Font _emptyTitleFont = Theme.Font(12f, FontStyle.Bold);
        private readonly Font _emptyFont = Theme.Font(9.5f);
        private readonly SolidBrush _mineBrush = new SolidBrush(Theme.Accent);
        private readonly SolidBrush _theirsBrush = new SolidBrush(Color.FromArgb(235, 238, 243));
        private readonly SolidBrush _systemBrush = new SolidBrush(Color.FromArgb(240, 242, 245));
        private readonly SolidBrush _highlightBrush = new SolidBrush(Color.FromArgb(46, 0, 0, 0));
        private readonly SolidBrush _thumbBrush = new SolidBrush(Color.FromArgb(105, 96, 103, 112));
        private readonly SolidBrush _thumbHotBrush = new SolidBrush(Color.FromArgb(170, 96, 103, 112));
        private readonly SolidBrush _accentBrush = new SolidBrush(Theme.Accent);
        private readonly SolidBrush _surfaceBrush = new SolidBrush(Theme.Surface);
        private readonly SolidBrush _toastBrush = new SolidBrush(Color.FromArgb(235, 32, 34, 40));
        private readonly SolidBrush _emptyBadgeBrush = new SolidBrush(Color.FromArgb(28, Theme.Accent));
        private readonly Pen _linePen = new Pen(Theme.Border);
        private readonly Color _mineText = Color.White;
        private readonly Color _mineTime = Color.FromArgb(206, 228, 248);
        private readonly Shape _thumbShape = new Shape();
        private readonly Shape _pillShape = new Shape();
        private readonly Shape _toastShape = new Shape();
        private readonly int _side;
        private readonly int _padH;
        private readonly int _padV;
        private readonly int _radius;
        private readonly int _tailRadius;
        private readonly int _lineHeight;
        private readonly int _systemLineHeight;
        private readonly int _timeW;
        private readonly int _timeH;
        private readonly int _timeGap;
        private readonly int _senderH;
        private readonly int _sysPadH;
        private readonly int _sysPadV;
        private readonly int _bottomPad;
        private readonly int _minBubble;
        private int _contentHeight;
        private int _layoutWidth = -1;
        private DateTime _lastDay = DateTime.MinValue;
        private Entry _highlight;
        private string _emptyTitle = "Chưa có tin nhắn nào";
        private string _emptySubtitle = "Hãy gửi lời chào tới máy kia hoặc chọn một câu trả lời nhanh bên dưới.";
        private Size _emptySubSize;
        private int _emptyMeasuredWidth = -1;

        public FeatChatView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            _side = Theme.S(14);
            _padH = Theme.S(12);
            _padV = Theme.S(8);
            _radius = Theme.S(16);
            _tailRadius = Theme.S(5);
            _timeGap = Theme.S(10);
            _sysPadH = Theme.S(12);
            _sysPadV = Theme.S(5);
            _bottomPad = Theme.S(14);
            _minBubble = Theme.S(52);
            _lineHeight = Math.Max(1, TextRenderer.MeasureText("Ag", _textFont, MaxSize, NaturalFlags).Height);
            _systemLineHeight = Math.Max(1, TextRenderer.MeasureText("Ag", _systemFont, MaxSize, NaturalFlags).Height);
            var time = TextRenderer.MeasureText("88:88", _timeFont, MaxSize, NaturalFlags);
            _timeW = time.Width + Theme.S(1);
            _timeH = time.Height;
            _senderH = TextRenderer.MeasureText("Ag", _senderFont, MaxSize, NaturalFlags).Height + Theme.S(3);
            InitInteraction();
        }

        public int Count => _entries.Count;

        public bool HasContent
        {
            get
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Kind != EntryKind.Date) return true;
                }
                return false;
            }
        }

        public string EmptyTitle
        {
            get => _emptyTitle;
            set
            {
                _emptyTitle = value ?? "";
                Invalidate();
            }
        }

        public string EmptySubtitle
        {
            get => _emptySubtitle;
            set
            {
                _emptySubtitle = value ?? "";
                _emptyMeasuredWidth = -1;
                Invalidate();
            }
        }

        public void AddMessage(string sender, string text, DateTime time, bool mine)
        {
            string name = (sender ?? "").Trim();
            if (name.Length == 0) name = mine ? "Bạn" : "Máy kia";
            var entry = new Entry
            {
                Kind = EntryKind.Message,
                Sender = name,
                Mine = mine,
                Time = time,
                TimeText = time.ToString("HH:mm", CultureInfo.InvariantCulture)
            };
            entry.Text = Store(text);
            entry.Display = MakeDisplay(entry.Text);
            entry.Url = FindUrl(entry.Text);
            AddDateIfNeeded(time);
            Entry last = _entries.Count > 0 ? _entries[_entries.Count - 1] : null;
            entry.GroupStart = !(last != null
                && last.Kind == EntryKind.Message
                && last.Mine == mine
                && string.Equals(last.Sender, name, StringComparison.Ordinal)
                && time - last.Time < GroupWindow
                && last.Time - time < GroupWindow);
            Append(entry, mine, !mine);
        }

        public void AddSystem(string text, DateTime time)
        {
            string value = Store(text).Trim();
            if (value.Length == 0) return;
            var entry = new Entry
            {
                Kind = EntryKind.System,
                Time = time,
                TimeText = time.ToString("HH:mm", CultureInfo.InvariantCulture),
                Text = value,
                Display = MakeDisplay(value)
            };
            entry.Url = FindUrl(entry.Text);
            AddDateIfNeeded(time);
            Append(entry, false, false);
        }

        public void ClearAll()
        {
            CancelPointer();
            StopAnimation();
            for (int i = 0; i < _entries.Count; i++) ReleasePath(_entries[i]);
            _entries.Clear();
            _storedChars = 0;
            _highlight = null;
            _lastDay = DateTime.MinValue;
            _contentHeight = 0;
            _offset = 0;
            _stickBottom = true;
            SetUnseen(0);
            Invalidate();
        }

        public string ExportText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                switch (e.Kind)
                {
                    case EntryKind.Date:
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append("———— ").Append(FormatDay(e.Time)).AppendLine(" ————");
                        break;
                    case EntryKind.System:
                        sb.Append('[').Append(e.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("] * ").AppendLine(Indent(e.Text));
                        break;
                    default:
                        sb.Append('[').Append(e.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("] ").Append(e.Sender).Append(": ").AppendLine(Indent(e.Text));
                        break;
                }
            }
            return sb.ToString().TrimEnd();
        }

        private void AddDateIfNeeded(DateTime time)
        {
            DateTime day = time.Date;
            if (day == _lastDay) return;
            _lastDay = day;
            _entries.Add(new Entry { Kind = EntryKind.Date, Time = day });
            LayoutTail(_entries.Count - 1);
        }

        private void Append(Entry entry, bool forceBottom, bool countUnseen)
        {
            bool wasEmpty = _entries.Count == 0 || !HasContent;
            bool userScrolling = _pointerDown || _thumbDrag;
            bool follow = forceBottom || (_stickBottom && !userScrolling);
            _entries.Add(entry);
            _storedChars += CharCost(entry);
            LayoutTail(_entries.Count - 1);
            if (_entries.Count > MaxEntries || _storedChars > MaxTotalChars) TrimOldest();
            if (follow)
            {
                if (userScrolling) CancelPointer();
                _stickBottom = true;
                SetUnseen(0);
                ScrollTo(MaxScroll, !wasEmpty && IsHandleCreated && Visible);
            }
            else if (countUnseen)
            {
                SetUnseen(_unseen + 1);
            }
            Invalidate();
        }

        private void TrimOldest()
        {
            CaptureAnchor(out Entry anchor, out int anchorDelta);
            int remove = _entries.Count > MaxEntries ? Math.Min(TrimBatch, _entries.Count - 1) : 0;
            long chars = _storedChars;
            for (int i = 0; i < remove; i++) chars -= CharCost(_entries[i]);
            while (chars > MaxTotalChars && remove < _entries.Count - 1)
            {
                chars -= CharCost(_entries[remove]);
                remove++;
            }
            if (remove <= 0) return;
            for (int i = 0; i < remove; i++)
            {
                var e = _entries[i];
                if (ReferenceEquals(e, _highlight)) _highlight = null;
                if (ReferenceEquals(e, anchor)) anchor = null;
                if (ReferenceEquals(e, _pressEntry)) _pressEntry = null;
                ReleasePath(e);
            }
            _entries.RemoveRange(0, remove);
            _storedChars = Math.Max(0, chars);
            var first = _entries[0];
            if (first.Kind == EntryKind.Message && !first.GroupStart)
            {
                first.GroupStart = true;
                ReleasePath(first);
            }
            if (first.Kind != EntryKind.Date) _entries.Insert(0, new Entry { Kind = EntryKind.Date, Time = first.Time.Date });
            Relayout();
            if (anchor != null) _offset = ClampOffset(anchor.Top + anchorDelta);
            else _offset = ClampOffset(0);
            _target = _offset;
        }

        private void CaptureAnchor(out Entry anchor, out int delta)
        {
            anchor = null;
            delta = 0;
            if (_entries.Count == 0) return;
            int y = (int)Math.Round(_offset);
            anchor = _entries[FindEntryAt(y)];
            delta = Math.Max(0, y - anchor.Top);
        }

        private void Relayout()
        {
            GetLimits(out int bubbleMax, out int systemMax);
            int y = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                Measure(e, bubbleMax, systemMax);
                Place(e, i == 0, ref y);
            }
            _contentHeight = _entries.Count == 0 ? 0 : y + _bottomPad;
            _layoutWidth = ClientSize.Width;
        }

        private void LayoutTail(int index)
        {
            if (_layoutWidth != ClientSize.Width)
            {
                Relayout();
                return;
            }
            GetLimits(out int bubbleMax, out int systemMax);
            var e = _entries[index];
            Measure(e, bubbleMax, systemMax);
            int y = 0;
            if (index > 0)
            {
                var prev = _entries[index - 1];
                y = prev.Top + prev.Height;
            }
            Place(e, index == 0, ref y);
            _contentHeight = y + _bottomPad;
        }

        private void GetLimits(out int bubbleMax, out int systemMax)
        {
            int width = Math.Max(Theme.S(220), ClientSize.Width);
            int avail = width - 2 * _side;
            bubbleMax = Math.Min(avail, Math.Max(Theme.S(150), Math.Min(Theme.S(560), avail * 4 / 5)));
            systemMax = Math.Min(avail, Math.Max(Theme.S(150), Math.Min(Theme.S(520), avail - Theme.S(16))));
        }

        private void Measure(Entry e, int bubbleMax, int systemMax)
        {
            if (e.Kind == EntryKind.Date)
            {
                e.BoxHeight = _dateFont.Height + Theme.S(6);
                e.BoxWidth = 0;
                return;
            }
            bool system = e.Kind == EntryKind.System;
            Font font = system ? _systemFont : _textFont;
            int pad = system ? _sysPadH : _padH;
            int wrap = Math.Max(Theme.S(40), (system ? systemMax : bubbleMax) - 2 * pad);
            if (e.Wrap == wrap) return;
            e.Wrap = wrap;
            if (e.Natural.Width < 0) e.Natural = TextRenderer.MeasureText(e.Display, font, MaxSize, NaturalFlags);
            Size size = e.Natural.Width <= wrap ? e.Natural : TextRenderer.MeasureText(e.Display, font, new Size(wrap, int.MaxValue), system ? CenterWrapFlags : WrapFlags);
            int lineH = system ? _systemLineHeight : _lineHeight;
            size = new Size(Math.Min(wrap, Math.Max(1, size.Width)), Math.Max(lineH, size.Height));
            e.TextSize = size;
            if (system)
            {
                e.InlineTime = false;
                e.BoxWidth = size.Width + 2 * _sysPadH;
                e.BoxHeight = size.Height + 2 * _sysPadV;
                return;
            }
            bool single = size.Height <= lineH + lineH / 3;
            e.InlineTime = single && size.Width + _timeGap + _timeW <= wrap;
            if (e.InlineTime)
            {
                e.BoxWidth = 2 * _padH + size.Width + _timeGap + _timeW;
                e.BoxHeight = 2 * _padV + lineH;
            }
            else
            {
                e.BoxWidth = 2 * _padH + Math.Max(size.Width, _timeW);
                e.BoxHeight = 2 * _padV + size.Height + Theme.S(2) + _timeH;
            }
            e.BoxWidth = Math.Max(e.BoxWidth, _minBubble);
        }

        private void Place(Entry e, bool first, ref int y)
        {
            switch (e.Kind)
            {
                case EntryKind.Message:
                    e.HeaderHeight = !e.Mine && e.GroupStart ? _senderH : 0;
                    e.Gap = first ? Theme.S(10) : e.GroupStart ? Theme.S(12) : Theme.S(3);
                    break;
                case EntryKind.System:
                    e.HeaderHeight = 0;
                    e.Gap = first ? Theme.S(10) : Theme.S(12);
                    break;
                default:
                    e.HeaderHeight = 0;
                    e.Gap = first ? Theme.S(8) : Theme.S(18);
                    break;
            }
            e.Top = y;
            e.Height = e.Gap + e.HeaderHeight + e.BoxHeight;
            y += e.Height;
        }

        private int FindEntryAt(int y)
        {
            int lo = 0;
            int hi = _entries.Count - 1;
            int found = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (_entries[mid].Top <= y)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return found;
        }

        private Rectangle GetBoxRect(Entry e, int y)
        {
            int top = y + e.Gap + e.HeaderHeight;
            switch (e.Kind)
            {
                case EntryKind.Message:
                    int x = e.Mine ? ClientSize.Width - _side - e.BoxWidth : _side;
                    return new Rectangle(x, top, e.BoxWidth, e.BoxHeight);
                case EntryKind.System:
                    return new Rectangle((ClientSize.Width - e.BoxWidth) / 2, top, e.BoxWidth, e.BoxHeight);
                default:
                    return new Rectangle(_side, top, Math.Max(0, ClientSize.Width - 2 * _side), e.BoxHeight);
            }
        }

        private Entry HitTest(Point p)
        {
            if (_entries.Count == 0) return null;
            int scroll = (int)Math.Round(_offset);
            int y = p.Y + scroll;
            var e = _entries[FindEntryAt(y)];
            if (e.Kind == EntryKind.Date) return null;
            if (y < e.Top || y >= e.Top + e.Height) return null;
            var box = GetBoxRect(e, e.Top - scroll);
            box.Inflate(Theme.S(2), Theme.S(2));
            return box.Contains(p) ? e : null;
        }

        protected override void OnPaint(PaintEventArgs pe)
        {
            var g = pe.Graphics;
            g.Clear(BackColor);
            if (!HasContent)
            {
                PaintEmpty(g);
                PaintOverlay(g);
                return;
            }
            if (_layoutWidth != ClientSize.Width) Relayout();
            int scroll = (int)Math.Round(_offset);
            int clipTop = pe.ClipRectangle.Top + scroll;
            int clipBottom = pe.ClipRectangle.Bottom + scroll;
            DateTime today = DateTime.Today;
            for (int i = FindEntryAt(clipTop); i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Top >= clipBottom) break;
                int y = e.Top - scroll;
                switch (e.Kind)
                {
                    case EntryKind.Message:
                        PaintMessage(g, e, y);
                        break;
                    case EntryKind.System:
                        PaintSystem(g, e, y);
                        break;
                    default:
                        PaintDate(g, e, y, today);
                        break;
                }
            }
            PaintOverlay(g);
        }

        private void PaintMessage(Graphics g, Entry e, int y)
        {
            Rectangle box = GetBoxRect(e, y);
            if (e.HeaderHeight > 0)
            {
                var header = new Rectangle(box.X + Theme.S(6), y + e.Gap, Math.Max(10, ClientSize.Width - box.X - _side - Theme.S(6)), _senderH);
                TextRenderer.DrawText(g, e.Sender, _senderFont, header, Theme.TextMuted, LineFlags);
            }
            EnsurePath(e, box.Width, box.Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.X, box.Y);
            g.FillPath(e.Mine ? _mineBrush : _theirsBrush, e.Path);
            if (ReferenceEquals(e, _highlight)) g.FillPath(_highlightBrush, e.Path);
            g.ResetTransform();
            g.SmoothingMode = SmoothingMode.None;
            var textRect = new Rectangle(box.X + _padH, box.Y + _padV, e.Wrap, e.TextSize.Height + Theme.S(2));
            TextRenderer.DrawText(g, e.Display, _textFont, textRect, e.Mine ? _mineText : Theme.Text, WrapFlags);
            int timeY = e.InlineTime ? box.Y + _padV + _lineHeight - _timeH : box.Bottom - _padV - _timeH;
            var timeRect = new Rectangle(box.Right - _padH - _timeW, timeY, _timeW, _timeH);
            TextRenderer.DrawText(g, e.TimeText, _timeFont, timeRect, e.Mine ? _mineTime : Theme.TextMuted, TimeFlags);
        }

        private void PaintSystem(Graphics g, Entry e, int y)
        {
            Rectangle box = GetBoxRect(e, y);
            EnsurePath(e, box.Width, box.Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(box.X, box.Y);
            g.FillPath(_systemBrush, e.Path);
            if (ReferenceEquals(e, _highlight)) g.FillPath(_highlightBrush, e.Path);
            g.ResetTransform();
            g.SmoothingMode = SmoothingMode.None;
            int center = box.X + box.Width / 2;
            var textRect = new Rectangle(center - e.Wrap / 2, box.Y + _sysPadV, e.Wrap, e.TextSize.Height + Theme.S(2));
            TextRenderer.DrawText(g, e.Display, _systemFont, textRect, Theme.TextMuted, CenterWrapFlags);
        }

        private void PaintDate(Graphics g, Entry e, int y, DateTime today)
        {
            EnsureDateLabel(e, today);
            int top = y + e.Gap;
            int mid = top + e.BoxHeight / 2;
            int width = ClientSize.Width;
            int labelW = e.DateLabelWidth + Theme.S(8);
            var label = new Rectangle((width - labelW) / 2, top, labelW, e.BoxHeight);
            TextRenderer.DrawText(g, e.DateLabel, _dateFont, label, Theme.TextMuted, CenterLineFlags);
            int gap = Theme.S(10);
            int left = _side + Theme.S(8);
            int right = width - _side - Theme.S(8);
            if (label.Left - gap > left) g.DrawLine(_linePen, left, mid, label.Left - gap, mid);
            if (label.Right + gap < right) g.DrawLine(_linePen, label.Right + gap, mid, right, mid);
        }

        private void EnsureDateLabel(Entry e, DateTime today)
        {
            if (e.DateLabel != null && e.DateLabelToday == today) return;
            e.DateLabelToday = today;
            DateTime day = e.Time.Date;
            if (day == today) e.DateLabel = "Hôm nay";
            else if (day == today.AddDays(-1)) e.DateLabel = "Hôm qua";
            else e.DateLabel = FormatDay(day);
            e.DateLabelWidth = TextRenderer.MeasureText(e.DateLabel, _dateFont, MaxSize, NaturalFlags).Width;
        }

        private void PaintEmpty(Graphics g)
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;
            if (width < Theme.S(60) || height < Theme.S(60)) return;
            int textWidth = Math.Max(10, width - Theme.S(64));
            if (_emptyMeasuredWidth != textWidth)
            {
                _emptySubSize = string.IsNullOrEmpty(_emptySubtitle) ? Size.Empty : TextRenderer.MeasureText(_emptySubtitle, _emptyFont, new Size(textWidth, int.MaxValue), CenterWrapFlags);
                _emptyMeasuredWidth = textWidth;
            }
            int badge = Theme.S(64);
            int titleH = _emptyTitleFont.Height;
            int total = badge + Theme.S(14) + titleH + Theme.S(6) + _emptySubSize.Height;
            int top = Math.Max(Theme.S(12), (height - total) / 2 - Theme.S(10));
            var circle = new Rectangle((width - badge) / 2, top, badge, badge);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(_emptyBadgeBrush, circle);
            g.SmoothingMode = SmoothingMode.None;
            if (Glyphs.Available) TextRenderer.DrawText(g, Glyphs.Chat, Theme.GlyphFont(22f), circle, Theme.Accent, GlyphFlags);
            int y = circle.Bottom + Theme.S(14);
            TextRenderer.DrawText(g, _emptyTitle, _emptyTitleFont, new Rectangle(Theme.S(16), y, Math.Max(10, width - Theme.S(32)), titleH), Theme.Text, CenterLineFlags);
            y += titleH + Theme.S(6);
            if (_emptySubSize.Height > 0)
            {
                TextRenderer.DrawText(g, _emptySubtitle, _emptyFont, new Rectangle((width - textWidth) / 2, y, textWidth, _emptySubSize.Height + Theme.S(2)), Theme.TextMuted, CenterWrapFlags);
            }
        }

        private void EnsurePath(Entry e, int width, int height)
        {
            if (e.Path != null && e.PathWidth == width && e.PathHeight == height) return;
            e.Path?.Dispose();
            float tl, tr, br, bl;
            if (e.Kind == EntryKind.System)
            {
                float r = Math.Min(Theme.S(12f), height / 2f);
                tl = tr = br = bl = r;
            }
            else
            {
                tl = tr = br = bl = _radius;
                if (e.GroupStart)
                {
                    if (e.Mine) tr = _tailRadius;
                    else tl = _tailRadius;
                }
            }
            e.Path = BuildPath(width, height, tl, tr, br, bl);
            e.PathWidth = width;
            e.PathHeight = height;
        }

        private static void ReleasePath(Entry e)
        {
            if (e.Path == null) return;
            e.Path.Dispose();
            e.Path = null;
        }

        private static GraphicsPath BuildPath(float width, float height, float tl, float tr, float br, float bl)
        {
            var p = new GraphicsPath();
            float w = Math.Max(1f, width);
            float h = Math.Max(1f, height);
            float limit = Math.Min(w, h) / 2f;
            tl = Math.Min(tl, limit);
            tr = Math.Min(tr, limit);
            br = Math.Min(br, limit);
            bl = Math.Min(bl, limit);
            if (tl >= 1f) p.AddArc(0f, 0f, tl * 2f, tl * 2f, 180f, 90f);
            else p.AddLine(0f, 0f, 0.01f, 0f);
            if (tr >= 1f) p.AddArc(w - tr * 2f, 0f, tr * 2f, tr * 2f, 270f, 90f);
            else p.AddLine(w - 0.01f, 0f, w, 0f);
            if (br >= 1f) p.AddArc(w - br * 2f, h - br * 2f, br * 2f, br * 2f, 0f, 90f);
            else p.AddLine(w, h - 0.01f, w, h);
            if (bl >= 1f) p.AddArc(0f, h - bl * 2f, bl * 2f, bl * 2f, 90f, 90f);
            else p.AddLine(0.01f, h, 0f, h);
            p.CloseFigure();
            return p;
        }

        private static long CharCost(Entry entry)
        {
            if (entry == null) return 0;
            return (entry.Text?.Length ?? 0) + (ReferenceEquals(entry.Display, entry.Text) ? 0 : entry.Display?.Length ?? 0);
        }

        private static string Store(string text)
        {
            string value = text ?? "";
            if (value.Length > MaxStoredChars) value = value.Substring(0, MaxStoredChars);
            return value;
        }

        private static string MakeDisplay(string text)
        {
            string value = text ?? "";
            if (value.Length > MaxDisplayChars)
            {
                value = value.Substring(0, MaxDisplayChars) + "…\n[Tin nhắn quá dài, phần còn lại được ẩn. Dùng \"Sao chép tin nhắn\" để lấy toàn bộ nội dung.]";
            }
            if (value.IndexOf('\0') >= 0) value = value.Replace('\0', ' ');
            value = StripBidiControls(value);
            value = value.TrimEnd('\r', '\n', ' ', '\t');
            return value.Length == 0 ? " " : value;
        }

        private static string StripBidiControls(string value)
        {
            int i = 0;
            while (i < value.Length && !IsBidiControl(value[i])) i++;
            if (i == value.Length) return value;
            var sb = new System.Text.StringBuilder(value.Length);
            sb.Append(value, 0, i);
            for (; i < value.Length; i++)
            {
                if (!IsBidiControl(value[i])) sb.Append(value[i]);
            }
            return sb.ToString();
        }

        private static bool IsBidiControl(char c) => (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069') || c == '\u200E' || c == '\u200F' || c == '\u061C';

        private static string FindUrl(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                var match = UrlPattern.Match(text.Length > MaxUrlScanChars ? text.Substring(0, MaxUrlScanChars) : text);
                if (!match.Success) return null;
                string url = TrimUrl(match.Value);
                if (url.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) url = Uri.UriSchemeHttp + Uri.SchemeDelimiter + url;
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return null;
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
                return uri.AbsoluteUri;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string TrimUrl(string url)
        {
            string value = url;
            while (value.Length > 0)
            {
                char last = value[value.Length - 1];
                if (last == '.' || last == ',' || last == ';' || last == ':' || last == '!' || last == '?' || last == ']' || last == '}' || last == '>')
                {
                    value = value.Substring(0, value.Length - 1);
                    continue;
                }
                if (last == ')' && CountChar(value, '(') < CountChar(value, ')'))
                {
                    value = value.Substring(0, value.Length - 1);
                    continue;
                }
                break;
            }
            return value;
        }

        private static int CountChar(string value, char c)
        {
            int n = 0;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == c) n++;
            }
            return n;
        }

        private static string Indent(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine + "    ");
        }

        private static CultureInfo CreateCulture()
        {
            try { return CultureInfo.GetCultureInfo("vi-VN"); }
            catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
        }

        private static string FormatDay(DateTime day)
        {
            try
            {
                string text = day.ToString("dddd, dd/MM/yyyy", ViCulture);
                return text.Length > 0 ? char.ToUpper(text[0], ViCulture) + text.Substring(1) : text;
            }
            catch (Exception)
            {
                return day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeInteraction();
                for (int i = 0; i < _entries.Count; i++) ReleasePath(_entries[i]);
                _entries.Clear();
                _mineBrush.Dispose();
                _theirsBrush.Dispose();
                _systemBrush.Dispose();
                _highlightBrush.Dispose();
                _thumbBrush.Dispose();
                _thumbHotBrush.Dispose();
                _accentBrush.Dispose();
                _surfaceBrush.Dispose();
                _toastBrush.Dispose();
                _emptyBadgeBrush.Dispose();
                _linePen.Dispose();
                _thumbShape.Dispose();
                _pillShape.Dispose();
                _toastShape.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
