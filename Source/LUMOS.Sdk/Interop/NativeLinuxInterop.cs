using System.Runtime.InteropServices;

namespace LUMOS.Sdk;

public static unsafe class NativeLinuxInterop
{
    public const Int32 O_RDONLY = 0;
    public const Int32 O_RDWR = 2;
    public const Int32 O_NONBLOCK = 2048;

    public const Int32 PROT_READ = 1;
    public const Int32 PROT_WRITE = 2;
    public const Int32 MAP_SHARED = 1;

    public const UInt32 FBIOGET_VSCREENINFO = 0x4600;
    public const UInt32 FBIOGET_FSCREENINFO = 0x4602;

    public const Int32 SIGTERM = 15;
    public const Int32 SIGKILL = 9;
    public const Int32 SIGUSR1 = 10;
    public const Int32 SIGCONT = 18;
    public const Int32 SIGSTOP = 19;

    public const UInt16 EV_SYN = 0x00;
    public const UInt16 EV_KEY = 0x01;
    public const UInt16 EV_ABS = 0x03;

    public const UInt16 SYN_REPORT = 0;
    public const UInt16 KEY_HOME = 102;
    public const UInt16 KEY_VOLUMEDOWN = 114;
    public const UInt16 KEY_VOLUMEUP = 115;
    public const UInt16 KEY_POWER = 116;
    public const UInt16 KEY_BACK = 158;
    public const UInt16 KEY_HOMEPAGE = 172;
    public const UInt16 KEY_CAMERA = 212;
    public const UInt16 KEY_SEARCH = 217;
    public const UInt16 BTN_TOUCH = 330;
    public const UInt16 KEY_CAMERA_FOCUS = 528;

    public const UInt16 ABS_X = 0x00;
    public const UInt16 ABS_Y = 0x01;
    public const UInt16 ABS_MT_POSITION_X = 0x35;
    public const UInt16 ABS_MT_POSITION_Y = 0x36;
    public const UInt16 ABS_MT_TRACKING_ID = 0x39;

    public const Int16 POLLIN = 0x0001;
    public const Int16 POLLOUT = 0x0004;
    public const Int16 POLLERR = 0x0008;
    public const Int16 POLLHUP = 0x0010;

    public const Int32 F_GETFL = 3;
    public const Int32 F_SETFL = 4;
    public const Int32 EINPROGRESS = 115;

    public const Int32 FT_LOAD_RENDER = 1 << 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct FbBitfield
    {
        public UInt32 Offset;
        public UInt32 Length;
        public UInt32 MsbRight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FbVarScreeninfo
    {
        public UInt32 Xres;
        public UInt32 Yres;
        public UInt32 XresVirtual;
        public UInt32 YresVirtual;
        public UInt32 Xoffset;
        public UInt32 Yoffset;
        public UInt32 BitsPerPixel;
        public UInt32 Grayscale;
        public FbBitfield Red;
        public FbBitfield Green;
        public FbBitfield Blue;
        public FbBitfield Transp;
        public UInt32 Nonstd;
        public UInt32 Activate;
        public UInt32 Height;
        public UInt32 Width;
        public UInt32 AccelFlags;
        public UInt32 Pixclock;
        public UInt32 LeftMargin;
        public UInt32 RightMargin;
        public UInt32 UpperMargin;
        public UInt32 LowerMargin;
        public UInt32 HsyncLen;
        public UInt32 VsyncLen;
        public UInt32 Sync;
        public UInt32 Vmode;
        public UInt32 Rotate;
        public UInt32 Colorspace;
        public UInt32 Reserved0;
        public UInt32 Reserved1;
        public UInt32 Reserved2;
        public UInt32 Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FbFixScreeninfo
    {
        public fixed Byte Id[16];
        public UIntPtr SmemStart;
        public UInt32 SmemLen;
        public UInt32 Type;
        public UInt32 TypeAux;
        public UInt32 Visual;
        public UInt16 Xpanstep;
        public UInt16 Ypanstep;
        public UInt16 Ywrapstep;
        public UInt16 Pad0;
        public UInt32 LineLength;
        public UIntPtr MmioStart;
        public UInt32 MmioLen;
        public UInt32 Accel;
        public UInt16 Capabilities;
        public UInt16 Reserved0;
        public UInt16 Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputAbsInfo
    {
        public Int32 Value;
        public Int32 Minimum;
        public Int32 Maximum;
        public Int32 Fuzz;
        public Int32 Flat;
        public Int32 Resolution;
    }

    // ARMv7 glibc 32-bit timeval = 16 bytes
    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent32
    {
        public Int32 TvSec;
        public Int32 TvUsec;
        public UInt16 Type;
        public UInt16 Code;
        public Int32 Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public Int32 Fd;
        public Int16 Events;
        public Int16 Revents;
    }

    public static UInt32 EviocGbit(UInt32 ev, UInt32 len)
    {
        return (2U << 30) | (len << 16) | ((UInt32)'E' << 8) | (0x20U + ev);
    }

    public static UInt32 EviocGabs(UInt32 abs)
    {
        return (2U << 30) | (24U << 16) | ((UInt32)'E' << 8) | (0x40U + abs);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    public static extern Int32 Open([MarshalAs(UnmanagedType.LPUTF8Str)] String pathname, Int32 flags);

    [DllImport("libc", EntryPoint = "close")]
    public static extern Int32 Close(Int32 fd);

    [DllImport("libc", EntryPoint = "read")]
    public static extern IntPtr Read(Int32 fd, void* buf, UIntPtr count);

    [DllImport("libc", EntryPoint = "pread")]
    public static extern IntPtr Pread(Int32 fd, void* buf, UIntPtr count, IntPtr offset);

    [DllImport("libc", EntryPoint = "pwrite")]
    public static extern IntPtr Pwrite(Int32 fd, void* buf, UIntPtr count, IntPtr offset);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern Int32 Ioctl(Int32 fd, UInt32 request, void* arg);

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    public static extern void* Mmap(void* addr, UIntPtr length, Int32 prot, Int32 flags, Int32 fd, IntPtr offset);

    [DllImport("libc", EntryPoint = "mmap64", SetLastError = true)]
    public static extern void* Mmap64(void* addr, UIntPtr length, Int32 prot, Int32 flags, Int32 fd, Int64 offset);

    [DllImport("libc", EntryPoint = "munmap")]
    public static extern Int32 Munmap(void* addr, UIntPtr length);

    [DllImport("libc", EntryPoint = "poll")]
    public static extern Int32 Poll(PollFd* fds, UIntPtr nfds, Int32 timeout);

    [DllImport("libc", EntryPoint = "kill")]
    public static extern Int32 Kill(Int32 pid, Int32 sig);

    [DllImport("libc", EntryPoint = "usleep")]
    public static extern Int32 Usleep(UInt32 usec);

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    public static extern Int32 Socket(Int32 domain, Int32 type, Int32 protocol);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    public static extern Int32 Bind(Int32 sockfd, void* addr, UInt32 addrlen);

    [DllImport("libc", EntryPoint = "connect", SetLastError = true)]
    public static extern Int32 Connect(Int32 sockfd, void* addr, UInt32 addrlen);

    [DllImport("libc", EntryPoint = "send", SetLastError = true)]
    public static extern IntPtr Send(Int32 sockfd, void* buf, UIntPtr len, Int32 flags);

    [DllImport("libc", EntryPoint = "recv", SetLastError = true)]
    public static extern IntPtr Recv(Int32 sockfd, void* buf, UIntPtr len, Int32 flags);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    public static extern IntPtr Write(Int32 fd, void* buf, UIntPtr count);

    [DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    public static extern Int32 SetSockOpt(Int32 sockfd, Int32 level, Int32 optname, void* optval, UInt32 optlen);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    public static extern Int32 GetSockOpt(Int32 sockfd, Int32 level, Int32 optname, void* optval, UInt32* optlen);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    public static extern Int32 Fcntl(Int32 fd, Int32 cmd, Int32 arg);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern Int32 IoctlInt(Int32 fd, UInt32 request, IntPtr arg);

    // FreeType2 (libfreetype.so.6)
    [DllImport("libfreetype.so.6", EntryPoint = "FT_Init_FreeType")]
    public static extern Int32 FT_Init_FreeType(IntPtr* alibrary);

    [DllImport("libfreetype.so.6", EntryPoint = "FT_New_Face")]
    public static extern Int32 FT_New_Face(IntPtr library, [MarshalAs(UnmanagedType.LPUTF8Str)] String filepathname, IntPtr faceIndex, IntPtr* aface);

    [DllImport("libfreetype.so.6", EntryPoint = "FT_Set_Pixel_Sizes")]
    public static extern Int32 FT_Set_Pixel_Sizes(IntPtr face, UInt32 pixelWidth, UInt32 pixelHeight);

    [DllImport("libfreetype.so.6", EntryPoint = "FT_Get_Char_Index")]
    public static extern UInt32 FT_Get_Char_Index(IntPtr face, UIntPtr charCode);

    [DllImport("libfreetype.so.6", EntryPoint = "FT_Load_Char")]
    public static extern Int32 FT_Load_Char(IntPtr face, UIntPtr charCode, Int32 loadFlags);

    [StructLayout(LayoutKind.Sequential)]
    public struct FtVector
    {
        public IntPtr X;
        public IntPtr Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtBitmap
    {
        public UInt32 Rows;
        public UInt32 Width;
        public Int32 Pitch;
        public Byte* Buffer;
        public UInt16 NumGrays;
        public Byte PixelMode;
        public Byte PaletteMode;
        public void* Palette;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtGlyphMetrics
    {
        public IntPtr Width;
        public IntPtr Height;
        public IntPtr HoriBearingX;
        public IntPtr HoriBearingY;
        public IntPtr HoriAdvance;
        public IntPtr VertBearingX;
        public IntPtr VertBearingY;
        public IntPtr VertAdvance;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtGlyphSlotRec
    {
        public IntPtr Library;
        public IntPtr Face;
        public IntPtr Next;
        public UInt32 GlyphIndex;
        public IntPtr GenericData;
        public IntPtr GenericFinalizer;
        public FtGlyphMetrics Metrics;
        public IntPtr LinearHoriAdvance;
        public IntPtr LinearVertAdvance;
        public FtVector Advance;
        public UInt32 Format;
        public FtBitmap Bitmap;
        public Int32 BitmapLeft;
        public Int32 BitmapTop;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtGeneric
    {
        public IntPtr Data;
        public IntPtr Finalizer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtBBox
    {
        public IntPtr XMin, YMin, XMax, YMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FtFaceRecPrefix
    {
        public IntPtr NumFaces;
        public IntPtr FaceIndex;
        public IntPtr FaceFlags;
        public IntPtr StyleFlags;
        public IntPtr NumGlyphs;
        public IntPtr FamilyName;
        public IntPtr StyleName;
        public Int32 NumFixedSizes;
        public IntPtr AvailableSizes;
        public Int32 NumCharmaps;
        public IntPtr Charmaps;
        public FtGeneric Generic;
        public FtBBox Bbox;
        public UInt16 UnitsPerEm;
        public Int16 Ascender;
        public Int16 Descender;
        public Int16 Height;
        public Int16 MaxAdvanceWidth;
        public Int16 MaxAdvanceHeight;
        public Int16 UnderlinePosition;
        public Int16 UnderlineThickness;
        public FtGlyphSlotRec* Glyph;
    }
}
