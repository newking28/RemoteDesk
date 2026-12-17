using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class MainAboutForm : Form
    {
        private static readonly string[] Features =
        {
            "Điều khiển, chỉ xem, truyền file hoặc chat với máy tính khác qua mạng LAN hoặc Internet.",
            "Thanh phím tắt và bàn phím trên màn hình với Ctrl, Alt, Win, Ctrl+Alt+Del... dùng thoải mái trên máy cảm ứng không có bàn phím.",
            "Tự tạo phím tắt riêng và chọn chế độ cảm ứng: Chạm trực tiếp, Touchpad hoặc Cảm ứng gốc.",
            "Đồng bộ clipboard, hỗ trợ nhiều màn hình, ghi hình phiên điều khiển và tự kết nối lại khi mạng chập chờn.",
            "Danh bạ có trạng thái trực tuyến, tìm máy trong mạng LAN và mật khẩu cố định cho truy cập không cần người trực.",
            "Dịch vụ Windows để điều khiển được màn hình UAC, màn hình khóa và gửi Ctrl+Alt+Del.",
            "Công cụ hệ thống: xem cấu hình máy, quản lý tiến trình, chạy lệnh, khóa máy, khởi động lại."
        };

        private readonly AboutHeader _header;

        public MainAboutForm()
        {
            MainDialogs.Prepare(this, "Giới thiệu RemoteDesk", true);
            MaximizeBox = false;
            var work = WorkArea();
            ClientSize = new Size(Math.Min(Theme.S(620), work.Width * 94 / 100), Math.Min(Theme.S(700), work.Height * 90 / 100));
            MinimumSize = new Size(Math.Min(Theme.S(460), work.Width), Math.Min(Theme.S(420), work.Height));
            _header = new AboutHeader { Dock = DockStyle.Top, Height = Theme.S(150) };
            var body = new MainStackPage { Dock = DockStyle.Fill };
            body.AddSection("Tính năng nổi bật", true);
            foreach (var feature in Features)
            {
                body.Add(new MainNote(feature, Theme.Text, Theme.Normal) { Glyph = Glyphs.CheckMark }, 0, 6);
            }
            body.AddSection("Bảo mật");
            body.Add(new MainNote("Mọi kết nối đều được mã hóa đầu cuối. Mật khẩu được xác thực bằng SPAKE2 nên không bao giờ được gửi qua mạng; sau đó toàn bộ dữ liệu được mã hóa AES-256 và kiểm tra toàn vẹn bằng HMAC-SHA256. Máy chủ trung gian chỉ chuyển tiếp dữ liệu đã mã hóa và không thể xem nội dung phiên làm việc.", Theme.Text, Theme.Normal) { Glyph = Glyphs.Shield, Fill = Theme.AccentLight }, 0, 8);
            body.Add(new MainNote("Mật khẩu đã lưu trong danh bạ được mã hóa bằng tài khoản Windows của bạn (DPAPI) và chỉ dùng được trên máy này.", Theme.TextMuted, Theme.Small) { Glyph = Glyphs.Lock }, 0, 8);
            body.AddSection("Thông tin");
            string logDir = SafeLogDirectory();
            body.Add(new MainNote("Phiên bản ứng dụng: " + AppVersion + "\nHệ điều hành: " + OsName() + "\nNhật ký hoạt động: " + (string.IsNullOrEmpty(logDir) ? "chưa bật" : logDir), Theme.TextMuted, Theme.Small), 0, 8);
            var footer = new MainDialogFooter();
            var close = footer.AddButton("Đóng", null, FlatKind.Primary, 120);
            close.Click += (s, e) => Close();
            var logs = MainUiKit.Button("Mở thư mục nhật ký", Glyphs.Folder, FlatKind.Ghost, 44);
            logs.Enabled = !string.IsNullOrEmpty(logDir);
            logs.Click += (s, e) => OpenLogFolder();
            var leftHost = new Panel { Height = Theme.S(44) };
            leftHost.Controls.Add(logs);
            leftHost.Resize += (s, e) => logs.Bounds = new Rectangle(0, 0, Math.Min(leftHost.Width, MainUiKit.PreferredWidth(logs)), leftHost.Height);
            footer.SetLeft(leftHost);
            Controls.Add(body);
            Controls.Add(_header);
            Controls.Add(footer);
        }

        private static Rectangle WorkArea()
        {
            try { return Screen.PrimaryScreen.WorkingArea; }
            catch { return new Rectangle(0, 0, Theme.S(1280), Theme.S(720)); }
        }

        private static string SafeLogDirectory()
        {
            try { return Log.Directory ?? ""; }
            catch { return ""; }
        }

        internal static string AppVersion => ProtocolInfo.AppVersion;

        internal static string OsName()
        {
            try
            {
                bool is64 = Environment.Is64BitOperatingSystem;
                if (MainNative.TryGetOsVersion(out int major, out int minor, out int build, out bool workstation)) return DescribeWindows(major, minor, build, workstation, is64);
                var v = Environment.OSVersion.Version;
                return DescribeWindows(v.Major, v.Minor, v.Build, true, is64);
            }
            catch
            {
                return "không xác định";
            }
        }

        internal static string DescribeWindows(int major, int minor, int build, bool workstation, bool is64)
        {
            string name;
            if (major == 10) name = workstation ? (build >= 22000 ? "Windows 11" : "Windows 10") : ServerName(build);
            else if (major == 6 && minor == 3) name = workstation ? "Windows 8.1" : "Windows Server 2012 R2";
            else if (major == 6 && minor == 2) name = workstation ? "Windows 8" : "Windows Server 2012";
            else if (major == 6 && minor == 1) name = workstation ? "Windows 7" : "Windows Server 2008 R2";
            else name = "Windows " + major + "." + minor;
            var parts = new List<string>();
            if (build > 0) parts.Add("bản dựng " + build);
            parts.Add(is64 ? "64-bit" : "32-bit");
            return name + " (" + string.Join(", ", parts) + ")";
        }

        private static string ServerName(int build)
        {
            switch (build)
            {
                case 14393: return "Windows Server 2016";
                case 17763: return "Windows Server 2019";
                case 20348: return "Windows Server 2022";
                case 26100: return "Windows Server 2025";
                default: return "Windows Server";
            }
        }

        private void OpenLogFolder()
        {
            string dir = SafeLogDirectory();
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                {
                    MainMessageDialog.Notify(this, "Chưa có nhật ký", "Chưa có thư mục nhật ký trên máy này.", MainMessageKind.Info);
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được thư mục nhật ký: " + ex.Message);
                MainMessageDialog.Notify(this, "Không mở được thư mục nhật ký", "Chi tiết: " + ex.Message, MainMessageKind.Warning);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape || keyData == Keys.Enter)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private sealed class AboutHeader : Control
        {
            private Bitmap _icon;

            public AboutHeader()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                try { _icon = AppIcon.Render(Theme.S(76)); }
                catch { _icon = null; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                if (Width <= 0 || Height <= 0) return;
                using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Theme.Accent, Theme.AccentPressed, 20f)) g.FillRectangle(brush, 0, 0, Width, Height);
                int x = Theme.S(28);
                if (_icon != null)
                {
                    int size = _icon.Width;
                    var r = new Rectangle(x, (Height - size) / 2, size, size);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var halo = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillEllipse(halo, Rectangle.Inflate(r, Theme.S(8), Theme.S(8)));
                    g.SmoothingMode = SmoothingMode.None;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_icon, r);
                    x = r.Right + Theme.S(26);
                }
                int width = Math.Max(Theme.S(40), Width - x - Theme.S(20));
                var titleFont = Theme.Font(22f, FontStyle.Bold);
                int titleHeight = MainPaint.Measure("RemoteDesk", titleFont, width, MainPaint.LeftMiddle).Height;
                int lineHeight = MainPaint.Measure("Ag", Theme.Medium, width, MainPaint.LeftMiddle).Height;
                int total = titleHeight + Theme.S(4) + lineHeight + Theme.S(4) + lineHeight;
                int y = (Height - total) / 2;
                MainPaint.Text(g, "RemoteDesk", titleFont, new Rectangle(x, y, width, titleHeight), Color.White, MainPaint.LeftMiddle);
                y += titleHeight + Theme.S(4);
                MainPaint.Text(g, "Phiên bản " + AppVersion, Theme.Font(11f, FontStyle.Bold), new Rectangle(x, y, width, lineHeight), Color.FromArgb(235, 244, 255), MainPaint.LeftMiddle);
                y += lineHeight + Theme.S(4);
                MainPaint.Text(g, "Điều khiển máy tính từ xa nhanh, nhẹ và an toàn", Theme.Medium, new Rectangle(x, y, width, lineHeight), Color.FromArgb(215, 232, 252), MainPaint.LeftMiddle);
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
}
