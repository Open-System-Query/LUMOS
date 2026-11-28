using System.Runtime.InteropServices;

namespace LUMOS.Sdk;

/// <summary>
/// Linux ARMv7/ARM64/x86_64 Media Controller &amp; V4L2 ABI constants and ioctl structures.
/// </summary>
public static unsafe class V4l2Abi
{
    public const UInt32 V4L2_BUF_TYPE_VIDEO_CAPTURE = 1;
    public const UInt32 V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE = 9;
    public const UInt32 V4L2_MEMORY_MMAP = 1;
    public const UInt32 V4L2_FIELD_NONE = 1;

    public const UInt32 V4L2_CAP_VIDEO_CAPTURE = 0x00000001;
    public const UInt32 V4L2_CAP_VIDEO_CAPTURE_MPLANE = 0x00001000;
    public const UInt32 V4L2_CAP_STREAMING = 0x04000000;

    public const UInt32 V4L2_SUBDEV_FORMAT_ACTIVE = 1;
    public const UInt32 V4L2_SEL_TGT_CROP = 0x0000;
    public const UInt32 V4L2_SEL_TGT_NATIVE_SIZE = 0x0003;
    public const UInt32 V4L2_SEL_TGT_COMPOSE = 0x0100;

    public const UInt32 MEDIA_ENT_ID_FLAG_NEXT = 0x80000000U;
    public const UInt32 MEDIA_LNK_FL_ENABLED = 0x00000001U;
    public const UInt32 MEDIA_LNK_FL_IMMUTABLE = 0x00000002U;

    public const UInt32 V4L2_CID_EXPOSURE = 0x00980911U;
    public const UInt32 V4L2_CID_GAIN = 0x00980913U;
    public const UInt32 V4L2_CID_VBLANK = 0x009E0901U;
    public const UInt32 V4L2_CID_HBLANK = 0x009E0902U;
    public const UInt32 V4L2_CID_ANALOGUE_GAIN = 0x009E0903U;
    public const UInt32 V4L2_CID_PIXEL_RATE = 0x009F0902U;
    public const UInt32 V4L2_CID_DIGITAL_GAIN = 0x009F0905U;
    public const UInt32 V4L2_CID_CCS_ANALOGUE_GAIN_M0 = 0x009819F1U;
    public const UInt32 V4L2_CID_CCS_ANALOGUE_GAIN_C0 = 0x009819F2U;
    public const UInt32 V4L2_CID_CCS_ANALOGUE_GAIN_M1 = 0x009819F3U;
    public const UInt32 V4L2_CID_CCS_ANALOGUE_GAIN_C1 = 0x009819F4U;
    public const UInt32 V4L2_CID_CCS_SHADING_CORRECTION = 0x009819F8U;

    public const UInt32 MEDIA_BUS_FMT_SBGGR8_1X8 = 0x3001;
    public const UInt32 MEDIA_BUS_FMT_SGRBG8_1X8 = 0x3002;
    public const UInt32 MEDIA_BUS_FMT_SGBRG8_1X8 = 0x3013;
    public const UInt32 MEDIA_BUS_FMT_SRGGB8_1X8 = 0x3014;
    public const UInt32 MEDIA_BUS_FMT_SBGGR10_1X10 = 0x3007;
    public const UInt32 MEDIA_BUS_FMT_SGRBG10_1X10 = 0x300A;
    public const UInt32 MEDIA_BUS_FMT_SGBRG10_1X10 = 0x300E;
    public const UInt32 MEDIA_BUS_FMT_SRGGB10_1X10 = 0x300F;
    public const UInt32 MEDIA_BUS_FMT_SBGGR12_1X12 = 0x3008;
    public const UInt32 MEDIA_BUS_FMT_SGBRG12_1X12 = 0x3010;
    public const UInt32 MEDIA_BUS_FMT_SGRBG12_1X12 = 0x3011;
    public const UInt32 MEDIA_BUS_FMT_SRGGB12_1X12 = 0x3012;

    public const UInt32 V4L2_PIX_FMT_YUYV = 0x56595559;
    public const UInt32 V4L2_PIX_FMT_UYVY = 0x59565955;
    public const UInt32 V4L2_PIX_FMT_RGB24 = 0x33424752;
    public const UInt32 V4L2_PIX_FMT_BGR24 = 0x33524742;
    public const UInt32 V4L2_PIX_FMT_SBGGR8 = 0x31384142;
    public const UInt32 V4L2_PIX_FMT_SGBRG8 = 0x47524247;
    public const UInt32 V4L2_PIX_FMT_SGRBG8 = 0x47425247;
    public const UInt32 V4L2_PIX_FMT_SRGGB8 = 0x42474752;
    public const UInt32 V4L2_PIX_FMT_SBGGR10 = 0x30314742;
    public const UInt32 V4L2_PIX_FMT_SGBRG10 = 0x30314247;
    public const UInt32 V4L2_PIX_FMT_SGRBG10 = 0x30314142;
    public const UInt32 V4L2_PIX_FMT_SRGGB10 = 0x30314752;
    public const UInt32 V4L2_PIX_FMT_SBGGR10P = 0x41414270;
    public const UInt32 V4L2_PIX_FMT_SGBRG10P = 0x41414770;
    public const UInt32 V4L2_PIX_FMT_SGRBG10P = 0x41416770;
    public const UInt32 V4L2_PIX_FMT_SRGGB10P = 0x41415270;
    public const UInt32 V4L2_PIX_FMT_SBGGR12P = 0x43434270;
    public const UInt32 V4L2_PIX_FMT_SGBRG12P = 0x43434770;
    public const UInt32 V4L2_PIX_FMT_SGRBG12P = 0x43436770;
    public const UInt32 V4L2_PIX_FMT_SRGGB12P = 0x43435270;

    private static UInt32 Ioc(UInt32 dir, Char type, UInt32 nr, Int32 size) =>
        (dir << 30) | ((UInt32)size << 16) | ((UInt32)type << 8) | nr;
    private static UInt32 Ior(Char type, UInt32 nr, Int32 size) => Ioc(2U, type, nr, size);
    private static UInt32 Iow(Char type, UInt32 nr, Int32 size) => Ioc(1U, type, nr, size);
    private static UInt32 Iowr(Char type, UInt32 nr, Int32 size) => Ioc(3U, type, nr, size);

    public static UInt32 MEDIA_IOC_ENUM_ENTITIES => Iowr('|', 0x01, sizeof(MediaEntityDesc));
    public static UInt32 MEDIA_IOC_ENUM_LINKS => Iowr('|', 0x02, sizeof(MediaLinksEnum));
    public static UInt32 MEDIA_IOC_SETUP_LINK => Iowr('|', 0x03, sizeof(MediaLinkDesc));

    public static UInt32 VIDIOC_QUERYCAP => Ior('V', 0, sizeof(V4l2Capability));
    public static UInt32 VIDIOC_G_FMT => Iowr('V', 4, sizeof(V4l2Format));
    public static UInt32 VIDIOC_S_FMT => Iowr('V', 5, sizeof(V4l2Format));
    public static UInt32 VIDIOC_REQBUFS => Iowr('V', 8, sizeof(V4l2RequestBuffers));
    public static UInt32 VIDIOC_QUERYBUF_32 => Iowr('V', 9, sizeof(V4l2Buffer32));
    public static UInt32 VIDIOC_QBUF_32 => Iowr('V', 15, sizeof(V4l2Buffer32));
    public static UInt32 VIDIOC_DQBUF_32 => Iowr('V', 17, sizeof(V4l2Buffer32));
    public static UInt32 VIDIOC_STREAMON => Iow('V', 18, sizeof(UInt32));
    public static UInt32 VIDIOC_STREAMOFF => Iow('V', 19, sizeof(UInt32));
    public static UInt32 VIDIOC_G_CTRL => Iowr('V', 27, sizeof(V4l2Control));
    public static UInt32 VIDIOC_S_CTRL => Iowr('V', 28, sizeof(V4l2Control));
    public static UInt32 VIDIOC_QUERYCTRL => Iowr('V', 36, sizeof(V4l2QueryCtrl));

    public static UInt32 VIDIOC_SUBDEV_G_FMT => Iowr('V', 4, sizeof(V4l2SubdevFormat));
    public static UInt32 VIDIOC_SUBDEV_S_FMT => Iowr('V', 5, sizeof(V4l2SubdevFormat));
    public static UInt32 VIDIOC_SUBDEV_G_SELECTION => Iowr('V', 61, sizeof(V4l2SubdevSelection));
    public static UInt32 VIDIOC_SUBDEV_S_SELECTION => Iowr('V', 62, sizeof(V4l2SubdevSelection));

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaEntityDesc
    {
        public UInt32 Id;
        public fixed Byte Name[32];
        public UInt32 Type;
        public UInt32 Revision;
        public UInt32 Flags;
        public UInt32 GroupId;
        public UInt16 Pads;
        public UInt16 Links;
        public fixed UInt32 Reserved[4];
        public UInt32 DevMajor;
        public UInt32 DevMinor;
        public fixed Byte RawRest[176];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaPadDesc
    {
        public UInt32 Entity;
        public UInt16 Index;
        public UInt16 Pad0;
        public UInt32 Flags;
        public fixed UInt32 Reserved[2];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaLinkDesc
    {
        public MediaPadDesc Source;
        public MediaPadDesc Sink;
        public UInt32 Flags;
        public fixed UInt32 Reserved[2];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaLinksEnum
    {
        public UInt32 Entity;
        public MediaPadDesc* Pads;
        public MediaLinkDesc* Links;
        public fixed UInt32 Reserved[4];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2MbusFrameFmt
    {
        public UInt32 Width;
        public UInt32 Height;
        public UInt32 Code;
        public UInt32 Field;
        public UInt32 Colorspace;
        public UInt16 YcbcrEnc;
        public UInt16 Quantization;
        public UInt16 XferFunc;
        public UInt16 Flags;
        public fixed UInt16 Reserved[10];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2SubdevFormat
    {
        public UInt32 Which;
        public UInt32 Pad;
        public V4l2MbusFrameFmt Format;
        public UInt32 Stream;
        public fixed UInt32 Reserved[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2Rect
    {
        public Int32 Left;
        public Int32 Top;
        public UInt32 Width;
        public UInt32 Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2SubdevSelection
    {
        public UInt32 Which;
        public UInt32 Pad;
        public UInt32 Target;
        public UInt32 Flags;
        public V4l2Rect Rect;
        public UInt32 Stream;
        public fixed UInt32 Reserved[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2Capability
    {
        public fixed Byte Driver[16];
        public fixed Byte Card[32];
        public fixed Byte BusInfo[32];
        public UInt32 Version;
        public UInt32 Capabilities;
        public UInt32 DeviceCaps;
        public fixed UInt32 Reserved[3];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct V4l2PlanePixFormat
    {
        public UInt32 SizeImage;
        public UInt32 BytesPerLine;
        public fixed UInt16 Reserved[6];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct V4l2PixFormatMplane
    {
        public UInt32 Width;
        public UInt32 Height;
        public UInt32 PixelFormat;
        public UInt32 Field;
        public UInt32 Colorspace;
        public V4l2PlanePixFormat Plane0;
        public V4l2PlanePixFormat Plane1;
        public V4l2PlanePixFormat Plane2;
        public V4l2PlanePixFormat Plane3;
        public V4l2PlanePixFormat Plane4;
        public V4l2PlanePixFormat Plane5;
        public V4l2PlanePixFormat Plane6;
        public V4l2PlanePixFormat Plane7;
        public Byte NumPlanes;
        public Byte Flags;
        public Byte YcbcrEnc;
        public Byte Quantization;
        public Byte XferFunc;
        public fixed Byte Reserved[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2PixFormat
    {
        public UInt32 Width;
        public UInt32 Height;
        public UInt32 PixelFormat;
        public UInt32 Field;
        public UInt32 BytesPerLine;
        public UInt32 SizeImage;
        public UInt32 ColorSpace;
        public UInt32 Priv;
        public UInt32 Flags;
        public UInt32 YcbcrEnc;
        public UInt32 Quantization;
        public UInt32 XferFunc;
    }

    [StructLayout(LayoutKind.Explicit, Size = 204)]
    public struct V4l2Format
    {
        [FieldOffset(0)] public UInt32 Type;
        [FieldOffset(4)] public V4l2PixFormat Pix;
        [FieldOffset(4)] public V4l2PixFormatMplane PixMp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2RequestBuffers
    {
        public UInt32 Count;
        public UInt32 Type;
        public UInt32 Memory;
        public UInt32 Capabilities;
        public Byte Flags;
        public fixed Byte Reserved[3];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2Plane
    {
        public UInt32 BytesUsed;
        public UInt32 Length;
        public UIntPtr MemOffsetOrUserPtr;
        public UInt32 DataOffset;
        public fixed UInt32 Reserved[11];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2Buffer32
    {
        public UInt32 Index;
        public UInt32 Type;
        public UInt32 BytesUsed;
        public UInt32 Flags;
        public UInt32 Field;
        public Int32 TvSec;
        public Int32 TvUsec;
        public fixed Byte Timecode[16];
        public UInt32 Sequence;
        public UInt32 Memory;
        public UInt32 MemOffsetOrPlanesPtr;
        public UInt32 Length;
        public UInt32 Reserved2;
        public UInt32 RequestFd;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2Control
    {
        public UInt32 Id;
        public Int32 Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct V4l2QueryCtrl
    {
        public UInt32 Id;
        public UInt32 Type;
        public fixed Byte Name[32];
        public Int32 Minimum;
        public Int32 Maximum;
        public Int32 Step;
        public Int32 DefaultValue;
        public UInt32 Flags;
        public fixed UInt32 Reserved[2];
    }
}
