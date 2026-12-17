using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    internal static class SvcNative
    {
        public static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        public const int ErrorFileNotFound = 2;
        public const int ErrorPathNotFound = 3;
        public const int ErrorAccessDenied = 5;
        public const int ErrorInvalidParameter = 87;
        public const int ErrorBrokenPipe = 109;
        public const int ErrorSemTimeout = 121;
        public const int ErrorBadExeFormat = 193;
        public const int ErrorPipeBusy = 231;
        public const int ErrorInsufficientBuffer = 122;
        public const int ErrorNoToken = 1008;
        public const int ErrorServiceDoesNotExist = 1060;
        public const int ErrorServiceMarkedForDelete = 1072;
        public const int ErrorServiceExists = 1073;
        public const int ErrorCancelled = 1223;
        public const int ErrorNotAllAssigned = 1300;
        public const int ErrorInvalidOwner = 1307;
        public const int ErrorPrivilegeNotHeld = 1314;

        public const uint PipeAccessDuplex = 0x00000003;
        public const uint FileFlagOverlapped = 0x40000000;
        public const uint FileFlagFirstPipeInstance = 0x00080000;
        public const uint PipeTypeByte = 0x00000000;
        public const uint PipeReadModeByte = 0x00000000;
        public const uint PipeWait = 0x00000000;
        public const uint PipeRejectRemoteClients = 0x00000008;
        public const uint PipeUnlimitedInstances = 255;

        public const uint TokenQuery = 0x0008;
        public const uint TokenAdjustPrivileges = 0x0020;
        public const uint TokenAllAccess = 0x000F01FF;
        public const uint MaximumAllowed = 0x02000000;

        public const int SecurityImpersonation = 2;
        public const int TokenTypePrimary = 1;
        public const int TokenTypeImpersonation = 2;
        public const int TokenInformationSessionId = 12;

        public const uint SePrivilegeEnabled = 0x00000002;

        public const uint Synchronize = 0x00100000;
        public const uint ProcessTerminate = 0x0001;
        public const uint ProcessQueryLimitedInformation = 0x1000;

        public const uint CreateNewConsole = 0x00000010;
        public const uint CreateUnicodeEnvironment = 0x00000400;
        public const uint CreateNoWindow = 0x08000000;

        public const int StartfUseShowWindow = 0x00000001;
        public const short ShowWindowHide = 0;
        public const short ShowWindowNormal = 1;

        public const uint WaitObject0 = 0x00000000;
        public const uint WaitTimeout = 0x00000102;
        public const uint WaitInfinite = 0xFFFFFFFF;
        public const uint StillActive = 259;

        public const uint ScManagerConnect = 0x0001;
        public const uint ServiceQueryStatus = 0x0004;
        public const int ScStatusProcessInfo = 0;
        public const uint ServiceStateStopped = 1;
        public const uint ServiceStateStartPending = 2;
        public const uint ServiceStateStopPending = 3;
        public const uint ServiceStateRunning = 4;

        public const uint MoveFileReplaceExisting = 0x00000001;
        public const uint MoveFileDelayUntilReboot = 0x00000004;

        public const uint MessageBoxYesNo = 0x00000004;
        public const uint MessageBoxIconQuestion = 0x00000020;
        public const uint MessageBoxDefaultButton2 = 0x00000100;
        public const uint MessageBoxSetForeground = 0x00010000;
        public const uint MessageBoxTopMost = 0x00040000;
        public const uint DialogResultYes = 6;

        public const uint InvalidSessionId = 0xFFFFFFFF;

        public const uint ReadControl = 0x00020000;
        public const uint WriteDac = 0x00040000;
        public const uint WriteOwner = 0x00080000;
        public const uint FileReadAttributes = 0x00000080;
        public const uint FileShareAll = 0x00000007;
        public const uint OpenExisting = 3;
        public const uint FileFlagBackupSemantics = 0x02000000;
        public const uint FileFlagOpenReparsePoint = 0x00200000;
        public const uint InvalidFileAttributes = 0xFFFFFFFF;
        public const uint OwnerSecurityInformation = 0x00000001;
        public const uint DaclSecurityInformation = 0x00000004;
        public const uint GenericRead = 0x80000000;
        public const uint GenericWrite = 0x40000000;
        public const uint DeleteAccess = 0x00010000;
        public const uint FileShareRead = 0x00000001;
        public const uint FileShareDelete = 0x00000004;
        public const uint CreateNew = 1;
        public const uint FileAttributeNormal = 0x00000080;
        public const int FileDispositionInfoClass = 4;

        public const uint LoadLibrarySearchSystem32 = 0x00000800;
        public const uint LoadLibrarySearchDefaultDirs = 0x00001000;

        [StructLayout(LayoutKind.Sequential)]
        public struct SecurityAttributes
        {
            public int Length;
            public IntPtr SecurityDescriptor;
            public int InheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved;
            public IntPtr Desktop;
            public IntPtr Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Size;
            public IntPtr Reserved2;
            public IntPtr StdInput;
            public IntPtr StdOutput;
            public IntPtr StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ServiceStatusProcess
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
            public uint ProcessId;
            public uint ServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "WaitNamedPipeW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WaitNamedPipe(string name, uint timeoutMs);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateNamedPipeW")]
        public static extern IntPtr CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeoutMs, ref SecurityAttributes securityAttributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeClientSessionId(IntPtr pipe, out uint sessionId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeServerSessionId(IntPtr pipe, out uint sessionId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);

        [DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "MoveFileExW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "DeleteFileW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteFile(string fileName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "RemoveDirectoryW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RemoveDirectory(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFileAttributesW")]
        public static extern uint GetFileAttributes(string fileName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
        public static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint size);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetKernelObjectSecurity(SafeFileHandle handle, uint requestedInformation, byte[] descriptor, uint length, out uint lengthNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetKernelObjectSecurity(SafeFileHandle handle, uint securityInformation, byte[] descriptor);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenThreadToken(IntPtr thread, uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool openAsSelf, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DuplicateTokenEx(IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes, int impersonationLevel, int tokenType, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetTokenInformation(IntPtr token, int informationClass, ref uint information, uint informationLength);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool LookupPrivilegeValue(string systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges, ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessAsUserW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateProcessAsUser(IntPtr token, string applicationName, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
        public static extern IntPtr OpenSCManager(string machineName, string databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
        public static extern IntPtr OpenService(IntPtr serviceManager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, out ServiceStatusProcess buffer, int bufferSize, out int bytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyEnvironmentBlock(IntPtr environment);

        [DllImport("userenv.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetUserProfileDirectoryW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserProfileDirectory(IntPtr token, StringBuilder profileDirectory, ref uint size);

        [DllImport("userenv.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ExpandEnvironmentStringsForUserW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ExpandEnvironmentStringsForUser(IntPtr token, string source, StringBuilder destination, uint size);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "WTSSendMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSSendMessage(IntPtr server, uint sessionId, string title, uint titleLengthBytes, string message, uint messageLengthBytes, uint style, uint timeoutSeconds, out uint response, [MarshalAs(UnmanagedType.Bool)] bool wait);

        [DllImport("sas.dll", EntryPoint = "SendSAS")]
        public static extern void SendSAS([MarshalAs(UnmanagedType.Bool)] bool asUser);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetDefaultDllDirectories(uint directoryFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetDllDirectoryW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetDllDirectory(string path);

        public static void HardenDllSearch(bool includeApplicationDirectory)
        {
            try
            {
                if (!SetDllDirectory("")) Log.Warn("Không loại được thư mục hiện tại khỏi đường tìm DLL: " + LastErrorText());
            }
            catch (Exception ex)
            {
                Log.Warn("Không loại được thư mục hiện tại khỏi đường tìm DLL: " + ex.Message);
            }
            try
            {
                uint flags = includeApplicationDirectory ? LoadLibrarySearchDefaultDirs : LoadLibrarySearchSystem32;
                if (!SetDefaultDllDirectories(flags)) Log.Warn("Không giới hạn được thư mục tìm DLL: " + LastErrorText());
            }
            catch (EntryPointNotFoundException)
            {
                Log.Warn("Windows này không hỗ trợ giới hạn thư mục tìm DLL (SetDefaultDllDirectories)");
            }
            catch (Exception ex)
            {
                Log.Warn("Không giới hạn được thư mục tìm DLL: " + ex.Message);
            }
        }

        public static int CurrentSessionId
        {
            get
            {
                if (ProcessIdToSessionId(GetCurrentProcessId(), out uint session)) return (int)session;
                using (var p = Process.GetCurrentProcess()) return p.SessionId;
            }
        }

        public static string DescribeError(int code)
        {
            string text;
            try { text = new Win32Exception(code).Message; }
            catch { text = ""; }
            return string.IsNullOrWhiteSpace(text) ? "mã lỗi " + code : text.Trim() + " (mã lỗi " + code + ")";
        }

        public static string LastErrorText() => DescribeError(Marshal.GetLastWin32Error());

        public static void CloseIfValid(ref IntPtr handle)
        {
            IntPtr h = handle;
            handle = IntPtr.Zero;
            if (h != IntPtr.Zero && h != InvalidHandleValue) CloseHandle(h);
        }

        public static void EnablePrivileges(params string[] names)
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out IntPtr token))
            {
                Log.Warn("Không mở được token của tiến trình để bật đặc quyền: " + LastErrorText());
                return;
            }
            try
            {
                foreach (string name in names)
                {
                    if (!LookupPrivilegeValue(null, name, out Luid luid))
                    {
                        Log.Warn("Không tra được đặc quyền " + name + ": " + LastErrorText());
                        continue;
                    }
                    var tp = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
                    bool ok = AdjustTokenPrivileges(token, false, ref tp, (uint)Marshal.SizeOf(typeof(TokenPrivileges)), IntPtr.Zero, IntPtr.Zero);
                    int err = Marshal.GetLastWin32Error();
                    if (!ok || err == ErrorNotAllAssigned)
                        Log.Warn("Không bật được đặc quyền " + name + ": " + DescribeError(err));
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }

        public static bool QueryService(string serviceName, out bool installed, out uint state, out uint processId)
        {
            installed = false;
            state = 0;
            processId = 0;
            IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
            if (manager == IntPtr.Zero) return false;
            try
            {
                IntPtr service = OpenService(manager, serviceName, ServiceQueryStatus);
                if (service == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    return err == ErrorServiceDoesNotExist;
                }
                try
                {
                    installed = true;
                    if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out ServiceStatusProcess status, Marshal.SizeOf(typeof(ServiceStatusProcess)), out _))
                        return false;
                    state = status.CurrentState;
                    processId = status.ProcessId;
                    return true;
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static bool IsProcessAlive(IntPtr process)
        {
            if (process == IntPtr.Zero) return false;
            return WaitForSingleObject(process, 0) == WaitTimeout;
        }
    }
}
