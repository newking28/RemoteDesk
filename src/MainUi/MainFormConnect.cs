using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class MainForm
    {
        internal const string OpenConnectionSettingsText = "Mở Cài đặt kết nối";
        internal const string OpenGeneralSettingsText = "Mở Cài đặt chung";

        private sealed class ConnectAttempt
        {
            public MainConnectRequest Request;
            public CancellationTokenSource Cts;
            public MainConnectingForm Dialog;
            public string Relay = "";
            public bool Abandoned;
        }

        private sealed class Outgoing
        {
            public int Id;
            public Form Window;
            public ViewerSession Session;
            public ViewerSession LastSession;
            public string Label;
            public string Target;
            public ConnectMode Mode;
            public DateTime OpenedUtc;
            public bool Ended;
            public bool Closing;
            public MainChatInbox Inbox;
            public long LastDropNoticeMs;
        }

        private readonly List<Outgoing> _outgoing = new List<Outgoing>();
        private ConnectAttempt _attempt;
        private int _nextOutgoingId;
        private string _pendingLabel;
        private string _pendingLabelTarget;
        private bool _settingTarget;

        private ConnectMode SelectedMode
        {
            get
            {
                switch (_modeSelector.SelectedIndex)
                {
                    case 1: return ConnectMode.ViewOnly;
                    case 2: return ConnectMode.FileTransfer;
                    case 3: return ConnectMode.Chat;
                    default: return ConnectMode.Control;
                }
            }
        }

        private string MyDisplayName() => string.IsNullOrWhiteSpace(_config.DisplayName) ? Environment.MachineName : _config.DisplayName.Trim();

        private void ConnectFromInputs()
        {
            if (_exiting) return;
            string target = _targetInput.Text;
            string label = null;
            if (_pendingLabel != null && MainText.SameTarget(_pendingLabelTarget, target)) label = _pendingLabel;
            var request = new MainConnectRequest
            {
                Target = target,
                Password = _passwordInput.Text,
                Mode = SelectedMode,
                Label = label,
                SaveToBook = _saveToBookCheck.Checked
            };
            StartConnect(request, true);
        }

        private void FocusPasswordOrConnect()
        {
            string error = MainConnector.ValidateTarget(_targetInput.Text, out string normalized);
            if (error != null)
            {
                ShowInputError(error, _targetInput);
                return;
            }
            if (_passwordInput.Text.Trim().Length > 0 || HasSavedPassword(normalized))
            {
                ConnectFromInputs();
                return;
            }
            bool keypadOpen = MainTouchKeypad.IsOpenFor(_targetInput.Box);
            FormatTargetInput();
            _passwordInput.FocusBox(true);
            if (keypadOpen) MainTouchKeypad.Open(_passwordInput.Box, _passwordInput, false, ConnectFromInputs);
        }

        private void ShowInputError(string message, MainInputBox input)
        {
            if (input != null && Visible)
            {
                input.FocusBox(true);
            }
            ShowToast(message);
        }

        private void ConnectToTarget(string target, string label, ConnectMode mode)
        {
            if (_exiting) return;
            string error = MainConnector.ValidateTarget(target, out string normalized);
            if (error != null)
            {
                ShowToast(error);
                return;
            }
            string saved = SavedPasswordFor(normalized);
            if (saved == null)
            {
                PrefillTarget(normalized, label);
                SelectMode(mode);
                bool touch = MainTouchState.RecentlyTouched;
                _passwordInput.FocusBox(true);
                if (touch) MainTouchKeypad.Open(_passwordInput.Box, _passwordInput, false, ConnectFromInputs);
                ShowToast("Nhập mật khẩu của " + (string.IsNullOrWhiteSpace(label) ? MainText.DisplayTarget(normalized) : label) + " rồi nhấn Kết nối");
                return;
            }
            var request = new MainConnectRequest
            {
                Target = normalized,
                Password = saved,
                Mode = mode,
                Label = label,
                SaveToBook = false,
                UsedSavedPassword = true
            };
            StartConnect(request, false);
        }

        private void SelectMode(ConnectMode mode)
        {
            switch (mode)
            {
                case ConnectMode.ViewOnly: _modeSelector.SelectedIndex = 1; break;
                case ConnectMode.FileTransfer: _modeSelector.SelectedIndex = 2; break;
                case ConnectMode.Chat: _modeSelector.SelectedIndex = 3; break;
                default: _modeSelector.SelectedIndex = 0; break;
            }
        }

        private void StartConnect(MainConnectRequest request, bool fromInputs)
        {
            if (_exiting || request == null) return;
            if (_attempt != null)
            {
                try { _attempt.Dialog?.Activate(); }
                catch { }
                ShowToast("Đang có một kết nối đang thực hiện.");
                return;
            }
            string error = MainConnector.ValidateTarget(request.Target, out string normalized);
            if (error != null)
            {
                ShowInputError(error, fromInputs ? _targetInput : null);
                return;
            }
            string myId = CurrentId();
            if (myId != null && IdGen.NormalizeId(normalized) == myId)
            {
                ShowInputError("Đây là ID của chính máy này. Hãy nhập ID của máy bạn muốn điều khiển.", fromInputs ? _targetInput : null);
                return;
            }
            string password = (request.Password ?? "").Trim();
            if (password.Length == 0)
            {
                string saved = SavedPasswordFor(normalized);
                if (!string.IsNullOrEmpty(saved))
                {
                    password = saved;
                    request.UsedSavedPassword = true;
                }
            }
            if (password.Length == 0)
            {
                if (!fromInputs) PrefillTarget(normalized, request.Label);
                ShowInputError("Vui lòng nhập mật khẩu của máy đối tác.", _passwordInput);
                return;
            }
            request.Target = normalized;
            request.Password = password;
            if (string.IsNullOrWhiteSpace(request.Label)) request.Label = LabelFor(normalized);
            if (fromInputs) FormatTargetInput();
            MainTouchKeypad.CloseCurrent();
            var attempt = new ConnectAttempt { Request = request, Cts = new CancellationTokenSource() };
            _attempt = attempt;
            try
            {
                attempt.Dialog = new MainConnectingForm(request.Label, MainText.DisplayTarget(normalized), ModeText.Describe(request.Mode));
                attempt.Dialog.CancelRequested += () => CancelAttempt(attempt);
                attempt.Dialog.ShowNear(Visible ? this : null);
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được hộp thoại kết nối", ex);
            }
            UpdateConnectState();
            string relay = (_config.RelayServer ?? "").Trim();
            attempt.Relay = relay;
            string myName = MyDisplayName();
            string viewerId = myId ?? "";
            var token = attempt.Cts.Token;
            Log.Info("Kết nối tới " + MainText.DisplayTarget(normalized) + " (" + ModeText.Describe(request.Mode) + ")");
            MainBackground.StartThread("kết nối tới máy khác", () =>
            {
                ViewerSession session = null;
                Exception failure = null;
                try
                {
                    session = MainConnector.Connect(request.Target, request.Password, request.Mode, relay, myName, viewerId, text => Ui.Post(() => ReportAttemptProgress(attempt, text)), token);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                Ui.Post(() => CompleteAttempt(attempt, session, failure));
            });
        }

        private void ReportAttemptProgress(ConnectAttempt attempt, string text)
        {
            if (_attempt != attempt || attempt.Abandoned) return;
            var dialog = attempt.Dialog;
            if (dialog != null && !dialog.IsDisposed) dialog.SetProgress(text);
        }

        private void CompleteAttempt(ConnectAttempt attempt, ViewerSession session, Exception failure)
        {
            try { attempt.Cts.Dispose(); }
            catch { }
            bool current = _attempt == attempt && !attempt.Abandoned && !_exiting && !IsDisposed;
            if (!current)
            {
                if (session != null) MainConnector.DisposeSessionAsync(session, "Đã hủy kết nối");
                return;
            }
            _attempt = null;
            CloseAttemptDialog(attempt);
            UpdateConnectState();
            if (session == null)
            {
                var root = MainConnector.Unwrap(failure);
                if (root is OperationCanceledException) return;
                Log.Warn("Kết nối tới " + MainText.DisplayTarget(attempt.Request.Target) + " thất bại: " + (root != null ? root.Message : "không rõ nguyên nhân"));
                ShowConnectError(attempt.Request, root, attempt.Relay);
                return;
            }
            try
            {
                OnConnected(attempt.Request, session);
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi khi mở phiên kết nối", ex);
                MainConnector.DisposeSessionAsync(session, "Lỗi mở phiên");
                MainMessageDialog.Notify(this, "Đã kết nối nhưng không mở được cửa sổ phiên", "Chi tiết: " + ex.Message, MainMessageKind.Error);
            }
        }

        private void CancelAttempt(ConnectAttempt attempt)
        {
            if (attempt == null || attempt.Abandoned) return;
            attempt.Abandoned = true;
            var cts = attempt.Cts;
            MainBackground.Run("hủy kết nối", () =>
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { Log.Warn("Không hủy được kết nối: " + ex.Message); }
            });
            if (_attempt == attempt) _attempt = null;
            CloseAttemptDialog(attempt);
            UpdateConnectState();
        }

        private void CancelCurrentAttempt() => CancelAttempt(_attempt);

        private static void CloseAttemptDialog(ConnectAttempt attempt)
        {
            var dialog = attempt.Dialog;
            attempt.Dialog = null;
            if (dialog == null || dialog.IsDisposed) return;
            try { dialog.CloseSilently(); }
            catch (Exception ex) { Log.Warn("Không đóng được hộp thoại kết nối: " + ex.Message); }
        }

        private void UpdateConnectState()
        {
            if (_exiting || IsDisposed) return;
            bool busy = _attempt != null;
            _connectButton.Enabled = !busy;
            _connectButton.Text = busy ? "Đang kết nối..." : "Kết nối";
        }

        private void ShowConnectError(MainConnectRequest request, Exception error, string relay)
        {
            string message = MainConnector.Describe(error);
            bool auth = error is AuthFailedException;
            if (auth && request.UsedSavedPassword) message += "\n\nMật khẩu đã lưu trong danh bạ có thể đã được đổi. Hãy nhập mật khẩu mới.";
            string title = "Không kết nối được tới " + (string.IsNullOrWhiteSpace(request.Label) ? MainText.DisplayTarget(request.Target) : request.Label);
            var kind = auth ? MainMessageKind.Warning : MainMessageKind.Error;
            bool openSettings = false;
            if (MainConnector.SuggestsConnectionSettings(error, request.Target, relay)) openSettings = OfferSettings(title, message, kind, OpenConnectionSettingsText);
            else MainMessageDialog.Notify(this, title, message, kind);
            if (_exiting || IsDisposed) return;
            if (auth)
            {
                if (!MainText.SameTarget(_targetInput.Text, request.Target)) PrefillTarget(request.Target, request.Label);
                SelectMode(request.Mode);
                if (Visible) _passwordInput.FocusBox(true);
            }
            if (openSettings) OpenSettings(MainSettingsForm.PageConnection);
        }

        private bool OfferSettings(string heading, string message, MainMessageKind kind, string buttonText)
        {
            var buttons = new[]
            {
                new MainMessageButton(MainMessageDialog.CloseText, DialogResult.Cancel),
                new MainMessageButton(buttonText, DialogResult.OK, FlatKind.Primary, Glyphs.Settings)
            };
            return MainMessageDialog.Show(this, heading, message, kind, buttons, 1, 0) == DialogResult.OK;
        }

        private void OnConnected(MainConnectRequest request, ViewerSession session)
        {
            string hostName = SafeHostName(session);
            RecordSuccessfulConnection(request, hostName);
            string label = BuildSessionLabel(request, hostName);
            bool opened;
            switch (request.Mode)
            {
                case ConnectMode.FileTransfer:
                    opened = OpenFileTransferWindow(request, session, label);
                    break;
                case ConnectMode.Chat:
                    opened = OpenChatWindow(request, session, label);
                    break;
                default:
                    opened = OpenSessionWindow(request, session, label);
                    break;
            }
            if (opened && MainText.SameTarget(_targetInput.Text, request.Target)) _passwordInput.Text = "";
            UpdateSessionIndicators();
            RebuildList();
        }

        private static string SafeHostName(ViewerSession session)
        {
            try
            {
                var info = session.Info;
                if (info != null) return MainText.MachineName(info.HostName);
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được thông tin máy kia: " + ex.Message);
            }
            return "";
        }

        private static string BuildSessionLabel(MainConnectRequest request, string hostName)
        {
            string display = MainText.DisplayTarget(request.Target);
            string label = request.Label;
            if (string.IsNullOrWhiteSpace(label) || label == display) label = string.IsNullOrWhiteSpace(hostName) ? display : hostName;
            return label.Trim();
        }

        private static ViewerSession SafeSessionOf(Form form)
        {
            try { return (form as SessionForm)?.Session; }
            catch { return null; }
        }

        private Outgoing RegisterOutgoing(Form window, ViewerSession session, MainConnectRequest request, string label)
        {
            var entry = new Outgoing
            {
                Id = ++_nextOutgoingId,
                Window = window,
                Session = session,
                LastSession = session,
                Label = label,
                Target = request.Target,
                Mode = request.Mode,
                OpenedUtc = DateTime.UtcNow
            };
            _outgoing.Add(entry);
            return entry;
        }

        private bool OpenSessionWindow(MainConnectRequest request, ViewerSession session, string label)
        {
            SessionForm form;
            try
            {
                form = new SessionForm(session, _config, label);
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cửa sổ điều khiển", ex);
                MainConnector.DisposeSessionAsync(session, "Không mở được cửa sổ điều khiển");
                MainMessageDialog.Notify(this, "Không mở được cửa sổ điều khiển", "Chi tiết: " + ex.Message, MainMessageKind.Error);
                return false;
            }
            string target = request.Target;
            string password = request.Password;
            var mode = request.Mode;
            try
            {
                form.ReconnectHandler = token => MainConnector.Connect(target, password, mode, Volatile.Read(ref _relaySnapshot), Volatile.Read(ref _nameSnapshot), Volatile.Read(ref _idSnapshot), null, token);
            }
            catch (Exception ex)
            {
                Log.Warn("Không bật được chức năng kết nối lại: " + ex.Message);
            }
            var entry = RegisterOutgoing(form, session, request, label);
            form.FormClosed += (s, e) =>
            {
                entry.Closing = true;
                entry.LastSession = SafeSessionOf(form) ?? entry.LastSession;
            };
            form.Disposed += (s, e) => OnOutgoingDisposed(entry);
            try
            {
                form.Show();
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được cửa sổ điều khiển", ex);
                form.Dispose();
                return false;
            }
            return true;
        }

        private bool OpenFileTransferWindow(MainConnectRequest request, ViewerSession session, string label)
        {
            FileTransferManager files = null;
            try { files = session.Files; }
            catch (Exception ex) { Log.Warn("Không lấy được trình truyền file: " + ex.Message); }
            if (files == null)
            {
                MainConnector.DisposeSessionAsync(session, "Không hỗ trợ truyền file");
                MainMessageDialog.Notify(this, "Không truyền file được", "Máy kia không hỗ trợ hoặc không cho phép truyền file.", MainMessageKind.Warning);
                return false;
            }
            FileTransferForm form;
            try
            {
                form = new FileTransferForm(files, "Truyền file — " + label, _config.DownloadFolder);
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cửa sổ truyền file", ex);
                MainConnector.DisposeSessionAsync(session, "Không mở được cửa sổ truyền file");
                MainMessageDialog.Notify(this, "Không mở được cửa sổ truyền file", "Chi tiết: " + ex.Message, MainMessageKind.Error);
                return false;
            }
            var entry = RegisterOutgoing(form, session, request, label);
            form.FormClosing += (s, e) => OnFileTransferClosing(entry, () => files.IsBusy, e);
            form.FormClosed += (s, e) => entry.Closing = true;
            form.Disposed += (s, e) => OnOutgoingDisposed(entry);
            session.Ended += reason => Ui.Post(() => OnOutgoingSessionEnded(entry, reason));
            try
            {
                form.Show();
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được cửa sổ truyền file", ex);
                form.Dispose();
                return false;
            }
            return true;
        }

        private void OnFileTransferClosing(Outgoing entry, Func<bool> transferring, FormClosingEventArgs e)
        {
            if (_exiting || entry.Ended || e.CloseReason != CloseReason.UserClosing) return;
            bool busy = false;
            try { busy = transferring(); }
            catch { }
            if (!busy) return;
            if (!MainMessageDialog.Confirm(entry.Window, "Đóng cửa sổ truyền file?", "Đang có tệp được truyền. Đóng cửa sổ sẽ hủy việc truyền và ngắt kết nối.", MainMessageKind.Warning, "Hủy truyền và đóng", FlatKind.Danger, false, "Tiếp tục truyền")) e.Cancel = true;
        }

        private bool OpenChatWindow(MainConnectRequest request, ViewerSession session, string label)
        {
            Outgoing entry = null;
            ChatForm chat;
            try
            {
                chat = new ChatForm("Chat với " + label, MyDisplayName(), text => SendOutgoingChat(entry, text));
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cửa sổ chat", ex);
                MainConnector.DisposeSessionAsync(session, "Không mở được cửa sổ chat");
                MainMessageDialog.Notify(this, "Không mở được cửa sổ chat", "Chi tiết: " + ex.Message, MainMessageKind.Error);
                return false;
            }
            entry = RegisterOutgoing(chat, session, request, label);
            var opened = entry;
            var inbox = new MainChatInbox("trò chuyện với " + label, (batch, dropped) => DeliverOutgoingChats(opened, batch, dropped));
            opened.Inbox = inbox;
            session.ChatReceived += message => QueueOutgoingChat(inbox, message);
            session.Ended += reason => Ui.Post(() => OnOutgoingSessionEnded(opened, reason));
            chat.VisibleChanged += (s, e) =>
            {
                if (chat.Visible || opened.Closing || chat.IsDisposed) return;
                opened.Closing = true;
                Ui.Post(() =>
                {
                    if (!chat.IsDisposed) chat.Dispose();
                });
            };
            chat.Disposed += (s, e) => OnOutgoingDisposed(opened);
            try
            {
                chat.AddSystemMessage("Đã kết nối tới " + label + ". Hãy bắt đầu trò chuyện.");
                chat.Show();
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được cửa sổ chat", ex);
                chat.Dispose();
                return false;
            }
            return true;
        }

        private void SendOutgoingChat(Outgoing entry, string text)
        {
            if (entry == null || string.IsNullOrWhiteSpace(text)) return;
            var chat = entry.Window as ChatForm;
            var session = entry.Session;
            if (session == null || session.IsEnded)
            {
                try { chat?.AddSystemMessage("Không gửi được tin nhắn: đã mất kết nối."); }
                catch { }
                return;
            }
            try { session.SendChat(text); }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được tin nhắn: " + ex.Message);
                try { chat?.AddSystemMessage("Không gửi được tin nhắn. Vui lòng thử lại."); }
                catch { }
            }
        }

        private static void QueueOutgoingChat(MainChatInbox inbox, ChatMsg message)
        {
            if (inbox == null || message == null) return;
            inbox.Add(new MainChatItem
            {
                Sender = MainText.StripBidi(message.Sender),
                Text = message.Text ?? "",
                Time = MainChatInbox.LocalTime(message.TimeUtcTicks)
            });
        }

        private void DeliverOutgoingChats(Outgoing entry, List<MainChatItem> batch, ICollection<long> dropped)
        {
            if (_exiting || entry.Window.IsDisposed) return;
            var chat = entry.Window as ChatForm;
            if (chat == null) return;
            if (dropped.Count > 0)
            {
                long now = Clock.NowMs;
                if (entry.LastDropNoticeMs == 0 || now - entry.LastDropNoticeMs >= ChatDropNoticeMs)
                {
                    entry.LastDropNoticeMs = now;
                    try { chat.AddSystemMessage(MainChatInbox.DroppedNotice); }
                    catch (Exception ex) { Log.Warn("Không hiển thị được thông báo chat: " + ex.Message); }
                }
            }
            bool failed = false;
            foreach (var item in batch)
            {
                try { chat.AddMessage(string.IsNullOrWhiteSpace(item.Sender) ? entry.Label : item.Sender, item.Text, item.Time, false); }
                catch (Exception ex)
                {
                    if (failed) continue;
                    failed = true;
                    Log.Warn("Không hiển thị được tin nhắn: " + ex.Message);
                }
            }
            if (batch.Count == 0 || chat.IsDisposed || chat.Visible || entry.Closing) return;
            try { chat.Show(); }
            catch (Exception ex) { Log.Warn("Không hiển thị được cửa sổ chat: " + ex.Message); }
        }

        private void OnOutgoingSessionEnded(Outgoing entry, string reason)
        {
            if (entry.Ended) return;
            if (!_exiting) entry.Inbox?.Flush();
            entry.Ended = true;
            if (_exiting || IsDisposed) return;
            UpdateSessionIndicators();
            if (entry.Closing || entry.Window.IsDisposed) return;
            string cause = MainText.Reason(reason);
            string suffix = cause.Length == 0 ? "" : "\n\nLý do: " + cause;
            if (entry.Mode == ConnectMode.FileTransfer)
            {
                MainMessageDialog.Notify(entry.Window, "Đã ngắt kết nối truyền file", "Kết nối truyền file với " + entry.Label + " đã kết thúc." + suffix, MainMessageKind.Info);
                if (!entry.Window.IsDisposed && !entry.Closing) entry.Window.Close();
            }
            else if (entry.Window is ChatForm chat)
            {
                try
                {
                    chat.SetConnected(false);
                    chat.AddSystemMessage("Cuộc trò chuyện đã kết thúc" + (cause.Length == 0 ? "." : ": " + cause));
                }
                catch (Exception ex)
                {
                    Log.Warn("Không cập nhật được cửa sổ chat: " + ex.Message);
                }
            }
        }

        private void OnOutgoingDisposed(Outgoing entry)
        {
            var inbox = entry.Inbox;
            entry.Inbox = null;
            inbox?.Dispose();
            if (!_outgoing.Remove(entry)) return;
            var sessions = new List<ViewerSession>();
            if (entry.Session != null) sessions.Add(entry.Session);
            if (entry.LastSession != null && entry.LastSession != entry.Session) sessions.Add(entry.LastSession);
            foreach (var session in sessions)
            {
                if (_exiting) MainConnector.DisposeQuietly(session, "Đã đóng cửa sổ phiên");
                else MainConnector.DisposeSessionAsync(session, "Đã đóng cửa sổ phiên");
            }
            if (!_exiting && !IsDisposed) UpdateSessionIndicators();
        }

        private void CloseOutgoingWindow(Outgoing entry)
        {
            if (entry == null || entry.Window.IsDisposed) return;
            try
            {
                if (entry.Window is ChatForm) entry.Window.Dispose();
                else entry.Window.Close();
            }
            catch (Exception ex)
            {
                Log.Warn("Không đóng được cửa sổ phiên: " + ex.Message);
            }
        }

        private void ActivateOutgoingWindow(Outgoing entry)
        {
            if (entry == null || entry.Window.IsDisposed) return;
            try
            {
                if (!entry.Window.Visible) entry.Window.Show();
                if (entry.Window.WindowState == FormWindowState.Minimized) entry.Window.WindowState = FormWindowState.Normal;
                entry.Window.Activate();
            }
            catch (Exception ex)
            {
                Log.Warn("Không mở được cửa sổ phiên: " + ex.Message);
            }
        }

        private bool IsOutgoingLive(Outgoing entry)
        {
            if (entry.Window.IsDisposed) return false;
            if (entry.Window is SessionForm)
            {
                var current = SafeSessionOf(entry.Window);
                if (current != null) return !current.IsEnded;
            }
            return !entry.Ended && entry.Session != null && !entry.Session.IsEnded;
        }

        private void RecordSuccessfulConnection(MainConnectRequest request, string hostName)
        {
            try
            {
                string display = MainText.DisplayTarget(request.Target);
                string recentName = !string.IsNullOrWhiteSpace(hostName) ? hostName.Trim() : (!string.IsNullOrWhiteSpace(request.Label) && request.Label != display ? request.Label.Trim() : "");
                _config.AddRecent(request.Target, recentName);
                var entry = FindBookEntry(request.Target);
                long now = DateTime.UtcNow.Ticks;
                if (entry != null)
                {
                    entry.LastUsedUtcTicks = now;
                    if (string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(hostName)) entry.Name = hostName.Trim();
                    if (!request.UsedSavedPassword && (request.SaveToBook || !string.IsNullOrEmpty(entry.PasswordProtected)))
                    {
                        string protectedPassword = ProtectQuietly(request.Password);
                        if (protectedPassword.Length > 0) entry.PasswordProtected = protectedPassword;
                    }
                }
                else if (request.SaveToBook)
                {
                    string name = !string.IsNullOrWhiteSpace(recentName) ? recentName : display;
                    _config.AddressBook.Add(new AddressBookEntry
                    {
                        Name = name,
                        Target = request.Target,
                        PasswordProtected = ProtectQuietly(request.Password),
                        LastUsedUtcTicks = now
                    });
                    ShowToast("Đã lưu " + name + " vào danh bạ");
                }
                SaveConfigNow();
            }
            catch (Exception ex)
            {
                Log.Error("Không lưu được lịch sử kết nối", ex);
            }
            UpdatePasswordHint();
        }

        private static string ProtectQuietly(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try { return AppConfig.ProtectSecret(plain) ?? ""; }
            catch (Exception ex)
            {
                Log.Warn("Không mã hóa được mật khẩu: " + ex.Message);
                return "";
            }
        }

        private AddressBookEntry FindBookEntry(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            foreach (var entry in _config.AddressBook)
            {
                if (entry != null && MainText.SameTarget(entry.Target, target)) return entry;
            }
            return null;
        }

        private bool HasSavedPassword(string target)
        {
            var entry = FindBookEntry(target);
            return entry != null && !string.IsNullOrEmpty(entry.PasswordProtected);
        }

        private string SavedPasswordFor(string target)
        {
            var entry = FindBookEntry(target);
            if (entry == null || string.IsNullOrEmpty(entry.PasswordProtected)) return null;
            try
            {
                string plain = AppConfig.UnprotectSecret(entry.PasswordProtected);
                return string.IsNullOrEmpty(plain) ? null : plain;
            }
            catch (Exception ex)
            {
                Log.Warn("Không giải mã được mật khẩu đã lưu: " + ex.Message);
                return null;
            }
        }

        private string LabelFor(string target)
        {
            var entry = FindBookEntry(target);
            if (entry != null && !string.IsNullOrWhiteSpace(entry.Name)) return entry.Name.Trim();
            foreach (var recent in _config.Recent)
            {
                if (recent != null && MainText.SameTarget(recent.Target, target) && !string.IsNullOrWhiteSpace(recent.Name)) return recent.Name.Trim();
            }
            return MainText.DisplayTarget(target);
        }

        private void PrefillTarget(string target, string label)
        {
            _settingTarget = true;
            try { _targetInput.Text = MainText.DisplayTarget(target); }
            finally { _settingTarget = false; }
            _pendingLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
            _pendingLabelTarget = target;
            _passwordInput.Text = "";
            UpdatePasswordHint();
        }

        private void OnTargetTextChanged()
        {
            if (!_settingTarget && _pendingLabel != null && !MainText.SameTarget(_pendingLabelTarget, _targetInput.Text)) _pendingLabel = null;
            UpdatePasswordHint();
        }

        private void UpdatePasswordHint()
        {
            if (_exiting || _passwordInput == null) return;
            string normalized = null;
            if (MainConnector.ValidateTarget(_targetInput.Text, out string value) == null) normalized = value;
            string hint = normalized != null && HasSavedPassword(normalized) ? "Đã lưu mật khẩu — để trống để dùng" : "Mật khẩu của đối tác";
            if (_passwordInput.Placeholder != hint) _passwordInput.Placeholder = hint;
        }

        private void FormatTargetInput()
        {
            string text = _targetInput.Text;
            string id = IdGen.NormalizeId(text);
            if (id == null) return;
            string formatted = IdGen.FormatId(id);
            if (text == formatted) return;
            _settingTarget = true;
            try
            {
                _targetInput.Text = formatted;
                _targetInput.Box.SelectionStart = formatted.Length;
            }
            finally
            {
                _settingTarget = false;
            }
        }

        private void TogglePartnerPasswordVisible()
        {
            _passwordInput.Password = !_passwordInput.Password;
            _passwordEyeButton.Checked = !_passwordInput.Password;
            if (!Glyphs.Available) _passwordEyeButton.Text = _passwordInput.Password ? "Hiện" : "Ẩn";
        }

        private void ShowTargetMenu()
        {
            if (_exiting) return;
            var menu = Theme.CreateMenu();
            int count = 0;
            var recents = _config.Recent.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Target)).Take(8).ToList();
            if (recents.Count > 0)
            {
                AddMenuHeader(menu, "Gần đây");
                foreach (var recent in recents)
                {
                    string target = recent.Target;
                    string name = recent.Name;
                    Theme.AddItem(menu.Items, TargetMenuText(name, target), Glyphs.History, () => SelectTarget(target, name));
                    count++;
                }
            }
            var book = _config.AddressBook.Where(b => b != null && !string.IsNullOrWhiteSpace(b.Target)).OrderByDescending(b => b.LastUsedUtcTicks).Take(10).ToList();
            if (book.Count > 0)
            {
                if (count > 0) Theme.AddSeparator(menu.Items);
                AddMenuHeader(menu, "Danh bạ");
                foreach (var entry in book)
                {
                    string target = entry.Target;
                    string name = entry.Name;
                    Theme.AddItem(menu.Items, TargetMenuText(name, target), Glyphs.Contact, () => SelectTarget(target, name));
                    count++;
                }
            }
            if (count == 0)
            {
                var none = Theme.AddItem(menu.Items, "Chưa có máy nào trong lịch sử hoặc danh bạ", null, null);
                none.Enabled = false;
            }
            ShowMenuBelow(menu, _targetInput);
        }

        private static string TargetMenuText(string name, string target)
        {
            string display = MainText.DisplayTarget(target);
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == display) return display;
            return name.Trim() + "   ·   " + display;
        }

        private static void AddMenuHeader(ContextMenuStrip menu, string text)
        {
            var header = new ToolStripMenuItem(text)
            {
                Enabled = false,
                Font = Theme.Font(9f, FontStyle.Bold),
                Padding = new Padding(Theme.S(4), Theme.S(4), Theme.S(4), Theme.S(2))
            };
            menu.Items.Add(header);
        }

        private void SelectTarget(string target, string name)
        {
            PrefillTarget(IdGen.NormalizeId(target) ?? (target ?? "").Trim(), name);
            if (HasSavedPassword(target)) ShowToast("Đã có mật khẩu đã lưu — nhấn Kết nối");
            _passwordInput.FocusBox(true);
        }

        private void ShowMenuBelow(ContextMenuStrip menu, Control anchor)
        {
            menu.MinimumSize = new Size(Math.Min(anchor.Width, Theme.S(520)), 0);
            menu.Closed += (s, e) => DisposeMenuLater(menu);
            menu.Show(anchor, new Point(0, anchor.Height + Theme.S(2)));
        }

        private void ShowMenuAt(ContextMenuStrip menu, Point screen)
        {
            menu.Closed += (s, e) => DisposeMenuLater(menu);
            menu.Show(screen);
        }

        private void DisposeMenuLater(ContextMenuStrip menu)
        {
            if (IsHandleCreated && !IsDisposed)
            {
                try
                {
                    BeginInvoke(new Action(menu.Dispose));
                    return;
                }
                catch (InvalidOperationException)
                {
                }
            }
            Ui.Post(menu.Dispose);
        }
    }
}
