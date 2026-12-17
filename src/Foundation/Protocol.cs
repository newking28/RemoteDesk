using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Text;

namespace RemoteDesk
{
    public static class ProtocolInfo
    {
        public const int Version = 1;
        public const string AppName = "RemoteDesk";
        public static readonly string AppVersion = ReadAppVersion();
        public const int MaxMessageBytes = 64 * 1024 * 1024;

        private static string ReadAppVersion()
        {
            try
            {
                var assembly = typeof(ProtocolInfo).Assembly;
                var attributes = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                string text = attributes.Length > 0 ? (((AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion ?? "").Trim() : "";
                int plus = text.IndexOf('+');
                if (plus >= 0) text = text.Substring(0, plus).Trim();
                return text.Length > 0 ? text : assembly.GetName().Version.ToString(3);
            }
            catch
            {
                return "1.0.0";
            }
        }
    }

    public static class MsgType
    {
        public const byte SessionRequest = 0x01;
        public const byte SessionInfo = 0x02;
        public const byte SessionOptions = 0x03;
        public const byte Disconnect = 0x04;
        public const byte Ping = 0x05;
        public const byte Pong = 0x06;
        public const byte Notice = 0x07;
        public const byte Permissions = 0x08;
        public const byte MonitorsChanged = 0x09;
        public const byte SessionPending = 0x0A;

        public const byte Frame = 0x10;
        public const byte FrameAck = 0x11;
        public const byte CursorShape = 0x12;
        public const byte CursorPos = 0x13;
        public const byte RequestKeyFrame = 0x14;

        public const byte Mouse = 0x20;
        public const byte Key = 0x21;
        public const byte Text = 0x22;
        public const byte KeyCombo = 0x23;
        public const byte Touch = 0x24;
        public const byte ReleaseAll = 0x25;

        public const byte Clipboard = 0x30;
        public const byte ClipboardRequest = 0x31;

        public const byte Chat = 0x40;

        public const byte FsList = 0x50;
        public const byte FsListResult = 0x51;
        public const byte FsOp = 0x52;
        public const byte FileUpload = 0x53;
        public const byte FileDownload = 0x54;
        public const byte FileReady = 0x55;
        public const byte FileChunk = 0x56;
        public const byte FileAck = 0x57;
        public const byte FileDone = 0x58;
        public const byte FileCancel = 0x59;

        public const byte SysInfo = 0x60;
        public const byte SysInfoResult = 0x61;
        public const byte ProcList = 0x62;
        public const byte ProcListResult = 0x63;
        public const byte ProcKill = 0x64;
        public const byte RunCommand = 0x65;
        public const byte SystemAction = 0x66;
        public const byte ActionResult = 0x6F;

        public static bool IsResponse(byte t) => t == FsListResult || t == ActionResult || t == SysInfoResult || t == ProcListResult;
    }

    public interface IMessage
    {
        byte MessageType { get; }
        void Write(PacketWriter w);
    }

    public interface IRequest : IMessage
    {
        int RequestId { get; set; }
    }

    public static class MessageCodec
    {
        public static byte[] Encode(IMessage m)
        {
            var w = new PacketWriter(64);
            m.Write(w);
            return w.ToArray();
        }
    }

    public sealed class MonitorInfo
    {
        public int Index;
        public string Name = "";
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public bool Primary;

        public Rectangle Bounds => new Rectangle(X, Y, Width, Height);

        public void Write(PacketWriter w)
        {
            w.WriteInt(Index).WriteString(Name).WriteInt(X).WriteInt(Y).WriteInt(Width).WriteInt(Height).WriteBool(Primary);
        }

        public static MonitorInfo Read(PacketReader r) => new MonitorInfo
        {
            Index = r.ReadInt(),
            Name = r.ReadString(),
            X = r.ReadInt(),
            Y = r.ReadInt(),
            Width = r.ReadInt(),
            Height = r.ReadInt(),
            Primary = r.ReadBool()
        };

        public static void WriteList(PacketWriter w, List<MonitorInfo> list)
        {
            if (list == null)
            {
                w.WriteInt(0);
                return;
            }
            w.WriteInt(list.Count);
            foreach (var m in list) m.Write(w);
        }

        public static List<MonitorInfo> ReadList(PacketReader r)
        {
            int n = r.ReadCount(64);
            var list = new List<MonitorInfo>(n);
            for (int i = 0; i < n; i++) list.Add(Read(r));
            return list;
        }

        public override string ToString() => Name + " (" + Width + "x" + Height + ")";
    }

    public sealed class SessionRequestMsg : IMessage
    {
        public ConnectMode Mode;
        public string ViewerName = "";
        public string ViewerId = "";
        public string ViewerVersion = ProtocolInfo.AppVersion;
        public byte MessageType => MsgType.SessionRequest;

        public void Write(PacketWriter w)
        {
            w.WriteByte((byte)Mode).WriteString(ViewerName).WriteString(ViewerId).WriteString(ViewerVersion);
        }

        public static SessionRequestMsg Read(PacketReader r) => new SessionRequestMsg
        {
            Mode = (ConnectMode)r.ReadByte(),
            ViewerName = r.ReadString(),
            ViewerId = r.ReadString(),
            ViewerVersion = r.ReadString()
        };
    }

    public sealed class SessionInfoMsg : IMessage
    {
        public int ProtocolVersion = ProtocolInfo.Version;
        public string HostId = "";
        public string HostName = "";
        public string UserName = "";
        public string OsName = "";
        public string AppVersion = ProtocolInfo.AppVersion;
        public List<MonitorInfo> Monitors = new List<MonitorInfo>();
        public int ActiveMonitor;
        public uint Capabilities;
        public uint Permissions;
        public byte MessageType => MsgType.SessionInfo;

        public void Write(PacketWriter w)
        {
            w.WriteInt(ProtocolVersion).WriteString(HostId).WriteString(HostName).WriteString(UserName).WriteString(OsName).WriteString(AppVersion);
            MonitorInfo.WriteList(w, Monitors);
            w.WriteInt(ActiveMonitor).WriteUInt(Capabilities).WriteUInt(Permissions);
        }

        public static SessionInfoMsg Read(PacketReader r) => new SessionInfoMsg
        {
            ProtocolVersion = r.ReadInt(),
            HostId = SafeText.Line(r.ReadString(), 32),
            HostName = SafeText.Line(r.ReadString(), 64),
            UserName = SafeText.Line(r.ReadString(), 64),
            OsName = SafeText.Line(r.ReadString(), 128),
            AppVersion = SafeText.Line(r.ReadString(), 32),
            Monitors = MonitorInfo.ReadList(r),
            ActiveMonitor = r.ReadInt(),
            Capabilities = r.ReadUInt(),
            Permissions = r.ReadUInt()
        };
    }

    public sealed class SessionOptionsMsg : IMessage
    {
        public int MonitorIndex;
        public QualityPreset Quality = QualityPreset.Auto;
        public byte MaxFps = 30;
        public byte ScalePercent = 100;
        public bool ViewOnly;
        public bool ClipboardSync = true;
        public bool Grayscale;
        public byte MessageType => MsgType.SessionOptions;

        public void Write(PacketWriter w)
        {
            w.WriteInt(MonitorIndex).WriteByte((byte)Quality).WriteByte(MaxFps).WriteByte(ScalePercent).WriteBool(ViewOnly).WriteBool(ClipboardSync).WriteBool(Grayscale);
        }

        public static SessionOptionsMsg Read(PacketReader r) => new SessionOptionsMsg
        {
            MonitorIndex = r.ReadInt(),
            Quality = (QualityPreset)r.ReadByte(),
            MaxFps = r.ReadByte(),
            ScalePercent = r.ReadByte(),
            ViewOnly = r.ReadBool(),
            ClipboardSync = r.ReadBool(),
            Grayscale = r.ReadBool()
        };

        public SessionOptionsMsg Clone() => (SessionOptionsMsg)MemberwiseClone();
    }

    public sealed class DisconnectMsg : IMessage
    {
        public string Reason = "";
        public byte MessageType => MsgType.Disconnect;
        public void Write(PacketWriter w) { w.WriteString(Reason); }
        public static DisconnectMsg Read(PacketReader r) => new DisconnectMsg { Reason = r.ReadString() };
    }

    public sealed class PingMsg : IMessage
    {
        public long Ticks;
        public byte MessageType => MsgType.Ping;
        public void Write(PacketWriter w) { w.WriteLong(Ticks); }
        public static PingMsg Read(PacketReader r) => new PingMsg { Ticks = r.ReadLong() };
    }

    public sealed class PongMsg : IMessage
    {
        public long Ticks;
        public byte MessageType => MsgType.Pong;
        public void Write(PacketWriter w) { w.WriteLong(Ticks); }
        public static PongMsg Read(PacketReader r) => new PongMsg { Ticks = r.ReadLong() };
    }

    public sealed class NoticeMsg : IMessage
    {
        public const byte Info = 0;
        public const byte Warning = 1;
        public const byte Error = 2;
        public byte Level;
        public string Text = "";
        public byte MessageType => MsgType.Notice;
        public void Write(PacketWriter w) { w.WriteByte(Level).WriteString(Text); }
        public static NoticeMsg Read(PacketReader r) => new NoticeMsg { Level = r.ReadByte(), Text = r.ReadString() };
    }

    public sealed class PermissionsMsg : IMessage
    {
        public uint Permissions;
        public byte MessageType => MsgType.Permissions;
        public void Write(PacketWriter w) { w.WriteUInt(Permissions); }
        public static PermissionsMsg Read(PacketReader r) => new PermissionsMsg { Permissions = r.ReadUInt() };
    }

    public sealed class MonitorsChangedMsg : IMessage
    {
        public List<MonitorInfo> Monitors = new List<MonitorInfo>();
        public int ActiveMonitor;
        public byte MessageType => MsgType.MonitorsChanged;

        public void Write(PacketWriter w)
        {
            MonitorInfo.WriteList(w, Monitors);
            w.WriteInt(ActiveMonitor);
        }

        public static MonitorsChangedMsg Read(PacketReader r) => new MonitorsChangedMsg { Monitors = MonitorInfo.ReadList(r), ActiveMonitor = r.ReadInt() };
    }

    public sealed class SessionPendingMsg : IMessage
    {
        public string Text = "";
        public byte MessageType => MsgType.SessionPending;
        public void Write(PacketWriter w) { w.WriteString(Text); }
        public static SessionPendingMsg Read(PacketReader r) => new SessionPendingMsg { Text = r.ReadString() };
    }

    public sealed class FrameAckMsg : IMessage
    {
        public int FrameId;
        public ushort DecodeMs;
        public byte MessageType => MsgType.FrameAck;
        public void Write(PacketWriter w) { w.WriteInt(FrameId).WriteUShort(DecodeMs); }
        public static FrameAckMsg Read(PacketReader r) => new FrameAckMsg { FrameId = r.ReadInt(), DecodeMs = r.ReadUShort() };
    }

    public sealed class CursorShapeMsg : IMessage
    {
        public int ShapeId;
        public short HotX;
        public short HotY;
        public ushort Width;
        public ushort Height;
        public byte[] Bgra;
        public byte MessageType => MsgType.CursorShape;

        public void Write(PacketWriter w)
        {
            w.WriteInt(ShapeId).WriteShort(HotX).WriteShort(HotY).WriteUShort(Width).WriteUShort(Height);
            byte[] data = Bgra ?? new byte[0];
            byte[] packed = Deflate.Compress(data, 0, data.Length);
            w.WriteInt(data.Length).WriteBytes(packed);
        }

        public static CursorShapeMsg Read(PacketReader r)
        {
            var m = new CursorShapeMsg
            {
                ShapeId = r.ReadInt(),
                HotX = r.ReadShort(),
                HotY = r.ReadShort(),
                Width = r.ReadUShort(),
                Height = r.ReadUShort()
            };
            int rawLen = r.ReadInt();
            var seg = r.ReadBytesSegment();
            if (m.Width > 256 || m.Height > 256 || rawLen != m.Width * m.Height * 4) throw new ProtocolException("Invalid cursor");
            m.Bgra = Deflate.Decompress(seg.Array, seg.Offset, seg.Count, rawLen);
            if (m.Bgra.Length != rawLen) throw new ProtocolException("Invalid cursor data");
            return m;
        }
    }

    public sealed class CursorPosMsg : IMessage
    {
        public int X;
        public int Y;
        public bool Visible;
        public int ShapeId;
        public byte MessageType => MsgType.CursorPos;
        public void Write(PacketWriter w) { w.WriteInt(X).WriteInt(Y).WriteBool(Visible).WriteInt(ShapeId); }
        public static CursorPosMsg Read(PacketReader r) => new CursorPosMsg { X = r.ReadInt(), Y = r.ReadInt(), Visible = r.ReadBool(), ShapeId = r.ReadInt() };
    }

    public sealed class RequestKeyFrameMsg : IMessage
    {
        public byte MessageType => MsgType.RequestKeyFrame;
        public void Write(PacketWriter w) { }
        public static RequestKeyFrameMsg Read(PacketReader r) => new RequestKeyFrameMsg();
    }

    public sealed class MouseMsg : IMessage
    {
        public const byte KindMove = 0;
        public const byte KindDown = 1;
        public const byte KindUp = 2;
        public const byte KindWheel = 3;
        public const byte KindHWheel = 4;
        public const byte ButtonLeft = 0;
        public const byte ButtonRight = 1;
        public const byte ButtonMiddle = 2;
        public const byte ButtonX1 = 3;
        public const byte ButtonX2 = 4;
        public byte Kind;
        public byte Button;
        public int X;
        public int Y;
        public short Delta;
        public byte MessageType => MsgType.Mouse;
        public void Write(PacketWriter w) { w.WriteByte(Kind).WriteByte(Button).WriteInt(X).WriteInt(Y).WriteShort(Delta); }
        public static MouseMsg Read(PacketReader r) => new MouseMsg { Kind = r.ReadByte(), Button = r.ReadByte(), X = r.ReadInt(), Y = r.ReadInt(), Delta = r.ReadShort() };
    }

    public sealed class KeyMsg : IMessage
    {
        public const byte FlagUp = 1;
        public const byte FlagExtended = 2;
        public ushort Vk;
        public ushort Scan;
        public byte Flags;
        public bool IsUp => (Flags & FlagUp) != 0;
        public bool IsExtended => (Flags & FlagExtended) != 0;
        public byte MessageType => MsgType.Key;
        public void Write(PacketWriter w) { w.WriteUShort(Vk).WriteUShort(Scan).WriteByte(Flags); }
        public static KeyMsg Read(PacketReader r) => new KeyMsg { Vk = r.ReadUShort(), Scan = r.ReadUShort(), Flags = r.ReadByte() };

        public static KeyMsg Down(ushort vk) => new KeyMsg { Vk = vk, Flags = VirtualKey.IsExtended(vk) ? FlagExtended : (byte)0 };
        public static KeyMsg Up(ushort vk) => new KeyMsg { Vk = vk, Flags = (byte)(FlagUp | (VirtualKey.IsExtended(vk) ? FlagExtended : 0)) };
    }

    public sealed class TextMsg : IMessage
    {
        public string Text = "";
        public byte MessageType => MsgType.Text;
        public void Write(PacketWriter w) { w.WriteString(Text); }
        public static TextMsg Read(PacketReader r) => new TextMsg { Text = r.ReadString() };
    }

    public sealed class KeyComboMsg : IMessage
    {
        public ushort[] Keys = new ushort[0];
        public byte MessageType => MsgType.KeyCombo;

        public void Write(PacketWriter w)
        {
            w.WriteInt(Keys.Length);
            foreach (var k in Keys) w.WriteUShort(k);
        }

        public static KeyComboMsg Read(PacketReader r)
        {
            int n = r.ReadCount(16);
            var keys = new ushort[n];
            for (int i = 0; i < n; i++) keys[i] = r.ReadUShort();
            return new KeyComboMsg { Keys = keys };
        }
    }

    public sealed class TouchContact
    {
        public const byte FlagDown = 1;
        public const byte FlagUpdate = 2;
        public const byte FlagUp = 4;
        public const byte FlagCancel = 8;
        public uint Id;
        public int X;
        public int Y;
        public byte Flags;
    }

    public sealed class TouchMsg : IMessage
    {
        public List<TouchContact> Contacts = new List<TouchContact>();
        public byte MessageType => MsgType.Touch;

        public bool IsUpdateOnly
        {
            get
            {
                foreach (var c in Contacts) if (c.Flags != TouchContact.FlagUpdate) return false;
                return Contacts.Count > 0;
            }
        }

        public void Write(PacketWriter w)
        {
            w.WriteInt(Contacts.Count);
            foreach (var c in Contacts) w.WriteUInt(c.Id).WriteInt(c.X).WriteInt(c.Y).WriteByte(c.Flags);
        }

        public static TouchMsg Read(PacketReader r)
        {
            int n = r.ReadCount(10);
            var m = new TouchMsg();
            for (int i = 0; i < n; i++) m.Contacts.Add(new TouchContact { Id = r.ReadUInt(), X = r.ReadInt(), Y = r.ReadInt(), Flags = r.ReadByte() });
            return m;
        }
    }

    public sealed class ReleaseAllMsg : IMessage
    {
        public byte MessageType => MsgType.ReleaseAll;
        public void Write(PacketWriter w) { }
        public static ReleaseAllMsg Read(PacketReader r) => new ReleaseAllMsg();
    }

    public sealed class ClipboardMsg : IMessage
    {
        public const byte FormatText = 1;
        public const byte FormatImage = 2;
        public const int MaxTextChars = 8 * 1024 * 1024;
        public const int MaxImageBytes = 24 * 1024 * 1024;
        public byte Format;
        public string Text;
        public byte[] ImagePng;
        public byte MessageType => MsgType.Clipboard;

        public void Write(PacketWriter w)
        {
            w.WriteByte(Format);
            if (Format == FormatText)
            {
                byte[] raw = Encoding.UTF8.GetBytes(Text ?? "");
                byte[] packed = Deflate.Compress(raw, 0, raw.Length);
                w.WriteInt(raw.Length).WriteBytes(packed);
            }
            else
            {
                w.WriteBytes(ImagePng ?? new byte[0]);
            }
        }

        public static ClipboardMsg Read(PacketReader r)
        {
            var m = new ClipboardMsg { Format = r.ReadByte() };
            if (m.Format == FormatText)
            {
                int rawLen = r.ReadInt();
                if (rawLen < 0 || rawLen > MaxTextChars * 4) throw new ProtocolException("Clipboard too large");
                var seg = r.ReadBytesSegment();
                byte[] raw = Deflate.Decompress(seg.Array, seg.Offset, seg.Count, rawLen);
                m.Text = Encoding.UTF8.GetString(raw);
            }
            else
            {
                m.ImagePng = r.ReadBytes();
                if (m.ImagePng != null && m.ImagePng.Length > MaxImageBytes) throw new ProtocolException("Clipboard too large");
            }
            return m;
        }
    }

    public sealed class ClipboardRequestMsg : IMessage
    {
        public byte MessageType => MsgType.ClipboardRequest;
        public void Write(PacketWriter w) { }
        public static ClipboardRequestMsg Read(PacketReader r) => new ClipboardRequestMsg();
    }

    public sealed class ChatMsg : IMessage
    {
        public string Sender = "";
        public string Text = "";
        public long TimeUtcTicks;
        public byte MessageType => MsgType.Chat;
        public DateTime TimeLocal => new DateTime(TimeUtcTicks <= 0 ? DateTime.UtcNow.Ticks : TimeUtcTicks, DateTimeKind.Utc).ToLocalTime();
        public void Write(PacketWriter w) { w.WriteString(Sender).WriteString(Text).WriteLong(TimeUtcTicks); }
        public static ChatMsg Read(PacketReader r) => new ChatMsg { Sender = r.ReadString(), Text = r.ReadString(), TimeUtcTicks = r.ReadLong() };
    }

    public sealed class FsEntry
    {
        public const byte KindFile = 0;
        public const byte KindDirectory = 1;
        public const byte KindDrive = 2;
        public const byte KindSpecial = 3;
        public string Name = "";
        public string FullPath = "";
        public byte Kind;
        public long Size;
        public long ModifiedUtcTicks;
        public bool IsContainer => Kind != KindFile;

        public void Write(PacketWriter w) { w.WriteString(Name).WriteString(FullPath).WriteByte(Kind).WriteLong(Size).WriteLong(ModifiedUtcTicks); }
        public static FsEntry Read(PacketReader r) => new FsEntry { Name = r.ReadString(), FullPath = r.ReadString(), Kind = r.ReadByte(), Size = r.ReadLong(), ModifiedUtcTicks = r.ReadLong() };
    }

    public sealed class FsListMsg : IRequest
    {
        public int RequestId { get; set; }
        public string Path = "";
        public bool Recursive;
        public byte MessageType => MsgType.FsList;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteString(Path).WriteBool(Recursive); }
        public static FsListMsg Read(PacketReader r) => new FsListMsg { RequestId = r.ReadInt(), Path = r.ReadString(), Recursive = r.ReadBool() };
    }

    public sealed class FsListResultMsg : IMessage
    {
        public const int MaxEntries = 200000;
        public int RequestId;
        public string Path = "";
        public string Error;
        public List<FsEntry> Entries = new List<FsEntry>();
        public byte MessageType => MsgType.FsListResult;

        public void Write(PacketWriter w)
        {
            w.WriteInt(RequestId).WriteString(Path).WriteString(Error).WriteInt(Entries.Count);
            foreach (var e in Entries) e.Write(w);
        }

        public static FsListResultMsg Read(PacketReader r)
        {
            var m = new FsListResultMsg { RequestId = r.ReadInt(), Path = r.ReadString(), Error = r.ReadString() };
            int n = r.ReadCount(MaxEntries);
            m.Entries = new List<FsEntry>(n);
            for (int i = 0; i < n; i++) m.Entries.Add(FsEntry.Read(r));
            return m;
        }
    }

    public sealed class FsOpMsg : IRequest
    {
        public const byte OpMkDir = 1;
        public const byte OpDelete = 2;
        public const byte OpRename = 3;
        public const byte OpOpen = 4;
        public int RequestId { get; set; }
        public byte Op;
        public string Path = "";
        public string Path2 = "";
        public byte MessageType => MsgType.FsOp;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteByte(Op).WriteString(Path).WriteString(Path2); }
        public static FsOpMsg Read(PacketReader r) => new FsOpMsg { RequestId = r.ReadInt(), Op = r.ReadByte(), Path = r.ReadString(), Path2 = r.ReadString() };
    }

    public sealed class FileUploadMsg : IMessage
    {
        public const byte ConflictRename = 0;
        public const byte ConflictOverwrite = 1;
        public const byte ConflictSkip = 2;
        public int TransferId;
        public string RemotePath = "";
        public long Size;
        public long ModifiedUtcTicks;
        public byte Conflict;
        public byte MessageType => MsgType.FileUpload;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteString(RemotePath).WriteLong(Size).WriteLong(ModifiedUtcTicks).WriteByte(Conflict); }
        public static FileUploadMsg Read(PacketReader r) => new FileUploadMsg { TransferId = r.ReadInt(), RemotePath = r.ReadString(), Size = r.ReadLong(), ModifiedUtcTicks = r.ReadLong(), Conflict = r.ReadByte() };
    }

    public sealed class FileDownloadMsg : IMessage
    {
        public int TransferId;
        public string RemotePath = "";
        public byte MessageType => MsgType.FileDownload;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteString(RemotePath); }
        public static FileDownloadMsg Read(PacketReader r) => new FileDownloadMsg { TransferId = r.ReadInt(), RemotePath = r.ReadString() };
    }

    public sealed class FileReadyMsg : IMessage
    {
        public int TransferId;
        public bool Ok;
        public string Error;
        public string ResolvedPath = "";
        public long Size;
        public long ModifiedUtcTicks;
        public bool Skipped;
        public byte MessageType => MsgType.FileReady;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteBool(Ok).WriteString(Error).WriteString(ResolvedPath).WriteLong(Size).WriteLong(ModifiedUtcTicks).WriteBool(Skipped); }
        public static FileReadyMsg Read(PacketReader r) => new FileReadyMsg { TransferId = r.ReadInt(), Ok = r.ReadBool(), Error = r.ReadString(), ResolvedPath = r.ReadString(), Size = r.ReadLong(), ModifiedUtcTicks = r.ReadLong(), Skipped = r.ReadBool() };
    }

    public sealed class FileChunkMsg : IMessage
    {
        public const int ChunkSize = 64 * 1024;
        public int TransferId;
        public long Offset;
        public byte[] Data;
        public int DataOffset;
        public int DataCount = -1;
        public byte MessageType => MsgType.FileChunk;

        public void Write(PacketWriter w)
        {
            int count = DataCount < 0 ? (Data == null ? 0 : Data.Length) : DataCount;
            w.WriteInt(TransferId).WriteLong(Offset).WriteBytes(Data ?? new byte[0], DataOffset, count);
        }

        public static FileChunkMsg Read(PacketReader r)
        {
            var m = new FileChunkMsg { TransferId = r.ReadInt(), Offset = r.ReadLong() };
            var seg = r.ReadBytesSegment();
            m.Data = seg.Array;
            m.DataOffset = seg.Offset;
            m.DataCount = seg.Count;
            return m;
        }
    }

    public sealed class FileAckMsg : IMessage
    {
        public int TransferId;
        public long Received;
        public byte MessageType => MsgType.FileAck;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteLong(Received); }
        public static FileAckMsg Read(PacketReader r) => new FileAckMsg { TransferId = r.ReadInt(), Received = r.ReadLong() };
    }

    public sealed class FileDoneMsg : IMessage
    {
        public int TransferId;
        public bool Ok;
        public string Error;
        public byte MessageType => MsgType.FileDone;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteBool(Ok).WriteString(Error); }
        public static FileDoneMsg Read(PacketReader r) => new FileDoneMsg { TransferId = r.ReadInt(), Ok = r.ReadBool(), Error = r.ReadString() };
    }

    public sealed class FileCancelMsg : IMessage
    {
        public int TransferId;
        public string Reason = "";
        public byte MessageType => MsgType.FileCancel;
        public void Write(PacketWriter w) { w.WriteInt(TransferId).WriteString(Reason); }
        public static FileCancelMsg Read(PacketReader r) => new FileCancelMsg { TransferId = r.ReadInt(), Reason = r.ReadString() };
    }

    public sealed class SysInfoMsg : IRequest
    {
        public int RequestId { get; set; }
        public byte MessageType => MsgType.SysInfo;
        public void Write(PacketWriter w) { w.WriteInt(RequestId); }
        public static SysInfoMsg Read(PacketReader r) => new SysInfoMsg { RequestId = r.ReadInt() };
    }

    public sealed class InfoItem
    {
        public string Key = "";
        public string Value = "";
        public InfoItem() { }
        public InfoItem(string key, string value) { Key = key; Value = value; }
    }

    public sealed class SysInfoResultMsg : IMessage
    {
        public int RequestId;
        public List<InfoItem> Items = new List<InfoItem>();
        public byte MessageType => MsgType.SysInfoResult;

        public void Write(PacketWriter w)
        {
            w.WriteInt(RequestId).WriteInt(Items.Count);
            foreach (var i in Items) w.WriteString(i.Key).WriteString(i.Value);
        }

        public static SysInfoResultMsg Read(PacketReader r)
        {
            var m = new SysInfoResultMsg { RequestId = r.ReadInt() };
            int n = r.ReadCount(10000);
            for (int i = 0; i < n; i++) m.Items.Add(new InfoItem(r.ReadString(), r.ReadString()));
            return m;
        }
    }

    public sealed class ProcListMsg : IRequest
    {
        public int RequestId { get; set; }
        public byte MessageType => MsgType.ProcList;
        public void Write(PacketWriter w) { w.WriteInt(RequestId); }
        public static ProcListMsg Read(PacketReader r) => new ProcListMsg { RequestId = r.ReadInt() };
    }

    public sealed class ProcInfo
    {
        public int Pid;
        public string Name = "";
        public string Title = "";
        public long MemoryBytes;
        public int SessionId;
        public double CpuPercent;
        public void Write(PacketWriter w) { w.WriteInt(Pid).WriteString(Name).WriteString(Title).WriteLong(MemoryBytes).WriteInt(SessionId).WriteDouble(CpuPercent); }
        public static ProcInfo Read(PacketReader r) => new ProcInfo { Pid = r.ReadInt(), Name = r.ReadString(), Title = r.ReadString(), MemoryBytes = r.ReadLong(), SessionId = r.ReadInt(), CpuPercent = r.ReadDouble() };
    }

    public sealed class ProcListResultMsg : IMessage
    {
        public int RequestId;
        public string Error;
        public List<ProcInfo> Processes = new List<ProcInfo>();
        public byte MessageType => MsgType.ProcListResult;

        public void Write(PacketWriter w)
        {
            w.WriteInt(RequestId).WriteString(Error).WriteInt(Processes.Count);
            foreach (var p in Processes) p.Write(w);
        }

        public static ProcListResultMsg Read(PacketReader r)
        {
            var m = new ProcListResultMsg { RequestId = r.ReadInt(), Error = r.ReadString() };
            int n = r.ReadCount(100000);
            for (int i = 0; i < n; i++) m.Processes.Add(ProcInfo.Read(r));
            return m;
        }
    }

    public sealed class ProcKillMsg : IRequest
    {
        public int RequestId { get; set; }
        public int Pid;
        public byte MessageType => MsgType.ProcKill;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteInt(Pid); }
        public static ProcKillMsg Read(PacketReader r) => new ProcKillMsg { RequestId = r.ReadInt(), Pid = r.ReadInt() };
    }

    public sealed class RunCommandMsg : IRequest
    {
        public int RequestId { get; set; }
        public string FileName = "";
        public string Arguments = "";
        public byte MessageType => MsgType.RunCommand;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteString(FileName).WriteString(Arguments); }
        public static RunCommandMsg Read(PacketReader r) => new RunCommandMsg { RequestId = r.ReadInt(), FileName = r.ReadString(), Arguments = r.ReadString() };
    }

    public sealed class SystemActionMsg : IRequest
    {
        public const byte CtrlAltDel = 1;
        public const byte Lock = 2;
        public const byte Logoff = 3;
        public const byte Restart = 4;
        public const byte Shutdown = 5;
        public const byte Sleep = 6;
        public int RequestId { get; set; }
        public byte Action;
        public byte MessageType => MsgType.SystemAction;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteByte(Action); }
        public static SystemActionMsg Read(PacketReader r) => new SystemActionMsg { RequestId = r.ReadInt(), Action = r.ReadByte() };
    }

    public sealed class ActionResultMsg : IMessage
    {
        public int RequestId;
        public bool Ok;
        public string Message = "";
        public byte MessageType => MsgType.ActionResult;
        public void Write(PacketWriter w) { w.WriteInt(RequestId).WriteBool(Ok).WriteString(Message); }
        public static ActionResultMsg Read(PacketReader r) => new ActionResultMsg { RequestId = r.ReadInt(), Ok = r.ReadBool(), Message = r.ReadString() };
        public static ActionResultMsg Success(int requestId, string message = "") => new ActionResultMsg { RequestId = requestId, Ok = true, Message = message };
        public static ActionResultMsg Fail(int requestId, string message) => new ActionResultMsg { RequestId = requestId, Ok = false, Message = message };
    }
}
