using System;

namespace RemoteDesk
{
    internal sealed class MainRelayHost : IDisposable
    {
        private readonly MainSerialQueue _queue = new MainSerialQueue("máy chủ trung gian");
        private readonly object _gate = new object();
        private RelayServer _server;
        private string _error;
        private bool _starting;
        private bool _disposed;
        private int _requestedPort;
        private bool _requested;

        public bool IsRunning
        {
            get
            {
                var server = CurrentServer;
                if (server == null) return false;
                try { return server.Running; }
                catch { return false; }
            }
        }

        private RelayServer CurrentServer
        {
            get
            {
                lock (_gate) return _server;
            }
        }

        public void Apply(bool run, int port)
        {
            lock (_gate)
            {
                if (_disposed) return;
                _requested = run;
                _requestedPort = port;
                if (run) _starting = true;
            }
            _queue.Post(() => ApplyCore(run, port));
        }

        private void ApplyCore(bool run, int port)
        {
            RelayServer current;
            lock (_gate)
            {
                if (_disposed) return;
                if (_requested != run || _requestedPort != port) return;
                current = _server;
            }
            if (current != null)
            {
                bool keep = false;
                try { keep = run && current.Port == port && current.Running; }
                catch { }
                if (keep)
                {
                    lock (_gate) _starting = false;
                    return;
                }
                lock (_gate) _server = null;
                StopServer(current);
            }
            if (!run)
            {
                lock (_gate)
                {
                    _starting = false;
                    _error = null;
                }
                return;
            }
            RelayServer server = null;
            string error = null;
            try
            {
                server = new RelayServer(port);
                server.LogMessage += message => Log.Info("Máy chủ trung gian: " + message);
                server.Start();
                if (!server.Running) error = string.IsNullOrWhiteSpace(server.LastError) ? "Không mở được cổng " + port : server.LastError;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Không chạy được máy chủ trung gian trên cổng " + port, ex);
            }
            bool discard;
            lock (_gate)
            {
                discard = _disposed || !_requested || _requestedPort != port;
                if (!discard) _server = server;
                _error = error;
                _starting = false;
            }
            if (discard && server != null) StopServer(server);
            else if (error == null) Log.Info("Máy chủ trung gian đang chạy trên cổng " + port);
        }

        private static void StopServer(RelayServer server)
        {
            try { server.Dispose(); }
            catch (Exception ex) { Log.Warn("Không dừng được máy chủ trung gian: " + ex.Message); }
        }

        public string Describe()
        {
            RelayServer server;
            string error;
            bool starting;
            bool requested;
            lock (_gate)
            {
                server = _server;
                error = _error;
                starting = _starting;
                requested = _requested;
            }
            if (starting) return "Đang khởi động máy chủ trung gian...";
            if (!requested) return "Đang tắt.";
            if (server == null) return "Không chạy được: " + (string.IsNullOrWhiteSpace(error) ? "lỗi không xác định" : error);
            try
            {
                if (!server.Running)
                {
                    string last = server.LastError;
                    return "Không chạy được: " + (string.IsNullOrWhiteSpace(last) ? (string.IsNullOrWhiteSpace(error) ? "lỗi không xác định" : error) : last);
                }
                return "Đang chạy trên cổng " + server.Port + " · " + server.OnlineHosts + " máy trực tuyến · " + server.ActivePairs + " phiên chuyển tiếp";
            }
            catch (Exception ex)
            {
                return "Không đọc được trạng thái: " + ex.Message;
            }
        }

        public void Dispose()
        {
            RelayServer server;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                server = _server;
                _server = null;
            }
            _queue.Dispose();
            if (server != null) StopServer(server);
        }
    }
}
