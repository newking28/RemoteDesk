using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class MainDialogs
    {
        public static void Prepare(Form form, string title, bool resizable)
        {
            Theme.ApplyForm(form);
            form.Text = title;
            form.BackColor = Theme.Surface;
            form.FormBorderStyle = resizable ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog;
            form.MaximizeBox = resizable;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.CenterParent;
            form.KeyPreview = true;
        }

        public static void CenterOn(Form form, Form owner)
        {
            Rectangle area;
            try
            {
                if (owner != null && owner.Visible && owner.WindowState != FormWindowState.Minimized)
                {
                    var bounds = owner.Bounds;
                    var work = Screen.FromControl(owner).WorkingArea;
                    int x = bounds.Left + (bounds.Width - form.Width) / 2;
                    int y = bounds.Top + (bounds.Height - form.Height) / 2;
                    x = Math.Max(work.Left, Math.Min(x, work.Right - form.Width));
                    y = Math.Max(work.Top, Math.Min(y, work.Bottom - form.Height));
                    form.Location = new Point(x, y);
                    return;
                }
                area = Screen.PrimaryScreen.WorkingArea;
            }
            catch
            {
                area = new Rectangle(0, 0, Theme.S(1280), Theme.S(720));
            }
            form.Location = new Point(area.Left + Math.Max(0, (area.Width - form.Width) / 2), area.Top + Math.Max(0, (area.Height - form.Height) / 2));
        }

        public static Label Heading(string text, Color back)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Font(14f, FontStyle.Bold),
                ForeColor = Theme.Text,
                BackColor = back,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        public static Label FieldCaption(string text, Color back)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                AutoEllipsis = true,
                Font = Theme.Font(9.5f, FontStyle.Bold),
                ForeColor = Theme.TextMuted,
                BackColor = back,
                UseMnemonic = false,
                TextAlign = ContentAlignment.BottomLeft
            };
        }
    }

    internal sealed class MainDialogFooter : Control
    {
        private readonly List<FlatButton> _buttons = new List<FlatButton>();
        private Control _left;

        public MainDialogFooter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.SurfaceAlt;
            Height = Theme.S(74);
            Dock = DockStyle.Bottom;
        }

        public FlatButton AddButton(string text, string glyph, FlatKind kind, int minWidth = 112)
        {
            var button = MainUiKit.Button(text, glyph, kind, 44);
            button.Width = Math.Max(Theme.S(minWidth), button.Width);
            _buttons.Add(button);
            Controls.Add(button);
            PerformLayout();
            return button;
        }

        public void SetLeft(Control control)
        {
            if (_left != null) Controls.Remove(_left);
            _left = control;
            if (control != null)
            {
                control.BackColor = BackColor;
                Controls.Add(control);
            }
            PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int right = Width - Theme.S(20);
            for (int i = _buttons.Count - 1; i >= 0; i--)
            {
                var button = _buttons[i];
                if (!button.Visible) continue;
                button.Location = new Point(right - button.Width, (Height - button.Height) / 2);
                right = button.Left - Theme.S(10);
            }
            if (_left != null)
            {
                int h = Math.Min(Height - Theme.S(8), Math.Max(_left.Height, Theme.S(24)));
                _left.Bounds = new Rectangle(Theme.S(20), (Height - h) / 2, Math.Max(Theme.S(20), right - Theme.S(30)), h);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) PerformLayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }
}
