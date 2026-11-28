using LUMOS.UI;

namespace LUMOS.Sdk;

public enum LiteAction
{
    None = 0,
    GotoPlane,
    LaunchApp,
    CloseApp,
    ToggleDark,
    SetDarkMode,
    ToggleSaver,
    SetBatterySaverThreshold,
    ToggleWifi,
    ToggleBluetooth,
    ToggleLocation,
    BluetoothScan,
    BluetoothConnect,
    BluetoothDisconnect,
    BluetoothForget,
    ToggleCapGlow,
    ToggleAudioOutput,
    SelectAudioOutput,
    ToggleScreenTorch,
    CycleNavBarMode,
    SetAccent,
    CycleAccent,
    SetTextSize,
    ToggleReducedMotion,
    ToggleWp7StartGutter,
    CycleLang,
    LockSleep,
    Unlock,
    KillTask,
    KillAllTasks,
    ResumeTask,
    TasksPrev,
    TasksNext,
    OpenLetterJump,
    SelectJumpLetter,
    CloseLetterJump,
    OpenQuickActionsCustomizer,
    QuickActionTogglePin,
    QuickActionMove,
    QuickActionReset,
    DismissToast,
    OpenToastApp,
    KeyChar,
    KeyBackspace,
    KeyEnter,
    KeyToggleShift,
    KeyToggleSymbols,
    KeySuggestion,
    ToggleKeyboard,
    ClearSearch,
    SearchFocusInput,
    FmPower,
    FmSeekDown,
    FmStepDown,
    FmStepUp,
    FmSeekUp,
    FmSpeaker,
    FmOverride,
    FmPreset,
    FmToggleFavorite,
    StoreTab,
    StoreInstall,
    StoreRemove,
    StoreSearch,
    CalcKey,
    FileOpen,
    FileUp,
    FileCategory,
    FileCloseViewer,
    TermQuick,
    TermHistoryPrev,
    NotesNew,
    NotesOpen,
    NotesBack,
    NotesSave,
    NotesDelete,
    NotesFocusField,
    MusicPlayStop,
    MusicPrev,
    MusicNext,
    MusicToggleRepeat,
    MusicSelectTrack,
    PhotosTab,
    PhotosOpenItem,
    PhotosPrevItem,
    PhotosNextItem,
    PhotosToggleZoom,
    PhotosSetHero,
    PhotosCloseViewer,
    ClockTab,
    ClockSwStartStop,
    ClockSwLap,
    ClockSwReset,
    ClockTimerPreset,
    ClockTimerStartStop,
    ClockTimerReset,
    WifiScan,
    WifiConnect,
    PermToggle,
    PermJumpSettings,
    SettingsTab,
    PinToggle,
    PinDigit,
    TimelineTap,
    TimelineDismiss,
    TimelineClearAll,
    PowerAction,
    BrowserFocusUrl,
    BrowserClearUrl,
    BrowserOpenLink,
    BrowserFocusFormInput,
    BrowserSubmitForm,
    BrowserBack,
    BrowserForward,
    BrowserReload,
    BrowserToggleBookmarks,
    BrowserToggleBookmark,
    BrowserOpenBookmark,
    BrowserRemoveBookmark,
    BrowserToggleTabs,
    BrowserNewTab,
    BrowserSelectTab,
    BrowserCloseTab,
    BrowserZoom,
    BrowserToggleOptions,
    CameraShutter,
    CameraFlip,
    CameraSetMode,
    CameraCycleFlash,
    CameraCycleTimer,
    CameraToggleGrid,
    CameraCycleAspect,
    CameraCycleEv,
    CameraTapFocus,
    CameraOpenGallery,
    CameraSelectProDial,
    CameraSetProValue,
    CameraResetProAuto,
    CameraToggleLenses,
    CameraSelectLens,
    CameraToggleHistogram,
    CameraToggleLevel,
    CameraBurst,
    ToggleAutoRotate,
    SetOrientation,
    ConfirmAccept,
    ConfirmCancel,
    SettingsNavigate,
    SettingsBack,
    SettingsSelectPermApp,
    WifiSelectNetwork,
    WifiFocusPassword,
    WifiToggleShowPass,
    WifiConnectSubmit,
    WifiDisconnect,
    WifiForget,
    WifiBack,
    PinOpenChange,
    PinChangeDigit,
    PinChangeCancel,
    SleepTimeoutCycle,
    SoundPlayChime,
    SoundSelectChime,
    ClockToggle24h,
    ClockSelectTz,
    ClockAdjustMinutes,
    ClockAlarmToggle,
    ClockAlarmOpenAdd,
    ClockAlarmAdjust,
    ClockAlarmSave,
    ClockAlarmDelete,
    ClockAlarmCancel,
    RadioToggleSettings,
    RadioToggleFavorite,
    StoreOpenDetail,
    StoreCloseDetail,
    PhotosToggleInfo,
    PhotosOpenCamera,
    CalcToggleHistory,
    CalcClearHistory,
    FileToggleInfo,
    FileDeleteRequest,
    FileDeleteConfirm,
    TermClear,
    StartTileResize,
    StartTileUnpin,
    StartEditDone,
    ContextMenuSelect,
    ContextMenuDismiss,
    AppBarToggleOverflow,
    AppBarMenuSelect,
    KeyToggleAccents,
    BrowserHome,
    BrowserToggleOverflow,
    BrowserMenuAction,
    CalendarPrevMonth,
    CalendarNextMonth,
    CalendarSelectDay,
    CalendarToday,
    CalendarAddEvent,
    CalendarRefreshFeed,
    CalendarOpenEdition,
    CompassTab,
    CompassTogglePause,
    CompassZeroLevel,
    CompassRefresh,
    PeopleTab,
    PeopleFocusSearch,
    PeopleClearSearch,
    PeopleSelect,
    PeopleBack,
    PeopleNew,
    PeopleEdit,
    PeopleFocusField,
    PeopleSave,
    PeopleToggleFavorite,
    PeopleDeleteRequest,
    RecorderTab,
    RecorderToggleRecord,
    RecorderStopSave,
    RecorderDiscard,
    RecorderCycleGain,
    RecorderSelectMic,
    RecorderSelect,
    RecorderTogglePlay,
    RecorderRenameStart,
    RecorderRenameFocus,
    RecorderRenameCommit,
    RecorderRenameCancel,
    RecorderDeleteRequest,
    RecorderToggleOutput,
    RecorderRefresh,
    WeatherTab,
    WeatherRefresh,
    WeatherToggleUnit,
    WeatherOpenCities,
    WeatherCloseCities,
    WeatherSelectCity,
    WeatherRemoveCity,
    WeatherFocusSearch,
    WeatherSubmitSearch,
    WeatherPickSearchResult,
    MapsZoomIn,
    MapsZoomOut,
    MapsOpenSearch,
    MapsOpenPlaces,
    MapsCloseOverlay,
    MapsFocusSearch,
    MapsSubmitSearch,
    MapsPickResult,
    MapsSelectPin,
    MapsDropPin,
    MapsDeletePin,
    MapsToggleCompass,
    MapsCenterLocation,
    MapsClearCache,
    MapsRetry,
    CalcTab,
    CalcSciFunc,
    CalcToggleDegRad,
    CalcConvCategory,
    CalcConvFromUnit,
    CalcConvToUnit,
    CalcConvSwap,
    CalcConvKey,
    TasksTab,
    TasksFilterCat,
    TasksToggleDone,
    TasksTogglePriority,
    TasksNew,
    TasksEdit,
    TasksBack,
    TasksFocusField,
    TasksSetDraftCat,
    TasksToggleDraftPriority,
    TasksSave,
    TasksDeleteRequest,
    TasksClearCompleted,
    CycleBrightnessPreset,
    SetBrightnessPreset,
    SettingsStorageClearCache,
    BatteryOpenSettings,
    BrowserProceedInsecure,
    BrowserFocusSearch,
    BrowserStop,
    BrowserToggleHistory,
    BrowserOpenHistory,
    BrowserClearHistory,
    BrowserToggleFind,
    BrowserFindNext,
    BrowserFindPrev,
    BrowserFindClose,
    BrowserToggleSiteInfo,
    BrowserToggleDarkWeb,
    BrowserPinToStart,
    BrowserCopyUrl,
    BrowserClearData,
    BrowserCloseAllTabs,
    BrowserJsDialogAction,
    BrowserPickSuggestion,
    BrowserGoUrl,
    BrowserZoomReset,
    SplitEnter,
    SplitExit,
    SplitSwap,
    SplitToggleLayout,
    SplitExpandPane,
    SplitResetRatio,
    SplitOpenPicker,
    SplitPickApp,
    SplitClosePicker,
    ShadeClose,
    ShadeOpenTimeline,
    ShadeNotificationTap,
    ShadeNotificationDismiss,
    ShadeNotificationClearAll,
    StartOpenPinPicker,
    StartClosePinPicker,
    StartPinPickerSelect,
    StartGotoPage,
    StartTileSettings,
    StartTileSettingsClose,
    StartTileSettingsTogglePhoto,
    StartTileSettingsCycle,
    StartTileSettingsReset,
    StartTileSettingsFocusUrl,
    StartTileSettingsClearUrl,
    StartTileSettingsPickUrl,
    StartTileSettingsWebRefresh,
    StartTileSettingsRefreshNow,
    CalendarFocusField,
    CalendarPickTimePreset,
    CalendarEditEvent,
    CalendarDeleteEvent,
    CalendarOpenMeetingUrl,
    BrowserSelectionCopy,
    BrowserSelectionExpand,
    BrowserSelectionSelectAll,
    BrowserSelectionSearch,
    BrowserSelectionOpenLink,
    BrowserSelectionCopyLink,
    BrowserSelectionPaste,
    BrowserSelectionDismiss,
    AllAppsSearchFocus,
    AllAppsSearchClose,
    SetPinGrace,
    LumuiComboToggle,
    AuraSelectPage,
    // Messenger app actions
    MsgTab,
    MsgSelectThread,
    MsgBack,
    MsgFocusInput,
    MsgSend,
    MsgNewChat,
    MsgStartNewChat,
    MsgFocusField,
    MsgSaveAccount,
    MsgConnectToggle,
    MsgToggleE2ee,
    MsgVerifyKey,
    MsgDeleteThread,
    // Video app actions
    VideoSelectItem,
    VideoBack,
    VideoPlayPause,
    VideoSeekBack,
    VideoSeekForward,
    VideoSeekRatio,
    VideoCycleSpeed,
    VideoCycleAspect,
    VideoToggleControls,
    VideoToggleFullscreen,
    VideoPrev,
    VideoNext,
    VideoRefresh,
    // Mail app actions
    MailTab,
    MailSelectFolder,
    MailSelectMessage,
    MailBack,
    MailCompose,
    MailReply,
    MailForward,
    MailToggleStar,
    MailToggleRead,
    MailDeleteMessage,
    MailFocusField,
    MailSendMessage,
    MailSaveDraft,
    MailSyncNow,
    MailAddAccount,
    MailSelectAccount,
    MailSaveAccount,
    MailDeleteAccount,
    StoreSettings
}

public enum BrightnessPresetMode
{
    Low = 0,
    Medium = 1,
    High = 2,
    VeryHigh = 3,
    Automatic = 4,
    Manual = 5
}

public sealed class KeyboardInteractionState
{
    public Boolean HasPressedKey { get; set; }
    public Int32 KeyX { get; set; }
    public Int32 KeyY { get; set; }
    public Int32 KeyW { get; set; }
    public Int32 KeyH { get; set; }
    public LiteAction KeyAction { get; set; }
    public Char KeyChar { get; set; }
    public String KeyLabel { get; set; } = String.Empty;
    public Boolean IsAltPopupOpen { get; set; }
    public Char[] AltChars { get; set; } = [];
    public Int32 AltSelectedIdx { get; set; }
    public Int32 AltStripX { get; set; }
    public Int32 AltStripY { get; set; }
    public Int32 AltCellW { get; set; }
    public Int32 AltStripH { get; set; }

    public void Clear()
    {
        HasPressedKey = false;
        KeyAction = LiteAction.None;
        KeyChar = '\0';
        KeyLabel = String.Empty;
        IsAltPopupOpen = false;
        AltChars = [];
        AltSelectedIdx = 0;
    }
}

public readonly record struct HitBox(
    Int32 X,
    Int32 Y,
    Int32 W,
    Int32 H,
    LiteAction Action,
    Int32 Param = 0,
    String? StrParam = null);

public readonly record struct LiteTheme(
    Boolean IsDark,
    UInt32 Bg,
    UInt32 Surface,
    UInt32 Surface2,
    UInt32 Ink,
    UInt32 Ink2,
    UInt32 Hairline,
    UInt32 Accent,
    UInt32 Warn,
    UInt32 Danger,
    UInt32 Ok)
{
    /// <summary>
    /// High-contrast accent ink for kickers, links, and icons on dark surfaces (WCAG AA+ on #0B0D12/#141820).
    /// </summary>
    public UInt32 InkAccent
    {
        get
        {
            if (!IsDark) return Accent;
            Int32 r = Math.Min(255, (Int32)((Accent >> 16) & 0xFF) + 58);
            Int32 g = Math.Min(255, (Int32)((Accent >> 8) & 0xFF) + 46);
            Int32 b = Math.Min(255, (Int32)(Accent & 0xFF) + 54);
            return 0xFF000000U | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)b;
        }
    }
}

public sealed class LiteUiPrimitives
{
    // Driven directly from LUMOS.UI.WpoThemeCatalog (single source of truth across LUMOS OS!)
    public static UInt32[] Accents { get; private set; } = BuildLumuiAccentRgb();

    public static String[] AccentNames { get; private set; } = BuildLumuiAccentNames();

    public static void RefreshAccentCatalog()
    {
        WpoThemeCatalog.RefreshFromActivePresentation();
        Accents = BuildLumuiAccentRgb();
        AccentNames = BuildLumuiAccentNames();
    }

    public static Int32 FindAccentIndex(String? accentId)
    {
        IReadOnlyList<WpoAccentOption> list = WpoThemeCatalog.Accents;
        if (list.Count == 0 || String.IsNullOrWhiteSpace(accentId)) return 0;
        WpoAccentOption resolved = WpoThemeCatalog.FindAccent(accentId);
        for (Int32 i = 0; i < list.Count; i++)
        {
            if (String.Equals(list[i].Id, resolved.Id, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }

    private static UInt32[] BuildLumuiAccentRgb()
    {
        IReadOnlyList<WpoAccentOption> list = WpoThemeCatalog.Accents;
        UInt32[] arr = new UInt32[list.Count];
        for (Int32 i = 0; i < list.Count; i++)
        {
            arr[i] = LumuiFramebufferFrontend.ParseHex(list[i].SwatchHex, 0xD10878U) & 0x00FFFFFFU;
        }

        return arr;
    }

    private static String[] BuildLumuiAccentNames()
    {
        IReadOnlyList<WpoAccentOption> list = WpoThemeCatalog.Accents;
        String[] arr = new String[list.Count];
        for (Int32 i = 0; i < list.Count; i++)
        {
            arr[i] = list[i].DisplayName;
        }

        return arr;
    }

    public static readonly String[] LangCodes = ["en", "nl", "de", "fr", "es"];
    public static readonly String[] LangNames = ["English", "Nederlands", "Deutsch", "Français", "Español"];

    // 5 complete keyboard layers: 0=abc, 1=ABC, 2=&123, 3=#+=, 4=Accents (éèëäöüñç...)
    private static readonly String[][] KbLayers =
    [
        ["qwertyuiop", "asdfghjkl", "zxcvbnm"],
        ["QWERTYUIOP", "ASDFGHJKL", "ZXCVBNM"],
        ["1234567890", "@#$%&-+()", "*\"':;!?"],
        ["~`|\\^={}[]", "<>_/.,:;+-", "€£¥°§¶©"],
        ["éèêëáàâäãå", "íìîïóòôöõ", "úùûüñçß"]
    ];

    public static LiteTheme ResolveTheme(Boolean isDark, Int32 accentIdx)
    {
        IReadOnlyList<WpoAccentOption> catalog = WpoThemeCatalog.Accents;
        String? accentId = catalog.Count > 0 ? catalog[Math.Clamp(accentIdx, 0, catalog.Count - 1)].Id : null;
        WpoThemePalette palette = WpoThemeCatalog.Resolve(
            isDark ? WpoAppearanceMode.Dark : WpoAppearanceMode.Light,
            accentId,
            highContrast: false);
        return LumuiFramebufferFrontend.FromLumuiPalette(palette);
    }

    public static Int32 IconForApp(String id)
    {
        String low = id.ToLowerInvariant();
        if (low is "settings:4" or "settings:7" or "settings:battery" or "battery") return 0xF240; // battery-full
        if (low is "settings:2" or "settings:wifi") return 0xF1EB; // wifi
        Int32 colon = low.IndexOf(':');
        if (colon > 0) low = low[..colon];
        return low switch
        {
            "browser" => 0xF0AC,    // globe
            "calendar" => 0xF073,   // calendar-days
            "store" or "marketplace" => 0xF290, // shopping-bag
            "radio" => 0xF519,      // broadcast-tower
            "settings" => 0xF013,   // gear
            "files" => 0xF07B,      // folder
            "terminal" => 0xF120,   // terminal
            "notes" => 0xF249,      // sticky-note
            "calculator" => 0xF1EC, // calculator
            "clock" => 0xF017,      // clock
            "music" => 0xF001,      // music
            "photos" => 0xF03E,     // image
            "camera" => 0xF030,     // camera
            "compass" => 0xF14E,    // compass
            "people" => 0xF2B9,     // address-book
            "recorder" => 0xF130,   // microphone
            "weather" => 0xF6C4,    // cloud-sun
            "maps" => 0xF279,       // map
            "tasks" => 0xF0AE,      // list-check
            "messenger" => 0xF086,  // comments
            "video" => 0xF008,      // film
            "mail" => 0xF0E0,       // envelope
            "lumos" or "system" => 0xF0EB,
            _ => 0xF135
        };
    }

    /// <summary>
    /// Converts RGB to HSL (H in [0, 360), S in [0, 1], L in [0, 1]).
    /// </summary>
    private static void RgbToHsl(UInt32 argb, out Single h, out Single s, out Single l)
    {
        Single r = ((argb >> 16) & 0xFFU) / 255.0f;
        Single g = ((argb >> 8) & 0xFFU) / 255.0f;
        Single b = (argb & 0xFFU) / 255.0f;

        Single max = MathF.Max(r, MathF.Max(g, b));
        Single min = MathF.Min(r, MathF.Min(g, b));
        Single d = max - min;
        l = (max + min) * 0.5f;
        s = 0.0f;
        h = 0.0f;

        if (d > 0.0001f)
        {
            s = l > 0.5f ? (d / (2.0f - max - min)) : (d / (max + min));
            if (max == r) h = ((g - b) / d) + (g < b ? 6.0f : 0.0f);
            else if (max == g) h = ((b - r) / d) + 2.0f;
            else h = ((r - g) / d) + 4.0f;
            h *= 60.0f;
        }
        else
        {
            h = 205.0f;
            s = 0.62f;
        }
    }

    private static UInt32 HslToArgb(Single nh, Single ns, Single nl)
    {
        nh = ((nh % 360.0f) + 360.0f) % 360.0f;

        // Perceptual contrast guard: yellow/lime/cyan hues appear brighter to human eyes than deep blue/violet,
        // so gently balance lightness by hue to guarantee vibrant tiles with crisp white text across all 360 degrees.
        Single maxPerceptualL = nh switch
        {
            >= 42.0f and < 115.0f => 0.39f,
            >= 115.0f and < 178.0f => 0.41f,
            >= 178.0f and < 205.0f => 0.42f,
            >= 215.0f and < 275.0f => 0.49f,
            _ => 0.46f
        };
        Single minPerceptualL = nh is >= 215.0f and < 275.0f ? 0.36f : 0.30f;
        nl = Math.Clamp(nl, minPerceptualL, maxPerceptualL);
        ns = Math.Clamp(ns, 0.44f, 0.88f);

        Single c = (1.0f - MathF.Abs((2.0f * nl) - 1.0f)) * ns;
        Single x = c * (1.0f - MathF.Abs(((nh / 60.0f) % 2.0f) - 1.0f));
        Single m = nl - (c * 0.5f);

        (Single rr, Single gg, Single bb) = nh switch
        {
            < 60.0f => (c, x, 0.0f),
            < 120.0f => (x, c, 0.0f),
            < 180.0f => (0.0f, c, x),
            < 240.0f => (0.0f, x, c),
            < 300.0f => (x, 0.0f, c),
            _ => (c, 0.0f, x)
        };

        UInt32 rb = (UInt32)Math.Clamp((Int32)MathF.Round((rr + m) * 255.0f), 0, 255);
        UInt32 gb = (UInt32)Math.Clamp((Int32)MathF.Round((gg + m) * 255.0f), 0, 255);
        UInt32 bbb = (UInt32)Math.Clamp((Int32)MathF.Round((bb + m) * 255.0f), 0, 255);
        return 0xFF000000U | (rb << 16) | (gb << 8) | bbb;
    }

    /// <summary>
    /// Computes a vibrant Mosaic tile color shifted relative to the user's active accent color.
    /// </summary>
    public static UInt32 HarmonizeAccent(UInt32 themeAccent, Single hueDeltaDeg, Single satDelta = 0.0f, Single lightDelta = 0.0f)
    {
        RgbToHsl(themeAccent, out Single h, out Single s, out Single l);
        Single ns = Math.Clamp(MathF.Max(0.62f, s) + satDelta, 0.46f, 0.88f);
        Single nl = Math.Clamp(Math.Clamp(l, 0.35f, 0.45f) + lightDelta, 0.29f, 0.48f);
        return HslToArgb(h + hueDeltaDeg, ns, nl);
    }

    /// <summary>
    /// Blends a curated multi-spectrum Mosaic jewel hue softly toward the user's active accent hue along the
    /// shortest color-wheel arc, giving every Start screen rich multi-color variety while harmonizing cleanly.
    /// </summary>
    public static UInt32 HarmonizeBrandHue(UInt32 themeAccent, Single targetHueDeg, Single accentPull = 0.22f, Single satDelta = 0.0f, Single lightDelta = 0.0f)
    {
        RgbToHsl(themeAccent, out Single ah, out Single asat, out Single alight);
        Single diff = ((ah - targetHueDeg + 540.0f) % 360.0f) - 180.0f;
        Single nh = targetHueDeg + (diff * Math.Clamp(accentPull, 0.0f, 1.0f));
        Single ns = Math.Clamp(MathF.Max(0.64f, (asat * 0.45f) + 0.42f) + satDelta, 0.46f, 0.86f);
        Single nl = Math.Clamp(((alight * 0.35f) + 0.27f) + lightDelta, 0.30f, 0.48f);
        return HslToArgb(nh, ns, nl);
    }

    /// <summary>
    /// Distinct Mosaic tile color assignment with automatic accent-clash avoidance so Settings, Files,
    /// Camera, Calculator, Maps, Weather, Music, Notes, Tasks, Terminal, and utilities stay visually distinct.
    /// </summary>
    public static UInt32 BrandColorForApp(String id, UInt32 themeAccent)
    {
        String low = id.ToLowerInvariant();
        if (low is "settings:4" or "settings:7" or "settings:battery") return FramebufferCanvas.Hex(0x168A4B);
        if (low is "settings:2" or "settings:wifi") return FramebufferCanvas.Hex(0x3B5368);
        Int32 colon = low.IndexOf(':');
        if (colon > 0) low = low[..colon];

        RgbToHsl(themeAccent, out Single accentHue, out _, out _);

        return low switch
        {
            // Distinct, balanced Mosaic app palette with automatic hue-clash avoidance
            "settings"   => FramebufferCanvas.Hex(0x3B5368), // Slate Harbor
            "files"      => (accentHue is >= 20.0f and <= 65.0f)
                ? FramebufferCanvas.Hex(0x0E7C7B)            // Deep Lagoon when accent is golden/orange
                : FramebufferCanvas.Hex(0xC97A10),           // Warm Folder Ochre
            "music"      => (accentHue is >= 80.0f and <= 165.0f)
                ? FramebufferCanvas.Hex(0xC70C6F)            // Rich Cerise when accent is green
                : FramebufferCanvas.Hex(0x16801C),           // Media Meadow
            "maps"       => (accentHue is >= 185.0f and <= 245.0f)
                ? FramebufferCanvas.Hex(0x007A78)            // Deep Lagoon when accent is blue
                : FramebufferCanvas.Hex(0x0E5A8A),           // Navigation Navy
            "weather"    => (accentHue is >= 175.0f and <= 235.0f)
                ? FramebufferCanvas.Hex(0x0B6B7C)            // Ocean Slate when accent is blue
                : FramebufferCanvas.Hex(0x1F9AD9),           // Skyline Blue
            "notes"      => (accentHue is >= 255.0f and <= 350.0f)
                ? FramebufferCanvas.Hex(0xD24726)            // Terracotta when accent is violet/cerise
                : FramebufferCanvas.Hex(0x7719AA),           // Notebook Plum
            "camera"     => FramebufferCanvas.Hex(0x2D333D), // Camera Graphite
            "calculator" => (accentHue is >= 165.0f and <= 210.0f)
                ? FramebufferCanvas.Hex(0x3D5A80)            // Iris Slate when accent is lagoon
                : FramebufferCanvas.Hex(0x1D6A79),           // Scientific Lagoon
            "radio"      => (accentHue is >= 340.0f or <= 25.0f)
                ? FramebufferCanvas.Hex(0x8C2D6D)            // Berry when accent is red/garnet
                : FramebufferCanvas.Hex(0xC0392B),           // Broadcast Garnet
            "recorder"   => (accentHue is >= 330.0f or <= 20.0f)
                ? FramebufferCanvas.Hex(0x6C3483)            // Deep Amethyst when accent is red/blossom
                : FramebufferCanvas.Hex(0x9E2A3B),           // Studio Burgundy
            "compass"    => (accentHue is >= 110.0f and <= 170.0f)
                ? FramebufferCanvas.Hex(0x2C5E8A)            // Maritime Blue when accent is green
                : FramebufferCanvas.Hex(0x2B6E4F),           // Field Forest
            "battery"    => (accentHue is >= 100.0f and <= 165.0f)
                ? FramebufferCanvas.Hex(0x0F766E)            // Deep Clover-Lagoon when accent is green
                : FramebufferCanvas.Hex(0x168A4B),           // Power Clover
            "tasks"      => (accentHue is >= 200.0f and <= 250.0f)
                ? FramebufferCanvas.Hex(0x0E7C7B)            // Lagoon when accent is blue
                : FramebufferCanvas.Hex(0x2563B8),           // Task Sapphire
            "people"     => (accentHue is >= 220.0f and <= 275.0f)
                ? FramebufferCanvas.Hex(0xC05621)            // Warm Terracotta when accent is iris/amethyst
                : FramebufferCanvas.Hex(0x4C56B8),           // People Iris
            "terminal"   => FramebufferCanvas.Hex(0x1F242D), // Console Charcoal
            "messenger"  => (accentHue is >= 195.0f and <= 245.0f)
                ? FramebufferCanvas.Hex(0x008080)            // Deep Teal when accent is blue
                : FramebufferCanvas.Hex(0x0B7AF0),           // Messenger Azure
            "video"      => (accentHue is >= 280.0f and <= 345.0f)
                ? FramebufferCanvas.Hex(0xC2410C)            // Cinema Amber-Red when accent is magenta
                : FramebufferCanvas.Hex(0xB82470),           // Cinema Berry
            "mail"       => (accentHue is >= 195.0f and <= 255.0f)
                ? FramebufferCanvas.Hex(0x0F766E)            // Postal Lagoon when accent is blue
                : FramebufferCanvas.Hex(0x1D5FD1),           // Mail Cobalt

            // Core personal hubs (Browser, Calendar, Clock, Photos) harmonize with active accent / live imagery
            _ => themeAccent
        };
    }

    public static void AddHit(FramebufferCanvas fb, List<HitBox> hits, Int32 x, Int32 y, Int32 w, Int32 h, LiteAction action, Int32 param = 0, String? strParam = null)
    {
        if (action != LiteAction.None && fb.TransformX == 0 && fb.TransformY == 0)
        {
            hits.Add(new HitBox(x, y, w, h, action, param, strParam));
        }
    }

    public static UInt32 DarkenColor(UInt32 argb, Single factor)
    {
        UInt32 a = (argb >> 24) & 0xFFU;
        UInt32 r = (UInt32)Math.Clamp((Int32)(((argb >> 16) & 0xFFU) * factor), 0, 255);
        UInt32 g = (UInt32)Math.Clamp((Int32)(((argb >> 8) & 0xFFU) * factor), 0, 255);
        UInt32 b = (UInt32)Math.Clamp((Int32)((argb & 0xFFU) * factor), 0, 255);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    public static UInt32 LightenColor(UInt32 argb, Single amount)
    {
        UInt32 a = (argb >> 24) & 0xFFU;
        Int32 r = (Int32)((argb >> 16) & 0xFFU);
        Int32 g = (Int32)((argb >> 8) & 0xFFU);
        Int32 b = (Int32)(argb & 0xFFU);
        r = Math.Clamp(r + (Int32)((255 - r) * amount), 0, 255);
        g = Math.Clamp(g + (Int32)((255 - g) * amount), 0, 255);
        b = Math.Clamp(b + (Int32)((255 - b) * amount), 0, 255);
        return (a << 24) | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)b;
    }

    public static UInt32 ContrastInkFor(UInt32 bgArgb)
    {
        Int32 r = (Int32)((bgArgb >> 16) & 0xFFU);
        Int32 g = (Int32)((bgArgb >> 8) & 0xFFU);
        Int32 b = (Int32)(bgArgb & 0xFFU);
        Single luma = ((0.299f * r) + (0.587f * g) + (0.114f * b)) / 255.0f;
        return luma > 0.62f ? FramebufferCanvas.Hex(0x12180E) : FramebufferCanvas.Hex(0xFFFFFF);
    }

    private static readonly Object AuraCacheSync = new();
    private static readonly Dictionary<(Int32 W, Int32 H, Byte Dim, Boolean IsDark), RgbaImage> AuraWallpaperCache = [];
    private static readonly Dictionary<(Int32 W, Int32 DockH, Int32 ValleyMilli, Boolean IsDark), RgbaImage> AuraDockCache = [];

    private static RgbaImage GetOrBuildAuraPrismWallpaper(Int32 w, Int32 h, Byte dimAlpha, Boolean isDark)
    {
        (Int32 W, Int32 H, Byte Dim, Boolean IsDark) key = (w, h, dimAlpha, isDark);
        lock (AuraCacheSync)
        {
            if (AuraWallpaperCache.TryGetValue(key, out RgbaImage? cached))
            {
                return cached;
            }
        }

        ReadOnlySpan<(Single Pos, Byte R, Byte G, Byte B)> stops = isDark
            ? [
                (0.00f, 128,  52, 114),
                (0.14f, 186, 108, 174),
                (0.28f, 152, 134, 198),
                (0.45f, 124, 196, 220),
                (0.60f,  92, 188, 224),
                (0.78f, 134, 152, 214),
                (1.00f,  64, 104, 182)
            ]
            : [
                (0.00f, 236, 206, 232),
                (0.16f, 222, 214, 244),
                (0.32f, 214, 224, 248),
                (0.48f, 194, 234, 246),
                (0.64f, 182, 228, 244),
                (0.82f, 204, 222, 246),
                (1.00f, 174, 204, 238)
            ];

        Int32[] colR = new Int32[w];
        Int32[] colG = new Int32[w];
        Int32[] colB = new Int32[w];
        Single invW = 1.0f / Math.Max(1.0f, w);
        Single stripeScale = isDark ? 1.0f : 0.65f;
        Int32 minCh = isDark ? 18 : 138;
        Int32 maxCh = isDark ? 245 : 252;
        Int32 maxB = isDark ? 248 : 254;
        for (Int32 sx = 0; sx < w; sx++)
        {
            Single u = (sx + 0.5f) * invW;
            Int32 seg = 0;
            while (seg + 2 < stops.Length && u > stops[seg + 1].Pos) seg++;
            (Single Pos, Byte R, Byte G, Byte B) a = stops[seg];
            (Single Pos, Byte R, Byte G, Byte B) b = stops[seg + 1];
            Single t = Math.Clamp((u - a.Pos) / Math.Max(0.001f, b.Pos - a.Pos), 0.0f, 1.0f);

            Single stripe = ((MathF.Sin(u * 54.0f) * 14.0f) + (MathF.Sin(u * 138.0f + 0.7f) * 7.0f) + (MathF.Cos(u * 23.0f) * 8.0f)) * stripeScale;
            colR[sx] = Math.Clamp((Int32)MathF.Round(a.R + ((b.R - a.R) * t) + stripe), minCh, maxCh);
            colG[sx] = Math.Clamp((Int32)MathF.Round(a.G + ((b.G - a.G) * t) + stripe), minCh, maxCh);
            colB[sx] = Math.Clamp((Int32)MathF.Round(a.B + ((b.B - a.B) * t) + stripe), isDark ? 24 : 156, maxB);
        }

        UInt32[] px = new UInt32[w * h];
        Int32 midH = Math.Max(1, (h * 52) / 100);
        Int32 botSpan = Math.Max(1, h - midH);
        Int32 keep = 255 - dimAlpha;
        Int32 dimR = (isDark ? 12 : 240) * dimAlpha;
        Int32 dimG = (isDark ? 15 : 244) * dimAlpha;
        Int32 dimB = (isDark ? 20 : 250) * dimAlpha;
        Single vScale = isDark ? 1.0f : 0.55f;

        for (Int32 sy = 0; sy < h; sy++)
        {
            Int32 rowOff = sy * w;
            Single vDeltaR;
            Single vDeltaG;
            Single vDeltaB;
            if (sy < midH)
            {
                Single vt = sy / (Single)midH;
                vDeltaR = (-16.0f + (38.0f * vt)) * vScale;
                vDeltaG = (-14.0f + (36.0f * vt)) * vScale;
                vDeltaB = (-10.0f + (28.0f * vt)) * vScale;
            }
            else
            {
                Single vt = (sy - midH) / (Single)botSpan;
                vDeltaR = (22.0f - (46.0f * vt)) * vScale;
                vDeltaG = (22.0f - (42.0f * vt)) * vScale;
                vDeltaB = (18.0f - (32.0f * vt)) * vScale;
            }

            Int32 dr = (Int32)MathF.Round(vDeltaR);
            Int32 dg = (Int32)MathF.Round(vDeltaG);
            Int32 db = (Int32)MathF.Round(vDeltaB);

            if (dimAlpha == 0)
            {
                for (Int32 sx = 0; sx < w; sx++)
                {
                    UInt32 r = (UInt32)Math.Clamp(colR[sx] + dr, 0, 255);
                    UInt32 g = (UInt32)Math.Clamp(colG[sx] + dg, 0, 255);
                    UInt32 b = (UInt32)Math.Clamp(colB[sx] + db, 0, 255);
                    px[rowOff + sx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
            else
            {
                for (Int32 sx = 0; sx < w; sx++)
                {
                    Int32 r0 = Math.Clamp(colR[sx] + dr, 0, 255);
                    Int32 g0 = Math.Clamp(colG[sx] + dg, 0, 255);
                    Int32 b0 = Math.Clamp(colB[sx] + db, 0, 255);
                    UInt32 r = (UInt32)(((r0 * keep) + dimR) >> 8);
                    UInt32 g = (UInt32)(((g0 * keep) + dimG) >> 8);
                    UInt32 b = (UInt32)(((b0 * keep) + dimB) >> 8);
                    px[rowOff + sx] = 0xFF000000U | (r << 16) | (g << 8) | b;
                }
            }
        }

        RgbaImage img = new(w, h, px);
        lock (AuraCacheSync)
        {
            if (AuraWallpaperCache.Count >= 8) AuraWallpaperCache.Clear();
            AuraWallpaperCache[key] = img;
        }

        return img;
    }

    public static void DrawAuraPrismWallpaper(FramebufferCanvas fb, Int32 x, Int32 y, Int32 w, Int32 h, Byte dimAlpha = 0, Boolean isDark = true)
    {
        if (w <= 0 || h <= 0) return;
        if (fb.IsVectorRecordOnly)
        {
            fb.EmitAuraPrismWallpaper(x, y, w, h, dimAlpha, isDark);
            return;
        }

        RgbaImage cached = GetOrBuildAuraPrismWallpaper(w, h, dimAlpha, isDark);
        fb.BlitOpaque(cached, x, y);
    }

    public static void DrawAuraSmokedCard(FramebufferCanvas fb, Int32 x, Int32 y, Int32 w, Int32 h, Int32 radius = -1, Byte alpha = 186, Boolean isDark = true)
    {
        Int32 rad = radius >= 0 ? radius : fb.Sc(8);
        if (isDark)
        {
            fb.FillRoundedRect(x, y + Math.Max(1, fb.Sc(2)), w, h, rad, FramebufferCanvas.Rgba(0, 0, 0, 68));
            Byte topA = alpha;
            Byte botA = (Byte)Math.Min(238, alpha + 18);
            fb.FillGlossyRoundedRect(x, y, w, h, rad, FramebufferCanvas.Rgba(38, 43, 50, topA), FramebufferCanvas.Rgba(18, 21, 26, botA), glossySheen: false);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), FramebufferCanvas.Rgba(255, 255, 255, 58));
        }
        else
        {
            fb.FillRoundedRect(x, y + Math.Max(1, fb.Sc(2)), w, h, rad, FramebufferCanvas.Rgba(24, 38, 58, 36));
            Byte topA = (Byte)Math.Min(246, alpha + 28);
            Byte botA = (Byte)Math.Min(250, alpha + 36);
            fb.FillGlossyRoundedRect(x, y, w, h, rad, FramebufferCanvas.Rgba(255, 255, 255, topA), FramebufferCanvas.Rgba(230, 238, 248, botA), glossySheen: false);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), FramebufferCanvas.Rgba(162, 178, 200, 150));
        }
    }

    /// <summary>
    /// Cheerful golden scalloped sun + crisp puffy white cloud artwork for the Aura Weather widget.
    /// </summary>
    public static void DrawAuraWeatherSunCloud(FramebufferCanvas fb, Int32 cx, Int32 cy, Int32 size)
    {
        Int32 sunCx = cx - (size / 7);
        Int32 sunCy = cy - (size / 12);
        Int32 sunR = Math.Max(8, (size * 30) / 100);

        // 12 warm golden sunbeam tips around perimeter
        UInt32 rayCol = FramebufferCanvas.Hex(0xE8B414);
        UInt32 sunBorder = FramebufferCanvas.Hex(0x9C6B00);
        for (Int32 i = 0; i < 12; i++)
        {
            Double ang = i * (Math.PI / 6.0);
            Int32 rx = sunCx + (Int32)Math.Round(Math.Cos(ang) * (sunR + (size / 12.0)));
            Int32 ry = sunCy + (Int32)Math.Round(Math.Sin(ang) * (sunR + (size / 12.0)));
            fb.FillCircle(rx, ry, Math.Max(2, size / 14), rayCol);
        }

        // Golden sun disc with crisp warm rim
        fb.FillCircle(sunCx, sunCy, sunR + 1, sunBorder);
        fb.FillCircle(sunCx, sunCy, sunR, FramebufferCanvas.Hex(0xF8CC26));
        fb.FillCircle(sunCx - (sunR / 4), sunCy - (sunR / 4), Math.Max(3, (sunR * 45) / 100), FramebufferCanvas.Rgba(255, 248, 190, 140));

        // Crisp puffy white cloud overlapping lower-right of the sun
        Int32 clX = cx + (size / 16);
        Int32 clY = cy + (size / 6);
        Int32 clR1 = Math.Max(6, (size * 22) / 100);
        Int32 clR2 = Math.Max(5, (size * 17) / 100);
        Int32 clR3 = Math.Max(5, (size * 15) / 100);
        UInt32 cloudEdge = FramebufferCanvas.Rgba(36, 44, 56, 200);
        UInt32 cloudShade = FramebufferCanvas.Hex(0xD8E0EB);
        UInt32 cloudWhite = FramebufferCanvas.Hex(0xFFFFFF);

        // Subtle dark outline halo so cloud pops cleanly on smoked glass
        fb.FillCircle(clX - clR2, clY, clR2 + 2, cloudEdge);
        fb.FillCircle(clX, clY - (clR1 / 3), clR1 + 2, cloudEdge);
        fb.FillCircle(clX + clR1, clY + 1, clR3 + 2, cloudEdge);
        fb.FillRoundedRect(clX - clR2 - clR2 - 1, clY - 2, (clR2 * 2) + clR1 + clR3 + 3, clR2 + 5, clR2 / 2, cloudEdge);

        // Soft underside cloud shadow + bright pure white cloud puffs
        fb.FillCircle(clX - clR2, clY + 1, clR2, cloudShade);
        fb.FillCircle(clX, clY - (clR1 / 3) + 1, clR1, cloudShade);
        fb.FillCircle(clX + clR1, clY + 2, clR3, cloudShade);
        fb.FillRoundedRect(clX - clR2 - clR2 + 1, clY, (clR2 * 2) + clR1 + clR3 - 1, clR2 + 2, clR2 / 2, cloudShade);

        fb.FillCircle(clX - clR2, clY - 1, Math.Max(3, clR2 - 1), cloudWhite);
        fb.FillCircle(clX, clY - (clR1 / 3) - 1, Math.Max(4, clR1 - 1), cloudWhite);
        fb.FillCircle(clX + clR1, clY, Math.Max(3, clR3 - 1), cloudWhite);
        fb.FillRoundedRect(clX - clR2 - clR2 + 2, clY - 1, (clR2 * 2) + clR1 + clR3 - 3, clR2, clR2 / 2, cloudWhite);
    }

    /// <summary>
    /// Signature Aura dark charcoal rounded-pill label beneath home screen icons so text stays crisp
    /// over bright prismatic wallpapers.
    /// </summary>
    public static void DrawAuraPillLabel(FramebufferCanvas fb, Int32 cx, Int32 y, String text, Int32 maxW, Boolean isDark = true)
    {
        Int32 px = fb.Sc(11.5f);
        Int32 padX = fb.Sc(8);
        Int32 pillH = fb.Sc(21);
        Int32 tw = Math.Min(maxW - (padX * 2), fb.MeasureText(text, px, 1));
        Int32 pillW = Math.Clamp(tw + (padX * 2), fb.Sc(42), maxW);
        Int32 pillX = cx - (pillW / 2);

        UInt32 fill = isDark ? FramebufferCanvas.Rgba(18, 22, 28, 212) : FramebufferCanvas.Rgba(248, 251, 255, 226);
        UInt32 border = isDark ? FramebufferCanvas.Rgba(255, 255, 255, 34) : FramebufferCanvas.Rgba(158, 174, 196, 138);
        UInt32 ink = isDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x161D26);
        fb.FillRoundedRect(pillX, y, pillW, pillH, pillH / 2, fill);
        fb.StrokeRoundedRect(pillX, y, pillW, pillH, pillH / 2, 1, border);
        fb.DrawText(cx - (tw / 2), y + fb.Sc(14.5f), text, px, 1, ink, pillW - (padX * 2) + 4);
    }

    private static UInt32 BlendOverOpaque(UInt32 dstOpaque, Int32 sr, Int32 sg, Int32 sb, Int32 sa)
    {
        Int32 inv = 255 - sa;
        Int32 dr = (Int32)((dstOpaque >> 16) & 0xFFU);
        Int32 dg = (Int32)((dstOpaque >> 8) & 0xFFU);
        Int32 db = (Int32)(dstOpaque & 0xFFU);
        UInt32 r = (UInt32)(((sr * sa) + (dr * inv)) >> 8);
        UInt32 g = (UInt32)(((sg * sa) + (dg * inv)) >> 8);
        UInt32 b = (UInt32)(((sb * sa) + (db * inv)) >> 8);
        return 0xFF000000U | (r << 16) | (g << 8) | b;
    }

    /// <summary>
    /// Builds a wallpaper-independent straight-ARGB translucent smoked-glass overlay for the
    /// Aura curved wave dock (\___/), completely decoupled from the underlying wallpaper so the
    /// dock floats cleanly above any static or custom photo background with zero seam.
    /// </summary>
    private static RgbaImage GetOrBuildAuraWaveDockOverlay(Int32 w, Int32 dockH, Int32 topOffset, Int32 rimH, Single valleyHalfWidth, Boolean isDark)
    {
        Single clampedHalf = Math.Clamp(valleyHalfWidth, 0.08f, 0.44f);
        Int32 valleyMilli = (Int32)MathF.Round(clampedHalf * 1000.0f);
        (Int32 W, Int32 DockH, Int32 ValleyMilli, Boolean IsDark) key = (w, dockH, valleyMilli, isDark);
        lock (AuraCacheSync)
        {
            if (AuraDockCache.TryGetValue(key, out RgbaImage? cached))
            {
                return cached;
            }
        }

        UInt32[] px = new UInt32[w * dockH];
        Int32 valleyDepth = (dockH * 68) / 100;
        Int32[] curveY = new Int32[w];
        Single invW = 1.0f / Math.Max(1.0f, w);
        Single uMin = 0.5f - clampedHalf;
        Single uMax = 0.5f + clampedHalf;
        Single uSpan = Math.Max(0.01f, uMax - uMin);
        for (Int32 sx = 0; sx < w; sx++)
        {
            Single u = (sx + 0.5f) * invW;
            Single dip = 0.0f;
            if (u > uMin && u < uMax)
            {
                Single nu = (u - uMin) / uSpan;
                Single bell = MathF.Sin(nu * MathF.PI);
                dip = bell * bell;
            }

            curveY[sx] = topOffset + (Int32)MathF.Round(dip * valleyDepth);
        }

        for (Int32 dy = 0; dy < dockH; dy++)
        {
            Single vt = dy / Math.Max(1.0f, dockH - 1);
            Int32 baseR = isDark ? (20 - (Int32)(10.0f * vt)) : (244 - (Int32)(16.0f * vt));
            Int32 baseG = isDark ? (25 - (Int32)(12.0f * vt)) : (247 - (Int32)(13.0f * vt));
            Int32 baseB = isDark ? (32 - (Int32)(14.0f * vt)) : (252 - (Int32)(8.0f * vt));
            Int32 baseA = isDark ? (148 + (Int32)(70.0f * vt)) : (166 + (Int32)(68.0f * vt));

            Int32 basinR = isDark ? 8 : 216;
            Int32 basinG = isDark ? 11 : 226;
            Int32 basinB = isDark ? 16 : 240;

            Int32 dstRow = dy * w;
            for (Int32 sx = 0; sx < w; sx++)
            {
                Int32 r = baseR;
                Int32 g = baseG;
                Int32 b = baseB;
                Int32 a = baseA;

                Int32 cy = curveY[sx];
                if (dy >= cy)
                {
                    r = (r * 150 + basinR * 105) >> 8;
                    g = (g * 150 + basinG * 105) >> 8;
                    b = (b * 150 + basinB * 105) >> 8;
                    a = Math.Min(isDark ? 242 : 246, a + ((255 - a) * 112 >> 8));
                }

                if (dy >= cy - 1 && dy < cy - 1 + rimH)
                {
                    r = isDark ? 212 : 255;
                    g = isDark ? 226 : 255;
                    b = isDark ? 240 : 255;
                    a = isDark ? 212 : 236;
                }
                else if (dy == cy + rimH - 1)
                {
                    r = isDark ? 0 : 132;
                    g = isDark ? 0 : 148;
                    b = isDark ? 0 : 172;
                    a = isDark ? 185 : 155;
                }

                px[dstRow + sx] = ((UInt32)a << 24) | ((UInt32)r << 16) | ((UInt32)g << 8) | (UInt32)b;
            }
        }

        RgbaImage img = new(w, dockH, px);
        lock (AuraCacheSync)
        {
            if (AuraDockCache.Count >= 8) AuraDockCache.Clear();
            AuraDockCache[key] = img;
        }

        return img;
    }

    public static void DrawAuraWaveDock(FramebufferCanvas fb, Int32 x, Int32 y, Int32 w, Int32 h, Int32 pageIdx, Int32 pageCount, Byte bgDimAlpha = 0, Single valleyHalfWidth = 0.34f, Boolean isDark = true)
    {
        if (w <= 0 || h <= 0) return;
        _ = bgDimAlpha;

        Int32 pipSz = Math.Max(4, fb.Sc(4.5f));
        Int32 pipGap = Math.Max(4, fb.Sc(4.5f));
        Int32 pipY = y - fb.Sc(9);
        fb.FillRect(x, pipY + (pipSz / 2), w, 1, isDark ? FramebufferCanvas.Rgba(255, 255, 255, 76) : FramebufferCanvas.Rgba(24, 34, 48, 64));

        if (pageCount > 1)
        {
            Int32 leftPips = Math.Max(1, pageIdx + 1);
            Int32 rightPips = Math.Max(1, pageCount - pageIdx);
            for (Int32 i = 0; i < leftPips; i++)
            {
                UInt32 pCol = i == leftPips - 1
                    ? (isDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x161D26))
                    : (isDark ? FramebufferCanvas.Rgba(255, 255, 255, 130) : FramebufferCanvas.Rgba(24, 34, 48, 110));
                fb.FillRect(x + fb.Sc(10) + (i * (pipSz + pipGap)), pipY, pipSz, pipSz, pCol);
            }

            for (Int32 i = 0; i < rightPips; i++)
            {
                UInt32 pCol = i == 0 && pageIdx + 1 < pageCount
                    ? (isDark ? FramebufferCanvas.Rgba(255, 255, 255, 190) : FramebufferCanvas.Rgba(24, 34, 48, 165))
                    : (isDark ? FramebufferCanvas.Rgba(255, 255, 255, 120) : FramebufferCanvas.Rgba(24, 34, 48, 100));
                fb.FillRect(x + w - fb.Sc(10) - pipSz - (i * (pipSz + pipGap)), pipY, pipSz, pipSz, pCol);
            }
        }

        Int32 rimH = Math.Max(2, fb.Sc(2.0f));
        Int32 topOffset = fb.Sc(6);
        if (fb.IsVectorRecordOnly)
        {
            Int32 valleyMilli = (Int32)MathF.Round(Math.Clamp(valleyHalfWidth, 0.08f, 0.44f) * 1000.0f);
            fb.EmitAuraWaveDock(x, y, w, h, topOffset, rimH, valleyMilli, isDark);
            return;
        }

        RgbaImage dockOverlay = GetOrBuildAuraWaveDockOverlay(w, h, topOffset, rimH, valleyHalfWidth, isDark);
        fb.BlitStraightAlpha(dockOverlay, x, y);
    }

    /// <summary>
    /// Draws the crisp iconic 4x4 pure-white square matrix for the Aura App Drawer button.
    /// </summary>
    public static void DrawAuraGridLauncherGlyph(FramebufferCanvas fb, Int32 cx, Int32 cy, Int32 size, UInt32 col)
    {
        Int32 gap = Math.Max(2, size / 11);
        Int32 cell = Math.Max(3, (size - (gap * 3)) / 4);
        Int32 tot = (cell * 4) + (gap * 3);
        Int32 x0 = cx - (tot / 2);
        Int32 y0 = cy - (tot / 2);
        for (Int32 r = 0; r < 4; r++)
        {
            for (Int32 c = 0; c < 4; c++)
            {
                fb.FillRect(x0 + (c * (cell + gap)), y0 + (r * (cell + gap)) + 1, cell, cell, FramebufferCanvas.Rgba(0, 0, 0, 110));
                fb.FillRect(x0 + (c * (cell + gap)), y0 + (r * (cell + gap)), cell, cell, col);
            }
        }
    }

    /// <summary>
    /// Draws a distinctive, hand-crafted tactile icon for each LUMOS app in the Aura design language
    /// (bespoke camera lens, folded map, crisp paper envelope, desk calendar, metallic clock, Polaroid
    /// photos, glossy globe, amber folder, ruled notepad, etc. — never monotonous generic boxes).
    /// </summary>
    public static void DrawAuraBespokeIcon(FramebufferCanvas fb, String appId, Int32 x, Int32 y, Int32 size, Boolean glossy = true)
    {
        Int32 cx = x + (size / 2);
        Int32 cy = y + (size / 2);
        Int32 rad = Math.Max(5, (size * 18) / 100);
        String id = (appId ?? String.Empty).Trim().ToLowerInvariant();

        switch (id)
        {
            case "camera":
            {
                // Realistic brushed-silver round camera lens housing with sapphire iris & reflection
                Int32 r = (size * 47) / 100;
                fb.FillCircle(cx, cy + Math.Max(2, size / 22), r, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillCircle(cx, cy, r, FramebufferCanvas.Hex(0x8D959E));
                fb.FillCircle(cx, cy, (r * 92) / 100, FramebufferCanvas.Hex(0xB8C0C8));
                fb.FillCircle(cx, cy, (r * 76) / 100, FramebufferCanvas.Hex(0x363C44));
                fb.FillCircle(cx, cy, (r * 62) / 100, FramebufferCanvas.Hex(0x161A20));
                fb.FillCircle(cx, cy, (r * 44) / 100, FramebufferCanvas.Hex(0x203248));
                fb.FillCircle(cx, cy, (r * 25) / 100, FramebufferCanvas.Hex(0x0A101A));
                fb.FillCircle(cx - (r / 4), cy - (r / 4), Math.Max(2, r / 7), FramebufferCanvas.Rgba(180, 225, 255, 220));
                fb.FillCircle(cx + (r / 5), cy + (r / 5), Math.Max(1, r / 11), FramebufferCanvas.Rgba(255, 255, 255, 160));
                return;
            }

            case "maps":
            {
                // Crisp folded colorful street map tile with golden highway, blue creek, & glowing cyan pin
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 110));
                fb.FillRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0xEAE6D6));
                // Left/right green parks & folded shading
                fb.FillRect(x + 2, y + 2, (size * 34) / 100, (size * 44) / 100, FramebufferCanvas.Hex(0xB8D98A));
                fb.FillRect(x + (size * 58) / 100, y + (size * 52) / 100, (size * 38) / 100, (size * 44) / 100, FramebufferCanvas.Hex(0xC6DE9A));
                // Blue water strip & golden highway cross
                Int32 roadW = Math.Max(5, size / 8);
                fb.FillRect(x + (size * 38) / 100, y + 2, roadW, size - 4, FramebufferCanvas.Hex(0xF6CF46));
                fb.FillRect(x + 2, y + (size * 54) / 100, size - 4, Math.Max(4, size / 10), FramebufferCanvas.Hex(0xFFFFFF));
                fb.FillRect(x + (size * 68) / 100, y + 2, Math.Max(4, size / 10), size - 4, FramebufferCanvas.Hex(0x88C8EC));
                // Fold crease shadows
                fb.FillRect(x + (size / 3), y + 2, (size / 6), size - 4, FramebufferCanvas.Rgba(0, 0, 0, 24));
                fb.FillRect(x + ((size * 2) / 3), y + 2, (size / 6), size - 4, FramebufferCanvas.Rgba(255, 255, 255, 36));
                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Rgba(255, 255, 255, 160));
                // Luminous cyan location pin upper-left
                Int32 px = x + (size * 34) / 100;
                Int32 py = y + (size * 36) / 100;
                Int32 pr = Math.Max(5, size / 7);
                fb.FillCircle(px, py, pr + 2, FramebufferCanvas.Hex(0xFFFFFF));
                fb.FillCircle(px, py, pr, FramebufferCanvas.Hex(0x28ACE8));
                fb.FillCircle(px - 1, py - 1, Math.Max(2, pr / 3), FramebufferCanvas.Rgba(255, 255, 255, 200));
                return;
            }

            case "mail":
            {
                // Crisp ivory-white paper envelope with classic angled fold & cobalt-crimson seal
                Int32 eh = (size * 72) / 100;
                Int32 ey = y + ((size - eh) / 2);
                fb.FillRoundedRect(x + 1, ey + Math.Max(2, size / 20), size, eh, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, ey, size, eh, rad / 2, FramebufferCanvas.Hex(0xFFFFFF), FramebufferCanvas.Hex(0xD8DFE8), glossySheen: false);
                fb.StrokeRoundedRect(x, ey, size, eh, rad / 2, 1, FramebufferCanvas.Hex(0x9BA6B6));
                // Top crimson-blue airmail header stripe
                fb.FillRect(x + 2, ey + 2, size - 4, Math.Max(3, size / 14), FramebufferCanvas.Hex(0x3B74D4));
                // Crisp envelope V-flap lines
                Int32 tipY = ey + ((eh * 56) / 100);
                fb.DrawThickLine(x + 3, ey + 5, cx, tipY, Math.Max(2, size / 24), FramebufferCanvas.Hex(0x8A96A8));
                fb.DrawThickLine(x + size - 4, ey + 5, cx, tipY, Math.Max(2, size / 24), FramebufferCanvas.Hex(0x8A96A8));
                fb.DrawThickLine(x + 3, ey + eh - 4, cx - (size / 6), tipY - 2, Math.Max(1, size / 32), FramebufferCanvas.Hex(0xB4BECC));
                fb.DrawThickLine(x + size - 4, ey + eh - 4, cx + (size / 6), tipY - 2, Math.Max(1, size / 32), FramebufferCanvas.Hex(0xB4BECC));
                return;
            }

            case "calendar":
            {
                // Realistic desk calendar sheet with crimson binding bar & bold dark date
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0xFFFFFF), FramebufferCanvas.Hex(0xE2E6EC), glossySheen: false);
                Int32 hdrH = (size * 30) / 100;
                fb.FillVGradAlpha(x + 1, y + 1, size - 2, hdrH, FramebufferCanvas.Hex(0xDE3838), FramebufferCanvas.Hex(0xA81D1D));
                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Rgba(255, 255, 255, 130));
                // Silver spiral pins
                Int32 pinW = Math.Max(3, size / 12);
                fb.FillRect(x + (size / 4), y + 2, pinW, hdrH / 2, FramebufferCanvas.Hex(0xE2E8F0));
                fb.FillRect(x + ((size * 3) / 4) - pinW, y + 2, pinW, hdrH / 2, FramebufferCanvas.Hex(0xE2E8F0));
                String dayNum = LumosClockSettings.GetLocalNow().Day.ToString();
                Int32 dpx = Math.Max(12, (size * 44) / 100);
                Int32 dw = fb.MeasureText(dayNum, dpx, 1);
                fb.DrawText(cx - (dw / 2), y + hdrH + ((size - hdrH + ((dpx * 7) / 10)) / 2) - 1, dayNum, dpx, 1, FramebufferCanvas.Hex(0x1E242E), size - 6);
                return;
            }

            case "clock":
            {
                // Brushed-steel classic round analog clock face
                Int32 r = (size * 46) / 100;
                fb.FillCircle(cx, cy + Math.Max(2, size / 22), r, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillCircle(cx, cy, r, FramebufferCanvas.Hex(0x707A86));
                fb.FillCircle(cx, cy, (r * 88) / 100, FramebufferCanvas.Hex(0xF8FAFC));
                fb.DrawThickLine(cx, cy, cx, cy - ((r * 58) / 100), Math.Max(2, size / 24), FramebufferCanvas.Hex(0x1E242C));
                fb.DrawThickLine(cx, cy, cx + ((r * 42) / 100), cy + ((r * 18) / 100), Math.Max(2, size / 26), FramebufferCanvas.Hex(0x1E242C));
                fb.DrawThickLine(cx, cy, cx - ((r * 45) / 100), cy + ((r * 25) / 100), Math.Max(1, size / 36), FramebufferCanvas.Hex(0xD93838));
                fb.FillCircle(cx, cy, Math.Max(2, size / 18), FramebufferCanvas.Hex(0xD93838));
                return;
            }

            case "photos":
            {
                // Crisp white-bordered Polaroid photo card with mountain sunset
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0xF7F8FA));
                Int32 m = Math.Max(4, size / 11);
                Int32 iw = size - (m * 2);
                Int32 ih = size - (m * 3);
                fb.FillVGradAlpha(x + m, y + m, iw, ih, FramebufferCanvas.Hex(0x4DA6DB), FramebufferCanvas.Hex(0xF2B866));
                fb.FillCircle(x + m + ((iw * 70) / 100), y + m + ((ih * 34) / 100), Math.Max(3, iw / 7), FramebufferCanvas.Hex(0xFFF3B0));
                fb.FillRect(x + m, y + m + ((ih * 62) / 100), iw, ih - ((ih * 62) / 100), FramebufferCanvas.Hex(0x3B5E42));
                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Hex(0xB8C2CE));
                return;
            }

            case "browser":
            {
                // Round glossy cerulean glass globe with crisp latitude/longitude arcs
                Int32 r = (size * 46) / 100;
                fb.FillCircle(cx, cy + Math.Max(2, size / 22), r, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillCircle(cx, cy, r, FramebufferCanvas.Hex(0x1E7CD6));
                fb.FillCircle(cx - (r / 6), cy - (r / 5), (r * 74) / 100, FramebufferCanvas.Hex(0x46B6F0));
                fb.CircleOutline(cx, cy, r, Math.Max(1, size / 32), FramebufferCanvas.Rgba(255, 255, 255, 175));
                fb.DrawGlyphCentered(cx, cy, LumuiDesignTokens.Glyphs.Globe, (size * 56) / 100, 3, FramebufferCanvas.Rgba(255, 255, 255, 235));
                return;
            }

            case "files":
            {
                // Realistic honey-amber tabbed folder silhouette
                Int32 tabW = (size * 42) / 100;
                Int32 tabH = (size * 18) / 100;
                Int32 bodyY = y + tabH;
                Int32 bodyH = size - tabH - 2;
                fb.FillRoundedRect(x + 1, bodyY + Math.Max(2, size / 22), size, bodyH, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 110));
                fb.FillRoundedRect(x + 1, y + 2, tabW, tabH + 4, rad / 3, FramebufferCanvas.Hex(0xC68624));
                fb.FillGlossyRoundedRect(x, bodyY, size, bodyH, rad / 2, FramebufferCanvas.Hex(0xF5BE4F), FramebufferCanvas.Hex(0xC27E1B), glossySheen: glossy);
                fb.StrokeRoundedRect(x, bodyY, size, bodyH, rad / 2, 1, FramebufferCanvas.Rgba(255, 245, 210, 145));
                return;
            }

            case "notes":
            {
                // Warm cream-yellow legal notepad with crimson binding strip and ruled lines
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 110));
                fb.FillRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0xFDF2B8));
                Int32 topH = (size * 22) / 100;
                fb.FillRect(x + 1, y + 1, size - 2, topH, FramebufferCanvas.Hex(0xB83C2C));
                for (Int32 ly = y + topH + (size / 6); ly < y + size - 6; ly += Math.Max(5, size / 6))
                {
                    fb.FillRect(x + 6, ly, size - 12, 1, FramebufferCanvas.Hex(0xCBD5E1));
                }

                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Hex(0xD8C678));
                return;
            }

            case "weather":
            {
                // Sky-blue glossy weather card with custom sun + cloud artwork
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad, FramebufferCanvas.Rgba(0, 0, 0, 110));
                fb.FillGlossyRoundedRect(x, y, size, size, rad, FramebufferCanvas.Hex(0x4AB3EB), FramebufferCanvas.Hex(0x1D6FB8), glossySheen: glossy);
                fb.StrokeRoundedRect(x, y, size, size, rad, 1, FramebufferCanvas.Rgba(255, 255, 255, 115));
                DrawAuraWeatherSunCloud(fb, cx, cy, (size * 76) / 100);
                return;
            }

            case "video":
            {
                // Dark graphite cinema clapperboard with crisp white top stripes & play icon
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0x3D434F), FramebufferCanvas.Hex(0x1D2028), glossySheen: false);
                Int32 barH = (size * 24) / 100;
                fb.FillRect(x + 2, y + 2, size - 4, barH, FramebufferCanvas.Hex(0x262B34));
                for (Int32 sx = x + 6; sx < x + size - 8; sx += Math.Max(8, size / 5))
                {
                    fb.FillRect(sx, y + 3, Math.Max(4, size / 11), barH - 2, FramebufferCanvas.Hex(0xE8EEF5));
                }

                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Rgba(255, 255, 255, 90));
                fb.DrawGlyphCentered(cx + 1, y + barH + ((size - barH) / 2), LumuiDesignTokens.Glyphs.Play, (size * 34) / 100, 4, FramebufferCanvas.Hex(0xFFFFFF));
                return;
            }

            case "settings":
            {
                // Brushed gunmetal machined metallic gear badge
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, y, size, size, rad, FramebufferCanvas.Hex(0x747E8C), FramebufferCanvas.Hex(0x373E48), glossySheen: glossy);
                fb.StrokeRoundedRect(x, y, size, size, rad, 1, FramebufferCanvas.Rgba(255, 255, 255, 120));
                fb.DrawGlyphCentered(cx, cy + 1, LumuiDesignTokens.Glyphs.Gear, (size * 50) / 100, 4, FramebufferCanvas.Rgba(0, 0, 0, 100));
                fb.DrawGlyphCentered(cx, cy, LumuiDesignTokens.Glyphs.Gear, (size * 50) / 100, 4, FramebufferCanvas.Hex(0xF0F4F8));
                return;
            }

            case "calculator":
            {
                // Brushed dark pocket calculator with pale-lime LCD bar & key grid
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad / 2, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, y, size, size, rad / 2, FramebufferCanvas.Hex(0x4E5764), FramebufferCanvas.Hex(0x282E36), glossySheen: false);
                Int32 m = Math.Max(2, (size + 4) / 9);
                Int32 gapX = size >= 32 ? 3 : 1;
                Int32 gapY = size >= 32 ? 2 : 1;
                Int32 lcdH = Math.Max(3, (size * 22) / 100);
                fb.FillRect(x + m, y + m, Math.Max(2, size - (m * 2)), lcdH, FramebufferCanvas.Hex(0xB8D88A));
                Int32 gTop = y + m + lcdH + Math.Max(2, size / 18);
                Int32 gAvailH = Math.Max(3, (y + size - m) - gTop);
                Int32 kw = Math.Max(1, (size - (m * 2) - (gapX * 2)) / 3);
                Int32 kh = Math.Max(1, (gAvailH - (gapY * 2)) / 3);
                for (Int32 r = 0; r < 3; r++)
                {
                    for (Int32 c = 0; c < 3; c++)
                    {
                        UInt32 kc = (c == 2 && r == 2) ? FramebufferCanvas.Hex(0xE88224) : FramebufferCanvas.Hex(0xDCE2EA);
                        fb.FillRect(x + m + (c * (kw + gapX)), gTop + (r * (kh + gapY)), kw, kh, kc);
                    }
                }

                fb.StrokeRoundedRect(x, y, size, size, rad / 2, 1, FramebufferCanvas.Rgba(255, 255, 255, 95));
                return;
            }

            case "compass":
            {
                // Round brushed-steel compass bezel with crimson north needle
                Int32 r = (size * 46) / 100;
                fb.FillCircle(cx, cy + Math.Max(2, size / 22), r, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillCircle(cx, cy, r, FramebufferCanvas.Hex(0x8893A0));
                fb.FillCircle(cx, cy, (r * 86) / 100, FramebufferCanvas.Hex(0x222934));
                fb.DrawThickLine(cx, cy, cx + ((r * 48) / 100), cy - ((r * 48) / 100), Math.Max(3, size / 16), FramebufferCanvas.Hex(0xE03A3A));
                fb.DrawThickLine(cx, cy, cx - ((r * 48) / 100), cy + ((r * 48) / 100), Math.Max(3, size / 16), FramebufferCanvas.Hex(0xE2E8F0));
                fb.FillCircle(cx, cy, Math.Max(2, size / 15), FramebufferCanvas.Hex(0xF8FAFC));
                return;
            }

            case "battery":
            {
                // Brushed metallic battery canister with bright lime charge fill
                Int32 bw = (size * 64) / 100;
                Int32 bh = (size * 80) / 100;
                Int32 bx = cx - (bw / 2);
                Int32 by = y + ((size - bh) / 2) + 2;
                fb.FillRect(cx - (bw / 4), by - Math.Max(4, size / 12), bw / 2, Math.Max(4, size / 12), FramebufferCanvas.Hex(0xAEB8C4));
                fb.FillGlossyRoundedRect(bx, by, bw, bh, 5, FramebufferCanvas.Hex(0x525B66), FramebufferCanvas.Hex(0x282E36), glossySheen: false);
                fb.FillRect(bx + 4, by + ((bh * 22) / 100), bw - 8, bh - ((bh * 22) / 100) - 4, FramebufferCanvas.Hex(0x8CC63F));
                fb.StrokeRoundedRect(bx, by, bw, bh, 5, 1, FramebufferCanvas.Hex(0xC8D2DE));
                return;
            }

            case "terminal":
            {
                // Sleek brushed graphite console window with top bar and centered luminous prompt
                fb.FillRoundedRect(x + 1, y + Math.Max(2, size / 22), size, size, rad, FramebufferCanvas.Rgba(0, 0, 0, 115));
                fb.FillGlossyRoundedRect(x, y, size, size, rad, FramebufferCanvas.Hex(0x2F3642), FramebufferCanvas.Hex(0x14181F), glossySheen: glossy);
                Int32 hdrH = Math.Max(6, (size * 22) / 100);
                fb.FillRoundedRect(x + 1, y + 1, size - 2, hdrH, Math.Max(3, rad - 2), FramebufferCanvas.Hex(0x3D4656));
                fb.FillRect(x + 1, y + hdrH - 2, size - 2, 2, FramebufferCanvas.Hex(0x3D4656));
                Int32 dotR = Math.Max(1, size / 24);
                Int32 dotY = y + (hdrH / 2) + 1;
                fb.FillCircle(x + Math.Max(5, size / 7), dotY, dotR, FramebufferCanvas.Hex(0xE85D5D));
                fb.FillCircle(x + Math.Max(9, (size * 24) / 100), dotY, dotR, FramebufferCanvas.Hex(0xEAB34B));
                fb.FillCircle(x + Math.Max(13, (size * 34) / 100), dotY, dotR, FramebufferCanvas.Hex(0x6CC644));
                fb.StrokeRoundedRect(x, y, size, size, rad, 1, FramebufferCanvas.Rgba(255, 255, 255, 105));
                Int32 bodyCy = y + hdrH + ((size - hdrH) / 2);
                fb.DrawGlyphCentered(cx, bodyCy, LumuiDesignTokens.Glyphs.Terminal, (size * 38) / 100, 4, FramebufferCanvas.Hex(0xE8F6E8));
                return;
            }

            default:
            {
                UInt32 baseCol = BrandColorForApp(id, FramebufferCanvas.Hex(0x3B74D4));
                DrawAuraAppIcon(fb, x, y, size, baseCol, IconForApp(id), (size * 44) / 100, glossy);
                return;
            }
        }
    }

    /// <summary>
    /// Draws a tactile glossy rounded-square app icon in the Aura design language
    /// (soft drop shadow, vertical depth gradient, optional top specular sheen, hairline highlight, centered glyph).
    /// </summary>
    public static void DrawAuraAppIcon(
        FramebufferCanvas fb,
        Int32 x, Int32 y, Int32 size,
        UInt32 baseColor,
        Int32 glyph,
        Int32 glyphPx,
        Boolean glossySheen = true)
    {
        Int32 rad = Math.Max(6, (size * 20) / 100);
        fb.FillRoundedRect(x + 1, y + Math.Max(2, fb.Sc(2.2f)), size, size, rad, FramebufferCanvas.Rgba(0, 0, 0, 110));
        UInt32 topCol = LightenColor(baseColor, 0.16f);
        UInt32 botCol = DarkenColor(baseColor, 0.68f);
        fb.FillGlossyRoundedRect(x, y, size, size, rad, topCol, botCol, glossySheen);
        fb.StrokeRoundedRect(x, y, size, size, rad, Math.Max(1, fb.Sc(1.0f)), FramebufferCanvas.Rgba(255, 255, 255, 96));
        fb.DrawGlyphCentered(x + (size / 2), y + (size / 2) + Math.Max(1, fb.Sc(1.2f)), glyph, glyphPx, 4, FramebufferCanvas.Rgba(0, 0, 0, 95));
        fb.DrawGlyphCentered(x + (size / 2), y + (size / 2), glyph, glyphPx, 4, FramebufferCanvas.Hex(0xFFFFFF));
    }

    public static void DrawButton(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 x, Int32 y, Int32 w, Int32 h,
        UInt32 bg, UInt32 border, UInt32 fg,
        String label, Int32 px, Int32 style,
        LiteAction action, Int32 param = 0, String? strParam = null)
    {
        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;
        UInt32 effFg = fg;
        if (aura)
        {
            Int32 rad = Math.Min(fb.Sc(8), h / 3);
            if ((bg >> 24) > 0)
            {
                fb.FillGlossyRoundedRect(x, y, w, h, rad, LightenColor(bg, 0.12f), DarkenColor(bg, 0.80f), glossySheen: true);
                if ((bg >> 24) > 200 && fg == FramebufferCanvas.Hex(0xFFFFFF))
                {
                    effFg = ContrastInkFor(bg);
                }
            }

            UInt32 brd = (border >> 24) > 0 ? border : FramebufferCanvas.Rgba(255, 255, 255, 76);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), brd);
        }
        else
        {
            fb.FillRect(x, y, w, h, bg);
            if ((border >> 24) > 0)
            {
                fb.StrokeRect(x, y, w, h, fb.Sc(1.0f), border);
            }
        }

        String shownLabel = label.Length > 1 ? LumuiLocale.T(label) : label;
        Int32 tw = fb.MeasureText(shownLabel, px, style);
        Int32 tx = Math.Max(x + fb.Sc(8), x + ((w - tw) / 2));
        Int32 ty = y + ((h + ((px * 7) / 10)) / 2);
        fb.DrawText(tx, ty, shownLabel, px, style, effFg, w - fb.Sc(12));
        AddHit(fb, hits, x, y, w, h, action, param, strParam);
    }

    public static void DrawIconButton(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 x, Int32 y, Int32 w, Int32 h,
        UInt32 bg, UInt32 border, UInt32 fg,
        Int32 glyph, Int32 iconPx, Int32 iconStyle,
        LiteAction action, Int32 param = 0, String? strParam = null)
    {
        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;
        UInt32 effFg = fg;
        if (aura && ((bg >> 24) > 0 || (border >> 24) > 0))
        {
            Int32 rad = Math.Min(fb.Sc(8), Math.Min(w, h) / 3);
            if ((bg >> 24) > 0)
            {
                fb.FillGlossyRoundedRect(x, y, w, h, rad, LightenColor(bg, 0.12f), DarkenColor(bg, 0.80f), glossySheen: true);
                if ((bg >> 24) > 200 && fg == FramebufferCanvas.Hex(0xFFFFFF))
                {
                    effFg = ContrastInkFor(bg);
                }
            }

            if ((border >> 24) > 0)
            {
                fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), border);
            }
        }
        else
        {
            fb.FillRect(x, y, w, h, bg);
            if ((border >> 24) > 0)
            {
                fb.StrokeRect(x, y, w, h, fb.Sc(1.0f), border);
            }
        }

        fb.DrawGlyphCentered(x + (w / 2), y + (h / 2), glyph, iconPx, iconStyle, effFg);
        AddHit(fb, hits, x, y, w, h, action, param, strParam);
    }

    public static void DrawCircleAction(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 cx, Int32 cy, Int32 radius,
        UInt32 borderCol, UInt32 iconCol,
        Int32 glyph, Int32 iconPx,
        LiteAction action, Int32 param = 0, String? strParam = null)
    {
        if (LumosPresentationRegistry.Current.IsAuraChrome)
        {
            Int32 sz = radius * 2;
            Int32 x = cx - radius;
            Int32 y = cy - radius;
            Int32 rad = Math.Max(4, fb.Sc(7));
            Single iconLuma = ((0.299f * ((iconCol >> 16) & 0xFFU)) + (0.587f * ((iconCol >> 8) & 0xFFU)) + (0.114f * (iconCol & 0xFFU))) / 255.0f;
            if (iconLuma >= 0.45f)
            {
                fb.FillGlossyRoundedRect(x, y, sz, sz, rad, FramebufferCanvas.Rgba(62, 70, 82, 220), FramebufferCanvas.Rgba(28, 33, 42, 235), glossySheen: true);
                fb.StrokeRoundedRect(x, y, sz, sz, rad, 1, FramebufferCanvas.Rgba(255, 255, 255, 80));
                fb.DrawGlyphCentered(cx, cy, glyph, iconPx, 3, FramebufferCanvas.Hex(0xFFFFFF));
            }
            else
            {
                fb.FillGlossyRoundedRect(x, y, sz, sz, rad, FramebufferCanvas.Rgba(250, 252, 255, 232), FramebufferCanvas.Rgba(222, 230, 240, 240), glossySheen: true);
                fb.StrokeRoundedRect(x, y, sz, sz, rad, 1, FramebufferCanvas.Rgba(158, 174, 196, 156));
                fb.DrawGlyphCentered(cx, cy, glyph, iconPx, 3, iconCol);
            }
        }
        else
        {
            fb.CircleOutline(cx, cy, radius, fb.Sc(1.5f), borderCol);
            fb.DrawGlyphCentered(cx, cy, glyph, iconPx, 3, iconCol);
        }

        AddHit(fb, hits, cx - radius - fb.Sc(10), cy - radius - fb.Sc(10), (radius * 2) + fb.Sc(20), (radius * 2) + fb.Sc(20), action, param, strParam);
    }

    /// <summary>
    /// Rectangular editorial LUMUI toggle switch matching wpo_mag_07_settings_lumui.png!
    /// </summary>
    public static void DrawToggleRow(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 x, Int32 y, Int32 w, Int32 h,
        String title, String? subtitle, Boolean isOn,
        LiteAction action, Int32 param = 0, String? strParam = null)
    {
        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;
        if (aura)
        {
            Int32 rad = fb.Sc(9);
            fb.FillGlossyRoundedRect(x, y, w, h, rad, LightenColor(th.Surface, 0.04f), DarkenColor(th.Surface, 0.94f), glossySheen: false);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), th.Hairline);
        }
        else
        {
            fb.FillRect(x, y, w, h, th.Surface);
            fb.StrokeRect(x, y, w, h, fb.Sc(1.0f), th.Hairline);
        }

        Int32 swW = fb.Sc(46);
        Int32 swH = fb.Sc(22);
        Int32 swX = x + w - fb.Sc(14) - swW;
        Int32 swY = y + ((h - swH) / 2);

        String stateLbl = LumuiLocale.T(isOn ? "On" : "Off");
        Int32 stPx = fb.Sc(12);
        Int32 stW = fb.MeasureText(stateLbl, stPx, 1);
        fb.DrawText(swX - stW - fb.Sc(10), y + ((h + ((stPx * 7) / 10)) / 2), stateLbl, stPx, 1, isOn ? th.InkAccent : th.Ink2, stW + 6);

        Int32 textMaxW = swX - x - stW - fb.Sc(28);
        String locTitle = LumuiLocale.T(title);
        if (!String.IsNullOrEmpty(subtitle))
        {
            fb.DrawText(x + fb.Sc(14), y + fb.Sc(23), locTitle, fb.TSc(14), 1, th.Ink, textMaxW);
            fb.DrawText(x + fb.Sc(14), y + fb.Sc(42), LumuiLocale.T(subtitle), fb.Sc(11), 0, th.Ink2, textMaxW);
        }
        else
        {
            Int32 tpx = fb.TSc(14);
            fb.DrawText(x + fb.Sc(14), y + ((h + ((tpx * 7) / 10)) / 2), locTitle, tpx, 1, th.Ink, textMaxW);
        }

        if (aura)
        {
            Int32 pillR = swH / 2;
            fb.FillGlossyRoundedRect(swX, swY, swW, swH, pillR, isOn ? LightenColor(th.Accent, 0.14f) : th.Surface2, isOn ? DarkenColor(th.Accent, 0.78f) : DarkenColor(th.Surface2, 0.85f), glossySheen: true);
            fb.StrokeRoundedRect(swX, swY, swW, swH, pillR, Math.Max(1, fb.Sc(1.0f)), isOn ? th.Accent : th.Ink2);
            Int32 knobR = Math.Max(5, (swH / 2) - fb.Sc(2));
            Int32 knobCx = isOn ? (swX + swW - pillR) : (swX + pillR);
            fb.FillCircle(knobCx, swY + pillR, knobR, FramebufferCanvas.Hex(0xFFFFFF));
        }
        else
        {
            fb.FillRect(swX, swY, swW, swH, isOn ? th.Accent : th.Surface2);
            fb.StrokeRect(swX, swY, swW, swH, fb.Sc(1.5f), isOn ? th.Accent : th.Ink2);
            Int32 thumbW = fb.Sc(13);
            Int32 thumbX = isOn ? (swX + swW - thumbW - fb.Sc(2)) : (swX + fb.Sc(2));
            fb.FillRect(thumbX, swY + fb.Sc(2), thumbW, swH - fb.Sc(4), isOn ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink);
        }

        AddHit(fb, hits, x, y, w, h, action, param, strParam);
    }

    public static List<(Int32 X, Int32 Glyph)> ComputeStatusBarLeftIcons(
        FramebufferCanvas fb,
        Boolean wifiOn,
        Boolean headsetConnected,
        Boolean bluetoothConnected,
        Boolean usbAudioActive,
        Boolean fmPower)
    {
        List<(Int32 X, Int32 Glyph)> icons = [];
        Int32 lx = fb.Sc(18);
        Int32 step = fb.Sc(22);

        icons.Add((lx, 0xF012)); // Signal
        lx += step;

        if (wifiOn)
        {
            icons.Add((lx, LumuiDesignTokens.Glyphs.Wifi));
            lx += step;
        }

        if (headsetConnected)
        {
            icons.Add((lx, LumuiDesignTokens.Glyphs.Headphones));
            lx += step;
        }

        if (bluetoothConnected)
        {
            icons.Add((lx, LumuiDesignTokens.Glyphs.Bluetooth));
            lx += step;
        }

        if (usbAudioActive)
        {
            icons.Add((lx, LumuiDesignTokens.Glyphs.Usb));
            lx += step;
        }

        if (fmPower)
        {
            icons.Add((lx, LumuiDesignTokens.Glyphs.Broadcast));
        }

        return icons;
    }

    public static void DrawStatusBar(
        FramebufferCanvas fb,
        LiteTheme th,
        Boolean onLightHero,
        Boolean wifiOn,
        Boolean fmPower,
        Boolean batterySaver,
        Int32 batteryPct,
        Boolean isCharging,
        Boolean headsetConnected = false,
        Boolean bluetoothConnected = false,
        Boolean usbAudioActive = false)
    {
        Int32 barH = fb.Sc(26);
        Boolean auraBar = LumosPresentationRegistry.Current.IsAuraStatusBar;
        UInt32 fg;
        if (auraBar)
        {
            if (th.IsDark)
            {
                fb.FillVGradAlpha(0, 0, fb.Width, barH, FramebufferCanvas.Rgba(22, 26, 32, 208), FramebufferCanvas.Rgba(10, 12, 16, 224));
                fb.FillRect(0, barH - 1, fb.Width, 1, FramebufferCanvas.Rgba(255, 255, 255, 34));
                fg = FramebufferCanvas.Hex(0xF6F8FA);
            }
            else
            {
                fb.FillVGradAlpha(0, 0, fb.Width, barH, FramebufferCanvas.Rgba(246, 249, 253, 224), FramebufferCanvas.Rgba(228, 236, 245, 236));
                fb.FillRect(0, barH - 1, fb.Width, 1, FramebufferCanvas.Rgba(160, 174, 194, 128));
                fg = FramebufferCanvas.Hex(0x161D26);
            }
        }
        else
        {
            UInt32 barBg = th.IsDark
                ? FramebufferCanvas.Rgba(11, 13, 18, 200)
                : (onLightHero ? FramebufferCanvas.Rgba(218, 222, 230, 175) : th.Bg);
            fg = th.IsDark ? FramebufferCanvas.Hex(0xF3F5F8) : FramebufferCanvas.Hex(0x161C28);
            fb.FillRect(0, 0, fb.Width, barH, barBg);
        }

        Int32 cy = barH / 2;
        UInt32 auraAccent = th.InkAccent;
        UInt32 iconColor = auraBar ? (th.IsDark ? FramebufferCanvas.Hex(0xE8EEF4) : FramebufferCanvas.Hex(0x222C38)) : fg;
        Int32 iconSize = fb.Sc(11);
        List<(Int32 X, Int32 Glyph)> leftIcons = ComputeStatusBarLeftIcons(fb, wifiOn, headsetConnected, bluetoothConnected, usbAudioActive, fmPower);
        for (Int32 i = 0; i < leftIcons.Count; i++)
        {
            (Int32 lx, Int32 glyph) = leftIcons[i];
            Int32 style = i == 0 ? 4 : 3;
            UInt32 col = glyph switch
            {
                0xF012 => auraBar ? auraAccent : fg,
                LumuiDesignTokens.Glyphs.Bluetooth or LumuiDesignTokens.Glyphs.Usb => auraBar ? auraAccent : iconColor,
                LumuiDesignTokens.Glyphs.Broadcast => th.Accent,
                _ => iconColor
            };
            fb.DrawGlyphCentered(lx, cy, glyph, iconSize, style, col);
        }

        String clk = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());
        Int32 px = fb.Sc(12);
        Int32 tw = fb.MeasureText(clk, px, 1);
        Int32 tx = fb.Width - fb.Sc(12) - tw;
        fb.DrawText(tx, fb.Sc(17), clk, px, 1, fg, tw + 8);

        Int32 bw = fb.Sc(20);
        Int32 bh = fb.Sc(10);
        Int32 bx = tx - bw - fb.Sc(10);
        Int32 by = cy - (bh / 2);
        UInt32 batCol = batterySaver ? th.Warn : (isCharging || auraBar ? auraAccent : fg);
        fb.StrokeRect(bx, by, bw, bh, fb.Sc(1.2f), auraBar ? fg : batCol);
        fb.FillRect(bx + bw, by + fb.Sc(3), fb.Sc(2), bh - fb.Sc(6), auraBar ? fg : batCol);
        Int32 fillW = Math.Max(2, ((bw - fb.Sc(4)) * Math.Clamp(batteryPct, 0, 100)) / 100);
        fb.FillRect(bx + fb.Sc(2), by + fb.Sc(2), fillW, bh - fb.Sc(4), batCol);

        if (isCharging)
        {
            fb.DrawGlyphCentered(bx - fb.Sc(12), cy, 0xF0E7, fb.Sc(10), 4, th.Ok);
        }
        else
        {
            fb.DrawGlyphCentered(bx - fb.Sc(14), cy, 0xF0F3, fb.Sc(10), 3, auraBar ? (th.IsDark ? FramebufferCanvas.Hex(0xB8C2CE) : FramebufferCanvas.Hex(0x5A6878)) : th.Ink2);
        }
    }

    public static void DrawToastBanner(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        String appId,
        String appName,
        String message,
        RgbaImage? lumosIconWhite = null,
        Int32 navH = 0)
    {
        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        Boolean isSystemLumos = String.Equals(appId, "lumos", StringComparison.OrdinalIgnoreCase) ||
                                String.Equals(appId, "system", StringComparison.OrdinalIgnoreCase);

        // 1. Aura Smoked-Glass Floating Pill Toast (distinctive Aura look: glossy smoked glass, bespoke app icon, 2-line hierarchy!)
        if (pres.IsAuraToasts)
        {
            Int32 barH = LumuiChrome.StatusBarHeight(fb);
            Int32 pad = fb.Sc(10);
            Int32 tw = Math.Min(fb.Width - (pad * 2), fb.Sc(460));
            Int32 tx0 = (fb.Width - tw) / 2;
            Int32 thCard = fb.Sc(56);
            Int32 ty0 = barH + fb.Sc(8);
            Int32 rad = fb.Sc(12);

            fb.FillRoundedRect(tx0, ty0 + fb.Sc(4), tw, thCard, rad, FramebufferCanvas.Rgba(0, 0, 0, (Byte)(th.IsDark ? 128 : 44)));
            DrawAuraSmokedCard(fb, tx0, ty0, tw, thCard, rad, alpha: 236, isDark: th.IsDark);
            fb.FillRoundedRect(tx0 + fb.Sc(3), ty0 + fb.Sc(10), Math.Max(3, fb.Sc(3.5f)), thCard - fb.Sc(20), fb.Sc(2), th.Accent);

            // Left bespoke Aura app icon (or glossy LUMOS emblem for system notices)
            Int32 iconSz = fb.Sc(34);
            Int32 iconX = tx0 + fb.Sc(13);
            Int32 iconY = ty0 + ((thCard - iconSz) / 2);
            if (isSystemLumos)
            {
                fb.FillGlossyRoundedRect(iconX, iconY, iconSz, iconSz, fb.Sc(8), LightenColor(th.Accent, 0.16f), DarkenColor(th.Accent, 0.72f), glossySheen: pres.AuraGlossyIcons);
                fb.StrokeRoundedRect(iconX, iconY, iconSz, iconSz, fb.Sc(8), 1, FramebufferCanvas.Rgba(255, 255, 255, 110));
                if (lumosIconWhite is not null)
                {
                    Int32 inner = fb.Sc(20);
                    BlitIconFitTinted(fb, lumosIconWhite, iconX + ((iconSz - inner) / 2), iconY + ((iconSz - inner) / 2), inner, inner, 0xFFFFFFU);
                }
                else
                {
                    fb.DrawGlyphCentered(iconX + (iconSz / 2), iconY + (iconSz / 2), LumuiDesignTokens.Glyphs.Bell, fb.Sc(15), 4, FramebufferCanvas.Hex(0xFFFFFF));
                }
            }
            else if (pres.IsAuraAppIcons)
            {
                DrawAuraBespokeIcon(fb, appId, iconX, iconY, iconSz, pres.AuraGlossyIcons);
            }
            else
            {
                DrawAuraAppIcon(fb, iconX, iconY, iconSz, BrandColorForApp(appId, th.Accent), IconForApp(appId), fb.Sc(15), pres.AuraGlossyIcons);
            }

            // Crisp two-line Aura typography: bold App Name + luminous silver Message
            Int32 closeW = fb.Sc(40);
            Int32 textX = iconX + iconSz + fb.Sc(11);
            Int32 textMaxW = Math.Max(fb.Sc(60), (tx0 + tw - closeW) - textX);
            String titleTxt = TruncateToFit(fb, LumuiLocale.T(appName), fb.Sc(13), 1, textMaxW);
            String bodyTxt = TruncateToFit(fb, LumuiLocale.T(message), fb.Sc(12), 0, textMaxW);
            fb.DrawText(textX, ty0 + fb.Sc(23), titleTxt, fb.Sc(13), 1, th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, textMaxW);
            fb.DrawText(textX, ty0 + fb.Sc(42), bodyTxt, fb.Sc(12), 0, th.IsDark ? FramebufferCanvas.Rgba(220, 228, 238, 236) : th.Ink2, textMaxW);

            // Subtle translucent circular close pill
            Int32 cx = tx0 + tw - fb.Sc(22);
            Int32 cy = ty0 + (thCard / 2);
            fb.FillCircle(cx, cy, fb.Sc(11), th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 28) : FramebufferCanvas.Rgba(24, 34, 48, 22));
            fb.DrawGlyphCentered(cx, cy, 0xF00D, fb.Sc(10), 4, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 220) : th.Ink);

            AddHit(fb, hits, tx0, ty0, tw - closeW, thCard, isSystemLumos ? LiteAction.DismissToast : LiteAction.OpenToastApp, 0, isSystemLumos ? null : appId);
            AddHit(fb, hits, tx0 + tw - closeW, ty0, closeW, thCard, LiteAction.DismissToast);
            return;
        }

        // 2. Floating or Bottom-Pill Toast variant (keeps status bar visible!)
        if (pres.FloatingToasts)
        {
            Int32 barH = LumuiChrome.StatusBarHeight(fb);
            Int32 pad = fb.Sc(10);
            Int32 tw = Math.Min(fb.Width - (pad * 2), fb.Sc(440));
            Int32 tx0 = (fb.Width - tw) / 2;
            Int32 hPill = fb.Sc(46);
            Int32 ty0 = pres.BottomPillToasts
                ? Math.Max(barH + fb.Sc(8), fb.Height - navH - hPill - fb.Sc(82))
                : (barH + fb.Sc(8));
            Int32 rad = pres.BottomPillToasts ? (hPill / 2) : fb.Sc(6);

            fb.FillRoundedRect(tx0, ty0 + fb.Sc(3), tw, hPill, rad, FramebufferCanvas.Rgba(0, 0, 0, 110));
            fb.FillRoundedRect(tx0, ty0, tw, hPill, rad, th.Accent);
            fb.StrokeRoundedRect(tx0, ty0, tw, hPill, rad, 1, FramebufferCanvas.Rgba(255, 255, 255, 68));

            Int32 sq = fb.Sc(24);
            Int32 ix0 = tx0 + fb.Sc(12);
            Int32 iy0 = ty0 + ((hPill - sq) / 2);
            if (isSystemLumos && lumosIconWhite is not null)
            {
                Int32 inner = fb.Sc(16);
                BlitIconFitTinted(fb, lumosIconWhite, ix0 + ((sq - inner) / 2), iy0 + ((sq - inner) / 2), inner, inner, 0xFFFFFFU);
            }
            else
            {
                fb.DrawGlyphCentered(ix0 + (sq / 2), iy0 + (sq / 2), IconForApp(appId), fb.Sc(13), 3, FramebufferCanvas.Hex(0xFFFFFF));
            }

            Int32 closeW = fb.Sc(38);
            Int32 textX = ix0 + sq + fb.Sc(8);
            Int32 textAvail = Math.Max(fb.Sc(60), (tx0 + tw - closeW) - textX);
            Int32 nameMax = Math.Min(fb.Sc(100), textAvail / 2);
            Int32 nameW = fb.DrawText(textX, ty0 + fb.Sc(28), LumuiLocale.T(appName), fb.Sc(13), 1, FramebufferCanvas.Hex(0xFFFFFF), nameMax);
            Int32 msgX = textX + nameW + fb.Sc(8);
            Int32 msgMax = Math.Max(fb.Sc(36), (tx0 + tw - closeW) - msgX);
            String fittedMsg = TruncateToFit(fb, LumuiLocale.T(message), fb.Sc(12.5f), 0, msgMax);
            fb.DrawText(msgX, ty0 + fb.Sc(28), fittedMsg, fb.Sc(12.5f), 0, FramebufferCanvas.Rgba(255, 255, 255, 238), msgMax);

            fb.DrawGlyphCentered(tx0 + tw - fb.Sc(20), ty0 + (hPill / 2), 0xF00D, fb.Sc(11.5f), 3, FramebufferCanvas.Rgba(255, 255, 255, 215));
            AddHit(fb, hits, tx0, ty0, tw - closeW, hPill, isSystemLumos ? LiteAction.DismissToast : LiteAction.OpenToastApp, 0, isSystemLumos ? null : appId);
            AddHit(fb, hits, tx0 + tw - closeW, ty0, closeW, hPill, LiteAction.DismissToast);
            return;
        }

        // 3. Classic Mosaic Full-Width Top Accent Toast Banner
        Int32 h = fb.Sc(42);
        fb.FillRect(0, 0, fb.Width, h, th.Accent);
        fb.FillVGradAlpha(0, h, fb.Width, fb.Sc(5), FramebufferCanvas.Rgba(0, 0, 0, 92), FramebufferCanvas.Rgba(0, 0, 0, 0));

        Int32 padM = fb.Sc(14);
        Int32 sqM = fb.Sc(24);
        Int32 syM = (h - sqM) / 2;
        fb.FillRect(padM, syM, sqM, sqM, FramebufferCanvas.Rgba(0, 0, 0, 62));

        if (isSystemLumos && lumosIconWhite is not null)
        {
            Int32 iconTarget = fb.Sc(16);
            Int32 ix = padM + ((sqM - iconTarget) / 2);
            Int32 iy = syM + ((sqM - iconTarget) / 2);
            BlitIconFitTinted(fb, lumosIconWhite, ix, iy, iconTarget, iconTarget, 0xFFFFFFU);
        }
        else
        {
            fb.DrawGlyphCentered(padM + (sqM / 2), syM + (sqM / 2), IconForApp(appId), fb.Sc(12.5f), 3, FramebufferCanvas.Hex(0xFFFFFF));
        }

        Int32 tx = padM + sqM + fb.Sc(10);
        Int32 closeReserve = fb.Sc(42);
        Int32 textAvailM = Math.Max(fb.Sc(60), fb.Width - tx - closeReserve);
        Int32 nameMaxM = Math.Min(fb.Sc(110), textAvailM / 2);
        Int32 nameWM = fb.DrawText(tx, fb.Sc(26), LumuiLocale.T(appName), fb.Sc(13), 1, FramebufferCanvas.Hex(0xFFFFFF), nameMaxM);
        Int32 msgXM = tx + nameWM + fb.Sc(8);
        Int32 msgMaxM = Math.Max(fb.Sc(36), (fb.Width - closeReserve) - msgXM);
        String fittedMsgM = TruncateToFit(fb, LumuiLocale.T(message), fb.Sc(12.5f), 0, msgMaxM);
        fb.DrawText(msgXM, fb.Sc(26), fittedMsgM, fb.Sc(12.5f), 0, FramebufferCanvas.Rgba(255, 255, 255, 238), msgMaxM);

        Int32 cxM = fb.Width - fb.Sc(22);
        fb.DrawGlyphCentered(cxM, h / 2, 0xF00D, fb.Sc(12), 3, FramebufferCanvas.Rgba(255, 255, 255, 210));

        if (!isSystemLumos)
        {
            AddHit(fb, hits, 0, 0, fb.Width - closeReserve, h, LiteAction.OpenToastApp, 0, appId);
        }
        else
        {
            AddHit(fb, hits, 0, 0, fb.Width - closeReserve, h, LiteAction.DismissToast);
        }

        AddHit(fb, hits, fb.Width - closeReserve, 0, closeReserve, h, LiteAction.DismissToast);
    }

    public static void BlitIconFitTinted(FramebufferCanvas fb, RgbaImage src, Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH, UInt32 rgb)
    {
        if (src.Width <= 0 || src.Height <= 0 || dstW <= 0 || dstH <= 0) return;
        if (fb.IsVectorRecordOnly)
        {
            fb.EmitImageTintedScaled(src, dstX, dstY, dstW, dstH, rgb);
            return;
        }

        if (src.Width == dstW && src.Height == dstH)
        {
            fb.BlitAlphaTinted(src, dstX, dstY, rgb);
            return;
        }

        UInt32[] tmp = new UInt32[dstW * dstH];
        for (Int32 y = 0; y < dstH; y++)
        {
            Int32 sy = (y * src.Height) / dstH;
            Int32 sRow = sy * src.Width;
            Int32 dRow = y * dstW;
            for (Int32 x = 0; x < dstW; x++)
            {
                Int32 sx = (x * src.Width) / dstW;
                tmp[dRow + x] = src.Pixels[sRow + sx];
            }
        }

        fb.BlitAlphaTinted(new RgbaImage(dstW, dstH, tmp), dstX, dstY, rgb);
    }

    private static String TruncateToFit(FramebufferCanvas fb, String text, Int32 px, Int32 style, Int32 maxWidth)
    {
        if (String.IsNullOrEmpty(text) || fb.MeasureText(text, px, style) <= maxWidth)
        {
            return text;
        }

        const String ell = "…";
        Int32 ellW = fb.MeasureText(ell, px, style);
        Int32 len = text.Length;
        while (len > 1 && fb.MeasureText(text[..len], px, style) + ellW > maxWidth)
        {
            len--;
        }

        return text[..len].TrimEnd() + ell;
    }

    public static void DrawVolumeOverlay(FramebufferCanvas fb, LiteTheme th, Int32 volPct)
    {
        Int32 h = fb.Sc(46);
        Int32 pad = fb.Sc(18);
        fb.FillRect(0, 0, fb.Width, h, FramebufferCanvas.Hex(0x11141C));
        fb.FillRect(0, h - fb.Sc(2), fb.Width, fb.Sc(2), th.Accent);

        Int32 cy = h / 2;
        Int32 icon = volPct <= 0 ? 0xF6A9 : (volPct < 45 ? 0xF027 : 0xF028);
        fb.DrawGlyphCentered(pad + fb.Sc(10), cy, icon, fb.Sc(16), 3, FramebufferCanvas.Hex(0xFFFFFF));

        Int32 bx = pad + fb.Sc(34);
        Int32 bw = fb.Width - bx - fb.Sc(64);
        Int32 bh = fb.Sc(5);
        fb.FillRect(bx, cy - (bh / 2), bw, bh, FramebufferCanvas.Rgba(255, 255, 255, 48));
        fb.FillRect(bx, cy - (bh / 2), (bw * Math.Clamp(volPct, 0, 100)) / 100, bh, th.Accent);

        String pct = $"{volPct}%";
        Int32 pw = fb.MeasureText(pct, fb.Sc(13), 1);
        fb.DrawText(fb.Width - pad - pw, fb.Sc(28), pct, fb.Sc(13), 1, FramebufferCanvas.Hex(0xFFFFFF), pw + 8);
    }

    public static void DrawSoftNavBar(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 navH,
        RgbaImage? lumosIconWhite,
        LiteAction backAction,
        LiteAction homeAction,
        LiteAction searchAction)
    {
        if (navH <= 0)
        {
            return;
        }

        Int32 y = fb.Height - navH;
        fb.FillRect(0, y, fb.Width, navH, FramebufferCanvas.Hex(0x0A0B0F));
        fb.FillRect(0, y, fb.Width, Math.Max(1, fb.Sc(1.0f)), FramebufferCanvas.Rgba(255, 255, 255, 28));

        Int32 bw = fb.Width / 3;
        Int32 cy = y + (navH / 2);
        UInt32 white = FramebufferCanvas.Hex(0xFFFFFF);

        fb.DrawGlyphCentered(bw / 2, cy, 0xF060, fb.Sc(16), 3, white);
        AddHit(fb, hits, 0, y, bw, navH, backAction);

        if (lumosIconWhite is not null)
        {
            Int32 ix = bw + ((bw - lumosIconWhite.Width) / 2);
            Int32 iy = y + ((navH - lumosIconWhite.Height) / 2);
            fb.BlitAlphaTinted(lumosIconWhite, ix, iy, 0xFFFFFFU);
        }
        else
        {
            fb.DrawGlyphCentered(bw + (bw / 2), cy, 0xF0EB, fb.Sc(17), 3, white);
        }

        AddHit(fb, hits, bw, y, bw, navH, homeAction);

        fb.DrawGlyphCentered((bw * 2) + (bw / 2), cy, 0xF002, fb.Sc(15), 3, white);
        AddHit(fb, hits, bw * 2, y, fb.Width - (bw * 2), navH, searchAction);
    }

    public static void DrawSlider(
        FramebufferCanvas fb,
        LiteTheme th,
        Int32 x, Int32 y, Int32 w,
        Int32 iconGlyph,
        String label,
        Int32 percent,
        Int32 minVal,
        out Int32 sliderH)
    {
        sliderH = fb.Sc(48);
        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;
        if (aura)
        {
            Int32 rad = fb.Sc(8);
            fb.FillGlossyRoundedRect(x, y, w, sliderH, rad, LightenColor(th.Surface, 0.04f), DarkenColor(th.Surface, 0.92f), glossySheen: false);
            fb.StrokeRoundedRect(x, y, w, sliderH, rad, Math.Max(1, fb.Sc(1.0f)), th.Hairline);
        }
        else
        {
            fb.FillRect(x, y, w, sliderH, th.Surface);
            fb.StrokeRect(x, y, w, sliderH, fb.Sc(1.0f), th.Hairline);
        }

        Int32 pad = fb.Sc(12);
        Int32 lblPx = fb.Sc(12);
        fb.DrawGlyphCentered(x + pad + fb.Sc(8), y + fb.Sc(14), iconGlyph, fb.Sc(13), 3, th.Ink2);
        fb.DrawText(x + pad + fb.Sc(24), y + fb.Sc(18), LumuiLocale.T(label), lblPx, 1, th.Ink, (w * 2) / 3);

        String pctStr = $"{percent}%";
        Int32 pw = fb.MeasureText(pctStr, lblPx, 1);
        fb.DrawText(x + w - pad - pw, y + fb.Sc(18), pctStr, lblPx, 1, th.InkAccent, pw + 8);

        Int32 tx = x + pad;
        Int32 tw = w - (pad * 2);
        Int32 ty = y + fb.Sc(33);
        Int32 thk = fb.Sc(4);
        if (aura)
        {
            fb.FillRoundedRect(tx, ty, tw, thk, thk / 2, th.Hairline);
        }
        else
        {
            fb.FillRect(tx, ty, tw, thk, th.Hairline);
        }

        Single span = Math.Max(1.0f, 100.0f - minVal);
        Single ratio = Math.Clamp((percent - minVal) / span, 0.0f, 1.0f);
        Int32 fw = (Int32)(ratio * tw);
        if (aura)
        {
            if (fw > 0) fb.FillRoundedRect(tx, ty, fw, thk, thk / 2, th.Accent);
            Int32 kw = fb.Sc(12);
            Int32 kh = fb.Sc(18);
            Int32 kx = Math.Clamp(tx + fw - (kw / 2), tx, tx + tw - kw);
            fb.FillGlossyRoundedRect(kx, ty - ((kh - thk) / 2), kw, kh, fb.Sc(3), FramebufferCanvas.Hex(0xFFFFFF), FramebufferCanvas.Hex(0xC8D2DE), glossySheen: false);
            fb.StrokeRoundedRect(kx, ty - ((kh - thk) / 2), kw, kh, fb.Sc(3), 1, th.Accent);
        }
        else
        {
            fb.FillRect(tx, ty, fw, thk, th.Accent);
            Int32 kw = fb.Sc(12);
            Int32 kh = fb.Sc(18);
            Int32 kx = Math.Clamp(tx + fw - (kw / 2), tx, tx + tw - kw);
            fb.FillRect(kx, ty - ((kh - thk) / 2), kw, kh, th.Ink);
            fb.StrokeRect(kx, ty - ((kh - thk) / 2), kw, kh, fb.Sc(1.5f), th.Accent);
        }
    }

    /// <summary>
    /// Ergonomic LUMOS On-Screen Keyboard (abc / ABC / &amp;123 / #+= / Accents):
    /// - Single uniform letter key width across Rows 1, 2, 3 so a..l are symmetrically indented 0.5 key
    ///   and z..m sit cleanly between wider Shift &amp; Backspace.
    /// - Live tactile key press highlight (th.Accent) + floating magnified key preview popup above finger.
    /// - Long-press alternate-character floating strip (a/e/i/o/u/n/c/s/y/d/z/./,/digits) with drag-to-select.
    /// </summary>
    public static Int32 KeyboardHeight(FramebufferCanvas fb, Boolean showSuggestions)
    {
        if (fb.SuppressSoftKeyboard) return 0;
        Boolean compact = LumosPresentationRegistry.Current.CompactKeyboard;
        if (fb.IsLandscape) return fb.Sc(showSuggestions ? (compact ? 156 : 174) : (compact ? 132 : 148));
        return fb.Sc(showSuggestions ? (compact ? 204 : 228) : (compact ? 174 : 196));
    }

    public static Char[] GetAlternateChars(Char ch)
    {
        Boolean upper = Char.IsUpper(ch);
        Char[]? raw = Char.ToLowerInvariant(ch) switch
        {
            'a' => ['a', 'á', 'à', 'â', 'ä', 'ã', 'å', 'æ'],
            'e' => ['e', 'é', 'è', 'ê', 'ë', '€'],
            'i' => ['i', 'í', 'ì', 'î', 'ï'],
            'o' => ['o', 'ó', 'ò', 'ô', 'ö', 'õ', 'ø'],
            'u' => ['u', 'ú', 'ù', 'û', 'ü'],
            'n' => ['n', 'ñ'],
            'c' => ['c', 'ç', '©'],
            's' => ['s', 'ß', '$'],
            'y' => ['y', 'ÿ', '¥'],
            'd' => ['d', 'ð'],
            'z' => ['z', 'ž'],
            '.' => ['.', '?', '!', ',', '-', ':', '/'],
            ',' => [',', ';', ':', '\'', '"'],
            '0' => ['0', '°'],
            '1' => ['1', '¹', '½'],
            '2' => ['2', '²'],
            '3' => ['3', '³'],
            _ => null
        };
        if (raw is null) return [];
        if (!upper) return raw;
        Char[] up = new Char[raw.Length];
        for (Int32 i = 0; i < raw.Length; i++) up[i] = Char.ToUpperInvariant(raw[i]);
        return up;
    }

    public static void DrawWp75Keyboard(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 topY,
        Int32 layer,
        String languageLabel,
        String[]? suggestions = null,
        KeyboardInteractionState? kbState = null)
    {
        if (fb.SuppressSoftKeyboard) return;
        Int32 safeLayer = Math.Clamp(layer, 0, KbLayers.Length - 1);
        String[] rows = KbLayers[safeLayer];
        Int32 sidePad = fb.Sc(3);
        Boolean compactKb = LumosPresentationRegistry.Current.CompactKeyboard;
        Boolean lightAuraKb = !th.IsDark && (LumosPresentationRegistry.Current.IsAuraKeyboard || LumosPresentationRegistry.Current.IsAuraChrome);
        UInt32 keyBorder = LumosPresentationRegistry.Current.ShowKeyboardBorders
            ? (lightAuraKb ? FramebufferCanvas.Rgba(148, 164, 186, 150) : FramebufferCanvas.Rgba(255, 255, 255, 42))
            : 0;
        Int32 gap = fb.Sc(fb.IsLandscape ? 3 : 4);
        Int32 kh = fb.Sc(fb.IsLandscape ? (compactKb ? 29 : 33) : (compactKb ? 38 : 44));
        Int32 keyPx = fb.Sc(fb.IsLandscape ? 16 : 19);
        UInt32 kbBg = lightAuraKb ? FramebufferCanvas.Hex(0xDDE4EE) : FramebufferCanvas.Hex(0x0B0C10);
        UInt32 keyBg = lightAuraKb ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x2B2F38);
        UInt32 keySp = lightAuraKb ? FramebufferCanvas.Hex(0xC5D0DE) : FramebufferCanvas.Hex(0x21242C);
        UInt32 keyFg = lightAuraKb ? FramebufferCanvas.Hex(0x161D26) : FramebufferCanvas.Hex(0xF6F8FB);
        UInt32 keyMutedFg = lightAuraKb ? FramebufferCanvas.Hex(0x1E2734) : FramebufferCanvas.Hex(0xDCE2EE);
        UInt32 keySubFg = lightAuraKb ? FramebufferCanvas.Hex(0x4E5C6E) : FramebufferCanvas.Hex(0xB4BCCB);
        UInt32 pressedFg = ContrastInkFor(th.Accent);

        fb.FillRect(0, topY, fb.Width, fb.Height - topY, kbBg);

        Int32 keysTop = topY + gap;
        if (suggestions is { Length: > 0 })
        {
            Int32 sugH = fb.Sc(fb.IsLandscape ? 25 : 32);
            Int32 sx = fb.Sc(12);
            for (Int32 i = 0; i < suggestions.Length && sx < fb.Width - fb.Sc(24); i++)
            {
                String word = suggestions[i];
                Int32 sw = fb.MeasureText(word, fb.Sc(14), i == 0 ? 1 : 0) + fb.Sc(18);
                UInt32 sugCol = i == 0
                    ? keyFg
                    : (lightAuraKb ? FramebufferCanvas.Hex(0x526072) : FramebufferCanvas.Hex(0xA4AEBF));
                fb.DrawText(sx + fb.Sc(4), topY + fb.Sc(fb.IsLandscape ? 18 : 22), word, fb.Sc(14), i == 0 ? 1 : 0, sugCol, sw);
                AddHit(fb, hits, sx, topY, sw, sugH, LiteAction.KeySuggestion, i, word);
                sx += sw + fb.Sc(8);
            }

            keysTop = topY + sugH + fb.Sc(2);
        }

        // Ergonomic WP geometry: ONE universal letterW across Rows 1, 2, 3!
        Int32 usableW = fb.IsLandscape ? Math.Min(fb.Width - (sidePad * 2), fb.Sc(640)) : (fb.Width - (sidePad * 2));
        Int32 letterW = (usableW - (gap * 9)) / 10;
        Int32 row1TotalW = (10 * letterW) + (9 * gap);
        Int32 row1StartX = (fb.Width - row1TotalW) / 2;

        for (Int32 r = 0; r < 3; r++)
        {
            String row = rows[r];
            Int32 len = row.Length;
            Int32 rowTotalW = (len * letterW) + ((len - 1) * gap);
            Int32 startX = (fb.Width - rowTotalW) / 2;
            Int32 ry = keysTop + (r * (kh + gap));

            for (Int32 c = 0; c < len; c++)
            {
                Int32 kx = startX + (c * (letterW + gap));
                Char ch = row[c];
                Boolean pressed = kbState is { HasPressedKey: true } &&
                                  kbState.KeyAction == LiteAction.KeyChar &&
                                  kbState.KeyX == kx && kbState.KeyY == ry;
                DrawButton(fb, hits, kx, ry, letterW, kh, pressed ? th.Accent : keyBg, keyBorder, pressed ? pressedFg : keyFg, ch.ToString(), keyPx, 0, LiteAction.KeyChar, ch);
            }

            if (r == 2)
            {
                Int32 modX = row1StartX;
                Int32 modW = Math.Max(letterW, startX - gap - modX);
                Boolean shiftPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyToggleShift };
                Boolean shiftActive = shiftPressed || safeLayer is 1 or 4;
                UInt32 modBg = shiftActive ? th.Accent : keySp;
                if (safeLayer <= 1)
                {
                    fb.FillRect(modX, ry, modW, kh, modBg);
                    fb.DrawGlyphCentered(modX + (modW / 2), ry + (kh / 2), 0xF062, fb.Sc(15), 3, shiftActive ? pressedFg : keyFg);
                    AddHit(fb, hits, modX, ry, modW, kh, LiteAction.KeyToggleShift);
                }
                else
                {
                    String modLbl = safeLayer switch
                    {
                        2 => "#+=",
                        3 => "éäñ",
                        _ => "123"
                    };
                    DrawButton(fb, hits, modX, ry, modW, kh, modBg, 0, shiftActive ? pressedFg : keyMutedFg, modLbl, fb.Sc(12), 1, LiteAction.KeyToggleShift);
                }

                Int32 bsx = startX + rowTotalW + gap;
                Int32 bsw = Math.Max(letterW, (row1StartX + row1TotalW) - bsx);
                Boolean bsPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyBackspace };
                fb.FillRect(bsx, ry, bsw, kh, bsPressed ? th.Accent : keySp);
                fb.DrawGlyphCentered(bsx + (bsw / 2), ry + (kh / 2), 0xF55A, fb.Sc(16), 3, bsPressed ? pressedFg : keyFg);
                AddHit(fb, hits, bsx, ry, bsw, kh, LiteAction.KeyBackspace);
            }
        }

        // Row 4: balanced key proportions [&123] [accents/emoji] [,] [   space   ] [.] [enter]
        Int32 ry4 = keysTop + (3 * (kh + gap));
        Int32 x4 = row1StartX;
        Int32 right4 = row1StartX + row1TotalW;
        Int32 symW = (letterW * 145) / 100;
        Int32 accW = letterW;
        Int32 comW = (letterW * 95) / 100;
        Int32 dotW = (letterW * 95) / 100;
        Int32 entW = (letterW * 145) / 100;
        Int32 spW = Math.Max(letterW * 2, (right4 - x4) - (symW + accW + comW + dotW + entW + (gap * 5)));

        String symLbl = safeLayer < 2 ? "&123" : "abc";
        Boolean symPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyToggleSymbols };
        DrawButton(fb, hits, x4, ry4, symW, kh, symPressed ? th.Accent : keySp, 0, symPressed ? pressedFg : keyMutedFg, symLbl, fb.Sc(13.5f), 0, LiteAction.KeyToggleSymbols);
        x4 += symW + gap;

        Boolean accPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyToggleAccents };
        Boolean accActive = accPressed || safeLayer == 4;
        DrawIconButton(fb, hits, x4, ry4, accW, kh, accActive ? th.Accent : keySp, 0, accActive ? pressedFg : keyFg, LumuiDesignTokens.Glyphs.FaceSmile, fb.Sc(16), 3, LiteAction.KeyToggleAccents);
        x4 += accW + gap;

        Char extraChar = safeLayer < 2 ? ',' : '/';
        Boolean comPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyChar } && kbState.KeyX == x4 && kbState.KeyY == ry4;
        DrawButton(fb, hits, x4, ry4, comW, kh, comPressed ? th.Accent : keySp, 0, comPressed ? pressedFg : keyFg, extraChar.ToString(), keyPx, 0, LiteAction.KeyChar, extraChar);
        x4 += comW + gap;

        Boolean spPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyChar, KeyChar: ' ' };
        DrawButton(fb, hits, x4, ry4, spW, kh, spPressed ? th.Accent : keyBg, 0, spPressed ? pressedFg : keySubFg, languageLabel.ToLowerInvariant(), fb.Sc(13.5f), 0, LiteAction.KeyChar, ' ');
        x4 += spW + gap;

        Boolean dotPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyChar } && kbState.KeyX == x4 && kbState.KeyY == ry4;
        DrawButton(fb, hits, x4, ry4, dotW, kh, dotPressed ? th.Accent : keySp, 0, dotPressed ? pressedFg : keyFg, ".", keyPx, 0, LiteAction.KeyChar, '.');
        x4 += dotW + gap;

        Int32 finalEntW = Math.Max(letterW, right4 - x4);
        Boolean entPressed = kbState is { HasPressedKey: true, KeyAction: LiteAction.KeyEnter };
        fb.FillRect(x4, ry4, finalEntW, kh, entPressed ? th.Accent : keySp);
        fb.DrawGlyphCentered(x4 + (finalEntW / 2), ry4 + (kh / 2), 0xF061, fb.Sc(16), 3, entPressed ? pressedFg : keyFg);
        AddHit(fb, hits, x4, ry4, finalEntW, kh, LiteAction.KeyEnter);

        // Tactile WP floating key preview OR long-press alternate character picker!
        if (kbState is { HasPressedKey: true })
        {
            if (kbState.IsAltPopupOpen && kbState.AltChars.Length > 0)
            {
                Int32 cellW = fb.Sc(40);
                Int32 stripH = fb.Sc(50);
                Int32 stripW = kbState.AltChars.Length * cellW;
                Int32 stripX = Math.Clamp(kbState.KeyX + (kbState.KeyW / 2) - (stripW / 2), fb.Sc(6), Math.Max(fb.Sc(6), fb.Width - stripW - fb.Sc(6)));
                Int32 stripY = Math.Max(fb.Sc(32), kbState.KeyY - stripH - fb.Sc(8));

                kbState.AltStripX = stripX;
                kbState.AltStripY = stripY;
                kbState.AltCellW = cellW;
                kbState.AltStripH = stripH;

                fb.FillRect(stripX - fb.Sc(2), stripY - fb.Sc(2), stripW + fb.Sc(4), stripH + fb.Sc(4), kbBg);
                fb.FillRect(stripX, stripY, stripW, stripH, keyBg);
                fb.StrokeRect(stripX, stripY, stripW, stripH, fb.Sc(1.5f), th.Accent);

                for (Int32 i = 0; i < kbState.AltChars.Length; i++)
                {
                    Int32 cx = stripX + (i * cellW);
                    Boolean sel = i == kbState.AltSelectedIdx;
                    if (sel)
                    {
                        fb.FillRect(cx, stripY, cellW, stripH, th.Accent);
                    }

                    String cs = kbState.AltChars[i].ToString();
                    Int32 cw = fb.MeasureText(cs, fb.Sc(22), sel ? 1 : 0);
                    UInt32 altFg = sel ? ContrastInkFor(th.Accent) : keyFg;
                    fb.DrawText(cx + ((cellW - cw) / 2), stripY + fb.Sc(33), cs, fb.Sc(22), sel ? 1 : 0, altFg, cellW);
                }
            }
            else if (kbState.KeyAction == LiteAction.KeyChar && kbState.KeyChar != ' ')
            {
                Int32 popW = Math.Max(kbState.KeyW + fb.Sc(14), fb.Sc(48));
                Int32 popH = fb.Sc(54);
                Int32 popX = Math.Clamp(kbState.KeyX + (kbState.KeyW / 2) - (popW / 2), fb.Sc(4), fb.Width - popW - fb.Sc(4));
                Int32 popY = Math.Max(fb.Sc(30), kbState.KeyY - popH - fb.Sc(6));
                fb.FillRect(popX, popY, popW, popH, th.Accent);
                fb.StrokeRect(popX, popY, popW, popH, fb.Sc(1.5f), pressedFg);
                String lbl = kbState.KeyChar.ToString();
                Int32 lw = fb.MeasureText(lbl, fb.Sc(26), 1);
                fb.DrawText(popX + ((popW - lw) / 2), popY + fb.Sc(36), lbl, fb.Sc(26), 1, pressedFg, popW);
            }
        }
    }
}
