using System.Diagnostics;
using System.Globalization;
using System.Text;
using LUMOS.UI;
using LUMOS.Core;

namespace LUMOS.Shell;

/// <summary>
/// LUMUI Settings application with presentation-driven Personalization.
/// Replaces crowded multi-topic tabs with a spacious category hub and dedicated,
/// focused sub-pages (Wi-Fi + Connect/Password, Sound + Output + Tone, Display,
/// Personalization, Quick Actions, Battery, Lock Screen + Custom PIN, Navigation,
/// Per-App Permissions, Language &amp; Time, and About + Confirmed Power Actions).
/// </summary>
internal sealed class LumosSettingsApp : IDisposable
{
    private readonly LiteShellRuntime _rt;
    private readonly LumuiFramebufferFrontend _lumui = new();
    private readonly LumosAlsaAudioEngine _chimeAudio = new();

    private String _page = "hub";
    private Int32 _scrollPx;
    private Int32 _lastPageContentH;
    private Int32 _lastPageViewH;
    private LumuiConfirmDialog? _confirm;
    private LumuiContextMenuSpec? _contextMenu;
    private String? _contextTargetQaId;
    private String? _openPersChoiceId;

    // Quick Actions live visual drag-and-drop state (up to 18 pinned!)
    private readonly (Int32 X, Int32 Y, Int32 W, Int32 H)[] _qaSlotRects = new (Int32, Int32, Int32, Int32)[LumosQuickActionStore.MaxPinned];
    private Int32 _qaSlotCount;
    private Int32 _qaDragIdx = -1;
    private String? _qaDragId;
    private Boolean _qaDragging;
    private Int32 _qaDragX;
    private Int32 _qaDragY;
    private Int32 _qaDropHoverIdx = -1;

    // Wi-Fi & Bluetooth state (backed by real kernel drivers!)
    private WifiLiveSnapshot _wifiSnap = LumosWifiManager.ReadSnapshot();
    private BluetoothLiveSnapshot _btSnap = LumosBluetoothManager.ReadSnapshot();
    private String _wifiSelectedSsid = String.Empty;
    private Boolean _wifiSelectedSecured = true;
    private String _wifiPassword = String.Empty;
    private Boolean _wifiShowPassword;
    private Boolean _wifiKeyboardOpen;

    // Permissions drill-down
    private String _selectedPermAppId = String.Empty;
    private String _selectedPermAppName = String.Empty;

    // PIN setup sub-page
    private Int32 _pinStage; // 0 = enter new PIN (4..16 digits), 1 = confirm PIN
    private String _pinFirst = String.Empty;
    private String _pinEntry = String.Empty;
    private String _pinFeedback = String.Empty;

    // Sound chime preview & sleep timeout
    private Int32 _selectedChimeIdx;
    private Int32 _sleepTimeoutIdx = 1; // 0=30s, 1=1m, 2=2m, 3=Never

    // Storage distribution breakdown (real /data filesystem scan)
    private sealed record StorageCategoryInfo(String Name, Int32 Glyph, UInt32 Color, Int64 Bytes, Int32 FileCount, String Subtitle);
    private Int64 _storageTotalBytes;
    private Int64 _storageUsedBytes;
    private Int64 _storageFreeBytes;
    private Int64 _storageCacheBytes;
    private Boolean _storageLoaded;
    private readonly List<StorageCategoryInfo> _storageCategories = [];

    private static readonly (String Title, String File)[] Chimes =
    [
        ("Horizon", "/opt/lumos/media/Horizon.wav")
    ];

    private static readonly (String Id, String Label)[] SleepTimeouts =
    [
        ("30", "30 seconds"),
        ("60", "1 minute"),
        ("120", "2 minutes"),
        ("0", "Never")
    ];

    private static readonly (String AppId, String AppName, LumosPermission[] Perms)[] PermissionApps =
    [
        ("browser",    "Browser",     [LumosPermission.HardwareNetwork]),
        ("calendar",   "Calendar",    [LumosPermission.HardwareNetwork]),
        ("camera",     "Camera",      [LumosPermission.HardwareCamera, LumosPermission.StorageMedia]),
        ("clock",      "Clock",       [LumosPermission.HardwareAudio]),
        ("files",      "Files",       [LumosPermission.StorageFiles, LumosPermission.StorageMedia]),
        ("radio",      "FM Radio",    [LumosPermission.HardwareFmRadio, LumosPermission.HardwareAudio]),
        ("maps",       "Maps",        [LumosPermission.HardwareNetwork, LumosPermission.StorageFiles]),
        ("music",      "Music",       [LumosPermission.HardwareAudio, LumosPermission.StorageMedia]),
        ("notes",      "Notes",       [LumosPermission.StorageFiles]),
        ("people",     "People",      [LumosPermission.StorageFiles]),
        ("photos",     "Photos",      [LumosPermission.StorageMedia]),
        ("recorder",   "Recorder",    [LumosPermission.HardwareAudio, LumosPermission.StorageMedia]),
        ("tasks",      "Tasks",       [LumosPermission.StorageFiles]),
        ("terminal",   "Terminal",    [LumosPermission.SystemProcessControl, LumosPermission.StorageFiles]),
        ("weather",    "Weather",     [LumosPermission.HardwareNetwork])
    ];

    public LumosSettingsApp(LiteShellRuntime rt)
    {
        _rt = rt;
        LoadSleepTimeout();
        LoadChimeSelection();

        String? sub = rt.InitialAppSubArg;
        if (!String.IsNullOrWhiteSpace(sub))
        {
            NavigateToInitialSubArg(sub);
        }
        else if (rt.InitialSettingsTab >= 0)
        {
            NavigateToTabIndex(rt.InitialSettingsTab);
        }
    }

    public Boolean NeedsPeriodicTick =>
        _chimeAudio.IsPlaying ||
        (_page == "wifi" && (_wifiSnap.IsScanning || _wifiSnap.IsConnecting)) ||
        (_page == "bluetooth" && (_btSnap.IsScanning || _btSnap.Discovered.Any(d => d.IsConnecting)));

    public void NavigateToTabIndex(Int32 tab)
    {
        String dest = tab switch
        {
            0 => "personalization",
            1 => "display",
            2 => "wifi",
            3 => "permissions",
            4 => "about",
            5 => "quickactions",
            6 => "sound",
            7 => "battery",
            8 => "lockscreen",
            9 => "language",
            10 => "navigation",
            _ => "hub"
        };
        Navigate(dest);
    }

    private void NavigateToInitialSubArg(String sub)
    {
        String low = sub.Trim().ToLowerInvariant();
        if (Int32.TryParse(low, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 idx))
        {
            NavigateToTabIndex(idx);
            return;
        }

        Navigate(low switch
        {
            "wifi" or "network" => "wifi",
            "bluetooth" or "bt" => "bluetooth",
            "sound" or "audio" => "sound",
            "display" => "display",
            "personalization" or "style" or "theme" => "personalization",
            "presentation" or "mosaic" or "ui" => "presentation",
            "location" or "gps" or "gnss" => "location",
            "quickactions" or "qa" => "quickactions",
            "battery" or "power" => "battery",
            "storage" or "disk" or "space" => "storage",
            "lock" or "lockscreen" => "lockscreen",
            "navigation" or "nav" => "navigation",
            "permissions" or "perms" => "permissions",
            "sideload" or "unknown" => "sideload",
            "language" or "time" => "language",
            "about" or "system" => "about",
            _ => "hub"
        });
    }

    private void Navigate(String dest)
    {
        _chimeAudio.Stop();
        _confirm = null;
        _lumui.CloseComboIfOpen();
        _page = dest;
        _scrollPx = 0;
        _wifiKeyboardOpen = false;
        if (dest == "storage")
        {
            RefreshStorageSnapshot();
        }
        else if (dest == "location")
        {
            _rt.AppContext.Location.RequestRefresh();
        }
        else if (dest == "presentation")
        {
            LumosPresentationRegistry.ReloadExternalPacks();
        }
        else if (dest == "wifi")
        {
            _wifiSnap = LumosWifiManager.ReadSnapshot();
            if (_rt.WifiOn && _wifiSnap.Networks.Count == 0 && !_wifiSnap.IsScanning)
            {
                LumosWifiManager.RequestScan();
                _wifiSnap = LumosWifiManager.ReadSnapshot();
            }
        }
        else if (dest == "bluetooth")
        {
            _btSnap = LumosBluetoothManager.ReadSnapshot();
            if (_btSnap.IsEnabled && _btSnap.Discovered.Count == 0 && !_btSnap.IsScanning)
            {
                LumosBluetoothManager.StartInquiryScanAsync();
                _btSnap = LumosBluetoothManager.ReadSnapshot();
            }
        }
        else if (dest == "wifi_connect" && String.IsNullOrEmpty(_wifiSelectedSsid))
        {
            _wifiSnap = LumosWifiManager.ReadSnapshot();
            _wifiSelectedSsid = _wifiSnap.Networks.Count > 0 ? _wifiSnap.Networks[0].Ssid : "LUMOS-5G";
            _wifiSelectedSecured = _wifiSnap.Networks.Count == 0 || _wifiSnap.Networks[0].Secured;
        }
    }

    public Boolean OnHardwareBack()
    {
        if (_contextMenu is not null)
        {
            _contextMenu = null;
            _contextTargetQaId = null;
            return true;
        }

        if (_confirm is not null)
        {
            _confirm = null;
            return true;
        }

        if (_lumui.CloseComboIfOpen())
        {
            return true;
        }

        if (_page == "wifi_connect")
        {
            if (_wifiKeyboardOpen)
            {
                _wifiKeyboardOpen = false;
                return true;
            }

            _page = "wifi";
            _scrollPx = 0;
            return true;
        }

        if (_page == "pin_change")
        {
            _page = "lockscreen";
            _scrollPx = 0;
            return true;
        }

        if (_page == "perm_app")
        {
            _page = "permissions";
            _scrollPx = 0;
            return true;
        }

        if (_page != "hub")
        {
            _chimeAudio.Stop();
            _page = "hub";
            _scrollPx = 0;
            return true;
        }

        return false;
    }

    public Boolean IsCapturingDrag => _qaDragging;

    public Boolean TryBeginPointerDown(Int32 x, Int32 y)
    {
        _qaDragIdx = -1;
        _qaDragId = null;
        _qaDragging = false;
        _qaDropHoverIdx = -1;

        if (_page != "quickactions" || _confirm is not null || _contextMenu is not null)
        {
            return false;
        }

        IReadOnlyList<String> pinned = _rt.QuickActions.PinnedIds;
        for (Int32 i = 0; i < _qaSlotCount && i < pinned.Count; i++)
        {
            (Int32 sx, Int32 sy, Int32 sw, Int32 sh) = _qaSlotRects[i];
            if (x >= sx && x <= sx + sw && y >= sy && y <= sy + sh)
            {
                _qaDragIdx = i;
                _qaDragId = pinned[i];
                _qaDragX = x;
                _qaDragY = y;
                _qaDropHoverIdx = i;
                return true;
            }
        }

        return false;
    }

    public Boolean TryDragMove(Int32 x, Int32 y, Int32 dx, Int32 dy)
    {
        if (_qaDragIdx < 0 || String.IsNullOrEmpty(_qaDragId))
        {
            return false;
        }

        if (!_qaDragging && (Math.Abs(dx) > _rt.Fb.Sc(14) || Math.Abs(dy) > _rt.Fb.Sc(14)))
        {
            _qaDragging = true;
        }

        if (!_qaDragging)
        {
            return false;
        }

        _qaDragX = x;
        _qaDragY = y;
        _qaDropHoverIdx = FindClosestQuickActionSlot(x, y);
        return true;
    }

    public Boolean TryDragEnd(Int32 x, Int32 y)
    {
        if (!_qaDragging)
        {
            _qaDragIdx = -1;
            _qaDragId = null;
            _qaDropHoverIdx = -1;
            return false;
        }

        Int32 target = FindClosestQuickActionSlot(x, y);
        if (!String.IsNullOrEmpty(_qaDragId) && target >= 0)
        {
            _rt.QuickActions.MovePinnedToIndex(_qaDragId, target);
        }

        _qaDragging = false;
        _qaDragIdx = -1;
        _qaDragId = null;
        _qaDropHoverIdx = -1;
        return true;
    }

    public Boolean TryHandleLongPress(Int32 x, Int32 y)
    {
        if (_page != "quickactions" || _confirm is not null || _contextMenu is not null || _qaDragging)
        {
            return false;
        }

        IReadOnlyList<String> pinned = _rt.QuickActions.PinnedIds;
        for (Int32 i = 0; i < _qaSlotCount && i < pinned.Count; i++)
        {
            (Int32 sx, Int32 sy, Int32 sw, Int32 sh) = _qaSlotRects[i];
            if (x >= sx && x <= sx + sw && y >= sy && y <= sy + sh)
            {
                QuickActionDescriptor? qa = LumosQuickActionStore.Find(pinned[i]);
                String title = qa?.Label ?? "Quick action";
                _contextTargetQaId = pinned[i];
                _qaDragIdx = -1;
                _qaDragId = null;
                Boolean canUnpin = pinned.Count > 1;
                _contextMenu = new LumuiContextMenuSpec(
                    Title: title,
                    AnchorY: sy + (sh / 2),
                    Items:
                    [
                        new LumuiContextMenuItemSpec("unpin", "Unpin", LumuiDesignTokens.Glyphs.Close, Enabled: canUnpin),
                        new LumuiContextMenuItemSpec("reset", "Reset defaults", LumuiDesignTokens.Glyphs.Refresh)
                    ]);
                return true;
            }
        }

        return false;
    }

    private Int32 FindClosestQuickActionSlot(Int32 x, Int32 y)
    {
        Int32 count = Math.Min(_qaSlotCount, _rt.QuickActions.PinnedIds.Count);
        Int32 bestIdx = -1;
        Int64 bestDist = Int64.MaxValue;
        for (Int32 i = 0; i < count; i++)
        {
            (Int32 sx, Int32 sy, Int32 sw, Int32 sh) = _qaSlotRects[i];
            if (sw <= 0 || sh <= 0) continue;
            Int32 cx = sx + (sw / 2);
            Int32 cy = sy + (sh / 2);
            Int64 d = ((Int64)(x - cx) * (x - cx)) + ((Int64)(y - cy) * (y - cy));
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    public void OnVerticalScroll(Int32 deltaY)
    {
        if (_confirm is not null || _contextMenu is not null || _qaDragging || _page is "wifi_connect" or "pin_change")
        {
            return;
        }

        Int32 viewH = _lastPageViewH > 0
            ? _lastPageViewH
            : Math.Max(_rt.Fb.Sc(120), _rt.Fb.Height - _rt.NavBarHeight - LumuiChrome.StatusBarHeight(_rt.Fb) - _rt.Fb.Sc(8));
        Int32 contentH = _lastPageContentH > 0 ? _lastPageContentH : _lumui.LastContentHeight;
        Int32 maxScroll = Math.Max(0, contentH - viewH);
        _scrollPx = Math.Clamp(_scrollPx - deltaY, 0, maxScroll);
    }

    private Int32 BeginScrollableHeader(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 barH,
        Int32 clipBot,
        String kicker,
        String title,
        LiteAction navAction = LiteAction.CloseApp,
        Int32 navGlyph = LumuiDesignTokens.Glyphs.Close)
    {
        fb.SetClip(0, barH, fb.Width, clipBot);
        return LumuiChrome.DrawPageHeader(fb, hits, th, barH - _scrollPx, kicker, title, navAction, navGlyph, clipTopMinY: barH);
    }

    public void Render(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH)
    {
        _lumui.ApplyTheme(_rt.ActiveLumuiPalette);
        Int32 pad = LumuiChrome.PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);

        switch (_page)
        {
            case "wifi":
                RenderWifi(fb, hits, th, barH, navH, pad, fw);
                break;
            case "wifi_connect":
                RenderWifiConnect(fb, hits, th, barH, navH, pad, fw);
                break;
            case "bluetooth":
                RenderBluetooth(fb, hits, th, barH, navH, pad, fw);
                break;
            case "sound":
                RenderSound(fb, hits, th, barH, navH, pad, fw);
                break;
            case "display":
                RenderDisplay(fb, hits, th, barH, navH, pad, fw);
                break;
            case "personalization":
                RenderPersonalization(fb, hits, th, barH, navH, pad, fw);
                break;
            case "presentation":
                RenderPresentation(fb, hits, th, barH, navH, pad, fw);
                break;
            case "location":
                RenderLocation(fb, hits, th, barH, navH, pad, fw);
                break;
            case "quickactions":
                RenderQuickActions(fb, hits, th, barH, navH, pad, fw);
                break;
            case "battery":
                RenderBattery(fb, hits, th, barH, navH, pad, fw);
                break;
            case "storage":
                RenderStorage(fb, hits, th, barH, navH, pad, fw);
                break;
            case "lockscreen":
                RenderLockScreen(fb, hits, th, barH, navH, pad, fw);
                break;
            case "pin_change":
                RenderPinChange(fb, hits, th, barH, navH, pad, fw);
                break;
            case "navigation":
                RenderNavigation(fb, hits, th, barH, navH, pad, fw);
                break;
            case "permissions":
                RenderPermissionsApps(fb, hits, th, barH, navH, pad, fw);
                break;
            case "sideload":
                RenderSideloadSettings(fb, hits, th, barH, navH, pad, fw);
                break;
            case "perm_app":
                RenderPermissionsDetail(fb, hits, th, barH, navH, pad, fw);
                break;
            case "language":
                RenderLanguageAndTime(fb, hits, th, barH, navH, pad, fw);
                break;
            case "about":
                RenderAbout(fb, hits, th, barH, navH, pad, fw);
                break;
            default:
                RenderHub(fb, hits, th, barH, navH);
                break;
        }

        if (_confirm is not null)
        {
            LumuiChrome.DrawConfirmSheet(fb, hits, th, navH, _confirm);
        }
        else if (_contextMenu is not null)
        {
            LumuiChrome.DrawContextMenu(fb, hits, th, navH, _contextMenu);
        }
    }

    // =========================================================================
    // SETTINGS HUB (Mosaic vertical category list)
    // =========================================================================
    private void RenderHub(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SYSTEM", "Settings");

        LumosPresentationPack activePack = LumosPresentationRegistry.Current.Pack;
        String accentName = LiteUiPrimitives.AccentNames.Length > 0
            ? LiteUiPrimitives.AccentNames[Math.Clamp(_rt.AccentIdx, 0, LiteUiPrimitives.AccentNames.Length - 1)]
            : activePack.Name;
        String outName = $"{LumosAlsaAudioEngine.GetActiveOutputShortLabel()} · {_rt.VolumePercent}%";
        String navLabel = _rt.NavBarMode switch
        {
            VirtualNavBarMode.AlwaysOn => "Always on",
            VirtualNavBarMode.AlwaysOff => "Hidden",
            _ => "Automatic"
        };
        String langName = LiteUiPrimitives.LangNames[Math.Clamp(_rt.LangIdx, 0, LiteUiPrimitives.LangNames.Length - 1)];
        WifiLiveSnapshot wifiSnap = LumosWifiManager.ReadSnapshot();
        String wifiSub = wifiSnap.IsConnected && !String.IsNullOrEmpty(wifiSnap.ConnectedSsid)
            ? wifiSnap.ConnectedSsid
            : (_rt.WifiOn ? "On" : "Off");
        BluetoothLiveSnapshot btSnap = LumosBluetoothManager.ReadSnapshot();
        String btSub = !btSnap.HasAdapter
            ? "Unavailable"
            : (!String.IsNullOrEmpty(btSnap.ConnectedAudioName)
                ? btSnap.ConnectedAudioName
                : (btSnap.IsEnabled ? "On" : "Off"));
        String batSummary = _rt.BatterySaverEnabled
            ? $"{_rt.BatteryPercent}% · Saver on"
            : (_rt.BatteryCharging
                ? $"{_rt.BatteryPercent}% · Charging"
                : (_rt.BatterySaverThresholdPercent > 0
                    ? $"{_rt.BatteryPercent}% · Auto at {_rt.BatterySaverThresholdPercent}%"
                    : $"{_rt.BatteryPercent}%"));

        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        Boolean locEnabled = _rt.AppContext.Location.IsEnabled;
        LocationFix locFix = _rt.AppContext.Location.ReadLastFix();
        String locSub = !locEnabled
            ? "Off"
            : (locFix.HasFix
                ? $"{locFix.Latitude:F4}°, {locFix.Longitude:F4}°"
                : (_rt.AppContext.Location.HasHardwareGnss ? "Finding your location..." : "Unavailable"));

        Boolean aura = pres.IsAuraChrome;
        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.hub",
            Title = "Settings",
            Pages =
            [
                new LumuiPage
                {
                    Id = "hub",
                    Title = "Settings",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "theme",
                            Kind = "list",
                            Label = "Theme",
                            Items =
                            [
                                DetailItem("hub_personal", "Personalization", $"{(th.IsDark ? "Dark" : "Light")} · {accentName}", LumuiDesignTokens.Glyphs.Palette, "nav:personalization", aura ? "#8CC63F" : null),
                                DetailItem("hub_pres", "Presentation", $"{pres.Pack.Name} · {LumosPresentationRegistry.InstalledPacks.Count} packs", LumuiDesignTokens.Glyphs.Columns, "nav:presentation", aura ? "#A855A8" : null),
                                DetailItem("hub_display", "Display", $"{(_rt.BrightnessPreset == BrightnessPresetMode.Automatic ? "Auto" : $"{_rt.BrightnessPercent}%")} · {(_rt.AutoRotateEnabled ? "Auto-rotate" : (_rt.Fb.IsLandscape ? "Landscape" : "Portrait"))}", LumuiDesignTokens.Glyphs.Sun, "nav:display", aura ? "#E8A414" : null),
                                DetailItem("hub_qa", "Quick actions", $"{_rt.QuickActions.PinnedIds.Count} pinned", LumuiDesignTokens.Glyphs.Sliders, "nav:quickactions", aura ? "#33B5E5" : null)
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "sound",
                            Kind = "list",
                            Label = "Sound",
                            Items =
                            [
                                DetailItem("hub_sound", "Sound", outName, LumuiDesignTokens.Glyphs.VolumeHigh, "nav:sound", aura ? "#E87A24" : null)
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "connectivity",
                            Kind = "list",
                            Label = "Connectivity",
                            Items =
                            [
                                DetailItem("hub_wifi", "Wi-Fi", wifiSub, LumuiDesignTokens.Glyphs.Wifi, "nav:wifi", aura ? "#3B74D4" : null),
                                DetailItem("hub_bt", "Bluetooth", btSub, LumuiDesignTokens.Glyphs.Bluetooth, "nav:bluetooth", aura ? "#5B6B7C" : null),
                                DetailItem("hub_loc", "Location", locSub, LumuiDesignTokens.Glyphs.LocationDot, "nav:location", aura ? "#48B884" : null)
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "privacy",
                            Kind = "list",
                            Label = "Privacy",
                            Items =
                            [
                                DetailItem("hub_lock", "Lock screen", _rt.PinEnabled ? $"Pin on · {LumosLockPolicy.FormatGraceLabel(_rt.PinGraceSeconds)}" : "Pin off", LumuiDesignTokens.Glyphs.Lock, "nav:lockscreen", aura ? "#D93B3B" : null),
                                DetailItem("hub_perms", "Permissions", $"{PermissionApps.Length} apps", LumuiDesignTokens.Glyphs.Shield, "nav:permissions", aura ? "#6E85D8" : null),
                                DetailItem("hub_sideload", "Install unknown apps", "Sideload .lumos sources", LumuiDesignTokens.Glyphs.Download, "nav:sideload", aura ? "#E07A2E" : null)
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "device",
                            Kind = "list",
                            Label = "Device",
                            Items =
                            [
                                DetailItem("hub_battery", "Battery", batSummary, LumuiDesignTokens.Glyphs.BatteryFull, "nav:battery", aura ? "#8CC63F" : null),
                                DetailItem("hub_storage", "Storage", $"{LiteShellRuntime.FormatStorageSize(_rt.FreeStorageBytes)} free of {LiteShellRuntime.FormatStorageSize(_rt.TotalStorageBytes)}", LumuiDesignTokens.Glyphs.HardDrive, "nav:storage", aura ? "#5B6B7C" : null),
                                DetailItem("hub_nav", "Navigation", navLabel, LumuiDesignTokens.Glyphs.Bars, "nav:navigation", aura ? "#464E58" : null),
                                DetailItem("hub_lang", "Language", $"{langName} · {(LumosClockSettings.Use24Hour ? "24h" : "12h")}", LumuiDesignTokens.Glyphs.Globe, "nav:language", aura ? "#33B5E5" : null),
                                DetailItem("hub_about", "About", $"{(!String.IsNullOrWhiteSpace(_rt.OemCustomization.DeviceName) ? $"{_rt.OemCustomization.OemName} {_rt.OemCustomization.DeviceName}".Trim() : _rt.DeviceModelName)} · LUMOS 1.0", LumuiDesignTokens.Glyphs.Mobile, "nav:about", aura ? "#5B6B7C" : null)
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // 1. WI-FI + DEDICATED CONNECT / PASSWORD VIEW
    // =========================================================================
    private void RenderWifi(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        _wifiSnap = LumosWifiManager.ReadSnapshot();
        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 listBot = fb.Height - navH - appBarH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, listBot, "SETTINGS", "Wi-Fi", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        Boolean wifiActive = _rt.WifiOn || _wifiSnap.IsConnected || _wifiSnap.IsConnecting;
        List<LumuiComponent> netItems = [];
        netItems.Add(new LumuiComponent
        {
            Id = "wifi_toggle",
            Kind = "toggle",
            Label = "Wi-Fi",
            Description = _wifiSnap.IsConnected
                ? $"Connected · {_wifiSnap.IpAddress}"
                : (_wifiSnap.IsConnecting
                    ? _wifiSnap.StateLabel
                    : (_wifiSnap.IsScanning ? "Scanning nearby networks..." : (wifiActive ? "On" : "Off"))),
            BoolValue = wifiActive,
            ActionId = "toggle_wifi"
        });

        if (_wifiSnap.IsConnected)
        {
            String sub = String.IsNullOrEmpty(_wifiSnap.PingStatus)
                ? $"IP {_wifiSnap.IpAddress}"
                : $"IP {_wifiSnap.IpAddress}  ·  {_wifiSnap.PingStatus}";
            netItems.Add(new LumuiComponent
            {
                Id = "wifi_connected_card",
                Kind = "alert",
                Title = _wifiSnap.ConnectedSsid,
                Description = sub,
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Check),
                Tone = "accent"
            });
        }
        else if (_wifiSnap.IsConnecting || _wifiSnap.IsScanning)
        {
            netItems.Add(new LumuiComponent
            {
                Id = "wifi_busy",
                Kind = "alert",
                Title = _wifiSnap.StateLabel,
                Description = _wifiSnap.DetailMessage,
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Wifi),
                Tone = "accent"
            });
        }
        else if (!String.IsNullOrEmpty(_wifiSnap.DetailMessage) &&
                 !_wifiSnap.DetailMessage.Contains("Tap ON", StringComparison.OrdinalIgnoreCase) &&
                 !_wifiSnap.DetailMessage.Contains("Ready", StringComparison.OrdinalIgnoreCase) &&
                 !_wifiSnap.DetailMessage.Contains("disabled", StringComparison.OrdinalIgnoreCase))
        {
            netItems.Add(new LumuiComponent
            {
                Id = "wifi_err",
                Kind = "alert",
                Title = _wifiSnap.StateLabel,
                Description = _wifiSnap.DetailMessage,
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Warning),
                Tone = "warning"
            });
        }

        List<LumuiComponent> scanItems = [];
        if (wifiActive)
        {
            for (Int32 i = 0; i < _wifiSnap.Networks.Count; i++)
            {
                WifiAccessPoint ap = _wifiSnap.Networks[i];
                Boolean isCurrent = _wifiSnap.IsConnected && ap.Ssid.Equals(_wifiSnap.ConnectedSsid, StringComparison.Ordinal);
                String secTxt = ap.Secured ? "Secured" : "Open";
                String desc = isCurrent
                    ? "Connected"
                    : (String.IsNullOrEmpty(ap.BandLabel) ? secTxt : $"{secTxt} · {ap.BandLabel}");
                scanItems.Add(new LumuiComponent
                {
                    Id = $"ssid_{i}",
                    Kind = "detailOption",
                    Label = ap.Ssid,
                    Description = desc,
                    StringValue = ap.SignalLabel,
                    Icon = GlyphHex(isCurrent ? LumuiDesignTokens.Glyphs.Check : (ap.Secured ? LumuiDesignTokens.Glyphs.Lock : LumuiDesignTokens.Glyphs.Wifi)),
                    ActionId = $"wifi_pick:{i}"
                });
            }
        }

        List<LumuiRegion> regions = [new LumuiRegion { Id = "wifi_ctrl", Kind = "section", Items = netItems }];
        if (wifiActive && scanItems.Count > 0)
        {
            regions.Add(new LumuiRegion { Id = "wifi_list", Kind = "list", Label = "Nearby networks", Items = scanItems });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.wifi",
            Title = "Wi-Fi",
            Pages =
            [
                new LumuiPage
                {
                    Id = "wifi",
                    Title = "Wi-Fi",
                    Regions = regions
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, listBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;

        if (wifiActive && _wifiSnap.Networks.Count == 0 && !_wifiSnap.IsScanning)
        {
            Int32 emptyTop = startY + _lumui.LastContentHeight;
            LumuiChrome.DrawEmptyState(fb, hits, th, Math.Max(barH, emptyTop), listBot, LumuiDesignTokens.Glyphs.Wifi, _wifiSnap.InterfacePresent ? "No networks found" : "Wi-Fi hardware unavailable");
        }

        if (_wifiSnap.IsConnected || _wifiSnap.IsConnecting)
        {
            ReadOnlySpan<LumuiAppBarItem> bar =
            [
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, _wifiSnap.IsScanning ? "Scanning" : "Scan", LiteAction.WifiScan, IsDisabled: !wifiActive || _wifiSnap.IsScanning),
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Close, "Disconnect", LiteAction.WifiDisconnect),
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Trash, "Forget", LiteAction.WifiForget, IsDanger: true)
            ];
            LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
        }
        else
        {
            ReadOnlySpan<LumuiAppBarItem> bar =
            [
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, _wifiSnap.IsScanning ? "Scanning" : "Scan", LiteAction.WifiScan, IsDisabled: !wifiActive || _wifiSnap.IsScanning)
            ];
            LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
        }
    }

    private void RenderWifiConnect(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 y = LumuiChrome.DrawPageHeader(fb, hits, th, barH, "WI-FI", _wifiSelectedSsid, LiteAction.WifiBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        Int32 kbH = _wifiKeyboardOpen ? LiteUiPrimitives.KeyboardHeight(fb, showSuggestions: false) : 0;
        Int32 kbTop = fb.Height - navH - kbH;

        fb.DrawText(pad, y + fb.Sc(14), LumuiLocale.T(_wifiSelectedSecured ? "Security · Protected" : "Network security").ToUpperInvariant(), fb.Sc(10), 1, th.InkAccent, fw);
        y += fb.Sc(26);

        fb.DrawText(pad, y + fb.Sc(14), LumuiLocale.T(_wifiSelectedSecured ? "Password" : "Password (leave blank if open)"), fb.Sc(13), 1, th.Ink, fw);
        y += fb.Sc(22);

        Int32 boxH = fb.Sc(46);
        Int32 eyeW = fb.Sc(44);
        fb.FillRect(pad, y, fw, boxH, th.Surface);
        fb.FillRect(pad, y + boxH - fb.Sc(2), fw, fb.Sc(2), _wifiKeyboardOpen ? th.Accent : th.Hairline);

        String shown = String.IsNullOrEmpty(_wifiPassword)
            ? (_wifiKeyboardOpen ? "|" : LumuiLocale.T("Tap to enter password"))
            : (_wifiShowPassword
                ? (_wifiKeyboardOpen ? _wifiPassword + "|" : _wifiPassword)
                : (_wifiKeyboardOpen ? new String('•', _wifiPassword.Length) + "|" : new String('•', _wifiPassword.Length)));
        fb.DrawText(pad + fb.Sc(12), y + fb.Sc(29), shown, fb.Sc(15), 0, String.IsNullOrEmpty(_wifiPassword) && !_wifiKeyboardOpen ? th.Ink2 : th.Ink, fw - eyeW - fb.Sc(18));
        LiteUiPrimitives.AddHit(fb, hits, pad, y, fw - eyeW, boxH, LiteAction.WifiFocusPassword);
        LiteUiPrimitives.DrawIconButton(fb, hits, pad + fw - eyeW, y + fb.Sc(4), eyeW, boxH - fb.Sc(8), 0, 0, th.Ink2, _wifiShowPassword ? LumuiDesignTokens.Glyphs.EyeSlash : LumuiDesignTokens.Glyphs.Eye, fb.Sc(14), 3, LiteAction.WifiToggleShowPass);
        y += boxH + fb.Sc(16);

        Int32 btnH = fb.Sc(LumuiDesignTokens.Spacing.ButtonHeightDp);
        Int32 gap = fb.Sc(10);
        Int32 halfW = (fw - gap) / 2;
        LumuiChrome.DrawIconLabelButton(fb, hits, pad, y, halfW, btnH, th.Surface, th.Hairline, th.Ink, LumuiDesignTokens.Glyphs.Close, 3, "Cancel", LiteAction.WifiBack);
        LumuiChrome.DrawIconLabelButton(fb, hits, pad + halfW + gap, y, fw - halfW - gap, btnH, th.Accent, 0, FramebufferCanvas.Hex(0xFFFFFF), LumuiDesignTokens.Glyphs.Wifi, 3, "Connect", LiteAction.WifiConnectSubmit);

        if (_wifiKeyboardOpen)
        {
            LiteUiPrimitives.DrawWp75Keyboard(fb, hits, th, kbTop, _rt.KeyboardLayer, LiteUiPrimitives.LangNames[_rt.LangIdx], suggestions: null, kbState: _rt.KbInteraction);
        }
    }

    // =========================================================================
    // 2. SOUND (Volume + Audio Output Choice + Chime Preview!)
    // =========================================================================
    private void RenderSound(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 clipBot = fb.Height - navH - appBarH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Sound", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        String outLabel = LumosAlsaAudioEngine.GetActiveOutputShortLabel();
        LiteUiPrimitives.DrawSlider(fb, th, pad, y, fw, LumuiDesignTokens.Glyphs.VolumeHigh, $"Volume · {outLabel}", _rt.VolumePercent, 0, out Int32 vh);
        Int32 vTop = Math.Max(barH, y);
        Int32 vBot = Math.Min(clipBot, y + vh);
        if (vBot > vTop) _rt.SetVolumeSliderBounds(pad + fb.Sc(12), vTop, fw - fb.Sc(24), vBot - vTop);
        else _rt.SetVolumeSliderBounds(0, 0, 0, 0);
        y += vh + fb.Sc(16);

        String outMode = LumosAlsaAudioEngine.GetActiveOutputKey();
        BluetoothLiveSnapshot btSnap = LumosBluetoothManager.ReadSnapshot();
        List<LumuiOptionItem> outputOptions =
        [
            new LumuiOptionItem
            {
                Id = LumosAudioOutputStore.OutputSpeaker,
                Label = "Speaker",
                Description = "Built-in speaker",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.VolumeHigh)
            },
            new LumuiOptionItem
            {
                Id = LumosAudioOutputStore.OutputHeadphones,
                Label = "Headphones",
                Description = _rt.WiredHeadsetConnected ? "Connected" : "Wired 3.5 mm",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Headphones)
            },
            new LumuiOptionItem
            {
                Id = LumosAudioOutputStore.OutputUsb,
                Label = "USB",
                Description = LumosCompanionAudioBridge.IsCompanionConnected ? "LUMOS Companion connected" : "LUMOS Companion",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Usb)
            }
        ];

        if (!String.IsNullOrWhiteSpace(btSnap.ConnectedAudioAddress))
        {
            outputOptions.Add(new LumuiOptionItem
            {
                Id = LumosAudioOutputStore.FormatBluetoothKey(btSnap.ConnectedAudioAddress),
                Label = String.IsNullOrWhiteSpace(btSnap.ConnectedAudioName) ? btSnap.ConnectedAudioAddress : btSnap.ConnectedAudioName,
                Description = "Bluetooth audio",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Bluetooth)
            });
        }

        List<LumuiOptionItem> chimeOptions = new(Chimes.Length);
        for (Int32 i = 0; i < Chimes.Length; i++)
        {
            chimeOptions.Add(new LumuiOptionItem
            {
                Id = i.ToString(CultureInfo.InvariantCulture),
                Label = Chimes[i].Title,
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Music)
            });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.sound",
            Title = "Sound",
            Pages =
            [
                new LumuiPage
                {
                    Id = "sound",
                    Title = "Sound",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "output",
                            Kind = "section",
                            Label = "Output device",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "audio_out_choice",
                                    Kind = "choice",
                                    StringValue = outMode,
                                    ActionId = "select_audio_out",
                                    Options = outputOptions
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "tones",
                            Kind = "section",
                            Label = "Notification tone",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "chime_choice",
                                    Kind = "choice",
                                    StringValue = Math.Clamp(_selectedChimeIdx, 0, Chimes.Length - 1).ToString(CultureInfo.InvariantCulture),
                                    ActionId = "set_chime",
                                    Options = chimeOptions
                                }
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;

        Boolean playing = _chimeAudio.IsPlaying;
        ReadOnlySpan<LumuiAppBarItem> bar =
        [
            new LumuiAppBarItem(playing ? LumuiDesignTokens.Glyphs.Stop : LumuiDesignTokens.Glyphs.Play, playing ? "Stop" : "Preview", LiteAction.SoundPlayChime, IsAccent: !playing)
        ];
        LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
    }

    // =========================================================================
    // 3. DISPLAY (Brightness + Key Glow + Motion + Screen Timeout)
    // =========================================================================
    private void RenderDisplay(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Display", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        LiteUiPrimitives.DrawSlider(fb, th, pad, y, fw, LumuiDesignTokens.Glyphs.Sun, _rt.BrightnessPreset == BrightnessPresetMode.Automatic ? "Brightness (Auto)" : "Brightness", _rt.BrightnessPercent, 5, out Int32 sh);
        Int32 sTop = Math.Max(barH, y);
        Int32 sBot = Math.Min(clipBot, y + sh);
        if (sBot > sTop) _rt.SetBrightnessSliderBounds(pad + fb.Sc(12), sTop, fw - fb.Sc(24), sBot - sTop);
        else _rt.SetBrightnessSliderBounds(0, 0, 0, 0);
        y += sh + fb.Sc(12);

        String curBMode = _rt.BrightnessPreset switch
        {
            BrightnessPresetMode.Low => "low",
            BrightnessPresetMode.Medium => "medium",
            BrightnessPresetMode.High => "high",
            BrightnessPresetMode.VeryHigh => "very_high",
            BrightnessPresetMode.Automatic => "auto",
            _ => String.Empty
        };

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.display",
            Title = "Display",
            Pages =
            [
                new LumuiPage
                {
                    Id = "display",
                    Title = "Display",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "brightness_level",
                            Kind = "section",
                            Label = "Brightness level",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "brightness_preset",
                                    Kind = "choice",
                                    StringValue = curBMode,
                                    ActionId = "set_brightness_preset",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "low", Label = "Low" },
                                        new LumuiOptionItem { Id = "medium", Label = "Medium" },
                                        new LumuiOptionItem { Id = "high", Label = "High" },
                                        new LumuiOptionItem { Id = "very_high", Label = "Very high" },
                                        new LumuiOptionItem { Id = "auto", Label = "Automatic" }
                                    ]
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "rotation",
                            Kind = "section",
                            Label = "Rotation",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "auto_rotate",
                                    Kind = "toggle",
                                    Label = "Auto-rotate screen",
                                    Description = "Switch portrait & landscape automatically",
                                    BoolValue = _rt.AutoRotateEnabled,
                                    ActionId = "toggle_auto_rotate"
                                },
                                new LumuiComponent
                                {
                                    Id = "orientation_mode",
                                    Kind = "choice",
                                    StringValue = _rt.Fb.Orientation switch
                                    {
                                        DisplayOrientation.LandscapeLeft90 => "landscape_left",
                                        DisplayOrientation.LandscapeRight270 => "landscape_right",
                                        _ => "portrait"
                                    },
                                    ActionId = "set_orientation",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "portrait", Label = "Portrait" },
                                        new LumuiOptionItem { Id = "landscape_left", Label = "Landscape (left)" },
                                        new LumuiOptionItem { Id = "landscape_right", Label = "Landscape (right)" }
                                    ]
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "lights",
                            Kind = "section",
                            Label = "Screen & keys",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "cap_glow",
                                    Kind = "toggle",
                                    Label = "Key backlight",
                                    Description = "Illuminate Back, Home, and Search",
                                    BoolValue = _rt.CapacitiveGlowEnabled,
                                    ActionId = "toggle_cap_glow"
                                },
                                new LumuiComponent
                                {
                                    Id = "reduced_motion",
                                    Kind = "toggle",
                                    Label = "Reduced motion",
                                    Description = "Simpler screen transitions",
                                    BoolValue = _rt.ReducedMotion,
                                    ActionId = "toggle_motion"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "timeout",
                            Kind = "section",
                            Label = "Screen timeout",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "sleep_timeout",
                                    Kind = "choice",
                                    StringValue = SleepTimeouts[_sleepTimeoutIdx].Id,
                                    ActionId = "set_timeout",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "30", Label = "30 seconds" },
                                        new LumuiOptionItem { Id = "60", Label = "1 minute" },
                                        new LumuiOptionItem { Id = "120", Label = "2 minutes" },
                                        new LumuiOptionItem { Id = "0", Label = "Never" }
                                    ]
                                }
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // 4. PERSONALIZATION (Appearance + Text Size + Dynamic Active Presentation Options)
    // =========================================================================
    private static List<LumosComponentVariant> BuildInstalledAppChoices()
    {
        HashSet<String> hidden = LumosUninstalledAppsStore.LoadHiddenSet();
        Dictionary<String, String> apps = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<LumosAppManifest> reg = LumosAppRegistry.AllManifests;
        for (Int32 i = 0; i < reg.Count; i++)
        {
            if (!hidden.Contains(reg[i].Id))
            {
                apps[reg[i].Id] = reg[i].DisplayName;
            }
        }

        apps["settings"] = "Settings";

        try
        {
            if (Directory.Exists(LumosPackageInstaller.AppsDir))
            {
                foreach (String dir in Directory.GetDirectories(LumosPackageInstaller.AppsDir))
                {
                    String id = Path.GetFileName(dir).Trim().ToLowerInvariant();
                    if (String.IsNullOrEmpty(id) || hidden.Contains(id) || apps.ContainsKey(id)) continue;
                    String manPath = Path.Combine(dir, "manifest.json");
                    String name = id;
                    if (File.Exists(manPath))
                    {
                        LumosPackageManifest? man = LumosPackageInstaller.ParseManifestJson(File.ReadAllText(manPath, Encoding.UTF8));
                        if (man is not null && !String.IsNullOrWhiteSpace(man.Name)) name = man.Name;
                    }
                    apps[id] = name;
                }
            }
        }
        catch { }

        List<LumosComponentVariant> list = [];
        foreach (KeyValuePair<String, String> kv in apps.OrderBy(static k => k.Value, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new LumosComponentVariant(kv.Key, kv.Value, String.Empty));
        }

        return list;
    }

    private void RenderPersonalization(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipTop = barH;
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 viewH = Math.Max(1, clipBot - clipTop);

        fb.SetClip(0, clipTop, fb.Width, clipBot);
        Int32 startY = clipTop - _scrollPx;
        Int32 y = LumuiChrome.DrawPageHeader(fb, hits, th, startY, "SETTINGS", "Personalization", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft, clipTopMinY: clipTop);

        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;

        // 1. Core presentation-agnostic Appearance (Light / Dark)
        if (y + fb.Sc(58) >= clipTop && y <= clipBot)
        {
            if (aura)
            {
                fb.FillRoundedRect(pad, y + fb.Sc(3), fb.Sc(3), fb.Sc(11), 1, th.Accent);
                fb.DrawText(pad + fb.Sc(9), y + fb.Sc(12), LumuiLocale.T("APPEARANCE"), fb.Sc(10), 1, th.InkAccent, fw - fb.Sc(10));
                Int32 segY = y + fb.Sc(22);
                Int32 segH = fb.Sc(36);
                Int32 halfW = fw / 2;
                UInt32 topC = th.IsDark ? FramebufferCanvas.Hex(0x2D3542) : FramebufferCanvas.Hex(0xE8EEF5);
                UInt32 botC = th.IsDark ? FramebufferCanvas.Hex(0x191E26) : FramebufferCanvas.Hex(0xCDD7E3);
                fb.FillGlossyRoundedRect(pad, segY, fw, segH, fb.Sc(7), topC, botC, glossySheen: false);
                fb.StrokeRoundedRect(pad, segY, fw, segH, fb.Sc(7), 1, th.Hairline);
                fb.FillRect(pad + halfW, segY + fb.Sc(6), 1, segH - fb.Sc(12), th.Hairline);

                String lightLbl = LumuiLocale.T("Light");
                String darkLbl = LumuiLocale.T("Dark");
                Int32 lw = fb.MeasureText(lightLbl, fb.Sc(13.5f), !th.IsDark ? 1 : 0);
                Int32 dw = fb.MeasureText(darkLbl, fb.Sc(13.5f), th.IsDark ? 1 : 0);
                fb.DrawText(pad + ((halfW - lw) / 2), segY + fb.Sc(22), lightLbl, fb.Sc(13.5f), !th.IsDark ? 1 : 0, !th.IsDark ? th.Ink : th.Ink2, halfW - fb.Sc(10));
                if (!th.IsDark) fb.FillRect(pad + fb.Sc(8), segY + segH - fb.Sc(4), halfW - fb.Sc(16), fb.Sc(3), th.Accent);
                AddClippedHit(fb, hits, pad, segY, halfW, segH, clipTop, clipBot, LiteAction.SetDarkMode, 0);

                fb.DrawText(pad + halfW + ((fw - halfW - dw) / 2), segY + fb.Sc(22), darkLbl, fb.Sc(13.5f), th.IsDark ? 1 : 0, th.IsDark ? th.Ink : th.Ink2, fw - halfW - fb.Sc(10));
                if (th.IsDark) fb.FillRect(pad + halfW + fb.Sc(8), segY + segH - fb.Sc(4), fw - halfW - fb.Sc(16), fb.Sc(3), th.Accent);
                AddClippedHit(fb, hits, pad + halfW, segY, fw - halfW, segH, clipTop, clipBot, LiteAction.SetDarkMode, 1);
            }
            else
            {
                fb.DrawText(pad, y + fb.Sc(12), LumuiLocale.T("APPEARANCE"), fb.Sc(10), 1, th.InkAccent, fw);
                Int32 rowY = y + fb.Sc(22);

                Int32 lightStyle = !th.IsDark ? 1 : 0;
                Int32 darkStyle = th.IsDark ? 1 : 0;
                String lightLbl = LumuiLocale.T("Light");
                String darkLbl = LumuiLocale.T("Dark");
                Int32 lightW = fb.MeasureText(lightLbl, fb.Sc(20), lightStyle);
                Int32 darkW = fb.MeasureText(darkLbl, fb.Sc(20), darkStyle);
                fb.DrawText(pad, rowY + fb.Sc(22), lightLbl, fb.Sc(20), lightStyle, !th.IsDark ? th.Ink : th.Ink2, lightW + fb.Sc(16));
                if (!th.IsDark) fb.FillRect(pad, rowY + fb.Sc(28), lightW, fb.Sc(2.5f), th.Accent);
                AddClippedHit(fb, hits, pad, rowY, lightW + fb.Sc(16), fb.Sc(34), clipTop, clipBot, LiteAction.SetDarkMode, 0);

                Int32 darkX = pad + lightW + fb.Sc(28);
                fb.DrawText(darkX, rowY + fb.Sc(22), darkLbl, fb.Sc(20), darkStyle, th.IsDark ? th.Ink : th.Ink2, darkW + fb.Sc(16));
                if (th.IsDark) fb.FillRect(darkX, rowY + fb.Sc(28), darkW, fb.Sc(2.5f), th.Accent);
                AddClippedHit(fb, hits, darkX, rowY, darkW + fb.Sc(16), fb.Sc(34), clipTop, clipBot, LiteAction.SetDarkMode, 1);
            }
        }

        y += fb.Sc(70);

        // 2. Core presentation-agnostic Text Size
        if (y + fb.Sc(58) >= clipTop && y <= clipBot)
        {
            String[] sizes = ["Standard", "Large", "Extra large"];
            if (aura)
            {
                fb.FillRoundedRect(pad, y + fb.Sc(3), fb.Sc(3), fb.Sc(11), 1, th.Accent);
                fb.DrawText(pad + fb.Sc(9), y + fb.Sc(12), LumuiLocale.T("TEXT SIZE"), fb.Sc(10), 1, th.InkAccent, fw - fb.Sc(10));
                Int32 segY = y + fb.Sc(22);
                Int32 segH = fb.Sc(36);
                UInt32 topC = th.IsDark ? FramebufferCanvas.Hex(0x2D3542) : FramebufferCanvas.Hex(0xE8EEF5);
                UInt32 botC = th.IsDark ? FramebufferCanvas.Hex(0x191E26) : FramebufferCanvas.Hex(0xCDD7E3);
                fb.FillGlossyRoundedRect(pad, segY, fw, segH, fb.Sc(7), topC, botC, glossySheen: false);
                fb.StrokeRoundedRect(pad, segY, fw, segH, fb.Sc(7), 1, th.Hairline);
                Int32 segW = fw / 3;
                for (Int32 i = 0; i < sizes.Length; i++)
                {
                    Boolean active = _rt.TextSizeIdx == i;
                    Int32 sx = pad + (i * segW);
                    Int32 sw = i == 2 ? (pad + fw - sx) : segW;
                    if (i > 0) fb.FillRect(sx, segY + fb.Sc(6), 1, segH - fb.Sc(12), th.Hairline);
                    String szLbl = LumuiLocale.T(sizes[i]);
                    Int32 tw = Math.Min(sw - fb.Sc(8), fb.MeasureText(szLbl, fb.Sc(12.5f), active ? 1 : 0));
                    fb.DrawText(sx + ((sw - tw) / 2), segY + fb.Sc(22), szLbl, fb.Sc(12.5f), active ? 1 : 0, active ? th.Ink : th.Ink2, sw - fb.Sc(6));
                    if (active) fb.FillRect(sx + fb.Sc(6), segY + segH - fb.Sc(4), sw - fb.Sc(12), fb.Sc(3), th.Accent);
                    AddClippedHit(fb, hits, sx, segY, sw, segH, clipTop, clipBot, LiteAction.SetTextSize, i);
                }
            }
            else
            {
                fb.DrawText(pad, y + fb.Sc(12), LumuiLocale.T("TEXT SIZE"), fb.Sc(10), 1, th.InkAccent, fw);
                Int32 ty = y + fb.Sc(22);
                Int32 tx = pad;
                for (Int32 i = 0; i < sizes.Length; i++)
                {
                    Boolean active = _rt.TextSizeIdx == i;
                    Int32 st = active ? 1 : 0;
                    String szLbl = LumuiLocale.T(sizes[i]);
                    Int32 w = fb.MeasureText(szLbl, fb.Sc(15), st);
                    fb.DrawText(tx, ty + fb.Sc(18), szLbl, fb.Sc(15), st, active ? th.Ink : th.Ink2, w + fb.Sc(10));
                    if (active) fb.FillRect(tx, ty + fb.Sc(24), w, fb.Sc(2.5f), th.Accent);
                    AddClippedHit(fb, hits, tx, ty, w + fb.Sc(12), fb.Sc(30), clipTop, clipBot, LiteAction.SetTextSize, i);
                    tx += w + fb.Sc(22);
                }
            }
        }

        y += fb.Sc(70);

        // 3. Dynamic settings contributed by the active LUMUI presentation pack (Mosaic or Aura)
        LumosPresentationPack pack = LumosPresentationRegistry.Current.Pack;
        IReadOnlyList<LumosPresentationSetting>? dynamicSettings = pack.PersonalizationSettings;
        if (dynamicSettings is { Count: > 0 })
        {
            String lastSection = String.Empty;
            for (Int32 s = 0; s < dynamicSettings.Count; s++)
            {
                LumosPresentationSetting setting = dynamicSettings[s];
                String rawSecTitle = String.IsNullOrWhiteSpace(setting.SectionTitle) ? pack.Name : setting.SectionTitle;
                String secTitle = LumuiLocale.T(rawSecTitle).ToUpperInvariant();

                if (setting.Kind == LumosPresentationSettingKind.AccentSwatches)
                {
                    if (!pack.SupportsAccentColors || LiteUiPrimitives.Accents.Length == 0) continue;

                    String activeAccentName = LiteUiPrimitives.AccentNames.Length > 0
                        ? LiteUiPrimitives.AccentNames[Math.Clamp(_rt.AccentIdx, 0, LiteUiPrimitives.AccentNames.Length - 1)]
                        : String.Empty;
                    if (y + fb.Sc(20) >= clipTop && y <= clipBot)
                    {
                        if (aura)
                        {
                            fb.FillRoundedRect(pad, y + fb.Sc(3), fb.Sc(3), fb.Sc(11), 1, th.Accent);
                            fb.DrawText(pad + fb.Sc(9), y + fb.Sc(12), $"{secTitle}  ·  {activeAccentName.ToUpperInvariant()}", fb.Sc(10), 1, th.InkAccent, fw - fb.Sc(10));
                        }
                        else
                        {
                            fb.DrawText(pad, y + fb.Sc(12), $"{secTitle}  ·  {activeAccentName.ToUpperInvariant()}", fb.Sc(10), 1, th.InkAccent, fw);
                        }
                    }

                    lastSection = secTitle;
                    y += fb.Sc(22);

                    Int32 gap = fb.Sc(9);
                    Int32 swW = (fw - (gap * 2)) / 3;
                    Int32 swH = fb.Sc(40);
                    Int32 rowStep = swH + fb.Sc(22);
                    Int32 accentRows = (LiteUiPrimitives.Accents.Length + 2) / 3;
                    for (Int32 i = 0; i < LiteUiPrimitives.Accents.Length; i++)
                    {
                        Int32 col = i % 3;
                        Int32 row = i / 3;
                        Int32 sx = pad + (col * (swW + gap));
                        Int32 sy = y + (row * rowStep);
                        if (sy + rowStep >= clipTop && sy <= clipBot)
                        {
                            UInt32 colVal = FramebufferCanvas.Hex(LiteUiPrimitives.Accents[i]);
                            Boolean sel = i == _rt.AccentIdx;
                            if (aura)
                            {
                                Int32 rad = fb.Sc(7);
                                fb.FillGlossyRoundedRect(sx, sy, swW, swH, rad, LiteUiPrimitives.LightenColor(colVal, 0.14f), LiteUiPrimitives.DarkenColor(colVal, 0.80f), glossySheen: true);
                                fb.StrokeRoundedRect(sx, sy, swW, swH, rad, sel ? fb.Sc(2.2f) : 1, sel ? th.Ink : th.Hairline);
                                if (sel)
                                {
                                    fb.DrawGlyphCentered(sx + swW - fb.Sc(13), sy + swH - fb.Sc(11), LumuiDesignTokens.Glyphs.Check, fb.Sc(12), 4, LiteUiPrimitives.ContrastInkFor(colVal));
                                }
                            }
                            else
                            {
                                fb.FillRect(sx, sy, swW, swH, colVal);
                                if (sel)
                                {
                                    fb.StrokeRect(sx, sy, swW, swH, fb.Sc(2.2f), th.Ink);
                                    fb.DrawGlyphCentered(sx + swW - fb.Sc(13), sy + swH - fb.Sc(11), LumuiDesignTokens.Glyphs.Check, fb.Sc(12), 4, FramebufferCanvas.Hex(0xFFFFFF));
                                }
                            }

                            fb.DrawText(sx, sy + swH + fb.Sc(13), LiteUiPrimitives.AccentNames[i], fb.Sc(11), sel ? 1 : 0, sel ? th.Ink : th.Ink2, swW);
                            AddClippedHit(fb, hits, sx, sy, swW, swH + fb.Sc(18), clipTop, clipBot, LiteAction.SetAccent, i);
                        }
                    }

                    y += (accentRows * rowStep) + fb.Sc(14);
                    continue;
                }

                if (!secTitle.Equals(lastSection, StringComparison.Ordinal))
                {
                    if (y + fb.Sc(20) >= clipTop && y <= clipBot)
                    {
                        if (aura)
                        {
                            fb.FillRoundedRect(pad, y + fb.Sc(3), fb.Sc(3), fb.Sc(11), 1, th.Accent);
                            fb.DrawText(pad + fb.Sc(9), y + fb.Sc(12), secTitle, fb.Sc(10), 1, th.InkAccent, fw - fb.Sc(10));
                        }
                        else
                        {
                            fb.DrawText(pad, y + fb.Sc(12), secTitle, fb.Sc(10), 1, th.InkAccent, fw);
                        }
                    }

                    lastSection = secTitle;
                    y += fb.Sc(22);
                }

                if (setting.Kind == LumosPresentationSettingKind.Toggle)
                {
                    Int32 rowH = fb.Sc(58);
                    Boolean isMosaicGutter = setting.Id.Equals("mosaic.start_gutter", StringComparison.OrdinalIgnoreCase);
                    Boolean val = isMosaicGutter
                        ? _rt.Wp7StartGutter
                        : String.Equals(LumosPresentationRegistry.GetPackSetting(setting.Id, setting.DefaultValue), "true", StringComparison.OrdinalIgnoreCase);
                    String desc = isMosaicGutter
                        ? (val ? "Reserved right gutter for app list button" : "Full-width tiles with floating arrow")
                        : setting.Description;

                    if (y + rowH >= clipTop && y <= clipBot)
                    {
                        Int32 before = hits.Count;
                        LiteUiPrimitives.DrawToggleRow(
                            fb, hits, th, pad, y, fw, rowH,
                            setting.Label,
                            desc,
                            val,
                            isMosaicGutter ? LiteAction.ToggleWp7StartGutter : LiteAction.SettingsNavigate,
                            0,
                            isMosaicGutter ? null : $"pres_toggle:{setting.Id}");
                        LumuiChrome.ClampRecentHits(hits, before, clipTop, clipBot);
                    }

                    y += rowH + fb.Sc(10);
                }
                else if ((setting.Kind == LumosPresentationSettingKind.Choice && setting.Choices is { Count: > 0 }) ||
                         setting.Kind == LumosPresentationSettingKind.AppPicker)
                {
                    IReadOnlyList<LumosComponentVariant> effectiveChoices = setting.Kind == LumosPresentationSettingKind.AppPicker
                        ? BuildInstalledAppChoices()
                        : setting.Choices!;
                    if (effectiveChoices.Count == 0) continue;

                    // Compact expandable LUMUI Combobox (handles short or full installed-app lists cleanly)
                    String curChoice = LumosPresentationRegistry.GetPackSetting(setting.Id, setting.DefaultValue);
                    LumosComponentVariant selected = effectiveChoices[0];
                    for (Int32 c = 0; c < effectiveChoices.Count; c++)
                    {
                        if (effectiveChoices[c].Id.Equals(curChoice, StringComparison.OrdinalIgnoreCase))
                        {
                            selected = effectiveChoices[c];
                            break;
                        }
                    }

                    Boolean isOpen = String.Equals(_openPersChoiceId, setting.Id, StringComparison.OrdinalIgnoreCase);
                    Boolean isAppPicker = setting.Kind == LumosPresentationSettingKind.AppPicker || setting.Id.StartsWith("aura.dock_", StringComparison.OrdinalIgnoreCase);
                    Int32 hdrH = fb.Sc(56);
                    if (y + hdrH >= clipTop && y <= clipBot)
                    {
                        if (aura)
                        {
                            Int32 rad = fb.Sc(8);
                            UInt32 baseC = isOpen ? th.Surface2 : th.Surface;
                            fb.FillGlossyRoundedRect(pad, y, fw, hdrH, rad, LiteUiPrimitives.LightenColor(baseC, 0.05f), LiteUiPrimitives.DarkenColor(baseC, 0.92f), glossySheen: false);
                            fb.StrokeRoundedRect(pad, y, fw, hdrH, rad, Math.Max(1, fb.Sc(isOpen ? 1.5f : 1.0f)), isOpen ? th.Accent : th.Hairline);
                        }
                        else
                        {
                            fb.FillRect(pad, y, fw, hdrH, isOpen ? th.Surface2 : th.Surface);
                            fb.StrokeRect(pad, y, fw, hdrH, fb.Sc(isOpen ? 1.5f : 1.0f), isOpen ? th.Accent : th.Hairline);
                        }

                        Int32 leadGlyph = isAppPicker
                            ? LiteUiPrimitives.IconForApp(selected.Id)
                            : LumuiDesignTokens.Glyphs.Sliders;
                        fb.DrawGlyphCentered(pad + fb.Sc(22), y + (hdrH / 2), leadGlyph, fb.Sc(15), 3, th.InkAccent);
                        fb.DrawText(pad + fb.Sc(44), y + fb.Sc(23), LumuiLocale.T(setting.Label), fb.TSc(14), 1, th.Ink, fw - fb.Sc(86));
                        fb.DrawText(pad + fb.Sc(44), y + fb.Sc(42), LumuiLocale.T(selected.Name), fb.Sc(12), 1, th.InkAccent, fw - fb.Sc(86));

                        if (aura)
                        {
                            Int32 chSz = fb.Sc(24);
                            Int32 chX = pad + fw - fb.Sc(12) - chSz;
                            Int32 chY = y + ((hdrH - chSz) / 2);
                            fb.FillRoundedRect(chX, chY, chSz, chSz, fb.Sc(5), isOpen ? th.Accent : th.Surface2);
                            fb.DrawGlyphCentered(chX + (chSz / 2), chY + (chSz / 2), isOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown, fb.Sc(11), 3, isOpen ? LiteUiPrimitives.ContrastInkFor(th.Accent) : th.Ink2);
                        }
                        else
                        {
                            fb.DrawGlyphCentered(pad + fw - fb.Sc(20), y + (hdrH / 2), isOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown, fb.Sc(12), 3, isOpen ? th.InkAccent : th.Ink2);
                        }

                        AddClippedHit(fb, hits, pad, y, fw, hdrH, clipTop, clipBot, LiteAction.SettingsNavigate, 0, $"pres_combo:{setting.Id}");
                    }

                    y += hdrH;

                    if (isOpen)
                    {
                        for (Int32 c = 0; c < effectiveChoices.Count; c++)
                        {
                            LumosComponentVariant ch = effectiveChoices[c];
                            Boolean active = ch.Id.Equals(curChoice, StringComparison.OrdinalIgnoreCase);
                            Int32 optH = fb.Sc(42);
                            if (y + optH >= clipTop && y <= clipBot)
                            {
                                fb.FillRect(pad, y, fw, optH, active ? th.Surface2 : th.Bg);
                                fb.FillRect(pad, y, fb.Sc(3), optH, active ? th.Accent : th.Hairline);
                                fb.FillRect(pad + fw - 1, y, 1, optH, th.Accent);
                                fb.FillRect(pad + fb.Sc(12), y + optH - 1, fw - fb.Sc(24), 1, c + 1 < effectiveChoices.Count ? th.Hairline : th.Accent);

                                if (isAppPicker)
                                {
                                    fb.DrawGlyphCentered(pad + fb.Sc(24), y + (optH / 2), LiteUiPrimitives.IconForApp(ch.Id), fb.Sc(14), 3, active ? th.InkAccent : th.Ink2);
                                }

                                Int32 txOpt = pad + (isAppPicker ? fb.Sc(46) : fb.Sc(16));
                                Int32 opx = fb.TSc(13.5f);
                                fb.DrawText(txOpt, y + ((optH + ((opx * 7) / 10)) / 2), LumuiLocale.T(ch.Name), opx, active ? 1 : 0, active ? th.InkAccent : th.Ink, fw - fb.Sc(80));
                                if (active)
                                {
                                    fb.DrawGlyphCentered(pad + fw - fb.Sc(20), y + (optH / 2), LumuiDesignTokens.Glyphs.Check, fb.Sc(13), 4, th.InkAccent);
                                }

                                AddClippedHit(fb, hits, pad, y, fw, optH, clipTop, clipBot, LiteAction.SettingsNavigate, 0, $"pres_choice:{setting.Id}:{ch.Id}");
                            }

                            y += optH;
                        }
                    }

                    y += fb.Sc(10);
                }
                else if (setting.Kind == LumosPresentationSettingKind.ActionLink)
                {
                    Int32 linkH = fb.Sc(56);
                    if (y + linkH >= clipTop && y <= clipBot)
                    {
                        Int32 before = hits.Count;
                        String route = String.IsNullOrWhiteSpace(setting.TargetRoute) ? "photos" : setting.TargetRoute;
                        LumuiChrome.DrawDetailRow(fb, hits, th, pad, y, fw, linkH, LumuiDesignTokens.Glyphs.Image, null, setting.Label, setting.Description, null, LiteAction.LaunchApp, 0, route);
                        LumuiChrome.ClampRecentHits(hits, before, clipTop, clipBot);
                    }

                    y += linkH + fb.Sc(10);
                }
            }
        }

        if (LumosPresentationRegistry.Current.IsAuraPack)
        {
            Int32 rstH = fb.Sc(56);
            if (y + rstH >= clipTop && y <= clipBot)
            {
                Int32 before = hits.Count;
                LumuiChrome.DrawDetailRow(fb, hits, th, pad, y, fw, rstH, LumuiDesignTokens.Glyphs.Refresh, null, "Reset Home layout", "Restore default Aura Home shortcuts, widgets, and dock", null, LiteAction.SettingsNavigate, 0, "pres_reset_aura_home");
                LumuiChrome.ClampRecentHits(hits, before, clipTop, clipBot);
            }

            y += rstH + fb.Sc(10);
        }

        // 3B. Universal Home Wallpaper Picker (works for BOTH Mosaic parallax cutout tiles AND Aura Home!)
        List<(String Name, String Path)> wallpapers = LiteShellRuntime.EnumerateSystemAndUserWallpapers();
        String activeWall = _rt.HomeWallpaperPath;
        if (y + fb.Sc(22) >= clipTop && y <= clipBot)
        {
            String wallSub = String.IsNullOrEmpty(activeWall)
                ? (LumosPresentationRegistry.Current.IsAuraLauncher ? "Aura Prism" : "Solid tiles")
                : Path.GetFileNameWithoutExtension(activeWall);
            fb.DrawText(pad, y + fb.Sc(12), $"{LumuiLocale.T("HOME WALLPAPER")}  ·  {wallSub.ToUpperInvariant()}", fb.Sc(10), 1, th.InkAccent, fw);
        }

        y += fb.Sc(22);

        // Card grid: Default + system/user Wallpapers folder thumbnails
        Int32 wCols = fb.IsLandscape ? 4 : 3;
        Int32 wGap = fb.Sc(8);
        Int32 wCardW = Math.Max(fb.Sc(72), (fw - (wGap * (wCols - 1))) / wCols);
        Int32 wCardH = fb.Sc(86);
        Int32 totalWallCards = 1 + wallpapers.Count;
        Int32 wRows = (totalWallCards + wCols - 1) / wCols;
        for (Int32 wi = 0; wi < totalWallCards; wi++)
        {
            Int32 wc = wi % wCols;
            Int32 wr = wi / wCols;
            Int32 wx = pad + (wc * (wCardW + wGap));
            Int32 wy = y + (wr * (wCardH + wGap));
            if (wy + wCardH < clipTop || wy > clipBot) continue;

            Boolean isDef = wi == 0;
            String wLabel = isDef ? LumuiLocale.T("Default") : wallpapers[wi - 1].Name;
            String wPath = isDef ? "default" : wallpapers[wi - 1].Path;
            Boolean isSel = isDef
                ? String.IsNullOrEmpty(activeWall)
                : String.Equals(activeWall, wPath, StringComparison.OrdinalIgnoreCase);

            if (isDef)
            {
                if (LumosPresentationRegistry.Current.IsAuraLauncher)
                {
                    LiteUiPrimitives.DrawAuraPrismWallpaper(fb, wx, wy, wCardW, wCardH, isDark: th.IsDark);
                }
                else
                {
                    fb.FillRect(wx, wy, wCardW, wCardH, th.Accent);
                    fb.DrawGlyphCentered(wx + (wCardW / 2), wy + (wCardH / 2) - fb.Sc(8), LumuiDesignTokens.Glyphs.House, fb.Sc(18), 3, FramebufferCanvas.Hex(0xFFFFFF));
                }
            }
            else
            {
                RgbaImage? thumb = GetOrLoadWallpaperThumb(wPath, wCardW, wCardH);
                if (thumb is not null)
                {
                    fb.BlitOpaqueClipped(thumb, wx, wy, wCardW, wCardH);
                }
                else
                {
                    fb.FillRect(wx, wy, wCardW, wCardH, th.Surface);
                }
            }

            fb.FillVGradAlpha(wx, wy + wCardH - fb.Sc(30), wCardW, fb.Sc(30), FramebufferCanvas.Rgba(8, 10, 16, 0), FramebufferCanvas.Rgba(8, 10, 16, 215));
            fb.DrawText(wx + fb.Sc(6), wy + wCardH - fb.Sc(8), wLabel, fb.Sc(10), 1, FramebufferCanvas.Hex(0xFFFFFF), wCardW - fb.Sc(12));

            if (isSel)
            {
                fb.StrokeRect(wx, wy, wCardW, wCardH, Math.Max(2, fb.Sc(2.5f)), th.Accent);
                Int32 cr = fb.Sc(10);
                fb.FillCircle(wx + wCardW - cr - fb.Sc(5), wy + cr + fb.Sc(5), cr, th.Accent);
                fb.DrawGlyphCentered(wx + wCardW - cr - fb.Sc(5), wy + cr + fb.Sc(5), LumuiDesignTokens.Glyphs.Check, fb.Sc(10), 3, FramebufferCanvas.Hex(0xFFFFFF));
            }
            else
            {
                fb.StrokeRect(wx, wy, wCardW, wCardH, 1, th.Hairline);
            }

            AddClippedHit(fb, hits, wx, wy, wCardW, wCardH, clipTop, clipBot, LiteAction.SettingsNavigate, 0, $"wall_set:{wPath}");
        }

        y += (wRows * (wCardH + wGap)) + fb.Sc(4);

        // 4. Quick link to swap the active Presentation pack
        Int32 presRowH = fb.Sc(56);
        if (y + fb.Sc(20) + presRowH >= clipTop && y <= clipBot)
        {
            fb.DrawText(pad, y + fb.Sc(12), LumuiLocale.T("PRESENTATION"), fb.Sc(10), 1, th.InkAccent, fw);
            Int32 py = y + fb.Sc(20);
            Int32 before = hits.Count;
            LumuiChrome.DrawDetailRow(fb, hits, th, pad, py, fw, presRowH, LumuiDesignTokens.Glyphs.Palette, null, "Active presentation", $"{pack.Name}  ·  Tap to switch or customize surfaces", null, LiteAction.SettingsNavigate, 0, "presentation");
            LumuiChrome.ClampRecentHits(hits, before, clipTop, clipBot);
        }

        y += fb.Sc(20) + presRowH + fb.Sc(18);
        _lastPageContentH = Math.Max(0, y - startY);
        _lastPageViewH = viewH;
        LumuiChrome.DrawScrollbar(fb, th, clipTop, clipBot, _lastPageContentH, _scrollPx);
        fb.ResetClip();
    }

    private readonly Dictionary<String, (Int32 W, Int32 H, RgbaImage? Img)> _wallpaperThumbCache = new(StringComparer.OrdinalIgnoreCase);

    private RgbaImage? GetOrLoadWallpaperThumb(String path, Int32 w, Int32 h)
    {
        if (w <= 0 || h <= 0 || !File.Exists(path)) return null;
        if (_wallpaperThumbCache.TryGetValue(path, out (Int32 W, Int32 H, RgbaImage? Img) cached) && cached.W == w && cached.H == h)
        {
            return cached.Img;
        }

        RgbaImage? loaded = LumosWebImageDecoder.LoadImageFileScaled(path, w, h, uniformFill: true, FramebufferCanvas.Hex(0x1A202C));
        _wallpaperThumbCache[path] = (w, h, loaded);
        return loaded;
    }

    private static void AddClippedHit(FramebufferCanvas fb, List<HitBox> hits, Int32 x, Int32 y, Int32 w, Int32 h, Int32 clipTop, Int32 clipBot, LiteAction action, Int32 param = 0, String? strParam = null)
    {
        Int32 top = Math.Max(clipTop, y);
        Int32 bot = Math.Min(clipBot, y + h);
        if (bot > top)
        {
            LiteUiPrimitives.AddHit(fb, hits, x, top, w, bot - top, action, param, strParam);
        }
    }

    // =========================================================================
    // 1B. BLUETOOTH (Device Discovery, Naming, Pairing & A2DP Audio)
    // =========================================================================
    private void RenderBluetooth(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        _btSnap = LumosBluetoothManager.ReadSnapshot();
        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 listBot = fb.Height - navH - appBarH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, listBot, "SETTINGS", "Bluetooth", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        List<LumuiComponent> ctrlItems =
        [
            new LumuiComponent
            {
                Id = "bt_toggle",
                Kind = "toggle",
                Label = "Bluetooth",
                Description = _btSnap.StatusText,
                BoolValue = _btSnap.IsEnabled,
                ActionId = "toggle_bt"
            }
        ];

        if (_btSnap.HasAdapter)
        {
            ctrlItems.Add(StatItem("bt_adapter", "Device address", _btSnap.BdAddress, LumuiDesignTokens.Glyphs.Bluetooth));
        }

        if (_btSnap.IsScanning)
        {
            ctrlItems.Add(new LumuiComponent
            {
                Id = "bt_busy",
                Kind = "alert",
                Title = "Searching nearby devices",
                Description = "Looking for nearby Bluetooth devices...",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Bluetooth),
                Tone = "accent"
            });
        }
        else if (!String.IsNullOrWhiteSpace(_btSnap.ActiveError))
        {
            ctrlItems.Add(new LumuiComponent
            {
                Id = "bt_err",
                Kind = "alert",
                Title = "Connection issue",
                Description = _btSnap.ActiveError,
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Warning),
                Tone = "warning"
            });
        }

        List<LumuiComponent> pairedItems = [];
        List<LumuiComponent> nearbyItems = [];
        for (Int32 i = 0; i < _btSnap.Discovered.Count; i++)
        {
            BluetoothDiscoveredDevice dev = _btSnap.Discovered[i];
            Int32 iconGlyph = dev.IsConnected
                ? LumuiDesignTokens.Glyphs.Check
                : (dev.IsAudioSink ? LumuiDesignTokens.Glyphs.Headphones : LumuiDesignTokens.Glyphs.Bluetooth);
            String desc = dev.IsConnected
                ? "Connected · Tap to disconnect"
                : (dev.IsConnecting
                    ? "Connecting..."
                    : (dev.IsPaired
                        ? "Paired · Tap to connect"
                        : (!String.IsNullOrWhiteSpace(dev.Name) ? $"{dev.DeviceClassLabel} · Tap to connect" : "Tap to connect")));
            String rightValue = dev.IsConnected
                ? "On"
                : (dev.IsAudioSink ? "Audio" : dev.Address);
            String actId = dev.IsConnected ? $"bt_disconnect:{dev.Address}" : $"bt_connect:{dev.Address}";

            LumuiComponent item = new()
            {
                Id = $"bt_dev_{i}",
                Kind = "detailOption",
                Label = dev.DisplayName,
                Description = desc,
                StringValue = rightValue,
                Icon = GlyphHex(iconGlyph),
                ActionId = actId
            };

            if (dev.IsPaired || dev.IsConnected || dev.IsConnecting)
            {
                pairedItems.Add(item);
            }
            else
            {
                nearbyItems.Add(item);
            }
        }

        if (pairedItems.Count == 0 && nearbyItems.Count == 0)
        {
            nearbyItems.Add(new LumuiComponent
            {
                Id = "bt_empty",
                Kind = "alert",
                Title = _btSnap.IsEnabled ? "Ready to scan" : "Bluetooth is off",
                Description = _btSnap.IsEnabled
                    ? "Tap Scan below to search for speakers or headphones."
                    : "Turn on Bluetooth above to connect to nearby devices.",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Bluetooth),
                Tone = "muted"
            });
        }

        List<LumuiRegion> regions = [new LumuiRegion { Id = "bt_ctrl", Kind = "list", Label = "Radio", Items = ctrlItems }];
        if (pairedItems.Count > 0)
        {
            regions.Add(new LumuiRegion { Id = "bt_paired", Kind = "list", Label = "Paired devices", Items = pairedItems });
        }

        if (nearbyItems.Count > 0)
        {
            regions.Add(new LumuiRegion { Id = "bt_devs", Kind = "list", Label = "Nearby devices", Items = nearbyItems });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.bluetooth",
            Title = "Bluetooth",
            Pages =
            [
                new LumuiPage
                {
                    Id = "bluetooth",
                    Title = "Bluetooth",
                    Regions = regions
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, listBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;

        if (!String.IsNullOrEmpty(_btSnap.ConnectedAudioAddress))
        {
            ReadOnlySpan<LumuiAppBarItem> bar =
            [
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, _btSnap.IsScanning ? "Scanning" : "Scan", LiteAction.BluetoothScan, IsDisabled: _btSnap.IsScanning),
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Close, "Disconnect", LiteAction.BluetoothDisconnect, StrParam: _btSnap.ConnectedAudioAddress),
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Trash, "Forget", LiteAction.BluetoothForget, StrParam: _btSnap.ConnectedAudioAddress, IsDanger: true)
            ];
            LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
        }
        else
        {
            ReadOnlySpan<LumuiAppBarItem> bar =
            [
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, _btSnap.IsScanning ? "Scanning" : "Scan", LiteAction.BluetoothScan, IsDisabled: _btSnap.IsScanning)
            ];
            LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
        }
    }

    // =========================================================================
    // 5. QUICK ACTIONS CUSTOMIZER (Live Scrollable 3-Column Grid — Up to 18 Pinned!)
    // =========================================================================
    private void RenderQuickActions(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 clipTop = barH;
        Int32 clipBot = fb.Height - navH - appBarH - fb.Sc(6);

        IReadOnlyList<String> pinned = _rt.QuickActions.PinnedIds;
        Boolean canPinMore = pinned.Count < LumosQuickActionStore.MaxPinned;

        // Clear off-screen slot bounds first so invisible slots never catch taps/drags
        for (Int32 i = 0; i < _qaSlotRects.Length; i++)
        {
            _qaSlotRects[i] = (0, 0, 0, 0);
        }

        fb.SetClip(0, clipTop, fb.Width, clipBot);
        Int32 startY = clipTop - _scrollPx;
        Int32 cy = LumuiChrome.DrawPageHeader(fb, hits, th, startY, "SETTINGS", "Quick actions", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft, clipTopMinY: clipTop);

        if (cy + fb.Sc(22) >= clipTop && cy <= clipBot)
        {
            fb.DrawText(pad, cy + fb.Sc(12), LumuiLocale.T($"PINNED  ({pinned.Count} / {LumosQuickActionStore.MaxPinned})"), fb.Sc(10), 1, th.InkAccent, fw);
        }

        cy += fb.Sc(22);

        // Dynamic 3-column visual Quick Actions grid (1..6 rows, up to 18 pinned!)
        Int32 qGap = fb.Sc(8);
        Int32 qw = (fw - (qGap * 2)) / 3;
        Int32 qh = fb.Sc(60);
        Int32 visibleSlots = Math.Min(LumosQuickActionStore.MaxPinned, pinned.Count + (canPinMore ? 1 : 0));
        _qaSlotCount = Math.Min(LumosQuickActionStore.MaxPinned, pinned.Count);

        for (Int32 i = 0; i < visibleSlots; i++)
        {
            Int32 col = i % 3;
            Int32 row = i / 3;
            Int32 tx = pad + (col * (qw + qGap));
            Int32 ty = cy + (row * (qh + qGap));

            if (ty + qh >= clipTop && ty <= clipBot)
            {
                if (i < pinned.Count)
                {
                    Int32 visTop = Math.Max(ty, clipTop);
                    Int32 visBot = Math.Min(ty + qh, clipBot);
                    if (visBot > visTop)
                    {
                        _qaSlotRects[i] = (tx, visTop, qw, visBot - visTop);
                    }

                    Boolean isDropTarget = _qaDragging && i == _qaDropHoverIdx;
                    Boolean isDraggedSource = _qaDragging && i == _qaDragIdx;
                    QuickActionDescriptor? qa = LumosQuickActionStore.Find(pinned[i]);
                    if (qa is null) continue;

                    if (isDraggedSource)
                    {
                        fb.FillRect(tx, ty, qw, qh, th.Bg);
                        fb.StrokeRect(tx, ty, qw, qh, fb.Sc(1.5f), th.Hairline);
                    }
                    else
                    {
                        fb.FillRect(tx, ty, qw, qh, th.Surface);
                        fb.StrokeRect(tx, ty, qw, qh, isDropTarget ? fb.Sc(2.2f) : fb.Sc(1.0f), isDropTarget ? th.Accent : th.Hairline);
                        fb.FillRect(tx, ty, qw, fb.Sc(2.5f), th.Accent);
                        fb.DrawGlyphCentered(tx + fb.Sc(18), ty + fb.Sc(20), qa.Glyph, fb.Sc(14), 3, th.InkAccent);
                        fb.DrawGlyphCentered(tx + qw - fb.Sc(13), ty + fb.Sc(20), LumuiDesignTokens.Glyphs.GripVertical, fb.Sc(10), 4, th.Hairline);
                        fb.DrawText(tx + fb.Sc(10), ty + qh - fb.Sc(12), LumuiText.Sentence(LumuiLocale.T(qa.Label)), fb.Sc(11), 1, th.Ink, qw - fb.Sc(16));
                    }
                }
                else
                {
                    fb.FillRect(tx, ty, qw, qh, th.Bg);
                    fb.StrokeRect(tx, ty, qw, qh, fb.Sc(1.0f), th.Hairline);
                    fb.DrawGlyphCentered(tx + (qw / 2), ty + (qh / 2), LumuiDesignTokens.Glyphs.Plus, fb.Sc(12), 3, th.Hairline);
                }
            }
        }

        Int32 gridRows = Math.Max(1, (visibleSlots + 2) / 3);
        cy += (gridRows * (qh + qGap)) + fb.Sc(10);

        if (cy + fb.Sc(22) >= clipTop && cy <= clipBot)
        {
            fb.DrawText(pad, cy + fb.Sc(12), LumuiLocale.T("AVAILABLE"), fb.Sc(10), 1, th.InkAccent, fw);
        }

        cy += fb.Sc(22);

        Int32 rh = fb.Sc(52);
        Int32 availCount = 0;
        for (Int32 i = 0; i < LumosQuickActionStore.Catalog.Count; i++)
        {
            QuickActionDescriptor qa = LumosQuickActionStore.Catalog[i];
            if (_rt.QuickActions.IsPinned(qa.Id)) continue;
            availCount++;
            if (cy + rh >= clipTop && cy <= clipBot)
            {
                fb.FillRect(pad, cy, fw, rh, th.Surface);
                fb.StrokeRect(pad, cy, fw, rh, fb.Sc(1.0f), th.Hairline);
                fb.DrawGlyphCentered(pad + fb.Sc(24), cy + (rh / 2), qa.Glyph, fb.Sc(15), 3, canPinMore ? th.Ink2 : th.Hairline);
                fb.DrawText(pad + fb.Sc(44), cy + fb.Sc(23), LumuiText.Sentence(LumuiLocale.T(qa.Label)), fb.Sc(14), 1, canPinMore ? th.Ink : th.Ink2, fw - fb.Sc(90));
                String subTxt = qa.SettingsRoute is not null
                    ? $"{LumuiText.Sentence(LumuiLocale.T(qa.Category))}  ·  {LumuiLocale.T("Hold for settings")}"
                    : LumuiText.Sentence(LumuiLocale.T(qa.Category));
                fb.DrawText(pad + fb.Sc(44), cy + fb.Sc(41), subTxt, fb.Sc(10.5f), 0, th.Ink2, fw - fb.Sc(90));
                fb.DrawGlyphCentered(pad + fw - fb.Sc(20), cy + (rh / 2), LumuiDesignTokens.Glyphs.Plus, fb.Sc(13), 3, canPinMore ? th.InkAccent : th.Hairline);
                AddClippedHit(fb, hits, pad, cy, fw, rh, clipTop, clipBot, LiteAction.QuickActionTogglePin, 1, qa.Id);
            }

            cy += rh + fb.Sc(6);
        }

        if (availCount == 0 && cy + fb.Sc(32) >= clipTop && cy <= clipBot)
        {
            fb.DrawText(pad, cy + fb.Sc(18), "All 18 quick actions are pinned. Drag tiles to reorder or long-press to unpin.", fb.Sc(11.5f), 0, th.Ink2, fw);
            cy += fb.Sc(34);
        }

        _lastPageContentH = Math.Max(0, (cy - startY) + fb.Sc(20));
        _lastPageViewH = Math.Max(1, clipBot - clipTop);
        LumuiChrome.DrawScrollbar(fb, th, clipTop, clipBot, _lastPageContentH, _scrollPx);
        fb.ResetClip();

        // Floating dragged tile rendered on top of everything while user drags!
        if (_qaDragging && !String.IsNullOrEmpty(_qaDragId))
        {
            QuickActionDescriptor? dragged = LumosQuickActionStore.Find(_qaDragId);
            if (dragged is not null)
            {
                Int32 fx = Math.Clamp(_qaDragX - (qw / 2), fb.Sc(4), fb.Width - qw - fb.Sc(4));
                Int32 fy = Math.Clamp(_qaDragY - (qh / 2), barH + fb.Sc(4), fb.Height - navH - qh - fb.Sc(4));
                fb.FillRect(fx + fb.Sc(3), fy + fb.Sc(4), qw, qh, FramebufferCanvas.Rgba(0, 0, 0, 88));
                fb.FillRect(fx, fy, qw, qh, th.Accent);
                fb.StrokeRect(fx, fy, qw, qh, fb.Sc(1.8f), FramebufferCanvas.Hex(0xFFFFFF));
                fb.DrawGlyphCentered(fx + fb.Sc(18), fy + fb.Sc(20), dragged.Glyph, fb.Sc(14), 3, FramebufferCanvas.Hex(0xFFFFFF));
                fb.DrawText(fx + fb.Sc(10), fy + qh - fb.Sc(12), LumuiText.Sentence(dragged.Label), fb.Sc(11), 1, FramebufferCanvas.Hex(0xFFFFFF), qw - fb.Sc(16));
            }
        }

        ReadOnlySpan<LumuiAppBarItem> bar =
        [
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, "Reset", LiteAction.QuickActionReset)
        ];
        LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
    }

    // =========================================================================
    // 6. BATTERY (Dedicated Power View!)
    // =========================================================================
    private void RenderBattery(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Battery", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        // Editorial Battery Gauge Hero Card (scrolls smoothly with the full page!)
        Int32 cardH = fb.Sc(132);
        UInt32 batAccent = _rt.BatterySaverEnabled ? th.Warn : (_rt.BatteryCharging ? th.Ok : th.Accent);
        fb.FillRect(pad, y, fw, cardH, th.Surface);
        fb.FillRect(pad, y, fb.Sc(4), cardH, batAccent);
        fb.DrawGlyphCentered(pad + fw - fb.Sc(34), y + fb.Sc(38), _rt.BatteryCharging ? LumuiDesignTokens.Glyphs.Bolt : LumuiDesignTokens.Glyphs.BatteryFull, fb.Sc(28), 4, batAccent);
        fb.DrawText(pad + fb.Sc(18), y + fb.Sc(64), $"{_rt.BatteryPercent}%", fb.Sc(46), 6, th.Ink, fw - fb.Sc(78));
        String stText = LumuiLocale.T(_rt.BatteryCharging ? "Fast charging" : (_rt.UsbPowerOnline ? "Connected to USB" : "On battery"));
        fb.DrawText(pad + fb.Sc(18), y + fb.Sc(88), stText, fb.Sc(13), 1, batAccent, fw - fb.Sc(36));

        Int32 barX = pad + fb.Sc(18);
        Int32 barW = fw - fb.Sc(36);
        Int32 barY = y + cardH - fb.Sc(20);
        fb.FillRect(barX, barY, barW, fb.Sc(6), th.Surface2);
        fb.FillRect(barX, barY, (barW * Math.Clamp(_rt.BatteryPercent, 0, 100)) / 100, fb.Sc(6), batAccent);
        y += cardH + fb.Sc(16);

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.battery",
            Title = "Battery",
            Pages =
            [
                new LumuiPage
                {
                    Id = "battery",
                    Title = "Battery",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "bat_opts",
                            Kind = "section",
                            Label = "Power mode",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "saver",
                                    Kind = "toggle",
                                    Label = "Battery saver",
                                    Description = "Dims screen and turns off key glow",
                                    BoolValue = _rt.BatterySaverEnabled,
                                    ActionId = "toggle_saver"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "bat_auto",
                            Kind = "section",
                            Label = "Turn on automatically",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "saver_threshold",
                                    Kind = "choice",
                                    StringValue = _rt.BatterySaverThresholdPercent.ToString(CultureInfo.InvariantCulture),
                                    ActionId = "set_saver_threshold",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "0", Label = "Never", Description = "Turn on manually only" },
                                        new LumuiOptionItem { Id = "10", Label = "At 10%" },
                                        new LumuiOptionItem { Id = "15", Label = "At 15%" },
                                        new LumuiOptionItem { Id = "20", Label = "At 20%" },
                                        new LumuiOptionItem { Id = "25", Label = "At 25%" },
                                        new LumuiOptionItem { Id = "30", Label = "At 30%" },
                                        new LumuiOptionItem { Id = "40", Label = "At 40%" },
                                        new LumuiOptionItem { Id = "50", Label = "At 50%" }
                                    ]
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "bat_stats",
                            Kind = "section",
                            Label = "Details",
                            Items =
                            [
                                StatItem("bat_volt", "Voltage", $"{_rt.BatteryMillivolts / 1000.0:F2} V", LumuiDesignTokens.Glyphs.Bolt),
                                StatItem("bat_src", "Power source", _rt.UsbPowerOnline ? "USB power" : "Internal battery", LumuiDesignTokens.Glyphs.BatteryFull)
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // 7. LOCK SCREEN + VARIABLE-LENGTH PIN & GRACE PERIOD VIEW
    // =========================================================================
    private void RenderLockScreen(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Lock screen", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        Boolean hasPin = LumosPasscodeStore.HasPin();
        String curGrace = LumosLockPolicy.NormalizeGraceSeconds(_rt.PinGraceSeconds).ToString(CultureInfo.InvariantCulture);

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.lockscreen",
            Title = "Lock screen",
            Pages =
            [
                new LumuiPage
                {
                    Id = "lock",
                    Title = "Lock screen",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "lock_sec",
                            Kind = "section",
                            Label = "Security",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "pin_en",
                                    Kind = "toggle",
                                    Label = "Lock screen pin",
                                    Description = "Require pin to unlock device and USB",
                                    BoolValue = _rt.PinEnabled,
                                    ActionId = "toggle_pin"
                                },
                                DetailItem("pin_change", hasPin ? "Change pin" : "Set pin", "Use a 4 to 16 digit pin", LumuiDesignTokens.Glyphs.Key, "open_pin_change")
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "lock_grace",
                            Kind = "section",
                            Label = "Require pin",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "pin_grace_choice",
                                    Kind = "choice",
                                    StringValue = curGrace,
                                    ActionId = "set_pin_grace",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "0", Label = "Every time", Description = "Lock immediately when power button is pressed" },
                                        new LumuiOptionItem { Id = "30", Label = "30 seconds", Description = "Allow 30 seconds before requiring pin" },
                                        new LumuiOptionItem { Id = "60", Label = "1 minute", Description = "Allow 1 minute before requiring pin" },
                                        new LumuiOptionItem { Id = "180", Label = "3 minutes", Description = "Allow 3 minutes before requiring pin" },
                                        new LumuiOptionItem { Id = "300", Label = "5 minutes", Description = "Allow 5 minutes before requiring pin" }
                                    ]
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "lock_look",
                            Kind = "section",
                            Label = "Appearance",
                            Items =
                            [
                                DetailItem("lock_bg", "Background image", "Choose from Photos", LumuiDesignTokens.Glyphs.Image, "open_photos")
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    private void RenderPinChange(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 y = LumuiChrome.DrawPageHeader(fb, hits, th, barH, "LOCK SCREEN", _pinStage == 0 ? "New pin" : "Confirm pin", LiteAction.PinChangeCancel, LumuiDesignTokens.Glyphs.ArrowLeft);

        String prompt = LumuiLocale.T(_pinStage == 0 ? "Enter a 4 to 16 digit pin" : "Re-enter pin to confirm");
        fb.DrawText(pad, y + fb.Sc(18), prompt, fb.Sc(14), 0, th.Ink2, fw);

        // Variable-length dynamic dot indicator (never fixes length to 4 boxes)
        Int32 dotMidY = y + fb.Sc(64);
        if (_pinEntry.Length > 0)
        {
            Int32 count = _pinEntry.Length;
            Int32 dotR = count > 10 ? fb.Sc(5) : fb.Sc(6);
            Int32 dotStep = count > 12 ? fb.Sc(17) : (count > 8 ? fb.Sc(21) : fb.Sc(26));
            Int32 spanW = (count - 1) * dotStep;
            Int32 startX = (fb.Width - spanW) / 2;
            for (Int32 i = 0; i < count; i++)
            {
                fb.FillCircle(startX + (i * dotStep), dotMidY, dotR, th.Accent);
            }
        }
        else
        {
            String ph = LumuiLocale.T("Enter pin");
            Int32 phSz = fb.Sc(17);
            Int32 phW = fb.MeasureText(ph, phSz, 0);
            fb.DrawText((fb.Width - phW) / 2, dotMidY + (phSz / 3), ph, phSz, 0, th.Ink2, fw);
        }

        if (!String.IsNullOrEmpty(_pinFeedback))
        {
            String fbMsg = LumuiLocale.T(_pinFeedback);
            Int32 fwTxt = fb.MeasureText(fbMsg, fb.Sc(13), 1);
            fb.DrawText((fb.Width - fwTxt) / 2, dotMidY + fb.Sc(34), fbMsg, fb.Sc(13), 1, th.Danger, fw);
        }

        // Bottom-docked 3x4 keypad matching lock screen: 1-9, Confirm (✓), 0, Backspace (⌫)
        String[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "OK", "0", "B"];
        Int32 kGap = fb.Sc(8);
        Int32 kw = (fw - (kGap * 2)) / 3;
        Int32 kh = fb.Sc(58);
        Int32 ky0 = fb.Height - navH - (4 * kh) - (3 * kGap) - fb.Sc(20);

        for (Int32 i = 0; i < keys.Length; i++)
        {
            Int32 col = i % 3;
            Int32 row = i / 3;
            Int32 kx = pad + (col * (kw + kGap));
            Int32 ky = ky0 + (row * (kh + kGap));
            if (keys[i] == "OK")
            {
                Boolean ready = _pinEntry.Length >= LumosPasscodeStore.MinPinLength;
                LiteUiPrimitives.DrawIconButton(fb, hits, kx, ky, kw, kh, ready ? th.Accent : th.Surface2, ready ? 0U : th.Hairline, ready ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink2, LumuiDesignTokens.Glyphs.Check, fb.Sc(18), 3, ready ? LiteAction.PinChangeDigit : LiteAction.None, i, "OK");
            }
            else if (keys[i] == "B")
            {
                LiteUiPrimitives.DrawIconButton(fb, hits, kx, ky, kw, kh, th.Surface2, th.Hairline, _pinEntry.Length > 0 ? th.Ink : th.Ink2, LumuiDesignTokens.Glyphs.DeleteLeft, fb.Sc(18), 3, _pinEntry.Length > 0 ? LiteAction.PinChangeDigit : LiteAction.None, i, "B");
            }
            else
            {
                LiteUiPrimitives.DrawButton(fb, hits, kx, ky, kw, kh, th.Surface, th.Hairline, th.Ink, keys[i], fb.Sc(24), 0, LiteAction.PinChangeDigit, i, keys[i]);
            }
        }
    }

    // =========================================================================
    // 8. NAVIGATION (Dedicated Navigation Bar Mode View)
    // =========================================================================
    private void RenderNavigation(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Navigation", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        String curVal = _rt.NavBarMode switch
        {
            VirtualNavBarMode.AlwaysOn => "always",
            VirtualNavBarMode.AlwaysOff => "hidden",
            _ => "auto"
        };

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.navigation",
            Title = "Navigation",
            Pages =
            [
                new LumuiPage
                {
                    Id = "nav",
                    Title = "Navigation",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "hw_nav",
                            Kind = "section",
                            Label = "Hardware keys",
                            Items =
                            [
                                StatItem("hw_keys", "Capacitive keys", _rt.HasPhysicalNavKeys ? "Back, Home & Search active" : "Not detected", LumuiDesignTokens.Glyphs.Mobile)
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "sw_nav",
                            Kind = "section",
                            Label = "On-screen bar",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "nav_choice",
                                    Kind = "choice",
                                    StringValue = curVal,
                                    ActionId = "set_nav_mode",
                                    Options =
                                    [
                                        new LumuiOptionItem { Id = "auto", Label = "Automatic", Description = "Hidden when capacitive keys exist" },
                                        new LumuiOptionItem { Id = "always", Label = "Always on", Description = "Show on-screen navigation bar" },
                                        new LumuiOptionItem { Id = "hidden", Label = "Hidden", Description = "Use gestures and capacitive keys" }
                                    ]
                                }
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // 9. PERMISSIONS (App List -> Clean Per-App Toggle Detail View!)
    // =========================================================================
    private void RenderPermissionsApps(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipTop = barH;
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        fb.SetClip(0, clipTop, fb.Width, clipBot);
        Int32 startY = clipTop - _scrollPx;
        Int32 cy = LumuiChrome.DrawPageHeader(fb, hits, th, startY, "SETTINGS", "Permissions", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft, clipTopMinY: clipTop);
        Int32 rh = fb.Sc(56);

        for (Int32 i = 0; i < PermissionApps.Length; i++)
        {
            (String id, String name, LumosPermission[] perms) = PermissionApps[i];
            Int32 granted = 0;
            for (Int32 p = 0; p < perms.Length; p++)
            {
                if (_rt.Permissions.IsGranted(id, perms[p])) granted++;
            }

            if (cy + rh >= clipTop && cy <= clipBot)
            {
                Int32 before = hits.Count;
                UInt32 brand = LiteUiPrimitives.BrandColorForApp(id, th.Accent);
                String summary = granted == perms.Length ? "All allowed" : (granted == 0 ? "None allowed" : $"{granted} of {perms.Length} allowed");
                LumuiChrome.DrawDetailRow(fb, hits, th, pad, cy, fw, rh, LiteUiPrimitives.IconForApp(id), brand, name, summary, null, LiteAction.SettingsSelectPermApp, i, id);
                LumuiChrome.ClampRecentHits(hits, before, clipTop, clipBot);
            }

            cy += rh + fb.Sc(6);
        }

        _lastPageContentH = Math.Max(0, (cy - startY) + fb.Sc(12));
        _lastPageViewH = Math.Max(1, clipBot - clipTop);
        LumuiChrome.DrawScrollbar(fb, th, clipTop, clipBot, _lastPageContentH, _scrollPx);
        fb.ResetClip();
    }

    private void RenderSideloadSettings(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "PRIVACY", "Install unknown apps", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        List<LumuiComponent> items =
        [
            new LumuiComponent
            {
                Id = "sideload_info",
                Kind = "notice",
                Label = "Verified Marketplace packages always install automatically.",
                Description = "Allowing an unknown source lets that app install unsigned or third-party .lumos apps and design packs."
            }
        ];

        for (Int32 i = 0; i < LumosSideloadPolicyStore.Sources.Length; i++)
        {
            (String id, String name, String desc, _) = LumosSideloadPolicyStore.Sources[i];
            items.Add(new LumuiComponent
            {
                Id = $"sideload_{id}",
                Kind = "toggle",
                Label = name,
                Description = desc,
                BoolValue = LumosSideloadPolicyStore.IsSourceAllowed(id),
                ActionId = $"sideload_toggle:{id}"
            });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.sideload",
            Title = "Install unknown apps",
            Pages =
            [
                new LumuiPage
                {
                    Id = "sideload_page",
                    Title = "Install unknown apps",
                    Regions =
                    [
                        new LumuiRegion { Id = "sideload_reg", Kind = "section", Label = "Allow from this source", Items = items }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    private void RenderPermissionsDetail(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "PERMISSIONS", _selectedPermAppName, LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        LumosPermission[] perms = [];
        for (Int32 i = 0; i < PermissionApps.Length; i++)
        {
            if (PermissionApps[i].AppId.Equals(_selectedPermAppId, StringComparison.OrdinalIgnoreCase))
            {
                perms = PermissionApps[i].Perms;
                break;
            }
        }

        List<LumuiComponent> items = [];
        for (Int32 i = 0; i < perms.Length; i++)
        {
            LumosPermission p = perms[i];
            items.Add(new LumuiComponent
            {
                Id = $"perm_{i}",
                Kind = "toggle",
                Label = ShortPermissionTitle(p),
                Description = ShortPermissionSubtitle(p),
                BoolValue = _rt.Permissions.IsGranted(_selectedPermAppId, p),
                ActionId = $"perm_toggle:{(Int32)p}"
            });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.perm.detail",
            Title = _selectedPermAppName,
            Pages =
            [
                new LumuiPage
                {
                    Id = "perm_detail",
                    Title = _selectedPermAppName,
                    Regions = [new LumuiRegion { Id = "caps", Kind = "section", Label = "Allowed access", Items = items }]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // PRESENTATION (Swappable LUMUI Presentation Packs + Per-Component Overrides)
    // =========================================================================
    private void RenderPresentation(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "THEME", "Presentation", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        LumosResolvedPresentation cur = LumosPresentationRegistry.Current;
        IReadOnlyList<LumosPresentationPack> packs = LumosPresentationRegistry.InstalledPacks;
        List<LumuiOptionItem> packOpts = new(packs.Count);
        for (Int32 i = 0; i < packs.Count; i++)
        {
            LumosPresentationPack p = packs[i];
            packOpts.Add(new LumuiOptionItem
            {
                Id = $"pres_pack:{p.Id}",
                Label = p.Name,
                Description = $"{p.Description} ({(p.IsBuiltIn ? "Built-in" : p.Author)})",
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Columns)
            });
        }

        List<LumuiRegion> regions =
        [
            new LumuiRegion
            {
                Id = "packs",
                Kind = "section",
                Label = "Presentation pack",
                Items =
                [
                    new LumuiComponent
                    {
                        Id = "active_pack",
                        Kind = "choice",
                        StringValue = $"pres_pack:{cur.Pack.Id}",
                        ActionId = "pres_pack",
                        Options = packOpts
                    }
                ]
            }
        ];

        LumosPresentationSlot[] slots =
        [
            LumosPresentationSlot.HomeScreen,
            LumosPresentationSlot.AppDrawer,
            LumosPresentationSlot.BottomDock,
            LumosPresentationSlot.LiveWidgets,
            LumosPresentationSlot.AppChrome,
            LumosPresentationSlot.AppIcons,
            LumosPresentationSlot.DesktopWorkspace,
            LumosPresentationSlot.StatusBar,
            LumosPresentationSlot.NotificationShade,
            LumosPresentationSlot.Timeline,
            LumosPresentationSlot.LockScreen,
            LumosPresentationSlot.TaskSwitcher,
            LumosPresentationSlot.Keyboard,
            LumosPresentationSlot.Toasts
        ];

        List<LumuiComponent> componentItems = [];
        for (Int32 i = 0; i < slots.Length; i++)
        {
            LumosPresentationSlot slot = slots[i];
            IReadOnlyList<LumosComponentVariant> variants = LumosPresentationRegistry.GetVariantsForSlot(slot);
            String curStyle = LumosPresentationRegistry.GetEffectiveSlotStyle(slot);
            List<LumuiOptionItem> slotOpts = new(variants.Count);
            for (Int32 v = 0; v < variants.Count; v++)
            {
                slotOpts.Add(new LumuiOptionItem
                {
                    Id = $"pres_slot:{slot}:{variants[v].Id}",
                    Label = variants[v].Name,
                    Description = variants[v].Description
                });
            }

            componentItems.Add(new LumuiComponent
            {
                Id = $"pres_slot_{slot}",
                Kind = "choice",
                Label = LumosPresentationRegistry.GetSlotDisplayName(slot),
                Icon = GlyphHex(LumuiDesignTokens.Glyphs.Sliders),
                StringValue = $"pres_slot:{slot}:{curStyle}",
                ActionId = "pres_set_slot",
                Options = slotOpts
            });
        }

        componentItems.Add(DetailItem("pres_reset", "Reset to pack defaults", $"Restore all components to {cur.Pack.Name}", LumuiDesignTokens.Glyphs.Refresh, "pres_reset"));

        regions.Add(new LumuiRegion
        {
            Id = "components",
            Kind = "list",
            Label = "Individual components",
            Items = componentItems
        });

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.presentation",
            Title = "Presentation",
            Pages =
            [
                new LumuiPage
                {
                    Id = "presentation",
                    Title = "Presentation",
                    Regions = regions
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
        _ = pad;
        _ = fw;
    }

    // =========================================================================
    // LOCATION (Hardware GNSS / QMI_LOC Telemetry & Network Assist)
    // =========================================================================
    private void RenderLocation(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "CONNECTIVITY", "Location", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        Boolean locOn = _rt.AppContext.Location.IsEnabled;
        LocationFix fix = _rt.AppContext.Location.ReadLastFix();
        Boolean hasHw = _rt.AppContext.Location.HasHardwareGnss;

        List<LumuiComponent> stats =
        [
            StatItem("loc_source", "Status", !locOn ? "Off" : (fix.HasFix ? "GPS" : (hasHw ? "Searching" : "Unavailable")), LumuiDesignTokens.Glyphs.LocationDot),
            StatItem("loc_coords", "Coordinates", !locOn ? "Location is off" : (fix.HasFix ? $"{fix.Latitude:F5}°, {fix.Longitude:F5}°" : "Finding your location..."), LumuiDesignTokens.Glyphs.Globe),
            StatItem("loc_sats", "Satellites", !locOn ? "Off" : (fix.Satellites > 0 ? $"{fix.Satellites} satellites" : "Searching for satellites..."), LumuiDesignTokens.Glyphs.Compass),
            StatItem("loc_acc", "Accuracy & altitude", fix.HasFix ? $"±{fix.AccuracyMeters:F0} m · {fix.AltitudeMeters:F0} m" : "—", LumuiDesignTokens.Glyphs.Sliders)
        ];

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.location",
            Title = "Location",
            Pages =
            [
                new LumuiPage
                {
                    Id = "location",
                    Title = "Location",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "loc_power",
                            Kind = "list",
                            Label = "Location services",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "loc_toggle",
                                    Kind = "toggle",
                                    Label = "Location",
                                    Description = locOn ? "On" : "Off",
                                    BoolValue = locOn,
                                    ActionId = "loc_toggle"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "loc_status",
                            Kind = "section",
                            Label = "Current position",
                            Items = stats
                        },
                        new LumuiRegion
                        {
                            Id = "loc_actions",
                            Kind = "list",
                            Label = "Actions",
                            Items =
                            [
                                DetailItem("loc_refresh", "Update location", "Update your current location", LumuiDesignTokens.Glyphs.Refresh, "loc_refresh"),
                                DetailItem("loc_maps", "Open Maps", "View your location on the map", LumuiDesignTokens.Glyphs.LocationDot, "open_maps")
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
        _ = pad;
        _ = fw;
    }

    // =========================================================================
    // 10. LANGUAGE (Language + 24h Clock + Time Adjust + Timezone)
    // =========================================================================
    private void RenderLanguageAndTime(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 clipBot = fb.Height - navH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "Language", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        // Clean Live Clock + Quick Adjust Row (-1h, -5m, 17:43, +5m, +1h) — scrolls with page!
        DateTime now = LumosClockSettings.GetLocalNow();
        Int32 cardH = fb.Sc(92);
        fb.FillRect(pad, y, fw, cardH, th.Surface);
        fb.FillRect(pad, y, fb.Sc(3), cardH, th.Accent);
        String tStr = LumosClockSettings.FormatTime(now);
        fb.DrawText(pad + fb.Sc(14), y + fb.Sc(36), tStr, fb.Sc(28), 6, th.Ink, fw - fb.Sc(28));
        fb.DrawText(pad + fb.Sc(14), y + fb.Sc(56), LumosClockSettings.FormatDate(now), fb.Sc(12), 0, th.Ink2, fw - fb.Sc(28));

        Int32 adjY = y + fb.Sc(64);
        Int32 adjH = fb.Sc(24);
        Int32 gap = fb.Sc(6);
        Int32 bw = (fw - fb.Sc(28) - (gap * 3)) / 4;
        (String Lbl, Int32 Delta)[] steps = [("-1h", -60), ("-5m", -5), ("+5m", 5), ("+1h", 60)];
        Int32 adjHitStart = hits.Count;
        for (Int32 i = 0; i < steps.Length; i++)
        {
            LiteUiPrimitives.DrawButton(fb, hits, pad + fb.Sc(14) + (i * (bw + gap)), adjY, bw, adjH, th.Surface2, th.Hairline, th.Ink, steps[i].Lbl, fb.Sc(11), 1, LiteAction.ClockAdjustMinutes, steps[i].Delta);
        }

        LumuiChrome.ClampRecentHits(hits, adjHitStart, barH, clipBot);
        y += cardH + fb.Sc(14);

        List<LumuiOptionItem> langOpts = [];
        for (Int32 i = 0; i < LiteUiPrimitives.LangNames.Length; i++)
        {
            langOpts.Add(new LumuiOptionItem { Id = i.ToString(CultureInfo.InvariantCulture), Label = LiteUiPrimitives.LangNames[i] });
        }

        List<LumuiOptionItem> tzOpts = [];
        for (Int32 i = 0; i < LumosClockSettings.Timezones.Length; i++)
        {
            tzOpts.Add(new LumuiOptionItem { Id = LumosClockSettings.Timezones[i].OffsetMinutes.ToString(CultureInfo.InvariantCulture), Label = LumosClockSettings.Timezones[i].Label });
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.language",
            Title = "Language",
            Pages =
            [
                new LumuiPage
                {
                    Id = "lang_time",
                    Title = "Language",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "clock_fmt",
                            Kind = "section",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "use_24h",
                                    Kind = "toggle",
                                    Label = "24-hour clock",
                                    BoolValue = LumosClockSettings.Use24Hour,
                                    ActionId = "toggle_24h"
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "tz_reg",
                            Kind = "section",
                            Label = "Time zone",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "tz_pick",
                                    Kind = "choice",
                                    StringValue = LumosClockSettings.TimezoneOffsetMinutes.ToString(CultureInfo.InvariantCulture),
                                    ActionId = "set_tz",
                                    Options = tzOpts
                                }
                            ]
                        },
                        new LumuiRegion
                        {
                            Id = "lang_reg",
                            Kind = "section",
                            Label = "Display language",
                            Items =
                            [
                                new LumuiComponent
                                {
                                    Id = "lang_pick",
                                    Kind = "choice",
                                    StringValue = _rt.LangIdx.ToString(CultureInfo.InvariantCulture),
                                    ActionId = "set_lang",
                                    Options = langOpts
                                }
                            ]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;
    }

    // =========================================================================
    // 11. STORAGE (Live /data Space Distribution + Cache Cleanup)
    // =========================================================================
    private void RefreshStorageSnapshot()
    {
        _storageCategories.Clear();
        String dataRoot = Directory.Exists("/data") ? "/data" : "/";
        try
        {
            DriveInfo di = new(dataRoot);
            _storageTotalBytes = Math.Max(1L, di.TotalSize);
            _storageFreeBytes = Math.Max(0L, di.AvailableFreeSpace);
            _storageUsedBytes = Math.Max(0L, _storageTotalBytes - _storageFreeBytes);
        }
        catch
        {
            _storageTotalBytes = Math.Max(1L, _rt.TotalStorageBytes);
            _storageFreeBytes = Math.Max(0L, _rt.FreeStorageBytes);
            _storageUsedBytes = Math.Max(0L, _storageTotalBytes - _storageFreeBytes);
        }

        Int64 sysBytes = 0; Int32 sysFiles = 0;
        Int64 photoBytes = 0; Int32 photoFiles = 0;
        Int64 recBytes = 0; Int32 recFiles = 0;
        Int64 cacheBytes = 0; Int32 cacheFiles = 0;
        Int64 mediaBytes = 0; Int32 mediaFiles = 0;
        Int64 appBytes = 0; Int32 appFiles = 0;

        if (Directory.Exists("/data"))
        {
            // System OS files on /data
            String[] sysDirectFiles =
            [
                "/data/wpo-os.squashfs",
                "/data/zImage",
                "/data/initramfs-rm940-wpo-7.3.5.cpio.gz",
                "/data/bootlogo.bmp",
                "/data/wpo-usb-drive.img"
            ];
            for (Int32 i = 0; i < sysDirectFiles.Length; i++)
            {
                AddSingleFileStats(sysDirectFiles[i], ref sysBytes, ref sysFiles);
            }

            try
            {
                String[] dtbs = Directory.GetFiles("/data", "*.dtb");
                for (Int32 i = 0; i < dtbs.Length; i++)
                {
                    AddSingleFileStats(dtbs[i], ref sysBytes, ref sysFiles);
                }
            }
            catch { }

            AddDirStats("/data/firmware", ref sysBytes, ref sysFiles);
            AddDirStats("/data/extlinux", ref sysBytes, ref sysFiles);

            // User media & app data
            AddDirStats("/data/lumos/Photos", ref photoBytes, ref photoFiles);
            AddDirStats("/data/lumos/Camera", ref photoBytes, ref photoFiles);
            AddDirStats("/data/lumos/Recordings", ref recBytes, ref recFiles);
            AddDirStats("/data/lumos/MapTiles", ref cacheBytes, ref cacheFiles);
            AddDirStats("/data/lumos/cache", ref cacheBytes, ref cacheFiles);
            AddDirStats("/data/media", ref mediaBytes, ref mediaFiles);
            AddDirStats("/data/lumos/media", ref mediaBytes, ref mediaFiles);

            // Apps, settings, notes, tasks, bookmarks, etc.
            Int64 allLumosBytes = 0; Int32 allLumosFiles = 0;
            AddDirStats("/data/lumos", ref allLumosBytes, ref allLumosFiles);
            Int64 subTracked = photoBytes + recBytes + cacheBytes;
            Int32 subTrackedFiles = photoFiles + recFiles + cacheFiles;
            if (Directory.Exists("/data/lumos/media"))
            {
                Int64 lmBytes = 0; Int32 lmFiles = 0;
                AddDirStats("/data/lumos/media", ref lmBytes, ref lmFiles);
                subTracked += lmBytes;
                subTrackedFiles += lmFiles;
            }

            appBytes = Math.Max(0L, allLumosBytes - subTracked);
            appFiles = Math.Max(0, allLumosFiles - subTrackedFiles);
        }

        Int64 accounted = sysBytes + photoBytes + recBytes + cacheBytes + mediaBytes + appBytes;
        Int64 otherBytes = Math.Max(0L, _storageUsedBytes - accounted);

        _storageCacheBytes = cacheBytes;
        _storageCategories.Add(new("System OS", LumuiDesignTokens.Glyphs.Microchip, FramebufferCanvas.Hex(0x9B1650), sysBytes, sysFiles, "LUMOS operating system"));
        _storageCategories.Add(new("Photos & camera", LumuiDesignTokens.Glyphs.Image, FramebufferCanvas.Hex(0xD97706), photoBytes, photoFiles, photoFiles == 1 ? "1 photo" : $"{photoFiles} photos"));
        _storageCategories.Add(new("Voice recordings", LumuiDesignTokens.Glyphs.Microphone, FramebufferCanvas.Hex(0x7C3AED), recBytes, recFiles, recFiles == 1 ? "1 recording" : $"{recFiles} recordings"));
        _storageCategories.Add(new("Maps & offline cache", LumuiDesignTokens.Glyphs.Map, FramebufferCanvas.Hex(0x0D9488), cacheBytes, cacheFiles, cacheFiles == 1 ? "1 cached tile" : $"{cacheFiles} cached files"));
        _storageCategories.Add(new("Music & media", LumuiDesignTokens.Glyphs.Music, FramebufferCanvas.Hex(0x2563EB), mediaBytes, mediaFiles, mediaFiles == 1 ? "1 media file" : $"{mediaFiles} media files"));
        _storageCategories.Add(new("Apps & user data", LumuiDesignTokens.Glyphs.Sliders, FramebufferCanvas.Hex(0x16A34A), appBytes, appFiles, "Settings, notes, tasks & bookmarks"));
        if (otherBytes >= 1024L * 1024L)
        {
            _storageCategories.Add(new("System storage", LumuiDesignTokens.Glyphs.HardDrive, FramebufferCanvas.Hex(0x64748B), otherBytes, 0, "Reserved by system"));
        }

        _storageLoaded = true;
    }

    private static void AddSingleFileStats(String path, ref Int64 bytes, ref Int32 count)
    {
        try
        {
            if (File.Exists(path))
            {
                bytes += new FileInfo(path).Length;
                count++;
            }
        }
        catch { }
    }

    private static void AddDirStats(String dir, ref Int64 bytes, ref Int32 count)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            EnumerationOptions opts = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (String f in Directory.EnumerateFiles(dir, "*", opts))
            {
                try
                {
                    bytes += new FileInfo(f).Length;
                    count++;
                }
                catch { }
            }
        }
        catch { }
    }

    private void ClearStorageCache()
    {
        String[] dirs = ["/data/lumos/MapTiles", "/data/lumos/cache"];
        for (Int32 i = 0; i < dirs.Length; i++)
        {
            if (!Directory.Exists(dirs[i])) continue;
            try
            {
                EnumerationOptions opts = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (String f in Directory.EnumerateFiles(dirs[i], "*", opts))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        RefreshStorageSnapshot();
    }

    private void RenderStorage(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        if (!_storageLoaded)
        {
            RefreshStorageSnapshot();
        }

        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 clipTop = barH;
        Int32 clipBot = fb.Height - navH - appBarH - fb.Sc(8);

        fb.SetClip(0, clipTop, fb.Width, clipBot);
        Int32 startY = clipTop - _scrollPx;
        Int32 y = LumuiChrome.DrawPageHeader(fb, hits, th, startY, "SETTINGS", "Storage", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft, clipTopMinY: clipTop);

        // Hero storage summary card with multi-segment distribution bar
        Int32 cardH = fb.Sc(132);
        if (y + cardH >= clipTop && y <= clipBot)
        {
            fb.FillRect(pad, y, fw, cardH, th.Surface);
            fb.FillRect(pad, y, fb.Sc(4), cardH, th.Accent);

            String freeStr = LiteShellRuntime.FormatStorageSize(_storageFreeBytes);
            String usedStr = LiteShellRuntime.FormatStorageSize(_storageUsedBytes);
            String totalStr = LiteShellRuntime.FormatStorageSize(_storageTotalBytes);
            Double usedPct = _storageTotalBytes > 0 ? Math.Clamp((_storageUsedBytes * 100.0) / _storageTotalBytes, 0.0, 100.0) : 0.0;

            fb.DrawText(pad + fb.Sc(16), y + fb.Sc(38), LumuiLocale.T($"{freeStr} available"), fb.Sc(24), 2, th.Ink, fw - fb.Sc(96));
            String pctTxt = $"{usedPct:F0}%";
            Int32 pw = fb.MeasureText(pctTxt, fb.Sc(16), 1);
            fb.DrawText(pad + fw - pad - pw + fb.Sc(4), y + fb.Sc(34), pctTxt, fb.Sc(16), 1, th.InkAccent, pw + 8);
            fb.DrawText(pad + fb.Sc(16), y + fb.Sc(62), LumuiLocale.T($"{usedStr} used of {totalStr}  ·  Internal storage"), fb.Sc(12.5f), 0, th.Ink2, fw - fb.Sc(32));

            // Multi-segment proportional distribution bar
            Int32 bx = pad + fb.Sc(16);
            Int32 by = y + fb.Sc(80);
            Int32 bw = fw - fb.Sc(32);
            Int32 bh = fb.Sc(14);
            fb.FillRect(bx, by, bw, bh, th.Surface2);

            Int32 curX = bx;
            Int32 endX = bx + bw;
            for (Int32 i = 0; i < _storageCategories.Count && curX < endX; i++)
            {
                StorageCategoryInfo cat = _storageCategories[i];
                if (cat.Bytes <= 0) continue;
                Int32 segW = (Int32)Math.Round(((Double)cat.Bytes / Math.Max(1L, _storageTotalBytes)) * bw);
                if (segW < fb.Sc(4)) segW = fb.Sc(4);
                if (curX + segW > endX) segW = endX - curX;
                if (segW > 0)
                {
                    fb.FillRect(curX, by, segW, bh, cat.Color);
                    curX += segW + 1;
                }
            }

            // Bottom caption under bar
            fb.DrawText(bx, y + fb.Sc(114), LumuiLocale.T("Space distribution across LUMOS OS and user data"), fb.Sc(11), 0, th.Ink2, bw);
        }

        y += cardH + fb.Sc(16);

        // Section label
        if (y + fb.Sc(22) >= clipTop && y <= clipBot)
        {
            fb.DrawText(pad, y + fb.Sc(12), LumuiLocale.T("BREAKDOWN"), fb.Sc(10), 1, th.InkAccent, fw);
        }

        y += fb.Sc(22);

        Int32 rowH = fb.Sc(58);
        for (Int32 i = 0; i < _storageCategories.Count; i++)
        {
            StorageCategoryInfo cat = _storageCategories[i];
            if (y + rowH >= clipTop && y <= clipBot)
            {
                fb.FillRect(pad, y, fw, rowH, th.Surface);
                fb.FillRect(pad, y, fb.Sc(4), rowH, cat.Color);
                fb.DrawGlyphCentered(pad + fb.Sc(24), y + (rowH / 2), cat.Glyph, fb.Sc(15), 3, cat.Color);
                String sizeTxt = LiteShellRuntime.FormatStorageSize(cat.Bytes);
                Int32 sw = fb.MeasureText(sizeTxt, fb.Sc(14), 1);
                fb.DrawText(pad + fb.Sc(46), y + fb.Sc(25), LumuiLocale.T(cat.Name), fb.Sc(15), 1, th.Ink, fw - fb.Sc(64) - sw);
                fb.DrawText(pad + fb.Sc(46), y + fb.Sc(44), LumuiLocale.T(cat.Subtitle), fb.Sc(11.5f), 0, th.Ink2, fw - fb.Sc(64) - sw);
                fb.DrawText(pad + fw - sw - fb.Sc(12), y + fb.Sc(33), sizeTxt, fb.Sc(14), 1, th.Ink, sw + 8);
            }

            y += rowH + fb.Sc(6);
        }

        // Free space row at bottom of breakdown
        if (y + rowH >= clipTop && y <= clipBot)
        {
            fb.FillRect(pad, y, fw, rowH, th.Surface);
            fb.FillRect(pad, y, fb.Sc(4), rowH, th.Hairline);
            fb.DrawGlyphCentered(pad + fb.Sc(24), y + (rowH / 2), LumuiDesignTokens.Glyphs.HardDrive, fb.Sc(15), 3, th.Ink2);
            String freeSize = LiteShellRuntime.FormatStorageSize(_storageFreeBytes);
            Int32 sw = fb.MeasureText(freeSize, fb.Sc(14), 1);
            fb.DrawText(pad + fb.Sc(46), y + fb.Sc(25), LumuiLocale.T("Available space"), fb.Sc(15), 1, th.Ink, fw - fb.Sc(64) - sw);
            fb.DrawText(pad + fb.Sc(46), y + fb.Sc(44), LumuiLocale.T("Ready for photos, apps, maps & recordings"), fb.Sc(11.5f), 0, th.Ink2, fw - fb.Sc(64) - sw);
            fb.DrawText(pad + fw - sw - fb.Sc(12), y + fb.Sc(33), freeSize, fb.Sc(14), 1, th.InkAccent, sw + 8);
        }

        y += rowH + fb.Sc(16);
        _lastPageContentH = Math.Max(0, y - startY);
        _lastPageViewH = Math.Max(1, clipBot - clipTop);
        LumuiChrome.DrawScrollbar(fb, th, clipTop, clipBot, _lastPageContentH, _scrollPx);
        fb.ResetClip();

        ReadOnlySpan<LumuiAppBarItem> bar =
        [
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, "Refresh", LiteAction.SettingsNavigate, StrParam: "storage"),
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Trash, "Clear cache", _storageCacheBytes > 0 ? LiteAction.SettingsStorageClearCache : LiteAction.None)
        ];
        LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
    }

    // =========================================================================
    // 12. ABOUT (Clean Device Info + Confirmed Reboot/Power Off Bottom App Bar!)
    // =========================================================================
    private void RenderAbout(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 appBarH = LumuiChrome.AppBarHeight(fb);
        Int32 clipBot = fb.Height - navH - appBarH - fb.Sc(8);
        Int32 startY = barH - _scrollPx;
        Int32 y = BeginScrollableHeader(fb, hits, th, barH, clipBot, "SETTINGS", "About", LiteAction.SettingsBack, LumuiDesignTokens.Glyphs.ArrowLeft);

        LumosOemCustomization oem = _rt.OemCustomization;
        String phoneDisplay = (!String.IsNullOrWhiteSpace(oem.OemName) && !String.IsNullOrWhiteSpace(oem.DeviceName))
            ? (String.IsNullOrWhiteSpace(oem.ModelNumber) ? $"{oem.OemName} {oem.DeviceName}" : $"{oem.OemName} {oem.DeviceName} ({oem.ModelNumber})")
            : _rt.DeviceModelName;
        String audioLabel = LumosAudioHal.ActiveProfile.DeviceLabel;
        if (String.IsNullOrWhiteSpace(audioLabel)) audioLabel = "Standard ALSA Audio";
        List<LumuiComponent> aboutItems =
        [
            StatItem("dev_model", "Device", phoneDisplay, LumuiDesignTokens.Glyphs.Mobile),
            StatItem("dev_os", "OS", "LUMOS 1.0", LumuiDesignTokens.Glyphs.Microchip),
            StatItem("dev_disp", "Display", $"{fb.Width} × {fb.Height}  ·  {_rt.AvgFps:F0} FPS", LumuiDesignTokens.Glyphs.Display),
            StatItem("dev_gfx", "Graphics", fb.RenderBackend.Info.DisplaySummary, LumuiDesignTokens.Glyphs.Microchip),
            StatItem("dev_ram", "Memory", $"{_rt.UsedRamMb} / {_rt.TotalRamMb} MB", LumuiDesignTokens.Glyphs.Memory),
            StatItem("dev_disk", "Storage", $"{LiteShellRuntime.FormatStorageSize(_rt.FreeStorageBytes)} available of {LiteShellRuntime.FormatStorageSize(_rt.TotalStorageBytes)}", LumuiDesignTokens.Glyphs.HardDrive),
            StatItem("dev_audio", "Audio", audioLabel, LumuiDesignTokens.Glyphs.Broadcast)
        ];
        if (!String.IsNullOrWhiteSpace(oem.CarrierName))
        {
            aboutItems.Add(StatItem("dev_carrier", "Mobile operator", oem.CarrierName, LumuiDesignTokens.Glyphs.Wifi));
        }

        if (oem.HasAnyCustomization)
        {
            String oemSummary = oem.OemAccent is { } oa ? $"Active ({oa.DisplayName} accent)" : "Active";
            aboutItems.Add(StatItem("dev_oem", "Device customization", oemSummary, LumuiDesignTokens.Glyphs.Palette));
        }

        LumuiSurfaceDocument doc = new()
        {
            AppId = "settings",
            SurfaceId = "settings.about",
            Title = "About",
            Pages =
            [
                new LumuiPage
                {
                    Id = "about",
                    Title = "About",
                    Regions =
                    [
                        new LumuiRegion
                        {
                            Id = "device_info",
                            Kind = "section",
                            Label = "Device",
                            Items = [.. aboutItems]
                        }
                    ]
                }
            ]
        };

        _lumui.BindFrame(fb, hits, y, clipBot, _scrollPx, MapAction, clipTopOverride: barH, preContentHeight: y - startY);
        _lumui.RenderSurface(doc);
        _lastPageContentH = _lumui.LastContentHeight;
        _lastPageViewH = _lumui.LastViewportHeight;

        ReadOnlySpan<LumuiAppBarItem> bar =
        [
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Refresh, "Reboot", LiteAction.PowerAction, Param: 1),
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.PowerOff, "Power off", LiteAction.PowerAction, Param: 2, IsDanger: true)
        ];
        LumuiChrome.DrawBottomAppBar(fb, hits, th, navH, bar);
    }

    // =========================================================================
    // ACTION HANDLING
    // =========================================================================
    public Boolean HandleAction(HitBox hit)
    {
        if (_contextMenu is not null)
        {
            String? targetQa = _contextTargetQaId;
            _contextMenu = null;
            _contextTargetQaId = null;
            if (hit.Action == LiteAction.ContextMenuSelect)
            {
                if (String.Equals(hit.StrParam, "unpin", StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(targetQa))
                {
                    _rt.QuickActions.Unpin(targetQa);
                }
                else if (String.Equals(hit.StrParam, "reset", StringComparison.OrdinalIgnoreCase))
                {
                    _rt.QuickActions.ResetDefaults();
                }
            }

            return true;
        }

        if (_confirm is not null)
        {
            if (hit.Action == LiteAction.ConfirmCancel)
            {
                _confirm = null;
                return true;
            }

            if (hit.Action == LiteAction.ConfirmAccept)
            {
                LumuiConfirmDialog d = _confirm;
                _confirm = null;
                ExecuteConfirmedAction(d);
                return true;
            }

            return true;
        }

        if (_lumui.TryHandleComboHit(hit))
        {
            return true;
        }

        // Selecting any real option automatically closes an expanded combobox
        Boolean wasComboOpen = _lumui.IsComboOpen;
        if (wasComboOpen)
        {
            _lumui.CloseComboIfOpen();
        }

        switch (hit.Action)
        {
            case LiteAction.SettingsNavigate:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    if (hit.StrParam.StartsWith("pres_pack:", StringComparison.Ordinal))
                    {
                        String packId = hit.StrParam[10..];
                        LumosPresentationRegistry.SetActivePack(packId, clearOverrides: true);
                        LiteUiPrimitives.RefreshAccentCatalog();
                        _rt.ShowAppToast("settings", "Presentation", $"Applied {LumosPresentationRegistry.Current.Pack.Name}");
                    }
                    else if (hit.StrParam.StartsWith("pres_slot:", StringComparison.Ordinal))
                    {
                        String rest = hit.StrParam[10..];
                        Int32 sep = rest.IndexOf(':');
                        if (sep > 0 && sep + 1 < rest.Length &&
                            LumosPresentationRegistry.TryParseSlotKey(rest[..sep], out LumosPresentationSlot slot))
                        {
                            String variantId = rest[(sep + 1)..];
                            LumosPresentationRegistry.SetSlotOverride(slot, variantId);
                            IReadOnlyList<LumosComponentVariant> vars = LumosPresentationRegistry.GetVariantsForSlot(slot);
                            String vName = variantId;
                            for (Int32 vi = 0; vi < vars.Count; vi++)
                            {
                                if (vars[vi].Id.Equals(variantId, StringComparison.OrdinalIgnoreCase)) { vName = vars[vi].Name; break; }
                            }

                            _rt.ShowAppToast("settings", LumosPresentationRegistry.GetSlotDisplayName(slot), vName);
                        }
                    }
                    else if (hit.StrParam.StartsWith("pres_toggle:", StringComparison.Ordinal))
                    {
                        String sid = hit.StrParam[12..];
                        Boolean cur = String.Equals(LumosPresentationRegistry.GetPackSetting(sid, "false"), "true", StringComparison.OrdinalIgnoreCase);
                        LumosPresentationRegistry.SetPackSetting(sid, cur ? "false" : "true");
                    }
                    else if (hit.StrParam.StartsWith("pres_combo:", StringComparison.Ordinal))
                    {
                        String cid = hit.StrParam[11..];
                        _openPersChoiceId = String.Equals(_openPersChoiceId, cid, StringComparison.OrdinalIgnoreCase) ? null : cid;
                    }
                    else if (hit.StrParam.StartsWith("pres_choice:", StringComparison.Ordinal))
                    {
                        String rest = hit.StrParam[12..];
                        Int32 sep = rest.IndexOf(':');
                        if (sep > 0 && sep + 1 < rest.Length)
                        {
                            LumosPresentationRegistry.SetPackSetting(rest[..sep], rest[(sep + 1)..]);
                            _openPersChoiceId = null;
                            _rt.ShowAppToast("settings", "Personalization", "Saved");
                        }
                    }
                    else if (hit.StrParam.StartsWith("wall_set:", StringComparison.Ordinal))
                    {
                        String targetWall = hit.StrParam[9..];
                        _rt.SetHomeWallpaperPath(targetWall, showToast: true);
                    }
                    else if (hit.StrParam.StartsWith("sideload_toggle:", StringComparison.Ordinal))
                    {
                        String srcId = hit.StrParam[16..].Trim().ToLowerInvariant();
                        Boolean next = !LumosSideloadPolicyStore.IsSourceAllowed(srcId);
                        LumosSideloadPolicyStore.SetSourceAllowed(srcId, next);
                        _rt.ShowAppToast("settings", "Install unknown apps", next ? $"Allowed from {srcId}" : $"Blocked from {srcId}");
                    }
                    else if (hit.StrParam == "pres_reset_aura_home")
                    {
                        _rt.AuraLayout.ResetToDefaults();
                        _rt.SetHomeWallpaperPath(String.Empty, showToast: false);
                        LumosPresentationRegistry.SetPackSetting("aura.dock_left", "messenger");
                        LumosPresentationRegistry.SetPackSetting("aura.dock_right", "mail");
                        _openPersChoiceId = null;
                        _rt.ShowAppToast("settings", "Aura", "Home screen reset");
                    }
                    else if (hit.StrParam.StartsWith("pres_cycle:", StringComparison.Ordinal))
                    {
                        if (LumosPresentationRegistry.TryParseSlotKey(hit.StrParam[11..], out LumosPresentationSlot slot))
                        {
                            IReadOnlyList<LumosComponentVariant> vars = LumosPresentationRegistry.GetVariantsForSlot(slot);
                            if (vars.Count > 0)
                            {
                                String cur = LumosPresentationRegistry.GetEffectiveSlotStyle(slot);
                                Int32 idx = 0;
                                for (Int32 i = 0; i < vars.Count; i++)
                                {
                                    if (vars[i].Id.Equals(cur, StringComparison.OrdinalIgnoreCase)) { idx = (i + 1) % vars.Count; break; }
                                }

                                LumosPresentationRegistry.SetSlotOverride(slot, vars[idx].Id);
                                _rt.ShowAppToast("settings", LumosPresentationRegistry.GetSlotDisplayName(slot), vars[idx].Name);
                            }
                        }
                    }
                    else if (hit.StrParam == "pres_reset")
                    {
                        LumosPresentationRegistry.ResetOverrides();
                        _rt.ShowAppToast("settings", "Presentation", "Reset components to pack defaults");
                    }
                    else if (hit.StrParam == "loc_toggle")
                    {
                        Boolean next = !_rt.AppContext.Location.IsEnabled;
                        _rt.AppContext.Location.SetEnabled(next);
                        _rt.ShowAppToast("settings", "Location", next ? "Location enabled" : "Location disabled");
                    }
                    else if (hit.StrParam == "loc_refresh")
                    {
                        _rt.AppContext.Location.RequestRefresh();
                        _rt.ShowAppToast("settings", "Location", "Updating location...");
                    }
                    else
                    {
                        Navigate(hit.StrParam);
                    }
                }

                return true;
            case LiteAction.SettingsBack:
                OnHardwareBack();
                return true;
            case LiteAction.SettingsTab:
                NavigateToTabIndex(hit.Param);
                return true;
            case LiteAction.SettingsSelectPermApp:
                if (hit.Param >= 0 && hit.Param < PermissionApps.Length)
                {
                    _selectedPermAppId = PermissionApps[hit.Param].AppId;
                    _selectedPermAppName = PermissionApps[hit.Param].AppName;
                    _page = "perm_app";
                    _scrollPx = 0;
                }

                return true;
            case LiteAction.PermToggle:
                if (!String.IsNullOrEmpty(_selectedPermAppId))
                {
                    LumosPermission p = (LumosPermission)hit.Param;
                    Boolean cur = _rt.Permissions.IsGranted(_selectedPermAppId, p);
                    _rt.Permissions.SetGranted(_selectedPermAppId, p, !cur);
                }

                return true;
            case LiteAction.ToggleWifi:
                _rt.SetWifiEnabled(!_rt.WifiOn);
                if (_rt.WifiOn)
                {
                    LumosWifiManager.RequestScan();
                }

                _wifiSnap = LumosWifiManager.ReadSnapshot();
                return true;
            case LiteAction.ToggleBluetooth:
                _btSnap = LumosBluetoothManager.ReadSnapshot();
                LumosBluetoothManager.SetEnabled(!_btSnap.IsEnabled);
                _btSnap = LumosBluetoothManager.ReadSnapshot();
                return true;
            case LiteAction.BluetoothScan:
                LumosBluetoothManager.StartInquiryScanAsync();
                _btSnap = LumosBluetoothManager.ReadSnapshot();
                return true;
            case LiteAction.BluetoothConnect:
                if (!String.IsNullOrWhiteSpace(hit.StrParam))
                {
                    LumosBluetoothManager.ConnectDeviceAsync(hit.StrParam);
                    _btSnap = LumosBluetoothManager.ReadSnapshot();
                }

                return true;
            case LiteAction.BluetoothDisconnect:
                if (!String.IsNullOrWhiteSpace(hit.StrParam))
                {
                    LumosBluetoothManager.DisconnectDevice(hit.StrParam);
                    _btSnap = LumosBluetoothManager.ReadSnapshot();
                }

                return true;
            case LiteAction.BluetoothForget:
                if (!String.IsNullOrWhiteSpace(hit.StrParam))
                {
                    LumosBluetoothManager.ForgetDevice(hit.StrParam);
                    _btSnap = LumosBluetoothManager.ReadSnapshot();
                }

                return true;
            case LiteAction.WifiScan:
                LumosWifiManager.RequestScan();
                _wifiSnap = LumosWifiManager.ReadSnapshot();
                return true;
            case LiteAction.WifiSelectNetwork:
                if (hit.Param >= 0 && hit.Param < _wifiSnap.Networks.Count)
                {
                    WifiAccessPoint picked = _wifiSnap.Networks[hit.Param];
                    _wifiSelectedSsid = picked.Ssid;
                    _wifiSelectedSecured = picked.Secured;
                    (String savedSsid, String savedPsk) = LumosWifiManager.LoadSavedCredentials();
                    _wifiPassword = savedSsid.Equals(picked.Ssid, StringComparison.Ordinal) ? savedPsk : String.Empty;
                    _wifiShowPassword = false;
                    _wifiKeyboardOpen = false;
                    _page = "wifi_connect";
                    _scrollPx = 0;
                }

                return true;
            case LiteAction.WifiFocusPassword:
                _wifiKeyboardOpen = true;
                return true;
            case LiteAction.WifiBack:
                _wifiKeyboardOpen = false;
                _page = "wifi";
                _scrollPx = 0;
                return true;
            case LiteAction.WifiToggleShowPass:
                _wifiShowPassword = !_wifiShowPassword;
                return true;
            case LiteAction.WifiConnectSubmit:
                ConnectToSelectedWifi();
                return true;
            case LiteAction.WifiDisconnect:
                LumosWifiManager.RequestDisconnect();
                _wifiSnap = LumosWifiManager.ReadSnapshot();
                return true;
            case LiteAction.WifiForget:
                LumosWifiManager.ForgetSavedNetwork();
                _wifiSnap = LumosWifiManager.ReadSnapshot();
                return true;
            case LiteAction.SelectAudioOutput:
                _rt.SelectAudioOutput(hit.StrParam ?? LumosAudioOutputStore.OutputSpeaker);
                return true;
            case LiteAction.ToggleAudioOutput:
                _rt.CycleAudioOutput();
                return true;
            case LiteAction.SoundSelectChime:
                _selectedChimeIdx = Math.Clamp(hit.Param, 0, Chimes.Length - 1);
                SaveChimeSelection();
                return true;
            case LiteAction.SoundPlayChime:
                if (_chimeAudio.IsPlaying)
                {
                    _chimeAudio.Stop();
                }
                else if (File.Exists(Chimes[_selectedChimeIdx].File))
                {
                    _chimeAudio.StartWav(Chimes[_selectedChimeIdx].File, () => _rt.VolumePercent);
                }
                else
                {
                    _chimeAudio.StartTestChime(() => _rt.VolumePercent);
                }

                return true;
            case LiteAction.ToggleAutoRotate:
                _rt.SetAutoRotateEnabled(!_rt.AutoRotateEnabled);
                return true;
            case LiteAction.SetBrightnessPreset:
            {
                BrightnessPresetMode mode = (hit.StrParam ?? String.Empty).ToLowerInvariant() switch
                {
                    "low" => BrightnessPresetMode.Low,
                    "medium" => BrightnessPresetMode.Medium,
                    "high" => BrightnessPresetMode.High,
                    "very_high" => BrightnessPresetMode.VeryHigh,
                    "auto" => BrightnessPresetMode.Automatic,
                    _ => (BrightnessPresetMode)Math.Clamp(hit.Param, 0, 4)
                };
                _rt.SetBrightnessPreset(mode);
                return true;
            }
            case LiteAction.SetOrientation:
            {
                DisplayOrientation targetOri = (hit.StrParam ?? String.Empty).ToLowerInvariant() switch
                {
                    "landscape_left" => DisplayOrientation.LandscapeLeft90,
                    "landscape_right" => DisplayOrientation.LandscapeRight270,
                    _ => hit.Param switch
                    {
                        1 => DisplayOrientation.LandscapeLeft90,
                        2 => DisplayOrientation.LandscapeRight270,
                        _ => DisplayOrientation.Portrait0
                    }
                };
                _rt.SetManualOrientation(targetOri);
                return true;
            }
            case LiteAction.SleepTimeoutCycle:
                _sleepTimeoutIdx = Math.Clamp(hit.Param, 0, SleepTimeouts.Length - 1);
                SaveSleepTimeout();
                return true;
            case LiteAction.SettingsStorageClearCache:
                ClearStorageCache();
                return true;
            case LiteAction.SetBatterySaverThreshold:
                if (Int32.TryParse(hit.StrParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 threshPct))
                {
                    _rt.SetBatterySaverThresholdPercent(threshPct);
                }

                return true;
            case LiteAction.QuickActionTogglePin:
                if (!String.IsNullOrEmpty(hit.StrParam) && !_rt.QuickActions.TogglePin(hit.StrParam))
                {
                    _rt.ShowSystemToast("Quick actions full");
                }

                return true;
            case LiteAction.QuickActionMove:
                if (!String.IsNullOrEmpty(hit.StrParam)) _rt.QuickActions.MovePinned(hit.StrParam, hit.Param);
                return true;
            case LiteAction.QuickActionReset:
                _confirm = new LumuiConfirmDialog(
                    "Reset quick actions?",
                    "Restores the default 6 quick actions.",
                    "Reset",
                    LumuiDesignTokens.Glyphs.Refresh,
                    IsDanger: false,
                    LiteAction.QuickActionReset);
                return true;
            case LiteAction.PinToggle:
                if (!_rt.PinEnabled && !LumosPasscodeStore.HasPin())
                {
                    _pinStage = 0;
                    _pinFirst = String.Empty;
                    _pinEntry = String.Empty;
                    _pinFeedback = String.Empty;
                    _page = "pin_change";
                }
                else
                {
                    _rt.SetPinEnabled(!_rt.PinEnabled);
                }

                return true;
            case LiteAction.SetPinGrace:
                if (!String.IsNullOrEmpty(hit.StrParam) && Int32.TryParse(hit.StrParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 graceSec))
                {
                    _rt.SetPinGraceSeconds(graceSec);
                    return true;
                }

                return false;
            case LiteAction.PinOpenChange:
                _pinStage = 0;
                _pinFirst = String.Empty;
                _pinEntry = String.Empty;
                _pinFeedback = String.Empty;
                _page = "pin_change";
                return true;
            case LiteAction.PinChangeCancel:
                _page = "lockscreen";
                return true;
            case LiteAction.PinChangeDigit:
                HandlePinChangeKey(hit.StrParam ?? String.Empty);
                return true;
            case LiteAction.ClockToggle24h:
                LumosClockSettings.SetUse24Hour(!LumosClockSettings.Use24Hour);
                return true;
            case LiteAction.ClockSelectTz:
                if (!String.IsNullOrEmpty(hit.StrParam) && Int32.TryParse(hit.StrParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tzMin))
                {
                    LumosClockSettings.SetTimezoneOffset(tzMin);
                }

                return true;
            case LiteAction.ClockAdjustMinutes:
                LumosClockSettings.AdjustManualMinutes(hit.Param);
                return true;
            case LiteAction.CycleNavBarMode:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    _rt.SetNavBarModeFromId(hit.StrParam);
                    return true;
                }

                return false;
            case LiteAction.CycleLang:
                if (!String.IsNullOrEmpty(hit.StrParam) && Int32.TryParse(hit.StrParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 li))
                {
                    _rt.SetLanguageByIndex(li);
                    return true;
                }

                return false;
            case LiteAction.PowerAction:
                if (hit.Param == 1)
                {
                    _confirm = new LumuiConfirmDialog(
                        "Reboot phone?",
                        "Closes open apps and restarts LUMOS.",
                        "Reboot",
                        LumuiDesignTokens.Glyphs.Refresh,
                        IsDanger: false,
                        LiteAction.PowerAction,
                        ConfirmParam: 1);
                    return true;
                }

                if (hit.Param == 2)
                {
                    _confirm = new LumuiConfirmDialog(
                        "Power off?",
                        "Shuts down this device.",
                        "Power off",
                        LumuiDesignTokens.Glyphs.PowerOff,
                        IsDanger: true,
                        LiteAction.PowerAction,
                        ConfirmParam: 2);
                    return true;
                }

                return false;
            case LiteAction.KeyChar:
                if (_page == "wifi_connect" && _wifiPassword.Length < 63)
                {
                    _wifiPassword += (Char)hit.Param;
                    return true;
                }

                return false;
            case LiteAction.KeyBackspace:
                if (_page == "wifi_connect" && _wifiPassword.Length > 0)
                {
                    _wifiPassword = _wifiPassword[..^1];
                    return true;
                }

                return false;
            case LiteAction.KeyEnter:
                if (_page == "wifi_connect")
                {
                    ConnectToSelectedWifi();
                    return true;
                }

                return false;
            case LiteAction.LaunchApp:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    _rt.RequestLaunchApp(hit.StrParam);
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private void ExecuteConfirmedAction(LumuiConfirmDialog d)
    {
        if (d.ConfirmAction == LiteAction.QuickActionReset)
        {
            _rt.QuickActions.ResetDefaults();
        }
        else if (d.ConfirmAction == LiteAction.PowerAction)
        {
            _rt.ExecuteSystemPowerAction(d.ConfirmParam);
        }
    }

    private void HandlePinChangeKey(String key)
    {
        _pinFeedback = String.Empty;
        if (key == "B")
        {
            if (_pinEntry.Length > 0) _pinEntry = _pinEntry[..^1];
            return;
        }

        if (key == "OK")
        {
            if (_pinEntry.Length < LumosPasscodeStore.MinPinLength) return;
            if (_pinStage == 0)
            {
                _pinFirst = _pinEntry;
                _pinEntry = String.Empty;
                _pinStage = 1;
            }
            else if (_pinEntry == _pinFirst)
            {
                LumosPasscodeStore.SavePin(_pinEntry);
                _rt.SetPinEnabled(true);
                _rt.ShowSystemToast("Pin updated");
                _page = "lockscreen";
            }
            else
            {
                _pinFeedback = "Pins do not match";
                _pinEntry = String.Empty;
                _pinStage = 0;
            }

            return;
        }

        if (_pinEntry.Length < LumosPasscodeStore.MaxPinLength && key.Length == 1 && key[0] >= '0' && key[0] <= '9')
        {
            _pinEntry += key;
        }
    }

    private void ConnectToSelectedWifi()
    {
        LumosWifiManager.RequestConnect(_wifiSelectedSsid, _wifiPassword, saveCredentials: true);
        LumosTimelineStore.AppendEvent("settings:2", "Wi-Fi", _wifiSelectedSsid, "Connecting to network");
        _wifiKeyboardOpen = false;
        _wifiSnap = LumosWifiManager.ReadSnapshot();
        _page = "wifi";
        _scrollPx = 0;
    }

    private (LiteAction Action, Int32 Param, String? StrParam) MapAction(String actionId)
    {
        if (actionId.StartsWith("nav:", StringComparison.Ordinal))
        {
            return (LiteAction.SettingsNavigate, 0, actionId[4..]);
        }

        if (actionId == "pres_pack")
        {
            return (LiteAction.SettingsNavigate, 1, null);
        }

        if (actionId == "pres_set_slot")
        {
            return (LiteAction.SettingsNavigate, 2, null);
        }

        if (actionId.StartsWith("pres_cycle:", StringComparison.Ordinal) || actionId is "pres_reset" or "loc_refresh" or "loc_toggle")
        {
            return (LiteAction.SettingsNavigate, 0, actionId);
        }

        if (actionId.StartsWith("wifi_pick:", StringComparison.Ordinal) &&
            Int32.TryParse(actionId[10..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 wi))
        {
            return (LiteAction.WifiSelectNetwork, wi, null);
        }

        if (actionId.StartsWith("bt_connect:", StringComparison.Ordinal))
        {
            return (LiteAction.BluetoothConnect, 0, actionId[11..]);
        }

        if (actionId.StartsWith("bt_disconnect:", StringComparison.Ordinal))
        {
            return (LiteAction.BluetoothDisconnect, 0, actionId[14..]);
        }

        if (actionId.StartsWith("bt_forget:", StringComparison.Ordinal))
        {
            return (LiteAction.BluetoothForget, 0, actionId[10..]);
        }

        if (actionId.StartsWith("perm_toggle:", StringComparison.Ordinal) &&
            Int32.TryParse(actionId[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pi))
        {
            return (LiteAction.PermToggle, pi, _selectedPermAppId);
        }

        return actionId switch
        {
            "toggle_wifi" => (LiteAction.ToggleWifi, 0, null),
            "toggle_bt" => (LiteAction.ToggleBluetooth, 0, null),
            "select_audio_out" => (LiteAction.SelectAudioOutput, 0, null),
            "set_audio_out" => (LiteAction.ToggleAudioOutput, 0, null),
            "set_chime" => (LiteAction.SoundSelectChime, 0, null),
            "toggle_cap_glow" => (LiteAction.ToggleCapGlow, 0, null),
            "toggle_auto_rotate" => (LiteAction.ToggleAutoRotate, 0, null),
            "set_brightness_preset" => (LiteAction.SetBrightnessPreset, 0, null),
            "set_orientation" => (LiteAction.SetOrientation, 0, null),
            "toggle_motion" => (LiteAction.ToggleReducedMotion, 0, null),
            "set_timeout" => (LiteAction.SleepTimeoutCycle, 0, null),
            "toggle_saver" => (LiteAction.ToggleSaver, 0, null),
            "set_saver_threshold" => (LiteAction.SetBatterySaverThreshold, 0, null),
            "toggle_pin" => (LiteAction.PinToggle, 0, null),
            "set_pin_grace" => (LiteAction.SetPinGrace, 0, null),
            "open_pin_change" => (LiteAction.PinOpenChange, 0, null),
            "open_photos" => (LiteAction.LaunchApp, 0, "photos"),
            "open_maps" => (LiteAction.LaunchApp, 0, "maps"),
            "set_nav_mode" => (LiteAction.CycleNavBarMode, 0, null),
            "toggle_24h" => (LiteAction.ClockToggle24h, 0, null),
            "set_tz" => (LiteAction.ClockSelectTz, 0, null),
            "set_lang" => (LiteAction.CycleLang, 0, null),
            _ => (LiteAction.None, 0, null)
        };
    }

    private static LumuiComponent DetailItem(String id, String label, String subtitle, Int32 glyph, String actionId, String? tone = null) => new()
    {
        Id = id,
        Kind = "detailOption",
        Label = label,
        Description = subtitle,
        Icon = GlyphHex(glyph),
        ActionId = actionId,
        Tone = tone
    };

    private static LumuiComponent StatItem(String id, String label, String value, Int32 glyph) => new()
    {
        Id = id,
        Kind = "valueDisplay",
        Label = label,
        StringValue = value,
        Icon = GlyphHex(glyph)
    };

    private static String GlyphHex(Int32 codepoint) => $"0x{codepoint:X4}";

    private static String ShortPermissionTitle(LumosPermission p) => p switch
    {
        LumosPermission.HardwareCamera => "Camera",
        LumosPermission.HardwareAudio => "Audio",
        LumosPermission.HardwareFmRadio => "FM tuner",
        LumosPermission.HardwareNetwork => "Network",
        LumosPermission.StorageMedia => "Photos & media",
        LumosPermission.StorageFiles => "Files",
        LumosPermission.SystemPackages => "Packages",
        LumosPermission.SystemProcessControl => "System shell",
        _ => p.ToString()
    };

    private static String ShortPermissionSubtitle(LumosPermission p) => p switch
    {
        LumosPermission.HardwareCamera => "Rear and front lenses",
        LumosPermission.HardwareAudio => "Speaker and headphones",
        LumosPermission.HardwareFmRadio => "FM radio receiver",
        LumosPermission.HardwareNetwork => "Wi-Fi and internet",
        LumosPermission.StorageMedia => "Read and save media",
        LumosPermission.StorageFiles => "Device storage folders",
        LumosPermission.SystemPackages => "Install and remove apps",
        LumosPermission.SystemProcessControl => "Run shell commands",
        _ => String.Empty
    };

    private void LoadSleepTimeout()
    {
        try
        {
            const String p = "/data/lumos/sleep_timeout";
            if (File.Exists(p))
            {
                String raw = File.ReadAllText(p, Encoding.UTF8).Trim();
                for (Int32 i = 0; i < SleepTimeouts.Length; i++)
                {
                    if (SleepTimeouts[i].Id == raw) { _sleepTimeoutIdx = i; break; }
                }
            }
        }
        catch { }
    }

    private void SaveSleepTimeout()
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText("/data/lumos/sleep_timeout", SleepTimeouts[_sleepTimeoutIdx].Id);
        }
        catch { }
    }

    private void LoadChimeSelection()
    {
        try
        {
            const String p = "/data/lumos/chime_idx";
            if (File.Exists(p) && Int32.TryParse(File.ReadAllText(p, Encoding.UTF8).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 idx))
            {
                _selectedChimeIdx = Math.Clamp(idx, 0, Chimes.Length - 1);
            }
        }
        catch { }
    }

    private void SaveChimeSelection()
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText("/data/lumos/chime_idx", _selectedChimeIdx.ToString(CultureInfo.InvariantCulture));
        }
        catch { }
    }

    public void Dispose()
    {
        _chimeAudio.Dispose();
    }
}
