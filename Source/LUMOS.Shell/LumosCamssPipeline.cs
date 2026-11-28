using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LUMOS.Core;

namespace LUMOS.Shell;
using static LUMOS.Sdk.V4l2Abi;

/// <summary>
/// Pure .NET 11 NativeAOT Linux Media Controller + V4L2 Subdev + Qualcomm MSM8974 CAMSS
/// pipeline configurator and real-time MIPI RAW10P / RAW12P / RAW10 / RAW8 Bayer ISP demosaicer
/// (black-level subtraction, gray-world AWB, sRGB gamma LUT, auto-exposure/gain control).
/// </summary>
internal static unsafe class LumosCamssPipeline
{
    private sealed class MediaEntityInfo
    {
        public UInt32 Id;
        public String Name = String.Empty;
        public UInt16 Pads;
        public UInt16 Links;
        public String DevNodePath = String.Empty;
        public List<MediaLinkDesc> OutLinks = [];
    }

    private static readonly Byte[] SrgbLut10 = BuildSrgbLut10();
    private static readonly Byte[] HdrLut10 = BuildHdrLut10();
    private static readonly Byte[] NoirLut10 = BuildNoirLut10();

    private static Byte[] BuildSrgbLut10()
    {
        Byte[] lut = new Byte[1024];
        for (Int32 i = 0; i < 1024; i++)
        {
            Double norm = i / 1023.0;
            // Subtle natural highlight roll-off + authentic sRGB transfer curve
            Double knee = norm > 0.78 ? (0.78 + ((norm - 0.78) * 0.68 / (0.22 + ((norm - 0.78) * 0.68))) * 0.22) : norm;
            Double gamma = knee <= 0.0031308 ? (12.92 * knee) : ((1.055 * Math.Pow(knee, 1.0 / 2.32)) - 0.055);
            lut[i] = (Byte)Math.Clamp((Int32)Math.Round(gamma * 255.0), 0, 255);
        }

        return lut;
    }

    private static Byte[] BuildHdrLut10()
    {
        Byte[] lut = new Byte[1024];
        for (Int32 i = 0; i < 1024; i++)
        {
            Double norm = i / 1023.0;
            // HDR tone-map: strong shadow lift + smooth highlight preservation
            Double mapped = (norm * 1.65) / (1.0 + (norm * 0.65));
            Double gamma = mapped <= 0.0031308 ? (12.92 * mapped) : ((1.055 * Math.Pow(mapped, 1.0 / 2.45)) - 0.055);
            lut[i] = (Byte)Math.Clamp((Int32)Math.Round(gamma * 255.0), 0, 255);
        }

        return lut;
    }

    private static Byte[] BuildNoirLut10()
    {
        Byte[] lut = new Byte[1024];
        for (Int32 i = 0; i < 1024; i++)
        {
            Double norm = i / 1023.0;
            Double gamma = norm <= 0.0031308 ? (12.92 * norm) : ((1.055 * Math.Pow(norm, 1.0 / 2.35)) - 0.055);
            // Gentle monochrome S-curve contrast
            Double s = gamma * gamma * (3.0 - (2.0 * gamma));
            Double blend = (gamma * 0.45) + (s * 0.55);
            lut[i] = (Byte)Math.Clamp((Int32)Math.Round(blend * 255.0), 0, 255);
        }

        return lut;
    }

    public static List<CamssCameraEndpoint> DiscoverCamssEndpoints()
    {
        List<CamssCameraEndpoint> endpoints = [];
        if (!OperatingSystem.IsLinux() || !File.Exists("/dev/media0"))
        {
            return endpoints;
        }

        Dictionary<UInt32, MediaEntityInfo> graph = ReadMediaGraph("/dev/media0");
        if (graph.Count == 0)
        {
            return endpoints;
        }

        // Find every SMIA++/CCS pixel_array entity and trace its hardware links to msm_csiphy{N}
        foreach (MediaEntityInfo ent in graph.Values)
        {
            if (!ent.Name.Contains("pixel_array", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Follow actual media graph links first (pixel_array -> binner -> scaler -> msm_csiphyN),
            // falling back to exact role-token replacement ("st-karma pixel_array 0-0010" -> "st-karma binner 0-0010").
            MediaEntityInfo? binner = FindLinkedEntityContains(graph, ent.Id, "binner")
                                      ?? FindSiblingSensorEntity(graph, ent.Name, "binner");
            MediaEntityInfo? scaler = (binner is not null ? FindLinkedEntityContains(graph, binner.Id, "scaler") : null)
                                      ?? FindLinkedEntityContains(graph, ent.Id, "scaler")
                                      ?? FindSiblingSensorEntity(graph, ent.Name, "scaler");
            MediaEntityInfo sensorSrc = scaler ?? binner ?? ent;
            String sensorLabel = BuildSensorLabel(ent.Name);

            MediaEntityInfo? csiphy = FindLinkedEntity(graph, sensorSrc.Id, "msm_csiphy")
                                      ?? (binner is not null ? FindLinkedEntity(graph, binner.Id, "msm_csiphy") : null)
                                      ?? FindLinkedEntity(graph, ent.Id, "msm_csiphy");
            if (csiphy is null)
            {
                AppendCameraLog($"Discover skip '{ent.Name}': no msm_csiphy link from '{sensorSrc.Name}' (binner='{binner?.Name ?? "none"}', scaler='{scaler?.Name ?? "none"}')");
                continue;
            }

            Int32 phyIdx = ParseTrailingIndex(csiphy.Name, 0);
            Int32 csidIdx = phyIdx; // RM-940: csiphy0 -> csid0 (Rear), csiphy2 -> csid2 (Front)
            Int32 rdiIdx = phyIdx == 0 ? 0 : 1;

            MediaEntityInfo? csid = FindEntityExact(graph, $"msm_csid{csidIdx}");
            MediaEntityInfo? ispif = FindEntityExact(graph, $"msm_ispif{csidIdx}");
            MediaEntityInfo? vfeRdi = FindEntityExact(graph, $"msm_vfe0_rdi{rdiIdx}");
            MediaEntityInfo? video = vfeRdi is not null ? FindLinkedEntity(graph, vfeRdi.Id, "msm_vfe0_video") : null;
            video ??= FindEntityExact(graph, $"msm_vfe0_video{rdiIdx}");

            if (csid is null || ispif is null || vfeRdi is null || video is null || String.IsNullOrEmpty(video.DevNodePath))
            {
                AppendCameraLog($"Discover skip '{ent.Name}': incomplete CAMSS path phy={phyIdx} csid={csid?.Name ?? "null"} ispif={ispif?.Name ?? "null"} vfe={vfeRdi?.Name ?? "null"} video={video?.DevNodePath ?? "null"}");
                continue;
            }

            Boolean isFront = phyIdx != 0 ||
                              ent.Name.Contains("0-0037", StringComparison.OrdinalIgnoreCase) ||
                              ent.Name.Contains("6a30", StringComparison.OrdinalIgnoreCase);

            String displayName = isFront ? "Front Camera (1.2 MP)" : "Rear Camera (20 MP)";
            AppendCameraLog($"Discover OK: {displayName} ({ent.Name} -> {binner?.Name ?? "-"} -> {scaler?.Name ?? "-"} -> {csiphy.Name} -> {csid.Name} -> {ispif.Name} -> {vfeRdi.Name} -> {video.DevNodePath})");
            endpoints.Add(new CamssCameraEndpoint(
                IsFrontFacing: isFront,
                DisplayName: displayName,
                SensorLabel: sensorLabel,
                VideoDevicePath: video.DevNodePath,
                CsiphyIndex: phyIdx,
                CsidIndex: csidIdx,
                VfeRdiIndex: rdiIdx,
                PixelArrayEntityId: ent.Id,
                PixelArrayDevPath: ent.DevNodePath,
                BinnerEntityId: binner?.Id ?? 0,
                BinnerDevPath: binner?.DevNodePath ?? String.Empty,
                ScalerEntityId: scaler?.Id ?? 0,
                ScalerDevPath: scaler?.DevNodePath ?? String.Empty,
                SourceEntityId: sensorSrc.Id,
                SourceDevPath: sensorSrc.DevNodePath,
                CsiphyEntityId: csiphy.Id,
                CsiphyDevPath: csiphy.DevNodePath,
                CsidEntityId: csid.Id,
                CsidDevPath: csid.DevNodePath,
                IspifEntityId: ispif.Id,
                IspifDevPath: ispif.DevNodePath,
                VfeRdiEntityId: vfeRdi.Id,
                VfeRdiDevPath: vfeRdi.DevNodePath,
                VideoEntityId: video.Id));
        }

        return endpoints;
    }

    public static CamssConfiguredPipeline? ConfigureAndSelectPipeline(CamssCameraEndpoint ep, out String diagnostic)
    {
        diagnostic = String.Empty;
        Int32 mfd = NativeLinuxInterop.Open("/dev/media0", NativeLinuxInterop.O_RDWR);
        if (mfd < 0)
        {
            diagnostic = "Could not open /dev/media0";
            return null;
        }

        try
        {
            Dictionary<UInt32, MediaEntityInfo> graph = ReadMediaGraphFd(mfd);

            // 1. Disable all non-immutable data links across CSIPHY/CSID/ISPIF/VFE so only the active lens routes
            foreach (MediaEntityInfo ent in graph.Values)
            {
                if (!ent.Name.StartsWith("msm_", StringComparison.Ordinal))
                {
                    continue;
                }

                for (Int32 i = 0; i < ent.OutLinks.Count; i++)
                {
                    MediaLinkDesc lnk = ent.OutLinks[i];
                    if ((lnk.Flags & MEDIA_LNK_FL_IMMUTABLE) != 0 || (lnk.Flags & MEDIA_LNK_FL_ENABLED) == 0)
                    {
                        continue;
                    }

                    lnk.Flags &= ~MEDIA_LNK_FL_ENABLED;
                    NativeLinuxInterop.Ioctl(mfd, MEDIA_IOC_SETUP_LINK, &lnk);
                }
            }

            // 2. Enable active chain: source -> csiphy -> csid -> ispif -> vfe_rdi
            if (!EnableLink(mfd, graph, ep.SourceEntityId, ep.CsiphyEntityId) ||
                !EnableLink(mfd, graph, ep.CsiphyEntityId, ep.CsidEntityId) ||
                !EnableLink(mfd, graph, ep.CsidEntityId, ep.IspifEntityId) ||
                !EnableLink(mfd, graph, ep.IspifEntityId, ep.VfeRdiEntityId))
            {
                diagnostic = $"Media link setup failed for {ep.SensorLabel}";
                return null;
            }
        }
        finally
        {
            NativeLinuxInterop.Close(mfd);
        }

        // 3. Query sensor pixel_array native dimensions and choose 32px-aligned crop/binning
        //    so VFE RDI frame-based DMA bytesperline is an exact multiple of 8 bytes (ZERO scanline shear!)
        StringBuilder log = new();
        log.AppendLine($"[{DateTime.Now:HH:mm:ss}] Configure {ep.DisplayName} ({ep.SensorLabel}) phy={ep.CsiphyIndex} csid={ep.CsidIndex} rdi={ep.VfeRdiIndex} video={ep.VideoDevicePath}");

        if (!GetSubdevFormat(ep.PixelArrayDevPath, 0, out V4l2MbusFrameFmt paFmt))
        {
            diagnostic = $"Subdev G_FMT failed on {ep.PixelArrayDevPath}";
            log.AppendLine($"  ERR: {diagnostic}");
            AppendCameraLog(log.ToString());
            return null;
        }

        UInt32 nativeW = paFmt.Width;
        UInt32 nativeH = paFmt.Height;
        if (TryGetSubdevSelection(ep.PixelArrayDevPath, 0, V4L2_SEL_TGT_NATIVE_SIZE, out UInt32 nw, out UInt32 nh))
        {
            nativeW = nw;
            nativeH = nh;
        }

        UInt32 activeW = nativeW;
        UInt32 activeH = nativeH;
        UInt32 activeCode = paFmt.Code;
        log.AppendLine($"  pixel_array native={nativeW}x{nativeH} fmt={paFmt.Width}x{paFmt.Height} code=0x{activeCode:X4}");

        // Choose a centered crop aligned to 64px (for 4x4/2x2 binning) or 32px (for 1x1)
        UInt32 cropW;
        UInt32 cropH;
        if (nativeW >= 3200)
        {
            // Rear 20 MP (5384x3752) -> 5376x3744 so 4x4 bin = 1344x936 (2016 B/line = 252*8B!)
            cropW = nativeW & ~63U;
            cropH = nativeH & ~63U;
        }
        else if (ep.IsFrontFacing && nativeW >= 1280 && nativeH >= 960)
        {
            // Front 1.2 MP (1412x1412) -> clean 4:3 HD 1280x960 (1600 B/line = 200*8B!)
            cropW = 1280;
            cropH = 960;
        }
        else
        {
            cropW = nativeW >= 64 ? (nativeW & ~31U) : nativeW;
            cropH = nativeH >= 4 ? (nativeH & ~3U) : nativeH;
        }

        Int32 cropLeft = (Int32)((nativeW - cropW) / 2U) & ~1;
        Int32 cropTop = (Int32)((nativeH - cropH) / 2U) & ~1;
        if (TrySetSubdevCrop(ep.PixelArrayDevPath, 0, cropLeft, cropTop, cropW, cropH, out UInt32 paCropW, out UInt32 paCropH))
        {
            activeW = paCropW;
            activeH = paCropH;
            log.AppendLine($"  pixel_array crop=({cropLeft},{cropTop}) {activeW}x{activeH}");
        }

        // Configure sensor binner (symmetric 2x2 binning on large sensors: 5376x3712 -> 2688x1856,
        // preserving exact natural aspect ratio and 8-byte VFE RDI DMA alignment)
        if (!String.IsNullOrEmpty(ep.BinnerDevPath))
        {
            UInt32 binDiv = activeW >= 1600 ? 2U : 1U;
            UInt32 targetW = (activeW / binDiv) & ~3U;
            UInt32 targetH = (activeH / binDiv) & ~3U;

            SetSubdevFormat(ep.BinnerDevPath, 0, activeW, activeH, activeCode);
            if (TrySetSubdevCompose(ep.BinnerDevPath, 0, targetW, targetH, out UInt32 outW, out UInt32 outH) &&
                outW >= 64 && outH >= 64)
            {
                activeW = outW;
                activeH = outH;
            }

            if (GetSubdevFormat(ep.BinnerDevPath, 1, out V4l2MbusFrameFmt binSrc) &&
                binSrc.Width >= 64 && binSrc.Height >= 64)
            {
                activeW = binSrc.Width;
                activeH = binSrc.Height;
                activeCode = binSrc.Code;
            }

            log.AppendLine($"  binner(div={binDiv}) out={activeW}x{activeH} code=0x{activeCode:X4}");
        }

        // Propagate 1:1 passthrough through sensor scaler (avoid S_SELECTION(COMPOSE) on SMIA++/CCS
        // scaler where ST-Karma SCALER_N_MIN=0 zeros out composed width!)
        if (!String.IsNullOrEmpty(ep.ScalerDevPath))
        {
            SetSubdevFormat(ep.ScalerDevPath, 0, activeW, activeH, activeCode);
            if (GetSubdevFormat(ep.ScalerDevPath, 1, out V4l2MbusFrameFmt scSrc) &&
                scSrc.Width >= 64 && scSrc.Height >= 64)
            {
                activeW = scSrc.Width;
                activeH = scSrc.Height;
                activeCode = scSrc.Code;
            }

            log.AppendLine($"  scaler out={activeW}x{activeH} code=0x{activeCode:X4}");
        }
        else if (GetSubdevFormat(ep.SourceDevPath, ep.SourceEntityId == ep.PixelArrayEntityId ? 0U : 1U, out V4l2MbusFrameFmt srcFmt))
        {
            activeW = srcFmt.Width;
            activeH = srcFmt.Height;
            activeCode = srcFmt.Code;
        }

        // Final 32px alignment guard on sensor source pad (CCS_PAD_SRC=1) so RAW10P/RAW12P BPL has zero padding
        if (ep.SourceEntityId != ep.PixelArrayEntityId && (activeW & 31U) != 0 && activeW > 64)
        {
            UInt32 alignedW = activeW & ~31U;
            UInt32 alignedH = activeH & ~1U;
            if (TrySetSubdevCrop(ep.SourceDevPath, 1, 0, 0, alignedW, alignedH, out UInt32 cW, out UInt32 cH))
            {
                activeW = cW;
                activeH = cH;
                if (GetSubdevFormat(ep.SourceDevPath, 1, out V4l2MbusFrameFmt postCrop))
                {
                    activeW = postCrop.Width;
                    activeH = postCrop.Height;
                    activeCode = postCrop.Code;
                }

                log.AppendLine($"  src pad1 32px-aligned crop -> {activeW}x{activeH}");
            }
        }

        // 4. Propagate exact width/height/mbus_code across CAMSS hardware blocks
        if (!SetSubdevFormat(ep.CsiphyDevPath, 0, activeW, activeH, activeCode) ||
            !SetSubdevFormat(ep.CsidDevPath, 0, activeW, activeH, activeCode) ||
            !SetSubdevFormat(ep.IspifDevPath, 0, activeW, activeH, activeCode) ||
            !SetSubdevFormat(ep.VfeRdiDevPath, 0, activeW, activeH, activeCode))
        {
            diagnostic = $"CAMSS subdev format mismatch ({activeW}x{activeH} 0x{activeCode:X4})";
            log.AppendLine($"  ERR: {diagnostic}");
            AppendCameraLog(log.ToString());
            return null;
        }

        UInt32 pixFmt = MbusToV4l2PixelFormat(activeCode);
        if (pixFmt == 0)
        {
            diagnostic = $"Unsupported mbus code 0x{activeCode:X4}";
            log.AppendLine($"  ERR: {diagnostic}");
            AppendCameraLog(log.ToString());
            return null;
        }

        // 5. Verify/apply V4L2 MPLANE format on the video node
        Int32 vfd = NativeLinuxInterop.Open(ep.VideoDevicePath, NativeLinuxInterop.O_RDWR | NativeLinuxInterop.O_NONBLOCK);
        if (vfd < 0)
        {
            diagnostic = $"Could not open {ep.VideoDevicePath}";
            log.AppendLine($"  ERR: {diagnostic} errno={Marshal.GetLastPInvokeError()}");
            AppendCameraLog(log.ToString());
            return null;
        }

        try
        {
            V4l2Format fmt = default;
            fmt.Type = V4L2_BUF_TYPE_VIDEO_CAPTURE_MPLANE;
            fmt.PixMp.Width = activeW;
            fmt.PixMp.Height = activeH;
            fmt.PixMp.PixelFormat = pixFmt;
            fmt.PixMp.Field = V4L2_FIELD_NONE;
            fmt.PixMp.NumPlanes = 1;
            if (NativeLinuxInterop.Ioctl(vfd, VIDIOC_S_FMT, &fmt) < 0)
            {
                diagnostic = $"VIDIOC_S_FMT failed on {ep.VideoDevicePath} ({activeW}x{activeH} {FourCcToString(pixFmt)})";
                log.AppendLine($"  ERR: {diagnostic} errno={Marshal.GetLastPInvokeError()}");
                AppendCameraLog(log.ToString());
                return null;
            }

            UInt32 bpl = fmt.PixMp.Plane0.BytesPerLine;
            UInt32 sz = fmt.PixMp.Plane0.SizeImage;
            String summary = $"{ep.DisplayName} · {fmt.PixMp.Width}×{fmt.PixMp.Height} {FourCcToString(fmt.PixMp.PixelFormat)}";
            log.AppendLine($"  OK S_FMT: {fmt.PixMp.Width}x{fmt.PixMp.Height} {FourCcToString(fmt.PixMp.PixelFormat)} bpl={bpl} sz={sz}");
            AppendCameraLog(log.ToString());
            return new CamssConfiguredPipeline(
                VideoDevicePath: ep.VideoDevicePath,
                PixelArrayDevPath: ep.PixelArrayDevPath,
                IsMultiPlanar: true,
                Width: fmt.PixMp.Width,
                Height: fmt.PixMp.Height,
                PixelFormat: fmt.PixMp.PixelFormat,
                BytesPerLine: bpl,
                SizeImage: sz,
                MbusCode: activeCode,
                Summary: summary);
        }
        finally
        {
            NativeLinuxInterop.Close(vfd);
        }
    }

    public static Boolean TryQueryControl(String devPath, UInt32 ctrlId, out Int32 min, out Int32 max, out Int32 defVal)
    {
        min = 0;
        max = 0;
        defVal = 0;
        if (String.IsNullOrEmpty(devPath)) return false;

        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2QueryCtrl qc = default;
            qc.Id = ctrlId;
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_QUERYCTRL, &qc) < 0) return false;
            min = qc.Minimum;
            max = qc.Maximum;
            defVal = qc.DefaultValue;
            return max > min;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    public static Boolean TryGetControl(String devPath, UInt32 ctrlId, out Int32 value)
    {
        value = 0;
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2Control ctrl = new() { Id = ctrlId };
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_G_CTRL, &ctrl) < 0) return false;
            value = ctrl.Value;
            return true;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    public static Boolean TrySetControl(String devPath, UInt32 ctrlId, Int32 value)
    {
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2Control ctrl = new() { Id = ctrlId, Value = value };
            return NativeLinuxInterop.Ioctl(fd, VIDIOC_S_CTRL, &ctrl) >= 0;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    /// <summary>
    /// Converts a SMIA++/CCS analogue gain register code into linear gain using exact sensor constants:
    /// gain = (m0 * code + c0) / (m1 * code + c1).
    /// </summary>
    internal static Double AnalogueCodeToGain(Int32 code, Int32 m0, Int32 c0, Int32 m1, Int32 c1)
    {
        Double den = (m1 * (Double)code) + c1;
        if (Math.Abs(den) < 1e-6) return 1.0;
        Double num = (m0 * (Double)code) + c0;
        Double g = num / den;
        return g > 0.25 ? g : 1.0;
    }

    /// <summary>
    /// Inverts the SMIA++/CCS rational gain equation to find the exact analogue gain code for a target linear gain.
    /// </summary>
    internal static Int32 GainToAnalogueCode(Double targetGain, Int32 m0, Int32 c0, Int32 m1, Int32 c1, Int32 minCode, Int32 maxCode)
    {
        Double g = Math.Max(1.0, targetGain);
        Double den = m0 - (g * m1);
        if (Math.Abs(den) < 1e-6)
        {
            return Math.Clamp(minCode, minCode, maxCode);
        }

        Double code = ((g * c1) - c0) / den;
        return Math.Clamp((Int32)Math.Round(code), minCode, maxCode);
    }

    public static Boolean IsBayerFormat(UInt32 fmt) => fmt switch
    {
        V4L2_PIX_FMT_SBGGR8 or V4L2_PIX_FMT_SGBRG8 or V4L2_PIX_FMT_SGRBG8 or V4L2_PIX_FMT_SRGGB8 or
        V4L2_PIX_FMT_SBGGR10 or V4L2_PIX_FMT_SGBRG10 or V4L2_PIX_FMT_SGRBG10 or V4L2_PIX_FMT_SRGGB10 or
        V4L2_PIX_FMT_SBGGR10P or V4L2_PIX_FMT_SGBRG10P or V4L2_PIX_FMT_SGRBG10P or V4L2_PIX_FMT_SRGGB10P or
        V4L2_PIX_FMT_SBGGR12P or V4L2_PIX_FMT_SGBRG12P or V4L2_PIX_FMT_SGRBG12P or V4L2_PIX_FMT_SRGGB12P => true,
        _ => false
    };

    /// <summary>
    /// High-speed Bayer ISP demosaic with true per-depth black level, 0/90/180/270 deg orientation,
    /// optional 2x quad subsampling for ultra-low-latency viewfinder, center-crop digital zoom,
    /// Gray-World / Kelvin White Balance, 3x3 fixed-point sRGB Color Correction Matrix (CCM),
    /// Camera Lens tone curves (Natural, Vivid, Nordic Noir, Warm Film, HDR Boost),
    /// spot-metering window, and real 32-bin luma histogram.
    /// </summary>
    private static readonly UInt32[]?[] PreviewPool = new UInt32[]?[3];
    private static Int32 _previewPoolSlot;

    public static RgbaImage? DecodeBayerToRgba(
        Byte* src,
        Int32 width,
        Int32 height,
        Int32 bytesPerLine,
        UInt32 pixFmt,
        Int32 rotCwDeg,
        Boolean mirrorX,
        Int32 stepQuads,
        Single zoomFactor,
        Double digitalBoost,
        CameraWhiteBalanceMode wbMode,
        CameraLensProfile lensProfile,
        Single spotNormX,
        Single spotNormY,
        ref Double awbR,
        ref Double awbB,
        out CamssFrameMetrics metrics)
    {
        Int32[] hist = new Int32[32];
        metrics = new CamssFrameMetrics(128.0, 128.0, 128.0, 128.0, 128.0, hist);
        if (src == null || width < 4 || height < 4 || width > 6000 || height > 6000)
        {
            return null;
        }

        Int32 step = Math.Clamp(stepQuads, 1, 4);
        Int32 totalQuadsW = width / 2;
        Int32 totalQuadsH = height / 2;
        Single zoom = Math.Clamp(zoomFactor, 1.0f, 4.0f);
        Int32 cropQuadsW = Math.Max(32, (Int32)MathF.Round(totalQuadsW / zoom));
        Int32 cropQuadsH = Math.Max(32, (Int32)MathF.Round(totalQuadsH / zoom));
        Int32 startQx = Math.Max(0, (totalQuadsW - cropQuadsW) / 2);
        Int32 startQy = Math.Max(0, (totalQuadsH - cropQuadsH) / 2);

        Int32 srcOutW = Math.Max(16, cropQuadsW / step);
        Int32 srcOutH = Math.Max(16, cropQuadsH / step);
        Int32 normRot = ((rotCwDeg % 360) + 360) % 360;
        Boolean swapAxes = normRot == 90 || normRot == 270;
        Int32 dstW = swapAxes ? srcOutH : srcOutW;
        Int32 dstH = swapAxes ? srcOutW : srcOutH;
        Int32 totalPixels = dstW * dstH;
        UInt32[] pixels;
        if (step >= 2)
        {
            Int32 slot = (_previewPoolSlot++) % PreviewPool.Length;
            UInt32[]? reused = PreviewPool[slot];
            if (reused is null || reused.Length != totalPixels)
            {
                reused = new UInt32[totalPixels];
                PreviewPool[slot] = reused;
            }

            pixels = reused;
        }
        else
        {
            pixels = new UInt32[totalPixels];
        }

        // Phase: 0=BGGR, 1=GBRG, 2=GRBG, 3=RGGB
        Int32 phase = pixFmt switch
        {
            V4L2_PIX_FMT_SBGGR8 or V4L2_PIX_FMT_SBGGR10 or V4L2_PIX_FMT_SBGGR10P or V4L2_PIX_FMT_SBGGR12P => 0,
            V4L2_PIX_FMT_SGBRG8 or V4L2_PIX_FMT_SGBRG10 or V4L2_PIX_FMT_SGBRG10P or V4L2_PIX_FMT_SGBRG12P => 1,
            V4L2_PIX_FMT_SGRBG8 or V4L2_PIX_FMT_SGRBG10 or V4L2_PIX_FMT_SGRBG10P or V4L2_PIX_FMT_SGRBG12P => 2,
            _ => 3
        };

        // Packing: 0=RAW8, 1=RAW10P (5B/4px), 2=RAW10 (16-bit LE), 3=RAW12P (3B/2px)
        Int32 pack = pixFmt switch
        {
            V4L2_PIX_FMT_SBGGR8 or V4L2_PIX_FMT_SGBRG8 or V4L2_PIX_FMT_SGRBG8 or V4L2_PIX_FMT_SRGGB8 => 0,
            V4L2_PIX_FMT_SBGGR10P or V4L2_PIX_FMT_SGBRG10P or V4L2_PIX_FMT_SGRBG10P or V4L2_PIX_FMT_SRGGB10P => 1,
            V4L2_PIX_FMT_SBGGR10 or V4L2_PIX_FMT_SGBRG10 or V4L2_PIX_FMT_SGRBG10 or V4L2_PIX_FMT_SRGGB10 => 2,
            _ => 3
        };

        Int32 stride = bytesPerLine > 0 ? bytesPerLine : pack switch
        {
            0 => width,
            1 => (width * 5) / 4,
            2 => width * 2,
            _ => (width * 3) / 2
        };

        // True per-depth black level in 10-bit working space:
        // ST-Karma RAW12P 12-bit pedestal = 64 -> 16 in 10-bit (NOT 64 which crushed shadows 4x!)
        // Skype_HD RAW10P 10-bit pedestal = 48 in 10-bit
        Int32 blackLevel = pack switch
        {
            0 => 16,
            3 => 16,
            _ => 48
        };

        // White balance channel multipliers (Kelvin presets or live Gray-World AWB)
        (Double wbR, Double wbB) = wbMode switch
        {
            CameraWhiteBalanceMode.Daylight => (1.58, 1.38),
            CameraWhiteBalanceMode.Cloudy => (1.76, 1.24),
            CameraWhiteBalanceMode.Tungsten => (1.16, 1.92),
            CameraWhiteBalanceMode.Fluorescent => (1.44, 1.66),
            _ => (awbR, awbB)
        };

        if (lensProfile == CameraLensProfile.WarmFilm)
        {
            wbR *= 1.12;
            wbB *= 0.88;
        }

        Double boost = Math.Clamp(digitalBoost, 0.25, 6.0);
        Int32 gR = Math.Clamp((Int32)Math.Round(wbR * boost * 256.0), 64, 2400);
        Int32 gG = Math.Clamp((Int32)Math.Round(1.0 * boost * 256.0), 64, 2400);
        Int32 gB = Math.Clamp((Int32)Math.Round(wbB * boost * 256.0), 64, 2400);

        // Fixed-point 3x3 sRGB Color Correction Matrix (scale = 256, row sum = 256)
        Int32 c00, c01, c02, c10, c11, c12, c20, c21, c22;
        Boolean isNoir = lensProfile == CameraLensProfile.NordicNoir;
        if (lensProfile == CameraLensProfile.Vivid)
        {
            c00 = 436; c01 = -132; c02 = -48;
            c10 = -66; c11 = 404;  c12 = -82;
            c20 = -20; c21 = -148; c22 = 424;
        }
        else
        {
            // Natural / WarmFilm / HDR Boost balanced sRGB matrix
            c00 = 388; c01 = -98;  c02 = -34;
            c10 = -50; c11 = 368;  c12 = -62;
            c20 = -14; c21 = -118; c22 = 388;
        }

        Byte[] lut = lensProfile switch
        {
            CameraLensProfile.HdrBoost => HdrLut10,
            CameraLensProfile.NordicNoir => NoirLut10,
            _ => SrgbLut10
        };

        Int32 spotCx = (Int32)Math.Round(Math.Clamp(spotNormX, 0.1f, 0.9f) * dstW);
        Int32 spotCy = (Int32)Math.Round(Math.Clamp(spotNormY, 0.1f, 0.9f) * dstH);
        Int32 spotRadX = Math.Max(16, dstW / 6);
        Int32 spotRadY = Math.Max(16, dstH / 6);

        Int64 sumR = 0;
        Int64 sumG = 0;
        Int64 sumB = 0;
        Int64 samples = 0;
        Int64 spotSum = 0;
        Int64 spotSamples = 0;

        fixed (UInt32* dstBase = pixels)
        fixed (Byte* lutPtr = lut)
        {
            IntPtr srcIntPtr = (IntPtr)src;
            IntPtr dstIntPtr = (IntPtr)dstBase;
            IntPtr lutIntPtr = (IntPtr)lutPtr;
            Int32 bands = srcOutH >= 128 ? Math.Clamp(Environment.ProcessorCount, 1, 4) : 1;
            Int64[] bSumR = new Int64[bands];
            Int64[] bSumG = new Int64[bands];
            Int64[] bSumB = new Int64[bands];
            Int64[] bSamples = new Int64[bands];
            Int64[] bSpotSum = new Int64[bands];
            Int64[] bSpotSamples = new Int64[bands];
            Int32[][] bHist = new Int32[bands][];
            for (Int32 bi = 0; bi < bands; bi++) bHist[bi] = new Int32[32];

            System.Threading.Tasks.Parallel.For(0, bands, band =>
            {
                Int32 yStart = (band * srcOutH) / bands;
                Int32 yEnd = ((band + 1) * srcOutH) / bands;
                Byte* pSrc = (Byte*)srcIntPtr;
                UInt32* pDst = (UInt32*)dstIntPtr;
                Byte* pLut = (Byte*)lutIntPtr;
                Int32[] lHist = bHist[band];
                Int64 lSumR = 0, lSumG = 0, lSumB = 0, lSamples = 0, lSpotSum = 0, lSpotSamples = 0;

                for (Int32 oy = yStart; oy < yEnd; oy++)
                {
                    Int32 qy = startQy + (oy * step);
                    Byte* r0 = pSrc + ((qy * 2) * stride);
                    Byte* r1 = pSrc + (((qy * 2) + 1) * stride);
                    Boolean sampleRow = (oy & 3) == 0;

                    for (Int32 ox = 0; ox < srcOutW; ox++)
                    {
                        Int32 qx = startQx + (ox * step);
                        Int32 p00, p01, p10, p11;

                        if (pack == 3) // MIPI RAW12P: 2 pixels in 3 bytes -> top 10 bits
                        {
                            Int32 b = qx * 3;
                            Byte l0 = r0[b + 2];
                            Byte l1 = r1[b + 2];
                            p00 = (r0[b] << 2) | ((l0 >> 2) & 3);
                            p01 = (r0[b + 1] << 2) | ((l0 >> 6) & 3);
                            p10 = (r1[b] << 2) | ((l1 >> 2) & 3);
                            p11 = (r1[b + 1] << 2) | ((l1 >> 6) & 3);
                        }
                        else if (pack == 1) // MIPI RAW10P: 4 pixels in 5 bytes
                        {
                            Int32 x0 = qx * 2;
                            Int32 g = (x0 >> 2) * 5;
                            Int32 sub = x0 & 2;
                            Byte lsb0 = r0[g + 4];
                            Byte lsb1 = r1[g + 4];
                            Int32 sh0 = sub * 2;
                            Int32 sh1 = (sub + 1) * 2;
                            p00 = (r0[g + sub] << 2) | ((lsb0 >> sh0) & 3);
                            p01 = (r0[g + sub + 1] << 2) | ((lsb0 >> sh1) & 3);
                            p10 = (r1[g + sub] << 2) | ((lsb1 >> sh0) & 3);
                            p11 = (r1[g + sub + 1] << 2) | ((lsb1 >> sh1) & 3);
                        }
                        else if (pack == 0) // RAW8 -> scale to 10-bit
                        {
                            Int32 x0 = qx * 2;
                            p00 = r0[x0] << 2;
                            p01 = r0[x0 + 1] << 2;
                            p10 = r1[x0] << 2;
                            p11 = r1[x0 + 1] << 2;
                        }
                        else // 16-bit LE RAW10
                        {
                            Int32 b = qx * 4;
                            p00 = (r0[b] | (r0[b + 1] << 8)) & 0x3FF;
                            p01 = (r0[b + 2] | (r0[b + 3] << 8)) & 0x3FF;
                            p10 = (r1[b] | (r1[b + 1] << 8)) & 0x3FF;
                            p11 = (r1[b + 2] | (r1[b + 3] << 8)) & 0x3FF;
                        }

                        Int32 r, gVal, bVal;
                        if (phase == 0) { bVal = p00; gVal = (p01 + p10) >> 1; r = p11; }
                        else if (phase == 1) { gVal = (p00 + p11) >> 1; bVal = p01; r = p10; }
                        else if (phase == 2) { gVal = (p00 + p11) >> 1; r = p01; bVal = p10; }
                        else { r = p00; gVal = (p01 + p10) >> 1; bVal = p11; }

                        r -= blackLevel; if (r < 0) r = 0;
                        gVal -= blackLevel; if (gVal < 0) gVal = 0;
                        bVal -= blackLevel; if (bVal < 0) bVal = 0;

                        Int32 dx, dy;
                        if (normRot == 90) { dx = (srcOutH - 1) - oy; dy = ox; }
                        else if (normRot == 270) { dx = oy; dy = (srcOutW - 1) - ox; }
                        else if (normRot == 180) { dx = (srcOutW - 1) - ox; dy = (srcOutH - 1) - oy; }
                        else { dx = ox; dy = oy; }

                        if (mirrorX) dx = (dstW - 1) - dx;

                        if (sampleRow && (ox & 3) == 0)
                        {
                            if (r < 920 && gVal < 920 && bVal < 920)
                            {
                                lSumR += r; lSumG += gVal; lSumB += bVal; lSamples++;
                            }

                            if (Math.Abs(dx - spotCx) <= spotRadX && Math.Abs(dy - spotCy) <= spotRadY)
                            {
                                lSpotSum += ((r * 77) + (gVal * 150) + (bVal * 29)) >> 8;
                                lSpotSamples++;
                            }
                        }

                        Int32 wr = (r * gR) >> 8;
                        Int32 wg = (gVal * gG) >> 8;
                        Int32 wb = (bVal * gB) >> 8;

                        UInt32 argb;
                        if (isNoir)
                        {
                            Int32 luma = ((wr * 97) + (wg * 128) + (wb * 31)) >> 8;
                            if (luma > 1023) luma = 1023;
                            Byte v = pLut[luma];
                            if (sampleRow && (ox & 3) == 0) lHist[v >> 3]++;
                            argb = 0xFF000000U | ((UInt32)v << 16) | ((UInt32)v << 8) | v;
                        }
                        else
                        {
                            Int32 cr = ((c00 * wr) + (c01 * wg) + (c02 * wb)) >> 8;
                            Int32 cg = ((c10 * wr) + (c11 * wg) + (c12 * wb)) >> 8;
                            Int32 cb = ((c20 * wr) + (c21 * wg) + (c22 * wb)) >> 8;
                            if (cr < 0) cr = 0; else if (cr > 1023) cr = 1023;
                            if (cg < 0) cg = 0; else if (cg > 1023) cg = 1023;
                            if (cb < 0) cb = 0; else if (cb > 1023) cb = 1023;
                            Byte outR = pLut[cr];
                            Byte outG = pLut[cg];
                            Byte outB = pLut[cb];
                            if (sampleRow && (ox & 3) == 0)
                            {
                                Int32 bin = ((outR * 77) + (outG * 150) + (outB * 29)) >> 11;
                                if (bin > 31) bin = 31;
                                lHist[bin]++;
                            }

                            argb = 0xFF000000U | ((UInt32)outR << 16) | ((UInt32)outG << 8) | outB;
                        }

                        pDst[(dy * dstW) + dx] = argb;
                    }
                }

                bSumR[band] = lSumR;
                bSumG[band] = lSumG;
                bSumB[band] = lSumB;
                bSamples[band] = lSamples;
                bSpotSum[band] = lSpotSum;
                bSpotSamples[band] = lSpotSamples;
            });

            for (Int32 bi = 0; bi < bands; bi++)
            {
                sumR += bSumR[bi];
                sumG += bSumG[bi];
                sumB += bSumB[bi];
                samples += bSamples[bi];
                spotSum += bSpotSum[bi];
                spotSamples += bSpotSamples[bi];
                for (Int32 k = 0; k < 32; k++) hist[k] += bHist[bi][k];
            }
        }

        Double avgR = 128.0;
        Double avgG = 128.0;
        Double avgB = 128.0;
        Double meanLuma10 = 128.0;
        if (samples > 0)
        {
            avgR = (Double)sumR / samples;
            avgG = (Double)sumG / samples;
            avgB = (Double)sumB / samples;
            meanLuma10 = (0.299 * avgR) + (0.587 * avgG) + (0.114 * avgB);
            if (wbMode == CameraWhiteBalanceMode.Auto && avgR > 6.0 && avgG > 6.0 && avgB > 6.0)
            {
                Double targetR = Math.Clamp(avgG / avgR, 0.72, 2.35);
                Double targetB = Math.Clamp(avgG / avgB, 0.72, 2.35);
                awbR = (awbR * 0.80) + (targetR * 0.20);
                awbB = (awbB * 0.80) + (targetB * 0.20);
            }
        }

        Double spotLuma = spotSamples > 0 ? ((Double)spotSum / spotSamples) : meanLuma10;
        metrics = new CamssFrameMetrics(meanLuma10, spotLuma, avgR, avgG, avgB, hist);
        return new RgbaImage(dstW, dstH, pixels);
    }

    public static UInt32 MbusToV4l2PixelFormat(UInt32 mbusCode) => mbusCode switch
    {
        MEDIA_BUS_FMT_SBGGR8_1X8 => V4L2_PIX_FMT_SBGGR8,
        MEDIA_BUS_FMT_SGBRG8_1X8 => V4L2_PIX_FMT_SGBRG8,
        MEDIA_BUS_FMT_SGRBG8_1X8 => V4L2_PIX_FMT_SGRBG8,
        MEDIA_BUS_FMT_SRGGB8_1X8 => V4L2_PIX_FMT_SRGGB8,
        MEDIA_BUS_FMT_SBGGR10_1X10 => V4L2_PIX_FMT_SBGGR10P,
        MEDIA_BUS_FMT_SGBRG10_1X10 => V4L2_PIX_FMT_SGBRG10P,
        MEDIA_BUS_FMT_SGRBG10_1X10 => V4L2_PIX_FMT_SGRBG10P,
        MEDIA_BUS_FMT_SRGGB10_1X10 => V4L2_PIX_FMT_SRGGB10P,
        MEDIA_BUS_FMT_SBGGR12_1X12 => V4L2_PIX_FMT_SBGGR12P,
        MEDIA_BUS_FMT_SGBRG12_1X12 => V4L2_PIX_FMT_SGBRG12P,
        MEDIA_BUS_FMT_SGRBG12_1X12 => V4L2_PIX_FMT_SGRBG12P,
        MEDIA_BUS_FMT_SRGGB12_1X12 => V4L2_PIX_FMT_SRGGB12P,
        _ => 0
    };

    public static String FourCcToString(UInt32 fourcc)
    {
        Char c0 = (Char)(fourcc & 0xFF);
        Char c1 = (Char)((fourcc >> 8) & 0xFF);
        Char c2 = (Char)((fourcc >> 16) & 0xFF);
        Char c3 = (Char)((fourcc >> 24) & 0xFF);
        return $"{c0}{c1}{c2}{c3}";
    }

    private static Dictionary<UInt32, MediaEntityInfo> ReadMediaGraph(String mediaPath)
    {
        Int32 fd = NativeLinuxInterop.Open(mediaPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return [];
        try
        {
            return ReadMediaGraphFd(fd);
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    private static Dictionary<UInt32, MediaEntityInfo> ReadMediaGraphFd(Int32 mfd)
    {
        Dictionary<UInt32, MediaEntityInfo> map = [];
        UInt32 nextId = MEDIA_ENT_ID_FLAG_NEXT;

        for (Int32 guard = 0; guard < 128; guard++)
        {
            MediaEntityDesc desc = default;
            desc.Id = nextId;
            if (NativeLinuxInterop.Ioctl(mfd, MEDIA_IOC_ENUM_ENTITIES, &desc) < 0)
            {
                break;
            }

            String name = ReadFixedAscii(desc.Name, 32);
            String devPath = ResolveCharDevNode(desc.DevMajor, desc.DevMinor);
            MediaEntityInfo info = new()
            {
                Id = desc.Id,
                Name = name,
                Pads = desc.Pads,
                Links = desc.Links,
                DevNodePath = devPath
            };

            if (desc.Pads > 0 || desc.Links > 0)
            {
                MediaPadDesc[] pads = desc.Pads > 0 ? new MediaPadDesc[desc.Pads] : [];
                MediaLinkDesc[] links = desc.Links > 0 ? new MediaLinkDesc[desc.Links] : [];
                fixed (MediaPadDesc* pPads = pads)
                fixed (MediaLinkDesc* pLinks = links)
                {
                    MediaLinksEnum le = default;
                    le.Entity = desc.Id;
                    le.Pads = pads.Length > 0 ? pPads : null;
                    le.Links = links.Length > 0 ? pLinks : null;
                    if (NativeLinuxInterop.Ioctl(mfd, MEDIA_IOC_ENUM_LINKS, &le) >= 0)
                    {
                        for (Int32 i = 0; i < links.Length; i++)
                        {
                            info.OutLinks.Add(links[i]);
                        }
                    }
                }
            }

            map[desc.Id] = info;
            nextId = desc.Id | MEDIA_ENT_ID_FLAG_NEXT;
        }

        return map;
    }

    private static Boolean EnableLink(Int32 mfd, Dictionary<UInt32, MediaEntityInfo> graph, UInt32 srcEntity, UInt32 sinkEntity)
    {
        if (!graph.TryGetValue(srcEntity, out MediaEntityInfo? ent))
        {
            return false;
        }

        for (Int32 i = 0; i < ent.OutLinks.Count; i++)
        {
            MediaLinkDesc lnk = ent.OutLinks[i];
            if (lnk.Sink.Entity != sinkEntity) continue;
            if ((lnk.Flags & MEDIA_LNK_FL_IMMUTABLE) != 0 || (lnk.Flags & MEDIA_LNK_FL_ENABLED) != 0)
            {
                return true;
            }

            lnk.Flags |= MEDIA_LNK_FL_ENABLED;
            return NativeLinuxInterop.Ioctl(mfd, MEDIA_IOC_SETUP_LINK, &lnk) >= 0;
        }

        return false;
    }

    private static Boolean GetSubdevFormat(String devPath, UInt32 pad, out V4l2MbusFrameFmt fmt)
    {
        fmt = default;
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2SubdevFormat sf = default;
            sf.Which = V4L2_SUBDEV_FORMAT_ACTIVE;
            sf.Pad = pad;
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_SUBDEV_G_FMT, &sf) < 0) return false;
            fmt = sf.Format;
            return true;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    private static Boolean SetSubdevFormat(String devPath, UInt32 pad, UInt32 width, UInt32 height, UInt32 code)
    {
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2SubdevFormat sf = default;
            sf.Which = V4L2_SUBDEV_FORMAT_ACTIVE;
            sf.Pad = pad;
            sf.Format.Width = width;
            sf.Format.Height = height;
            sf.Format.Code = code;
            sf.Format.Field = V4L2_FIELD_NONE;
            return NativeLinuxInterop.Ioctl(fd, VIDIOC_SUBDEV_S_FMT, &sf) >= 0;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    private static Boolean TryGetSubdevSelection(String devPath, UInt32 pad, UInt32 target, out UInt32 actualW, out UInt32 actualH)
    {
        actualW = 0;
        actualH = 0;
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2SubdevSelection sel = default;
            sel.Which = V4L2_SUBDEV_FORMAT_ACTIVE;
            sel.Pad = pad;
            sel.Target = target;
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_SUBDEV_G_SELECTION, &sel) < 0) return false;
            actualW = sel.Rect.Width;
            actualH = sel.Rect.Height;
            return actualW > 0 && actualH > 0;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    private static Boolean TrySetSubdevCrop(String devPath, UInt32 pad, Int32 left, Int32 top, UInt32 width, UInt32 height, out UInt32 actualW, out UInt32 actualH)
    {
        actualW = width;
        actualH = height;
        if (String.IsNullOrEmpty(devPath)) return false;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2SubdevSelection sel = default;
            sel.Which = V4L2_SUBDEV_FORMAT_ACTIVE;
            sel.Pad = pad;
            sel.Target = V4L2_SEL_TGT_CROP;
            sel.Rect.Left = left;
            sel.Rect.Top = top;
            sel.Rect.Width = width;
            sel.Rect.Height = height;
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_SUBDEV_S_SELECTION, &sel) < 0) return false;
            actualW = sel.Rect.Width;
            actualH = sel.Rect.Height;
            return actualW > 0 && actualH > 0;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    private static Boolean TrySetSubdevCompose(String devPath, UInt32 pad, UInt32 width, UInt32 height, out UInt32 actualW, out UInt32 actualH)
    {
        actualW = width;
        actualH = height;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0) return false;
        try
        {
            V4l2SubdevSelection sel = default;
            sel.Which = V4L2_SUBDEV_FORMAT_ACTIVE;
            sel.Pad = pad;
            sel.Target = V4L2_SEL_TGT_COMPOSE;
            sel.Rect.Left = 0;
            sel.Rect.Top = 0;
            sel.Rect.Width = width;
            sel.Rect.Height = height;
            if (NativeLinuxInterop.Ioctl(fd, VIDIOC_SUBDEV_S_SELECTION, &sel) < 0) return false;
            actualW = sel.Rect.Width;
            actualH = sel.Rect.Height;
            return actualW > 0 && actualH > 0;
        }
        finally
        {
            NativeLinuxInterop.Close(fd);
        }
    }

    public static void AppendCameraLog(String message)
    {
        if (!OperatingSystem.IsLinux()) return;
        Byte[] bytes = Encoding.UTF8.GetBytes(message.EndsWith('\n') ? message : (message + "\n"));
        Boolean wroteData = false;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            using FileStream fs = new("/data/lumos/camera.log", FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
            wroteData = true;
        }
        catch
        {
            // Fall back to tmpfs below if /data/lumos is unavailable or needs fsck.
        }

        if (!wroteData)
        {
            try
            {
                using FileStream fs = new("/tmp/lumos-camera.log", FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
            }
            catch { }
        }
    }

    internal static String BuildSensorLabel(String pixelArrayName)
    {
        String stripped = pixelArrayName.Replace("pixel_array", " ", StringComparison.OrdinalIgnoreCase);
        while (stripped.Contains("  ", StringComparison.Ordinal))
        {
            stripped = stripped.Replace("  ", " ", StringComparison.Ordinal);
        }

        return stripped.Trim();
    }

    internal static String ExpectedSiblingName(String pixelArrayName, String role)
    {
        return pixelArrayName.Replace("pixel_array", role, StringComparison.OrdinalIgnoreCase);
    }

    private static MediaEntityInfo? FindEntityExact(Dictionary<UInt32, MediaEntityInfo> graph, String name)
    {
        foreach (MediaEntityInfo ent in graph.Values)
        {
            if (String.Equals(ent.Name, name, StringComparison.Ordinal))
            {
                return ent;
            }
        }

        return null;
    }

    private static MediaEntityInfo? FindSiblingSensorEntity(Dictionary<UInt32, MediaEntityInfo> graph, String pixelArrayName, String role)
    {
        String expected = ExpectedSiblingName(pixelArrayName, role);
        foreach (MediaEntityInfo ent in graph.Values)
        {
            if (String.Equals(ent.Name, expected, StringComparison.OrdinalIgnoreCase))
            {
                return ent;
            }
        }

        return null;
    }

    private static MediaEntityInfo? FindLinkedEntityContains(Dictionary<UInt32, MediaEntityInfo> graph, UInt32 srcEntityId, String roleToken)
    {
        if (!graph.TryGetValue(srcEntityId, out MediaEntityInfo? src))
        {
            return null;
        }

        for (Int32 i = 0; i < src.OutLinks.Count; i++)
        {
            UInt32 sinkId = src.OutLinks[i].Sink.Entity;
            if (graph.TryGetValue(sinkId, out MediaEntityInfo? sink) &&
                sink.Name.Contains(roleToken, StringComparison.OrdinalIgnoreCase))
            {
                return sink;
            }
        }

        return null;
    }

    private static MediaEntityInfo? FindLinkedEntity(Dictionary<UInt32, MediaEntityInfo> graph, UInt32 srcEntityId, String targetPrefix)
    {
        if (!graph.TryGetValue(srcEntityId, out MediaEntityInfo? src))
        {
            return null;
        }

        for (Int32 i = 0; i < src.OutLinks.Count; i++)
        {
            UInt32 sinkId = src.OutLinks[i].Sink.Entity;
            if (graph.TryGetValue(sinkId, out MediaEntityInfo? sink) &&
                sink.Name.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return sink;
            }
        }

        return null;
    }

    private static Int32 ParseTrailingIndex(String name, Int32 fallback)
    {
        Int32 idx = name.Length - 1;
        while (idx >= 0 && Char.IsDigit(name[idx])) idx--;
        String digits = name[(idx + 1)..];
        return Int32.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsed) ? parsed : fallback;
    }

    private static String ResolveCharDevNode(UInt32 major, UInt32 minor)
    {
        if (major == 0) return String.Empty;
        try
        {
            String ueventPath = $"/sys/dev/char/{major}:{minor}/uevent";
            if (!File.Exists(ueventPath)) return String.Empty;
            String[] lines = File.ReadAllLines(ueventPath);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("DEVNAME=", StringComparison.Ordinal))
                {
                    String devName = lines[i]["DEVNAME=".Length..].Trim();
                    if (!String.IsNullOrEmpty(devName))
                    {
                        return $"/dev/{devName}";
                    }
                }
            }
        }
        catch { }

        return String.Empty;
    }

    private static String ReadFixedAscii(Byte* buf, Int32 maxLen)
    {
        Int32 len = 0;
        while (len < maxLen && buf[len] != 0) len++;
        return Encoding.ASCII.GetString(new ReadOnlySpan<Byte>(buf, len)).Trim();
    }
}
