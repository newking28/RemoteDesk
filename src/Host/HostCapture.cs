using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace RemoteDesk
{
    internal sealed class HostFrameWindow
    {
        public const int MinFrames = 2;
        public const int MaxFrames = 8;
        private const int EpochAcks = 12;
        private const long EpochMs = 700;
        private const long StaleEpochMs = 5000;
        private const long HoldMs = 12000;
        private const long MaxHoldMs = 60000;
        private const long ProbeDownMs = 20000;
        private const double QueueMs = 80;
        private const double UsefulShare = 0.4;

        private int _limit = MinFrames;
        private int _settleFrameId;
        private bool _limited;
        private long _epochStartMs = -1;
        private int _epochAcks;
        private int _epochLimited;
        private long _epochBytes;
        private int _probe;
        private double _frameRateBefore;
        private double _byteRateBefore;
        private long _growAfterMs = long.MinValue;
        private long _holdMs = HoldMs;
        private long _stableSinceMs = long.MinValue;

        public int Limit => Volatile.Read(ref _limit);

        public void NoteLimited() => _limited = true;

        public void Reset()
        {
            _settleFrameId = 0;
            _probe = 0;
            _growAfterMs = long.MinValue;
            _holdMs = HoldMs;
            StartEpoch();
            Volatile.Write(ref _limit, MinFrames);
        }

        public void OnAck(int frameId, int lastSentFrameId, int bytes, double ackMs, double bestLatencyMs, double frameIntervalMs, long nowMs)
        {
            double best = Math.Max(0, bestLatencyMs);
            double queueMs = Math.Max(0, ackMs - best);
            int useful = frameIntervalMs <= 0 ? MinFrames : (int)Math.Min(MaxFrames, Math.Max(MinFrames, Math.Ceiling(best * 1.25 / frameIntervalMs) + 1));
            if (_limit > MinFrames && queueMs > Math.Max(QueueMs, best) * 2)
            {
                _growAfterMs = nowMs + HoldMs;
                Change(MinFrames, 0, lastSentFrameId, nowMs);
                return;
            }
            if (_limit > useful)
            {
                Change(useful, 0, lastSentFrameId, nowMs);
                return;
            }
            if (_settleFrameId != 0 && frameId <= _settleFrameId && frameId > _settleFrameId - MaxFrames * 2) return;
            _settleFrameId = 0;
            if (_epochStartMs < 0 || nowMs - _epochStartMs > StaleEpochMs)
            {
                StartEpoch();
                _epochStartMs = nowMs;
                return;
            }
            _epochAcks++;
            _epochBytes += bytes;
            if (_limited) _epochLimited++;
            _limited = false;
            long elapsed = nowMs - _epochStartMs;
            if (_epochAcks < EpochAcks || elapsed < EpochMs) return;
            Evaluate(_epochAcks * 1000.0 / elapsed, _epochBytes * 1000.0 / elapsed, _epochLimited * 8 >= _epochAcks, useful, queueMs < Math.Max(QueueMs, best), lastSentFrameId, nowMs);
        }

        private void Evaluate(double frameRate, double byteRate, bool limited, int useful, bool shortQueue, int lastSentFrameId, long nowMs)
        {
            int probe = _probe;
            _probe = 0;
            StartEpoch();
            _epochStartMs = nowMs;
            if (probe > 0 && limited)
            {
                double gain = 1 + UsefulShare / (_limit - 1);
                if (frameRate < _frameRateBefore * gain && byteRate < _byteRateBefore * gain)
                {
                    _growAfterMs = nowMs + _holdMs;
                    _holdMs = Math.Min(MaxHoldMs, _holdMs * 2);
                    Change(_limit - 1, 0, lastSentFrameId, nowMs);
                    return;
                }
                _holdMs = HoldMs;
            }
            else if (probe < 0 && limited)
            {
                double loss = 1 - UsefulShare / (_limit + 1);
                if (frameRate < _frameRateBefore * loss && byteRate < _byteRateBefore * loss)
                {
                    Change(_limit + 1, 0, lastSentFrameId, nowMs);
                    return;
                }
            }
            if (!limited) return;
            _frameRateBefore = frameRate;
            _byteRateBefore = byteRate;
            if (_limit < useful && shortQueue && nowMs >= _growAfterMs) Change(_limit + 1, 1, lastSentFrameId, nowMs);
            else if (_limit > MinFrames && nowMs - _stableSinceMs >= ProbeDownMs) Change(_limit - 1, -1, lastSentFrameId, nowMs);
        }

        private void StartEpoch()
        {
            _epochStartMs = -1;
            _epochAcks = 0;
            _epochLimited = 0;
            _epochBytes = 0;
            _limited = false;
        }

        private void Change(int limit, int probe, int lastSentFrameId, long nowMs)
        {
            _probe = probe;
            _stableSinceMs = nowMs;
            _settleFrameId = lastSentFrameId;
            StartEpoch();
            Volatile.Write(ref _limit, limit);
        }
    }

    internal sealed class HostCaptureLoop
    {
        public const string SecureDesktopText = "Máy kia đang hiển thị màn hình bảo mật (UAC / khóa màn hình). Cài đặt dịch vụ RemoteDesk trên máy đó để điều khiển được màn hình này.";
        public const string DesktopRestoredText = "Máy kia đã trở lại màn hình làm việc bình thường";

        private const int AckTimeoutMs = 3000;
        private const int MaxAckTimeoutMs = 15000;
        private const int PollIntervalMs = 15;
        private const int CursorPollMs = 12;
        private const int IdleAfterMs = 1000;
        private const double IdleIntervalMs = 100;
        private const int DeepIdleAfterMs = 10000;
        private const double DeepIdleIntervalMs = 250;
        private const int MonitorCheckMs = 2000;
        private const int DesktopCheckMs = 1000;
        private const int KeyFrameRecreateMs = 150;
        private const int DxgiRetryMs = 15000;
        private const int AutoAdjustIntervalMs = 1000;
        private const int AutoRaiseAfterMs = 2000;
        private const int SentRingSize = 16;

        private readonly HostSession _session;
        private readonly bool _agent;
        private readonly int _sessionId;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly WaitHandle[] _waitHandles;
        private readonly object _ackLock = new object();
        private readonly int[] _sentIds = new int[SentRingSize];
        private readonly long[] _sentTimes = new long[SentRingSize];
        private readonly int[] _sentBytes = new int[SentRingSize];
        private readonly HostFrameWindow _window = new HostFrameWindow();
        private Thread _thread;
        private Thread _cursorThread;
        private volatile SessionOptionsMsg _options;
        private volatile HostScreenMap _fallbackMap;
        private volatile bool _idling;
        private int _optionsVersion;
        private int _forceKeyFrame;
        private int _resendCursor;
        private int _lastSentFrameId;
        private int _lastAckedFrameId;
        private long _lastAckMs;
        private long _activityMs;
        private double _rttAverage;
        private int _rttSamples;

        private FrameEncoder _encoder;
        private IScreenCapturer _capturer;
        private Rectangle _capturerBounds;
        private bool _capturerPreferDxgi;
        private bool _capturerForcedGdi;
        private int _capturerGeneration;
        private List<MonitorInfo> _monitors;
        private int _effectiveMonitor;
        private Rectangle _targetBounds;
        private int _appliedOptionsVersion = -1;
        private QualityPreset _quality;
        private EncoderSettings _encoderSettings;
        private int _scalePercent = 100;
        private double _frameIntervalMs = 1000.0 / 30;
        private double _lastCaptureMs;
        private bool _keyFramePending = true;
        private long _keyFrameSinceMs;
        private int _keyFrameRecreates;
        private long _windowFullSinceMs;
        private int _consecutiveFailures;
        private bool _failureNotified;
        private long _retryAtMs;
        private long _dxgiRetryAtMs;
        private bool _forceGdi;
        private long _lastMonitorCheckMs;
        private long _lastDesktopCheckMs;
        private long _unchangedSinceMs;
        private long _lastAdjustMs;
        private long _lowRttSinceMs;
        private bool _desktopKnown;
        private bool _desktopAccessible = true;
        private int _autoQuality = 65;
        private int _autoPalette = 128;
        private int _cursorErrors;
        private int _loopErrors;
        private int _desktopErrors;

        public HostCaptureLoop(HostSession session, bool agentMode, List<MonitorInfo> monitors, SessionOptionsMsg initialOptions)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _agent = agentMode;
            _sessionId = session.Info.SessionId;
            _monitors = monitors != null && monitors.Count > 0 ? monitors : new List<MonitorInfo>();
            _options = initialOptions ?? new SessionOptionsMsg();
            _waitHandles = new WaitHandle[] { _stop, _wake };
        }

        public int EffectiveMonitor => Volatile.Read(ref _effectiveMonitor);

        public void Start()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "RemoteDesk Capture #" + _sessionId,
                Priority = ThreadPriority.AboveNormal
            };
            var cursorThread = new Thread(RunCursor)
            {
                IsBackground = true,
                Name = "RemoteDesk Cursor #" + _sessionId,
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
            try
            {
                cursorThread.Start();
                _cursorThread = cursorThread;
            }
            catch (Exception ex)
            {
                Log.Error("Không khởi động được luồng theo dõi con trỏ phiên #" + _sessionId, ex);
            }
        }

        public void Stop()
        {
            try { _stop.Set(); }
            catch (ObjectDisposedException) { return; }
            var thread = _thread;
            var cursorThread = _cursorThread;
            var current = Thread.CurrentThread;
            if (thread == null || thread == current || cursorThread == current) return;
            bool exited;
            try { exited = thread.Join(3000) && (cursorThread == null || cursorThread.Join(1000)); }
            catch { exited = false; }
            if (!exited)
            {
                Log.Warn("Luồng chụp màn hình phiên #" + _sessionId + " không dừng kịp");
                return;
            }
            try { _wake.Dispose(); } catch { }
            try { _stop.Dispose(); } catch { }
        }

        public void NotifyActivity()
        {
            Interlocked.Exchange(ref _activityMs, Clock.NowMs);
            if (_idling) Wake();
        }

        public void UpdateOptions(SessionOptionsMsg options)
        {
            if (options == null) return;
            _options = options;
            Interlocked.Increment(ref _optionsVersion);
            Wake();
        }

        public void RequestKeyFrame()
        {
            Interlocked.Exchange(ref _forceKeyFrame, 1);
            Interlocked.Exchange(ref _resendCursor, 1);
            Wake();
        }

        public void OnFrameAck(int frameId)
        {
            long now = Clock.NowMs;
            lock (_ackLock)
            {
                if (frameId <= 0 || frameId > _lastSentFrameId) return;
                _lastAckMs = now;
                if (frameId <= _lastAckedFrameId) return;
                _lastAckedFrameId = frameId;
                int slot = frameId & (SentRingSize - 1);
                if (_sentIds[slot] == frameId)
                {
                    double rtt = Math.Max(0, now - _sentTimes[slot]);
                    _rttAverage = _rttSamples == 0 ? rtt : _rttAverage * 0.75 + rtt * 0.25;
                    if (_rttSamples < int.MaxValue) _rttSamples++;
                    _window.OnAck(frameId, _lastSentFrameId, _sentBytes[slot], rtt, _session.BestLatencyMs, Volatile.Read(ref _frameIntervalMs), now);
                }
            }
            Wake();
        }

        private void Wake()
        {
            try { _wake.Set(); }
            catch (ObjectDisposedException) { }
        }

        private void WaitFor(int milliseconds)
        {
            if (milliseconds <= 0) return;
            WaitHandle.WaitAny(_waitHandles, milliseconds);
        }

        private int InFlight()
        {
            lock (_ackLock) return _lastSentFrameId - _lastAckedFrameId;
        }

        private long LastAckMs()
        {
            lock (_ackLock) return _lastAckMs;
        }

        private int AckTimeout()
        {
            double rtt;
            lock (_ackLock) rtt = _rttSamples > 0 ? _rttAverage : 0;
            return (int)Math.Max(AckTimeoutMs, Math.Min(MaxAckTimeoutMs, rtt * 3));
        }

        private bool ChannelBacklog()
        {
            try
            {
                return _session.Channel.QueuedBytes > 0;
            }
            catch
            {
                return false;
            }
        }

        private int NextFrameId()
        {
            lock (_ackLock) return _lastSentFrameId == int.MaxValue ? 1 : _lastSentFrameId + 1;
        }

        private void RecordSent(int frameId, int bytes, long now)
        {
            lock (_ackLock)
            {
                int slot = frameId & (SentRingSize - 1);
                _sentIds[slot] = frameId;
                _sentTimes[slot] = now;
                _sentBytes[slot] = bytes;
                if (frameId < _lastSentFrameId) _lastAckedFrameId = frameId - 1;
                _lastSentFrameId = frameId;
            }
        }

        private void ResetInFlight(long now)
        {
            lock (_ackLock)
            {
                _lastAckedFrameId = _lastSentFrameId;
                _lastAckMs = now;
                _window.Reset();
            }
        }

        private void Run()
        {
            HostTimerResolution.Acquire();
            try
            {
                _encoder = new FrameEncoder();
                while (!_stop.WaitOne(0))
                {
                    if (!_session.Channel.IsOpen) break;
                    try
                    {
                        Iterate();
                        _loopErrors = 0;
                    }
                    catch (Exception ex)
                    {
                        _loopErrors++;
                        if (_loopErrors <= 3 || _loopErrors % 100 == 0) Log.Error("Lỗi trong vòng chụp màn hình phiên #" + _sessionId, ex);
                        if (_loopErrors == 10) _session.Notify(NoticeMsg.Warning, "Máy kia đang gặp lỗi khi gửi hình ảnh, đang thử lại...");
                        DisposeCapturer();
                        _keyFramePending = true;
                        WaitFor((int)Math.Min(1000, 50L * _loopErrors));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Luồng chụp màn hình phiên #" + _sessionId + " bị dừng do lỗi", ex);
                _session.Notify(NoticeMsg.Error, "Máy kia không gửi được hình ảnh màn hình: " + ex.Message);
            }
            finally
            {
                DisposeCapturer();
                try { _encoder?.Dispose(); }
                catch (Exception ex) { Log.Warn("Lỗi giải phóng bộ mã hóa hình ảnh: " + ex.Message); }
                _encoder = null;
                DesktopSwitcher.ReleaseThread();
                HostTimerResolution.Release();
            }
        }

        private void RunCursor()
        {
            CursorTracker tracker = null;
            int generation = int.MinValue;
            try
            {
                tracker = new CursorTracker();
                while (!_stop.WaitOne(CursorPollMs))
                {
                    if (!_session.Channel.IsOpen) break;
                    if (_agent)
                    {
                        SyncDesktop();
                        int current = DesktopSwitcher.ThreadGeneration;
                        if (current != generation)
                        {
                            if (generation != int.MinValue) Interlocked.Exchange(ref _resendCursor, 1);
                            generation = current;
                        }
                    }
                    PollCursor(tracker);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Luồng theo dõi con trỏ phiên #" + _sessionId + " bị dừng do lỗi", ex);
            }
            finally
            {
                try { tracker?.Dispose(); }
                catch (Exception ex) { Log.Warn("Lỗi giải phóng bộ theo dõi con trỏ: " + ex.Message); }
                DesktopSwitcher.ReleaseThread();
            }
        }

        private void Iterate()
        {
            long now = Clock.NowMs;
            if (_agent) SyncDesktop();
            else if (now - _lastDesktopCheckMs >= DesktopCheckMs) CheckDesktop(now);
            if (now - _lastMonitorCheckMs >= MonitorCheckMs) CheckMonitors(now);
            ApplyOptions(now);
            MaintainCapturer(now);
            if (Interlocked.Exchange(ref _forceKeyFrame, 0) != 0) BeginKeyFrame(now);
            if (_capturer == null && !EnsureCapturer(now))
            {
                WaitFor(PollIntervalMs);
                return;
            }
            if (InFlight() >= _window.Limit)
            {
                if (now >= _lastCaptureMs + _frameIntervalMs)
                {
                    lock (_ackLock) _window.NoteLimited();
                }
                if (_windowFullSinceMs == 0 || ChannelBacklog()) _windowFullSinceMs = now;
                long lastProgress = Math.Max(LastAckMs(), _windowFullSinceMs);
                int timeout = AckTimeout();
                if (now - lastProgress >= timeout)
                {
                    Log.Warn("Phiên #" + _sessionId + ": không nhận được xác nhận khung hình trong " + (timeout + 500) / 1000 + " giây, gửi lại khung hình đầy đủ");
                    ResetInFlight(now);
                    BeginKeyFrame(now);
                    _windowFullSinceMs = 0;
                }
                else
                {
                    WaitFor(PollIntervalMs);
                    return;
                }
            }
            else
            {
                _windowFullSinceMs = 0;
            }
            double interval = _frameIntervalMs;
            if (_unchangedSinceMs != 0 && !_keyFramePending)
            {
                long quiet = Math.Min(now - _unchangedSinceMs, now - Interlocked.Read(ref _activityMs));
                if (quiet >= DeepIdleAfterMs) interval = Math.Max(interval, DeepIdleIntervalMs);
                else if (quiet >= IdleAfterMs) interval = Math.Max(interval, IdleIntervalMs);
            }
            _idling = interval > _frameIntervalMs;
            double due = _lastCaptureMs + interval;
            if (now < due)
            {
                WaitFor((int)Math.Min(PollIntervalMs, Math.Ceiling(due - now)));
                return;
            }
            CaptureAndSend(due);
        }

        private void BeginKeyFrame(long now)
        {
            if (_keyFramePending) return;
            _keyFramePending = true;
            _keyFrameSinceMs = now;
            _keyFrameRecreates = 0;
        }

        private void CaptureAndSend(double due)
        {
            CapturedFrame frame;
            try
            {
                frame = _capturer.Capture(PollIntervalMs);
            }
            catch (Exception ex)
            {
                OnCaptureFailure(ex, Clock.NowMs, "chụp");
                return;
            }
            long captured = Clock.NowMs;
            if (frame == null || frame.Width <= 0 || frame.Height <= 0 || frame.Data == IntPtr.Zero)
            {
                if (_keyFramePending && captured - _keyFrameSinceMs >= KeyFrameRecreateMs)
                {
                    _keyFrameRecreates++;
                    if (_keyFrameRecreates >= 3 && _capturerPreferDxgi && !_capturerForcedGdi)
                    {
                        _forceGdi = true;
                        _dxgiRetryAtMs = captured + DxgiRetryMs;
                    }
                    DisposeCapturer();
                    _keyFrameSinceMs = captured;
                }
                return;
            }
            _lastCaptureMs = Math.Max(due, captured - _frameIntervalMs / 2);
            if (_consecutiveFailures > 0)
            {
                _consecutiveFailures = 0;
                if (_failureNotified)
                {
                    _failureNotified = false;
                    _session.Notify(NoticeMsg.Info, "Đã chụp lại được màn hình máy kia");
                }
            }
            int frameId = NextFrameId();
            byte[] body;
            try
            {
                body = _encoder.Encode(frame, _encoderSettings, frameId, _keyFramePending);
            }
            catch (Exception ex)
            {
                try { _encoder.Reset(); } catch { }
                OnCaptureFailure(ex, captured, "mã hóa");
                return;
            }
            PublishMap(frame.Width, frame.Height);
            if (body == null)
            {
                if (_unchangedSinceMs == 0) _unchangedSinceMs = captured;
                return;
            }
            _unchangedSinceMs = 0;
            _keyFramePending = false;
            _keyFrameRecreates = 0;
            if (!_session.Channel.IsOpen) return;
            RecordSent(frameId, body.Length, Clock.NowMs);
            _session.Channel.Send(MsgType.Frame, body, SendPriority.Normal);
            AdjustAutoQuality(captured);
        }

        private void PublishMap(int capturedWidth, int capturedHeight)
        {
            var bounds = new Rectangle(_capturerBounds.X, _capturerBounds.Y, capturedWidth, capturedHeight);
            int frameWidth = 0;
            int frameHeight = 0;
            try
            {
                frameWidth = _encoder.FrameWidth;
                frameHeight = _encoder.FrameHeight;
            }
            catch { }
            if (frameWidth <= 0 || frameHeight <= 0)
            {
                frameWidth = HostScreenMap.ScaledLength(capturedWidth, _scalePercent);
                frameHeight = HostScreenMap.ScaledLength(capturedHeight, _scalePercent);
            }
            var current = _session.ScreenMap;
            if (current == null || !current.Matches(bounds, frameWidth, frameHeight)) _session.ScreenMap = new HostScreenMap(bounds, frameWidth, frameHeight);
        }

        private void PublishFallbackMap()
        {
            var bounds = _targetBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            int frameWidth = HostScreenMap.ScaledLength(bounds.Width, _scalePercent);
            int frameHeight = HostScreenMap.ScaledLength(bounds.Height, _scalePercent);
            var current = _fallbackMap;
            if (current == null || !current.Matches(bounds, frameWidth, frameHeight)) _fallbackMap = new HostScreenMap(bounds, frameWidth, frameHeight);
        }

        private void PollCursor(CursorTracker tracker)
        {
            var map = _session.ScreenMap ?? _fallbackMap;
            if (map == null) return;
            try
            {
                if (Interlocked.Exchange(ref _resendCursor, 0) != 0) tracker.ResendShape();
                if (tracker.Poll(map.Bounds, map.FrameWidth, map.FrameHeight, out CursorPosMsg position, out CursorShapeMsg shape))
                {
                    if (shape != null) _session.Router.Send(shape, SendPriority.High);
                    if (position != null) _session.Router.SendCoalesced(CoalesceSlot.CursorPos, position);
                }
            }
            catch (Exception ex)
            {
                if (++_cursorErrors <= 3 || _cursorErrors % 500 == 0) Log.Warn("Lỗi theo dõi con trỏ chuột: " + ex.Message);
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
                if (++_desktopErrors <= 3 || _desktopErrors % 500 == 0) Log.Warn("Không chuyển được luồng chụp sang màn hình hiện tại: " + ex.Message);
            }
        }

        private void CheckDesktop(long now)
        {
            _lastDesktopCheckMs = now;
            bool accessible;
            try
            {
                accessible = DesktopSwitcher.IsInputDesktopAccessible();
            }
            catch (Exception ex)
            {
                if (++_desktopErrors <= 3) Log.Warn("Không kiểm tra được màn hình đang hiển thị: " + ex.Message);
                return;
            }
            if (_desktopKnown && accessible == _desktopAccessible) return;
            bool first = !_desktopKnown;
            _desktopKnown = true;
            _desktopAccessible = accessible;
            if (!accessible)
            {
                Log.Info("Phiên #" + _sessionId + ": máy đang hiển thị màn hình bảo mật");
                _session.Notify(NoticeMsg.Warning, SecureDesktopText);
            }
            else if (!first)
            {
                Log.Info("Phiên #" + _sessionId + ": máy đã trở lại màn hình làm việc");
                _session.Notify(NoticeMsg.Info, DesktopRestoredText);
                _dxgiRetryAtMs = now;
                BeginKeyFrame(now);
            }
        }

        private static bool SameMonitors(List<MonitorInfo> a, List<MonitorInfo> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (x.X != y.X || x.Y != y.Y || x.Width != y.Width || x.Height != y.Height || x.Primary != y.Primary) return false;
            }
            return true;
        }

        private void CheckMonitors(long now)
        {
            _lastMonitorCheckMs = now;
            List<MonitorInfo> list;
            try
            {
                list = Monitors.Enumerate();
            }
            catch (Exception ex)
            {
                Log.Warn("Không liệt kê được màn hình: " + ex.Message);
                return;
            }
            if (list == null || list.Count == 0 || SameMonitors(list, _monitors)) return;
            _monitors = list;
            Log.Info("Phiên #" + _sessionId + ": cấu hình màn hình thay đổi (" + list.Count + " màn hình)");
            RecomputeTarget(now);
            _session.Send(new MonitorsChangedMsg { Monitors = list, ActiveMonitor = _effectiveMonitor }, SendPriority.High);
        }

        private void RecomputeTarget(long now)
        {
            var options = _options;
            var list = _monitors;
            if (list == null || list.Count == 0)
            {
                try { list = Monitors.Enumerate(); }
                catch (Exception ex)
                {
                    Log.Warn("Không liệt kê được màn hình: " + ex.Message);
                    return;
                }
                if (list == null || list.Count == 0) return;
                _monitors = list;
            }
            Rectangle target;
            int effective;
            if (options.MonitorIndex == -1 && list.Count > 1)
            {
                target = list[0].Bounds;
                for (int i = 1; i < list.Count; i++) target = Rectangle.Union(target, list[i].Bounds);
                effective = -1;
            }
            else if (options.MonitorIndex >= 0 && options.MonitorIndex < list.Count)
            {
                target = list[options.MonitorIndex].Bounds;
                effective = options.MonitorIndex;
            }
            else
            {
                var primary = Monitors.Primary(list);
                target = primary.Bounds;
                effective = primary.Index;
            }
            Volatile.Write(ref _effectiveMonitor, effective);
            if (target == _targetBounds)
            {
                PublishFallbackMap();
                return;
            }
            _targetBounds = target;
            PublishFallbackMap();
            if (_capturer != null) DisposeCapturer();
            _retryAtMs = 0;
            BeginKeyFrame(now);
        }

        private void ApplyOptions(long now)
        {
            int version = Volatile.Read(ref _optionsVersion);
            if (version == _appliedOptionsVersion && _encoderSettings != null) return;
            _appliedOptionsVersion = version;
            var options = _options;
            int fps = Math.Max(1, Math.Min(60, (int)options.MaxFps));
            Volatile.Write(ref _frameIntervalMs, 1000.0 / fps);
            var quality = options.Quality > QualityPreset.Lossless ? QualityPreset.Auto : options.Quality;
            bool qualityChanged = _encoderSettings == null || quality != _quality;
            bool grayChanged = _encoderSettings != null && _encoderSettings.Grayscale != options.Grayscale;
            int scale = Math.Max(25, Math.Min(100, (int)options.ScalePercent));
            bool scaleChanged = _encoderSettings != null && scale != _scalePercent;
            EncoderSettings settings;
            try
            {
                settings = EncoderSettings.FromPreset(quality) ?? new EncoderSettings();
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được cấu hình chất lượng: " + ex.Message);
                settings = new EncoderSettings();
            }
            if (quality == QualityPreset.Auto)
            {
                if (qualityChanged)
                {
                    _autoQuality = Math.Max(30, Math.Min(80, settings.JpegQuality));
                    _autoPalette = Math.Max(16, Math.Min(256, settings.MaxPaletteColors));
                    _lowRttSinceMs = 0;
                }
                settings.JpegQuality = _autoQuality;
                settings.MaxPaletteColors = _autoPalette;
            }
            settings.Grayscale = options.Grayscale;
            settings.ScalePercent = scale;
            _encoderSettings = settings;
            _quality = quality;
            _scalePercent = scale;
            RecomputeTarget(now);
            if (qualityChanged || grayChanged || scaleChanged) BeginKeyFrame(now);
        }

        private void AdjustAutoQuality(long now)
        {
            if (_quality != QualityPreset.Auto || _encoderSettings == null) return;
            if (now - _lastAdjustMs < AutoAdjustIntervalMs) return;
            double rtt;
            int samples;
            lock (_ackLock)
            {
                rtt = _rttAverage;
                samples = _rttSamples;
            }
            if (samples < 3) return;
            _lastAdjustMs = now;
            double best = Math.Max(0, _session.BestLatencyMs);
            if (rtt > Math.Max(300, best + 200))
            {
                _lowRttSinceMs = 0;
                SetAutoLevel(Math.Max(30, _autoQuality - 10), Math.Max(16, _autoPalette / 2));
            }
            else if (rtt < Math.Max(120, best + 80))
            {
                if (_lowRttSinceMs == 0)
                {
                    _lowRttSinceMs = now;
                }
                else if (now - _lowRttSinceMs >= AutoRaiseAfterMs)
                {
                    _lowRttSinceMs = now;
                    SetAutoLevel(Math.Min(80, _autoQuality + 5), Math.Min(256, _autoPalette * 2));
                }
            }
            else
            {
                _lowRttSinceMs = 0;
            }
        }

        private void SetAutoLevel(int quality, int palette)
        {
            if (quality == _autoQuality && palette == _autoPalette) return;
            _autoQuality = quality;
            _autoPalette = palette;
            _encoderSettings.JpegQuality = quality;
            _encoderSettings.MaxPaletteColors = palette;
        }

        private void MaintainCapturer(long now)
        {
            if (_capturer == null) return;
            bool preferDxgi = _session.Engine.CurrentSettings.PreferDxgi;
            if (preferDxgi != _capturerPreferDxgi)
            {
                Log.Info("Phiên #" + _sessionId + ": đổi phương thức chụp màn hình theo cài đặt mới");
                DisposeCapturer();
                _forceGdi = false;
                BeginKeyFrame(now);
                return;
            }
            if (_capturerForcedGdi && preferDxgi && now >= _dxgiRetryAtMs)
            {
                DisposeCapturer();
                _forceGdi = false;
                BeginKeyFrame(now);
                return;
            }
            if (_agent && DesktopSwitcher.ThreadGeneration != _capturerGeneration)
            {
                DisposeCapturer();
                BeginKeyFrame(now);
            }
        }

        private bool EnsureCapturer(long now)
        {
            if (_capturer != null) return true;
            if (now < _retryAtMs) return false;
            if (_targetBounds.Width <= 0 || _targetBounds.Height <= 0) RecomputeTarget(now);
            var bounds = _targetBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            bool preferDxgi = _session.Engine.CurrentSettings.PreferDxgi;
            bool useDxgi = preferDxgi && !(_forceGdi && now < _dxgiRetryAtMs);
            IScreenCapturer capturer;
            try
            {
                capturer = ScreenCapturerFactory.Create(bounds, useDxgi);
            }
            catch (Exception ex)
            {
                OnCaptureFailure(ex, now, "khởi tạo chụp");
                return false;
            }
            if (capturer == null)
            {
                OnCaptureFailure(new InvalidOperationException("Không tạo được bộ chụp màn hình"), now, "khởi tạo chụp");
                return false;
            }
            _capturer = capturer;
            Rectangle actual;
            try { actual = capturer.Bounds; }
            catch { actual = bounds; }
            _capturerBounds = actual.Width > 0 && actual.Height > 0 ? actual : bounds;
            _capturerPreferDxgi = preferDxgi;
            _capturerForcedGdi = preferDxgi && !useDxgi;
            _capturerGeneration = DesktopSwitcher.ThreadGeneration;
            if (useDxgi) _forceGdi = false;
            _lastCaptureMs = 0;
            _keyFramePending = true;
            _keyFrameSinceMs = now;
            string kind;
            try { kind = capturer.Kind; }
            catch { kind = "?"; }
            Log.Info("Phiên #" + _sessionId + ": chụp vùng " + _capturerBounds.Width + "x" + _capturerBounds.Height + " tại (" + _capturerBounds.X + ", " + _capturerBounds.Y + ") bằng " + kind);
            return true;
        }

        private void OnCaptureFailure(Exception ex, long now, string stage)
        {
            _consecutiveFailures++;
            if (_capturer != null && _capturerPreferDxgi && !_capturerForcedGdi)
            {
                _forceGdi = true;
                _dxgiRetryAtMs = now + DxgiRetryMs;
            }
            DisposeCapturer();
            _keyFramePending = true;
            _keyFrameSinceMs = now;
            _retryAtMs = now + Math.Min(2000, 100L * _consecutiveFailures);
            if (_consecutiveFailures <= 3 || _consecutiveFailures % 50 == 0)
                Log.Warn("Phiên #" + _sessionId + ": lỗi " + stage + " màn hình (lần " + _consecutiveFailures + "): " + ex.Message);
            if (_consecutiveFailures >= 3 && !_failureNotified)
            {
                _failureNotified = true;
                _session.Notify(NoticeMsg.Warning, "Máy kia đang gặp lỗi khi chụp màn hình, đang thử lại...");
            }
        }

        private void DisposeCapturer()
        {
            var capturer = _capturer;
            _capturer = null;
            if (capturer == null) return;
            try { capturer.Dispose(); }
            catch (Exception ex) { Log.Warn("Lỗi giải phóng bộ chụp màn hình: " + ex.Message); }
        }
    }
}
