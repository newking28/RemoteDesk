using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class SessionForm
    {
        private static readonly QualityPreset[] QualityOrder =
        {
            QualityPreset.Auto,
            QualityPreset.High,
            QualityPreset.Balanced,
            QualityPreset.Fast,
            QualityPreset.Lossless
        };

        private static readonly int[] FpsChoices = { 10, 15, 24, 30, 60 };
        private static readonly int[] ScaleChoices = { 100, 75, 50 };

        private static readonly QuickApp[] QuickApps =
        {
            new QuickApp("Notepad (soạn văn bản)", "notepad.exe"),
            new QuickApp("Command Prompt (cmd)", "cmd.exe"),
            new QuickApp("PowerShell", "powershell.exe"),
            new QuickApp("Trình quản lý tác vụ", "taskmgr.exe"),
            new QuickApp("File Explorer (quản lý tệp)", "explorer.exe"),
            new QuickApp("Control Panel (bảng điều khiển)", "control.exe"),
            new QuickApp("Cài đặt Windows", "ms-settings:"),
            new QuickApp("Trình quản lý thiết bị", "devmgmt.msc"),
            new QuickApp("Máy tính (Calculator)", "calc.exe"),
            new QuickApp("Paint", "mspaint.exe")
        };

        private sealed class QuickApp
        {
            public QuickApp(string label, string file)
            {
                Label = label;
                File = file;
            }

            public string Label { get; }
            public string File { get; }
        }

        private bool SessionAlive
        {
            get
            {
                var session = _session;
                return session != null && !session.IsEnded && !_ended;
            }
        }

        private static ToolStripMenuItem AddAction(ToolStripItemCollection items, string text, string glyph, Action onClick, bool enabled, string shortcutText = null)
        {
            var item = Theme.AddItem(items, text, glyph, onClick, shortcutText);
            item.Enabled = enabled;
            return item;
        }

        private void BuildModifierMenu(ToolStripItemCollection items)
        {
            bool enabled = _inputAllowed;
            VuiMenus.AddInfo(items, "Chạm 1 lần: giữ cho thao tác kế tiếp; chạm lần nữa: khóa giữ");
            for (int i = 0; i < VuiKeySender.ModifierCount; i++)
            {
                int index = i;
                var mode = _keys.ModeOf(i);
                string text = VuiKeySender.ModifierNames[i];
                if (mode != VuiModifierMode.Off) text += " (" + VuiKeySender.DescribeMode(mode) + ")";
                VuiMenus.AddToggle(items, text, mode != VuiModifierMode.Off, Wrap(() => _keys.TapModifier(index)), enabled);
            }
            if (_keys.AnyHeld)
            {
                Theme.AddSeparator(items);
                Theme.AddItem(items, "Nhả tất cả phím đang giữ (" + _keys.HeldText() + ")", Glyphs.Close, Wrap(() => _keys.ReleaseAll(true)));
            }
        }

        private void BuildMouseMenu(ToolStripItemCollection items)
        {
            var session = _session;
            bool alive = SessionAlive;
            bool input = _inputAllowed;
            bool controlMode = session != null && session.Mode == ConnectMode.Control;
            TouchMode touch;
            bool leftLocked;
            bool rightArmed;
            bool showCursor;
            _leftLockItem = null;
            _rightArmItem = null;
            try
            {
                touch = _view.TouchMode;
                leftLocked = _view.LeftButtonLocked;
                rightArmed = _view.RightClickArmed;
                showCursor = _view.ShowRemoteCursor;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được trạng thái khung xem: " + ex.Message);
                touch = TouchMode.DirectMouse;
                leftLocked = false;
                rightArmed = false;
                showCursor = true;
            }
            bool nativeSupported = session != null && session.HasCapability(Caps.TouchInjection);
            if (controlMode)
            {
                VuiMenus.AddInfo(items, "Chế độ cảm ứng");
                VuiMenus.AddRadio(items, "Chạm trực tiếp (chạm đâu nhấp đó)", touch == TouchMode.DirectMouse, Wrap(() => SetTouchMode(TouchMode.DirectMouse)));
                VuiMenus.AddRadio(items, "Touchpad (di ngón tay để di chuyển con trỏ)", touch == TouchMode.Touchpad, Wrap(() => SetTouchMode(TouchMode.Touchpad)));
                VuiMenus.AddRadio(items, nativeSupported ? "Cảm ứng gốc (truyền cảm ứng)" : "Cảm ứng gốc (máy kia không hỗ trợ)", touch == TouchMode.NativeTouch,
                    Wrap(() => SetTouchMode(TouchMode.NativeTouch)), nativeSupported);
                Theme.AddSeparator(items);
                _rightArmItem = AddAction(items, "Nhấp chuột phải ở lần chạm tới", Glyphs.Mouse, Wrap(ArmRightClick), input);
                _rightArmItem.Checked = rightArmed;
                _leftLockItem = VuiMenus.AddToggle(items, "Giữ chuột trái để kéo thả", leftLocked, Wrap(ToggleLeftLock), input);
                AddAction(items, "Nhấp đúp", null, Wrap(() => ClickAtCursor(MouseMsg.ButtonLeft, true)), input);
                AddAction(items, "Nhấp chuột giữa", null, Wrap(() => ClickAtCursor(MouseMsg.ButtonMiddle, false)), input);
                AddAction(items, "Nhấp chuột phải tại con trỏ", null, Wrap(() => ClickAtCursor(MouseMsg.ButtonRight, false)), input);
                AddAction(items, "Cuộn lên", Glyphs.Up, Wrap(() => ScrollAtCursor(ScrollStep)), input);
                AddAction(items, "Cuộn xuống", Glyphs.Down, Wrap(() => ScrollAtCursor(-ScrollStep)), input);
                Theme.AddSeparator(items);
            }
            VuiMenus.AddToggle(items, "Hiện con trỏ máy kia", showCursor, Wrap(ToggleRemoteCursor));
            Theme.AddItem(items, "Hướng dẫn cử chỉ cảm ứng...", HelpGlyph, Wrap(ShowGestureHelp));
            if (controlMode)
            {
                Theme.AddSeparator(items);
                var options = session.Options;
                bool viewOnly = options != null && options.ViewOnly;
                VuiMenus.AddToggle(items, "Chế độ chỉ xem (không gửi thao tác)", viewOnly, Wrap(() => SetViewOnly(!viewOnly)), alive);
                if (alive && !session.HasPermission(Perm.Control)) VuiMenus.AddInfo(items, "Máy kia chưa cho phép điều khiển");
            }
        }

        private void BuildClipboardMenu(ToolStripItemCollection items)
        {
            var session = _session;
            bool alive = SessionAlive;
            bool available = alive && session.Clipboard != null;
            bool permitted = available && session.HasPermission(Perm.Clipboard);
            var options = session?.Options;
            bool auto = options != null && options.ClipboardSync;
            VuiMenus.AddToggle(items, "Tự động đồng bộ clipboard", auto && permitted, Wrap(() => SetClipboardAuto(!auto)), permitted);
            AddAction(items, "Gửi clipboard của tôi sang máy kia", Glyphs.Upload, Wrap(SendClipboardNow), permitted);
            AddAction(items, "Lấy clipboard từ máy kia", Glyphs.Download, Wrap(RequestRemoteClipboard), permitted);
            if (available && !permitted) VuiMenus.AddInfo(items, "Máy kia không cho phép dùng chung clipboard");
            Theme.AddSeparator(items);
            AddAction(items, "Gõ nội dung clipboard của tôi vào máy kia", Glyphs.Keyboard, Wrap(TypeLocalClipboard), _inputAllowed);
            AddAction(items, "Gửi văn bản...", Glyphs.Send, Wrap(SendTextDialog), _inputAllowed);
        }

        private void BuildMonitorMenu(ToolStripItemCollection items)
        {
            var session = _session;
            bool alive = SessionAlive;
            var monitors = session?.MonitorList;
            var options = session?.Options;
            int current = options != null ? options.MonitorIndex : 0;
            int count = 0;
            if (monitors != null)
            {
                var snapshot = new List<MonitorInfo>(monitors);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var monitor = snapshot[i];
                    if (monitor == null) continue;
                    int index = monitor.Index;
                    string label = "Màn hình " + (i + 1) + (monitor.Primary ? " (chính)" : "");
                    string text = label + " — " + monitor.Width + "×" + monitor.Height;
                    VuiMenus.AddRadio(items, text, current == index, Wrap(() => SelectMonitor(index, label)), alive);
                    count++;
                }
                if (count > 1) VuiMenus.AddRadio(items, "Tất cả màn hình", current < 0, Wrap(() => SelectMonitor(-1, "Tất cả màn hình")), alive);
            }
            if (count == 0) VuiMenus.AddInfo(items, "Chưa có thông tin màn hình của máy kia");
            Theme.AddSeparator(items);
            AddAction(items, "Làm mới hình ảnh", Glyphs.Refresh, Wrap(RefreshImage), alive);
        }

        private void BuildQualityMenu(ToolStripItemCollection items)
        {
            bool alive = SessionAlive;
            var options = _session?.Options;
            foreach (var preset in QualityOrder)
            {
                var value = preset;
                VuiMenus.AddRadio(items, ModeText.DescribeQuality(value), options != null && options.Quality == value, Wrap(() => SetQuality(value)), alive);
            }
            Theme.AddSeparator(items);
            int currentFps = options != null ? options.MaxFps : 30;
            var fps = Theme.AddSubMenu(items, "Tốc độ khung hình: " + currentFps + " FPS", null);
            fps.Enabled = alive;
            foreach (int choice in FpsChoices)
            {
                int value = choice;
                VuiMenus.AddRadio(fps.DropDownItems, value + " khung hình/giây", currentFps == value, Wrap(() => SetFps(value)), alive);
            }
            int currentScale = options != null ? options.ScalePercent : 100;
            var scale = Theme.AddSubMenu(items, "Độ phân giải: " + currentScale + "%", null);
            scale.Enabled = alive;
            foreach (int choice in ScaleChoices)
            {
                int value = choice;
                VuiMenus.AddRadio(scale.DropDownItems, value + "%" + (value == 100 ? " (gốc)" : ""), currentScale == value, Wrap(() => SetScalePercent(value)), alive);
            }
            VuiMenus.AddToggle(items, "Đen trắng (tiết kiệm băng thông)", options != null && options.Grayscale, Wrap(ToggleGrayscale), alive);
        }

        private void BuildZoomMenu(ToolStripItemCollection items)
        {
            ViewScaleMode mode;
            float zoom;
            try
            {
                mode = _view.ScaleMode;
                zoom = _view.ZoomFactor;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được mức thu phóng: " + ex.Message);
                mode = ViewScaleMode.Fit;
                zoom = 0f;
            }
            VuiMenus.AddRadio(items, "Vừa khung", mode == ViewScaleMode.Fit, Wrap(() => SetScaleMode(ViewScaleMode.Fit)));
            VuiMenus.AddRadio(items, "Kích thước thật (100%)", mode == ViewScaleMode.Actual, Wrap(() => SetScaleMode(ViewScaleMode.Actual)));
            VuiMenus.AddRadio(items, "Kéo giãn", mode == ViewScaleMode.Stretch, Wrap(() => SetScaleMode(ViewScaleMode.Stretch)));
            if (mode == ViewScaleMode.Zoom && zoom > 0f) VuiMenus.AddRadio(items, "Đang phóng " + (int)Math.Round(zoom * 100f) + "%", true, null);
            Theme.AddSeparator(items);
            Theme.AddItem(items, "Phóng to", Glyphs.ZoomIn, Wrap(ZoomIn));
            Theme.AddItem(items, "Thu nhỏ", Glyphs.ZoomOut, Wrap(ZoomOut));
        }

        private void BuildToolsMenu(ToolStripItemCollection items)
        {
            var session = _session;
            bool alive = SessionAlive;
            bool tools = alive && session.HasPermission(Perm.Tools);
            bool control = _inputAllowed;
            AddAction(items, "Thông tin hệ thống", Glyphs.Info, Wrap(ShowSysInfo), tools);
            AddAction(items, "Quản lý tiến trình", ProcessGlyph, Wrap(ShowProcesses), tools);
            AddAction(items, "Chạy lệnh / mở ứng dụng...", Glyphs.CommandPrompt, Wrap(RunCommandDialog), tools);
            var quick = Theme.AddSubMenu(items, "Mở nhanh", OpenAppGlyph);
            quick.Enabled = tools;
            foreach (var app in QuickApps)
            {
                var target = app;
                Theme.AddItem(quick.DropDownItems, target.Label, null, Wrap(() => RunRemoteCommand(target.File, "", target.Label)), target.File);
            }
            if (alive && !tools) VuiMenus.AddInfo(items, "Máy kia không cho phép dùng công cụ hệ thống");
            Theme.AddSeparator(items);
            AddAction(items, "Gửi Ctrl+Alt+Del", Glyphs.Shield, Wrap(SendCtrlAltDelFromMenu), control || tools, "Ctrl + Alt + Del");
            AddAction(items, "Khóa máy", Glyphs.Lock, Wrap(LockRemote), control || tools, "Win + L");
            AddAction(items, "Đăng xuất...", null, Wrap(() => ConfirmSystemAction(SystemActionMsg.Logoff)), tools);
            AddAction(items, "Khởi động lại...", Glyphs.Refresh, Wrap(() => ConfirmSystemAction(SystemActionMsg.Restart)), tools);
            AddAction(items, "Tắt máy...", Glyphs.Power, Wrap(() => ConfirmSystemAction(SystemActionMsg.Shutdown)), tools);
            AddAction(items, "Ngủ...", SleepGlyph, Wrap(() => ConfirmSystemAction(SystemActionMsg.Sleep)), tools);
        }
    }
}
