using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace LUMOS.Sdk;

public enum LumosDesktopInputKind : Byte
{
    None = 0,
    PointerMove = 1,
    PointerDown = 2,
    PointerUp = 3,
    PointerWheel = 4,
    KeyDown = 5,
    KeyUp = 6,
    TextChar = 7,
    SuperKeyDown = 8,
    SuperKeyUp = 9,
    Resize = 10,
    Disconnect = 11
}

public enum LumosDesktopKey : Int32
{
    None = 0,
    Escape = 1,
    Enter = 2,
    Backspace = 3,
    Tab = 4,
    Delete = 5,
    Left = 6,
    Right = 7,
    Up = 8,
    Down = 9,
    Home = 10,
    End = 11,
    PageUp = 12,
    PageDown = 13,
    Space = 14,
    Super = 15,
    F1 = 21,
    F2 = 22,
    F3 = 23,
    F4 = 24,
    F5 = 25,
    F11 = 31,
    KeyA = 65,
    KeyC = 67,
    KeyV = 86,
    KeyX = 88
}

[Flags]
public enum LumosDesktopModifiers : Byte
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    Super = 8
}

public readonly record struct LumosDesktopInputEvent(
    LumosDesktopInputKind Kind,
    Int32 X,
    Int32 Y,
    Int32 Button,
    Int32 DeltaOrKey,
    Char TextChar,
    LumosDesktopModifiers Modifiers);

public readonly record struct LumosDesktopFrameDelta(
    Int32 FullWidth,
    Int32 FullHeight,
    Int32 DirtyX,
    Int32 DirtyY,
    Int32 DirtyWidth,
    Int32 DirtyHeight,
    Byte PixelFormat,
    Byte Flags,
    Byte[] Payload);

/// <summary>
/// Generic hardware-agnostic external display output contract for LUMOS Desktop.
/// Supports direct external Linux framebuffers (USB-C DP Alt Mode, MHL/HDMI, DisplayLink docks)
/// as well as USB network display streaming to cross-platform companion hosts.
/// </summary>
public interface ILumosDisplayOutput : IDisposable
{
    String OutputName { get; }
    Boolean IsConnected { get; }
    Int32 Width { get; }
    Int32 Height { get; }
    Single Scale { get; }
    Boolean SupportsVectorDisplayList => false;
    Boolean SupportsRemoteVideo => false;
    Boolean IsHandshakeReady => IsConnected;
    Boolean ConsumeGeometryChanged();
    Boolean TryDequeueInput(out LumosDesktopInputEvent ev);
    void PresentFrame(ReadOnlySpan<UInt32> argbPixels, Int32 width, Int32 height);
    void PresentDisplayList(LumosDisplayListWriter writer) { }
    void SendStatus(Boolean isLocked, Byte mode, Int32 openAppsCount);
    void SendClipboard(Byte kind, Byte[] payload) { }
    void SendAccessibility(String announcement) { }
    Boolean TryDequeueClipboard(out Byte kind, out Byte[] payload)
    {
        kind = 0;
        payload = [];
        return false;
    }
}

/// <summary>
/// Compact binary framing protocol ("LD01" / LD02 vector extensions) shared between LUMOS OS and
/// LUMOS-Companion clients. Supports both legacy raster dirty-rectangle frames and high-speed
/// LD02 LUMUI vector display lists, cached GPU image assets, font syncing, and direct video streaming.
/// </summary>
public static class LumosDesktopProtocol
{
    public const Int32 DefaultPort = 2326;
    public const String DefaultUsbLinkLocalIp = "169.254.42.1";
    public const String DefaultUsbStaticIp = "172.16.42.1";
    public const UInt32 Magic = 0x3130444CU; // "LD01" little-endian

    public const Byte MsgHello = 0x01;
    public const Byte MsgInput = 0x02;
    public const Byte MsgResize = 0x03;
    public const Byte MsgPing = 0x04;
    public const Byte MsgClipboardToDevice = 0x05;
    public const Byte MsgAudioControl = 0x06;
    public const Byte MsgFontRequest = 0x07;
    public const Byte MsgMediaFileRequest = 0x08;

    public const Byte MsgFrameDelta = 0x10;
    public const Byte MsgStatus = 0x11;
    public const Byte MsgPong = 0x12;
    public const Byte MsgClipboardToHost = 0x13;
    public const Byte MsgAccessibility = 0x14;
    public const Byte MsgAudioPcm = 0x15;
    public const Byte MsgAudioState = 0x16;
    public const Byte MsgDisplayList = 0x17;
    public const Byte MsgFontAsset = 0x18;
    public const Byte MsgImageAsset = 0x19;
    public const Byte MsgMediaChunk = 0x1A;

    // Capability bits carried in MsgHello byte 5 (0 = legacy LD01 raster-only client)
    public const Byte CapVectorDisplayList = 0x01;
    public const Byte CapFontCache = 0x02;
    public const Byte CapImageCache = 0x04;
    public const Byte CapVideoPassthrough = 0x08;
    public const Byte CapJpegImageCodec = 0x10;
    public const Byte CapAllLd02 = CapVectorDisplayList | CapFontCache | CapImageCache | CapVideoPassthrough | CapJpegImageCodec;

    public const Byte ImageCodecRawBgra32 = 0;
    public const Byte ImageCodecRle32 = 1;
    public const Byte ImageCodecJpeg = 2;
    public const Byte ImageCodecPng = 3;

    public const Byte ImageFlagVolatile = 1;
    public const Byte ImageFlagStraightAlpha = 2;

    public const Byte MediaStatusOk = 0;
    public const Byte MediaStatusEof = 1;
    public const Byte MediaStatusNotFound = 2;

    public const Byte AudioFlagForward = 1;
    public const Byte AudioFlagDuckSpeaker = 2;

    public const Byte PixelFormatBgra32 = 0;
    public const Byte PixelFormatRgb565 = 1;

    public const Byte FlagDeflate = 1;
    public const Byte FlagKeyFrame = 2;
    public const Byte FlagRle32 = 4;

    public const Int32 FrameHeaderBytes = 24;
    public const Int32 InputPacketBytes = 16;
    public const Int32 HelloPacketBytes = 12;
    public const Int32 ResizePacketBytes = 12;
    public const Int32 StatusPacketBytes = 12;
    public const Int32 ClipboardHeaderBytes = 12;
    public const Int32 AudioControlPacketBytes = 12;
    public const Int32 AudioPcmHeaderBytes = 12;
    public const Int32 DisplayListHeaderBytes = 16;
    public const Int32 FontAssetHeaderBytes = 12;
    public const Int32 ImageAssetHeaderBytes = 24;
    public const Int32 MediaChunkHeaderBytes = 24;
    public const Int32 FontRequestPacketBytes = 8;
    public const Int32 MediaFileRequestPacketBytes = 28;

    public static Boolean ComputeDirtyBounds(
        ReadOnlySpan<UInt32> current,
        ReadOnlySpan<UInt32> previous,
        Int32 width,
        Int32 height,
        Boolean forceFull,
        out Int32 dirtyX,
        out Int32 dirtyY,
        out Int32 dirtyW,
        out Int32 dirtyH)
    {
        Int32 total = width * height;
        if (width <= 0 || height <= 0 || current.Length < total)
        {
            dirtyX = dirtyY = dirtyW = dirtyH = 0;
            return false;
        }

        if (forceFull || previous.Length != total)
        {
            dirtyX = 0;
            dirtyY = 0;
            dirtyW = width;
            dirtyH = height;
            return true;
        }

        Int32 minX = width;
        Int32 minY = height;
        Int32 maxX = -1;
        Int32 maxY = -1;

        for (Int32 y = 0; y < height; y++)
        {
            Int32 rowOff = y * width;
            ReadOnlySpan<UInt32> curRow = current.Slice(rowOff, width);
            ReadOnlySpan<UInt32> prevRow = previous.Slice(rowOff, width);
            if (curRow.SequenceEqual(prevRow))
            {
                continue;
            }

            if (y < minY) minY = y;
            if (y > maxY) maxY = y;

            Int32 x0 = 0;
            while (x0 < width && curRow[x0] == prevRow[x0]) x0++;
            Int32 x1 = width - 1;
            while (x1 > x0 && curRow[x1] == prevRow[x1]) x1--;

            if (x0 < minX) minX = x0;
            if (x1 > maxX) maxX = x1;
        }

        if (maxX < minX || maxY < minY)
        {
            dirtyX = dirtyY = dirtyW = dirtyH = 0;
            return false;
        }

        dirtyX = minX;
        dirtyY = minY;
        dirtyW = (maxX - minX) + 1;
        dirtyH = (maxY - minY) + 1;
        return true;
    }

    public static unsafe Int32 EncodeFrameDeltaInto(
        ReadOnlySpan<UInt32> pixels,
        Int32 fullW,
        Int32 fullH,
        Int32 dirtyX,
        Int32 dirtyY,
        Int32 dirtyW,
        Int32 dirtyH,
        Boolean preferRgb565,
        Boolean isKeyFrame,
        ref Byte[] scratchBuf)
    {
        Int32 pixelCount = dirtyW * dirtyH;
        Byte flags = isKeyFrame ? FlagKeyFrame : (Byte)0;

        if (!preferRgb565)
        {
            Int32 rawBgraLen = pixelCount * 4;
            Int32 raw565Len = pixelCount * 2;
            Int32 needBuf = FrameHeaderBytes + Math.Max(rawBgraLen, raw565Len);
            if (scratchBuf.Length < needBuf)
            {
                scratchBuf = new Byte[Math.Max(needBuf, 256 * 1024)];
            }

            if (pixelCount <= 4096)
            {
                WriteFrameHeader(scratchBuf, PixelFormatBgra32, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, rawBgraLen);
                Int32 off = FrameHeaderBytes;
                Int32 rowBytes = dirtyW * 4;
                for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
                {
                    MemoryMarshal.AsBytes(pixels.Slice((y * fullW) + dirtyX, dirtyW)).CopyTo(scratchBuf.AsSpan(off, rowBytes));
                    off += rowBytes;
                }

                return FrameHeaderBytes + rawBgraLen;
            }

            // Encode single-pass lossless RLE32 straight into scratchBuf.
            // For large noisy/gradient regions (> 65K pixels) where RLE32 exceeds raw RGB565 size,
            // switch immediately to uncompressed raw RGB565 (zero Deflate CPU cost, 50% USB bandwidth!).
            Int32 maxRleBytes = pixelCount > 65536 ? (raw565Len - 64) : (rawBgraLen - 64);
            Int32 outPos = FrameHeaderBytes;
            Boolean rleFit = true;

            fixed (UInt32* srcBase = pixels)
            fixed (Byte* dstBase = scratchBuf)
            {
                for (Int32 y = dirtyY; y < dirtyY + dirtyH && rleFit; y++)
                {
                    UInt32* row = srcBase + (y * fullW) + dirtyX;
                    Int32 x = 0;
                    while (x < dirtyW)
                    {
                        UInt32 v = row[x];
                        Int32 run = 1;
                        while (x + run < dirtyW && run < 128 && row[x + run] == v)
                        {
                            run++;
                        }

                        if (run >= 3)
                        {
                            if (outPos + 5 > FrameHeaderBytes + maxRleBytes) { rleFit = false; break; }
                            dstBase[outPos++] = (Byte)(0x80 | (run - 1));
                            *(UInt32*)(dstBase + outPos) = v;
                            outPos += 4;
                            x += run;
                        }
                        else
                        {
                            Int32 litStart = x;
                            x += run;
                            while (x < dirtyW && (x - litStart) < 128)
                            {
                                if (x + 2 < dirtyW && row[x] == row[x + 1] && row[x] == row[x + 2])
                                {
                                    break;
                                }

                                x++;
                            }

                            Int32 litCount = x - litStart;
                            Int32 litBytes = litCount * 4;
                            if (outPos + 1 + litBytes > FrameHeaderBytes + maxRleBytes) { rleFit = false; break; }
                            dstBase[outPos++] = (Byte)(litCount - 1);
                            Buffer.MemoryCopy(row + litStart, dstBase + outPos, litBytes, litBytes);
                            outPos += litBytes;
                        }
                    }
                }

                if (rleFit)
                {
                    Int32 payLen = outPos - FrameHeaderBytes;
                    WriteFrameHeader(scratchBuf, PixelFormatBgra32, (Byte)(flags | FlagRle32), fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, payLen);
                    return outPos;
                }

                if (pixelCount > 65536)
                {
                    WriteFrameHeader(scratchBuf, PixelFormatRgb565, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, raw565Len);
                    UInt16* d16 = (UInt16*)(dstBase + FrameHeaderBytes);
                    for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
                    {
                        UInt32* row = srcBase + (y * fullW) + dirtyX;
                        for (Int32 x = 0; x < dirtyW; x++)
                        {
                            UInt32 p = row[x];
                            *d16++ = (UInt16)((((p >> 16) & 0xF8U) << 8) | (((p >> 8) & 0xFCU) << 3) | ((p & 0xF8U) >> 3));
                        }
                    }

                    return FrameHeaderBytes + raw565Len;
                }
            }

            WriteFrameHeader(scratchBuf, PixelFormatBgra32, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, rawBgraLen);
            Int32 rawOff = FrameHeaderBytes;
            Int32 rBytes = dirtyW * 4;
            for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
            {
                MemoryMarshal.AsBytes(pixels.Slice((y * fullW) + dirtyX, dirtyW)).CopyTo(scratchBuf.AsSpan(rawOff, rBytes));
                rawOff += rBytes;
            }

            return FrameHeaderBytes + rawBgraLen;
        }

        Byte[] fallbackPkt = EncodeFrameDelta(pixels, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, preferRgb565: true, isKeyFrame);
        if (scratchBuf.Length < fallbackPkt.Length) scratchBuf = new Byte[fallbackPkt.Length];
        Buffer.BlockCopy(fallbackPkt, 0, scratchBuf, 0, fallbackPkt.Length);
        return fallbackPkt.Length;
    }

    public static unsafe Byte[] EncodeFrameDelta(
        ReadOnlySpan<UInt32> pixels,
        Int32 fullW,
        Int32 fullH,
        Int32 dirtyX,
        Int32 dirtyY,
        Int32 dirtyW,
        Int32 dirtyH,
        Boolean preferRgb565,
        Boolean isKeyFrame)
    {
        Int32 pixelCount = dirtyW * dirtyH;
        Byte flags = isKeyFrame ? FlagKeyFrame : (Byte)0;

        // Ultra-fast lossless BGRA32 path: direct raw for small dirty rects, single-pass RLE32 for larger regions
        // (~30x faster than Deflate on ARMv7 with crisp lossless 32-bit pixels and zero RGB565 banding).
        if (!preferRgb565)
        {
            Int32 rawBytesLen = pixelCount * 4;
            if (pixelCount <= 4096)
            {
                Byte[] rawPkt = new Byte[FrameHeaderBytes + rawBytesLen];
                WriteFrameHeader(rawPkt, PixelFormatBgra32, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, rawBytesLen);
                Int32 off = FrameHeaderBytes;
                Int32 rowBytes = dirtyW * 4;
                for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
                {
                    MemoryMarshal.AsBytes(pixels.Slice((y * fullW) + dirtyX, dirtyW)).CopyTo(rawPkt.AsSpan(off, rowBytes));
                    off += rowBytes;
                }

                return rawPkt;
            }

            // Encode single-pass RLE32 straight into a scratch buffer bounded by rawBytesLen;
            // if RLE32 ever approaches raw size (e.g. noisy full-screen photo), emit raw BGRA32 immediately.
            Int32 maxRleBytes = rawBytesLen - 64;
            Byte[] rleBuf = new Byte[FrameHeaderBytes + rawBytesLen];
            Int32 outPos = FrameHeaderBytes;
            Boolean rleFit = true;

            fixed (UInt32* srcBase = pixels)
            fixed (Byte* dstBase = rleBuf)
            {
                for (Int32 y = dirtyY; y < dirtyY + dirtyH && rleFit; y++)
                {
                    UInt32* row = srcBase + (y * fullW) + dirtyX;
                    Int32 x = 0;
                    while (x < dirtyW)
                    {
                        UInt32 v = row[x];
                        Int32 run = 1;
                        while (x + run < dirtyW && run < 128 && row[x + run] == v)
                        {
                            run++;
                        }

                        if (run >= 3)
                        {
                            if (outPos + 5 > FrameHeaderBytes + maxRleBytes) { rleFit = false; break; }
                            dstBase[outPos++] = (Byte)(0x80 | (run - 1));
                            *(UInt32*)(dstBase + outPos) = v;
                            outPos += 4;
                            x += run;
                        }
                        else
                        {
                            Int32 litStart = x;
                            x += run;
                            while (x < dirtyW && (x - litStart) < 128)
                            {
                                if (x + 2 < dirtyW && row[x] == row[x + 1] && row[x] == row[x + 2])
                                {
                                    break;
                                }

                                x++;
                            }

                            Int32 litCount = x - litStart;
                            Int32 litBytes = litCount * 4;
                            if (outPos + 1 + litBytes > FrameHeaderBytes + maxRleBytes) { rleFit = false; break; }
                            dstBase[outPos++] = (Byte)(litCount - 1);
                            Buffer.MemoryCopy(row + litStart, dstBase + outPos, litBytes, litBytes);
                            outPos += litBytes;
                        }
                    }
                }
            }

            if (rleFit)
            {
                Int32 payLen = outPos - FrameHeaderBytes;
                Byte[] pkt = new Byte[outPos];
                WriteFrameHeader(pkt, PixelFormatBgra32, (Byte)(flags | FlagRle32), fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, payLen);
                Buffer.BlockCopy(rleBuf, FrameHeaderBytes, pkt, FrameHeaderBytes, payLen);
                return pkt;
            }

            // Fallback to raw uncompressed BGRA32 (already allocated in rleBuf!)
            WriteFrameHeader(rleBuf, PixelFormatBgra32, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, rawBytesLen);
            Int32 rawOff = FrameHeaderBytes;
            Int32 rBytes = dirtyW * 4;
            for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
            {
                MemoryMarshal.AsBytes(pixels.Slice((y * fullW) + dirtyX, dirtyW)).CopyTo(rleBuf.AsSpan(rawOff, rBytes));
                rawOff += rBytes;
            }

            return rleBuf;
        }

        // Legacy RGB565 + Deflate path (kept for ultra-low-bandwidth/compat tests)
        Byte[] raw565 = new Byte[pixelCount * 2];
        Int32 dst = 0;
        for (Int32 y = dirtyY; y < dirtyY + dirtyH; y++)
        {
            Int32 rowOff = y * fullW;
            for (Int32 x = dirtyX; x < dirtyX + dirtyW; x++)
            {
                UInt32 p = pixels[rowOff + x];
                UInt16 c565 = (UInt16)((((p >> 16) & 0xF8U) << 8) | (((p >> 8) & 0xFCU) << 3) | ((p & 0xF8U) >> 3));
                raw565[dst++] = (Byte)(c565 & 0xFFU);
                raw565[dst++] = (Byte)(c565 >> 8);
            }
        }

        Byte[] payload;
        using (MemoryStream ms = new(Math.Min(raw565.Length, 65536)))
        {
            using (DeflateStream ds = new(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                ds.Write(raw565, 0, raw565.Length);
            }

            if (ms.Length < raw565.Length)
            {
                payload = ms.ToArray();
                flags |= FlagDeflate;
            }
            else
            {
                payload = raw565;
            }
        }

        Byte[] packet = new Byte[FrameHeaderBytes + payload.Length];
        WriteFrameHeader(packet, PixelFormatRgb565, flags, fullW, fullH, dirtyX, dirtyY, dirtyW, dirtyH, payload.Length);
        Buffer.BlockCopy(payload, 0, packet, FrameHeaderBytes, payload.Length);
        return packet;
    }

    private static void WriteFrameHeader(
        Span<Byte> packet,
        Byte fmt,
        Byte flags,
        Int32 fullW,
        Int32 fullH,
        Int32 dirtyX,
        Int32 dirtyY,
        Int32 dirtyW,
        Int32 dirtyH,
        Int32 payloadLen)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(packet.Slice(0, 4), Magic);
        packet[4] = MsgFrameDelta;
        packet[5] = fmt;
        packet[6] = flags;
        packet[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(8, 2), (UInt16)fullW);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(10, 2), (UInt16)fullH);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(12, 2), (UInt16)dirtyX);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(14, 2), (UInt16)dirtyY);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(16, 2), (UInt16)dirtyW);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(18, 2), (UInt16)dirtyH);
        BinaryPrimitives.WriteInt32LittleEndian(packet.Slice(20, 4), payloadLen);
    }

    public static unsafe Boolean TryDecodeFramePayloadToArgb(
        in LumosDesktopFrameDelta delta,
        UInt32[] dstArgb,
        Int32 dstWidth,
        Int32 dstHeight)
    {
        if (delta.DirtyWidth <= 0 || delta.DirtyHeight <= 0 ||
            delta.DirtyX < 0 || delta.DirtyY < 0 ||
            delta.DirtyX + delta.DirtyWidth > dstWidth ||
            delta.DirtyY + delta.DirtyHeight > dstHeight ||
            dstArgb.Length < dstWidth * dstHeight)
        {
            return false;
        }

        if ((delta.Flags & FlagRle32) != 0 && delta.PixelFormat == PixelFormatBgra32)
        {
            Int32 srcPos = 0;
            Int32 srcLen = delta.Payload.Length;
            fixed (Byte* srcBase = delta.Payload)
            fixed (UInt32* dstBase = dstArgb)
            {
                for (Int32 y = delta.DirtyY; y < delta.DirtyY + delta.DirtyHeight; y++)
                {
                    UInt32* dstRow = dstBase + (y * dstWidth) + delta.DirtyX;
                    Int32 x = 0;
                    while (x < delta.DirtyWidth)
                    {
                        if (srcPos >= srcLen) return false;
                        Byte ctrl = srcBase[srcPos++];
                        Int32 count = (ctrl & 0x7F) + 1;
                        if (x + count > delta.DirtyWidth) return false;
                        if ((ctrl & 0x80) != 0)
                        {
                            if (srcPos + 4 > srcLen) return false;
                            UInt32 px = *(UInt32*)(srcBase + srcPos);
                            srcPos += 4;
                            for (Int32 k = 0; k < count; k++) dstRow[x++] = px;
                        }
                        else
                        {
                            Int32 bytes = count * 4;
                            if (srcPos + bytes > srcLen) return false;
                            Buffer.MemoryCopy(srcBase + srcPos, dstRow + x, bytes, bytes);
                            srcPos += bytes;
                            x += count;
                        }
                    }
                }
            }

            return true;
        }

        Int32 bytesPerPixel = delta.PixelFormat == PixelFormatRgb565 ? 2 : 4;
        Int32 expectedBytes = delta.DirtyWidth * delta.DirtyHeight * bytesPerPixel;
        Byte[] raw;

        if ((delta.Flags & FlagDeflate) != 0)
        {
            raw = new Byte[expectedBytes];
            try
            {
                using MemoryStream ms = new(delta.Payload);
                using DeflateStream ds = new(ms, CompressionMode.Decompress);
                Int32 readTotal = 0;
                while (readTotal < expectedBytes)
                {
                    Int32 n = ds.Read(raw, readTotal, expectedBytes - readTotal);
                    if (n <= 0) break;
                    readTotal += n;
                }

                if (readTotal < expectedBytes) return false;
            }
            catch
            {
                return false;
            }
        }
        else
        {
            if (delta.Payload.Length < expectedBytes) return false;
            raw = delta.Payload;
        }

        Int32 src = 0;
        if (delta.PixelFormat == PixelFormatRgb565)
        {
            for (Int32 y = delta.DirtyY; y < delta.DirtyY + delta.DirtyHeight; y++)
            {
                Int32 rowOff = y * dstWidth;
                for (Int32 x = delta.DirtyX; x < delta.DirtyX + delta.DirtyWidth; x++)
                {
                    UInt16 c565 = (UInt16)(raw[src] | (raw[src + 1] << 8));
                    src += 2;
                    UInt32 r = ((UInt32)((c565 >> 11) & 0x1F) * 255U) / 31U;
                    UInt32 g = ((UInt32)((c565 >> 5) & 0x3F) * 255U) / 63U;
                    UInt32 b = ((UInt32)(c565 & 0x1F) * 255U) / 31U;
                    dstArgb[rowOff + x] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
        else
        {
            Int32 rowBytes = delta.DirtyWidth * 4;
            for (Int32 y = delta.DirtyY; y < delta.DirtyY + delta.DirtyHeight; y++)
            {
                Span<Byte> dstRow = MemoryMarshal.AsBytes(dstArgb.AsSpan((y * dstWidth) + delta.DirtyX, delta.DirtyWidth));
                raw.AsSpan(src, rowBytes).CopyTo(dstRow);
                src += rowBytes;
            }
        }

        return true;
    }

    public static void WriteHelloPacket(Span<Byte> dst, Int32 width, Int32 height, Int32 scalePct, Byte capabilities = 0)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgHello;
        dst[5] = capabilities;
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(6, 2), (UInt16)Math.Clamp(width, 640, 3840));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(8, 2), (UInt16)Math.Clamp(height, 360, 2160));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(10, 2), (UInt16)Math.Clamp(scalePct, 75, 250));
    }

    public static unsafe Byte[] EncodeImageAssetPacket(
        UInt64 imageId,
        RgbaImage img,
        Boolean hasAlpha,
        Boolean isVolatile,
        Boolean allowJpeg)
    {
        Int32 w = img.Width;
        Int32 h = img.Height;
        Int32 pixelCount = w * h;
        Byte flags = (Byte)((isVolatile ? ImageFlagVolatile : 0) | (hasAlpha ? ImageFlagStraightAlpha : 0));

        // Opaque medium/large photographic or live-stream images compress 20x-50x via fast baseline JPEG!
        if (!hasAlpha && allowJpeg && w >= 64 && h >= 64 && pixelCount >= 8192)
        {
            Int32 quality = isVolatile ? 74 : 84;
            Byte[] jpg = LumosFastJpegEncoder.EncodeArgb(img.Pixels, w, h, quality);
            if (jpg.Length > 0 && jpg.Length < pixelCount * 2)
            {
                return BuildImageAssetPacket(imageId, w, h, ImageCodecJpeg, flags, jpg, jpg.Length);
            }
        }

        // Lossless RLE32 for alpha-transparent icons/overlays and small crisp graphics
        Int32 rawBytesLen = pixelCount * 4;
        if (pixelCount > 512)
        {
            Byte[] rleBuf = new Byte[rawBytesLen];
            Int32 outPos = 0;
            Int32 maxRle = rawBytesLen - 32;
            Boolean fit = true;

            fixed (UInt32* srcBase = img.Pixels)
            fixed (Byte* dstBase = rleBuf)
            {
                for (Int32 y = 0; y < h && fit; y++)
                {
                    UInt32* row = srcBase + (y * w);
                    Int32 x = 0;
                    while (x < w)
                    {
                        UInt32 v = row[x];
                        Int32 run = 1;
                        while (x + run < w && run < 128 && row[x + run] == v) run++;
                        if (run >= 3)
                        {
                            if (outPos + 5 > maxRle) { fit = false; break; }
                            dstBase[outPos++] = (Byte)(0x80 | (run - 1));
                            *(UInt32*)(dstBase + outPos) = v;
                            outPos += 4;
                            x += run;
                        }
                        else
                        {
                            Int32 litStart = x;
                            x += run;
                            while (x < w && (x - litStart) < 128)
                            {
                                if (x + 2 < w && row[x] == row[x + 1] && row[x] == row[x + 2]) break;
                                x++;
                            }

                            Int32 litCount = x - litStart;
                            Int32 litBytes = litCount * 4;
                            if (outPos + 1 + litBytes > maxRle) { fit = false; break; }
                            dstBase[outPos++] = (Byte)(litCount - 1);
                            Buffer.MemoryCopy(row + litStart, dstBase + outPos, litBytes, litBytes);
                            outPos += litBytes;
                        }
                    }
                }
            }

            if (fit)
            {
                return BuildImageAssetPacket(imageId, w, h, ImageCodecRle32, flags, rleBuf, outPos);
            }
        }

        Byte[] rawPkt = new Byte[ImageAssetHeaderBytes + rawBytesLen];
        WriteImageAssetHeader(rawPkt, imageId, w, h, ImageCodecRawBgra32, flags, rawBytesLen);
        MemoryMarshal.AsBytes(img.Pixels.AsSpan(0, pixelCount)).CopyTo(rawPkt.AsSpan(ImageAssetHeaderBytes, rawBytesLen));
        return rawPkt;
    }

    private static Byte[] BuildImageAssetPacket(UInt64 imageId, Int32 w, Int32 h, Byte codec, Byte flags, Byte[] payload, Int32 payloadLen)
    {
        Byte[] pkt = new Byte[ImageAssetHeaderBytes + payloadLen];
        WriteImageAssetHeader(pkt, imageId, w, h, codec, flags, payloadLen);
        Buffer.BlockCopy(payload, 0, pkt, ImageAssetHeaderBytes, payloadLen);
        return pkt;
    }

    private static void WriteImageAssetHeader(Span<Byte> dst, UInt64 imageId, Int32 w, Int32 h, Byte codec, Byte flags, Int32 payloadLen)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgImageAsset;
        dst[5] = codec;
        dst[6] = flags;
        dst[7] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), imageId);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(16, 2), (UInt16)Math.Clamp(w, 1, 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(18, 2), (UInt16)Math.Clamp(h, 1, 65535));
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(20, 4), payloadLen);
    }

    public static void WriteResizePacket(Span<Byte> dst, Int32 width, Int32 height, Int32 scalePct)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgResize;
        dst[5] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(6, 2), (UInt16)Math.Clamp(width, 640, 3840));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(8, 2), (UInt16)Math.Clamp(height, 360, 2160));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(10, 2), (UInt16)Math.Clamp(scalePct, 75, 250));
    }

    public static void WriteInputPacket(Span<Byte> dst, in LumosDesktopInputEvent ev)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgInput;
        dst[5] = (Byte)ev.Kind;
        dst[6] = (Byte)((ev.Button & 0x0F) | (((Byte)ev.Modifiers & 0x0F) << 4));
        dst[7] = 0;
        BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(8, 2), (Int16)Math.Clamp(ev.X, -32768, 32767));
        BinaryPrimitives.WriteInt16LittleEndian(dst.Slice(10, 2), (Int16)Math.Clamp(ev.Y, -32768, 32767));
        Int32 payload = ev.Kind == LumosDesktopInputKind.TextChar ? ev.TextChar : ev.DeltaOrKey;
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(12, 4), payload);
    }

    public static Boolean TryParseInputPacket(ReadOnlySpan<Byte> src, out LumosDesktopInputEvent ev)
    {
        ev = default;
        if (src.Length < InputPacketBytes || BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(0, 4)) != Magic || src[4] != MsgInput)
        {
            return false;
        }

        LumosDesktopInputKind kind = (LumosDesktopInputKind)src[5];
        Byte packed = src[6];
        Int32 button = packed & 0x0F;
        LumosDesktopModifiers mods = (LumosDesktopModifiers)((packed >> 4) & 0x0F);
        Int32 x = BinaryPrimitives.ReadInt16LittleEndian(src.Slice(8, 2));
        Int32 y = BinaryPrimitives.ReadInt16LittleEndian(src.Slice(10, 2));
        Int32 payload = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(12, 4));
        Char ch = kind == LumosDesktopInputKind.TextChar ? (Char)(payload & 0xFFFF) : '\0';
        ev = new LumosDesktopInputEvent(kind, x, y, button, payload, ch, mods);
        return true;
    }

    public static void WriteStatusPacket(Span<Byte> dst, Boolean isLocked, Byte mode, Int32 openAppsCount)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgStatus;
        dst[5] = isLocked ? (Byte)1 : (Byte)0;
        dst[6] = mode;
        dst[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(8, 2), (UInt16)Math.Clamp(openAppsCount, 0, 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(10, 2), 0);
    }

    public static void WriteAudioControlPacket(Span<Byte> dst, Boolean forwardEnabled, Boolean duckPhoneSpeaker, Int32 sampleRate = 48000)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgAudioControl;
        Byte flags = 0;
        if (forwardEnabled) flags |= AudioFlagForward;
        if (duckPhoneSpeaker) flags |= AudioFlagDuckSpeaker;
        dst[5] = flags;
        dst[6] = 0;
        dst[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(8, 4), sampleRate);
    }

    public static Boolean TryParseAudioControl(ReadOnlySpan<Byte> src, out Boolean forwardEnabled, out Boolean duckPhoneSpeaker, out Int32 sampleRate)
    {
        forwardEnabled = false;
        duckPhoneSpeaker = false;
        sampleRate = 48000;
        if (src.Length < AudioControlPacketBytes || BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(0, 4)) != Magic || src[4] != MsgAudioControl)
        {
            return false;
        }

        Byte flags = src[5];
        forwardEnabled = (flags & AudioFlagForward) != 0;
        duckPhoneSpeaker = (flags & AudioFlagDuckSpeaker) != 0;
        Int32 sr = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(8, 4));
        if (sr >= 8000 && sr <= 192000)
        {
            sampleRate = sr;
        }

        return true;
    }

    public static void WriteAudioStatePacket(Span<Byte> dst, Boolean forwardEnabled, Boolean duckPhoneSpeaker, Int32 sampleRate = 48000)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgAudioState;
        Byte flags = 0;
        if (forwardEnabled) flags |= AudioFlagForward;
        if (duckPhoneSpeaker) flags |= AudioFlagDuckSpeaker;
        dst[5] = flags;
        dst[6] = 0;
        dst[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(8, 4), sampleRate);
    }

    public static Boolean TryParseAudioState(ReadOnlySpan<Byte> src, out Boolean forwardEnabled, out Boolean duckPhoneSpeaker, out Int32 sampleRate)
    {
        forwardEnabled = false;
        duckPhoneSpeaker = false;
        sampleRate = 48000;
        if (src.Length < AudioControlPacketBytes || BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(0, 4)) != Magic || src[4] != MsgAudioState)
        {
            return false;
        }

        Byte flags = src[5];
        forwardEnabled = (flags & AudioFlagForward) != 0;
        duckPhoneSpeaker = (flags & AudioFlagDuckSpeaker) != 0;
        Int32 sr = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(8, 4));
        if (sr >= 8000 && sr <= 192000)
        {
            sampleRate = sr;
        }

        return true;
    }

    public static void WriteAudioPcmHeader(Span<Byte> dst, Int32 payloadBytes, Byte channels = 2, Byte bitsPerSample = 16)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), Magic);
        dst[4] = MsgAudioPcm;
        dst[5] = channels;
        dst[6] = bitsPerSample;
        dst[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(8, 4), Math.Max(0, payloadBytes));
    }

    public static Boolean ReadExact(Stream stream, Byte[] buffer, Int32 offset, Int32 count)
    {
        Int32 got = 0;
        while (got < count)
        {
            Int32 n = stream.Read(buffer, offset + got, count - got);
            if (n <= 0) return false;
            got += n;
        }

        return true;
    }
}

/// <summary>
/// Generic USB/Network desktop display server listening on TCP port 2326.
/// Automatically adds secondary link-local 169.254.42.1/16 on usb0 so Windows, Linux, and macOS
/// hosts connect over USB CDC NCM with zero manual IP configuration.
/// </summary>
public sealed class LumosUsbDisplayServerOutput : ILumosDisplayOutput
{
    private sealed class PendingDisplayListSnapshot
    {
        public Byte[] Packet = [];
        public UInt64 Hash;
        public List<LumosReferencedImage> Images = [];
    }

    private readonly Int32 _port;
    private readonly Boolean _lowRamMode;
    private readonly Object _sendLock = new();
    private readonly Object _frameSlotLock = new();
    private readonly AutoResetEvent _frameReady = new(false);
    private readonly AutoResetEvent _audioReady = new(false);
    private readonly ConcurrentQueue<LumosDesktopInputEvent> _inputQueue = new();
    private readonly ConcurrentQueue<(Byte Kind, Byte[] Payload)> _clipboardQueue = new();
    private readonly ConcurrentQueue<Byte[]> _audioOutQueue = new();
    private readonly Dictionary<UInt64, UInt64> _sentImages = [];
    private readonly LinkedList<UInt64> _sentImageLru = [];
    private readonly Object _mediaLock = new();
    private readonly Dictionary<UInt32, String> _mediaFiles = [];

    private TcpListener? _listener;
    private Thread? _acceptThread;
    private Thread? _senderThread;
    private Thread? _audioThread;
    private volatile Boolean _disposed;
    private volatile Boolean _connected;
    private volatile Boolean _helloReceived;
    private volatile Byte _clientCaps;
    private volatile Boolean _geometryChanged;
    private volatile Boolean _forceKeyFrame = true;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private Int32 _width = 1280;
    private Int32 _height = 720;
    private Single _scale = 1.0f;
    private UInt32[] _prevSentFrame = [];
    private UInt32[] _stagingFrame = [];
    private UInt32[] _workFrame = [];
    private Byte[] _encodeScratch = [];
    private Int32 _stagingW;
    private Int32 _stagingH;
    private Boolean _hasPendingFrame;
    private PendingDisplayListSnapshot? _pendingDisplayList;
    private UInt64 _lastSentDisplayListHash;
    private Int64 _lastUsbNetEnsureMs;

    private static readonly String[][] FontStylePaths =
    [
        ["/usr/share/fonts/dejavu/DejaVuSans.ttf"],
        ["/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"],
        ["/usr/share/fonts/dejavu/DejaVuSerif-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSerif.ttf"],
        ["/opt/lumos/fonts/fa7-free-regular.otf", "/opt/lumos/fonts/fa7-free-solid.otf"],
        ["/opt/lumos/fonts/fa7-free-solid.otf", "/opt/lumos/fonts/fa7-free-regular.otf"],
        ["/opt/lumos/fonts/fa7-free-brands.otf"],
        ["/usr/share/fonts/dejavu/DejaVuSans-ExtraLight.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"],
        ["/usr/share/fonts/dejavu/DejaVuSansMono.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"]
    ];

    public String OutputName => $"USB Desktop Stream (TCP :{_port})";
    public Boolean IsConnected => _connected && !_disposed;
    public Boolean IsHandshakeReady => _connected && _helloReceived && !_disposed;
    public Boolean SupportsVectorDisplayList => _connected && _helloReceived && (_clientCaps & LumosDesktopProtocol.CapVectorDisplayList) != 0;
    public Boolean SupportsRemoteVideo => _connected && _helloReceived && (_clientCaps & LumosDesktopProtocol.CapVideoPassthrough) != 0;
    public Int32 Width => _width;
    public Int32 Height => _height;
    public Single Scale => _scale;

    public LumosUsbDisplayServerOutput(Int32 port = LumosDesktopProtocol.DefaultPort, Boolean lowRamMode = false)
    {
        _port = port;
        _lowRamMode = lowRamMode;
        LumosCompanionAudioBridge.SetHostStateNotifier(SendAudioState);
    }

    public void Start()
    {
        if (_disposed || _listener is not null) return;
        EnsureUsbLinkLocalAddress();

        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start(8);
            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "LumosDesktopServer"
            };
            _acceptThread.Start();

            _senderThread = new Thread(SenderLoop)
            {
                IsBackground = true,
                Name = "LumosDesktopSender"
            };
            _senderThread.Start();

            _audioThread = new Thread(AudioSendLoop)
            {
                IsBackground = true,
                Name = "LumosDesktopAudioSender"
            };
            _audioThread.Start();
        }
        catch
        {
            _listener = null;
        }
    }

    public void EnsureUsbLinkLocalAddressIfNeeded(Int64 nowMs)
    {
        if (!OperatingSystem.IsLinux() || _connected || nowMs - _lastUsbNetEnsureMs < 5000) return;
        _lastUsbNetEnsureMs = nowMs;
        EnsureUsbLinkLocalAddress();
    }

    private static unsafe void EnsureUsbLinkLocalAddress()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (!Directory.Exists("/sys/class/net/usb0")) return;

        try
        {
            if (File.Exists("/proc/net/fib_trie"))
            {
                String trie = File.ReadAllText("/proc/net/fib_trie");
                if (trie.Contains(LumosDesktopProtocol.DefaultUsbLinkLocalIp, StringComparison.Ordinal))
                {
                    return;
                }
            }
        }
        catch { }

        // Assign secondary RFC 3927 link-local address 169.254.42.1/16 on alias "usb0:ll"
        // directly via Linux kernel ioctl (zero external ip/ifconfig binary dependency, preserves 172.16.42.1/24).
        const Int32 AfInet = 2;
        const Int32 SockDgram = 2;
        const UInt32 SiocGIfflags = 0x8913;
        const UInt32 SiocSIfflags = 0x8914;
        const UInt32 SiocSIfAddr = 0x8916;
        const UInt32 SiocSIfNetmask = 0x891C;
        const UInt16 IffUp = 0x0001;
        const UInt16 IffRunning = 0x0040;

        Int32 sock = NativeLinuxInterop.Socket(AfInet, SockDgram, 0);
        if (sock < 0) return;
        try
        {
            Byte* ifr = stackalloc Byte[40];

            // 1. Set secondary alias IP: usb0:ll -> 169.254.42.1
            new Span<Byte>(ifr, 40).Clear();
            ReadOnlySpan<Byte> aliasName = "usb0:ll"u8;
            aliasName.CopyTo(new Span<Byte>(ifr, 16));
            BinaryPrimitives.WriteUInt16LittleEndian(new Span<Byte>(ifr + 16, 2), AfInet);
            ifr[20] = 169;
            ifr[21] = 254;
            ifr[22] = 42;
            ifr[23] = 1;
            _ = NativeLinuxInterop.Ioctl(sock, SiocSIfAddr, ifr);

            // 2. Set netmask: 255.255.0.0 (/16)
            new Span<Byte>(ifr + 16, 24).Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(new Span<Byte>(ifr + 16, 2), AfInet);
            ifr[20] = 255;
            ifr[21] = 255;
            ifr[22] = 0;
            ifr[23] = 0;
            _ = NativeLinuxInterop.Ioctl(sock, SiocSIfNetmask, ifr);

            // 3. Ensure base interface usb0 is UP + RUNNING
            new Span<Byte>(ifr, 40).Clear();
            "usb0"u8.CopyTo(new Span<Byte>(ifr, 16));
            if (NativeLinuxInterop.Ioctl(sock, SiocGIfflags, ifr) == 0)
            {
                UInt16 flags = BinaryPrimitives.ReadUInt16LittleEndian(new Span<Byte>(ifr + 16, 2));
                flags |= IffUp | IffRunning;
                BinaryPrimitives.WriteUInt16LittleEndian(new Span<Byte>(ifr + 16, 2), flags);
                _ = NativeLinuxInterop.Ioctl(sock, SiocSIfflags, ifr);
            }
        }
        catch { }
        finally
        {
            _ = NativeLinuxInterop.Close(sock);
        }
    }

    public Boolean ConsumeGeometryChanged()
    {
        if (!_geometryChanged) return false;
        _geometryChanged = false;
        return true;
    }

    public Boolean TryDequeueInput(out LumosDesktopInputEvent ev)
    {
        if (!_inputQueue.TryDequeue(out ev))
        {
            return false;
        }

        // Coalesce bursty consecutive mouse-move events so pointer hover stays 1:1 with zero backlog
        if (ev.Kind == LumosDesktopInputKind.PointerMove)
        {
            while (_inputQueue.TryPeek(out LumosDesktopInputEvent next) && next.Kind == LumosDesktopInputKind.PointerMove)
            {
                if (_inputQueue.TryDequeue(out LumosDesktopInputEvent newer))
                {
                    ev = newer;
                }
            }
        }

        return true;
    }

    public void PresentFrame(ReadOnlySpan<UInt32> argbPixels, Int32 width, Int32 height)
    {
        if (!_connected || _disposed || width <= 0 || height <= 0 || argbPixels.Length < width * height)
        {
            return;
        }

        Int32 total = width * height;
        lock (_frameSlotLock)
        {
            if (_stagingFrame.Length != total)
            {
                _stagingFrame = new UInt32[total];
            }

            argbPixels.Slice(0, total).CopyTo(_stagingFrame);
            _stagingW = width;
            _stagingH = height;
            _hasPendingFrame = true;
        }

        _frameReady.Set();
    }

    public void PresentDisplayList(LumosDisplayListWriter writer)
    {
        if (!_connected || _disposed || writer is null || writer.Length <= 0)
        {
            return;
        }

        if (writer.MediaFiles.Count > 0)
        {
            lock (_mediaLock)
            {
                foreach (KeyValuePair<UInt32, String> kv in writer.MediaFiles)
                {
                    _mediaFiles[kv.Key] = kv.Value;
                }
            }
        }

        PendingDisplayListSnapshot snap = new()
        {
            Packet = writer.BuildPacket(),
            Hash = writer.ComputeHash(),
            Images = writer.ReferencedImages.Count > 0 ? [.. writer.ReferencedImages] : []
        };

        lock (_frameSlotLock)
        {
            _pendingDisplayList = snap;
            _hasPendingFrame = false;
        }

        _frameReady.Set();
    }

    private void SenderLoop()
    {
        while (!_disposed)
        {
            _frameReady.WaitOne(200);
            if (_disposed) break;
            if (!_connected) continue;

            PendingDisplayListSnapshot? dlSnap = null;
            Int32 w = 0;
            Int32 h = 0;
            Int32 total = 0;
            lock (_frameSlotLock)
            {
                if (_pendingDisplayList is not null)
                {
                    dlSnap = _pendingDisplayList;
                    _pendingDisplayList = null;
                }
                else if (_hasPendingFrame && _stagingW > 0 && _stagingH > 0 && _stagingFrame.Length >= _stagingW * _stagingH)
                {
                    w = _stagingW;
                    h = _stagingH;
                    total = w * h;
                    (_workFrame, _stagingFrame) = (_stagingFrame, _workFrame);
                    _hasPendingFrame = false;
                }
                else
                {
                    continue;
                }
            }

            if (dlSnap is not null)
            {
                SendDisplayListSnapshot(dlSnap);
                continue;
            }

            Boolean keyFrame = _forceKeyFrame || _prevSentFrame.Length != total;
            if (!LumosDesktopProtocol.ComputeDirtyBounds(
                    _workFrame.AsSpan(0, total), _prevSentFrame, w, h, keyFrame,
                    out Int32 dx, out Int32 dy, out Int32 dw, out Int32 dh))
            {
                continue;
            }

            Int32 pktLen = LumosDesktopProtocol.EncodeFrameDeltaInto(
                _workFrame.AsSpan(0, total), w, h, dx, dy, dw, dh,
                preferRgb565: _lowRamMode, isKeyFrame: keyFrame, ref _encodeScratch);

            lock (_sendLock)
            {
                NetworkStream? ns = _stream;
                if (ns is null || !_connected) continue;
                try
                {
                    ns.Write(_encodeScratch, 0, pktLen);
                    if (_prevSentFrame.Length != total)
                    {
                        _prevSentFrame = new UInt32[total];
                    }

                    _workFrame.AsSpan(0, total).CopyTo(_prevSentFrame);
                    _forceKeyFrame = false;
                }
                catch
                {
                    DropActiveClientLocked();
                }
            }
        }
    }

    private void SendDisplayListSnapshot(PendingDisplayListSnapshot snap)
    {
        Boolean allowJpeg = (_clientCaps & LumosDesktopProtocol.CapJpegImageCodec) != 0;
        Boolean anyImageSent = false;

        // 1. Upload any referenced images that the Companion GPU cache does not yet hold (or whose version changed)
        for (Int32 i = 0; i < snap.Images.Count && _connected && !_disposed; i++)
        {
            LumosReferencedImage ri = snap.Images[i];
            Boolean alreadyCached = _sentImages.TryGetValue(ri.ImageId, out UInt64 cachedVer) && cachedVer == ri.ContentVersion;
            if (alreadyCached) continue;

            Byte[] imgPkt = LumosDesktopProtocol.EncodeImageAssetPacket(
                ri.ImageId, ri.Image, ri.HasAlpha, ri.IsVolatileStream, allowJpeg);

            lock (_sendLock)
            {
                NetworkStream? ns = _stream;
                if (ns is null || !_connected) return;
                try
                {
                    ns.Write(imgPkt, 0, imgPkt.Length);
                }
                catch
                {
                    DropActiveClientLocked();
                    return;
                }
            }

            _sentImages[ri.ImageId] = ri.ContentVersion;
            if (!ri.IsVolatileStream)
            {
                _sentImageLru.Remove(ri.ImageId);
                _sentImageLru.AddLast(ri.ImageId);
                while (_sentImageLru.Count > 128)
                {
                    UInt64 oldest = _sentImageLru.First!.Value;
                    _sentImageLru.RemoveFirst();
                    _sentImages.Remove(oldest);
                }
            }

            anyImageSent = true;
        }

        // 2. Skip sending duplicate identical display lists unless forced or an image texture updated
        if (!_forceKeyFrame && !anyImageSent && snap.Hash == _lastSentDisplayListHash)
        {
            return;
        }

        lock (_sendLock)
        {
            NetworkStream? ns = _stream;
            if (ns is null || !_connected) return;
            try
            {
                ns.Write(snap.Packet, 0, snap.Packet.Length);
                _lastSentDisplayListHash = snap.Hash;
                _forceKeyFrame = false;
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    public void SendStatus(Boolean isLocked, Byte mode, Int32 openAppsCount)
    {
        if (!_connected || _disposed) return;
        Byte[] pkt = new Byte[LumosDesktopProtocol.StatusPacketBytes];
        LumosDesktopProtocol.WriteStatusPacket(pkt, isLocked, mode, openAppsCount);
        lock (_sendLock)
        {
            NetworkStream? ns = _stream;
            if (ns is null || !_connected) return;
            try
            {
                ns.Write(pkt, 0, pkt.Length);
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    public void SendClipboard(Byte kind, Byte[] payload)
    {
        if (!_connected || _disposed || payload is null || payload.Length == 0 || payload.Length > 16 * 1024 * 1024)
        {
            return;
        }

        Byte[] hdr = new Byte[LumosDesktopProtocol.ClipboardHeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), LumosDesktopProtocol.Magic);
        hdr[4] = LumosDesktopProtocol.MsgClipboardToHost;
        hdr[5] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(8, 4), payload.Length);

        lock (_sendLock)
        {
            NetworkStream? ns = _stream;
            if (ns is null || !_connected) return;
            try
            {
                ns.Write(hdr, 0, hdr.Length);
                ns.Write(payload, 0, payload.Length);
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    public void SendAccessibility(String announcement)
    {
        if (!_connected || _disposed || String.IsNullOrWhiteSpace(announcement)) return;
        Byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(announcement.Length > 256 ? announcement[..256] : announcement);
        Byte[] hdr = new Byte[LumosDesktopProtocol.ClipboardHeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), LumosDesktopProtocol.Magic);
        hdr[4] = LumosDesktopProtocol.MsgAccessibility;
        hdr[5] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(8, 4), utf8.Length);

        lock (_sendLock)
        {
            NetworkStream? ns = _stream;
            if (ns is null || !_connected) return;
            try
            {
                ns.Write(hdr, 0, hdr.Length);
                ns.Write(utf8, 0, utf8.Length);
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    public void SendAudioState(Boolean forwardEnabled, Boolean duckPhoneSpeaker)
    {
        if (!_connected || _disposed) return;
        Byte[] pkt = new Byte[LumosDesktopProtocol.AudioControlPacketBytes];
        LumosDesktopProtocol.WriteAudioStatePacket(pkt, forwardEnabled, duckPhoneSpeaker);
        lock (_sendLock)
        {
            NetworkStream? ns = _stream;
            if (ns is null || !_connected) return;
            try
            {
                ns.Write(pkt, 0, pkt.Length);
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    public Boolean TryDequeueClipboard(out Byte kind, out Byte[] payload)
    {
        if (_clipboardQueue.TryDequeue(out (Byte Kind, Byte[] Payload) item))
        {
            kind = item.Kind;
            payload = item.Payload;
            return true;
        }

        kind = 0;
        payload = [];
        return false;
    }

    private void EnqueueAudioPcm(Byte[] pcmBytes, Int32 byteLen)
    {
        if (!_connected || _disposed || pcmBytes is null || byteLen <= 0 || byteLen > 65536)
        {
            return;
        }

        Byte[] pkt = new Byte[LumosDesktopProtocol.AudioPcmHeaderBytes + byteLen];
        LumosDesktopProtocol.WriteAudioPcmHeader(pkt, byteLen, channels: 2, bitsPerSample: 16);
        Buffer.BlockCopy(pcmBytes, 0, pkt, LumosDesktopProtocol.AudioPcmHeaderBytes, byteLen);

        while (_audioOutQueue.Count >= 16 && _audioOutQueue.TryDequeue(out _)) { }
        _audioOutQueue.Enqueue(pkt);
        _audioReady.Set();
    }

    private void AudioSendLoop()
    {
        while (!_disposed)
        {
            _audioReady.WaitOne(200);
            if (_disposed) break;
            if (!_connected)
            {
                while (_audioOutQueue.TryDequeue(out _)) { }
                continue;
            }

            while (!_disposed && _connected && _audioOutQueue.TryDequeue(out Byte[]? pkt))
            {
                lock (_sendLock)
                {
                    NetworkStream? ns = _stream;
                    if (ns is null || !_connected) break;
                    try
                    {
                        ns.Write(pkt, 0, pkt.Length);
                    }
                    catch
                    {
                        DropActiveClientLocked();
                        break;
                    }
                }
            }
        }
    }

    private void AcceptLoop()
    {
        while (!_disposed && _listener is not null)
        {
            try
            {
                TcpClient incoming = _listener.AcceptTcpClient();
                incoming.NoDelay = true;
                incoming.SendBufferSize = 256 * 1024;
                incoming.ReceiveBufferSize = 128 * 1024;
                incoming.SendTimeout = 2500;
                incoming.ReceiveTimeout = 0;
                try
                {
                    incoming.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    incoming.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 3);
                    incoming.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 1);
                    incoming.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
                }
                catch { }

                lock (_sendLock)
                {
                    DropActiveClientLocked();
                    _client = incoming;
                    _stream = incoming.GetStream();
                    _prevSentFrame = [];
                    _sentImages.Clear();
                    _sentImageLru.Clear();
                    _lastSentDisplayListHash = 0;
                    _clientCaps = 0;
                    _helloReceived = false;
                    _forceKeyFrame = true;
                    _connected = true;
                    _geometryChanged = true;
                    LumosCompanionAudioBridge.SetSink(EnqueueAudioPcm);
                }

                // Read client packets on a dedicated thread so AcceptLoop immediately accepts
                // newer companion connections and preempts any orphaned/stale session cleanly.
                Thread reader = new(() => ReadClientLoop(incoming))
                {
                    IsBackground = true,
                    Name = "LumosDesktopReader"
                };
                reader.Start();
            }
            catch
            {
                if (_disposed) break;
                Thread.Sleep(150);
            }
        }
    }

    private void ReadClientLoop(TcpClient client)
    {
        Byte[] hdr = new Byte[8];
        Byte[] rest = new Byte[28];
        try
        {
            NetworkStream ns = client.GetStream();
            while (!_disposed && client.Connected)
            {
                if (!LumosDesktopProtocol.ReadExact(ns, hdr, 0, 5)) break;
                if (BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(0, 4)) != LumosDesktopProtocol.Magic) break;

                Byte msgType = hdr[4];
                if (msgType == LumosDesktopProtocol.MsgHello || msgType == LumosDesktopProtocol.MsgResize)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, 7)) break;
                    if (msgType == LumosDesktopProtocol.MsgHello)
                    {
                        _clientCaps = rest[0];
                        _helloReceived = true;
                    }

                    Int32 w = Math.Clamp((Int32)BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(1, 2)), 640, 3840);
                    Int32 h = Math.Clamp((Int32)BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(3, 2)), 360, 2160);
                    Single sc = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(5, 2)) / 100.0f, 0.75f, 2.5f);
                    _width = w;
                    _height = h;
                    _scale = sc;
                    _forceKeyFrame = true;
                    _geometryChanged = true;
                    _inputQueue.Enqueue(new LumosDesktopInputEvent(LumosDesktopInputKind.Resize, w, h, 0, (Int32)MathF.Round(sc * 100.0f), '\0', LumosDesktopModifiers.None));
                }
                else if (msgType == LumosDesktopProtocol.MsgInput)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, LumosDesktopProtocol.InputPacketBytes - 5)) break;
                    Byte[] full = new Byte[LumosDesktopProtocol.InputPacketBytes];
                    Buffer.BlockCopy(hdr, 0, full, 0, 5);
                    Buffer.BlockCopy(rest, 0, full, 5, LumosDesktopProtocol.InputPacketBytes - 5);
                    if (LumosDesktopProtocol.TryParseInputPacket(full, out LumosDesktopInputEvent ev))
                    {
                        _inputQueue.Enqueue(ev);
                    }
                }
                else if (msgType == LumosDesktopProtocol.MsgClipboardToDevice)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, 7)) break;
                    Byte clipKind = rest[0];
                    Int32 clipLen = BinaryPrimitives.ReadInt32LittleEndian(rest.AsSpan(3, 4));
                    if (clipLen <= 0 || clipLen > 16 * 1024 * 1024) break;
                    Byte[] clipBuf = new Byte[clipLen];
                    if (!LumosDesktopProtocol.ReadExact(ns, clipBuf, 0, clipLen)) break;
                    _clipboardQueue.Enqueue((clipKind, clipBuf));
                }
                else if (msgType == LumosDesktopProtocol.MsgAudioControl)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, LumosDesktopProtocol.AudioControlPacketBytes - 5)) break;
                    Byte[] full = new Byte[LumosDesktopProtocol.AudioControlPacketBytes];
                    Buffer.BlockCopy(hdr, 0, full, 0, 5);
                    Buffer.BlockCopy(rest, 0, full, 5, LumosDesktopProtocol.AudioControlPacketBytes - 5);
                    if (LumosDesktopProtocol.TryParseAudioControl(full, out Boolean fwd, out Boolean duck, out _))
                    {
                        LumosCompanionAudioBridge.SetRemoteControl(fwd, duck);
                    }
                }
                else if (msgType == LumosDesktopProtocol.MsgFontRequest)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, LumosDesktopProtocol.FontRequestPacketBytes - 5)) break;
                    Byte missingMask = rest[0];
                    SendRequestedFonts(ns, missingMask);
                }
                else if (msgType == LumosDesktopProtocol.MsgMediaFileRequest)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, LumosDesktopProtocol.MediaFileRequestPacketBytes - 5)) break;
                    UInt32 reqId = BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(3, 4));
                    UInt32 mediaId = BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(7, 4));
                    Int64 byteOffset = BinaryPrimitives.ReadInt64LittleEndian(rest.AsSpan(11, 8));
                    Int32 byteLen = BinaryPrimitives.ReadInt32LittleEndian(rest.AsSpan(19, 4));
                    SendMediaFileChunk(ns, reqId, mediaId, byteOffset, byteLen);
                }
                else if (msgType == LumosDesktopProtocol.MsgPing)
                {
                    if (!LumosDesktopProtocol.ReadExact(ns, rest, 0, 3)) break;
                    Byte[] pong = new Byte[8];
                    BinaryPrimitives.WriteUInt32LittleEndian(pong.AsSpan(0, 4), LumosDesktopProtocol.Magic);
                    pong[4] = LumosDesktopProtocol.MsgPong;
                    lock (_sendLock)
                    {
                        if (_stream == ns)
                        {
                            try { ns.Write(pong, 0, pong.Length); } catch { break; }
                        }
                    }
                }
                else
                {
                    break;
                }
            }
        }
        catch { }
        finally
        {
            Boolean wasActive = false;
            lock (_sendLock)
            {
                if (_client == client)
                {
                    wasActive = true;
                    DropActiveClientLocked();
                }
            }

            if (wasActive)
            {
                _inputQueue.Enqueue(new LumosDesktopInputEvent(LumosDesktopInputKind.Disconnect, 0, 0, 0, 0, '\0', LumosDesktopModifiers.None));
            }
        }
    }

    private void SendRequestedFonts(NetworkStream ns, Byte missingMask)
    {
        for (Int32 style = 0; style < FontStylePaths.Length; style++)
        {
            if ((missingMask & (1 << style)) == 0) continue;
            Byte[]? fontBytes = null;
            String[] candidates = FontStylePaths[style];
            for (Int32 c = 0; c < candidates.Length; c++)
            {
                if (File.Exists(candidates[c]))
                {
                    try { fontBytes = File.ReadAllBytes(candidates[c]); break; } catch { }
                }
            }

            if (fontBytes is null || fontBytes.Length == 0 || fontBytes.Length > 8 * 1024 * 1024) continue;

            Byte[] hdr = new Byte[LumosDesktopProtocol.FontAssetHeaderBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), LumosDesktopProtocol.Magic);
            hdr[4] = LumosDesktopProtocol.MsgFontAsset;
            hdr[5] = (Byte)style;
            BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(8, 4), fontBytes.Length);

            lock (_sendLock)
            {
                if (_stream != ns || !_connected) return;
                try
                {
                    ns.Write(hdr, 0, hdr.Length);
                    ns.Write(fontBytes, 0, fontBytes.Length);
                }
                catch
                {
                    DropActiveClientLocked();
                    return;
                }
            }
        }
    }

    private void SendMediaFileChunk(NetworkStream ns, UInt32 reqId, UInt32 mediaId, Int64 byteOffset, Int32 byteLen)
    {
        String? path = null;
        lock (_mediaLock)
        {
            _mediaFiles.TryGetValue(mediaId, out path);
        }

        Byte status = LumosDesktopProtocol.MediaStatusNotFound;
        Int64 totalLen = 0;
        Byte[] data = [];
        Int32 readCount = 0;

        if (!String.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                totalLen = fs.Length;
                if (byteOffset < 0 || byteOffset >= totalLen)
                {
                    status = LumosDesktopProtocol.MediaStatusEof;
                }
                else
                {
                    Int32 clamped = Math.Clamp(byteLen, 1, 512 * 1024);
                    Int32 toRead = (Int32)Math.Min(clamped, totalLen - byteOffset);
                    data = new Byte[toRead];
                    fs.Seek(byteOffset, SeekOrigin.Begin);
                    Int32 got = 0;
                    while (got < toRead)
                    {
                        Int32 n = fs.Read(data, got, toRead - got);
                        if (n <= 0) break;
                        got += n;
                    }

                    readCount = got;
                    status = got > 0 ? LumosDesktopProtocol.MediaStatusOk : LumosDesktopProtocol.MediaStatusEof;
                }
            }
            catch
            {
                status = LumosDesktopProtocol.MediaStatusNotFound;
                readCount = 0;
            }
        }

        Byte[] hdr = new Byte[LumosDesktopProtocol.MediaChunkHeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), LumosDesktopProtocol.Magic);
        hdr[4] = LumosDesktopProtocol.MsgMediaChunk;
        hdr[5] = status;
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(8, 4), reqId);
        BinaryPrimitives.WriteInt64LittleEndian(hdr.AsSpan(12, 8), totalLen);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(20, 4), readCount);

        lock (_sendLock)
        {
            if (_stream != ns || !_connected) return;
            try
            {
                ns.Write(hdr, 0, hdr.Length);
                if (readCount > 0) ns.Write(data, 0, readCount);
            }
            catch
            {
                DropActiveClientLocked();
            }
        }
    }

    private void DropActiveClientLocked()
    {
        _connected = false;
        _helloReceived = false;
        _clientCaps = 0;
        LumosCompanionAudioBridge.ResetOnDisconnect();
        while (_audioOutQueue.TryDequeue(out _)) { }
        try { _stream?.Dispose(); } catch { }
        try { _client?.Close(); } catch { }
        _stream = null;
        _client = null;
        _prevSentFrame = [];
        _sentImages.Clear();
        _sentImageLru.Clear();
        _lastSentDisplayListHash = 0;
        lock (_frameSlotLock)
        {
            _pendingDisplayList = null;
            _hasPendingFrame = false;
        }

        _forceKeyFrame = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LumosCompanionAudioBridge.SetHostStateNotifier(null);
        _frameReady.Set();
        _audioReady.Set();
        try { _listener?.Stop(); } catch { }
        lock (_sendLock)
        {
            DropActiveClientLocked();
        }

        try { _frameReady.Dispose(); } catch { }
        try { _audioReady.Dispose(); } catch { }
    }
}

/// <summary>
/// Generic direct external Linux framebuffer output (/dev/fb1) for DisplayLink docks, MHL/HDMI
/// adapters, and USB-C external displays when no companion desktop host software is required.
/// </summary>
public sealed unsafe class LumosLinuxFbDisplayOutput : ILumosDisplayOutput
{
    private readonly String _devicePath;
    private Int32 _fd = -1;
    private Byte* _fbMap;
    private UIntPtr _fbSize;
    private Int32 _width;
    private Int32 _height;
    private Int32 _strideBytes;
    private Int32 _bpp;
    private Boolean _geometryChanged;
    private Int64 _lastProbeMs;

    public String OutputName => $"External Framebuffer ({_devicePath})";
    public Boolean IsConnected => _fd >= 0 && _fbMap != null;
    public Int32 Width => _width;
    public Int32 Height => _height;
    public Single Scale => _height >= 1400 ? 1.5f : (_height >= 1000 ? 1.15f : 1.0f);

    public LumosLinuxFbDisplayOutput(String devicePath = "/dev/fb1")
    {
        _devicePath = devicePath;
    }

    public void PollHotplug(Int64 nowMs)
    {
        if (!OperatingSystem.IsLinux()) return;
        if (IsConnected)
        {
            if (nowMs - _lastProbeMs >= 2000)
            {
                _lastProbeMs = nowMs;
                if (!File.Exists(_devicePath))
                {
                    CloseFb();
                }
            }

            return;
        }

        if (nowMs - _lastProbeMs < 2000) return;
        _lastProbeMs = nowMs;
        if (!File.Exists(_devicePath)) return;

        Int32 fd = NativeLinuxInterop.Open(_devicePath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return;

        NativeLinuxInterop.FbVarScreeninfo vinfo = default;
        NativeLinuxInterop.FbFixScreeninfo finfo = default;
        if (NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.FBIOGET_VSCREENINFO, &vinfo) < 0 ||
            NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.FBIOGET_FSCREENINFO, &finfo) < 0 ||
            vinfo.Xres < 640 || vinfo.Yres < 360 || finfo.SmemLen == 0)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        void* mapped = NativeLinuxInterop.Mmap(
            null, (UIntPtr)finfo.SmemLen,
            NativeLinuxInterop.PROT_READ | NativeLinuxInterop.PROT_WRITE,
            NativeLinuxInterop.MAP_SHARED, fd, IntPtr.Zero);
        if (mapped == null || mapped == (void*)-1)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        _fd = fd;
        _fbMap = (Byte*)mapped;
        _fbSize = (UIntPtr)finfo.SmemLen;
        _width = (Int32)vinfo.Xres;
        _height = (Int32)vinfo.Yres;
        _strideBytes = (Int32)finfo.LineLength;
        _bpp = (Int32)vinfo.BitsPerPixel;
        _geometryChanged = true;
    }

    public Boolean ConsumeGeometryChanged()
    {
        if (!_geometryChanged) return false;
        _geometryChanged = false;
        return true;
    }

    public Boolean TryDequeueInput(out LumosDesktopInputEvent ev)
    {
        ev = default;
        return false;
    }

    public void PresentFrame(ReadOnlySpan<UInt32> argbPixels, Int32 width, Int32 height)
    {
        if (!IsConnected || width <= 0 || height <= 0 || argbPixels.Length < width * height) return;
        Int32 copyW = Math.Min(width, _width);
        Int32 copyH = Math.Min(height, _height);

        fixed (UInt32* srcBase = argbPixels)
        {
            if (_bpp == 32)
            {
                for (Int32 y = 0; y < copyH; y++)
                {
                    Buffer.MemoryCopy(
                        srcBase + (y * width),
                        _fbMap + (y * _strideBytes),
                        (Int64)copyW * 4,
                        (Int64)copyW * 4);
                }
            }
            else if (_bpp == 16)
            {
                for (Int32 y = 0; y < copyH; y++)
                {
                    UInt32* srcRow = srcBase + (y * width);
                    UInt16* dstRow = (UInt16*)(_fbMap + (y * _strideBytes));
                    for (Int32 x = 0; x < copyW; x++)
                    {
                        UInt32 p = srcRow[x];
                        dstRow[x] = (UInt16)((((p >> 16) & 0xF8U) << 8) | (((p >> 8) & 0xFCU) << 3) | ((p & 0xF8U) >> 3));
                    }
                }
            }
        }
    }

    public void SendStatus(Boolean isLocked, Byte mode, Int32 openAppsCount) { }

    private void CloseFb()
    {
        if (_fbMap != null)
        {
            NativeLinuxInterop.Munmap(_fbMap, _fbSize);
            _fbMap = null;
        }

        if (_fd >= 0)
        {
            NativeLinuxInterop.Close(_fd);
            _fd = -1;
        }
    }

    public void Dispose() => CloseFb();
}
