using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed partial class MainForm
    {
        private readonly Dictionary<string, bool> _presence = new Dictionary<string, bool>();
        private readonly Dictionary<AddressBookEntry, int> _bookKeys = new Dictionary<AddressBookEntry, int>();
        private int _nextBookKey;
        private List<LanPeer> _lanPeers = new List<LanPeer>();
        private bool _lanSearching;
        private bool _lanSearched;
        private bool _lanFailed;
        private long _lanLastSearchMs;
        private bool _presenceRunning;

        private void OnTabChanged()
        {
            if (_exiting) return;
            if (MainTouchKeypad.IsOpenFor(_searchBox.Box)) MainTouchKeypad.CloseCurrent();
            if (_searchBox.Text.Length > 0) _searchBox.Text = "";
            _list.ScrollToTop();
            UpdateToolbarState();
            RebuildList();
            if (_tabs.SelectedIndex == 2) SearchLan(false);
        }

        private void RefreshCurrentTab()
        {
            if (_exiting) return;
            switch (_tabs.SelectedIndex)
            {
                case 2:
                    SearchLan(true);
                    break;
                case 3:
                    SyncHostSessions();
                    break;
                default:
                    QueryPresence();
                    break;
            }
            RebuildList();
        }

        private void RebuildList()
        {
            if (_exiting || _list == null || IsDisposed) return;
            var items = new List<MainListItem>();
            try
            {
                switch (_tabs.SelectedIndex)
                {
                    case 0:
                        BuildBookItems(items);
                        break;
                    case 1:
                        BuildRecentItems(items);
                        break;
                    case 2:
                        BuildLanItems(items);
                        break;
                    default:
                        BuildSessionItems(items);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không dựng được danh sách", ex);
            }
            _list.SetItems(items);
        }

        private string FilterText => _searchBox.Text.Trim();

        private static bool Matches(string filter, params string[] fields)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            string folded = MainText.Fold(filter);
            string compact = folded.Replace(" ", "");
            foreach (var field in fields)
            {
                if (string.IsNullOrEmpty(field)) continue;
                string value = MainText.Fold(field);
                if (value.IndexOf(folded, StringComparison.Ordinal) >= 0) return true;
                if (compact.Length > 0 && value.Replace(" ", "").IndexOf(compact, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private bool? PresenceOf(string id)
        {
            if (id == null) return null;
            if (_presence.TryGetValue(id, out bool online)) return online;
            return null;
        }

        private static void ApplyPresence(MainListItem item, bool? online)
        {
            if (!online.HasValue) return;
            item.Presence = online.Value ? Theme.Success : MainPaint.PresenceOffline;
            item.Detail = online.Value ? "Trực tuyến" : "Ngoại tuyến";
        }

        private static string BookTitle(AddressBookEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.Name)) return entry.Name.Trim();
            return MainText.DisplayTarget(entry.Target);
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string line = text.Trim();
            int cut = line.IndexOfAny(new[] { '\r', '\n' });
            if (cut >= 0) line = line.Substring(0, cut).Trim();
            return line.Length > 80 ? line.Substring(0, 80) + "…" : line;
        }

        private int KeyFor(AddressBookEntry entry)
        {
            if (!_bookKeys.TryGetValue(entry, out int key))
            {
                key = ++_nextBookKey;
                _bookKeys[entry] = key;
            }
            return key;
        }

        private void PruneBookKeys()
        {
            if (_bookKeys.Count <= _config.AddressBook.Count + 16) return;
            var live = new HashSet<AddressBookEntry>(_config.AddressBook.Where(e => e != null));
            foreach (var stale in _bookKeys.Keys.Where(k => !live.Contains(k)).ToList()) _bookKeys.Remove(stale);
        }

        private static string TargetLine(string target)
        {
            string id = IdGen.NormalizeId(target);
            return id != null ? "ID " + IdGen.FormatId(id) : (target ?? "").Trim();
        }

        private void BuildBookItems(List<MainListItem> items)
        {
            PruneBookKeys();
            string filter = FilterText;
            var entries = _config.AddressBook.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Target)).OrderBy(BookTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var entry in entries)
            {
                string title = BookTitle(entry);
                string address = TargetLine(entry.Target);
                if (!Matches(filter, title, address, entry.Target, entry.Notes)) continue;
                string notes = FirstLine(entry.Notes);
                var item = new MainListItem
                {
                    Key = "book:" + KeyFor(entry),
                    Title = title,
                    Subtitle = notes.Length > 0 ? address + " · " + notes : address,
                    AvatarColor = MainPaint.AvatarColor(title),
                    Tag = entry
                };
                ApplyPresence(item, PresenceOf(IdGen.NormalizeId(entry.Target)));
                if (item.Detail.Length == 0 && !string.IsNullOrEmpty(entry.PasswordProtected)) item.Detail = "Đã lưu mật khẩu";
                item.AddAction("connect", "Kết nối", Glyphs.Forward, FlatKind.Primary);
                item.AddAction("edit", "Sửa", Glyphs.Edit, FlatKind.Secondary);
                item.AddAction("delete", "Xóa", Glyphs.Delete, FlatKind.Danger);
                items.Add(item);
            }
            _list.EmptyGlyph = Glyphs.Contact;
            _list.EmptyText = _config.AddressBook.Count == 0
                ? "Danh bạ đang trống.\nNhấn “Thêm” hoặc chọn “Lưu vào danh bạ” khi kết nối để lưu các máy hay dùng."
                : "Không tìm thấy máy nào phù hợp với “" + filter + "”.";
        }

        private void BuildRecentItems(List<MainListItem> items)
        {
            string filter = FilterText;
            var usedKeys = new HashSet<string>();
            foreach (var recent in _config.Recent)
            {
                if (recent == null || string.IsNullOrWhiteSpace(recent.Target)) continue;
                var book = FindBookEntry(recent.Target);
                string display = MainText.DisplayTarget(recent.Target);
                string name = book != null && !string.IsNullOrWhiteSpace(book.Name) ? book.Name.Trim() : (recent.Name ?? "").Trim();
                string title = name.Length > 0 ? name : display;
                string address = TargetLine(recent.Target);
                if (!Matches(filter, title, address, recent.Target)) continue;
                string when = MainText.Relative(recent.TimeUtcTicks);
                string key = "recent:" + MainText.TargetKey(recent.Target);
                int suffix = 1;
                while (!usedKeys.Add(key)) key = "recent:" + MainText.TargetKey(recent.Target) + "#" + (++suffix);
                var item = new MainListItem
                {
                    Key = key,
                    Title = title,
                    Subtitle = when.Length > 0 ? address + " · " + when : address,
                    AvatarColor = MainPaint.AvatarColor(title),
                    Glyph = Glyphs.History,
                    Tag = recent
                };
                ApplyPresence(item, PresenceOf(IdGen.NormalizeId(recent.Target)));
                item.AddAction("connect", "Kết nối", Glyphs.Forward, FlatKind.Primary);
                if (book == null) item.AddAction("save", "Lưu", Glyphs.Save, FlatKind.Secondary);
                item.AddAction("remove", "Xóa", Glyphs.Delete, FlatKind.Secondary);
                items.Add(item);
            }
            _list.EmptyGlyph = Glyphs.History;
            _list.EmptyText = _config.Recent.Count == 0
                ? "Chưa có kết nối nào gần đây.\nCác máy bạn đã kết nối sẽ hiện ở đây để kết nối lại nhanh."
                : "Không tìm thấy máy nào phù hợp với “" + filter + "”.";
        }

        private static string PeerAddress(LanPeer peer)
        {
            string address = (peer.Address ?? "").Trim();
            if (peer.Port <= 0 || peer.Port == Endpoints.DirectPort) return address;
            return address.IndexOf(':') >= 0 ? "[" + address + "]:" + peer.Port : address + ":" + peer.Port;
        }

        private static string LanTarget(LanPeer peer) => IdGen.NormalizeId(peer.Id) ?? PeerAddress(peer);

        private static string PeerName(LanPeer peer)
        {
            string name = MainText.MachineName(peer.Name);
            if (name.Length > 0) return name;
            string id = IdGen.NormalizeId(peer.Id);
            return id != null ? IdGen.FormatId(id) : PeerAddress(peer);
        }

        private List<LanPeer> VisibleLanPeers()
        {
            string myId = CurrentId();
            var result = new List<LanPeer>();
            var seen = new HashSet<string>();
            foreach (var peer in _lanPeers)
            {
                if (peer == null) continue;
                string id = IdGen.NormalizeId(peer.Id);
                if (id != null && id == myId) continue;
                string key = id ?? PeerAddress(peer);
                if (!seen.Add(key)) continue;
                result.Add(peer);
            }
            result.Sort((a, b) => string.Compare(PeerName(a), PeerName(b), StringComparison.CurrentCultureIgnoreCase));
            return result;
        }

        private void BuildLanItems(List<MainListItem> items)
        {
            foreach (var peer in VisibleLanPeers())
            {
                string id = IdGen.NormalizeId(peer.Id);
                string name = PeerName(peer);
                var parts = new List<string>();
                if (id != null) parts.Add("ID " + IdGen.FormatId(id));
                parts.Add("IP " + PeerAddress(peer));
                if (!string.IsNullOrWhiteSpace(peer.Version)) parts.Add("bản " + peer.Version.Trim());
                var item = new MainListItem
                {
                    Key = "lan:" + (id ?? PeerAddress(peer)),
                    Title = name,
                    Subtitle = string.Join(" · ", parts),
                    AvatarColor = MainPaint.AvatarColor(name),
                    Glyph = Glyphs.Computer,
                    Presence = Theme.Success,
                    Tag = peer
                };
                item.AddAction("connect", "Kết nối", Glyphs.Forward, FlatKind.Primary);
                if (FindBookEntry(LanTarget(peer)) == null) item.AddAction("save", "Lưu", Glyphs.Save, FlatKind.Secondary);
                items.Add(item);
            }
            _list.EmptyGlyph = Glyphs.Network;
            if (_lanSearching) _list.EmptyText = "Đang tìm máy RemoteDesk trong mạng LAN...";
            else if (_lanFailed) _list.EmptyText = "Không tìm được máy trong mạng LAN. Hãy kiểm tra kết nối mạng rồi nhấn “Làm mới”.";
            else _list.EmptyText = "Không tìm thấy máy RemoteDesk nào trong mạng LAN.\nHãy kiểm tra các máy cùng mạng đã mở RemoteDesk và bật “Cho phép tìm thấy trong mạng LAN”.";
        }

        private static string ModeGlyph(ConnectMode mode)
        {
            switch (mode)
            {
                case ConnectMode.ViewOnly: return Glyphs.Eye;
                case ConnectMode.FileTransfer: return Glyphs.Folder;
                case ConnectMode.Chat: return Glyphs.Chat;
                default: return Glyphs.Mouse;
            }
        }

        private void BuildSessionItems(List<MainListItem> items)
        {
            if (_hostSessions.Count > 0)
            {
                items.Add(new MainListItem { IsHeader = true, Key = "header:in", Title = "Đang kết nối tới máy này (" + _hostSessions.Count + ")" });
                foreach (var info in _hostSessions)
                {
                    string name = MainText.PersonName(info.ViewerName);
                    bool paused = info.Mode == ConnectMode.Control && !info.ControlAllowed;
                    var parts = new List<string>();
                    string id = IdGen.NormalizeId(info.ViewerId);
                    if (id != null) parts.Add("ID " + IdGen.FormatId(id));
                    parts.Add(paused ? "Đã tạm dừng điều khiển" : ModeText.Describe(info.Mode));
                    string via = MainText.Via(info.Via);
                    if (via.Length > 0) parts.Add("qua " + via);
                    var item = new MainListItem
                    {
                        Key = "in:" + info.SessionId,
                        Title = name,
                        Subtitle = string.Join(" · ", parts),
                        Detail = MainText.Elapsed(info.StartedUtc),
                        Presence = paused ? Theme.Warning : Theme.Success,
                        AvatarColor = MainPaint.AvatarColor(name),
                        Tag = info
                    };
                    int unread = UnreadCountFor(info.SessionId);
                    item.AddAction("chat", unread > 0 ? "Chat (" + unread + ")" : "Chat", Glyphs.Chat, FlatKind.Secondary);
                    if (info.Mode == ConnectMode.Control) item.AddAction("toggle", paused ? "Cho phép" : "Tạm dừng", paused ? Glyphs.Play : Glyphs.Pause, paused ? FlatKind.Success : FlatKind.Secondary);
                    item.AddAction("kick", "Ngắt", Glyphs.Close, FlatKind.Danger);
                    items.Add(item);
                }
            }
            var outgoing = _outgoing.Where(o => !o.Window.IsDisposed).ToList();
            if (outgoing.Count > 0)
            {
                items.Add(new MainListItem { IsHeader = true, Key = "header:out", Title = "Bạn đang kết nối tới (" + outgoing.Count + ")" });
                foreach (var entry in outgoing)
                {
                    bool alive = IsOutgoingLive(entry);
                    var item = new MainListItem
                    {
                        Key = "out:" + entry.Id,
                        Title = entry.Label,
                        Subtitle = ModeText.Describe(entry.Mode) + " · " + TargetLine(entry.Target),
                        Detail = alive ? MainText.Elapsed(entry.OpenedUtc) : "Đã ngắt",
                        Presence = alive ? Theme.Success : MainPaint.PresenceOffline,
                        Glyph = ModeGlyph(entry.Mode),
                        AvatarColor = Theme.Accent,
                        Dimmed = !alive,
                        Tag = entry
                    };
                    item.AddAction("open", "Mở", Glyphs.OpenWindow, FlatKind.Secondary);
                    item.AddAction("close", alive ? "Ngắt" : "Đóng", Glyphs.Close, FlatKind.Danger);
                    items.Add(item);
                }
            }
            _list.EmptyGlyph = Glyphs.People;
            _list.EmptyText = "Chưa có phiên nào đang mở.\nKhi có người kết nối tới máy này hoặc bạn điều khiển máy khác, phiên sẽ hiện ở đây.";
        }

        private void OnListItemActivated(MainListItem item)
        {
            if (item == null || _exiting) return;
            switch (item.Tag)
            {
                case AddressBookEntry entry:
                    ConnectToTarget(entry.Target, BookTitle(entry), SelectedMode);
                    break;
                case RecentEntry recent:
                    ConnectToTarget(recent.Target, LabelFor(recent.Target), SelectedMode);
                    break;
                case LanPeer peer:
                    ConnectToTarget(LanTarget(peer), PeerName(peer), SelectedMode);
                    break;
                case HostSessionInfo info:
                    OpenHostChat(info);
                    break;
                case Outgoing outgoing:
                    ActivateOutgoingWindow(outgoing);
                    break;
            }
        }

        private void OnListActionClicked(MainListItem item, string action)
        {
            if (item == null || _exiting) return;
            switch (action)
            {
                case "connect":
                    OnListItemActivated(item);
                    break;
                case "edit":
                    if (item.Tag is AddressBookEntry edited) EditContact(edited);
                    break;
                case "delete":
                    if (item.Tag is AddressBookEntry deleted) DeleteContact(deleted);
                    break;
                case "save":
                    SaveItemToBook(item);
                    break;
                case "remove":
                    if (item.Tag is RecentEntry recent) RemoveRecent(recent);
                    break;
                case "chat":
                    if (item.Tag is HostSessionInfo chatInfo) OpenHostChat(chatInfo);
                    break;
                case "toggle":
                    if (item.Tag is HostSessionInfo toggleInfo) ToggleHostControl(toggleInfo);
                    break;
                case "kick":
                    if (item.Tag is HostSessionInfo kickInfo) DisconnectHostSession(kickInfo);
                    break;
                case "open":
                    if (item.Tag is Outgoing opened) ActivateOutgoingWindow(opened);
                    break;
                case "close":
                    if (item.Tag is Outgoing closed) CloseOutgoingWindow(closed);
                    break;
            }
        }

        private void OnListContextRequested(MainListItem item, Point screen)
        {
            if (item == null || _exiting) return;
            var menu = Theme.CreateMenu();
            switch (item.Tag)
            {
                case AddressBookEntry entry:
                    AddConnectMenuItems(menu, entry.Target, BookTitle(entry));
                    Theme.AddSeparator(menu.Items);
                    Theme.AddItem(menu.Items, "Sửa thông tin", Glyphs.Edit, () => EditContact(entry));
                    Theme.AddItem(menu.Items, IdGen.NormalizeId(entry.Target) != null ? "Sao chép ID" : "Sao chép địa chỉ", Glyphs.Copy, () => CopyTarget(entry.Target));
                    Theme.AddItem(menu.Items, "Xóa khỏi danh bạ", Glyphs.Delete, () => DeleteContact(entry));
                    break;
                case RecentEntry recent:
                    AddConnectMenuItems(menu, recent.Target, LabelFor(recent.Target));
                    Theme.AddSeparator(menu.Items);
                    if (FindBookEntry(recent.Target) == null) Theme.AddItem(menu.Items, "Thêm vào danh bạ", Glyphs.Save, () => AddContact(recent.Target, recent.Name));
                    Theme.AddItem(menu.Items, IdGen.NormalizeId(recent.Target) != null ? "Sao chép ID" : "Sao chép địa chỉ", Glyphs.Copy, () => CopyTarget(recent.Target));
                    Theme.AddItem(menu.Items, "Xóa khỏi lịch sử", Glyphs.Delete, () => RemoveRecent(recent));
                    break;
                case LanPeer peer:
                    AddConnectMenuItems(menu, LanTarget(peer), PeerName(peer));
                    Theme.AddSeparator(menu.Items);
                    if (FindBookEntry(LanTarget(peer)) == null) Theme.AddItem(menu.Items, "Thêm vào danh bạ", Glyphs.Save, () => AddContact(LanTarget(peer), PeerName(peer)));
                    if (IdGen.NormalizeId(peer.Id) != null) Theme.AddItem(menu.Items, "Sao chép ID", Glyphs.Copy, () => CopyTarget(peer.Id));
                    Theme.AddItem(menu.Items, "Sao chép địa chỉ IP", Glyphs.Copy, () => CopyTarget(PeerAddress(peer)));
                    break;
                case HostSessionInfo info:
                    Theme.AddItem(menu.Items, "Chat", Glyphs.Chat, () => OpenHostChat(info));
                    if (info.Mode == ConnectMode.Control)
                    {
                        bool paused = !info.ControlAllowed;
                        Theme.AddItem(menu.Items, paused ? "Cho phép điều khiển" : "Tạm dừng điều khiển", paused ? Glyphs.Play : Glyphs.Pause, () => ToggleHostControl(info));
                    }
                    Theme.AddSeparator(menu.Items);
                    Theme.AddItem(menu.Items, "Ngắt kết nối", Glyphs.Close, () => DisconnectHostSession(info));
                    break;
                case Outgoing outgoing:
                    Theme.AddItem(menu.Items, "Mở cửa sổ", Glyphs.OpenWindow, () => ActivateOutgoingWindow(outgoing));
                    Theme.AddItem(menu.Items, IsOutgoingLive(outgoing) ? "Ngắt kết nối" : "Đóng cửa sổ", Glyphs.Close, () => CloseOutgoingWindow(outgoing));
                    break;
                default:
                    menu.Dispose();
                    return;
            }
            ShowMenuAt(menu, screen);
        }

        private void AddConnectMenuItems(ContextMenuStrip menu, string target, string label)
        {
            Theme.AddItem(menu.Items, "Điều khiển", Glyphs.Mouse, () => ConnectToTarget(target, label, ConnectMode.Control));
            Theme.AddItem(menu.Items, "Chỉ xem màn hình", Glyphs.Eye, () => ConnectToTarget(target, label, ConnectMode.ViewOnly));
            Theme.AddItem(menu.Items, "Truyền file", Glyphs.Folder, () => ConnectToTarget(target, label, ConnectMode.FileTransfer));
            Theme.AddItem(menu.Items, "Chat", Glyphs.Chat, () => ConnectToTarget(target, label, ConnectMode.Chat));
        }

        private void CopyTarget(string target)
        {
            string text = MainText.DisplayTarget(target);
            if (text.Length == 0) return;
            ShowToast(MainUiKit.CopyToClipboard(text) ? "Đã sao chép " + text : "Không sao chép được. Vui lòng thử lại.");
        }

        private void SaveItemToBook(MainListItem item)
        {
            switch (item.Tag)
            {
                case RecentEntry recent:
                    AddContact(recent.Target, recent.Name);
                    break;
                case LanPeer peer:
                    AddContact(LanTarget(peer), PeerName(peer));
                    break;
            }
        }

        private void AddContact(string target, string name)
        {
            if (_exiting) return;
            ShowMainWindow();
            MainTouchKeypad.CloseCurrent();
            AddressBookEntry result = null;
            try
            {
                using (var dialog = new MainAddressForm(null, target, name, _config.AddressBook))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) result = dialog.Result;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được hộp thoại danh bạ", ex);
                return;
            }
            if (result == null || _exiting) return;
            _config.AddressBook.Add(result);
            SaveConfigNow();
            if (_tabs.SelectedIndex != 0) _tabs.SelectedIndex = 0;
            else RebuildList();
            ShowToast("Đã thêm " + BookTitle(result) + " vào danh bạ");
            UpdatePasswordHint();
            QueryPresence();
        }

        private void EditContact(AddressBookEntry entry)
        {
            if (entry == null || _exiting) return;
            MainTouchKeypad.CloseCurrent();
            AddressBookEntry result = null;
            try
            {
                using (var dialog = new MainAddressForm(entry, null, null, _config.AddressBook))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) result = dialog.Result;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không mở được hộp thoại danh bạ", ex);
                return;
            }
            if (result == null || _exiting) return;
            entry.Name = result.Name;
            entry.Target = result.Target;
            entry.PasswordProtected = result.PasswordProtected;
            entry.Notes = result.Notes;
            SaveConfigNow();
            RebuildList();
            UpdatePasswordHint();
            ShowToast("Đã lưu thay đổi");
            QueryPresence();
        }

        private void DeleteContact(AddressBookEntry entry)
        {
            if (entry == null || _exiting) return;
            string title = BookTitle(entry);
            string text = "“" + title + "” sẽ bị xóa khỏi danh bạ." + (string.IsNullOrEmpty(entry.PasswordProtected) ? "" : " Mật khẩu đã lưu của máy đó cũng sẽ bị xóa.");
            if (!MainMessageDialog.Confirm(this, "Xóa khỏi danh bạ?", text, MainMessageKind.Question, "Xóa", FlatKind.Danger, false)) return;
            _config.AddressBook.Remove(entry);
            _bookKeys.Remove(entry);
            SaveConfigNow();
            RebuildList();
            UpdatePasswordHint();
            ShowToast("Đã xóa " + title + " khỏi danh bạ");
        }

        private void RemoveRecent(RecentEntry recent)
        {
            if (recent == null || _exiting) return;
            _config.Recent.Remove(recent);
            if (MainText.SameTarget(_config.LastTarget, recent.Target)) _config.LastTarget = _config.Recent.Count > 0 ? _config.Recent[0].Target : "";
            SaveConfigSoon();
            UpdateToolbarState();
            RebuildList();
        }

        private void ClearRecent()
        {
            if (_exiting || _config.Recent.Count == 0) return;
            if (!MainMessageDialog.Confirm(this, "Xóa lịch sử kết nối?", "Toàn bộ danh sách kết nối gần đây sẽ bị xóa. Danh bạ vẫn được giữ nguyên.", MainMessageKind.Question, "Xóa", FlatKind.Danger, false)) return;
            _config.Recent.Clear();
            _config.LastTarget = "";
            SaveConfigNow();
            UpdateToolbarState();
            RebuildList();
            ShowToast("Đã xóa lịch sử kết nối");
        }

        private void SearchLan(bool force)
        {
            if (_exiting || _lanSearching) return;
            if (!force && _lanSearched && Clock.NowMs - _lanLastSearchMs < 10000) return;
            _lanSearching = true;
            UpdateLanStatus();
            if (_tabs.SelectedIndex == 2) RebuildList();
            MainBackground.Run("tìm máy trong LAN", () =>
            {
                List<LanPeer> peers = null;
                bool failed = false;
                try { peers = LanDiscovery.Search(1500); }
                catch (Exception ex)
                {
                    failed = true;
                    Log.Warn("Không tìm được máy trong LAN: " + ex.Message);
                }
                Ui.Post(() =>
                {
                    _lanSearching = false;
                    if (_exiting || IsDisposed) return;
                    _lanSearched = true;
                    _lanFailed = failed;
                    _lanLastSearchMs = Clock.NowMs;
                    if (peers != null) _lanPeers = peers;
                    else if (failed) _lanPeers = new List<LanPeer>();
                    UpdateLanStatus();
                    if (_tabs.SelectedIndex == 2) RebuildList();
                });
            });
        }

        private void UpdateLanStatus()
        {
            string text;
            if (_lanSearching) text = "Đang tìm...";
            else if (!_lanSearched) text = "";
            else if (_lanFailed) text = "Không tìm được";
            else
            {
                int count = VisibleLanPeers().Count;
                text = count == 0 ? "Không tìm thấy máy nào" : "Tìm thấy " + count + " máy";
            }
            if (_lanStatusLabel.Text != text) _lanStatusLabel.Text = text;
            _lanRefreshButton.Enabled = !_lanSearching;
            if (_tabs.SelectedIndex == 2) LayoutSurface();
        }

        private void QueryPresence()
        {
            if (_exiting || _presenceRunning) return;
            string relay = (_config.RelayServer ?? "").Trim();
            if (relay.Length == 0)
            {
                if (_presence.Count > 0)
                {
                    _presence.Clear();
                    if (_tabs.SelectedIndex <= 1) RebuildList();
                }
                return;
            }
            if (!Visible && !HeadlessMode) return;
            var ids = new List<string>();
            var seen = new HashSet<string>();
            foreach (var entry in _config.AddressBook)
            {
                string id = IdGen.NormalizeId(entry?.Target);
                if (id != null && seen.Add(id)) ids.Add(id);
            }
            foreach (var recent in _config.Recent)
            {
                string id = IdGen.NormalizeId(recent?.Target);
                if (id != null && seen.Add(id)) ids.Add(id);
            }
            if (ids.Count == 0) return;
            if (ids.Count > 200) ids.RemoveRange(200, ids.Count - 200);
            _presenceRunning = true;
            MainBackground.Run("trạng thái trực tuyến", () =>
            {
                Dictionary<string, bool> result = null;
                try { result = RelayConnector.QueryStatus(relay, ids, 5000); }
                catch (Exception ex) { Log.Warn("Không kiểm tra được trạng thái trực tuyến: " + ex.Message); }
                Ui.Post(() =>
                {
                    _presenceRunning = false;
                    if (_exiting || IsDisposed) return;
                    if (!string.Equals(relay, (_config.RelayServer ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return;
                    _presence.Clear();
                    if (result != null)
                    {
                        foreach (var pair in result)
                        {
                            string id = IdGen.NormalizeId(pair.Key);
                            if (id != null) _presence[id] = pair.Value;
                        }
                    }
                    if (_tabs.SelectedIndex <= 1) RebuildList();
                });
            });
        }
    }
}
