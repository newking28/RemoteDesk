using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class MainForm
    {
        private sealed class HostChat
        {
            public int SessionId;
            public ChatForm Form;
            public bool Ended;
            public long RevealHoldUntilMs;
            public bool RevealPending;
            public long LastDropNoticeMs;
        }

        private sealed class PendingAnswer
        {
            private readonly object _gate = new object();
            private bool _done;
            private bool _value;

            public void Complete(bool value)
            {
                lock (_gate)
                {
                    if (_done) return;
                    _done = true;
                    _value = value;
                    Monitor.PulseAll(_gate);
                }
            }

            public bool Wait(int milliseconds, out bool value)
            {
                lock (_gate)
                {
                    if (!_done && milliseconds > 0) Monitor.Wait(_gate, milliseconds);
                    value = _value;
                    return _done;
                }
            }

            public bool IsDone
            {
                get
                {
                    lock (_gate) return _done;
                }
            }
        }

        private const int ConfirmSeconds = 30;
        private const int ConfirmGraceMs = 1500;
        private const int ConfirmMinimumShowMs = 3000;
        private const int ChatRevealHoldMs = 15000;
        private const int ChatDropNoticeMs = 10000;
        private const int PanelRefreshMinMs = 250;
        private const int PasswordChangeGraceMs = 2000;
        private const string PasswordChangedNotice = "Mật khẩu tạm đã đổi.";

        private readonly List<HostSessionInfo> _hostSessions = new List<HostSessionInfo>();
        private readonly HashSet<int> _endedHere = new HashSet<int>();
        private readonly Dictionary<int, HostChat> _hostChats = new Dictionary<int, HostChat>();
        private readonly List<HostChat> _retiredChats = new List<HostChat>();
        private readonly List<MainIncomingForm> _incomingForms = new List<MainIncomingForm>();
        private IHostController _host;
        private int _hostGeneration;
        private bool _switchingHost;
        private bool _serviceBusy;
        private bool _probeRunning;
        private bool _probeFailureLogged;
        private bool _agentLostPending;
        private bool _settingsPushPending;
        private bool _settingsPushRunning;
        private bool _settingsPushAgain;
        private bool _agentLinkUp;
        private int _agentLinkDropped;
        private readonly MainChatInbox _hostChatInbox;
        private bool _panelRefreshDeferred;
        private long _lastPanelRefreshMs;
        private string _carryPassword;
        private int _carryPasswordLength;
        private string _passwordBeforeSwitch = "";
        private bool _passwordSwitchExpected;
        private bool _passwordChangedBySwitch;
        private bool _passwordRenewRequested;
        private bool _passwordDueAfterSession;
        private int _shownPasswordLength;
        private long _lastPasswordChangeMs;
        private string _hostPassword = "";
        private string _currentStatus = "";
        private bool _chipLanOnly;
        private string _requestedId;
        private MainHostPanel _hostPanel;
        private Action _onStateChanged;
        private Action<HostSessionInfo> _onSessionStarted;
        private Action<HostSessionInfo, string> _onSessionEnded;
        private Action<HostSessionInfo, ChatMsg> _onChatReceived;
        private Action _onAgentDisconnected;
        private AgentHostClient _agentWithHandler;

        internal IHostController CurrentHost => _host;

        internal bool HostIsAgent => SafeIsAgent(_host);

        internal bool ServiceOperationBusy => _serviceBusy;

        internal int IncomingSessionCount => _hostSessions.Count;

        internal string RelayServerStatusText() => _relayHost.Describe();

        internal bool RelayServerRunning => _relayHost.IsRunning;

        private static bool SafeIsAgent(IHostController host)
        {
            if (host == null) return false;
            try { return host.IsAgent; }
            catch { return false; }
        }

        private static bool SafeConnected(AgentHostClient agent)
        {
            if (agent == null) return false;
            try { return agent.Connected; }
            catch { return false; }
        }

        private void PostForHost(int generation, Action action)
        {
            Ui.Post(() =>
            {
                if (_exiting || IsDisposed || generation != _hostGeneration) return;
                action();
            });
        }

        private void AttachHost(IHostController host, bool announce)
        {
            if (host == null) return;
            if (_host != null && _host != host) DetachHost();
            _host = host;
            _agentLostPending = false;
            _agentLinkUp = false;
            int generation = Interlocked.Increment(ref _hostGeneration);
            Interlocked.Exchange(ref _agentLinkDropped, 0);
            var agentClient = host as AgentHostClient;
            _onStateChanged = () =>
            {
                if (agentClient != null && !SafeConnected(agentClient) && generation == Volatile.Read(ref _hostGeneration)) Interlocked.Exchange(ref _agentLinkDropped, 1);
                PostForHost(generation, OnHostStateChanged);
            };
            _onSessionStarted = info => PostForHost(generation, () => OnHostSessionStarted(info));
            _onSessionEnded = (info, reason) => PostForHost(generation, () => OnHostSessionEnded(info, reason));
            _onChatReceived = (info, message) => QueueHostChat(generation, info, message);
            try
            {
                host.StateChanged += _onStateChanged;
                host.SessionStarted += _onSessionStarted;
                host.SessionEnded += _onSessionEnded;
                host.ChatReceived += _onChatReceived;
            }
            catch (Exception ex)
            {
                Log.Error("Không theo dõi được sự kiện của máy chủ", ex);
            }
            try { host.ConfirmHandler = request => ConfirmIncoming(request, generation); }
            catch (Exception ex) { Log.Error("Không đặt được hộp thoại xác nhận kết nối", ex); }
            if (host is AgentHostClient agent)
            {
                _onAgentDisconnected = () => PostForHost(generation, OnAgentLost);
                try
                {
                    agent.Disconnected += _onAgentDisconnected;
                    _agentWithHandler = agent;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không theo dõi được kết nối dịch vụ: " + ex.Message);
                }
                bool connected = true;
                try { connected = agent.Connected; }
                catch { }
                _agentLinkUp = connected;
                if (!connected) PostForHost(generation, OnAgentLost);
            }
            _switchingHost = false;
            RefreshHostState();
            EvaluatePasswordAfterSwitch();
            SyncHostSessions();
            UpdateSnapshots();
            if (announce) Log.Info("Đang dùng " + (SafeIsAgent(host) ? "dịch vụ RemoteDesk" : "máy chủ trong ứng dụng") + " ID " + (CurrentId() ?? "?"));
            if (!_exiting && (_settingsPushPending || SafeIsAgent(host))) PushHostSettings();
        }

        private IHostController DetachHost()
        {
            var host = _host;
            if (host != null && !_exiting) _hostChatInbox?.Flush();
            Interlocked.Increment(ref _hostGeneration);
            _agentLostPending = false;
            if (host == null) return null;
            RememberPasswordForSwitch(host);
            try
            {
                if (_onStateChanged != null) host.StateChanged -= _onStateChanged;
                if (_onSessionStarted != null) host.SessionStarted -= _onSessionStarted;
                if (_onSessionEnded != null) host.SessionEnded -= _onSessionEnded;
                if (_onChatReceived != null) host.ChatReceived -= _onChatReceived;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gỡ được sự kiện máy chủ: " + ex.Message);
            }
            try { host.ConfirmHandler = null; }
            catch (Exception ex) { Log.Warn("Không gỡ được hộp thoại xác nhận: " + ex.Message); }
            if (_agentWithHandler != null && _onAgentDisconnected != null)
            {
                try { _agentWithHandler.Disconnected -= _onAgentDisconnected; }
                catch { }
            }
            _agentWithHandler = null;
            _onAgentDisconnected = null;
            _onStateChanged = null;
            _onSessionStarted = null;
            _onSessionEnded = null;
            _onChatReceived = null;
            _host = null;
            _hostPassword = "";
            CloseIncomingForms();
            EndAllHostChats("Phiên trò chuyện đã kết thúc vì RemoteDesk chuyển chế độ hoạt động.");
            _hostSessions.Clear();
            _endedHere.Clear();
            if (!_exiting)
            {
                UpdateHostPanel();
                UpdateSessionIndicators();
            }
            return host;
        }

        private void OnHostStateChanged()
        {
            RefreshHostState();
            SyncHostSessions();
            CheckAgentLink();
        }

        private void RefreshHostState()
        {
            if (_exiting || IsDisposed) return;
            var host = _host;
            string id = null;
            string password = null;
            string status = null;
            var state = HostNetState.Offline;
            bool fixedActive = false;
            bool agent = false;
            int passwordLength = 0;
            if (host != null)
            {
                try
                {
                    id = host.Id;
                    password = host.Password;
                    state = host.NetState;
                    status = host.StatusText;
                    fixedActive = host.FixedPasswordActive;
                    agent = host.IsAgent;
                    var current = host.Settings;
                    if (current != null) passwordLength = current.PasswordLength;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được trạng thái máy chủ: " + ex.Message);
                }
            }
            string normalized = IdGen.NormalizeId(id);
            bool starting = host == null || _switchingHost;
            if (_requestedId != null)
            {
                if (normalized == _requestedId) _requestedId = null;
                else normalized = _requestedId;
            }
            if (normalized != null) _idText.Text = IdGen.FormatId(normalized);
            else if (!string.IsNullOrWhiteSpace(id)) _idText.Text = id.Trim();
            else _idText.Text = starting ? "Đang khởi động..." : "—";
            _idText.TextColor = normalized != null ? Theme.Text : Theme.TextMuted;
            string chipText;
            Color chipColor;
            if (starting)
            {
                chipText = _serviceBusy ? "Đang cấu hình dịch vụ..." : "Đang khởi động...";
                chipColor = Theme.Warning;
                if (string.IsNullOrWhiteSpace(status)) status = _serviceBusy ? "RemoteDesk đang cấu hình dịch vụ Windows. Vui lòng đợi trong giây lát." : "RemoteDesk đang khởi động phần cho phép điều khiển máy này.";
            }
            else
            {
                switch (state)
                {
                    case HostNetState.Online:
                        chipText = "Trực tuyến";
                        chipColor = Theme.Success;
                        break;
                    case HostNetState.LanOnly:
                        chipText = "Chỉ trong mạng LAN";
                        chipColor = Theme.Warning;
                        break;
                    case HostNetState.Starting:
                        chipText = "Đang kết nối...";
                        chipColor = Theme.Warning;
                        break;
                    default:
                        chipText = "Ngoại tuyến";
                        chipColor = Theme.Danger;
                        break;
                }
            }
            _currentStatus = status ?? "";
            _chipLanOnly = !starting && state == HostNetState.LanOnly;
            if (_statusChip.Text != chipText)
            {
                _statusChip.Text = chipText;
                LayoutHeader();
            }
            _statusChip.DotColor = chipColor;
            _toolTip.SetToolTip(_statusChip, string.IsNullOrWhiteSpace(status) ? chipText : status);
            string previousPassword = _hostPassword;
            _hostPassword = password ?? "";
            if (host != null && previousPassword.Length > 0 && _hostPassword.Length > 0 && !SamePassword(previousPassword, _hostPassword)) OnPasswordChangedInPlace(passwordLength);
            if (passwordLength > 0) _shownPasswordLength = passwordLength;
            UpdatePasswordDisplay();
            bool relayout = false;
            if (_showFixedLine != fixedActive)
            {
                _showFixedLine = fixedActive;
                _fixedPasswordLine.Visible = fixedActive;
                relayout = true;
            }
            if (_showServiceLine != agent)
            {
                _showServiceLine = agent;
                _serviceLine.Visible = agent;
                relayout = true;
            }
            _regenerateButton.Enabled = host != null && !_switchingHost;
            _copyBothButton.Enabled = normalized != null;
            _copyIdButton.Enabled = normalized != null;
            if (relayout) LayoutSurface();
            UpdateTrayText();
            UpdateSnapshots();
        }

        private void UpdatePasswordDisplay()
        {
            string text;
            if (_hostPassword.Length == 0) text = "—";
            else if (_passwordHidden) text = new string('•', Math.Max(6, _hostPassword.Length));
            else text = _hostPassword;
            _passwordText.Text = text;
            _revealButton.Checked = _passwordHidden;
            if (!Glyphs.Available) _revealButton.Text = _passwordHidden ? "Hiện" : "Ẩn";
            _toolTip.SetToolTip(_revealButton, _passwordHidden ? "Hiện mật khẩu" : "Ẩn mật khẩu");
        }

        private void TogglePasswordHidden()
        {
            _passwordHidden = !_passwordHidden;
            UpdatePasswordDisplay();
        }

        private static bool SamePassword(string a, string b) => string.Equals(IdGen.NormalizePassword(a), IdGen.NormalizePassword(b), StringComparison.Ordinal);

        private static int NormalizedPasswordLength(int length) => length < 4 || length > 32 ? 6 : length;

        private void OnPasswordChangedInPlace(int length)
        {
            bool lengthChanged = length > 0 && _shownPasswordLength > 0 && NormalizedPasswordLength(length) != NormalizedPasswordLength(_shownPasswordLength);
            bool afterSession = _config.RegeneratePasswordAfterSession && (_passwordDueAfterSession || _hostSessions.Count > 0);
            bool expected = _passwordRenewRequested || lengthChanged || afterSession;
            _passwordRenewRequested = false;
            _passwordDueAfterSession = false;
            _lastPasswordChangeMs = Clock.NowMs;
            if (expected) return;
            Log.Info("Máy chủ đã tự đổi mật khẩu tạm");
            ShowToast(PasswordChangedNotice);
        }

        private void RememberPasswordForSwitch(IHostController host)
        {
            string actual = "";
            int length = 0;
            try
            {
                actual = host.Password ?? "";
                var settings = host.Settings;
                if (settings != null) length = settings.PasswordLength;
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được mật khẩu tạm đang dùng: " + ex.Message);
            }
            bool dueAfterSession = _config.RegeneratePasswordAfterSession && (_hostSessions.Count > 0 || _passwordDueAfterSession);
            bool expected = _passwordRenewRequested || dueAfterSession;
            _passwordBeforeSwitch = _hostPassword.Length > 0 ? _hostPassword : actual;
            _passwordSwitchExpected = expected;
            _carryPassword = expected || actual.Length == 0 ? null : actual;
            _carryPasswordLength = length > 0 ? length : actual.Length;
            _passwordRenewRequested = false;
            _passwordDueAfterSession = false;
        }

        private string CarryPasswordFor(HostSettings settings)
        {
            string carry = _carryPassword;
            if (string.IsNullOrEmpty(carry) || settings == null) return null;
            int previous = _carryPasswordLength > 0 ? _carryPasswordLength : carry.Length;
            return NormalizedPasswordLength(previous) == NormalizedPasswordLength(settings.PasswordLength) ? carry : null;
        }

        private void EvaluatePasswordAfterSwitch()
        {
            string before = _passwordBeforeSwitch ?? "";
            int beforeLength = _carryPasswordLength;
            bool expected = _passwordSwitchExpected;
            _passwordBeforeSwitch = "";
            _passwordSwitchExpected = false;
            _carryPassword = null;
            _carryPasswordLength = 0;
            if (beforeLength > 0 && _shownPasswordLength > 0 && NormalizedPasswordLength(beforeLength) != NormalizedPasswordLength(_shownPasswordLength)) expected = true;
            _passwordChangedBySwitch = !expected && before.Length > 0 && _hostPassword.Length > 0 && !SamePassword(before, _hostPassword);
            if (_passwordChangedBySwitch) Log.Info("Mật khẩu tạm đã đổi khi RemoteDesk chuyển chế độ hoạt động");
        }

        private string WithPasswordNote(string message)
        {
            if (!_passwordChangedBySwitch) return message;
            _passwordChangedBySwitch = false;
            if (string.IsNullOrWhiteSpace(message)) return PasswordChangedNotice;
            string text = message.TrimEnd();
            char last = text[text.Length - 1];
            if (last != '.' && last != '!' && last != '?' && last != '…') text += ".";
            return text + " " + PasswordChangedNotice;
        }

        internal string CurrentId()
        {
            if (_requestedId != null) return _requestedId;
            var host = _host;
            if (host != null)
            {
                try
                {
                    string id = IdGen.NormalizeId(host.Id);
                    if (id != null) return id;
                }
                catch { }
            }
            return IdGen.NormalizeId(_config.Id);
        }

        private string CurrentStatusText() => _currentStatus;

        private string HostDisplayName()
        {
            var host = _host;
            if (host != null)
            {
                try
                {
                    var settings = host.Settings;
                    if (settings != null && !string.IsNullOrWhiteSpace(settings.DisplayName)) return settings.DisplayName.Trim();
                }
                catch { }
            }
            return string.IsNullOrWhiteSpace(_config.DisplayName) ? Environment.MachineName : _config.DisplayName.Trim();
        }

        private void CopyId()
        {
            string id = CurrentId();
            if (id == null)
            {
                ShowToast("Chưa có ID. Vui lòng đợi RemoteDesk khởi động xong.");
                return;
            }
            ShowToast(MainUiKit.CopyToClipboard(IdGen.FormatId(id)) ? "Đã sao chép ID " + IdGen.FormatId(id) : "Không sao chép được. Vui lòng thử lại.");
        }

        private void CopyIdAndPassword()
        {
            string id = CurrentId();
            if (id == null)
            {
                ShowToast("Chưa có ID. Vui lòng đợi RemoteDesk khởi động xong.");
                return;
            }
            string text = "Thông tin kết nối RemoteDesk" + Environment.NewLine + "ID: " + IdGen.FormatId(id);
            if (_hostPassword.Length > 0) text += Environment.NewLine + "Mật khẩu: " + _hostPassword;
            ShowToast(MainUiKit.CopyToClipboard(text) ? (_hostPassword.Length > 0 ? "Đã sao chép ID và mật khẩu" : "Đã sao chép ID") : "Không sao chép được. Vui lòng thử lại.");
        }

        private void RegeneratePassword()
        {
            var host = _host;
            if (host == null || _exiting) return;
            int generation = _hostGeneration;
            _regenerateButton.Enabled = false;
            _passwordRenewRequested = true;
            _commands.Post(() =>
            {
                bool ok = true;
                try
                {
                    if (host is AgentHostClient agent && !SafeConnected(agent))
                    {
                        ok = false;
                        Log.Warn("Chưa kết nối được dịch vụ RemoteDesk nên chưa đổi được mật khẩu");
                    }
                    else host.RegeneratePassword();
                }
                catch (Exception ex)
                {
                    ok = false;
                    Log.Warn("Không đổi được mật khẩu: " + ex.Message);
                }
                Ui.Post(() =>
                {
                    if (_exiting || IsDisposed) return;
                    if (!ok && generation == _hostGeneration) _passwordRenewRequested = false;
                    if (generation == _hostGeneration) RefreshHostState();
                    else _regenerateButton.Enabled = _host != null;
                    ShowToast(ok ? "Đã tạo mật khẩu mới" : "Không đổi được mật khẩu. Vui lòng thử lại.");
                });
            });
        }

        private void UpdateTrayText()
        {
            if (_tray == null) return;
            string id = CurrentId();
            string text = "RemoteDesk" + (id != null ? " — ID " + IdGen.FormatId(id) : "");
            int sessions = ActiveSessionCount();
            if (sessions > 0) text += " · " + sessions + " phiên";
            if (text.Length > 63) text = text.Substring(0, 63);
            try
            {
                if (_tray.Text != text) _tray.Text = text;
            }
            catch (Exception ex)
            {
                Log.Warn("Không cập nhật được biểu tượng khay: " + ex.Message);
            }
        }

        private List<HostSessionInfo> ReadHostSessions()
        {
            var fresh = new List<HostSessionInfo>();
            var host = _host;
            if (host == null) return fresh;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    fresh.Clear();
                    var sessions = host.Sessions;
                    if (sessions != null)
                    {
                        foreach (var session in sessions)
                        {
                            if (session != null) fresh.Add(session.Clone());
                        }
                    }
                    break;
                }
                catch (InvalidOperationException)
                {
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được danh sách phiên: " + ex.Message);
                    break;
                }
            }
            fresh.Sort((a, b) => a.StartedUtc.CompareTo(b.StartedUtc));
            return fresh;
        }

        private void SyncHostSessions()
        {
            if (_exiting) return;
            var fresh = ReadHostSessions();
            _hostSessions.Clear();
            _hostSessions.AddRange(fresh);
            UpdateHostPanel();
            UpdateSessionIndicators();
        }

        private void UpdateSessionIndicators()
        {
            if (_exiting || IsDisposed) return;
            int count = ActiveSessionCount();
            _tabs.SetBadge(3, count > 0 ? count.ToString() : null);
            UpdateTrayText();
            if (_tabs.SelectedIndex == 3)
            {
                UpdateToolbarState();
                RebuildList();
            }
        }

        private void OnHostSessionStarted(HostSessionInfo info)
        {
            var fresh = ReadHostSessions();
            if (info != null && !fresh.Exists(s => s.SessionId == info.SessionId)) fresh.Add(info.Clone());
            _hostSessions.Clear();
            _hostSessions.AddRange(fresh);
            if (info != null) Log.Info("Phiên điều khiển mới: " + MainText.ViewerLabel(info) + " — " + ModeText.Describe(info.Mode));
            UpdateHostPanel();
            UpdateSessionIndicators();
        }

        private void OnHostSessionEnded(HostSessionInfo info, string reason)
        {
            _hostChatInbox?.Flush();
            var fresh = ReadHostSessions();
            if (info != null) fresh.RemoveAll(s => s.SessionId == info.SessionId);
            _hostSessions.Clear();
            _hostSessions.AddRange(fresh);
            if (info != null)
            {
                if (_config.RegeneratePasswordAfterSession && (_lastPasswordChangeMs == 0 || Clock.NowMs - _lastPasswordChangeMs > PasswordChangeGraceMs)) _passwordDueAfterSession = true;
                bool endedHere = _endedHere.Remove(info.SessionId);
                if (_hostChats.TryGetValue(info.SessionId, out var chat)) EndHostChat(chat, MainText.ChatEndedText(reason, endedHere));
                ShowBalloon(MainText.SessionEndedText(info, reason, endedHere), ToolTipIcon.Info);
            }
            UpdateHostPanel();
            UpdateSessionIndicators();
        }

        private void QueueHostChat(int generation, HostSessionInfo info, ChatMsg message)
        {
            if (info == null || message == null) return;
            var inbox = _hostChatInbox;
            if (inbox == null) return;
            inbox.Add(new MainChatItem
            {
                Key = MainChatInbox.KeyOf(generation, info.SessionId),
                Generation = generation,
                Info = info,
                Sender = MainText.StripBidi(message.Sender),
                Text = message.Text ?? "",
                Time = MainChatInbox.LocalTime(message.TimeUtcTicks)
            });
        }

        private void DeliverHostChats(List<MainChatItem> batch, ICollection<long> droppedKeys)
        {
            if (_exiting || IsDisposed) return;
            int generation = _hostGeneration;
            var dropped = droppedKeys.Count > 0 ? new HashSet<long>(droppedKeys) : null;
            var touched = new List<HostChat>();
            HashSet<int> unavailable = null;
            bool failed = false;
            foreach (var item in batch)
            {
                if (item.Generation != generation || item.Info == null) continue;
                if (unavailable != null && unavailable.Contains(item.Info.SessionId)) continue;
                var chat = GetOrCreateHostChat(item.Info);
                if (chat == null)
                {
                    if (unavailable == null) unavailable = new HashSet<int>();
                    unavailable.Add(item.Info.SessionId);
                    continue;
                }
                if (!touched.Contains(chat))
                {
                    touched.Add(chat);
                    if (dropped != null && dropped.Remove(item.Key)) NoteDroppedHostChats(chat);
                }
                try
                {
                    string sender = string.IsNullOrWhiteSpace(item.Sender) ? MainText.PersonName(item.Info.ViewerName) : item.Sender;
                    chat.Form.AddMessage(sender, item.Text, item.Time, false);
                }
                catch (Exception ex)
                {
                    if (failed) continue;
                    failed = true;
                    Log.Error("Không hiển thị được tin nhắn", ex);
                }
            }
            if (dropped != null)
            {
                foreach (long key in dropped)
                {
                    if (MainChatInbox.GenerationOf(key) != generation) continue;
                    if (_hostChats.TryGetValue(MainChatInbox.SessionOf(key), out var chat) && !chat.Form.IsDisposed) NoteDroppedHostChats(chat);
                }
            }
            foreach (var chat in touched) RevealHostChat(chat);
            if (touched.Count > 0) RequestHostPanelRefresh();
        }

        private void NoteDroppedHostChats(HostChat chat)
        {
            long now = Clock.NowMs;
            if (chat.LastDropNoticeMs != 0 && now - chat.LastDropNoticeMs < ChatDropNoticeMs) return;
            chat.LastDropNoticeMs = now;
            try { chat.Form.AddSystemMessage(MainChatInbox.DroppedNotice); }
            catch (Exception ex) { Log.Warn("Không hiển thị được thông báo chat: " + ex.Message); }
        }

        private void RevealHostChat(HostChat chat)
        {
            if (chat == null || chat.Ended || _exiting || chat.Form.IsDisposed) return;
            if (chat.Form.Visible)
            {
                chat.RevealPending = false;
                return;
            }
            if (Clock.NowMs < chat.RevealHoldUntilMs)
            {
                chat.RevealPending = true;
                return;
            }
            chat.RevealPending = false;
            try { chat.Form.ShowNoActivate(); }
            catch (Exception ex) { Log.Warn("Không hiển thị được cửa sổ chat: " + ex.Message); }
        }

        private void RevealHeldHostChats()
        {
            if (_exiting || _hostChats.Count == 0) return;
            long now = Clock.NowMs;
            List<HostChat> due = null;
            foreach (var chat in _hostChats.Values)
            {
                if (!chat.RevealPending || now < chat.RevealHoldUntilMs) continue;
                if (due == null) due = new List<HostChat>();
                due.Add(chat);
            }
            if (due == null) return;
            foreach (var chat in due) RevealHostChat(chat);
        }

        private void RequestHostPanelRefresh()
        {
            if (_exiting || IsDisposed) return;
            long now = Clock.NowMs;
            if (_lastPanelRefreshMs != 0 && now - _lastPanelRefreshMs < PanelRefreshMinMs)
            {
                _panelRefreshDeferred = true;
                return;
            }
            _lastPanelRefreshMs = now;
            _panelRefreshDeferred = false;
            UpdateHostPanel();
        }

        private void FlushHostPanelRefresh()
        {
            if (!_panelRefreshDeferred || _exiting || IsDisposed) return;
            _panelRefreshDeferred = false;
            _lastPanelRefreshMs = Clock.NowMs;
            UpdateHostPanel();
        }

        private HostChat GetOrCreateHostChat(HostSessionInfo info)
        {
            if (_hostChats.TryGetValue(info.SessionId, out var existing) && !existing.Form.IsDisposed)
            {
                if (!existing.Ended) return existing;
                _hostChats.Remove(info.SessionId);
                if (!_retiredChats.Contains(existing)) _retiredChats.Add(existing);
            }
            int sessionId = info.SessionId;
            int generation = _hostGeneration;
            ChatForm form;
            try
            {
                form = new ChatForm("Chat với " + MainText.ViewerLabel(info), HostDisplayName(), text => SendHostChat(generation, sessionId, text));
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cửa sổ chat", ex);
                return null;
            }
            var chat = new HostChat { SessionId = sessionId, Form = form };
            form.UnreadChanged += () =>
            {
                if (Ui.IsUiThread) RequestHostPanelRefresh();
                else Ui.Post(RequestHostPanelRefresh);
            };
            form.VisibleChanged += (s, e) =>
            {
                if (form.Visible || _exiting || form.IsDisposed) return;
                if (!chat.Ended)
                {
                    chat.RevealHoldUntilMs = Clock.NowMs + ChatRevealHoldMs;
                    return;
                }
                Ui.Post(() =>
                {
                    if (!_exiting) RetireHostChat(chat);
                });
            };
            _hostChats[sessionId] = chat;
            return chat;
        }

        private void OpenHostChat(HostSessionInfo info)
        {
            if (info == null || _exiting) return;
            var chat = GetOrCreateHostChat(info);
            if (chat == null) return;
            chat.RevealHoldUntilMs = 0;
            chat.RevealPending = false;
            try
            {
                if (!chat.Form.Visible) chat.Form.Show();
                if (chat.Form.WindowState == FormWindowState.Minimized) chat.Form.WindowState = FormWindowState.Normal;
                chat.Form.Activate();
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được cửa sổ chat", ex);
            }
            UpdateHostPanel();
        }

        private void SendHostChat(int generation, int sessionId, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var host = _host;
            if (host == null || generation != _hostGeneration)
            {
                NotifyHostChat(sessionId, "Không gửi được tin nhắn: phiên kết nối đã kết thúc.");
                return;
            }
            _commands.Post(() =>
            {
                if (generation != Volatile.Read(ref _hostGeneration)) return;
                try { host.SendChat(sessionId, text); }
                catch (Exception ex)
                {
                    Log.Warn("Không gửi được tin nhắn: " + ex.Message);
                    Ui.Post(() => NotifyHostChat(sessionId, "Không gửi được tin nhắn. Vui lòng thử lại."));
                }
            });
        }

        private void NotifyHostChat(int sessionId, string text)
        {
            if (_exiting) return;
            if (_hostChats.TryGetValue(sessionId, out var chat) && !chat.Form.IsDisposed)
            {
                try { chat.Form.AddSystemMessage(text); }
                catch (Exception ex) { Log.Warn("Không hiển thị được thông báo chat: " + ex.Message); }
            }
        }

        private void EndHostChat(HostChat chat, string message)
        {
            if (chat == null || chat.Ended) return;
            chat.Ended = true;
            if (chat.Form.IsDisposed) return;
            try
            {
                chat.Form.SetConnected(false);
                if (!string.IsNullOrEmpty(message)) chat.Form.AddSystemMessage(message);
            }
            catch (Exception ex)
            {
                Log.Warn("Không cập nhật được cửa sổ chat: " + ex.Message);
            }
            if (chat.Form.Visible) return;
            if (chat.RevealPending && !_exiting)
            {
                chat.RevealPending = false;
                try
                {
                    chat.Form.ShowNoActivate();
                    if (chat.Form.Visible) return;
                }
                catch (Exception ex)
                {
                    Log.Warn("Không hiển thị được cửa sổ chat: " + ex.Message);
                }
            }
            RetireHostChat(chat);
        }

        private void RetireHostChat(HostChat chat)
        {
            if (chat == null) return;
            if (_hostChats.TryGetValue(chat.SessionId, out var current) && current == chat) _hostChats.Remove(chat.SessionId);
            _retiredChats.Remove(chat);
            try
            {
                if (!chat.Form.IsDisposed) chat.Form.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("Không đóng được cửa sổ chat: " + ex.Message);
            }
        }

        private void EndAllHostChats(string message)
        {
            foreach (var chat in new List<HostChat>(_hostChats.Values))
            {
                EndHostChat(chat, message);
                if (!chat.Form.IsDisposed && !_retiredChats.Contains(chat)) _retiredChats.Add(chat);
            }
            _hostChats.Clear();
        }

        private int UnreadCountFor(int sessionId)
        {
            if (!_hostChats.TryGetValue(sessionId, out var chat) || chat.Form.IsDisposed) return 0;
            try { return chat.Form.UnreadCount; }
            catch { return 0; }
        }

        private void UpdateHostPanel()
        {
            if (_exiting || IsDisposed) return;
            if (_hostSessions.Count == 0)
            {
                if (_hostPanel != null && !_hostPanel.IsDisposed) _hostPanel.HidePanel();
                return;
            }
            try
            {
                if (_hostPanel == null || _hostPanel.IsDisposed)
                {
                    _hostPanel = new MainHostPanel();
                    _hostPanel.ChatRequested += OpenHostChat;
                    _hostPanel.ToggleControlRequested += ToggleHostControl;
                    _hostPanel.DisconnectRequested += DisconnectHostSession;
                    _hostPanel.OpenMainRequested += ShowMainWindow;
                }
                _hostPanel.SetSessions(_hostSessions, UnreadCountFor);
                if (!HeadlessMode) _hostPanel.ShowPanel();
            }
            catch (Exception ex)
            {
                Log.Error("Không hiển thị được bảng phiên", ex);
            }
        }

        private void ToggleHostControl(HostSessionInfo info)
        {
            var host = _host;
            if (info == null || host == null || _exiting) return;
            int sessionId = info.SessionId;
            bool allow = !info.ControlAllowed;
            int generation = _hostGeneration;
            foreach (var session in _hostSessions)
            {
                if (session.SessionId == sessionId) session.ControlAllowed = allow;
            }
            UpdateHostPanel();
            if (_tabs.SelectedIndex == 3) RebuildList();
            string name = MainText.PersonName(info.ViewerName);
            ShowToast(allow ? "Đã cho phép " + name + " điều khiển trở lại" : "Đã tạm dừng quyền điều khiển của " + name);
            _commands.Post(() =>
            {
                if (generation != Volatile.Read(ref _hostGeneration)) return;
                try { host.SetControlAllowed(sessionId, allow); }
                catch (Exception ex)
                {
                    Log.Warn("Không đổi được quyền điều khiển: " + ex.Message);
                    Ui.Post(() => ShowToast("Không thay đổi được quyền điều khiển. Vui lòng thử lại."));
                }
                PostForHost(generation, SyncHostSessions);
            });
        }

        private void DisconnectHostSession(HostSessionInfo info)
        {
            var host = _host;
            if (info == null || host == null || _exiting) return;
            int sessionId = info.SessionId;
            int generation = _hostGeneration;
            _endedHere.Add(sessionId);
            _commands.Post(() =>
            {
                if (generation != Volatile.Read(ref _hostGeneration)) return;
                try { host.DisconnectSession(sessionId, "Người dùng máy kia đã ngắt kết nối"); }
                catch (Exception ex)
                {
                    Log.Warn("Không ngắt được phiên: " + ex.Message);
                    Ui.Post(() =>
                    {
                        if (generation == _hostGeneration) _endedHere.Remove(sessionId);
                        ShowToast("Không ngắt được phiên. Vui lòng thử lại.");
                    });
                }
                PostForHost(generation, SyncHostSessions);
            });
        }

        private void DisconnectEverything()
        {
            if (_exiting) return;
            int incoming = _hostSessions.Count;
            int outgoing = _outgoing.Count;
            if (incoming + outgoing == 0)
            {
                ShowToast("Không có phiên nào đang mở.");
                return;
            }
            if (Visible)
            {
                int total = incoming + outgoing;
                string text = total == 1 ? "Phiên đang mở sẽ bị ngắt." : "Tất cả " + total + " phiên đang mở sẽ bị ngắt.";
                if (!MainMessageDialog.Confirm(this, "Ngắt tất cả kết nối?", text, MainMessageKind.Question, "Ngắt kết nối", FlatKind.Danger, false)) return;
            }
            var host = _host;
            if (host != null && incoming > 0)
            {
                int generation = _hostGeneration;
                foreach (var session in _hostSessions) _endedHere.Add(session.SessionId);
                _commands.Post(() =>
                {
                    if (generation != Volatile.Read(ref _hostGeneration)) return;
                    try { host.DisconnectAll("Người dùng máy kia đã ngắt kết nối"); }
                    catch (Exception ex) { Log.Warn("Không ngắt được các phiên: " + ex.Message); }
                    PostForHost(generation, SyncHostSessions);
                });
            }
            foreach (var entry in _outgoing.ToArray()) CloseOutgoingWindow(entry);
        }

        private bool ConfirmIncoming(IncomingRequest request, int generation)
        {
            if (request == null || _exiting) return false;
            var pending = new PendingAnswer();
            long answerBy = Clock.NowMs + ConfirmSeconds * 1000L;
            MainIncomingForm dialog = null;
            Ui.Post(() =>
            {
                if (pending.IsDone) return;
                long remaining = answerBy - Clock.NowMs;
                if (_exiting || IsDisposed || generation != _hostGeneration || remaining < ConfirmMinimumShowMs)
                {
                    pending.Complete(false);
                    return;
                }
                MainIncomingForm shown = null;
                try
                {
                    int seconds = (int)Math.Min(ConfirmSeconds, (remaining + 999) / 1000);
                    shown = new MainIncomingForm(request, seconds);
                    dialog = shown;
                    var form = shown;
                    form.Answered += allowed => pending.Complete(allowed);
                    form.FormClosed += (s, e) =>
                    {
                        _incomingForms.Remove(form);
                        pending.Complete(false);
                    };
                    _incomingForms.Add(form);
                    form.Show();
                }
                catch (Exception ex)
                {
                    Log.Error("Không hiển thị được yêu cầu kết nối", ex);
                    if (shown != null)
                    {
                        _incomingForms.Remove(shown);
                        try { shown.Dispose(); }
                        catch { }
                    }
                    pending.Complete(false);
                }
            });
            long deadline = answerBy + ConfirmGraceMs;
            bool result;
            while (!pending.Wait(250, out result))
            {
                if (_exiting || generation != Volatile.Read(ref _hostGeneration) || Clock.NowMs >= deadline)
                {
                    pending.Complete(false);
                    pending.Wait(0, out result);
                    Ui.Post(() =>
                    {
                        if (dialog != null && !dialog.IsDisposed) dialog.Close();
                    });
                    break;
                }
            }
            Log.Info("Yêu cầu kết nối từ " + MainText.PersonName(request.ViewerName) + ": " + (result ? "đã cho phép" : "đã từ chối"));
            return result;
        }

        private bool HasOpenIncomingForms()
        {
            _incomingForms.RemoveAll(form => form == null || form.IsDisposed);
            return _incomingForms.Count > 0;
        }

        private void CloseIncomingForms()
        {
            foreach (var form in _incomingForms.ToArray())
            {
                try
                {
                    if (!form.IsDisposed) form.Close();
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đóng được hộp thoại kết nối: " + ex.Message);
                }
            }
            _incomingForms.Clear();
        }

        private void DisposeHostUi()
        {
            foreach (var chat in new List<HostChat>(_hostChats.Values))
            {
                try { chat.Form.Dispose(); }
                catch { }
            }
            _hostChats.Clear();
            foreach (var chat in _retiredChats.ToArray())
            {
                try { chat.Form.Dispose(); }
                catch { }
            }
            _retiredChats.Clear();
            if (_hostPanel != null)
            {
                try { _hostPanel.Dispose(); }
                catch { }
                _hostPanel = null;
            }
        }

        private static void DisposeHostQuietly(IHostController host)
        {
            if (host == null) return;
            try { host.Dispose(); }
            catch (Exception ex) { Log.Warn("Không đóng được máy chủ: " + ex.Message); }
        }

        private static void DisposeHostAsync(IHostController host)
        {
            if (host == null) return;
            MainBackground.Run("đóng máy chủ", () => DisposeHostQuietly(host));
        }

        private static IHostController CreateLocalEngine(HostSettings settings, string carryPassword)
        {
            HostEngine engine = null;
            try
            {
                engine = new HostEngine(settings);
                if (!string.IsNullOrEmpty(carryPassword)) KeepTemporaryPassword(engine, carryPassword);
                engine.Start();
                return engine;
            }
            catch (Exception ex)
            {
                Log.Error("Không khởi động được máy chủ trong ứng dụng", ex);
                if (engine != null) DisposeHostQuietly(engine);
                return null;
            }
        }

        private static void KeepTemporaryPassword(HostEngine engine, string password)
        {
            bool kept;
            try { kept = engine.SetTemporaryPassword(password); }
            catch (Exception ex)
            {
                Log.Warn("Không giữ được mật khẩu tạm cũ: " + ex.Message);
                return;
            }
            if (kept) Log.Info("Đã giữ nguyên mật khẩu tạm khi khởi động lại máy chủ trong ứng dụng");
            else Log.Warn("Mật khẩu tạm cũ không hợp lệ, máy chủ dùng mật khẩu tạm mới");
        }

        private IHostController WaitForAgent(int timeoutMs)
        {
            long deadline = Clock.NowMs + timeoutMs;
            while (!_exiting)
            {
                AgentHostClient agent = null;
                try { agent = AgentHostClient.TryConnect(3000); }
                catch (Exception ex) { Log.Warn("Chưa kết nối được dịch vụ: " + ex.Message); }
                if (agent != null) return agent;
                if (Clock.NowMs >= deadline) break;
                Thread.Sleep(1000);
            }
            return null;
        }

        private HostSettings LocalHostSettings()
        {
            var settings = _config.ToHostSettings();
            settings.AgentMode = false;
            return settings;
        }

        private void EnsureHostRunning()
        {
            if (_exiting || _host != null || _switchingHost || _serviceBusy) return;
            _switchingHost = true;
            RefreshHostState();
            var settings = LocalHostSettings();
            string carry = CarryPasswordFor(settings);
            MainBackground.StartThread("khởi động máy chủ", () =>
            {
                IHostController next = null;
                if (!HeadlessMode)
                {
                    try { next = AgentHostClient.TryConnect(1500); }
                    catch (Exception ex) { Log.Warn("Không kết nối được dịch vụ: " + ex.Message); }
                }
                if (next == null) next = CreateLocalEngine(settings, carry);
                Ui.Post(() =>
                {
                    FinishHostSwitch(next, null, null, next != null);
                    string note = WithPasswordNote(null);
                    if (note != null) ShowToast(note);
                });
            });
        }

        private void FinishHostSwitch(IHostController next, Action<bool, string> done, string message, bool ok)
        {
            _switchingHost = false;
            _serviceBusy = false;
            _passwordChangedBySwitch = false;
            if (_exiting || IsDisposed)
            {
                DisposeHostAsync(next);
                return;
            }
            if (next != null) AttachHost(next, true);
            else
            {
                RefreshHostState();
                _currentStatus = "Không khởi động được phần cho phép điều khiển. RemoteDesk sẽ thử lại sau ít giây.";
                _statusChip.Text = "Ngoại tuyến";
                _statusChip.DotColor = Theme.Danger;
                _toolTip.SetToolTip(_statusChip, _currentStatus);
                LayoutHeader();
            }
            if (done != null)
            {
                try { done(ok, WithPasswordNote(message)); }
                catch (Exception ex) { Log.Error("Lỗi xử lý kết quả dịch vụ", ex); }
            }
        }

        private void OnAgentLost()
        {
            if (_exiting) return;
            var current = _host;
            if (!SafeIsAgent(current)) return;
            if (_serviceBusy || _switchingHost)
            {
                _agentLostPending = true;
                return;
            }
            _agentLostPending = false;
            Log.Warn("Mất kết nối với dịch vụ RemoteDesk, đang kết nối lại");
            var old = DetachHost();
            _switchingHost = true;
            _serviceBusy = true;
            RefreshHostState();
            var settings = LocalHostSettings();
            string carry = CarryPasswordFor(settings);
            MainBackground.StartThread("kết nối lại dịch vụ", () =>
            {
                DisposeHostQuietly(old);
                IHostController next = null;
                if (ServiceRunningQuietly()) next = WaitForAgent(15000);
                else Log.Info("Dịch vụ RemoteDesk không chạy, chuyển sang chạy dưới dạng ứng dụng");
                bool agent = next != null;
                if (next == null) next = CreateLocalEngine(settings, carry);
                Ui.Post(() =>
                {
                    FinishHostSwitch(next, null, null, true);
                    if (_exiting) return;
                    if (agent)
                    {
                        string note = WithPasswordNote(null);
                        if (note != null) ShowToast(note);
                        return;
                    }
                    ShowBalloon(WithPasswordNote("Mất kết nối với dịch vụ RemoteDesk. Đã chuyển sang chạy dưới dạng ứng dụng."), ToolTipIcon.Warning);
                });
            });
        }

        private void ResumeAgentLost()
        {
            if (!_agentLostPending) return;
            _agentLostPending = false;
            if (_exiting || IsDisposed) return;
            OnAgentLost();
        }

        private static bool ServiceRunningQuietly()
        {
            try { return ServiceInstallerTool.IsRunning(); }
            catch (Exception ex)
            {
                Log.Warn("Không kiểm tra được trạng thái dịch vụ: " + ex.Message);
                return true;
            }
        }

        private void ProbeAgent()
        {
            if (_agentLostPending && !_exiting && !_serviceBusy && !_switchingHost)
            {
                ResumeAgentLost();
                return;
            }
            if (_exiting || _serviceBusy || _switchingHost || _probeRunning || HeadlessMode) return;
            var current = _host;
            if (current == null)
            {
                EnsureHostRunning();
                return;
            }
            if (SafeIsAgent(current) || _hostSessions.Count > 0 || HasOpenIncomingForms()) return;
            _probeRunning = true;
            MainBackground.Run("kiểm tra dịch vụ", () =>
            {
                AgentHostClient agent = null;
                try { agent = AgentHostClient.TryConnect(1500); }
                catch (Exception ex)
                {
                    if (!_probeFailureLogged)
                    {
                        _probeFailureLogged = true;
                        Log.Warn("Không kiểm tra được dịch vụ: " + ex.Message);
                    }
                }
                Ui.Post(() =>
                {
                    _probeRunning = false;
                    if (agent == null) return;
                    if (_exiting || IsDisposed || _serviceBusy || _switchingHost || _host != current || _hostSessions.Count > 0 || HasOpenIncomingForms())
                    {
                        DisposeHostAsync(agent);
                        return;
                    }
                    var old = DetachHost();
                    DisposeHostAsync(old);
                    AttachHost(agent, true);
                    ShowBalloon(WithPasswordNote("RemoteDesk đã kết nối với dịch vụ — hỗ trợ màn hình UAC và khóa máy."), ToolTipIcon.Info);
                });
            });
        }

        internal void InstallService(Action<bool, string> done)
        {
            if (_serviceBusy || _switchingHost || _exiting)
            {
                done?.Invoke(false, "Đang có một thao tác khác với dịch vụ. Vui lòng đợi.");
                return;
            }
            _serviceBusy = true;
            var old = DetachHost();
            _switchingHost = true;
            RefreshHostState();
            var config = _config;
            var fallback = LocalHostSettings();
            string carry = CarryPasswordFor(fallback);
            MainBackground.StartThread("cài đặt dịch vụ", () =>
            {
                DisposeHostQuietly(old);
                bool ok = false;
                string error = null;
                try { ok = ServiceInstallerTool.RequestInstall(config, out error); }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Error("Không cài đặt được dịch vụ", ex);
                }
                IHostController next = null;
                if (ok) next = WaitForAgent(30000);
                bool agentConnected = next != null;
                if (next == null) next = CreateLocalEngine(fallback, carry);
                string message;
                if (ok && agentConnected) message = "Đã cài đặt dịch vụ RemoteDesk. Máy này có thể được điều khiển cả ở màn hình UAC và màn hình khóa.";
                else if (ok) message = "Đã cài đặt dịch vụ nhưng chưa kết nối được tới dịch vụ. RemoteDesk sẽ tự kết nối khi dịch vụ sẵn sàng.";
                else message = string.IsNullOrWhiteSpace(error) ? "Không cài đặt được dịch vụ." : error;
                Ui.Post(() => FinishHostSwitch(next, done, message, ok));
            });
        }

        internal void UninstallService(Action<bool, string> done)
        {
            if (_serviceBusy || _switchingHost || _exiting)
            {
                done?.Invoke(false, "Đang có một thao tác khác với dịch vụ. Vui lòng đợi.");
                return;
            }
            _serviceBusy = true;
            RefreshHostState();
            MainBackground.StartThread("gỡ dịch vụ", () =>
            {
                bool ok = false;
                string error = null;
                try { ok = ServiceInstallerTool.RequestUninstall(out error); }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Error("Không gỡ được dịch vụ", ex);
                }
                Ui.Post(() =>
                {
                    if (_exiting || IsDisposed)
                    {
                        _serviceBusy = false;
                        return;
                    }
                    if (!ok)
                    {
                        _serviceBusy = false;
                        RefreshHostState();
                        done?.Invoke(false, string.IsNullOrWhiteSpace(error) ? "Không gỡ được dịch vụ." : error);
                        ResumeAgentLost();
                        return;
                    }
                    if (!SafeIsAgent(_host) && _host != null)
                    {
                        _serviceBusy = false;
                        RefreshHostState();
                        done?.Invoke(true, "Đã gỡ dịch vụ RemoteDesk.");
                        PushHostSettings();
                        return;
                    }
                    var old = DetachHost();
                    _switchingHost = true;
                    RefreshHostState();
                    var settings = LocalHostSettings();
                    string carry = CarryPasswordFor(settings);
                    MainBackground.StartThread("khởi động máy chủ", () =>
                    {
                        DisposeHostQuietly(old);
                        var next = CreateLocalEngine(settings, carry);
                        Ui.Post(() => FinishHostSwitch(next, done, "Đã gỡ dịch vụ. RemoteDesk chuyển sang chạy dưới dạng ứng dụng.", true));
                    });
                });
            });
        }

        internal void ApplySettingsChange(MainConfigSnapshot before, MainConfigSnapshot after)
        {
            if (before == null || after == null || _exiting) return;
            SaveConfigNow();
            if (before.StartWithWindows != after.StartWithWindows)
            {
                bool enable = after.StartWithWindows;
                MainBackground.Run("khởi động cùng Windows", () => Autostart.Set(enable));
            }
            if (before.PasswordLength != after.PasswordLength) _passwordRenewRequested = true;
            string newId = IdGen.NormalizeId(after.Id);
            if (newId != null && !string.Equals(IdGen.NormalizeId(before.Id), newId, StringComparison.Ordinal))
            {
                _requestedId = newId;
                Log.Info("Đã tạo ID mới cho máy này: " + IdGen.FormatId(newId));
            }
            if (before.HostSettingsDiffer(after)) PushHostSettings();
            if (before.RunRelayServer != after.RunRelayServer || before.RelayServerPort != after.RelayServerPort) _relayHost.Apply(after.RunRelayServer, after.RelayServerPort);
            if (!string.Equals(before.RelayServer, after.RelayServer, StringComparison.OrdinalIgnoreCase))
            {
                _presence.Clear();
                UpdateSnapshots();
                QueryPresence();
            }
            UpdateSnapshots();
            RefreshHostState();
            RebuildList();
        }

        private bool HostReadyForSettings(IHostController host)
        {
            if (host == null || _switchingHost) return false;
            var agent = host as AgentHostClient;
            return agent == null || SafeConnected(agent);
        }

        private void CheckAgentLink()
        {
            if (_exiting || IsDisposed || _switchingHost) return;
            var agent = _host as AgentHostClient;
            if (agent == null) return;
            if (Interlocked.Exchange(ref _agentLinkDropped, 0) != 0) _agentLinkUp = false;
            bool connected = SafeConnected(agent);
            if (connected == _agentLinkUp) return;
            _agentLinkUp = connected;
            if (!connected) return;
            Log.Info("Đã kết nối lại dịch vụ RemoteDesk, gửi lại cài đặt máy chủ");
            PushHostSettings();
        }

        private HostSettings BuildPushSettings(IHostController host)
        {
            HostSettings settings;
            try { settings = _config.ToHostSettings(); }
            catch (Exception ex)
            {
                Log.Error("Không tạo được cài đặt máy chủ", ex);
                return null;
            }
            bool agent = SafeIsAgent(host);
            HostSettings current = null;
            try { current = host.Settings; }
            catch (Exception ex) { Log.Warn("Không đọc được cài đặt hiện tại của máy chủ: " + ex.Message); }
            settings.AgentMode = current != null ? current.AgentMode : agent;
            if (agent)
            {
                settings.Id = _requestedId ?? (current != null && !string.IsNullOrEmpty(current.Id) ? current.Id : "");
                settings.RelaySecret = "";
            }
            return settings;
        }

        private void PushHostSettings()
        {
            if (_exiting || IsDisposed) return;
            var host = _host;
            if (!HostReadyForSettings(host))
            {
                _settingsPushPending = true;
                if (host is AgentHostClient) _agentLinkUp = false;
                return;
            }
            if (_settingsPushRunning)
            {
                _settingsPushAgain = true;
                return;
            }
            var settings = BuildPushSettings(host);
            if (settings == null)
            {
                _settingsPushPending = true;
                return;
            }
            _settingsPushPending = false;
            _settingsPushRunning = true;
            if (host is AgentHostClient) _agentLinkUp = true;
            int generation = _hostGeneration;
            _commands.Post(() =>
            {
                bool delivered = false;
                string error = null;
                if (generation == Volatile.Read(ref _hostGeneration))
                {
                    try
                    {
                        host.ApplySettings(settings);
                        delivered = true;
                    }
                    catch (Exception ex)
                    {
                        error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                        Log.Error("Không áp dụng được cài đặt", ex);
                    }
                }
                Ui.Post(() => OnSettingsPushDone(generation, delivered, error));
            });
        }

        private void OnSettingsPushDone(int generation, bool delivered, string error)
        {
            _settingsPushRunning = false;
            if (_exiting || IsDisposed) return;
            bool again = _settingsPushAgain;
            _settingsPushAgain = false;
            if (!delivered)
            {
                _settingsPushPending = true;
                if (error != null) ShowToast("Không áp dụng được cài đặt cho máy chủ: " + error);
            }
            if (generation == _hostGeneration) OnHostStateChanged();
            if (again || (!delivered && error == null)) PushHostSettings();
        }
    }
}
