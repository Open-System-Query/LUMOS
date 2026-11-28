using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace LUMOS.Sdk;

public enum DisplayOrientation
{
    Portrait0 = 0,
    LandscapeLeft90 = 1,
    LandscapeRight270 = 2
}

public sealed class RgbaImage
{
    private static Int64 NextContentId;

    public UInt64 ContentId { get; }
    public UInt64 ContentVersion { get; set; } = 1;
    public Boolean IsVolatileStream { get; set; }
    public Boolean HasAlpha { get; set; }
    public UInt32[] Pixels { get; }
    public Int32 Width { get; }
    public Int32 Height { get; }

    public RgbaImage(Int32 width, Int32 height, UInt32[] pixels)
    {
        ContentId = (UInt64)Interlocked.Increment(ref NextContentId);
        Width = width;
        Height = height;
        Pixels = pixels;
    }
}

/// <summary>
/// Row-span trimmed premultiplied-ARGB sprite for 60 FPS transparent UI layer compositing
/// (e.g., sliding Aura Home pages over a stationary wallpaper and curved wave dock).
/// </summary>
public sealed class PremulSprite
{
    public UInt32[] Pixels { get; }
    public Int32[] RowMinX { get; }
    public Int32[] RowMaxX { get; }
    public Int32 Width { get; }
    public Int32 Height { get; }

    public PremulSprite(Int32 width, Int32 height, UInt32[] pixels, Int32[] rowMinX, Int32[] rowMaxX)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        RowMinX = rowMinX;
        RowMaxX = rowMaxX;
    }
}

/// <summary>
/// Pure .NET 11 NativeAOT direct-framebuffer canvas with cached RAM ARGB8888 backbuffer,
/// zero-page-fault pwrite() flush on simpledrmdrmfb (and WC mmap copy on simplefb),
/// 2D translation + clip-rect stack for live 60 FPS interactive plane dragging,
/// FreeType2 + FontAwesome 7 Pro glyph cache, and pure managed .NET PNG decoder.
/// </summary>
public sealed unsafe class FramebufferCanvas : IDisposable
{
    private const Int32 GlyphCacheCapacity = 4096;
    private const Int32 GlyphCacheMask = GlyphCacheCapacity - 1;

    private struct CachedGlyph
    {
        public Int32 Codepoint;
        public UInt16 PxSize;
        public Byte Style;
        public Boolean Used;
        public Int16 Left;
        public Int16 Top;
        public Int16 Advance;
        public UInt16 Bw;
        public UInt16 Bh;
        public Byte[]? Alpha;
    }

    private Int32 _fbFd = -1;
    private Byte* _fbMap;
    private UIntPtr _fbSize;
    private Boolean _usePwriteFlush;
    private Byte* _pp0Map;
    private UInt32[] _bb = [];
    private UInt32[] _rotBb = [];
    private UInt32[] _prevBb = [];
    private Boolean _presentCacheValid;
    private Int32 _strideBytes;
    private Int32 _bpp;
    private Int32 _redOff;
    private Int32 _greenOff;
    private Int32 _blueOff;

    private IntPtr _ftLib;
    private readonly IntPtr[] _faces = new IntPtr[8];
    private readonly CachedGlyph[] _glyphs = new CachedGlyph[GlyphCacheCapacity];

    // 2D offset + clip bounds for live interactive plane transitions & scrolling lists
    private Int32 _offX;
    private Int32 _offY;
    private Int32 _clipX0;
    private Int32 _clipY0;
    private Int32 _clipX1;
    private Int32 _clipY1;

    // Optional LD02 remote vector display-list recorder (skips CPU rasterization when RecordOnly!)
    private LumosDisplayListWriter? _vecWriter;
    private Boolean _vecRecordOnly;
    private Boolean _vecRemoteVideo;
    private Int32 _vecBaseX;
    private Int32 _vecBaseY;

    private ILumosRenderBackend _renderBackend = new LumosSoftwareRenderBackend(1, 1);
    private Boolean _ownsRenderBackend = true;
    private String _renderBackendDiagnostic = "Software";

    public ILumosRenderBackend RenderBackend => _renderBackend;
    public String RenderBackendDiagnostic => _renderBackendDiagnostic;
    public Boolean IsVectorRecording => _vecWriter is not null;
    public Boolean IsVectorRecordOnly => _vecWriter is not null && _vecRecordOnly;
    public Boolean SupportsRemoteVideo => _vecWriter is not null && _vecRemoteVideo;
    public LumosDisplayListWriter? ActiveVectorWriter => _vecWriter;
    public Int32 PhysicalWidth { get; private set; }
    public Int32 PhysicalHeight { get; private set; }
    public DisplayOrientation Orientation { get; private set; } = DisplayOrientation.Portrait0;
    public Boolean SuppressSoftKeyboard { get; set; }
    public Boolean IsLandscape => Orientation != DisplayOrientation.Portrait0;
    public Int32 Width { get; private set; }
    public Int32 Height { get; private set; }
    public Int32 BitsPerPixel => _bpp;
    public Single Scale { get; private set; } = 1.0f;
    public Single TextScale { get; set; } = 1.0f;
    public Int32 TransformX => _offX;
    public Int32 TransformY => _offY;

    public Boolean Open(String devicePath = "/dev/fb0")
    {
        _fbFd = NativeLinuxInterop.Open(devicePath, NativeLinuxInterop.O_RDWR);
        if (_fbFd < 0)
        {
            return false;
        }

        NativeLinuxInterop.FbVarScreeninfo vinfo = default;
        NativeLinuxInterop.FbFixScreeninfo finfo = default;
        if (NativeLinuxInterop.Ioctl(_fbFd, NativeLinuxInterop.FBIOGET_VSCREENINFO, &vinfo) < 0 ||
            NativeLinuxInterop.Ioctl(_fbFd, NativeLinuxInterop.FBIOGET_FSCREENINFO, &finfo) < 0)
        {
            NativeLinuxInterop.Close(_fbFd);
            _fbFd = -1;
            return false;
        }

        PhysicalWidth = (Int32)vinfo.Xres;
        PhysicalHeight = (Int32)vinfo.Yres;
        Orientation = DisplayOrientation.Portrait0;
        Width = PhysicalWidth;
        Height = PhysicalHeight;
        _bpp = (Int32)vinfo.BitsPerPixel;
        _strideBytes = (Int32)finfo.LineLength;
        _redOff = (Int32)vinfo.Red.Offset;
        _greenOff = (Int32)vinfo.Green.Offset;
        _blueOff = (Int32)vinfo.Blue.Offset;
        _fbSize = (UIntPtr)finfo.SmemLen;
        Scale = Math.Max(0.85f, Math.Min(PhysicalWidth, PhysicalHeight) / 412.0f);
        ResetTransformAndClip();

        // Detect simpledrmdrmfb (DRM fbdev shadow buffer with fb_deferred_io):
        // pwrite() calls drm_fbdev_shmem_fb_write -> synchronous blit with ZERO page-fault lag!
        _usePwriteFlush = false;
        try
        {
            if (File.Exists("/sys/class/graphics/fb0/name"))
            {
                String fbName = File.ReadAllText("/sys/class/graphics/fb0/name").Trim();
                if (fbName.Contains("drm", StringComparison.OrdinalIgnoreCase) &&
                    _bpp == 32 && _redOff == 16 && _greenOff == 8 && _blueOff == 0 &&
                    _strideBytes == Width * 4)
                {
                    _usePwriteFlush = true;
                }
            }
        }
        catch
        {
            // Fall back to mmap.
        }

        if (!_usePwriteFlush)
        {
            void* mapped = NativeLinuxInterop.Mmap(
                null,
                _fbSize,
                NativeLinuxInterop.PROT_READ | NativeLinuxInterop.PROT_WRITE,
                NativeLinuxInterop.MAP_SHARED,
                _fbFd,
                IntPtr.Zero);
            if (mapped == (void*)-1 || mapped == null)
            {
                NativeLinuxInterop.Close(_fbFd);
                _fbFd = -1;
                return false;
            }

            _fbMap = (Byte*)mapped;
        }

        _bb = new UInt32[Width * Height];
        _prevBb = new UInt32[Width * Height];
        _presentCacheValid = false;
        InitializeRenderBackend(allowHardwareGpu: true);
        TryInitMdp5Vsync();
        InitFonts();
        return true;
    }

    private void InitializeRenderBackend(Boolean allowHardwareGpu)
    {
        if (_ownsRenderBackend)
        {
            _renderBackend.Dispose();
        }

        if (allowHardwareGpu)
        {
            _renderBackend = LumosRenderBackendFactory.CreateDefault(Width, Height, out _renderBackendDiagnostic);
        }
        else
        {
            _renderBackend = LumosRenderBackendFactory.CreateSoftware(Width, Height);
            _renderBackendDiagnostic = "Offscreen software backend";
        }

        _ownsRenderBackend = true;
        if (allowHardwareGpu && OperatingSystem.IsLinux())
        {
            try
            {
                LumosRenderBackendInfo bi = _renderBackend.Info;
                File.WriteAllText(
                    "/tmp/lumos-render.log",
                    $"backend={bi.BackendName} hw={bi.IsHardwareAccelerated} kms={bi.HasDirectScanout} gpu_comp={bi.UsesGpuCompositor} readback_ms={bi.MeasuredReadbackMs:F1} api={bi.ApiVersion} renderer={bi.RendererName} vendor={bi.VendorName} driver={bi.DriverName} node={bi.DeviceNode} maxTex={bi.MaxTextureSize} diag={_renderBackendDiagnostic}\n");
            }
            catch { }
        }
    }

    public void SetRenderBackend(ILumosRenderBackend backend, Boolean takeOwnership = false)
    {
        if (_ownsRenderBackend && !ReferenceEquals(_renderBackend, backend))
        {
            _renderBackend.Dispose();
        }

        _renderBackend = backend;
        _ownsRenderBackend = takeOwnership;
        _renderBackendDiagnostic = backend.Info.DisplaySummary;
        if (Width > 0 && Height > 0)
        {
            _renderBackend.Resize(Width, Height);
        }
    }

    /// <summary>
    /// Maps a read-only display scanline counter page when exposed by the display controller
    /// for tear-free VSYNC-aligned full-frame presents. Silently no-ops on all other hardware.
    /// </summary>
    private void TryInitMdp5Vsync()
    {
        if (!OperatingSystem.IsLinux() || _pp0Map != null) return;
        Int32 mfd = -1;
        try
        {
            mfd = NativeLinuxInterop.Open("/dev/mem", NativeLinuxInterop.O_RDONLY);
            if (mfd < 0) return;

            void* mdp = NativeLinuxInterop.Mmap64(null, (UIntPtr)4096, NativeLinuxInterop.PROT_READ, NativeLinuxInterop.MAP_SHARED, mfd, 0x00000000FD900000L);
            if (mdp == (void*)-1 || mdp == null) return;
            UInt32 hwVer = Volatile.Read(ref *(UInt32*)mdp);
            _ = NativeLinuxInterop.Munmap(mdp, (UIntPtr)4096);
            if (hwVer != 0x10020000U) return;

            void* pp0 = NativeLinuxInterop.Mmap64(null, (UIntPtr)4096, NativeLinuxInterop.PROT_READ, NativeLinuxInterop.MAP_SHARED, mfd, 0x00000000FD912000L);
            if (pp0 != (void*)-1 && pp0 != null)
            {
                _pp0Map = (Byte*)pp0;
            }
        }
        catch { }
        finally
        {
            if (mfd >= 0) _ = NativeLinuxInterop.Close(mfd);
        }
    }

    /// <summary>
    /// True when direct display controller scanout synchronization is active.
    /// </summary>
    public Boolean HasHardwareVsync => _pp0Map != null;

    /// <summary>
    /// Waits up to 14 ms for the display controller scanline counter to enter the tear-free
    /// vblank window so sequential writes race ahead of scanout without horizontal tearing.
    /// </summary>
    public void WaitForVsyncSafeWindow()
    {
        if (_pp0Map == null || PhysicalHeight <= 240) return;
        UInt32 ar = Volatile.Read(ref *(UInt32*)(_pp0Map + 0xD30));
        if ((ar & 0x80000000U) == 0U) return;

        Int32 safeBot = PhysicalHeight - 180;
        Int64 startTicks = Stopwatch.GetTimestamp();
        Int64 maxTicks = (Stopwatch.Frequency * 14L) / 1000L;
        while (true)
        {
            Int32 line = (Int32)(Volatile.Read(ref *(UInt32*)(_pp0Map + 0xD14)) & 0xFFFFU);
            if (line >= safeBot || line < 70)
            {
                return;
            }

            if (Stopwatch.GetTimestamp() - startTicks >= maxTicks)
            {
                return;
            }

            if (safeBot - line > 420)
            {
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(80);
            }
        }
    }

    /// <summary>
    /// Configures this canvas as a lightweight offscreen sub-viewport sharing the parent's
    /// loaded FreeType font faces (used for 60 FPS vertical split-screen multitasking).
    /// </summary>
    public void ConfigureSubViewport(FramebufferCanvas parent, Int32 width, Int32 height)
    {
        Int32 w = Math.Max(160, width);
        Int32 h = Math.Max(120, height);
        Boolean resized = Width != w || Height != h || _bb.Length != w * h;
        PhysicalWidth = w;
        PhysicalHeight = h;
        Orientation = DisplayOrientation.Portrait0;
        Width = w;
        Height = h;
        _bpp = 32;
        _strideBytes = w * 4;
        _redOff = 16;
        _greenOff = 8;
        _blueOff = 0;
        Scale = parent.Scale;
        TextScale = parent.TextScale;
        _ftLib = parent._ftLib;
        for (Int32 i = 0; i < _faces.Length; i++)
        {
            _faces[i] = parent._faces[i];
        }

        if (resized)
        {
            _bb = new UInt32[w * h];
        }

        ResetTransformAndClip();
    }

    public void BlitCanvasOpaque(FramebufferCanvas src, Int32 dx, Int32 dy)
    {
        if (_vecRecordOnly && _vecWriter is not null)
        {
            return;
        }

        if (src._bb.Length == 0 || src.Width <= 0 || src.Height <= 0)
        {
            return;
        }

        Int32 dstX = dx + _offX;
        Int32 dstY = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, dstX);
        Int32 y0 = Math.Max(_clipY0, dstY);
        Int32 x1 = Math.Min(_clipX1, dstX + src.Width);
        Int32 y1 = Math.Min(_clipY1, dstY + src.Height);
        Int32 copyW = x1 - x0;
        if (copyW <= 0 || y1 <= y0)
        {
            return;
        }

        Int32 sx0 = x0 - dstX;
        for (Int32 y = y0; y < y1; y++)
        {
            Int32 sy = y - dstY;
            Array.Copy(src._bb, (sy * src.Width) + sx0, _bb, (y * Width) + x0, copyW);
        }
    }

    public void InvalidatePresentCache()
    {
        _presentCacheValid = false;
    }

    /// <summary>
    /// Uploads the current rendered backbuffer into a persistent backend-managed layer
    /// (GPU texture when hardware-accelerated, RAM buffer on the software backend).
    /// </summary>
    public ILumosRenderLayer CaptureBackbufferLayer(ref ILumosRenderLayer? layer)
    {
        if (layer is null || layer.IsHardwareTexture != _renderBackend.Info.UsesGpuCompositor)
        {
            layer?.Dispose();
            layer = _renderBackend.CreateLayer(Width, Height);
        }

        layer.UploadPixels(_bb, Width, Height);
        return layer;
    }

    /// <summary>
    /// Uploads a rectangular sub-region of the current backbuffer into a persistent backend-managed sprite layer.
    /// </summary>
    public ILumosRenderLayer CaptureSubRectLayer(Int32 sx, Int32 sy, Int32 sw, Int32 sh, ref ILumosRenderLayer? layer)
    {
        if (layer is null || layer.IsHardwareTexture != _renderBackend.Info.UsesGpuCompositor)
        {
            layer?.Dispose();
            layer = _renderBackend.CreateLayer(Math.Max(1, sw), Math.Max(1, sh));
        }

        layer.UploadSubRect(_bb, Width, Height, sx, sy, sw, sh);
        return layer;
    }

    /// <summary>
    /// Uploads an <see cref="RgbaImage"/> into a persistent backend-managed layer for hardware-accelerated scaling and blitting.
    /// </summary>
    public ILumosRenderLayer UploadImageLayer(RgbaImage img, ref ILumosRenderLayer? layer)
    {
        if (layer is null || layer.IsHardwareTexture != _renderBackend.Info.UsesGpuCompositor)
        {
            layer?.Dispose();
            layer = _renderBackend.CreateLayer(Math.Max(1, img.Width), Math.Max(1, img.Height));
        }

        layer.UploadPixels(img.Pixels, img.Width, img.Height);
        return layer;
    }

    /// <summary>Begins a backend-composited frame (OpenGL ES GPU or zero-copy direct target).</summary>
    public void BeginCompositorFrame(Boolean clear = false, UInt32 clearColorArgb = 0xFF000000U)
    {
        if (_renderBackend.SurfaceWidth != Width || _renderBackend.SurfaceHeight != Height)
        {
            _renderBackend.Resize(Width, Height);
        }

        _renderBackend.BindDirectTarget(_bb, Width, Height);
        _renderBackend.BeginFrame(clear, clearColorArgb);
    }

    /// <summary>Resolves the active composited frame into the canvas backbuffer.</summary>
    public void EndCompositorFrame(Int32 dirtyX = 0, Int32 dirtyY = 0, Int32 dirtyW = -1, Int32 dirtyH = -1)
    {
        _renderBackend.EndFrameToBuffer(_bb, Width, Height, dirtyX, dirtyY, dirtyW, dirtyH);
    }

    /// <summary>
    /// Resolves the active composited frame into the backbuffer and presents it to the display,
    /// using partial dirty-band transfer when only a sub-region changed.
    /// </summary>
    public void EndCompositorFrameAndPresent(Boolean fast = true, Int32 dirtyX = 0, Int32 dirtyY = 0, Int32 dirtyW = -1, Int32 dirtyH = -1)
    {
        _renderBackend.EndFrameToBuffer(_bb, Width, Height, dirtyX, dirtyY, dirtyW, dirtyH);
        if (dirtyY > 0 || (dirtyH >= 0 && dirtyH < Height))
        {
            PresentBandFast(dirtyY, dirtyH < 0 ? (Height - dirtyY) : dirtyH);
        }
        else if (fast)
        {
            PresentFast();
        }
        else
        {
            Present();
        }
    }

    /// <summary>
    /// Snapshots the current backbuffer into a reusable layer buffer for 60 FPS hardware-style
    /// zero-rerender compositing during shade pull-downs, lock-curtain drags, and page transitions.
    /// </summary>
    public void CopyBackbufferTo(ref UInt32[] layer)
    {
        Int32 len = _bb.Length;
        if (len == 0) return;
        if (layer.Length != len)
        {
            layer = new UInt32[len];
        }

        fixed (UInt32* src = _bb)
        fixed (UInt32* dst = layer)
        {
            Int64 bytes = (Int64)len * 4L;
            Buffer.MemoryCopy(src, dst, bytes, bytes);
        }
    }

    /// <summary>
    /// Restores the backbuffer from a previously captured full-frame layer buffer via memcpy.
    /// </summary>
    public void RestoreBackbufferFrom(UInt32[] layer)
    {
        Int32 len = _bb.Length;
        if (len == 0 || layer.Length < len) return;
        fixed (UInt32* src = layer)
        fixed (UInt32* dst = _bb)
        {
            Int64 bytes = (Int64)len * 4L;
            Buffer.MemoryCopy(src, dst, bytes, bytes);
        }
    }

    /// <summary>
    /// Copies a contiguous vertical slice of rows from a cached layer into the backbuffer via NEON memcpy.
    /// </summary>
    public void CopyRowsFromLayer(UInt32[] layer, Int32 srcStartY, Int32 dstStartY, Int32 rowCount)
    {
        if (rowCount <= 0 || Width <= 0 || Height <= 0 || layer.Length < Width * Height) return;
        Int32 s0 = Math.Clamp(srcStartY, 0, Height);
        Int32 d0 = Math.Clamp(dstStartY, 0, Height);
        Int32 rows = Math.Min(rowCount, Math.Min(Height - s0, Height - d0));
        if (rows <= 0) return;

        Int64 bytes = (Int64)rows * Width * 4L;
        fixed (UInt32* src = layer)
        fixed (UInt32* dst = _bb)
        {
            Buffer.MemoryCopy(src + ((Int64)s0 * Width), dst + ((Int64)d0 * Width), bytes, bytes);
        }
    }

    /// <summary>
    /// Copies an opaque rectangular region from the current backbuffer into a reusable sprite buffer
    /// (used for 60 FPS cached tile dragging without re-rendering tile contents on each finger move).
    /// </summary>
    public void CopySubRectTo(Int32 sx, Int32 sy, Int32 sw, Int32 sh, ref UInt32[] dst)
    {
        if (sw <= 0 || sh <= 0 || Width <= 0 || Height <= 0) return;
        Int32 x0 = Math.Clamp(sx, 0, Width);
        Int32 y0 = Math.Clamp(sy, 0, Height);
        Int32 cw = Math.Min(sw, Width - x0);
        Int32 ch = Math.Min(sh, Height - y0);
        if (cw <= 0 || ch <= 0) return;

        Int32 need = cw * ch;
        if (dst.Length < need)
        {
            dst = new UInt32[need];
        }

        Int64 rowBytes = (Int64)cw * 4L;
        fixed (UInt32* srcPtr = _bb)
        fixed (UInt32* dstPtr = dst)
        {
            for (Int32 r = 0; r < ch; r++)
            {
                Buffer.MemoryCopy(
                    srcPtr + (((Int64)(y0 + r) * Width) + x0),
                    dstPtr + ((Int64)r * cw),
                    rowBytes,
                    rowBytes);
            }
        }
    }

    /// <summary>
    /// Fast clipped opaque blit of a cached sprite buffer directly into the backbuffer via row memcpy.
    /// </summary>
    public void BlitSubRectOpaque(UInt32[] sprite, Int32 sw, Int32 sh, Int32 dx, Int32 dy)
    {
        if (sw <= 0 || sh <= 0 || sprite.Length < sw * sh || Width <= 0 || Height <= 0) return;
        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + sw);
        Int32 y1 = Math.Min(_clipY1, tdy + sh);
        if (x0 >= x1 || y0 >= y1) return;

        Int32 copyW = x1 - x0;
        Int32 srcOffX = x0 - tdx;
        Int64 rowBytes = (Int64)copyW * 4L;
        fixed (UInt32* srcPtr = sprite)
        fixed (UInt32* dstPtr = _bb)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 sy = yy - tdy;
                Buffer.MemoryCopy(
                    srcPtr + (((Int64)sy * sw) + srcOffX),
                    dstPtr + (((Int64)yy * Width) + x0),
                    rowBytes,
                    rowBytes);
            }
        }
    }

    /// <summary>
    /// 60 FPS vertical 2-layer compositor: copies [0..splitY) from topLayer and [splitY..maxY) from
    /// bottomLayer (applying an optional fast packed-channel dim scrim ONLY to the visible uncovered
    /// bottom region so zero CPU cycles are wasted blending pixels hidden underneath the sliding sheet).
    /// </summary>
    public void CompositeVerticalSplit(
        UInt32[] topLayer, Int32 topSrcStartY,
        Int32 splitY,
        UInt32[] bottomLayer, Int32 bottomSrcStartY,
        Int32 maxY,
        Byte bottomDimAlpha = 0)
    {
        Int32 w = Width;
        Int32 h = Height;
        if (w <= 0 || h <= 0 || topLayer.Length < w * h || bottomLayer.Length < w * h) return;

        Int32 clampedMaxY = Math.Clamp(maxY, 0, h);
        Int32 split = Math.Clamp(splitY, 0, clampedMaxY);

        fixed (UInt32* topPtr = topLayer)
        fixed (UInt32* botPtr = bottomLayer)
        fixed (UInt32* dstPtr = _bb)
        {
            if (split > 0)
            {
                Int32 ts = Math.Clamp(topSrcStartY, 0, Math.Max(0, h - split));
                Int64 topBytes = (Int64)split * w * 4L;
                Buffer.MemoryCopy(topPtr + ((Int64)ts * w), dstPtr, topBytes, topBytes);
            }

            Int32 botRows = clampedMaxY - split;
            if (botRows > 0)
            {
                Int32 bs = Math.Clamp(bottomSrcStartY, 0, Math.Max(0, h - botRows));
                UInt32* src = botPtr + ((Int64)bs * w);
                UInt32* dst = dstPtr + ((Int64)split * w);
                Int32 pxCount = botRows * w;

                if (bottomDimAlpha == 0)
                {
                    Int64 botBytes = (Int64)pxCount * 4L;
                    Buffer.MemoryCopy(src, dst, botBytes, botBytes);
                }
                else
                {
                    // Ultra-fast 4-pixel unrolled packed RB+G darken toward (8,10,16)
                    UInt32 a = bottomDimAlpha;
                    UInt32 ia = 256U - a;
                    UInt32 addRb = ((8U * a) << 16) | (16U * a);
                    UInt32 addG = (10U * a) << 8;
                    Int32 i = 0;
                    Int32 n4 = pxCount & ~3;
                    for (; i < n4; i += 4)
                    {
                        UInt32 c0 = src[i];
                        UInt32 rb0 = ((((c0 & 0x00FF00FFU) * ia) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g0 = ((((c0 & 0x0000FF00U) * ia) + addG) >> 8) & 0x0000FF00U;
                        dst[i] = 0xFF000000U | rb0 | g0;

                        UInt32 c1 = src[i + 1];
                        UInt32 rb1 = ((((c1 & 0x00FF00FFU) * ia) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g1 = ((((c1 & 0x0000FF00U) * ia) + addG) >> 8) & 0x0000FF00U;
                        dst[i + 1] = 0xFF000000U | rb1 | g1;

                        UInt32 c2 = src[i + 2];
                        UInt32 rb2 = ((((c2 & 0x00FF00FFU) * ia) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g2 = ((((c2 & 0x0000FF00U) * ia) + addG) >> 8) & 0x0000FF00U;
                        dst[i + 2] = 0xFF000000U | rb2 | g2;

                        UInt32 c3 = src[i + 3];
                        UInt32 rb3 = ((((c3 & 0x00FF00FFU) * ia) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g3 = ((((c3 & 0x0000FF00U) * ia) + addG) >> 8) & 0x0000FF00U;
                        dst[i + 3] = 0xFF000000U | rb3 | g3;
                    }

                    for (; i < pxCount; i++)
                    {
                        UInt32 c = src[i];
                        UInt32 rb = ((((c & 0x00FF00FFU) * ia) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g = ((((c & 0x0000FF00U) * ia) + addG) >> 8) & 0x0000FF00U;
                        dst[i] = 0xFF000000U | rb | g;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 60 FPS horizontal 2-layer compositor for sliding plane transitions (Today <-> AllApps / OpenApps).
    /// </summary>
    public void CompositeHorizontalSplit(
        UInt32[] leftLayer, Int32 leftSrcX,
        Int32 splitX,
        UInt32[] rightLayer, Int32 rightSrcX,
        Int32 maxY)
    {
        Int32 w = Width;
        Int32 h = Height;
        if (w <= 0 || h <= 0 || leftLayer.Length < w * h || rightLayer.Length < w * h) return;

        Int32 rows = Math.Clamp(maxY, 0, h);
        Int32 split = Math.Clamp(splitX, 0, w);
        Int32 rightW = w - split;
        Int32 lx = Math.Clamp(leftSrcX, 0, Math.Max(0, w - split));
        Int32 rx = Math.Clamp(rightSrcX, 0, Math.Max(0, w - rightW));
        Int64 leftBytes = (Int64)split * 4L;
        Int64 rightBytes = (Int64)rightW * 4L;

        fixed (UInt32* lPtr = leftLayer)
        fixed (UInt32* rPtr = rightLayer)
        fixed (UInt32* dstPtr = _bb)
        {
            for (Int32 y = 0; y < rows; y++)
            {
                Int64 rowOff = (Int64)y * w;
                if (split > 0)
                {
                    Buffer.MemoryCopy(lPtr + rowOff + lx, dstPtr + rowOff, leftBytes, leftBytes);
                }

                if (rightW > 0)
                {
                    Buffer.MemoryCopy(rPtr + rowOff + rx, dstPtr + rowOff + split, rightBytes, rightBytes);
                }
            }
        }
    }

    public ReadOnlySpan<UInt32> BackbufferSpan => _bb;

    public Boolean OpenOffscreen(Int32 width, Int32 height)
    {
        PhysicalWidth = Math.Clamp(width, 240, 3840);
        PhysicalHeight = Math.Clamp(height, 240, 2160);
        Orientation = DisplayOrientation.Portrait0;
        Width = PhysicalWidth;
        Height = PhysicalHeight;
        _bpp = 32;
        _strideBytes = PhysicalWidth * 4;
        _redOff = 16;
        _greenOff = 8;
        _blueOff = 0;
        Scale = Math.Max(0.85f, Math.Min(PhysicalWidth, PhysicalHeight) / 412.0f);
        ResetTransformAndClip();
        _bb = new UInt32[Width * Height];
        _prevBb = new UInt32[Width * Height];
        _presentCacheValid = false;
        InitializeRenderBackend(allowHardwareGpu: false);
        InitFonts();
        return true;
    }

    /// <summary>
    /// Configures an offscreen desktop canvas at arbitrary widescreen resolution and desktop UI scale
    /// (typically 1.0x at 720p..1080p), optionally sharing FreeType font handles from an existing canvas.
    /// </summary>
    public void BeginVectorRecording(
        LumosDisplayListWriter writer,
        Boolean recordOnly,
        Boolean supportsRemoteVideo = false,
        Int32 baseOffsetX = 0,
        Int32 baseOffsetY = 0)
    {
        _vecWriter = writer;
        _vecRecordOnly = recordOnly;
        _vecRemoteVideo = supportsRemoteVideo;
        _vecBaseX = baseOffsetX;
        _vecBaseY = baseOffsetY;
        if (baseOffsetX != 0 || baseOffsetY != 0)
        {
            writer.WriteSetClip(baseOffsetX, baseOffsetY, baseOffsetX + Width, baseOffsetY + Height);
        }
    }

    public void EndVectorRecording()
    {
        if (_vecWriter is not null && (_vecBaseX != 0 || _vecBaseY != 0))
        {
            _vecWriter.WriteResetClip();
        }

        _vecWriter = null;
        _vecRecordOnly = false;
        _vecRemoteVideo = false;
        _vecBaseX = 0;
        _vecBaseY = 0;
    }

    public void EmitAuraPrismWallpaper(Int32 x, Int32 y, Int32 w, Int32 h, Byte dimAlpha, Boolean isDark)
    {
        _vecWriter?.WriteAuraPrismWallpaper(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, dimAlpha, isDark);
    }

    public void EmitAuraWaveDock(Int32 x, Int32 y, Int32 w, Int32 h, Int32 topOffset, Int32 rimH, Int32 valleyHalfMilli, Boolean isDark)
    {
        _vecWriter?.WriteAuraWaveDock(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, topOffset, rimH, valleyHalfMilli, isDark);
    }

    public void EmitImageTintedScaled(RgbaImage img, Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH, UInt32 tintRgb)
    {
        _vecWriter?.WriteDrawImage(img, dstX + _offX + _vecBaseX, dstY + _offY + _vecBaseY, dstW, dstH, LumosImageBlitMode.AlphaTinted, tintRgb);
    }

    /// <summary>
    /// Emits a hardware-accelerated remote video playback viewport when streaming to an LD02
    /// companion supporting compressed media passthrough. Returns false on local device displays.
    /// </summary>
    public Boolean TryDrawRemoteVideoViewport(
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
        if (_vecWriter is null || !_vecRemoteVideo || w <= 0 || h <= 0 || String.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        _vecWriter.WriteVideoViewport(
            filePath,
            x + _offX + _vecBaseX,
            y + _offY + _vecBaseY,
            w,
            h,
            positionSec,
            durationSec,
            playing,
            playbackRate,
            aspectMode);
        return true;
    }

    public Boolean OpenDesktopOffscreen(Int32 width, Int32 height, Single scale = 1.0f, FramebufferCanvas? shareFontsFrom = null, Boolean skipBackbufferAlloc = false)
    {
        Int32 w = Math.Clamp(width, 640, 3840);
        Int32 h = Math.Clamp(height, 360, 2160);
        Single clampedScale = Math.Clamp(scale, 0.75f, 2.5f);
        Boolean resized = Width != w || Height != h || (!skipBackbufferAlloc && _bb.Length != w * h);

        PhysicalWidth = w;
        PhysicalHeight = h;
        Orientation = DisplayOrientation.Portrait0;
        Width = w;
        Height = h;
        _bpp = 32;
        _strideBytes = w * 4;
        _redOff = 16;
        _greenOff = 8;
        _blueOff = 0;
        Scale = clampedScale;
        TextScale = shareFontsFrom?.TextScale ?? 1.0f;

        if (shareFontsFrom is not null && shareFontsFrom._ftLib != IntPtr.Zero)
        {
            _ftLib = shareFontsFrom._ftLib;
            for (Int32 i = 0; i < _faces.Length; i++)
            {
                _faces[i] = shareFontsFrom._faces[i];
            }
        }
        else if (_ftLib == IntPtr.Zero)
        {
            InitFonts();
        }

        if (resized && !skipBackbufferAlloc)
        {
            _bb = new UInt32[w * h];
            _prevBb = [];
        }

        _presentCacheValid = false;
        ResetTransformAndClip();
        return true;
    }

    /// <summary>
    /// Switches logical canvas orientation (Portrait0, LandscapeLeft90, LandscapeRight270).
    /// Keeps Scale invariant so typography, icons, and tiles retain exact physical size.
    /// </summary>
    public Boolean SetOrientation(DisplayOrientation orientation)
    {
        if (Orientation == orientation || PhysicalWidth <= 0 || PhysicalHeight <= 0)
        {
            return false;
        }

        Orientation = orientation;
        Width = IsLandscape ? PhysicalHeight : PhysicalWidth;
        Height = IsLandscape ? PhysicalWidth : PhysicalHeight;
        if (_bb.Length != Width * Height)
        {
            _bb = new UInt32[Width * Height];
        }

        _renderBackend.Resize(Width, Height);
        _presentCacheValid = false;
        ResetTransformAndClip();
        return true;
    }

    public (Int32 LogicalX, Int32 LogicalY) MapPhysicalToLogical(Int32 px, Int32 py)
    {
        return Orientation switch
        {
            DisplayOrientation.LandscapeLeft90 => (Math.Clamp(py, 0, Width - 1), Math.Clamp(PhysicalWidth - 1 - px, 0, Height - 1)),
            DisplayOrientation.LandscapeRight270 => (Math.Clamp(PhysicalHeight - 1 - py, 0, Width - 1), Math.Clamp(px, 0, Height - 1)),
            _ => (Math.Clamp(px, 0, Width - 1), Math.Clamp(py, 0, Height - 1))
        };
    }

    public Boolean SaveBackbufferPng(String path)
    {
        if (_bb.Length != Width * Height || Width <= 0 || Height <= 0)
        {
            return false;
        }

        return SavePng(path, new RgbaImage(Width, Height, _bb));
    }

    public Int32 Sc(Single logicalPx) => (Int32)MathF.Round(logicalPx * Scale);

    public Int32 TSc(Single logicalPx) => (Int32)MathF.Round(logicalPx * Scale * TextScale);

    public void ResetTransformAndClip()
    {
        _offX = 0;
        _offY = 0;
        _clipX0 = 0;
        _clipY0 = 0;
        _clipX1 = Width;
        _clipY1 = Height;
        if (_vecWriter is not null)
        {
            if (_vecBaseX != 0 || _vecBaseY != 0)
            {
                _vecWriter.WriteSetClip(_vecBaseX, _vecBaseY, _vecBaseX + Width, _vecBaseY + Height);
            }
            else
            {
                _vecWriter.WriteResetClip();
            }
        }
    }

    public void SetTransform(Int32 dx, Int32 dy)
    {
        _offX = dx;
        _offY = dy;
    }

    public void SetClip(Int32 x0, Int32 y0, Int32 x1, Int32 y1)
    {
        _clipX0 = Math.Clamp(x0, 0, Width);
        _clipY0 = Math.Clamp(y0, 0, Height);
        _clipX1 = Math.Clamp(x1, _clipX0, Width);
        _clipY1 = Math.Clamp(y1, _clipY0, Height);
        _vecWriter?.WriteSetClip(_vecBaseX + _clipX0, _vecBaseY + _clipY0, _vecBaseX + _clipX1, _vecBaseY + _clipY1);
    }

    public void ResetClip()
    {
        _clipX0 = 0;
        _clipY0 = 0;
        _clipX1 = Width;
        _clipY1 = Height;
        if (_vecWriter is not null)
        {
            if (_vecBaseX != 0 || _vecBaseY != 0)
            {
                _vecWriter.WriteSetClip(_vecBaseX, _vecBaseY, _vecBaseX + Width, _vecBaseY + Height);
            }
            else
            {
                _vecWriter.WriteResetClip();
            }
        }
    }

    public static UInt32 Hex(UInt32 rgb24) => 0xFF000000U | (rgb24 & 0x00FFFFFFU);

    public static UInt32 Rgba(Byte r, Byte g, Byte b, Byte a) =>
        ((UInt32)a << 24) | ((UInt32)r << 16) | ((UInt32)g << 8) | b;

    private UInt32[] BuildPhysicalFrameBuffer()
    {
        if (Orientation == DisplayOrientation.Portrait0)
        {
            return _bb;
        }

        Int32 pw = PhysicalWidth;
        Int32 ph = PhysicalHeight;
        Int32 lw = Width;
        Int32 lh = Height;
        Int32 total = pw * ph;
        if (_rotBb.Length != total)
        {
            _rotBb = new UInt32[total];
        }

        // 16x16 cache-tiled 90-degree transpose for silky 60 FPS landscape rotation on ARMv7
        const Int32 Tile = 16;
        fixed (UInt32* src = _bb)
        fixed (UInt32* dst = _rotBb)
        {
            if (Orientation == DisplayOrientation.LandscapeLeft90)
            {
                // Earpiece on LEFT, Camera Shutter on TOP: px = (pw - 1) - ly, py = lx
                for (Int32 by = 0; by < lh; by += Tile)
                {
                    Int32 yEnd = Math.Min(by + Tile, lh);
                    for (Int32 bx = 0; bx < lw; bx += Tile)
                    {
                        Int32 xEnd = Math.Min(bx + Tile, lw);
                        for (Int32 ly = by; ly < yEnd; ly++)
                        {
                            UInt32* sRow = src + (ly * lw);
                            Int32 px = (pw - 1) - ly;
                            for (Int32 lx = bx; lx < xEnd; lx++)
                            {
                                dst[(lx * pw) + px] = sRow[lx];
                            }
                        }
                    }
                }
            }
            else
            {
                // Earpiece on RIGHT: px = ly, py = (ph - 1) - lx
                for (Int32 by = 0; by < lh; by += Tile)
                {
                    Int32 yEnd = Math.Min(by + Tile, lh);
                    for (Int32 bx = 0; bx < lw; bx += Tile)
                    {
                        Int32 xEnd = Math.Min(bx + Tile, lw);
                        for (Int32 ly = by; ly < yEnd; ly++)
                        {
                            UInt32* sRow = src + (ly * lw);
                            for (Int32 lx = bx; lx < xEnd; lx++)
                            {
                                dst[(((ph - 1) - lx) * pw) + ly] = sRow[lx];
                            }
                        }
                    }
                }
            }
        }

        return _rotBb;
    }

    /// <summary>
    /// Fast full-frame motion present for 60 FPS dragging &amp; animations: bypasses the 16 MB
    /// dirty-row diff scan and redundant _prevBb copy (75% less RAM bandwidth per frame),
    /// waits for tear-free VSYNC window, and blasts directly into /dev/fb0 in one WC copy.
    /// </summary>
    public void PresentFast()
    {
        if (_bb.Length == 0 || _fbFd < 0)
        {
            return;
        }

        UInt32[] physSrc = BuildPhysicalFrameBuffer();
        Int32 pw = PhysicalWidth;
        Int32 ph = PhysicalHeight;

        fixed (UInt32* srcBase = physSrc)
        {
            if (_usePwriteFlush)
            {
                UIntPtr totalBytes = (UIntPtr)((Int64)pw * ph * 4L);
                if (NativeLinuxInterop.Pwrite(_fbFd, srcBase, totalBytes, IntPtr.Zero) > 0)
                {
                    _presentCacheValid = false;
                    return;
                }
            }

            if (_fbMap == null)
            {
                Present();
                return;
            }

            if (_bpp == 32 && _redOff == 16 && _greenOff == 8 && _blueOff == 0 && _strideBytes == pw * 4)
            {
                WaitForVsyncSafeWindow();
                Int64 total = (Int64)pw * ph * 4L;
                Buffer.MemoryCopy(srcBase, _fbMap, (Int64)_fbSize, total);
                _presentCacheValid = false;
                return;
            }
        }

        Present();
    }

    /// <summary>
    /// Fast partial-band motion present: copies only [dirtyY .. dirtyY + dirtyH) in Portrait direct-mmap mode
    /// so localized dragging or menu overlays avoid rewriting unchanged screen regions.
    /// </summary>
    public void PresentBandFast(Int32 dirtyY, Int32 dirtyH)
    {
        if (_bb.Length == 0 || _fbFd < 0)
        {
            return;
        }

        if (Orientation != DisplayOrientation.Portrait0 || _usePwriteFlush || _fbMap == null ||
            _bpp != 32 || _redOff != 16 || _greenOff != 8 || _blueOff != 0 || _strideBytes != PhysicalWidth * 4)
        {
            PresentFast();
            return;
        }

        Int32 y0 = Math.Clamp(dirtyY, 0, PhysicalHeight);
        Int32 rows = Math.Min(Math.Max(0, dirtyH), PhysicalHeight - y0);
        if (rows <= 0)
        {
            return;
        }

        if (rows >= (PhysicalHeight * 3) / 4)
        {
            PresentFast();
            return;
        }

        fixed (UInt32* srcBase = _bb)
        {
            if (rows >= 180)
            {
                WaitForVsyncSafeWindow();
            }

            Int64 rowBytes = (Int64)PhysicalWidth * 4L;
            Int64 byteOff = (Int64)y0 * rowBytes;
            Int64 bandBytes = (Int64)rows * rowBytes;
            Buffer.MemoryCopy(srcBase + ((Int64)y0 * PhysicalWidth), _fbMap + byteOff, (Int64)_fbSize - byteOff, bandBytes);
            _presentCacheValid = false;
        }
    }

    public void Present()
    {
        if (_bb.Length == 0 || _fbFd < 0)
        {
            return;
        }

        UInt32[] physSrc = BuildPhysicalFrameBuffer();
        Int32 pw = PhysicalWidth;
        Int32 ph = PhysicalHeight;

        fixed (UInt32* srcBase = physSrc)
        {
            if (_usePwriteFlush)
            {
                UIntPtr totalBytes = (UIntPtr)((Int64)pw * ph * 4L);
                IntPtr written = NativeLinuxInterop.Pwrite(_fbFd, srcBase, totalBytes, IntPtr.Zero);
                if (written > 0)
                {
                    return;
                }
            }

            if (_fbMap == null)
            {
                void* mapped = NativeLinuxInterop.Mmap(
                    null,
                    _fbSize,
                    NativeLinuxInterop.PROT_READ | NativeLinuxInterop.PROT_WRITE,
                    NativeLinuxInterop.MAP_SHARED,
                    _fbFd,
                    IntPtr.Zero);
                if (mapped == (void*)-1 || mapped == null)
                {
                    return;
                }

                _fbMap = (Byte*)mapped;
            }

            if (_bpp == 32 && _redOff == 16 && _greenOff == 8 && _blueOff == 0)
            {
                Int64 rowBytes = (Int64)pw * 4L;
                if (_strideBytes == pw * 4)
                {
                    if (!_presentCacheValid || _prevBb.Length != physSrc.Length)
                    {
                        WaitForVsyncSafeWindow();
                        Int64 total = (Int64)pw * ph * 4L;
                        Buffer.MemoryCopy(srcBase, _fbMap, (Int64)_fbSize, total);
                        if (_prevBb.Length != physSrc.Length)
                        {
                            _prevBb = new UInt32[physSrc.Length];
                        }

                        Array.Copy(physSrc, _prevBb, physSrc.Length);
                        _presentCacheValid = true;
                    }
                    else
                    {
                        // Pass 1: find overall dirty bounding rows (firstDirty..lastDirty) so we can
                        // align large updates (>= 180 rows, e.g. Browser scroll / OS animations) cleanly to VSYNC!
                        Int32 firstDirty = -1;
                        Int32 lastDirty = -1;
                        for (Int32 y = 0; y < ph; y++)
                        {
                            Int32 rowOff = y * pw;
                            if (!physSrc.AsSpan(rowOff, pw).SequenceEqual(_prevBb.AsSpan(rowOff, pw)))
                            {
                                firstDirty = y;
                                break;
                            }
                        }

                        if (firstDirty < 0)
                        {
                            return;
                        }

                        for (Int32 y = ph - 1; y >= firstDirty; y--)
                        {
                            Int32 rowOff = y * pw;
                            if (!physSrc.AsSpan(rowOff, pw).SequenceEqual(_prevBb.AsSpan(rowOff, pw)))
                            {
                                lastDirty = y;
                                break;
                            }
                        }

                        Int32 dirtySpan = (lastDirty - firstDirty) + 1;
                        if (dirtySpan >= 180)
                        {
                            WaitForVsyncSafeWindow();
                        }

                        // Pass 2: if most of the screen changed, blast the contiguous dirty range in ONE WC copy!
                        if (dirtySpan >= (ph / 2))
                        {
                            Int32 pxStart = firstDirty * pw;
                            Int64 byteOff = (Int64)firstDirty * rowBytes;
                            Int64 bandBytes = (Int64)dirtySpan * rowBytes;
                            Buffer.MemoryCopy(srcBase + pxStart, _fbMap + byteOff, (Int64)_fbSize - byteOff, bandBytes);
                            Array.Copy(physSrc, pxStart, _prevBb, pxStart, dirtySpan * pw);
                        }
                        else
                        {
                            Int32 y = firstDirty;
                            while (y <= lastDirty)
                            {
                                Int32 rowOff = y * pw;
                                if (physSrc.AsSpan(rowOff, pw).SequenceEqual(_prevBb.AsSpan(rowOff, pw)))
                                {
                                    y++;
                                    continue;
                                }

                                Int32 bandStart = y;
                                y++;
                                while (y <= lastDirty)
                                {
                                    Int32 nextOff = y * pw;
                                    if (physSrc.AsSpan(nextOff, pw).SequenceEqual(_prevBb.AsSpan(nextOff, pw)))
                                    {
                                        break;
                                    }

                                    y++;
                                }

                                Int32 bandRows = y - bandStart;
                                Int32 pxStart = bandStart * pw;
                                Int64 byteOff = (Int64)bandStart * rowBytes;
                                Int64 bandBytes = (Int64)bandRows * rowBytes;
                                Buffer.MemoryCopy(srcBase + pxStart, _fbMap + byteOff, (Int64)_fbSize - byteOff, bandBytes);
                                Array.Copy(physSrc, pxStart, _prevBb, pxStart, bandRows * pw);
                            }
                        }
                    }
                }
                else
                {
                    for (Int32 y = 0; y < ph; y++)
                    {
                        Buffer.MemoryCopy(srcBase + (y * pw), _fbMap + ((Int64)y * _strideBytes), rowBytes, rowBytes);
                    }
                }
            }
            else if (_bpp == 32)
            {
                for (Int32 y = 0; y < ph; y++)
                {
                    UInt32* dst = (UInt32*)(_fbMap + ((Int64)y * _strideBytes));
                    UInt32* src = srcBase + (y * pw);
                    for (Int32 x = 0; x < pw; x++)
                    {
                        UInt32 p = src[x];
                        dst[x] = 0xFF000000U | (((p >> 16) & 0xFFU) << _redOff) | (((p >> 8) & 0xFFU) << _greenOff) | ((p & 0xFFU) << _blueOff);
                    }
                }
            }
            else if (_bpp == 16)
            {
                for (Int32 y = 0; y < ph; y++)
                {
                    UInt16* dst = (UInt16*)(_fbMap + ((Int64)y * _strideBytes));
                    UInt32* src = srcBase + (y * pw);
                    for (Int32 x = 0; x < pw; x++)
                    {
                        UInt32 p = src[x];
                        dst[x] = (UInt16)((((p >> 16) & 0xF8U) << 8) | (((p >> 8) & 0xFCU) << 3) | ((p & 0xF8U) >> 3));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Captures the live /dev/fb0 screen into a compact scaled RgbaImage thumbnail for Open apps Multitasking cards,
    /// cropping out the top status bar and bottom soft navigation bar so cards display clean app content only.
    /// </summary>
    public RgbaImage? CaptureLiveFbThumbnail(Int32 dstW, Int32 dstH, Int32 srcTopOffset = 0, Int32 srcBottomTrim = 0)
    {
        if (_fbFd < 0 || Width <= 0 || Height <= 0 || dstW <= 0 || dstH <= 0 || _bpp != 32)
        {
            return null;
        }

        Int32 y0 = Math.Clamp(srcTopOffset, 0, Math.Max(0, Height - 64));
        Int32 srcH = Math.Max(64, Height - y0 - Math.Max(0, srcBottomTrim));
        if (y0 + srcH > Height)
        {
            srcH = Height - y0;
        }

        try
        {
            UInt32[] dst = new UInt32[dstW * dstH];
            if (IsLandscape)
            {
                Int32 pw = PhysicalWidth;
                Int32 ph = PhysicalHeight;
                UInt32[] phys = new UInt32[pw * ph];
                fixed (UInt32* pPhys = phys)
                {
                    Int64 totalBytes = (Int64)pw * ph * 4L;
                    if (_strideBytes == pw * 4)
                    {
                        NativeLinuxInterop.Pread(_fbFd, pPhys, (UIntPtr)totalBytes, IntPtr.Zero);
                    }
                    else
                    {
                        for (Int32 py = 0; py < ph; py++)
                        {
                            NativeLinuxInterop.Pread(_fbFd, pPhys + (py * pw), (UIntPtr)(pw * 4), (IntPtr)((Int64)py * _strideBytes));
                        }
                    }
                }

                for (Int32 dy = 0; dy < dstH; dy++)
                {
                    Int32 ly = y0 + (Int32)(((Int64)dy * srcH) / dstH);
                    Int32 dOff = dy * dstW;
                    for (Int32 dx = 0; dx < dstW; dx++)
                    {
                        Int32 lx = (Int32)(((Int64)dx * Width) / dstW);
                        Int32 px = Orientation == DisplayOrientation.LandscapeLeft90 ? ((pw - 1) - ly) : ly;
                        Int32 py = Orientation == DisplayOrientation.LandscapeLeft90 ? lx : ((ph - 1) - lx);
                        dst[dOff + dx] = phys[(Math.Clamp(py, 0, ph - 1) * pw) + Math.Clamp(px, 0, pw - 1)] | 0xFF000000U;
                    }
                }

                return new RgbaImage(dstW, dstH, dst);
            }

            UInt32[] row0 = new UInt32[Width];
            UInt32[] row1 = new UInt32[Width];
            Int32 rowBytes = Width * 4;
            fixed (UInt32* pRow0 = row0)
            fixed (UInt32* pRow1 = row1)
            {
                for (Int32 dy = 0; dy < dstH; dy++)
                {
                    Int32 sy0 = y0 + (Int32)(((Int64)dy * srcH) / dstH);
                    Int32 sy1 = Math.Min(y0 + srcH - 1, sy0 + 1);
                    IntPtr rd0 = NativeLinuxInterop.Pread(_fbFd, pRow0, (UIntPtr)rowBytes, (IntPtr)((Int64)sy0 * _strideBytes));
                    if (rd0 < rowBytes)
                    {
                        continue;
                    }

                    Boolean hasRow1 = sy1 != sy0 &&
                        NativeLinuxInterop.Pread(_fbFd, pRow1, (UIntPtr)rowBytes, (IntPtr)((Int64)sy1 * _strideBytes)) >= rowBytes;

                    Int32 dOff = dy * dstW;
                    for (Int32 dx = 0; dx < dstW; dx++)
                    {
                        Int32 sx0 = (Int32)(((Int64)dx * Width) / dstW);
                        Int32 sx1 = Math.Min(Width - 1, sx0 + 1);
                        UInt32 c00 = row0[sx0];
                        UInt32 c01 = row0[sx1];
                        if (hasRow1)
                        {
                            UInt32 c10 = row1[sx0];
                            UInt32 c11 = row1[sx1];
                            UInt32 r = (((c00 >> 16) & 0xFFU) + ((c01 >> 16) & 0xFFU) + ((c10 >> 16) & 0xFFU) + ((c11 >> 16) & 0xFFU) + 2U) >> 2;
                            UInt32 g = (((c00 >> 8) & 0xFFU) + ((c01 >> 8) & 0xFFU) + ((c10 >> 8) & 0xFFU) + ((c11 >> 8) & 0xFFU) + 2U) >> 2;
                            UInt32 b = ((c00 & 0xFFU) + (c01 & 0xFFU) + (c10 & 0xFFU) + (c11 & 0xFFU) + 2U) >> 2;
                            dst[dOff + dx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                        }
                        else
                        {
                            UInt32 r = (((c00 >> 16) & 0xFFU) + ((c01 >> 16) & 0xFFU) + 1U) >> 1;
                            UInt32 g = (((c00 >> 8) & 0xFFU) + ((c01 >> 8) & 0xFFU) + 1U) >> 1;
                            UInt32 b = ((c00 & 0xFFU) + (c01 & 0xFFU) + 1U) >> 1;
                            dst[dOff + dx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                        }
                    }
                }
            }

            return new RgbaImage(dstW, dstH, dst);
        }
        catch
        {
            return null;
        }
    }

    public void FillRect(Int32 x, Int32 y, Int32 w, Int32 h, UInt32 col)
    {
        if (w <= 0 || h <= 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            if (((col >> 24) & 0xFFU) != 0)
            {
                _vecWriter.WriteFillRect(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, col);
            }

            if (_vecRecordOnly) return;
        }

        Int32 tx = x + _offX;
        Int32 ty = y + _offY;
        Int32 x0 = Math.Max(_clipX0, tx);
        Int32 y0 = Math.Max(_clipY0, ty);
        Int32 x1 = Math.Min(_clipX1, tx + w);
        Int32 y1 = Math.Min(_clipY1, ty + h);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 255U)
        {
            Int32 cnt = x1 - x0;
            for (Int32 yy = y0; yy < y1; yy++)
            {
                _bb.AsSpan((yy * Width) + x0, cnt).Fill(col);
            }
        }
        else if (a > 0)
        {
            UInt32 ia = 256U - a;
            UInt32 sRbA = ((((col >> 16) & 0xFFU) * a) << 16) | ((col & 0xFFU) * a);
            UInt32 sGA = (((col >> 8) & 0xFFU) * a) << 8;
            fixed (UInt32* bbPtr = _bb)
            {
                for (Int32 yy = y0; yy < y1; yy++)
                {
                    UInt32* row = bbPtr + (yy * Width);
                    Int32 xx = x0;
                    Int32 end4 = x0 + ((x1 - x0) & ~3);
                    for (; xx < end4; xx += 4)
                    {
                        UInt32 d0 = row[xx];
                        row[xx] = 0xFF000000U | (((((d0 & 0x00FF00FFU) * ia) + sRbA) >> 8) & 0x00FF00FFU) | (((((d0 & 0x0000FF00U) * ia) + sGA) >> 8) & 0x0000FF00U);

                        UInt32 d1 = row[xx + 1];
                        row[xx + 1] = 0xFF000000U | (((((d1 & 0x00FF00FFU) * ia) + sRbA) >> 8) & 0x00FF00FFU) | (((((d1 & 0x0000FF00U) * ia) + sGA) >> 8) & 0x0000FF00U);

                        UInt32 d2 = row[xx + 2];
                        row[xx + 2] = 0xFF000000U | (((((d2 & 0x00FF00FFU) * ia) + sRbA) >> 8) & 0x00FF00FFU) | (((((d2 & 0x0000FF00U) * ia) + sGA) >> 8) & 0x0000FF00U);

                        UInt32 d3 = row[xx + 3];
                        row[xx + 3] = 0xFF000000U | (((((d3 & 0x00FF00FFU) * ia) + sRbA) >> 8) & 0x00FF00FFU) | (((((d3 & 0x0000FF00U) * ia) + sGA) >> 8) & 0x0000FF00U);
                    }

                    for (; xx < x1; xx++)
                    {
                        UInt32 d = row[xx];
                        row[xx] = 0xFF000000U | (((((d & 0x00FF00FFU) * ia) + sRbA) >> 8) & 0x00FF00FFU) | (((((d & 0x0000FF00U) * ia) + sGA) >> 8) & 0x0000FF00U);
                    }
                }
            }
        }
    }

    public void FillVGradAlpha(Int32 x, Int32 y, Int32 w, Int32 h, UInt32 top, UInt32 bot)
    {
        if (w <= 0 || h <= 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteFillVGrad(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, top, bot);
            if (_vecRecordOnly) return;
        }

        Int32 tx = x + _offX;
        Int32 ty = y + _offY;
        Int32 x0 = Math.Max(_clipX0, tx);
        Int32 y0 = Math.Max(_clipY0, ty);
        Int32 x1 = Math.Min(_clipX1, tx + w);
        Int32 y1 = Math.Min(_clipY1, ty + h);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 ta = (Int32)((top >> 24) & 0xFFU), tr = (Int32)((top >> 16) & 0xFFU), tg = (Int32)((top >> 8) & 0xFFU), tb = (Int32)(top & 0xFFU);
        Int32 ba = (Int32)((bot >> 24) & 0xFFU), br = (Int32)((bot >> 16) & 0xFFU), bg = (Int32)((bot >> 8) & 0xFFU), bb = (Int32)(bot & 0xFFU);
        Int32 denom = Math.Max(1, h - 1);
        Int32 cnt = x1 - x0;

        fixed (UInt32* bbPtr = _bb)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 t = ((yy - ty) * 255) / denom;
                UInt32 a = (UInt32)(ta + (((ba - ta) * t) / 255));
                if (a == 0)
                {
                    continue;
                }

                UInt32 sr = (UInt32)(tr + (((br - tr) * t) / 255));
                UInt32 sg = (UInt32)(tg + (((bg - tg) * t) / 255));
                UInt32 sb = (UInt32)(tb + (((bb - tb) * t) / 255));
                Int32 rowOff = yy * Width;

                if (a == 255U)
                {
                    _bb.AsSpan(rowOff + x0, cnt).Fill(0xFF000000U | (sr << 16) | (sg << 8) | sb);
                }
                else
                {
                    UInt32 ia = 255U - a;
                    UInt32 srA = sr * a;
                    UInt32 sgA = sg * a;
                    UInt32 sbA = sb * a;
                    UInt32* row = bbPtr + rowOff;
                    for (Int32 xx = x0; xx < x1; xx++)
                    {
                        UInt32 d = row[xx];
                        UInt32 r = (srA + (((d >> 16) & 0xFFU) * ia)) >> 8;
                        UInt32 g = (sgA + (((d >> 8) & 0xFFU) * ia)) >> 8;
                        UInt32 b = (sbA + ((d & 0xFFU) * ia)) >> 8;
                        row[xx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                    }
                }
            }
        }
    }

    public static RgbaImage CloneImage(RgbaImage src)
    {
        UInt32[] copy = new UInt32[src.Pixels.Length];
        Array.Copy(src.Pixels, copy, src.Pixels.Length);
        return new RgbaImage(src.Width, src.Height, copy);
    }

    public static void BakeVerticalGradient(RgbaImage img, Int32 yStart, Int32 gradH, UInt32 top, UInt32 bot)
    {
        if (gradH <= 0 || img.Width <= 0 || img.Height <= 0)
        {
            return;
        }

        Int32 y0 = Math.Max(0, yStart);
        Int32 y1 = Math.Min(img.Height, yStart + gradH);
        if (y0 >= y1)
        {
            return;
        }

        Int32 ta = (Int32)((top >> 24) & 0xFFU), tr = (Int32)((top >> 16) & 0xFFU), tg = (Int32)((top >> 8) & 0xFFU), tb = (Int32)(top & 0xFFU);
        Int32 ba = (Int32)((bot >> 24) & 0xFFU), br = (Int32)((bot >> 16) & 0xFFU), bg = (Int32)((bot >> 8) & 0xFFU), bb = (Int32)(bot & 0xFFU);
        Int32 denom = Math.Max(1, gradH - 1);

        fixed (UInt32* pBase = img.Pixels)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 t = ((yy - yStart) * 255) / denom;
                UInt32 a = (UInt32)(ta + (((ba - ta) * t) / 255));
                if (a == 0) continue;
                UInt32 sr = (UInt32)(tr + (((br - tr) * t) / 255));
                UInt32 sg = (UInt32)(tg + (((bg - tg) * t) / 255));
                UInt32 sb = (UInt32)(tb + (((bb - tb) * t) / 255));
                UInt32 ia = 255U - a;
                UInt32 srA = sr * a;
                UInt32 sgA = sg * a;
                UInt32 sbA = sb * a;
                UInt32* row = pBase + (yy * img.Width);
                for (Int32 xx = 0; xx < img.Width; xx++)
                {
                    UInt32 d = row[xx];
                    UInt32 r = (srA + (((d >> 16) & 0xFFU) * ia)) >> 8;
                    UInt32 g = (sgA + (((d >> 8) & 0xFFU) * ia)) >> 8;
                    UInt32 b = (sbA + ((d & 0xFFU) * ia)) >> 8;
                    row[xx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    public void StrokeRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 thick, UInt32 col)
    {
        if (w <= 0 || h <= 0) return;
        Int32 t = Math.Max(1, thick);
        if (_vecWriter is not null)
        {
            if (((col >> 24) & 0xFFU) != 0)
            {
                _vecWriter.WriteStrokeRect(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, t, col);
            }

            if (_vecRecordOnly) return;
        }

        FillRect(x, y, w, t, col);
        FillRect(x, y + h - t, w, t, col);
        FillRect(x, y, t, h, col);
        FillRect(x + w - t, y, t, h, col);
    }

    public void DrawThickLine(Single x0, Single y0, Single x1, Single y1, Single thickness, UInt32 col)
    {
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0) return;
        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawThickLine(x0 + _offX + _vecBaseX, y0 + _offY + _vecBaseY, x1 + _offX + _vecBaseX, y1 + _offY + _vecBaseY, thickness, col);
            if (_vecRecordOnly) return;
        }

        Single tx0 = x0 + _offX;
        Single ty0 = y0 + _offY;
        Single tx1 = x1 + _offX;
        Single ty1 = y1 + _offY;
        Single halfT = MathF.Max(0.75f, thickness * 0.5f);
        Single dx = tx1 - tx0;
        Single dy = ty1 - ty0;
        Single len2 = (dx * dx) + (dy * dy);
        if (len2 < 0.0001f) return;

        Int32 minX = Math.Max(_clipX0, (Int32)MathF.Floor(MathF.Min(tx0, tx1) - halfT - 1.5f));
        Int32 maxX = Math.Min(_clipX1 - 1, (Int32)MathF.Ceiling(MathF.Max(tx0, tx1) + halfT + 1.5f));
        Int32 minY = Math.Max(_clipY0, (Int32)MathF.Floor(MathF.Min(ty0, ty1) - halfT - 1.5f));
        Int32 maxY = Math.Min(_clipY1 - 1, (Int32)MathF.Ceiling(MathF.Max(ty0, ty1) + halfT + 1.5f));
        if (minX > maxX || minY > maxY) return;

        UInt32 sr = (col >> 16) & 0xFFU;
        UInt32 sg = (col >> 8) & 0xFFU;
        UInt32 sb = col & 0xFFU;

        fixed (UInt32* bbPtr = _bb)
        {
            for (Int32 yy = minY; yy <= maxY; yy++)
            {
                UInt32* row = bbPtr + (yy * Width);
                Single py = yy + 0.5f;
                for (Int32 xx = minX; xx <= maxX; xx++)
                {
                    Single px = xx + 0.5f;
                    Single t = Math.Clamp((((px - tx0) * dx) + ((py - ty0) * dy)) / len2, 0.0f, 1.0f);
                    Single cx = tx0 + (t * dx);
                    Single cy = ty0 + (t * dy);
                    Single dist = MathF.Sqrt(((px - cx) * (px - cx)) + ((py - cy) * (py - cy)));
                    Single cov = Math.Clamp((halfT + 0.6f) - dist, 0.0f, 1.0f);
                    if (cov <= 0.0f) continue;

                    UInt32 ea = (UInt32)MathF.Round(a * cov);
                    if (ea >= 254U)
                    {
                        row[xx] = 0xFF000000U | (sr << 16) | (sg << 8) | sb;
                    }
                    else if (ea > 0U)
                    {
                        UInt32 ia = 255U - ea;
                        UInt32 d = row[xx];
                        UInt32 r = ((sr * ea) + (((d >> 16) & 0xFFU) * ia)) >> 8;
                        UInt32 g = ((sg * ea) + (((d >> 8) & 0xFFU) * ia)) >> 8;
                        UInt32 b = ((sb * ea) + ((d & 0xFFU) * ia)) >> 8;
                        row[xx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Draws a crisp 45-degree rotated diagonal resize arrow centered at (cx, cy):
    /// pointOutward = true  -> points down-right (southeast, making tile BIGGER)
    /// pointOutward = false -> points up-left (northwest, making tile SMALLER)
    /// </summary>
    public void DrawDiagonalResizeArrow(Int32 cx, Int32 cy, Single halfSpan, Boolean pointOutward, Single thickness, UInt32 col)
    {
        Single xTL = cx - halfSpan;
        Single yTL = cy - halfSpan;
        Single xBR = cx + halfSpan;
        Single yBR = cy + halfSpan;
        Single head = halfSpan * 1.15f;

        // 45-degree diagonal shaft
        DrawThickLine(xTL, yTL, xBR, yBR, thickness, col);

        if (pointOutward)
        {
            // Arrowhead pointing outward toward bottom-right corner
            DrawThickLine(xBR - head, yBR, xBR, yBR, thickness, col);
            DrawThickLine(xBR, yBR - head, xBR, yBR, thickness, col);
        }
        else
        {
            // Arrowhead pointing inward toward top-left center
            DrawThickLine(xTL, yTL, xTL + head, yTL, thickness, col);
            DrawThickLine(xTL, yTL, xTL, yTL + head, thickness, col);
        }
    }

    public void FillRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, UInt32 col)
    {
        if (w <= 0 || h <= 0) return;
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0) return;
        Int32 r = Math.Clamp(radius, 0, Math.Min(w, h) / 2);
        if (r <= 1)
        {
            FillRect(x, y, w, h, col);
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteFillRoundedRect(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, r, col);
            if (_vecRecordOnly) return;
        }

        Int32 tx0 = x + _offX;
        Int32 ty0 = y + _offY;
        Int32 tx1 = tx0 + w;
        Int32 ty1 = ty0 + h;
        Int32 yStart = Math.Max(_clipY0, ty0);
        Int32 yEnd = Math.Min(_clipY1, ty1);
        Int32 r2 = r * r;

        for (Int32 yy = yStart; yy < yEnd; yy++)
        {
            Int32 inset = 0;
            Int32 localY = yy - ty0;
            if (localY < r)
            {
                Int32 dy = r - localY - 1;
                Int32 dx = (Int32)MathF.Sqrt(Math.Max(0, r2 - (dy * dy)));
                inset = Math.Max(0, r - dx);
            }
            else if (localY >= h - r)
            {
                Int32 dy = localY - (h - r);
                Int32 dx = (Int32)MathF.Sqrt(Math.Max(0, r2 - (dy * dy)));
                inset = Math.Max(0, r - dx);
            }

            Int32 sx0 = Math.Max(_clipX0, tx0 + inset);
            Int32 sx1 = Math.Min(_clipX1, tx1 - inset);
            if (sx0 >= sx1) continue;
            Int32 rowOff = yy * Width;
            if (a == 255)
            {
                _bb.AsSpan(rowOff + sx0, sx1 - sx0).Fill(col);
            }
            else
            {
                for (Int32 xx = sx0; xx < sx1; xx++)
                {
                    BlendPixel(rowOff + xx, col, a);
                }
            }
        }
    }

    /// <summary>
    /// Fills a tactile vertical-gradient rounded rectangle with an optional glossy top-half sheen,
    /// used by the Aura presentation language for icons, glass widgets, buttons, and dock chrome.
    /// </summary>
    public void FillGlossyRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, UInt32 topCol, UInt32 botCol, Boolean glossySheen = true)
    {
        if (w <= 0 || h <= 0) return;
        Int32 r = Math.Clamp(radius, 0, Math.Min(w, h) / 2);
        if (_vecWriter is not null)
        {
            _vecWriter.WriteFillGlossyRoundedRect(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, r, topCol, botCol, glossySheen);
            if (_vecRecordOnly) return;
        }

        Int32 tx0 = x + _offX;
        Int32 ty0 = y + _offY;
        Int32 tx1 = tx0 + w;
        Int32 ty1 = ty0 + h;
        Int32 yStart = Math.Max(_clipY0, ty0);
        Int32 yEnd = Math.Min(_clipY1, ty1);
        Int32 r2 = r * r;

        Int32 a0 = (Int32)((topCol >> 24) & 0xFFU), r0 = (Int32)((topCol >> 16) & 0xFFU), g0 = (Int32)((topCol >> 8) & 0xFFU), b0 = (Int32)(topCol & 0xFFU);
        Int32 a1 = (Int32)((botCol >> 24) & 0xFFU), r1 = (Int32)((botCol >> 16) & 0xFFU), g1 = (Int32)((botCol >> 8) & 0xFFU), b1 = (Int32)(botCol & 0xFFU);
        Int32 denom = Math.Max(1, h - 1);
        Int32 halfH = Math.Max(1, (h * 46) / 100);

        for (Int32 yy = yStart; yy < yEnd; yy++)
        {
            Int32 localY = yy - ty0;
            Int32 inset = 0;
            if (r > 1)
            {
                if (localY < r)
                {
                    Int32 dy = r - localY - 1;
                    Int32 dx = (Int32)MathF.Sqrt(Math.Max(0, r2 - (dy * dy)));
                    inset = Math.Max(0, r - dx);
                }
                else if (localY >= h - r)
                {
                    Int32 dy = localY - (h - r);
                    Int32 dx = (Int32)MathF.Sqrt(Math.Max(0, r2 - (dy * dy)));
                    inset = Math.Max(0, r - dx);
                }
            }

            Int32 sx0 = Math.Max(_clipX0, tx0 + inset);
            Int32 sx1 = Math.Min(_clipX1, tx1 - inset);
            if (sx0 >= sx1) continue;

            Int32 ca = a0 + (((a1 - a0) * localY) / denom);
            Int32 cr = r0 + (((r1 - r0) * localY) / denom);
            Int32 cg = g0 + (((g1 - g0) * localY) / denom);
            Int32 cb = b0 + (((b1 - b0) * localY) / denom);

            if (glossySheen && localY < halfH)
            {
                // Soft curved top specular highlight fading gently toward the midline
                Int32 sheen = 48 - ((34 * localY) / halfH);
                cr = Math.Min(255, cr + sheen);
                cg = Math.Min(255, cg + sheen);
                cb = Math.Min(255, cb + sheen);
            }

            UInt32 rowCol = ((UInt32)ca << 24) | ((UInt32)cr << 16) | ((UInt32)cg << 8) | (UInt32)cb;
            Int32 rowOff = yy * Width;
            if (ca == 255)
            {
                _bb.AsSpan(rowOff + sx0, sx1 - sx0).Fill(rowCol);
            }
            else if (ca > 0)
            {
                for (Int32 xx = sx0; xx < sx1; xx++)
                {
                    BlendPixel(rowOff + xx, rowCol, (UInt32)ca);
                }
            }
        }
    }

    public void StrokeRoundedRect(Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius, Int32 thick, UInt32 col)
    {
        if (w <= 0 || h <= 0 || thick <= 0) return;
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0) return;
        Int32 r = Math.Clamp(radius, 0, Math.Min(w, h) / 2);
        if (r <= 1)
        {
            StrokeRect(x, y, w, h, thick, col);
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteStrokeRoundedRect(x + _offX + _vecBaseX, y + _offY + _vecBaseY, w, h, r, thick, col);
            if (_vecRecordOnly) return;
        }

        Int32 tx0 = x + _offX;
        Int32 ty0 = y + _offY;
        Int32 tx1 = tx0 + w;
        Int32 ty1 = ty0 + h;
        Int32 yStart = Math.Max(_clipY0, ty0);
        Int32 yEnd = Math.Min(_clipY1, ty1);
        Int32 rOut2 = r * r;
        Int32 rIn = Math.Max(0, r - thick);
        Int32 rIn2 = rIn * rIn;

        for (Int32 yy = yStart; yy < yEnd; yy++)
        {
            Int32 localY = yy - ty0;
            Int32 outInset = 0;
            if (localY < r)
            {
                Int32 dy = r - localY - 1;
                outInset = Math.Max(0, r - (Int32)MathF.Sqrt(Math.Max(0, rOut2 - (dy * dy))));
            }
            else if (localY >= h - r)
            {
                Int32 dy = localY - (h - r);
                outInset = Math.Max(0, r - (Int32)MathF.Sqrt(Math.Max(0, rOut2 - (dy * dy))));
            }

            Int32 rowOff = yy * Width;
            if (localY < thick || localY >= h - thick)
            {
                Int32 sx0 = Math.Max(_clipX0, tx0 + outInset);
                Int32 sx1 = Math.Min(_clipX1, tx1 - outInset);
                for (Int32 xx = sx0; xx < sx1; xx++) BlendPixel(rowOff + xx, col, a);
            }
            else
            {
                Int32 inInset = thick;
                if (localY < r)
                {
                    Int32 dy = r - localY - 1;
                    Int32 dxIn = dy < rIn ? (Int32)MathF.Sqrt(Math.Max(0, rIn2 - (dy * dy))) : 0;
                    inInset = Math.Max(thick, r - dxIn);
                }
                else if (localY >= h - r)
                {
                    Int32 dy = localY - (h - r);
                    Int32 dxIn = dy < rIn ? (Int32)MathF.Sqrt(Math.Max(0, rIn2 - (dy * dy))) : 0;
                    inInset = Math.Max(thick, r - dxIn);
                }

                Int32 l0 = Math.Max(_clipX0, tx0 + outInset);
                Int32 l1 = Math.Min(_clipX1, tx0 + inInset);
                for (Int32 xx = l0; xx < l1; xx++) BlendPixel(rowOff + xx, col, a);

                Int32 r0 = Math.Max(_clipX0, tx1 - inInset);
                Int32 r1 = Math.Min(_clipX1, tx1 - outInset);
                for (Int32 xx = r0; xx < r1; xx++) BlendPixel(rowOff + xx, col, a);
            }
        }
    }

    public void FillCircle(Int32 cx, Int32 cy, Int32 rad, UInt32 col)
    {
        if (rad <= 0) return;
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0) return;
        if (_vecWriter is not null)
        {
            _vecWriter.WriteFillCircle(cx + _offX + _vecBaseX, cy + _offY + _vecBaseY, rad, col);
            if (_vecRecordOnly) return;
        }

        Int32 tcx = cx + _offX;
        Int32 tcy = cy + _offY;
        Int32 r2 = rad * rad;
        for (Int32 dy = -rad; dy <= rad; dy++)
        {
            Int32 yy = tcy + dy;
            if (yy < _clipY0 || yy >= _clipY1)
            {
                continue;
            }

            Int32 rowOff = yy * Width;
            Int32 dy2 = dy * dy;
            for (Int32 dx = -rad; dx <= rad; dx++)
            {
                if ((dx * dx) + dy2 > r2)
                {
                    continue;
                }

                Int32 xx = tcx + dx;
                if (xx < _clipX0 || xx >= _clipX1)
                {
                    continue;
                }

                BlendPixel(rowOff + xx, col, a);
            }
        }
    }

    public void CircleOutline(Int32 cx, Int32 cy, Int32 rad, Single thick, UInt32 col)
    {
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0) return;
        if (_vecWriter is not null)
        {
            _vecWriter.WriteCircleOutline(cx + _offX + _vecBaseX, cy + _offY + _vecBaseY, rad, thick, col);
            if (_vecRecordOnly) return;
        }

        Int32 tcx = cx + _offX;
        Int32 tcy = cy + _offY;
        Single rOut = rad;
        Single rIn = rad - Math.Max(1.0f, thick);
        for (Int32 dy = -rad - 1; dy <= rad + 1; dy++)
        {
            Int32 yy = tcy + dy;
            if (yy < _clipY0 || yy >= _clipY1)
            {
                continue;
            }

            Int32 rowOff = yy * Width;
            for (Int32 dx = -rad - 1; dx <= rad + 1; dx++)
            {
                Int32 xx = tcx + dx;
                if (xx < _clipX0 || xx >= _clipX1)
                {
                    continue;
                }

                Single dist = MathF.Sqrt((dx * dx) + (dy * dy));
                if (dist >= rIn && dist <= rOut)
                {
                    BlendPixel(rowOff + xx, col, a);
                }
            }
        }
    }

    /// <summary>
    /// Draws a smooth ring arc between startDeg and endDeg (0 deg = +X right, 90 deg = +Y down).
    /// Used for Nokia Pro Camera concentric control dials and horizon arcs.
    /// </summary>
    public void DrawArc(Int32 cx, Int32 cy, Int32 rad, Single thick, Single startDeg, Single endDeg, UInt32 col)
    {
        UInt32 a = (col >> 24) & 0xFFU;
        if (a == 0 || rad <= 2) return;
        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawArc(cx + _offX + _vecBaseX, cy + _offY + _vecBaseY, rad, thick, startDeg, endDeg, col);
            if (_vecRecordOnly) return;
        }

        Int32 tcx = cx + _offX;
        Int32 tcy = cy + _offY;
        Single halfT = Math.Max(0.8f, thick * 0.5f);
        Single rOut = rad + halfT;
        Single rIn = Math.Max(0.0f, rad - halfT);
        Single sDeg = ((startDeg % 360.0f) + 360.0f) % 360.0f;
        Single sweep = endDeg - startDeg;
        if (sweep <= 0.0f) sweep += 360.0f;
        if (sweep > 360.0f) sweep = 360.0f;

        Int32 pad = (Int32)MathF.Ceiling(rOut) + 1;
        Int32 minY = Math.Max(_clipY0, tcy - pad);
        Int32 maxY = Math.Min(_clipY1 - 1, tcy + pad);
        Int32 minX = Math.Max(_clipX0, tcx - pad);
        Int32 maxX = Math.Min(_clipX1 - 1, tcx + pad);
        Single rInSq = (rIn - 1.0f) * (rIn - 1.0f);
        Single rOutSq = (rOut + 1.0f) * (rOut + 1.0f);

        for (Int32 yy = minY; yy <= maxY; yy++)
        {
            Int32 dy = yy - tcy;
            Int32 dySq = dy * dy;
            Int32 rowOff = yy * Width;
            for (Int32 xx = minX; xx <= maxX; xx++)
            {
                Int32 dx = xx - tcx;
                Single dSq = (dx * dx) + dySq;
                if (dSq < rInSq || dSq > rOutSq) continue;

                Single dist = MathF.Sqrt(dSq);
                if (dist < rIn || dist > rOut) continue;

                Single ang = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
                if (ang < 0.0f) ang += 360.0f;
                Single rel = ang - sDeg;
                if (rel < 0.0f) rel += 360.0f;
                if (rel <= sweep)
                {
                    BlendPixel(rowOff + xx, col, a);
                }
            }
        }
    }

    private void BlendPixel(Int32 idx, UInt32 col, UInt32 a)
    {
        if (a >= 255U)
        {
            _bb[idx] = col;
            return;
        }

        UInt32 d = _bb[idx];
        UInt32 ia = 255U - a;
        UInt32 r = ((((col >> 16) & 0xFFU) * a) + (((d >> 16) & 0xFFU) * ia)) >> 8;
        UInt32 g = ((((col >> 8) & 0xFFU) * a) + (((d >> 8) & 0xFFU) * ia)) >> 8;
        UInt32 b = (((col & 0xFFU) * a) + ((d & 0xFFU) * ia)) >> 8;
        _bb[idx] = 0xFF000000U | (r << 16) | (g << 8) | b;
    }

    public void BlitOpaque(RgbaImage? img, Int32 dx, Int32 dy)
    {
        if (img is null)
        {
            return;
        }

        BlitOpaqueClipped(img, dx, dy, img.Width, img.Height);
    }

    /// <summary>
    /// Fast unsafe straight-ARGB alpha composite over the opaque backbuffer for pre-baked
    /// translucent UI overlays (such as the curved wave dock) that float independently over any wallpaper.
    /// </summary>
    public void BlitStraightAlpha(RgbaImage? img, Int32 dx, Int32 dy)
    {
        if (img is null || img.Width <= 0 || img.Height <= 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, img.Width, img.Height, LumosImageBlitMode.StraightAlpha);
            if (_vecRecordOnly) return;
        }

        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + img.Width);
        Int32 y1 = Math.Min(_clipY1, tdy + img.Height);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 sw = img.Width;
        Int32 startSx = x0 - tdx;
        Int32 copyW = x1 - x0;
        fixed (UInt32* src = img.Pixels)
        fixed (UInt32* dst = _bb)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                UInt32* sRow = src + ((yy - tdy) * sw) + startSx;
                UInt32* dRow = dst + (yy * Width) + x0;
                for (Int32 i = 0; i < copyW; i++)
                {
                    UInt32 s = sRow[i];
                    UInt32 a = s >> 24;
                    if (a == 0U) continue;
                    if (a == 255U)
                    {
                        dRow[i] = s;
                        continue;
                    }

                    UInt32 d = dRow[i];
                    UInt32 inv = 255U - a;
                    UInt32 r = ((((s >> 16) & 0xFFU) * a) + (((d >> 16) & 0xFFU) * inv)) >> 8;
                    UInt32 g = ((((s >> 8) & 0xFFU) * a) + (((d >> 8) & 0xFFU) * inv)) >> 8;
                    UInt32 b = (((s & 0xFFU) * a) + ((d & 0xFFU) * inv)) >> 8;
                    dRow[i] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    /// <summary>
    /// Copies a horizontal band <c>[y0..y1)</c> of the current backbuffer into a reusable scratch array.
    /// </summary>
    public void CopyBackbufferBand(Int32 y0, Int32 y1, ref UInt32[]? scratch)
    {
        Int32 cy0 = Math.Clamp(y0, 0, Height);
        Int32 cy1 = Math.Clamp(y1, cy0, Height);
        Int32 count = (cy1 - cy0) * Width;
        if (count <= 0) return;
        if (scratch is null || scratch.Length < count)
        {
            scratch = new UInt32[count];
        }

        Array.Copy(_bb, cy0 * Width, scratch, 0, count);
    }

    /// <summary>
    /// Extracts an exact premultiplied-ARGB <see cref="PremulSprite"/> with per-row non-empty
    /// <c>[RowMinX..RowMaxX)</c> spans by comparing a black-background pass (<paramref name="blackBand"/>)
    /// against the current white-background backbuffer pass over <c>[y0..y1)</c>.
    /// </summary>
    public PremulSprite ExtractPremulSpriteFromBlackWhite(UInt32[] blackBand, Int32 y0, Int32 y1)
    {
        Int32 cy0 = Math.Clamp(y0, 0, Height);
        Int32 cy1 = Math.Clamp(y1, cy0, Height);
        Int32 w = Width;
        Int32 h = Math.Max(0, cy1 - cy0);
        UInt32[] pixels = new UInt32[w * h];
        Int32[] rowMinX = new Int32[h];
        Int32[] rowMaxX = new Int32[h];

        if (w <= 0 || h <= 0)
        {
            return new PremulSprite(w, h, pixels, rowMinX, rowMaxX);
        }

        fixed (UInt32* pBlk = blackBand)
        fixed (UInt32* pWht = _bb)
        fixed (UInt32* pDst = pixels)
        {
            for (Int32 r = 0; r < h; r++)
            {
                UInt32* bRow = pBlk + (r * w);
                UInt32* wRow = pWht + ((cy0 + r) * w);
                UInt32* dRow = pDst + (r * w);
                Int32 minX = w;
                Int32 maxX = 0;

                for (Int32 x = 0; x < w; x++)
                {
                    UInt32 cb = bRow[x];
                    UInt32 cw = wRow[x];
                    if (cb == 0xFF000000U && cw == 0xFFFFFFFFU)
                    {
                        continue;
                    }

                    Int32 rb = (Int32)((cb >> 16) & 0xFFU);
                    Int32 gb = (Int32)((cb >> 8) & 0xFFU);
                    Int32 bb = (Int32)(cb & 0xFFU);
                    Int32 rw = (Int32)((cw >> 16) & 0xFFU);
                    Int32 gw = (Int32)((cw >> 8) & 0xFFU);
                    Int32 bw = (Int32)(cw & 0xFFU);

                    Int32 invA = ((rw - rb) + (gw - gb) + (bw - bb) + 1) / 3;
                    Int32 a = 255 - invA;
                    if (a <= 0)
                    {
                        continue;
                    }

                    if (a >= 254)
                    {
                        a = 255;
                    }

                    dRow[x] = ((UInt32)a << 24) | ((UInt32)rb << 16) | ((UInt32)gb << 8) | (UInt32)bb;
                    if (x < minX) minX = x;
                    maxX = x + 1;
                }

                rowMinX[r] = minX;
                rowMaxX[r] = maxX;
            }
        }

        return new PremulSprite(w, h, pixels, rowMinX, rowMaxX);
    }

    /// <summary>
    /// Fast row-span trimmed premultiplied-ARGB alpha blit onto the opaque backbuffer.
    /// Skips empty rows and transparent margins completely for 60 FPS multi-layer page swipes.
    /// </summary>
    public void BlitPremulSprite(PremulSprite? sprite, Int32 dx, Int32 dy)
    {
        if (sprite is null || sprite.Width <= 0 || sprite.Height <= 0)
        {
            return;
        }

        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + sprite.Width);
        Int32 y1 = Math.Min(_clipY1, tdy + sprite.Height);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 sw = sprite.Width;
        Int32[] rowMinX = sprite.RowMinX;
        Int32[] rowMaxX = sprite.RowMaxX;
        fixed (UInt32* src = sprite.Pixels)
        fixed (UInt32* dst = _bb)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 sy = yy - tdy;
                Int32 rMin = rowMinX[sy];
                Int32 rMax = rowMaxX[sy];
                if (rMin >= rMax)
                {
                    continue;
                }

                Int32 rx0 = Math.Max(x0, tdx + rMin);
                Int32 rx1 = Math.Min(x1, tdx + rMax);
                if (rx0 >= rx1)
                {
                    continue;
                }

                UInt32* sRow = src + (sy * sw) + (rx0 - tdx);
                UInt32* dRow = dst + (yy * Width) + rx0;
                Int32 count = rx1 - rx0;
                for (Int32 i = 0; i < count; i++)
                {
                    UInt32 s = sRow[i];
                    UInt32 a = s >> 24;
                    if (a == 0U) continue;
                    if (a == 255U)
                    {
                        dRow[i] = s;
                        continue;
                    }

                    UInt32 d = dRow[i];
                    UInt32 inv = 255U - a;
                    UInt32 r = ((s >> 16) & 0xFFU) + ((((d >> 16) & 0xFFU) * inv) >> 8);
                    UInt32 g = ((s >> 8) & 0xFFU) + ((((d >> 8) & 0xFFU) * inv) >> 8);
                    UInt32 b = (s & 0xFFU) + (((d & 0xFFU) * inv) >> 8);
                    if (r > 255U) r = 255U;
                    if (g > 255U) g = 255U;
                    if (b > 255U) b = 255U;
                    dRow[i] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    public void BlitOpaqueClipped(RgbaImage? img, Int32 dx, Int32 dy, Int32 maxW, Int32 maxH)
    {
        if (img is null || maxW <= 0 || maxH <= 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            Int32 cw = Math.Min(img.Width, maxW);
            Int32 ch = Math.Min(img.Height, maxH);
            LumosImageBlitMode mode = (cw == img.Width && ch == img.Height) ? LumosImageBlitMode.Opaque : LumosImageBlitMode.OpaqueClipped;
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, cw, ch, mode);
            if (_vecRecordOnly) return;
        }

        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + Math.Min(img.Width, maxW));
        Int32 y1 = Math.Min(_clipY1, tdy + Math.Min(img.Height, maxH));
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 copyW = x1 - x0;
        if (copyW == img.Width && copyW == Width && x0 == 0 && tdx == 0)
        {
            Int32 rows = y1 - y0;
            img.Pixels.AsSpan((y0 - tdy) * img.Width, rows * copyW)
                .CopyTo(_bb.AsSpan(y0 * Width, rows * copyW));
            return;
        }

        for (Int32 yy = y0; yy < y1; yy++)
        {
            img.Pixels.AsSpan(((yy - tdy) * img.Width) + (x0 - tdx), copyW)
                .CopyTo(_bb.AsSpan((yy * Width) + x0, copyW));
        }
    }

    /// <summary>
    /// Row-major perspective blit for 60 FPS Mosaic 3D hinge transitions: iterates horizontally
    /// along backbuffer scanlines so every destination write hits sequential L1 cache lines.
    /// </summary>
    public void BlitSubRectPerspectiveX(
        UInt32[] srcBuf, Int32 srcBufW, Int32 srcBufH,
        Int32 sx, Int32 sy, Int32 sw, Int32 sh,
        Int32 dstX, Int32 dstY, Int32 dstW,
        Int32 yTiltPx, Int32 shade256)
    {
        if (srcBuf.Length < srcBufW * srcBufH || sw <= 0 || sh <= 0 || dstW <= 1) return;
        Int32 clampSx = Math.Clamp(sx, 0, srcBufW - 1);
        Int32 clampSy = Math.Clamp(sy, 0, srcBufH - 1);
        Int32 clampSw = Math.Min(sw, srcBufW - clampSx);
        Int32 clampSh = Math.Min(sh, srcBufH - clampSy);
        if (clampSw <= 0 || clampSh <= 0) return;

        Int32 xStart = Math.Max(_clipX0, dstX);
        Int32 xEnd = Math.Min(_clipX1, dstX + dstW);
        if (xStart >= xEnd) return;

        Int32 spanW = xEnd - xStart;
        UInt32 shade = (UInt32)Math.Clamp(shade256, 32, 256);
        Int32 stepX = (Int32)(((Int64)clampSw << 16) / dstW);
        Int32 invDstW = Math.Max(1, dstW - 1);

        // Precompute per-column mapping once (stackalloc for <= 2048 px width, zero heap allocs!)
        Int32* colSrcX = stackalloc Int32[spanW];
        Int32* colTops = stackalloc Int32[spanW];
        Int32* colStepY = stackalloc Int32[spanW];
        Int32* colBots = stackalloc Int32[spanW];
        Int32 minY = Int32.MaxValue;
        Int32 maxY = Int32.MinValue;

        for (Int32 i = 0; i < spanW; i++)
        {
            Int32 dxLocal = (xStart + i) - dstX;
            Int32 sc = clampSx + (Int32)(((Int64)dxLocal * stepX) >> 16);
            if (sc >= srcBufW) sc = srcBufW - 1;
            colSrcX[i] = sc;

            Int32 taper = (yTiltPx * dxLocal) / invDstW;
            Int32 top = dstY + taper;
            Int32 h = clampSh - (taper * 2);
            if (h <= 2)
            {
                colTops[i] = Int32.MaxValue;
                colBots[i] = Int32.MinValue;
                colStepY[i] = 0;
                continue;
            }

            Int32 bot = top + h;
            colTops[i] = top;
            colBots[i] = bot;
            colStepY[i] = (Int32)(((Int64)clampSh << 16) / h);
            if (top < minY) minY = top;
            if (bot > maxY) maxY = bot;
        }

        if (minY >= maxY) return;
        Int32 yStart = Math.Max(_clipY0, minY);
        Int32 yEnd = Math.Min(_clipY1, maxY);
        if (yStart >= yEnd) return;

        fixed (UInt32* sBase = srcBuf)
        fixed (UInt32* dBase = _bb)
        {
            if (shade >= 254U)
            {
                for (Int32 yy = yStart; yy < yEnd; yy++)
                {
                    UInt32* dRow = dBase + ((Int64)yy * Width) + xStart;
                    for (Int32 i = 0; i < spanW; i++)
                    {
                        Int32 top = colTops[i];
                        if (yy < top || yy >= colBots[i]) continue;
                        Int32 srcRow = clampSy + (Int32)(((Int64)(yy - top) * colStepY[i]) >> 16);
                        if (srcRow >= srcBufH) srcRow = srcBufH - 1;
                        dRow[i] = sBase[((Int64)srcRow * srcBufW) + colSrcX[i]];
                    }
                }
            }
            else
            {
                for (Int32 yy = yStart; yy < yEnd; yy++)
                {
                    UInt32* dRow = dBase + ((Int64)yy * Width) + xStart;
                    for (Int32 i = 0; i < spanW; i++)
                    {
                        Int32 top = colTops[i];
                        if (yy < top || yy >= colBots[i]) continue;
                        Int32 srcRow = clampSy + (Int32)(((Int64)(yy - top) * colStepY[i]) >> 16);
                        if (srcRow >= srcBufH) srcRow = srcBufH - 1;
                        UInt32 p = sBase[((Int64)srcRow * srcBufW) + colSrcX[i]];
                        UInt32 rb = (((p & 0x00FF00FFU) * shade) >> 8) & 0x00FF00FFU;
                        UInt32 g = (((p & 0x0000FF00U) * shade) >> 8) & 0x0000FF00U;
                        dRow[i] = 0xFF000000U | rb | g;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Fast scaled sub-rect blit from a captured framebuffer array into the active backbuffer
    /// (used for smooth Open Apps multitasking zoom-in / zoom-out transitions).
    /// </summary>
    public void BlitBufferRegionScaled(
        UInt32[] srcBuf, Int32 srcBufW, Int32 srcBufH,
        Int32 sx, Int32 sy, Int32 sw, Int32 sh,
        Int32 dx, Int32 dy, Int32 dw, Int32 dh)
    {
        if (srcBuf.Length < srcBufW * srcBufH || sw <= 0 || sh <= 0 || dw <= 1 || dh <= 1) return;
        Int32 x0 = Math.Max(_clipX0, dx);
        Int32 y0 = Math.Max(_clipY0, dy);
        Int32 x1 = Math.Min(_clipX1, dx + dw);
        Int32 y1 = Math.Min(_clipY1, dy + dh);
        if (x0 >= x1 || y0 >= y1) return;

        Int32 stepX = (Int32)(((Int64)sw << 16) / dw);
        Int32 stepY = (Int32)(((Int64)sh << 16) / dh);

        fixed (UInt32* sBase = srcBuf)
        fixed (UInt32* dBase = _bb)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 sr = sy + (Int32)(((Int64)(yy - dy) * stepY) >> 16);
                if (sr < 0) sr = 0;
                else if (sr >= srcBufH) sr = srcBufH - 1;
                UInt32* sRow = sBase + (sr * srcBufW);
                UInt32* dRow = dBase + (yy * Width);
                for (Int32 xx = x0; xx < x1; xx++)
                {
                    Int32 sc = sx + (Int32)(((Int64)(xx - dx) * stepX) >> 16);
                    if (sc < 0) sc = 0;
                    else if (sc >= srcBufW) sc = srcBufW - 1;
                    dRow[xx] = sRow[sc];
                }
            }
        }
    }

    /// <summary>
    /// Draws <paramref name="img"/> scaled uniformly to fit inside (<paramref name="dx"/>, <paramref name="dy"/>, <paramref name="boxW"/>, <paramref name="boxH"/>)
    /// while strictly preserving its original aspect ratio (zero cropping, zero distortion).
    /// </summary>
    /// <summary>
    /// Ultra-fast zero-allocation opaque viewport upscaler optimized for Chromium software-raster
    /// backing scales (including exact 3:4 810->1080 integer unrolled path at ~2 ms on ARMv7).
    /// </summary>
    public void BlitScaledOpaqueFast(RgbaImage? img, Int32 dx, Int32 dy, Int32 dw, Int32 dh)
    {
        if (img is null || img.Width <= 0 || img.Height <= 0 || dw <= 0 || dh <= 0)
        {
            return;
        }

        if (img.Width == dw && img.Height == dh)
        {
            BlitOpaqueClipped(img, dx, dy, dw, dh);
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, dw, dh, LumosImageBlitMode.ScaledStretch);
            if (_vecRecordOnly) return;
        }

        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + dw);
        Int32 y1 = Math.Min(_clipY1, tdy + dh);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 sw = img.Width;
        Int32 sh = img.Height;
        Int32 stepX = (Int32)((((Int64)sw) << 16) / dw);
        Int32 stepY = (Int32)((((Int64)sh) << 16) / dh);
        Boolean exactTwoOne = (sw * 2 == dw) && x0 == tdx && x1 == tdx + dw && (dw & 1) == 0;
        Boolean exactThreeFour = !exactTwoOne && (sw * 4 == dw * 3) && x0 == tdx && x1 == tdx + dw && (dw & 3) == 0;
        Int64 copyRowBytes = (Int64)(x1 - x0) * 4L;

        fixed (UInt32* src = img.Pixels)
        fixed (UInt32* dst = _bb)
        {
            if (exactTwoOne)
            {
                // Ultra-fast 1:2 integer upscaler: writes 2 pixels per 64-bit store (4x unrolled)
                // and copies repeated vertical rows via native NEON memcpy (~1.2 ms on ARMv7).
                Int32 prevSy = -1;
                UInt32* prevDstRow = null;
                Int32 sw4 = sw & ~3;
                for (Int32 yy = y0; yy < y1; yy++)
                {
                    Int32 sy = (Int32)(((Int64)(yy - tdy) * stepY) >> 16);
                    if (sy < 0) sy = 0;
                    else if (sy >= sh) sy = sh - 1;
                    UInt32* dRow = dst + (yy * Width) + x0;
                    if (sy == prevSy && prevDstRow != null)
                    {
                        Buffer.MemoryCopy(prevDstRow, dRow, copyRowBytes, copyRowBytes);
                        continue;
                    }

                    UInt32* sRow = src + (sy * sw);
                    UInt64* dRow64 = (UInt64*)dRow;
                    Int32 sx = 0;
                    for (; sx < sw4; sx += 4)
                    {
                        UInt32 p0 = sRow[sx] | 0xFF000000U;
                        UInt32 p1 = sRow[sx + 1] | 0xFF000000U;
                        UInt32 p2 = sRow[sx + 2] | 0xFF000000U;
                        UInt32 p3 = sRow[sx + 3] | 0xFF000000U;
                        dRow64[sx] = ((UInt64)p0 << 32) | p0;
                        dRow64[sx + 1] = ((UInt64)p1 << 32) | p1;
                        dRow64[sx + 2] = ((UInt64)p2 << 32) | p2;
                        dRow64[sx + 3] = ((UInt64)p3 << 32) | p3;
                    }

                    for (; sx < sw; sx++)
                    {
                        UInt32 p = sRow[sx] | 0xFF000000U;
                        dRow64[sx] = ((UInt64)p << 32) | p;
                    }

                    prevSy = sy;
                    prevDstRow = dRow;
                }
            }
            else if (exactThreeFour)
            {
                Int32 groups = dw >> 2;
                Int32 prevSy = -1;
                UInt32* prevDstRow = null;
                for (Int32 yy = y0; yy < y1; yy++)
                {
                    Int32 sy = (Int32)(((Int64)(yy - tdy) * stepY) >> 16);
                    if (sy < 0) sy = 0;
                    else if (sy >= sh) sy = sh - 1;
                    UInt32* dRowStart = dst + (yy * Width) + x0;
                    if (sy == prevSy && prevDstRow != null)
                    {
                        Buffer.MemoryCopy(prevDstRow, dRowStart, copyRowBytes, copyRowBytes);
                        continue;
                    }

                    UInt32* sRow = src + (sy * sw);
                    UInt32* dRow = dRowStart;
                    for (Int32 g = 0; g < groups; g++)
                    {
                        UInt32 p0 = sRow[0] | 0xFF000000U;
                        UInt32 p1 = sRow[1] | 0xFF000000U;
                        UInt32 p2 = sRow[2] | 0xFF000000U;
                        dRow[0] = p0;
                        dRow[1] = 0xFF000000U | (((p0 & 0x00FEFEFEU) + (p1 & 0x00FEFEFEU)) >> 1);
                        dRow[2] = p1;
                        dRow[3] = p2;
                        sRow += 3;
                        dRow += 4;
                    }

                    prevSy = sy;
                    prevDstRow = dRowStart;
                }
            }
            else
            {
                Int32 startXFp = (x0 - tdx) * stepX;
                Int32 maxSx = sw - 1;
                Int32 prevSy = -1;
                UInt32* prevDstRow = null;
                for (Int32 yy = y0; yy < y1; yy++)
                {
                    Int32 sy = (Int32)(((Int64)(yy - tdy) * stepY) >> 16);
                    if (sy < 0) sy = 0;
                    else if (sy >= sh) sy = sh - 1;
                    UInt32* dRowStart = dst + (yy * Width) + x0;
                    if (sy == prevSy && prevDstRow != null)
                    {
                        Buffer.MemoryCopy(prevDstRow, dRowStart, copyRowBytes, copyRowBytes);
                        continue;
                    }

                    UInt32* sRow = src + (sy * sw);
                    UInt32* dRow = dst + (yy * Width);
                    Int32 sxFp = startXFp;
                    for (Int32 xx = x0; xx < x1; xx++)
                    {
                        Int32 sx = sxFp >> 16;
                        if (sx < 0) sx = 0;
                        else if (sx > maxSx) sx = maxSx;
                        dRow[xx] = sRow[sx] | 0xFF000000U;
                        sxFp += stepX;
                    }

                    prevSy = sy;
                    prevDstRow = dRowStart;
                }
            }
        }
    }

    public void BlitOpaqueFit(RgbaImage? img, Int32 dx, Int32 dy, Int32 boxW, Int32 boxH, UInt32 letterboxCol)
    {
        if (img is null || img.Width <= 0 || img.Height <= 0 || boxW <= 0 || boxH <= 0)
        {
            return;
        }

        if (img.Width == boxW && img.Height == boxH)
        {
            BlitOpaqueClipped(img, dx, dy, boxW, boxH);
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, boxW, boxH, LumosImageBlitMode.OpaqueFit, letterboxCol);
            if (_vecRecordOnly) return;
        }

        FillRect(dx, dy, boxW, boxH, letterboxCol);

        Single scale = Math.Min((Single)boxW / img.Width, (Single)boxH / img.Height);
        Int32 drawW = Math.Max(1, (Int32)MathF.Round(img.Width * scale));
        Int32 drawH = Math.Max(1, (Int32)MathF.Round(img.Height * scale));
        Int32 ox = dx + ((boxW - drawW) / 2);
        Int32 oy = dy + ((boxH - drawH) / 2);

        Int32 tdx = ox + _offX;
        Int32 tdy = oy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + drawW);
        Int32 y1 = Math.Min(_clipY1, tdy + drawH);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        for (Int32 yy = y0; yy < y1; yy++)
        {
            Int32 sy = Math.Clamp((Int32)(((Int64)(yy - tdy) * img.Height) / drawH), 0, img.Height - 1);
            Int32 sRow = sy * img.Width;
            Int32 dRow = yy * Width;
            for (Int32 xx = x0; xx < x1; xx++)
            {
                Int32 sx = Math.Clamp((Int32)(((Int64)(xx - tdx) * img.Width) / drawW), 0, img.Width - 1);
                _bb[dRow + xx] = img.Pixels[sRow + sx] | 0xFF000000U;
            }
        }
    }

    /// <summary>
    /// Zero-allocation fixed-point 16.16 center-crop cover blit directly into the backbuffer.
    /// Eliminates per-frame multi-megabyte GC allocations in the live camera viewfinder.
    /// </summary>
    public void BlitScaledFill(RgbaImage? img, Int32 dx, Int32 dy, Int32 dw, Int32 dh)
    {
        if (img is null || img.Width <= 0 || img.Height <= 0 || dw <= 0 || dh <= 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, dw, dh, LumosImageBlitMode.ScaledFill);
            if (_vecRecordOnly) return;
        }

        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + dw);
        Int32 y1 = Math.Min(_clipY1, tdy + dh);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Double sxRatio = (Double)img.Width / dw;
        Double syRatio = (Double)img.Height / dh;
        Double scale = Math.Min(sxRatio, syRatio);
        Double offX = (img.Width - (dw * scale)) * 0.5;
        Double offY = (img.Height - (dh * scale)) * 0.5;

        Int32 stepFp = Math.Max(1, (Int32)Math.Round(scale * 65536.0));
        Int32 startXFp = (Int32)Math.Round((offX + ((x0 - tdx) * scale)) * 65536.0);
        Int32 maxSx = img.Width - 1;
        Int32 maxSy = img.Height - 1;
        Int32 sw = img.Width;
        Int32 spanW = x1 - x0;
        Int64 copyRowBytes = (Int64)spanW * 4L;

        // Precompute exact horizontal source-index lookup table ONCE per blit (eliminates per-pixel
        // fixed-point math and bounds branches across all ~1.5M viewfinder pixels!)
        Int32* xMap = stackalloc Int32[spanW <= 2048 ? spanW : 0];
        Boolean useXMap = spanW <= 2048;
        if (useXMap)
        {
            Int32 sxFp = startXFp;
            for (Int32 i = 0; i < spanW; i++)
            {
                Int32 sx = sxFp >> 16;
                if (sx < 0) sx = 0;
                else if (sx > maxSx) sx = maxSx;
                xMap[i] = sx;
                sxFp += stepFp;
            }
        }

        fixed (UInt32* src = img.Pixels)
        fixed (UInt32* dst = _bb)
        {
            Int32 prevSy = -1;
            UInt32* prevDstRow = null;
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 sy = (Int32)Math.Floor(offY + ((yy - tdy) * scale));
                if (sy < 0) sy = 0;
                else if (sy > maxSy) sy = maxSy;

                UInt32* dRow = dst + (yy * Width) + x0;
                if (sy == prevSy && prevDstRow != null)
                {
                    // Identical vertical source row: single NEON memcpy instead of rescaling!
                    Buffer.MemoryCopy(prevDstRow, dRow, copyRowBytes, copyRowBytes);
                    continue;
                }

                UInt32* sRow = src + (sy * sw);
                if (useXMap)
                {
                    Int32 i = 0;
                    Int32 span4 = spanW & ~3;
                    for (; i < span4; i += 4)
                    {
                        dRow[i] = sRow[xMap[i]] | 0xFF000000U;
                        dRow[i + 1] = sRow[xMap[i + 1]] | 0xFF000000U;
                        dRow[i + 2] = sRow[xMap[i + 2]] | 0xFF000000U;
                        dRow[i + 3] = sRow[xMap[i + 3]] | 0xFF000000U;
                    }

                    for (; i < spanW; i++)
                    {
                        dRow[i] = sRow[xMap[i]] | 0xFF000000U;
                    }
                }
                else
                {
                    Int32 sxFp = startXFp;
                    for (Int32 i = 0; i < spanW; i++)
                    {
                        Int32 sx = sxFp >> 16;
                        if (sx < 0) sx = 0;
                        else if (sx > maxSx) sx = maxSx;
                        dRow[i] = sRow[sx] | 0xFF000000U;
                        sxFp += stepFp;
                    }
                }

                prevSy = sy;
                prevDstRow = dRow;
            }
        }
    }

    public void BlitAlphaTinted(RgbaImage? img, Int32 dx, Int32 dy, UInt32 tintRgb)
    {
        if (img is null)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawImage(img, dx + _offX + _vecBaseX, dy + _offY + _vecBaseY, img.Width, img.Height, LumosImageBlitMode.AlphaTinted, tintRgb);
            if (_vecRecordOnly) return;
        }

        UInt32 sr = (tintRgb >> 16) & 0xFFU;
        UInt32 sg = (tintRgb >> 8) & 0xFFU;
        UInt32 sb = tintRgb & 0xFFU;
        Int32 tdx = dx + _offX;
        Int32 tdy = dy + _offY;
        Int32 x0 = Math.Max(_clipX0, tdx);
        Int32 y0 = Math.Max(_clipY0, tdy);
        Int32 x1 = Math.Min(_clipX1, tdx + img.Width);
        Int32 y1 = Math.Min(_clipY1, tdy + img.Height);
        for (Int32 yy = y0; yy < y1; yy++)
        {
            Int32 sOff = (yy - tdy) * img.Width;
            Int32 dOff = yy * Width;
            for (Int32 xx = x0; xx < x1; xx++)
            {
                UInt32 a = (img.Pixels[sOff + (xx - tdx)] >> 24) & 0xFFU;
                if (a == 0)
                {
                    continue;
                }

                if (a == 255U)
                {
                    _bb[dOff + xx] = 0xFF000000U | (sr << 16) | (sg << 8) | sb;
                }
                else
                {
                    UInt32 d = _bb[dOff + xx];
                    UInt32 ia = 255U - a;
                    UInt32 r = ((sr * a) + (((d >> 16) & 0xFFU) * ia)) >> 8;
                    UInt32 g = ((sg * a) + (((d >> 8) & 0xFFU) * ia)) >> 8;
                    UInt32 b = ((sb * a) + ((d & 0xFFU) * ia)) >> 8;
                    _bb[dOff + xx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    public static RgbaImage? LoadPngScaled(String path, Int32 dstW, Int32 dstH, Boolean uniformFill = true)
    {
        if (!File.Exists(path) || dstW <= 0 || dstH <= 0)
        {
            return null;
        }

        try
        {
            Byte[] raw = File.ReadAllBytes(path);
            return DecodePngBytesScaled(raw, dstW, dstH, uniformFill);
        }
        catch
        {
            return null;
        }
    }

    public static RgbaImage? DecodePngBytesScaled(Byte[] raw, Int32 dstW, Int32 dstH, Boolean uniformFill = true)
    {
        if (raw.Length < 33 || dstW <= 0 || dstH <= 0 || raw[0] != 137 || raw[1] != 80 || raw[2] != 78 || raw[3] != 71)
        {
            return null;
        }

        try
        {
            Int32 sw = 0, sh = 0, bitDepth = 0, colorType = 0, interlace = 0;
            Byte[]? plte = null;
            Byte[]? trns = null;
            using MemoryStream idat = new();
            Int32 pos = 8;
            while (pos + 12 <= raw.Length)
            {
                Int32 len = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(pos, 4));
                if (len < 0)
                {
                    break;
                }

                String chunkType = Encoding.ASCII.GetString(raw, pos + 4, 4);
                Int32 dataStart = pos + 8;
                if (dataStart + len > raw.Length)
                {
                    break;
                }

                if (String.Equals(chunkType, "IHDR", StringComparison.Ordinal) && len >= 13)
                {
                    sw = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(dataStart, 4));
                    sh = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(dataStart + 4, 4));
                    bitDepth = raw[dataStart + 8];
                    colorType = raw[dataStart + 9];
                    interlace = raw[dataStart + 12];
                }
                else if (String.Equals(chunkType, "PLTE", StringComparison.Ordinal) && len >= 3)
                {
                    plte = new Byte[len];
                    Buffer.BlockCopy(raw, dataStart, plte, 0, len);
                }
                else if (String.Equals(chunkType, "tRNS", StringComparison.Ordinal) && len > 0)
                {
                    trns = new Byte[len];
                    Buffer.BlockCopy(raw, dataStart, trns, 0, len);
                }
                else if (String.Equals(chunkType, "IDAT", StringComparison.Ordinal))
                {
                    idat.Write(raw, dataStart, len);
                }
                else if (String.Equals(chunkType, "IEND", StringComparison.Ordinal))
                {
                    break;
                }

                pos = dataStart + len + 4;
            }

            if (sw <= 0 || sh <= 0 || sw > 8192 || sh > 8192 || interlace != 0)
            {
                return null;
            }

            Int32 samplesPerPixel = colorType switch
            {
                0 => 1, // Grayscale
                2 => 3, // Truecolor RGB
                3 => 1, // Indexed Palette (PLTE - used by OpenStreetMap tiles!)
                4 => 2, // Grayscale + Alpha
                6 => 4, // Truecolor RGBA
                _ => 0
            };
            Boolean validDepth = colorType switch
            {
                0 or 3 => bitDepth is 1 or 2 or 4 or 8,
                2 or 4 or 6 => bitDepth == 8,
                _ => false
            };
            if (samplesPerPixel == 0 || !validDepth || (colorType == 3 && plte is null))
            {
                return null;
            }

            Int32 bitsPerPixel = samplesPerPixel * bitDepth;
            Int32 stride = ((sw * bitsPerPixel) + 7) / 8;
            Int32 filterBpp = Math.Max(1, bitsPerPixel / 8);

            idat.Position = 0;
            using ZLibStream zs = new(idat, CompressionMode.Decompress);
            using MemoryStream decomp = new();
            zs.CopyTo(decomp);
            Byte[] scan = decomp.ToArray();
            if (scan.Length < sh * (stride + 1))
            {
                return null;
            }

            Byte[] recon = new Byte[sh * stride];
            for (Int32 y = 0; y < sh; y++)
            {
                Byte filter = scan[y * (stride + 1)];
                Int32 srcRow = (y * (stride + 1)) + 1;
                Int32 dstRow = y * stride;
                for (Int32 i = 0; i < stride; i++)
                {
                    Byte x = scan[srcRow + i];
                    Byte a = i >= filterBpp ? recon[dstRow + i - filterBpp] : (Byte)0;
                    Byte b = y > 0 ? recon[dstRow - stride + i] : (Byte)0;
                    Byte c = (y > 0 && i >= filterBpp) ? recon[dstRow - stride + i - filterBpp] : (Byte)0;
                    recon[dstRow + i] = filter switch
                    {
                        0 => x,
                        1 => (Byte)(x + a),
                        2 => (Byte)(x + b),
                        3 => (Byte)(x + ((a + b) >> 1)),
                        4 => (Byte)(x + Paeth(a, b, c)),
                        _ => x
                    };
                }
            }

            // Expand all PNG color types (Grayscale, RGB, PLTE Indexed, GrayAlpha, RGBA) into ARGB8888
            UInt32[] srcPixels = new UInt32[sw * sh];
            Int32 maxVal = (1 << bitDepth) - 1;
            Int32 plteEntries = plte is not null ? plte.Length / 3 : 0;
            for (Int32 y = 0; y < sh; y++)
            {
                Int32 rOff = y * stride;
                Int32 pOff = y * sw;
                if (colorType == 6)
                {
                    for (Int32 x = 0; x < sw; x++)
                    {
                        Int32 idx = rOff + (x * 4);
                        srcPixels[pOff + x] = ((UInt32)recon[idx + 3] << 24) | ((UInt32)recon[idx] << 16) | ((UInt32)recon[idx + 1] << 8) | recon[idx + 2];
                    }
                }
                else if (colorType == 2)
                {
                    Boolean hasKey = trns is not null && trns.Length >= 6;
                    Byte kr = hasKey ? trns![1] : (Byte)0;
                    Byte kg = hasKey ? trns![3] : (Byte)0;
                    Byte kb = hasKey ? trns![5] : (Byte)0;
                    for (Int32 x = 0; x < sw; x++)
                    {
                        Int32 idx = rOff + (x * 3);
                        Byte r = recon[idx];
                        Byte g = recon[idx + 1];
                        Byte b = recon[idx + 2];
                        Byte a = (hasKey && r == kr && g == kg && b == kb) ? (Byte)0 : (Byte)255;
                        srcPixels[pOff + x] = ((UInt32)a << 24) | ((UInt32)r << 16) | ((UInt32)g << 8) | b;
                    }
                }
                else if (colorType == 3 && plte is not null)
                {
                    Int32 pxPerByte = 8 / bitDepth;
                    for (Int32 x = 0; x < sw; x++)
                    {
                        Int32 palIdx = bitDepth == 8
                            ? recon[rOff + x]
                            : (recon[rOff + (x / pxPerByte)] >> ((pxPerByte - 1 - (x % pxPerByte)) * bitDepth)) & maxVal;
                        if (palIdx < plteEntries)
                        {
                            Int32 pe = palIdx * 3;
                            Byte a = (trns is not null && palIdx < trns.Length) ? trns[palIdx] : (Byte)255;
                            srcPixels[pOff + x] = ((UInt32)a << 24) | ((UInt32)plte[pe] << 16) | ((UInt32)plte[pe + 1] << 8) | plte[pe + 2];
                        }
                        else
                        {
                            srcPixels[pOff + x] = 0xFF000000U;
                        }
                    }
                }
                else if (colorType == 4)
                {
                    for (Int32 x = 0; x < sw; x++)
                    {
                        Int32 idx = rOff + (x * 2);
                        Byte g = recon[idx];
                        Byte a = recon[idx + 1];
                        srcPixels[pOff + x] = ((UInt32)a << 24) | ((UInt32)g << 16) | ((UInt32)g << 8) | g;
                    }
                }
                else // colorType == 0 (Grayscale 1/2/4/8-bit)
                {
                    Boolean hasKey = trns is not null && trns.Length >= 2;
                    Int32 keyVal = hasKey ? trns![1] : -1;
                    Int32 pxPerByte = 8 / bitDepth;
                    for (Int32 x = 0; x < sw; x++)
                    {
                        Int32 rawG = bitDepth == 8
                            ? recon[rOff + x]
                            : (recon[rOff + (x / pxPerByte)] >> ((pxPerByte - 1 - (x % pxPerByte)) * bitDepth)) & maxVal;
                        Byte g = bitDepth == 8 ? (Byte)rawG : (Byte)((rawG * 255) / maxVal);
                        Byte a = (hasKey && rawG == keyVal) ? (Byte)0 : (Byte)255;
                        srcPixels[pOff + x] = ((UInt32)a << 24) | ((UInt32)g << 16) | ((UInt32)g << 8) | g;
                    }
                }
            }

            if (dstW == sw && dstH == sh)
            {
                return new RgbaImage(sw, sh, srcPixels);
            }

            // Crisp bilinear resampling (eliminates jaggedness on upscaled map tiles & photos)
            UInt32[] dst = new UInt32[dstW * dstH];
            Double sxRatio = (Double)sw / dstW;
            Double syRatio = (Double)sh / dstH;
            Double s = uniformFill ? Math.Min(sxRatio, syRatio) : Math.Max(sxRatio, syRatio);
            Double offX = (sw - (dstW * s)) * 0.5;
            Double offY = (sh - (dstH * s)) * 0.5;

            for (Int32 y = 0; y < dstH; y++)
            {
                Double fySrc = offY + ((y + 0.5) * s) - 0.5;
                if (fySrc < -0.5 || fySrc > sh - 0.5)
                {
                    continue;
                }

                Int32 y0 = Math.Clamp((Int32)Math.Floor(fySrc), 0, sh - 1);
                Int32 y1 = Math.Min(y0 + 1, sh - 1);
                Int32 wy = (Int32)Math.Clamp(Math.Round((fySrc - y0) * 256.0), 0.0, 256.0);
                Int32 iwy = 256 - wy;
                Int32 row0 = y0 * sw;
                Int32 row1 = y1 * sw;
                Int32 dRow = y * dstW;

                for (Int32 x = 0; x < dstW; x++)
                {
                    Double fxSrc = offX + ((x + 0.5) * s) - 0.5;
                    if (fxSrc < -0.5 || fxSrc > sw - 0.5)
                    {
                        continue;
                    }

                    Int32 x0 = Math.Clamp((Int32)Math.Floor(fxSrc), 0, sw - 1);
                    Int32 x1 = Math.Min(x0 + 1, sw - 1);
                    Int32 wx = (Int32)Math.Clamp(Math.Round((fxSrc - x0) * 256.0), 0.0, 256.0);
                    Int32 iwx = 256 - wx;

                    UInt32 p00 = srcPixels[row0 + x0];
                    UInt32 p10 = srcPixels[row0 + x1];
                    UInt32 p01 = srcPixels[row1 + x0];
                    UInt32 p11 = srcPixels[row1 + x1];

                    Int32 w00 = iwx * iwy;
                    Int32 w10 = wx * iwy;
                    Int32 w01 = iwx * wy;
                    Int32 w11 = wx * wy;

                    UInt32 a = (UInt32)(((((p00 >> 24) & 0xFFU) * (UInt32)w00) + (((p10 >> 24) & 0xFFU) * (UInt32)w10) + (((p01 >> 24) & 0xFFU) * (UInt32)w01) + (((p11 >> 24) & 0xFFU) * (UInt32)w11) + 32768U) >> 16);
                    UInt32 r = (UInt32)(((((p00 >> 16) & 0xFFU) * (UInt32)w00) + (((p10 >> 16) & 0xFFU) * (UInt32)w10) + (((p01 >> 16) & 0xFFU) * (UInt32)w01) + (((p11 >> 16) & 0xFFU) * (UInt32)w11) + 32768U) >> 16);
                    UInt32 g = (UInt32)(((((p00 >> 8) & 0xFFU) * (UInt32)w00) + (((p10 >> 8) & 0xFFU) * (UInt32)w10) + (((p01 >> 8) & 0xFFU) * (UInt32)w01) + (((p11 >> 8) & 0xFFU) * (UInt32)w11) + 32768U) >> 16);
                    UInt32 b = (UInt32)((((p00 & 0xFFU) * (UInt32)w00) + ((p10 & 0xFFU) * (UInt32)w10) + ((p01 & 0xFFU) * (UInt32)w01) + ((p11 & 0xFFU) * (UInt32)w11) + 32768U) >> 16);
                    dst[dRow + x] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }

            return new RgbaImage(dstW, dstH, dst);
        }
        catch
        {
            return null;
        }
    }

    public static Byte[]? EncodePngBytes(RgbaImage img)
    {
        if (img.Width <= 0 || img.Height <= 0 || img.Pixels.Length < img.Width * img.Height)
        {
            return null;
        }

        try
        {
            Int32 w = img.Width;
            Int32 h = img.Height;
            Int32 rowBytes = (w * 3) + 1;
            Byte[] rawScan = new Byte[h * rowBytes];
            for (Int32 y = 0; y < h; y++)
            {
                Int32 dst = y * rowBytes;
                rawScan[dst++] = 0; // Filter None
                Int32 src = y * w;
                for (Int32 x = 0; x < w; x++)
                {
                    UInt32 px = img.Pixels[src + x];
                    rawScan[dst++] = (Byte)((px >> 16) & 0xFFU);
                    rawScan[dst++] = (Byte)((px >> 8) & 0xFFU);
                    rawScan[dst++] = (Byte)(px & 0xFFU);
                }
            }

            using MemoryStream compressed = new();
            using (ZLibStream zs = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zs.Write(rawScan, 0, rawScan.Length);
            }

            Byte[] idatBytes = compressed.ToArray();
            using MemoryStream ms = new(idatBytes.Length + 64);
            ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

            Byte[] ihdr = new Byte[13];
            BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), w);
            BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), h);
            ihdr[8] = 8; // 8-bit
            ihdr[9] = 2; // RGB
            WritePngChunk(ms, "IHDR", ihdr);
            WritePngChunk(ms, "IDAT", idatBytes);
            WritePngChunk(ms, "IEND", []);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static Boolean SavePng(String path, RgbaImage img)
    {
        Byte[]? png = EncodePngBytes(img);
        if (png is null) return false;
        try
        {
            String? dir = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllBytes(path, png);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WritePngChunk(Stream s, String type, Byte[] data)
    {
        Byte[] hdr = new Byte[8];
        BinaryPrimitives.WriteInt32BigEndian(hdr.AsSpan(0, 4), data.Length);
        hdr[4] = (Byte)type[0];
        hdr[5] = (Byte)type[1];
        hdr[6] = (Byte)type[2];
        hdr[7] = (Byte)type[3];
        s.Write(hdr, 0, 8);
        if (data.Length > 0)
        {
            s.Write(data, 0, data.Length);
        }

        UInt32 crc = 0xFFFFFFFFU;
        for (Int32 i = 4; i < 8; i++)
        {
            crc = UpdateCrc32(crc, hdr[i]);
        }

        for (Int32 i = 0; i < data.Length; i++)
        {
            crc = UpdateCrc32(crc, data[i]);
        }

        Byte[] crcBuf = new Byte[4];
        BinaryPrimitives.WriteInt32BigEndian(crcBuf, (Int32)(crc ^ 0xFFFFFFFFU));
        s.Write(crcBuf, 0, 4);
    }

    private static UInt32 UpdateCrc32(UInt32 crc, Byte b)
    {
        UInt32 c = crc ^ b;
        for (Int32 k = 0; k < 8; k++)
        {
            c = (c & 1U) != 0 ? (0xEDB88320U ^ (c >> 1)) : (c >> 1);
        }

        return c;
    }

    private static Byte Paeth(Byte a, Byte b, Byte c)
    {
        Int32 p = a + b - c;
        Int32 pa = Math.Abs(p - a);
        Int32 pb = Math.Abs(p - b);
        Int32 pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }

        return pb <= pc ? b : c;
    }

    private void InitFonts()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        IntPtr lib = IntPtr.Zero;
        if (NativeLinuxInterop.FT_Init_FreeType(&lib) != 0)
        {
            return;
        }

        _ftLib = lib;
        _faces[0] = LoadFirstFace(["/usr/share/fonts/dejavu/DejaVuSans.ttf"]);
        _faces[1] = LoadFirstFace(["/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"]);
        _faces[2] = LoadFirstFace(["/usr/share/fonts/dejavu/DejaVuSerif-Bold.ttf", "/usr/share/fonts/dejavu/DejaVuSerif.ttf"]);
        _faces[3] = LoadFirstFace(["/opt/lumos/fonts/fa7-free-regular.otf", "/opt/lumos/fonts/fa7-free-solid.otf"]);
        _faces[4] = LoadFirstFace(["/opt/lumos/fonts/fa7-free-solid.otf", "/opt/lumos/fonts/fa7-free-regular.otf"]);
        _faces[5] = LoadFirstFace(["/opt/lumos/fonts/fa7-free-brands.otf"]);
        _faces[6] = LoadFirstFace(["/usr/share/fonts/dejavu/DejaVuSans-ExtraLight.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"]);
        _faces[7] = LoadFirstFace(["/usr/share/fonts/dejavu/DejaVuSansMono.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf"]);

        if (_faces[1] == IntPtr.Zero) _faces[1] = _faces[0];
        if (_faces[2] == IntPtr.Zero) _faces[2] = _faces[1];
        if (_faces[3] == IntPtr.Zero) _faces[3] = _faces[0];
        if (_faces[4] == IntPtr.Zero) _faces[4] = _faces[3];
        if (_faces[5] == IntPtr.Zero) _faces[5] = _faces[3];
        if (_faces[6] == IntPtr.Zero) _faces[6] = _faces[0];
        if (_faces[7] == IntPtr.Zero) _faces[7] = _faces[0];
    }

    private IntPtr LoadFirstFace(String[] paths)
    {
        for (Int32 i = 0; i < paths.Length; i++)
        {
            if (!File.Exists(paths[i]))
            {
                continue;
            }

            IntPtr face = IntPtr.Zero;
            if (NativeLinuxInterop.FT_New_Face(_ftLib, paths[i], IntPtr.Zero, &face) == 0 && face != IntPtr.Zero)
            {
                return face;
            }
        }

        return IntPtr.Zero;
    }

    private ref CachedGlyph GetGlyph(Int32 cp, Int32 px, Int32 style, out Boolean found)
    {
        if (style < 0 || style >= _faces.Length)
        {
            style = 0;
        }

        // O(1) open-addressed hash table lookup (4096 slots, 8-step probe)
        Int32 h = ((cp * 73856093) ^ (px * 19349663) ^ (style * 83492791)) & GlyphCacheMask;
        Int32 freeSlot = -1;
        for (Int32 probe = 0; probe < 8; probe++)
        {
            Int32 idx = (h + probe) & GlyphCacheMask;
            if (_glyphs[idx].Used)
            {
                if (_glyphs[idx].Codepoint == cp && _glyphs[idx].PxSize == (UInt16)px && _glyphs[idx].Style == (Byte)style)
                {
                    found = true;
                    return ref _glyphs[idx];
                }
            }
            else
            {
                freeSlot = idx;
                break;
            }
        }

        IntPtr face = _faces[style];
        if (face != IntPtr.Zero && style == 3 && _faces[4] != IntPtr.Zero &&
            NativeLinuxInterop.FT_Get_Char_Index(face, (UIntPtr)cp) == 0 &&
            NativeLinuxInterop.FT_Get_Char_Index(_faces[4], (UIntPtr)cp) != 0)
        {
            face = _faces[4];
        }
        if (face != IntPtr.Zero && (style == 3 || style == 4) && _faces[5] != IntPtr.Zero &&
            NativeLinuxInterop.FT_Get_Char_Index(face, (UIntPtr)cp) == 0 &&
            NativeLinuxInterop.FT_Get_Char_Index(_faces[5], (UIntPtr)cp) != 0)
        {
            face = _faces[5];
        }

        if (face == IntPtr.Zero ||
            NativeLinuxInterop.FT_Set_Pixel_Sizes(face, 0, (UInt32)px) != 0 ||
            NativeLinuxInterop.FT_Load_Char(face, (UIntPtr)cp, NativeLinuxInterop.FT_LOAD_RENDER) != 0)
        {
            found = false;
            return ref _glyphs[0];
        }

        NativeLinuxInterop.FtFaceRecPrefix* faceRec = (NativeLinuxInterop.FtFaceRecPrefix*)face;
        NativeLinuxInterop.FtGlyphSlotRec* gs = faceRec->Glyph;
        if (gs == null)
        {
            found = false;
            return ref _glyphs[0];
        }

        Int32 slotIdx = freeSlot >= 0 ? freeSlot : h;
        ref CachedGlyph slot = ref _glyphs[slotIdx];
        slot.Codepoint = cp;
        slot.PxSize = (UInt16)px;
        slot.Style = (Byte)style;
        slot.Used = true;
        slot.Left = (Int16)gs->BitmapLeft;
        slot.Top = (Int16)gs->BitmapTop;
        slot.Advance = (Int16)((Int64)gs->Advance.X >> 6);
        slot.Bw = (UInt16)gs->Bitmap.Width;
        slot.Bh = (UInt16)gs->Bitmap.Rows;

        Int32 n = slot.Bw * slot.Bh;
        if (n > 0 && gs->Bitmap.Buffer != null)
        {
            Byte[] alpha = new Byte[n];
            Int32 pitch = gs->Bitmap.Pitch;
            for (Int32 r = 0; r < slot.Bh; r++)
            {
                Marshal.Copy((IntPtr)(gs->Bitmap.Buffer + (r * pitch)), alpha, r * slot.Bw, slot.Bw);
            }

            slot.Alpha = alpha;
        }
        else
        {
            slot.Alpha = null;
        }

        found = true;
        return ref slot;
    }

    public Int32 MeasureText(String text, Int32 px, Int32 style)
    {
        if (String.IsNullOrEmpty(text) || _faces[0] == IntPtr.Zero)
        {
            return 0;
        }

        Int32 pen = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            ref CachedGlyph g = ref GetGlyph(rune.Value, px, style, out Boolean ok);
            if (ok)
            {
                pen += g.Advance;
            }
        }

        return pen;
    }

    public Int32 DrawText(Int32 x, Int32 baselineY, String text, Int32 px, Int32 style, UInt32 col, Int32 maxW)
    {
        if (String.IsNullOrEmpty(text))
        {
            return 0;
        }

        UInt32 ca = (col >> 24) & 0xFFU;
        if (ca == 0)
        {
            return 0;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawText(x + _offX + _vecBaseX, baselineY + _offY + _vecBaseY, text, px, style, col, maxW);
            if (_vecRecordOnly)
            {
                if (_faces[0] == IntPtr.Zero) return Math.Min(maxW > 0 ? maxW : Int32.MaxValue, text.Length * Math.Max(4, (px * 6) / 10));
                Int32 vpen = 0;
                foreach (Rune rune in text.EnumerateRunes())
                {
                    ref CachedGlyph g = ref GetGlyph(rune.Value, px, style, out Boolean ok);
                    if (!ok) continue;
                    if (maxW > 0 && (vpen + g.Advance) > maxW) break;
                    vpen += g.Advance;
                }

                return vpen;
            }
        }

        if (_faces[0] == IntPtr.Zero)
        {
            return 0;
        }

        UInt32 sr = (col >> 16) & 0xFFU;
        UInt32 sg = (col >> 8) & 0xFFU;
        UInt32 sb = col & 0xFFU;
        Int32 tx = x + _offX;
        Int32 ty = baselineY + _offY;
        Int32 pen = tx;

        foreach (Rune rune in text.EnumerateRunes())
        {
            ref CachedGlyph g = ref GetGlyph(rune.Value, px, style, out Boolean ok);
            if (!ok)
            {
                continue;
            }

            if (maxW > 0 && (pen - tx + g.Advance) > maxW)
            {
                break;
            }

            if (g.Alpha is not null)
            {
                BlitGlyphAlpha(pen + g.Left, ty - g.Top, g.Bw, g.Bh, g.Alpha, sr, sg, sb, ca);
            }

            pen += g.Advance;
        }

        return pen - tx;
    }

    public Int32 DrawWrappedText(Int32 x, Int32 startBaselineY, String text, Int32 px, Int32 style, UInt32 col, Int32 maxW, Int32 lineHeight, Int32 maxLines)
    {
        if (String.IsNullOrEmpty(text) || maxLines <= 0)
        {
            return 0;
        }

        Int32 linesDrawn = 0;
        String[] paragraphs = text.Split('\n');
        for (Int32 p = 0; p < paragraphs.Length && linesDrawn < maxLines; p++)
        {
            String[] words = paragraphs[p].Split(' ');
            String current = String.Empty;
            for (Int32 w = 0; w < words.Length && linesDrawn < maxLines; w++)
            {
                String candidate = current.Length == 0 ? words[w] : $"{current} {words[w]}";
                if (current.Length > 0 && MeasureText(candidate, px, style) > maxW)
                {
                    DrawText(x, startBaselineY + (linesDrawn * lineHeight), current, px, style, col, maxW);
                    linesDrawn++;
                    current = words[w];
                }
                else
                {
                    current = candidate;
                }
            }

            if (current.Length > 0 && linesDrawn < maxLines)
            {
                DrawText(x, startBaselineY + (linesDrawn * lineHeight), current, px, style, col, maxW);
                linesDrawn++;
            }
        }

        return linesDrawn;
    }

    public void DrawGlyphCentered(Int32 cx, Int32 cy, Int32 codepoint, Int32 px, Int32 style, UInt32 col)
    {
        UInt32 ca = (col >> 24) & 0xFFU;
        if (ca == 0)
        {
            return;
        }

        if (_vecWriter is not null)
        {
            _vecWriter.WriteDrawGlyphCentered(cx + _offX + _vecBaseX, cy + _offY + _vecBaseY, codepoint, px, style, col);
            if (_vecRecordOnly) return;
        }

        ref CachedGlyph g = ref GetGlyph(codepoint, px, style, out Boolean ok);
        if (!ok || g.Alpha is null)
        {
            return;
        }

        UInt32 sr = (col >> 16) & 0xFFU;
        UInt32 sg = (col >> 8) & 0xFFU;
        UInt32 sb = col & 0xFFU;
        BlitGlyphAlpha(cx + _offX - (g.Bw / 2), cy + _offY - (g.Bh / 2), g.Bw, g.Bh, g.Alpha, sr, sg, sb, ca);
    }

    private void BlitGlyphAlpha(Int32 gx0, Int32 gy0, Int32 bw, Int32 bh, Byte[] alpha, UInt32 sr, UInt32 sg, UInt32 sb, UInt32 colAlpha)
    {
        for (Int32 row = 0; row < bh; row++)
        {
            Int32 yy = gy0 + row;
            if (yy < _clipY0 || yy >= _clipY1)
            {
                continue;
            }

            Int32 dstRow = yy * Width;
            Int32 aRow = row * bw;
            for (Int32 c = 0; c < bw; c++)
            {
                UInt32 a = alpha[aRow + c];
                if (a == 0)
                {
                    continue;
                }

                if (colAlpha < 255U)
                {
                    a = (a * colAlpha) >> 8;
                    if (a == 0)
                    {
                        continue;
                    }
                }

                Int32 xx = gx0 + c;
                if (xx < _clipX0 || xx >= _clipX1)
                {
                    continue;
                }

                if (a == 255U)
                {
                    _bb[dstRow + xx] = 0xFF000000U | (sr << 16) | (sg << 8) | sb;
                }
                else
                {
                    UInt32 d = _bb[dstRow + xx];
                    UInt32 ia = 255U - a;
                    UInt32 r = ((sr * a) + (((d >> 16) & 0xFFU) * ia)) >> 8;
                    UInt32 g = ((sg * a) + (((d >> 8) & 0xFFU) * ia)) >> 8;
                    UInt32 b = ((sb * a) + ((d & 0xFFU) * ia)) >> 8;
                    _bb[dstRow + xx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_ownsRenderBackend)
        {
            _renderBackend.Dispose();
            _ownsRenderBackend = false;
        }

        if (_pp0Map != null)
        {
            NativeLinuxInterop.Munmap(_pp0Map, (UIntPtr)4096);
            _pp0Map = null;
        }

        if (_fbMap != null)
        {
            NativeLinuxInterop.Munmap(_fbMap, _fbSize);
            _fbMap = null;
        }

        if (_fbFd >= 0)
        {
            NativeLinuxInterop.Close(_fbFd);
            _fbFd = -1;
        }
    }
}
