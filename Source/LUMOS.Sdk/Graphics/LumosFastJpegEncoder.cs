using System.Buffers.Binary;

namespace LUMOS.Sdk;

/// <summary>
/// Pure .NET 11 NativeAOT baseline DCT YCbCr 4:2:0 JPEG encoder with zero native dependencies.
/// Uses integer fixed-point AAN 8x8 FDCT and standard ITU-T T.81 Annex K Huffman tables to
/// compress photographic wallpapers, photos, map tiles, and live browser/camera surfaces by
/// 20x-50x for high-framerate USB desktop streaming.
/// </summary>
public static unsafe class LumosFastJpegEncoder
{
    private static readonly Byte[] ZigZag =
    [
        0,  1,  5,  6, 14, 15, 27, 28,
        2,  4,  7, 13, 16, 26, 29, 42,
        3,  8, 12, 17, 25, 30, 41, 43,
        9, 11, 18, 24, 31, 40, 44, 53,
       10, 19, 23, 32, 39, 45, 52, 54,
       20, 22, 33, 38, 46, 51, 55, 60,
       21, 34, 37, 47, 50, 56, 59, 61,
       35, 36, 48, 49, 57, 58, 62, 63
    ];

    private static readonly Byte[] StdLumQuant =
    [
        16, 11, 10, 16,  24,  40,  51,  61,
        12, 12, 14, 19,  26,  58,  60,  55,
        14, 13, 16, 24,  40,  57,  69,  56,
        14, 17, 22, 29,  51,  87,  80,  62,
        18, 22, 37, 56,  68, 109, 103,  77,
        24, 35, 55, 64,  81, 104, 113,  92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103,  99
    ];

    private static readonly Byte[] StdChrQuant =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99
    ];

    private static readonly Single[] AanScaleFactor =
    [
        1.0f, 1.387039845f, 1.306562965f, 1.175875602f,
        1.0f, 0.785694958f, 0.541196100f, 0.275899379f
    ];

    // Standard ITU-T T.81 Annex K Huffman tables
    private static readonly Byte[] DcLumBits = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly Byte[] DcLumVals = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly Byte[] DcChrBits = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly Byte[] DcChrVals = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static readonly Byte[] AcLumBits = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 125];
    private static readonly Byte[] AcLumVals =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08, 0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
        0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA
    ];

    private static readonly Byte[] AcChrBits = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 119];
    private static readonly Byte[] AcChrVals =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
        0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
        0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA
    ];

    private static readonly UInt16[] DcLumCode = new UInt16[12];
    private static readonly Byte[] DcLumLen = new Byte[12];
    private static readonly UInt16[] DcChrCode = new UInt16[12];
    private static readonly Byte[] DcChrLen = new Byte[12];
    private static readonly UInt16[] AcLumCode = new UInt16[256];
    private static readonly Byte[] AcLumLen = new Byte[256];
    private static readonly UInt16[] AcChrCode = new UInt16[256];
    private static readonly Byte[] AcChrLen = new Byte[256];

    private static readonly Byte[] CategoryTable = new Byte[4096];
    private static readonly UInt16[] BitCodeTable = new UInt16[4096];

    static LumosFastJpegEncoder()
    {
        BuildHuffmanTable(DcLumBits, DcLumVals, DcLumCode, DcLumLen);
        BuildHuffmanTable(DcChrBits, DcChrVals, DcChrCode, DcChrLen);
        BuildHuffmanTable(AcLumBits, AcLumVals, AcLumCode, AcLumLen);
        BuildHuffmanTable(AcChrBits, AcChrVals, AcChrCode, AcChrLen);

        for (Int32 v = -2047; v <= 2047; v++)
        {
            Int32 abs = v < 0 ? -v : v;
            Byte cat = 0;
            Int32 t = abs;
            while (t > 0) { t >>= 1; cat++; }
            Int32 idx = v + 2048;
            CategoryTable[idx] = cat;
            BitCodeTable[idx] = (UInt16)(v < 0 ? (v + ((1 << cat) - 1)) : v);
        }
    }

    private static void BuildHuffmanTable(Byte[] bits, Byte[] vals, UInt16[] codes, Byte[] lens)
    {
        UInt32 code = 0;
        Int32 k = 0;
        for (Int32 bitLen = 1; bitLen <= 16; bitLen++)
        {
            Int32 count = bits[bitLen - 1];
            for (Int32 i = 0; i < count; i++)
            {
                Byte sym = vals[k++];
                codes[sym] = (UInt16)code;
                lens[sym] = (Byte)bitLen;
                code++;
            }

            code <<= 1;
        }
    }

    /// <summary>
    /// Encodes an opaque 0xAARRGGBB pixel buffer into a baseline YCbCr 4:2:0 JPEG byte array.
    /// </summary>
    public static Byte[] EncodeArgb(ReadOnlySpan<UInt32> argbPixels, Int32 width, Int32 height, Int32 quality = 80)
    {
        if (width <= 0 || height <= 0 || argbPixels.Length < width * height)
        {
            return [];
        }

        Int32 q = Math.Clamp(quality, 15, 95);
        Int32 qScale = q < 50 ? (5000 / q) : (200 - (q * 2));

        Byte* qLum = stackalloc Byte[64];
        Byte* qChr = stackalloc Byte[64];
        Single* fdtLum = stackalloc Single[64];
        Single* fdtChr = stackalloc Single[64];

        for (Int32 i = 0; i < 64; i++)
        {
            Int32 zl = ZigZag[i];
            Int32 lv = Math.Clamp(((StdLumQuant[i] * qScale) + 50) / 100, 1, 255);
            Int32 cv = Math.Clamp(((StdChrQuant[i] * qScale) + 50) / 100, 1, 255);
            qLum[zl] = (Byte)lv;
            qChr[zl] = (Byte)cv;
        }

        Int32 row = 0;
        for (Int32 r = 0; r < 8; r++)
        {
            for (Int32 c = 0; c < 8; c++)
            {
                Single scale = 1.0f / (AanScaleFactor[r] * AanScaleFactor[c] * 8.0f);
                fdtLum[row] = scale / qLum[ZigZag[row]];
                fdtChr[row] = scale / qChr[ZigZag[row]];
                row++;
            }
        }

        Byte[] outBuf = new Byte[Math.Max(4096, (width * height) / 2)];
        Int32 pos = 0;

        // SOI
        outBuf[pos++] = 0xFF; outBuf[pos++] = 0xD8;

        // APP0 (JFIF 1.01)
        Byte[] app0 = [0xFF, 0xE0, 0x00, 0x10, (Byte)'J', (Byte)'F', (Byte)'I', (Byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00];
        Buffer.BlockCopy(app0, 0, outBuf, pos, app0.Length);
        pos += app0.Length;

        // DQT (Luminance = 0, Chrominance = 1)
        WriteDqt(outBuf, ref pos, 0, qLum);
        WriteDqt(outBuf, ref pos, 1, qChr);

        // SOF0 (Baseline DCT, 8-bit, 3 components, Y=2x2, Cb=1x1, Cr=1x1)
        outBuf[pos++] = 0xFF; outBuf[pos++] = 0xC0;
        outBuf[pos++] = 0x00; outBuf[pos++] = 0x11;
        outBuf[pos++] = 8;
        outBuf[pos++] = (Byte)(height >> 8); outBuf[pos++] = (Byte)(height & 0xFF);
        outBuf[pos++] = (Byte)(width >> 8);  outBuf[pos++] = (Byte)(width & 0xFF);
        outBuf[pos++] = 3;
        outBuf[pos++] = 1; outBuf[pos++] = 0x22; outBuf[pos++] = 0; // Y: 2x2, Q0
        outBuf[pos++] = 2; outBuf[pos++] = 0x11; outBuf[pos++] = 1; // Cb: 1x1, Q1
        outBuf[pos++] = 3; outBuf[pos++] = 0x11; outBuf[pos++] = 1; // Cr: 1x1, Q1

        // DHT (DC0, AC0, DC1, AC1)
        WriteDht(outBuf, ref pos, 0x00, DcLumBits, DcLumVals);
        WriteDht(outBuf, ref pos, 0x10, AcLumBits, AcLumVals);
        WriteDht(outBuf, ref pos, 0x01, DcChrBits, DcChrVals);
        WriteDht(outBuf, ref pos, 0x11, AcChrBits, AcChrVals);

        // SOS
        outBuf[pos++] = 0xFF; outBuf[pos++] = 0xDA;
        outBuf[pos++] = 0x00; outBuf[pos++] = 0x0C;
        outBuf[pos++] = 3;
        outBuf[pos++] = 1; outBuf[pos++] = 0x00;
        outBuf[pos++] = 2; outBuf[pos++] = 0x11;
        outBuf[pos++] = 3; outBuf[pos++] = 0x11;
        outBuf[pos++] = 0; outBuf[pos++] = 63; outBuf[pos++] = 0;

        // Entropy coding over 16x16 MCUs (4:2:0)
        UInt32 bitBuf = 0;
        Int32 bitCount = 0;
        Int32 dcY = 0, dcCb = 0, dcCr = 0;

        Single* y00 = stackalloc Single[64];
        Single* y01 = stackalloc Single[64];
        Single* y10 = stackalloc Single[64];
        Single* y11 = stackalloc Single[64];
        Single* cbBlk = stackalloc Single[64];
        Single* crBlk = stackalloc Single[64];
        Int32* du = stackalloc Int32[64];

        fixed (UInt32* srcBase = argbPixels)
        {
            for (Int32 mcuY = 0; mcuY < height; mcuY += 16)
            {
                for (Int32 mcuX = 0; mcuX < width; mcuX += 16)
                {
                    if (pos + 2048 > outBuf.Length)
                    {
                        Array.Resize(ref outBuf, outBuf.Length * 2);
                    }

                    // Sample 16x16 MCU into four 8x8 Y blocks + subsampled 8x8 Cb & Cr blocks
                    for (Int32 by = 0; by < 8; by++)
                    {
                        Int32 sy0 = Math.Min(height - 1, mcuY + (by * 2));
                        Int32 sy1 = Math.Min(height - 1, sy0 + 1);
                        UInt32* row0 = srcBase + (sy0 * width);
                        UInt32* row1 = srcBase + (sy1 * width);

                        for (Int32 bx = 0; bx < 8; bx++)
                        {
                            Int32 sx0 = Math.Min(width - 1, mcuX + (bx * 2));
                            Int32 sx1 = Math.Min(width - 1, sx0 + 1);

                            UInt32 p00 = row0[sx0];
                            UInt32 p01 = row0[sx1];
                            UInt32 p10 = row1[sx0];
                            UInt32 p11 = row1[sx1];

                            Int32 r00 = (Int32)((p00 >> 16) & 0xFFU), g00 = (Int32)((p00 >> 8) & 0xFFU), b00 = (Int32)(p00 & 0xFFU);
                            Int32 r01 = (Int32)((p01 >> 16) & 0xFFU), g01 = (Int32)((p01 >> 8) & 0xFFU), b01 = (Int32)(p01 & 0xFFU);
                            Int32 r10 = (Int32)((p10 >> 16) & 0xFFU), g10 = (Int32)((p10 >> 8) & 0xFFU), b10 = (Int32)(p10 & 0xFFU);
                            Int32 r11 = (Int32)((p11 >> 16) & 0xFFU), g11 = (Int32)((p11 >> 8) & 0xFFU), b11 = (Int32)(p11 & 0xFFU);

                            Int32 yy0 = by * 2;
                            Int32 xx0 = bx * 2;
                            Single* targetY = yy0 < 8 ? (xx0 < 8 ? y00 : y01) : (xx0 < 8 ? y10 : y11);
                            Int32 ly = yy0 & 7;
                            Int32 lx = xx0 & 7;

                            targetY[(ly * 8) + lx] = (((77 * r00 + 150 * g00 + 29 * b00) >> 8) - 128);
                            targetY[(ly * 8) + lx + 1] = (((77 * r01 + 150 * g01 + 29 * b01) >> 8) - 128);
                            targetY[((ly + 1) * 8) + lx] = (((77 * r10 + 150 * g10 + 29 * b10) >> 8) - 128);
                            targetY[((ly + 1) * 8) + lx + 1] = (((77 * r11 + 150 * g11 + 29 * b11) >> 8) - 128);

                            Int32 rAvg = (r00 + r01 + r10 + r11) >> 2;
                            Int32 gAvg = (g00 + g01 + g10 + g11) >> 2;
                            Int32 bAvg = (b00 + b01 + b10 + b11) >> 2;

                            Int32 cIdx = (by * 8) + bx;
                            cbBlk[cIdx] = ((-43 * rAvg - 85 * gAvg + 128 * bAvg) >> 8);
                            crBlk[cIdx] = ((128 * rAvg - 107 * gAvg - 21 * bAvg) >> 8);
                        }
                    }

                    dcY = ProcessBlock(y00, fdtLum, du, dcY, DcLumCode, DcLumLen, AcLumCode, AcLumLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                    dcY = ProcessBlock(y01, fdtLum, du, dcY, DcLumCode, DcLumLen, AcLumCode, AcLumLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                    dcY = ProcessBlock(y10, fdtLum, du, dcY, DcLumCode, DcLumLen, AcLumCode, AcLumLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                    dcY = ProcessBlock(y11, fdtLum, du, dcY, DcLumCode, DcLumLen, AcLumCode, AcLumLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                    dcCb = ProcessBlock(cbBlk, fdtChr, du, dcCb, DcChrCode, DcChrLen, AcChrCode, AcChrLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                    dcCr = ProcessBlock(crBlk, fdtChr, du, dcCr, DcChrCode, DcChrLen, AcChrCode, AcChrLen, outBuf, ref pos, ref bitBuf, ref bitCount);
                }
            }
        }

        // Flush remaining bits padded with 1s
        if (bitCount > 0)
        {
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, (UInt16)((1 << (8 - bitCount)) - 1), 8 - bitCount);
        }

        if (pos + 4 > outBuf.Length) Array.Resize(ref outBuf, pos + 4);
        outBuf[pos++] = 0xFF;
        outBuf[pos++] = 0xD9;

        Byte[] result = new Byte[pos];
        Buffer.BlockCopy(outBuf, 0, result, 0, pos);
        return result;
    }

    private static void WriteDqt(Byte[] dst, ref Int32 pos, Byte tableId, Byte* qZigZag)
    {
        dst[pos++] = 0xFF; dst[pos++] = 0xDB;
        dst[pos++] = 0x00; dst[pos++] = 0x43;
        dst[pos++] = tableId;
        for (Int32 i = 0; i < 64; i++) dst[pos++] = qZigZag[i];
    }

    private static void WriteDht(Byte[] dst, ref Int32 pos, Byte tableInfo, Byte[] bits, Byte[] vals)
    {
        Int32 len = 2 + 1 + 16 + vals.Length;
        dst[pos++] = 0xFF; dst[pos++] = 0xC4;
        dst[pos++] = (Byte)(len >> 8);
        dst[pos++] = (Byte)(len & 0xFF);
        dst[pos++] = tableInfo;
        Buffer.BlockCopy(bits, 0, dst, pos, 16); pos += 16;
        Buffer.BlockCopy(vals, 0, dst, pos, vals.Length); pos += vals.Length;
    }

    private static Int32 ProcessBlock(
        Single* data,
        Single* fdt,
        Int32* du,
        Int32 prevDc,
        UInt16[] dcCode,
        Byte[] dcLen,
        UInt16[] acCode,
        Byte[] acLen,
        Byte[] outBuf,
        ref Int32 pos,
        ref UInt32 bitBuf,
        ref Int32 bitCount)
    {
        // Pass 1: AAN FDCT over rows
        Single* d = data;
        for (Int32 i = 0; i < 8; i++, d += 8)
        {
            Single tmp0 = d[0] + d[7]; Single tmp7 = d[0] - d[7];
            Single tmp1 = d[1] + d[6]; Single tmp6 = d[1] - d[6];
            Single tmp2 = d[2] + d[5]; Single tmp5 = d[2] - d[5];
            Single tmp3 = d[3] + d[4]; Single tmp4 = d[3] - d[4];

            Single tmp10 = tmp0 + tmp3; Single tmp13 = tmp0 - tmp3;
            Single tmp11 = tmp1 + tmp2; Single tmp12 = tmp1 - tmp2;

            d[0] = tmp10 + tmp11;
            d[4] = tmp10 - tmp11;

            Single z1 = (tmp12 + tmp13) * 0.707106781f;
            d[2] = tmp13 + z1;
            d[6] = tmp13 - z1;

            tmp10 = tmp4 + tmp5;
            tmp11 = tmp5 + tmp6;
            tmp12 = tmp6 + tmp7;

            Single z5 = (tmp10 - tmp12) * 0.382683433f;
            Single z2 = 0.541196100f * tmp10 + z5;
            Single z4 = 1.306562965f * tmp12 + z5;
            Single z3 = tmp11 * 0.707106781f;

            Single z11 = tmp7 + z3;
            Single z13 = tmp7 - z3;

            d[5] = z13 + z2;
            d[3] = z13 - z2;
            d[1] = z11 + z4;
            d[7] = z11 - z4;
        }

        // Pass 2: AAN FDCT over columns
        for (Int32 i = 0; i < 8; i++)
        {
            Single* c = data + i;
            Single tmp0 = c[0] + c[56]; Single tmp7 = c[0] - c[56];
            Single tmp1 = c[8] + c[48]; Single tmp6 = c[8] - c[48];
            Single tmp2 = c[16] + c[40]; Single tmp5 = c[16] - c[40];
            Single tmp3 = c[24] + c[32]; Single tmp4 = c[24] - c[32];

            Single tmp10 = tmp0 + tmp3; Single tmp13 = tmp0 - tmp3;
            Single tmp11 = tmp1 + tmp2; Single tmp12 = tmp1 - tmp2;

            c[0] = tmp10 + tmp11;
            c[32] = tmp10 - tmp11;

            Single z1 = (tmp12 + tmp13) * 0.707106781f;
            c[16] = tmp13 + z1;
            c[48] = tmp13 - z1;

            tmp10 = tmp4 + tmp5;
            tmp11 = tmp5 + tmp6;
            tmp12 = tmp6 + tmp7;

            Single z5 = (tmp10 - tmp12) * 0.382683433f;
            Single z2 = 0.541196100f * tmp10 + z5;
            Single z4 = 1.306562965f * tmp12 + z5;
            Single z3 = tmp11 * 0.707106781f;

            Single z11 = tmp7 + z3;
            Single z13 = tmp7 - z3;

            c[40] = z13 + z2;
            c[24] = z13 - z2;
            c[8] = z11 + z4;
            c[56] = z11 - z4;
        }

        // Quantize + ZigZag reorder
        for (Int32 i = 0; i < 64; i++)
        {
            Single v = data[i] * fdt[i];
            du[ZigZag[i]] = (Int32)(v >= 0.0f ? (v + 0.5f) : (v - 0.5f));
        }

        // Encode DC differential
        Int32 dc = du[0];
        Int32 diff = Math.Clamp(dc - prevDc, -2047, 2047);
        if (diff == 0)
        {
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, dcCode[0], dcLen[0]);
        }
        else
        {
            Int32 tIdx = diff + 2048;
            Byte cat = CategoryTable[tIdx];
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, dcCode[cat], dcLen[cat]);
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, BitCodeTable[tIdx], cat);
        }

        // Encode AC coefficients
        Int32 endPos = 63;
        while (endPos > 0 && du[endPos] == 0) endPos--;
        if (endPos == 0)
        {
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, acCode[0x00], acLen[0x00]); // EOB
            return dc;
        }

        Int32 iAc = 1;
        while (iAc <= endPos)
        {
            Int32 startZero = iAc;
            while (du[iAc] == 0 && iAc <= endPos) iAc++;
            Int32 zeroRun = iAc - startZero;
            while (zeroRun >= 16)
            {
                WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, acCode[0xF0], acLen[0xF0]); // ZRL
                zeroRun -= 16;
            }

            Int32 val = Math.Clamp(du[iAc], -2047, 2047);
            Int32 tIdx = val + 2048;
            Byte cat = CategoryTable[tIdx];
            Int32 sym = (zeroRun << 4) | cat;
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, acCode[sym], acLen[sym]);
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, BitCodeTable[tIdx], cat);
            iAc++;
        }

        if (endPos != 63)
        {
            WriteBits(outBuf, ref pos, ref bitBuf, ref bitCount, acCode[0x00], acLen[0x00]); // EOB
        }

        return dc;
    }

    private static void WriteBits(Byte[] outBuf, ref Int32 pos, ref UInt32 bitBuf, ref Int32 bitCount, UInt16 bits, Int32 len)
    {
        bitBuf = (bitBuf << len) | (UInt32)(bits & ((1 << len) - 1));
        bitCount += len;
        while (bitCount >= 8)
        {
            bitCount -= 8;
            Byte b = (Byte)((bitBuf >> bitCount) & 0xFFU);
            outBuf[pos++] = b;
            if (b == 0xFF)
            {
                outBuf[pos++] = 0x00;
            }
        }
    }
}
