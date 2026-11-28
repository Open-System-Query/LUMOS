using System.Globalization;
using System.Text.Json;
using LUMOS.UI;

namespace LUMOS.Core;

public static class NativeSystemAppsFactory
{
    public static void RegisterAll(OsLifecycleManager os)
    {
        os.RegisterNativeApp(new SettingsHubLumuiApp(os));
        os.RegisterNativeApp(new PersonalizationLumuiApp(os));
        os.RegisterNativeApp(new LanguageRegionLumuiApp(os));
        os.RegisterNativeApp(new DisplayNavLumuiApp(os));
        os.RegisterNativeApp(new BatteryLumuiApp(os));
        os.RegisterNativeApp(new AccessibilityLumuiApp(os));
        os.RegisterNativeApp(new ConnectivityLumuiApp(os));
        os.RegisterNativeApp(new AboutPhoneLumuiApp(os));
        os.RegisterNativeApp(new DeveloperOptionsLumuiApp(os));
        os.RegisterNativeApp(new CameraLumuiApp(os));
        os.RegisterNativeApp(new FmRadioLumuiApp(os));
        os.RegisterNativeApp(new AppStoreLumuiApp(os));
    }
}

public sealed class SettingsHubLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public SettingsHubLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.settings";
    public String DisplayName => _os.T("settings");
    public String Subtitle => _os.T("personalization_sub");
    public String Category => _os.T("filter_system");
    public String IconGlyph => "\uf013";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        List<LumuiComponent> items =
        [
            new() { Id = "go-personalization", Kind = "button", Label = _os.T("personalization"), Description = _os.T("personalization_sub"), Icon = "\uf53f", ActionId = "open:wpo.personalization" },
            new() { Id = "go-language", Kind = "button", Label = _os.T("language_region"), Description = OsLocalization.FindLanguage(_os.Preferences.LanguageCode).NativeName, Icon = "\uf0ac", ActionId = "open:wpo.language" },
            new() { Id = "go-display", Kind = "button", Label = _os.T("display_nav"), Description = _os.T("display_nav_sub"), Icon = "\ue163", ActionId = "open:wpo.display" },
            new() { Id = "go-battery", Kind = "button", Label = _os.T("battery"), Description = $"{_os.Telemetry.BatteryPercent}%", Icon = "\uf06c", ActionId = "open:wpo.power" },
            new() { Id = "go-accessibility", Kind = "button", Label = _os.T("accessibility"), Description = _os.T("accessibility_sub"), Icon = "\uf29a", ActionId = "open:wpo.accessibility" },
            new() { Id = "go-connectivity", Kind = "button", Label = _os.T("connectivity"), Description = _os.T("connectivity_sub"), Icon = "\uf1eb", ActionId = "open:wpo.connectivity" },
            new() { Id = "go-about", Kind = "button", Label = _os.T("about_phone"), Description = _os.T("about_phone_sub"), Icon = "\uf05a", ActionId = "open:wpo.about" }
        ];

        Dictionary<String, LumuiActionDefinition> actions = new()
        {
            ["open:wpo.personalization"] = new() { Label = _os.T("personalization") },
            ["open:wpo.language"] = new() { Label = _os.T("language_region") },
            ["open:wpo.display"] = new() { Label = _os.T("display_nav") },
            ["open:wpo.power"] = new() { Label = _os.T("battery") },
            ["open:wpo.accessibility"] = new() { Label = _os.T("accessibility") },
            ["open:wpo.connectivity"] = new() { Label = _os.T("connectivity") },
            ["open:wpo.about"] = new() { Label = _os.T("about_phone") }
        };

        if (_os.DeveloperOptionsUnlocked)
        {
            items.Add(new LumuiComponent
            {
                Id = "go-developer",
                Kind = "button",
                Label = _os.T("developer_options"),
                Description = _os.T("developer_sub"),
                Icon = "\uf120",
                ActionId = "open:wpo.developer"
            });
            actions["open:wpo.developer"] = new() { Label = _os.T("developer_options") };
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.hub",
            Revision = _revision,
            Title = _os.T("settings"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("settings"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "settings-list",
                            Kind = "list",
                            Items = items
                        }
                    ]
                }
            ],
            Actions = actions
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        if (invoke.ActionId.StartsWith("open:", StringComparison.Ordinal))
        {
            String targetApp = invoke.ActionId["open:".Length..];
            _os.OpenNativeLumuiApp(targetApp);
            return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, _os.ActiveSurface ?? BuildSurface()));
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class PersonalizationLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public PersonalizationLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.personalization";
    public String DisplayName => _os.T("personalization");
    public String Subtitle => _os.T("personalization_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf53f";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        List<LumuiOptionItem> accentOptions = [];
        for (Int32 i = 0; i < WpoThemeCatalog.Accents.Count; i++)
        {
            WpoAccentOption acc = WpoThemeCatalog.Accents[i];
            accentOptions.Add(new LumuiOptionItem
            {
                Id = acc.Id,
                Label = acc.DisplayName,
                Accent = acc.SwatchHex
            });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.personalization",
            Revision = _revision,
            Title = _os.T("personalization"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("personalization"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "appearance-region",
                            Kind = "section",
                            Label = _os.T("appearance"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "appearance-mode",
                                    Kind = "optionBar",
                                    StringValue = _os.Preferences.Appearance.ToString(),
                                    ActionId = "set_appearance",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "Light", Label = _os.T("light") },
                                        new LumuiOptionItem { Id = "Dark", Label = _os.T("dark") }
                                    ]
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "accent-region",
                            Kind = "section",
                            Label = _os.T("accent_color"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "accent-choice",
                                    Kind = "choice",
                                    StringValue = _os.Preferences.AccentId,
                                    ActionId = "set_accent",
                                    Options = accentOptions
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "type-region",
                            Kind = "form",
                            Label = _os.T("text_size"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "text-scale",
                                    Kind = "optionBar",
                                    StringValue = _os.Preferences.TextScale.ToString("0.00", CultureInfo.InvariantCulture),
                                    ActionId = "set_text_scale",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "1.00", Label = _os.T("standard") },
                                        new LumuiOptionItem { Id = "1.15", Label = _os.T("large") },
                                        new LumuiOptionItem { Id = "1.30", Label = _os.T("extra_large") }
                                    ]
                                },
                                new LumuiComponent
                                {
                                    Id = "reduced-motion",
                                    Kind = "toggle",
                                    Label = _os.T("reduced_motion"),
                                    Description = _os.T("reduced_motion_desc"),
                                    BoolValue = _os.Preferences.ReducedMotion,
                                    ActionId = "toggle_motion"
                                }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["set_appearance"] = new() { Label = _os.T("appearance") },
                ["set_accent"] = new() { Label = _os.T("accent_color") },
                ["set_text_scale"] = new() { Label = _os.T("text_size") },
                ["toggle_motion"] = new() { Label = _os.T("reduced_motion") }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;

        switch (invoke.ActionId)
        {
            case "set_appearance":
                if (invoke.Input.TryGetValue("value", out String? appStr) && Enum.TryParse(appStr, out WpoAppearanceMode mode))
                {
                    _os.SetAppearance(mode);
                }
                break;

            case "set_accent":
                if (invoke.Input.TryGetValue("value", out String? accId))
                {
                    _os.SetAccent(accId);
                }
                break;

            case "set_text_scale":
                if (invoke.Input.TryGetValue("value", out String? scaleStr) && Double.TryParse(scaleStr, CultureInfo.InvariantCulture, out Double scale))
                {
                    _os.Preferences.TextScale = Math.Clamp(scale, 0.9, 1.45);
                    _os.NotifyPreferencesChanged();
                }
                break;

            case "toggle_motion":
                _os.Preferences.ReducedMotion = !_os.Preferences.ReducedMotion;
                _os.NotifyPreferencesChanged();
                break;
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class LanguageRegionLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public LanguageRegionLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.language";
    public String DisplayName => _os.T("language_region");
    public String Subtitle => _os.T("language_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf0ac";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        List<LumuiOptionItem> langItems = [];
        for (Int32 i = 0; i < OsLocalization.SupportedLanguages.Count; i++)
        {
            WpoLanguageOption opt = OsLocalization.SupportedLanguages[i];
            langItems.Add(new LumuiOptionItem
            {
                Id = opt.Code,
                Label = opt.NativeName,
                Description = opt.CultureName
            });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.language",
            Revision = _revision,
            Title = _os.T("language_region"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("language_region"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "lang-region",
                            Kind = "section",
                            Label = _os.T("language_region"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "lang-choice",
                                    Kind = "choice",
                                    StringValue = _os.Preferences.LanguageCode,
                                    ActionId = "set_language",
                                    Options = langItems
                                }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["set_language"] = new() { Label = _os.T("language_region") }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        if (invoke.Input.TryGetValue("value", out String? code))
        {
            _os.SetLanguage(code);
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class DisplayNavLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public DisplayNavLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.display";
    public String DisplayName => _os.T("display_nav");
    public String Subtitle => _os.T("display_nav_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\ue163";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        HardwareTelemetrySnapshot tel = _os.Telemetry;
        List<LumuiComponent> lockItems =
        [
            new()
            {
                Id = "dttw-toggle",
                Kind = "toggle",
                Label = "Double-tap to wake",
                Description = "Wake the display from sleep with two taps",
                BoolValue = _os.DoubleTapToWakeEnabled,
                ActionId = "toggle_dttw"
            },
            new()
            {
                Id = "pin-toggle",
                Kind = "toggle",
                Label = "Lock screen passcode",
                Description = _os.HasLockScreenPin ? "4-digit PIN active (default 1234)" : "Swipe up to unlock without PIN",
                BoolValue = _os.HasLockScreenPin,
                ActionId = "toggle_pin"
            }
        ];
        if (_os.HasFingerprintSensor)
        {
            lockItems.Add(new LumuiComponent
            {
                Id = "fp-toggle",
                Kind = "toggle",
                Label = "Fingerprint unlock",
                Description = "Hardware fingerprint sensor detected",
                BoolValue = _os.FingerprintUnlockEnabled,
                ActionId = "toggle_fp"
            });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.display",
            Revision = _revision,
            Title = _os.T("display_nav"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("display_nav"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "brightness-region",
                            Kind = "form",
                            Label = _os.T("brightness"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "brightness-slider",
                                    Kind = "slider",
                                    Label = _os.T("brightness"),
                                    NumberValue = tel.BrightnessPercent,
                                    Min = 15,
                                    Max = 100,
                                    Step = 5,
                                    Unit = "%",
                                    ActionId = "set_brightness"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "lock-region",
                            Kind = "form",
                            Label = "Lock screen & wake",
                            Items = lockItems
                        },
                        new LumuiRegion
                        {
                            Id = "nav-region",
                            Kind = "section",
                            Label = _os.T("nav_bar"),
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "nav-mode",
                                    Kind = "optionBar",
                                    StringValue = _os.VirtualNavMode.ToString(),
                                    ActionId = "set_nav_mode",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "Auto", Label = _os.T("nav_auto") },
                                        new LumuiOptionItem { Id = "AlwaysOn", Label = _os.T("nav_always") },
                                        new LumuiOptionItem { Id = "AlwaysOff", Label = _os.T("nav_hidden") }
                                    ]
                                },
                                new LumuiComponent
                                {
                                    Id = "hw-nav-info",
                                    Kind = "valueDisplay",
                                    Label = "Physical buttons",
                                    StringValue = tel.HasPhysicalNavButtons ? "Detected" : "None detected"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "frontend-region",
                            Kind = "section",
                            Label = "LUMUI Frontend",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "cap-glow",
                                    Kind = "toggle",
                                    Label = "Capacitive button backlit glow",
                                    Description = "Illuminate Back, Home and Search hardware buttons",
                                    BoolValue = _os.CapacitiveButtonGlowEnabled,
                                    ActionId = "toggle_cap_glow"
                                },
                                new LumuiComponent
                                {
                                    Id = "ui-backend",
                                    Kind = "optionBar",
                                    StringValue = LumosUiBackendSelector.ReadConfiguredMode(),
                                    ActionId = "set_ui_backend",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "auto", Label = "Auto" },
                                        new LumuiOptionItem { Id = "native", Label = "Lite AOT (256 MB)" },
                                        new LumuiOptionItem { Id = "avalonia", Label = "Avalonia (GPU)" }
                                    ]
                                },
                                new LumuiComponent
                                {
                                    Id = "ui-ram-info",
                                    Kind = "valueDisplay",
                                    Label = "Active frontend",
                                    StringValue = $"{LumosUiBackendSelector.ResolveActiveFrontendId()} ({LumosUiBackendSelector.ReadTotalRamMegabytes()} MB RAM)"
                                }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["set_brightness"] = new() { Label = _os.T("brightness") },
                ["set_nav_mode"] = new() { Label = _os.T("nav_bar") },
                ["toggle_cap_glow"] = new() { Label = "Capacitive button glow" },
                ["set_ui_backend"] = new() { Label = "LUMUI Frontend" },
                ["toggle_dttw"] = new() { Label = "Double-tap to wake" },
                ["toggle_pin"] = new() { Label = "Lock screen passcode" },
                ["toggle_fp"] = new() { Label = "Fingerprint unlock" }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        if (String.Equals(invoke.ActionId, "set_brightness", StringComparison.Ordinal) &&
            invoke.Input.TryGetValue("value", out String? bStr) &&
            Double.TryParse(bStr, CultureInfo.InvariantCulture, out Double bVal))
        {
            _os.SetBrightness((Int32)Math.Round(bVal));
        }
        else if (String.Equals(invoke.ActionId, "set_nav_mode", StringComparison.Ordinal) &&
                 invoke.Input.TryGetValue("value", out String? mStr) &&
                 Enum.TryParse(mStr, out VirtualNavBarMode mode))
        {
            _os.SetVirtualNavMode(mode);
        }
        else if (String.Equals(invoke.ActionId, "toggle_cap_glow", StringComparison.Ordinal))
        {
            _os.CapacitiveButtonGlowEnabled = !_os.CapacitiveButtonGlowEnabled;
        }
        else if (String.Equals(invoke.ActionId, "set_ui_backend", StringComparison.Ordinal) &&
                 invoke.Input.TryGetValue("value", out String? uiMode))
        {
            LumosUiBackendSelector.SaveConfiguredMode(uiMode);
            _os.NotifyPreferencesChanged();
        }
        else if (String.Equals(invoke.ActionId, "toggle_dttw", StringComparison.Ordinal))
        {
            _os.DoubleTapToWakeEnabled = !_os.DoubleTapToWakeEnabled;
        }
        else if (String.Equals(invoke.ActionId, "toggle_pin", StringComparison.Ordinal))
        {
            _os.SetLockScreenPin(_os.HasLockScreenPin ? null : "1234");
        }
        else if (String.Equals(invoke.ActionId, "toggle_fp", StringComparison.Ordinal))
        {
            _os.FingerprintUnlockEnabled = !_os.FingerprintUnlockEnabled;
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class BatteryLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public BatteryLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.power";
    public String DisplayName => _os.T("battery");
    public String Subtitle => _os.T("battery_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf06c";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        HardwareTelemetrySnapshot tel = _os.Telemetry;

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.battery",
            Revision = _revision,
            Title = _os.T("battery"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("battery"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "batt-level",
                            Kind = "section",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "batt-meter",
                                    Kind = "meter",
                                    Label = tel.IsCharging ? _os.T("charging") : _os.T("on_battery"),
                                    NumberValue = tel.BatteryPercent,
                                    Min = 0,
                                    Max = 100,
                                    Unit = "%"
                                },
                                new LumuiComponent
                                {
                                    Id = "saver-toggle",
                                    Kind = "toggle",
                                    Label = _os.T("battery_saver"),
                                    Description = _os.T("battery_saver_auto_hint"),
                                    BoolValue = _os.BatterySaverEnabled,
                                    ActionId = "toggle_saver"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "power-actions",
                            Kind = "section",
                            Label = _os.T("power_menu"),
                            Items =
                            [
                                new LumuiComponent { Id = "act-lock", Kind = "button", Label = _os.T("lock"), Icon = "\uf023", ActionId = "lock_now" },
                                new LumuiComponent { Id = "act-restart", Kind = "button", Label = _os.T("restart"), Icon = "\uf2f9", ActionId = "reboot" },
                                new LumuiComponent { Id = "act-off", Kind = "button", Label = _os.T("power_off"), Icon = "\uf011", Tone = "danger", ActionId = "power_off" }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["toggle_saver"] = new() { Label = _os.T("battery_saver") },
                ["lock_now"] = new() { Label = _os.T("lock") },
                ["reboot"] = new() { Label = _os.T("restart"), Confirmation = "explicit", ConfirmationPrompt = $"{_os.T("restart")}?" },
                ["power_off"] = new() { Label = _os.T("power_off"), Confirmation = "dangerous", ConfirmationPrompt = $"{_os.T("power_off")}?" }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        switch (invoke.ActionId)
        {
            case "toggle_saver":
                _os.SetBatterySaverManual(!_os.BatterySaverEnabled);
                break;
            case "lock_now":
                _os.LockDevice();
                break;
            case "reboot":
                _os.ExecutePowerCommand(OsPowerState.Rebooting);
                break;
            case "power_off":
                _os.ExecutePowerCommand(OsPowerState.PoweringOff);
                break;
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class AccessibilityLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public AccessibilityLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.accessibility";
    public String DisplayName => _os.T("accessibility");
    public String Subtitle => _os.T("accessibility_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf29a";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.accessibility",
            Revision = _revision,
            Title = _os.T("accessibility"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("accessibility"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "a11y-toggles",
                            Kind = "form",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "sr-toggle",
                                    Kind = "toggle",
                                    Label = _os.T("screen_reader"),
                                    Description = _os.T("screen_reader_desc"),
                                    BoolValue = _os.Preferences.ScreenReaderEnabled,
                                    ActionId = "toggle_sr"
                                },
                                new LumuiComponent
                                {
                                    Id = "guided-toggle",
                                    Kind = "toggle",
                                    Label = _os.T("guided_controls"),
                                    Description = _os.T("guided_controls_desc"),
                                    BoolValue = _os.Preferences.GuidedNavigationMode,
                                    ActionId = "toggle_guided"
                                },
                                new LumuiComponent
                                {
                                    Id = "hc-toggle",
                                    Kind = "toggle",
                                    Label = _os.T("high_contrast"),
                                    Description = _os.T("high_contrast_desc"),
                                    BoolValue = _os.Preferences.HighContrast,
                                    ActionId = "toggle_hc"
                                }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["toggle_sr"] = new() { Label = _os.T("screen_reader") },
                ["toggle_guided"] = new() { Label = _os.T("guided_controls") },
                ["toggle_hc"] = new() { Label = _os.T("high_contrast") }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        switch (invoke.ActionId)
        {
            case "toggle_sr":
                _os.Preferences.ScreenReaderEnabled = !_os.Preferences.ScreenReaderEnabled;
                if (_os.Preferences.ScreenReaderEnabled)
                {
                    _os.Preferences.GuidedNavigationMode = true;
                }
                _os.NotifyPreferencesChanged();
                break;

            case "toggle_guided":
                _os.Preferences.GuidedNavigationMode = !_os.Preferences.GuidedNavigationMode;
                _os.NotifyPreferencesChanged();
                break;

            case "toggle_hc":
                _os.Preferences.HighContrast = !_os.Preferences.HighContrast;
                _os.NotifyPreferencesChanged();
                break;
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class ConnectivityLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;

    public ConnectivityLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.connectivity";
    public String DisplayName => _os.T("connectivity");
    public String Subtitle => _os.T("connectivity_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf1eb";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        HardwareTelemetrySnapshot tel = _os.Telemetry;
        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.connectivity",
            Revision = _revision,
            Title = _os.T("connectivity"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("connectivity"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "radios",
                            Kind = "list",
                            Items =
                            [
                                new LumuiComponent { Id = "c-wifi", Kind = "valueDisplay", Label = "Wi-Fi", StringValue = tel.WifiConnected ? tel.WifiSsid : "Off" },
                                new LumuiComponent { Id = "c-cell", Kind = "valueDisplay", Label = "Cellular", StringValue = tel.ModemReady ? "Ready" : "Unavailable" },
                                new LumuiComponent { Id = "c-loc", Kind = "valueDisplay", Label = "Location", StringValue = tel.GpsReady ? "Ready" : "Off" },
                                new LumuiComponent { Id = "c-aud", Kind = "valueDisplay", Label = "Audio", StringValue = tel.AudioCodecReady ? "Ready" : "Unavailable" }
                            ]
                        }
                    ]
                }
            ],
            Actions = []
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class AboutPhoneLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;
    private String? _tapHint;

    public AboutPhoneLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.about";
    public String DisplayName => _os.T("about_phone");
    public String Subtitle => _os.T("about_phone_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf05a";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        HardwareTelemetrySnapshot tel = _os.Telemetry;
        List<LumuiComponent> items =
        [
            new() { Id = "ab-model", Kind = "valueDisplay", Label = "Device", StringValue = tel.DeviceModel },
            new() { Id = "ab-os", Kind = "valueDisplay", Label = "Operating system", StringValue = "LUMOS 1.0" },
            new() { Id = "ab-stack", Kind = "valueDisplay", Label = "Hardware platform", StringValue = "WPO Driver & Boot Stack" },
            new() { Id = "ab-kernel", Kind = "valueDisplay", Label = "Kernel", StringValue = tel.KernelVersion },
            new()
            {
                Id = "ab-build",
                Kind = "button",
                Label = _os.T("build_number"),
                Description = _os.DeveloperOptionsUnlocked
                    ? "1.0.2026.1120 (Developer options active)"
                    : "1.0.2026.1120",
                Icon = "\uf2db",
                ActionId = "tap_build"
            }
        ];

        if (!String.IsNullOrWhiteSpace(_tapHint))
        {
            items.Add(new LumuiComponent
            {
                Id = "ab-hint",
                Kind = "alert",
                Title = _os.T("developer_options"),
                Message = _tapHint,
                Tone = "info"
            });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.about",
            Revision = _revision,
            Title = _os.T("about_phone"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("about_phone"),
                    Role = "detail",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "about-info",
                            Kind = "list",
                            Items = items
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["tap_build"] = new() { Label = _os.T("build_number") }
            }
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        if (String.Equals(invoke.ActionId, "tap_build", StringComparison.Ordinal))
        {
            _tapHint = _os.RegisterBuildNumberTap();
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface(), _tapHint));
    }
}

public sealed class DeveloperOptionsLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private readonly RemoteLumuiClient _lumuiClient = new();
    private Int32 _revision = 1;
    private String _lumuiUrl = "https://lumuiopensource.com/demo/";
    private String _inspectorOutput = "Ready";

    public DeveloperOptionsLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.developer";
    public String DisplayName => _os.T("developer_options");
    public String Subtitle => _os.T("developer_sub");
    public String Category => _os.T("settings");
    public String IconGlyph => "\uf120";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        HardwareTelemetrySnapshot tel = _os.Telemetry;
        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "settings.developer",
            Revision = _revision,
            Title = _os.T("developer_options"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("developer_options"),
                    Role = "settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "dev-state",
                            Kind = "form",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "dev-toggle",
                                    Kind = "toggle",
                                    Label = _os.T("developer_options"),
                                    BoolValue = _os.DeveloperOptionsUnlocked,
                                    ActionId = "disable_dev"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "dev-usb",
                            Kind = "section",
                            Label = "USB Linux terminal",
                            Items =
                            [
                                new LumuiComponent { Id = "dev-usb-stat", Kind = "valueDisplay", Label = "Endpoint", StringValue = tel.UsbTerminalActive ? "/dev/ttyGS0 and 172.16.42.1:2325" : "Inactive" },
                                new LumuiComponent { Id = "dev-usb-cmd", Kind = "codeBlock", Label = "Host command", Text = "WPO-Linux shell" },
                                new LumuiComponent { Id = "dev-reboot-usb", Kind = "button", Label = _os.T("restart_usb"), Icon = "\uf2f9", ActionId = "reboot_usb" }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "dev-telemetry",
                            Kind = "list",
                            Label = "Hardware telemetry",
                            Items =
                            [
                                new LumuiComponent { Id = "dev-mv", Kind = "valueDisplay", Label = "Battery voltage", StringValue = $"{tel.BatteryMillivolts} mV" },
                                new LumuiComponent { Id = "dev-temp", Kind = "valueDisplay", Label = "PMIC temperature", StringValue = $"{tel.DieTempCelsius:0.0} °C" },
                                new LumuiComponent { Id = "dev-disp", Kind = "valueDisplay", Label = "Display server", StringValue = tel.DisplayServer }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "dev-lumui",
                            Kind = "form",
                            Label = "LUMUI surface inspector",
                            Items =
                            [
                                new LumuiComponent { Id = "lumui-url", Kind = "textField", Label = "Surface URL", StringValue = _lumuiUrl, ActionId = "fetch_lumui" },
                                new LumuiComponent { Id = "lumui-fetch", Kind = "button", Label = "Validate remote surface", Icon = "\uf0ac", ActionId = "fetch_lumui" },
                                new LumuiComponent { Id = "lumui-dump", Kind = "button", Label = "Inspect local surface JSON", Icon = "\uf15c", ActionId = "dump_local" },
                                new LumuiComponent { Id = "lumui-out", Kind = "codeBlock", Label = "Result", Text = _inspectorOutput }
                            ]
                        }
                    ]
                }
            ],
            Actions = new Dictionary<String, LumuiActionDefinition>
            {
                ["disable_dev"] = new() { Label = _os.T("developer_options") },
                ["reboot_usb"] = new() { Label = _os.T("restart_usb"), Confirmation = "explicit", ConfirmationPrompt = $"{_os.T("restart_usb")}?" },
                ["fetch_lumui"] = new() { Label = "Fetch remote surface" },
                ["dump_local"] = new() { Label = "Inspect JSON" }
            }
        };
    }

    public async Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _revision++;
        switch (invoke.ActionId)
        {
            case "disable_dev":
                _os.DisableDeveloperOptions();
                return LumuiActionResult.Completed(invoke.MessageId, _os.ActiveSurface ?? BuildSurface());

            case "reboot_usb":
                _os.ExecutePowerCommand(OsPowerState.RebootingToUsbBootloader);
                break;

            case "dump_local":
                LumuiSurfaceDocument? sample = _os.FindNativeApp("wpo.power")?.BuildSurface();
                if (sample is not null)
                {
                    String json = JsonSerializer.Serialize(sample, LumuiJsonContext.Default.LumuiSurfaceDocument);
                    _inspectorOutput = json.Length > 900 ? json[..900] + "\n..." : json;
                }
                break;

            case "fetch_lumui":
                if (invoke.Input.TryGetValue("lumui-url", out String? entered) && !String.IsNullOrWhiteSpace(entered))
                {
                    _lumuiUrl = entered.Trim();
                }

                (_, String status, _) = await _lumuiClient.LoadSurfaceAsync(_lumuiUrl, cancellationToken);
                _inspectorOutput = status;
                break;
        }

        return LumuiActionResult.Completed(invoke.MessageId, BuildSurface());
    }
}

public sealed class CameraLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;

    public CameraLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.camera";
    public String DisplayName => _os.T("camera");
    public String Subtitle => _os.T("camera_ready");
    public String Category => _os.T("filter_system");
    public String IconGlyph => "\uf030";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "camera.main",
            Revision = 1,
            Title = _os.T("camera"),
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = _os.T("camera"),
                    Role = "media",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "cam-status",
                            Kind = "section",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "cam-info",
                                    Kind = "alert",
                                    Title = _os.T("camera_ready"),
                                    Message = _os.T("camera_desc"),
                                    Tone = "info"
                                }
                            ]
                        }
                    ]
                }
            ],
            Actions = []
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class FmRadioLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;
    private String _message = String.Empty;

    public FmRadioLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.radio";
    public String DisplayName => "FM Radio";
    public String Subtitle => "WCN3680 hardware tuner with 3.5mm earphone antenna";
    public String Category => _os.T("filter_media");
    public String IconGlyph => "\uf519";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        FmRadioStatus st = _os.FmRadio.ReadStatus();
        String freqLabel = $"{st.FrequencyMhz:F1} MHz";
        Boolean isPreset = false;
        for (Int32 i = 0; i < _os.FmRadio.Presets.Count; i++)
        {
            if (Math.Abs(_os.FmRadio.Presets[i] - st.FrequencyMhz) < 0.05)
            {
                isPreset = true;
                break;
            }
        }

        List<LumuiComponent> tunerItems =
        [
            new()
            {
                Id = "fm-status",
                Kind = "alert",
                Title = st.IsPoweredOn ? $"{freqLabel}  ({st.SignalStrengthPercent}%)" : $"{freqLabel}  (Off)",
                Message = String.IsNullOrWhiteSpace(_message) ? st.StatusNote : _message,
                Tone = st.IsPoweredOn ? "success" : (st.EarphoneAntennaConnected ? "info" : "warning")
            },
            new()
            {
                Id = "fm-power",
                Kind = "toggle",
                Label = "FM Tuner Power",
                Description = st.EarphoneAntennaConnected ? "3.5mm earphone antenna connected" : "Plug in 3.5mm earphones for reception",
                BoolValue = st.IsPoweredOn,
                ActionId = "toggle_power"
            },
            new()
            {
                Id = "fm-seek-down",
                Kind = "button",
                Label = "Seek Previous",
                Description = "Scan down FM band",
                Icon = "\uf048",
                ActionId = "seek_down"
            },
            new()
            {
                Id = "fm-step-down",
                Kind = "button",
                Label = "-0.1 MHz",
                Description = "Fine tune down",
                Icon = "\uf053",
                ActionId = "step_down"
            },
            new()
            {
                Id = "fm-step-up",
                Kind = "button",
                Label = "+0.1 MHz",
                Description = "Fine tune up",
                Icon = "\uf054",
                ActionId = "step_up"
            },
            new()
            {
                Id = "fm-seek-up",
                Kind = "button",
                Label = "Seek Next",
                Description = "Scan up FM band",
                Icon = "\uf051",
                ActionId = "seek_up"
            },
            new()
            {
                Id = "fm-override",
                Kind = "toggle",
                Label = "Allow Without Earphones",
                Description = "Enable tuner even when 3.5mm jack sense is absent",
                BoolValue = _os.FmRadio.AllowWithoutHeadset,
                ActionId = "toggle_override"
            },
            new()
            {
                Id = "fm-pin",
                Kind = "button",
                Label = isPreset ? "Remove Preset" : "Save Station Preset",
                Description = freqLabel,
                Icon = "\uf005",
                ActionId = "toggle_preset"
            }
        ];

        Dictionary<String, LumuiActionDefinition> actions = new()
        {
            ["toggle_power"] = new() { Label = "Power" },
            ["seek_down"] = new() { Label = "Seek Previous" },
            ["step_down"] = new() { Label = "-0.1 MHz" },
            ["step_up"] = new() { Label = "+0.1 MHz" },
            ["seek_up"] = new() { Label = "Seek Next" },
            ["toggle_override"] = new() { Label = "Override" },
            ["toggle_preset"] = new() { Label = "Preset" }
        };

        List<LumuiComponent> presetItems = [];
        for (Int32 i = 0; i < _os.FmRadio.Presets.Count; i++)
        {
            Double f = _os.FmRadio.Presets[i];
            String aid = $"tune:{f:F1}";
            actions[aid] = new LumuiActionDefinition { Label = $"{f:F1} MHz" };
            presetItems.Add(new LumuiComponent
            {
                Id = $"preset-{i}",
                Kind = "button",
                Label = $"{f:F1} MHz",
                Description = "Saved station",
                Icon = "\uf519",
                ActionId = aid
            });
        }

        List<LumuiRegion> regions =
        [
            new() { Id = "fm-tuner", Kind = "section", Label = "FM Tuner (87.5 - 108.0 MHz)", Items = tunerItems }
        ];
        if (presetItems.Count > 0)
        {
            regions.Add(new LumuiRegion { Id = "fm-presets", Kind = "list", Label = "Saved Stations", Items = presetItems });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "radio.fm",
            Revision = _revision,
            Title = "FM Radio",
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = "FM Radio",
                    Role = "media",
                    Regions = regions
                }
            ],
            Actions = actions
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;
        _message = String.Empty;

        switch (invoke.ActionId)
        {
            case "toggle_power":
                FmRadioStatus cur = _os.FmRadio.ReadStatus();
                Boolean targetOn = !cur.IsPoweredOn;
                if (!_os.FmRadio.SetPower(targetOn) && targetOn)
                {
                    _message = "Connect wired 3.5mm earphones to act as the FM antenna, or enable override.";
                }

                break;
            case "seek_down":
                _os.FmRadio.Seek(up: false);
                break;
            case "step_down":
                _os.FmRadio.Step(-0.1);
                break;
            case "step_up":
                _os.FmRadio.Step(0.1);
                break;
            case "seek_up":
                _os.FmRadio.Seek(up: true);
                break;
            case "toggle_override":
                _os.FmRadio.AllowWithoutHeadset = !_os.FmRadio.AllowWithoutHeadset;
                break;
            case "toggle_preset":
                _os.FmRadio.TogglePreset(_os.FmRadio.ReadStatus().FrequencyMhz);
                break;
            default:
                if (invoke.ActionId.StartsWith("tune:", StringComparison.Ordinal) &&
                    Double.TryParse(invoke.ActionId[5..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out Double freq))
                {
                    _os.FmRadio.Tune(freq);
                }

                break;
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}

public sealed class AppStoreLumuiApp : ILumuiAppProvider
{
    private readonly OsLifecycleManager _os;
    private Int32 _revision = 1;
    private String _packageName = "firefox";
    private String _lastResult = String.Empty;

    public AppStoreLumuiApp(OsLifecycleManager os) => _os = os;

    public String AppId => "wpo.packages";
    public String DisplayName => "LUMOS Store";
    public String Subtitle => "First-party .lumosapp & xbps Linux software";
    public String Category => _os.T("filter_linux");
    public String IconGlyph => "\uf290";
    public String AccentColorKey => "Accent";

    public LumuiSurfaceDocument BuildSurface()
    {
        Boolean xbpsReady = LumosPackageManager.IsXbpsAvailable();
        IReadOnlyList<LumosPackageEntry> featured = LumosPackageManager.FeaturedStoreCatalog;
        List<LumuiComponent> items = [];
        Dictionary<String, LumuiActionDefinition> actions = new()
        {
            ["install_custom"] = new() { Label = "Install via xbps" },
            ["search_custom"] = new() { Label = "Search xbps" }
        };

        for (Int32 i = 0; i < featured.Count; i++)
        {
            LumosPackageEntry app = featured[i];
            Boolean installed = OperatingSystem.IsLinux() &&
                                (File.Exists(app.ExecCommand.Split(' ')[0]) ||
                                 File.Exists($"/data/lumos/xbps/usr/bin/{app.PackageName}"));
            String actionId = installed ? $"launch:{app.Id}" : $"install:{app.PackageName}:{app.Name}";
            actions[actionId] = new LumuiActionDefinition { Label = app.Name };
            items.Add(new LumuiComponent
            {
                Id = $"store-{i}",
                Kind = "button",
                Label = $"{app.Name}  ({app.Category})",
                Description = installed ? $"Installed ({app.Backend}) - tap to open" : $"{app.Summary} [{app.Backend}]",
                Icon = installed ? "\uf04b" : app.IconGlyph,
                ActionId = actionId
            });
        }

        List<LumuiComponent> customItems =
        [
            new()
            {
                Id = "pkg-backend",
                Kind = "alert",
                Title = xbpsReady ? "xbps ARMv7 Package Backend Ready" : "LUMOS Core Catalog",
                Message = xbpsReady
                    ? "Pure Debian-free Void xbps ARMv7 repository ready. Apps install into /data/lumos/xbps and register as standalone LUMOS apps."
                    : "Core .lumosapp manifests active. Connect Wi-Fi or USB to install xbps Linux software.",
                Tone = xbpsReady ? "success" : "info"
            },
            new() { Id = "pkg-input", Kind = "textField", Label = "xbps package name (e.g. firefox, vlc, htop)", StringValue = _packageName, ActionId = "install_custom" },
            new() { Id = "pkg-search", Kind = "button", Label = "Search Repository", Icon = "\uf002", ActionId = "search_custom" },
            new() { Id = "pkg-go", Kind = "button", Label = "Install Package", Icon = "\uf019", ActionId = "install_custom" }
        ];
        if (!String.IsNullOrWhiteSpace(_lastResult))
        {
            customItems.Add(new LumuiComponent { Id = "pkg-out", Kind = "alert", Title = "Store Output", Message = _lastResult, Tone = "info" });
        }

        return new LumuiSurfaceDocument
        {
            LumuiSurface = "1.0",
            AppId = AppId,
            SurfaceId = "apps.store",
            Revision = _revision,
            Title = "LUMOS Store",
            RequestedPageId = "main",
            Pages =
            [
                new LumuiPage
                {
                    Id = "main",
                    Title = "LUMOS Store",
                    Role = "application",
                    Regions =
                    [
                        new LumuiRegion { Id = "featured", Kind = "list", Label = "Featured Software", Items = items },
                        new LumuiRegion { Id = "custom", Kind = "form", Label = "xbps Package Manager", Items = customItems }
                    ]
                }
            ],
            Actions = actions
        };
    }

    public Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        _revision++;

        if (invoke.Input.TryGetValue("pkg-input", out String? entered) && !String.IsNullOrWhiteSpace(entered))
        {
            _packageName = entered.Trim();
        }

        if (invoke.ActionId.StartsWith("launch:", StringComparison.Ordinal))
        {
            String id = invoke.ActionId["launch:".Length..];
            if (_os.PackageManager.TryLaunchExternalProcess(id, id, out Int32 pid, out String msg))
            {
                _lastResult = msg;
            }
            else
            {
                OsAppEntry? found = _os.FindInstalledApp(id);
                if (found is not null && !String.IsNullOrEmpty(found.NativeAppId))
                {
                    _os.OpenNativeLumuiApp(found.NativeAppId);
                }

                _lastResult = $"Opened {id}";
            }

            return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
        }

        if (String.Equals(invoke.ActionId, "search_custom", StringComparison.Ordinal))
        {
            (_, String searchOut) = LumosPackageManager.SearchStorePackages(_packageName);
            _lastResult = String.IsNullOrWhiteSpace(searchOut) ? "No matching packages found." : searchOut;
            return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
        }

        String? targetPkg = null;
        String displayName = _packageName;
        if (invoke.ActionId.StartsWith("install:", StringComparison.Ordinal))
        {
            String[] parts = invoke.ActionId["install:".Length..].Split(':', 2);
            targetPkg = parts[0];
            displayName = parts.Length > 1 ? parts[1] : parts[0];
        }
        else if (String.Equals(invoke.ActionId, "install_custom", StringComparison.Ordinal))
        {
            targetPkg = _packageName;
        }

        if (!String.IsNullOrWhiteSpace(targetPkg))
        {
            (Boolean ok, String output) = LumosPackageManager.InstallPackage(targetPkg, displayName);
            _lastResult = String.IsNullOrWhiteSpace(output) ? (ok ? $"Installed {displayName}" : $"Failed to install {displayName}") : output;
            if (ok)
            {
                _os.RefreshInstalledApps();
            }
        }

        return Task.FromResult(LumuiActionResult.Completed(invoke.MessageId, BuildSurface()));
    }
}
