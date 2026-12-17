using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace RemoteDesk
{
    public static class Log
    {
        public const string RestoreFailedText = "Không khôi phục được quyền của người dùng sau khi ghi nhật ký";

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImpersonateAnonymousToken(IntPtr thread);

        private static readonly object Lock = new object();
        private static string _dir;
        private static string _prefix = "app";
        private static bool _cleaned;

        public static string Directory => _dir;

        public static void Init(string dir, string prefix = "app")
        {
            lock (Lock)
            {
                _dir = dir;
                _prefix = string.IsNullOrEmpty(prefix) ? "app" : prefix;
                try { System.IO.Directory.CreateDirectory(dir); } catch { }
            }
        }

        public static string DefaultUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteDesk", "logs");
        public static string DefaultMachineDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RemoteDesk", "logs");

        public static void Info(string message) => Write("INFO", message, null);
        public static void Warn(string message) => Write("WARN", message, null);
        public static void Error(string message, Exception ex = null) => Write("ERROR", message, ex);

        private const long MaxFileBytes = 5L * 1024 * 1024;
        private const int RotatedFiles = 3;
        private const int MaxMessageChars = 16000;
        private static int _writesSinceSizeCheck;
        private static string _lastFile;

        private static void RotateIfNeeded(string file)
        {
            if (file != _lastFile) _lastFile = file;
            else if (++_writesSinceSizeCheck < 50) return;
            _writesSinceSizeCheck = 0;
            var info = new FileInfo(file);
            if (!info.Exists || info.Length < MaxFileBytes) return;
            string stem = Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file));
            try { File.Delete(stem + "." + RotatedFiles + ".log"); } catch { }
            for (int i = RotatedFiles - 1; i >= 1; i--)
            {
                try { if (File.Exists(stem + "." + i + ".log")) File.Move(stem + "." + i + ".log", stem + "." + (i + 1) + ".log"); } catch { }
            }
            try { File.Move(file, stem + ".1.log"); } catch { }
        }

        private static void Write(string level, string message, Exception ex)
        {
            Exception restoreFailure = null;
            try
            {
                string dir = _dir ?? DefaultUserDir;
                if (message != null && message.Length > MaxMessageChars)
                {
                    int cut = MaxMessageChars;
                    if (char.IsHighSurrogate(message[cut - 1])) cut--;
                    message = message.Substring(0, cut) + "…";
                }
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(level).Append("] [T")
                  .Append(Thread.CurrentThread.ManagedThreadId).Append("] ");
                foreach (char c in message ?? "") sb.Append(char.IsControl(c) ? ' ' : c);
                if (ex != null) sb.Append(" | ").Append(ex);
                sb.Append("\r\n");
                lock (Lock)
                {
                    IDisposable reverted = RevertImpersonation();
                    try
                    {
                        System.IO.Directory.CreateDirectory(dir);
                        string file = Path.Combine(dir, _prefix + "-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                        try { RotateIfNeeded(file); } catch { }
                        File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
                        if (!_cleaned)
                        {
                            _cleaned = true;
                            foreach (var f in System.IO.Directory.GetFiles(dir, "*.log"))
                            {
                                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-10)) File.Delete(f); } catch { }
                            }
                        }
                    }
                    finally
                    {
                        restoreFailure = RestoreImpersonation(reverted);
                    }
                }
            }
            catch
            {
            }
            if (restoreFailure != null) throw new SecurityException(RestoreFailedText, restoreFailure);
        }

        private static IDisposable RevertImpersonation()
        {
            try
            {
                using (var impersonated = WindowsIdentity.GetCurrent(true))
                {
                    if (impersonated == null) return null;
                }
                return WindowsIdentity.Impersonate(IntPtr.Zero);
            }
            catch
            {
                return null;
            }
        }

        private static Exception RestoreImpersonation(IDisposable reverted)
        {
            if (reverted == null) return null;
            try
            {
                reverted.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                try { ImpersonateAnonymousToken(GetCurrentThread()); }
                catch { }
                return ex;
            }
        }
    }
}
