using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class MainHostPanel : Form
    {
        private sealed class Row
        {
            public HostSessionInfo Info;
            public FlatButton Chat;
            public FlatButton Toggle;
            public FlatButton Kick;
        }

        private readonly List<Row> _rows = new List<Row>();
        private readonly FlatButton _collapseButton;
        private readonly FlatButton _openButton;
        private Bitmap _icon;
        private bool _collapsed;
        private bool _userMoved;
        private bool _positioning;

        public MainHostPanel()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Surface;
            Font = Theme.Normal;
            Text = "RemoteDesk — Phiên đang kết nối";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _collapseButton = new FlatButton { Kind = FlatKind.Toolbar, Size = new Size(Theme.S(40), Theme.S(36)), GlyphSize = 12f };
            _openButton = new FlatButton { Kind = FlatKind.Toolbar, Size = new Size(Theme.S(40), Theme.S(36)), GlyphSize = 12f };
            if (Glyphs.Available)
            {
                _collapseButton.Glyph = Glyphs.Down;
                _openButton.Glyph = Glyphs.OpenWindow;
            }
            else
            {
                _collapseButton.Text = "–";
                _openButton.Text = "□";
            }
            _collapseButton.Click += (s, e) => SetCollapsed(!_collapsed);
            _openButton.Click += (s, e) => OpenMainRequested?.Invoke();
            Controls.Add(_collapseButton);
            Controls.Add(_openButton);
            ClientSize = new Size(Theme.S(396), HeaderHeight);
        }

        public event Action<HostSessionInfo> ChatRequested;
        public event Action<HostSessionInfo> ToggleControlRequested;
        public event Action<HostSessionInfo> DisconnectRequested;
        public event Action OpenMainRequested;

        private int HeaderHeight => Theme.S(48);
        private int RowHeight => Theme.S(116);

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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MainNative.ExcludeFromCapture(Handle);
            MainNative.RoundWindowCorners(Handle);
        }

        public void SetSessions(IList<HostSessionInfo> sessions, Func<int, int> unreadFor)
        {
            bool same = sessions.Count == _rows.Count;
            if (same)
            {
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (sessions[i].SessionId != _rows[i].Info.SessionId)
                    {
                        same = false;
                        break;
                    }
                }
            }
            SuspendLayout();
            if (!same)
            {
                foreach (var row in _rows)
                {
                    Controls.Remove(row.Chat);
                    Controls.Remove(row.Toggle);
                    Controls.Remove(row.Kick);
                    row.Chat.Dispose();
                    row.Toggle.Dispose();
                    row.Kick.Dispose();
                }
                _rows.Clear();
                foreach (var info in sessions) _rows.Add(CreateRow(info));
            }
            else
            {
                for (int i = 0; i < sessions.Count; i++) _rows[i].Info = sessions[i];
            }
            foreach (var row in _rows)
            {
                bool allowed = row.Info.ControlAllowed;
                row.Toggle.Text = allowed ? "Tạm dừng điều khiển" : "Cho phép điều khiển";
                row.Toggle.Glyph = Glyphs.Available ? (allowed ? Glyphs.Pause : Glyphs.Play) : null;
                row.Toggle.Kind = allowed ? FlatKind.Secondary : FlatKind.Success;
                int unread = unreadFor != null ? unreadFor(row.Info.SessionId) : 0;
                row.Chat.Badge = unread > 0 ? (unread > 99 ? "99+" : unread.ToString()) : null;
            }
            ResumeLayout(false);
            Relayout();
            Invalidate();
        }

        private Row CreateRow(HostSessionInfo info)
        {
            var row = new Row { Info = info };
            row.Chat = new FlatButton { Text = "Chat", Kind = FlatKind.Secondary, Glyph = Glyphs.Available ? Glyphs.Chat : null, GlyphSize = 11f, Height = Theme.S(40) };
            row.Toggle = new FlatButton { Kind = FlatKind.Secondary, GlyphSize = 11f, Height = Theme.S(40) };
            row.Kick = new FlatButton { Text = "Ngắt", Kind = FlatKind.Danger, Glyph = Glyphs.Available ? Glyphs.Close : null, GlyphSize = 10f, Height = Theme.S(40) };
            row.Chat.Click += (s, e) => ChatRequested?.Invoke(row.Info);
            row.Toggle.Click += (s, e) => ToggleControlRequested?.Invoke(row.Info);
            row.Kick.Click += (s, e) => DisconnectRequested?.Invoke(row.Info);
            Controls.Add(row.Chat);
            Controls.Add(row.Toggle);
            Controls.Add(row.Kick);
            return row;
        }

        private void SetCollapsed(bool collapsed)
        {
            if (_collapsed == collapsed) return;
            _collapsed = collapsed;
            if (Glyphs.Available) _collapseButton.Glyph = collapsed ? Glyphs.Up : Glyphs.Down;
            else _collapseButton.Text = collapsed ? "+" : "–";
            Relayout();
            Invalidate();
        }

        private void Relayout()
        {
            int width = ClientSize.Width;
            _openButton.Location = new Point(width - _openButton.Width - Theme.S(6), (HeaderHeight - _openButton.Height) / 2);
            _collapseButton.Location = new Point(_openButton.Left - _collapseButton.Width - Theme.S(2), (HeaderHeight - _collapseButton.Height) / 2);
            int pad = Theme.S(14);
            int gap = Theme.S(8);
            int y = HeaderHeight;
            foreach (var row in _rows)
            {
                bool visible = !_collapsed;
                bool control = row.Info.Mode == ConnectMode.Control;
                row.Chat.Visible = visible;
                row.Kick.Visible = visible;
                row.Toggle.Visible = visible && control;
                int top = y + Theme.S(64);
                int inner = width - pad * 2;
                int chatW = Theme.S(88);
                int kickW = Theme.S(82);
                row.Chat.Bounds = new Rectangle(pad, top, chatW, Theme.S(40));
                row.Kick.Bounds = new Rectangle(width - pad - kickW, top, kickW, Theme.S(40));
                if (control) row.Toggle.Bounds = new Rectangle(row.Chat.Right + gap, top, Math.Max(Theme.S(60), inner - chatW - kickW - gap * 2), Theme.S(40));
                y += RowHeight;
            }
            int height = _collapsed || _rows.Count == 0 ? HeaderHeight : HeaderHeight + _rows.Count * RowHeight + Theme.S(4);
            ResizeKeepingAnchor(new Size(width, height));
        }

        private void ResizeKeepingAnchor(Size size)
        {
            if (ClientSize == size && Visible) return;
            var work = SafeWorkingArea();
            _positioning = true;
            try
            {
                if (!_userMoved || !Visible)
                {
                    ClientSize = size;
                    Location = new Point(work.Right - Width - Theme.S(14), work.Bottom - Height - Theme.S(14));
                }
                else
                {
                    int bottom = Bottom;
                    ClientSize = size;
                    int top = Math.Max(work.Top, Math.Min(bottom - Height, work.Bottom - Height));
                    int left = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
                    Location = new Point(left, top);
                }
            }
            finally
            {
                _positioning = false;
            }
        }

        private Rectangle SafeWorkingArea()
        {
            try
            {
                if (_userMoved && Visible) return Screen.FromControl(this).WorkingArea;
                return Screen.PrimaryScreen.WorkingArea;
            }
            catch
            {
                return new Rectangle(0, 0, Theme.S(1280), Theme.S(720));
            }
        }

        public void ShowPanel()
        {
            if (IsDisposed) return;
            if (!Visible)
            {
                _userMoved = false;
                Relayout();
                _positioning = true;
                try { Show(); }
                finally { _positioning = false; }
            }
        }

        public void HidePanel()
        {
            if (!IsDisposed && Visible) Hide();
        }

        public void UpdateDurations()
        {
            if (!Visible) return;
            if (_collapsed) Invalidate(new Rectangle(0, 0, ClientSize.Width, HeaderHeight));
            else Invalidate(new Rectangle(0, HeaderHeight, ClientSize.Width, ClientSize.Height - HeaderHeight));
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (!_positioning && Visible) _userMoved = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < HeaderHeight && e.X < _collapseButton.Left)
            {
                MainNative.BeginWindowDrag(Handle);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Y < HeaderHeight) SetCollapsed(!_collapsed);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Surface);
            int width = ClientSize.Width;
            using (var header = new SolidBrush(Theme.DarkBar)) g.FillRectangle(header, 0, 0, width, HeaderHeight);
            if (_icon == null) _icon = AppIcon.Render(Theme.S(24));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_icon, Theme.S(12), (HeaderHeight - _icon.Height) / 2, _icon.Width, _icon.Height);
            string title = _rows.Count == 1 ? "1 phiên đang kết nối" : _rows.Count + " phiên đang kết nối";
            if (_collapsed && _rows.Count > 0) title += " · " + MainText.Elapsed(_rows[0].Info.StartedUtc);
            MainPaint.Text(g, title, Theme.Font(10.5f, FontStyle.Bold), new Rectangle(Theme.S(44), 0, Math.Max(10, _collapseButton.Left - Theme.S(50)), HeaderHeight), Theme.DarkText, MainPaint.LeftMiddle);
            if (_collapsed) return;
            int y = HeaderHeight;
            var nameFont = Theme.Font(11f, FontStyle.Bold);
            foreach (var row in _rows)
            {
                var info = row.Info;
                int pad = Theme.S(14);
                int avatar = Theme.S(40);
                var avatarRect = new Rectangle(pad, y + Theme.S(12), avatar, avatar);
                string name = MainText.PersonName(info.ViewerName);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(MainPaint.AvatarColor(name))) g.FillEllipse(b, avatarRect);
                bool paused = info.Mode == ConnectMode.Control && !info.ControlAllowed;
                int d = Theme.S(14);
                var dot = new Rectangle(avatarRect.Right - d + Theme.S(2), avatarRect.Bottom - d + Theme.S(2), d, d);
                using (var ring = new SolidBrush(Theme.Surface)) g.FillEllipse(ring, dot);
                dot.Inflate(-Theme.S(2), -Theme.S(2));
                using (var b = new SolidBrush(paused ? Theme.Warning : Theme.Success)) g.FillEllipse(b, dot);
                g.SmoothingMode = SmoothingMode.None;
                MainPaint.Text(g, MainPaint.Initials(name), Theme.Font(10.5f, FontStyle.Bold), avatarRect, Color.White, MainPaint.CenterMiddle);
                int tx = avatarRect.Right + Theme.S(12);
                string elapsed = MainText.Elapsed(info.StartedUtc);
                var elapsedFont = Theme.Font(10f, FontStyle.Bold);
                int ew = MainPaint.TextWidth(elapsed, elapsedFont) + Theme.S(4);
                MainPaint.Text(g, elapsed, elapsedFont, new Rectangle(width - pad - ew, y + Theme.S(12), ew, Theme.S(22)), Theme.Accent, MainPaint.RightMiddle);
                MainPaint.Text(g, name, nameFont, new Rectangle(tx, y + Theme.S(10), Math.Max(10, width - pad - ew - tx - Theme.S(6)), Theme.S(24)), Theme.Text, MainPaint.LeftMiddle);
                var parts = new List<string>();
                string id = IdGen.NormalizeId(info.ViewerId);
                if (id != null) parts.Add("ID " + IdGen.FormatId(id));
                parts.Add(paused ? "Đã tạm dừng điều khiển" : ModeText.Describe(info.Mode));
                string via = MainText.Via(info.Via);
                if (via.Length > 0) parts.Add("qua " + via);
                MainPaint.Text(g, string.Join(" · ", parts), Theme.Small, new Rectangle(tx, y + Theme.S(34), Math.Max(10, width - pad - tx), Theme.S(20)), paused ? Theme.Warning : Theme.TextMuted, MainPaint.LeftMiddle);
                y += RowHeight;
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, pad, y - 1, width - pad, y - 1);
            }
            using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, 0, 0, width - 1, ClientSize.Height - 1);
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
}
