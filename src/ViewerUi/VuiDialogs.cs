using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class VuiConfirm
    {
        public static bool Ask(IWin32Window owner, string title, string message, string okText, bool danger)
        {
            using (var form = Create(title, message, okText, danger))
            {
                form.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                return form.ShowDialog(owner) == DialogResult.OK;
            }
        }

        internal static Form Create(string title, string message, string okText, bool danger)
        {
            var form = new Form();
            Theme.ApplyForm(form);
            form.Text = title ?? "RemoteDesk";
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.KeyPreview = true;
            int pad = Theme.S(20);
            int width = Theme.S(440);
            var label = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                Text = message ?? "",
                Font = Theme.Medium,
                ForeColor = Theme.Text,
                Location = new Point(pad, pad)
            };
            form.Controls.Add(label);
            var preferred = label.GetPreferredSize(new Size(width, 0));
            int y = pad + preferred.Height + Theme.S(24);
            var ok = new FlatButton { Text = string.IsNullOrEmpty(okText) ? "Đồng ý" : okText, Kind = danger ? FlatKind.Danger : FlatKind.Primary, Size = Theme.S(150, 42) };
            var cancel = new FlatButton { Text = "Hủy", Kind = FlatKind.Secondary, Size = Theme.S(110, 42) };
            ok.Location = new Point(pad + width - ok.Width, y);
            cancel.Location = new Point(ok.Left - Theme.S(10) - cancel.Width, y);
            form.Controls.Add(ok);
            form.Controls.Add(cancel);
            form.ClientSize = new Size(width + pad * 2, y + ok.Height + Theme.S(18));
            ok.Click += (s, e) =>
            {
                form.DialogResult = DialogResult.OK;
                form.Close();
            };
            cancel.Click += (s, e) =>
            {
                form.DialogResult = DialogResult.Cancel;
                form.Close();
            };
            form.KeyDown += (s, e) =>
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
            return form;
        }
    }

    internal sealed class VuiActionPrompt
    {
        private VuiActionPrompt(byte action, bool ask, string title, string message, string okText, bool danger, string pending, string done, string failed = "Không thực hiện được")
        {
            Action = action;
            Ask = ask;
            Title = title;
            Message = message;
            OkText = okText;
            Danger = danger;
            Pending = pending;
            Done = done;
            Failed = failed;
        }

        public byte Action { get; }
        public bool Ask { get; }
        public string Title { get; }
        public string Message { get; }
        public string OkText { get; }
        public bool Danger { get; }
        public string Pending { get; }
        public string Done { get; }
        public string Failed { get; }

        public static VuiActionPrompt For(byte action, bool serviceMode)
        {
            switch (action)
            {
                case SystemActionMsg.Lock:
                    return new VuiActionPrompt(action, !serviceMode, "Khóa máy kia",
                        serviceMode ? null : "Máy kia chưa cài chế độ dịch vụ, nên RemoteDesk không điều khiển được màn hình khóa. Sau khi khóa, bạn không mở khóa được từ xa; người ở máy kia phải tự đăng nhập lại.",
                        "Vẫn khóa", true, "Đang khóa máy kia...", "Đã khóa máy kia", "Không khóa được máy kia");
                case SystemActionMsg.Logoff:
                    return new VuiActionPrompt(action, true, "Đăng xuất máy kia",
                        Compose("Người dùng trên máy kia sẽ bị đăng xuất. Các chương trình đang mở có thể mất dữ liệu chưa lưu.", serviceMode, "Kết nối sẽ mất cho đến khi có người đăng nhập lại và mở RemoteDesk."),
                        "Đăng xuất", true, "Đang gửi lệnh đăng xuất...", "Máy kia đang đăng xuất");
                case SystemActionMsg.Restart:
                    return new VuiActionPrompt(action, true, "Khởi động lại máy kia",
                        Compose("Máy kia sẽ khởi động lại và phiên điều khiển sẽ bị ngắt.", serviceMode, "Bạn chỉ kết nối lại được khi có người đăng nhập vào máy kia và RemoteDesk chạy lại (chỉ tự chạy nếu máy đó bật \"Khởi động cùng Windows\"), và mật khẩu tạm sẽ đổi."),
                        "Khởi động lại", true, "Đang gửi lệnh khởi động lại...", "Máy kia đang khởi động lại");
                case SystemActionMsg.Shutdown:
                    return new VuiActionPrompt(action, true, "Tắt máy kia",
                        Compose("Máy kia sẽ tắt và bạn không thể kết nối lại cho đến khi máy được bật lên.", serviceMode, "Khi máy bật lại, bạn cũng chỉ kết nối được sau khi có người đăng nhập và RemoteDesk chạy lại, và mật khẩu tạm sẽ đổi."),
                        "Tắt máy", true, "Đang gửi lệnh tắt máy...", "Máy kia đang tắt");
                case SystemActionMsg.Sleep:
                    return new VuiActionPrompt(action, true, "Cho máy kia ngủ",
                        Compose("Máy kia sẽ chuyển sang chế độ ngủ và phiên điều khiển sẽ bị ngắt.", serviceMode, "Bạn chỉ kết nối lại được khi có người đánh thức máy kia và đăng nhập (nếu Windows yêu cầu)."),
                        "Ngủ", false, "Đang gửi lệnh ngủ...", "Máy kia đang chuyển sang chế độ ngủ");
                default:
                    return null;
            }
        }

        private static string Compose(string message, bool serviceMode, string withoutService)
        {
            return serviceMode ? message + " Tiếp tục?" : message + " " + withoutService + " Tiếp tục?";
        }
    }

    internal sealed class VuiGestureHelpForm : Form
    {
        private sealed class Sheet : Control
        {
            private readonly List<KeyValuePair<string, string>> _rows = new List<KeyValuePair<string, string>>();
            private readonly HashSet<int> _headers = new HashSet<int>();
            private readonly HashSet<int> _highlighted = new HashSet<int>();

            public Sheet()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                BackColor = Theme.Surface;
            }

            public void AddHeader(string text, bool highlighted)
            {
                if (highlighted) _highlighted.Add(_rows.Count);
                _headers.Add(_rows.Count);
                _rows.Add(new KeyValuePair<string, string>(text, null));
            }

            public void AddRow(string gesture, string effect) => _rows.Add(new KeyValuePair<string, string>(gesture, effect));

            public int MeasureHeight(int width)
            {
                int y = Theme.S(4);
                for (int i = 0; i < _rows.Count; i++) y += RowHeight(i, width);
                return y + Theme.S(12);
            }

            private int LeftColumn(int width) => Math.Max(Theme.S(150), (int)(width * 0.38f));

            private int RowHeight(int index, int width)
            {
                var row = _rows[index];
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                if (_headers.Contains(index))
                {
                    var size = TextRenderer.MeasureText(row.Key, Theme.Heading, new Size(Math.Max(10, width - Theme.S(8)), 0), flags);
                    return size.Height + Theme.S(index == 0 ? 8 : 22);
                }
                int left = LeftColumn(width);
                var a = TextRenderer.MeasureText(row.Key, Theme.Font(10f, FontStyle.Bold), new Size(Math.Max(10, left - Theme.S(14)), 0), flags);
                var b = TextRenderer.MeasureText(row.Value ?? "", Theme.Normal, new Size(Math.Max(10, width - left - Theme.S(8)), 0), flags);
                return Math.Max(a.Height, b.Height) + Theme.S(12);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                int width = Width;
                int left = LeftColumn(width);
                int y = Theme.S(4);
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                using (var line = new Pen(Theme.Border))
                {
                    for (int i = 0; i < _rows.Count; i++)
                    {
                        int h = RowHeight(i, width);
                        var row = _rows[i];
                        if (_headers.Contains(i))
                        {
                            int top = y + (i == 0 ? 0 : Theme.S(14));
                            var color = _highlighted.Contains(i) ? Theme.Accent : Theme.Text;
                            TextRenderer.DrawText(g, row.Key, Theme.Heading, new Rectangle(0, top, width - Theme.S(8), h), color, flags);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, row.Key, Theme.Font(10f, FontStyle.Bold), new Rectangle(Theme.S(4), y + Theme.S(6), left - Theme.S(14), h), Theme.Text, flags);
                            TextRenderer.DrawText(g, row.Value ?? "", Theme.Normal, new Rectangle(left, y + Theme.S(6), width - left - Theme.S(8), h), Theme.TextMuted, flags);
                            g.DrawLine(line, 0, y + h - 1, width, y + h - 1);
                        }
                        y += h;
                    }
                }
            }
        }

        private readonly Panel _host;
        private readonly Sheet _sheet;
        private readonly FlatButton _close;

        public VuiGestureHelpForm(TouchMode current)
        {
            Theme.ApplyForm(this);
            Text = "Hướng dẫn cử chỉ cảm ứng";
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Surface;
            var area = Screen.FromPoint(Control.MousePosition).WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(620), area.Width - Theme.S(40)), Math.Min(Theme.S(660), area.Height - Theme.S(60)));
            MinimumSize = new Size(Theme.S(380), Theme.S(320));

            _sheet = new Sheet();
            _sheet.AddHeader("Chạm trực tiếp" + (current == TouchMode.DirectMouse ? " (đang dùng)" : ""), current == TouchMode.DirectMouse);
            _sheet.AddRow("Chạm một ngón", "Nhấp chuột trái tại điểm chạm");
            _sheet.AddRow("Chạm hai lần liên tiếp", "Nhấp đúp");
            _sheet.AddRow("Chạm và giữ khoảng nửa giây", "Nhấp chuột phải (vòng tròn sẽ đầy dần để báo hiệu)");
            _sheet.AddRow("Chạm rồi kéo một ngón", "Kéo thả (giữ chuột trái trong lúc kéo)");
            _sheet.AddRow("Hai ngón cùng vuốt", "Cuộn trang lên / xuống / sang ngang");
            _sheet.AddRow("Hai ngón chụm lại / mở ra", "Thu nhỏ / phóng to màn hình máy kia trên máy này");
            _sheet.AddRow("Chạm nhanh hai ngón", "Nhấp chuột phải");
            _sheet.AddRow("Ba ngón kéo", "Di chuyển vùng đang xem khi đã phóng to");
            _sheet.AddRow("Chạm nhanh ba ngón", "Hiện / ẩn bàn phím ảo (phiên chỉ xem: hiện / ẩn thanh công cụ)");

            _sheet.AddHeader("Touchpad" + (current == TouchMode.Touchpad ? " (đang dùng)" : ""), current == TouchMode.Touchpad);
            _sheet.AddRow("Di một ngón", "Di chuyển con trỏ như touchpad của laptop");
            _sheet.AddRow("Chạm một ngón", "Nhấp chuột trái tại vị trí con trỏ");
            _sheet.AddRow("Chạm hai lần rồi giữ và kéo", "Kéo thả");
            _sheet.AddRow("Chạm nhanh hai ngón", "Nhấp chuột phải");
            _sheet.AddRow("Hai ngón cùng vuốt", "Cuộn trang");
            _sheet.AddRow("Hai ngón chụm lại / mở ra", "Thu nhỏ / phóng to");

            _sheet.AddHeader("Cảm ứng gốc" + (current == TouchMode.NativeTouch ? " (đang dùng)" : ""), current == TouchMode.NativeTouch);
            _sheet.AddRow("Mọi thao tác chạm", "Được truyền nguyên vẹn sang máy kia, như đang chạm ngay trên màn hình máy đó (máy kia cần Windows 8 trở lên)");
            _sheet.AddRow("Thu phóng", "Dùng nút Thu phóng trên thanh công cụ");

            _sheet.AddHeader("Bút cảm ứng", false);
            _sheet.AddRow("Chạm bút", "Nhấp / kéo bằng chuột trái");
            _sheet.AddRow("Rê bút sát màn hình", "Di chuyển con trỏ");
            _sheet.AddRow("Nút bên thân bút", "Nhấp chuột phải");

            _sheet.AddHeader("Mẹo khi không có bàn phím", false);
            _sheet.AddRow("Ctrl / Alt / Shift / Win trên thanh công cụ", "Chạm 1 lần: giữ cho thao tác kế tiếp. Chạm 2 lần: khóa giữ (biểu tượng ổ khóa). Chạm thêm lần nữa: nhả phím.");
            _sheet.AddRow("Nút Phím tắt", "Gửi mọi tổ hợp phím như Ctrl+C, Ctrl+V, Alt+Tab, Ctrl+Alt+Del, Win+D... chỉ bằng một lần chạm");
            _sheet.AddRow("Nút Bàn phím", "Mở bàn phím ảo đầy đủ và ô nhập văn bản (gõ được tiếng Việt)");
            _sheet.AddRow("Nút Chuột", "Nhấp chuột phải ở lần chạm tới, giữ chuột trái để kéo thả, nhấp đúp, nhấp chuột giữa, cuộn");

            _host = new Panel { AutoScroll = true, BackColor = Theme.Surface, Dock = DockStyle.Fill, Padding = new Padding(Theme.S(20), Theme.S(14), Theme.S(12), Theme.S(8)) };
            _host.Controls.Add(_sheet);
            _host.Resize += (s, e) => ArrangeSheet();

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Back };
            _close = new FlatButton { Text = "Đã hiểu", Kind = FlatKind.Primary, Size = Theme.S(130, 42) };
            _close.Click += (s, e) => Close();
            bottom.Controls.Add(_close);
            bottom.Resize += (s, e) => _close.Location = new Point(bottom.Width - _close.Width - Theme.S(16), (bottom.Height - _close.Height) / 2);

            Controls.Add(_host);
            Controls.Add(bottom);
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Close();
                }
            };
            ArrangeSheet();
        }

        private void ArrangeSheet()
        {
            int width = Math.Max(Theme.S(200), _host.ClientSize.Width - _host.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
            int height = _sheet.MeasureHeight(width);
            var scroll = _host.AutoScrollPosition;
            _sheet.SetBounds(_host.Padding.Left + scroll.X, _host.Padding.Top + scroll.Y, width, height);
            _host.AutoScrollMinSize = new Size(0, height + _host.Padding.Vertical);
            _sheet.Invalidate();
        }
    }

    internal sealed class VuiEndOverlay : Control
    {
        private readonly Label _title;
        private readonly Label _message;
        private readonly FlatButton _primary;
        private readonly FlatButton _secondary;
        private readonly System.Windows.Forms.Timer _spinner;
        private Action _primaryAction;
        private Action _secondaryAction;
        private bool _busy;
        private bool _hasPrimary;
        private bool _hasSecondary;
        private Color _accent = Theme.Danger;
        private int _spinnerAngle;

        public VuiEndOverlay()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.Surface;
            _title = new Label { AutoSize = false, Font = Theme.Heading, ForeColor = Theme.Text, BackColor = Theme.Surface, UseMnemonic = false };
            _message = new Label { AutoSize = false, Font = Theme.Medium, ForeColor = Theme.TextMuted, BackColor = Theme.Surface, UseMnemonic = false };
            _primary = new FlatButton { Kind = FlatKind.Primary, Size = Theme.S(150, 44) };
            _secondary = new FlatButton { Kind = FlatKind.Secondary, Size = Theme.S(120, 44) };
            _primary.Click += (s, e) => _primaryAction?.Invoke();
            _secondary.Click += (s, e) => _secondaryAction?.Invoke();
            Controls.Add(_title);
            Controls.Add(_message);
            Controls.Add(_primary);
            Controls.Add(_secondary);
            _spinner = new System.Windows.Forms.Timer { Interval = 40 };
            _spinner.Tick += (s, e) =>
            {
                _spinnerAngle = (_spinnerAngle + 12) % 360;
                Invalidate(SpinnerBounds());
            };
        }

        public bool IsBusy => _busy;

        public void ShowEnded(string reason, bool canReconnect, Action reconnect, Action close)
        {
            SetContent("Phiên đã kết thúc", string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason, Theme.Danger, false,
                canReconnect ? "Kết nối lại" : null, canReconnect ? reconnect : null, "Đóng", close);
        }

        public void ShowBusy(string text, Action cancel)
        {
            SetContent("Đang kết nối lại...", text ?? "", Theme.Accent, true, null, null, "Hủy", cancel);
        }

        public void ShowFailed(string error, bool canRetry, Action retry, Action close)
        {
            SetContent("Không kết nối lại được", string.IsNullOrEmpty(error) ? "Không rõ nguyên nhân" : error, Theme.Danger, false,
                canRetry ? "Thử lại" : null, canRetry ? retry : null, "Đóng", close);
        }

        public Size MeasureCard(int maxWidth)
        {
            int width = Math.Max(Theme.S(280), Math.Min(Theme.S(480), maxWidth - Theme.S(24)));
            int inner = width - Theme.S(48);
            int titleH = TextRenderer.MeasureText("Ag", Theme.Heading).Height;
            int messageH = TextRenderer.MeasureText(_message.Text ?? "", Theme.Medium, new Size(inner, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            messageH = Math.Min(Math.Max(messageH, TextRenderer.MeasureText("Ag", Theme.Medium).Height), Theme.S(160));
            int spinner = _busy ? Theme.S(44) : 0;
            int height = Theme.S(26) + titleH + Theme.S(10) + messageH + spinner + Theme.S(22) + Theme.S(44) + Theme.S(22);
            return new Size(width, height);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && _busy) _spinner.Start();
            else _spinner.Stop();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int pad = Theme.S(24);
            int inner = Math.Max(Theme.S(40), Width - pad * 2);
            int titleH = TextRenderer.MeasureText("Ag", Theme.Heading).Height;
            _title.SetBounds(pad, Theme.S(26), inner, titleH);
            int buttonsTop = Height - Theme.S(22) - _primary.Height;
            int messageTop = _title.Bottom + Theme.S(10);
            int spinner = _busy ? Theme.S(44) : 0;
            _message.SetBounds(pad, messageTop, inner, Math.Max(Theme.S(20), buttonsTop - Theme.S(22) - spinner - messageTop));
            int right = Width - pad;
            if (_hasSecondary)
            {
                _secondary.Location = new Point(right - _secondary.Width, buttonsTop);
                right = _secondary.Left - Theme.S(10);
            }
            if (_hasPrimary) _primary.Location = new Point(right - _primary.Width, buttonsTop);
            UpdateRegion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var accent = new SolidBrush(_accent))
                g.FillRectangle(accent, 0, 0, Width, Theme.S(6));
            using (var border = new Pen(Theme.Border))
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.S(10f)))
                g.DrawPath(border, path);
            if (_busy)
            {
                var r = SpinnerBounds();
                using (var track = new Pen(Theme.AccentLight, Theme.S(4f)))
                using (var arc = new Pen(Theme.Accent, Theme.S(4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(track, r);
                    g.DrawArc(arc, r, _spinnerAngle, 100);
                }
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _spinner.Stop();
                _spinner.Dispose();
                var region = Region;
                Region = null;
                region?.Dispose();
            }
            base.Dispose(disposing);
        }

        private Rectangle SpinnerBounds()
        {
            int size = Theme.S(28);
            int buttonsTop = Height - Theme.S(22) - _primary.Height;
            return new Rectangle(Theme.S(24), buttonsTop - Theme.S(22) - size - Theme.S(4), size, size);
        }

        private void SetContent(string title, string message, Color accent, bool busy, string primaryText, Action primary, string secondaryText, Action secondary)
        {
            _title.Text = title;
            _message.Text = message;
            _accent = accent;
            _busy = busy;
            _primaryAction = primary;
            _secondaryAction = secondary;
            _hasPrimary = !string.IsNullOrEmpty(primaryText);
            _hasSecondary = !string.IsNullOrEmpty(secondaryText);
            _primary.Text = primaryText ?? "";
            _secondary.Text = secondaryText ?? "";
            _primary.Visible = _hasPrimary;
            _secondary.Visible = _hasSecondary;
            if (busy && Visible) _spinner.Start();
            else if (!busy) _spinner.Stop();
            PerformLayout();
            Invalidate(true);
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            using (var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Theme.S(10f)))
            {
                var old = Region;
                Region = new Region(path);
                old?.Dispose();
            }
        }
    }

    internal sealed class VuiStatusBar : Control
    {
        private Color _dot = Theme.Success;
        private string _text = "";
        private string _recording;
        private string _secureText = "Mã hóa đầu-cuối";

        public VuiStatusBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.DarkBar;
            ForeColor = Theme.DarkTextMuted;
            Font = Theme.Small;
        }

        public static int BarHeight => Theme.S(26);

        public void SetState(Color dot, string text, string recording, string secureText)
        {
            text = text ?? "";
            if (dot == _dot && text == _text && recording == _recording && secureText == _secureText) return;
            _dot = dot;
            _text = text;
            _recording = recording;
            _secureText = secureText;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var line = new Pen(Color.FromArgb(48, 51, 60)))
                g.DrawLine(line, 0, 0, Width, 0);
            int h = Height;
            int pad = Theme.S(10);
            int right = Width - pad;
            var flagsRight = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            if (!string.IsNullOrEmpty(_secureText))
            {
                int textW = TextRenderer.MeasureText(g, _secureText, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, _secureText, Font, new Rectangle(right - textW, 0, textW, h), Color.FromArgb(134, 214, 160), flagsRight);
                right -= textW + Theme.S(4);
                if (Glyphs.Available)
                {
                    int gw = Theme.S(14);
                    TextRenderer.DrawText(g, Glyphs.Lock, Theme.GlyphFont(8f), new Rectangle(right - gw, 0, gw, h), Color.FromArgb(134, 214, 160), flagsRight);
                    right -= gw + Theme.S(12);
                }
                else
                {
                    right -= Theme.S(10);
                }
            }
            if (!string.IsNullOrEmpty(_recording))
            {
                var bold = Theme.Font(9f, FontStyle.Bold);
                int textW = TextRenderer.MeasureText(g, _recording, bold, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, _recording, bold, new Rectangle(right - textW, 0, textW, h), Color.FromArgb(255, 120, 120), flagsRight);
                right -= textW + Theme.S(6);
                int d = Theme.S(8);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var rec = new SolidBrush(Theme.Danger)) g.FillEllipse(rec, right - d, (h - d) / 2, d, d);
                g.SmoothingMode = SmoothingMode.None;
                right -= d + Theme.S(14);
            }
            int dot = Theme.S(8);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(_dot)) g.FillEllipse(brush, pad, (h - dot) / 2, dot, dot);
            g.SmoothingMode = SmoothingMode.None;
            int left = pad + dot + Theme.S(8);
            TextRenderer.DrawText(g, _text, Font, new Rectangle(left, 0, Math.Max(1, right - left), h), Theme.DarkText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }
}
