using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class VuiToolbarEntry
    {
        public string Text;
        public string Glyph;
        public Control Control;
        public FlatButton Button;
        public ContextMenuStrip Menu;
        public int Priority;
        public bool Pinned;
        public bool Hidden;
        public int Width;
        public bool InOverflow;
        public Action<ToolStripItemCollection> BuildMenu;
        public Action Activate;
        public Func<bool> IsChecked;
        public Func<string> MenuText;
    }

    internal sealed class VuiToolbar : Control
    {
        private readonly List<VuiToolbarEntry> _entries = new List<VuiToolbarEntry>();
        private readonly FlatButton _more;
        private readonly ContextMenuStrip _moreMenu;
        private readonly List<ContextMenuStrip> _menus = new List<ContextMenuStrip>();
        private bool _arranging;
        private int _openMenus;

        public VuiToolbar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Theme.DarkBar;
            ForeColor = Theme.DarkText;
            _moreMenu = CreateMenu(BuildOverflowMenu);
            _more = CreateToolbarButton("Thêm", Glyphs.More, true);
            _more.DropDownMenu = _moreMenu;
            _more.Visible = false;
            Controls.Add(_more);
        }

        public event Action MenuOpened;
        public event Action MenuClosed;

        public static int BarHeight => Theme.S(58);

        public bool AnyMenuOpen => _openMenus > 0;

        public FlatButton MoreButton => _more;

        public Action<ToolStripItemCollection> ExtraOverflowItems { get; set; }

        public IEnumerable<VuiToolbarEntry> Entries => _entries;

        public static FlatButton CreateToolbarButton(string text, string glyph, bool dropDown)
        {
            return new FlatButton
            {
                Text = text ?? "",
                Glyph = glyph,
                GlyphOnTop = !string.IsNullOrEmpty(text),
                GlyphSize = 15f,
                Kind = FlatKind.Toolbar,
                ShowDropArrow = dropDown,
                Font = Theme.Small,
                Radius = 6
            };
        }

        public static int MeasureButtonWidth(string text, bool dropDown)
        {
            if (string.IsNullOrEmpty(text)) return Theme.S(40);
            int textWidth = TextRenderer.MeasureText(text, Theme.Small).Width;
            int width = Math.Max(Theme.S(56), textWidth + Theme.S(14));
            if (dropDown) width += Theme.S(14);
            return width;
        }

        public ContextMenuStrip CreateMenu(Action<ToolStripItemCollection> build)
        {
            var menu = Theme.CreateMenu();
            menu.Opening += (s, e) =>
            {
                VuiMenus.Clear(menu.Items);
                try
                {
                    build?.Invoke(menu.Items);
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi dựng menu", ex);
                }
                e.Cancel = menu.Items.Count == 0;
            };
            menu.Opened += (s, e) =>
            {
                _openMenus++;
                MenuOpened?.Invoke();
            };
            menu.Closed += (s, e) =>
            {
                if (_openMenus > 0) _openMenus--;
                MenuClosed?.Invoke();
            };
            _menus.Add(menu);
            return menu;
        }

        public void CloseMenus()
        {
            if (_menus.Count == 0) return;
            foreach (var menu in _menus.ToArray())
            {
                if (menu == null || menu.IsDisposed || !menu.Visible) continue;
                try
                {
                    menu.Close(ToolStripDropDownCloseReason.CloseCalled);
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đóng được menu: " + ex.Message);
                }
            }
        }

        public VuiToolbarEntry AddButton(string text, string glyph, int priority, Action onClick, bool pinned = false)
        {
            var button = CreateToolbarButton(text, glyph, false);
            var entry = new VuiToolbarEntry
            {
                Text = text,
                Glyph = glyph,
                Control = button,
                Button = button,
                Priority = priority,
                Pinned = pinned,
                Width = MeasureButtonWidth(text, false),
                Activate = onClick
            };
            if (onClick != null) button.Click += (s, e) => onClick();
            AddEntry(entry);
            return entry;
        }

        public VuiToolbarEntry AddDropDown(string text, string glyph, int priority, Action<ToolStripItemCollection> build)
        {
            var button = CreateToolbarButton(text, glyph, true);
            var menu = CreateMenu(build);
            button.DropDownMenu = menu;
            var entry = new VuiToolbarEntry
            {
                Text = text,
                Glyph = glyph,
                Control = button,
                Button = button,
                Menu = menu,
                Priority = priority,
                Width = MeasureButtonWidth(text, true),
                BuildMenu = build
            };
            AddEntry(entry);
            return entry;
        }

        public VuiToolbarEntry AddCustom(Control control, int width, int priority, string text, string glyph, Action<ToolStripItemCollection> buildOverflow)
        {
            var entry = new VuiToolbarEntry
            {
                Text = text,
                Glyph = glyph,
                Control = control,
                Priority = priority,
                Width = width,
                BuildMenu = buildOverflow
            };
            AddEntry(entry);
            return entry;
        }

        public void SetEntryText(VuiToolbarEntry entry, string text, bool remeasure)
        {
            if (entry == null || entry.Button == null) return;
            entry.Text = text;
            if (entry.Button.Text == text) return;
            entry.Button.Text = text;
            if (remeasure)
            {
                entry.Width = MeasureButtonWidth(text, entry.Button.ShowDropArrow);
                Arrange();
            }
        }

        public void SetEntryHidden(VuiToolbarEntry entry, bool hidden)
        {
            if (entry == null || entry.Hidden == hidden) return;
            entry.Hidden = hidden;
            Arrange();
        }

        public void SetEntryPriority(VuiToolbarEntry entry, int priority)
        {
            if (entry == null || entry.Priority == priority) return;
            entry.Priority = priority;
            Arrange();
        }

        public void Arrange()
        {
            if (_arranging || Width <= 0 || Parent == null) return;
            _arranging = true;
            try
            {
                int pad = Theme.S(6);
                int gap = Theme.S(3);
                int top = Theme.S(4);
                int height = Math.Max(Theme.S(30), Height - Theme.S(8));
                int right = Width - pad;
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    var entry = _entries[i];
                    if (!entry.Pinned) continue;
                    entry.InOverflow = false;
                    if (entry.Hidden)
                    {
                        entry.Control.Visible = false;
                        continue;
                    }
                    right -= entry.Width;
                    entry.Control.SetBounds(right, top, entry.Width, height);
                    entry.Control.Visible = true;
                    right -= gap;
                }
                int available = right - pad;
                int total = 0;
                int count = 0;
                foreach (var entry in _entries)
                {
                    if (entry.Pinned) continue;
                    entry.InOverflow = false;
                    if (entry.Hidden) continue;
                    total += entry.Width;
                    count++;
                }
                total += gap * Math.Max(0, count - 1);
                int moreWidth = MeasureButtonWidth(_more.Text, true);
                bool overflow = total > available;
                if (overflow)
                {
                    available -= moreWidth + gap;
                    while (total > available)
                    {
                        VuiToolbarEntry victim = null;
                        for (int i = _entries.Count - 1; i >= 0; i--)
                        {
                            var candidate = _entries[i];
                            if (candidate.Pinned || candidate.Hidden || candidate.InOverflow) continue;
                            if (victim == null || candidate.Priority < victim.Priority) victim = candidate;
                        }
                        if (victim == null) break;
                        victim.InOverflow = true;
                        total -= victim.Width + gap;
                    }
                    while (true)
                    {
                        VuiToolbarEntry best = null;
                        foreach (var candidate in _entries)
                        {
                            if (!candidate.InOverflow || candidate.Pinned || candidate.Hidden) continue;
                            if (total + gap + candidate.Width > available) continue;
                            if (best == null || candidate.Priority > best.Priority) best = candidate;
                        }
                        if (best == null) break;
                        best.InOverflow = false;
                        total += best.Width + gap;
                    }
                }
                int x = pad;
                foreach (var entry in _entries)
                {
                    if (entry.Pinned) continue;
                    if (entry.Hidden || entry.InOverflow)
                    {
                        entry.Control.Visible = false;
                        continue;
                    }
                    entry.Control.SetBounds(x, top, entry.Width, height);
                    entry.Control.Visible = true;
                    x += entry.Width + gap;
                }
                if (overflow)
                {
                    _more.SetBounds(x, top, moreWidth, height);
                    _more.Visible = true;
                }
                else
                {
                    _more.Visible = false;
                }
            }
            finally
            {
                _arranging = false;
            }
        }

        public List<VuiToolbarEntry> OverflowEntries()
        {
            var list = new List<VuiToolbarEntry>();
            foreach (var entry in _entries)
            {
                if (entry.InOverflow && !entry.Hidden) list.Add(entry);
            }
            return list;
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var pen = new Pen(Color.FromArgb(48, 51, 60)))
                g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var menu in _menus)
                {
                    try
                    {
                        VuiMenus.Clear(menu.Items);
                        menu.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Không giải phóng được menu: " + ex.Message);
                    }
                }
                _menus.Clear();
            }
            base.Dispose(disposing);
        }

        private void AddEntry(VuiToolbarEntry entry)
        {
            _entries.Add(entry);
            if (entry.Control.Parent != this) Controls.Add(entry.Control);
            Arrange();
        }

        private void BuildOverflowMenu(ToolStripItemCollection items)
        {
            foreach (var entry in _entries)
            {
                if (!entry.InOverflow || entry.Hidden) continue;
                string text = entry.MenuText?.Invoke() ?? entry.Text;
                bool enabled = entry.Control.Enabled;
                if (entry.BuildMenu != null)
                {
                    var sub = Theme.AddSubMenu(items, text, entry.Glyph);
                    sub.Enabled = enabled;
                    if (enabled)
                    {
                        try
                        {
                            entry.BuildMenu(sub.DropDownItems);
                        }
                        catch (Exception ex)
                        {
                            Log.Error("Lỗi dựng menu con", ex);
                        }
                    }
                    if (sub.DropDownItems.Count == 0) sub.Enabled = false;
                }
                else if (entry.Activate != null)
                {
                    var activate = entry.Activate;
                    var item = Theme.AddItem(items, text, entry.Glyph, activate);
                    item.Enabled = enabled;
                    if (entry.IsChecked != null) item.Checked = entry.IsChecked();
                    if (entry.Button != null && !string.IsNullOrEmpty(entry.Button.Badge)) item.ShortcutKeyDisplayString = entry.Button.Badge;
                }
            }
            if (ExtraOverflowItems != null)
            {
                if (items.Count > 0) Theme.AddSeparator(items);
                ExtraOverflowItems(items);
            }
        }
    }

    internal static class VuiMenus
    {
        public static void Clear(ToolStripItemCollection items)
        {
            if (items == null || items.Count == 0) return;
            var list = new ToolStripItem[items.Count];
            items.CopyTo(list, 0);
            items.Clear();
            foreach (var item in list) DisposeItem(item);
        }

        public static ToolStripMenuItem AddRadio(ToolStripItemCollection items, string text, bool isChecked, Action onClick, bool enabled = true)
        {
            var item = Theme.AddItem(items, text, null, onClick);
            item.Checked = isChecked;
            item.Enabled = enabled;
            if (isChecked) item.Font = Theme.Font(11f, FontStyle.Bold);
            return item;
        }

        public static ToolStripMenuItem AddToggle(ToolStripItemCollection items, string text, bool isChecked, Action onClick, bool enabled = true)
        {
            var item = Theme.AddItem(items, text, null, onClick);
            item.Checked = isChecked;
            item.Enabled = enabled;
            return item;
        }

        public static ToolStripMenuItem AddInfo(ToolStripItemCollection items, string text)
        {
            var item = Theme.AddItem(items, text, null, null);
            item.Enabled = false;
            return item;
        }

        private static void DisposeItem(ToolStripItem item)
        {
            if (item is ToolStripDropDownItem dropDown && dropDown.HasDropDownItems) Clear(dropDown.DropDownItems);
            try
            {
                item.Image = null;
                item.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("Không giải phóng được mục menu: " + ex.Message);
            }
        }
    }
}
