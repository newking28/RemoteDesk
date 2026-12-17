using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal sealed class MainListAction
    {
        public string Id = "";
        public string Text = "";
        public string Glyph;
        public FlatKind Kind = FlatKind.Secondary;
        public bool Enabled = true;
    }

    internal sealed class MainListItem
    {
        public string Key = "";
        public string Title = "";
        public string Subtitle = "";
        public string Detail = "";
        public string Glyph;
        public string AvatarText;
        public Color AvatarColor = Theme.Accent;
        public Color? Presence;
        public bool IsHeader;
        public bool Dimmed;
        public object Tag;
        public readonly List<MainListAction> Actions = new List<MainListAction>();

        public MainListItem AddAction(string id, string text, string glyph, FlatKind kind, bool enabled = true)
        {
            Actions.Add(new MainListAction { Id = id, Text = text ?? "", Glyph = glyph, Kind = kind, Enabled = enabled });
            return this;
        }
    }

    internal sealed class MainCardList : Control
    {
        private readonly List<MainListItem> _items = new List<MainListItem>();
        private readonly List<int> _tops = new List<int>();
        private readonly List<Rectangle> _actionRects = new List<Rectangle>();
        private readonly WinTimer _animation;
        private readonly WinTimer _longPress;
        private int _contentHeight;
        private float _scroll;
        private float _scrollTarget;
        private float _velocity;
        private bool _inertia;
        private long _lastAnimMs;
        private int _hoverIndex = -1;
        private int _hoverAction = -1;
        private int _selectedIndex = -1;
        private int _pressIndex = -1;
        private int _pressAction = -1;
        private Point _pressPoint;
        private bool _pressActive;
        private bool _dragging;
        private bool _longPressFired;
        private float _dragStartScroll;
        private float _lastMoveY;
        private long _lastMoveMs;
        private long _lastClickMs;
        private int _lastClickIndex = -1;
        private bool _thumbDragging;
        private float _thumbGrabOffset;
        private bool _touchActive;
        private uint _touchPointerId;
        private bool _pressIsTouch;

        public MainCardList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            BackColor = Theme.Back;
            Font = Theme.Font(11f, FontStyle.Bold);
            _animation = new WinTimer { Interval = 15 };
            _animation.Tick += (s, e) => AnimationTick();
            _longPress = new WinTimer { Interval = 560 };
            _longPress.Tick += (s, e) => LongPressTick();
        }

        public event Action<MainListItem> ItemActivated;
        public event Action<MainListItem, string> ActionClicked;
        public event Action<MainListItem, Point> ItemContextRequested;
        public event Action SelectionChanged;

        public string EmptyText { get; set; } = "";
        public string EmptyGlyph { get; set; }

        public int RowHeight => Theme.S(64);
        public int HeaderHeight => Theme.S(34);
        public int RowGap => Theme.S(8);
        private int PadTop => Theme.S(2);
        private int PadBottom => Theme.S(10);
        private int ScrollbarReserve => Theme.S(10);

        public IReadOnlyList<MainListItem> Items => _items;

        public MainListItem SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

        private float MaxScroll => Math.Max(0, _contentHeight - ClientSize.Height);

        public void SetItems(IEnumerable<MainListItem> items)
        {
            string selectedKey = SelectedItem?.Key;
            string pressedKey = _pressActive && _pressIndex >= 0 && _pressIndex < _items.Count ? _items[_pressIndex].Key : null;
            int pressedActionCount = pressedKey != null ? _items[_pressIndex].Actions.Count : 0;
            string lastClickKey = _lastClickIndex >= 0 && _lastClickIndex < _items.Count ? _items[_lastClickIndex].Key : null;
            _items.Clear();
            if (items != null) _items.AddRange(items);
            int newSelected = -1;
            if (!string.IsNullOrEmpty(selectedKey))
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!_items[i].IsHeader && _items[i].Key == selectedKey)
                    {
                        newSelected = i;
                        break;
                    }
                }
            }
            bool selectionChanged = (newSelected < 0) != (selectedKey == null);
            _selectedIndex = newSelected;
            _hoverIndex = -1;
            _hoverAction = -1;
            int remappedPress = -1;
            if (pressedKey != null)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!_items[i].IsHeader && _items[i].Key == pressedKey)
                    {
                        remappedPress = i;
                        break;
                    }
                }
            }
            if (remappedPress < 0)
            {
                _pressIndex = -1;
                _pressAction = -1;
                if (_pressActive) _longPress.Stop();
            }
            else
            {
                _pressIndex = remappedPress;
                if (_items[remappedPress].Actions.Count != pressedActionCount) _pressAction = -1;
            }
            _lastClickIndex = -1;
            if (!string.IsNullOrEmpty(lastClickKey))
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!_items[i].IsHeader && _items[i].Key == lastClickKey)
                    {
                        _lastClickIndex = i;
                        break;
                    }
                }
            }
            RecomputeLayout();
            ClampScroll();
            Invalidate();
            if (selectionChanged) SelectionChanged?.Invoke();
        }

        public void ScrollToTop()
        {
            _inertia = false;
            _scroll = 0;
            _scrollTarget = 0;
            Invalidate();
        }

        private void RecomputeLayout()
        {
            _tops.Clear();
            int y = PadTop;
            for (int i = 0; i < _items.Count; i++)
            {
                _tops.Add(y);
                y += (_items[i].IsHeader ? HeaderHeight : RowHeight) + (_items[i].IsHeader ? Theme.S(2) : RowGap);
            }
            _contentHeight = y + PadBottom;
        }

        private void ClampScroll()
        {
            float max = MaxScroll;
            if (_scroll > max) _scroll = max;
            if (_scroll < 0) _scroll = 0;
            if (_scrollTarget > max) _scrollTarget = max;
            if (_scrollTarget < 0) _scrollTarget = 0;
        }

        private Rectangle ItemBounds(int index)
        {
            var item = _items[index];
            int h = item.IsHeader ? HeaderHeight : RowHeight;
            int y = _tops[index] - (int)Math.Round(_scroll);
            return new Rectangle(Theme.S(2), y, Math.Max(10, ClientSize.Width - Theme.S(4) - ScrollbarReserve), h);
        }

        private int HitIndex(Point p)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var r = ItemBounds(i);
                if (r.Bottom < 0) continue;
                if (r.Top > ClientSize.Height) break;
                if (r.Contains(p)) return i;
            }
            return -1;
        }

        private bool CompactActions(MainListItem item, Rectangle row)
        {
            int full = 0;
            foreach (var a in item.Actions) full += FullActionWidth(a) + Theme.S(8);
            int minTitle = Theme.S(170);
            int avatar = Theme.S(64);
            return row.Width - full - avatar - minTitle < 0;
        }

        private int FullActionWidth(MainListAction a)
        {
            bool hasGlyph = !string.IsNullOrEmpty(a.Glyph) && Glyphs.Available;
            if (string.IsNullOrEmpty(a.Text)) return Theme.S(40);
            return MainPaint.TextWidth(a.Text, Theme.Normal) + (hasGlyph ? Theme.S(26) : 0) + Theme.S(28);
        }

        private void LayoutActions(MainListItem item, Rectangle row, List<Rectangle> output)
        {
            output.Clear();
            bool compact = CompactActions(item, row);
            int h = Theme.S(38);
            int right = row.Right - Theme.S(12);
            var widths = new int[item.Actions.Count];
            for (int i = 0; i < item.Actions.Count; i++)
            {
                var a = item.Actions[i];
                bool glyphOnly = (compact && !string.IsNullOrEmpty(a.Glyph) && Glyphs.Available) || string.IsNullOrEmpty(a.Text);
                widths[i] = glyphOnly ? Theme.S(42) : FullActionWidth(a);
            }
            var rects = new Rectangle[item.Actions.Count];
            for (int i = item.Actions.Count - 1; i >= 0; i--)
            {
                rects[i] = new Rectangle(right - widths[i], row.Y + (row.Height - h) / 2, widths[i], h);
                right = rects[i].Left - Theme.S(8);
            }
            output.AddRange(rects);
        }

        private int HitAction(int index, Point p)
        {
            if (index < 0 || index >= _items.Count) return -1;
            var item = _items[index];
            if (item.IsHeader || item.Actions.Count == 0) return -1;
            LayoutActions(item, ItemBounds(index), _actionRects);
            for (int i = 0; i < _actionRects.Count; i++)
            {
                var r = _actionRects[i];
                r.Inflate(Theme.S(3), Theme.S(6));
                if (r.Contains(p)) return i;
            }
            return -1;
        }

        public void SelectIndex(int index, bool ensureVisible)
        {
            if (index < -1 || index >= _items.Count) return;
            if (index >= 0 && _items[index].IsHeader) return;
            if (index == _selectedIndex) return;
            _selectedIndex = index;
            if (ensureVisible && index >= 0) EnsureVisible(index);
            Invalidate();
            SelectionChanged?.Invoke();
        }

        private void EnsureVisible(int index)
        {
            int top = _tops[index];
            int bottom = top + (_items[index].IsHeader ? HeaderHeight : RowHeight);
            float target = _scrollTarget;
            if (top - Theme.S(4) < target) target = top - Theme.S(4);
            else if (bottom + Theme.S(4) > target + ClientSize.Height) target = bottom + Theme.S(4) - ClientSize.Height;
            _scrollTarget = Math.Max(0, Math.Min(MaxScroll, target));
            _inertia = false;
            StartAnimation();
        }

        private void StartAnimation()
        {
            _lastAnimMs = Clock.NowMs;
            if (!_animation.Enabled) _animation.Start();
        }

        private void AnimationTick()
        {
            long now = Clock.NowMs;
            float dt = Math.Max(1f, Math.Min(50f, now - _lastAnimMs));
            _lastAnimMs = now;
            bool active = false;
            float max = MaxScroll;
            if (_inertia)
            {
                _scroll += _velocity * dt;
                _velocity *= (float)Math.Pow(0.9962, dt);
                if (_scroll < 0)
                {
                    _scroll = 0;
                    _velocity = 0;
                }
                else if (_scroll > max)
                {
                    _scroll = max;
                    _velocity = 0;
                }
                _scrollTarget = _scroll;
                if (Math.Abs(_velocity) < 0.02f) _inertia = false;
                else active = true;
            }
            else if (Math.Abs(_scrollTarget - _scroll) > 0.5f)
            {
                float k = 1f - (float)Math.Pow(0.978, dt);
                _scroll += (_scrollTarget - _scroll) * k;
                active = true;
            }
            else
            {
                _scroll = _scrollTarget;
            }
            if (!active) _animation.Stop();
            Invalidate();
        }

        private Rectangle ThumbBounds()
        {
            int viewH = ClientSize.Height;
            if (_contentHeight <= viewH || viewH <= 0) return Rectangle.Empty;
            int thumbH = Math.Max(Theme.S(32), (int)((long)viewH * viewH / _contentHeight));
            float max = MaxScroll;
            int y = max <= 0 ? 0 : (int)((viewH - thumbH) * (_scroll / max));
            int w = Theme.S(_thumbDragging ? 8 : 6);
            return new Rectangle(ClientSize.Width - w - Theme.S(2), y, w, thumbH);
        }

        private void BeginPress(Point p, bool touch)
        {
            _inertia = false;
            _animation.Stop();
            _scrollTarget = _scroll;
            _pressActive = true;
            _pressIsTouch = touch;
            _pressPoint = p;
            _pressIndex = HitIndex(p);
            if (_pressIndex >= 0 && _items[_pressIndex].IsHeader) _pressIndex = -1;
            _pressAction = HitAction(_pressIndex, p);
            if (_pressAction >= 0 && !_items[_pressIndex].Actions[_pressAction].Enabled) _pressAction = -1;
            _dragging = false;
            _longPressFired = false;
            _dragStartScroll = _scroll;
            _lastMoveY = p.Y;
            _lastMoveMs = Clock.NowMs;
            _velocity = 0;
            if (touch && _pressIndex >= 0)
            {
                _longPress.Stop();
                _longPress.Start();
            }
            Invalidate();
        }

        private void MovePress(Point p)
        {
            if (!_pressActive) return;
            int slop = Theme.S(_pressIsTouch ? 10 : 6);
            float dy = p.Y - _pressPoint.Y;
            float dx = p.X - _pressPoint.X;
            if (!_dragging && (Math.Abs(dy) > slop || (_pressIsTouch && Math.Abs(dx) > slop * 2)))
            {
                _longPress.Stop();
                if (MaxScroll > 0 && Math.Abs(dy) > slop)
                {
                    _dragging = true;
                    _pressAction = -1;
                    _dragStartScroll = _scroll + (dy > 0 ? slop : -slop);
                }
                else if (_pressIsTouch)
                {
                    _pressIndex = -1;
                    _pressAction = -1;
                }
            }
            if (_dragging)
            {
                float target = _dragStartScroll - dy;
                _scroll = Math.Max(0, Math.Min(MaxScroll, target));
                _scrollTarget = _scroll;
                long now = Clock.NowMs;
                float dt = now - _lastMoveMs;
                if (dt > 0)
                {
                    float instant = (_lastMoveY - p.Y) / dt;
                    _velocity = _velocity * 0.3f + instant * 0.7f;
                    _lastMoveY = p.Y;
                    _lastMoveMs = now;
                }
                Invalidate();
            }
        }

        private void EndPress(Point p)
        {
            _longPress.Stop();
            if (!_pressActive) return;
            _pressActive = false;
            if (_dragging)
            {
                _dragging = false;
                if (Clock.NowMs - _lastMoveMs < 90 && Math.Abs(_velocity) > 0.08f)
                {
                    _velocity = Math.Max(-6f, Math.Min(6f, _velocity));
                    _inertia = true;
                    StartAnimation();
                }
                _pressIndex = -1;
                _pressAction = -1;
                Invalidate();
                return;
            }
            if (_longPressFired)
            {
                _pressIndex = -1;
                _pressAction = -1;
                Invalidate();
                return;
            }
            int index = HitIndex(p);
            int pressedIndex = _pressIndex;
            int pressedAction = _pressAction;
            _pressIndex = -1;
            _pressAction = -1;
            Invalidate();
            if (index < 0 || index != pressedIndex || _items[index].IsHeader) return;
            var item = _items[index];
            SelectIndex(index, false);
            int action = HitAction(index, p);
            if (pressedAction >= 0)
            {
                if (action == pressedAction && action < item.Actions.Count && item.Actions[action].Enabled)
                {
                    _lastClickMs = 0;
                    ActionClicked?.Invoke(item, item.Actions[action].Id);
                }
                return;
            }
            long now = Clock.NowMs;
            int window = Math.Max(500, SystemInformation.DoubleClickTime);
            if (_lastClickIndex == index && now - _lastClickMs <= window)
            {
                _lastClickMs = 0;
                _lastClickIndex = -1;
                ItemActivated?.Invoke(item);
            }
            else
            {
                _lastClickMs = now;
                _lastClickIndex = index;
            }
        }

        private void CancelPress()
        {
            _longPress.Stop();
            _pressActive = false;
            _dragging = false;
            _pressIndex = -1;
            _pressAction = -1;
            Invalidate();
        }

        private void LongPressTick()
        {
            _longPress.Stop();
            if (!_pressActive || _dragging || _pressIndex < 0 || _pressIndex >= _items.Count) return;
            _longPressFired = true;
            int index = _pressIndex;
            var item = _items[index];
            SelectIndex(index, false);
            Invalidate();
            ItemContextRequested?.Invoke(item, PointToScreen(_pressPoint));
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case MainNative.WmPointerDown:
                case MainNative.WmPointerUpdate:
                case MainNative.WmPointerUp:
                    if (HandlePointer(ref m)) return;
                    break;
                case MainNative.WmPointerCaptureChanged:
                    if (_touchActive)
                    {
                        _touchActive = false;
                        CancelPress();
                    }
                    break;
            }
            base.WndProc(ref m);
        }

        private bool HandlePointer(ref Message m)
        {
            MainNative.PointerFromMessage(ref m, out uint pointerId, out int flags, out Point screen);
            if (!MainNative.TryGetPointerType(pointerId, out int type)) return false;
            if (type != MainNative.PtTouch && type != MainNative.PtPen) return false;
            var p = PointToClient(screen);
            MainTouchState.MarkTouch();
            if (m.Msg == MainNative.WmPointerDown)
            {
                if (!_touchActive)
                {
                    _touchActive = true;
                    _touchPointerId = pointerId;
                    _hoverIndex = -1;
                    _hoverAction = -1;
                    BeginPress(p, true);
                }
            }
            else if (m.Msg == MainNative.WmPointerUpdate)
            {
                if (_touchActive && pointerId == _touchPointerId && (flags & MainNative.PointerFlagInContact) != 0) MovePress(p);
            }
            else if (_touchActive && pointerId == _touchPointerId)
            {
                _touchActive = false;
                if ((flags & MainNative.PointerFlagCanceled) != 0) CancelPress();
                else EndPress(p);
            }
            m.Result = IntPtr.Zero;
            return true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MainNative.DisableTabletGestures(Handle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            bool touchPromoted = MainNative.IsTouchPromotedMouse();
            if (touchPromoted) MainTouchState.MarkTouch();
            else if (CanFocus && !Focused) Focus();
            if (e.Button == MouseButtons.Left)
            {
                var thumb = ThumbBounds();
                if (!thumb.IsEmpty)
                {
                    var grab = thumb;
                    grab.Inflate(Theme.S(6), 0);
                    if (grab.Contains(e.Location))
                    {
                        _thumbDragging = true;
                        _thumbGrabOffset = e.Y - thumb.Y;
                        _inertia = false;
                        Capture = true;
                        Invalidate();
                        return;
                    }
                }
                BeginPress(e.Location, touchPromoted);
            }
            else if (e.Button == MouseButtons.Right)
            {
                int index = HitIndex(e.Location);
                if (index >= 0 && !_items[index].IsHeader) SelectIndex(index, false);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_thumbDragging)
            {
                var thumb = ThumbBounds();
                int travel = ClientSize.Height - thumb.Height;
                if (travel > 0)
                {
                    float ratio = (e.Y - _thumbGrabOffset) / travel;
                    _scroll = Math.Max(0, Math.Min(MaxScroll, ratio * MaxScroll));
                    _scrollTarget = _scroll;
                    Invalidate();
                }
                return;
            }
            if (_pressActive && (e.Button & MouseButtons.Left) != 0)
            {
                MovePress(e.Location);
                return;
            }
            int index = HitIndex(e.Location);
            int action = HitAction(index, e.Location);
            if (index != _hoverIndex || action != _hoverAction)
            {
                _hoverIndex = index;
                _hoverAction = action;
                Cursor = action >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_thumbDragging)
            {
                _thumbDragging = false;
                Capture = false;
                Invalidate();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                EndPress(e.Location);
            }
            else if (e.Button == MouseButtons.Right)
            {
                int index = HitIndex(e.Location);
                if (index >= 0 && !_items[index].IsHeader)
                {
                    SelectIndex(index, false);
                    ItemContextRequested?.Invoke(_items[index], PointToScreen(e.Location));
                }
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _thumbDragging)
            {
                _thumbDragging = false;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex == -1 && _hoverAction == -1) return;
            _hoverIndex = -1;
            _hoverAction = -1;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScroll <= 0) return;
            _inertia = false;
            float lines = SystemInformation.MouseWheelScrollLines > 0 ? Math.Min(6, SystemInformation.MouseWheelScrollLines) : 3;
            _scrollTarget = Math.Max(0, Math.Min(MaxScroll, _scrollTarget - e.Delta / 120f * lines * Theme.S(22)));
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            StartAnimation();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_items.Count == 0) return;
            switch (e.KeyCode)
            {
                case Keys.Down:
                    MoveSelection(1);
                    e.Handled = true;
                    break;
                case Keys.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    break;
                case Keys.Home:
                    MoveSelectionTo(0, 1);
                    e.Handled = true;
                    break;
                case Keys.End:
                    MoveSelectionTo(_items.Count - 1, -1);
                    e.Handled = true;
                    break;
                case Keys.Enter:
                    if (SelectedItem != null) ItemActivated?.Invoke(SelectedItem);
                    e.Handled = true;
                    break;
                case Keys.Apps:
                    if (SelectedItem != null)
                    {
                        var r = ItemBounds(_selectedIndex);
                        ItemContextRequested?.Invoke(SelectedItem, PointToScreen(new Point(r.X + Theme.S(60), r.Bottom - Theme.S(8))));
                    }
                    e.Handled = true;
                    break;
            }
        }

        private void MoveSelection(int step)
        {
            int start = _selectedIndex < 0 ? (step > 0 ? -1 : _items.Count) : _selectedIndex;
            MoveSelectionTo(start + step, step);
        }

        private void MoveSelectionTo(int index, int step)
        {
            while (index >= 0 && index < _items.Count && _items[index].IsHeader) index += step;
            if (index >= 0 && index < _items.Count) SelectIndex(index, true);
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_items.Count == 0)
            {
                PaintEmpty(g);
                return;
            }
            var clip = e.ClipRectangle;
            for (int i = 0; i < _items.Count; i++)
            {
                var r = ItemBounds(i);
                if (r.Bottom < clip.Top) continue;
                if (r.Top > clip.Bottom) break;
                if (_items[i].IsHeader) PaintHeader(g, _items[i], r);
                else PaintRow(g, i, r);
            }
            var thumb = ThumbBounds();
            if (!thumb.IsEmpty)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                MainPaint.FillRound(g, thumb, thumb.Width / 2f, Color.FromArgb(_thumbDragging ? 150 : 90, 60, 66, 78));
                g.SmoothingMode = SmoothingMode.None;
            }
        }

        private void PaintEmpty(Graphics g)
        {
            int y = Math.Max(Theme.S(8), ClientSize.Height / 2 - Theme.S(44));
            if (!string.IsNullOrEmpty(EmptyGlyph) && Glyphs.Available && ClientSize.Height > Theme.S(110))
            {
                MainPaint.Glyph(g, EmptyGlyph, 22f, new Rectangle(0, y, ClientSize.Width, Theme.S(40)), MainPaint.PresenceOffline);
                y += Theme.S(46);
            }
            var r = new Rectangle(Theme.S(24), y, Math.Max(10, ClientSize.Width - Theme.S(48)), Math.Max(10, ClientSize.Height - y));
            MainPaint.Text(g, EmptyText, Theme.Normal, r, Theme.TextMuted, MainPaint.WrapCenter);
        }

        private void PaintHeader(Graphics g, MainListItem item, Rectangle r)
        {
            var font = Theme.Font(9f, FontStyle.Bold);
            int top = r.Y + r.Height / 3;
            MainPaint.Text(g, item.Title, font, new Rectangle(r.X + Theme.S(8), top, r.Width - Theme.S(16), r.Bottom - top), Theme.TextMuted, MainPaint.LeftMiddle);
        }

        private void PaintRow(Graphics g, int index, Rectangle r)
        {
            var item = _items[index];
            bool selected = index == _selectedIndex;
            bool hover = index == _hoverIndex && _hoverAction < 0 && !_dragging;
            bool pressed = index == _pressIndex && _pressAction < 0 && _pressActive && !_dragging;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
            float radius = Theme.S(10f);
            Color fill = selected ? MainPaint.Blend(Theme.Surface, Theme.AccentLight, 0.85f) : Theme.Surface;
            if (pressed) fill = MainPaint.Blend(fill, Theme.Accent, 0.12f);
            else if (hover) fill = MainPaint.Blend(fill, Theme.Accent, 0.04f);
            MainPaint.FillRound(g, rf, radius, fill);
            MainPaint.StrokeRound(g, rf, radius, selected ? MainPaint.Blend(Theme.Accent, Color.White, 0.45f) : Theme.Border, 1f);
            if (selected && Focused && ShowFocusCues)
                MainPaint.StrokeRound(g, new RectangleF(r.X + 2f, r.Y + 2f, r.Width - 4f, r.Height - 4f), radius - 1f, Theme.Accent, 1f);
            int avatarSize = Theme.S(42);
            var avatar = new Rectangle(r.X + Theme.S(12), r.Y + (r.Height - avatarSize) / 2, avatarSize, avatarSize);
            var avatarColor = item.Dimmed ? MainPaint.Blend(item.AvatarColor, Color.White, 0.5f) : item.AvatarColor;
            using (var b = new SolidBrush(avatarColor)) g.FillEllipse(b, avatar);
            if (item.Presence.HasValue)
            {
                int d = Theme.S(14);
                var dot = new Rectangle(avatar.Right - d + Theme.S(2), avatar.Bottom - d + Theme.S(2), d, d);
                using (var ring = new SolidBrush(fill)) g.FillEllipse(ring, dot);
                dot.Inflate(-Theme.S(2), -Theme.S(2));
                using (var b = new SolidBrush(item.Presence.Value)) g.FillEllipse(b, dot);
            }
            g.SmoothingMode = SmoothingMode.None;
            if (!string.IsNullOrEmpty(item.Glyph) && Glyphs.Available) MainPaint.Glyph(g, item.Glyph, 13f, avatar, Color.White);
            else MainPaint.Text(g, item.AvatarText ?? MainPaint.Initials(item.Title), Theme.Font(11f, FontStyle.Bold), avatar, Color.White, MainPaint.CenterMiddle);
            LayoutActions(item, r, _actionRects);
            int textRight = _actionRects.Count > 0 ? _actionRects[0].Left - Theme.S(10) : r.Right - Theme.S(14);
            int textLeft = avatar.Right + Theme.S(14);
            int detailWidth = 0;
            if (!string.IsNullOrEmpty(item.Detail))
            {
                detailWidth = Math.Min(MainPaint.TextWidth(item.Detail, Theme.Small) + Theme.S(4), Math.Max(0, (textRight - textLeft) / 3));
                if (detailWidth > Theme.S(40))
                {
                    var dr = new Rectangle(textRight - detailWidth, r.Y, detailWidth, r.Height);
                    MainPaint.Text(g, item.Detail, Theme.Small, dr, item.Presence ?? Theme.TextMuted, MainPaint.RightMiddle);
                    textRight = dr.Left - Theme.S(8);
                }
            }
            int titleH = Theme.S(22);
            int subH = Theme.S(18);
            bool hasSub = !string.IsNullOrEmpty(item.Subtitle);
            int top = r.Y + (r.Height - titleH - (hasSub ? subH + Theme.S(2) : 0)) / 2;
            var titleColor = item.Dimmed ? Theme.TextMuted : Theme.Text;
            MainPaint.Text(g, item.Title, Font, new Rectangle(textLeft, top, Math.Max(10, textRight - textLeft), titleH), titleColor, MainPaint.LeftMiddle);
            if (hasSub) MainPaint.Text(g, item.Subtitle, Theme.Small, new Rectangle(textLeft, top + titleH + Theme.S(2), Math.Max(10, textRight - textLeft), subH), Theme.TextMuted, MainPaint.LeftMiddle);
            for (int i = 0; i < _actionRects.Count && i < item.Actions.Count; i++) PaintAction(g, item.Actions[i], _actionRects[i], index, i);
        }

        private void PaintAction(Graphics g, MainListAction action, Rectangle r, int itemIndex, int actionIndex)
        {
            bool hover = itemIndex == _hoverIndex && actionIndex == _hoverAction;
            bool pressed = itemIndex == _pressIndex && actionIndex == _pressAction && _pressActive && !_dragging;
            Color back;
            Color fore;
            Color border = Color.Empty;
            switch (action.Kind)
            {
                case FlatKind.Primary:
                    back = pressed ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
                    fore = Color.White;
                    break;
                case FlatKind.Danger:
                    back = pressed ? Color.FromArgb(250, 210, 210) : hover ? Color.FromArgb(252, 224, 224) : MainPaint.DangerLight;
                    fore = Theme.Danger;
                    break;
                case FlatKind.Success:
                    back = pressed ? Color.FromArgb(200, 236, 213) : hover ? Color.FromArgb(214, 241, 224) : MainPaint.SuccessLight;
                    fore = Color.FromArgb(21, 128, 61);
                    break;
                default:
                    back = pressed ? Color.FromArgb(226, 231, 238) : hover ? Color.FromArgb(240, 243, 247) : Theme.Surface;
                    fore = Theme.Text;
                    border = MainPaint.StrongBorder;
                    break;
            }
            if (!action.Enabled)
            {
                back = MainPaint.Blend(back, Color.White, 0.55f);
                fore = MainPaint.Blend(fore, Color.White, 0.5f);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
            MainPaint.FillRound(g, rf, Theme.S(8f), back);
            if (!border.IsEmpty) MainPaint.StrokeRound(g, rf, Theme.S(8f), border, 1f);
            g.SmoothingMode = SmoothingMode.None;
            bool hasGlyph = !string.IsNullOrEmpty(action.Glyph) && Glyphs.Available;
            bool glyphOnly = hasGlyph && (string.IsNullOrEmpty(action.Text) || r.Width <= Theme.S(44));
            if (glyphOnly)
            {
                MainPaint.Glyph(g, action.Glyph, 12f, r, fore);
                return;
            }
            int tw = MainPaint.TextWidth(action.Text, Theme.Normal);
            int total = tw + (hasGlyph ? Theme.S(26) : 0);
            int x = r.X + (r.Width - total) / 2;
            if (hasGlyph)
            {
                MainPaint.Glyph(g, action.Glyph, 11f, new Rectangle(x, r.Y, Theme.S(18), r.Height), fore);
                x += Theme.S(26);
            }
            MainPaint.Text(g, action.Text, Theme.Normal, new Rectangle(x, r.Y, tw + 2, r.Height), fore, MainPaint.LeftMiddle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animation.Dispose();
                _longPress.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
