using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace RemoteDesk
{
    public static class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetDllDirectoryW")]
        private static extern bool SetDllDirectory(string path);

        private const uint LoadLibrarySearchApplicationDir = 0x00000200;
        private const uint LoadLibrarySearchSystem32 = 0x00000800;

        private static void HardenDllSearch(string mode)
        {
            try { SetDllDirectory(""); } catch { }
            uint flags;
            switch (mode)
            {
                case "--install-service":
                case "--uninstall-service":
                case "--add-firewall":
                    flags = LoadLibrarySearchSystem32;
                    break;
                case "--service":
                case "--agent":
                    flags = LoadLibrarySearchSystem32 | LoadLibrarySearchApplicationDir;
                    break;
                default:
                    return;
            }
            try { SetDefaultDllDirectories(flags); } catch { }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            HardenDllSearch(args.Length > 0 ? args[0].ToLowerInvariant() : "");
            Dpi.Enable();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Lỗi không xử lý được", e.ExceptionObject as Exception);
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            try
            {
                switch (mode)
                {
                    case "--relay":
                        Log.Init(Log.DefaultUserDir, "relay");
                        return RelayServer.RunConsole(args);
                    case "--service":
                        Log.Init(Log.DefaultMachineDir, "service");
                        ServiceHost.RunService();
                        return 0;
                    case "--agent":
                        Log.Init(Log.DefaultMachineDir, "agent");
                        return AgentHost.Run(args);
                    case "--install-service":
                        Log.Init(Log.DefaultMachineDir, "install");
                        return ServiceInstallerTool.Install(args);
                    case "--uninstall-service":
                        Log.Init(Log.DefaultMachineDir, "install");
                        return ServiceInstallerTool.Uninstall(args);
                    case "--add-firewall":
                        Log.Init(Log.DefaultUserDir, "app");
                        return FirewallHelper.AddRules() ? 0 : 1;
                    case "--selftest":
                        Log.Init(Log.DefaultUserDir, "selftest");
                        return SelfTest.Run(args);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Lỗi chế độ " + mode, ex);
                return 2;
            }
            return RunGui(args);
        }

        private static int RunGui(string[] args)
        {
            Log.Init(Log.DefaultUserDir, "app");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Error("Lỗi giao diện", e.Exception);
            bool minimizedByArgument = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
            if (!SingleInstance.TryAcquire() && (minimizedByArgument || !MainInstanceSwitch.Resolve())) return 0;
            var marshal = new Control();
            marshal.CreateControl();
            Ui.Init(marshal);
            var config = AppConfig.Load();
            IHostController host = null;
            try { host = AgentHostClient.TryConnect(600); }
            catch (Exception ex) { Log.Warn("Không kết nối được dịch vụ: " + ex.Message); }
            if (host == null)
            {
                var engine = new HostEngine(config.ToHostSettings());
                engine.Start();
                host = engine;
            }
            bool minimized = minimizedByArgument || config.StartMinimized;
            Log.Info("Khởi động RemoteDesk " + ProtocolInfo.AppVersion + " ID " + host.Id + (host.IsAgent ? " (dịch vụ)" : ""));
            using (var form = new MainForm(config, host, minimized))
            {
                Application.Run(form);
            }
            try { host.Dispose(); } catch { }
            return 0;
        }
    }

    public static class SelfTest
    {
        public static int Run(string[] args)
        {
            string suite = args.Length > 1 ? args[1].ToLowerInvariant() : "all";
            string outPath = args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "RemoteDesk-selftest.txt");
            var sb = new StringBuilder();
            bool ok = true;
            void RunOne(string name, Func<string> test)
            {
                sb.AppendLine("== " + name);
                try
                {
                    string r = test() ?? "";
                    sb.AppendLine(r);
                    if (r.Contains("FAIL")) ok = false;
                }
                catch (Exception ex)
                {
                    ok = false;
                    sb.AppendLine("FAIL exception: " + ex);
                }
            }
            if (suite == "all" || suite == "net") RunOne("net", NetSelfTest.Run);
            if (suite == "all" || suite == "codec") RunOne("codec", CodecSelfTest.Run);
            if (suite == "all" || suite == "integration") RunOne("integration", IntegrationTest.Run);
            if (suite == "relay") RunOne("relay", () => NetSelfTest.RunAgainstRelay(args.Length > 3 ? args[3] : "127.0.0.1:21800"));
            sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            return ok ? 0 : 1;
        }
    }
}
