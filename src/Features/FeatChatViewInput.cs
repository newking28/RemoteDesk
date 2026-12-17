using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed partial class FeatChatView
    {
        private enum ScrollMode
        {
            None,
            Ease,
            Kinetic
        }

        private const int LongPressMs = 550;
        private const int ToastMs = 1700;
        private const int SampleCapacity = 8;
        private const double EaseTauMs = 70.0;
        private const double FrictionTauMs = 325.0;
        private const double MinFlingVelocity = 0.15;
        private const double StopVelocity = 0.02;

        private readonly Timer _animTimer = new Timer { Interval = 15 };
        private readonly Timer _longPressTimer = new Timer { Interval = LongPressMs };
        private readonly Timer _toastTimer = new Timer { Interval = ToastMs };
        private readonly long[] _sampleTime = new long[SampleCapacity];
        private readonly int[] _sampleY = new int[SampleCapacity];
        private int _sampleCount;
        private int _sampleNext;
        private ContextMenuStrip _menu;
        private ToolStripMenuItem _copyItem;
        private ToolStripMenuItem _copyLinkItem;
        private ToolStripMenuItem _openLinkItem;
        private ToolStripMenuItem _copyAllItem;
        private ToolStripMenuItem _bottomItem;
        private ToolStripSeparator _menuSeparator;
        private Entry _menuEntry;
        private double _offset;
        private double _target;
        private double _velocity;
        private ScrollMode _mode;
        private long _lastTick;
        private bool _stickBottom = true;
        private int _unseen;
        private string _pillText = "";
        private int _pillTextWidth;
        private bool _pointerDown;
        private bool _dragging;
        private bool _longPressFired;
        private bool _buttonPressed;
        private Point _downPoint;
        private double _downOffset;
        private Entry _pressEntry;
        private bool _thumbDrag;
        private int _thumbGrab;
        private bool _thumbHot;
        private string _toastText;
        private int _toastWidth;
        private Rectangle _pillRect;
        private Rectangle _jumpRect;

        public bool IsAtBottom => _stickBottom;

        public int UnseenCount => _unseen;

        private int MaxScroll => Math.Max(0, _contentHeight - ClientSize.Height);

        private void InitInteraction()
        {
            _animTimer.Tick += OnAnimationTick;
            _longPressTimer.Tick += OnLongPress;
            _toastTimer.Tick += OnToastExpired;
            _menu = Theme.CreateMenu();
            _copyItem = Theme.AddItem(_menu.Items, "Sao chép tin nhắn", Glyphs.Copy, CopyMenuEntry, "Nhấn đúp");
            _copyLinkItem = Theme.AddItem(_menu.Items, "Sao chép liên kết", Glyphs.Link, CopyMenuLink);
            _openLinkItem = Theme.AddItem(_menu.Items, "Mở liên kết trong trình duyệt", Glyphs.OpenWindow, OpenMenuLink);
            _menuSeparator = new ToolStripSeparator();
            _menu.Items.Add(_menuSeparator);
            _copyAllItem = Theme.AddItem(_menu.Items, "Sao chép toàn bộ cuộc trò chuyện", Glyphs.SelectAll, CopyAll);
            _bottomItem = Theme.AddItem(_menu.Items, "Cuộn xuống tin nhắn mới nhất", Glyphs.Down, () => ScrollToBottom(true));
            _menu.Closed += OnMenuClosed;
        }

        private void DisposeInteraction()
        {
            _animTimer.Stop();
            _longPressTimer.Stop();
            _toastTimer.Stop();
            _animTimer.Dispose();
            _longPressTimer.Dispose();
            _toastTimer.Dispose();
            if (_menu != null)
            {
                _menu.Closed -= OnMenuClosed;
                _menu.Dispose();
                _menu = null;
            }
        }

        public void ScrollToBottom(bool animate)
        {
            _stickBottom = true;
            SetUnseen(0);
            ScrollTo(MaxScroll, animate);
        }

        public void ScrollToTop(bool animate)
        {
            UserScrollTo(0, animate);
        }

        public void ScrollPage(int direction)
        {
            double basis = _mode == ScrollMode.Ease ? _target : _offset;
            double page = Math.Max(Theme.S(40), ClientSize.Height - Theme.S(60));
            UserScrollTo(basis + Math.Sign(direction) * page, true);
        }

        public void ShowToast(string text)
        {
            if (IsDisposed) return;
            _toastText = string.IsNullOrEmpty(text) ? null : text;
            _toastWidth = _toastText == null ? 0 : TextRenderer.MeasureText(_toastText, _pillFont, MaxSize, NaturalFlags).Width;
            _toastTimer.Stop();
            if (_toastText != null) _toastTimer.Start();
            Invalidate();
        }

        private double ClampOffset(double value)
        {
            double max = MaxScroll;
            if (double.IsNaN(value) || value < 0) return 0;
            return value > max ? max : value;
        }

        private void UserScrollTo(double target, bool animate)
        {
            target = ClampOffset(target);
            _stickBottom = target >= MaxScroll - Theme.S(4);
            if (_stickBottom) SetUnseen(0);
            ScrollTo(target, animate);
        }

        private void ScrollTo(double target, bool animate)
        {
            target = ClampOffset(target);
            _velocity = 0;
            if (!animate || !IsHandleCreated || !Visible || Math.Abs(target - _offset) < 0.5)
            {
                StopAnimation();
                _target = target;
                SetOffset(target);
                return;
            }
            _target = target;
            _mode = ScrollMode.Ease;
            StartAnimation();
        }

        private void SetOffset(double value)
        {
            int before = (int)Math.Round(_offset);
            _offset = ClampOffset(value);
            if ((int)Math.Round(_offset) != before) Invalidate();
        }

        private void StartAnimation()
        {
            _lastTick = Clock.NowMs;
            if (!_animTimer.Enabled) _animTimer.Start();
        }

        private void StopAnimation()
        {
            _mode = ScrollMode.None;
            _velocity = 0;
            _animTimer.Stop();
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            long now = Clock.NowMs;
            double dt = Math.Max(1, Math.Min(50, now - _lastTick));
            _lastTick = now;
            if (_mode == ScrollMode.Ease)
            {
                if (_stickBottom) _target = MaxScroll;
                double target = ClampOffset(_target);
                double next = _offset + (target - _offset) * (1.0 - Math.Exp(-dt / EaseTauMs));
                if (Math.Abs(target - next) < 0.5)
                {
                    next = target;
                    _mode = ScrollMode.None;
                }
                SetOffset(next);
            }
            else if (_mode == ScrollMode.Kinetic)
            {
                double next = _offset + _velocity * dt;
                _velocity *= Math.Exp(-dt / FrictionTauMs);
                double clamped = ClampOffset(next);
                if (Math.Abs(clamped - next) > 0.01 || Math.Abs(_velocity) < StopVelocity)
                {
                    _mode = ScrollMode.None;
                    _velocity = 0;
                }
                SetOffset(clamped);
                _stickBottom = _offset >= MaxScroll - Theme.S(4);
                if (_stickBottom) SetUnseen(0);
            }
            if (_mode == ScrollMode.None)
            {
                _animTimer.Stop();
                _target = _offset;
            }
        }

        private void SetUnseen(int count)
        {
            int value = Math.Max(0, count);
            if (value == _unseen) return;
            _unseen = value;
            _pillText = value == 0 ? "" : "↓  " + value + " tin nhắn mới";
            _pillTextWidth = value == 0 ? 0 : TextRenderer.MeasureText(_pillText, _pillFont, MaxSize, NaturalFlags).Width;
            Invalidate();
        }

        private void CancelPointer()
        {
            _pointerDown = false;
            _dragging = false;
            _thumbDrag = false;
            _buttonPressed = false;
            _longPressTimer.Stop();
            _pressEntry = null;
            if (Capture) Capture = false;
        }

        private bool GetThumb(out Rectangle thumb)
        {
            thumb = Rectangle.Empty;
            int max = MaxScroll;
            int height = ClientSize.Height;
            if (max <= 0 || height < Theme.S(40) || _contentHeight <= 0) return false;
            int width = _thumbHot || _thumbDrag ? Theme.S(8) : Theme.S(5);
            int margin = Theme.S(3);
            int avail = height - 2 * margin;
            int thumbH = (int)Math.Min(avail, Math.Max(Theme.S(36), (long)avail * height / _contentHeight));
            int y = margin + (int)Math.Round((avail - thumbH) * (_offset / max));
            thumb = new Rectangle(ClientSize.Width - margin - width, y, width, thumbH);
            return true;
        }

        private bool InScrollbarZone(Point p)
        {
            return MaxScroll > 0 && p.X >= ClientSize.Width - Theme.S(16);
        }

        private void PaintOverlay(Graphics g)
        {
            _pillRect = Rectangle.Empty;
            _jumpRect = Rectangle.Empty;
            int width = ClientSize.Width;
            int height = ClientSize.Height;
            if (GetThumb(out Rectangle thumb))
            {
                var path = _thumbShape.Get(thumb.Width, thumb.Height, thumb.Width / 2f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(thumb.X, thumb.Y);
                g.FillPath(_thumbHot || _thumbDrag ? _thumbHotBrush : _thumbBrush, path);
                g.ResetTransform();
                g.SmoothingMode = SmoothingMode.None;
            }
            if (_unseen > 0 && !_stickBottom)
            {
                int pillH = Theme.S(34);
                int pillW = Math.Min(width - Theme.S(24), _pillTextWidth + Theme.S(36));
                if (pillW > Theme.S(40))
                {
                    _pillRect = new Rectangle((width - pillW) / 2, height - pillH - Theme.S(12), pillW, pillH);
                    var path = _pillShape.Get(pillW, pillH, pillH / 2f);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TranslateTransform(_pillRect.X, _pillRect.Y);
                    g.FillPath(_accentBrush, path);
                    g.ResetTransform();
                    g.SmoothingMode = SmoothingMode.None;
                    TextRenderer.DrawText(g, _pillText, _pillFont, _pillRect, Color.White, CenterLineFlags);
                }
            }
            else if (!_stickBottom && MaxScroll - _offset > height / 2.0)
            {
                int d = Theme.S(40);
                _jumpRect = new Rectangle(width - d - Theme.S(22), height - d - Theme.S(14), d, d);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(_surfaceBrush, _jumpRect);
                g.DrawEllipse(_linePen, _jumpRect);
                g.SmoothingMode = SmoothingMode.None;
                if (Glyphs.Available) TextRenderer.DrawText(g, Glyphs.Down, Theme.GlyphFont(11f), _jumpRect, Theme.Text, GlyphFlags);
                else TextRenderer.DrawText(g, "↓", _pillFont, _jumpRect, Theme.Text, GlyphFlags);
            }
            if (_toastText != null)
            {
                int toastH = Theme.S(34);
                int toastW = Math.Min(width - Theme.S(24), _toastWidth + Theme.S(32));
                if (toastW > Theme.S(40))
                {
                    int bottom = _pillRect.IsEmpty ? height - Theme.S(16) : _pillRect.Top - Theme.S(8);
                    var rect = new Rectangle((width - toastW) / 2, bottom - toastH, toastW, toastH);
                    var path = _toastShape.Get(toastW, toastH, Theme.S(8f));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TranslateTransform(rect.X, rect.Y);
                    g.FillPath(_toastBrush, path);
                    g.ResetTransform();
                    g.SmoothingMode = SmoothingMode.None;
                    TextRenderer.DrawText(g, _toastText, _pillFont, rect, Color.White, CenterLineFlags);
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FeatUi.DisableTabletGestures(Handle, true);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (_entries.Count > 0 && ClientSize.Width != _layoutWidth)
            {
                CaptureAnchor(out Entry anchor, out int delta);
                Relayout();
                if (_stickBottom) _offset = MaxScroll;
                else if (anchor != null) _offset = ClampOffset(anchor.Top + Math.Min(delta, Math.Max(0, anchor.Height - 1)));
                else _offset = ClampOffset(_offset);
            }
            else
            {
                _offset = _stickBottom ? MaxScroll : ClampOffset(_offset);
            }
            if (_mode != ScrollMode.Ease) _target = _offset;
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                CancelPointer();
                StopAnimation();
                if (_stickBottom) _offset = MaxScroll;
                _target = _offset;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            if (MaxScroll <= 0 || _pointerDown || _thumbDrag) return;
            int lines = SystemInformation.MouseWheelScrollLines;
            double step = lines <= 0 ? Math.Max(Theme.S(40), ClientSize.Height - Theme.S(60)) : Math.Max(1, lines) * _lineHeight * 1.3;
            double basis = _mode == ScrollMode.Ease ? _target : _offset;
            UserScrollTo(basis - e.Delta / 120.0 * step, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            bool wasFlinging = _mode == ScrollMode.Kinetic;
            StopAnimation();
            _target = _offset;
            if (_pillRect.Contains(e.Location) || _jumpRect.Contains(e.Location))
            {
                _buttonPressed = true;
                return;
            }
            if (InScrollbarZone(e.Location) && GetThumb(out Rectangle thumb))
            {
                if (e.Y >= thumb.Top && e.Y < thumb.Bottom)
                {
                    _thumbDrag = true;
                    _thumbGrab = e.Y - thumb.Top;
                    Capture = true;
                    Invalidate();
                }
                else
                {
                    ScrollPage(e.Y < thumb.Top ? -1 : 1);
                }
                return;
            }
            _pointerDown = true;
            _dragging = false;
            _longPressFired = false;
            _downPoint = e.Location;
            _downOffset = _offset;
            _pressEntry = wasFlinging ? null : HitTest(e.Location);
            _sampleCount = 0;
            _sampleNext = 0;
            AddSample(e.Y);
            _longPressTimer.Stop();
            if (_pressEntry != null) _longPressTimer.Start();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_thumbDrag)
            {
                DragThumb(e.Y);
                return;
            }
            if (_pointerDown)
            {
                int threshold = Theme.S(10);
                int dy = e.Y - _downPoint.Y;
                if (!_dragging && (Math.Abs(dy) > threshold || Math.Abs(e.X - _downPoint.X) > threshold))
                {
                    _dragging = true;
                    _longPressTimer.Stop();
                    _pressEntry = null;
                }
                if (_dragging)
                {
                    SetOffset(_downOffset - dy);
                    _stickBottom = _offset >= MaxScroll - Theme.S(4);
                    if (_stickBottom) SetUnseen(0);
                    AddSample(e.Y);
                }
                return;
            }
            bool hot = InScrollbarZone(e.Location);
            if (hot != _thumbHot)
            {
                _thumbHot = hot;
                Invalidate();
            }
            Cursor desired = _pillRect.Contains(e.Location) || _jumpRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            if (Cursor != desired) Cursor = desired;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                if (!_pointerDown && !_thumbDrag) ShowMenu(e.Location, HitTest(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (_thumbDrag)
            {
                _thumbDrag = false;
                if (Capture) Capture = false;
                _thumbHot = InScrollbarZone(e.Location);
                Invalidate();
                return;
            }
            if (_buttonPressed)
            {
                _buttonPressed = false;
                if (_pillRect.Contains(e.Location) || _jumpRect.Contains(e.Location)) ScrollToBottom(true);
                return;
            }
            if (!_pointerDown) return;
            _pointerDown = false;
            _longPressTimer.Stop();
            _pressEntry = null;
            if (!_dragging) return;
            _dragging = false;
            AddSample(e.Y);
            double velocity = ComputeVelocity();
            if (Math.Abs(velocity) >= MinFlingVelocity && MaxScroll > 0)
            {
                _velocity = -velocity;
                _mode = ScrollMode.Kinetic;
                StartAnimation();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            if (_thumbDrag)
            {
                _thumbDrag = false;
                Invalidate();
            }
            if (_pointerDown && _dragging)
            {
                _pointerDown = false;
                _dragging = false;
                _longPressTimer.Stop();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_thumbHot && !_thumbDrag)
            {
                _thumbHot = false;
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || _dragging || _longPressFired) return;
            if (_pillRect.Contains(e.Location) || _jumpRect.Contains(e.Location) || InScrollbarZone(e.Location)) return;
            var target = HitTest(e.Location);
            if (target != null) CopyEntry(target);
        }

        private void DragThumb(int mouseY)
        {
            if (!GetThumb(out Rectangle thumb)) return;
            int margin = Theme.S(3);
            int travel = ClientSize.Height - 2 * margin - thumb.Height;
            if (travel <= 0) return;
            double ratio = (mouseY - _thumbGrab - margin) / (double)travel;
            SetOffset(Math.Max(0, Math.Min(1, ratio)) * MaxScroll);
            _target = _offset;
            _stickBottom = _offset >= MaxScroll - Theme.S(4);
            if (_stickBottom) SetUnseen(0);
        }

        private void AddSample(int y)
        {
            _sampleTime[_sampleNext] = Clock.NowMs;
            _sampleY[_sampleNext] = y;
            _sampleNext = (_sampleNext + 1) % SampleCapacity;
            if (_sampleCount < SampleCapacity) _sampleCount++;
        }

        private double ComputeVelocity()
        {
            if (_sampleCount < 2) return 0;
            int newest = (_sampleNext - 1 + SampleCapacity) % SampleCapacity;
            long newestTime = _sampleTime[newest];
            if (Clock.NowMs - newestTime > 80) return 0;
            int oldest = newest;
            for (int i = 1; i < _sampleCount; i++)
            {
                int index = (newest - i + SampleCapacity) % SampleCapacity;
                if (newestTime - _sampleTime[index] > 120) break;
                oldest = index;
            }
            long dt = newestTime - _sampleTime[oldest];
            if (dt < 8) return 0;
            double velocity = (_sampleY[newest] - _sampleY[oldest]) / (double)dt;
            return Math.Max(-8.0, Math.Min(8.0, velocity));
        }

        private void OnLongPress(object sender, EventArgs e)
        {
            _longPressTimer.Stop();
            if (!_pointerDown || _dragging || IsDisposed) return;
            var target = _pressEntry;
            _longPressFired = true;
            _pointerDown = false;
            _pressEntry = null;
            if (Capture) Capture = false;
            ShowMenu(_downPoint, target);
        }

        private void OnToastExpired(object sender, EventArgs e)
        {
            _toastTimer.Stop();
            _toastText = null;
            Invalidate();
        }

        private void ShowMenu(Point location, Entry target)
        {
            if (_menu == null || IsDisposed) return;
            _menuEntry = target;
            bool hasEntry = target != null;
            bool hasLink = hasEntry && target.Url != null;
            _copyItem.Visible = hasEntry;
            _copyLinkItem.Visible = hasLink;
            _openLinkItem.Visible = hasLink;
            _menuSeparator.Visible = hasEntry;
            _copyAllItem.Enabled = HasContent;
            _bottomItem.Visible = !_stickBottom;
            _highlight = target;
            Invalidate();
            try
            {
                _menu.Show(this, location);
            }
            catch (Exception ex)
            {
                _highlight = null;
                Log.Warn("Không hiển thị được menu trò chuyện: " + ex.Message);
            }
        }

        private void OnMenuClosed(object sender, ToolStripDropDownClosedEventArgs e)
        {
            if (_highlight == null) return;
            _highlight = null;
            Invalidate();
        }

        private void CopyMenuEntry()
        {
            if (_menuEntry != null) CopyEntry(_menuEntry);
        }

        private void CopyMenuLink()
        {
            string url = _menuEntry?.Url;
            if (string.IsNullOrEmpty(url)) return;
            ShowToast(FeatUi.CopyText(url) ? "Đã sao chép liên kết" : "Không sao chép được, clipboard đang bận");
        }

        private void OpenMenuLink()
        {
            string url = _menuEntry?.Url;
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }))
                {
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được liên kết: " + ex.Message);
                ShowToast("Không mở được liên kết");
            }
        }

        private void CopyEntry(Entry entry)
        {
            if (entry == null) return;
            ShowToast(FeatUi.CopyText(entry.Text) ? "Đã sao chép tin nhắn" : "Không sao chép được, clipboard đang bận");
        }

        public void CopyAll()
        {
            if (!HasContent)
            {
                ShowToast("Chưa có nội dung để sao chép");
                return;
            }
            ShowToast(FeatUi.CopyText(ExportText()) ? "Đã sao chép toàn bộ cuộc trò chuyện" : "Không sao chép được, clipboard đang bận");
        }
    }
}
