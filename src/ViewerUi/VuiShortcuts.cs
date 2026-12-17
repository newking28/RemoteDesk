using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class VuiShortcut
    {
        public VuiShortcut(string description, string glyph, params ushort[] keys)
        {
            Description = description;
            Glyph = glyph;
            Keys = keys ?? new ushort[0];
        }

        public string Description { get; }
        public string Glyph { get; }
        public ushort[] Keys { get; }
        public string ComboText => VirtualKey.ComboText(Keys);
    }

    internal sealed class VuiShortcutActions
    {
        public Action<IList<ushort>> Run;
        public Action<ushort> Tap;
        public Func<IList<CustomShortcut>> Custom;
        public Action AddCustom;
        public Action<CustomShortcut> RemoveCustom;
        public Action ReleaseHeld;
        public Func<string> HeldText;
        public Func<Action, Action> Wrap;
    }

    internal static class VuiShortcuts
    {
        public static readonly VuiShortcut Copy = new VuiShortcut("Sao chép", Glyphs.Copy, VirtualKey.Control, VirtualKey.C);
        public static readonly VuiShortcut Paste = new VuiShortcut("Dán", Glyphs.Paste, VirtualKey.Control, VirtualKey.V);
        public static readonly VuiShortcut Cut = new VuiShortcut("Cắt", Glyphs.Cut, VirtualKey.Control, VirtualKey.X);
        public static readonly VuiShortcut Undo = new VuiShortcut("Hoàn tác", Glyphs.Undo, VirtualKey.Control, VirtualKey.Z);
        public static readonly VuiShortcut Redo = new VuiShortcut("Làm lại", Glyphs.Redo, VirtualKey.Control, VirtualKey.Y);
        public static readonly VuiShortcut SelectAll = new VuiShortcut("Chọn tất cả", Glyphs.SelectAll, VirtualKey.Control, VirtualKey.A);
        public static readonly VuiShortcut AltTab = new VuiShortcut("Chuyển cửa sổ", null, VirtualKey.Menu, VirtualKey.Tab);
        public static readonly VuiShortcut CtrlAltDel = new VuiShortcut("Màn hình bảo mật (Ctrl+Alt+Del)", Glyphs.Shield, VirtualKey.Control, VirtualKey.Menu, VirtualKey.Delete);
        public static readonly VuiShortcut StartMenu = new VuiShortcut("Mở menu Start", null, VirtualKey.LWin);

        public static readonly VuiShortcut[] Favorites = { Copy, Paste, Cut, Undo, SelectAll, AltTab, CtrlAltDel, StartMenu };

        public static readonly VuiShortcut[] EditShortcuts =
        {
            Copy,
            Paste,
            Cut,
            Undo,
            Redo,
            SelectAll,
            new VuiShortcut("Lưu", Glyphs.Save, VirtualKey.Control, VirtualKey.S),
            new VuiShortcut("Tìm kiếm", Glyphs.Search, VirtualKey.Control, VirtualKey.F),
            new VuiShortcut("In", null, VirtualKey.Control, VirtualKey.P),
            new VuiShortcut("Tạo mới / cửa sổ mới", Glyphs.Add, VirtualKey.Control, VirtualKey.N),
            new VuiShortcut("Mở tab mới", null, VirtualKey.Control, VirtualKey.T),
            new VuiShortcut("Đóng tab", Glyphs.Close, VirtualKey.Control, VirtualKey.W),
            new VuiShortcut("Mở lại tab vừa đóng", Glyphs.History, VirtualKey.Control, VirtualKey.Shift, VirtualKey.T),
            new VuiShortcut("Cửa sổ ẩn danh / thư mục mới", Glyphs.NewFolder, VirtualKey.Control, VirtualKey.Shift, VirtualKey.N)
        };

        public static readonly VuiShortcut[] SystemShortcuts =
        {
            CtrlAltDel,
            new VuiShortcut("Trình quản lý tác vụ (Task Manager)", null, VirtualKey.Control, VirtualKey.Shift, VirtualKey.Escape),
            AltTab,
            new VuiShortcut("Đóng cửa sổ / ứng dụng", Glyphs.Close, VirtualKey.Menu, VirtualKey.F4),
            StartMenu,
            new VuiShortcut("Hiện màn hình nền", null, VirtualKey.LWin, VirtualKey.D),
            new VuiShortcut("Mở File Explorer", Glyphs.Folder, VirtualKey.LWin, VirtualKey.E),
            new VuiShortcut("Hộp thoại Run", Glyphs.CommandPrompt, VirtualKey.LWin, VirtualKey.R),
            new VuiShortcut("Khóa máy", Glyphs.Lock, VirtualKey.LWin, VirtualKey.L),
            new VuiShortcut("Xem các cửa sổ (Task View)", null, VirtualKey.LWin, VirtualKey.Tab),
            new VuiShortcut("Cài đặt Windows", Glyphs.Settings, VirtualKey.LWin, VirtualKey.I),
            new VuiShortcut("Menu nhanh hệ thống", null, VirtualKey.LWin, VirtualKey.X),
            new VuiShortcut("Chụp một vùng màn hình", Glyphs.Camera, VirtualKey.LWin, VirtualKey.Shift, VirtualKey.S),
            new VuiShortcut("Chụp toàn màn hình (PrtSc)", Glyphs.Camera, VirtualKey.Snapshot),
            new VuiShortcut("Menu chuột phải", null, VirtualKey.Shift, VirtualKey.F10),
            new VuiShortcut("Làm mới", Glyphs.Refresh, VirtualKey.F5)
        };

        public static readonly ushort[] SingleKeys =
        {
            VirtualKey.Escape, VirtualKey.Return, VirtualKey.Tab, VirtualKey.Back, VirtualKey.Delete, VirtualKey.Insert,
            VirtualKey.Home, VirtualKey.End, VirtualKey.Prior, VirtualKey.Next,
            VirtualKey.Left, VirtualKey.Up, VirtualKey.Right, VirtualKey.Down, VirtualKey.Space
        };

        public static readonly ushort[] OtherKeys =
        {
            VirtualKey.Apps, VirtualKey.Capital, VirtualKey.NumLock, VirtualKey.Scroll, VirtualKey.Pause,
            VirtualKey.VolumeUp, VirtualKey.VolumeDown, VirtualKey.VolumeMute,
            VirtualKey.MediaPlayPause, VirtualKey.MediaNext, VirtualKey.MediaPrev, VirtualKey.MediaStop
        };

        public static string DescribeKey(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.Escape: return "Esc — Thoát / hủy";
                case VirtualKey.Return: return "Enter — Xác nhận / xuống dòng";
                case VirtualKey.Tab: return "Tab — Chuyển ô";
                case VirtualKey.Back: return "Backspace — Xóa lùi";
                case VirtualKey.Delete: return "Delete — Xóa";
                case VirtualKey.Insert: return "Insert — Chèn / ghi đè";
                case VirtualKey.Home: return "Home — Về đầu dòng";
                case VirtualKey.End: return "End — Về cuối dòng";
                case VirtualKey.Prior: return "Page Up — Lên một trang";
                case VirtualKey.Next: return "Page Down — Xuống một trang";
                case VirtualKey.Left: return "Mũi tên trái";
                case VirtualKey.Up: return "Mũi tên lên";
                case VirtualKey.Right: return "Mũi tên phải";
                case VirtualKey.Down: return "Mũi tên xuống";
                case VirtualKey.Space: return "Phím cách (Space)";
                case VirtualKey.Apps: return "Phím Menu (chuột phải)";
                case VirtualKey.Capital: return "Caps Lock — Bật/tắt chữ hoa";
                case VirtualKey.NumLock: return "Num Lock";
                case VirtualKey.Scroll: return "Scroll Lock";
                case VirtualKey.Pause: return "Pause / Break";
                case VirtualKey.VolumeUp: return "Tăng âm lượng";
                case VirtualKey.VolumeDown: return "Giảm âm lượng";
                case VirtualKey.VolumeMute: return "Tắt / bật tiếng";
                case VirtualKey.MediaPlayPause: return "Phát / tạm dừng";
                case VirtualKey.MediaNext: return "Bài kế tiếp";
                case VirtualKey.MediaPrev: return "Bài trước";
                case VirtualKey.MediaStop: return "Dừng phát";
                default: return VirtualKey.Name(vk);
            }
        }

        public static void BuildMenu(ToolStripItemCollection items, VuiShortcutActions actions)
        {
            if (items == null || actions == null) return;
            string held = actions.HeldText?.Invoke();
            if (!string.IsNullOrEmpty(held))
            {
                var release = Theme.AddItem(items, "Nhả các phím đang giữ (" + held + ")", Glyphs.Close, Wrap(actions, actions.ReleaseHeld));
                release.Font = Theme.Font(11f, FontStyle.Bold);
                Theme.AddSeparator(items);
            }
            foreach (var shortcut in Favorites) AddShortcutItem(items, shortcut, actions);
            Theme.AddSeparator(items);
            var edit = Theme.AddSubMenu(items, "Chỉnh sửa", Glyphs.Edit);
            foreach (var shortcut in EditShortcuts) AddShortcutItem(edit.DropDownItems, shortcut, actions);
            var system = Theme.AddSubMenu(items, "Hệ thống", Glyphs.Computer);
            foreach (var shortcut in SystemShortcuts) AddShortcutItem(system.DropDownItems, shortcut, actions);
            var single = Theme.AddSubMenu(items, "Phím đơn", Glyphs.Keyboard);
            BuildSingleKeysMenu(single.DropDownItems, actions);
            var custom = Theme.AddSubMenu(items, "Tùy chỉnh", Glyphs.Star);
            BuildCustomMenu(custom.DropDownItems, actions);
        }

        public static void BuildSingleKeysMenu(ToolStripItemCollection items, VuiShortcutActions actions)
        {
            foreach (ushort vk in SingleKeys) AddKeyItem(items, vk, actions);
            Theme.AddSeparator(items);
            var functionKeys = Theme.AddSubMenu(items, "F1 – F12", null);
            for (int i = 0; i < 12; i++)
            {
                ushort vk = (ushort)(VirtualKey.F1 + i);
                Theme.AddItem(functionKeys.DropDownItems, "F" + (i + 1), null, Wrap(actions, () => actions.Tap(vk)), VirtualKey.Name(vk));
            }
            var others = Theme.AddSubMenu(items, "Phím khác", null);
            foreach (ushort vk in OtherKeys) AddKeyItem(others.DropDownItems, vk, actions);
        }

        public static void BuildCustomMenu(ToolStripItemCollection items, VuiShortcutActions actions)
        {
            var list = actions.Custom?.Invoke() ?? new List<CustomShortcut>();
            int count = 0;
            foreach (var custom in list)
            {
                if (custom == null || custom.Keys == null || custom.Keys.Length == 0) continue;
                var keys = custom.Keys;
                string label = string.IsNullOrWhiteSpace(custom.Label) ? VirtualKey.ComboText(keys) : custom.Label;
                Theme.AddItem(items, label, null, Wrap(actions, () => actions.Run(keys)), VirtualKey.ComboText(keys));
                count++;
            }
            if (count == 0)
            {
                var empty = Theme.AddItem(items, "(Chưa có phím tắt tùy chỉnh)", null, null);
                empty.Enabled = false;
            }
            Theme.AddSeparator(items);
            Theme.AddItem(items, "Thêm phím tắt...", Glyphs.Add, Wrap(actions, actions.AddCustom));
            if (count > 0 && actions.RemoveCustom != null)
            {
                var remove = Theme.AddSubMenu(items, "Xóa phím tắt", Glyphs.Delete);
                foreach (var custom in list)
                {
                    if (custom == null || custom.Keys == null || custom.Keys.Length == 0) continue;
                    var target = custom;
                    string label = string.IsNullOrWhiteSpace(custom.Label) ? VirtualKey.ComboText(custom.Keys) : custom.Label;
                    Theme.AddItem(remove.DropDownItems, label, null, Wrap(actions, () => actions.RemoveCustom(target)), VirtualKey.ComboText(custom.Keys));
                }
            }
        }

        private static void AddShortcutItem(ToolStripItemCollection items, VuiShortcut shortcut, VuiShortcutActions actions)
        {
            var keys = shortcut.Keys;
            Theme.AddItem(items, shortcut.Description, shortcut.Glyph, Wrap(actions, () => actions.Run(keys)), shortcut.ComboText);
        }

        private static void AddKeyItem(ToolStripItemCollection items, ushort vk, VuiShortcutActions actions)
        {
            Theme.AddItem(items, DescribeKey(vk), null, Wrap(actions, () => actions.Tap(vk)), VirtualKey.Name(vk));
        }

        private static Action Wrap(VuiShortcutActions actions, Action action)
        {
            if (action == null) return null;
            return actions.Wrap != null ? actions.Wrap(action) : action;
        }
    }

    internal static class VuiShortcutEditor
    {
        private sealed class KeyChoice
        {
            public KeyChoice(ushort vk, string text)
            {
                Vk = vk;
                Text = text;
            }

            public ushort Vk { get; }
            public string Text { get; }
            public override string ToString() => Text;
        }

        public static CustomShortcut Show(IWin32Window owner)
        {
            using (var form = new Form())
            {
                Theme.ApplyForm(form);
                form.Text = "Thêm phím tắt tùy chỉnh";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.ShowInTaskbar = false;
                form.KeyPreview = true;
                form.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                int pad = Theme.S(16);
                int contentWidth = Theme.S(460);
                int y = Theme.S(14);

                var modifiersLabel = Theme.MakeLabel("1. Chọn phím bổ trợ (có thể chọn nhiều phím):", Theme.Normal);
                modifiersLabel.Location = new Point(pad, y);
                form.Controls.Add(modifiersLabel);
                y += Theme.S(28);

                var modifierButtons = new FlatButton[VuiKeySender.ModifierCount];
                int gap = Theme.S(8);
                int modWidth = (contentWidth - gap * (VuiKeySender.ModifierCount - 1)) / VuiKeySender.ModifierCount;
                for (int i = 0; i < VuiKeySender.ModifierCount; i++)
                {
                    var b = new FlatButton
                    {
                        Text = VuiKeySender.ModifierNames[i],
                        Kind = FlatKind.Secondary,
                        IsToggle = true,
                        Font = Theme.Font(11f, FontStyle.Bold),
                        Bounds = new Rectangle(pad + i * (modWidth + gap), y, modWidth, Theme.S(46))
                    };
                    modifierButtons[i] = b;
                    form.Controls.Add(b);
                }
                y += Theme.S(58);

                var keyLabel = Theme.MakeLabel("2. Chọn phím chính (có thể bỏ trống nếu chỉ dùng phím bổ trợ):", Theme.Normal);
                keyLabel.Location = new Point(pad, y);
                form.Controls.Add(keyLabel);
                y += Theme.S(28);

                var keyList = new ListBox
                {
                    DrawMode = DrawMode.OwnerDrawFixed,
                    ItemHeight = Theme.S(34),
                    IntegralHeight = false,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = Theme.Medium,
                    Bounds = new Rectangle(pad, y, contentWidth, Theme.S(214))
                };
                keyList.Items.Add(new KeyChoice(0, "(Không có phím chính)"));
                foreach (ushort vk in VirtualKey.SelectableKeys)
                {
                    string description = VuiShortcuts.DescribeKey(vk);
                    string name = VirtualKey.Name(vk);
                    keyList.Items.Add(new KeyChoice(vk, description == name ? name : name + "   ·   " + description));
                }
                keyList.SelectedIndex = 0;
                keyList.DrawItem += (s, e) =>
                {
                    if (e.Index < 0 || e.Index >= keyList.Items.Count) return;
                    bool selected = (e.State & DrawItemState.Selected) != 0;
                    using (var back = new SolidBrush(selected ? Theme.AccentLight : Theme.Surface)) e.Graphics.FillRectangle(back, e.Bounds);
                    var choice = (KeyChoice)keyList.Items[e.Index];
                    var textRect = new Rectangle(e.Bounds.X + Theme.S(10), e.Bounds.Y, Math.Max(1, e.Bounds.Width - Theme.S(14)), e.Bounds.Height);
                    TextRenderer.DrawText(e.Graphics, choice.Text, keyList.Font, textRect, selected ? Theme.Accent : Theme.Text,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                };
                form.Controls.Add(keyList);
                y += keyList.Height + Theme.S(12);

                var nameLabel = Theme.MakeLabel("3. Tên hiển thị (không bắt buộc):", Theme.Normal);
                nameLabel.Location = new Point(pad, y);
                form.Controls.Add(nameLabel);
                y += Theme.S(26);

                var nameBox = new TextBox { Font = Theme.Medium, MaxLength = 40, Bounds = new Rectangle(pad, y, contentWidth, Theme.S(30)) };
                form.Controls.Add(nameBox);
                y += Theme.S(42);

                var preview = new Label
                {
                    AutoSize = false,
                    Font = Theme.Font(11f, FontStyle.Bold),
                    ForeColor = Theme.Accent,
                    Bounds = new Rectangle(pad, y, contentWidth, Theme.S(26)),
                    TextAlign = ContentAlignment.MiddleLeft
                };
                form.Controls.Add(preview);
                y += Theme.S(34);

                var ok = new FlatButton { Text = "Lưu phím tắt", Kind = FlatKind.Primary, Size = Theme.S(150, 42) };
                var cancel = new FlatButton { Text = "Hủy", Kind = FlatKind.Secondary, Size = Theme.S(110, 42) };
                ok.Location = new Point(pad + contentWidth - ok.Width, y);
                cancel.Location = new Point(ok.Left - Theme.S(10) - cancel.Width, y);
                form.Controls.Add(ok);
                form.Controls.Add(cancel);
                form.ClientSize = new Size(contentWidth + pad * 2, y + ok.Height + Theme.S(16));

                List<ushort> CollectKeys()
                {
                    var keys = new List<ushort>(5);
                    for (int i = 0; i < VuiKeySender.ModifierCount; i++)
                    {
                        if (modifierButtons[i].Checked) keys.Add(VuiKeySender.ModifierKeys[i]);
                    }
                    if (keyList.SelectedItem is KeyChoice choice && choice.Vk != 0) keys.Add(choice.Vk);
                    return keys;
                }

                void UpdatePreview()
                {
                    var keys = CollectKeys();
                    preview.ForeColor = Theme.Accent;
                    preview.Text = keys.Count == 0 ? "Tổ hợp: (chưa chọn phím nào)" : "Tổ hợp: " + VirtualKey.ComboText(keys);
                }

                foreach (var b in modifierButtons) b.CheckedChanged += (s, e) => UpdatePreview();
                keyList.SelectedIndexChanged += (s, e) => UpdatePreview();
                UpdatePreview();

                CustomShortcut result = null;
                ok.Click += (s, e) =>
                {
                    var keys = CollectKeys();
                    if (keys.Count == 0)
                    {
                        preview.ForeColor = Theme.Danger;
                        preview.Text = "Hãy chọn ít nhất một phím.";
                        return;
                    }
                    string label = (nameBox.Text ?? "").Trim();
                    if (label.Length == 0) label = VirtualKey.ComboText(keys);
                    result = new CustomShortcut { Label = label, Keys = keys.ToArray() };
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
                        e.SuppressKeyPress = true;
                        cancel.PerformClick();
                    }
                    else if (e.KeyCode == Keys.Enter && !keyList.Focused)
                    {
                        e.SuppressKeyPress = true;
                        ok.PerformClick();
                    }
                };
                form.ShowDialog(owner);
                return result;
            }
        }
    }
}
