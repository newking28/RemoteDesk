using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class SessionForm
    {
        private const int BlockedToastIntervalMs = 4000;
        private const int NoticeMergeMs = 1500;
        private const int MaxMergedNoticeChars = 200;
        private const int MaxTrackedTouches = 32;
        private const byte LiftedTouchFlags = TouchContact.FlagUp | TouchContact.FlagCancel;
        private const string MouseTip = "Chế độ cảm ứng, nhấp chuột phải, kéo thả, cuộn";
        private static readonly Color DisabledToolbarText = Color.FromArgb(108, 113, 124);

        private readonly HashSet<int> _transferSeen = new HashSet<int>();
        private readonly HashSet<uint> _hostTouchIds = new HashSet<uint>();
        private int _mouseStatePending;
        private bool _mouseMenusInput = true;
        private string _mouseTipShown = MouseTip;
        private ToolStripMenuItem _leftLockItem;
        private ToolStripMenuItem _rightArmItem;
        private SessionBinding _binding;
        private ReconnectAttempt _reconnect;
        private bool _ended;
        private string _endReason = "";
        private volatile bool _inputAllowed;
        private bool _inputStateKnown;
        private uint _knownPermissions;
        private long _lastNoticeMs;
        private string _lastNoticeText;
        private int _lastNoticeDurationMs;
        private int _physicalMenuKeys;
        private long _lastBlockedToastMs;
        private long _lastLocalInputMs;
        private int _sendErrorLogged;
        private int _transferOk;
        private int _transferFailed;
        private int _transferSkipped;
        private int _transferCancelled;

        private sealed class SessionBinding
        {
            public SessionBinding(ViewerSession session)
            {
                Session = session;
            }

            public readonly ViewerSession Session;
            public volatile bool Detached;
            public volatile bool FirstFrameSeen;
            public bool EndHandled;
            public ClipboardSync Clipboard;
            public FileTransferManager Files;
            public Action<FrameDecodeResult> Frame;
            public Action<CursorShapeMsg> CursorShape;
            public Action<CursorPosMsg> CursorPos;
            public Action<ChatMsg> Chat;
            public Action<NoticeMsg> Notice;
            public Action<uint> PermissionsChanged;
            public Action<List<MonitorInfo>> MonitorsChanged;
            public Action<string> Ended;
            public Action<string> ClipboardActivity;
            public Action<TransferItem> TransferChanged;
            public Action FlushCursor;
            public Action FlushResize;
            public CursorPosMsg LatestCursor;
            public int CursorPending;
            public int ResizePending;
            public int FrameErrorLogged;
        }

        private sealed class ReconnectAttempt
        {
            public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            public ViewerSession Result;
            public Exception Error;
            public bool Consumed;
        }

        private sealed class PendingChat
        {
            public PendingChat(SessionBinding binding, string sender, string text, DateTime time)
            {
                Binding = binding;
                Sender = sender;
                Text = text;
                Time = time;
            }

            public readonly SessionBinding Binding;
            public readonly string Sender;
            public readonly string Text;
            public readonly DateTime Time;
        }

        private void Bind(ViewerSession session)
        {
            var b = new SessionBinding(session);
            b.Frame = result => HandleFrame(b, result);
            b.CursorShape = shape =>
            {
                if (shape != null && !b.Detached) PostUi(() => ApplyCursorShape(b, shape));
            };
            b.CursorPos = position => HandleCursorPos(b, position);
            b.FlushCursor = () => FlushCursor(b);
            b.FlushResize = () => FlushResize(b);
            b.Chat = message => EnqueueChat(b, message);
            b.Notice = notice =>
            {
                if (notice != null && !b.Detached) PostUi(() => OnNotice(b, notice));
            };
            b.PermissionsChanged = permissions =>
            {
                if (!b.Detached) PostUi(() => OnPermissionsChanged(b, permissions));
            };
            b.MonitorsChanged = monitors =>
            {
                if (!b.Detached) PostUi(() => OnMonitorsChanged(b));
            };
            b.Ended = reason =>
            {
                if (!b.Detached) PostUi(() => OnSessionEnded(b, reason));
            };
            b.ClipboardActivity = text =>
            {
                if (!string.IsNullOrEmpty(text) && !b.Detached) PostUi(() =>
                {
                    if (!b.Detached) ShowToast(text, 2500);
                });
            };
            b.TransferChanged = item => HandleTransferChanged(b, item);
            session.FrameDecoded += b.Frame;
            session.CursorShapeReceived += b.CursorShape;
            session.CursorPosReceived += b.CursorPos;
            session.ChatReceived += b.Chat;
            session.NoticeReceived += b.Notice;
            session.PermissionsChanged += b.PermissionsChanged;
            session.MonitorsChanged += b.MonitorsChanged;
            session.Ended += b.Ended;
            b.Clipboard = session.Clipboard;
            if (b.Clipboard != null) b.Clipboard.Activity += b.ClipboardActivity;
            b.Files = session.Files;
            if (b.Files != null) b.Files.ItemChanged += b.TransferChanged;
            _binding = b;
            _knownPermissions = session.Permissions;
            _inputStateKnown = false;
            _physicalMenuKeys = 0;
            _hostTouchIds.Clear();
            Interlocked.Exchange(ref _chatDropLogged, 0);
            ResetTransferSummary();
            _transferSeen.Clear();
            try { _view.Decoder = session.Decoder; }
            catch (Exception ex) { Log.Error("Không gắn được bộ giải mã vào khung xem", ex); }
            if (session.IsEnded)
            {
                string reason = session.EndReason;
                PostUi(() => OnSessionEnded(b, reason));
            }
        }

        private void Unbind()
        {
            var b = _binding;
            if (b == null) return;
            _binding = null;
            b.Detached = true;
            var session = b.Session;
            try
            {
                session.FrameDecoded -= b.Frame;
                session.CursorShapeReceived -= b.CursorShape;
                session.CursorPosReceived -= b.CursorPos;
                session.ChatReceived -= b.Chat;
                session.NoticeReceived -= b.Notice;
                session.PermissionsChanged -= b.PermissionsChanged;
                session.MonitorsChanged -= b.MonitorsChanged;
                session.Ended -= b.Ended;
                if (b.Clipboard != null) b.Clipboard.Activity -= b.ClipboardActivity;
                if (b.Files != null) b.Files.ItemChanged -= b.TransferChanged;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gỡ được sự kiện của phiên: " + ex.Message);
            }
        }

        private void HandleFrame(SessionBinding b, FrameDecodeResult result)
        {
            if (result == null || b.Detached || _closed) return;
            try
            {
                _view.OnFrameDecoded(result);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref b.FrameErrorLogged, 1) == 0) Log.Error("Lỗi hiển thị khung hình", ex);
            }
            if ((result.Resized || !b.FirstFrameSeen) && Interlocked.Exchange(ref b.ResizePending, 1) == 0)
            {
                b.FirstFrameSeen = true;
                PostUi(b.FlushResize);
            }
        }

        private void FlushResize(SessionBinding b)
        {
            Interlocked.Exchange(ref b.ResizePending, 0);
            if (b.Detached) return;
            UpdateZoomLabel();
            UpdateUiState();
            UpdateStatus();
        }

        private void ApplyCursorShape(SessionBinding b, CursorShapeMsg shape)
        {
            if (b.Detached) return;
            _view.OnCursorShape(shape);
        }

        private void HandleCursorPos(SessionBinding b, CursorPosMsg position)
        {
            if (position == null || b.Detached) return;
            Volatile.Write(ref b.LatestCursor, position);
            if (Interlocked.Exchange(ref b.CursorPending, 1) == 0) PostUi(b.FlushCursor);
        }

        private void FlushCursor(SessionBinding b)
        {
            Interlocked.Exchange(ref b.CursorPending, 0);
            var position = Volatile.Read(ref b.LatestCursor);
            if (b.Detached || position == null) return;
            _view.OnCursorPos(position);
        }

        private void HandleTransferChanged(SessionBinding b, TransferItem item)
        {
            if (item == null || b.Detached) return;
            var status = item.Status;
            if (status == TransferStatus.Queued || status == TransferStatus.Running) return;
            int id = item.Id;
            PostUi(() => OnTransferFinished(b, id, status));
        }

        private void OnTransferFinished(SessionBinding b, int id, TransferStatus status)
        {
            if (b != _binding) return;
            if (_transferSeen.Count > 20000) _transferSeen.Clear();
            if (!_transferSeen.Add(id)) return;
            switch (status)
            {
                case TransferStatus.Completed:
                    _transferOk++;
                    break;
                case TransferStatus.Failed:
                    _transferFailed++;
                    break;
                case TransferStatus.Skipped:
                    _transferSkipped++;
                    break;
                default:
                    _transferCancelled++;
                    break;
            }
            MaybeShowTransferSummary();
        }

        private void MaybeShowTransferSummary()
        {
            int total = _transferOk + _transferFailed + _transferSkipped + _transferCancelled;
            if (total == 0) return;
            var files = _session?.Files;
            bool busy;
            try { busy = files != null && files.IsBusy; }
            catch (Exception) { busy = false; }
            if (busy) return;
            bool formVisible = _filesForm != null && !_filesForm.IsDisposed && _filesForm.Visible;
            if (!formVisible)
            {
                var text = new StringBuilder("Truyền file xong: ");
                text.Append(_transferOk).Append(" thành công");
                if (_transferFailed > 0) text.Append(", ").Append(_transferFailed).Append(" lỗi");
                if (_transferSkipped > 0) text.Append(", ").Append(_transferSkipped).Append(" bỏ qua");
                if (_transferCancelled > 0) text.Append(", ").Append(_transferCancelled).Append(" đã hủy");
                if (_transferFailed > 0) text.Append(". Mở \"Truyền file\" để xem chi tiết");
                ShowToast(text.ToString(), _transferFailed > 0 ? 8000 : 4000);
            }
            ResetTransferSummary();
        }

        private void ResetTransferSummary()
        {
            _transferOk = 0;
            _transferFailed = 0;
            _transferSkipped = 0;
            _transferCancelled = 0;
        }

        private void OnNotice(SessionBinding b, NoticeMsg notice)
        {
            if (b != _binding || string.IsNullOrEmpty(notice.Text)) return;
            long now = Clock.NowMs;
            string text = notice.Text.Trim();
            if (text.Length == 0) return;
            int duration = notice.Level == NoticeMsg.Error ? 9000 : notice.Level == NoticeMsg.Warning ? 7000 : 4000;
            if (_lastNoticeText != null && now - _lastNoticeMs < NoticeMergeMs)
            {
                if (_lastNoticeText.IndexOf(text, StringComparison.Ordinal) >= 0) text = _lastNoticeText;
                else if (text.IndexOf(_lastNoticeText, StringComparison.Ordinal) < 0 && _lastNoticeText.Length + text.Length + 3 <= MaxMergedNoticeChars) text = _lastNoticeText + " · " + text;
                duration = Math.Max(duration, _lastNoticeDurationMs);
            }
            _lastNoticeMs = now;
            _lastNoticeText = text;
            _lastNoticeDurationMs = duration;
            ShowToast(text, duration);
        }

        private void OnPermissionsChanged(SessionBinding b, uint permissions)
        {
            if (b != _binding) return;
            uint previous = _knownPermissions;
            _knownPermissions = permissions;
            uint changed = previous ^ permissions;
            if (changed != 0)
            {
                var parts = new List<string>(3);
                if ((changed & Perm.Clipboard) != 0 && b.Session.Mode == ConnectMode.Control)
                    parts.Add((permissions & Perm.Clipboard) != 0 ? "đã cho phép dùng chung clipboard" : "đã tắt dùng chung clipboard");
                if ((changed & Perm.FileTransfer) != 0)
                    parts.Add((permissions & Perm.FileTransfer) != 0 ? "đã cho phép truyền file" : "đã tắt quyền truyền file");
                if ((changed & Perm.Tools) != 0)
                    parts.Add((permissions & Perm.Tools) != 0 ? "đã cho phép dùng công cụ hệ thống" : "đã tắt quyền dùng công cụ hệ thống");
                if (parts.Count > 0) ShowToast("Máy kia " + string.Join(", ", parts), 4500);
                if ((changed & Perm.Control) != 0 && b.Session.Mode == ConnectMode.Control)
                {
                    bool granted = (permissions & Perm.Control) != 0;
                    long changedAt = Clock.NowMs;
                    string text = granted ? "Máy kia đã cho phép bạn điều khiển" : "Máy kia đã tạm dừng quyền điều khiển của bạn";
                    Task.Delay(700).ContinueWith(task => PostUi(() =>
                    {
                        if (b != _binding || _lastNoticeMs >= changedAt - 1500) return;
                        ShowToast(text, 4500);
                    }), TaskScheduler.Default);
                }
            }
            UpdateUiState();
            UpdateStatus();
        }

        private void OnMonitorsChanged(SessionBinding b)
        {
            if (b != _binding) return;
            UpdateMonitorPriority();
            ShowToast("Cấu hình màn hình của máy kia đã thay đổi", 3500);
            UpdateStatus();
        }

        private void OnSessionEnded(SessionBinding b, string reason)
        {
            if (b != _binding || b.EndHandled || _closed) return;
            b.EndHandled = true;
            _ended = true;
            _endReason = string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason;
            _keys.ReleaseAll(false);
            try { _view.LeftButtonLocked = false; }
            catch (Exception ex) { Log.Warn("Không nhả được chuột trái: " + ex.Message); }
            StopRecording("Đã dừng ghi hình vì phiên kết thúc");
            var chat = _chat;
            if (chat != null && !chat.IsDisposed)
            {
                try { chat.SetConnected(false); }
                catch (Exception ex) { Log.Warn("Không cập nhật được cửa sổ chat: " + ex.Message); }
            }
            ShowEndedOverlay();
            if (_fullscreen) RevealToolbar();
            UpdateUiState();
            UpdateStatus();
        }

        private void ShowEndedOverlay()
        {
            _overlay.ShowEnded(_endReason, _reconnectHandler != null, () => Guard(StartReconnect), () => Guard(DisconnectClicked));
            ShowOverlay();
        }

        private void ShowOverlay()
        {
            _overlayShown = true;
            _overlay.Visible = true;
            _overlay.BringToFront();
            ArrangeChildren();
        }

        private void StartReconnect()
        {
            var handler = _reconnectHandler;
            if (handler == null || _closed || _reconnect != null) return;
            var attempt = new ReconnectAttempt();
            _reconnect = attempt;
            _overlay.ShowBusy("Đang kết nối lại tới " + DisplayName + "...", () => Guard(CancelReconnect));
            ShowOverlay();
            UpdateUiState();
            UpdateStatus();
            var thread = new Thread(() => ReconnectWorker(attempt, handler))
            {
                IsBackground = true,
                Name = "RemoteDesk kết nối lại"
            };
            try
            {
                thread.Start();
            }
            catch (Exception ex)
            {
                _reconnect = null;
                Log.Error("Không khởi chạy được luồng kết nối lại", ex);
                _overlay.ShowFailed(DescribeReconnectError(ex), true, () => Guard(StartReconnect), () => Guard(DisconnectClicked));
                ShowOverlay();
            }
        }

        private void ReconnectWorker(ReconnectAttempt attempt, Func<CancellationToken, ViewerSession> handler)
        {
            ViewerSession result = null;
            Exception error = null;
            try
            {
                result = handler(attempt.Cancellation.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                error = ex;
                Log.Warn("Kết nối lại thất bại: " + ex.Message);
            }
            bool abandoned;
            lock (attempt)
            {
                abandoned = attempt.Consumed;
                if (!abandoned)
                {
                    attempt.Result = result;
                    attempt.Error = error;
                }
            }
            if (abandoned)
            {
                if (result != null)
                {
                    try { result.Dispose(); }
                    catch (Exception ex) { Log.Warn("Không đóng được phiên kết nối lại bị hủy: " + ex.Message); }
                }
                return;
            }
            PostUi(() => CompleteReconnect(attempt));
        }

        private void CompleteReconnect(ReconnectAttempt attempt)
        {
            ViewerSession result;
            Exception error;
            lock (attempt)
            {
                if (attempt.Consumed) return;
                attempt.Consumed = true;
                result = attempt.Result;
                error = attempt.Error;
                attempt.Result = null;
            }
            if (_reconnect == attempt) _reconnect = null;
            if (_closed || IsDisposed)
            {
                if (result != null) DisposeSessionInBackground(result, null);
                return;
            }
            if (result == null || result.IsEnded)
            {
                string message = error != null ? DescribeReconnectError(error) : result != null && !string.IsNullOrEmpty(result.EndReason) ? result.EndReason : "Máy kia không phản hồi hoặc bạn đã hủy kết nối";
                if (result != null) DisposeSessionInBackground(result, null);
                ShowReconnectFailed(message);
                return;
            }
            try
            {
                SwitchSession(result);
            }
            catch (Exception ex)
            {
                Log.Error("Không chuyển được sang phiên mới", ex);
                if (_session == result)
                {
                    _ended = true;
                    _endReason = DescribeReconnectError(ex);
                }
                else
                {
                    DisposeSessionInBackground(result, null);
                }
                ShowReconnectFailed(DescribeReconnectError(ex));
            }
        }

        internal static string DescribeReconnectError(Exception error)
        {
            var ex = error;
            for (int guard = 0; guard < 8 && ex != null; guard++)
            {
                if (ex is AggregateException aggregate && aggregate.InnerExceptions.Count > 0) ex = aggregate.InnerExceptions[0];
                else if (ex is System.Reflection.TargetInvocationException invocation && invocation.InnerException != null) ex = invocation.InnerException;
                else break;
            }
            if (ex == null) return "Không kết nối lại được tới máy kia";
            if (ex is OperationCanceledException) return "Đã hủy kết nối lại";
            string message = (ex.Message ?? "").Trim();
            if (HasAccentedLetters(message)) return message;
            string detail = message.Length > 0 ? " (" + message + ")" : "";
            if (ex is TimeoutException) return "Hết thời gian chờ phản hồi từ máy kia" + detail;
            if (ex is System.Net.Sockets.SocketException || ex is System.IO.IOException) return "Không kết nối được tới máy kia qua mạng" + detail;
            return "Không kết nối lại được tới máy kia" + detail;
        }

        private static bool HasAccentedLetters(string text)
        {
            foreach (char c in text ?? "")
            {
                if (c > '\u007f' && char.IsLetter(c)) return true;
            }
            return false;
        }

        private void ShowReconnectFailed(string message)
        {
            _overlay.ShowFailed(message, _reconnectHandler != null, () => Guard(StartReconnect), () => Guard(DisconnectClicked));
            ShowOverlay();
            UpdateUiState();
            UpdateStatus();
        }

        private void CancelReconnect()
        {
            AbandonReconnect();
            if (_closed || IsDisposed) return;
            ShowEndedOverlay();
            UpdateUiState();
            UpdateStatus();
        }

        private void AbandonReconnect()
        {
            var attempt = _reconnect;
            _reconnect = null;
            if (attempt == null) return;
            ViewerSession orphan;
            lock (attempt)
            {
                attempt.Consumed = true;
                orphan = attempt.Result;
                attempt.Result = null;
            }
            try { attempt.Cancellation.Cancel(); }
            catch (Exception ex) { Log.Warn("Lỗi khi hủy kết nối lại: " + ex.Message); }
            if (orphan != null) DisposeSessionInBackground(orphan, null);
        }

        private void SwitchSession(ViewerSession next)
        {
            var previous = _session;
            var previousOptions = previous?.Options;
            Unbind();
            CloseChildForms(false);
            _session = next;
            _ended = false;
            _endReason = "";
            Bind(next);
            ApplyModeVisibility(next);
            UpdateMonitorPriority();
            var options = (next.Options ?? new SessionOptionsMsg()).Clone();
            if (previousOptions != null)
            {
                options.Quality = previousOptions.Quality;
                options.MaxFps = previousOptions.MaxFps;
                options.ScalePercent = previousOptions.ScalePercent;
                options.Grayscale = previousOptions.Grayscale;
                options.ClipboardSync = previousOptions.ClipboardSync;
                options.ViewOnly = previousOptions.ViewOnly || next.Mode == ConnectMode.ViewOnly;
                if (IsMonitorAvailable(next, previousOptions.MonitorIndex)) options.MonitorIndex = previousOptions.MonitorIndex;
            }
            TryApplyOptions(next, options);
            try
            {
                if (_view.TouchMode == TouchMode.NativeTouch && !next.HasCapability(Caps.TouchInjection)) _view.TouchMode = TouchMode.DirectMouse;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đặt lại được chế độ cảm ứng: " + ex.Message);
            }
            _keys.ResetForNewSession();
            _overlayShown = false;
            _overlay.Visible = false;
            var chat = _chat;
            if (chat != null && !chat.IsDisposed)
            {
                try { chat.SetConnected(true); }
                catch (Exception ex) { Log.Warn("Không cập nhật được cửa sổ chat: " + ex.Message); }
            }
            UpdateTitle();
            UpdateUiState();
            UpdateStatus();
            UpdateZoomLabel();
            ArrangeChildren();
            ShowToast("Đã kết nối lại tới " + DisplayName, 3000);
            if (previous != null && !ReferenceEquals(previous, next)) DisposeSessionInBackground(previous, null);
            FocusViewSoon();
        }

        private static bool IsMonitorAvailable(ViewerSession session, int index)
        {
            var monitors = session.MonitorList;
            if (monitors == null) return false;
            if (index < 0) return monitors.Count > 1;
            foreach (var monitor in monitors)
            {
                if (monitor != null && monitor.Index == index) return true;
            }
            return false;
        }

        private string InputBlockedReason()
        {
            var session = _session;
            if (session == null || session.IsEnded || _ended) return "Phiên đã kết thúc";
            if (session.Mode != ConnectMode.Control) return "Phiên này chỉ cho phép xem màn hình";
            if (!session.HasPermission(Perm.Control)) return "Máy kia chưa cho phép điều khiển";
            var options = session.Options;
            if (options != null && options.ViewOnly) return "Đang bật chế độ chỉ xem (tắt trong menu Chuột)";
            return null;
        }

        private void NotifyBlocked()
        {
            long now = Clock.NowMs;
            if (now - _lastBlockedToastMs < BlockedToastIntervalMs) return;
            _lastBlockedToastMs = now;
            string reason = InputBlockedReason();
            if (reason != null) ShowToast(reason, 2500);
        }

        private static bool HasImage(ViewerSession session)
        {
            var decoder = session?.Decoder;
            if (decoder == null) return false;
            try { return decoder.Width > 0 && decoder.Height > 0; }
            catch (ObjectDisposedException) { return false; }
        }

        private static Size FrameSize(ViewerSession session)
        {
            var decoder = session?.Decoder;
            if (decoder == null) return Size.Empty;
            try
            {
                int width = decoder.Width;
                int height = decoder.Height;
                return width > 0 && height > 0 ? new Size(width, height) : Size.Empty;
            }
            catch (ObjectDisposedException)
            {
                return Size.Empty;
            }
        }

        private static void SetEnabled(VuiToolbarEntry entry, bool enabled)
        {
            if (entry?.Control == null) return;
            if (entry.Control.Enabled != enabled) entry.Control.Enabled = enabled;
            var button = entry.Button;
            if (button == null) return;
            Color? fore = enabled ? (Color?)null : DisabledToolbarText;
            if (button.CustomForeColor != fore)
            {
                button.CustomForeColor = fore;
                button.Invalidate();
            }
        }

        private void UpdateUiState()
        {
            if (_closed || IsDisposed) return;
            var session = _session;
            bool alive = session != null && !session.IsEnded && !_ended;
            bool controlMode = session != null && session.Mode == ConnectMode.Control;
            bool canControl = InputBlockedReason() == null;
            bool wasAllowed = _inputAllowed;
            _inputAllowed = canControl;
            if (!canControl)
            {
                if (_inputStateKnown && wasAllowed && alive)
                {
                    try { _view.LeftButtonLocked = false; }
                    catch (Exception ex) { Log.Warn("Không nhả được chuột trái: " + ex.Message); }
                    _keys.ReleaseAll(true);
                    try { session.SendReleaseAll(); }
                    catch (Exception ex) { Log.Warn("Không gửi được lệnh nhả phím: " + ex.Message); }
                }
                else
                {
                    _keys.ReleaseAll(false);
                }
            }
            _inputStateKnown = true;
            try { _view.InputEnabled = canControl; }
            catch (Exception ex) { Log.Warn("Không đặt được trạng thái nhập liệu: " + ex.Message); }
            _keyboard.SetKeysEnabled(canControl);
            if (_modifiers.Enabled != canControl) _modifiers.Enabled = canControl;
            bool hasImage = HasImage(session);
            SetEnabled(_shortcutsEntry, canControl);
            SetEnabled(_modifierEntry, canControl);
            SetEnabled(_keyboardEntry, controlMode);
            SetEnabled(_mouseEntry, session != null);
            SetEnabled(_clipboardEntry, alive && controlMode && (canControl || (session.Clipboard != null && session.HasPermission(Perm.Clipboard))));
            SetEnabled(_monitorEntry, alive);
            SetEnabled(_qualityEntry, alive);
            SetEnabled(_filesEntry, alive && session.Mode != ConnectMode.ViewOnly && session.Files != null && session.HasPermission(Perm.FileTransfer));
            SetEnabled(_chatEntry, alive || (_chat != null && !_chat.IsDisposed));
            SetEnabled(_toolsEntry, alive);
            SetEnabled(_snapshotEntry, hasImage);
            SetEnabled(_recordEntry, _recorder != null || (alive && hasImage));
            if (_keyboardEntry.Button != null) _keyboardEntry.Button.Checked = _keyboardVisible;
            if (_recordEntry.Button != null) _recordEntry.Button.Checked = _recorder != null;
            _toolbar.SetEntryText(_recordEntry, _recorder != null ? "Dừng ghi" : "Ghi hình", true);
            _toolbar.SetEntryText(_disconnectEntry, alive ? "Ngắt kết nối" : "Đóng", true);
            SetTip(_disconnectEntry, alive ? "Ngắt kết nối và đóng cửa sổ" : "Đóng cửa sổ");
        }

        private void OnStatusTick(object sender, EventArgs e)
        {
            if (_closed || IsDisposed) return;
            UpdateStatus();
            UpdateZoomLabel();
            MaybeShowTransferSummary();
            FlushChatNotice();
        }

        private void UpdateStatus()
        {
            if (_closed || IsDisposed) return;
            var session = _session;
            if (session == null) return;
            string recording = null;
            var recorder = _recorder;
            if (recorder != null)
            {
                try { recording = "REC " + Fmt.Duration(recorder.Elapsed); }
                catch (Exception) { recording = "REC"; }
            }
            var text = _statusText;
            text.Clear();
            if (_ended || session.IsEnded)
            {
                if (_reconnect != null)
                {
                    text.Append("Đang kết nối lại tới ").Append(DisplayName).Append("...");
                }
                else
                {
                    text.Append("Đã ngắt kết nối");
                    string reason = _ended ? _endReason : session.EndReason;
                    if (!string.IsNullOrEmpty(reason)) text.Append(" — ").Append(reason);
                }
                _status.SetState(_reconnect != null ? Theme.Warning : Theme.Danger, text.ToString(), recording, null);
                return;
            }
            string route = session.RouteDescription;
            text.Append(string.IsNullOrEmpty(route) ? "Đã kết nối" : route);
            int ping = session.LatencyMs;
            if (ping > 0) text.Append("  |  Ping ").Append(ping).Append(" ms");
            text.Append("  |  ").Append((int)Math.Round(session.Fps)).Append(" FPS");
            text.Append("  |  ↓ ").Append(Fmt.Speed(Math.Max(0.0, session.RecvKBps) * 1024.0));
            var size = FrameSize(session);
            if (!size.IsEmpty) text.Append("  |  ").Append(size.Width).Append('×').Append(size.Height);
            var options = session.Options;
            if (session.Mode == ConnectMode.ViewOnly || (options != null && options.ViewOnly)) text.Append("  |  Chỉ xem");
            else if (session.Mode == ConnectMode.Control && !session.HasPermission(Perm.Control)) text.Append("  |  Chưa được phép điều khiển");
            Color dot = ping > 300 ? Theme.Warning : Theme.Success;
            _status.SetState(dot, text.ToString(), recording, "Mã hóa đầu-cuối");
        }

        private void UpdateZoomLabel()
        {
            if (_closed || IsDisposed || _zoomEntry == null) return;
            string text;
            try
            {
                var mode = _view.ScaleMode;
                int percent = (int)Math.Round(_view.ZoomFactor * 100f);
                bool hasFrame = HasImage(_session);
                switch (mode)
                {
                    case ViewScaleMode.Stretch:
                        text = "Kéo giãn";
                        break;
                    case ViewScaleMode.Actual:
                        text = "100%";
                        break;
                    case ViewScaleMode.Fit:
                        text = hasFrame && percent > 0 ? "Vừa " + percent + "%" : "Vừa khung";
                        break;
                    default:
                        text = hasFrame && percent > 0 ? percent + "%" : "Thu phóng";
                        break;
                }
            }
            catch (Exception)
            {
                text = "Thu phóng";
            }
            if (text == _zoomText) return;
            _zoomText = text;
            _toolbar.SetEntryText(_zoomEntry, text, false);
        }

        private void WireView()
        {
            _view.MouseInput += OnViewMouse;
            _view.KeyInput += OnViewKey;
            _view.TouchInput += OnViewTouch;
            _view.TextInput += OnViewTextInput;
            _view.ActionPerformed += OnViewAction;
            _view.ThreeFingerTap += OnViewThreeFingerTap;
            _view.ViewChanged += OnViewChanged;
            _view.InputStateChanged += OnViewInputStateChanged;
            _view.MouseDown += OnViewMouseDown;
            _view.LostFocus += OnViewLostFocus;
        }

        private void UnwireView()
        {
            try
            {
                _view.MouseInput -= OnViewMouse;
                _view.KeyInput -= OnViewKey;
                _view.TouchInput -= OnViewTouch;
                _view.TextInput -= OnViewTextInput;
                _view.ActionPerformed -= OnViewAction;
                _view.ThreeFingerTap -= OnViewThreeFingerTap;
                _view.ViewChanged -= OnViewChanged;
                _view.InputStateChanged -= OnViewInputStateChanged;
                _view.MouseDown -= OnViewMouseDown;
                _view.LostFocus -= OnViewLostFocus;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gỡ được sự kiện của khung xem: " + ex.Message);
            }
        }

        private void WireKeyboard()
        {
            _keyboard.CloseRequested += () => Guard(() => SetKeyboardVisible(false, true));
            _keyboard.ModeChanged += ArrangeChildren;
            _keyboard.FocusViewRequested += FocusViewSoon;
            _keyboard.TextSent += OnKeyboardTextSent;
        }

        private void OnViewMouse(MouseMsg message)
        {
            if (message == null) return;
            _lastLocalInputMs = Clock.NowMs;
            if (message.Kind == MouseMsg.KindDown) ConcealOnViewInteraction();
            var session = _session;
            if (session == null || session.IsEnded) return;
            if (!_inputAllowed && message.Kind != MouseMsg.KindUp)
            {
                if (message.Kind == MouseMsg.KindDown) NotifyBlocked();
                return;
            }
            try { session.SendMouse(message); }
            catch (Exception ex) { LogSendFailure(ex); }
        }

        private void OnViewKey(KeyMsg message)
        {
            if (message == null) return;
            _lastLocalInputMs = Clock.NowMs;
            _keys.ObservePhysicalKey(message);
            if (message.IsUp) TrackPhysicalMenuKey(message);
            var session = _session;
            if (session == null || session.IsEnded) return;
            if (!_inputAllowed && !message.IsUp)
            {
                NotifyBlocked();
                return;
            }
            if (!message.IsUp) TrackPhysicalMenuKey(message);
            try { session.SendKey(message); }
            catch (Exception ex) { LogSendFailure(ex); }
        }

        private void TrackPhysicalMenuKey(KeyMsg message)
        {
            int bit;
            switch (message.Vk)
            {
                case VirtualKey.Menu:
                case VirtualKey.LMenu:
                case VirtualKey.RMenu:
                    bit = 1;
                    break;
                case VirtualKey.LWin:
                case VirtualKey.RWin:
                    bit = 2;
                    break;
                default:
                    return;
            }
            if (message.IsUp) _physicalMenuKeys &= ~bit;
            else _physicalMenuKeys |= bit;
        }

        private void OnViewTouch(TouchMsg message)
        {
            if (message?.Contacts == null) return;
            _lastLocalInputMs = Clock.NowMs;
            if (!message.IsUpdateOnly) ConcealOnViewInteraction();
            var session = _session;
            if (session == null || session.IsEnded) return;
            TouchMsg outgoing;
            if (_inputAllowed)
            {
                TrackHostTouches(message);
                outgoing = message;
            }
            else
            {
                outgoing = TakeLiftedHostTouches(message);
                if (outgoing == null) return;
            }
            try { session.SendTouch(outgoing); }
            catch (Exception ex) { LogSendFailure(ex); }
        }

        private void TrackHostTouches(TouchMsg message)
        {
            foreach (var contact in message.Contacts)
            {
                if (contact == null) continue;
                if ((contact.Flags & LiftedTouchFlags) != 0) _hostTouchIds.Remove(contact.Id);
                else if (_hostTouchIds.Count < MaxTrackedTouches) _hostTouchIds.Add(contact.Id);
            }
        }

        private TouchMsg TakeLiftedHostTouches(TouchMsg message)
        {
            TouchMsg lifted = null;
            foreach (var contact in message.Contacts)
            {
                if (contact == null || (contact.Flags & LiftedTouchFlags) == 0) continue;
                if (!_hostTouchIds.Remove(contact.Id)) continue;
                if (lifted == null) lifted = new TouchMsg();
                lifted.Contacts.Add(new TouchContact
                {
                    Id = contact.Id,
                    X = contact.X,
                    Y = contact.Y,
                    Flags = (byte)(contact.Flags & LiftedTouchFlags)
                });
            }
            return lifted;
        }

        private void OnViewTextInput(string text)
        {
            if (string.IsNullOrEmpty(text) || _closed || IsDisposed) return;
            if (InvokeRequired)
            {
                PostUi(() => OnViewTextInput(text));
                return;
            }
            _lastLocalInputMs = Clock.NowMs;
            var session = _session;
            if (session == null || session.IsEnded || _ended) return;
            if (!_inputAllowed)
            {
                NotifyBlocked();
                return;
            }
            try { _keys.SendTypedText(text); }
            catch (Exception ex) { LogSendFailure(ex); }
        }

        private void OnViewInputStateChanged()
        {
            if (_closed || IsDisposed) return;
            if (Interlocked.Exchange(ref _mouseStatePending, 1) != 0) return;
            if (!PostUi(FlushMouseState)) Interlocked.Exchange(ref _mouseStatePending, 0);
        }

        private void FlushMouseState()
        {
            Interlocked.Exchange(ref _mouseStatePending, 0);
            RefreshMouseState();
        }

        private void RefreshMouseState()
        {
            if (_closed || IsDisposed || _mouseEntry == null) return;
            bool input;
            bool locked;
            bool armed;
            try
            {
                input = _view.InputEnabled;
                locked = _view.LeftButtonLocked;
                armed = _view.RightClickArmed;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được trạng thái chuột của khung xem: " + ex.Message);
                return;
            }
            var button = _mouseEntry.Button;
            if (button != null && button.Checked != (locked || armed)) button.Checked = locked || armed;
            string tip = locked && armed ? "Đang giữ chuột trái và chờ nhấp chuột phải ở lần chạm tới"
                : locked ? "Đang giữ chuột trái (mở menu Chuột để thả)"
                : armed ? "Lần chạm tới sẽ nhấp chuột phải (mở menu Chuột để hủy)"
                : MouseTip;
            if (!string.Equals(tip, _mouseTipShown, StringComparison.Ordinal))
            {
                _mouseTipShown = tip;
                SetTip(_mouseEntry, tip);
            }
            SyncMenuItem(_leftLockItem, locked, input);
            SyncMenuItem(_rightArmItem, armed, input);
            if (input != _mouseMenusInput)
            {
                _mouseMenusInput = input;
                _toolbar.CloseMenus();
            }
        }

        private static void SyncMenuItem(ToolStripMenuItem item, bool isChecked, bool enabled)
        {
            if (item == null || item.IsDisposed) return;
            if (item.Checked != isChecked) item.Checked = isChecked;
            if (item.Enabled != enabled) item.Enabled = enabled;
        }

        private void OnViewLostFocus(object sender, EventArgs e)
        {
            SendMenuMaskIfHeld();
        }

        private void OnViewAction()
        {
            _lastLocalInputMs = Clock.NowMs;
            _keys.OnRemoteAction();
        }

        private void OnViewThreeFingerTap()
        {
            var session = _session;
            if (session == null || _closed || IsDisposed) return;
            if (session.Mode == ConnectMode.Control) Guard(ToggleKeyboard);
            else Guard(ToggleToolbarByGesture);
        }

        private void ToggleToolbarByGesture()
        {
            if (_fullscreen)
            {
                if (_toolbarRevealed) ConcealToolbar(true);
                else RevealToolbar();
                return;
            }
            if (_toolbarHidden) ShowToolbarFromTab();
            else HideToolbar();
        }

        private void OnViewChanged()
        {
            UpdateZoomLabel();
        }

        private void OnViewMouseDown(object sender, MouseEventArgs e)
        {
            _lastLocalInputMs = Clock.NowMs;
            if (!_view.Focused && _view.CanFocus) _view.Focus();
            ConcealOnViewInteraction();
        }

        private void OnKeyboardTextSent(int length, bool enter)
        {
            _lastLocalInputMs = Clock.NowMs;
            if (_keys.LastTextTruncated) ShowToast(VuiKeySender.TruncatedTextMessage(enter), 6000);
            else ShowToast("Đã gửi " + length + " ký tự" + (enter ? " và Enter" : ""), 1500);
        }

        private void LogSendFailure(Exception ex)
        {
            if (Interlocked.Exchange(ref _sendErrorLogged, 1) == 0) Log.Warn("Không gửi được thao tác sang máy kia: " + ex.Message);
        }
    }
}
