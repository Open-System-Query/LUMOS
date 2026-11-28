namespace LUMOS.Sdk;

internal sealed unsafe class LumosSoftwareRenderLayer : ILumosRenderLayer
{
    private UInt32[] _pixels = [];

    public Int32 Width { get; private set; }
    public Int32 Height { get; private set; }
    public Boolean IsHardwareTexture => false;
    internal UInt32[] BufferData => _pixels;

    public LumosSoftwareRenderLayer(Int32 width, Int32 height)
    {
        EnsureCapacity(width, height);
    }

    private void EnsureCapacity(Int32 width, Int32 height)
    {
        Int32 w = Math.Max(0, width);
        Int32 h = Math.Max(0, height);
        Width = w;
        Height = h;
        Int32 need = w * h;
        if (_pixels.Length < need)
        {
            _pixels = new UInt32[need];
        }
    }

    public void UploadPixels(ReadOnlySpan<UInt32> pixels, Int32 width, Int32 height)
    {
        if (width <= 0 || height <= 0 || pixels.Length < width * height)
        {
            return;
        }

        EnsureCapacity(width, height);
        pixels[..(width * height)].CopyTo(_pixels);
    }

    public void UploadSubRect(ReadOnlySpan<UInt32> fullBuffer, Int32 fullWidth, Int32 fullHeight, Int32 sx, Int32 sy, Int32 sw, Int32 sh)
    {
        if (fullWidth <= 0 || fullHeight <= 0 || fullBuffer.Length < fullWidth * fullHeight || sw <= 0 || sh <= 0)
        {
            return;
        }

        Int32 x0 = Math.Clamp(sx, 0, fullWidth);
        Int32 y0 = Math.Clamp(sy, 0, fullHeight);
        Int32 cw = Math.Min(sw, fullWidth - x0);
        Int32 ch = Math.Min(sh, fullHeight - y0);
        if (cw <= 0 || ch <= 0)
        {
            return;
        }

        EnsureCapacity(cw, ch);
        Int64 rowBytes = (Int64)cw * 4L;
        fixed (UInt32* srcPtr = fullBuffer)
        fixed (UInt32* dstPtr = _pixels)
        {
            for (Int32 r = 0; r < ch; r++)
            {
                Buffer.MemoryCopy(
                    srcPtr + (((Int64)(y0 + r) * fullWidth) + x0),
                    dstPtr + ((Int64)r * cw),
                    rowBytes,
                    rowBytes);
            }
        }
    }

    public void Dispose()
    {
        _pixels = [];
        Width = 0;
        Height = 0;
    }
}

/// <summary>
/// Portable CPU fallback implementation of <see cref="ILumosRenderBackend"/>.
/// Used automatically when a device or emulator has no hardware GPU or OpenGL ES driver.
/// </summary>
public sealed unsafe class LumosSoftwareRenderBackend : ILumosRenderBackend
{
    private UInt32[] _ownedSurface = [];
    private UInt32[] _activeSurface = [];
    private Boolean _isDirectBound;
    private Int32 _clipX0;
    private Int32 _clipY0;
    private Int32 _clipX1;
    private Int32 _clipY1;

    public LumosRenderBackendInfo Info { get; } = new(
        Kind: LumosRenderBackendKind.Software,
        IsHardwareAccelerated: false,
        BackendName: "Software",
        DriverName: "software",
        RendererName: "Software",
        VendorName: "LUMOS",
        ApiVersion: "Software",
        DeviceNode: String.Empty,
        MaxTextureSize: 4096,
        SupportsPerspective3D: true,
        HasDirectScanout: false,
        MeasuredReadbackMs: 0.0,
        UsesGpuCompositor: false);

    public Int32 SurfaceWidth { get; private set; }
    public Int32 SurfaceHeight { get; private set; }

    public LumosSoftwareRenderBackend(Int32 width, Int32 height)
    {
        Resize(width, height);
    }

    public Boolean Resize(Int32 width, Int32 height)
    {
        Int32 w = Math.Max(1, width);
        Int32 h = Math.Max(1, height);
        SurfaceWidth = w;
        SurfaceHeight = h;
        Int32 need = w * h;
        if (!_isDirectBound || _activeSurface.Length != need)
        {
            _isDirectBound = false;
            if (_ownedSurface.Length != need)
            {
                _ownedSurface = new UInt32[need];
            }

            _activeSurface = _ownedSurface;
        }

        ResetClipRect();
        return true;
    }

    public void BindDirectTarget(UInt32[]? targetBuffer, Int32 width, Int32 height)
    {
        if (targetBuffer is not null && width > 0 && height > 0 && targetBuffer.Length >= width * height)
        {
            SurfaceWidth = width;
            SurfaceHeight = height;
            _activeSurface = targetBuffer;
            _isDirectBound = true;
            ResetClipRect();
        }
        else
        {
            _isDirectBound = false;
            Resize(Math.Max(1, SurfaceWidth), Math.Max(1, SurfaceHeight));
        }
    }

    public ILumosRenderLayer CreateLayer(Int32 width, Int32 height)
    {
        return new LumosSoftwareRenderLayer(width, height);
    }

    public void BeginFrame(Boolean clear = false, UInt32 clearColorArgb = 0xFF000000U)
    {
        ResetClipRect();
        if (clear && _activeSurface.Length >= SurfaceWidth * SurfaceHeight)
        {
            _activeSurface.AsSpan(0, SurfaceWidth * SurfaceHeight).Fill(clearColorArgb | 0xFF000000U);
        }
    }

    public void SetClipRect(Int32 x, Int32 y, Int32 width, Int32 height)
    {
        _clipX0 = Math.Clamp(x, 0, SurfaceWidth);
        _clipY0 = Math.Clamp(y, 0, SurfaceHeight);
        _clipX1 = Math.Clamp(x + Math.Max(0, width), _clipX0, SurfaceWidth);
        _clipY1 = Math.Clamp(y + Math.Max(0, height), _clipY0, SurfaceHeight);
    }

    public void ResetClipRect()
    {
        _clipX0 = 0;
        _clipY0 = 0;
        _clipX1 = SurfaceWidth;
        _clipY1 = SurfaceHeight;
    }

    public void DrawSolidRect(Int32 x, Int32 y, Int32 width, Int32 height, UInt32 argbColor)
    {
        if (width <= 0 || height <= 0 || _activeSurface.Length == 0)
        {
            return;
        }

        Int32 x0 = Math.Max(_clipX0, x);
        Int32 y0 = Math.Max(_clipY0, y);
        Int32 x1 = Math.Min(_clipX1, x + width);
        Int32 y1 = Math.Min(_clipY1, y + height);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        UInt32 a = (argbColor >> 24) & 0xFFU;
        if (a == 0U)
        {
            return;
        }

        if (a == 255U)
        {
            Int32 cnt = x1 - x0;
            for (Int32 yy = y0; yy < y1; yy++)
            {
                _activeSurface.AsSpan((yy * SurfaceWidth) + x0, cnt).Fill(argbColor);
            }

            return;
        }

        UInt32 ia = 256U - a;
        UInt32 sRbA = ((((argbColor >> 16) & 0xFFU) * a) << 16) | ((argbColor & 0xFFU) * a);
        UInt32 sGA = (((argbColor >> 8) & 0xFFU) * a) << 8;
        fixed (UInt32* dstBase = _activeSurface)
        {
            for (Int32 yy = y0; yy < y1; yy++)
            {
                UInt32* row = dstBase + ((Int64)yy * SurfaceWidth);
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

    public void DrawRectOutline(Int32 x, Int32 y, Int32 width, Int32 height, Int32 thickness, UInt32 argbColor)
    {
        Int32 t = Math.Max(1, thickness);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        DrawSolidRect(x, y, width, t, argbColor);
        DrawSolidRect(x, y + height - t, width, t, argbColor);
        DrawSolidRect(x, y + t, t, Math.Max(0, height - (t * 2)), argbColor);
        DrawSolidRect(x + width - t, y + t, t, Math.Max(0, height - (t * 2)), argbColor);
    }

    public void DrawLayerQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Single shade = 1.0f,
        Byte dimAlpha = 0,
        UInt32 dimColorRgb = 0x080A10U,
        Boolean bilinear = false)
    {
        if (layer is not LumosSoftwareRenderLayer swLayer ||
            swLayer.Width <= 0 || swLayer.Height <= 0 ||
            srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0 ||
            _activeSurface.Length == 0)
        {
            return;
        }

        Int32 x0 = Math.Max(_clipX0, dstX);
        Int32 y0 = Math.Max(_clipY0, dstY);
        Int32 x1 = Math.Min(_clipX1, dstX + dstW);
        Int32 y1 = Math.Min(_clipY1, dstY + dstH);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        Int32 lw = swLayer.Width;
        Int32 lh = swLayer.Height;
        UInt32 shade256 = (UInt32)Math.Clamp((Int32)MathF.Round(shade * 256.0f), 0, 256);
        Boolean unscaled = srcW == dstW && srcH == dstH;
        Boolean unmodified = shade256 >= 255U && dimAlpha == 0;

        UInt32 da = dimAlpha;
        UInt32 ida = 256U - da;
        UInt32 dimR = (dimColorRgb >> 16) & 0xFFU;
        UInt32 dimG = (dimColorRgb >> 8) & 0xFFU;
        UInt32 dimB = dimColorRgb & 0xFFU;
        UInt32 addRb = ((dimR * da) << 16) | (dimB * da);
        UInt32 addG = (dimG * da) << 8;

        fixed (UInt32* srcPtr = swLayer.BufferData)
        fixed (UInt32* dstPtr = _activeSurface)
        {
            if (unscaled && unmodified)
            {
                Int32 copyW = x1 - x0;
                Int32 sxBase = srcX + (x0 - dstX);
                if (sxBase >= 0 && sxBase + copyW <= lw)
                {
                    if (copyW == lw && copyW == SurfaceWidth && x0 == 0 && sxBase == 0)
                    {
                        Int32 srcStartY = Math.Clamp(srcY + (y0 - dstY), 0, lh);
                        Int32 maxRows = Math.Min(y1 - y0, lh - srcStartY);
                        if (maxRows > 0)
                        {
                            Int64 totalBytes = (Int64)maxRows * copyW * 4L;
                            Buffer.MemoryCopy(
                                srcPtr + ((Int64)srcStartY * lw),
                                dstPtr + ((Int64)y0 * SurfaceWidth),
                                totalBytes,
                                totalBytes);
                            return;
                        }
                    }

                    Int64 rowBytes = (Int64)copyW * 4L;
                    for (Int32 yy = y0; yy < y1; yy++)
                    {
                        Int32 sy = Math.Clamp(srcY + (yy - dstY), 0, lh - 1);
                        Buffer.MemoryCopy(
                            srcPtr + (((Int64)sy * lw) + sxBase),
                            dstPtr + (((Int64)yy * SurfaceWidth) + x0),
                            rowBytes,
                            rowBytes);
                    }

                    return;
                }
            }

            if (unscaled && shade256 >= 255U && da > 0)
            {
                Int32 sxBase = srcX + (x0 - dstX);
                Int32 cnt = x1 - x0;
                if (sxBase >= 0 && sxBase + cnt <= lw)
                {
                    Int32 n4 = cnt & ~3;
                    for (Int32 yy = y0; yy < y1; yy++)
                    {
                        Int32 sy = Math.Clamp(srcY + (yy - dstY), 0, lh - 1);
                        UInt32* sRow = srcPtr + (((Int64)sy * lw) + sxBase);
                        UInt32* dRow = dstPtr + (((Int64)yy * SurfaceWidth) + x0);
                        Int32 i = 0;
                        for (; i < n4; i += 4)
                        {
                            UInt32 c0 = sRow[i];
                            dRow[i] = 0xFF000000U | (((((c0 & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU) | (((((c0 & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U);
                            UInt32 c1 = sRow[i + 1];
                            dRow[i + 1] = 0xFF000000U | (((((c1 & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU) | (((((c1 & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U);
                            UInt32 c2 = sRow[i + 2];
                            dRow[i + 2] = 0xFF000000U | (((((c2 & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU) | (((((c2 & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U);
                            UInt32 c3 = sRow[i + 3];
                            dRow[i + 3] = 0xFF000000U | (((((c3 & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU) | (((((c3 & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U);
                        }

                        for (; i < cnt; i++)
                        {
                            UInt32 c = sRow[i];
                            dRow[i] = 0xFF000000U | (((((c & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU) | (((((c & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U);
                        }
                    }

                    return;
                }
            }

            Int32 stepX = (Int32)(((Int64)srcW << 16) / dstW);
            Int32 stepY = (Int32)(((Int64)srcH << 16) / dstH);
            for (Int32 yy = y0; yy < y1; yy++)
            {
                Int32 sy = Math.Clamp(srcY + (Int32)(((Int64)(yy - dstY) * stepY) >> 16), 0, lh - 1);
                UInt32* sRow = srcPtr + ((Int64)sy * lw);
                UInt32* dRow = dstPtr + ((Int64)yy * SurfaceWidth);
                for (Int32 xx = x0; xx < x1; xx++)
                {
                    Int32 sx = Math.Clamp(srcX + (Int32)(((Int64)(xx - dstX) * stepX) >> 16), 0, lw - 1);
                    UInt32 p = sRow[sx] | 0xFF000000U;
                    if (shade256 < 255U)
                    {
                        UInt32 rb = (((p & 0x00FF00FFU) * shade256) >> 8) & 0x00FF00FFU;
                        UInt32 g = (((p & 0x0000FF00U) * shade256) >> 8) & 0x0000FF00U;
                        p = 0xFF000000U | rb | g;
                    }

                    if (da > 0)
                    {
                        UInt32 rb = ((((p & 0x00FF00FFU) * ida) + addRb) >> 8) & 0x00FF00FFU;
                        UInt32 g = ((((p & 0x0000FF00U) * ida) + addG) >> 8) & 0x0000FF00U;
                        p = 0xFF000000U | rb | g;
                    }

                    dRow[xx] = p;
                }
            }
        }
    }

    public void DrawLayerPerspectiveQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Int32 yTiltPx,
        Single shade = 1.0f)
    {
        if (layer is not LumosSoftwareRenderLayer swLayer ||
            swLayer.Width <= 0 || swLayer.Height <= 0 ||
            srcW <= 0 || srcH <= 0 || dstW <= 1 || dstH <= 1 ||
            _activeSurface.Length == 0)
        {
            return;
        }

        Int32 lw = swLayer.Width;
        Int32 lh = swLayer.Height;
        Int32 clampSx = Math.Clamp(srcX, 0, lw - 1);
        Int32 clampSy = Math.Clamp(srcY, 0, lh - 1);
        Int32 clampSw = Math.Min(srcW, lw - clampSx);
        Int32 clampSh = Math.Min(srcH, lh - clampSy);
        if (clampSw <= 0 || clampSh <= 0)
        {
            return;
        }

        Int32 xStart = Math.Max(_clipX0, dstX);
        Int32 xEnd = Math.Min(_clipX1, dstX + dstW);
        if (xStart >= xEnd)
        {
            return;
        }

        Int32 spanW = xEnd - xStart;
        UInt32 shade256 = (UInt32)Math.Clamp((Int32)MathF.Round(shade * 256.0f), 32, 256);
        Int32 stepX = (Int32)(((Int64)clampSw << 16) / dstW);
        Int32 invDstW = Math.Max(1, dstW - 1);

        Int32* colSrcX = stackalloc Int32[spanW];
        Int32* colTops = stackalloc Int32[spanW];
        Int32* colBots = stackalloc Int32[spanW];
        Int32* colStepY = stackalloc Int32[spanW];
        Int32 minY = Int32.MaxValue;
        Int32 maxY = Int32.MinValue;

        for (Int32 i = 0; i < spanW; i++)
        {
            Int32 dxLocal = (xStart + i) - dstX;
            Int32 sc = clampSx + (Int32)(((Int64)dxLocal * stepX) >> 16);
            if (sc >= lw) sc = lw - 1;
            colSrcX[i] = sc;

            Int32 taper = (yTiltPx * dxLocal) / invDstW;
            Int32 top = dstY + taper;
            Int32 h = dstH - (taper * 2);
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

        fixed (UInt32* sBase = swLayer.BufferData)
        fixed (UInt32* dBase = _activeSurface)
        {
            if (shade256 >= 254U)
            {
                for (Int32 yy = yStart; yy < yEnd; yy++)
                {
                    UInt32* dRow = dBase + ((Int64)yy * SurfaceWidth) + xStart;
                    for (Int32 i = 0; i < spanW; i++)
                    {
                        Int32 top = colTops[i];
                        if (yy < top || yy >= colBots[i]) continue;
                        Int32 srcRow = clampSy + (Int32)(((Int64)(yy - top) * colStepY[i]) >> 16);
                        if (srcRow >= lh) srcRow = lh - 1;
                        dRow[i] = sBase[((Int64)srcRow * lw) + colSrcX[i]];
                    }
                }
            }
            else
            {
                for (Int32 yy = yStart; yy < yEnd; yy++)
                {
                    UInt32* dRow = dBase + ((Int64)yy * SurfaceWidth) + xStart;
                    for (Int32 i = 0; i < spanW; i++)
                    {
                        Int32 top = colTops[i];
                        if (yy < top || yy >= colBots[i]) continue;
                        Int32 srcRow = clampSy + (Int32)(((Int64)(yy - top) * colStepY[i]) >> 16);
                        if (srcRow >= lh) srcRow = lh - 1;
                        UInt32 p = sBase[((Int64)srcRow * lw) + colSrcX[i]];
                        UInt32 rb = (((p & 0x00FF00FFU) * shade256) >> 8) & 0x00FF00FFU;
                        UInt32 g = (((p & 0x0000FF00U) * shade256) >> 8) & 0x0000FF00U;
                        dRow[i] = 0xFF000000U | rb | g;
                    }
                }
            }
        }
    }

    public Boolean EndFrameToBuffer(
        Span<UInt32> dstArgb,
        Int32 dstWidth,
        Int32 dstHeight,
        Int32 dirtyX = 0,
        Int32 dirtyY = 0,
        Int32 dirtyW = -1,
        Int32 dirtyH = -1)
    {
        if (dstWidth != SurfaceWidth || dstHeight != SurfaceHeight || dstArgb.Length < SurfaceWidth * SurfaceHeight)
        {
            return false;
        }

        // Zero-copy fast path: already composited directly into dstArgb!
        fixed (UInt32* srcBase = _activeSurface)
        fixed (UInt32* dstBase = dstArgb)
        {
            if (srcBase == dstBase)
            {
                return true;
            }

            Int32 rx = Math.Clamp(dirtyX, 0, SurfaceWidth);
            Int32 ry = Math.Clamp(dirtyY, 0, SurfaceHeight);
            Int32 rw = dirtyW < 0 ? (SurfaceWidth - rx) : Math.Min(dirtyW, SurfaceWidth - rx);
            Int32 rh = dirtyH < 0 ? (SurfaceHeight - ry) : Math.Min(dirtyH, SurfaceHeight - ry);
            if (rw <= 0 || rh <= 0)
            {
                return true;
            }

            if (rx == 0 && rw == SurfaceWidth)
            {
                Int64 bytes = (Int64)rh * SurfaceWidth * 4L;
                Int64 off = (Int64)ry * SurfaceWidth;
                Buffer.MemoryCopy(srcBase + off, dstBase + off, bytes, bytes);
            }
            else
            {
                Int64 rowBytes = (Int64)rw * 4L;
                for (Int32 y = ry; y < ry + rh; y++)
                {
                    Int64 off = ((Int64)y * SurfaceWidth) + rx;
                    Buffer.MemoryCopy(srcBase + off, dstBase + off, rowBytes, rowBytes);
                }
            }
        }

        return true;
    }

    public void Dispose()
    {
        _ownedSurface = [];
        _activeSurface = [];
        _isDirectBound = false;
    }
}
