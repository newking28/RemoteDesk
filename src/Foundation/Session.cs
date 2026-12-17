using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteDesk
{
    public sealed class MessageRouter
    {
        private readonly IMessageChannel _channel;
        private readonly Dictionary<byte, Action<PacketReader>> _handlers = new Dictionary<byte, Action<PacketReader>>();
        private readonly Dictionary<int, TaskCompletionSource<PacketReader>> _pending = new Dictionary<int, TaskCompletionSource<PacketReader>>();
        private readonly object _lock = new object();
        private int _nextId;
        private string _failReason;

        public MessageRouter(IMessageChannel channel)
        {
            _channel = channel;
        }

        public IMessageChannel Channel => _channel;

        public void On(byte type, Action<PacketReader> handler)
        {
            lock (_lock) _handlers[type] = handler;
        }

        public void Off(byte type)
        {
            lock (_lock) _handlers.Remove(type);
        }

        public void Dispatch(byte type, byte[] body)
        {
            if (body == null) body = new byte[0];
            if (MsgType.IsResponse(type) && body.Length >= 4)
            {
                int id = body[0] | (body[1] << 8) | (body[2] << 16) | (body[3] << 24);
                TaskCompletionSource<PacketReader> tcs = null;
                lock (_lock)
                {
                    if (_pending.TryGetValue(id, out tcs)) _pending.Remove(id);
                }
                if (tcs != null)
                {
                    tcs.TrySetResult(new PacketReader(body));
                    return;
                }
            }
            Action<PacketReader> handler;
            lock (_lock) _handlers.TryGetValue(type, out handler);
            if (handler == null) return;
            try
            {
                handler(new PacketReader(body));
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi xử lý message 0x" + type.ToString("X2"), ex);
            }
        }

        public void Send(IMessage message, SendPriority priority = SendPriority.Normal)
        {
            if (!_channel.IsOpen) return;
            _channel.Send(message.MessageType, MessageCodec.Encode(message), priority);
        }

        public void SendCoalesced(int slot, IMessage message)
        {
            if (!_channel.IsOpen) return;
            _channel.SendCoalesced(slot, message.MessageType, MessageCodec.Encode(message));
        }

        public Task<PacketReader> Request(IRequest request, int timeoutMs = 15000, SendPriority priority = SendPriority.Normal)
        {
            var tcs = new TaskCompletionSource<PacketReader>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id = Interlocked.Increment(ref _nextId);
            request.RequestId = id;
            lock (_lock)
            {
                if (_failReason != null)
                {
                    tcs.TrySetException(new IOException(_failReason));
                    return tcs.Task;
                }
                _pending[id] = tcs;
            }
            if (timeoutMs > 0)
            {
                Task.Delay(timeoutMs).ContinueWith(_ =>
                {
                    bool removed;
                    lock (_lock) removed = _pending.Remove(id);
                    if (removed) tcs.TrySetException(new TimeoutException("Hết thời gian chờ phản hồi từ máy kia"));
                });
            }
            if (!_channel.IsOpen)
            {
                lock (_lock) _pending.Remove(id);
                tcs.TrySetException(new IOException("Mất kết nối"));
                return tcs.Task;
            }
            _channel.Send(request.MessageType, MessageCodec.Encode(request), priority);
            return tcs.Task;
        }

        public async Task<T> Request<T>(IRequest request, Func<PacketReader, T> parse, int timeoutMs = 15000, SendPriority priority = SendPriority.Normal)
        {
            var reader = await Request(request, timeoutMs, priority).ConfigureAwait(false);
            return parse(reader);
        }

        public void FailAll(string reason)
        {
            List<TaskCompletionSource<PacketReader>> list;
            lock (_lock)
            {
                _failReason = string.IsNullOrEmpty(reason) ? "Mất kết nối" : reason;
                list = new List<TaskCompletionSource<PacketReader>>(_pending.Values);
                _pending.Clear();
            }
            foreach (var tcs in list) tcs.TrySetException(new IOException(_failReason));
        }
    }

    public sealed class RecentMinimum
    {
        private readonly long _windowMs;
        private readonly object _lock = new object();
        private double _current = double.MaxValue;
        private double _previous = double.MaxValue;
        private long _startedMs = long.MinValue;

        public RecentMinimum(long windowMs)
        {
            _windowMs = windowMs;
        }

        public double Value
        {
            get
            {
                lock (_lock)
                {
                    double best = Math.Min(_current, _previous);
                    return best == double.MaxValue ? -1 : best;
                }
            }
        }

        public void Add(double value, long nowMs)
        {
            lock (_lock)
            {
                if (_startedMs == long.MinValue) _startedMs = nowMs;
                else if (nowMs - _startedMs >= _windowMs)
                {
                    _previous = _current;
                    _current = double.MaxValue;
                    _startedMs = nowMs;
                }
                if (value < _current) _current = value;
            }
        }
    }

    public abstract class SessionBase : IDisposable
    {
        private readonly Timer _timer;
        private int _ended;
        private long _lastSent;
        private long _lastRecv;
        private long _lastStatMs;
        private readonly RecentMinimum _bestPing = new RecentMinimum(30000);

        protected SessionBase(IMessageChannel channel)
        {
            Channel = channel ?? throw new ArgumentNullException(nameof(channel));
            Router = new MessageRouter(channel);
            channel.MessageReceived += Router.Dispatch;
            channel.Closed += OnChannelClosed;
            Router.On(MsgType.Ping, r =>
            {
                var m = PingMsg.Read(r);
                Router.Send(new PongMsg { Ticks = m.Ticks }, SendPriority.High);
            });
            Router.On(MsgType.Pong, r =>
            {
                var m = PongMsg.Read(r);
                long rtt = Clock.NowMs - m.Ticks;
                if (rtt < 0 || rtt > 600000) return;
                LatencyMs = LatencyMs <= 0 ? (int)rtt : (int)((LatencyMs * 3L + rtt) / 4);
                _bestPing.Add(rtt, Clock.NowMs);
            });
            Router.On(MsgType.Disconnect, r =>
            {
                var m = DisconnectMsg.Read(r);
                RemoteDisconnectReason = string.IsNullOrEmpty(m.Reason) ? "Máy kia đã ngắt kết nối" : m.Reason;
                Channel.Close(RemoteDisconnectReason);
            });
            _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public IMessageChannel Channel { get; }
        public MessageRouter Router { get; }
        public int LatencyMs { get; private set; }
        public double BestLatencyMs => _bestPing.Value;
        public double SendKBps { get; private set; }
        public double RecvKBps { get; private set; }
        public bool IsEnded => Volatile.Read(ref _ended) != 0;
        public string EndReason { get; private set; }
        public string RemoteDisconnectReason { get; private set; }
        public event Action<string> Ended;

        protected void StartSession()
        {
            _lastStatMs = Clock.NowMs;
            Channel.Start();
            _timer.Change(500, 2000);
        }

        public void Send(IMessage message, SendPriority priority = SendPriority.Normal) => Router.Send(message, priority);

        public void Disconnect(string reason)
        {
            if (Channel.IsOpen)
            {
                try { Router.Send(new DisconnectMsg { Reason = reason ?? "" }, SendPriority.High); } catch { }
            }
            Channel.Close(string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason);
        }

        private void Tick()
        {
            try
            {
                if (!Channel.IsOpen) return;
                Router.Send(new PingMsg { Ticks = Clock.NowMs }, SendPriority.High);
                long now = Clock.NowMs;
                long sent = Channel.BytesSent;
                long recv = Channel.BytesReceived;
                double secs = Math.Max(0.001, (now - _lastStatMs) / 1000.0);
                SendKBps = (sent - _lastSent) / 1024.0 / secs;
                RecvKBps = (recv - _lastRecv) / 1024.0 / secs;
                _lastSent = sent;
                _lastRecv = recv;
                _lastStatMs = now;
                OnTick();
            }
            catch (Exception ex)
            {
                Log.Error("Session tick", ex);
            }
        }

        protected virtual void OnTick() { }

        private void OnChannelClosed(string reason)
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            EndReason = string.IsNullOrEmpty(reason) ? "Đã ngắt kết nối" : reason;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            Router.FailAll(EndReason);
            try { OnEnded(EndReason); } catch (Exception ex) { Log.Error("Session end", ex); }
            try { Ended?.Invoke(EndReason); } catch (Exception ex) { Log.Error("Session end handler", ex); }
        }

        protected virtual void OnEnded(string reason) { }

        public virtual void Dispose()
        {
            Disconnect("Đã ngắt kết nối");
            try { _timer.Dispose(); } catch { }
        }
    }
}
