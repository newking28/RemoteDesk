using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteDesk
{
    internal static class HostNative
    {
        public const uint InputMouse = 0;
        public const uint InputKeyboard = 1;

        public const uint MouseEventMove = 0x0001;
        public const uint MouseEventLeftDown = 0x0002;
        public const uint MouseEventLeftUp = 0x0004;
        public const uint MouseEventRightDown = 0x0008;
        public const uint MouseEventRightUp = 0x0010;
        public const uint MouseEventMiddleDown = 0x0020;
        public const uint MouseEventMiddleUp = 0x0040;
        public const uint MouseEventXDown = 0x0080;
        public const uint MouseEventXUp = 0x0100;
        public const uint MouseEventWheel = 0x0800;
        public const uint MouseEventHWheel = 0x1000;
        public const uint MouseEventVirtualDesk = 0x4000;
        public const uint MouseEventAbsolute = 0x8000;
        public const uint XButton1 = 0x0001;
        public const uint XButton2 = 0x0002;

        public const uint KeyEventExtendedKey = 0x0001;
        public const uint KeyEventKeyUp = 0x0002;
        public const uint KeyEventUnicode = 0x0004;

        public const uint MapVkToVsc = 0;

        public const int SmCxScreen = 0;
        public const int SmCyScreen = 1;
        public const int SmXVirtualScreen = 76;
        public const int SmYVirtualScreen = 77;
        public const int SmCxVirtualScreen = 78;
        public const int SmCyVirtualScreen = 79;

        public const uint PointerTypeTouch = 2;
        public const uint PointerFlagInRange = 0x00000002;
        public const uint PointerFlagInContact = 0x00000004;
        public const uint PointerFlagCanceled = 0x00008000;
        public const uint PointerFlagDown = 0x00010000;
        public const uint PointerFlagUpdate = 0x00020000;
        public const uint PointerFlagUp = 0x00040000;
        public const uint TouchMaskContactArea = 0x00000001;
        public const uint TouchMaskOrientation = 0x00000002;
        public const uint TouchMaskPressure = 0x00000004;
        public const uint TouchFeedbackDefault = 0x1;
        public const uint MaxTouchContacts = 10;

        public const uint ProcessQueryLimitedInformation = 0x1000;
        public const uint ProcessTerminate = 0x0001;
        public const uint Synchronize = 0x00100000;
        public const uint WaitObject0 = 0x00000000;
        public const int ErrorAccessDenied = 5;
        public const int ErrorInvalidParameter = 87;
        public const uint TokenQuery = 0x0008;
        public const uint TokenAdjustPrivileges = 0x0020;
        public const int TokenIntegrityLevel = 25;
        public const int TokenUser = 1;
        public const uint SePrivilegeEnabled = 0x00000002;
        public const int IntegrityHigh = 0x3000;

        public const uint ExitWindowsLogoff = 0x00000000;
        public const uint ExitWindowsForceIfHung = 0x00000010;
        public const uint ShutdownReasonFlagPlanned = 0x80000000;

        public const int WtsCurrentSession = -1;
        public const int WtsUserName = 5;
        public const int WtsDomainName = 7;

        public const uint GetWindowOwner = 4;

        public const int ProcessPowerThrottling = 4;
        public const uint PowerThrottlingVersion = 1;
        public const uint PowerThrottlingExecutionSpeed = 0x1;
        public const uint PowerThrottlingIgnoreTimerResolution = 0x4;

        public const ushort MachineI386 = 0x014c;
        public const ushort MachineAmd64 = 0x8664;
        public const ushort MachineArm64 = 0xAA64;
        public const ushort MachineArm = 0x01c4;

        [StructLayout(LayoutKind.Sequential)]
        public struct MouseInput
        {
            public int Dx;
            public int Dy;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KeyboardInput
        {
            public ushort Vk;
            public ushort Scan;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HardwareInput
        {
            public uint Msg;
            public ushort ParamL;
            public ushort ParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public HardwareInput Hardware;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Input
        {
            public uint Type;
            public InputUnion Data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PointerInfo
        {
            public uint PointerType;
            public uint PointerId;
            public uint FrameId;
            public uint PointerFlags;
            public IntPtr SourceDevice;
            public IntPtr HwndTarget;
            public NativePoint PixelLocation;
            public NativePoint HimetricLocation;
            public NativePoint PixelLocationRaw;
            public NativePoint HimetricLocationRaw;
            public uint Time;
            public uint HistoryCount;
            public int InputData;
            public uint KeyStates;
            public ulong PerformanceCount;
            public int ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PointerTouchInfo
        {
            public PointerInfo Pointer;
            public uint TouchFlags;
            public uint TouchMask;
            public NativeRect Contact;
            public NativeRect ContactRaw;
            public uint Orientation;
            public uint Pressure;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TokenPrivilegeSingle
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        public static readonly int InputSize = Marshal.SizeOf(typeof(Input));

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, [In] Input[] inputs, int size);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint code, uint mapType);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool InitializeTouchInjection(uint maxCount, uint feedbackMode);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool InjectTouchInput(uint count, [In] PointerTouchInfo[] contacts);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool LockWorkStation();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ExitWindowsEx(uint flags, uint reason);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(IntPtr process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        [DllImport("kernel32.dll")]
        public static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

        [DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returnLength);

        [DllImport("advapi32.dll")]
        public static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

        [DllImport("advapi32.dll")]
        public static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool LookupPrivilegeValue(string systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilegeSingle newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSFreeMemory(IntPtr memory);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint period);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState information, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool IsProcessCritical(IntPtr process, out bool critical);

        public static bool IsCritical(IntPtr process)
        {
            try
            {
                return IsProcessCritical(process, out bool critical) && critical;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        public static string GetProcessUserSid(IntPtr process)
        {
            if (process == IntPtr.Zero) return null;
            IntPtr token = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(process, TokenQuery, out token)) return null;
                GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int needed);
                if (needed <= 0 || needed > 4096) return null;
                buffer = Marshal.AllocHGlobal(needed);
                if (!GetTokenInformation(token, TokenUser, buffer, needed, out needed)) return null;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                if (sid == IntPtr.Zero) return null;
                return new System.Security.Principal.SecurityIdentifier(sid).Value;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static bool SetPowerThrottling(uint controlMask, uint stateMask)
        {
            try
            {
                var state = new PowerThrottlingState { Version = PowerThrottlingVersion, ControlMask = controlMask, StateMask = stateMask };
                return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf(typeof(PowerThrottlingState)));
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        public static bool EnableShutdownPrivilege()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token)) return false;
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out Luid luid)) return false;
                var state = new TokenPrivilegeSingle { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
                if (!AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() == 0;
            }
            catch (Exception ex)
            {
                Log.Warn("Không bật được quyền tắt máy: " + ex.Message);
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static string QuerySessionString(int sessionId, int infoClass)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass, out buffer, out int bytes) || buffer == IntPtr.Zero || bytes <= 1) return "";
                return Marshal.PtrToStringUni(buffer) ?? "";
            }
            catch (Exception ex)
            {
                Log.Warn("Không đọc được thông tin phiên Windows: " + ex.Message);
                return "";
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    try { WTSFreeMemory(buffer); } catch { }
                }
            }
        }

        public static int GetProcessIntegrity(IntPtr process)
        {
            if (process == IntPtr.Zero) return -1;
            IntPtr token = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(process, TokenQuery, out token)) return -1;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int needed);
                if (needed <= 0 || needed > 4096) return -1;
                buffer = Marshal.AllocHGlobal(needed);
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out needed)) return -1;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                if (sid == IntPtr.Zero) return -1;
                int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                if (count <= 0) return -1;
                return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            catch (Exception)
            {
                return -1;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }
    }
}
