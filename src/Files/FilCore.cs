using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RemoteDesk
{
    internal static class FilNative
    {
        public const int FindExInfoBasic = 1;
        public const int FindExSearchNameMatch = 0;
        public const int FindFirstExLargeFetch = 2;
        public const uint AttributeReadOnly = 0x1;
        public const uint AttributeHidden = 0x2;
        public const uint AttributeSystem = 0x4;
        public const uint AttributeDirectory = 0x10;
        public const uint AttributeReparsePoint = 0x400;
        public const uint ReparseTagNameSurrogate = 0x20000000;
        public const int MoveFileReplaceExisting = 0x1;
        public const int MoveFileCopyAllowed = 0x2;
        public const int ErrorFileNotFound = 2;
        public const int ErrorPathNotFound = 3;
        public const int ErrorNoMoreFiles = 18;
        public const int LvmSetItemState = 0x102B;
        public const int LvmGetHeader = 0x101F;
        public const int LvmScroll = 0x1014;
        public const int LvmGetTopIndex = 0x1027;
        public const int LvmGetCountPerPage = 0x1028;
        public const int HdmGetItem = 0x120B;
        public const int HdmSetItem = 0x120C;
        public const int HdiFormat = 0x0004;
        public const int HdfSortDown = 0x0200;
        public const int HdfSortUp = 0x0400;
        public const int LvisFocused = 0x0001;
        public const int LvisSelected = 0x0002;
        public const int LvisDropHilited = 0x0008;
        public const int EmSetCueBanner = 0x1501;
        public const int GwlStyle = -16;
        public const int WsHScroll = 0x00100000;
        public const uint FoDelete = 3;
        public const ushort FofSilent = 0x0004;
        public const ushort FofNoConfirmation = 0x0010;
        public const ushort FofAllowUndo = 0x0040;
        public const ushort FofNoErrorUi = 0x0400;
        public static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct FindData
        {
            public uint Attributes;
            public uint CreationLow;
            public uint CreationHigh;
            public uint AccessLow;
            public uint AccessHigh;
            public uint WriteLow;
            public uint WriteHigh;
            public uint SizeHigh;
            public uint SizeLow;
            public uint Reserved0;
            public uint Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string FileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string AlternateFileName;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ListViewItemState
        {
            public int Mask;
            public int Item;
            public int SubItem;
            public int State;
            public int StateMask;
            public IntPtr Text;
            public int TextMax;
            public int Image;
            public IntPtr Param;
            public int Indent;
            public int GroupId;
            public int Columns;
            public IntPtr ColumnList;
            public IntPtr ColumnFormats;
            public int Group;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HeaderItem
        {
            public int Mask;
            public int Cxy;
            public IntPtr Text;
            public IntPtr Bitmap;
            public int TextMax;
            public int Format;
            public IntPtr Param;
            public int Image;
            public int Order;
            public uint Type;
            public IntPtr Filter;
            public uint State;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct FileOperationWide
        {
            public IntPtr Window;
            public uint Function;
            public string From;
            public string To;
            public ushort Flags;
            public int AnyOperationsAborted;
            public IntPtr NameMappings;
            public string ProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        public struct FileOperationPacked
        {
            public IntPtr Window;
            public uint Function;
            public string From;
            public string To;
            public ushort Flags;
            public int AnyOperationsAborted;
            public IntPtr NameMappings;
            public string ProgressTitle;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string fileName, int infoLevel, out FindData data, int searchOp, IntPtr searchFilter, int additionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool FindNextFileW(IntPtr handle, out FindData data);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FindClose(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool MoveFileExW(string existingName, string newName, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeBytesForCaller, out ulong totalBytes, out ulong totalFreeBytes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumePathNameW(string fileName, StringBuilder volumePath, int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumeInformationW(string rootPath, StringBuilder volumeName, int volumeNameSize, out uint serialNumber, out uint maxComponentLength, out uint fileSystemFlags, StringBuilder fileSystemName, int fileSystemNameSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetThreadErrorMode(uint newMode, out uint oldMode);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid folderId, uint flags, IntPtr token, out IntPtr path);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string first, string second);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref ListViewItemState lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref HeaderItem lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        public static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        public static extern int FileOperation(ref FileOperationWide operation);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        public static extern int FileOperation(ref FileOperationPacked operation);

        public static void QuietCriticalErrors()
        {
            try { SetThreadErrorMode(0x0001 | 0x8000, out _); }
            catch (Exception) { }
        }
    }

    internal sealed class FilException : Exception
    {
        public FilException(string message) : base(message) { }
    }

    internal static class FilText
    {
        public const string NotAllowed = "Máy kia không cho phép truyền file";
        public const string Disconnected = "Mất kết nối với máy kia";
        public const string NoResponse = "Máy kia không phản hồi";
        public const string ServerStopped = "Máy kia đã dừng chức năng truyền file";
        public const string UserCancelled = "Người dùng đã hủy";

        public static string Win32(int code, string path)
        {
            string p = string.IsNullOrEmpty(path) ? "" : ": " + path;
            switch (code)
            {
                case 2: return "Không tìm thấy tệp" + p;
                case 3: return "Không tìm thấy thư mục" + p;
                case 5: return "Không có quyền truy cập" + p;
                case 15: return "Không tìm thấy ổ đĩa" + p;
                case 17: return "Không thể di chuyển sang ổ đĩa khác" + p;
                case 19: return "Ổ đĩa đang được bảo vệ chống ghi" + p;
                case 21: return "Ổ đĩa chưa sẵn sàng" + p;
                case 32:
                case 33: return "Tệp đang được chương trình khác sử dụng" + p;
                case 39:
                case 112: return "Ổ đĩa đã hết dung lượng trống";
                case 53:
                case 59:
                case 64:
                case 67: return "Lỗi mạng khi truy cập" + p;
                case 80:
                case 183: return "Đã có tệp hoặc thư mục trùng tên" + p;
                case 123:
                case 161: return "Tên hoặc đường dẫn không hợp lệ" + p;
                case 145: return "Thư mục không trống" + p;
                case 206: return "Tên hoặc đường dẫn quá dài" + p;
                case 223: return "Tệp quá lớn so với định dạng của ổ đĩa đích (FAT32 chỉ hỗ trợ tệp tối đa 4 GB)";
                case 267: return "Không phải thư mục" + p;
                case 1155: return "Chưa có ứng dụng nào để mở loại tệp này" + p;
                case 1223: return "Thao tác đã bị hủy";
                case 1392: return "Tệp hoặc thư mục bị hỏng, không đọc được" + p;
                default: return new Win32Exception(code).Message + p;
            }
        }

        public static string Describe(Exception ex, string path)
        {
            while (ex is AggregateException ag && ag.InnerException != null) ex = ag.InnerException;
            if (ex == null) return "Lỗi không xác định";
            if (ex is FilException) return ex.Message;
            string p = string.IsNullOrEmpty(path) ? "" : ": " + path;
            if (ex is UnauthorizedAccessException) return "Không có quyền truy cập" + p;
            if (ex is FileNotFoundException) return "Không tìm thấy tệp" + p;
            if (ex is DirectoryNotFoundException) return "Không tìm thấy thư mục" + p;
            if (ex is DriveNotFoundException) return "Không tìm thấy ổ đĩa" + p;
            if (ex is PathTooLongException) return "Tên hoặc đường dẫn quá dài" + p;
            if (ex is ArgumentException || ex is NotSupportedException) return "Đường dẫn không hợp lệ" + p;
            if (ex is TimeoutException) return NoResponse;
            if (ex is OperationCanceledException) return "Thao tác đã bị hủy";
            if (ex is Win32Exception w) return Win32(w.NativeErrorCode, path);
            if (ex is IOException io)
            {
                uint hr = unchecked((uint)io.HResult);
                if ((hr & 0xFFFF0000u) == 0x80070000u) return Win32((int)(hr & 0xFFFFu), path);
                return "Lỗi đọc/ghi tệp" + p + " (" + io.Message + ")";
            }
            return ex.Message;
        }

        public static string Remote(Exception ex)
        {
            while (ex is AggregateException ag && ag.InnerException != null) ex = ag.InnerException;
            if (ex == null) return "Lỗi không xác định";
            if (ex is TimeoutException) return NoResponse;
            if (ex is OperationCanceledException) return "Thao tác đã bị hủy";
            if (ex is ProtocolException) return "Phản hồi không hợp lệ từ máy kia";
            if (ex is IOException) return string.IsNullOrEmpty(ex.Message) ? Disconnected : ex.Message;
            return ex.Message;
        }

        public static int ErrorCode(Exception ex)
        {
            uint hr = unchecked((uint)ex.HResult);
            return (hr & 0xFFFF0000u) == 0x80070000u ? (int)(hr & 0xFFFFu) : 0;
        }
    }

    internal static class FilPath
    {
        public const string PartSuffix = ".rdpart";
        private const int LongPathThreshold = 240;
        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
        private static readonly char[] Separators = { '\\', '/' };
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static bool IsValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 255) return false;
            if (name == "." || name == "..") return false;
            if (name.IndexOfAny(InvalidNameChars) >= 0) return false;
            char last = name[name.Length - 1];
            if (last == ' ' || last == '.') return false;
            int dot = name.IndexOf('.');
            string stem = (dot >= 0 ? name.Substring(0, dot) : name).TrimEnd(' ');
            return !ReservedNames.Contains(stem);
        }

        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new FilException("Đường dẫn trống");
            string p = path.Trim().Replace('/', '\\');
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
            if (p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
                throw new FilException("Đường dẫn không hợp lệ: " + path);
            if (p.Length == 2 && IsDriveLetter(p[0]) && p[1] == ':') p += "\\";
            bool isDrive = p.Length >= 3 && IsDriveLetter(p[0]) && p[1] == ':' && p[2] == '\\';
            bool isUnc = p.Length > 2 && p[0] == '\\' && p[1] == '\\' && p[2] != '\\';
            if (!isDrive && !isUnc) throw new FilException("Cần đường dẫn đầy đủ, ví dụ C:\\Thư mục: " + path);
            string full;
            try { full = Path.GetFullPath(p); }
            catch (Exception) { throw new FilException("Đường dẫn không hợp lệ: " + path); }
            full = TrimTrailingSeparator(full);
            string root = SafeRoot(full);
            string rest = full.Length > root.Length ? full.Substring(root.Length) : "";
            foreach (var segment in rest.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!IsValidName(segment)) throw new FilException("Tên không hợp lệ trong đường dẫn: " + segment);
            }
            return full;
        }

        public static string TrimTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path)) return path ?? "";
            string root = SafeRoot(path);
            int end = path.Length;
            while (end > root.Length && end > 0 && (path[end - 1] == '\\' || path[end - 1] == '/')) end--;
            return end == path.Length ? path : path.Substring(0, end);
        }

        public static string SafeRoot(string path)
        {
            try { return Path.GetPathRoot(path) ?? ""; }
            catch (Exception) { return ""; }
        }

        public static bool IsRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string root = TrimTrailingSeparator(SafeRoot(path));
            return root.Length > 0 && string.Equals(root, TrimTrailingSeparator(path), StringComparison.OrdinalIgnoreCase);
        }

        public static string Parent(string path)
        {
            if (string.IsNullOrEmpty(path) || IsRoot(path)) return "";
            try { return Path.GetDirectoryName(TrimTrailingSeparator(path)) ?? ""; }
            catch (Exception) { return ""; }
        }

        public static string Leaf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string t = TrimTrailingSeparator(path);
            int i = t.LastIndexOfAny(Separators);
            return i >= 0 && i < t.Length - 1 ? t.Substring(i + 1) : t;
        }

        public static string Join(string directory, string name)
        {
            if (string.IsNullOrEmpty(directory)) return name ?? "";
            if (string.IsNullOrEmpty(name)) return directory;
            char last = directory[directory.Length - 1];
            return last == '\\' || last == '/' ? directory + name : directory + "\\" + name;
        }

        public static string Child(string directory, string name)
        {
            if (!IsValidName(name)) throw new FilException("Tên không hợp lệ: " + name);
            return Join(directory, name);
        }

        public static string CombineRelative(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative)) throw new FilException("Đường dẫn tương đối trống");
            string result = root;
            int count = 0;
            foreach (var segment in relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!IsValidName(segment)) throw new FilException("Tên không hợp lệ: " + segment);
                result = Join(result, segment);
                count++;
            }
            if (count == 0) throw new FilException("Đường dẫn tương đối không hợp lệ: " + relative);
            return result;
        }

        public static bool TryRelative(string root, string full, out string relative)
        {
            relative = null;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(full)) return false;
            string r = TrimTrailingSeparator(root);
            if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return false;
            string rest = full.Substring(r.Length);
            if (rest.Length == 0) return false;
            bool rootEndsWithSeparator = r.EndsWith("\\", StringComparison.Ordinal);
            if (!rootEndsWithSeparator && rest[0] != '\\') return false;
            relative = rest.TrimStart('\\');
            return relative.Length > 0;
        }

        public static string Io(string path)
        {
            if (path == null || path.Length < LongPathThreshold || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        public static string NextFreeName(string fullPath)
        {
            string directory = Parent(fullPath);
            string name = Leaf(fullPath);
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name;
            string extension = dot > 0 ? name.Substring(dot) : "";
            for (int i = 1; i <= 9999; i++)
            {
                string candidate = Join(directory, stem + " (" + i + ")" + extension);
                if (!FilFs.Exists(candidate)) return candidate;
            }
            throw new FilException("Không tìm được tên trống cho: " + name);
        }

        public static bool IsPartFile(string name) => name != null && name.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase);

        private static bool IsDriveLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }

    internal struct FilRawEntry
    {
        public string Name;
        public uint Attributes;
        public long Size;
        public long ModifiedUtcTicks;
        public uint ReparseTag;

        public bool IsDirectory => (Attributes & FilNative.AttributeDirectory) != 0;
        public bool IsReparsePoint => (Attributes & FilNative.AttributeReparsePoint) != 0;
        public bool IsLink => IsReparsePoint && (ReparseTag & FilNative.ReparseTagNameSurrogate) != 0;
        public bool IsProtectedSystem => (Attributes & (FilNative.AttributeHidden | FilNative.AttributeSystem)) == (FilNative.AttributeHidden | FilNative.AttributeSystem);
    }

    internal static class FilFs
    {
        public const string NameDesktop = "Desktop";
        public const string NameDocuments = "Tài liệu";
        public const string NameDownloads = "Tải xuống";
        private const string DownloadsShellFolder = "{374DE290-123F-4565-9164-39C4925E467B}";
        private static readonly Guid DownloadsFolderId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        private static readonly long MaxFileTime = DateTime.MaxValue.ToFileTimeUtc();
        private static readonly long MinValidTicks = new DateTime(1601, 1, 2, 0, 0, 0, DateTimeKind.Utc).Ticks;
        private static volatile bool _logicalCompareUnavailable;

        public static bool Exists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string io = FilPath.Io(path);
            return File.Exists(io) || Directory.Exists(io);
        }

        public static bool DirectoryExists(string path) => !string.IsNullOrEmpty(path) && Directory.Exists(FilPath.Io(path));

        public static bool FileExists(string path) => !string.IsNullOrEmpty(path) && File.Exists(FilPath.Io(path));

        public static int CompareNames(string first, string second)
        {
            if (!_logicalCompareUnavailable)
            {
                try { return FilNative.StrCmpLogicalW(first ?? "", second ?? ""); }
                catch (Exception) { _logicalCompareUnavailable = true; }
            }
            return string.Compare(first, second, StringComparison.CurrentCultureIgnoreCase);
        }

        public static void SortEntries(List<FsEntry> entries)
        {
            entries.Sort((x, y) =>
            {
                bool cx = x.Kind != FsEntry.KindFile;
                bool cy = y.Kind != FsEntry.KindFile;
                if (cx != cy) return cx ? -1 : 1;
                return CompareNames(x.Name, y.Name);
            });
        }

        public static bool IsValidTicks(long ticks) => ticks > MinValidTicks && ticks < DateTime.MaxValue.Ticks;

        public static long SafeTicks(DateTime utc)
        {
            long t = utc.Ticks;
            return IsValidTicks(t) ? t : 0;
        }

        public static int ReadDirectory(string directory, List<FilRawEntry> output)
        {
            FilNative.QuietCriticalErrors();
            string pattern = FilPath.Io(FilPath.Join(directory, "*"));
            IntPtr handle = FilNative.FindFirstFileExW(pattern, FilNative.FindExInfoBasic, out var data, FilNative.FindExSearchNameMatch, IntPtr.Zero, FilNative.FindFirstExLargeFetch);
            if (handle == FilNative.InvalidHandle)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == FilNative.ErrorFileNotFound) return DirectoryExists(directory) ? 0 : FilNative.ErrorPathNotFound;
                return error == 0 ? FilNative.ErrorPathNotFound : error;
            }
            try
            {
                do
                {
                    string name = data.FileName;
                    if (string.IsNullOrEmpty(name) || name == "." || name == "..") continue;
                    output.Add(new FilRawEntry
                    {
                        Name = name,
                        Attributes = data.Attributes,
                        Size = ((long)data.SizeHigh << 32) | data.SizeLow,
                        ModifiedUtcTicks = FileTimeToTicks(data.WriteHigh, data.WriteLow),
                        ReparseTag = (data.Attributes & FilNative.AttributeReparsePoint) != 0 ? data.Reserved0 : 0
                    });
                }
                while (FilNative.FindNextFileW(handle, out data));
                int last = Marshal.GetLastWin32Error();
                if (last != FilNative.ErrorNoMoreFiles && last != 0) return last;
            }
            finally
            {
                FilNative.FindClose(handle);
            }
            return 0;
        }

        public static FsEntry ToEntry(string directory, FilRawEntry raw)
        {
            return new FsEntry
            {
                Name = raw.Name,
                FullPath = FilPath.Join(directory, raw.Name),
                Kind = raw.IsDirectory ? FsEntry.KindDirectory : FsEntry.KindFile,
                Size = raw.IsDirectory ? 0 : raw.Size,
                ModifiedUtcTicks = raw.ModifiedUtcTicks
            };
        }

        public static string ListError(int code, string path)
        {
            switch (code)
            {
                case 2:
                case 3:
                case 123:
                case 161: return "Không tìm thấy thư mục: " + path;
                case 5: return "Không có quyền truy cập thư mục: " + path;
                case 21: return "Ổ đĩa chưa sẵn sàng: " + path;
                case 267: return "Đây không phải là thư mục: " + path;
                default: return FilText.Win32(code, path);
            }
        }

        public static List<FsEntry> ListDirectory(string path)
        {
            var raw = new List<FilRawEntry>();
            int error = ReadDirectory(path, raw);
            if (error != 0) throw new FilException(ListError(error, path));
            var list = new List<FsEntry>(raw.Count);
            foreach (var r in raw)
            {
                if (r.IsProtectedSystem) continue;
                if (!r.IsDirectory && FilPath.IsPartFile(r.Name)) continue;
                list.Add(ToEntry(path, r));
            }
            SortEntries(list);
            return list;
        }

        public static List<FsEntry> ListRecursive(string root, int maxEntries, long maxBytes, CancellationToken cancel, out string warning)
        {
            warning = null;
            var result = new List<FsEntry>();
            var raw = new List<FilRawEntry>();
            var pending = new Stack<string>();
            var subdirectories = new List<string>();
            pending.Push(root);
            bool first = true;
            bool truncated = false;
            long bytes = 0;
            int inaccessible = 0;
            string firstInaccessible = null;
            while (pending.Count > 0 && !truncated)
            {
                cancel.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                raw.Clear();
                int error = ReadDirectory(directory, raw);
                if (error != 0)
                {
                    if (first) throw new FilException(ListError(error, directory));
                    inaccessible++;
                    if (firstInaccessible == null) firstInaccessible = directory;
                    continue;
                }
                first = false;
                subdirectories.Clear();
                foreach (var r in raw)
                {
                    if (r.IsProtectedSystem) continue;
                    if (r.IsDirectory && r.IsLink) continue;
                    if (!r.IsDirectory && FilPath.IsPartFile(r.Name)) continue;
                    var entry = ToEntry(directory, r);
                    long cost = 48 + Encoding.UTF8.GetByteCount(entry.Name) + Encoding.UTF8.GetByteCount(entry.FullPath);
                    if (result.Count >= maxEntries || bytes + cost > maxBytes)
                    {
                        truncated = true;
                        break;
                    }
                    bytes += cost;
                    result.Add(entry);
                    if (r.IsDirectory) subdirectories.Add(entry.FullPath);
                }
                for (int i = subdirectories.Count - 1; i >= 0; i--) pending.Push(subdirectories[i]);
            }
            var notes = new List<string>();
            if (truncated) notes.Add("Thư mục quá lớn, chỉ liệt kê được " + result.Count.ToString("N0") + " mục đầu tiên");
            if (inaccessible > 0) notes.Add("Không truy cập được " + inaccessible + " thư mục con (ví dụ: " + firstInaccessible + ")");
            if (notes.Count > 0) warning = string.Join("; ", notes);
            return result;
        }

        public static void EnsureDirectory(string path)
        {
            string io = FilPath.Io(path);
            if (Directory.Exists(io)) return;
            if (File.Exists(io)) throw new FilException("Đã có tệp trùng tên với thư mục: " + path);
            Directory.CreateDirectory(io);
        }

        public static void Delete(string path)
        {
            FilNative.QuietCriticalErrors();
            string io = FilPath.Io(path);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(io); }
            catch (FileNotFoundException) { throw new FilException("Không tìm thấy: " + path); }
            catch (DirectoryNotFoundException) { throw new FilException("Không tìm thấy: " + path); }
            if ((attributes & FileAttributes.Directory) == 0)
            {
                DeleteFile(path);
                return;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                RemoveDirectory(path);
                return;
            }
            var directories = new List<string>();
            var pending = new Stack<string>();
            var raw = new List<FilRawEntry>();
            int failures = 0;
            string firstError = null;
            pending.Push(path);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                directories.Add(directory);
                raw.Clear();
                int error = ReadDirectory(directory, raw);
                if (error != 0)
                {
                    failures++;
                    if (firstError == null) firstError = FilText.Win32(error, directory);
                    continue;
                }
                foreach (var r in raw)
                {
                    string child = FilPath.Join(directory, r.Name);
                    try
                    {
                        if (r.IsDirectory)
                        {
                            if (r.IsReparsePoint) RemoveDirectory(child);
                            else pending.Push(child);
                        }
                        else
                        {
                            DeleteFile(child);
                        }
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        if (firstError == null) firstError = FilText.Describe(ex, child);
                    }
                }
            }
            for (int i = directories.Count - 1; i >= 0; i--)
            {
                try
                {
                    RemoveDirectory(directories[i]);
                }
                catch (Exception ex)
                {
                    if (failures > 0 && FilText.ErrorCode(ex) == 145) continue;
                    failures++;
                    if (firstError == null) firstError = FilText.Describe(ex, directories[i]);
                }
            }
            if (failures > 0) throw new FilException("Không xóa được " + failures + " mục. " + firstError);
        }

        public static void Move(string from, string to)
        {
            if (!Exists(from)) throw new FilException("Không tìm thấy: " + from);
            if (string.Equals(from, to, StringComparison.Ordinal)) return;
            bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && Exists(to)) throw new FilException("Đã có tệp hoặc thư mục trùng tên: " + FilPath.Leaf(to));
            if (!FilNative.MoveFileExW(FilPath.Io(from), FilPath.Io(to), FilNative.MoveFileCopyAllowed))
                throw new FilException(FilText.Win32(Marshal.GetLastWin32Error(), to));
        }

        public static void EnsureSpace(string directory, long size)
        {
            if (size <= 0 || string.IsNullOrEmpty(directory)) return;
            string d = FilPath.Io(FilPath.Join(directory, ""));
            if (!d.EndsWith("\\", StringComparison.Ordinal)) d += "\\";
            try
            {
                if (FilNative.GetDiskFreeSpaceExW(d, out ulong free, out _, out _) && (ulong)size > free)
                    throw new FilException("Không đủ dung lượng trống trên ổ đĩa đích (cần " + Fmt.Bytes(size) + ", còn trống " + Fmt.Bytes((long)Math.Min(free, (ulong)long.MaxValue)) + ")");
            }
            catch (FilException) { throw; }
            catch (Exception) { }
            if (size >= 4294967296L)
            {
                string fileSystem = FileSystemName(d);
                if (fileSystem != null && fileSystem.StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
                    throw new FilException("Ổ đĩa đích dùng định dạng " + fileSystem + " nên không lưu được tệp lớn hơn 4 GB");
            }
        }

        public static List<FsEntry> ListRoots(string userProfileDir)
        {
            var list = ListSpecial(userProfileDir);
            list.AddRange(ListDrives(null));
            return list;
        }

        public static List<string> SpecialFolderPaths(string userProfileDir)
        {
            var paths = new List<string>();
            foreach (var entry in ListSpecial(userProfileDir)) paths.Add(entry.FullPath);
            return paths;
        }

        public static List<FsEntry> ListSpecial(string userProfileDir)
        {
            var list = new List<FsEntry>();
            string profile = string.IsNullOrWhiteSpace(userProfileDir) ? null : FilPath.TrimTrailingSeparator(userProfileDir.Trim());
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddSpecial(list, seen, NameDesktop, ResolveSpecial(profile, "Desktop", "Desktop", Environment.SpecialFolder.DesktopDirectory, null));
            AddSpecial(list, seen, NameDocuments, ResolveSpecial(profile, "Personal", "Documents", Environment.SpecialFolder.MyDocuments, null));
            AddSpecial(list, seen, NameDownloads, ResolveSpecial(profile, DownloadsShellFolder, "Downloads", null, DownloadsFolderId));
            return list;
        }

        public static string DriveTypeText(DriveType type)
        {
            switch (type)
            {
                case DriveType.Fixed: return "Ổ đĩa cục bộ";
                case DriveType.Removable: return "Ổ di động";
                case DriveType.Network: return "Ổ mạng";
                case DriveType.CDRom: return "Ổ CD/DVD";
                case DriveType.Ram: return "Ổ RAM";
                default: return "Ổ đĩa";
            }
        }

        private static long FileTimeToTicks(uint high, uint low)
        {
            long fileTime = ((long)high << 32) | low;
            if (fileTime <= 0 || fileTime >= MaxFileTime) return 0;
            try { return DateTime.FromFileTimeUtc(fileTime).Ticks; }
            catch (ArgumentOutOfRangeException) { return 0; }
        }

        private static void DeleteFile(string path)
        {
            string io = FilPath.Io(path);
            var attributes = File.GetAttributes(io);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(io, attributes & ~FileAttributes.ReadOnly);
            File.Delete(io);
        }

        private static void RemoveDirectory(string path)
        {
            string io = FilPath.Io(path);
            try
            {
                var attributes = File.GetAttributes(io);
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(io, attributes & ~FileAttributes.ReadOnly);
            }
            catch (Exception) { }
            Directory.Delete(io, false);
        }

        private static string FileSystemName(string directory)
        {
            try
            {
                var volume = new StringBuilder(1024);
                if (!FilNative.GetVolumePathNameW(directory, volume, volume.Capacity)) return null;
                var name = new StringBuilder(64);
                if (!FilNative.GetVolumeInformationW(volume.ToString(), null, 0, out _, out _, out _, name, name.Capacity)) return null;
                return name.ToString();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void AddSpecial(List<FsEntry> list, HashSet<string> seen, string name, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string full = FilPath.TrimTrailingSeparator(Path.GetFullPath(path));
                if (!seen.Add(full) || !Directory.Exists(FilPath.Io(full))) return;
                list.Add(new FsEntry { Name = name, FullPath = full, Kind = FsEntry.KindSpecial });
            }
            catch (Exception) { }
        }

        private static string ResolveSpecial(string profile, string shellFolderValue, string folderName, Environment.SpecialFolder? special, Guid? knownFolder)
        {
            try
            {
                if (profile == null)
                {
                    if (knownFolder.HasValue)
                    {
                        string known = KnownFolderPath(knownFolder.Value);
                        if (!string.IsNullOrEmpty(known) && Directory.Exists(known)) return known;
                    }
                    if (special.HasValue)
                    {
                        string sp = Environment.GetFolderPath(special.Value);
                        if (!string.IsNullOrEmpty(sp) && Directory.Exists(sp)) return sp;
                    }
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (string.IsNullOrEmpty(home)) return null;
                    string fallback = Path.Combine(home, folderName);
                    return Directory.Exists(fallback) ? fallback : null;
                }
                string fromRegistry = UserShellFolder(profile, shellFolderValue);
                if (!string.IsNullOrEmpty(fromRegistry) && Directory.Exists(fromRegistry)) return fromRegistry;
                string direct = Path.Combine(profile, folderName);
                if (Directory.Exists(direct)) return direct;
                foreach (var oneDrive in Directory.GetDirectories(profile, "OneDrive*"))
                {
                    string candidate = Path.Combine(oneDrive, folderName);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }
            catch (Exception) { }
            return null;
        }

        private static string KnownFolderPath(Guid id)
        {
            IntPtr pointer = IntPtr.Zero;
            try
            {
                if (FilNative.SHGetKnownFolderPath(id, 0, IntPtr.Zero, out pointer) == 0 && pointer != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pointer);
            }
            catch (Exception) { }
            finally
            {
                if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
            }
            return null;
        }

        private static string UserShellFolder(string profile, string valueName)
        {
            try
            {
                string sid = ProfileSid(profile);
                if (sid == null) return null;
                using (var key = Registry.Users.OpenSubKey(sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    var raw = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    string expanded = ReplaceIgnoreCase(raw.Trim(), "%USERPROFILE%", profile);
                    if (expanded.IndexOf('%') >= 0) return null;
                    return expanded;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string ProfileSid(string profile)
        {
            using (var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
            {
                if (list == null) return null;
                foreach (var sid in list.GetSubKeyNames())
                {
                    using (var key = list.OpenSubKey(sid))
                    {
                        var image = key?.GetValue("ProfileImagePath") as string;
                        if (image != null && string.Equals(FilPath.TrimTrailingSeparator(image.Trim()), profile, StringComparison.OrdinalIgnoreCase)) return sid;
                    }
                }
            }
            return null;
        }

        private static string ReplaceIgnoreCase(string text, string token, string value)
        {
            int index = text.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return text;
            return text.Substring(0, index) + value + text.Substring(index + token.Length);
        }

        public static List<FsEntry> ListDrives(Action<Action> run)
        {
            if (run == null) run = action => action();
            var list = new List<FsEntry>();
            DriveInfo[] drives = null;
            Exception failure = null;
            run(() =>
            {
                try { drives = DriveInfo.GetDrives(); }
                catch (Exception ex) { failure = ex; }
            });
            if (drives == null)
            {
                Log.Warn("Không liệt kê được ổ đĩa: " + (failure == null ? "" : failure.Message));
                return list;
            }
            string systemRoot = null;
            try { systemRoot = Path.GetPathRoot(Environment.SystemDirectory); }
            catch (Exception) { }
            var tasks = new Task<FsEntry>[drives.Length];
            for (int i = 0; i < drives.Length; i++)
            {
                var drive = drives[i];
                tasks[i] = Task.Run(() =>
                {
                    FsEntry entry = null;
                    run(() => entry = DescribeDrive(drive, systemRoot));
                    return entry;
                });
            }
            try { Task.WaitAll(tasks, 4000); }
            catch (Exception) { }
            Exception refused = null;
            foreach (var t in tasks)
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != null) list.Add(t.Result);
                else if (t.IsFaulted && refused == null) refused = t.Exception?.InnerException;
            }
            if (refused != null) ExceptionDispatchInfo.Capture(refused).Throw();
            return list;
        }

        private static FsEntry DescribeDrive(DriveInfo drive, string systemRoot)
        {
            try
            {
                FilNative.QuietCriticalErrors();
                if (!drive.IsReady) return null;
                string root = drive.Name;
                string label = null;
                try { label = drive.VolumeLabel; }
                catch (Exception) { }
                string description;
                if (!string.IsNullOrWhiteSpace(label)) description = label.Trim();
                else if (systemRoot != null && string.Equals(root, systemRoot, StringComparison.OrdinalIgnoreCase)) description = "Windows";
                else description = DriveTypeText(drive.DriveType);
                long free = 0;
                try { free = drive.AvailableFreeSpace; }
                catch (Exception) { }
                return new FsEntry { Name = root + " (" + description + ")", FullPath = root, Kind = FsEntry.KindDrive, Size = free };
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    internal sealed class FilWriteTarget
    {
        private FileStream _stream;
        private readonly string _writePath;
        private readonly bool _replaceExisting;
        private bool _finished;

        private FilWriteTarget(string finalPath, string writePath, FileStream stream, bool replaceExisting)
        {
            FinalPath = finalPath;
            _writePath = writePath;
            _stream = stream;
            _replaceExisting = replaceExisting;
        }

        public string FinalPath { get; }
        public string WritePath => _writePath;
        public long Written { get; private set; }

        public static FilWriteTarget Open(string requestedPath, byte conflict, long size, out bool skipped, out string resolvedPath)
        {
            skipped = false;
            string path = FilPath.Normalize(requestedPath);
            resolvedPath = path;
            if (FilPath.IsRoot(path)) throw new FilException("Đường dẫn đích không hợp lệ: " + requestedPath);
            string directory = FilPath.Parent(path);
            if (string.IsNullOrEmpty(directory)) throw new FilException("Đường dẫn đích không hợp lệ: " + requestedPath);
            FilFs.EnsureDirectory(directory);
            if (conflict == FileUploadMsg.ConflictSkip && FilFs.Exists(path))
            {
                skipped = true;
                return null;
            }
            FilFs.EnsureSpace(directory, size);
            string candidate = path;
            for (int attempt = 0; attempt < 64; attempt++)
            {
                if (FilFs.Exists(candidate))
                {
                    if (conflict == FileUploadMsg.ConflictSkip)
                    {
                        skipped = true;
                        resolvedPath = candidate;
                        return null;
                    }
                    if (conflict == FileUploadMsg.ConflictOverwrite)
                    {
                        if (FilFs.DirectoryExists(candidate)) throw new FilException("Đã có thư mục trùng tên, không thể ghi đè: " + candidate);
                        string temp = FilPath.Join(directory, "~" + FilPath.Leaf(candidate) + "." + IdGen.RandomHex(4) + FilPath.PartSuffix);
                        var tempStream = TryCreateNew(temp, out _);
                        if (tempStream == null) continue;
                        resolvedPath = candidate;
                        return new FilWriteTarget(candidate, temp, tempStream, true);
                    }
                    candidate = FilPath.NextFreeName(path);
                    continue;
                }
                var stream = TryCreateNew(candidate, out bool alreadyExists);
                if (stream != null)
                {
                    resolvedPath = candidate;
                    return new FilWriteTarget(candidate, candidate, stream, false);
                }
                if (!alreadyExists) break;
            }
            throw new FilException("Không tạo được tệp: " + path);
        }

        public void Write(byte[] data, int offset, int count)
        {
            if (_finished || _stream == null) throw new FilException("Tệp đích đã đóng");
            if (count <= 0) return;
            _stream.Write(data, offset, count);
            Written += count;
        }

        public void Commit(long modifiedUtcTicks)
        {
            if (_finished) return;
            try
            {
                _stream.Flush();
                _stream.Dispose();
                _stream = null;
                if (_replaceExisting) ReplaceFinal();
            }
            catch (Exception)
            {
                Abort();
                throw;
            }
            _finished = true;
            if (FilFs.IsValidTicks(modifiedUtcTicks))
            {
                try { File.SetLastWriteTimeUtc(FilPath.Io(FinalPath), new DateTime(modifiedUtcTicks, DateTimeKind.Utc)); }
                catch (Exception) { }
            }
        }

        public void Abort()
        {
            string error = Discard();
            if (error != null) Log.Warn("Không xóa được tệp tạm " + _writePath + ": " + error);
        }

        public string Discard()
        {
            if (_finished) return null;
            _finished = true;
            Release();
            try
            {
                string io = FilPath.Io(_writePath);
                if (File.Exists(io))
                {
                    var attributes = File.GetAttributes(io);
                    if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(io, FileAttributes.Normal);
                    File.Delete(io);
                }
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public void Release()
        {
            var stream = _stream;
            _stream = null;
            if (stream == null) return;
            try { stream.Dispose(); }
            catch (Exception) { }
        }

        private void ReplaceFinal()
        {
            string finalIo = FilPath.Io(FinalPath);
            const FileAttributes blocking = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
            FileAttributes original = 0;
            bool cleared = false;
            if (File.Exists(finalIo))
            {
                original = File.GetAttributes(finalIo);
                if ((original & blocking) != 0)
                {
                    var cleaned = original & ~blocking;
                    File.SetAttributes(finalIo, cleaned == 0 ? FileAttributes.Normal : cleaned);
                    cleared = true;
                }
            }
            if (FilNative.MoveFileExW(FilPath.Io(_writePath), finalIo, FilNative.MoveFileReplaceExisting)) return;
            int code = Marshal.GetLastWin32Error();
            if (cleared)
            {
                try { File.SetAttributes(finalIo, original); }
                catch (Exception) { }
            }
            throw new FilException(FilText.Win32(code, FinalPath));
        }

        private static FileStream TryCreateNew(string path, out bool alreadyExists)
        {
            alreadyExists = false;
            try
            {
                return new FileStream(FilPath.Io(path), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.None);
            }
            catch (IOException ex) when (FilText.ErrorCode(ex) == 80 || FilText.ErrorCode(ex) == 183)
            {
                alreadyExists = true;
                return null;
            }
        }
    }

    internal sealed class FilWorker
    {
        private readonly string _name;
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();
        private Thread _thread;
        private bool _stopping;

        public FilWorker(string name)
        {
            _name = name;
        }

        public bool Post(Action action)
        {
            if (action == null) return false;
            lock (_lock)
            {
                if (_stopping) return false;
                _queue.Enqueue(action);
                if (_thread == null) StartThread();
                else Monitor.Pulse(_lock);
            }
            return true;
        }

        public void Stop(Action finalAction, int joinTimeoutMs)
        {
            Thread thread;
            lock (_lock)
            {
                if (_stopping) return;
                _stopping = true;
                _queue.Clear();
                if (finalAction != null)
                {
                    _queue.Enqueue(finalAction);
                    if (_thread == null) StartThread();
                }
                Monitor.PulseAll(_lock);
                thread = _thread;
            }
            if (thread != null && thread != Thread.CurrentThread && joinTimeoutMs > 0)
            {
                try { thread.Join(joinTimeoutMs); }
                catch (Exception) { }
            }
        }

        private void StartThread()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = _name };
            _thread.Start();
        }

        private void Run()
        {
            FilNative.QuietCriticalErrors();
            while (true)
            {
                Action next;
                lock (_lock)
                {
                    while (_queue.Count == 0 && !_stopping) Monitor.Wait(_lock);
                    if (_queue.Count == 0) return;
                    next = _queue.Dequeue();
                }
                try
                {
                    next();
                }
                catch (Exception ex)
                {
                    Log.Error("Lỗi trong luồng " + _name, ex);
                }
            }
        }
    }

    internal static class FilWire
    {
        public static bool SendChunk(IMessageChannel channel, int transferId, long offset, byte[] data, int count)
        {
            if (channel == null || !channel.IsOpen) return false;
            var message = new FileChunkMsg { TransferId = transferId, Offset = offset, Data = data, DataOffset = 0, DataCount = count };
            var writer = new PacketWriter(16 + count);
            message.Write(writer);
            byte[] body = writer.Length == writer.InternalBuffer.Length ? writer.InternalBuffer : writer.ToArray();
            try
            {
                channel.Send(MsgType.FileChunk, body, SendPriority.Low);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Không gửi được dữ liệu tệp: " + ex.Message);
                return false;
            }
        }

        public static int ReadFully(Stream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
    }
}
