using LUMOS.UI;

namespace LUMOS.Core;

public sealed class OsLifecycleManager : IDisposable
{
    public const Int32 AutoBatterySaverThresholdPercent = 25;
    public const Int32 DeveloperUnlockTapCount = 7;

    private readonly ISystemBackend _backend;
    private readonly List<ILumuiAppProvider> _nativeApps = [];
    private readonly Stack<(OsShellView View, String? AppId)> _navigationHistory = new();
    private readonly List<ScreenReaderEntry> _speechLog = [];
    private readonly List<String> _openNativeAppIds = [];
    private readonly LumosPackageManager _packageManager = new();
    private readonly LumosPermissionManager _permissions = new();
    private readonly FmRadioService _fmRadio = new();
    private Boolean _capacitiveButtonGlowEnabled = true;
    private IReadOnlyList<OsAppEntry> _installedApps;
    private readonly List<RunningWindowInfo> _previewTasks = OsCatalogData.CreateInitialOpenPreviews();
    private readonly List<TimelineItemEntry> _timelineItems = OsCatalogData.CreateInitialTimeline();

    private Boolean _batterySaverEnabled;
    private Boolean _batterySaverTriggeredAutomatically;
    private Boolean _userOverrodeAutoSaver;
    private Boolean _bootBatteryEvaluated;
    private Boolean _developerOptionsUnlocked;
    private Int32 _buildNumberTapProgress;
    private Int32 _normalBrightnessPercent = 82;
    private Int32 _volumePercent = 70;
    private Boolean _isDisplaySleeping;
    private Boolean _doubleTapToWakeEnabled = true;
    private String? _lockScreenPin;
    private Boolean _fingerprintUnlockEnabled;
    private Boolean _hasFingerprintSensor;
    private Boolean _cameraFocusHeld;
    private Int32 _cameraCaptureCounter;
    private OsPowerState _powerState = OsPowerState.Booting;
    private OsPowerState _stateBeforePowerMenu = OsPowerState.Active;
    private OsShellView _currentView = OsShellView.Home;
    private String? _activeLumuiAppId;
    private LumuiSurfaceDocument? _activeSurface;
    private String _lastStatusBanner = String.Empty;
    private QuickToastNotification? _activeToast;
    private HardwareTelemetrySnapshot _telemetry;

    public OsLifecycleManager(ISystemBackend backend)
    {
        _backend = backend;
        _installedApps = _packageManager.DiscoverInstalledApps();
        _telemetry = _backend.ReadTelemetry();
        Preferences = new LumuiViewerPreferences();
        VirtualNavMode = VirtualNavBarMode.Auto;

        _backend.PowerButtonShortPressed += HandlePowerButtonShortPress;
        _backend.PowerButtonLongPressed += HandlePowerButtonLongPress;
        _backend.HardwareBackPressed += NavigateBack;
        _backend.HardwareBackLongPressed += HandleNavBackHold;
        _backend.HardwareHomePressed += NavigateHome;
        _backend.HardwareHomeLongPressed += HandleNavHomeHold;
        _backend.HardwareSearchPressed += HandleNavSearchTap;
        _backend.HardwareSearchLongPressed += HandleNavSearchHold;
        _backend.HardwareCameraFocusPressed += HandleHardwareCameraFocus;
        _backend.HardwareCameraShutterPressed += HandleHardwareCameraShutter;
        _backend.HardwareVolumeUpPressed += HandleHardwareVolumeUp;
        _backend.HardwareVolumeDownPressed += HandleHardwareVolumeDown;

        _hasFingerprintSensor = DetectFingerprintHardware();
    }

    public event Action? StateChanged;

    public Boolean IsDisplaySleeping => _isDisplaySleeping;

    public Boolean DoubleTapToWakeEnabled
    {
        get => _doubleTapToWakeEnabled;
        set
        {
            _doubleTapToWakeEnabled = value;
            NotifyChanged();
        }
    }

    public String? LockScreenPin => _lockScreenPin;

    public Boolean HasLockScreenPin => !String.IsNullOrEmpty(_lockScreenPin);

    public Boolean HasFingerprintSensor => _hasFingerprintSensor;

    public Boolean FingerprintUnlockEnabled
    {
        get => _fingerprintUnlockEnabled && _hasFingerprintSensor;
        set
        {
            _fingerprintUnlockEnabled = value && _hasFingerprintSensor;
            NotifyChanged();
        }
    }

    public Int32 VolumePercent => _volumePercent;

    public Boolean CameraFocusHeld => _cameraFocusHeld;

    public Int32 CameraCaptureCounter => _cameraCaptureCounter;

    public ISystemBackend Backend => _backend;

    public LumosPackageManager PackageManager => _packageManager;

    public LumosPermissionManager Permissions => _permissions;

    public Boolean CapacitiveButtonGlowEnabled
    {
        get => _capacitiveButtonGlowEnabled;
        set
        {
            _capacitiveButtonGlowEnabled = value;
            ApplyCapacitiveGlowHardware();
            NotifyChanged();
        }
    }

    private void ApplyCapacitiveGlowHardware()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText("/data/lumos/cap_glow", _capacitiveButtonGlowEnabled ? "1\n" : "0\n");
            Boolean lit = _capacitiveButtonGlowEnabled && !_batterySaverEnabled && !_isDisplaySleeping;
            if (File.Exists("/sys/class/leds/white:kbd_backlight/brightness"))
            {
                File.WriteAllText("/sys/class/leds/white:kbd_backlight/brightness", lit ? "255\n" : "0\n");
            }
        }
        catch
        {
            // Ignore sysfs errors.
        }
    }

    public FmRadioService FmRadio => _fmRadio;

    public void RefreshInstalledApps()
    {
        _installedApps = _packageManager.DiscoverInstalledApps();
        NotifyChanged();
    }

    public LumuiViewerPreferences Preferences { get; }

    public VirtualNavBarMode VirtualNavMode { get; set; }

    public OsPowerState PowerState => _powerState;

    public OsShellView CurrentView => _currentView;

    public String? ActiveLumuiAppId => _activeLumuiAppId;

    public LumuiSurfaceDocument? ActiveSurface => _activeSurface;

    public HardwareTelemetrySnapshot Telemetry => _telemetry;

    public Boolean BatterySaverEnabled => _batterySaverEnabled;

    public Boolean BatterySaverTriggeredAutomatically => _batterySaverTriggeredAutomatically;

    public Boolean DeveloperOptionsUnlocked => _developerOptionsUnlocked;

    public Int32 BuildNumberTapProgress => _buildNumberTapProgress;

    public String LastStatusBanner => _lastStatusBanner;

    public IReadOnlyList<ILumuiAppProvider> NativeApps => _nativeApps;

    public IReadOnlyList<OsAppEntry> InstalledApps => _installedApps;

    public IReadOnlyList<TimelineItemEntry> TimelineItems => _timelineItems;

    public QuickToastNotification? ActiveToast => _activeToast;

    public IReadOnlyList<ScreenReaderEntry> SpeechLog => _speechLog;

    public Boolean IsVirtualNavBarVisible => VirtualNavMode switch
    {
        VirtualNavBarMode.AlwaysOn => true,
        VirtualNavBarMode.AlwaysOff => false,
        _ => !_telemetry.HasPhysicalNavButtons
    };

    public Int32 TelemetryPollIntervalMs => _batterySaverEnabled ? 12000 : 5000;

    public String T(String key) => OsLocalization.Get(Preferences.LanguageCode, key);

    public void RegisterNativeApp(ILumuiAppProvider provider)
    {
        _nativeApps.Add(provider);
    }

    public void CompleteBoot()
    {
        _backend.StartMonitoring();
        _telemetry = _backend.ReadTelemetry();
        _powerState = OsPowerState.Active;
        EvaluateBatterySaverPolicy(isBootCheck: true);

        if (_batterySaverEnabled && _batterySaverTriggeredAutomatically)
        {
            _lastStatusBanner = T("battery_saver_on");
            Announce(_lastStatusBanner, "assertive");
        }
        else
        {
            _backend.SetNavKeyBacklight(true);
            _lastStatusBanner = String.Empty;
            Announce(T("home"), "polite");
        }

        AddRealTimelineEvent(
            appId: "settings",
            title: $"LUMOS ready on {_telemetry.DeviceModel}",
            detail: $"Kernel {_telemetry.KernelVersion}, battery {_telemetry.BatteryPercent}%",
            timeLabel: DateTime.Now.ToString("HH:mm"));

        NotifyChanged();
    }

    public void RefreshTelemetry()
    {
        HardwareTelemetrySnapshot prev = _telemetry;
        Boolean prevSaver = _batterySaverEnabled;
        _telemetry = _backend.ReadTelemetry();
        EvaluateBatterySaverPolicy(isBootCheck: false);

        Boolean changed =
            prev.BatteryPercent != _telemetry.BatteryPercent ||
            prev.IsCharging != _telemetry.IsCharging ||
            prev.WifiConnected != _telemetry.WifiConnected ||
            prev.HasPhysicalNavButtons != _telemetry.HasPhysicalNavButtons ||
            prevSaver != _batterySaverEnabled;

        if (_currentView == OsShellView.LumuiApp && !String.IsNullOrEmpty(_activeLumuiAppId))
        {
            ILumuiAppProvider? provider = FindNativeApp(_activeLumuiAppId);
            if (provider is not null)
            {
                _activeSurface = provider.BuildSurface();
                changed = true;
            }
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    public void EvaluateBatterySaverPolicy(Boolean isBootCheck)
    {
        if (isBootCheck)
        {
            _bootBatteryEvaluated = true;
            _userOverrodeAutoSaver = false;
        }

        Boolean belowThreshold = _telemetry.BatteryPercent < AutoBatterySaverThresholdPercent && !_telemetry.IsCharging;
        if (belowThreshold)
        {
            if (!_batterySaverEnabled && (!_userOverrodeAutoSaver || isBootCheck))
            {
                ApplyBatterySaver(enabled: true, automatic: true);
            }
        }
        else if (_telemetry.IsCharging && _batterySaverTriggeredAutomatically && _telemetry.BatteryPercent >= AutoBatterySaverThresholdPercent + 5)
        {
            ApplyBatterySaver(enabled: false, automatic: false);
            _userOverrodeAutoSaver = false;
            _lastStatusBanner = String.Empty;
        }
        else if (_telemetry.BatteryPercent >= AutoBatterySaverThresholdPercent)
        {
            _userOverrodeAutoSaver = false;
        }
    }

    public void SetBatterySaverManual(Boolean enabled)
    {
        _userOverrodeAutoSaver = !enabled && _telemetry.BatteryPercent < AutoBatterySaverThresholdPercent;
        ApplyBatterySaver(enabled, automatic: false);
        _lastStatusBanner = enabled ? T("battery_saver_on") : String.Empty;
        Announce(enabled ? T("battery_saver_on") : $"{T("battery_saver")} off", "assertive");
        NotifyChanged();
    }

    public String RegisterBuildNumberTap()
    {
        if (_developerOptionsUnlocked)
        {
            return T("dev_already");
        }

        _buildNumberTapProgress++;
        if (_buildNumberTapProgress >= DeveloperUnlockTapCount)
        {
            _developerOptionsUnlocked = true;
            _buildNumberTapProgress = 0;
            String unlocked = T("dev_unlocked");
            _lastStatusBanner = unlocked;
            Announce(unlocked, "assertive");
            NotifyChanged();
            return unlocked;
        }

        Int32 remaining = DeveloperUnlockTapCount - _buildNumberTapProgress;
        String msg = remaining == 1
            ? "1 step away from Developer options"
            : $"{remaining} steps away from Developer options";
        _lastStatusBanner = msg;
        NotifyChanged();
        return msg;
    }

    public void DisableDeveloperOptions()
    {
        _developerOptionsUnlocked = false;
        _buildNumberTapProgress = 0;
        _lastStatusBanner = T("dev_disabled");
        if (String.Equals(_activeLumuiAppId, "wpo.developer", StringComparison.Ordinal))
        {
            OpenNativeLumuiApp("wpo.settings");
            return;
        }

        NotifyChanged();
    }

    private void ApplyBatterySaver(Boolean enabled, Boolean automatic)
    {
        _batterySaverEnabled = enabled;
        _batterySaverTriggeredAutomatically = enabled && automatic;

        if (enabled)
        {
            _normalBrightnessPercent = Math.Max(40, _telemetry.BrightnessPercent);
            Int32 dimmed = Math.Min(35, _normalBrightnessPercent);
            _backend.SetBrightnessPercent(dimmed);
            _telemetry = _telemetry with { BrightnessPercent = dimmed };
            _backend.SetNavKeyBacklight(false);
            Preferences.ReducedMotion = true;
        }
        else
        {
            _backend.SetBrightnessPercent(_normalBrightnessPercent);
            _telemetry = _telemetry with { BrightnessPercent = _normalBrightnessPercent };
            if (_powerState == OsPowerState.Active && !_isDisplaySleeping)
            {
                _backend.SetNavKeyBacklight(true);
            }

            Preferences.ReducedMotion = false;
        }

        if (_bootBatteryEvaluated && enabled && automatic)
        {
            _lastStatusBanner = T("battery_saver_on");
        }
    }

    public void HandlePowerButtonShortPress()
    {
        if (_powerState == OsPowerState.PowerMenu)
        {
            _powerState = _stateBeforePowerMenu;
            NotifyChanged();
            return;
        }

        if (_powerState == OsPowerState.Active)
        {
            LockDevice(enterSleep: true);
        }
        else if (_powerState == OsPowerState.Locked)
        {
            if (_isDisplaySleeping)
            {
                WakeDisplayFromLock();
            }
            else
            {
                _isDisplaySleeping = true;
                _backend.SetDisplayBlank(true);
                NotifyChanged();
            }
        }
    }

    public void HandlePowerButtonLongPress()
    {
        if (_powerState == OsPowerState.PowerMenu)
        {
            return;
        }

        _stateBeforePowerMenu = _powerState == OsPowerState.Locked ? OsPowerState.Locked : OsPowerState.Active;
        _powerState = OsPowerState.PowerMenu;
        _isDisplaySleeping = false;
        _backend.SetDisplayBlank(false);
        Announce(T("power_menu"), "assertive");
        NotifyChanged();
    }

    public void LockDevice(Boolean enterSleep = true)
    {
        _powerState = OsPowerState.Locked;
        _isDisplaySleeping = enterSleep;
        _backend.SetNavKeyBacklight(false);
        if (enterSleep)
        {
            _backend.SetDisplayBlank(true);
        }

        Announce(T("lock"), "assertive");
        NotifyChanged();
    }

    public void WakeDisplayFromLock()
    {
        _isDisplaySleeping = false;
        _backend.SetDisplayBlank(false);
        _backend.SetNavKeyBacklight(!_batterySaverEnabled);
        Announce($"{DateTime.Now:HH:mm}, {T("battery")} {_telemetry.BatteryPercent}%", "polite");
        NotifyChanged();
    }

    public void HandleDoubleTapWake()
    {
        if (_doubleTapToWakeEnabled && _powerState == OsPowerState.Locked && _isDisplaySleeping)
        {
            WakeDisplayFromLock();
        }
    }

    public void SetLockScreenPin(String? pin)
    {
        _lockScreenPin = String.IsNullOrWhiteSpace(pin) ? null : pin.Trim();
        RebuildActiveSurfaceIfAny();
        NotifyChanged();
    }

    public Boolean TryUnlockWithPin(String enteredPin)
    {
        if (!HasLockScreenPin || String.Equals(enteredPin, _lockScreenPin, StringComparison.Ordinal))
        {
            UnlockDevice();
            return true;
        }

        return false;
    }

    public void UnlockDevice()
    {
        _powerState = OsPowerState.Active;
        _isDisplaySleeping = false;
        _backend.SetDisplayBlank(false);
        _backend.SetNavKeyBacklight(!_batterySaverEnabled);
        Announce(T("home"), "polite");
        NotifyChanged();
    }

    public void SetVolume(Int32 percent)
    {
        _volumePercent = Math.Clamp(percent, 0, 100);
        _backend.SetVolumePercent(_volumePercent);
        ShowToast("settings", "Volume", $"{_volumePercent}%", "\uf028", isBrandIcon: false);
    }

    public void AddRealTimelineEvent(
        String appId,
        String title,
        String detail,
        String timeLabel,
        String sectionKey = "notifications")
    {
        _timelineItems.Insert(0, new TimelineItemEntry(
            Id: $"ev-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            SectionKey: sectionKey,
            AppId: appId,
            TimeLabel: timeLabel,
            IsUnread: true,
            Title: title,
            Body: detail));
        if (_timelineItems.Count > 40)
        {
            _timelineItems.RemoveAt(_timelineItems.Count - 1);
        }
    }

    private void HandleHardwareCameraFocus()
    {
        if (_powerState == OsPowerState.Locked && _isDisplaySleeping)
        {
            WakeDisplayFromLock();
        }

        _cameraFocusHeld = true;
        NotifyChanged();
    }

    private void HandleHardwareCameraShutter()
    {
        if (_powerState == OsPowerState.Locked)
        {
            if (_isDisplaySleeping)
            {
                WakeDisplayFromLock();
            }

            if (!HasLockScreenPin)
            {
                UnlockDevice();
            }
            else
            {
                return;
            }
        }

        if (_currentView == OsShellView.LumuiApp && String.Equals(_activeLumuiAppId, "wpo.camera", StringComparison.Ordinal))
        {
            _cameraCaptureCounter++;
            _cameraFocusHeld = false;
            ShowToast("camera", "Camera", $"Photo captured (#{_cameraCaptureCounter})", "\uf030", isBrandIcon: false);
            AddRealTimelineEvent("camera", $"Photo captured (#{_cameraCaptureCounter})", "Saved via hardware shutter button", DateTime.Now.ToString("HH:mm"));
        }
        else
        {
            OpenNativeLumuiApp("wpo.camera");
        }
    }

    private void HandleHardwareVolumeUp()
    {
        SetVolume(_volumePercent + 10);
    }

    private void HandleHardwareVolumeDown()
    {
        SetVolume(_volumePercent - 10);
    }

    private static Boolean DetectFingerprintHardware()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            if (Directory.Exists("/sys/class/fingerprint") && Directory.GetDirectories("/sys/class/fingerprint").Length > 0)
            {
                return true;
            }

            if (File.Exists("/dev/goodix_fp") || Directory.GetFiles("/dev", "fpc*").Length > 0)
            {
                return true;
            }
        }
        catch
        {
            // Ignore probe errors.
        }

        return false;
    }

    public void DismissPowerMenu()
    {
        if (_powerState == OsPowerState.PowerMenu)
        {
            _powerState = _stateBeforePowerMenu;
            NotifyChanged();
        }
    }

    public void ExecutePowerCommand(OsPowerState targetState)
    {
        if (targetState == OsPowerState.Locked)
        {
            LockDevice();
            return;
        }

        _powerState = targetState;
        String message = _backend.RequestPowerAction(targetState);
        _lastStatusBanner = message;
        Announce(message, "assertive");

        if (_backend.IsSimulated)
        {
            _powerState = OsPowerState.Active;
        }

        NotifyChanged();
    }

    public void NavigateHome()
    {
        if (_powerState != OsPowerState.Active)
        {
            return;
        }

        _navigationHistory.Clear();
        _currentView = OsShellView.Home;
        _activeLumuiAppId = null;
        _activeSurface = null;
        Announce(T("home"), "polite");
        NotifyChanged();
    }

    public void NavigateToView(OsShellView targetView)
    {
        if (_powerState != OsPowerState.Active)
        {
            return;
        }

        if (_currentView != targetView)
        {
            _navigationHistory.Push((_currentView, _activeLumuiAppId));
        }

        _currentView = targetView;
        if (targetView != OsShellView.LumuiApp)
        {
            _activeLumuiAppId = null;
            _activeSurface = null;
        }

        String label = targetView switch
        {
            OsShellView.AllApps => T("all_apps"),
            OsShellView.TaskSwitcher => T("open_apps_title"),
            OsShellView.Timeline => T("timeline"),
            OsShellView.Search => T("search"),
            _ => T("today")
        };
        Announce(label, "polite");
        NotifyChanged();
    }

    public void HandleNavBackHold() => NavigateToView(OsShellView.TaskSwitcher);

    public void HandleNavHomeHold() => NavigateToView(OsShellView.Timeline);

    public void HandleNavSearchTap()
    {
        if (_currentView == OsShellView.Search)
        {
            NavigateHome();
        }
        else
        {
            NavigateToView(OsShellView.Search);
        }
    }

    public void HandleNavSearchHold() => NavigateToView(OsShellView.AllApps);

    public void ShowToast(String appId, String appName, String message, String iconGlyph, Boolean isBrandIcon)
    {
        _activeToast = new QuickToastNotification(appId, appName, message, iconGlyph, isBrandIcon, DateTimeOffset.Now);
        Announce($"{appName}: {message}", "assertive");
        NotifyChanged();
    }

    public void DismissToast()
    {
        if (_activeToast is not null)
        {
            _activeToast = null;
            NotifyChanged();
        }
    }

    public void MarkTimelineItemRead(String itemId)
    {
        for (Int32 i = 0; i < _timelineItems.Count; i++)
        {
            if (String.Equals(_timelineItems[i].Id, itemId, StringComparison.Ordinal) && _timelineItems[i].IsUnread)
            {
                _timelineItems[i] = _timelineItems[i] with { IsUnread = false };
                NotifyChanged();
                break;
            }
        }
    }

    public void ToggleWifi()
    {
        if (_backend is DesktopSimulatorBackend sim)
        {
            sim.SetSimulatedWifi(!_telemetry.WifiConnected);
            RefreshTelemetry();
            return;
        }

        Boolean target = !_telemetry.WifiConnected;
        try
        {
            File.WriteAllText("/run/wpo-req", target ? "wifi on\n" : "wifi off\n");
        }
        catch
        {
            // Ignore when /run/wpo-req is unavailable.
        }

        _telemetry = _telemetry with { WifiConnected = target };
        NotifyChanged();
    }

    public OsAppEntry? FindInstalledApp(String appId)
    {
        for (Int32 i = 0; i < _installedApps.Count; i++)
        {
            if (String.Equals(_installedApps[i].Id, appId, StringComparison.OrdinalIgnoreCase))
            {
                return _installedApps[i];
            }
        }

        return null;
    }

    public void OpenNativeLumuiApp(String appId)
    {
        ILumuiAppProvider? provider = FindNativeApp(appId);
        if (provider is null)
        {
            return;
        }

        LumuiSurfaceDocument surface = provider.BuildSurface();
        LumuiValidationResult validation = LumuiValidator.Validate(surface);
        if (!validation.IsValid)
        {
            String issue = validation.Issues.Count > 0 ? validation.Issues[0].Message : "Validation error";
            _lastStatusBanner = issue;
            NotifyChanged();
            return;
        }

        if (_currentView != OsShellView.LumuiApp || !String.Equals(_activeLumuiAppId, appId, StringComparison.Ordinal))
        {
            _navigationHistory.Push((_currentView, _activeLumuiAppId));
        }

        _currentView = OsShellView.LumuiApp;
        _activeLumuiAppId = appId;
        _activeSurface = surface;

        if (!_openNativeAppIds.Contains(appId))
        {
            _openNativeAppIds.Add(appId);
        }

        Announce(surface.Title, "polite");
        NotifyChanged();
    }

    public async Task<LumuiActionResult> InvokeActiveSurfaceActionAsync(
        String componentId,
        String actionId,
        Dictionary<String, String> input,
        Boolean confirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(_activeLumuiAppId) || _activeSurface is null)
        {
            return LumuiActionResult.Failed("none", 400, "No active surface");
        }

        ILumuiAppProvider? provider = FindNativeApp(_activeLumuiAppId);
        if (provider is null)
        {
            return LumuiActionResult.Failed("none", 404, "App not found");
        }

        LumuiActionInvoke invoke = new()
        {
            MessageId = $"msg-{Guid.NewGuid():N}",
            SurfaceId = _activeSurface.SurfaceId,
            Revision = _activeSurface.Revision,
            ComponentId = componentId,
            ActionId = actionId,
            Input = input,
            Confirmed = confirmed ? true : null,
            ConfirmationToken = confirmed ? $"wpo-confirmed-{Guid.NewGuid():N}" : null,
            Source = new LumuiActionSource
            {
                Kind = Preferences.ScreenReaderEnabled ? "assistive" : "user",
                RenderProfile = Preferences.RenderProfile,
                InputMethod = "explicit_control"
            }
        };

        LumuiActionResult result = await provider.InvokeActionAsync(invoke, cancellationToken);
        if (result.UpdatedSurface is not null)
        {
            LumuiValidationResult validation = LumuiValidator.Validate(result.UpdatedSurface);
            if (validation.IsValid)
            {
                _activeSurface = result.UpdatedSurface;
            }
        }

        if (!String.IsNullOrWhiteSpace(result.Message))
        {
            _lastStatusBanner = result.Message;
            Announce(result.Message, String.Equals(result.Status, "completed", StringComparison.Ordinal) ? "polite" : "assertive");
        }

        NotifyChanged();
        return result;
    }

    public void NavigateBack()
    {
        if (_powerState == OsPowerState.PowerMenu)
        {
            DismissPowerMenu();
            return;
        }

        if (_powerState != OsPowerState.Active)
        {
            return;
        }

        if (_navigationHistory.Count == 0)
        {
            NavigateHome();
            return;
        }

        (OsShellView previousView, String? previousAppId) = _navigationHistory.Pop();
        if (previousView == OsShellView.LumuiApp && !String.IsNullOrEmpty(previousAppId))
        {
            ILumuiAppProvider? provider = FindNativeApp(previousAppId);
            if (provider is not null)
            {
                _currentView = OsShellView.LumuiApp;
                _activeLumuiAppId = previousAppId;
                _activeSurface = provider.BuildSurface();
                Announce(_activeSurface.Title, "polite");
                NotifyChanged();
                return;
            }
        }

        _currentView = previousView;
        _activeLumuiAppId = null;
        _activeSurface = null;
        NotifyChanged();
    }

    public IReadOnlyList<RunningWindowInfo> GetAllRunningTasks()
    {
        List<RunningWindowInfo> tasks = [];

        for (Int32 i = 0; i < _previewTasks.Count; i++)
        {
            tasks.Add(_previewTasks[i]);
        }

        for (Int32 i = 0; i < _openNativeAppIds.Count; i++)
        {
            ILumuiAppProvider? app = FindNativeApp(_openNativeAppIds[i]);
            if (app is not null)
            {
                tasks.Add(new RunningWindowInfo(
                    WindowId: $"lumui:{app.AppId}",
                    Title: app.DisplayName,
                    Subtitle: app.Category,
                    IsNativeLumui: true,
                    NativeAppId: app.AppId,
                    IconGlyph: app.IconGlyph,
                    IsBrandIcon: false,
                    BrandHex: "#3A4252",
                    PreviewTag: "NATIVE LUMUI",
                    PreviewHeadline: app.DisplayName,
                    PreviewBody: app.Category));
            }
        }

        IReadOnlyList<RunningWindowInfo> linuxWindows = _backend.ListRunningLinuxWindows();
        for (Int32 i = 0; i < linuxWindows.Count; i++)
        {
            tasks.Add(linuxWindows[i]);
        }

        return tasks;
    }

    public void CloseTask(String windowId)
    {
        for (Int32 i = 0; i < _previewTasks.Count; i++)
        {
            if (String.Equals(_previewTasks[i].WindowId, windowId, StringComparison.Ordinal))
            {
                _previewTasks.RemoveAt(i);
                NotifyChanged();
                return;
            }
        }

        if (windowId.StartsWith("lumui:", StringComparison.Ordinal))
        {
            CloseNativeTask(windowId["lumui:".Length..]);
            return;
        }

        _backend.CloseLinuxWindow(windowId, out _);
        NotifyChanged();
    }

    public void CloseNativeTask(String appId)
    {
        _openNativeAppIds.Remove(appId);
        if (String.Equals(_activeLumuiAppId, appId, StringComparison.Ordinal))
        {
            NavigateHome();
            return;
        }

        NotifyChanged();
    }

    public void LaunchLinuxApplication(LinuxDesktopApp app)
    {
        Boolean ok = _backend.LaunchLinuxApp(app, out String status);
        _lastStatusBanner = status;
        Announce(status, ok ? "polite" : "assertive");
        NotifyChanged();
    }

    public void SetBrightness(Int32 percent)
    {
        Int32 clamped = Math.Clamp(percent, 5, 100);
        if (!_batterySaverEnabled)
        {
            _normalBrightnessPercent = clamped;
        }

        _backend.SetBrightnessPercent(clamped);
        _telemetry = _telemetry with { BrightnessPercent = clamped };
        NotifyChanged();
    }

    public void SetAppearance(WpoAppearanceMode mode)
    {
        Preferences.HighContrast = false;
        Preferences.Appearance = mode;
        RebuildActiveSurfaceIfAny();
        Announce(mode == WpoAppearanceMode.Dark ? T("dark") : T("light"), "polite");
        NotifyChanged();
    }

    public void SetAccent(String accentId)
    {
        Preferences.HighContrast = false;
        Preferences.AccentId = accentId;
        RebuildActiveSurfaceIfAny();
        Announce(WpoThemeCatalog.FindAccent(accentId).DisplayName, "polite");
        NotifyChanged();
    }

    public void SetLanguage(String languageCode)
    {
        WpoLanguageOption lang = OsLocalization.FindLanguage(languageCode);
        Preferences.LanguageCode = lang.Code;
        RebuildActiveSurfaceIfAny();
        Announce(lang.NativeName, "polite");
        NotifyChanged();
    }

    public void SetVirtualNavMode(VirtualNavBarMode mode)
    {
        VirtualNavMode = mode;
        RebuildActiveSurfaceIfAny();
        NotifyChanged();
    }

    public void Announce(String text, String priority = "polite")
    {
        if (String.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _speechLog.Insert(0, new ScreenReaderEntry(DateTimeOffset.Now, priority, text));
        if (_speechLog.Count > 30)
        {
            _speechLog.RemoveAt(_speechLog.Count - 1);
        }

        if (Preferences.ScreenReaderEnabled && Preferences.SpokenFeedbackEnabled)
        {
            _backend.SpeakAccessibility(text);
        }
    }

    public void NotifyPreferencesChanged(String? statusMessage = null)
    {
        if (!String.IsNullOrWhiteSpace(statusMessage))
        {
            _lastStatusBanner = statusMessage;
            Announce(statusMessage, "polite");
        }

        RebuildActiveSurfaceIfAny();
        NotifyChanged();
    }

    private void RebuildActiveSurfaceIfAny()
    {
        if (_currentView == OsShellView.LumuiApp && !String.IsNullOrEmpty(_activeLumuiAppId))
        {
            ILumuiAppProvider? provider = FindNativeApp(_activeLumuiAppId);
            if (provider is not null)
            {
                _activeSurface = provider.BuildSurface();
            }
        }
    }

    public ILumuiAppProvider? FindNativeApp(String appId)
    {
        for (Int32 i = 0; i < _nativeApps.Count; i++)
        {
            if (String.Equals(_nativeApps[i].AppId, appId, StringComparison.Ordinal))
            {
                return _nativeApps[i];
            }
        }

        return null;
    }

    private void NotifyChanged()
    {
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _backend.PowerButtonShortPressed -= HandlePowerButtonShortPress;
        _backend.PowerButtonLongPressed -= HandlePowerButtonLongPress;
        _backend.HardwareBackPressed -= NavigateBack;
        _backend.HardwareBackLongPressed -= HandleNavBackHold;
        _backend.HardwareHomePressed -= NavigateHome;
        _backend.HardwareHomeLongPressed -= HandleNavHomeHold;
        _backend.HardwareSearchPressed -= HandleNavSearchTap;
        _backend.HardwareSearchLongPressed -= HandleNavSearchHold;
        _backend.Dispose();
    }
}
