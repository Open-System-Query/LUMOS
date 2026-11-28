using LUMOS.Core;

namespace LUMOS.Sdk;

/// <summary>
/// Pure .NET 11 NativeAOT web image decoder supporting PNG (via FramebufferCanvas),
/// GIF87a/GIF89a (full LZW + transparency + interlace), and Baseline DCT JPEG (SOF0 YCbCr/Gray).
/// Enables real website logos, icons, and photos (including google.nl GIF/PNG logos and news JPEGs)
/// with zero native ABI fragility across x64 and ARMv7.
/// </summary>
public static class LumosWebImageDecoder
{
    public static Boolean IsSupportedImageExtension(String ext) =>
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Decodes any supported local image file (PNG, JPEG, GIF) scaled to targetW x targetH,
    /// using center-crop fill when uniformFill is true (ideal for sharp gallery/file thumbnails).
    /// </summary>
    public static RgbaImage? LoadImageFileScaled(String path, Int32 targetW, Int32 targetH, Boolean uniformFill = true, UInt32 bgRgba = 0xFF141821U)
    {
        if (String.IsNullOrEmpty(path) || targetW <= 0 || targetH <= 0 || !File.Exists(path))
        {
            return null;
        }

        try
        {
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                RgbaImage? png = FramebufferCanvas.LoadPngScaled(path, targetW, targetH, uniformFill);
                if (png is not null) return png;
            }

            Byte[] data = File.ReadAllBytes(path);
            if (data.Length < 12) return null;
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            {
                return FramebufferCanvas.DecodePngBytesScaled(data, targetW, targetH, uniformFill);
            }

            RgbaImage? full = null;
            if (data[0] == (Byte)'G' && data[1] == (Byte)'I' && data[2] == (Byte)'F' && data[3] == (Byte)'8')
            {
                full = DecodeGifFirstFrame(data, bgRgba);
            }
            else if (data[0] == 0xFF && data[1] == 0xD8)
            {
                full = DecodeJpeg(data);
            }

            if (full is null || full.Width <= 0 || full.Height <= 0) return null;
            return uniformFill ? ScaleCover(full, targetW, targetH) : ScaleFit(full, targetW, targetH);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads a local image file and returns standard PNG bytes suitable for clipboard sharing.</summary>
    public static Byte[]? LoadImageAsPngBytes(String path)
    {
        if (String.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            Byte[] raw = File.ReadAllBytes(path);
            if (raw.Length >= 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47)
            {
                return raw;
            }

            RgbaImage? decoded = DecodeWebImageScaled(raw, 2048, 2048, 0xFF000000U);
            return decoded is not null ? FramebufferCanvas.EncodePngBytes(decoded) : null;
        }
        catch
        {
            return null;
        }
    }

    private static RgbaImage ScaleCover(RgbaImage src, Int32 dstW, Int32 dstH)
    {
        Int32 sw = src.Width;
        Int32 sh = src.Height;
        Single scale = MathF.Max((Single)dstW / sw, (Single)dstH / sh);
        Single cropW = dstW / scale;
        Single cropH = dstH / scale;
        Single ox = (sw - cropW) * 0.5f;
        Single oy = (sh - cropH) * 0.5f;

        UInt32[] dst = new UInt32[dstW * dstH];
        for (Int32 y = 0; y < dstH; y++)
        {
            Int32 sy = Math.Clamp((Int32)(oy + (((y + 0.5f) * cropH) / dstH)), 0, sh - 1);
            Int32 sRow = sy * sw;
            Int32 dRow = y * dstW;
            for (Int32 x = 0; x < dstW; x++)
            {
                Int32 sx = Math.Clamp((Int32)(ox + (((x + 0.5f) * cropW) / dstW)), 0, sw - 1);
                dst[dRow + x] = src.Pixels[sRow + sx];
            }
        }

        return new RgbaImage(dstW, dstH, dst);
    }

    public static RgbaImage? DecodeWebImageScaled(Byte[] data, Int32 maxW, Int32 maxH, UInt32 transparentBgRgba)
    {
        if (data is null || data.Length < 12 || maxW <= 0 || maxH <= 0)
        {
            return null;
        }

        // 1. PNG signature: 89 50 4E 47
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            RgbaImage? png = FramebufferCanvas.DecodePngBytesScaled(data, maxW, maxH, uniformFill: false);
            return png is not null ? FlattenAlphaOnBg(png, transparentBgRgba) : null;
        }

        // 2. GIF87a / GIF89a signature: "GIF8"
        if (data[0] == (Byte)'G' && data[1] == (Byte)'I' && data[2] == (Byte)'F' && data[3] == (Byte)'8')
        {
            RgbaImage? gif = DecodeGifFirstFrame(data, transparentBgRgba);
            return gif is not null ? ScaleFit(gif, maxW, maxH) : null;
        }

        // 3. JPEG signature: FF D8 (Baseline SOF0 AND Progressive SOF2)
        if (data[0] == 0xFF && data[1] == 0xD8)
        {
            RgbaImage? jpg = DecodeJpeg(data);
            return jpg is not null ? ScaleFit(jpg, maxW, maxH) : null;
        }

        return null;
    }

    private static RgbaImage FlattenAlphaOnBg(RgbaImage src, UInt32 bg)
    {
        Int32 bgR = (Int32)((bg >> 16) & 0xFF);
        Int32 bgG = (Int32)((bg >> 8) & 0xFF);
        Int32 bgB = (Int32)(bg & 0xFF);
        UInt32[] dst = new UInt32[src.Pixels.Length];
        for (Int32 i = 0; i < dst.Length; i++)
        {
            UInt32 p = src.Pixels[i];
            Int32 a = (Int32)((p >> 24) & 0xFF);
            if (a >= 254)
            {
                dst[i] = p | 0xFF000000U;
            }
            else if (a <= 1)
            {
                dst[i] = bg | 0xFF000000U;
            }
            else
            {
                Int32 r = (((Int32)((p >> 16) & 0xFF) * a) + (bgR * (255 - a))) / 255;
                Int32 g = (((Int32)((p >> 8) & 0xFF) * a) + (bgG * (255 - a))) / 255;
                Int32 b = (((Int32)(p & 0xFF) * a) + (bgB * (255 - a))) / 255;
                dst[i] = 0xFF000000U | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)b;
            }
        }

        return new RgbaImage(src.Width, src.Height, dst);
    }

    private static RgbaImage ScaleFit(RgbaImage src, Int32 maxW, Int32 maxH)
    {
        if (src.Width <= 0 || src.Height <= 0)
        {
            return src;
        }

        Single scale = MathF.Min((Single)maxW / src.Width, (Single)maxH / src.Height);
        // Upscale crisp small mobile logos up to 2.2x on 1080p high-DPI screens so they look natural!
        if (scale > 2.2f)
        {
            scale = 2.2f;
        }

        Int32 dstW = Math.Max(1, (Int32)MathF.Round(src.Width * scale));
        Int32 dstH = Math.Max(1, (Int32)MathF.Round(src.Height * scale));
        if (dstW == src.Width && dstH == src.Height)
        {
            return src;
        }

        UInt32[] dst = new UInt32[dstW * dstH];
        for (Int32 y = 0; y < dstH; y++)
        {
            Single sy = ((y + 0.5f) * src.Height / dstH) - 0.5f;
            Int32 y0 = Math.Clamp((Int32)MathF.Floor(sy), 0, src.Height - 1);
            Int32 y1 = Math.Min(src.Height - 1, y0 + 1);
            Single fy = Math.Clamp(sy - y0, 0.0f, 1.0f);
            Int32 rowOff = y * dstW;
            Int32 sRow0 = y0 * src.Width;
            Int32 sRow1 = y1 * src.Width;
            for (Int32 x = 0; x < dstW; x++)
            {
                Single sx = ((x + 0.5f) * src.Width / dstW) - 0.5f;
                Int32 x0 = Math.Clamp((Int32)MathF.Floor(sx), 0, src.Width - 1);
                Int32 x1 = Math.Min(src.Width - 1, x0 + 1);
                Single fx = Math.Clamp(sx - x0, 0.0f, 1.0f);
                UInt32 c00 = src.Pixels[sRow0 + x0];
                UInt32 c10 = src.Pixels[sRow0 + x1];
                UInt32 c01 = src.Pixels[sRow1 + x0];
                UInt32 c11 = src.Pixels[sRow1 + x1];
                dst[rowOff + x] = Bilerp(c00, c10, c01, c11, fx, fy);
            }
        }

        return new RgbaImage(dstW, dstH, dst);
    }

    private static UInt32 Bilerp(UInt32 c00, UInt32 c10, UInt32 c01, UInt32 c11, Single fx, Single fy)
    {
        Single w00 = (1.0f - fx) * (1.0f - fy);
        Single w10 = fx * (1.0f - fy);
        Single w01 = (1.0f - fx) * fy;
        Single w11 = fx * fy;
        Int32 r = (Int32)(((c00 >> 16) & 0xFF) * w00 + ((c10 >> 16) & 0xFF) * w10 + ((c01 >> 16) & 0xFF) * w01 + ((c11 >> 16) & 0xFF) * w11);
        Int32 g = (Int32)(((c00 >> 8) & 0xFF) * w00 + ((c10 >> 8) & 0xFF) * w10 + ((c01 >> 8) & 0xFF) * w01 + ((c11 >> 8) & 0xFF) * w11);
        Int32 b = (Int32)((c00 & 0xFF) * w00 + (c10 & 0xFF) * w10 + (c01 & 0xFF) * w01 + (c11 & 0xFF) * w11);
        return 0xFF000000U | ((UInt32)Math.Clamp(r, 0, 255) << 16) | ((UInt32)Math.Clamp(g, 0, 255) << 8) | (UInt32)Math.Clamp(b, 0, 255);
    }

    // =========================================================================
    // PURE C# GIF87a / GIF89a DECODER
    // =========================================================================
    private static RgbaImage? DecodeGifFirstFrame(Byte[] data, UInt32 bgCol)
    {
        if (data.Length < 14) return null;
        Int32 canvasW = data[6] | (data[7] << 8);
        Int32 canvasH = data[8] | (data[9] << 8);
        if (canvasW <= 0 || canvasH <= 0 || canvasW > 2048 || canvasH > 2048) return null;

        Byte packed = data[10];
        Boolean hasGct = (packed & 0x80) != 0;
        Int32 gctSize = hasGct ? (1 << ((packed & 0x07) + 1)) : 0;
        Int32 pos = 13;

        UInt32[] gct = new UInt32[256];
        if (hasGct)
        {
            if (pos + (gctSize * 3) > data.Length) return null;
            for (Int32 i = 0; i < gctSize; i++)
            {
                gct[i] = 0xFF000000U | ((UInt32)data[pos] << 16) | ((UInt32)data[pos + 1] << 8) | data[pos + 2];
                pos += 3;
            }
        }

        Int32 transparentIdx = -1;
        while (pos < data.Length)
        {
            Byte intro = data[pos++];
            if (intro == 0x3B) break; // Trailer
            if (intro == 0x21) // Extension
            {
                if (pos >= data.Length) break;
                Byte label = data[pos++];
                if (label == 0xF9 && pos + 5 < data.Length && data[pos] == 4)
                {
                    Byte gcePacked = data[pos + 1];
                    transparentIdx = (gcePacked & 0x01) != 0 ? data[pos + 4] : -1;
                }

                // Skip sub-blocks
                while (pos < data.Length)
                {
                    Int32 sz = data[pos++];
                    if (sz == 0) break;
                    pos += sz;
                }

                continue;
            }

            if (intro == 0x2C) // Image Descriptor
            {
                if (pos + 9 > data.Length) return null;
                Int32 imgX = data[pos] | (data[pos + 1] << 8);
                Int32 imgY = data[pos + 2] | (data[pos + 3] << 8);
                Int32 imgW = data[pos + 4] | (data[pos + 5] << 8);
                Int32 imgH = data[pos + 6] | (data[pos + 7] << 8);
                Byte imgPacked = data[pos + 8];
                pos += 9;

                Boolean hasLct = (imgPacked & 0x80) != 0;
                Boolean interlaced = (imgPacked & 0x40) != 0;
                UInt32[] palette = gct;
                if (hasLct)
                {
                    Int32 lctSize = 1 << ((imgPacked & 0x07) + 1);
                    if (pos + (lctSize * 3) > data.Length) return null;
                    palette = new UInt32[256];
                    for (Int32 i = 0; i < lctSize; i++)
                    {
                        palette[i] = 0xFF000000U | ((UInt32)data[pos] << 16) | ((UInt32)data[pos + 1] << 8) | data[pos + 2];
                        pos += 3;
                    }
                }

                if (pos >= data.Length) return null;
                Int32 minCodeSize = data[pos++];
                if (minCodeSize is < 2 or > 11) return null;

                List<Byte> lzwBytes = [];
                while (pos < data.Length)
                {
                    Int32 sz = data[pos++];
                    if (sz == 0) break;
                    Int32 take = Math.Min(sz, data.Length - pos);
                    for (Int32 k = 0; k < take; k++) lzwBytes.Add(data[pos + k]);
                    pos += take;
                }

                Byte[] indices = DecodeGifLzw([.. lzwBytes], minCodeSize, imgW * imgH);
                UInt32[] pixels = new UInt32[canvasW * canvasH];
                UInt32 bgOpaque = bgCol | 0xFF000000U;
                Array.Fill(pixels, bgOpaque);

                Int32[] passStart = [0, 4, 2, 1];
                Int32[] passStep = [8, 8, 4, 2];
                Int32 idxPos = 0;
                if (interlaced)
                {
                    for (Int32 p = 0; p < 4; p++)
                    {
                        for (Int32 row = passStart[p]; row < imgH; row += passStep[p])
                        {
                            Int32 dy = imgY + row;
                            for (Int32 col = 0; col < imgW; col++)
                            {
                                if (idxPos >= indices.Length) break;
                                Byte cIdx = indices[idxPos++];
                                Int32 dx = imgX + col;
                                if (cIdx != transparentIdx && dx >= 0 && dx < canvasW && dy >= 0 && dy < canvasH)
                                {
                                    pixels[(dy * canvasW) + dx] = palette[cIdx];
                                }
                            }
                        }
                    }
                }
                else
                {
                    for (Int32 row = 0; row < imgH; row++)
                    {
                        Int32 dy = imgY + row;
                        for (Int32 col = 0; col < imgW; col++)
                        {
                            if (idxPos >= indices.Length) break;
                            Byte cIdx = indices[idxPos++];
                            Int32 dx = imgX + col;
                            if (cIdx != transparentIdx && dx >= 0 && dx < canvasW && dy >= 0 && dy < canvasH)
                            {
                                pixels[(dy * canvasW) + dx] = palette[cIdx];
                            }
                        }
                    }
                }

                return new RgbaImage(canvasW, canvasH, pixels);
            }
        }

        return null;
    }

    private static Byte[] DecodeGifLzw(Byte[] src, Int32 minCodeSize, Int32 expectedPixels)
    {
        Byte[] dst = new Byte[Math.Max(1, expectedPixels)];
        Int32 clearCode = 1 << minCodeSize;
        Int32 endCode = clearCode + 1;
        Int32 codeSize = minCodeSize + 1;
        Int32 nextCode = endCode + 1;

        Int32[] prefix = new Int32[4096];
        Byte[] suffix = new Byte[4096];
        Byte[] stack = new Byte[4096];
        for (Int32 i = 0; i < clearCode; i++)
        {
            prefix[i] = -1;
            suffix[i] = (Byte)i;
        }

        Int32 bitPos = 0;
        Int32 totalBits = src.Length * 8;
        Int32 outPos = 0;
        Int32 prevCode = -1;
        Byte firstChar = 0;

        while (outPos < dst.Length && bitPos + codeSize <= totalBits)
        {
            Int32 code = 0;
            for (Int32 b = 0; b < codeSize; b++)
            {
                Int32 bp = bitPos + b;
                if ((src[bp >> 3] & (1 << (bp & 7))) != 0)
                {
                    code |= 1 << b;
                }
            }

            bitPos += codeSize;
            if (code == clearCode)
            {
                codeSize = minCodeSize + 1;
                nextCode = endCode + 1;
                prevCode = -1;
                continue;
            }

            if (code == endCode) break;

            Int32 inCode = code;
            Int32 sp = 0;
            if (code >= nextCode)
            {
                if (prevCode < 0) break;
                stack[sp++] = firstChar;
                code = prevCode;
            }

            while (code >= clearCode && sp < 4095)
            {
                stack[sp++] = suffix[code];
                code = prefix[code];
                if (code < 0) break;
            }

            if (code < 0 || code >= 4096) break;
            firstChar = suffix[code];
            stack[sp++] = firstChar;

            while (sp > 0 && outPos < dst.Length)
            {
                dst[outPos++] = stack[--sp];
            }

            if (prevCode >= 0 && nextCode < 4096)
            {
                prefix[nextCode] = prevCode;
                suffix[nextCode] = firstChar;
                nextCode++;
                if (nextCode == (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }

            prevCode = inCode;
        }

        return dst;
    }

    // =========================================================================
    // PURE C# BASELINE DCT JPEG DECODER (SOF0, 1 or 3 components, 4:4:4/4:2:2/4:2:0)
    // =========================================================================
    private static readonly Int32[] ZigZag =
    [
         0,  1,  8, 16,  9,  2,  3, 10,
        17, 24, 32, 25, 18, 11,  4,  5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13,  6,  7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63
    ];

    private sealed class JpegHuffTable
    {
        public readonly Int32[] MinCode = new Int32[17];
        public readonly Int32[] MaxCode = new Int32[17];
        public readonly Int32[] ValPtr = new Int32[17];
        public readonly Byte[] Values = new Byte[256];
    }

    private sealed class JpegComponent
    {
        public Int32 Id;
        public Int32 H;
        public Int32 V;
        public Int32 QuantId;
        public Int32 DcTab;
        public Int32 AcTab;
        public Int32 DcPred;
    }

    private static RgbaImage? DecodeJpeg(Byte[] data)
    {
        Int32 pos = 2;
        Int32 width = 0;
        Int32 height = 0;
        Int32 restartInterval = 0;
        Boolean isProgressive = false;
        Int32[][] quant = new Int32[4][];
        JpegHuffTable?[] dcTables = new JpegHuffTable?[4];
        JpegHuffTable?[] acTables = new JpegHuffTable?[4];
        List<JpegComponent> comps = [];
        Int16[][]? progCoeffs = null;
        Int32[]? progBlocksX = null;
        Int32[]? progBlocksY = null;
        Int32 maxH = 1;
        Int32 maxV = 1;
        Boolean hadProgScan = false;

        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) { pos++; continue; }
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            Byte marker = data[pos++];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) continue;
            if (marker == 0xD9) break;
            if (pos + 2 > data.Length) break;
            Int32 segLen = (data[pos] << 8) | data[pos + 1];
            Int32 segStart = pos + 2;
            Int32 segEnd = pos + segLen;
            if (segLen < 2 || segEnd > data.Length) break;

            if (marker == 0xDB) // DQT
            {
                Int32 qPos = segStart;
                while (qPos < segEnd)
                {
                    Byte info = data[qPos++];
                    Int32 prec = info >> 4;
                    Int32 qId = info & 0x0F;
                    if (qId >= 4) break;
                    Int32[] tbl = new Int32[64];
                    for (Int32 i = 0; i < 64 && qPos < segEnd; i++)
                    {
                        tbl[ZigZag[i]] = prec == 0 ? data[qPos++] : ((data[qPos++] << 8) | data[qPos++]);
                    }

                    quant[qId] = tbl;
                }
            }
            else if (marker == 0xC4) // DHT
            {
                Int32 hPos = segStart;
                while (hPos + 17 <= segEnd)
                {
                    Byte info = data[hPos++];
                    Int32 tc = info >> 4;
                    Int32 th = info & 0x0F;
                    if (th >= 4) break;
                    Int32[] counts = new Int32[17];
                    Int32 total = 0;
                    for (Int32 i = 1; i <= 16; i++)
                    {
                        counts[i] = data[hPos++];
                        total += counts[i];
                    }

                    if (hPos + total > segEnd || total > 256) break;
                    JpegHuffTable ht = new();
                    Int32 code = 0;
                    Int32 vIdx = 0;
                    for (Int32 len = 1; len <= 16; len++)
                    {
                        ht.ValPtr[len] = vIdx;
                        ht.MinCode[len] = code;
                        for (Int32 k = 0; k < counts[len]; k++)
                        {
                            ht.Values[vIdx++] = data[hPos++];
                            code++;
                        }

                        ht.MaxCode[len] = counts[len] > 0 ? code - 1 : -1;
                        code <<= 1;
                    }

                    if (tc == 0) dcTables[th] = ht;
                    else acTables[th] = ht;
                }
            }
            else if (marker is 0xC0 or 0xC2) // SOF0 Baseline DCT or SOF2 Progressive DCT
            {
                isProgressive = marker == 0xC2;
                if (segStart + 6 > segEnd) return null;
                Byte bits = data[segStart];
                if (bits != 8) return null;
                height = (data[segStart + 1] << 8) | data[segStart + 2];
                width = (data[segStart + 3] << 8) | data[segStart + 4];
                Int32 nComp = data[segStart + 5];
                if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || ((Int64)width * height) > 12_000_000L || nComp is not (1 or 3)) return null;
                comps.Clear();
                maxH = 1;
                maxV = 1;
                Int32 cPos = segStart + 6;
                for (Int32 i = 0; i < nComp && cPos + 3 <= segEnd; i++)
                {
                    Int32 id = data[cPos++];
                    Byte hv = data[cPos++];
                    Int32 qId = data[cPos++];
                    Int32 ch = Math.Max(1, hv >> 4);
                    Int32 cv = Math.Max(1, hv & 0x0F);
                    if (ch > maxH) maxH = ch;
                    if (cv > maxV) maxV = cv;
                    comps.Add(new JpegComponent { Id = id, H = ch, V = cv, QuantId = qId & 3 });
                }

                if (isProgressive)
                {
                    Int32 mcuW = maxH * 8;
                    Int32 mcuH = maxV * 8;
                    Int32 mcusX = (width + mcuW - 1) / mcuW;
                    Int32 mcusY = (height + mcuH - 1) / mcuH;
                    progCoeffs = new Int16[comps.Count][];
                    progBlocksX = new Int32[comps.Count];
                    progBlocksY = new Int32[comps.Count];
                    for (Int32 c = 0; c < comps.Count; c++)
                    {
                        progBlocksX[c] = mcusX * comps[c].H;
                        progBlocksY[c] = mcusY * comps[c].V;
                        Int64 totalCoeffs = (Int64)progBlocksX[c] * progBlocksY[c] * 64L;
                        if (totalCoeffs <= 0 || totalCoeffs > 24_000_000L) return null;
                        progCoeffs[c] = new Int16[totalCoeffs];
                    }
                }
            }
            else if (marker == 0xDD && segStart + 2 <= segEnd) // DRI
            {
                restartInterval = (data[segStart] << 8) | data[segStart + 1];
            }
            else if (marker == 0xDA) // SOS
            {
                if (width <= 0 || height <= 0 || comps.Count == 0) return null;
                Int32 ns = data[segStart];
                Int32 sPos = segStart + 1;
                List<Int32> scanCompIdx = new(ns);
                for (Int32 i = 0; i < ns && sPos + 2 <= segEnd; i++)
                {
                    Int32 cs = data[sPos++];
                    Byte tdta = data[sPos++];
                    for (Int32 c = 0; c < comps.Count; c++)
                    {
                        if (comps[c].Id == cs)
                        {
                            comps[c].DcTab = (tdta >> 4) & 3;
                            comps[c].AcTab = tdta & 3;
                            scanCompIdx.Add(c);
                            break;
                        }
                    }
                }

                if (!isProgressive)
                {
                    return DecodeJpegScan(data, segEnd, width, height, comps, quant, dcTables, acTables, restartInterval);
                }

                if (sPos + 3 > segEnd || progCoeffs is null || progBlocksX is null || progBlocksY is null || scanCompIdx.Count == 0)
                {
                    return null;
                }

                Int32 ss = data[sPos];
                Int32 se = data[sPos + 1];
                Int32 ah = data[sPos + 2] >> 4;
                Int32 al = data[sPos + 2] & 0x0F;
                pos = DecodeProgressiveScan(
                    data, segEnd, width, height, maxH, maxV,
                    comps, scanCompIdx, dcTables, acTables, restartInterval,
                    ss, se, ah, al, progCoeffs, progBlocksX, progBlocksY);
                hadProgScan = true;
                continue;
            }

            pos = segEnd;
        }

        if (isProgressive && hadProgScan && progCoeffs is not null && progBlocksX is not null && progBlocksY is not null)
        {
            return ReconstructProgressiveImage(width, height, maxH, maxV, comps, quant, progCoeffs, progBlocksX, progBlocksY);
        }

        return null;
    }

    private static Int32 DecodeProgressiveScan(
        Byte[] data,
        Int32 scanStart,
        Int32 width,
        Int32 height,
        Int32 maxH,
        Int32 maxV,
        List<JpegComponent> comps,
        List<Int32> scanCompIdx,
        JpegHuffTable?[] dcTables,
        JpegHuffTable?[] acTables,
        Int32 restartInterval,
        Int32 ss,
        Int32 se,
        Int32 ah,
        Int32 al,
        Int16[][] progCoeffs,
        Int32[] progBlocksX,
        Int32[] progBlocksY)
    {
        Int32 bytePos = scanStart;
        Int32 bitBuf = 0;
        Int32 bitCnt = 0;
        Boolean hitMarker = false;
        Int32 markerPos = data.Length;

        Int32 ReadBit()
        {
            if (bitCnt == 0)
            {
                if (hitMarker || bytePos >= data.Length) return 0;
                Byte b = data[bytePos++];
                if (b == 0xFF)
                {
                    Int32 ffStart = bytePos - 1;
                    while (bytePos < data.Length && data[bytePos] == 0xFF) bytePos++;
                    if (bytePos < data.Length && data[bytePos] == 0x00)
                    {
                        bytePos++;
                    }
                    else
                    {
                        // Rewind to the non-stuffed marker so outer loop reads it!
                        hitMarker = true;
                        markerPos = ffStart;
                        bytePos = ffStart;
                        return 0;
                    }
                }

                bitBuf = b;
                bitCnt = 8;
            }

            bitCnt--;
            return (bitBuf >> bitCnt) & 1;
        }

        Int32 ReadBits(Int32 n)
        {
            Int32 v = 0;
            for (Int32 i = 0; i < n; i++) v = (v << 1) | ReadBit();
            return v;
        }

        Int32 DecodeHuff(JpegHuffTable ht)
        {
            Int32 code = 0;
            for (Int32 len = 1; len <= 16; len++)
            {
                code = (code << 1) | ReadBit();
                if (ht.MaxCode[len] >= 0 && code <= ht.MaxCode[len])
                {
                    Int32 idx = ht.ValPtr[len] + (code - ht.MinCode[len]);
                    return ht.Values[idx & 255];
                }
            }

            return 0;
        }

        static Int32 Extend(Int32 v, Int32 bits)
        {
            if (bits <= 0) return 0;
            Int32 vt = 1 << (bits - 1);
            return v < vt ? v + ((-1 << bits) + 1) : v;
        }

        for (Int32 c = 0; c < comps.Count; c++) comps[c].DcPred = 0;
        Int32 eobRun = 0;
        Int32 p1 = 1 << al;
        Int32 m1 = (-1) << al;

        void HandleRestart(ref Int32 count)
        {
            if (restartInterval > 0 && count > 0 && (count % restartInterval) == 0)
            {
                bitCnt = 0;
                eobRun = 0;
                for (Int32 c = 0; c < comps.Count; c++) comps[c].DcPred = 0;
                if (hitMarker && bytePos + 1 < data.Length && data[bytePos] == 0xFF)
                {
                    Int32 p = bytePos;
                    while (p < data.Length && data[p] == 0xFF) p++;
                    if (p < data.Length && data[p] is >= 0xD0 and <= 0xD7)
                    {
                        bytePos = p + 1;
                        hitMarker = false;
                    }
                }
                else if (bytePos + 1 < data.Length && data[bytePos] == 0xFF && data[bytePos + 1] is >= 0xD0 and <= 0xD7)
                {
                    bytePos += 2;
                }
            }

            count++;
        }

        void DecodeAcBlock(Int16[] coeffs, Int32 off, JpegHuffTable acHt)
        {
            if (ah == 0)
            {
                if (eobRun > 0)
                {
                    eobRun--;
                    return;
                }

                Int32 k = ss;
                while (k <= se)
                {
                    Int32 rs = DecodeHuff(acHt);
                    Int32 s = rs & 0x0F;
                    Int32 r = rs >> 4;
                    if (s == 0)
                    {
                        if (r == 15) { k += 16; continue; }
                        eobRun = (1 << r) + ReadBits(r) - 1;
                        break;
                    }

                    k += r;
                    if (k > se) break;
                    Int32 v = Extend(ReadBits(s), s);
                    coeffs[off + ZigZag[k]] = (Int16)(v << al);
                    k++;
                }
            }
            else
            {
                Int32 k = ss;
                if (eobRun == 0)
                {
                    while (k <= se)
                    {
                        Int32 rs = DecodeHuff(acHt);
                        Int32 s = rs & 0x0F;
                        Int32 r = rs >> 4;
                        Int32 newVal = 0;
                        if (s != 0)
                        {
                            newVal = ReadBit() != 0 ? p1 : m1;
                        }
                        else if (r != 15)
                        {
                            eobRun = (1 << r) + ReadBits(r);
                            break;
                        }

                        while (k <= se)
                        {
                            Int32 zz = off + ZigZag[k];
                            Int32 cur = coeffs[zz];
                            if (cur != 0)
                            {
                                if (ReadBit() != 0 && (cur & p1) == 0)
                                {
                                    coeffs[zz] = (Int16)(cur >= 0 ? cur + p1 : cur + m1);
                                }
                            }
                            else
                            {
                                if (r == 0)
                                {
                                    if (s != 0) coeffs[zz] = (Int16)newVal;
                                    k++;
                                    break;
                                }

                                r--;
                            }

                            k++;
                        }
                    }
                }

                if (eobRun > 0)
                {
                    while (k <= se)
                    {
                        Int32 zz = off + ZigZag[k];
                        Int32 cur = coeffs[zz];
                        if (cur != 0 && ReadBit() != 0 && (cur & p1) == 0)
                        {
                            coeffs[zz] = (Int16)(cur >= 0 ? cur + p1 : cur + m1);
                        }

                        k++;
                    }

                    eobRun--;
                }
            }
        }

        Int32 mcuW = maxH * 8;
        Int32 mcuH = maxV * 8;
        Int32 mcusX = (width + mcuW - 1) / mcuW;
        Int32 mcusY = (height + mcuH - 1) / mcuH;
        Int32 mcuCount = 0;

        if (scanCompIdx.Count == 1)
        {
            // Non-interleaved scan (AC scans OR single-component DC scans)
            Int32 ci = scanCompIdx[0];
            JpegComponent comp = comps[ci];
            Int32 compW = ((width * comp.H) + maxH - 1) / maxH;
            Int32 compH = ((height * comp.V) + maxV - 1) / maxV;
            Int32 bxLim = Math.Min(progBlocksX[ci], (compW + 7) / 8);
            Int32 byLim = Math.Min(progBlocksY[ci], (compH + 7) / 8);
            Int32 strideBlocks = progBlocksX[ci];
            Int16[] coeffs = progCoeffs[ci];

            if (ss == 0)
            {
                JpegHuffTable? dcHt = dcTables[comp.DcTab];
                if (ah == 0 && dcHt is null) return FindNextMarker(data, bytePos);
                for (Int32 by = 0; by < byLim && !hitMarker; by++)
                {
                    for (Int32 bx = 0; bx < bxLim && !hitMarker; bx++)
                    {
                        HandleRestart(ref mcuCount);
                        Int32 off = ((by * strideBlocks) + bx) * 64;
                        if (ah == 0)
                        {
                            Int32 t = DecodeHuff(dcHt!);
                            comp.DcPred += Extend(ReadBits(t), t);
                            coeffs[off] = (Int16)(comp.DcPred << al);
                        }
                        else
                        {
                            coeffs[off] |= (Int16)(ReadBit() << al);
                        }
                    }
                }
            }
            else
            {
                JpegHuffTable? acHt = acTables[comp.AcTab];
                if (acHt is null) return FindNextMarker(data, bytePos);
                for (Int32 by = 0; by < byLim && !hitMarker; by++)
                {
                    for (Int32 bx = 0; bx < bxLim && !hitMarker; bx++)
                    {
                        HandleRestart(ref mcuCount);
                        Int32 off = ((by * strideBlocks) + bx) * 64;
                        DecodeAcBlock(coeffs, off, acHt);
                    }
                }
            }
        }
        else if (ss == 0)
        {
            // Interleaved DC scan across multiple components
            for (Int32 my = 0; my < mcusY && !hitMarker; my++)
            {
                for (Int32 mx = 0; mx < mcusX && !hitMarker; mx++)
                {
                    HandleRestart(ref mcuCount);
                    for (Int32 s = 0; s < scanCompIdx.Count; s++)
                    {
                        Int32 ci = scanCompIdx[s];
                        JpegComponent comp = comps[ci];
                        JpegHuffTable? dcHt = dcTables[comp.DcTab];
                        if (ah == 0 && dcHt is null) return FindNextMarker(data, bytePos);
                        Int32 strideBlocks = progBlocksX[ci];
                        Int16[] coeffs = progCoeffs[ci];
                        for (Int32 vy = 0; vy < comp.V; vy++)
                        {
                            for (Int32 hx = 0; hx < comp.H; hx++)
                            {
                                Int32 bx = (mx * comp.H) + hx;
                                Int32 by = (my * comp.V) + vy;
                                Int32 off = ((by * strideBlocks) + bx) * 64;
                                if (ah == 0)
                                {
                                    Int32 t = DecodeHuff(dcHt!);
                                    comp.DcPred += Extend(ReadBits(t), t);
                                    coeffs[off] = (Int16)(comp.DcPred << al);
                                }
                                else
                                {
                                    coeffs[off] |= (Int16)(ReadBit() << al);
                                }
                            }
                        }
                    }
                }
            }
        }

        return hitMarker ? markerPos : FindNextMarker(data, bytePos);
    }

    private static Int32 FindNextMarker(Byte[] data, Int32 startPos)
    {
        Int32 p = Math.Max(0, startPos);
        while (p + 1 < data.Length)
        {
            if (data[p] == 0xFF)
            {
                Int32 ff = p;
                while (p < data.Length && data[p] == 0xFF) p++;
                if (p >= data.Length) return data.Length;
                Byte m = data[p];
                if (m != 0x00 && m is not (>= 0xD0 and <= 0xD7))
                {
                    return ff;
                }
            }

            p++;
        }

        return data.Length;
    }

    private static RgbaImage? ReconstructProgressiveImage(
        Int32 width,
        Int32 height,
        Int32 maxH,
        Int32 maxV,
        List<JpegComponent> comps,
        Int32[][] quant,
        Int16[][] progCoeffs,
        Int32[] progBlocksX,
        Int32[] progBlocksY)
    {
        for (Int32 c = 0; c < comps.Count; c++)
        {
            if (quant[comps[c].QuantId] is null) return null;
        }

        Int32 mcuW = maxH * 8;
        Int32 mcuH = maxV * 8;
        Int32 mcusX = (width + mcuW - 1) / mcuW;
        Int32 mcusY = (height + mcuH - 1) / mcuH;
        UInt32[] pixels = new UInt32[width * height];
        Int32[] coeff = new Int32[64];

        Byte[][][] compBufs = new Byte[comps.Count][][];
        for (Int32 c = 0; c < comps.Count; c++)
        {
            compBufs[c] = new Byte[comps[c].V * comps[c].H][];
            for (Int32 b = 0; b < compBufs[c].Length; b++) compBufs[c][b] = new Byte[64];
        }

        for (Int32 my = 0; my < mcusY; my++)
        {
            for (Int32 mx = 0; mx < mcusX; mx++)
            {
                for (Int32 c = 0; c < comps.Count; c++)
                {
                    JpegComponent comp = comps[c];
                    Int32[] q = quant[comp.QuantId];
                    Int16[] src = progCoeffs[c];
                    Int32 stride = progBlocksX[c];
                    Int32 bIdx = 0;
                    for (Int32 vy = 0; vy < comp.V; vy++)
                    {
                        for (Int32 hx = 0; hx < comp.H; hx++)
                        {
                            Int32 bx = Math.Min(progBlocksX[c] - 1, (mx * comp.H) + hx);
                            Int32 by = Math.Min(progBlocksY[c] - 1, (my * comp.V) + vy);
                            Int32 off = ((by * stride) + bx) * 64;
                            for (Int32 i = 0; i < 64; i++)
                            {
                                coeff[i] = src[off + i] * q[i];
                            }

                            InverseDct8x8(coeff, compBufs[c][bIdx++]);
                        }
                    }
                }

                Int32 baseX = mx * mcuW;
                Int32 baseY = my * mcuH;
                Int32 limY = Math.Min(mcuH, height - baseY);
                Int32 limX = Math.Min(mcuW, width - baseX);
                for (Int32 py = 0; py < limY; py++)
                {
                    Int32 rowOff = ((baseY + py) * width) + baseX;
                    for (Int32 px = 0; px < limX; px++)
                    {
                        Int32 yVal = SampleMcu(comps[0], compBufs[0], px, py, maxH, maxV);
                        if (comps.Count == 1)
                        {
                            UInt32 g = (UInt32)yVal;
                            pixels[rowOff + px] = 0xFF000000U | (g << 16) | (g << 8) | g;
                        }
                        else
                        {
                            Int32 cb = SampleMcu(comps[1], compBufs[1], px, py, maxH, maxV) - 128;
                            Int32 cr = SampleMcu(comps[2], compBufs[2], px, py, maxH, maxV) - 128;
                            Int32 r = Math.Clamp(yVal + ((359 * cr) >> 8), 0, 255);
                            Int32 g = Math.Clamp(yVal - (((88 * cb) + (183 * cr)) >> 8), 0, 255);
                            Int32 bl = Math.Clamp(yVal + ((454 * cb) >> 8), 0, 255);
                            pixels[rowOff + px] = 0xFF000000U | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)bl;
                        }
                    }
                }
            }
        }

        return new RgbaImage(width, height, pixels);
    }

    private static RgbaImage? DecodeJpegScan(
        Byte[] data,
        Int32 scanStart,
        Int32 width,
        Int32 height,
        List<JpegComponent> comps,
        Int32[][] quant,
        JpegHuffTable?[] dcTables,
        JpegHuffTable?[] acTables,
        Int32 restartInterval)
    {
        Int32 maxH = 1;
        Int32 maxV = 1;
        for (Int32 i = 0; i < comps.Count; i++)
        {
            if (comps[i].H > maxH) maxH = comps[i].H;
            if (comps[i].V > maxV) maxV = comps[i].V;
            if (quant[comps[i].QuantId] is null || dcTables[comps[i].DcTab] is null || acTables[comps[i].AcTab] is null)
            {
                return null;
            }
        }

        Int32 mcuW = maxH * 8;
        Int32 mcuH = maxV * 8;
        Int32 mcusX = (width + mcuW - 1) / mcuW;
        Int32 mcusY = (height + mcuH - 1) / mcuH;
        UInt32[] pixels = new UInt32[width * height];

        Int32 bytePos = scanStart;
        Int32 bitBuf = 0;
        Int32 bitCnt = 0;

        Int32 ReadBit()
        {
            if (bitCnt == 0)
            {
                if (bytePos >= data.Length) return 0;
                Byte b = data[bytePos++];
                if (b == 0xFF)
                {
                    while (bytePos < data.Length && data[bytePos] == 0xFF) bytePos++;
                    if (bytePos < data.Length && data[bytePos] == 0x00)
                    {
                        bytePos++;
                    }
                    else if (bytePos < data.Length)
                    {
                        bytePos++;
                        return 0;
                    }
                }

                bitBuf = b;
                bitCnt = 8;
            }

            bitCnt--;
            return (bitBuf >> bitCnt) & 1;
        }

        Int32 ReadBits(Int32 n)
        {
            Int32 v = 0;
            for (Int32 i = 0; i < n; i++) v = (v << 1) | ReadBit();
            return v;
        }

        Int32 DecodeHuff(JpegHuffTable ht)
        {
            Int32 code = 0;
            for (Int32 len = 1; len <= 16; len++)
            {
                code = (code << 1) | ReadBit();
                if (ht.MaxCode[len] >= 0 && code <= ht.MaxCode[len])
                {
                    Int32 idx = ht.ValPtr[len] + (code - ht.MinCode[len]);
                    return ht.Values[idx & 255];
                }
            }

            return 0;
        }

        static Int32 Extend(Int32 v, Int32 bits)
        {
            if (bits <= 0) return 0;
            Int32 vt = 1 << (bits - 1);
            return v < vt ? v + ((-1 << bits) + 1) : v;
        }

        Int32[] coeff = new Int32[64];
        Byte[][][] compBufs = new Byte[comps.Count][][];
        for (Int32 c = 0; c < comps.Count; c++)
        {
            compBufs[c] = new Byte[comps[c].V * comps[c].H][];
            for (Int32 b = 0; b < compBufs[c].Length; b++) compBufs[c][b] = new Byte[64];
        }

        Int32 mcuCount = 0;
        for (Int32 my = 0; my < mcusY; my++)
        {
            for (Int32 mx = 0; mx < mcusX; mx++)
            {
                if (restartInterval > 0 && mcuCount > 0 && (mcuCount % restartInterval) == 0)
                {
                    bitCnt = 0;
                    for (Int32 c = 0; c < comps.Count; c++) comps[c].DcPred = 0;
                    if (bytePos + 1 < data.Length && data[bytePos] == 0xFF && data[bytePos + 1] is >= 0xD0 and <= 0xD7)
                    {
                        bytePos += 2;
                    }
                }

                mcuCount++;

                for (Int32 c = 0; c < comps.Count; c++)
                {
                    JpegComponent comp = comps[c];
                    Int32[] q = quant[comp.QuantId];
                    JpegHuffTable dcHt = dcTables[comp.DcTab]!;
                    JpegHuffTable acHt = acTables[comp.AcTab]!;

                    Int32 blocks = comp.H * comp.V;
                    for (Int32 b = 0; b < blocks; b++)
                    {
                        Array.Clear(coeff, 0, 64);
                        Int32 t = DecodeHuff(dcHt);
                        Int32 diff = Extend(ReadBits(t), t);
                        comp.DcPred += diff;
                        coeff[0] = comp.DcPred * q[0];

                        Int32 k = 1;
                        while (k < 64)
                        {
                            Int32 rs = DecodeHuff(acHt);
                            Int32 s = rs & 0x0F;
                            Int32 r = rs >> 4;
                            if (s == 0)
                            {
                                if (r == 15) { k += 16; continue; }
                                break;
                            }

                            k += r;
                            if (k >= 64) break;
                            Int32 acVal = Extend(ReadBits(s), s);
                            Int32 zz = ZigZag[k];
                            coeff[zz] = acVal * q[zz];
                            k++;
                        }

                        InverseDct8x8(coeff, compBufs[c][b]);
                    }
                }

                // Write MCU pixels
                Int32 baseX = mx * mcuW;
                Int32 baseY = my * mcuH;
                Int32 limY = Math.Min(mcuH, height - baseY);
                Int32 limX = Math.Min(mcuW, width - baseX);
                for (Int32 py = 0; py < limY; py++)
                {
                    Int32 rowOff = (baseY + py) * width + baseX;
                    for (Int32 px = 0; px < limX; px++)
                    {
                        Int32 yVal = SampleMcu(comps[0], compBufs[0], px, py, maxH, maxV);
                        if (comps.Count == 1)
                        {
                            UInt32 g = (UInt32)yVal;
                            pixels[rowOff + px] = 0xFF000000U | (g << 16) | (g << 8) | g;
                        }
                        else
                        {
                            Int32 cb = SampleMcu(comps[1], compBufs[1], px, py, maxH, maxV) - 128;
                            Int32 cr = SampleMcu(comps[2], compBufs[2], px, py, maxH, maxV) - 128;
                            Int32 r = Math.Clamp(yVal + ((359 * cr) >> 8), 0, 255);
                            Int32 g = Math.Clamp(yVal - ((88 * cb + 183 * cr) >> 8), 0, 255);
                            Int32 bl = Math.Clamp(yVal + ((454 * cb) >> 8), 0, 255);
                            pixels[rowOff + px] = 0xFF000000U | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)bl;
                        }
                    }
                }
            }
        }

        return new RgbaImage(width, height, pixels);
    }

    private static Int32 SampleMcu(JpegComponent comp, Byte[][] blocks, Int32 px, Int32 py, Int32 maxH, Int32 maxV)
    {
        Int32 cx = (px * comp.H) / maxH;
        Int32 cy = (py * comp.V) / maxV;
        Int32 bx = cx >> 3;
        Int32 by = cy >> 3;
        Int32 bIdx = (by * comp.H) + bx;
        if (bIdx < 0 || bIdx >= blocks.Length) return 128;
        return blocks[bIdx][((cy & 7) << 3) | (cx & 7)];
    }

    private static readonly Single[] IdctCos = BuildIdctCosTable();

    private static Single[] BuildIdctCosTable()
    {
        Single[] tbl = new Single[64];
        for (Int32 u = 0; u < 8; u++)
        {
            Single alpha = u == 0 ? 0.35355339f : 0.5f; // 1/(2*sqrt(2)) or 1/2
            for (Int32 x = 0; x < 8; x++)
            {
                tbl[(u * 8) + x] = alpha * MathF.Cos(((2 * x) + 1) * u * MathF.PI / 16.0f);
            }
        }

        return tbl;
    }

    private static void InverseDct8x8(Int32[] coeff, Byte[] outBlock)
    {
        Span<Single> tmp = stackalloc Single[64];
        // 1D IDCT along rows
        for (Int32 y = 0; y < 8; y++)
        {
            Int32 row = y * 8;
            for (Int32 x = 0; x < 8; x++)
            {
                Single sum = 0.0f;
                for (Int32 u = 0; u < 8; u++)
                {
                    Int32 c = coeff[row + u];
                    if (c != 0) sum += c * IdctCos[(u * 8) + x];
                }

                tmp[row + x] = sum;
            }
        }

        // 1D IDCT along columns
        for (Int32 x = 0; x < 8; x++)
        {
            for (Int32 y = 0; y < 8; y++)
            {
                Single sum = 0.0f;
                for (Int32 v = 0; v < 8; v++)
                {
                    sum += tmp[(v * 8) + x] * IdctCos[(v * 8) + y];
                }

                Int32 val = (Int32)MathF.Round(sum) + 128;
                outBlock[(y * 8) + x] = (Byte)Math.Clamp(val, 0, 255);
            }
        }
    }
}
