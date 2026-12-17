using System;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class VuiModifierStrip : Control
    {
        private readonly VuiKeySender _keys;
        private readonly VuiKeyButton[] _buttons = new VuiKeyButton[VuiKeySender.ModifierCount];
        private readonly Action _changedHandler;

        public VuiModifierStrip(VuiKeySender keys)
        {
            _keys = keys ?? throw new ArgumentNullException(nameof(keys));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.DarkBar;
            for (int i = 0; i < VuiKeySender.ModifierCount; i++)
            {
                int index = i;
                var button = new VuiKeyButton
                {
                    Legend = VuiKeySender.ModifierNames[i],
                    KeyCode = VuiKeySender.ModifierKeys[i],
                    OnDarkBar = true,
                    Font = Theme.Font(10f, FontStyle.Bold),
                    CaptionFont = Theme.Font(7f),
                    Radius = 6
                };
                button.Click += (s, e) => _keys.TapModifier(index);
                _buttons[i] = button;
            }
            Controls.AddRange(_buttons);
            _changedHandler = RefreshState;
            _keys.StateChanged += _changedHandler;
            RefreshState();
        }

        public static int StripWidth => ButtonWidth * VuiKeySender.ModifierCount + Gap * (VuiKeySender.ModifierCount - 1);

        private static int ButtonWidth => Theme.S(48);

        private static int Gap => Theme.S(3);

        public void AttachToolTips(ToolTip tips)
        {
            if (tips == null) return;
            foreach (var b in _buttons)
                if (b != null) tips.SetToolTip(b, "Phím " + b.Legend + ": chạm 1 lần để giữ cho thao tác kế tiếp, chạm 2 lần để khóa giữ, chạm thêm lần nữa để nhả");
        }

        public void RefreshState()
        {
            if (IsDisposed) return;
            for (int i = 0; i < _buttons.Length; i++)
            {
                if (_buttons[i] != null) _buttons[i].Highlight = _keys.ModeOf(i);
            }
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int x = 0;
            int width = ButtonWidth;
            int available = Width - Gap * (VuiKeySender.ModifierCount - 1);
            if (available < width * VuiKeySender.ModifierCount) width = Math.Max(Theme.S(30), available / VuiKeySender.ModifierCount);
            foreach (var b in _buttons)
            {
                if (b == null) continue;
                b.SetBounds(x, 0, width, Height);
                x += width + Gap;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _keys.StateChanged -= _changedHandler;
            base.Dispose(disposing);
        }
    }
}
