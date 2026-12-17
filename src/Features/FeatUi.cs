using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class FeatUi
    {
        public static void ApplyExplorerTheme(Control control)
        {
            if (control == null || !control.IsHandleCreated) return;
            try { FeatNative.SetWindowTheme(control.Handle, "Explorer", null); }
            catch (Exception ex) { Log.Warn("Không áp dụng được giao diện Explorer: " + ex.Message); }
        }

        public static void SetCueBanner(TextBox box, string text)
        {
            if (box == null || !box.IsHandleCreated) return;
            try { FeatNative.SendMessage(box.Handle, FeatNative.EmSetCueBanner, new IntPtr(1), text ?? ""); }
            catch (Exception ex) { Log.Warn("Không đặt được gợi ý ô nhập: " + ex.Message); }
        }

        public static void DisableTabletGestures(IntPtr hwnd, bool blockGestures)
        {
            if (hwnd == IntPtr.Zero) return;
            try { FeatNative.SetProp(hwnd, "MicrosoftTabletPenServiceProperty", new IntPtr(FeatNative.TabletDisableAll)); }
            catch (Exception ex) { Log.Warn("Không tắt được cử chỉ bút: " + ex.Message); }
            if (!blockGestures) return;
            try
            {
                var configs = new[] { new FeatNative.GestureConfig { Id = 0, Want = 0, Block = 1 } };
                FeatNative.SetGestureConfig(hwnd, 0, configs.Length, configs, Marshal.SizeOf(typeof(FeatNative.GestureConfig)));
            }
            catch (Exception ex) { Log.Warn("Không cấu hình được cử chỉ cảm ứng: " + ex.Message); }
        }

        public static int ListViewInnerWidth(ListView list)
        {
            if (list == null) return 0;
            int width = list.ClientSize.Width;
            bool scrollBarShown = false;
            if (list.IsHandleCreated)
            {
                try { scrollBarShown = (FeatNative.GetWindowLong(list.Handle, FeatNative.GwlStyle) & FeatNative.WsVScroll) != 0; }
                catch (Exception ex) { Log.Warn("Không đọc được kiểu cửa sổ danh sách: " + ex.Message); }
            }
            if (!scrollBarShown) width -= SystemInformation.VerticalScrollBarWidth;
            return Math.Max(0, width);
        }

        public static ImageList CreateRowHeightImageList(int rowHeight)
        {
            int height = Math.Max(16, Math.Min(256, rowHeight));
            return new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(1, height) };
        }

        public static void SetSortArrow(ListView list, int column, SortOrder order)
        {
            if (list == null || !list.IsHandleCreated) return;
            try
            {
                IntPtr header = FeatNative.SendMessage(list.Handle, FeatNative.LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
                if (header == IntPtr.Zero) return;
                for (int i = 0; i < list.Columns.Count; i++)
                {
                    var item = new FeatNative.HeaderItem { Mask = FeatNative.HdiFormat };
                    if (FeatNative.SendMessage(header, FeatNative.HdmGetItemW, new IntPtr(i), ref item) == IntPtr.Zero) continue;
                    item.Format &= ~(FeatNative.HdfSortDown | FeatNative.HdfSortUp);
                    if (i == column && order == SortOrder.Ascending) item.Format |= FeatNative.HdfSortUp;
                    else if (i == column && order == SortOrder.Descending) item.Format |= FeatNative.HdfSortDown;
                    FeatNative.SendMessage(header, FeatNative.HdmSetItemW, new IntPtr(i), ref item);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không hiển thị được mũi tên sắp xếp: " + ex.Message);
            }
        }

        public static bool CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 6, 60);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Không sao chép được vào clipboard: " + ex.Message);
                return false;
            }
        }

        public static string Describe(Exception ex)
        {
            while (ex is AggregateException aggregate && aggregate.InnerException != null) ex = aggregate.InnerException;
            if (ex == null) return "Lỗi không xác định";
            if (ex is TimeoutException) return "Máy kia không phản hồi (hết thời gian chờ)";
            if (ex is OperationCanceledException) return "Yêu cầu đã bị hủy";
            if (ex is ProtocolException) return "Dữ liệu trả về từ máy kia không hợp lệ";
            if (ex is IOException) return string.IsNullOrWhiteSpace(ex.Message) ? "Mất kết nối với máy kia" : ex.Message;
            return string.IsNullOrWhiteSpace(ex.Message) ? "Lỗi không xác định" : ex.Message;
        }

        public static bool IsSessionUsable(SessionBase session)
        {
            if (session == null || session.IsEnded) return false;
            try { return session.Channel.IsOpen; }
            catch { return false; }
        }

        public static string SessionEndText(SessionBase session)
        {
            string reason = session?.EndReason;
            return string.IsNullOrWhiteSpace(reason) ? "Đã mất kết nối với máy kia" : "Đã mất kết nối với máy kia: " + reason;
        }
    }

    internal static class FeatReply
    {
        public static bool TryParse<T>(PacketReader reader, Func<PacketReader, T> parse, out T value, out string error) where T : class
        {
            value = null;
            error = null;
            if (reader == null)
            {
                error = "Không nhận được phản hồi từ máy kia";
                return false;
            }
            int start = reader.Start;
            T parsed = null;
            bool exact = false;
            try
            {
                parsed = parse(reader);
                exact = reader.Remaining == 0;
            }
            catch (Exception)
            {
                parsed = null;
            }
            if (parsed != null && exact)
            {
                value = parsed;
                return true;
            }
            string actionError = TryReadActionError(reader, start);
            if (actionError != null)
            {
                error = actionError;
                return false;
            }
            if (parsed != null)
            {
                value = parsed;
                return true;
            }
            error = "Dữ liệu trả về từ máy kia không hợp lệ";
            return false;
        }

        private static string TryReadActionError(PacketReader reader, int start)
        {
            try
            {
                reader.Position = start;
                var action = ActionResultMsg.Read(reader);
                if (reader.Remaining != 0) return null;
                if (!string.IsNullOrWhiteSpace(action.Message)) return action.Message;
                return action.Ok ? "Máy kia trả về phản hồi không mong đợi" : "Máy kia từ chối yêu cầu này";
            }
            catch
            {
                return null;
            }
        }
    }

    internal static class FeatCommandLine
    {
        private static readonly string[] Executables = { ".exe", ".bat", ".cmd", ".com", ".msc", ".cpl", ".lnk", ".vbs", ".ps1" };

        public static bool Split(string input, out string file, out string arguments)
        {
            file = "";
            arguments = "";
            string text = (input ?? "").Trim();
            if (text.Length == 0) return false;
            if (text[0] == '"')
            {
                int close = text.IndexOf('"', 1);
                if (close > 1)
                {
                    file = text.Substring(1, close - 1).Trim();
                    arguments = text.Substring(close + 1).Trim();
                }
                else
                {
                    file = text.Trim('"').Trim();
                }
                return file.Length > 0;
            }
            if (text.IndexOf(Uri.SchemeDelimiter, StringComparison.Ordinal) > 0 && text.IndexOf(' ') < 0)
            {
                file = text;
                return true;
            }
            int best = -1;
            foreach (var ext in Executables)
            {
                int at = text.IndexOf(ext + " ", StringComparison.OrdinalIgnoreCase);
                if (at > 0 && (best < 0 || at + ext.Length < best)) best = at + ext.Length;
            }
            if (best > 0)
            {
                file = text.Substring(0, best).Trim();
                arguments = text.Substring(best).Trim();
                return file.Length > 0;
            }
            int space = text.IndexOf(' ');
            if (space > 0 && !LooksLikeLocalPath(text))
            {
                file = text.Substring(0, space).Trim();
                arguments = text.Substring(space + 1).Trim();
            }
            else
            {
                file = text;
            }
            return file.Length > 0;
        }

        private static bool LooksLikeLocalPath(string text)
        {
            if (text.Length >= 3 && char.IsLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/')) return text.IndexOf(' ') > 0 && Path.HasExtension(text);
            return text.StartsWith("\\\\", StringComparison.Ordinal) && Path.HasExtension(text);
        }
    }

    internal sealed class FeatListView : ListView
    {
        public FeatListView()
        {
            DoubleBuffered = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            Font = Theme.Normal;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FeatUi.ApplyExplorerTheme(this);
        }
    }

    internal sealed class FeatHeaderPanel : Control
    {
        private string _title = "";
        private string _subtitle = "";
        private string _glyph;
        private Color _badgeColor = Theme.Accent;
        private Color _subtitleColor = Theme.TextMuted;
        private int _rightReserved;

        public FeatHeaderPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.Surface;
            Height = Theme.S(64);
            Dock = DockStyle.Top;
        }

        public string Title { get => _title; set { _title = value ?? ""; Invalidate(); } }
        public string Subtitle { get => _subtitle; set { _subtitle = value ?? ""; Invalidate(); } }
        public string Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }
        public Color BadgeColor { get => _badgeColor; set { _badgeColor = value; Invalidate(); } }
        public Color SubtitleColor { get => _subtitleColor; set { _subtitleColor = value; Invalidate(); } }
        public int RightReserved { get => _rightReserved; set { _rightReserved = Math.Max(0, value); Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int pad = Theme.S(16);
            int x = pad;
            if (!string.IsNullOrEmpty(_glyph))
            {
                int d = Math.Min(Theme.S(40), Height - Theme.S(16));
                var circle = new Rectangle(x, (Height - d) / 2, d, d);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Color.FromArgb(32, _badgeColor))) g.FillEllipse(b, circle);
                g.SmoothingMode = SmoothingMode.None;
                if (Glyphs.Available)
                {
                    TextRenderer.DrawText(g, _glyph, Theme.GlyphFont(13f), circle, _badgeColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                x += d + Theme.S(12);
            }
            int width = Math.Max(10, Width - x - pad - _rightReserved);
            var titleFont = Theme.Font(12f, FontStyle.Bold);
            var subFont = Theme.Small;
            int titleH = titleFont.Height;
            int subH = string.IsNullOrEmpty(_subtitle) ? 0 : subFont.Height;
            int gap = subH > 0 ? Theme.S(2) : 0;
            int top = (Height - (titleH + gap + subH)) / 2;
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, _title, titleFont, new Rectangle(x, top, width, titleH), Theme.Text, flags);
            if (subH > 0) TextRenderer.DrawText(g, _subtitle, subFont, new Rectangle(x, top + titleH + gap, width, subH), _subtitleColor, flags);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    internal sealed class FeatTextFrame : Control
    {
        private readonly TextBox _box;
        private bool _focused;

        public FeatTextFrame(TextBox box)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            _box = box ?? throw new ArgumentNullException(nameof(box));
            _box.BorderStyle = BorderStyle.None;
            _box.BackColor = Theme.Surface;
            _box.ForeColor = Theme.Text;
            Padding = new Padding(Theme.S(12), Theme.S(8), Theme.S(10), Theme.S(8));
            Cursor = Cursors.IBeam;
            Controls.Add(_box);
            _box.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            _box.LostFocus += (s, e) => { _focused = false; Invalidate(); };
            _box.EnabledChanged += (s, e) =>
            {
                _box.BackColor = _box.Enabled ? Theme.Surface : Theme.SurfaceAlt;
                Invalidate();
            };
        }

        public TextBox Box => _box;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_box.Enabled && _box.CanFocus) _box.Focus();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int w = Math.Max(1, Width - Padding.Horizontal);
            if (_box.Multiline)
            {
                _box.Bounds = new Rectangle(Padding.Left, Padding.Top, w, Math.Max(1, Height - Padding.Vertical));
            }
            else
            {
                int h = _box.PreferredHeight;
                _box.Bounds = new Rectangle(Padding.Left, Math.Max(0, (Height - h) / 2), w, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f);
            using (var path = Theme.RoundRect(rect, Theme.S(8f)))
            {
                using (var b = new SolidBrush(_box.Enabled ? Theme.Surface : Theme.SurfaceAlt)) g.FillPath(b, path);
                using (var p = new Pen(_focused ? Theme.Accent : Theme.Border, _focused ? Math.Max(1.5f, Theme.S(1.5f)) : 1f)) g.DrawPath(p, path);
            }
        }
    }

    internal static class FeatDialog
    {
        public static bool Confirm(IWin32Window owner, string title, string message, string confirmText, bool danger)
        {
            using (var form = new Form())
            {
                Theme.ApplyForm(form);
                form.Text = title ?? "";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MinimizeBox = false;
                form.MaximizeBox = false;
                form.ShowInTaskbar = false;
                form.KeyPreview = true;
                form.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                int width = Theme.S(480);
                int iconSize = Theme.S(36);
                var icon = new Label
                {
                    Text = Glyphs.Available ? (danger ? Glyphs.Delete : Glyphs.Info) : "",
                    Font = Theme.GlyphFont(18f),
                    ForeColor = danger ? Theme.Danger : Theme.Accent,
                    AutoSize = false,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Bounds = new Rectangle(Theme.S(20), Theme.S(20), iconSize, iconSize),
                    BackColor = Color.Transparent
                };
                int textLeft = icon.Right + Theme.S(14);
                int textWidth = width - textLeft - Theme.S(22);
                var font = Theme.Medium;
                var measured = TextRenderer.MeasureText(message ?? "", font, new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                var label = new Label
                {
                    Text = message ?? "",
                    Font = font,
                    ForeColor = Theme.Text,
                    AutoSize = false,
                    UseMnemonic = false,
                    Bounds = new Rectangle(textLeft, Theme.S(22), textWidth, Math.Max(iconSize, measured.Height + Theme.S(6))),
                    BackColor = Color.Transparent
                };
                var ok = new FlatButton { Text = string.IsNullOrEmpty(confirmText) ? "Đồng ý" : confirmText, Kind = danger ? FlatKind.Danger : FlatKind.Primary, Width = Theme.S(150), Height = Theme.S(44) };
                var cancel = new FlatButton { Text = "Hủy", Kind = FlatKind.Secondary, Width = Theme.S(110), Height = Theme.S(44) };
                int buttonsTop = Math.Max(label.Bottom, icon.Bottom) + Theme.S(22);
                form.ClientSize = new Size(width, buttonsTop + ok.Height + Theme.S(18));
                ok.Left = width - Theme.S(20) - ok.Width;
                cancel.Left = ok.Left - Theme.S(10) - cancel.Width;
                ok.Top = buttonsTop;
                cancel.Top = buttonsTop;
                bool result = false;
                ok.Click += (s, e) =>
                {
                    result = true;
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
                    if (e.KeyCode == Keys.Escape)
                    {
                        e.Handled = true;
                        cancel.PerformClick();
                    }
                    else if (e.KeyCode == Keys.Enter && !danger)
                    {
                        e.Handled = true;
                        ok.PerformClick();
                    }
                };
                form.Controls.AddRange(new Control[] { icon, label, ok, cancel });
                form.ShowDialog(owner);
                return result;
            }
        }
    }
}
