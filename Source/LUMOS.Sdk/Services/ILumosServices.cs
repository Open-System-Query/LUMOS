using LUMOS.Core;

namespace LUMOS.Sdk;

/// <summary>OS Battery &amp; power management interface.</summary>
public interface ILumosBatteryService
{
    BatteryInfoSnapshot ReadSnapshot();
    void SetBatterySaverEnabled(Boolean enabled, Boolean isAuto = false);
}

/// <summary>OS Hardware sensor hub interface (accelerometer, gyro, magnetometer, light, proximity, barometer).</summary>
public interface ILumosSensorService
{
    void RequestRefresh();
    HardwareSensorsSnapshot ReadSnapshot();
    String DegreesToCardinal(Double degrees);
}

/// <summary>OS Location / GPS / GNSS positioning interface.</summary>
public interface ILumosLocationService
{
    Boolean HasHardwareGnss { get; }
    Boolean IsEnabled => true;
    void SetEnabled(Boolean enabled) { }
    LocationFix ReadLastFix();
    void RequestRefresh();
}

/// <summary>OS GPU / DRM hardware acceleration discovery interface.</summary>
public interface ILumosGpuService
{
    LumosRenderBackendInfo ActiveRenderBackend { get; }
    GpuInfoSnapshot ReadSnapshot();
}

/// <summary>Handle for an active audio playback instance created via ILumosAudioService.</summary>
public interface ILumosAudioPlayer : IDisposable
{
    Boolean IsPlaying { get; }
    Double ElapsedSeconds { get; }
    Double DurationSeconds { get; }
    Boolean StartWav(String path, Func<Int32> getVolumePercent);
    Boolean StartTestChime(Func<Int32> getVolumePercent);
    Boolean ConsumeNaturalCompletion();
    void Stop();
}

/// <summary>OS Audio HAL, ALSA playback/capture, and system output routing interface.</summary>
public interface ILumosAudioService
{
    Int32 VolumePercent { get; }
    Boolean HasCaptureHardware { get; }
    Boolean IsHeadphonesSelected { get; }
    String ActiveOutputKey { get; }
    String ActiveOutputLabel { get; }
    AudioHalProfile ActiveHalProfile { get; }
    void SetAudioOutput(Boolean useHeadphones, Int32 volumePercent);
    void SetVolumeSliderBounds(Int32 x, Int32 y, Int32 w, Int32 h);
    void SetMicCaptureGain(Int32 hwGainDb);
    Int32 OpenCapturePcm(AudioMicProfile mic, Int32 hwGainDb, out Int32 actualHwChannels, out UInt32 periodFrames, out String usedDevice, out String diagnostic);
    Int32 ReadCaptureFrames(Int32 pcmFd, Int16[] buffer, Int32 framesToRead, out Int32 lastErrno, Int32 channels = 1);
    void CloseCapturePcm(Int32 pcmFd);
    Boolean WritePcm48kWav(String path, Int16[] samples, Int32 sampleCount, Int32 channels);
    ILumosAudioPlayer CreatePlayer();
}

/// <summary>OS Camera V4L2/CAMSS ISP &amp; flashlight torch interface.</summary>
public unsafe interface ILumosCameraService
{
    Boolean HasTorch { get; }
    Boolean IsTorchOn { get; }
    void SetTorch(Boolean on, Int32 levelPct = 75);
    void PulseCameraFlash(Int32 durationMs = 180);
    List<CamssCameraEndpoint> DiscoverEndpoints();
    CamssConfiguredPipeline? ConfigurePipeline(CamssCameraEndpoint endpoint, out String diagnostic);
    Boolean TryQueryControl(String devPath, UInt32 ctrlId, out Int32 min, out Int32 max, out Int32 defVal);
    Boolean TryGetControl(String devPath, UInt32 ctrlId, out Int32 value);
    Boolean TrySetControl(String devPath, UInt32 ctrlId, Int32 value);
    Double AnalogueCodeToGain(Int32 code, Int32 m0, Int32 c0, Int32 m1, Int32 c1);
    Int32 GainToAnalogueCode(Double targetGain, Int32 m0, Int32 c0, Int32 m1, Int32 c1, Int32 minCode, Int32 maxCode);
    Boolean IsBayerFormat(UInt32 pixelFormat);
    RgbaImage? DecodeBayerToRgba(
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
        out CamssFrameMetrics metrics);
    String FourCcToString(UInt32 fourcc);
    void AppendCameraLog(String message);
}

/// <summary>OS FM Radio tuner interface.</summary>
public interface ILumosFmRadioService
{
    Boolean HasHardware { get; }
    Boolean IsPoweredOn { get; }
    Boolean AllowWithoutHeadset { get; set; }
    FmRadioStatus ReadStatus();
    Boolean SetPower(Boolean on);
    void Step(Double deltaMhz);
    void Tune(Double frequencyMhz);
    void Seek(Boolean up);
}

/// <summary>OS Network (Wi-Fi / Bluetooth) interface.</summary>
public interface ILumosNetworkService
{
    Boolean IsWifiEnabled { get; }
    WifiLiveSnapshot ReadWifiSnapshot();
    BluetoothLiveSnapshot ReadBluetoothSnapshot();
}

/// <summary>OS Embedded WebView (WPE WebKit 2.48 / fallback) factory interface.</summary>
public interface ILumosWebViewService
{
    Boolean IsWpeInstalled { get; }
    ILumosWebEngine CreateEngine();
}

/// <summary>OS Storage, Start layout, and media wallpaper interface.</summary>
public interface ILumosStorageService
{
    Int64 FreeBytes { get; }
    Int64 TotalBytes { get; }
    LumosStartLayoutStore StartLayout { get; }
    String GetAppDataDirectory(String appId);
    void SetCustomHeroPath(String path);
}

/// <summary>OS Display, generic rendering backend, theme, keyboard, and notification toast interface.</summary>
public interface ILumosDisplayService
{
    FramebufferCanvas Canvas { get; }
    ILumosRenderBackend RenderBackend { get; }
    Int32 NavBarHeight { get; }
    Int32 AccentIndex { get; }
    Int32 LanguageIndex { get; }
    Int32 KeyboardLayer { get; }
    KeyboardInteractionState KeyboardInteraction { get; }
    void ShowToast(String appId, String appName, String message);
}

/// <summary>OS System lifecycle, permissions, and shell execution interface.</summary>
public interface ILumosSystemService
{
    LumosPermissionManager Permissions { get; }
    String? InitialSubArg { get; }
    void RequestLaunchApp(String target);
    void RequestCloseApp();
    String RunShellCapture(String command, Int32 timeoutMs = 3000);
}

/// <summary>
/// Unified OS capability &amp; service context injected into every LUMOS application.
/// Apps interact strictly with these interfaces rather than direct Linux devices or shell internals.
/// </summary>
public interface ILumosAppContext
{
    ILumosBatteryService Battery { get; }
    ILumosSensorService Sensors { get; }
    ILumosLocationService Location { get; }
    ILumosGpuService Gpu { get; }
    ILumosAudioService Audio { get; }
    ILumosCameraService Camera { get; }
    ILumosFmRadioService FmRadio { get; }
    ILumosNetworkService Network { get; }
    ILumosWebViewService WebView { get; }
    ILumosStorageService Storage { get; }
    ILumosDisplayService Display { get; }
    ILumosSystemService System { get; }
}
