using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal enum MainInstanceAction
    {
        Activate,
        ReplaceFile,
        ReplaceForElevation,
        ExplainElevatedOther
    }

    internal static class MainInstanceSwitch
    {
        private const int ExitWaitMs = 8000;
        private const int KillWaitMs = 5000;

        public static bool Resolve()
        {
            RunningInstance running = SingleInstance.ReadRunning() ?? FindOlderInstance();
            string mine = SvcPaths.CurrentExe;
            switch (Decide(running, mine, SvcSecurity.IsElevatedAdministrator(), FilesDiffer))
            {
                case MainInstanceAction.ReplaceFile:
                    if (AskReplaceFile(running.Path, mine)) return TakeOver(running);
                    break;
                case MainInstanceAction.ReplaceForElevation:
                    if (AskReplaceForElevation()) return TakeOver(running);
                    break;
                case MainInstanceAction.ExplainElevatedOther:
                    MainMessageDialog.Notify(null, "RemoteDesk đang chạy một bản khác", "Đang chạy: " + Describe(running.Path) + "\nBạn vừa mở: " + Describe(mine) + "\n\nBản đang chạy có quyền quản trị nên không đóng được từ đây. Muốn dùng bản vừa mở, hãy bấm chuột phải vào biểu tượng RemoteDesk ở góc phải thanh tác vụ, chọn Thoát, rồi mở lại.", MainMessageKind.Info);
                    break;
            }
            SingleInstance.SignalExisting(running?.ProcessId ?? 0);
            return false;
        }

        internal static bool FilesDiffer(RunningInstance running, string mine)
        {
            if (!SvcPaths.SamePath(running.Path, mine)) return MainSettingsForm.InstalledCopyDiffers(mine, running.Path) != false;
            return running.FileTime != 0 && running.FileTime != SingleInstance.FileTimeOf(mine);
        }

        internal static MainInstanceAction Decide(RunningInstance running, string mine, bool elevated, Func<RunningInstance, string, bool> filesDiffer)
        {
            if (running == null || string.IsNullOrWhiteSpace(running.Path)) return MainInstanceAction.Activate;
            bool differs = filesDiffer(running, mine);
            if (differs) return running.Elevated && !elevated ? MainInstanceAction.ExplainElevatedOther : MainInstanceAction.ReplaceFile;
            return elevated && !running.Elevated && running.CanExitOnRequest ? MainInstanceAction.ReplaceForElevation : MainInstanceAction.Activate;
        }

        private static bool AskReplaceFile(string runningPath, string mine)
        {
            string text = "Đang chạy: " + Describe(runningPath) + "\nBạn vừa mở: " + Describe(mine) + "\n\nMuốn dùng bản vừa mở thì phải đóng bản đang chạy. Các kết nối đang mở trên bản đó sẽ bị ngắt.";
            return MainMessageDialog.Confirm(null, "RemoteDesk đang chạy một bản khác", text, MainMessageKind.Question, "Dùng bản vừa mở", FlatKind.Primary, true, "Giữ bản đang chạy");
        }

        private static bool AskReplaceForElevation()
        {
            return MainMessageDialog.Confirm(null, "Chạy lại với quyền quản trị?", "RemoteDesk đang chạy nhưng chưa có quyền quản trị. Chạy lại với quyền quản trị thì người điều khiển từ xa bấm được cả vào những cửa sổ chạy bằng quyền quản trị trên máy này. Các kết nối đang mở sẽ bị ngắt.", MainMessageKind.Question, "Chạy lại", FlatKind.Primary, true, "Giữ như hiện tại");
        }

        internal static string Describe(string path)
        {
            string built = "";
            try
            {
                if (File.Exists(path)) built = " (" + File.GetLastWriteTime(path).ToString("HH:mm dd/MM/yyyy") + ")";
            }
            catch
            {
            }
            return path + built;
        }

        private static bool TakeOver(RunningInstance running)
        {
            Log.Info("Thay bản RemoteDesk đang chạy: " + running.Path);
            bool asked = running.CanExitOnRequest && SingleInstance.SignalExit(running.ProcessId);
            int wait = asked ? ExitWaitMs : 0;
            while (!SingleInstance.TryAcquire(wait))
            {
                string text = asked
                    ? "Nếu bản đang chạy hỏi xác nhận thoát, hãy trả lời ở đó rồi bấm Thử lại. Nếu bản đó bị treo, hãy bấm Buộc đóng."
                    : "Bản đang chạy không đóng được từ đây. Hãy bấm chuột phải vào biểu tượng RemoteDesk ở góc phải thanh tác vụ, chọn Thoát, rồi bấm Thử lại. Hoặc bấm Buộc đóng.";
                var buttons = new[]
                {
                    new MainMessageButton(MainMessageDialog.CancelText, DialogResult.Cancel),
                    new MainMessageButton("Buộc đóng", DialogResult.Abort, FlatKind.Danger),
                    new MainMessageButton("Thử lại", DialogResult.Retry, FlatKind.Primary)
                };
                switch (MainMessageDialog.Show(null, "Bản đang chạy chưa đóng", text, MainMessageKind.Warning, buttons, 2, 0))
                {
                    case DialogResult.Retry:
                        if (asked) SingleInstance.SignalExit(running.ProcessId);
                        wait = asked ? ExitWaitMs : 1000;
                        break;
                    case DialogResult.Abort:
                        Kill(running);
                        wait = KillWaitMs;
                        break;
                    default:
                        SingleInstance.SignalExisting(running.ProcessId);
                        return false;
                }
            }
            return true;
        }

        private static void Kill(RunningInstance running)
        {
            try
            {
                using (var process = Process.GetProcessById(running.ProcessId))
                {
                    if (!SvcPaths.SamePath(ImagePath(process), running.Path)) return;
                    Log.Warn("Buộc đóng bản RemoteDesk đang chạy (PID " + running.ProcessId + ")");
                    process.Kill();
                    process.WaitForExit(KillWaitMs);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (Exception ex)
            {
                Log.Warn("Không buộc đóng được bản đang chạy: " + ex.Message);
            }
        }

        private static RunningInstance FindOlderInstance()
        {
            RunningInstance found = null;
            try
            {
                using (var self = Process.GetCurrentProcess())
                {
                    foreach (var process in Process.GetProcessesByName(self.ProcessName))
                    {
                        using (process)
                        {
                            if (process.Id == self.Id || process.SessionId != self.SessionId) continue;
                            string path = ImagePath(process);
                            if (path == null || SvcPaths.SamePath(path, SvcPaths.InstalledExe)) continue;
                            if (found != null) return null;
                            found = new RunningInstance { ProcessId = process.Id, Path = path };
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không tìm được bản RemoteDesk đang chạy: " + ex.Message);
            }
            return found;
        }

        private static string ImagePath(Process process)
        {
            try { return process.MainModule.FileName; }
            catch { return null; }
        }
    }
}
