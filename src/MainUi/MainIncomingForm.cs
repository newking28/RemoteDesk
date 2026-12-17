using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal sealed class MainIncomingForm : Form
    {
        private static int _openCount;

        private readonly IncomingRequest _request;
        private readonly int _seconds;
        private readonly long _deadlineMs;
        private readonly WinTimer _timer;
        private readonly FlatButton _allow;
        private readonly FlatButton _deny;
        private readonly Label _countdown;
        private readonly string _name;
        private readonly int _headerHeight;
        private readonly Rectangle _avatarRect;
        private Rectangle _barRect;
        private float _remainingFraction = 1f;
        private bool _answered;
        private bool _counted;

        public MainIncomingForm(IncomingRequest request, int seconds)
        {
            _request = request ?? new IncomingRequest();
            _seconds = Math.Max(5, seconds);
            _deadlineMs = Clock.NowMs + _seconds * 1000L;
            MainDialogs.Prepare(this, "Yêu cầu kết nối — RemoteDesk", false);
            ShowInTaskbar = true;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            _name = MainText.PersonName(_request.ViewerName);
            int width = Theme.S(520);
            int pad = Theme.S(26);
            int inner = width - pad * 2;
            _headerHeight = Theme.S(56);
            int y = _headerHeight + Theme.S(20);
            _avatarRect = new Rectangle(pad, y, Theme.S(54), Theme.S(54));
            int textLeft = _avatarRect.Right + Theme.S(16);
            var nameLabel = MainUiKit.Line(_name, Theme.Font(14f, FontStyle.Bold), Theme.Text, Theme.Surface);
            nameLabel.Bounds = new Rectangle(textLeft, y + Theme.S(2), width - pad - textLeft, Theme.S(30));
            string id = IdGen.NormalizeId(_request.ViewerId);
            var idLabel = MainUiKit.Line(id != null ? "ID " + IdGen.FormatId(id) : "Không rõ ID", Theme.Normal, Theme.TextMuted, Theme.Surface);
            idLabel.Bounds = new Rectangle(textLeft, y + Theme.S(32), width - pad - textLeft, Theme.S(22));
            Controls.Add(nameLabel);
            Controls.Add(idLabel);
            y = _avatarRect.Bottom + Theme.S(18);
            var message = new MainNote(BuildMessage(), Theme.Text, Theme.Medium) { BackColor = Theme.Surface };
            Controls.Add(message);
            message.Width = inner;
            message.Location = new Point(pad, y);
            y += message.Height + Theme.S(8);
            string address = (_request.RemoteAddress ?? "").Trim();
            if (address.Length > 0)
            {
                var addressNote = new MainNote("Địa chỉ kết nối: " + address, Theme.TextMuted, Theme.Small) { Glyph = Glyphs.Network };
                Controls.Add(addressNote);
                addressNote.Width = inner;
                addressNote.Location = new Point(pad, y);
                y += addressNote.Height + Theme.S(8);
            }
            string warning = WarningText(_request.Mode);
            if (warning.Length > 0)
            {
                var warningNote = new MainNote(warning, Color.FromArgb(146, 64, 14), Theme.Small) { Fill = MainPaint.WarningLight, Glyph = Glyphs.Shield };
                Controls.Add(warningNote);
                warningNote.Width = inner;
                warningNote.Location = new Point(pad, y + Theme.S(4));
                y += warningNote.Height + Theme.S(14);
            }
            y += Theme.S(6);
            _barRect = new Rectangle(pad, y, inner, Theme.S(6));
            y += Theme.S(12);
            _countdown = MainUiKit.Line("", Theme.Small, Theme.TextMuted, Theme.Surface);
            _countdown.Bounds = new Rectangle(pad, y, inner, Theme.S(22));
            Controls.Add(_countdown);
            y += Theme.S(22) + Theme.S(16);
            int gap = Theme.S(12);
            int buttonWidth = (inner - gap) / 2;
            _deny = MainUiKit.Button("Từ chối", Glyphs.Close, FlatKind.Secondary, 50);
            _deny.Bounds = new Rectangle(pad, y, buttonWidth, Theme.S(50));
            _allow = MainUiKit.Button("Cho phép", Glyphs.Accept, FlatKind.Success, 50);
            _allow.Font = Theme.Font(11f, FontStyle.Bold);
            _allow.Bounds = new Rectangle(pad + buttonWidth + gap, y, inner - buttonWidth - gap, Theme.S(50));
            _deny.Click += (s, e) => Answer(false);
            _allow.Click += (s, e) => Answer(true);
            Controls.Add(_deny);
            Controls.Add(_allow);
            y += Theme.S(50) + pad;
            ClientSize = new Size(width, y);
            _timer = new WinTimer { Interval = 200 };
            _timer.Tick += (s, e) => Tick();
            UpdateCountdown();
            PlaceOnScreen();
        }

        public event Action<bool> Answered;

        private string BuildMessage()
        {
            var parts = new List<string>();
            string id = IdGen.NormalizeId(_request.ViewerId);
            if (id != null) parts.Add("ID " + IdGen.FormatId(id));
            string via = MainText.Via(_request.Via);
            if (via.Length > 0) parts.Add("qua " + via);
            string who = parts.Count > 0 ? _name + " (" + string.Join(", ", parts) + ")" : _name;
            return who + " muốn " + MainText.ModeVerb(_request.Mode) + ".";
        }

        private static string WarningText(ConnectMode mode)
        {
            switch (mode)
            {
                case ConnectMode.Control:
                    return "Người này sẽ điều khiển được chuột và bàn phím của bạn. Chỉ cho phép nếu bạn biết và tin tưởng người này.";
                case ConnectMode.ViewOnly:
                    return "Người này sẽ nhìn thấy toàn bộ màn hình của bạn.";
                case ConnectMode.FileTransfer:
                    return "Người này sẽ xem, tải lên và tải về các tệp trên máy của bạn.";
                default:
                    return "";
            }
        }

        private void PlaceOnScreen()
        {
            Rectangle work;
            try { work = Screen.PrimaryScreen.WorkingArea; }
            catch { work = new Rectangle(0, 0, Theme.S(1280), Theme.S(720)); }
            int offset = Math.Min(6, _openCount) * Theme.S(28);
            int x = work.Left + (work.Width - Width) / 2 + offset;
            int y = work.Top + (work.Height - Height) / 2 + offset;
            Location = new Point(Math.Max(work.Left, Math.Min(x, work.Right - Width)), Math.Max(work.Top, Math.Min(y, work.Bottom - Height)));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!_counted)
            {
                _counted = true;
                _openCount++;
            }
            _timer.Start();
            try
            {
                MainNative.BringToForeground(Handle);
                MainNative.Flash(Handle);
                if (!MainForm.HeadlessMode) SystemSounds.Exclamation.Play();
            }
            catch (Exception ex)
            {
                Log.Warn("Không thể thu hút sự chú ý cho yêu cầu kết nối: " + ex.Message);
            }
        }

        private void Tick()
        {
            if (_answered) return;
            if (Clock.NowMs >= _deadlineMs)
            {
                Answer(false);
                return;
            }
            UpdateCountdown();
        }

        private void UpdateCountdown()
        {
            long remainingMs = Math.Max(0, _deadlineMs - Clock.NowMs);
            int seconds = (int)Math.Ceiling(remainingMs / 1000.0);
            string text = "Tự động từ chối sau " + seconds + " giây";
            if (_countdown.Text != text) _countdown.Text = text;
            _remainingFraction = Math.Max(0f, Math.Min(1f, remainingMs / (_seconds * 1000f)));
            Invalidate(new Rectangle(_barRect.X - 2, _barRect.Y - 2, _barRect.Width + 4, _barRect.Height + 4));
        }

        private void Answer(bool allowed)
        {
            if (_answered) return;
            _answered = true;
            _timer.Stop();
            try { Answered?.Invoke(allowed); }
            catch (Exception ex) { Log.Error("Lỗi xử lý trả lời yêu cầu kết nối", ex); }
            if (!IsDisposed) Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Answer(false);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (!_answered)
            {
                _answered = true;
                _timer.Stop();
                try { Answered?.Invoke(false); }
                catch (Exception ex) { Log.Error("Lỗi xử lý từ chối yêu cầu kết nối", ex); }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_counted)
            {
                _counted = false;
                _openCount = Math.Max(0, _openCount - 1);
            }
            base.OnFormClosed(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, ClientSize.Width, _headerHeight), Theme.Accent, Theme.AccentPressed, 0f)) g.FillRectangle(brush, 0, 0, ClientSize.Width, _headerHeight);
            int x = Theme.S(26);
            if (Glyphs.Available)
            {
                MainPaint.Glyph(g, Glyphs.People, 14f, new Rectangle(x, 0, Theme.S(26), _headerHeight), Color.White);
                x += Theme.S(38);
            }
            MainPaint.Text(g, "Có người muốn kết nối tới máy này", Theme.Font(12f, FontStyle.Bold), new Rectangle(x, 0, ClientSize.Width - x - Theme.S(20), _headerHeight), Color.White, MainPaint.LeftMiddle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(MainPaint.AvatarColor(_name))) g.FillEllipse(brush, _avatarRect);
            g.SmoothingMode = SmoothingMode.None;
            MainPaint.Text(g, MainPaint.Initials(_name), Theme.Font(15f, FontStyle.Bold), _avatarRect, Color.White, MainPaint.CenterMiddle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            MainPaint.FillRound(g, _barRect, _barRect.Height / 2f, MainPaint.SubtleFill);
            int fill = (int)Math.Round(_barRect.Width * _remainingFraction);
            if (fill > _barRect.Height)
            {
                var color = _remainingFraction > 0.34f ? Theme.Accent : Theme.Warning;
                MainPaint.FillRound(g, new Rectangle(_barRect.X, _barRect.Y, fill, _barRect.Height), _barRect.Height / 2f, color);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
