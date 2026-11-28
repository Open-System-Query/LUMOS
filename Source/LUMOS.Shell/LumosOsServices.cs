using System.Diagnostics;
using LUMOS.Core;

namespace LUMOS.Shell;

/// <summary>
/// Concrete OS implementations of all 12 LUMOS.Sdk service interfaces, backed by
/// real Linux hardware (sysfs, IIO, ALSA/Audio HAL, V4L2/CAMSS, DRM/GPU, WPE WebKit, Wi-Fi/BT).
/// </summary>
internal sealed class LumosOsAppContext : ILumosAppContext
{
    public ILumosBatteryService Battery { get; }
    public ILumosSensorService Sensors { get; }
    public ILumosLocationService Location { get; }
    public ILumosGpuService Gpu { get; }
    public ILumosAudioService Audio { get; }
    public ILumosCameraService Camera { get; }
    public ILumosFmRadioService FmRadio { get; }
    public ILumosNetworkService Network { get; }
    public ILumosWebViewService WebView { get; }
    public ILumosStorageService Storage { get; }
    public ILumosDisplayService Display { get; }
    public ILumosSystemService System { get; }

    public LumosOsAppContext(LiteShellRuntime rt)
    {
        Battery = new BatteryServiceImpl(rt);
        Sensors = new SensorServiceImpl();
        Location = new LocationServiceImpl();
        Gpu = new GpuServiceImpl(rt);
        Audio = new AudioServiceImpl(rt);
        Camera = new CameraServiceImpl();
        FmRadio = new FmRadioServiceImpl(rt);
        Network = new NetworkServiceImpl(rt);
        WebView = new WebViewServiceImpl();
        Storage = new StorageServiceImpl(rt);
        Display = new DisplayServiceImpl(rt);
        System = new SystemServiceImpl(rt);
    }

    private sealed class BatteryServiceImpl(LiteShellRuntime rt) : ILumosBatteryService
    {
        public BatteryInfoSnapshot ReadSnapshot() => new(
            Percent: rt.BatteryPercent,
            Millivolts: rt.BatteryMillivolts,
            CurrentMa: rt.BatteryCurrentMa,
            IsCharging: rt.BatteryCharging,
            UsbPowerOnline: rt.UsbPowerOnline,
            BatterySaverEnabled: rt.BatterySaverEnabled,
            BatterySaverThresholdPercent: rt.BatterySaverThresholdPercent,
            VadcSysfsDir: LumosHardwareSensors.FindVadcDir());

        public void SetBatterySaverEnabled(Boolean enabled, Boolean isAuto = false) =>
            rt.SetBatterySaverEnabled(enabled, isAuto);
    }

    private sealed class SensorServiceImpl : ILumosSensorService
    {
        public void RequestRefresh() => LumosHardwareSensors.RequestAsyncSnapshotRefresh();
        public HardwareSensorsSnapshot ReadSnapshot() => LumosHardwareSensors.GetCachedSnapshotOrDefault();
        public String DegreesToCardinal(Double degrees) => LumosHardwareSensors.DegreesToCardinal(degrees);
    }

    private sealed class LocationServiceImpl : ILumosLocationService
    {
        private const String LocationCfgPath = "/data/lumos/location.cfg";
        private const String XtraCachePath = "/data/lumos/xtra2.bin";
        private const String XtraRunPath = "/run/wpo-xtra2.bin";

        private readonly Object _sync = new();
        private LocationFix _lastFix = new(false, 0, 0, 0, 0, 0, 0, "None", DateTime.MinValue, 0, "Idle");
        private Boolean _isEnabled = LoadPersistedEnabled();
        private Int64 _lastGnssStartReqMs;
        private Int64 _lastXtraTryMs;
        private Boolean _xtraInFlight;

        public Boolean HasHardwareGnss =>
            OperatingSystem.IsLinux() &&
            (File.Exists("/dev/gnss0") || File.Exists("/dev/gps0") ||
             File.Exists("/run/wpo-modem-gps.txt") || Directory.Exists("/sys/class/remoteproc"));

        public Boolean IsEnabled
        {
            get
            {
                lock (_sync) return _isEnabled;
            }
        }

        public void SetEnabled(Boolean enabled)
        {
            lock (_sync)
            {
                _isEnabled = enabled;
                if (!enabled)
                {
                    _lastFix = new LocationFix(false, 0, 0, 0, 0, 0, 0, "Off", DateTime.UtcNow, 0, "Off");
                }
                else
                {
                    _lastFix = _lastFix with { EngineStatus = "Starting" };
                }
            }

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    Directory.CreateDirectory("/data/lumos");
                    File.WriteAllText(LocationCfgPath, enabled ? "1\n" : "0\n");
                }
                catch { }

                try
                {
                    File.WriteAllText("/run/wpo-req", enabled ? "gps start\n" : "gps stop\n");
                }
                catch { }
            }

            if (enabled)
            {
                _lastGnssStartReqMs = Environment.TickCount64;
                EnsureXtra2InBackground();
            }
        }

        private static Boolean LoadPersistedEnabled()
        {
            try
            {
                if (OperatingSystem.IsLinux() && File.Exists(LocationCfgPath))
                {
                    String v = File.ReadAllText(LocationCfgPath).Trim();
                    if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            catch { }

            return true;
        }

        public LocationFix ReadLastFix()
        {
            lock (_sync) return _lastFix;
        }

        public void RequestRefresh()
        {
            if (!IsEnabled)
            {
                lock (_sync)
                {
                    _lastFix = new LocationFix(false, 0, 0, 0, 0, 0, 0, "Off", DateTime.UtcNow, 0, "Off");
                }

                return;
            }

            Int32 svCount = 0;
            String engineState = "Idle";
            String svDetail = String.Empty;
            String xtraDetail = String.Empty;
            Boolean modemOffline = false;

            // 1. Parse live hardware GNSS telemetry (/run/wpo-modem-gps.txt)
            try
            {
                if (File.Exists("/run/wpo-modem-gps.txt"))
                {
                    String txt = File.ReadAllText("/run/wpo-modem-gps.txt");
                    if (txt.Contains("MPSS=offline", StringComparison.OrdinalIgnoreCase)) modemOffline = true;
                    foreach (String raw in txt.Split('\n'))
                    {
                        String line = raw.Trim();
                        if (line.StartsWith("GPS:", StringComparison.Ordinal))
                        {
                            Int32 svIdx = line.IndexOf("SVs=", StringComparison.Ordinal);
                            if (svIdx >= 0)
                            {
                                String sub = line[(svIdx + 4)..];
                                Int32 sp = sub.IndexOf(' ');
                                if (Int32.TryParse(sp > 0 ? sub[..sp] : sub, out Int32 sv)) svCount = sv;
                            }

                            Int32 engIdx = line.IndexOf("engine=", StringComparison.Ordinal);
                            if (engIdx >= 0)
                            {
                                String sub = line[(engIdx + 7)..];
                                Int32 sp = sub.IndexOf(' ');
                                engineState = sp > 0 ? sub[..sp] : sub;
                            }
                            else if (line.Contains("FIX", StringComparison.Ordinal))
                            {
                                engineState = "FIX-3D";
                            }
                        }
                        else if (line.StartsWith("SVs:", StringComparison.Ordinal))
                        {
                            svDetail = line[4..].Trim();
                        }
                        else if (line.StartsWith("XTRA=", StringComparison.Ordinal))
                        {
                            xtraDetail = line.Trim();
                        }
                    }
                }
            }
            catch { }

            // 2. Automatically start hardware GNSS daemon if enabled and engine is idle/off
            Int64 now = Environment.TickCount64;
            if (OperatingSystem.IsLinux() &&
                (modemOffline || engineState.Equals("IDLE", StringComparison.OrdinalIgnoreCase) || engineState.StartsWith("OFF", StringComparison.OrdinalIgnoreCase)) &&
                (now - _lastGnssStartReqMs > 15000))
            {
                _lastGnssStartReqMs = now;
                try { File.WriteAllText("/run/wpo-req", "gps start\n"); } catch { }
            }

            // Keep Qualcomm XTRA2 satellite ephemeris fresh in background (speeds up indoor/outdoor GNSS lock!)
            EnsureXtra2InBackground();

            String hint = !String.IsNullOrEmpty(svDetail)
                ? (!String.IsNullOrEmpty(xtraDetail) ? $"{svDetail} · {xtraDetail}" : svDetail)
                : xtraDetail;

            // 3. Read true hardware GNSS 3D/2D fix from /run/wpo-location.cfg (NEVER substitute an inaccurate ISP city IP!)
            Boolean gotHardwareFix = false;
            try
            {
                if (File.Exists("/run/wpo-location.cfg"))
                {
                    String[] parts = File.ReadAllText("/run/wpo-location.cfg").Trim().Split(',');
                    if (parts.Length >= 2 &&
                        Double.TryParse(parts[0], global::System.Globalization.CultureInfo.InvariantCulture, out Double lat) &&
                        Double.TryParse(parts[1], global::System.Globalization.CultureInfo.InvariantCulture, out Double lon) &&
                        (Math.Abs(lat) > 0.0001 || Math.Abs(lon) > 0.0001))
                    {
                        Double acc = parts.Length >= 3 && Double.TryParse(parts[2], global::System.Globalization.CultureInfo.InvariantCulture, out Double a) ? a : 25.0;
                        String rawSrc = parts.Length >= 4 && !String.IsNullOrWhiteSpace(parts[3]) ? parts[3] : "GPS";
                        String src = rawSrc.Equals("GNSS", StringComparison.OrdinalIgnoreCase) ? "GPS" : rawSrc;
                        Double alt = parts.Length >= 5 && Double.TryParse(parts[4], global::System.Globalization.CultureInfo.InvariantCulture, out Double al) ? al : 0.0;
                        Double spd = parts.Length >= 6 && Double.TryParse(parts[5], global::System.Globalization.CultureInfo.InvariantCulture, out Double sp) ? sp : 0.0;
                        Double brg = parts.Length >= 7 && Double.TryParse(parts[6], global::System.Globalization.CultureInfo.InvariantCulture, out Double br) ? br : 0.0;
                        if (parts.Length >= 8 && Int32.TryParse(parts[7], out Int32 sv)) svCount = Math.Max(svCount, sv);
                        lock (_sync)
                        {
                            _lastFix = new LocationFix(true, lat, lon, alt, acc, brg, spd, src, DateTime.UtcNow, svCount, engineState, hint);
                        }

                        gotHardwareFix = true;
                    }
                }
            }
            catch { }

            if (!gotHardwareFix)
            {
                lock (_sync)
                {
                    _lastFix = new LocationFix(false, 0, 0, 0, 0, 0, 0, "GPS", DateTime.UtcNow, svCount, engineState, hint);
                }
            }
        }

        private void EnsureXtra2InBackground()
        {
            if (!OperatingSystem.IsLinux()) return;
            Int64 now = Environment.TickCount64;
            if (_xtraInFlight || (now - _lastXtraTryMs < 300_000 && _lastXtraTryMs != 0)) return;

            try
            {
                // If we already cached fresh XTRA2 (<12h old), stage into /run/wpo-xtra2.bin immediately
                if (File.Exists(XtraCachePath))
                {
                    FileInfo fi = new(XtraCachePath);
                    if (fi.Length >= 4096 && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalHours < 12.0)
                    {
                        if (!File.Exists(XtraRunPath))
                        {
                            File.Copy(XtraCachePath, XtraRunPath, overwrite: true);
                            try { File.WriteAllText("/run/wpo-req", "gps xtra\n"); } catch { }
                        }

                        return;
                    }
                }
            }
            catch { }

            _lastXtraTryMs = now;
            _xtraInFlight = true;
            ThreadPool.QueueUserWorkItem(_ => DownloadXtra2Async());
        }

        private void DownloadXtra2Async()
        {
            try
            {
                using global::System.Net.Http.HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("LUMOS/1.0");
                Byte[] data = http.GetByteArrayAsync("https://xtrapath1.izatcloud.net/xtra2.bin").GetAwaiter().GetResult();
                if (data.Length >= 4096 && data.Length <= 131072)
                {
                    try
                    {
                        Directory.CreateDirectory("/data/lumos");
                        File.WriteAllBytes(XtraCachePath, data);
                    }
                    catch { }

                    File.WriteAllBytes(XtraRunPath, data);
                    try { File.WriteAllText("/run/wpo-req", "gps xtra\n"); } catch { }
                }
            }
            catch { }
            finally
            {
                _xtraInFlight = false;
            }
        }
    }

    private sealed class GpuServiceImpl(LiteShellRuntime rt) : ILumosGpuService
    {
        public LumosRenderBackendInfo ActiveRenderBackend => rt.Fb.RenderBackend.Info;

        public GpuInfoSnapshot ReadSnapshot()
        {
            LumosRenderBackendInfo info = rt.Fb.RenderBackend.Info;
            if (info.IsHardwareAccelerated)
            {
                return new GpuInfoSnapshot(
                    HasHardwareGpu: true,
                    RenderNodePath: info.DeviceNode,
                    DriverName: info.DriverName,
                    RendererName: info.RendererName,
                    OpenGlEsVersion: info.ApiVersion);
            }

            if (OperatingSystem.IsLinux())
            {
                for (Int32 idx = 128; idx <= 135; idx++)
                {
                    String node = $"/dev/dri/renderD{idx}";
                    if (!File.Exists(node)) continue;
                    String driver = "drm";
                    try
                    {
                        String uevent = $"/sys/class/drm/renderD{idx}/device/uevent";
                        if (File.Exists(uevent))
                        {
                            foreach (String line in File.ReadAllLines(uevent))
                            {
                                if (line.StartsWith("DRIVER=", StringComparison.Ordinal))
                                    driver = line[7..].Trim();
                            }
                        }
                    }
                    catch { }

                    return new GpuInfoSnapshot(true, node, driver, driver, "OpenGL ES 2.0");
                }
            }

            return new GpuInfoSnapshot(false, String.Empty, "software", "Software", "None");
        }
    }

    private sealed class AudioServiceImpl(LiteShellRuntime rt) : ILumosAudioService
    {
        public Int32 VolumePercent => rt.VolumePercent;
        public Boolean HasCaptureHardware => LumosAlsaAudioEngine.HasCaptureHardware();
        public Boolean IsHeadphonesSelected => LumosAlsaAudioEngine.IsHeadphonesSelected();
        public String ActiveOutputKey => LumosAlsaAudioEngine.GetActiveOutputKey();
        public String ActiveOutputLabel => LumosAlsaAudioEngine.GetActiveOutputShortLabel();
        public AudioHalProfile ActiveHalProfile => LumosAudioHal.ActiveProfile;

        public void SetAudioOutput(Boolean useHeadphones, Int32 volumePercent) =>
            rt.SelectAudioOutput(useHeadphones ? LumosAudioOutputStore.OutputHeadphones : LumosAudioOutputStore.OutputSpeaker);

        public void SetVolumeSliderBounds(Int32 x, Int32 y, Int32 w, Int32 h) =>
            rt.SetVolumeSliderBounds(x, y, w, h);

        public void SetMicCaptureGain(Int32 hwGainDb) =>
            LumosAlsaAudioEngine.SetMicCaptureGain(hwGainDb);

        public Int32 OpenCapturePcm(AudioMicProfile mic, Int32 hwGainDb, out Int32 actualHwChannels, out UInt32 periodFrames, out String usedDevice, out String diagnostic) =>
            LumosAlsaAudioEngine.OpenCapturePcm(mic, hwGainDb, out actualHwChannels, out periodFrames, out usedDevice, out diagnostic);

        public Int32 ReadCaptureFrames(Int32 pcmFd, Int16[] buffer, Int32 framesToRead, out Int32 lastErrno, Int32 channels = 1) =>
            LumosAlsaAudioEngine.ReadCaptureFrames(pcmFd, buffer, framesToRead, out lastErrno, channels);

        public void CloseCapturePcm(Int32 pcmFd) =>
            LumosAlsaAudioEngine.DropAndClosePcm(pcmFd);

        public Boolean WritePcm48kWav(String path, Int16[] samples, Int32 sampleCount, Int32 channels) =>
            LumosAlsaAudioEngine.WritePcm48kWav(path, samples, sampleCount, channels);

        public ILumosAudioPlayer CreatePlayer() => new LumosAlsaAudioEngine();
    }

    private sealed unsafe class CameraServiceImpl : ILumosCameraService
    {
        public Boolean HasTorch => LumosFlashlightController.HasHardwareFlashLed;
        public Boolean IsTorchOn => LumosFlashlightController.IsTorchOn();
        public void SetTorch(Boolean on, Int32 levelPct = 75) => LumosFlashlightController.SetTorch(on, levelPct);
        public void PulseCameraFlash(Int32 durationMs = 180) => LumosFlashlightController.PulseCameraFlash(durationMs);
        public List<CamssCameraEndpoint> DiscoverEndpoints() => LumosCamssPipeline.DiscoverCamssEndpoints();
        public CamssConfiguredPipeline? ConfigurePipeline(CamssCameraEndpoint endpoint, out String diagnostic) =>
            LumosCamssPipeline.ConfigureAndSelectPipeline(endpoint, out diagnostic);
        public Boolean TryQueryControl(String devPath, UInt32 ctrlId, out Int32 min, out Int32 max, out Int32 defVal) =>
            LumosCamssPipeline.TryQueryControl(devPath, ctrlId, out min, out max, out defVal);
        public Boolean TryGetControl(String devPath, UInt32 ctrlId, out Int32 value) =>
            LumosCamssPipeline.TryGetControl(devPath, ctrlId, out value);
        public Boolean TrySetControl(String devPath, UInt32 ctrlId, Int32 value) =>
            LumosCamssPipeline.TrySetControl(devPath, ctrlId, value);
        public Double AnalogueCodeToGain(Int32 code, Int32 m0, Int32 c0, Int32 m1, Int32 c1) =>
            LumosCamssPipeline.AnalogueCodeToGain(code, m0, c0, m1, c1);
        public Int32 GainToAnalogueCode(Double targetGain, Int32 m0, Int32 c0, Int32 m1, Int32 c1, Int32 minCode, Int32 maxCode) =>
            LumosCamssPipeline.GainToAnalogueCode(targetGain, m0, c0, m1, c1, minCode, maxCode);
        public Boolean IsBayerFormat(UInt32 pixelFormat) => LumosCamssPipeline.IsBayerFormat(pixelFormat);
        public RgbaImage? DecodeBayerToRgba(
            Byte* src, Int32 width, Int32 height, Int32 bytesPerLine, UInt32 pixFmt,
            Int32 rotCwDeg, Boolean mirrorX, Int32 stepQuads, Single zoomFactor, Double digitalBoost,
            CameraWhiteBalanceMode wbMode, CameraLensProfile lensProfile,
            Single spotNormX, Single spotNormY, ref Double awbR, ref Double awbB, out CamssFrameMetrics metrics) =>
            LumosCamssPipeline.DecodeBayerToRgba(
                src, width, height, bytesPerLine, pixFmt, rotCwDeg, mirrorX, stepQuads,
                zoomFactor, digitalBoost, wbMode, lensProfile, spotNormX, spotNormY,
                ref awbR, ref awbB, out metrics);
        public String FourCcToString(UInt32 fourcc) => LumosCamssPipeline.FourCcToString(fourcc);
        public void AppendCameraLog(String message) => LumosCamssPipeline.AppendCameraLog(message);
    }

    private sealed class FmRadioServiceImpl(LiteShellRuntime rt) : ILumosFmRadioService
    {
        public Boolean HasHardware => rt.FmHardwareReady;
        public Boolean IsPoweredOn => rt.FmRadio.ReadStatus().IsPoweredOn;
        public Boolean AllowWithoutHeadset
        {
            get => rt.FmRadio.AllowWithoutHeadset;
            set => rt.FmRadio.AllowWithoutHeadset = value;
        }
        public FmRadioStatus ReadStatus() => rt.FmRadio.ReadStatus();
        public Boolean SetPower(Boolean on)
        {
            Boolean ok = rt.FmRadio.SetPower(on);
            if (ok)
            {
                LumosFmAudioBridge.SyncState(on, LumosAlsaAudioEngine.GetActiveOutputKey(), () => rt.VolumePercent);
            }

            return ok;
        }
        public void Step(Double deltaMhz) => rt.FmRadio.Step(deltaMhz);
        public void Tune(Double frequencyMhz) => rt.FmRadio.Tune(frequencyMhz);
        public void Seek(Boolean up) => rt.FmRadio.Seek(up);
    }

    private sealed class NetworkServiceImpl(LiteShellRuntime rt) : ILumosNetworkService
    {
        public Boolean IsWifiEnabled => rt.WifiOn;
        public WifiLiveSnapshot ReadWifiSnapshot() => LumosWifiManager.ReadSnapshot();
        public BluetoothLiveSnapshot ReadBluetoothSnapshot() => LumosBluetoothManager.ReadSnapshot();
    }

    private sealed class WebViewServiceImpl : ILumosWebViewService
    {
        public Boolean IsWpeInstalled => LumosWpeEngine.IsRuntimeInstalled();
        public ILumosWebEngine CreateEngine() =>
            LumosWpeEngine.IsRuntimeInstalled()
                ? new LumosWpeEngine()
                : new LumosChromiumEngine(LumosChromiumEngine.DefaultPort);
    }

    private sealed class StorageServiceImpl(LiteShellRuntime rt) : ILumosStorageService
    {
        public Int64 FreeBytes => rt.FreeStorageBytes;
        public Int64 TotalBytes => rt.TotalStorageBytes;
        public LumosStartLayoutStore StartLayout => rt.StartLayout;
        public String GetAppDataDirectory(String appId)
        {
            String dir = Path.Combine("/data/lumos/apps", appId.ToLowerInvariant());
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
        public void SetCustomHeroPath(String path) => rt.SetCustomHeroPath(path);
    }

    private sealed class DisplayServiceImpl(LiteShellRuntime rt) : ILumosDisplayService
    {
        public FramebufferCanvas Canvas => rt.Fb;
        public ILumosRenderBackend RenderBackend => rt.Fb.RenderBackend;
        public Int32 NavBarHeight => rt.NavBarHeight;
        public Int32 AccentIndex => rt.AccentIdx;
        public Int32 LanguageIndex => rt.LangIdx;
        public Int32 KeyboardLayer => rt.KeyboardLayer;
        public KeyboardInteractionState KeyboardInteraction => rt.KbInteraction;
        public void ShowToast(String appId, String appName, String message) => rt.ShowAppToast(appId, appName, message);
    }

    private sealed class SystemServiceImpl(LiteShellRuntime rt) : ILumosSystemService
    {
        public LumosPermissionManager Permissions => rt.Permissions;
        public String? InitialSubArg => rt.InitialAppSubArg;
        public void RequestLaunchApp(String target) => rt.RequestLaunchApp(target);
        public void RequestCloseApp() => rt.RequestCloseStandaloneApp();

        public String RunShellCapture(String command, Int32 timeoutMs = 3000)
        {
            if (String.IsNullOrWhiteSpace(command)) return String.Empty;
            try
            {
                using Process p = new()
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "/bin/sh",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    }
                };
                p.StartInfo.ArgumentList.Add("-c");
                p.StartInfo.ArgumentList.Add(command);
                p.Start();
                String output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(timeoutMs);
                return output;
            }
            catch { return String.Empty; }
        }
    }
}
