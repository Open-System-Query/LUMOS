namespace LUMOS.Core;

public enum OsPowerState
{
    Booting = 0,
    Active = 1,
    Locked = 2,
    PowerMenu = 3,
    Rebooting = 4,
    RebootingToUsbBootloader = 5,
    PoweringOff = 6
}

public enum VirtualNavBarMode
{
    Auto = 0,
    AlwaysOn = 1,
    AlwaysOff = 2
}

public enum OsShellView
{
    Home = 0,
    AllApps = 1,
    LumuiApp = 2,
    TaskSwitcher = 3,
    Timeline = 4,
    Search = 5
}

public sealed record HardwareTelemetrySnapshot(
    Int32 BatteryPercent,
    Int32 BatteryMillivolts,
    Boolean IsCharging,
    Double DieTempCelsius,
    Boolean HasPhysicalNavButtons,
    Boolean WifiConnected,
    String WifiSsid,
    Boolean ModemReady,
    Boolean GpsReady,
    Boolean AudioCodecReady,
    Boolean UsbTerminalActive,
    Int32 BrightnessPercent,
    String DeviceModel,
    String KernelVersion,
    String DisplayServer);

public sealed record LinuxDesktopApp(
    String Id,
    String Name,
    String Description,
    String ExecCommand,
    String Category,
    String IconGlyph,
    String AccentColorKey,
    Boolean IsBrandIcon,
    Boolean IsInstalled,
    String? AptPackageName);

public sealed record RunningWindowInfo(
    String WindowId,
    String Title,
    String Subtitle,
    Boolean IsNativeLumui,
    String? NativeAppId,
    String IconGlyph,
    Boolean IsBrandIcon,
    String BrandHex = "#3A4252",
    String? PreviewTag = null,
    String? PreviewHeadline = null,
    String? PreviewBody = null,
    Boolean IsPrivacyProtected = false);

public sealed record OsAppEntry(
    String Id,
    String Name,
    String BrandHex,
    String IconGlyph,
    Boolean IsBrandIcon,
    String RuntimeLabel,
    String CompatibilityNote,
    IReadOnlyList<String> SupportedActions,
    String? NativeAppId = null,
    String? LinuxAppId = null,
    Boolean UseThemeAccent = false);

public sealed record TimelineItemEntry(
    String Id,
    String SectionKey,
    String AppId,
    String TimeLabel,
    Boolean IsUnread,
    String Title,
    String Body,
    String? PrivacyNote = null);

public sealed record QuickToastNotification(
    String AppId,
    String AppName,
    String Message,
    String IconGlyph,
    Boolean IsBrandIcon,
    DateTimeOffset CreatedAt);

public sealed record OsContactEntry(
    String Name,
    String Detail,
    String DefaultAppId);

public sealed record OsLocalFileEntry(
    String Name,
    String Detail,
    String IconGlyph);

public sealed record ScreenReaderEntry(
    DateTimeOffset Timestamp,
    String Priority,
    String Text);

public interface ISystemBackend : IDisposable
{
    Boolean IsSimulated { get; }

    event Action? PowerButtonShortPressed;

    event Action? PowerButtonLongPressed;

    event Action? HardwareBackPressed;

    event Action? HardwareBackLongPressed;

    event Action? HardwareHomePressed;

    event Action? HardwareHomeLongPressed;

    event Action? HardwareSearchPressed;

    event Action? HardwareSearchLongPressed;

    event Action? HardwareCameraFocusPressed;

    event Action? HardwareCameraShutterPressed;

    event Action? HardwareVolumeUpPressed;

    event Action? HardwareVolumeDownPressed;

    void StartMonitoring();

    HardwareTelemetrySnapshot ReadTelemetry();

    void SetBrightnessPercent(Int32 percent);

    void SetNavKeyBacklight(Boolean enabled);

    void SetVolumePercent(Int32 percent);

    void SetDisplayBlank(Boolean blank);

    IReadOnlyList<LinuxDesktopApp> DiscoverLinuxApps();

    IReadOnlyList<RunningWindowInfo> ListRunningLinuxWindows();

    Boolean LaunchLinuxApp(LinuxDesktopApp app, out String statusMessage);

    Boolean FocusLinuxWindow(String windowId, out String statusMessage);

    Boolean CloseLinuxWindow(String windowId, out String statusMessage);

    Task<(Boolean Success, String Output)> InstallLinuxPackageAsync(String packageName, CancellationToken cancellationToken = default);

    void SpeakAccessibility(String text);

    String RequestPowerAction(OsPowerState targetState);
}
