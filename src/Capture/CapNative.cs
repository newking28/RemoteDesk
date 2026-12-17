using System;
using System.Runtime.InteropServices;

namespace RemoteDesk
{
    internal static unsafe class CapNative
    {
        public const int SrcCopy = 0x00CC0020;
        public const int CursorShowing = 0x00000001;
        public const int DiNormal = 0x0003;
        public const int MonitorInfoPrimary = 0x00000001;
        public const int SmCxScreen = 0;
        public const int SmCyScreen = 1;
        public const int SmXVirtualScreen = 76;
        public const int SmYVirtualScreen = 77;
        public const int SmCxVirtualScreen = 78;
        public const int SmCyVirtualScreen = 79;

        public const int DxgiErrorInvalidCall = unchecked((int)0x887A0001);
        public const int DxgiErrorNotFound = unchecked((int)0x887A0002);
        public const int DxgiErrorMoreData = unchecked((int)0x887A0003);
        public const int DxgiErrorUnsupported = unchecked((int)0x887A0004);
        public const int DxgiErrorAccessLost = unchecked((int)0x887A0026);
        public const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);
        public const int DxgiFormatUnknown = 0;
        public const int DxgiFormatB8G8R8A8Unorm = 87;
        public const int DxgiFormatB8G8R8A8UnormSrgb = 91;
        public const int DxgiRotationUnspecified = 0;
        public const int DxgiRotationIdentity = 1;
        public const int D3DDriverTypeUnknown = 0;
        public const int D3D11CreateDeviceBgraSupport = 0x20;
        public const int D3D11SdkVersion = 7;
        public const int D3D11UsageStaging = 3;
        public const int D3D11CpuAccessRead = 0x20000;
        public const int D3D11MapRead = 1;

        public static readonly Guid IidDxgiFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        public static readonly Guid IidDxgiOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        public static readonly Guid IidDxgiOutput5 = new Guid("80a07424-ab52-42eb-833c-0c42fd282d98");
        public static readonly Guid IidD3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Point
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MonitorInfoEx
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BitmapInfoHeader
        {
            public int Size;
            public int Width;
            public int Height;
            public short Planes;
            public short BitCount;
            public int Compression;
            public int SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public int ClrUsed;
            public int ClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CursorInfo
        {
            public int Size;
            public int Flags;
            public IntPtr Cursor;
            public Point ScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IconInfo
        {
            public int IsIcon;
            public int HotspotX;
            public int HotspotY;
            public IntPtr MaskBitmap;
            public IntPtr ColorBitmap;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BitmapHeader
        {
            public int Type;
            public int Width;
            public int Height;
            public int WidthBytes;
            public short Planes;
            public short BitsPixel;
            public IntPtr Bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DxgiOutputDesc
        {
            public fixed ushort DeviceName[32];
            public Rect DesktopCoordinates;
            public int AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DxgiOutduplDesc
        {
            public uint Width;
            public uint Height;
            public uint RefreshNumerator;
            public uint RefreshDenominator;
            public int Format;
            public int ScanlineOrdering;
            public int Scaling;
            public int Rotation;
            public int DesktopImageInSystemMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DxgiOutduplFrameInfo
        {
            public long LastPresentTime;
            public long LastMouseUpdateTime;
            public uint AccumulatedFrames;
            public int RectsCoalesced;
            public int ProtectedContentMaskedOut;
            public int PointerX;
            public int PointerY;
            public int PointerVisible;
            public uint TotalMetadataBufferSize;
            public uint PointerShapeBufferSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DxgiOutduplMoveRect
        {
            public Point Source;
            public Rect Destination;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct D3D11Texture2DDesc
        {
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint ArraySize;
            public int Format;
            public uint SampleCount;
            public uint SampleQuality;
            public int Usage;
            public uint BindFlags;
            public uint CpuAccessFlags;
            public uint MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct D3D11MappedSubresource
        {
            public IntPtr Data;
            public uint RowPitch;
            public uint DepthPitch;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetCursorInfo(ref CursorInfo info);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetIconInfo(IntPtr icon, out IconInfo info);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr flickerFreeBrush, int flags);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool BitBlt(IntPtr hdc, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int rop);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll")]
        public static extern bool GdiFlush();

        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
        public static extern int GetObjectBitmap(IntPtr obj, int size, out BitmapHeader header);

        [DllImport("dxgi.dll")]
        public static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

        [DllImport("d3d11.dll")]
        public static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

        public static IntPtr CreateTopDownDib(int width, int height, out IntPtr bits)
        {
            var header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf(typeof(BitmapInfoHeader)),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0
            };
            IntPtr handle = CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
            if (handle == IntPtr.Zero || bits == IntPtr.Zero)
            {
                if (handle != IntPtr.Zero) DeleteObject(handle);
                bits = IntPtr.Zero;
                return IntPtr.Zero;
            }
            return handle;
        }

        private static IntPtr Slot(IntPtr obj, int index) => (*(IntPtr**)obj)[index];

        public static int QueryInterface(IntPtr obj, Guid iid, out IntPtr result)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, 0))(obj, &iid, &r);
            result = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static void Release(ref IntPtr obj)
        {
            IntPtr p = obj;
            obj = IntPtr.Zero;
            if (p != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(p, 2))(p);
        }

        public static int FactoryEnumAdapters1(IntPtr factory, uint index, out IntPtr adapter)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, 12))(factory, index, &r);
            adapter = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static int AdapterEnumOutputs(IntPtr adapter, uint index, out IntPtr output)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(adapter, 7))(adapter, index, &r);
            output = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static int OutputGetDesc(IntPtr output, DxgiOutputDesc* desc)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, DxgiOutputDesc*, int>)Slot(output, 7))(output, desc);
        }

        public static int Output1DuplicateOutput(IntPtr output1, IntPtr device, out IntPtr duplication)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(output1, 22))(output1, device, &r);
            duplication = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static int Output5DuplicateOutput1(IntPtr output5, IntPtr device, uint flags, uint formatCount, int* formats, out IntPtr duplication)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, int*, IntPtr*, int>)Slot(output5, 26))(output5, device, flags, formatCount, formats, &r);
            duplication = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static void DuplicationGetDesc(IntPtr duplication, DxgiOutduplDesc* desc)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, DxgiOutduplDesc*, void>)Slot(duplication, 7))(duplication, desc);
        }

        public static int DuplicationAcquireNextFrame(IntPtr duplication, uint timeoutMs, DxgiOutduplFrameInfo* info, IntPtr* resource)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, DxgiOutduplFrameInfo*, IntPtr*, int>)Slot(duplication, 8))(duplication, timeoutMs, info, resource);
        }

        public static int DuplicationGetFrameDirtyRects(IntPtr duplication, uint bufferSize, void* buffer, uint* required)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)Slot(duplication, 9))(duplication, bufferSize, buffer, required);
        }

        public static int DuplicationGetFrameMoveRects(IntPtr duplication, uint bufferSize, void* buffer, uint* required)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)Slot(duplication, 10))(duplication, bufferSize, buffer, required);
        }

        public static int DuplicationReleaseFrame(IntPtr duplication)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(duplication, 14))(duplication);
        }

        public static int DeviceCreateTexture2D(IntPtr device, D3D11Texture2DDesc* desc, out IntPtr texture)
        {
            IntPtr r = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(device, 5))(device, desc, IntPtr.Zero, &r);
            texture = hr >= 0 ? r : IntPtr.Zero;
            return hr;
        }

        public static void ContextCopyResource(IntPtr context, IntPtr destination, IntPtr source)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Slot(context, 47))(context, destination, source);
        }

        public static int ContextMap(IntPtr context, IntPtr resource, uint subresource, int mapType, uint mapFlags, D3D11MappedSubresource* mapped)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11MappedSubresource*, int>)Slot(context, 14))(context, resource, subresource, mapType, mapFlags, mapped);
        }

        public static void ContextUnmap(IntPtr context, IntPtr resource, uint subresource)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, 15))(context, resource, subresource);
        }

        public static string HResultText(int hr) => "0x" + hr.ToString("X8");
    }
}
