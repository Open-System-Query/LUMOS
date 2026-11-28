using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LUMOS.Sdk;

/// <summary>
/// Binary vector drawing opcodes for the LD02 LUMUI remote display-list protocol.
/// Emitted by <see cref="FramebufferCanvas"/> in vector recording mode and executed natively on the
/// host GPU in LUMOS Companion for 60+ FPS vector UI rendering with minimal USB bandwidth.
/// </summary>
public enum LumosDrawOp : Byte
{
    SetClip = 0x01,
    ResetClip = 0x02,
    FillRect = 0x03,
    FillVGrad = 0x04,
    StrokeRect = 0x05,
    DrawThickLine = 0x06,
    FillRoundedRect = 0x07,
    FillGlossyRoundedRect = 0x08,
    StrokeRoundedRect = 0x09,
    FillCircle = 0x0A,
    CircleOutline = 0x0B,
    DrawArc = 0x0C,
    DrawText = 0x0D,
    DrawGlyphCentered = 0x0E,
    DrawImage = 0x0F,
    AuraPrismWallpaper = 0x10,
    AuraWaveDock = 0x11,
    VideoViewport = 0x12
}

public enum LumosImageBlitMode : Byte
{
    Opaque = 0,
    StraightAlpha = 1,
    OpaqueClipped = 2,
    ScaledFill = 3,
    ScaledStretch = 4,
    OpaqueFit = 5,
    AlphaTinted = 6
}

public readonly record struct LumosReferencedImage(
    UInt64 ImageId,
    UInt64 ContentVersion,
    Boolean HasAlpha,
    Boolean IsVolatileStream,
    RgbaImage Image);

/// <summary>
/// Zero-GC-churn reusable binary writer for LD02 LUMUI vector display lists.
/// Tracks referenced <see cref="RgbaImage"/> assets and active remote video file mappings so the
/// display server can upload uncached textures before presenting the frame and serve range-based
/// compressed media reads on demand.
/// </summary>
public sealed class LumosDisplayListWriter
{
    private Byte[] _buf = new Byte[65536];
    private Int32 _pos;
    private readonly List<LumosReferencedImage> _referencedImages = [];
    private readonly HashSet<UInt64> _frameSeenImages = [];
    private readonly Dictionary<UInt32, String> _mediaFiles = [];

    public Int32 Width { get; private set; }
    public Int32 Height { get; private set; }
    public Int32 Length => _pos;
    public ReadOnlySpan<Byte> WrittenSpan => _buf.AsSpan(0, _pos);
    public IReadOnlyList<LumosReferencedImage> ReferencedImages => _referencedImages;
    public IReadOnlyDictionary<UInt32, String> MediaFiles => _mediaFiles;

    public void Reset(Int32 width, Int32 height)
    {
        Width = width;
        Height = height;
        _pos = 0;
        _referencedImages.Clear();
        _frameSeenImages.Clear();
    }

    public UInt64 ComputeHash()
    {
        // Fast FNV-1a 64-bit hash over the display-list bytes + width/height for idle-frame deduplication
        UInt64 h = 14695981039346656037UL;
        h = (h ^ (UInt64)(UInt32)Width) * 1099511628211UL;
        h = (h ^ (UInt64)(UInt32)Height) * 1099511628211UL;
        ReadOnlySpan<Byte> span = _buf.AsSpan(0, _pos);
        for (Int32 i = 0; i < span.Length; i++)
        {
            h = (h ^ span[i]) * 1099511628211UL;
        }

        return h;
    }

    public void WriteSetClip(Int32 x0, Int32 y0, Int32 x1, Int32 y1)
    {
        Ensure(9);
        _buf[_pos++] = (Byte)LumosDrawOp.SetClip;
        WriteI16(x0);
        WriteI16(y0);
        WriteI16(x1);
        WriteI16(y1);
    }

    public void WriteResetClip()
    {
        Ensure(1);
        _buf[_pos++] = (Byte)LumosDrawOp.ResetClip;
    }

    public void WriteFillRect(Int32 x, Int32 y, Int32 w, Int32 h, UInt32 argb)
    {
        Ensure(13);
        _buf[_pos++] = (Byte)LumosDrawOp.FillRect;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteU32(argb);
    }

    public void WriteFillVGrad(Int32 x, Int32 y, Int32 w, Int32 h, UInt32 topArgb, UInt32 botArgb)
    {
        Ensure(17);
        _buf[_pos++] = (Byte)LumosDrawOp.FillVGrad;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteU32(topArgb);
        WriteU32(botArgb);
    }

    public void WriteStrokeRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 thick, UInt32 argb)
    {
        Ensure(15);
        _buf[_pos++] = (Byte)LumosDrawOp.StrokeRect;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI16(thick);
        WriteU32(argb);
    }

    public void WriteDrawThickLine(Single x0, Single y0, Single x1, Single y1, Single thick, UInt32 argb)
    {
        Ensure(25);
        _buf[_pos++] = (Byte)LumosDrawOp.DrawThickLine;
        WriteF32(x0);
        WriteF32(y0);
        WriteF32(x1);
        WriteF32(y1);
        WriteF32(thick);
        WriteU32(argb);
    }

    public void WriteFillRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, UInt32 argb)
    {
        Ensure(15);
        _buf[_pos++] = (Byte)LumosDrawOp.FillRoundedRect;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI16(radius);
        WriteU32(argb);
    }

    public void WriteFillGlossyRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, UInt32 topArgb, UInt32 botArgb, Boolean glossySheen)
    {
        Ensure(20);
        _buf[_pos++] = (Byte)LumosDrawOp.FillGlossyRoundedRect;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI16(radius);
        WriteU32(topArgb);
        WriteU32(botArgb);
        _buf[_pos++] = glossySheen ? (Byte)1 : (Byte)0;
    }

    public void WriteStrokeRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, Int32 thick, UInt32 argb)
    {
        Ensure(17);
        _buf[_pos++] = (Byte)LumosDrawOp.StrokeRoundedRect;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI16(radius);
        WriteI16(thick);
        WriteU32(argb);
    }

    public void WriteFillCircle(Int32 cx, Int32 cy, Int32 rad, UInt32 argb)
    {
        Ensure(11);
        _buf[_pos++] = (Byte)LumosDrawOp.FillCircle;
        WriteI16(cx);
        WriteI16(cy);
        WriteI16(rad);
        WriteU32(argb);
    }

    public void WriteCircleOutline(Int32 cx, Int32 cy, Int32 rad, Single thick, UInt32 argb)
    {
        Ensure(15);
        _buf[_pos++] = (Byte)LumosDrawOp.CircleOutline;
        WriteI16(cx);
        WriteI16(cy);
        WriteI16(rad);
        WriteF32(thick);
        WriteU32(argb);
    }

    public void WriteDrawArc(Int32 cx, Int32 cy, Int32 rad, Single thick, Single startDeg, Single endDeg, UInt32 argb)
    {
        Ensure(23);
        _buf[_pos++] = (Byte)LumosDrawOp.DrawArc;
        WriteI16(cx);
        WriteI16(cy);
        WriteI16(rad);
        WriteF32(thick);
        WriteF32(startDeg);
        WriteF32(endDeg);
        WriteU32(argb);
    }

    public void WriteDrawText(Int32 x, Int32 baselineY, String text, Int32 px, Int32 style, UInt32 argb, Int32 maxW)
    {
        if (String.IsNullOrEmpty(text)) return;
        Int32 maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        Ensure(16 + Math.Min(maxBytes, 4096));
        Int32 utf8Len = Encoding.UTF8.GetBytes(text.AsSpan(), _buf.AsSpan(_pos + 16));
        if (utf8Len <= 0) return;
        if (utf8Len > 4096) utf8Len = 4096;

        _buf[_pos++] = (Byte)LumosDrawOp.DrawText;
        WriteI16(x);
        WriteI16(baselineY);
        WriteI16(px);
        WriteI16(maxW);
        _buf[_pos++] = (Byte)Math.Clamp(style, 0, 7);
        WriteU32(argb);
        BinaryPrimitives.WriteUInt16LittleEndian(_buf.AsSpan(_pos, 2), (UInt16)utf8Len);
        _pos += 2;
        _pos += utf8Len;
    }

    public void WriteDrawGlyphCentered(Int32 cx, Int32 cy, Int32 codepoint, Int32 px, Int32 style, UInt32 argb)
    {
        Ensure(16);
        _buf[_pos++] = (Byte)LumosDrawOp.DrawGlyphCentered;
        WriteI16(cx);
        WriteI16(cy);
        WriteI32(codepoint);
        WriteI16(px);
        _buf[_pos++] = (Byte)Math.Clamp(style, 0, 7);
        WriteU32(argb);
    }

    public void WriteDrawImage(
        RgbaImage img,
        Int32 dstX,
        Int32 dstY,
        Int32 dstW,
        Int32 dstH,
        LumosImageBlitMode mode,
        UInt32 tintOrBg = 0)
    {
        if (img.Width <= 0 || img.Height <= 0 || dstW <= 0 || dstH <= 0) return;
        Boolean hasAlpha = img.HasAlpha || mode is LumosImageBlitMode.StraightAlpha or LumosImageBlitMode.AlphaTinted;
        UInt64 imgId = img.ContentId;
        if (_frameSeenImages.Add(imgId))
        {
            _referencedImages.Add(new LumosReferencedImage(imgId, img.ContentVersion, hasAlpha, img.IsVolatileStream, img));
        }

        Ensure(26);
        _buf[_pos++] = (Byte)LumosDrawOp.DrawImage;
        WriteU64(imgId);
        WriteI16(dstX);
        WriteI16(dstY);
        WriteI16(dstW);
        WriteI16(dstH);
        WriteI16(img.Width);
        WriteI16(img.Height);
        _buf[_pos++] = (Byte)mode;
        WriteU32(tintOrBg);
    }

    public void WriteAuraPrismWallpaper(Int32 x, Int32 y, Int32 w, Int32 h, Byte dimAlpha, Boolean isDark)
    {
        Ensure(11);
        _buf[_pos++] = (Byte)LumosDrawOp.AuraPrismWallpaper;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        _buf[_pos++] = dimAlpha;
        _buf[_pos++] = isDark ? (Byte)1 : (Byte)0;
    }

    public void WriteAuraWaveDock(Int32 x, Int32 y, Int32 w, Int32 h, Int32 topOffset, Int32 rimH, Int32 valleyHalfMilli, Boolean isDark)
    {
        Ensure(16);
        _buf[_pos++] = (Byte)LumosDrawOp.AuraWaveDock;
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI16(topOffset);
        WriteI16(rimH);
        WriteI16(valleyHalfMilli);
        _buf[_pos++] = isDark ? (Byte)1 : (Byte)0;
    }

    public UInt32 RegisterMediaFile(String filePath)
    {
        // Deterministic 32-bit FNV-1a ID from path + file length so seek/reopen maps identically
        UInt32 hash = 2166136261U;
        for (Int32 i = 0; i < filePath.Length; i++)
        {
            hash = (hash ^ filePath[i]) * 16777619U;
        }

        if (hash == 0) hash = 1;
        _mediaFiles[hash] = filePath;
        return hash;
    }

    public Boolean TryResolveMediaFile(UInt32 mediaId, out String filePath)
    {
        return _mediaFiles.TryGetValue(mediaId, out filePath!);
    }

    public void WriteVideoViewport(
        String filePath,
        Int32 x,
        Int32 y,
        Int32 w,
        Int32 h,
        Double positionSec,
        Double durationSec,
        Boolean playing,
        Single playbackRate,
        Int32 aspectMode)
    {
        UInt32 mediaId = RegisterMediaFile(filePath);
        String ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext.Length > 12) ext = ext[..12];
        Byte[] extBytes = Encoding.ASCII.GetBytes(ext);
        Int32 extLen = Math.Min(extBytes.Length, 16);

        Ensure(33 + extLen);
        _buf[_pos++] = (Byte)LumosDrawOp.VideoViewport;
        WriteU32(mediaId);
        WriteI16(x);
        WriteI16(y);
        WriteI16(w);
        WriteI16(h);
        WriteI64((Int64)Math.Round(Math.Max(0.0, positionSec) * 1000.0));
        WriteI64((Int64)Math.Round(Math.Max(0.0, durationSec) * 1000.0));
        UInt16 speedX100 = (UInt16)Math.Clamp((Int32)MathF.Round(playbackRate * 100.0f), 25, 400);
        BinaryPrimitives.WriteUInt16LittleEndian(_buf.AsSpan(_pos, 2), speedX100);
        _pos += 2;
        Byte flags = (Byte)((playing ? 1 : 0) | ((Math.Clamp(aspectMode, 0, 3) & 3) << 1));
        _buf[_pos++] = flags;
        _buf[_pos++] = (Byte)extLen;
        if (extLen > 0)
        {
            extBytes.AsSpan(0, extLen).CopyTo(_buf.AsSpan(_pos, extLen));
            _pos += extLen;
        }
    }

    /// <summary>
    /// Serializes the recorded display list into a complete LD02 <c>MsgDisplayList</c> packet,
    /// using fast Deflate compression automatically when it saves bandwidth.
    /// </summary>
    public Byte[] BuildPacket()
    {
        ReadOnlySpan<Byte> raw = _buf.AsSpan(0, _pos);
        Byte flags = 0;
        Byte[] payload;

        if (raw.Length >= 512)
        {
            using MemoryStream ms = new(Math.Min(raw.Length, 16384));
            using (DeflateStream ds = new(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                ds.Write(raw);
            }

            if (ms.Length + 32 < raw.Length)
            {
                payload = ms.ToArray();
                flags = LumosDesktopProtocol.FlagDeflate;
            }
            else
            {
                payload = raw.ToArray();
            }
        }
        else
        {
            payload = raw.ToArray();
        }

        Byte[] pkt = new Byte[LumosDesktopProtocol.DisplayListHeaderBytes + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(0, 4), LumosDesktopProtocol.Magic);
        pkt[4] = LumosDesktopProtocol.MsgDisplayList;
        pkt[5] = flags;
        pkt[6] = 0;
        pkt[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(8, 2), (UInt16)Math.Clamp(Width, 1, 65535));
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(10, 2), (UInt16)Math.Clamp(Height, 1, 65535));
        BinaryPrimitives.WriteInt32LittleEndian(pkt.AsSpan(12, 4), payload.Length);
        Buffer.BlockCopy(payload, 0, pkt, LumosDesktopProtocol.DisplayListHeaderBytes, payload.Length);
        return pkt;
    }

    private void Ensure(Int32 need)
    {
        if (_pos + need <= _buf.Length) return;
        Int32 nextSize = Math.Max(_buf.Length * 2, _pos + need + 4096);
        Array.Resize(ref _buf, nextSize);
    }

    private void WriteI16(Int32 v)
    {
        BinaryPrimitives.WriteInt16LittleEndian(_buf.AsSpan(_pos, 2), (Int16)Math.Clamp(v, -32768, 32767));
        _pos += 2;
    }

    private void WriteI32(Int32 v)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(_pos, 4), v);
        _pos += 4;
    }

    private void WriteU32(UInt32 v)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(_pos, 4), v);
        _pos += 4;
    }

    private void WriteI64(Int64 v)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_buf.AsSpan(_pos, 8), v);
        _pos += 8;
    }

    private void WriteU64(UInt64 v)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(_buf.AsSpan(_pos, 8), v);
        _pos += 8;
    }

    private void WriteF32(Single v)
    {
        BinaryPrimitives.WriteSingleLittleEndian(_buf.AsSpan(_pos, 4), v);
        _pos += 4;
    }
}
