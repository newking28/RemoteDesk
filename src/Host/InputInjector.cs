using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class HostInputInjector : IDisposable
    {
        private const int DroppableQueueLimit = 2048;
        private const int HardQueueLimit = 8192;
        private const int TextChunkChars = 200;
        private const int TouchKeepAliveMs = 50;
        private const int ElevationCheckIntervalMs = 2000;
        private const int ElevationNoticeIntervalMs = 60000;
        private const int SmSwapButton = 23;
        private const ushort VkPacket = 0xE7;
        private const ushort VkMenuMask = 0xE8;
        private const int MaxTrackedKeys = 128;
        private const uint TouchPressure = 512;

        private static readonly object ReleaseMarker = new object();

        private readonly Func<HostScreenMap> _map;
        private readonly Action<byte, string> _notify;
        private readonly Func<bool> _allowed;
        private readonly bool _agent;
        private readonly object _lock = new object();
        private readonly Queue<object> _queue = new Queue<object>();
        private readonly Thread _thread;
        private bool _stopping;
        private volatile bool _stopFlag;
        private bool _overflowLogged;
        private int _cancelSerial;

        private readonly HostNative.Input[] _inputs = new HostNative.Input[TextChunkChars * 2 + 64];
        private readonly HostNative.PointerTouchInfo[] _touch = new HostNative.PointerTouchInfo[HostNative.MaxTouchContacts];
        private readonly TouchSlot[] _slots = new TouchSlot[HostNative.MaxTouchContacts];
        private readonly List<PressedKey> _pressedKeys = new List<PressedKey>();
        private readonly bool[] _pressedButtons = new bool[5];
        private readonly uint[] _buttonUpFlags = new uint[5];
        private readonly uint[] _buttonUpData = new uint[5];
        private bool _touchReady;
        private bool _touchUnavailable;
        private long _lastTouchInjectMs;
        private int _touchFailures;
        private int _sendFailures;
        private int _errorCount;
        private long _lastElevationCheckMs = long.MinValue / 2;
        private long _lastElevationNoticeMs = long.MinValue / 2;

        private sealed class TouchSlot
        {
            public bool Active;
            public uint ViewerId;
            public int X;
            public int Y;
            public bool Touched;
            public bool PendingDown;
            public bool PendingRelease;
        }

        private struct PressedKey
        {
            public ushort Vk;
            public ushort Scan;
            public uint Extended;
        }

        public HostInputInjector(Func<HostScreenMap> map, Action<byte, string> notify, bool agentMode, int sessionId)
            : this(map, notify, agentMode, sessionId, null)
        {
        }

        public HostInputInjector(Func<HostScreenMap> map, Action<byte, string> notify, bool agentMode, int sessionId, Func<bool> allowed)
        {
            _map = map ?? throw new ArgumentNullException(nameof(map));
            _notify = notify ?? ((level, text) => { });
            _allowed = allowed;
            _agent = agentMode;
            for (int i = 0; i < _slots.Length; i++) _slots[i] = new TouchSlot();
            _thread = new Thread(Run) { IsBackground = true, Name = "RemoteDesk Input #" + sessionId, Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void EnqueueMouse(MouseMsg message)
        {
            if (message == null) return;
            EnqueueItem(message, message.Kind == MouseMsg.KindMove);
        }

        public void EnqueueKey(KeyMsg message)
        {
            if (message == null) return;
            EnqueueItem(message, false);
        }

        public void EnqueueText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            EnqueueItem(text, false);
        }

        public void EnqueueCombo(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            EnqueueItem((ushort[])keys.Clone(), false);
        }

        public void EnqueueTouch(TouchMsg message)
        {
            if (message == null || message.Contacts == null || message.Contacts.Count == 0) return;
            EnqueueItem(message, message.IsUpdateOnly);
        }

        public void ReleaseAll(bool dropPending)
        {
            lock (_lock)
            {
                if (_stopping) return;
                if (dropPending)
                {
                    _queue.Clear();
                    Interlocked.Increment(ref _cancelSerial);
                }
                _queue.Enqueue(ReleaseMarker);
                Monitor.Pulse(_lock);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_stopping) return;
                _stopping = true;
                _queue.Clear();
                Monitor.PulseAll(_lock);
            }
            _stopFlag = true;
            if (Thread.CurrentThread != _thread)
            {
                try
                {
                    if (!_thread.Join(2000)) Log.Warn("Luồng điều khiển không dừng kịp");
                }
                catch { }
            }
        }

        private void EnqueueItem(object item, bool droppable)
        {
            lock (_lock)
            {
                if (_stopping) return;
                int count = _queue.Count;
                if ((droppable && count >= DroppableQueueLimit) || count >= HardQueueLimit)
                {
                    if (!_overflowLogged)
                    {
                        _overflowLogged = true;
                        Log.Warn("Hàng đợi thao tác điều khiển bị đầy, bỏ qua bớt thao tác");
                    }
                    if (count >= HardQueueLimit)
                    {
                        _queue.Clear();
                        Interlocked.Increment(ref _cancelSerial);
                        _queue.Enqueue(ReleaseMarker);
                        Monitor.Pulse(_lock);
                    }
                    return;
                }
                _queue.Enqueue(item);
                Monitor.Pulse(_lock);
            }
        }

        private void Run()
        {
            try
            {
                while (true)
                {
                    object item = null;
                    bool stop = false;
                    lock (_lock)
                    {
                        while (_queue.Count == 0 && !_stopping)
                        {
                            int wait = HasActiveTouch() ? TouchKeepAliveMs : Timeout.Infinite;
                            if (!Monitor.Wait(_lock, wait)) break;
                        }
                        if (_queue.Count > 0)
                        {
                            item = _queue.Dequeue();
                            item = CoalesceLocked(item);
                        }
                        else if (_stopping)
                        {
                            stop = true;
                        }
                    }
                    if (stop) break;
                    if (_agent) SyncDesktop();
                    try
                    {
                        if (item != null) Process(item);
                        KeepTouchAlive();
                    }
                    catch (Exception ex)
                    {
                        if (++_errorCount <= 5 || _errorCount % 200 == 0) Log.Error("Lỗi khi giả lập thao tác điều khiển", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Luồng điều khiển bị lỗi", ex);
            }
            finally
            {
                try
                {
                    if (_agent) SyncDesktop();
                    ReleaseEverything(true);
                }
                catch (Exception ex)
                {
                    Log.Error("Không nhả được phím/chuột khi kết thúc phiên", ex);
                }
                DesktopSwitcher.ReleaseThread();
            }
        }

        private object CoalesceLocked(object item)
        {
            if (item is MouseMsg mouse && mouse.Kind == MouseMsg.KindMove)
            {
                while (_queue.Count > 0 && _queue.Peek() is MouseMsg next && next.Kind == MouseMsg.KindMove) item = _queue.Dequeue();
                return item;
            }
            if (item is TouchMsg touch && touch.IsUpdateOnly)
            {
                while (_queue.Count > 0 && _queue.Peek() is TouchMsg next && next.IsUpdateOnly && SameContacts(touch, next))
                {
                    item = _queue.Dequeue();
                    touch = next;
                }
            }
            return item;
        }

        private static bool SameContacts(TouchMsg a, TouchMsg b)
        {
            if (a.Contacts.Count != b.Contacts.Count) return false;
            for (int i = 0; i < a.Contacts.Count; i++)
            {
                if (a.Contacts[i].Id != b.Contacts[i].Id) return false;
            }
            return true;
        }

        private bool Allowed()
        {
            var allowed = _allowed;
            if (allowed == null) return true;
            try
            {
                return allowed();
            }
            catch
            {
                return false;
            }
        }

        private void Process(object item)
        {
            if (ReferenceEquals(item, ReleaseMarker))
            {
                ReleaseEverything(false);
                return;
            }
            if (!Allowed()) return;
            switch (item)
            {
                case MouseMsg mouse:
                    InjectMouse(mouse);
                    break;
                case KeyMsg key:
                    InjectKey(key);
                    break;
                case string text:
                    InjectText(text);
                    break;
                case ushort[] combo:
                    InjectCombo(combo);
                    break;
                case TouchMsg touch:
                    InjectTouch(touch);
                    break;
            }
        }

        private void SyncDesktop()
        {
            try
            {
                DesktopSwitcher.SyncThread();
            }
            catch (Exception ex)
            {
                if (++_errorCount <= 5) Log.Warn("Không chuyển được luồng điều khiển sang màn hình hiện tại: " + ex.Message);
            }
        }

        private bool Send(int count)
        {
            if (count <= 0) return true;
            uint sent = HostNative.SendInput((uint)count, _inputs, HostNative.InputSize);
            if (sent >= (uint)count) return true;
            int error = Marshal.GetLastWin32Error();
            if (++_sendFailures <= 3 || _sendFailures % 500 == 0) Log.Warn("Windows từ chối thao tác giả lập (SendInput, mã lỗi " + error + ")");
            return false;
        }

        private void SetMouse(int index, int x, int y, uint data, uint flags)
        {
            _inputs[index].Type = HostNative.InputMouse;
            _inputs[index].Data.Mouse = new HostNative.MouseInput { Dx = x, Dy = y, MouseData = data, Flags = flags };
        }

        private void SetKey(int index, ushort vk, ushort scan, uint flags)
        {
            _inputs[index].Type = HostNative.InputKeyboard;
            _inputs[index].Data.Keyboard = new HostNative.KeyboardInput { Vk = vk, Scan = scan, Flags = flags };
        }

        private static ushort ScanCode(ushort vk) => (ushort)(HostNative.MapVirtualKey(vk, HostNative.MapVkToVsc) & 0xFFFF);

        private static uint ExtendedFlag(ushort vk) => VirtualKey.IsExtended(vk) ? HostNative.KeyEventExtendedKey : 0u;

        private static bool IsInjectableKey(ushort vk) => vk != 0 && vk <= 0xFE && vk != VkPacket;

        private static int Normalize(int offset, int size)
        {
            if (size <= 1) return 0;
            long value = ((long)offset * 65536 + size - 1) / size;
            if (value < 0) return 0;
            if (value > 65535) return 65535;
            return (int)value;
        }

        private static void ToAbsolute(int screenX, int screenY, out int absoluteX, out int absoluteY)
        {
            int vx = HostNative.GetSystemMetrics(HostNative.SmXVirtualScreen);
            int vy = HostNative.GetSystemMetrics(HostNative.SmYVirtualScreen);
            int vw = HostNative.GetSystemMetrics(HostNative.SmCxVirtualScreen);
            int vh = HostNative.GetSystemMetrics(HostNative.SmCyVirtualScreen);
            absoluteX = Normalize(screenX - vx, vw);
            absoluteY = Normalize(screenY - vy, vh);
        }

        private static bool ButtonFlags(byte button, bool down, ref uint flags, ref uint data)
        {
            if (button == MouseMsg.ButtonLeft || button == MouseMsg.ButtonRight)
            {
                bool swapped = HostNative.GetSystemMetrics(SmSwapButton) != 0;
                bool physicalLeft = (button == MouseMsg.ButtonLeft) != swapped;
                if (physicalLeft) flags |= down ? HostNative.MouseEventLeftDown : HostNative.MouseEventLeftUp;
                else flags |= down ? HostNative.MouseEventRightDown : HostNative.MouseEventRightUp;
                return true;
            }
            switch (button)
            {
                case MouseMsg.ButtonMiddle:
                    flags |= down ? HostNative.MouseEventMiddleDown : HostNative.MouseEventMiddleUp;
                    return true;
                case MouseMsg.ButtonX1:
                    flags |= down ? HostNative.MouseEventXDown : HostNative.MouseEventXUp;
                    data = HostNative.XButton1;
                    return true;
                case MouseMsg.ButtonX2:
                    flags |= down ? HostNative.MouseEventXDown : HostNative.MouseEventXUp;
                    data = HostNative.XButton2;
                    return true;
                default:
                    return false;
            }
        }

        private void InjectMouse(MouseMsg m)
        {
            var map = _map();
            if (map == null) return;
            map.ToScreen(m.X, m.Y, out int screenX, out int screenY);
            ToAbsolute(screenX, screenY, out int ax, out int ay);
            uint flags = HostNative.MouseEventMove | HostNative.MouseEventAbsolute | HostNative.MouseEventVirtualDesk;
            uint data = 0;
            int button = m.Button;
            switch (m.Kind)
            {
                case MouseMsg.KindMove:
                    break;
                case MouseMsg.KindDown:
                    {
                        uint upFlags = 0;
                        uint upData = 0;
                        if (button >= _pressedButtons.Length || !ButtonFlags(m.Button, true, ref flags, ref data) || !ButtonFlags(m.Button, false, ref upFlags, ref upData)) return;
                        CheckElevation();
                        _pressedButtons[button] = true;
                        _buttonUpFlags[button] = upFlags;
                        _buttonUpData[button] = upData;
                        SetMouse(0, ax, ay, data, flags);
                        Send(1);
                        return;
                    }
                case MouseMsg.KindUp:
                    if (button >= _pressedButtons.Length) return;
                    if (_pressedButtons[button])
                    {
                        flags |= _buttonUpFlags[button];
                        data = _buttonUpData[button];
                    }
                    else if (!ButtonFlags(m.Button, false, ref flags, ref data))
                    {
                        return;
                    }
                    SetMouse(0, ax, ay, data, flags);
                    if (Send(1)) _pressedButtons[button] = false;
                    return;
                case MouseMsg.KindWheel:
                    if (m.Delta == 0) return;
                    flags |= HostNative.MouseEventWheel;
                    data = unchecked((uint)(int)m.Delta);
                    break;
                case MouseMsg.KindHWheel:
                    if (m.Delta == 0) return;
                    flags |= HostNative.MouseEventHWheel;
                    data = unchecked((uint)(int)m.Delta);
                    break;
                default:
                    return;
            }
            SetMouse(0, ax, ay, data, flags);
            Send(1);
        }

        private void InjectKey(KeyMsg k)
        {
            ushort vk = k.Vk;
            if (!IsInjectableKey(vk)) return;
            bool up = k.IsUp;
            ushort scan = k.Scan != 0 ? k.Scan : ScanCode(vk);
            uint extended = k.IsExtended || VirtualKey.IsExtended(vk) ? HostNative.KeyEventExtendedKey : 0u;
            if (up)
            {
                int index = FindPressed(vk, scan, extended, false);
                SetKey(0, vk, scan, extended | HostNative.KeyEventKeyUp);
                if (Send(1) && index >= 0) _pressedKeys.RemoveAt(index);
                return;
            }
            bool tracked = FindPressed(vk, scan, extended, true) >= 0;
            if (!tracked && _pressedKeys.Count >= MaxTrackedKeys) return;
            CheckElevation();
            if (!tracked) _pressedKeys.Add(new PressedKey { Vk = vk, Scan = scan, Extended = extended });
            SetKey(0, vk, scan, extended);
            Send(1);
        }

        private int FindPressed(ushort vk, ushort scan, uint extended, bool exact)
        {
            int sameSide = -1;
            for (int i = 0; i < _pressedKeys.Count; i++)
            {
                var key = _pressedKeys[i];
                if (key.Vk != vk || key.Extended != extended) continue;
                if (key.Scan == scan) return i;
                if (sameSide < 0) sameSide = i;
            }
            return exact ? -1 : sameSide;
        }

        private int AddTap(int index, ushort vk)
        {
            ushort scan = ScanCode(vk);
            uint extended = ExtendedFlag(vk);
            SetKey(index, vk, scan, extended);
            SetKey(index + 1, vk, scan, extended | HostNative.KeyEventKeyUp);
            return index + 2;
        }

        private bool TextCancelled(int serial) => _stopFlag || Volatile.Read(ref _cancelSerial) != serial || !Allowed();

        private void InjectText(string text)
        {
            int serial = Volatile.Read(ref _cancelSerial);
            CheckElevation();
            int count = 0;
            int chars = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') continue;
                if (c == '\n')
                {
                    count = AddTap(count, VirtualKey.Return);
                }
                else if (c == '\t')
                {
                    count = AddTap(count, VirtualKey.Tab);
                }
                else
                {
                    SetKey(count++, 0, c, HostNative.KeyEventUnicode);
                    SetKey(count++, 0, c, HostNative.KeyEventUnicode | HostNative.KeyEventKeyUp);
                }
                if (++chars < TextChunkChars) continue;
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) continue;
                if (TextCancelled(serial)) return;
                Send(count);
                count = 0;
                chars = 0;
                Thread.Sleep(8);
            }
            if (count > 0 && !TextCancelled(serial)) Send(count);
        }

        private static ushort ModifierFamily(ushort vk)
        {
            switch (vk)
            {
                case VirtualKey.Control:
                case VirtualKey.LControl:
                case VirtualKey.RControl:
                    return VirtualKey.Control;
                case VirtualKey.Shift:
                case VirtualKey.LShift:
                case VirtualKey.RShift:
                    return VirtualKey.Shift;
                case VirtualKey.Menu:
                case VirtualKey.LMenu:
                case VirtualKey.RMenu:
                    return VirtualKey.Menu;
                case VirtualKey.LWin:
                case VirtualKey.RWin:
                    return VirtualKey.LWin;
                default:
                    return vk;
            }
        }

        private bool IsHeld(ushort vk)
        {
            bool modifier = VirtualKey.IsModifier(vk);
            ushort family = ModifierFamily(vk);
            for (int i = 0; i < _pressedKeys.Count; i++)
            {
                ushort held = _pressedKeys[i].Vk;
                if (modifier ? ModifierFamily(held) == family : held == vk) return true;
            }
            return false;
        }

        private void InjectCombo(ushort[] keys)
        {
            CheckElevation();
            int count = 0;
            int limit = _inputs.Length - 1;
            for (int i = 0; i < keys.Length && count < limit; i++)
            {
                ushort vk = keys[i];
                if (!IsInjectableKey(vk) || IsHeld(vk)) continue;
                SetKey(count++, vk, ScanCode(vk), ExtendedFlag(vk));
            }
            for (int i = keys.Length - 1; i >= 0 && count < limit; i--)
            {
                ushort vk = keys[i];
                if (!IsInjectableKey(vk) || IsHeld(vk)) continue;
                SetKey(count++, vk, ScanCode(vk), ExtendedFlag(vk) | HostNative.KeyEventKeyUp);
            }
            Send(count);
        }

        private bool HoldsMenuModifier()
        {
            for (int i = 0; i < _pressedKeys.Count; i++)
            {
                ushort family = ModifierFamily(_pressedKeys[i].Vk);
                if (family == VirtualKey.Menu || family == VirtualKey.LWin) return true;
            }
            return false;
        }

        private void ReleaseEverything(bool final)
        {
            int count = 0;
            if (HoldsMenuModifier())
            {
                SetKey(count++, VkMenuMask, 0, 0);
                SetKey(count++, VkMenuMask, 0, HostNative.KeyEventKeyUp);
            }
            for (int i = _pressedKeys.Count - 1; i >= 0 && count < _inputs.Length; i--)
            {
                var key = _pressedKeys[i];
                SetKey(count++, key.Vk, key.Scan, key.Extended | HostNative.KeyEventKeyUp);
            }
            for (int b = 0; b < _pressedButtons.Length && count < _inputs.Length; b++)
            {
                if (_pressedButtons[b]) SetMouse(count++, 0, 0, _buttonUpData[b], _buttonUpFlags[b]);
            }
            bool sent = Send(count);
            if (!sent && _agent)
            {
                SyncDesktop();
                sent = Send(count);
            }
            if (sent || final)
            {
                _pressedKeys.Clear();
                Array.Clear(_pressedButtons, 0, _pressedButtons.Length);
            }
            ReleaseTouches();
        }

        private void CheckElevation()
        {
            if (_agent) return;
            long now = Clock.NowMs;
            if (now - _lastElevationCheckMs < ElevationCheckIntervalMs) return;
            _lastElevationCheckMs = now;
            if (!HostElevation.IsForegroundOutOfReach()) return;
            if (now - _lastElevationNoticeMs < ElevationNoticeIntervalMs) return;
            _lastElevationNoticeMs = now;
            Log.Info("Cửa sổ đang hoạt động chạy với quyền cao hơn, thao tác điều khiển có thể bị Windows chặn");
            _notify(NoticeMsg.Warning, "Cửa sổ đang mở trên máy kia chạy với quyền quản trị nên không nhận thao tác điều khiển. Hãy cài đặt dịch vụ RemoteDesk trên máy đó (hoặc chạy RemoteDesk bằng quyền quản trị) để điều khiển được cửa sổ này.");
        }

        private bool HasActiveTouch()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Active) return true;
            }
            return false;
        }

        private bool EnsureTouch()
        {
            if (_touchReady) return true;
            if (_touchUnavailable) return false;
            string error;
            try
            {
                if (HostNative.InitializeTouchInjection(HostNative.MaxTouchContacts, HostNative.TouchFeedbackDefault))
                {
                    _touchReady = true;
                    return true;
                }
                error = "mã lỗi " + Marshal.GetLastWin32Error();
            }
            catch (EntryPointNotFoundException)
            {
                error = "Windows không có chức năng giả lập cảm ứng";
            }
            catch (DllNotFoundException)
            {
                error = "Windows không có chức năng giả lập cảm ứng";
            }
            _touchUnavailable = true;
            Log.Warn("Không khởi tạo được giả lập cảm ứng: " + error);
            _notify(NoticeMsg.Warning, "Máy kia không hỗ trợ giả lập cảm ứng (cần Windows 8 trở lên). Hãy chuyển sang chế độ chạm điều khiển chuột.");
            return false;
        }

        private int FindSlot(uint viewerId)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Active && _slots[i].ViewerId == viewerId) return i;
            }
            return -1;
        }

        private int AllocateSlot(uint viewerId)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot.Active) continue;
                slot.Active = true;
                slot.ViewerId = viewerId;
                slot.PendingDown = true;
                slot.PendingRelease = false;
                return i;
            }
            return -1;
        }

        private void AddTouch(ref int count, int slot, int x, int y, uint flags)
        {
            ref HostNative.PointerTouchInfo entry = ref _touch[count++];
            entry = default(HostNative.PointerTouchInfo);
            entry.Pointer.PointerType = HostNative.PointerTypeTouch;
            entry.Pointer.PointerId = (uint)slot;
            entry.Pointer.PointerFlags = flags;
            entry.Pointer.PixelLocation.X = x;
            entry.Pointer.PixelLocation.Y = y;
            entry.TouchMask = HostNative.TouchMaskContactArea | HostNative.TouchMaskOrientation | HostNative.TouchMaskPressure;
            entry.Orientation = 90;
            entry.Pressure = TouchPressure;
            entry.Contact.Left = x - 2;
            entry.Contact.Top = y - 2;
            entry.Contact.Right = x + 2;
            entry.Contact.Bottom = y + 2;
        }

        private bool InjectTouchFrame(int count)
        {
            if (count <= 0) return true;
            bool ok = HostNative.InjectTouchInput((uint)count, _touch);
            _lastTouchInjectMs = Clock.NowMs;
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                if (++_touchFailures <= 5 || _touchFailures % 200 == 0) Log.Warn("Windows từ chối thao tác cảm ứng giả lập (mã lỗi " + error + ")");
            }
            return ok;
        }

        private void InjectTouch(TouchMsg message)
        {
            if (!EnsureTouch()) return;
            var map = _map();
            if (map == null) return;
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Touched = false;
                _slots[i].PendingDown = false;
                _slots[i].PendingRelease = false;
            }
            int count = 0;
            var contacts = message.Contacts;
            for (int i = 0; i < contacts.Count && count < _touch.Length; i++)
            {
                var contact = contacts[i];
                if (contact == null) continue;
                map.ToScreen(contact.X, contact.Y, out int x, out int y);
                int slot = FindSlot(contact.Id);
                bool lifted = (contact.Flags & (TouchContact.FlagUp | TouchContact.FlagCancel)) != 0;
                if (lifted)
                {
                    if (slot < 0 || _slots[slot].Touched) continue;
                    uint flags = HostNative.PointerFlagUp;
                    if ((contact.Flags & TouchContact.FlagCancel) != 0) flags |= HostNative.PointerFlagCanceled;
                    _slots[slot].X = x;
                    _slots[slot].Y = y;
                    AddTouch(ref count, slot, x, y, flags);
                    _slots[slot].Touched = true;
                    _slots[slot].PendingRelease = true;
                    continue;
                }
                if (slot < 0)
                {
                    slot = AllocateSlot(contact.Id);
                    if (slot < 0) continue;
                    _slots[slot].X = x;
                    _slots[slot].Y = y;
                    AddTouch(ref count, slot, x, y, HostNative.PointerFlagDown | HostNative.PointerFlagInRange | HostNative.PointerFlagInContact);
                    _slots[slot].Touched = true;
                    continue;
                }
                if (_slots[slot].Touched) continue;
                _slots[slot].X = x;
                _slots[slot].Y = y;
                AddTouch(ref count, slot, x, y, HostNative.PointerFlagUpdate | HostNative.PointerFlagInRange | HostNative.PointerFlagInContact);
                _slots[slot].Touched = true;
            }
            for (int i = 0; i < _slots.Length && count < _touch.Length; i++)
            {
                var slot = _slots[i];
                if (!slot.Active || slot.Touched) continue;
                AddTouch(ref count, i, slot.X, slot.Y, HostNative.PointerFlagUpdate | HostNative.PointerFlagInRange | HostNative.PointerFlagInContact);
                slot.Touched = true;
            }
            if (count == 0) return;
            if (InjectTouchFrame(count))
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    var slot = _slots[i];
                    if (slot.PendingRelease) slot.Active = false;
                    slot.PendingDown = false;
                    slot.PendingRelease = false;
                }
                return;
            }
            RecoverTouchAfterFailure();
        }

        private void RecoverTouchAfterFailure()
        {
            int count = 0;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot.Active && !slot.PendingDown) AddTouch(ref count, i, slot.X, slot.Y, HostNative.PointerFlagUp | HostNative.PointerFlagCanceled);
            }
            if (count > 0)
            {
                try { HostNative.InjectTouchInput((uint)count, _touch); } catch { }
                _lastTouchInjectMs = Clock.NowMs;
            }
            ClearTouchSlots();
        }

        private void ClearTouchSlots()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                slot.Active = false;
                slot.Touched = false;
                slot.PendingDown = false;
                slot.PendingRelease = false;
            }
        }

        private void KeepTouchAlive()
        {
            if (!_touchReady || !HasActiveTouch()) return;
            if (Clock.NowMs - _lastTouchInjectMs < TouchKeepAliveMs) return;
            if (!Allowed())
            {
                ReleaseTouches();
                return;
            }
            int count = 0;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot.Active) AddTouch(ref count, i, slot.X, slot.Y, HostNative.PointerFlagUpdate | HostNative.PointerFlagInRange | HostNative.PointerFlagInContact);
            }
            if (!InjectTouchFrame(count)) RecoverTouchAfterFailure();
        }

        private void ReleaseTouches()
        {
            if (!_touchReady || !HasActiveTouch())
            {
                ClearTouchSlots();
                return;
            }
            int count = 0;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot.Active) AddTouch(ref count, i, slot.X, slot.Y, HostNative.PointerFlagUp);
            }
            InjectTouchFrame(count);
            ClearTouchSlots();
        }
    }
}
