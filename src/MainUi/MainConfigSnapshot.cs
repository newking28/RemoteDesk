using System;
using System.Collections.Generic;

namespace RemoteDesk
{
    internal sealed class MainConfigSnapshot
    {
        public string Id = "";
        public string DisplayName = "";
        public bool StartWithWindows;
        public bool StartMinimized;
        public bool MinimizeToTray;
        public string DownloadFolder = "";
        public bool UseFixedPassword;
        public string FixedPasswordProtected = "";
        public int PasswordLength = 6;
        public bool RegeneratePasswordAfterSession;
        public bool RequireConfirmation;
        public bool AllowControl;
        public bool AllowClipboard;
        public bool AllowFileTransfer;
        public bool AllowTools;
        public string RelayServer = "";
        public bool DirectEnabled;
        public int DirectPort;
        public bool LanDiscoverable;
        public bool RunRelayServer;
        public int RelayServerPort;
        public int DefaultQuality;
        public int DefaultFps;
        public int DefaultScalePercent;
        public int TouchMode;
        public bool AutoClipboardSync;
        public bool CaptureSystemKeys;
        public bool ShowRemoteCursor;
        public bool PreferDxgi;
        public List<CustomShortcut> CustomShortcuts = new List<CustomShortcut>();

        public static MainConfigSnapshot Capture(AppConfig config, bool startWithWindows)
        {
            var s = new MainConfigSnapshot();
            if (config == null) return s;
            s.Id = config.Id ?? "";
            s.DisplayName = config.DisplayName ?? "";
            s.StartWithWindows = startWithWindows;
            s.StartMinimized = config.StartMinimized;
            s.MinimizeToTray = config.MinimizeToTray;
            s.DownloadFolder = config.DownloadFolder ?? "";
            s.UseFixedPassword = config.UseFixedPassword;
            s.FixedPasswordProtected = config.FixedPasswordProtected ?? "";
            s.PasswordLength = config.PasswordLength;
            s.RegeneratePasswordAfterSession = config.RegeneratePasswordAfterSession;
            s.RequireConfirmation = config.RequireConfirmation;
            s.AllowControl = config.AllowControl;
            s.AllowClipboard = config.AllowClipboard;
            s.AllowFileTransfer = config.AllowFileTransfer;
            s.AllowTools = config.AllowTools;
            s.RelayServer = config.RelayServer ?? "";
            s.DirectEnabled = config.DirectEnabled;
            s.DirectPort = config.DirectPort;
            s.LanDiscoverable = config.LanDiscoverable;
            s.RunRelayServer = config.RunRelayServer;
            s.RelayServerPort = config.RelayServerPort;
            s.DefaultQuality = config.DefaultQuality;
            s.DefaultFps = config.DefaultFps;
            s.DefaultScalePercent = config.DefaultScalePercent;
            s.TouchMode = config.TouchMode;
            s.AutoClipboardSync = config.AutoClipboardSync;
            s.CaptureSystemKeys = config.CaptureSystemKeys;
            s.ShowRemoteCursor = config.ShowRemoteCursor;
            s.PreferDxgi = config.PreferDxgi;
            s.CustomShortcuts = CopyShortcuts(config.CustomShortcuts);
            return s;
        }

        public MainConfigSnapshot Clone()
        {
            var copy = (MainConfigSnapshot)MemberwiseClone();
            copy.CustomShortcuts = CopyShortcuts(CustomShortcuts);
            return copy;
        }

        public void WriteTo(AppConfig config)
        {
            if (config == null) return;
            string id = IdGen.NormalizeId(Id);
            if (id != null) config.Id = id;
            config.DisplayName = DisplayName ?? "";
            config.StartWithWindows = StartWithWindows;
            config.StartMinimized = StartMinimized;
            config.MinimizeToTray = MinimizeToTray;
            config.DownloadFolder = DownloadFolder ?? "";
            config.UseFixedPassword = UseFixedPassword;
            config.FixedPasswordProtected = FixedPasswordProtected ?? "";
            config.PasswordLength = PasswordLength;
            config.RegeneratePasswordAfterSession = RegeneratePasswordAfterSession;
            config.RequireConfirmation = RequireConfirmation;
            config.AllowControl = AllowControl;
            config.AllowClipboard = AllowClipboard;
            config.AllowFileTransfer = AllowFileTransfer;
            config.AllowTools = AllowTools;
            config.RelayServer = RelayServer ?? "";
            config.DirectEnabled = DirectEnabled;
            config.DirectPort = DirectPort;
            config.LanDiscoverable = LanDiscoverable;
            config.RunRelayServer = RunRelayServer;
            config.RelayServerPort = RelayServerPort;
            config.DefaultQuality = DefaultQuality;
            config.DefaultFps = DefaultFps;
            config.DefaultScalePercent = DefaultScalePercent;
            config.TouchMode = TouchMode;
            config.AutoClipboardSync = AutoClipboardSync;
            config.CaptureSystemKeys = CaptureSystemKeys;
            config.ShowRemoteCursor = ShowRemoteCursor;
            config.PreferDxgi = PreferDxgi;
            if (!SameShortcuts(config.CustomShortcuts, CustomShortcuts)) config.CustomShortcuts = CopyShortcuts(CustomShortcuts);
        }

        public bool HostSettingsDiffer(MainConfigSnapshot other)
        {
            if (other == null) return true;
            return !string.Equals(IdGen.NormalizeId(Id) ?? "", IdGen.NormalizeId(other.Id) ?? "", StringComparison.Ordinal)
                || !string.Equals(DisplayName ?? "", other.DisplayName ?? "", StringComparison.Ordinal)
                || !string.Equals((RelayServer ?? "").Trim(), (other.RelayServer ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                || DirectEnabled != other.DirectEnabled
                || DirectPort != other.DirectPort
                || LanDiscoverable != other.LanDiscoverable
                || UseFixedPassword != other.UseFixedPassword
                || !string.Equals(FixedPasswordProtected ?? "", other.FixedPasswordProtected ?? "", StringComparison.Ordinal)
                || RequireConfirmation != other.RequireConfirmation
                || AllowControl != other.AllowControl
                || AllowClipboard != other.AllowClipboard
                || AllowFileTransfer != other.AllowFileTransfer
                || AllowTools != other.AllowTools
                || RegeneratePasswordAfterSession != other.RegeneratePasswordAfterSession
                || PasswordLength != other.PasswordLength
                || PreferDxgi != other.PreferDxgi;
        }

        public bool DiffersFrom(MainConfigSnapshot other)
        {
            if (other == null) return true;
            if (HostSettingsDiffer(other)) return true;
            return StartWithWindows != other.StartWithWindows
                || StartMinimized != other.StartMinimized
                || MinimizeToTray != other.MinimizeToTray
                || !string.Equals(DownloadFolder ?? "", other.DownloadFolder ?? "", StringComparison.OrdinalIgnoreCase)
                || RunRelayServer != other.RunRelayServer
                || RelayServerPort != other.RelayServerPort
                || DefaultQuality != other.DefaultQuality
                || DefaultFps != other.DefaultFps
                || DefaultScalePercent != other.DefaultScalePercent
                || TouchMode != other.TouchMode
                || AutoClipboardSync != other.AutoClipboardSync
                || CaptureSystemKeys != other.CaptureSystemKeys
                || ShowRemoteCursor != other.ShowRemoteCursor
                || !SameShortcuts(CustomShortcuts, other.CustomShortcuts);
        }

        public static List<CustomShortcut> CopyShortcuts(IList<CustomShortcut> source)
        {
            var list = new List<CustomShortcut>();
            if (source == null) return list;
            foreach (var shortcut in source)
            {
                if (shortcut == null) continue;
                list.Add(new CustomShortcut
                {
                    Label = shortcut.Label ?? "",
                    Keys = shortcut.Keys != null ? (ushort[])shortcut.Keys.Clone() : new ushort[0]
                });
            }
            return list;
        }

        public static bool SameShortcuts(IList<CustomShortcut> a, IList<CustomShortcut> b)
        {
            int countA = a == null ? 0 : a.Count;
            int countB = b == null ? 0 : b.Count;
            if (countA != countB) return false;
            for (int i = 0; i < countA; i++)
            {
                var x = a[i];
                var y = b[i];
                if (x == null || y == null)
                {
                    if (x != y) return false;
                    continue;
                }
                if (!string.Equals(x.Label ?? "", y.Label ?? "", StringComparison.Ordinal)) return false;
                var keysX = x.Keys ?? new ushort[0];
                var keysY = y.Keys ?? new ushort[0];
                if (keysX.Length != keysY.Length) return false;
                for (int k = 0; k < keysX.Length; k++)
                {
                    if (keysX[k] != keysY[k]) return false;
                }
            }
            return true;
        }
    }
}
