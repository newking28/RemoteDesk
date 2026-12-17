using System;
using System.Collections.Generic;

namespace RemoteDesk
{
    internal enum VuiModifierMode
    {
        Off,
        OneShot,
        Locked
    }

    internal sealed class VuiKeySender
    {
        public const int CtrlIndex = 0;
        public const int AltIndex = 1;
        public const int ShiftIndex = 2;
        public const int WinIndex = 3;
        public const int ModifierCount = 4;
        private const int QuickRelockMs = 400;
        private const ushort MenuMaskKey = 0xE8;
        private const int LargeTextChars = 20000;
        public const int MaxTextChars = 100000;

        public static readonly ushort[] ModifierKeys = { VirtualKey.Control, VirtualKey.Menu, VirtualKey.Shift, VirtualKey.LWin };
        public static readonly string[] ModifierNames = { "Ctrl", "Alt", "Shift", "Win" };

        private readonly Func<ViewerSession> _session;
        private readonly Func<string> _blockedReason;
        private readonly VuiModifierMode[] _modes = new VuiModifierMode[ModifierCount];
        private readonly long[] _releasedByActionAt = new long[ModifierCount];
        private readonly bool[] _keySentWhileHeld = new bool[ModifierCount];
        private ushort _swallowedKey;
        private bool _capsOn;
        private bool _physicalCapsDown;

        public VuiKeySender(Func<ViewerSession> session, Func<string> blockedReason)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _blockedReason = blockedReason ?? (() => null);
        }

        public event Action StateChanged;
        public event Action<string, int> Toast;
        public event Action LockRequested;

        public static int LargeTextThreshold => LargeTextChars;

        public int LastTextChars { get; private set; }

        public bool LastTextTruncated { get; private set; }

        public bool CapsOn => _capsOn;
        public bool ShiftHeld => _modes[ShiftIndex] != VuiModifierMode.Off;
        public bool CanSend => _blockedReason() == null;

        public Func<char, int> CharToKey { get; set; } = VuiNative.ScanChar;

        public bool CommandModifierHeld => IsHeld(CtrlIndex) || IsHeld(AltIndex) || IsHeld(WinIndex);

        public VuiModifierMode ModeOf(int index) => index >= 0 && index < ModifierCount ? _modes[index] : VuiModifierMode.Off;

        public bool IsHeld(int index) => ModeOf(index) != VuiModifierMode.Off;

        public bool AnyHeld
        {
            get
            {
                for (int i = 0; i < ModifierCount; i++)
                {
                    if (_modes[i] != VuiModifierMode.Off) return true;
                }
                return false;
            }
        }

        public static int ModifierIndexOf(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.Control:
                case VirtualKey.LControl:
                case VirtualKey.RControl:
                    return CtrlIndex;
                case VirtualKey.Menu:
                case VirtualKey.LMenu:
                case VirtualKey.RMenu:
                    return AltIndex;
                case VirtualKey.Shift:
                case VirtualKey.LShift:
                case VirtualKey.RShift:
                    return ShiftIndex;
                case VirtualKey.LWin:
                case VirtualKey.RWin:
                    return WinIndex;
                default:
                    return -1;
            }
        }

        public static string DescribeMode(VuiModifierMode mode)
        {
            switch (mode)
            {
                case VuiModifierMode.OneShot: return "giữ 1 lần";
                case VuiModifierMode.Locked: return "đang khóa";
                default: return "";
            }
        }

        public string HeldText()
        {
            var parts = new List<string>(ModifierCount);
            for (int i = 0; i < ModifierCount; i++)
            {
                if (_modes[i] != VuiModifierMode.Off) parts.Add(ModifierNames[i]);
            }
            return string.Join(" + ", parts);
        }

        public void TapModifier(int index)
        {
            if (index < 0 || index >= ModifierCount) return;
            var mode = _modes[index];
            if (mode == VuiModifierMode.Off)
            {
                if (!EnsureAllowed()) return;
                if (!SendKey(ModifierKeys[index], false)) return;
                bool quick = _releasedByActionAt[index] > 0 && Clock.NowMs - _releasedByActionAt[index] <= QuickRelockMs;
                _modes[index] = quick ? VuiModifierMode.Locked : VuiModifierMode.OneShot;
                _releasedByActionAt[index] = 0;
                _keySentWhileHeld[index] = false;
            }
            else if (mode == VuiModifierMode.OneShot)
            {
                _modes[index] = VuiModifierMode.Locked;
            }
            else
            {
                if (OpensMenuOnRelease(index, VuiModifierMode.Locked)) SendMenuMask();
                SendKey(ModifierKeys[index], true);
                _modes[index] = VuiModifierMode.Off;
                _releasedByActionAt[index] = 0;
            }
            RaiseChanged();
        }

        public void PressKey(ushort vk)
        {
            int modifier = ModifierIndexOf(vk);
            if (modifier >= 0)
            {
                TapModifier(modifier);
                return;
            }
            if (!EnsureAllowed()) return;
            var session = _session();
            if (session == null || session.IsEnded) return;
            if (vk == VirtualKey.Delete && IsHeld(CtrlIndex) && IsHeld(AltIndex))
            {
                _swallowedKey = vk;
                session.SendCombo(VirtualKey.CtrlAltDel);
                return;
            }
            if (vk == VirtualKey.L && IsHeld(WinIndex) && !IsHeld(CtrlIndex) && !IsHeld(AltIndex))
            {
                _swallowedKey = vk;
                RequestLock();
                return;
            }
            _swallowedKey = 0;
            session.SendKey(KeyMsg.Down(vk));
            NoteKeySent();
            if (vk == VirtualKey.Capital)
            {
                _capsOn = !_capsOn;
                RaiseChanged();
            }
        }

        public void RepeatKey(ushort vk)
        {
            if (vk == 0 || _swallowedKey == vk || ModifierIndexOf(vk) >= 0) return;
            if (!CanSend) return;
            var session = _session();
            if (session == null || session.IsEnded) return;
            session.SendKey(KeyMsg.Down(vk));
            NoteKeySent();
        }

        public void ReleaseKey(ushort vk)
        {
            if (ModifierIndexOf(vk) >= 0) return;
            if (_swallowedKey == vk && vk != 0)
            {
                _swallowedKey = 0;
            }
            else
            {
                var session = _session();
                if (session != null && !session.IsEnded) session.SendKey(KeyMsg.Up(vk));
            }
            ReleaseOneShots();
        }

        public void Shortcut(IList<ushort> keys)
        {
            if (keys == null || keys.Count == 0) return;
            if (!EnsureAllowed()) return;
            var session = _session();
            if (session == null || session.IsEnded) return;
            bool ctrl = IsHeld(CtrlIndex), alt = IsHeld(AltIndex), win = IsHeld(WinIndex);
            bool hasDelete = false, hasL = false, otherKey = false;
            foreach (ushort k in keys)
            {
                int m = ModifierIndexOf(k);
                if (m == CtrlIndex) ctrl = true;
                else if (m == AltIndex) alt = true;
                else if (m == WinIndex) win = true;
                else if (m < 0)
                {
                    if (k == VirtualKey.Delete) hasDelete = true;
                    else if (k == VirtualKey.L) hasL = true;
                    else otherKey = true;
                }
            }
            if (ctrl && alt && hasDelete)
            {
                session.SendCombo(VirtualKey.CtrlAltDel);
                ReleaseOneShots();
                return;
            }
            if (win && hasL && !otherKey && !hasDelete && !ctrl && !alt)
            {
                RequestLock();
                ReleaseOneShots();
                return;
            }
            var filtered = new List<ushort>(keys.Count);
            foreach (ushort k in keys)
            {
                int m = ModifierIndexOf(k);
                if (m >= 0 && IsHeld(m)) continue;
                if (!filtered.Contains(k)) filtered.Add(k);
            }
            if (filtered.Count > 0)
            {
                session.SendCombo(filtered.ToArray());
                if (otherKey || hasDelete || hasL) NoteKeySent();
            }
            ReleaseOneShots();
        }

        public bool SendText(string text, bool pressEnter)
        {
            LastTextChars = 0;
            LastTextTruncated = false;
            if (!EnsureAllowed()) return false;
            var session = _session();
            if (session == null || session.IsEnded) return false;
            string payload = (text ?? "").Replace("\r\n", "\n");
            bool truncated = false;
            if (payload.Length > MaxTextChars)
            {
                int cut = MaxTextChars;
                if (char.IsHighSurrogate(payload[cut - 1])) cut--;
                payload = payload.Substring(0, cut);
                truncated = true;
            }
            int typed = payload.Length;
            if (pressEnter && !truncated) payload += "\n";
            if (payload.Length == 0) return false;
            ReleaseOneShots();
            session.SendText(payload);
            LastTextChars = typed;
            LastTextTruncated = truncated;
            return true;
        }

        public bool SendTypedText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Length == 1 && CommandModifierHeld)
            {
                var keys = MapCharToKeys(text[0]);
                if (keys != null)
                {
                    if (!EnsureAllowed()) return false;
                    Shortcut(keys);
                    return true;
                }
            }
            return SendText(text, false);
        }

        private ushort[] MapCharToKeys(char c)
        {
            if (char.IsControl(c) || char.IsSurrogate(c)) return null;
            var scan = CharToKey;
            if (scan == null) return null;
            int result;
            try
            {
                result = scan(c);
            }
            catch (Exception ex)
            {
                Log.Warn("Không tra được phím cho ký tự vừa gõ: " + ex.Message);
                return null;
            }
            if (result < 0 || (result & 0xFFFF) == 0xFFFF) return null;
            int vk = result & 0xFF;
            int shiftState = (result >> 8) & 0xFF;
            if (vk == 0 || vk == 0xFF || (shiftState & ~1) != 0) return null;
            ushort key = (ushort)vk;
            if (ModifierIndexOf(key) >= 0 || key == VirtualKey.Capital) return null;
            return shiftState != 0 ? new[] { VirtualKey.Shift, key } : new[] { key };
        }

        public static string TruncatedTextMessage(bool enterSkipped)
        {
            const string text = "Văn bản quá dài nên chỉ gửi 100.000 ký tự đầu tiên";
            return enterSkipped ? text + " (không nhấn Enter)" : text;
        }

        public void OnRemoteAction() => ReleaseOneShots();

        public void ObservePhysicalKey(KeyMsg key)
        {
            if (key == null) return;
            int modifier = ModifierIndexOf(key.Vk);
            if (modifier >= 0 && key.IsUp && _modes[modifier] != VuiModifierMode.Off)
            {
                _modes[modifier] = VuiModifierMode.Off;
                _releasedByActionAt[modifier] = 0;
                RaiseChanged();
                return;
            }
            if (modifier < 0 && !key.IsUp) NoteKeySent();
            if (key.Vk == VirtualKey.Capital)
            {
                if (key.IsUp)
                {
                    _physicalCapsDown = false;
                }
                else if (!_physicalCapsDown)
                {
                    _physicalCapsDown = true;
                    _capsOn = !_capsOn;
                    RaiseChanged();
                }
            }
        }

        public void ReleaseOneShots()
        {
            bool changed = false;
            var session = _session();
            long now = Clock.NowMs;
            if (OpensMenuOnRelease(WinIndex, VuiModifierMode.OneShot) || OpensMenuOnRelease(AltIndex, VuiModifierMode.OneShot)) SendMenuMask(session);
            for (int i = ModifierCount - 1; i >= 0; i--)
            {
                if (_modes[i] != VuiModifierMode.OneShot) continue;
                if (session != null && !session.IsEnded) session.SendKey(KeyMsg.Up(ModifierKeys[i]));
                _modes[i] = VuiModifierMode.Off;
                _releasedByActionAt[i] = now;
                changed = true;
            }
            if (changed) RaiseChanged();
        }

        public void ReleaseAll(bool sendKeyUps)
        {
            bool changed = false;
            var session = sendKeyUps ? _session() : null;
            if (session != null && (_modes[WinIndex] != VuiModifierMode.Off || _modes[AltIndex] != VuiModifierMode.Off)) SendMenuMask(session);
            for (int i = ModifierCount - 1; i >= 0; i--)
            {
                if (_modes[i] == VuiModifierMode.Off) continue;
                if (session != null && !session.IsEnded)
                {
                    try { session.SendKey(KeyMsg.Up(ModifierKeys[i])); }
                    catch (Exception ex) { Log.Warn("Không nhả được phím " + ModifierNames[i] + ": " + ex.Message); }
                }
                _modes[i] = VuiModifierMode.Off;
                _releasedByActionAt[i] = 0;
                changed = true;
            }
            _swallowedKey = 0;
            if (changed) RaiseChanged();
        }

        public void SendMenuMask() => SendMenuMask(_session());

        private static void SendMenuMask(ViewerSession session)
        {
            if (session == null || session.IsEnded) return;
            try
            {
                session.SendKey(KeyMsg.Down(MenuMaskKey));
                session.SendKey(KeyMsg.Up(MenuMaskKey));
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được phím chặn menu: " + ex.Message);
            }
        }

        public void ResetForNewSession()
        {
            ReleaseAll(false);
            _capsOn = false;
            _physicalCapsDown = false;
            RaiseChanged();
        }

        private bool EnsureAllowed()
        {
            string reason = _blockedReason();
            if (reason == null) return true;
            RaiseToast(reason, 3000);
            return false;
        }

        private bool SendKey(ushort vk, bool up)
        {
            var session = _session();
            if (session == null || session.IsEnded) return false;
            session.SendKey(up ? KeyMsg.Up(vk) : KeyMsg.Down(vk));
            return true;
        }

        private bool OpensMenuOnRelease(int index, VuiModifierMode mode)
        {
            return (index == WinIndex || index == AltIndex) && _modes[index] == mode && !_keySentWhileHeld[index];
        }

        private void NoteKeySent()
        {
            for (int i = 0; i < ModifierCount; i++)
            {
                if (_modes[i] != VuiModifierMode.Off) _keySentWhileHeld[i] = true;
            }
        }

        private void RequestLock()
        {
            var handler = LockRequested;
            if (handler == null) return;
            try { handler(); }
            catch (Exception ex) { Log.Error("Lỗi khi khóa máy kia", ex); }
        }

        private void RaiseChanged()
        {
            var handler = StateChanged;
            if (handler == null) return;
            try { handler(); }
            catch (Exception ex) { Log.Error("Lỗi cập nhật trạng thái phím giữ", ex); }
        }

        private void RaiseToast(string text, int durationMs)
        {
            var handler = Toast;
            if (handler == null) return;
            try { handler(text, durationMs); }
            catch (Exception ex) { Log.Error("Lỗi hiển thị thông báo", ex); }
        }
    }
}
