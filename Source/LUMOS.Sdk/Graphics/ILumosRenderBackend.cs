namespace LUMOS.Sdk;

/// <summary>
/// Active rendering backend implementation selected at runtime by LUMOS.
/// </summary>
public enum LumosRenderBackendKind
{
    Software = 0,
    OpenGlEs = 1
}

/// <summary>
/// Runtime description of the active LUMOS rendering backend.
/// Populated dynamically from the active GPU driver or software fallback with no hardcoded device names.
/// </summary>
public sealed record LumosRenderBackendInfo(
    LumosRenderBackendKind Kind,
    Boolean IsHardwareAccelerated,
    String BackendName,
    String DriverName,
    String RendererName,
    String VendorName,
    String ApiVersion,
    String DeviceNode,
    Int32 MaxTextureSize,
    Boolean SupportsPerspective3D,
    Boolean HasDirectScanout = false,
    Double MeasuredReadbackMs = 0.0,
    Boolean UsesGpuCompositor = false)
{
    public String DisplaySummary => IsHardwareAccelerated
        ? $"{ApiVersion} · {RendererName}"
        : "Software";
}

/// <summary>
/// Persistent, backend-managed 2D image or layer surface (GPU texture when hardware-accelerated,
/// or packed ARGB8888 RAM buffer when running on the software backend).
/// </summary>
public interface ILumosRenderLayer : IDisposable
{
    Int32 Width { get; }
    Int32 Height { get; }
    Boolean IsHardwareTexture { get; }
    void UploadPixels(ReadOnlySpan<UInt32> pixels, Int32 width, Int32 height);
    void UploadSubRect(ReadOnlySpan<UInt32> fullBuffer, Int32 fullWidth, Int32 fullHeight, Int32 sx, Int32 sy, Int32 sw, Int32 sh);
}

/// <summary>
/// Generic, hardware-agnostic 2D/2.5D rendering and compositing backend.
/// Applications and the shell interact exclusively through this contract regardless of whether
/// the device provides a high-end GPU, an entry-level OpenGL ES 2.0 GPU, or CPU-only software rendering.
/// </summary>
public unsafe interface ILumosRenderBackend : IDisposable
{
    LumosRenderBackendInfo Info { get; }
    Int32 SurfaceWidth { get; }
    Int32 SurfaceHeight { get; }

    /// <summary>Initializes or resizes the primary compositing surface.</summary>
    Boolean Resize(Int32 width, Int32 height);

    /// <summary>Creates a reusable layer or sprite surface owned by this backend.</summary>
    ILumosRenderLayer CreateLayer(Int32 width, Int32 height);

    /// <summary>Begins a composited frame, optionally clearing the surface.</summary>
    void BeginFrame(Boolean clear = false, UInt32 clearColorArgb = 0xFF000000U);

    /// <summary>
    /// Optional zero-copy hint binding the destination ARGB8888 backbuffer for direct compositing
    /// when rendering to a memory-backed display target.
    /// </summary>
    void BindDirectTarget(UInt32[]? targetBuffer, Int32 width, Int32 height) { }

    /// <summary>Sets the active clip rectangle in logical surface coordinates.</summary>
    void SetClipRect(Int32 x, Int32 y, Int32 width, Int32 height);

    /// <summary>Resets clipping to the full surface bounds.</summary>
    void ResetClipRect();

    /// <summary>Draws a solid or alpha-blended rectangle.</summary>
    void DrawSolidRect(Int32 x, Int32 y, Int32 width, Int32 height, UInt32 argbColor);

    /// <summary>Draws a rectangular outline of the specified pixel thickness.</summary>
    void DrawRectOutline(Int32 x, Int32 y, Int32 width, Int32 height, Int32 thickness, UInt32 argbColor);

    /// <summary>
    /// Draws a sub-rectangle of <paramref name="layer"/> into a destination rectangle with optional
    /// bilinear filtering, lighting shade (0..1), and dim overlay blend.
    /// </summary>
    void DrawLayerQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Single shade = 1.0f,
        Byte dimAlpha = 0,
        UInt32 dimColorRgb = 0x080A10U,
        Boolean bilinear = false);

    /// <summary>
    /// Draws a sub-rectangle of <paramref name="layer"/> with true projective 3D horizontal
    /// perspective hinge foreshortening and shading.
    /// </summary>
    void DrawLayerPerspectiveQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Int32 yTiltPx,
        Single shade = 1.0f);

    /// <summary>
    /// Completes the composited frame and resolves pixels into <paramref name="dstArgb"/>
    /// (native 0xAARRGGBB), optionally transferring only the specified dirty rectangle.
    /// </summary>
    Boolean EndFrameToBuffer(
        Span<UInt32> dstArgb,
        Int32 dstWidth,
        Int32 dstHeight,
        Int32 dirtyX = 0,
        Int32 dirtyY = 0,
        Int32 dirtyW = -1,
        Int32 dirtyH = -1);
}

/// <summary>
/// Selects the best available rendering backend automatically for the current platform and hardware:
/// hardware OpenGL ES 2.0+ via DRM/GBM/EGL when a real GPU is available, or the software backend otherwise.
/// Controlled uniformly via LUMOS_RENDER_BACKEND=auto|gpu|software and optional LUMOS_DRM_NODE.
/// </summary>
public static class LumosRenderBackendFactory
{
    public static ILumosRenderBackend CreateDefault(Int32 width, Int32 height, out String diagnostic)
    {
        String mode = (Environment.GetEnvironmentVariable("LUMOS_RENDER_BACKEND") ?? "auto").Trim().ToLowerInvariant();
        if (mode == "software" || mode == "cpu" || mode == "sw")
        {
            diagnostic = "LUMOS_RENDER_BACKEND=software requested; using software backend.";
            return new LumosSoftwareRenderBackend(width, height);
        }

        if (OperatingSystem.IsLinux())
        {
            if (LumosEglGlesRenderBackend.TryCreate(width, height, out LumosEglGlesRenderBackend? gles, out String glesDiag) && gles is not null)
            {
                diagnostic = glesDiag;
                return gles;
            }

            diagnostic = $"Hardware GPU unavailable ({glesDiag}); using software backend.";
            return new LumosSoftwareRenderBackend(width, height);
        }

        diagnostic = "Non-Linux host; using software backend.";
        return new LumosSoftwareRenderBackend(width, height);
    }

    public static ILumosRenderBackend CreateSoftware(Int32 width, Int32 height)
    {
        return new LumosSoftwareRenderBackend(width, height);
    }
}
