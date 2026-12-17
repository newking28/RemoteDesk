using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public sealed class ClipboardSync : IDisposable
    {
        private const int WmWork = FeatNative.WmApp + 0x241;
        private const int WmShutdown = FeatNative.WmApp + 0x242;
        private const int DebounceTimerId = 0x5243;
        private const int DeferredWorkTimerId = 0x5244;
        private const int DeferredWorkMs = 40;
        private const int DebounceMs = 150;
        private const int BusyRetryMs = 900;
        private const int MaxAutoBusyRetries = 3;
        private const int ReadRetryBudgetMs = 1500;
        private const long MaxImagePixels = 40L * 1000 * 1000;
        private const long MaxQueuedAnswerBytes = 32L * 1024 * 1024;
        private const ulong FnvOffset = 14695981039346656037UL;
        private const ulong FnvPrime = 0x100000001B3UL;
        private const ulong TextDomain = 0x9E3779B97F4A7C15UL;
        private const ulong ImageDomain = 0xC2B2AE3D27D4EB4FUL;
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly string[] PngFormatNames = { "PNG", "image/png" };

        private readonly SessionBase _session;
        private readonly Func<bool> _autoSync;
        private readonly Func<bool> _allowed;
        private readonly ConcurrentQueue<Action> _work = new ConcurrentQueue<Action>();
        private readonly object _handleLock = new object();
        private readonly Thread _thread;
        private IntPtr _hwnd;
        private bool _shutdownRequested;
        private int _disposeState;
        private volatile bool _disposed;

        private volatile bool _listening;
        private bool _loopRunning;
        private bool _inOperation;
        private bool _exitPending;
        private uint _ownSequence;
        private uint _handledSequence;
        private bool _hasSyncedHash;
        private ulong _syncedHash;
        private int _autoBusyRetries;
        private ImageCodecInfo _jpegCodec;
        private ClipboardMsg _pendingRemote;
        private int _remoteRequestPending;

        public ClipboardSync(SessionBase session, Func<bool> autoSync, Func<bool> allowed)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _autoSync = autoSync ?? (() => true);
            _allowed = allowed ?? (() => true);
            _session.Router.On(MsgType.Clipboard, OnRemoteClipboardMessage);
            _session.Router.On(MsgType.ClipboardRequest, OnRemoteClipboardRequest);
            _session.Ended += OnSessionEnded;
            _thread = new Thread(ThreadMain) { IsBackground = true, Name = "RemoteDesk Clipboard" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (_session.IsEnded) Dispose();
        }

        public event Action<string> Activity;

        public bool IsListening => _listening && !_disposed;

        public void SendNow()
        {
            if (_disposed) return;
            Post(SendLocalOnUserRequest);
        }

        public void RequestRemote()
        {
            if (_disposed) return;
            if (!Check(_allowed))
            {
                RaiseActivity("Máy kia không cho phép đồng bộ clipboard");
                return;
            }
            if (!FeatUi.IsSessionUsable(_session))
            {
                RaiseActivity("Mất kết nối, không lấy được clipboard của máy kia");
                return;
            }
            try
            {
                _session.Router.Send(new ClipboardRequestMsg(), SendPriority.Normal);
                RaiseActivity("Đang lấy nội dung clipboard từ máy kia...");
            }
            catch (Exception ex)
            {
                Log.Error("Không gửi được yêu cầu clipboard", ex);
                RaiseActivity("Không gửi được yêu cầu lấy clipboard");
            }
        }

        public static string GetLocalText()
        {
            try
            {
                if (!FeatNative.IsClipboardFormatAvailable(FeatNative.CfUnicodeText)) return null;
                NativeWindow owner = CreateTransientOwner();
                try
                {
                    IntPtr handle = owner != null ? owner.Handle : IntPtr.Zero;
                    var watch = Stopwatch.StartNew();
                    for (int attempt = 0; ; attempt++)
                    {
                        string text = ReadUnicodeText(handle, ClipboardMsg.MaxTextChars, true, out bool busy, out _);
                        if (!busy) return string.IsNullOrEmpty(text) ? null : text;
                        if (watch.ElapsedMilliseconds > 400) return null;
                        Thread.Sleep(15 + attempt * 10);
                        if (!FeatNative.IsClipboardFormatAvailable(FeatNative.CfUnicodeText)) return null;
                    }
                }
                finally
                {
                    if (owner != null)
                    {
                        try { owner.DestroyHandle(); }
                        catch (Exception ex) { Log.Warn("Không hủy được cửa sổ đọc clipboard: " + ex.Message); }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được văn bản trong clipboard: " + ex.Message);
                return null;
            }
        }

        private static NativeWindow CreateTransientOwner()
        {
            var window = new NativeWindow();
            try
            {
                window.CreateHandle(new CreateParams { Caption = "RemoteDesk.ClipboardReader", Parent = FeatNative.HwndMessage });
                return window;
            }
            catch (Exception ex)
            {
                Log.Warn("Không tạo được cửa sổ đọc clipboard: " + ex.Message);
                return null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
            _disposed = true;
            try { _session.Ended -= OnSessionEnded; } catch { }
            IntPtr hwnd;
            lock (_handleLock)
            {
                _shutdownRequested = true;
                hwnd = _hwnd;
            }
            if (hwnd != IntPtr.Zero) FeatNative.PostMessage(hwnd, WmShutdown, IntPtr.Zero, IntPtr.Zero);
        }

        private void OnSessionEnded(string reason) => Dispose();

        private static bool Check(Func<bool> predicate)
        {
            try { return predicate(); }
            catch (Exception ex)
            {
                Log.Warn("Lỗi kiểm tra điều kiện clipboard: " + ex.Message);
                return false;
            }
        }

        private void ThreadMain()
        {
            ListenerWindow window = null;
            try
            {
                window = new ListenerWindow(this);
                window.CreateHandle(new CreateParams { Caption = "RemoteDesk.ClipboardSync", Parent = FeatNative.HwndMessage });
                IntPtr hwnd = window.Handle;
                _handledSequence = FeatNative.GetClipboardSequenceNumber();
                _listening = FeatNative.AddClipboardFormatListener(hwnd);
                if (!_listening) Log.Warn("Không đăng ký được theo dõi clipboard, mã lỗi " + Marshal.GetLastWin32Error());
                lock (_handleLock) _hwnd = hwnd;
                DrainWork(hwnd);
                bool shutdown;
                lock (_handleLock) shutdown = _shutdownRequested;
                if (!shutdown)
                {
                    _loopRunning = true;
                    Application.Run(new ApplicationContext());
                }
            }
            catch (Exception ex)
            {
                Log.Error("Luồng đồng bộ clipboard bị lỗi", ex);
            }
            finally
            {
                _loopRunning = false;
                lock (_handleLock) _hwnd = IntPtr.Zero;
                if (window != null && window.Handle != IntPtr.Zero)
                {
                    IntPtr h = window.Handle;
                    try { FeatNative.KillTimer(h, new UIntPtr(DebounceTimerId)); } catch { }
                    try { FeatNative.KillTimer(h, new UIntPtr(DeferredWorkTimerId)); } catch { }
                    if (_listening)
                    {
                        try { FeatNative.RemoveClipboardFormatListener(h); } catch { }
                    }
                    try { window.DestroyHandle(); } catch { }
                }
                _listening = false;
                while (_work.TryDequeue(out _)) { }
            }
        }

        private void Post(Action action)
        {
            if (_disposed || action == null) return;
            _work.Enqueue(action);
            IntPtr hwnd;
            lock (_handleLock) hwnd = _hwnd;
            if (hwnd != IntPtr.Zero) FeatNative.PostMessage(hwnd, WmWork, IntPtr.Zero, IntPtr.Zero);
        }

        private void DrainWork(IntPtr hwnd)
        {
            if (_inOperation)
            {
                FeatNative.SetTimer(hwnd, new UIntPtr(DeferredWorkTimerId), DeferredWorkMs, IntPtr.Zero);
                return;
            }
            while (_work.TryDequeue(out var action))
            {
                if (_disposed) continue;
                RunGuarded(action);
            }
        }

        private void RunGuarded(Action action)
        {
            _inOperation = true;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi đồng bộ clipboard", ex);
            }
            finally
            {
                _inOperation = false;
                if (_exitPending && _loopRunning)
                {
                    _exitPending = false;
                    Application.ExitThread();
                }
            }
        }

        private void OnShutdownMessage()
        {
            if (_inOperation)
            {
                _exitPending = true;
                return;
            }
            if (_loopRunning) Application.ExitThread();
        }

        private void OnDeferredWork(IntPtr hwnd)
        {
            FeatNative.KillTimer(hwnd, new UIntPtr(DeferredWorkTimerId));
            DrainWork(hwnd);
        }

        private void OnClipboardUpdate(IntPtr hwnd)
        {
            if (_disposed) return;
            _autoBusyRetries = 0;
            FeatNative.SetTimer(hwnd, new UIntPtr(DebounceTimerId), DebounceMs, IntPtr.Zero);
        }

        private void OnDebounceElapsed(IntPtr hwnd)
        {
            FeatNative.KillTimer(hwnd, new UIntPtr(DebounceTimerId));
            if (_disposed) return;
            if (_inOperation)
            {
                FeatNative.SetTimer(hwnd, new UIntPtr(DebounceTimerId), DebounceMs, IntPtr.Zero);
                return;
            }
            RunGuarded(() => HandleLocalChange(hwnd));
        }

        private void HandleLocalChange(IntPtr hwnd)
        {
            uint sequence = FeatNative.GetClipboardSequenceNumber();
            if (sequence == _handledSequence || sequence == _ownSequence)
            {
                _handledSequence = sequence;
                return;
            }
            if (!Check(_allowed) || !Check(_autoSync) || !FeatUi.IsSessionUsable(_session))
            {
                _handledSequence = sequence;
                return;
            }
            using (var snapshot = ReadLocalWithRetry())
            {
                if (snapshot.Kind == SnapshotKind.Busy)
                {
                    if (_autoBusyRetries < MaxAutoBusyRetries && !_disposed)
                    {
                        _autoBusyRetries++;
                        FeatNative.SetTimer(hwnd, new UIntPtr(DebounceTimerId), BusyRetryMs, IntPtr.Zero);
                    }
                    else
                    {
                        _handledSequence = sequence;
                        Log.Warn("Bỏ qua thay đổi clipboard vì clipboard luôn bận");
                    }
                    return;
                }
                _autoBusyRetries = 0;
                _handledSequence = sequence;
                switch (snapshot.Kind)
                {
                    case SnapshotKind.Text:
                    case SnapshotKind.Image:
                        string error = SendSnapshot(snapshot, false);
                        if (error != null) RaiseActivity(error);
                        break;
                    case SnapshotKind.TooLarge:
                        RaiseActivity("Nội dung clipboard quá lớn nên không được tự động đồng bộ");
                        break;
                }
            }
        }

        private void SendLocalOnUserRequest()
        {
            if (!Check(_allowed))
            {
                RaiseActivity("Máy kia không cho phép đồng bộ clipboard");
                return;
            }
            if (!FeatUi.IsSessionUsable(_session))
            {
                RaiseActivity("Mất kết nối, không gửi được clipboard");
                return;
            }
            using (var snapshot = ReadLocalWithRetry())
            {
                switch (snapshot.Kind)
                {
                    case SnapshotKind.Text:
                    case SnapshotKind.Image:
                        string error = SendSnapshot(snapshot, true);
                        if (error != null) RaiseActivity(error);
                        break;
                    case SnapshotKind.Busy:
                        RaiseActivity("Clipboard đang bị ứng dụng khác sử dụng, vui lòng thử lại");
                        break;
                    case SnapshotKind.TooLarge:
                        RaiseActivity("Nội dung clipboard quá lớn để gửi");
                        break;
                    case SnapshotKind.Files:
                        RaiseActivity("Clipboard đang chứa tệp. Hãy dùng chức năng Truyền file để gửi tệp");
                        break;
                    default:
                        RaiseActivity("Clipboard của bạn đang trống");
                        break;
                }
            }
        }

        private void AnswerRemoteRequest()
        {
            if (!Check(_allowed))
            {
                SendNotice(NoticeMsg.Warning, "Máy kia không cho phép đồng bộ clipboard");
                return;
            }
            using (var snapshot = ReadLocalWithRetry())
            {
                switch (snapshot.Kind)
                {
                    case SnapshotKind.Text:
                    case SnapshotKind.Image:
                        string error = SendSnapshot(snapshot, true);
                        if (error != null) SendNotice(NoticeMsg.Warning, error.Replace("trong clipboard", "trong clipboard của máy kia"));
                        else RaiseActivity("Máy kia đã lấy nội dung clipboard");
                        break;
                    case SnapshotKind.Busy:
                        SendNotice(NoticeMsg.Warning, "Clipboard của máy kia đang bị ứng dụng khác sử dụng, vui lòng thử lại");
                        break;
                    case SnapshotKind.TooLarge:
                        SendNotice(NoticeMsg.Warning, "Nội dung clipboard của máy kia quá lớn để gửi");
                        break;
                    case SnapshotKind.Files:
                        SendNotice(NoticeMsg.Info, "Clipboard của máy kia đang chứa tệp. Hãy dùng chức năng Truyền file để lấy tệp");
                        break;
                    default:
                        SendNotice(NoticeMsg.Info, "Clipboard của máy kia đang trống");
                        break;
                }
            }
        }

        private string SendSnapshot(Snapshot snapshot, bool forced)
        {
            if (snapshot.Kind == SnapshotKind.Text)
            {
                string text = snapshot.Text;
                ulong hash = HashText(text);
                if (!forced && _hasSyncedHash && hash == _syncedHash) return null;
                _session.Router.Send(new ClipboardMsg { Format = ClipboardMsg.FormatText, Text = text }, SendPriority.Normal);
                _syncedHash = hash;
                _hasSyncedHash = true;
                RaiseActivity("Đã gửi văn bản (" + text.Length.ToString("N0") + " ký tự) sang máy kia");
                return null;
            }
            var image = snapshot.Image;
            ulong imageHash = HashImage(image);
            if (!forced && _hasSyncedHash && imageHash == _syncedHash) return null;
            byte[] payload = snapshot.EncodedImage ?? EncodeForTransfer(image);
            if (payload == null) return "Hình ảnh trong clipboard quá lớn để gửi (tối đa " + Fmt.Bytes(ClipboardMsg.MaxImageBytes) + ")";
            _session.Router.Send(new ClipboardMsg { Format = ClipboardMsg.FormatImage, ImagePng = payload }, SendPriority.Normal);
            _syncedHash = imageHash;
            _hasSyncedHash = true;
            RaiseActivity("Đã gửi hình ảnh " + image.Width + "×" + image.Height + " sang máy kia");
            return null;
        }

        private byte[] EncodeForTransfer(Bitmap image)
        {
            try
            {
                using (var png = new MemoryStream())
                {
                    image.Save(png, ImageFormat.Png);
                    if (png.Length <= ClipboardMsg.MaxImageBytes) return png.ToArray();
                }
                if (_jpegCodec == null) _jpegCodec = FindCodec(ImageFormat.Jpeg.Guid);
                if (_jpegCodec == null) return null;
                using (var jpeg = new MemoryStream())
                using (var parameters = new EncoderParameters(1))
                {
                    parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                    image.Save(jpeg, _jpegCodec, parameters);
                    if (jpeg.Length <= ClipboardMsg.MaxImageBytes) return jpeg.ToArray();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không mã hóa được hình ảnh clipboard: " + ex.Message);
            }
            return null;
        }

        private void OnRemoteClipboardMessage(PacketReader reader)
        {
            if (_disposed) return;
            ClipboardMsg message;
            try
            {
                message = ClipboardMsg.Read(reader);
            }
            catch (Exception ex)
            {
                Log.Warn("Dữ liệu clipboard nhận được không hợp lệ: " + ex.Message);
                RaiseActivity("Dữ liệu clipboard nhận được từ máy kia không hợp lệ");
                return;
            }
            if (Interlocked.Exchange(ref _pendingRemote, message) == null) Post(ApplyPendingRemote);
        }

        private void ApplyPendingRemote()
        {
            var message = Interlocked.Exchange(ref _pendingRemote, null);
            if (message != null) ApplyRemote(message);
        }

        private void OnRemoteClipboardRequest(PacketReader reader)
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _remoteRequestPending, 1) == 0) Post(AnswerPendingRequest);
        }

        private void AnswerPendingRequest()
        {
            Interlocked.Exchange(ref _remoteRequestPending, 0);
            long queued;
            try { queued = _session.Channel.QueuedBytes; }
            catch (Exception) { queued = 0; }
            if (queued > MaxQueuedAnswerBytes)
            {
                Log.Warn("Bỏ qua yêu cầu lấy clipboard vì kết nối đang có quá nhiều dữ liệu chờ gửi");
                return;
            }
            AnswerRemoteRequest();
        }

        private void ApplyRemote(ClipboardMsg message)
        {
            if (!Check(_allowed))
            {
                RaiseActivity("Đã bỏ qua clipboard từ máy kia vì không được phép đồng bộ");
                return;
            }
            if (message.Format == ClipboardMsg.FormatText) ApplyRemoteText(message.Text);
            else if (message.Format == ClipboardMsg.FormatImage) ApplyRemoteImage(message.ImagePng);
        }

        private void ApplyRemoteText(string text)
        {
            text = CutAtNull(text ?? "");
            if (text.Length == 0) return;
            if (text.Length > ClipboardMsg.MaxTextChars) text = text.Substring(0, ClipboardMsg.MaxTextChars);
            ulong hash = HashText(text);
            var data = new DataObject(DataFormats.UnicodeText, text);
            if (!SetClipboard(data))
            {
                RaiseActivity("Không ghi được clipboard vì đang bị ứng dụng khác sử dụng");
                return;
            }
            RememberOwnWrite(hash);
            RaiseActivity("Đã nhận văn bản (" + text.Length.ToString("N0") + " ký tự) từ máy kia");
        }

        private void ApplyRemoteImage(byte[] encoded)
        {
            if (encoded == null || encoded.Length == 0) return;
            if (!IsPng(encoded) && !IsJpeg(encoded))
            {
                RaiseActivity("Không đọc được hình ảnh nhận được từ máy kia");
                return;
            }
            Bitmap decoded = DecodeImage(encoded, out bool tooLarge);
            if (decoded == null)
            {
                RaiseActivity(tooLarge ? "Hình ảnh nhận được từ máy kia quá lớn" : "Không đọc được hình ảnh nhận được từ máy kia");
                return;
            }
            int width = decoded.Width;
            int height = decoded.Height;
            MemoryStream pngStream = null;
            try
            {
                using (var opaque = CreateOpaqueCopy(decoded, out ulong hash))
                {
                    var data = new DataObject();
                    data.SetData(DataFormats.Bitmap, true, opaque);
                    if (IsPng(encoded))
                    {
                        pngStream = new MemoryStream(encoded, 0, encoded.Length, false, true);
                        data.SetData("PNG", false, pngStream);
                    }
                    if (!SetClipboard(data))
                    {
                        RaiseActivity("Không ghi được clipboard vì đang bị ứng dụng khác sử dụng");
                        return;
                    }
                    RememberOwnWrite(hash);
                }
            }
            finally
            {
                decoded.Dispose();
                pngStream?.Dispose();
            }
            RaiseActivity("Đã nhận hình ảnh " + width + "×" + height + " từ máy kia");
        }

        private void RememberOwnWrite(ulong hash)
        {
            _ownSequence = FeatNative.GetClipboardSequenceNumber();
            _handledSequence = _ownSequence;
            _syncedHash = hash;
            _hasSyncedHash = true;
        }

        private static bool SetClipboard(DataObject data)
        {
            try
            {
                Clipboard.SetDataObject(data, true, 10, 100);
                return true;
            }
            catch (ExternalException ex)
            {
                Log.Warn("Clipboard đang bận, không ghi được: " + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn("Không ghi được clipboard: " + ex.Message);
                return false;
            }
        }

        private void SendNotice(byte level, string text)
        {
            try { _session.Router.Send(new NoticeMsg { Level = level, Text = text }, SendPriority.Normal); }
            catch (Exception ex) { Log.Warn("Không gửi được thông báo clipboard: " + ex.Message); }
        }

        private void RaiseActivity(string text)
        {
            var handler = Activity;
            if (handler == null || string.IsNullOrEmpty(text)) return;
            if (Ui.IsInitialized && !Ui.IsUiThread)
            {
                Ui.Post(() =>
                {
                    if (!_disposed) handler(text);
                });
                return;
            }
            try { handler(text); }
            catch (Exception ex) { Log.Error("Lỗi xử lý sự kiện clipboard", ex); }
        }

        private Snapshot ReadLocalWithRetry()
        {
            var watch = Stopwatch.StartNew();
            for (int attempt = 0; ; attempt++)
            {
                Snapshot snapshot;
                try
                {
                    snapshot = ReadLocalOnce();
                }
                catch (Exception ex)
                {
                    Log.Warn("Không đọc được clipboard: " + ex.Message);
                    snapshot = new Snapshot { Kind = SnapshotKind.Busy };
                }
                if (snapshot.Kind != SnapshotKind.Busy || _disposed || watch.ElapsedMilliseconds >= ReadRetryBudgetMs) return snapshot;
                Thread.Sleep(30 + Math.Min(attempt, 6) * 20);
            }
        }

        private Snapshot ReadLocalOnce()
        {
            IntPtr owner;
            lock (_handleLock) owner = _hwnd;
            if (FeatNative.IsClipboardFormatAvailable(FeatNative.CfUnicodeText))
            {
                string text = ReadUnicodeText(owner, ClipboardMsg.MaxTextChars, false, out bool busy, out bool tooLarge);
                if (busy) return new Snapshot { Kind = SnapshotKind.Busy };
                if (tooLarge) return new Snapshot { Kind = SnapshotKind.TooLarge };
                if (!string.IsNullOrEmpty(text)) return new Snapshot { Kind = SnapshotKind.Text, Text = text };
            }
            if (HasImageFormat()) return ReadImage();
            if (FeatNative.IsClipboardFormatAvailable(FeatNative.CfHdrop)) return new Snapshot { Kind = SnapshotKind.Files };
            return new Snapshot { Kind = SnapshotKind.Empty };
        }

        private static bool HasImageFormat()
        {
            if (FeatNative.IsClipboardFormatAvailable(FeatNative.CfDib) || FeatNative.IsClipboardFormatAvailable(FeatNative.CfDibV5) || FeatNative.IsClipboardFormatAvailable(FeatNative.CfBitmap)) return true;
            foreach (var name in PngFormatNames)
            {
                uint id = FeatNative.RegisterClipboardFormat(name);
                if (id != 0 && FeatNative.IsClipboardFormatAvailable(id)) return true;
            }
            return false;
        }

        private static Snapshot ReadImage()
        {
            IDataObject data;
            try
            {
                data = Clipboard.GetDataObject();
            }
            catch (ExternalException)
            {
                return new Snapshot { Kind = SnapshotKind.Busy };
            }
            if (data == null) return new Snapshot { Kind = SnapshotKind.Empty };
            byte[] encoded = null;
            Bitmap bitmap = null;
            try
            {
                foreach (var name in PngFormatNames)
                {
                    encoded = TryGetEncodedPng(data, name);
                    if (encoded != null) break;
                }
                if (encoded != null)
                {
                    bitmap = DecodeImage(encoded, out bool tooLarge);
                    if (bitmap == null && tooLarge) return new Snapshot { Kind = SnapshotKind.TooLarge };
                    if (bitmap == null || encoded.Length > ClipboardMsg.MaxImageBytes) encoded = null;
                }
                if (bitmap == null && data.GetDataPresent(DataFormats.Bitmap, true))
                {
                    var image = data.GetData(DataFormats.Bitmap, true) as Image;
                    if (image != null)
                    {
                        if ((long)image.Width * image.Height > MaxImagePixels)
                        {
                            image.Dispose();
                            return new Snapshot { Kind = SnapshotKind.TooLarge };
                        }
                        bitmap = image as Bitmap;
                        if (bitmap == null)
                        {
                            bitmap = new Bitmap(image);
                            image.Dispose();
                        }
                    }
                }
            }
            catch (ExternalException)
            {
                bitmap?.Dispose();
                return new Snapshot { Kind = SnapshotKind.Busy };
            }
            catch (OutOfMemoryException)
            {
                bitmap?.Dispose();
                return new Snapshot { Kind = SnapshotKind.TooLarge };
            }
            catch (Exception ex)
            {
                bitmap?.Dispose();
                Log.Warn("Không đọc được hình ảnh trong clipboard: " + ex.Message);
                return new Snapshot { Kind = SnapshotKind.Empty };
            }
            if (bitmap == null) return new Snapshot { Kind = SnapshotKind.Empty };
            if (bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                bitmap.Dispose();
                return new Snapshot { Kind = SnapshotKind.Empty };
            }
            if ((long)bitmap.Width * bitmap.Height > MaxImagePixels)
            {
                bitmap.Dispose();
                return new Snapshot { Kind = SnapshotKind.TooLarge };
            }
            return new Snapshot { Kind = SnapshotKind.Image, Image = bitmap, EncodedImage = encoded };
        }

        private static byte[] TryGetEncodedPng(IDataObject data, string format)
        {
            if (!data.GetDataPresent(format, false)) return null;
            object value = data.GetData(format, false);
            byte[] bytes = null;
            if (value is MemoryStream memory)
            {
                bytes = memory.ToArray();
            }
            else if (value is Stream stream)
            {
                using (var copy = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        copy.Write(buffer, 0, read);
                        if (copy.Length > ClipboardMsg.MaxImageBytes * 2L) return null;
                    }
                    bytes = copy.ToArray();
                }
            }
            else if (value is byte[] raw)
            {
                bytes = raw;
            }
            return bytes != null && IsPng(bytes) ? bytes : null;
        }

        private static bool IsPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < PngSignature.Length) return false;
            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i]) return false;
            }
            return true;
        }

        private static bool IsJpeg(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        }

        private static unsafe Bitmap DecodeImage(byte[] encoded, out bool tooLarge)
        {
            tooLarge = false;
            Bitmap result = null;
            try
            {
                using (var stream = new MemoryStream(encoded, false))
                using (var source = new Bitmap(stream))
                {
                    int w = source.Width;
                    int h = source.Height;
                    if (w <= 0 || h <= 0) return null;
                    if ((long)w * h > MaxImagePixels)
                    {
                        tooLarge = true;
                        return null;
                    }
                    result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    var rect = new Rectangle(0, 0, w, h);
                    var src = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        var dst = result.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            long rowBytes = (long)w * 4;
                            for (int y = 0; y < h; y++)
                            {
                                byte* s = (byte*)src.Scan0 + (long)y * src.Stride;
                                byte* d = (byte*)dst.Scan0 + (long)y * dst.Stride;
                                Buffer.MemoryCopy(s, d, rowBytes, rowBytes);
                            }
                        }
                        finally
                        {
                            result.UnlockBits(dst);
                        }
                    }
                    finally
                    {
                        source.UnlockBits(src);
                    }
                    var done = result;
                    result = null;
                    return done;
                }
            }
            catch (OutOfMemoryException)
            {
                tooLarge = true;
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Không giải mã được hình ảnh clipboard: " + ex.Message);
                return null;
            }
            finally
            {
                result?.Dispose();
            }
        }

        private static unsafe Bitmap CreateOpaqueCopy(Bitmap source, out ulong hash)
        {
            int w = source.Width;
            int h = source.Height;
            var copy = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            var rect = new Rectangle(0, 0, w, h);
            ulong value = Seed(ImageDomain, w, h);
            BitmapData src = null;
            try
            {
                src = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var dst = copy.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        uint* s = (uint*)((byte*)src.Scan0 + (long)y * src.Stride);
                        uint* d = (uint*)((byte*)dst.Scan0 + (long)y * dst.Stride);
                        for (int x = 0; x < w; x++)
                        {
                            uint rgb = Flatten(s[x]);
                            d[x] = 0xFF000000u | rgb;
                            value = Mix(value, rgb);
                        }
                    }
                }
                finally
                {
                    copy.UnlockBits(dst);
                }
            }
            catch
            {
                copy.Dispose();
                throw;
            }
            finally
            {
                if (src != null) source.UnlockBits(src);
            }
            hash = value;
            return copy;
        }

        private static unsafe ulong HashImage(Bitmap image)
        {
            int w = image.Width;
            int h = image.Height;
            ulong value = Seed(ImageDomain, w, h);
            var data = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    uint* row = (uint*)((byte*)data.Scan0 + (long)y * data.Stride);
                    for (int x = 0; x < w; x++) value = Mix(value, Flatten(row[x]));
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
            return value;
        }

        private static unsafe ulong HashText(string text)
        {
            ulong value = FnvOffset ^ TextDomain;
            fixed (char* p = text)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = p[i];
                    if (c == '\r') continue;
                    value = (value ^ c) * FnvPrime;
                }
            }
            return value;
        }

        private static ulong Seed(ulong domain, int width, int height)
        {
            ulong value = FnvOffset ^ domain;
            value = Mix(value, (uint)width);
            return Mix(value, (uint)height);
        }

        private static ulong Mix(ulong value, uint word)
        {
            value ^= word;
            value *= 0x9E3779B97F4A7C15UL;
            return value ^ (value >> 29);
        }

        private static uint Flatten(uint argb)
        {
            uint a = argb >> 24;
            if (a == 255) return argb & 0x00FFFFFFu;
            uint inverse = 255 - a;
            uint r = (((argb >> 16) & 0xFF) * a + 255 * inverse + 127) / 255;
            uint g = (((argb >> 8) & 0xFF) * a + 255 * inverse + 127) / 255;
            uint b = ((argb & 0xFF) * a + 255 * inverse + 127) / 255;
            return (r << 16) | (g << 8) | b;
        }

        private static string CutAtNull(string text)
        {
            int index = text.IndexOf('\0');
            return index < 0 ? text : text.Substring(0, index);
        }

        private static unsafe string ReadUnicodeText(IntPtr owner, int maxChars, bool truncate, out bool busy, out bool tooLarge)
        {
            busy = false;
            tooLarge = false;
            if (!FeatNative.OpenClipboard(owner))
            {
                busy = true;
                return null;
            }
            try
            {
                IntPtr handle = FeatNative.GetClipboardData(FeatNative.CfUnicodeText);
                if (handle == IntPtr.Zero) return null;
                IntPtr pointer = FeatNative.GlobalLock(handle);
                if (pointer == IntPtr.Zero) return null;
                try
                {
                    long capacity = (long)(FeatNative.GlobalSize(handle).ToUInt64() / 2);
                    char* chars = (char*)pointer;
                    long length = 0;
                    long scanLimit = Math.Min(capacity, (long)maxChars + 1);
                    while (length < scanLimit && chars[length] != '\0') length++;
                    if (length > maxChars)
                    {
                        if (!truncate)
                        {
                            tooLarge = true;
                            return null;
                        }
                        length = maxChars;
                    }
                    return new string(chars, 0, (int)length);
                }
                finally
                {
                    FeatNative.GlobalUnlock(handle);
                }
            }
            finally
            {
                FeatNative.CloseClipboard();
            }
        }

        private static ImageCodecInfo FindCodec(Guid format)
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.FormatID == format) return codec;
            }
            return null;
        }

        private enum SnapshotKind
        {
            Empty,
            Text,
            Image,
            Files,
            Busy,
            TooLarge
        }

        private sealed class Snapshot : IDisposable
        {
            public SnapshotKind Kind;
            public string Text;
            public Bitmap Image;
            public byte[] EncodedImage;

            public void Dispose()
            {
                Image?.Dispose();
                Image = null;
            }
        }

        private sealed class ListenerWindow : NativeWindow
        {
            private readonly ClipboardSync _owner;

            public ListenerWindow(ClipboardSync owner)
            {
                _owner = owner;
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case FeatNative.WmClipboardUpdate:
                        _owner.OnClipboardUpdate(m.HWnd);
                        m.Result = IntPtr.Zero;
                        return;
                    case FeatNative.WmTimer:
                        if (m.WParam == new IntPtr(DebounceTimerId))
                        {
                            _owner.OnDebounceElapsed(m.HWnd);
                            return;
                        }
                        if (m.WParam == new IntPtr(DeferredWorkTimerId))
                        {
                            _owner.OnDeferredWork(m.HWnd);
                            return;
                        }
                        break;
                    case WmWork:
                        _owner.DrainWork(m.HWnd);
                        return;
                    case WmShutdown:
                        _owner.OnShutdownMessage();
                        return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
