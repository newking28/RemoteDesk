using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class SessionForm
    {
        private const int RecorderFps = 10;
        private const int UserBusyMs = 8000;
        private const int ScrollStep = 360;
        private const int MaxChatTextChars = 20000;
        private const int MaxChatSenderChars = 64;
        private const int MaxPendingChats = 200;
        private const int ChatBatchLimit = 20;
        private const int ChatDrainIntervalMs = 250;
        private const int ChatNoticeIntervalMs = 3000;
        private const int ChatDropNoticeIntervalMs = 10000;

        private static readonly string[] ExecutableExtensions = { ".exe", ".bat", ".cmd", ".com", ".msc", ".cpl", ".lnk", ".ps1", ".vbs", ".msi" };

        private readonly object _chatGate = new object();
        private readonly Queue<PendingChat> _chatQueue = new Queue<PendingChat>();
        private bool _chatDrainQueued;
        private int _chatDropped;
        private int _chatDropLogged;
        private int _chatDroppedUnreported;
        private int _chatBadgePending;
        private bool _chatBatching;
        private int _chatUnnotified;
        private string _chatNoticeSender;
        private string _chatNoticeText;
        private long _lastChatDrainMs = long.MinValue / 2;
        private long _lastChatNoticeMs = long.MinValue / 2;
        private long _lastChatDropNoticeMs = long.MinValue / 2;
        private ChatForm _chat;
        private FileTransferForm _filesForm;
        private SysInfoForm _sysInfoForm;
        private ProcessForm _processForm;
        private ScreenRecorder _recorder;
        private Task _recorderStopTask = Task.CompletedTask;
        private string _lastCommand = "";

        private void ToggleKeyboard() => SetKeyboardVisible(!_keyboardVisible, true);

        private void SetKeyboardVisible(bool visible, bool persist)
        {
            var session = _session;
            if (visible && (session == null || session.Mode != ConnectMode.Control)) visible = false;
            bool changed = _keyboardVisible != visible;
            _keyboardVisible = visible;
            if (_keyboardEntry.Button != null) _keyboardEntry.Button.Checked = visible;
            if (!visible) _keyboard.ReleaseHeldKey();
            ArrangeChildren();
            if (changed && persist && _config != null && _config.KeyboardPanelVisible != visible)
            {
                _config.KeyboardPanelVisible = visible;
                SaveConfig();
            }
        }

        private void TapKey(ushort vk)
        {
            _keys.PressKey(vk);
            _keys.ReleaseKey(vk);
        }

        private void AddCustomShortcut()
        {
            var shortcut = VuiShortcutEditor.Show(this);
            if (shortcut == null || shortcut.Keys == null || shortcut.Keys.Length == 0) return;
            _settings.CustomShortcuts.Add(shortcut);
            SaveConfig();
            _keyboard.SetCustomShortcuts(_settings.CustomShortcuts);
            ShowToast("Đã thêm phím tắt \"" + DescribeShortcut(shortcut) + "\"", 3000);
        }

        private void RemoveCustomShortcut(CustomShortcut shortcut)
        {
            if (shortcut == null) return;
            string label = DescribeShortcut(shortcut);
            string combo = VirtualKey.ComboText(shortcut.Keys ?? new ushort[0]);
            if (!VuiConfirm.Ask(this, "Xóa phím tắt", "Xóa phím tắt \"" + label + "\" (" + combo + ")?", "Xóa", true)) return;
            if (!_settings.CustomShortcuts.Remove(shortcut)) return;
            SaveConfig();
            _keyboard.SetCustomShortcuts(_settings.CustomShortcuts);
            ShowToast("Đã xóa phím tắt \"" + label + "\"", 2500);
        }

        private static string DescribeShortcut(CustomShortcut shortcut)
        {
            if (!string.IsNullOrWhiteSpace(shortcut.Label)) return shortcut.Label.Trim();
            return VirtualKey.ComboText(shortcut.Keys ?? new ushort[0]);
        }

        private void SaveConfig()
        {
            if (_config == null) return;
            try
            {
                _config.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Không lưu được cài đặt", ex);
                ShowToast("Không lưu được cài đặt: " + ex.Message, 5000);
            }
        }

        private bool RequireInput()
        {
            string reason = InputBlockedReason();
            if (reason == null) return true;
            ShowToast(reason, 3000);
            return false;
        }

        private bool RequireAlive()
        {
            var session = _session;
            if (session != null && !session.IsEnded && !_ended) return true;
            ShowToast("Phiên đã kết thúc", 2500);
            return false;
        }

        private void SetTouchMode(TouchMode mode)
        {
            var session = _session;
            if (mode == TouchMode.NativeTouch && (session == null || !session.HasCapability(Caps.TouchInjection)))
            {
                ShowToast("Máy kia không hỗ trợ chế độ Cảm ứng gốc", 3500);
                return;
            }
            _view.TouchMode = mode;
            switch (mode)
            {
                case TouchMode.Touchpad:
                    ShowToast("Touchpad: di ngón tay để di chuyển con trỏ, chạm để nhấp", 3500);
                    break;
                case TouchMode.NativeTouch:
                    ShowToast("Cảm ứng gốc: thao tác chạm được truyền nguyên vẹn sang máy kia", 3500);
                    break;
                default:
                    ShowToast("Chạm trực tiếp: chạm để nhấp, chạm giữ để nhấp chuột phải", 3500);
                    break;
            }
        }

        private void ArmRightClick()
        {
            if (_view.RightClickArmed)
            {
                _view.DisarmRightClick();
                if (!_view.RightClickArmed) ShowToast("Đã hủy nhấp chuột phải ở lần chạm tới", 2500);
                RefreshMouseState();
                return;
            }
            if (!RequireInput()) return;
            _view.ArmRightClick();
            if (_view.RightClickArmed) ShowToast("Chạm hoặc nhấp vào vị trí cần nhấp chuột phải", 3000);
            else ShowToast("Chưa bật được nhấp chuột phải: đang ở chế độ chỉ xem", 3500);
            RefreshMouseState();
        }

        private void ToggleLeftLock()
        {
            if (!RequireInput()) return;
            bool wanted = !_view.LeftButtonLocked;
            _view.LeftButtonLocked = wanted;
            bool locked = _view.LeftButtonLocked;
            if (locked == wanted) ShowToast(locked ? "Đang giữ chuột trái: di chuyển để kéo, chọn lại mục này để thả" : "Đã thả chuột trái", 3500);
            else if (wanted) ShowToast("Chưa giữ được chuột trái: " + (_view.HasFrame ? "chưa có hình hoặc đang ở chế độ chỉ xem" : "chưa có hình ảnh từ máy kia"), 4000);
            else ShowToast("Chưa thả được chuột trái, hãy thử lại", 3500);
            RefreshMouseState();
        }

        private void ClickAtCursor(byte button, bool doubleClick)
        {
            if (!RequireInput()) return;
            _view.ClickAtCursor(button, doubleClick);
            _keys.OnRemoteAction();
        }

        private void ScrollAtCursor(int delta)
        {
            if (!RequireInput()) return;
            _view.ScrollAtCursor(delta, false);
            _keys.OnRemoteAction();
        }

        private void ToggleRemoteCursor()
        {
            bool on = !_view.ShowRemoteCursor;
            _view.ShowRemoteCursor = on;
            ShowToast(on ? "Đang hiện con trỏ của máy kia" : "Đã ẩn con trỏ của máy kia", 2000);
        }

        private void ShowGestureHelp()
        {
            using (var form = new VuiGestureHelpForm(_view.TouchMode))
                form.ShowDialog(this);
        }

        private void SetViewOnly(bool on)
        {
            if (!RequireAlive()) return;
            var session = _session;
            if (session.Mode != ConnectMode.Control)
            {
                ShowToast("Phiên này chỉ cho phép xem màn hình", 3000);
                return;
            }
            if (on)
            {
                try { _view.LeftButtonLocked = false; }
                catch (Exception ex) { Log.Warn("Không nhả được chuột trái: " + ex.Message); }
                _keys.ReleaseAll(true);
                session.SendReleaseAll();
            }
            var options = (session.Options ?? new SessionOptionsMsg()).Clone();
            options.ViewOnly = on;
            session.ApplyOptions(options);
            UpdateUiState();
            UpdateStatus();
            ShowToast(on ? "Đã bật chế độ chỉ xem: thao tác của bạn sẽ không gửi sang máy kia" : "Đã tắt chế độ chỉ xem, bạn có thể điều khiển", 3500);
        }

        private bool ChangeOptions(Action<SessionOptionsMsg> change)
        {
            if (!RequireAlive()) return false;
            var session = _session;
            var options = (session.Options ?? new SessionOptionsMsg()).Clone();
            change(options);
            session.ApplyOptions(options);
            UpdateUiState();
            UpdateStatus();
            return true;
        }

        private void SetQuality(QualityPreset quality)
        {
            if (ChangeOptions(o => o.Quality = quality)) ShowToast("Chất lượng hình ảnh: " + ModeText.DescribeQuality(quality), 2000);
        }

        private void SetFps(int fps)
        {
            if (ChangeOptions(o => o.MaxFps = (byte)ClampInt(fps, 1, 60))) ShowToast("Tốc độ tối đa: " + fps + " khung hình/giây", 2000);
        }

        private void SetScalePercent(int percent)
        {
            if (ChangeOptions(o => o.ScalePercent = (byte)ClampInt(percent, 25, 100))) ShowToast("Độ phân giải truyền: " + percent + "%", 2000);
        }

        private void ToggleGrayscale()
        {
            var options = _session?.Options;
            bool on = options == null || !options.Grayscale;
            if (ChangeOptions(o => o.Grayscale = on)) ShowToast(on ? "Đã bật hình đen trắng (tiết kiệm băng thông)" : "Đã tắt hình đen trắng", 2000);
        }

        private void SelectMonitor(int index, string label)
        {
            if (ChangeOptions(o => o.MonitorIndex = index)) ShowToast("Đang hiển thị: " + label, 2000);
        }

        private void RefreshImage()
        {
            if (!RequireAlive()) return;
            _session.RequestKeyFrame();
            ShowToast("Đang làm mới hình ảnh...", 1500);
        }

        private void SetClipboardAuto(bool on)
        {
            if (RequireClipboard() == null) return;
            if (ChangeOptions(o => o.ClipboardSync = on)) ShowToast(on ? "Đã bật tự động đồng bộ clipboard" : "Đã tắt tự động đồng bộ clipboard", 2500);
        }

        private void SetScaleMode(ViewScaleMode mode)
        {
            if (mode == ViewScaleMode.Fit) _view.ResetView();
            else _view.ScaleMode = mode;
            UpdateZoomLabel();
        }

        private void ZoomIn()
        {
            _view.ZoomIn();
            UpdateZoomLabel();
        }

        private void ZoomOut()
        {
            _view.ZoomOut();
            UpdateZoomLabel();
        }

        private ClipboardSync RequireClipboard()
        {
            if (!RequireAlive()) return null;
            var session = _session;
            if (session.Clipboard == null)
            {
                ShowToast("Phiên này không hỗ trợ clipboard", 3000);
                return null;
            }
            if (!session.HasPermission(Perm.Clipboard))
            {
                ShowToast("Máy kia không cho phép dùng chung clipboard", 3500);
                return null;
            }
            return session.Clipboard;
        }

        private void SendClipboardNow()
        {
            var clipboard = RequireClipboard();
            if (clipboard == null) return;
            clipboard.SendNow();
            ShowToast("Đang gửi clipboard của bạn sang máy kia...", 2000);
        }

        private void RequestRemoteClipboard()
        {
            var clipboard = RequireClipboard();
            if (clipboard == null) return;
            clipboard.RequestRemote();
            ShowToast("Đang lấy clipboard từ máy kia...", 2000);
        }

        private void TypeLocalClipboard()
        {
            if (!RequireInput()) return;
            string text = ClipboardSync.GetLocalText();
            if (string.IsNullOrEmpty(text))
            {
                ShowToast("Clipboard của bạn không có văn bản", 3000);
                return;
            }
            SendTextConfirmed(text, "Gõ nội dung clipboard");
        }

        private void SendTextDialog()
        {
            if (!RequireInput()) return;
            string text = InputDialog.Show(this, "Gửi văn bản", "Nhập nội dung để gõ vào máy kia (hỗ trợ tiếng Việt, nhiều dòng):", "", true);
            if (string.IsNullOrEmpty(text)) return;
            SendTextConfirmed(text, "Gửi văn bản");
        }

        private void SendTextConfirmed(string text, string title)
        {
            if (text.Length > VuiKeySender.LargeTextThreshold)
            {
                string message = "Nội dung dài " + text.Length.ToString("N0", CultureInfo.CurrentCulture) + " ký tự nên việc gõ có thể mất một lúc.";
                if (text.Length > VuiKeySender.MaxTextChars) message += " Máy kia chỉ nhận tối đa 100.000 ký tự đầu tiên.";
                if (!VuiConfirm.Ask(this, title, message + " Tiếp tục?", "Gõ", false)) return;
            }
            if (!_keys.SendText(text, false)) return;
            if (_keys.LastTextTruncated) ShowToast(VuiKeySender.TruncatedTextMessage(false), 6000);
            else ShowToast("Đã gửi " + _keys.LastTextChars + " ký tự sang máy kia", 2000);
        }

        private string ResolveDownloadFolder()
        {
            string folder = _settings.DownloadFolder;
            if (!string.IsNullOrWhiteSpace(folder)) return folder;
            try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
            catch (Exception) { return ""; }
        }

        private static void ActivateChild(Form form)
        {
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            if (!form.Visible) form.Show();
            form.Activate();
        }

        private void ShowFileTransfer()
        {
            if (!RequireAlive()) return;
            var session = _session;
            if (session.Files == null || session.Mode == ConnectMode.ViewOnly)
            {
                ShowToast(session.Mode == ConnectMode.ViewOnly ? "Phiên chỉ xem không hỗ trợ truyền file" : "Phiên này không hỗ trợ truyền file", 3000);
                return;
            }
            if (!session.HasPermission(Perm.FileTransfer))
            {
                ShowToast("Máy kia không cho phép truyền file", 3500);
                return;
            }
            if (_filesForm != null && !_filesForm.IsDisposed)
            {
                ActivateChild(_filesForm);
                return;
            }
            var form = new FileTransferForm(session.Files, "Truyền file — " + DisplayName, ResolveDownloadFolder());
            form.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_filesForm, s)) _filesForm = null;
            };
            _filesForm = form;
            form.Show(this);
        }

        private void WireDragDrop()
        {
            foreach (var target in new Control[] { this, _view, _toolbar, _status })
            {
                target.AllowDrop = true;
                target.DragEnter += OnFilesDragOver;
                target.DragOver += OnFilesDragOver;
                target.DragDrop += OnFilesDragDrop;
            }
        }

        private string DropBlockedReason()
        {
            var session = _session;
            if (session == null || session.IsEnded || _ended) return "Phiên đã kết thúc";
            if (session.Mode == ConnectMode.ViewOnly) return "Phiên chỉ xem không hỗ trợ truyền file";
            if (session.Files == null) return "Phiên này không hỗ trợ truyền file";
            if (!session.HasPermission(Perm.FileTransfer)) return "Máy kia không cho phép truyền file";
            return null;
        }

        private static bool HasFileDrop(DragEventArgs e)
        {
            try { return e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop); }
            catch (Exception) { return false; }
        }

        private void OnFilesDragOver(object sender, DragEventArgs e)
        {
            e.Effect = HasFileDrop(e) && DropBlockedReason() == null ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnFilesDragDrop(object sender, DragEventArgs e)
        {
            if (!HasFileDrop(e)) return;
            string[] paths;
            try { paths = e.Data.GetData(DataFormats.FileDrop) as string[]; }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được danh sách tệp kéo thả: " + ex.Message);
                return;
            }
            if (paths == null || paths.Length == 0) return;
            string reason = DropBlockedReason();
            if (reason != null)
            {
                ShowToast(reason, 3500);
                return;
            }
            Guard(() => UploadDroppedFiles(paths));
        }

        private static string DescribeItems(List<string> paths)
        {
            if (paths.Count == 1)
            {
                string name = Path.GetFileName(paths[0].TrimEnd('\\', '/'));
                return "\"" + (string.IsNullOrEmpty(name) ? paths[0] : name) + "\"";
            }
            return paths.Count + " mục";
        }

        private void UploadDroppedFiles(string[] paths)
        {
            var session = _session;
            var files = session?.Files;
            if (files == null) return;
            var list = new List<string>(paths.Length);
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (File.Exists(path) || Directory.Exists(path)) list.Add(path);
            }
            if (list.Count == 0)
            {
                ShowToast("Không có tệp hợp lệ để gửi", 3000);
                return;
            }
            ShowToast("Đang chuẩn bị gửi " + DescribeItems(list) + " vào Màn hình nền của máy kia...", 3000);
            Task<FsListResultMsg> listing;
            try
            {
                listing = files.ListRemote("", false);
            }
            catch (Exception ex)
            {
                ShowToast("Không đọc được thư mục của máy kia: " + ex.Message, 6000);
                return;
            }
            listing.ContinueWith(task =>
            {
                string desktop = null;
                string error = null;
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null)
                {
                    if (!string.IsNullOrEmpty(task.Result.Error)) error = task.Result.Error;
                    desktop = FindRemoteDesktop(task.Result.Entries);
                }
                else if (task.IsFaulted)
                {
                    error = task.Exception?.GetBaseException().Message;
                }
                else
                {
                    error = "Yêu cầu đã bị hủy";
                }
                PostUi(() => FinishDroppedUpload(session, list, desktop, error));
            }, TaskScheduler.Default);
        }

        private void FinishDroppedUpload(ViewerSession session, List<string> paths, string desktop, string error)
        {
            if (!ReferenceEquals(session, _session) || session.IsEnded || _ended) return;
            if (string.IsNullOrEmpty(desktop))
            {
                ShowToast("Không tìm thấy thư mục Màn hình nền của máy kia" + (string.IsNullOrEmpty(error) ? "" : ": " + error), 7000);
                return;
            }
            try
            {
                session.Files.Upload(paths, desktop);
            }
            catch (Exception ex)
            {
                Log.Error("Không gửi được tệp kéo thả", ex);
                ShowToast("Không gửi được tệp: " + ex.Message, 7000);
                return;
            }
            ShowToast("Đang gửi " + DescribeItems(paths) + " vào Màn hình nền của máy kia", 4000);
        }

        private static string FindRemoteDesktop(List<FsEntry> entries)
        {
            if (entries == null) return null;
            foreach (var entry in entries)
            {
                if (entry == null || entry.Kind != FsEntry.KindSpecial || string.IsNullOrEmpty(entry.FullPath)) continue;
                string name = entry.Name ?? "";
                if (name.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Màn hình nền", StringComparison.OrdinalIgnoreCase) >= 0) return entry.FullPath;
            }
            foreach (var entry in entries)
            {
                if (entry == null || entry.Kind != FsEntry.KindSpecial || string.IsNullOrEmpty(entry.FullPath)) continue;
                if (entry.FullPath.TrimEnd('\\', '/').EndsWith("\\Desktop", StringComparison.OrdinalIgnoreCase)) return entry.FullPath;
            }
            return null;
        }

        private ChatForm EnsureChat()
        {
            if (_chat != null && !_chat.IsDisposed) return _chat;
            var chat = new ChatForm("Chat với " + DisplayName, _session?.MyName ?? "", SendChatText);
            chat.UnreadChanged += OnChatUnreadChanged;
            _chat = chat;
            if (_ended)
            {
                try { chat.SetConnected(false); }
                catch (Exception ex) { Log.Warn("Không cập nhật được cửa sổ chat: " + ex.Message); }
            }
            return chat;
        }

        private void SendChatText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var session = _session;
            if (session == null || session.IsEnded || _ended)
            {
                var chat = _chat;
                if (chat != null && !chat.IsDisposed) chat.AddSystemMessage("Không gửi được tin nhắn vì phiên đã kết thúc");
                return;
            }
            session.SendChat(text);
        }

        private void ShowChat()
        {
            var chat = EnsureChat();
            if (!chat.Visible) chat.Show(this);
            if (chat.WindowState == FormWindowState.Minimized) chat.WindowState = FormWindowState.Normal;
            chat.Activate();
            UpdateChatBadge();
        }

        private void EnqueueChat(SessionBinding b, ChatMsg message)
        {
            if (message == null || b.Detached || _closed) return;
            string text = CapChatText(message.Text);
            if (text.Length == 0) return;
            var item = new PendingChat(b, CleanChatSender(message.Sender), text, ChatTime(message.TimeUtcTicks));
            bool post = false;
            int dropped = 0;
            lock (_chatGate)
            {
                _chatQueue.Enqueue(item);
                while (_chatQueue.Count > MaxPendingChats)
                {
                    _chatQueue.Dequeue();
                    dropped++;
                }
                _chatDropped += dropped;
                if (!_chatDrainQueued)
                {
                    _chatDrainQueued = true;
                    post = true;
                }
            }
            if (dropped > 0 && Interlocked.Exchange(ref _chatDropLogged, 1) == 0)
                Log.Warn("Máy kia gửi tin nhắn chat quá nhanh, đã bỏ bớt các tin cũ chưa kịp hiển thị");
            if (post && !PostUi(ScheduleChatDrain))
            {
                lock (_chatGate) _chatDrainQueued = false;
            }
        }

        private void ScheduleChatDrain()
        {
            if (_closed || IsDisposed) return;
            long wait = _lastChatDrainMs + ChatDrainIntervalMs - Clock.NowMs;
            if (wait <= 0)
            {
                DrainChat();
                return;
            }
            _chatTimer.Stop();
            _chatTimer.Interval = (int)Math.Min(ChatDrainIntervalMs, wait);
            _chatTimer.Start();
        }

        private void OnChatTimerTick(object sender, EventArgs e)
        {
            _chatTimer.Stop();
            try { DrainChat(); }
            catch (Exception ex) { Log.Error("Lỗi hiển thị tin nhắn chat", ex); }
        }

        private void DrainChat()
        {
            _chatTimer.Stop();
            if (_closed || IsDisposed) return;
            _lastChatDrainMs = Clock.NowMs;
            var batch = new List<PendingChat>(ChatBatchLimit);
            bool more;
            int dropped;
            lock (_chatGate)
            {
                while (batch.Count < ChatBatchLimit && _chatQueue.Count > 0) batch.Add(_chatQueue.Dequeue());
                more = _chatQueue.Count > 0;
                _chatDrainQueued = more;
                dropped = _chatDropped;
                _chatDropped = 0;
            }
            if (more)
            {
                _chatTimer.Interval = ChatDrainIntervalMs;
                _chatTimer.Start();
            }
            _chatDroppedUnreported += dropped;
            ShowChatBatch(batch);
        }

        private void ShowChatBatch(List<PendingChat> batch)
        {
            var binding = _binding;
            ChatForm chat = null;
            int shown = 0;
            string sender = null;
            string text = null;
            _chatBatching = true;
            try
            {
                foreach (var item in batch)
                {
                    if (item.Binding != binding) continue;
                    if (chat == null)
                    {
                        chat = EnsureChat();
                        ReportDroppedChats(chat);
                    }
                    string name = item.Sender.Length > 0 ? item.Sender : DisplayName;
                    chat.AddMessage(name, item.Text, item.Time, false);
                    shown++;
                    sender = name;
                    text = item.Text;
                }
            }
            finally
            {
                _chatBatching = false;
            }
            if (shown == 0) return;
            _chatUnnotified += shown;
            _chatNoticeSender = sender;
            _chatNoticeText = text;
            FlushChatNotice();
            UpdateChatBadge();
            SetEnabled(_chatEntry, true);
        }

        private void ReportDroppedChats(ChatForm chat)
        {
            int dropped = _chatDroppedUnreported;
            if (dropped <= 0) return;
            long now = Clock.NowMs;
            if (now - _lastChatDropNoticeMs < ChatDropNoticeIntervalMs) return;
            _lastChatDropNoticeMs = now;
            _chatDroppedUnreported = 0;
            chat.AddSystemMessage("Đã bỏ qua " + dropped.ToString("N0", CultureInfo.CurrentCulture) + " tin nhắn cũ vì máy kia gửi quá nhanh");
        }

        private void FlushChatNotice()
        {
            if (_chatUnnotified <= 0 || _closed || IsDisposed) return;
            var chat = _chat;
            if (chat == null || chat.IsDisposed || (chat.Visible && chat.WindowState != FormWindowState.Minimized))
            {
                ResetChatNotice();
                return;
            }
            long now = Clock.NowMs;
            if (now - _lastChatNoticeMs < ChatNoticeIntervalMs) return;
            int count = _chatUnnotified;
            string sender = _chatNoticeSender ?? DisplayName;
            string text = _chatNoticeText ?? "";
            ResetChatNotice();
            _lastChatNoticeMs = now;
            bool busy = Form.ActiveForm == this && now - _lastLocalInputMs < UserBusyMs;
            if (busy || WindowState == FormWindowState.Minimized)
            {
                ShowToast(DescribeIncomingChat(count, sender, text), 6000);
                return;
            }
            if (chat.Owner == null) chat.Owner = this;
            chat.ShowNoActivate();
        }

        private void ResetChatNotice()
        {
            _chatUnnotified = 0;
            _chatNoticeSender = null;
            _chatNoticeText = null;
        }

        private void ClearPendingChats()
        {
            lock (_chatGate)
            {
                _chatQueue.Clear();
                _chatDropped = 0;
            }
            ResetChatNotice();
        }

        internal static string DescribeIncomingChat(int count, string sender, string text)
        {
            if (count <= 1) return "Tin nhắn từ " + sender + ": " + Shorten(text, 80) + " (chạm nút Chat để trả lời)";
            return count.ToString("N0", CultureInfo.CurrentCulture) + " tin nhắn mới từ " + sender + " (chạm nút Chat để xem)";
        }

        internal static string CapChatText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            if (text.Length <= MaxChatTextChars) return text;
            int cut = MaxChatTextChars;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "…";
        }

        internal static string CleanChatSender(string sender)
        {
            if (string.IsNullOrWhiteSpace(sender)) return "";
            var builder = new StringBuilder(Math.Min(sender.Length, MaxChatSenderChars));
            int start = 0;
            while (start < sender.Length && char.IsWhiteSpace(sender[start])) start++;
            for (int i = start; i < sender.Length && builder.Length < MaxChatSenderChars; i++)
            {
                char c = sender[i];
                if (IsBidiControl(c)) continue;
                builder.Append(char.IsControl(c) ? ' ' : c);
            }
            if (builder.Length > 0 && char.IsHighSurrogate(builder[builder.Length - 1])) builder.Length--;
            return builder.ToString().Trim();
        }

        private static bool IsBidiControl(char c)
        {
            return (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069') || c == '\u200E' || c == '\u200F' || c == '\u061C';
        }

        private static DateTime ChatTime(long ticks)
        {
            if (ticks <= DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay) return DateTime.Now;
            try { return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(); }
            catch (ArgumentException) { return DateTime.Now; }
        }

        private static string Shorten(string text, int max)
        {
            string source = text ?? "";
            var builder = new StringBuilder(Math.Min(source.Length, max + 1));
            foreach (char c in source)
            {
                if (builder.Length > max) break;
                if (IsBidiControl(c)) continue;
                bool blank = char.IsControl(c) || char.IsWhiteSpace(c);
                if (blank && builder.Length == 0) continue;
                builder.Append(blank ? ' ' : c);
            }
            string flat = builder.ToString().TrimEnd();
            if (flat.Length <= max) return flat;
            int cut = max - 1;
            if (char.IsHighSurrogate(flat[cut - 1])) cut--;
            return flat.Substring(0, cut) + "…";
        }

        private void OnChatUnreadChanged()
        {
            if (_closed) return;
            if (InvokeRequired)
            {
                if (Interlocked.Exchange(ref _chatBadgePending, 1) == 0 && !PostUi(FlushChatBadge)) Interlocked.Exchange(ref _chatBadgePending, 0);
                return;
            }
            if (_chatBatching) return;
            UpdateChatBadge();
        }

        private void FlushChatBadge()
        {
            Interlocked.Exchange(ref _chatBadgePending, 0);
            UpdateChatBadge();
        }

        private void UpdateChatBadge()
        {
            if (_closed || IsDisposed || _chatEntry?.Button == null) return;
            int unread = 0;
            var chat = _chat;
            if (chat != null && !chat.IsDisposed)
            {
                try { unread = chat.UnreadCount; }
                catch (Exception) { unread = 0; }
            }
            string badge = unread <= 0 ? null : unread > 9 ? "9+" : unread.ToString(CultureInfo.InvariantCulture);
            if (_chatEntry.Button.Badge != badge) _chatEntry.Button.Badge = badge;
        }

        private bool RequireTools()
        {
            if (!RequireAlive()) return false;
            if (_session.HasPermission(Perm.Tools)) return true;
            ShowToast("Máy kia không cho phép dùng công cụ hệ thống", 3500);
            return false;
        }

        private void ShowSysInfo()
        {
            if (!RequireTools()) return;
            if (_sysInfoForm != null && !_sysInfoForm.IsDisposed)
            {
                ActivateChild(_sysInfoForm);
                return;
            }
            var form = new SysInfoForm(_session, "Thông tin hệ thống — " + DisplayName);
            form.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_sysInfoForm, s)) _sysInfoForm = null;
            };
            _sysInfoForm = form;
            form.Show(this);
        }

        private void ShowProcesses()
        {
            if (!RequireTools()) return;
            if (_processForm != null && !_processForm.IsDisposed)
            {
                ActivateChild(_processForm);
                return;
            }
            var form = new ProcessForm(_session, "Quản lý tiến trình — " + DisplayName);
            form.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_processForm, s)) _processForm = null;
            };
            _processForm = form;
            form.Show(this);
        }

        private void RunCommandDialog()
        {
            if (!RequireTools()) return;
            string input = InputDialog.Show(this, "Chạy lệnh / mở ứng dụng", "Nhập lệnh, tên chương trình hoặc địa chỉ web (ví dụ: notepad, cmd, control, https://...):", _lastCommand);
            if (input == null) return;
            input = input.Trim();
            if (input.Length == 0) return;
            _lastCommand = input;
            if (!SplitCommand(input, out string file, out string arguments))
            {
                ShowToast("Lệnh không hợp lệ", 3000);
                return;
            }
            RunRemoteCommand(file, arguments, input);
        }

        private void RunRemoteCommand(string file, string arguments, string label)
        {
            if (!RequireTools()) return;
            ShowToast("Đang chạy \"" + label + "\" trên máy kia...", 2500);
            _session.RunCommand(file, arguments).ContinueWith(task =>
            {
                var result = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                bool ok = result != null && result.Ok;
                string text;
                if (ok) text = string.IsNullOrEmpty(result.Message) ? "Đã chạy \"" + label + "\" trên máy kia" : result.Message;
                else text = "Không chạy được \"" + label + "\"" + (result != null && !string.IsNullOrEmpty(result.Message) ? ": " + result.Message : "");
                PostUi(() => ShowToast(text, ok ? 3500 : 7000));
            }, TaskScheduler.Default);
        }

        internal static bool SplitCommand(string text, out string file, out string arguments)
        {
            file = "";
            arguments = "";
            text = (text ?? "").Trim();
            if (text.Length == 0) return false;
            if (text[0] == '"')
            {
                int close = text.IndexOf('"', 1);
                if (close < 0)
                {
                    file = text.Substring(1).Trim();
                    return file.Length > 0;
                }
                file = text.Substring(1, close - 1).Trim();
                arguments = text.Substring(close + 1).Trim();
                return file.Length > 0;
            }
            if (text.IndexOf("://", StringComparison.Ordinal) > 0
                || text.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                file = text;
                return true;
            }
            if (text.IndexOf('\\') >= 0 || (text.Length > 1 && text[1] == ':'))
            {
                int bestEnd = -1;
                foreach (string extension in ExecutableExtensions)
                {
                    int index = text.IndexOf(extension, StringComparison.OrdinalIgnoreCase);
                    while (index >= 0)
                    {
                        int end = index + extension.Length;
                        if (end == text.Length || text[end] == ' ')
                        {
                            if (bestEnd < 0 || end < bestEnd) bestEnd = end;
                            break;
                        }
                        index = text.IndexOf(extension, end, StringComparison.OrdinalIgnoreCase);
                    }
                }
                if (bestEnd > 0)
                {
                    file = text.Substring(0, bestEnd).Trim();
                    arguments = bestEnd < text.Length ? text.Substring(bestEnd).Trim() : "";
                    return file.Length > 0;
                }
                file = text;
                return true;
            }
            int space = text.IndexOf(' ');
            if (space < 0)
            {
                file = text;
                return true;
            }
            file = text.Substring(0, space);
            arguments = text.Substring(space + 1).Trim();
            return file.Length > 0;
        }

        private void SendCtrlAltDelFromMenu()
        {
            if (!RequireAlive()) return;
            var session = _session;
            if (_inputAllowed)
            {
                _keys.Shortcut(VirtualKey.CtrlAltDel);
            }
            else if (session.HasPermission(Perm.Tools))
            {
                session.SendCombo(VirtualKey.Control, VirtualKey.Menu, VirtualKey.Delete);
            }
            else
            {
                ShowToast(InputBlockedReason() ?? "Máy kia chưa cho phép điều khiển", 3000);
                return;
            }
            ShowToast("Đang gửi Ctrl+Alt+Del...", 2000);
        }

        internal Func<VuiActionPrompt, bool> ConfirmHandler { get; set; }

        private void OnKeysLockRequested()
        {
            PostUi(() => Guard(LockRemote));
        }

        private void LockRemote()
        {
            if (!RequireAlive()) return;
            if (!_inputAllowed && !_session.HasPermission(Perm.Tools))
            {
                ShowToast(InputBlockedReason() ?? "Máy kia không cho phép dùng công cụ hệ thống", 3000);
                return;
            }
            RequestSystemAction(SystemActionMsg.Lock);
        }

        private void ConfirmSystemAction(byte action)
        {
            if (!RequireTools()) return;
            RequestSystemAction(action);
        }

        internal VuiActionPrompt PromptFor(byte action)
        {
            var session = _session;
            return VuiActionPrompt.For(action, session != null && session.HasCapability(Caps.SecureDesktop));
        }

        private void RequestSystemAction(byte action)
        {
            var prompt = PromptFor(action);
            if (prompt == null) return;
            if (prompt.Ask && !Confirm(prompt)) return;
            RunSystemAction(prompt);
        }

        private bool Confirm(VuiActionPrompt prompt)
        {
            var handler = ConfirmHandler;
            if (handler != null) return handler(prompt);
            return VuiConfirm.Ask(this, prompt.Title, prompt.Message, prompt.OkText, prompt.Danger);
        }

        private void RunSystemAction(VuiActionPrompt prompt)
        {
            if (!RequireAlive()) return;
            ShowToast(prompt.Pending, 2500);
            _session.SystemAction(prompt.Action).ContinueWith(task =>
            {
                var result = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                bool ok = result != null && result.Ok;
                string text;
                if (ok) text = string.IsNullOrEmpty(result.Message) ? prompt.Done : result.Message;
                else text = prompt.Failed + (result != null && !string.IsNullOrEmpty(result.Message) ? ": " + result.Message : "");
                PostUi(() => ShowToast(text, ok ? 4000 : 7000));
            }, TaskScheduler.Default);
        }

        private void TakeSnapshot()
        {
            var session = _session;
            var decoder = session?.Decoder;
            if (decoder == null || !HasImage(session))
            {
                ShowToast("Chưa có hình ảnh để chụp", 2500);
                return;
            }
            Bitmap bitmap;
            try { bitmap = decoder.Snapshot(); }
            catch (ObjectDisposedException) { bitmap = null; }
            if (bitmap == null)
            {
                ShowToast("Không chụp được ảnh màn hình", 3000);
                return;
            }
            bool copied = false;
            try
            {
                session.SuppressClipboardSync(3000);
                System.Windows.Forms.Clipboard.SetDataObject(bitmap, true, 5, 100);
                copied = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Không sao chép được ảnh chụp vào clipboard: " + ex.Message);
            }
            string path = BuildMediaPath(Environment.SpecialFolder.MyPictures, "png");
            Task.Run(() =>
            {
                string error = null;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    bitmap.Save(path, ImageFormat.Png);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Error("Không lưu được ảnh chụp", ex);
                }
                finally
                {
                    bitmap.Dispose();
                }
                string text = error == null
                    ? "Đã lưu ảnh chụp: " + path + (copied ? " (đã sao chép vào clipboard)" : "")
                    : "Không lưu được ảnh chụp: " + error + (copied ? " (ảnh đã được sao chép vào clipboard)" : "");
                PostUi(() => ShowToast(text, error == null ? 5000 : 8000));
            });
        }

        private void ToggleRecording()
        {
            if (_recorder != null)
            {
                StopRecording(null);
                return;
            }
            if (!RequireAlive()) return;
            var session = _session;
            var decoder = session.Decoder;
            if (decoder == null || !HasImage(session))
            {
                ShowToast("Chưa có hình ảnh để ghi", 2500);
                return;
            }
            if (!_recorderStopTask.IsCompleted)
            {
                ShowToast("Đang lưu bản ghi trước, vui lòng đợi giây lát", 3000);
                return;
            }
            string path = BuildMediaPath(Environment.SpecialFolder.MyVideos, "avi");
            ScreenRecorder recorder = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                recorder = new ScreenRecorder(decoder, path, RecorderFps);
                var created = recorder;
                created.Stopped += reason => PostUi(() => OnRecorderStopped(created, reason));
                created.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Không bắt đầu ghi hình được", ex);
                if (recorder != null)
                {
                    try { recorder.Dispose(); }
                    catch (Exception disposeError) { Log.Warn("Không giải phóng được bộ ghi hình: " + disposeError.Message); }
                }
                ShowToast("Không bắt đầu ghi hình được: " + ex.Message, 6000);
                UpdateUiState();
                return;
            }
            _recorder = recorder;
            ShowToast("Đang ghi hình vào " + path, 3500);
            UpdateUiState();
            UpdateStatus();
        }

        private void OnRecorderStopped(ScreenRecorder recorder, string reason)
        {
            if (!ReferenceEquals(_recorder, recorder)) return;
            StopRecording(string.IsNullOrEmpty(reason) ? "Đã dừng ghi hình" : reason);
        }

        private void StopRecording(string reason)
        {
            var recorder = _recorder;
            if (recorder == null) return;
            _recorder = null;
            string path = null;
            try { path = recorder.FilePath; }
            catch (Exception) { path = null; }
            var stopTask = Task.Run(() =>
            {
                try { recorder.Stop(); }
                catch (Exception ex) { Log.Error("Lỗi khi dừng ghi hình", ex); }
                try { recorder.Dispose(); }
                catch (Exception ex) { Log.Warn("Không giải phóng được bộ ghi hình: " + ex.Message); }
            });
            _recorderStopTask = stopTask;
            string prefix = string.IsNullOrEmpty(reason) ? "" : reason + ". ";
            string message = prefix + (string.IsNullOrEmpty(path) ? "Đã dừng ghi hình" : "Đã lưu video: " + path);
            stopTask.ContinueWith(task => PostUi(() => ShowToast(message, 6000)), TaskScheduler.Default);
            if (!_closed)
            {
                UpdateUiState();
                UpdateStatus();
            }
        }

        private string BuildMediaPath(Environment.SpecialFolder folder, string extension)
        {
            string root = null;
            try { root = Environment.GetFolderPath(folder); }
            catch (Exception) { root = null; }
            if (string.IsNullOrEmpty(root))
            {
                try { root = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }
                catch (Exception) { root = null; }
            }
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            string directory = Path.Combine(root, "RemoteDesk");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = SafeFileName(DisplayName) + "_" + stamp;
            string path = Path.Combine(directory, baseName + "." + extension);
            int counter = 2;
            while (File.Exists(path) && counter < 1000)
            {
                path = Path.Combine(directory, baseName + "_" + counter.ToString(CultureInfo.InvariantCulture) + "." + extension);
                counter++;
            }
            return path;
        }

        internal static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder((name ?? "").Length);
            foreach (char c in name ?? "")
                builder.Append(Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c);
            string result = builder.ToString().Trim().Trim('.').Trim();
            if (result.Length > 60) result = result.Substring(0, 60).Trim();
            return result.Length == 0 ? "RemoteDesk" : result;
        }

        private void CloseChildForms(bool includeChat)
        {
            _filesForm = CloseChild(_filesForm);
            _sysInfoForm = CloseChild(_sysInfoForm);
            _processForm = CloseChild(_processForm);
            if (!includeChat) return;
            var chat = _chat;
            _chat = null;
            if (chat == null) return;
            chat.UnreadChanged -= OnChatUnreadChanged;
            if (chat.IsDisposed) return;
            try { chat.Dispose(); }
            catch (Exception ex) { Log.Warn("Không đóng được cửa sổ chat: " + ex.Message); }
        }

        private static T CloseChild<T>(T form) where T : Form
        {
            if (form == null || form.IsDisposed) return null;
            try
            {
                form.Close();
                if (!form.IsDisposed) form.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("Không đóng được cửa sổ phụ: " + ex.Message);
            }
            return null;
        }
    }
}
