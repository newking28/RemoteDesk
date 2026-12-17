using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RemoteDesk
{
    public sealed class AddressBookEntry
    {
        public string Name = "";
        public string Target = "";
        public string PasswordProtected = "";
        public string Notes = "";
        public long LastUsedUtcTicks;
    }

    public sealed class RecentEntry
    {
        public string Target = "";
        public string Name = "";
        public long TimeUtcTicks;
    }

    public sealed class CustomShortcut
    {
        public string Label = "";
        public ushort[] Keys = new ushort[0];
    }

    public sealed class AppConfig
    {
        public string Id = "";
        public string RelaySecret = "";
        public string DisplayName = "";
        public string RelayServer = "";
        public string RelayDefaultApplied = "";
        public string MachineKey = "";
        public bool DirectEnabled = true;
        public int DirectPort = 21801;
        public bool LanDiscoverable = true;
        public bool UseFixedPassword;
        public string FixedPasswordProtected = "";
        public bool RequireConfirmation;
        public bool AllowControl = true;
        public bool AllowClipboard = true;
        public bool AllowFileTransfer = true;
        public bool AllowTools = true;
        public bool RegeneratePasswordAfterSession;
        public int PasswordLength = 6;
        public bool StartWithWindows;
        public bool StartMinimized;
        public bool MinimizeToTray = true;
        public int DefaultQuality;
        public int DefaultFps = 30;
        public int DefaultScalePercent = 100;
        public int TouchMode;
        public bool AutoClipboardSync = true;
        public bool CaptureSystemKeys = true;
        public bool ShowRemoteCursor = true;
        public bool PreferDxgi = true;
        public bool KeyboardPanelVisible;
        public string DownloadFolder = "";
        public bool RunRelayServer;
        public int RelayServerPort = 21800;
        public string LastTarget = "";
        public List<AddressBookEntry> AddressBook = new List<AddressBookEntry>();
        public List<RecentEntry> Recent = new List<RecentEntry>();
        public List<CustomShortcut> CustomShortcuts = new List<CustomShortcut>();

        public bool MachineScope;
        public string SourcePath;

        public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteDesk");
        public static string DefaultPath => Path.Combine(DefaultDir, "config.ini");

        private static readonly object FileLock = new object();

        public const string BuiltInRelayKey = "RemoteDesk.DefaultRelay";

        private static readonly Lazy<string> BuiltInRelay = new Lazy<string>(ReadBuiltInRelay);

        private static readonly char[] RelayAddressEnd = { '/', '?', '#' };

        public static string BuiltInRelayServer => BuiltInRelay.Value;

        private static string ReadBuiltInRelay()
        {
            try
            {
                foreach (var attribute in typeof(AppConfig).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
                {
                    var metadata = (System.Reflection.AssemblyMetadataAttribute)attribute;
                    if (!string.Equals(metadata.Key, BuiltInRelayKey, StringComparison.Ordinal)) continue;
                    return BuiltInRelayFrom(metadata.Value);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được máy chủ trung gian gắn sẵn: " + ex.Message);
            }
            return "";
        }

        internal static string BuiltInRelayFrom(string raw)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return "";
            string value = NormalizeRelay(text);
            if (IsPlausibleRelay(value)) return value;
            Log.Warn("Bỏ qua máy chủ trung gian gắn sẵn không hợp lệ: " + text);
            return "";
        }

        public static string NormalizeRelay(string value)
        {
            string text = (value ?? "").Trim();
            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 0 && IsSchemeName(text, scheme)) text = text.Substring(scheme + 3);
            int end = text.IndexOfAny(RelayAddressEnd);
            return end >= 0 ? text.Substring(0, end) : text;
        }

        private static bool IsSchemeName(string text, int length)
        {
            if (!IsAsciiLetter(text[0])) return false;
            for (int i = 1; i < length; i++)
            {
                char c = text[i];
                if (!IsAsciiLetter(c) && !IsAsciiDigit(c) && c != '+' && c != '-' && c != '.') return false;
            }
            return true;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

        public static bool IsPlausibleRelay(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 255) return false;
            foreach (char c in value)
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '/' || c == '\\' || c == '@' || c == '?' || c == '#') return false;
            string host = value;
            string port = null;
            if (value[0] == '[')
            {
                int close = value.IndexOf(']');
                if (close < 0) return false;
                host = value.Substring(1, close - 1);
                if (host.IndexOf(':') < 0) return false;
                if (close + 1 < value.Length)
                {
                    if (value[close + 1] != ':') return false;
                    port = value.Substring(close + 2);
                }
            }
            else
            {
                int colon = value.IndexOf(':');
                if (colon >= 0 && colon == value.LastIndexOf(':'))
                {
                    host = value.Substring(0, colon);
                    port = value.Substring(colon + 1);
                }
            }
            if (host.Length == 0 || host.IndexOf('[') >= 0 || host.IndexOf(']') >= 0 || !IsRelayHost(host)) return false;
            if (port == null) return true;
            if (port.Length == 0 || port.Length > 5) return false;
            foreach (char c in port)
                if (!IsAsciiDigit(c)) return false;
            int number = int.Parse(port, NumberStyles.None, CultureInfo.InvariantCulture);
            return number >= 1 && number <= 65535;
        }

        private static bool IsRelayHost(string host)
        {
            if (host.Length > 253) return false;
            if (host.IndexOf(':') >= 0)
                return System.Net.IPAddress.TryParse(host, out System.Net.IPAddress address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
            bool numeric = true;
            foreach (char c in host)
            {
                if (!char.IsDigit(c) && c != '.')
                {
                    numeric = false;
                    break;
                }
            }
            if (!numeric) return Uri.CheckHostName(host) == UriHostNameType.Dns;
            string[] parts = host.Split('.');
            if (parts.Length != 4) return false;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 3 || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int octet) || octet > 255) return false;
            }
            return true;
        }

        public static AppConfig Load() => Load(DefaultPath, false);

        public static AppConfig Load(string path, bool machineScope)
        {
            var c = new AppConfig { MachineScope = machineScope, SourcePath = path };
            try
            {
                lock (FileLock)
                {
                    if (File.Exists(path)) c.Parse(File.ReadAllLines(path, Encoding.UTF8));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Không đọc được cấu hình " + path, ex);
            }
            bool changed = c.Normalize();
            if (changed)
            {
                try { c.Save(); } catch (Exception ex) { Log.Error("Không lưu được cấu hình", ex); }
            }
            return c;
        }

        private bool Normalize()
        {
            bool changed = ApplyMachineIdentity(MachineIdentity.Current);
            if (string.IsNullOrEmpty(Id) || IdGen.NormalizeId(Id) == null)
            {
                Id = IdGen.MachineId();
                changed = true;
            }
            if (string.IsNullOrEmpty(RelaySecret) || RelaySecret.Length < 16)
            {
                RelaySecret = IdGen.RandomHex(16);
                changed = true;
            }
            if (ApplyBuiltInRelay(BuiltInRelayServer)) changed = true;
            if (string.IsNullOrWhiteSpace(DisplayName)) DisplayName = Environment.MachineName;
            if (string.IsNullOrWhiteSpace(DownloadFolder))
                DownloadFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (DirectPort <= 0 || DirectPort > 65535) DirectPort = 21801;
            if (RelayServerPort <= 0 || RelayServerPort > 65535) RelayServerPort = 21800;
            if (DefaultFps < 1 || DefaultFps > 60) DefaultFps = 30;
            if (DefaultScalePercent < 25 || DefaultScalePercent > 100) DefaultScalePercent = 100;
            if (DefaultQuality < 0 || DefaultQuality > 4) DefaultQuality = 0;
            if (TouchMode < 0 || TouchMode > 2) TouchMode = 0;
            if (PasswordLength < 4 || PasswordLength > 32) PasswordLength = 6;
            if (AddressBook == null) AddressBook = new List<AddressBookEntry>();
            if (Recent == null) Recent = new List<RecentEntry>();
            if (CustomShortcuts == null) CustomShortcuts = new List<CustomShortcut>();
            return changed;
        }

        public bool ApplyBuiltInRelay(string builtIn)
        {
            builtIn = (builtIn ?? "").Trim();
            if (builtIn.Length == 0) return false;
            string applied = (RelayDefaultApplied ?? "").Trim();
            if (string.Equals(applied, builtIn, StringComparison.OrdinalIgnoreCase)) return false;
            string current = (RelayServer ?? "").Trim();
            if (current.Length == 0 || (applied.Length > 0 && string.Equals(current, applied, StringComparison.OrdinalIgnoreCase))) RelayServer = builtIn;
            RelayDefaultApplied = builtIn;
            return true;
        }

        internal bool ApplyMachineIdentity(MachineIdentity current)
        {
            if (current == null || current.IsEmpty) return false;
            MachineIdentity stored = MachineIdentity.Parse(MachineKey);
            string oldId = IdGen.NormalizeId(Id);
            bool copied = oldId != null && !stored.IsEmpty && current.IsOtherMachineThan(stored);
            if (copied)
            {
                string newId = IdGen.MachineId(current);
                while (newId == oldId) newId = IdGen.RandomId();
                Id = newId;
                RelaySecret = IdGen.RandomHex(16);
                Log.Warn("Cấu hình này được sao chép từ một máy khác (máy ghost hoặc nhân bản). Đã đổi ID từ " + oldId + " thành " + newId + " để không trùng với máy gốc");
            }
            string key = (copied ? current : current.MergedWith(stored)).ToString();
            if (key == MachineKey) return copied;
            MachineKey = key;
            return true;
        }

        public void Save()
        {
            string path = SourcePath ?? DefaultPath;
            var sb = new StringBuilder();
            void W(string k, string v) => sb.Append(k).Append('=').Append(Escape(v ?? "")).Append("\r\n");
            void B(string k, bool v) => W(k, v ? "1" : "0");
            void I(string k, int v) => W(k, v.ToString(CultureInfo.InvariantCulture));
            W("id", Id);
            W("relaySecret", RelaySecret);
            W("displayName", DisplayName);
            W("relayServer", RelayServer);
            W("relayDefault", RelayDefaultApplied);
            W("machine", MachineKey);
            B("directEnabled", DirectEnabled);
            I("directPort", DirectPort);
            B("lanDiscoverable", LanDiscoverable);
            B("useFixedPassword", UseFixedPassword);
            W("fixedPassword", FixedPasswordProtected);
            B("requireConfirmation", RequireConfirmation);
            B("allowControl", AllowControl);
            B("allowClipboard", AllowClipboard);
            B("allowFileTransfer", AllowFileTransfer);
            B("allowTools", AllowTools);
            B("regenAfterSession", RegeneratePasswordAfterSession);
            I("passwordLength", PasswordLength);
            B("startWithWindows", StartWithWindows);
            B("startMinimized", StartMinimized);
            B("minimizeToTray", MinimizeToTray);
            I("defaultQuality", DefaultQuality);
            I("defaultFps", DefaultFps);
            I("defaultScale", DefaultScalePercent);
            I("touchMode", TouchMode);
            B("autoClipboard", AutoClipboardSync);
            B("captureSystemKeys", CaptureSystemKeys);
            B("showRemoteCursor", ShowRemoteCursor);
            B("preferDxgi", PreferDxgi);
            B("keyboardPanelVisible", KeyboardPanelVisible);
            W("downloadFolder", DownloadFolder);
            B("runRelayServer", RunRelayServer);
            I("relayServerPort", RelayServerPort);
            W("lastTarget", LastTarget);
            foreach (var e in AddressBook)
                W("ab", string.Join("|", B64(e.Name), B64(e.Target), B64(e.PasswordProtected), B64(e.Notes), e.LastUsedUtcTicks.ToString(CultureInfo.InvariantCulture)));
            foreach (var e in Recent)
                W("recent", string.Join("|", B64(e.Target), B64(e.Name), e.TimeUtcTicks.ToString(CultureInfo.InvariantCulture)));
            foreach (var s in CustomShortcuts)
                W("shortcut", B64(s.Label) + "|" + string.Join(",", (s.Keys ?? new ushort[0]).Select(k => k.ToString(CultureInfo.InvariantCulture))));
            lock (FileLock)
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch
                    {
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
        }

        private void Parse(string[] lines)
        {
            foreach (var raw in lines)
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim();
                string v = Unescape(raw.Substring(eq + 1));
                try { Apply(k, v); } catch { }
            }
        }

        private static bool PB(string v) => v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        private static int PI(string v, int def) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : def;
        private static long PL(string v) => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r) ? r : 0;

        private void Apply(string k, string v)
        {
            switch (k)
            {
                case "id": Id = v; break;
                case "relaySecret": RelaySecret = v; break;
                case "displayName": DisplayName = v; break;
                case "relayServer": RelayServer = v; break;
                case "relayDefault": RelayDefaultApplied = v; break;
                case "machine": MachineKey = v; break;
                case "directEnabled": DirectEnabled = PB(v); break;
                case "directPort": DirectPort = PI(v, 21801); break;
                case "lanDiscoverable": LanDiscoverable = PB(v); break;
                case "useFixedPassword": UseFixedPassword = PB(v); break;
                case "fixedPassword": FixedPasswordProtected = v; break;
                case "requireConfirmation": RequireConfirmation = PB(v); break;
                case "allowControl": AllowControl = PB(v); break;
                case "allowClipboard": AllowClipboard = PB(v); break;
                case "allowFileTransfer": AllowFileTransfer = PB(v); break;
                case "allowTools": AllowTools = PB(v); break;
                case "regenAfterSession": RegeneratePasswordAfterSession = PB(v); break;
                case "passwordLength": PasswordLength = PI(v, 6); break;
                case "startWithWindows": StartWithWindows = PB(v); break;
                case "startMinimized": StartMinimized = PB(v); break;
                case "minimizeToTray": MinimizeToTray = PB(v); break;
                case "defaultQuality": DefaultQuality = PI(v, 0); break;
                case "defaultFps": DefaultFps = PI(v, 30); break;
                case "defaultScale": DefaultScalePercent = PI(v, 100); break;
                case "touchMode": TouchMode = PI(v, 0); break;
                case "autoClipboard": AutoClipboardSync = PB(v); break;
                case "captureSystemKeys": CaptureSystemKeys = PB(v); break;
                case "showRemoteCursor": ShowRemoteCursor = PB(v); break;
                case "preferDxgi": PreferDxgi = PB(v); break;
                case "keyboardPanelVisible": KeyboardPanelVisible = PB(v); break;
                case "downloadFolder": DownloadFolder = v; break;
                case "runRelayServer": RunRelayServer = PB(v); break;
                case "relayServerPort": RelayServerPort = PI(v, 21800); break;
                case "lastTarget": LastTarget = v; break;
                case "ab":
                    {
                        var p = v.Split('|');
                        if (p.Length >= 5)
                            AddressBook.Add(new AddressBookEntry { Name = UnB64(p[0]), Target = UnB64(p[1]), PasswordProtected = UnB64(p[2]), Notes = UnB64(p[3]), LastUsedUtcTicks = PL(p[4]) });
                        break;
                    }
                case "recent":
                    {
                        var p = v.Split('|');
                        if (p.Length >= 3)
                            Recent.Add(new RecentEntry { Target = UnB64(p[0]), Name = UnB64(p[1]), TimeUtcTicks = PL(p[2]) });
                        break;
                    }
                case "shortcut":
                    {
                        int bar = v.IndexOf('|');
                        if (bar > 0)
                        {
                            var keys = v.Substring(bar + 1).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(s => (ushort)PI(s, 0)).Where(x => x != 0).ToArray();
                            if (keys.Length > 0) CustomShortcuts.Add(new CustomShortcut { Label = UnB64(v.Substring(0, bar)), Keys = keys });
                        }
                        break;
                    }
            }
        }

        private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));

        private static string UnB64(string s)
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
            catch { return ""; }
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public string GetFixedPassword() => Dpapi.Unprotect(FixedPasswordProtected, MachineScope) ?? "";

        public void SetFixedPassword(string password)
        {
            FixedPasswordProtected = string.IsNullOrEmpty(password) ? "" : Dpapi.Protect(password, MachineScope);
        }

        public static string ProtectSecret(string plain) => string.IsNullOrEmpty(plain) ? "" : Dpapi.Protect(plain, false);
        public static string UnprotectSecret(string data) => Dpapi.Unprotect(data, false) ?? "";

        public HostSettings ToHostSettings()
        {
            return new HostSettings
            {
                Id = Id,
                RelaySecret = RelaySecret,
                DisplayName = DisplayName,
                RelayServer = RelayServer ?? "",
                DirectEnabled = DirectEnabled,
                DirectPort = DirectPort,
                LanDiscoverable = LanDiscoverable,
                UseFixedPassword = UseFixedPassword && !string.IsNullOrEmpty(FixedPasswordProtected),
                FixedPassword = GetFixedPassword(),
                RequireConfirmation = RequireConfirmation,
                AllowControl = AllowControl,
                AllowClipboard = AllowClipboard,
                AllowFileTransfer = AllowFileTransfer,
                AllowTools = AllowTools,
                RegeneratePasswordAfterSession = RegeneratePasswordAfterSession,
                PasswordLength = PasswordLength,
                PreferDxgi = PreferDxgi,
                AgentMode = false
            };
        }

        public void ApplyHostSettings(HostSettings s)
        {
            if (s == null) return;
            if (!string.IsNullOrEmpty(s.Id)) Id = s.Id;
            if (!string.IsNullOrEmpty(s.RelaySecret)) RelaySecret = s.RelaySecret;
            DisplayName = s.DisplayName;
            RelayServer = s.RelayServer ?? "";
            DirectEnabled = s.DirectEnabled;
            DirectPort = s.DirectPort;
            LanDiscoverable = s.LanDiscoverable;
            UseFixedPassword = s.UseFixedPassword;
            SetFixedPassword(s.FixedPassword);
            RequireConfirmation = s.RequireConfirmation;
            AllowControl = s.AllowControl;
            AllowClipboard = s.AllowClipboard;
            AllowFileTransfer = s.AllowFileTransfer;
            AllowTools = s.AllowTools;
            RegeneratePasswordAfterSession = s.RegeneratePasswordAfterSession;
            PasswordLength = s.PasswordLength;
            PreferDxgi = s.PreferDxgi;
        }

        public void AddRecent(string target, string name)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            string key = IdGen.NormalizeId(target) ?? target.Trim();
            Recent.RemoveAll(r => (IdGen.NormalizeId(r.Target) ?? r.Target.Trim()) == key);
            Recent.Insert(0, new RecentEntry { Target = key, Name = name ?? "", TimeUtcTicks = DateTime.UtcNow.Ticks });
            if (Recent.Count > 30) Recent.RemoveRange(30, Recent.Count - 30);
            LastTarget = key;
        }
    }
}
