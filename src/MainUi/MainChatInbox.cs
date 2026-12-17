using System;
using System.Collections.Generic;
using System.Threading;
using WinTimer = System.Windows.Forms.Timer;

namespace RemoteDesk
{
    internal sealed class MainChatItem
    {
        public long Key;
        public int Generation;
        public HostSessionInfo Info;
        public string Sender = "";
        public string Text = "";
        public DateTime Time;
    }

    internal sealed class MainChatInbox : IDisposable
    {
        public const int MaxPending = 200;
        public const int MaxPerDrain = 50;
        public const int MaxTextChars = 20000;
        public const int MaxSenderChars = 64;
        public const string DroppedNotice = "Một số tin nhắn đã bị bỏ qua vì máy kia gửi quá nhanh.";
        private const int PaceMs = 40;
        private const long DropLogIntervalMs = 60000;
        private static readonly long[] NoKeys = new long[0];

        private readonly object _lock = new object();
        private readonly Queue<MainChatItem> _queue = new Queue<MainChatItem>();
        private readonly HashSet<long> _droppedKeys = new HashSet<long>();
        private readonly string _name;
        private readonly Action<List<MainChatItem>, ICollection<long>> _deliver;
        private bool _scheduled;
        private bool _closed;
        private bool _flooding;
        private long _nextDropLogMs;
        private long _droppedTotal;
        private int _uiCallbacks;
        private WinTimer _pace;

        public MainChatInbox(string name, Action<List<MainChatItem>, ICollection<long>> deliver)
        {
            _name = string.IsNullOrWhiteSpace(name) ? "trò chuyện" : name.Trim();
            _deliver = deliver ?? throw new ArgumentNullException(nameof(deliver));
        }

        public int Pending
        {
            get
            {
                lock (_lock) return _queue.Count;
            }
        }

        public long DroppedTotal
        {
            get
            {
                lock (_lock) return _droppedTotal;
            }
        }

        public int UiCallbacks => Volatile.Read(ref _uiCallbacks);

        public static long KeyOf(int generation, int sessionId) => ((long)generation << 32) | (uint)sessionId;

        public static int GenerationOf(long key) => (int)(key >> 32);

        public static int SessionOf(long key) => (int)(uint)(key & 0xFFFFFFFFL);

        public static string Clip(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (maxChars < 1) maxChars = 1;
            if (text.Length <= maxChars) return text;
            int cut = maxChars;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "…";
        }

        public static DateTime LocalTime(long utcTicks)
        {
            if (utcTicks <= 0 || utcTicks > DateTime.MaxValue.Ticks) return DateTime.Now;
            try { return new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime(); }
            catch (ArgumentException) { return DateTime.Now; }
        }

        public void Add(MainChatItem item)
        {
            if (item == null) return;
            item.Text = Clip(item.Text, MaxTextChars);
            item.Sender = Clip(item.Sender, MaxSenderChars);
            bool post = false;
            bool log = false;
            lock (_lock)
            {
                if (_closed) return;
                _queue.Enqueue(item);
                while (_queue.Count > MaxPending)
                {
                    var dropped = _queue.Dequeue();
                    _droppedKeys.Add(dropped.Key);
                    _droppedTotal++;
                    if (_flooding) continue;
                    _flooding = true;
                    long now = Clock.NowMs;
                    if (now < _nextDropLogMs) continue;
                    _nextDropLogMs = now + DropLogIntervalMs;
                    log = true;
                }
                if (!_scheduled)
                {
                    _scheduled = true;
                    post = true;
                }
            }
            if (log) Log.Warn("Máy kia gửi tin nhắn quá nhanh, RemoteDesk bỏ qua bớt tin nhắn cũ (" + _name + ")");
            if (post) PostDrain();
        }

        public void Flush()
        {
            List<MainChatItem> batch;
            ICollection<long> dropped;
            lock (_lock)
            {
                if (_closed || (_queue.Count == 0 && _droppedKeys.Count == 0)) return;
                batch = new List<MainChatItem>(_queue);
                _queue.Clear();
                dropped = TakeDroppedLocked();
                _flooding = false;
            }
            Deliver(batch, dropped);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _closed = true;
                _scheduled = false;
                _queue.Clear();
                _droppedKeys.Clear();
            }
            var timer = _pace;
            _pace = null;
            if (timer == null) return;
            try
            {
                timer.Stop();
                timer.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("Không dừng được bộ hẹn giờ tin nhắn: " + ex.Message);
            }
        }

        private void PostDrain()
        {
            Interlocked.Increment(ref _uiCallbacks);
            if (Ui.TryPost(Drain)) return;
            lock (_lock) _scheduled = false;
        }

        private void Drain()
        {
            List<MainChatItem> batch;
            ICollection<long> dropped;
            bool more;
            lock (_lock)
            {
                if (_closed)
                {
                    _scheduled = false;
                    return;
                }
                int count = Math.Min(MaxPerDrain, _queue.Count);
                batch = new List<MainChatItem>(count);
                for (int i = 0; i < count; i++) batch.Add(_queue.Dequeue());
                dropped = TakeDroppedLocked();
                more = _queue.Count > 0;
                if (!more)
                {
                    _scheduled = false;
                    _flooding = false;
                }
            }
            Deliver(batch, dropped);
            if (more) SchedulePace();
        }

        private void SchedulePace()
        {
            lock (_lock)
            {
                if (_closed)
                {
                    _scheduled = false;
                    return;
                }
            }
            try
            {
                if (_pace == null)
                {
                    _pace = new WinTimer { Interval = PaceMs };
                    _pace.Tick += OnPaceTick;
                }
                _pace.Stop();
                _pace.Start();
                Interlocked.Increment(ref _uiCallbacks);
            }
            catch (Exception ex)
            {
                Log.Warn("Không hẹn giờ hiển thị tin nhắn: " + ex.Message);
                PostDrain();
            }
        }

        private void OnPaceTick(object sender, EventArgs e)
        {
            _pace?.Stop();
            Drain();
        }

        private ICollection<long> TakeDroppedLocked()
        {
            if (_droppedKeys.Count == 0) return NoKeys;
            var keys = new List<long>(_droppedKeys);
            _droppedKeys.Clear();
            return keys;
        }

        private void Deliver(List<MainChatItem> batch, ICollection<long> dropped)
        {
            if (batch.Count == 0 && dropped.Count == 0) return;
            try { _deliver(batch, dropped); }
            catch (Exception ex) { Log.Error("Không hiển thị được tin nhắn (" + _name + ")", ex); }
        }
    }
}
