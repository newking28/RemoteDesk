using System;
using System.Collections.Generic;

namespace RemoteDesk
{
    public enum SendPriority
    {
        High = 0,
        Normal = 1,
        Low = 2
    }

    public static class CoalesceSlot
    {
        public const int MouseMove = 1;
        public const int CursorPos = 2;
        public const int TouchMove = 3;
    }

    public interface IMessageChannel
    {
        string RemoteDescription { get; }
        string Via { get; }
        bool IsOpen { get; }
        long BytesSent { get; }
        long BytesReceived { get; }
        long QueuedBytes { get; }
        event Action<byte, byte[]> MessageReceived;
        event Action<string> Closed;
        void Start();
        void Send(byte type, byte[] body, SendPriority priority);
        void SendCoalesced(int slot, byte type, byte[] body);
        void Close(string reason);
    }

    public enum ConnectMode : byte
    {
        Control = 0,
        ViewOnly = 1,
        FileTransfer = 2,
        Chat = 3
    }

    public enum QualityPreset : byte
    {
        Auto = 0,
        High = 1,
        Balanced = 2,
        Fast = 3,
        Lossless = 4
    }

    public enum TouchMode
    {
        DirectMouse = 0,
        Touchpad = 1,
        NativeTouch = 2
    }

    public enum ViewScaleMode
    {
        Fit = 0,
        Actual = 1,
        Stretch = 2,
        Zoom = 3
    }

    public enum HostNetState
    {
        Starting = 0,
        Online = 1,
        LanOnly = 2,
        Offline = 3
    }

    public static class Caps
    {
        public const uint Sas = 1;
        public const uint SecureDesktop = 2;
        public const uint TouchInjection = 4;
        public const uint MultiMonitor = 8;
    }

    public static class Perm
    {
        public const uint Control = 1;
        public const uint Clipboard = 2;
        public const uint FileTransfer = 4;
        public const uint Tools = 8;
        public const uint All = Control | Clipboard | FileTransfer | Tools;
    }

    public static class ModeText
    {
        public static string Describe(ConnectMode m)
        {
            switch (m)
            {
                case ConnectMode.Control: return "Điều khiển";
                case ConnectMode.ViewOnly: return "Chỉ xem";
                case ConnectMode.FileTransfer: return "Truyền file";
                case ConnectMode.Chat: return "Chat";
                default: return m.ToString();
            }
        }

        public static string DescribeQuality(QualityPreset q)
        {
            switch (q)
            {
                case QualityPreset.Auto: return "Tự động";
                case QualityPreset.High: return "Chất lượng cao";
                case QualityPreset.Balanced: return "Cân bằng";
                case QualityPreset.Fast: return "Tốc độ";
                case QualityPreset.Lossless: return "Nét tuyệt đối (lossless)";
                default: return q.ToString();
            }
        }
    }

    public sealed class HostSettings
    {
        public string Id = "";
        public string RelaySecret = "";
        public string DisplayName = "";
        public string RelayServer = "";
        public bool DirectEnabled = true;
        public int DirectPort = 21801;
        public bool LanDiscoverable = true;
        public bool UseFixedPassword;
        public string FixedPassword = "";
        public bool RequireConfirmation;
        public bool AllowControl = true;
        public bool AllowClipboard = true;
        public bool AllowFileTransfer = true;
        public bool AllowTools = true;
        public bool RegeneratePasswordAfterSession;
        public int PasswordLength = 6;
        public bool PreferDxgi = true;
        public bool AgentMode;

        public uint PermissionMask =>
            (AllowControl ? Perm.Control : 0u) |
            (AllowClipboard ? Perm.Clipboard : 0u) |
            (AllowFileTransfer ? Perm.FileTransfer : 0u) |
            (AllowTools ? Perm.Tools : 0u);

        public HostSettings Clone() => (HostSettings)MemberwiseClone();

        public void Write(PacketWriter w)
        {
            w.WriteString(Id).WriteString(RelaySecret).WriteString(DisplayName).WriteString(RelayServer)
             .WriteBool(DirectEnabled).WriteInt(DirectPort).WriteBool(LanDiscoverable)
             .WriteBool(UseFixedPassword).WriteString(FixedPassword).WriteBool(RequireConfirmation)
             .WriteBool(AllowControl).WriteBool(AllowClipboard).WriteBool(AllowFileTransfer).WriteBool(AllowTools)
             .WriteBool(RegeneratePasswordAfterSession).WriteInt(PasswordLength).WriteBool(PreferDxgi).WriteBool(AgentMode);
        }

        public static HostSettings Read(PacketReader r) => new HostSettings
        {
            Id = r.ReadString(),
            RelaySecret = r.ReadString(),
            DisplayName = r.ReadString(),
            RelayServer = r.ReadString(),
            DirectEnabled = r.ReadBool(),
            DirectPort = r.ReadInt(),
            LanDiscoverable = r.ReadBool(),
            UseFixedPassword = r.ReadBool(),
            FixedPassword = r.ReadString(),
            RequireConfirmation = r.ReadBool(),
            AllowControl = r.ReadBool(),
            AllowClipboard = r.ReadBool(),
            AllowFileTransfer = r.ReadBool(),
            AllowTools = r.ReadBool(),
            RegeneratePasswordAfterSession = r.ReadBool(),
            PasswordLength = r.ReadInt(),
            PreferDxgi = r.ReadBool(),
            AgentMode = r.ReadBool()
        };
    }

    public sealed class HostSessionInfo
    {
        public int SessionId;
        public string ViewerName = "";
        public string ViewerId = "";
        public string RemoteAddress = "";
        public string Via = "";
        public ConnectMode Mode;
        public DateTime StartedUtc;
        public bool ControlAllowed = true;

        public HostSessionInfo Clone() => (HostSessionInfo)MemberwiseClone();

        public void Write(PacketWriter w)
        {
            w.WriteInt(SessionId).WriteString(ViewerName).WriteString(ViewerId).WriteString(RemoteAddress).WriteString(Via)
             .WriteByte((byte)Mode).WriteLong(StartedUtc.Ticks).WriteBool(ControlAllowed);
        }

        public static HostSessionInfo Read(PacketReader r) => new HostSessionInfo
        {
            SessionId = r.ReadInt(),
            ViewerName = r.ReadString(),
            ViewerId = r.ReadString(),
            RemoteAddress = r.ReadString(),
            Via = r.ReadString(),
            Mode = (ConnectMode)r.ReadByte(),
            StartedUtc = new DateTime(r.ReadLong(), DateTimeKind.Utc),
            ControlAllowed = r.ReadBool()
        };
    }

    public sealed class IncomingRequest
    {
        public string ViewerName = "";
        public string ViewerId = "";
        public string RemoteAddress = "";
        public string Via = "";
        public ConnectMode Mode;

        public void Write(PacketWriter w)
        {
            w.WriteString(ViewerName).WriteString(ViewerId).WriteString(RemoteAddress).WriteString(Via).WriteByte((byte)Mode);
        }

        public static IncomingRequest Read(PacketReader r) => new IncomingRequest
        {
            ViewerName = r.ReadString(),
            ViewerId = r.ReadString(),
            RemoteAddress = r.ReadString(),
            Via = r.ReadString(),
            Mode = (ConnectMode)r.ReadByte()
        };
    }

    public interface IHostController : IDisposable
    {
        string Id { get; }
        string Password { get; }
        bool FixedPasswordActive { get; }
        bool IsAgent { get; }
        HostNetState NetState { get; }
        string StatusText { get; }
        HostSettings Settings { get; }
        IReadOnlyList<HostSessionInfo> Sessions { get; }
        Func<IncomingRequest, bool> ConfirmHandler { get; set; }
        event Action StateChanged;
        event Action<HostSessionInfo> SessionStarted;
        event Action<HostSessionInfo, string> SessionEnded;
        event Action<HostSessionInfo, ChatMsg> ChatReceived;
        void RegeneratePassword();
        void ApplySettings(HostSettings settings);
        void DisconnectSession(int sessionId, string reason);
        void DisconnectAll(string reason);
        void SetControlAllowed(int sessionId, bool allowed);
        void SendChat(int sessionId, string text);
    }
}
