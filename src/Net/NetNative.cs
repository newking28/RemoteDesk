using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk
{
    internal static class NetNative
    {
        internal const int BcryptAlgHandleHmacFlag = 0x00000008;
        internal const int BcryptHashReusableFlag = 0x00000020;

        internal const int AttachParentProcess = -1;
        internal const uint GenericRead = 0x80000000;
        internal const uint GenericWrite = 0x40000000;
        internal const uint FileShareRead = 0x00000001;
        internal const uint FileShareWrite = 0x00000002;
        internal const uint OpenExisting = 3;
        internal const int StdOutputHandle = -11;
        internal const int FileTypeDisk = 0x0001;
        internal const int FileTypeChar = 0x0002;
        internal const int FileTypePipe = 0x0003;
        internal const int SioUdpConnReset = -1744830452;

        internal delegate bool ConsoleCtrlHandler(int ctrlType);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        internal static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string algorithmId, string implementation, int flags);

        [DllImport("bcrypt.dll")]
        internal static extern int BCryptCreateHash(IntPtr algorithm, out NetHashHandle hash, IntPtr hashObject, int hashObjectLength, byte[] secret, int secretLength, int flags);

        [DllImport("bcrypt.dll")]
        internal static extern unsafe int BCryptHashData(NetHashHandle hash, byte* input, int inputLength, int flags);

        [DllImport("bcrypt.dll")]
        internal static extern unsafe int BCryptFinishHash(NetHashHandle hash, byte* output, int outputLength, int flags);

        [DllImport("bcrypt.dll")]
        internal static extern int BCryptDestroyHash(IntPtr hash);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool AttachConsole(int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool AllocConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern bool SetConsoleTitle(string title);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern bool WriteConsoleW(IntPtr consoleOutput, string buffer, int charsToWrite, out int charsWritten, IntPtr reserved);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool WriteFile(IntPtr file, byte[] buffer, int bytesToWrite, out int bytesWritten, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        internal static extern IntPtr GetStdHandle(int stdHandle);

        [DllImport("kernel32.dll")]
        internal static extern int GetFileType(IntPtr file);
    }

    internal sealed class NetHashHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public NetHashHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle() => NetNative.BCryptDestroyHash(handle) == 0;
    }
}
