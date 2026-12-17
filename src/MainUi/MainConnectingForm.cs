using System;
using System.Drawing;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal sealed class MainConnectingForm : Form
    {
        private readonly MainSpinner _spinner;
        private readonly Label _title;
        private readonly Label _detail;
        private readonly Label _progress;
        private readonly Label _elapsed;
        private readonly FlatButton _cancel;
        private readonly WinTimer _timer;
        private readonly long _startMs;
        private string _progressText = "Đang chuẩn bị kết nối";
        private int _dots;
        private bool _silent;
        private bool _closing;

        public MainConnectingForm(string label, string target, string mode)
        {
            MainDialogs.Prepare(this, "Đang kết nối — RemoteDesk", false);
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(Theme.S(480), Theme.S(236));
            _startMs = Clock.NowMs;
            string name = string.IsNullOrWhiteSpace(label) ? target : label.Trim();
            int pad = Theme.S(26);
            _spinner = new MainSpinner { Bounds = new Rectangle(pad, Theme.S(30), Theme.S(54), Theme.S(54)), BackColor = Theme.Surface };
            int textLeft = pad + Theme.S(54) + Theme.S(20);
            int textWidth = ClientSize.Width - textLeft - pad;
            _title = MainUiKit.Line("Đang kết nối tới " + name, Theme.Font(13f, FontStyle.Bold), Theme.Text, Theme.Surface);
            _title.Bounds = new Rectangle(textLeft, Theme.S(26), textWidth, Theme.S(30));
            string detail = mode ?? "";
            if (!string.IsNullOrWhiteSpace(target) && target != name) detail = (target.Length > 0 && IdGen.NormalizeId(target) != null ? "ID " : "") + target + " · " + detail;
            _detail = MainUiKit.Line(detail, Theme.Small, Theme.TextMuted, Theme.Surface);
            _detail.Bounds = new Rectangle(textLeft, Theme.S(58), textWidth, Theme.S(22));
            _progress = new Label
            {
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Medium,
                ForeColor = Theme.Accent,
                BackColor = Theme.Surface,
                UseMnemonic = false,
                Bounds = new Rectangle(textLeft, Theme.S(92), textWidth, Theme.S(48))
            };
            _elapsed = MainUiKit.Line("", Theme.Small, Theme.TextMuted, Theme.Surface);
            _cancel = MainUiKit.Button("Hủy", Glyphs.Close, FlatKind.Secondary, 44);
            _cancel.Width = Math.Max(Theme.S(120), _cancel.Width);
            _cancel.Location = new Point(ClientSize.Width - pad - _cancel.Width, ClientSize.Height - Theme.S(22) - _cancel.Height);
            _elapsed.Bounds = new Rectangle(pad, _cancel.Top, _cancel.Left - pad - Theme.S(10), _cancel.Height);
            _cancel.Click += (s, e) => RequestCancel();
            Controls.Add(_spinner);
            Controls.Add(_title);
            Controls.Add(_detail);
            Controls.Add(_progress);
            Controls.Add(_elapsed);
            Controls.Add(_cancel);
            _timer = new WinTimer { Interval = 400 };
            _timer.Tick += (s, e) => Animate();
            RenderProgress();
            RenderElapsed();
        }

        public event Action CancelRequested;

        public void SetProgress(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            string value = text.Trim();
            while (value.EndsWith(".", StringComparison.Ordinal) || value.EndsWith("…", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1).TrimEnd();
            if (value.Length == 0) return;
            _progressText = value;
            _dots = 0;
            RenderProgress();
        }

        public void ShowNear(Form owner)
        {
            MainDialogs.CenterOn(this, owner);
            if (owner != null) Show(owner);
            else Show();
        }

        public void CloseSilently()
        {
            if (_closing || IsDisposed) return;
            _silent = true;
            Close();
        }

        private void RequestCancel()
        {
            if (_closing) return;
            _cancel.Enabled = false;
            _progressText = "Đang hủy";
            RenderProgress();
            CancelRequested?.Invoke();
        }

        private void Animate()
        {
            _dots = (_dots + 1) % 4;
            RenderProgress();
            RenderElapsed();
        }

        private void RenderProgress()
        {
            _progress.Text = _progressText + new string('.', _dots);
        }

        private void RenderElapsed()
        {
            long seconds = Math.Max(0, (Clock.NowMs - _startMs) / 1000);
            _elapsed.Text = seconds < 1 ? "" : "Đã chờ " + seconds + " giây";
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _spinner.Start();
            _timer.Start();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                RequestCancel();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            bool notify = !_silent && !_closing;
            _closing = true;
            _timer.Stop();
            _spinner.Stop();
            if (notify) CancelRequested?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
