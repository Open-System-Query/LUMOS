namespace LUMOS.Core;

public sealed class DesktopSimulatorBackend : ISystemBackend
{
    private readonly List<LinuxDesktopApp> _apps;
    private readonly List<RunningWindowInfo> _windows = [];
    private Int32 _batteryPercent = 82;
    private Boolean _isCharging;
    private Boolean _hasPhysicalNavButtons;
    private Boolean _wifiConnected = true;
    private Int32 _brightnessPercent = 82;
    private Double _dieTempC = 39.4;

    public DesktopSimulatorBackend()
    {
        _apps =
        [
            new LinuxDesktopApp(
                Id: "firefox-esr",
                Name: "Firefox",
                Description: "Web browser",
                ExecCommand: "firefox-esr",
                Category: "Web",
                IconGlyph: "\ue007",
                AccentColorKey: "Accent",
                IsBrandIcon: true,
                IsInstalled: true,
                AptPackageName: "firefox-esr"),
            new LinuxDesktopApp(
                Id: "linux-terminal",
                Name: "Terminal",
                Description: "Command line",
                ExecCommand: "xterm",
                Category: "System",
                IconGlyph: "\uf120",
                AccentColorKey: "Accent",
                IsBrandIcon: false,
                IsInstalled: true,
                AptPackageName: "xterm"),
            new LinuxDesktopApp(
                Id: "featherpad",
                Name: "FeatherPad",
                Description: "Text editor",
                ExecCommand: "featherpad",
                Category: "Productivity",
                IconGlyph: "\uf15c",
                AccentColorKey: "Accent",
                IsBrandIcon: false,
                IsInstalled: true,
                AptPackageName: "featherpad"),
            new LinuxDesktopApp(
                Id: "vlc",
                Name: "VLC",
                Description: "Media player",
                ExecCommand: "vlc",
                Category: "Media",
                IconGlyph: "\uf04b",
                AccentColorKey: "Accent",
                IsBrandIcon: false,
                IsInstalled: false,
                AptPackageName: "vlc"),
            new LinuxDesktopApp(
                Id: "gimp",
                Name: "GIMP",
                Description: "Image editor",
                ExecCommand: "gimp",
                Category: "Creative",
                IconGlyph: "\uf53f",
                AccentColorKey: "Accent",
                IsBrandIcon: false,
                IsInstalled: false,
                AptPackageName: "gimp")
        ];
    }

    public Boolean IsSimulated => true;

    public event Action? PowerButtonShortPressed;

    public event Action? PowerButtonLongPressed;

    public event Action? HardwareBackPressed;

    public event Action? HardwareBackLongPressed;

    public event Action? HardwareHomePressed;

    public event Action? HardwareHomeLongPressed;

    public event Action? HardwareSearchPressed;

    public event Action? HardwareSearchLongPressed;

    public event Action? HardwareCameraFocusPressed;

    public event Action? HardwareCameraShutterPressed;

    public event Action? HardwareVolumeUpPressed;

    public event Action? HardwareVolumeDownPressed;

    public void StartMonitoring()
    {
    }

    public void SimulatePowerShortPress() => PowerButtonShortPressed?.Invoke();

    public void SimulatePowerLongPress() => PowerButtonLongPressed?.Invoke();

    public void SimulateHardwareBack() => HardwareBackPressed?.Invoke();

    public void SimulateHardwareBackLong() => HardwareBackLongPressed?.Invoke();

    public void SimulateHardwareHome() => HardwareHomePressed?.Invoke();

    public void SimulateHardwareHomeLong() => HardwareHomeLongPressed?.Invoke();

    public void SimulateHardwareSearch() => HardwareSearchPressed?.Invoke();

    public void SimulateHardwareSearchLong() => HardwareSearchLongPressed?.Invoke();

    public void SimulateCameraFocus() => HardwareCameraFocusPressed?.Invoke();

    public void SimulateCameraShutter() => HardwareCameraShutterPressed?.Invoke();

    public void SimulateVolumeUp() => HardwareVolumeUpPressed?.Invoke();

    public void SimulateVolumeDown() => HardwareVolumeDownPressed?.Invoke();

    public void SetSimulatedBattery(Int32 percent, Boolean isCharging)
    {
        _batteryPercent = Math.Clamp(percent, 1, 100);
        _isCharging = isCharging;
    }

    public void SetSimulatedWifi(Boolean connected)
    {
        _wifiConnected = connected;
    }

    public void SetSimulatedPhysicalNavButtons(Boolean hasPhysicalButtons)
    {
        _hasPhysicalNavButtons = hasPhysicalButtons;
    }

    public HardwareTelemetrySnapshot ReadTelemetry()
    {
        Int32 mv = 3400 + (_batteryPercent * 8);
        return new HardwareTelemetrySnapshot(
            BatteryPercent: _batteryPercent,
            BatteryMillivolts: mv,
            IsCharging: _isCharging,
            DieTempCelsius: _dieTempC,
            HasPhysicalNavButtons: _hasPhysicalNavButtons,
            WifiConnected: _wifiConnected,
            WifiSsid: _wifiConnected ? "LUMOS-Studio-5G" : "Disconnected",
            ModemReady: true,
            GpsReady: true,
            AudioCodecReady: true,
            UsbTerminalActive: true,
            BrightnessPercent: _brightnessPercent,
            DeviceModel: "LUMOS Reference Device (Preview)",
            KernelVersion: "7.3.5-lumos (Linux armhf)",
            DisplayServer: "Avalonia .NET 11 AOT · X11/Wayland");
    }

    public void SetBrightnessPercent(Int32 percent)
    {
        _brightnessPercent = Math.Clamp(percent, 10, 100);
    }

    public void SetNavKeyBacklight(Boolean enabled)
    {
        _ = enabled;
    }

    public void SetVolumePercent(Int32 percent)
    {
        _ = percent;
    }

    public void SetDisplayBlank(Boolean blank)
    {
        _ = blank;
    }

    public IReadOnlyList<LinuxDesktopApp> DiscoverLinuxApps() => _apps;

    public IReadOnlyList<RunningWindowInfo> ListRunningLinuxWindows() => _windows;

    public Boolean LaunchLinuxApp(LinuxDesktopApp app, out String statusMessage)
    {
        if (!app.IsInstalled)
        {
            statusMessage = $"{app.Name} is not installed yet. Install '{app.AptPackageName}' in Linux App Catalog.";
            return false;
        }

        String wid = $"x11-{app.Id}";
        Boolean exists = _windows.Any(w => String.Equals(w.WindowId, wid, StringComparison.Ordinal));
        if (!exists)
        {
            _windows.Add(new RunningWindowInfo(
                WindowId: wid,
                Title: app.Name,
                Subtitle: "Linux X11 Managed Window (Between LUMOS Struts)",
                IsNativeLumui: false,
                NativeAppId: null,
                IconGlyph: app.IconGlyph,
                IsBrandIcon: app.IsBrandIcon));
        }

        statusMessage = $"Launched Linux app '{app.Name}' inside managed display workspace (visible in Tasks).";
        return true;
    }

    public Boolean FocusLinuxWindow(String windowId, out String statusMessage)
    {
        RunningWindowInfo? win = _windows.FirstOrDefault(w => String.Equals(w.WindowId, windowId, StringComparison.Ordinal));
        statusMessage = win is not null
            ? $"Focused managed Linux window '{win.Title}'."
            : $"Window '{windowId}' is no longer open.";
        return win is not null;
    }

    public Boolean CloseLinuxWindow(String windowId, out String statusMessage)
    {
        Int32 removed = _windows.RemoveAll(w => String.Equals(w.WindowId, windowId, StringComparison.Ordinal));
        statusMessage = removed > 0 ? $"Closed Linux window '{windowId}'." : $"Window '{windowId}' not found.";
        return removed > 0;
    }

    public async Task<(Boolean Success, String Output)> InstallLinuxPackageAsync(String packageName, CancellationToken cancellationToken = default)
    {
        await Task.Delay(350, cancellationToken);
        Int32 idx = _apps.FindIndex(a => String.Equals(a.AptPackageName, packageName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            LinuxDesktopApp existing = _apps[idx];
            _apps[idx] = existing with { IsInstalled = true };
            return (true, $"apt-get install -y {packageName}: Installed '{existing.Name}' successfully.");
        }

        _apps.Add(new LinuxDesktopApp(
            Id: packageName,
            Name: packageName,
            Description: $"Installed Debian package ({packageName})",
            ExecCommand: packageName,
            Category: "Linux",
            IconGlyph: "\uf17c",
            AccentColorKey: "BandCyan",
            IsBrandIcon: true,
            IsInstalled: true,
            AptPackageName: packageName));
        return (true, $"apt-get install -y {packageName}: Package installed and registered in All Apps.");
    }

    public void SpeakAccessibility(String text)
    {
        _ = text;
    }

    public String RequestPowerAction(OsPowerState targetState)
    {
        return targetState switch
        {
            OsPowerState.Rebooting => "Simulated Reboot requested (runs /sbin/reboot on Linux hardware).",
            OsPowerState.RebootingToUsbBootloader => "Simulated Reboot to USB Recovery Bootloader requested.",
            OsPowerState.PoweringOff => "Simulated Power Off requested (runs /sbin/poweroff on Linux hardware).",
            _ => "Power state updated."
        };
    }

    public void Dispose()
    {
    }
}
