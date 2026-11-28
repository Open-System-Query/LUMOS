namespace LUMOS.Sdk;

/// <summary>Snapshot of device battery &amp; charging telemetry from ILumosBatteryService.</summary>
public sealed record BatteryInfoSnapshot(
    Int32 Percent,
    Int32 Millivolts,
    Int32 CurrentMa,
    Boolean IsCharging,
    Boolean UsbPowerOnline,
    Boolean BatterySaverEnabled,
    Int32 BatterySaverThresholdPercent,
    String? VadcSysfsDir)
{
    public String PowerSourceLabel => IsCharging || UsbPowerOnline ? "USB power" : "Battery";
}

/// <summary>Geographic location fix from ILumosLocationService (GNSS/GPS or network assist).</summary>
public sealed record LocationFix(
    Boolean HasFix,
    Double Latitude,
    Double Longitude,
    Double AltitudeMeters,
    Double AccuracyMeters,
    Double BearingDegrees,
    Double SpeedMetersPerSecond,
    String Source,
    DateTime TimestampUtc,
    Int32 Satellites = 0,
    String EngineStatus = "Idle",
    String LocalityHint = "");

/// <summary>Hardware GPU &amp; DRM acceleration capabilities from ILumosGpuService.</summary>
public sealed record GpuInfoSnapshot(
    Boolean HasHardwareGpu,
    String RenderNodePath,
    String DriverName,
    String RendererName,
    String OpenGlEsVersion);

/// <summary>Observed Wi-Fi access point from ILumosNetworkService.</summary>
public sealed record WifiAccessPoint(
    String Ssid,
    Int32 SignalDbm,
    Int32 FreqMhz,
    Boolean Secured)
{
    public String BandLabel => FreqMhz >= 4900 ? "5 GHz" : (FreqMhz >= 2400 ? "2.4 GHz" : String.Empty);
    public String SignalLabel => SignalDbm > -99 ? $"{SignalDbm} dBm" : "Good";
}

/// <summary>Live Wi-Fi state snapshot from ILumosNetworkService.</summary>
public sealed record WifiLiveSnapshot(
    Boolean InterfacePresent,
    Boolean RadioOn,
    Boolean IsScanning,
    Boolean IsConnecting,
    Boolean IsConnected,
    String StateLabel,
    String ConnectedSsid,
    String IpAddress,
    String Gateway,
    String DnsServer,
    String PingStatus,
    String DetailMessage,
    IReadOnlyList<WifiAccessPoint> Networks);

/// <summary>Discovered or paired Bluetooth peer from ILumosNetworkService.</summary>
public sealed record BluetoothDiscoveredDevice(
    String Address,
    String DeviceClassLabel,
    UInt32 ClassOfDevice,
    String Name = "",
    Boolean IsPaired = false,
    Boolean IsConnected = false,
    Boolean IsConnecting = false,
    Boolean IsAudioSink = false,
    Int32 Rssi = 0,
    Byte AddressType = 0)
{
    public String DisplayName => !String.IsNullOrWhiteSpace(Name) ? Name : DeviceClassLabel;
}

/// <summary>Live Bluetooth adapter snapshot from ILumosNetworkService.</summary>
public sealed record BluetoothLiveSnapshot(
    Boolean HasAdapter,
    String AdapterName,
    String BdAddress,
    Boolean IsEnabled,
    Boolean IsUp,
    Boolean IsScanning,
    String StatusText,
    IReadOnlyList<BluetoothDiscoveredDevice> Discovered,
    String? ConnectedAudioAddress = null,
    String? ConnectedAudioName = null,
    String? ActiveError = null);

public enum CameraWhiteBalanceMode
{
    Auto = 0,
    Daylight = 1,
    Cloudy = 2,
    Tungsten = 3,
    Fluorescent = 4
}

public enum CameraLensProfile
{
    Natural = 0,
    Vivid = 1,
    NordicNoir = 2,
    WarmFilm = 3,
    HdrBoost = 4
}

public sealed record CamssFrameMetrics(
    Double MeanLuma10,
    Double SpotLuma10,
    Double AvgR,
    Double AvgG,
    Double AvgB,
    Int32[] Histogram32);

public sealed record CamssCameraEndpoint(
    Boolean IsFrontFacing,
    String DisplayName,
    String SensorLabel,
    String VideoDevicePath,
    Int32 CsiphyIndex,
    Int32 CsidIndex,
    Int32 VfeRdiIndex,
    UInt32 PixelArrayEntityId,
    String PixelArrayDevPath,
    UInt32 BinnerEntityId,
    String BinnerDevPath,
    UInt32 ScalerEntityId,
    String ScalerDevPath,
    UInt32 SourceEntityId,
    String SourceDevPath,
    UInt32 CsiphyEntityId,
    String CsiphyDevPath,
    UInt32 CsidEntityId,
    String CsidDevPath,
    UInt32 IspifEntityId,
    String IspifDevPath,
    UInt32 VfeRdiEntityId,
    String VfeRdiDevPath,
    UInt32 VideoEntityId);

public sealed record CamssConfiguredPipeline(
    String VideoDevicePath,
    String PixelArrayDevPath,
    Boolean IsMultiPlanar,
    UInt32 Width,
    UInt32 Height,
    UInt32 PixelFormat,
    UInt32 BytesPerLine,
    UInt32 SizeImage,
    UInt32 MbusCode,
    String Summary);
