using System.Diagnostics;
using System.Globalization;
using System.Text;
using LUMOS.UI;
using LUMOS.Core;

namespace LUMOS.Shell;

internal enum ShellPlane
{
    Today = 0,
    AllApps = 1,
    OpenApps = 2,
    Timeline = 3,
    Search = 4
}

internal enum GestureMode
{
    None = 0,
    PotentialTap = 1,
    BrightnessDrag = 2,
    VolumeDrag = 3,
    HorizontalDrag = 4,
    VerticalDrag = 5,
    ListScroll = 6,
    KeyboardPress = 7,
    StartTileDrag = 8,
    AppCustomDrag = 9,
    ShadeDrag = 10,
    ShadeScroll = 11,
    OpenAppDismissDrag = 12
}

internal sealed class ManagedChildApp
{
    public String AppId { get; }
    public String Title { get; }
    public String ExecPath { get; }
    public Boolean IsExternal { get; }
    public Int32 Pid { get; set; }
    public Boolean IsSuspended { get; set; }
    public Int64 LastActiveMs { get; set; }
    public RgbaImage? Snapshot { get; set; }
    public Process? ProcessHandle { get; set; }

    public ManagedChildApp(String appId, String title, String execPath, Boolean isExternal, Int32 pid, Process? handle)
    {
        AppId = appId;
        Title = title;
        ExecPath = execPath;
        IsExternal = isExternal;
        Pid = pid;
        ProcessHandle = handle;
        LastActiveMs = Environment.TickCount64;
    }
}

internal sealed record InstalledAppDescriptor(
    String Id,
    String Name,
    String ExecPath,
    String PermissionsCsv,
    Boolean IsExternal);

internal sealed record TimelineEntry(
    String Id,
    String Section,
    String AppId,
    String AppName,
    String TimeLabel,
    String Title,
    String Body,
    Boolean IsUnread,
    Boolean IsDismissible);

internal sealed unsafe class LiteShellRuntime : IDisposable
{
    private const String DataRoot = "/data/lumos";
    private const String CmdFile = "/run/wpo-ui-cmd";
    private const String ShellIpcFile = "/run/lumos-shell-ipc";
    private const String PerfFile = "/run/lumos-perf.txt";

    private readonly String? _standaloneAppId;
    private readonly FramebufferCanvas _fb = new();
    private readonly List<HitBox> _hits = [];
    private readonly List<InstalledAppDescriptor> _apps = [];
    private readonly List<ManagedChildApp> _runningApps = [];
    private readonly List<TimelineEntry> _timeline = [];
    private readonly List<Int32> _evFds = [];
    private readonly List<Boolean> _evIsTouch = [];
    private readonly List<(Int32 MinX, Int32 MaxX, Int32 MinY, Int32 MaxY)> _touchBounds = [];

    private StandaloneAppHost? _appHost;
    private LumosSplitScreenHost? _splitHost;
    private LumosDesktopSession? _desktopSession;
    private RgbaImage? _heroLightImg;
    private RgbaImage? _heroDarkImg;
    private RgbaImage? _photosTileImg;
    private RgbaImage? _photosHeroImg;
    private RgbaImage? _lumosIconWhite;
    private RgbaImage? _lumosIconLight;
    private String _heroImgPath = "/opt/lumos/images/magazine_hero.png";
    private String _homeWallpaperPath = String.Empty;
    private RgbaImage? _auraWallpaperImg;
    private String _auraWallpaperImgPath = String.Empty;
    private Int32 _auraWallpaperImgW;
    private Int32 _auraWallpaperImgH;
    private RgbaImage? _mosaicWallpaperImg;
    private String _mosaicWallpaperImgPath = String.Empty;
    private Int32 _mosaicWallpaperImgW;
    private Int32 _mosaicWallpaperImgH;
    private RgbaImage? _desktopWallpaperImg;
    private String _desktopWallpaperImgPath = String.Empty;
    private Int32 _desktopWallpaperImgW;
    private Int32 _desktopWallpaperImgH;

    // Cached Browser live-tile preview & per-tile custom multi-photo slideshow cache
    private RgbaImage? _tileBrowserPreviewImg;
    private DateTime _tileBrowserPreviewMtime = DateTime.MinValue;
    private String _tileBrowserTitle = "Browse the web";
    private String _tileBrowserUrl = "https://www.google.nl";
    private Int32 _tileBrowserTabCount = 1;
    private CalendarMeeting? _tileNextMeeting;
    private readonly Dictionary<String, RgbaImage?> _customTilePhotoCache = new(StringComparer.Ordinal);
    private readonly Int64 _tileSlideshowEpochMs = Environment.TickCount64;
    private Int64 _lastSlideshowCheckSec = -1;

    // Tile Settings screen state (opened via bottom-left gear wheel in Start Edit Mode)
    private String? _tileSettingsAppId;
    private Int32 _tileSettingsScrollPx;
    private String _tileSiteUrlDraft = String.Empty;
    private Boolean _tileSiteUrlEditing;
    private readonly List<AvailableTilePhoto> _tileSettingsPhotos = [];
    private readonly Dictionary<String, RgbaImage?> _tileSettingsThumbCache = new(StringComparer.Ordinal);
    private readonly Dictionary<String, (DateTime Mtime, RgbaImage Img)> _webTileImgCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LumosWebTileRefresher _webTileRefresher = new();

    // Cached lightweight live-tile metrics (refreshed periodically, zero I/O in hot draw loop)
    private Int64 _lastTileMetricsRefreshMs = -60_000;
    private Int32 _tilePhotoCount;
    private Int32 _tileRecordingCount;
    private Int32 _tileTaskOpenCount;
    private Int32 _tileNoteCount;
    private Int32 _tilePeopleCount;
    private Int32 _tileMapPinCount = 2;
    private String _tileMapCity = "Amsterdam";
    private String _tileWeatherTemp = String.Empty;
    private String _tileWeatherCond = String.Empty;
    private String _tileWeatherCity = "Amsterdam";
    private Int32 _tileWeatherGlyph = LumuiDesignTokens.Glyphs.CloudSun;
    private Double _tileFmFreqMhz = 98.9;
    private Boolean _tileFmPoweredOn;
    private Boolean _tileFmHeadset;
    private String _tileFmRds = String.Empty;
    private Int32 _tileFmSignalPct;
    private Int64 _lastCompassPollMs;
    private Int32 _lastCompassHeadingDeg = -1;
    private Int64 _lastFmLivePollMs;
    private Int64 _shellStartedMs = Environment.TickCount64;

    private ShellPlane _plane = ShellPlane.Today;
    private Boolean _isDark;
    private Boolean _batterySaver;
    private Int32 _batterySaverThresholdPct = 20;
    private Boolean _autoSaverTriggered;
    private Boolean _batterySaverWasAuto;
    private Boolean _wifiOn = true;
    private Boolean _capGlowEnabled = true;
    private Boolean _capGlowRestoreAfterBatterySaver;
    private Boolean _hasPhysicalNavKeys = true;
    private Boolean _pinEnabled;
    private Int32 _pinGraceSeconds;
    private Boolean _pinRequiredForUnlock;
    private Int64 _pinGraceDeadlineMs;
    private String _pinError = String.Empty;
    private Int64 _lastLockSecurityPollMs;
    private Int64 _lastPinCooldownDisplayedSec = -1;
    private Boolean _reducedMotion;
    private Boolean _wp7StartGutter = true;
    private Boolean _autoRotateEnabled = true;
    private DisplayOrientation _preferredOrientation = DisplayOrientation.Portrait0;
    private DisplayOrientation _pendingAutoOri = DisplayOrientation.Portrait0;
    private Int64 _pendingAutoOriSinceMs;
    private Int64 _lastAutoRotatePollMs;
    private Boolean _isLocked;
    private Boolean _lockCurtainDismissed;
    private Boolean _isSleeping;
    private Boolean _powerMenuOpen;
    private Int32 _powerCurtainDy;
    private Boolean _goodbyePreviewOpen;
    private Boolean _isShuttingDown;
    private Boolean _letterJumpOpen;
    private Boolean _screenTorchOn;
    private Boolean _searchKeyboardOpen;
    private Boolean _allAppsSearchActive;
    private Boolean _allAppsSearchKeyboardOpen;
    private String _allAppsSearchQuery = String.Empty;
    private String _pinBuffer = String.Empty;
    private String _searchQuery = String.Empty;
    private String _nowPlayingTitle = "Horizon";
    private Boolean _nowPlayingActive;

    private VirtualNavBarMode _navBarMode = VirtualNavBarMode.Auto;
    private Int32 _accentIdx;
    private Int32 _textSizeIdx; // 0=Standard, 1=Large, 2=Extra large
    private Int32 _langIdx;
    private Int32 _brightnessPct = 70;
    private BrightnessPresetMode _brightnessPreset = BrightnessPresetMode.High;
    private Int64 _lastAutoBrightnessPollMs;
    private Int64 _lastAudioJackPollMs;
    private Boolean? _lastJackConnected;
    private Boolean _wiredHeadsetConnected;
    private String _lastSyncedAudioKey = LumosAudioOutputStore.OutputSpeaker;
    private Int32 _volumePct = LumosAudioOutputStore.DefaultNewDeviceVolume;
    private Int32 _keyboardLayer;
    private Int32 _allAppsScrollPx;
    private Int32 _timelineScrollPx;
    private Int32 _timelineContentHeight;
    private Int32 _openAppsScrollPx;
    private Int32 _searchScrollPx;
    private Int32 _searchContentHeight;
    private Int32 _initialSettingsTab = -1;
    private Int32 _auraHomePage;
    private Int32 _auraPageDragTarget = -1;
    private Boolean _auraDraggingIcon;
    private AuraHomeItem? _auraDragItem;
    private AuraHomeItem? _auraContextItem;
    private Int32 _auraDragOriginPage;
    private Int32 _auraDragX;
    private Int32 _auraDragY;
    private Int32 _auraDragStartX;
    private Int32 _auraDragStartY;
    private Boolean _auraDragMoved;
    private Int64 _auraDragEdgeHoldMs;
    private Int32 _auraDragEdgeDir;
    private (Int32 GridX, Int32 GridY, Int32 CellW, Int32 RowH, Int32 Cols, Int32 Rows, Int32 IconSz, Int32 DockY, Int32 DockH) _auraGridGeom;
    private readonly List<(AuraHomeItem Item, Int32 X, Int32 Y, Int32 W, Int32 H)> _renderedAuraItems = [];
    private (Int32 X, Int32 Y, Int32 W, Int32 H) _auraDockLeftRect;
    private (Int32 X, Int32 Y, Int32 W, Int32 H) _auraDockRightRect;

    // Interactive toast & volume HUD
    private String? _toastAppId;
    private String? _toastAppName;
    private String? _toastMessage;
    private Int64 _toastExpireMs;
    private Int64 _volumeHudExpireMs;

    // Interactive slider bounds
    private Int32 _bSliderX, _bSliderY, _bSliderW, _bSliderH;
    private Int32 _vSliderX, _vSliderY, _vSliderW, _vSliderH;

    // Gesture & touch state (deferred to EV_SYN / SYN_REPORT for Synaptics RMI4 accuracy!)
    private GestureMode _gesture = GestureMode.None;
    private Boolean _touchActive;
    private Boolean _touchPendingDown;
    private Boolean _touchPendingUp;
    private Int32 _touchX;
    private Int32 _touchY;
    private Int32 _downX;
    private Int32 _downY;
    private Int32 _lastMoveX;
    private Int32 _lastMoveY;
    private Int64 _lastMoveTimeMs;
    private const Int32 VelSampleCap = 8;
    private readonly Int64[] _velTimes = new Int64[VelSampleCap];
    private readonly Int32[] _velXs = new Int32[VelSampleCap];
    private readonly Int32[] _velYs = new Int32[VelSampleCap];
    private Int32 _velHead;
    private Int32 _velCount;
    private Single _scrollVelX;
    private Single _scrollVelY;
    private Single _scrollRemX;
    private Single _scrollRemY;
    private Boolean _scrollFlingActive;
    private Int64 _scrollFlingTickMs;
    private Int64 _downMs;
    private Int32 _dragOffsetX;
    private Int32 _dragOffsetY;
    private Int64 _lastTapUpMs;
    private Boolean _touchLongPressHandled;
    private Boolean _kbLongPressFired;
    private Int64 _kbRepeatNextMs;
    private Boolean _openAppsStartedAtRightEdge;
    private Boolean _startedInStatusBar;

    // Universal Top Status Bar Pull-Down Shade (Quick Actions + Brightness + Search + Notifications)
    // Works identically across Shell, Split Screen, and ALL Standalone Apps!
    private Boolean _shadeOpen;
    private Boolean _shadeDragging;
    private Boolean _shadeDragFromOpen;
    private Int32 _shadeRevealPx;
    private Boolean IsShadeVisible => _shadeOpen || (_shadeDragging && _shadeRevealPx > 0);
    private Int32 ShadeMaxReveal => Math.Max(1, _fb.Height - NavBarHeight);
    private Int32 StatusBarGrabZoneH => LumuiChrome.StatusBarHeight(_fb) + _fb.Sc(10);

    // 60 FPS Generic Hardware/Software 2-Layer Snapshot Compositor for interactive drags, tile reordering & animations
    private enum AnimCacheKind { None = 0, Shade = 1, LockCurtain = 2, PlaneH = 3, PlaneV = 4, TileDrag = 5, OpenAppDismiss = 6, PowerCurtain = 7, AuraDrag = 8 }
    private ILumosRenderLayer? _animLayerBg;
    private ILumosRenderLayer? _animLayerFg;
    private PremulSprite? _animAuraPageCurSprite;
    private PremulSprite? _animAuraPageNextSprite;
    private UInt32[]? _animAuraBlackScratch;
    private Int32 _animAuraLastPipPage = -1;
    private readonly Dictionary<Int32, PremulSprite> _auraPrewarmedPages = [];
    private ILumosRenderLayer? _auraPrewarmedBackdrop;
    private UInt32[] _auraPrewarmBbBackup = [];
    private Int32 _auraPrewarmSig;
    private Int32 _auraPrewarmBackdropPage = -1;
    private Int32 _auraPrewarmW;
    private Int32 _auraPrewarmH;
    private ILumosRenderLayer? _dismissCardLayer;
    private ILumosRenderLayer? _zoomCardLayer;
    private readonly List<HitBox> _animBgHits = [];
    private readonly List<HitBox> _animFgHits = [];
    private readonly List<(String AppId, StartTileRect Rect)> _animBgStartTiles = [];
    private readonly List<(String AppId, StartTileRect Rect)> _animFgStartTiles = [];
    private readonly List<(String AppId, String AppName, Int32 X, Int32 Y, Int32 W, Int32 H)> _animBgAllAppsRows = [];
    private readonly List<(String AppId, String AppName, Int32 X, Int32 Y, Int32 W, Int32 H)> _animFgAllAppsRows = [];
    private Int32 _pendingPresentDirtyY;
    private Int32 _pendingPresentDirtyH = -1;
    private Int32 _dismissOpenAppIdx = -1;
    private Int32 _dismissOpenAppPid;
    private Int32 _dismissOpenAppDy;
    private Int32 _dismissCardX;
    private Int32 _dismissCardY;
    private Int32 _dismissCardW;
    private Int32 _dismissCardH;
    private Int32 _dismissCardCapX;
    private Int32 _dismissCardCapW;
    private Int64 _lastPerfWriteMs;
    private AnimCacheKind _animCacheKind = AnimCacheKind.None;
    private Int32 _animCacheKey;
    private Int32 _animCacheW;
    private Int32 _animCacheH;
    private Boolean _animCacheFmOn;
    private readonly String _deviceModelName = ReadDeviceModelName();

    private void ClearAnimLayerCache()
    {
        _animCacheKind = AnimCacheKind.None;
        _animAuraPageCurSprite = null;
        _animAuraPageNextSprite = null;
        _animAuraLastPipPage = -1;
        _animBgHits.Clear();
        _animFgHits.Clear();
        _animBgStartTiles.Clear();
        _animFgStartTiles.Clear();
        _animBgAllAppsRows.Clear();
        _animFgAllAppsRows.Clear();
        _pendingPresentDirtyY = 0;
        _pendingPresentDirtyH = -1;
    }

    private static String ReadDeviceModelName()
    {
        try
        {
            const String dtModel = "/proc/device-tree/model";
            if (File.Exists(dtModel))
            {
                String raw = File.ReadAllText(dtModel, Encoding.UTF8).Trim('\0', ' ', '\r', '\n');
                if (raw.Length > 0)
                {
                    Int32 paren = raw.IndexOf('(');
                    return paren > 4 ? raw[..paren].Trim() : raw;
                }
            }
        }
        catch { }

        return "LUMOS";
    }

    internal static Boolean ShouldUnlockFromDrag(Int32 dragOffsetY, Int32 screenHeight)
    {
        return screenHeight > 0 && (-dragOffsetY) > (screenHeight / 2);
    }

    internal static Boolean ShouldPowerOffFromDrag(Int32 dragOffsetY, Int32 screenHeight, Single velocityY, Int64 durationMs, Single scale)
    {
        if (dragOffsetY <= 0 || screenHeight <= 0)
        {
            return false;
        }

        if (dragOffsetY >= (screenHeight * 24) / 100)
        {
            return true;
        }

        Single s = Math.Max(0.85f, scale);
        Int32 minFlickDist = (Int32)MathF.Round(44.0f * s);
        if (dragOffsetY < minFlickDist || velocityY < 0.0f)
        {
            return false;
        }

        Single avgSpeed = (dragOffsetY * 1000.0f) / Math.Max(1L, durationMs);
        return velocityY >= (460.0f * s) || avgSpeed >= (520.0f * s);
    }

    internal static Boolean ShouldCancelPowerCurtainFromDrag(Int32 dragOffsetY, Int32 screenHeight, Single velocityY, Int64 durationMs, Single scale)
    {
        if (dragOffsetY >= 0 || screenHeight <= 0)
        {
            return false;
        }

        Int32 upDist = -dragOffsetY;
        if (upDist >= (screenHeight * 12) / 100)
        {
            return true;
        }

        Single s = Math.Max(0.85f, scale);
        Int32 minFlickDist = (Int32)MathF.Round(36.0f * s);
        if (upDist < minFlickDist || velocityY > 0.0f)
        {
            return false;
        }

        Single avgSpeed = (upDist * 1000.0f) / Math.Max(1L, durationMs);
        return (-velocityY) >= (420.0f * s) || avgSpeed >= (480.0f * s);
    }

    internal static Boolean ShouldDismissOpenAppCard(Int32 dragOffsetY, Int32 cardHeight, Single velocityY, Int64 durationMs, Single scale)
    {
        Int32 dist = Math.Abs(dragOffsetY);
        if (dist <= 0 || cardHeight <= 0)
        {
            return false;
        }

        Single s = Math.Max(0.85f, scale);
        Int32 distThreshold = Math.Max((Int32)MathF.Round(110.0f * s), cardHeight / 4);
        if (dist >= distThreshold)
        {
            return true;
        }

        Int32 minFlickDist = (Int32)MathF.Round(38.0f * s);
        if (dist < minFlickDist)
        {
            return false;
        }

        Boolean sameDir = (velocityY == 0.0f) || ((dragOffsetY < 0 && velocityY < 0.0f) || (dragOffsetY > 0 && velocityY > 0.0f));
        if (!sameDir)
        {
            return false;
        }

        Single avgSpeed = (dist * 1000.0f) / Math.Max(1L, durationMs);
        return MathF.Abs(velocityY) >= (440.0f * s) || avgSpeed >= (500.0f * s);
    }

    // Continuous Vertical Start Screen Scroll + Animated Baseline-Snapshot Tile Dragging
    private sealed class TileDragSprite
    {
        public ILumosRenderLayer? Layer;
        public Int32 Width;
        public Int32 Height;
    }

    private sealed class TileAnimState
    {
        public Single FromX;
        public Single FromY;
        public Single ToX;
        public Single ToY;
        public Single CurX;
        public Single CurY;
        public Int64 StartMs;
        public Int32 DurationMs;
    }

    private Int32 _startScrollPx;
    private Int32 _tileDragAutoScrollDir; // -1=top edge, 0=none, +1=bottom edge
    private Int64 _tileDragAutoScrollTickMs;
    private Single _tileDragAutoScrollRem;
    private Boolean _tileDragAnimating;
    private Boolean _downOnStartTile;
    private List<StartTileEntry>? _dragBaseline;
    private List<StartTileEntry>? _dragPreviewTiles;
    private readonly Dictionary<String, TileDragSprite> _tileDragSprites = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<String, TileAnimState> _tileDragAnims = new(StringComparer.OrdinalIgnoreCase);
    private Int32 _dragGrabOffX;
    private Int32 _dragGrabOffY;
    private Int32 _dragFloatW;
    private Int32 _dragFloatH;

    // Start Screen tile edit mode, tactile press-in feedback, live drag reflow & context menus
    private String? _editingStartAppId;
    private String? _pressedStartAppId;
    private Boolean _draggingStartTile;
    private Boolean _editModeSwitchedTileOnDown;
    private Int32 _dragStartX;
    private Int32 _dragStartY;
    private Int32 _liveDragLastCol = -1;
    private Int32 _liveDragLastRow = -1;
    private LumosOemCustomization _oemCustomization = LumosOemCustomization.Empty;
    private readonly List<(String AppId, StartTileRect Rect)> _renderedStartTiles = [];
    private readonly List<(String AppId, String AppName, Int32 X, Int32 Y, Int32 W, Int32 H)> _allAppsRowRects = [];
    private readonly List<(String QaId, Int32 X, Int32 Y, Int32 W, Int32 H)> _searchQaRects = [];
    private LumuiContextMenuSpec? _shellContextMenu;
    private Int32 _shellContextMenuScrollPx;
    private String? _shellContextKind;
    private String? _shellContextTargetId;
    private LumuiConfirmDialog? _shellConfirm;

    // Hardware key long-press timers & screenshot chord state
    private Int64 _powerDownMs;
    private Int64 _volDownPressMs;
    private Boolean _volDownHeld;
    private Int32 _volBeforeDownPct = -1;
    private Boolean _screenshotComboConsumed;
    private Int64 _backDownMs;
    private Int64 _homeDownMs;
    private Int64 _searchDownMs;
    private Boolean _powerLongHandled;
    private Boolean _backLongHandled;
    private Boolean _homeLongHandled;
    private Boolean _searchLongHandled;

    // Telemetry & perf
    private Int32 _batteryPct = 50;
    private Int32 _batteryMv;
    private Int32 _batteryCurrentMa;
    private Boolean _batteryCharging;
    private Boolean _usbOnline;
    private Int32 _selfRssMb = 16;
    private Int32 _usedRamMb = 96;
    private Int32 _totalRamMb = 512;
    private Int32 _availRamMb = 400;
    private Int32 _freeStorageMb = 1024;
    private Int64 _freeStorageBytes = 1024L * 1024L * 1024L;
    private Int64 _totalStorageBytes = 12L * 1024L * 1024L * 1024L;
    private Double _avgFps = 60.0;
    private Double _lastFrameMs = 14.0;
    private Int64 _lastTelemetryMs;
    private Int32 _lastClockMinute = -1;
    private Boolean _needsRedraw = true;
    private Boolean _shouldExit;

    public FramebufferCanvas Fb => _fb;
    public ILumosAppContext AppContext => _appContext ??= new LumosOsAppContext(this);
    private ILumosAppContext? _appContext;
    public LumosPermissionManager Permissions { get; } = new();
    public FmRadioService FmRadio { get; } = new();
    public LumosQuickActionStore QuickActions { get; } = new();
    public LumosStartLayoutStore StartLayout { get; } = new();
    internal AuraHomeLayoutStore AuraLayout { get; } = new();
    public KeyboardInteractionState KbInteraction { get; } = new();
    public LumosOemCustomization OemCustomization => _oemCustomization;
    public String DeviceModelName => _deviceModelName;
    public WpoThemePalette ActiveLumuiPalette => WpoThemeCatalog.Resolve(
        _isDark ? WpoAppearanceMode.Dark : WpoAppearanceMode.Light,
        WpoThemeCatalog.Accents.Count > 0
            ? WpoThemeCatalog.Accents[Math.Clamp(_accentIdx, 0, WpoThemeCatalog.Accents.Count - 1)].Id
            : null,
        highContrast: false);

    public Boolean CapacitiveGlowEnabled => _capGlowEnabled;
    public Boolean HasPhysicalNavKeys => _hasPhysicalNavKeys;
    public VirtualNavBarMode NavBarMode => _navBarMode;
    public Boolean BatterySaverEnabled => _batterySaver;
    public Int32 BatterySaverThresholdPercent => _batterySaverThresholdPct;
    public Boolean PinEnabled => _pinEnabled;
    public Int32 PinGraceSeconds => _pinGraceSeconds;
    public Boolean ReducedMotion => _reducedMotion;
    public Boolean Wp7StartGutter => _wp7StartGutter;
    public Boolean AutoRotateEnabled => _autoRotateEnabled;
    public Int32 AccentIdx => _accentIdx;
    public Int32 TextSizeIdx => _textSizeIdx;
    public Int32 LangIdx => _langIdx;
    public Int32 BrightnessPercent => _brightnessPct;
    public BrightnessPresetMode BrightnessPreset => _brightnessPreset;
    public String BrightnessModeShortLabel => _brightnessPreset switch
    {
        BrightnessPresetMode.Low => "Low",
        BrightnessPresetMode.Medium => "Medium",
        BrightnessPresetMode.High => "High",
        BrightnessPresetMode.VeryHigh => "Very high",
        BrightnessPresetMode.Automatic => "Auto",
        _ => $"{_brightnessPct}%"
    };
    public Int32 VolumePercent => _volumePct;
    public Boolean WiredHeadsetConnected => _wiredHeadsetConnected || LumosAlsaAudioEngine.IsHeadphonesHardwareConnected();
    public Int32 KeyboardLayer => _keyboardLayer;
    public Boolean WifiOn => _wifiOn;
    public Boolean FmHardwareReady => LumosPackageManager.HasFmRadioHardware();
    public Int32 BatteryPercent => _batteryPct;
    public Int32 BatteryMillivolts => _batteryMv;
    public Int32 BatteryCurrentMa => _batteryCurrentMa;
    public Boolean BatteryCharging => _batteryCharging;
    public Boolean UsbPowerOnline => _usbOnline;
    public Int32 SelfRssMb => _selfRssMb;
    public Int32 UsedRamMb => _usedRamMb;
    public Int32 TotalRamMb => _totalRamMb;
    public Int32 FreeStorageMb => _freeStorageMb;
    public Int64 FreeStorageBytes => _freeStorageBytes;
    public Int64 TotalStorageBytes => _totalStorageBytes;

    public static String FormatStorageSize(Int64 bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes >= 1024L * 1024L * 1024L)
        {
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F1} GB";
        }

        if (bytes >= 1024L * 1024L)
        {
            return $"{bytes / (1024.0 * 1024.0):F0} MB";
        }

        if (bytes >= 1024L)
        {
            return $"{bytes / 1024.0:F0} KB";
        }

        return $"{bytes} B";
    }
    public Double AvgFps => _avgFps;
    public Double LastFrameMs => _lastFrameMs;
    public Int32 InitialSettingsTab => _initialSettingsTab;
    public String? InitialAppSubArg { get; private set; }

    public Int32 NavBarHeight => ShouldShowSoftNavBar() ? _fb.Sc(46) : 0;

    internal Boolean IsDark => _isDark;
    internal Boolean IsLockedForDesktop => _isLocked;
    internal Boolean IsPinRequiredForDesktop => IsPinRequiredActive();
    internal Boolean IsBluetoothEnabledForDesktop => LumosBluetoothManager.ReadSnapshot().IsEnabled;
    internal RgbaImage? DesktopLockWallpaper => _heroDarkImg;
    internal RgbaImage? DesktopHeroPhoto => _isDark ? _heroDarkImg : _heroLightImg;
    internal RgbaImage? DesktopPhotosTile => _photosTileImg;
    internal IReadOnlyList<InstalledAppDescriptor> InstalledApps => _apps;
    internal IReadOnlyList<TimelineEntry> DesktopTimelineEvents => _timeline;

    internal void UnlockFromDesktop()
    {
        // Unlocks the session and USB interfaces while keeping the phone display off if it is sleeping!
        Boolean wasSleeping = _isSleeping;
        UnlockSession();
        if (wasSleeping)
        {
            _needsRedraw = false;
        }
    }

    internal void LockFromDesktop() => LockDeviceImmediately(dismissCurtainToPin: false);

    internal void PowerOffFromDesktop() => ShowGoodbyeAndPowerOff(executePoweroff: true);

    internal void SetDarkModeFromDesktop(Boolean dark)
    {
        _isDark = dark;
        SaveSetting("theme", _isDark ? "dark" : "light");
        _needsRedraw = true;
    }

    internal Boolean IsLocationEnabledForDesktop => AppContext.Location.IsEnabled;

    internal void ToggleLocationFromDesktop()
    {
        AppContext.Location.SetEnabled(!AppContext.Location.IsEnabled);
        _needsRedraw = true;
    }

    internal void ToggleBluetoothFromDesktop()
    {
        BluetoothLiveSnapshot bt = LumosBluetoothManager.ReadSnapshot();
        Boolean target = !bt.IsEnabled;
        LumosBluetoothManager.SetEnabled(target);
        SaveSetting("bluetooth", target ? "1" : "0");
        _needsRedraw = true;
    }

    internal void SetVolumeFromDesktop(Int32 pct)
    {
        SetVolume(pct);
        _needsRedraw = true;
    }

    internal void SetBrightnessFromDesktop(Int32 pct)
    {
        _brightnessPct = Math.Clamp(pct, 5, 100);
        SaveSetting("brightness", _brightnessPct.ToString(CultureInfo.InvariantCulture));
        if (!_isSleeping)
        {
            ApplyBacklightHardware(_brightnessPct);
            _needsRedraw = true;
        }
    }

    internal void RefreshTimelineFromDesktop()
    {
        RebuildTimeline();
        _needsRedraw = true;
    }

    internal (Int32 X, Int32 Y, Int32 W, Int32 H) BrightnessSliderBounds => (_bSliderX, _bSliderY, _bSliderW, _bSliderH);
    internal (Int32 X, Int32 Y, Int32 W, Int32 H) VolumeSliderBounds => (_vSliderX, _vSliderY, _vSliderW, _vSliderH);
    internal void ClearAppSliderBounds()
    {
        _bSliderX = _bSliderY = _bSliderW = _bSliderH = 0;
        _vSliderX = _vSliderY = _vSliderW = _vSliderH = 0;
    }

    internal RgbaImage? LumosIconDark => _lumosIconWhite;
    internal RgbaImage? LumosIconLight => _lumosIconLight ?? _lumosIconWhite;

    public LiteShellRuntime(String? standaloneAppId)
    {
        if (!String.IsNullOrWhiteSpace(standaloneAppId))
        {
            String raw = standaloneAppId.Trim();
            Int32 colon = raw.IndexOf(':');
            if (colon > 0)
            {
                _standaloneAppId = raw[..colon].ToLowerInvariant();
                String sub = raw[(colon + 1)..];
                InitialAppSubArg = sub;
                if (Int32.TryParse(sub, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tab))
                {
                    _initialSettingsTab = tab;
                }
            }
            else
            {
                _standaloneAppId = raw.ToLowerInvariant();
            }
        }

        FmRadioService.HardwareHeadsetDetector = LumosAlsaAudioEngine.IsHeadphonesHardwareConnected;
        FmRadio.SystemOutputKeyProvider = LumosAlsaAudioEngine.GetActiveOutputKey;
        LumosBluetoothManager.AudioConnectionChanged += OnBluetoothAudioChanged;
        LumosCompanionAudioBridge.RemoteControlChanged += OnCompanionRemoteAudioChanged;
    }

    private void OnBluetoothAudioChanged(String? btAddress, String? btName)
    {
        if (!String.IsNullOrWhiteSpace(btAddress))
        {
            SelectAudioOutput(LumosAudioOutputStore.FormatBluetoothKey(btAddress));
        }
        else if (LumosAudioOutputStore.IsBluetoothKey(LumosAlsaAudioEngine.GetActiveOutputKey()))
        {
            SelectAudioOutput(WiredHeadsetConnected
                ? LumosAudioOutputStore.OutputHeadphones
                : LumosAudioOutputStore.OutputSpeaker);
        }
    }

    private void OnCompanionRemoteAudioChanged(Boolean forwardEnabled, Boolean duckPhoneSpeaker)
    {
        if (forwardEnabled && duckPhoneSpeaker)
        {
            SelectAudioOutput(LumosAudioOutputStore.OutputUsb);
        }
        else if (!forwardEnabled && String.Equals(LumosAlsaAudioEngine.GetActiveOutputKey(), LumosAudioOutputStore.OutputUsb, StringComparison.Ordinal))
        {
            SelectAudioOutput(WiredHeadsetConnected
                ? LumosAudioOutputStore.OutputHeadphones
                : LumosAudioOutputStore.OutputSpeaker);
        }
        else
        {
            _needsRedraw = true;
        }
    }

    public void SelectAudioOutput(String deviceKey)
    {
        String prevKey = LumosAudioOutputStore.NormalizeDeviceKey(_lastSyncedAudioKey);
        String nextKey = LumosAudioOutputStore.NormalizeDeviceKey(deviceKey);

        if (!String.Equals(prevKey, nextKey, StringComparison.Ordinal))
        {
            LumosAudioVolumeStore.Shared.SetVolume(prevKey, _volumePct);
        }

        LumosAlsaAudioEngine.SetAudioOutputDevice(nextKey, out Int32 restoredVolume);
        _lastSyncedAudioKey = nextKey;
        _volumePct = restoredVolume;
        SaveSetting("volume", _volumePct.ToString(CultureInfo.InvariantCulture));
        LumosAlsaAudioEngine.SetHardwareVolume(_volumePct);

        Boolean fmOn = FmRadio.ReadStatus().IsPoweredOn;
        if (fmOn)
        {
            FmRadio.ApplySystemOutputRoute(nextKey);
        }

        LumosFmAudioBridge.SyncState(fmOn, nextKey, () => _volumePct);
        _needsRedraw = true;
    }

    public void CycleAudioOutput()
    {
        String current = LumosAlsaAudioEngine.GetActiveOutputKey();
        List<String> candidates =
        [
            LumosAudioOutputStore.OutputSpeaker,
            LumosAudioOutputStore.OutputHeadphones
        ];

        if (LumosCompanionAudioBridge.IsCompanionConnected || current == LumosAudioOutputStore.OutputUsb)
        {
            candidates.Add(LumosAudioOutputStore.OutputUsb);
        }

        if (LumosBluetoothA2dpStreamer.ConnectedAddress is String btAddr && !String.IsNullOrWhiteSpace(btAddr))
        {
            String btKey = LumosAudioOutputStore.FormatBluetoothKey(btAddr);
            if (!candidates.Contains(btKey, StringComparer.Ordinal))
            {
                candidates.Add(btKey);
            }
        }

        Int32 idx = candidates.FindIndex(c => String.Equals(c, current, StringComparison.Ordinal));
        String next = candidates[(idx + 1) % candidates.Count];
        SelectAudioOutput(next);
    }

    public Boolean ShouldShowSoftNavBar()
    {
        return _navBarMode switch
        {
            VirtualNavBarMode.AlwaysOn => true,
            VirtualNavBarMode.AlwaysOff => false,
            _ => !_hasPhysicalNavKeys
        };
    }

    public void SetBrightnessSliderBounds(Int32 x, Int32 y, Int32 w, Int32 h)
    {
        _bSliderX = x; _bSliderY = y; _bSliderW = w; _bSliderH = h;
    }

    public void SetVolumeSliderBounds(Int32 x, Int32 y, Int32 w, Int32 h)
    {
        _vSliderX = x; _vSliderY = y; _vSliderW = w; _vSliderH = h;
    }

    internal String HomeWallpaperPath => _homeWallpaperPath;

    internal void SetHomeWallpaperPath(String? path, Boolean showToast = true)
    {
        String trimmed = (path ?? String.Empty).Trim();
        if (String.IsNullOrEmpty(trimmed) ||
            trimmed.Equals("default", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            _homeWallpaperPath = String.Empty;
            _auraWallpaperImg = null;
            _auraWallpaperImgPath = String.Empty;
            _mosaicWallpaperImg = null;
            _mosaicWallpaperImgPath = String.Empty;
            _desktopWallpaperImg = null;
            _desktopWallpaperImgPath = String.Empty;
            SaveSetting("home_wallpaper", String.Empty);
            ClearAnimLayerCache();
            _needsRedraw = true;
            if (showToast) ShowAppToast("settings", "Wallpaper", "Restored default wallpaper");
            return;
        }

        if (File.Exists(trimmed))
        {
            _homeWallpaperPath = trimmed;
            _auraWallpaperImg = null;
            _auraWallpaperImgPath = String.Empty;
            _mosaicWallpaperImg = null;
            _mosaicWallpaperImgPath = String.Empty;
            _desktopWallpaperImg = null;
            _desktopWallpaperImgPath = String.Empty;
            SaveSetting("home_wallpaper", trimmed);
            SaveSetting("hero_image", trimmed);
            ClearAnimLayerCache();
            _needsRedraw = true;
            if (showToast) ShowAppToast("photos", "Wallpaper", "Home wallpaper updated");
        }
    }

    internal static List<(String Name, String Path)> EnumerateSystemAndUserWallpapers()
    {
        List<(String Name, String Path)> list = [];
        HashSet<String> seen = new(StringComparer.OrdinalIgnoreCase);
        String[] dirs = ["/opt/lumos/media/Wallpapers", "/data/lumos/Wallpapers"];
        for (Int32 d = 0; d < dirs.Length; d++)
        {
            if (!Directory.Exists(dirs[d])) continue;
            try
            {
                String[] files = Directory.GetFiles(dirs[d]);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (Int32 i = 0; i < files.Length; i++)
                {
                    String f = files[i];
                    if (!LumosWebImageDecoder.IsSupportedImageExtension(Path.GetExtension(f))) continue;
                    if (!seen.Add(f)) continue;
                    list.Add((Path.GetFileNameWithoutExtension(f), f));
                }
            }
            catch
            {
            }
        }

        return list;
    }

    internal void DrawAuraWallpaperBackdrop(Int32 x, Int32 y, Int32 w, Int32 h, Byte dimAlpha = 0, Boolean isDark = true)
    {
        if (w <= 0 || h <= 0) return;
        if (!String.IsNullOrEmpty(_homeWallpaperPath) && File.Exists(_homeWallpaperPath))
        {
            if (_auraWallpaperImg is null ||
                !String.Equals(_auraWallpaperImgPath, _homeWallpaperPath, StringComparison.Ordinal) ||
                _auraWallpaperImgW != w || _auraWallpaperImgH != h)
            {
                _auraWallpaperImg = FramebufferCanvas.LoadPngScaled(_homeWallpaperPath, w, h, uniformFill: true);
                _auraWallpaperImgPath = _homeWallpaperPath;
                _auraWallpaperImgW = w;
                _auraWallpaperImgH = h;
            }

            if (_auraWallpaperImg is not null)
            {
                _fb.BlitOpaque(_auraWallpaperImg, x, y);
                if (dimAlpha > 0)
                {
                    _fb.FillRect(x, y, w, h, isDark ? FramebufferCanvas.Rgba(10, 12, 18, dimAlpha) : FramebufferCanvas.Rgba(238, 243, 250, dimAlpha));
                }

                return;
            }
        }

        LiteUiPrimitives.DrawAuraPrismWallpaper(_fb, x, y, w, h, dimAlpha, isDark);
    }

    internal RgbaImage? GetMosaicParallaxWallpaper(Int32 w, Int32 h)
    {
        if (w <= 0 || h <= 0 || String.IsNullOrEmpty(_homeWallpaperPath) || !File.Exists(_homeWallpaperPath))
        {
            return null;
        }

        Int32 targetH = Math.Max(h, (Int32)MathF.Round(h * 1.28f));
        if (_mosaicWallpaperImg is null ||
            !String.Equals(_mosaicWallpaperImgPath, _homeWallpaperPath, StringComparison.Ordinal) ||
            _mosaicWallpaperImgW != w || _mosaicWallpaperImgH != targetH)
        {
            _mosaicWallpaperImg = FramebufferCanvas.LoadPngScaled(_homeWallpaperPath, w, targetH, uniformFill: true);
            _mosaicWallpaperImgPath = _homeWallpaperPath;
            _mosaicWallpaperImgW = w;
            _mosaicWallpaperImgH = targetH;
        }

        return _mosaicWallpaperImg;
    }

    internal RgbaImage? GetDesktopHomeWallpaper(Int32 w, Int32 h)
    {
        if (w <= 0 || h <= 0 || String.IsNullOrEmpty(_homeWallpaperPath) || !File.Exists(_homeWallpaperPath))
        {
            return null;
        }

        if (_desktopWallpaperImg is null ||
            !String.Equals(_desktopWallpaperImgPath, _homeWallpaperPath, StringComparison.Ordinal) ||
            _desktopWallpaperImgW != w || _desktopWallpaperImgH != h)
        {
            _desktopWallpaperImg = FramebufferCanvas.LoadPngScaled(_homeWallpaperPath, w, h, uniformFill: true);
            _desktopWallpaperImgPath = _homeWallpaperPath;
            _desktopWallpaperImgW = w;
            _desktopWallpaperImgH = h;
        }

        return _desktopWallpaperImg;
    }

    private Boolean IsMosaicOpaqueLiveTile(String appId, StartTileSize size)
    {
        if (size == StartTileSize.Small) return false;
        if (appId is "photos" or "calendar") return true;
        if (appId is "weather" or "clock" or "battery" or "compass" or "radio" or "music")
        {
            LumuiLiveCardData? live = LumuiLiveDataHub.Get(appId);
            return live is { IsActive: true };
        }

        return false;
    }

    public void SetCustomHeroPath(String path) => SetHomeWallpaperPath(path, showToast: true);

    public void RequestCloseStandaloneApp()
    {
        _shouldExit = true;
        _needsRedraw = true;
    }

    public void ShowSystemToast(String message) => ShowAppToast("lumos", "LUMOS", message);

    public void ShowAppToast(String appId, String appName, String message)
    {
        if (_standaloneAppId is not null)
        {
            _toastAppId = appId;
            _toastAppName = appName;
            _toastMessage = message;
            _toastExpireMs = Environment.TickCount64 + 3200;
            _needsRedraw = true;
            LumosToastBridge.Emit(appId, appName, message);
        }
        else
        {
            ShowToast(appId, appName, message);
        }
    }

    public void RequestLaunchApp(String target)
    {
        if (_standaloneAppId is not null)
        {
            BackgroundSelfToShell($"launch:{target}");
        }
        else
        {
            LaunchOrResumeApp(target);
        }
    }

    public void SetNavBarModeFromId(String id)
    {
        _navBarMode = id.ToLowerInvariant() switch
        {
            "always" or "on" => VirtualNavBarMode.AlwaysOn,
            "hidden" or "off" => VirtualNavBarMode.AlwaysOff,
            _ => VirtualNavBarMode.Auto
        };
        SaveSetting("nav_mode", _navBarMode switch
        {
            VirtualNavBarMode.AlwaysOn => "always",
            VirtualNavBarMode.AlwaysOff => "hidden",
            _ => "auto"
        });
        _needsRedraw = true;
    }

    public void SetLanguageByIndex(Int32 idx)
    {
        _langIdx = Math.Clamp(idx, 0, LiteUiPrimitives.LangCodes.Length - 1);
        LumuiLocale.SetLanguage(LiteUiPrimitives.LangCodes[_langIdx]);
        SaveSetting("lang", LiteUiPrimitives.LangCodes[_langIdx]);
        ClearAnimLayerCache();
        _needsRedraw = true;
    }

    public void SetPinEnabled(Boolean enabled)
    {
        _pinEnabled = enabled;
        SaveSetting("pin_enabled", _pinEnabled ? "1" : "0");
        if (!_pinEnabled)
        {
            _pinRequiredForUnlock = false;
            _pinGraceDeadlineMs = 0;
            _pinError = String.Empty;
            LumosPinAttemptTracker.Reset();
            LumosUsbSecurityGate.SetUsbAccessAllowed(true);
        }

        PublishLockSecurityState();
        _needsRedraw = true;
    }

    public void SetPinGraceSeconds(Int32 seconds)
    {
        _pinGraceSeconds = LumosLockPolicy.NormalizeGraceSeconds(seconds);
        SaveSetting("pin_grace_sec", _pinGraceSeconds.ToString(CultureInfo.InvariantCulture));
        _needsRedraw = true;
    }

    public void SetWp7StartGutter(Boolean enabled)
    {
        _wp7StartGutter = enabled;
        StartLayout.ReserveRightGutter = enabled;
        _startScrollPx = 0;
        SaveSetting("wp7_gutter", enabled ? "1" : "0");
        if (_standaloneAppId is null && _heroLightImg is not null)
        {
            LoadVisualAssets();
        }

        _needsRedraw = true;
    }

    public void SetWifiEnabled(Boolean enabled)
    {
        _wifiOn = enabled;
        SaveSetting("wifi", _wifiOn ? "1" : "0");
        LumosWifiManager.SetPower(_wifiOn);
        _needsRedraw = true;
    }

    public void SetCapacitiveGlowEnabled(Boolean enabled)
    {
        _capGlowEnabled = enabled;
        _capGlowRestoreAfterBatterySaver = false;
        SaveSetting("cap_glow", _capGlowEnabled ? "1" : "0");
        SaveSetting("cap_glow_bs_restore", "0");
        ApplyCapacitiveGlow(_capGlowEnabled && !_isSleeping);
        _needsRedraw = true;
    }

    public void SetBatterySaverEnabled(Boolean enabled, Boolean isAuto = false)
    {
        _batterySaver = enabled;
        SaveSetting("saver", _batterySaver ? "1" : "0");
        if (_batterySaver)
        {
            _batterySaverWasAuto = isAuto;
            if (isAuto)
            {
                _autoSaverTriggered = true;
                SaveSetting("saver_auto_suppressed", "1");
            }

            SetBrightness(Math.Min(_brightnessPct, 30));
            // Record if Key glow was ON before Battery Saver disabled it so turning Battery Saver OFF restores it automatically!
            if (_capGlowEnabled)
            {
                _capGlowRestoreAfterBatterySaver = true;
                SaveSetting("cap_glow_bs_restore", "1");
            }
            else if (ReadSetting("cap_glow_bs_restore") != "1")
            {
                _capGlowRestoreAfterBatterySaver = false;
                SaveSetting("cap_glow_bs_restore", "0");
            }

            _capGlowEnabled = false;
            SaveSetting("cap_glow", "0");
            ApplyCapacitiveGlow(false);
            if (isAuto)
            {
                ShowToast("settings", "Battery saver", $"Turned on at {_batteryPct}%", logToTimeline: true);
            }
        }
        else
        {
            _batterySaverWasAuto = false;
            if (!isAuto && _batterySaverThresholdPct > 0 && !_batteryCharging && _batteryPct <= _batterySaverThresholdPct)
            {
                // Respect manual override during the current low-battery cycle so auto-saver does not fight the user.
                _autoSaverTriggered = true;
                SaveSetting("saver_auto_suppressed", "1");
            }

            if (_capGlowRestoreAfterBatterySaver || ReadSetting("cap_glow_bs_restore") == "1")
            {
                _capGlowRestoreAfterBatterySaver = false;
                SaveSetting("cap_glow_bs_restore", "0");
                _capGlowEnabled = true;
                SaveSetting("cap_glow", "1");
            }

            ApplyCapacitiveGlow(_capGlowEnabled && !_isSleeping);
        }

        _needsRedraw = true;
    }

    public void SetBatterySaverThresholdPercent(Int32 thresholdPct)
    {
        _batterySaverThresholdPct = thresholdPct <= 0 ? 0 : Math.Clamp(thresholdPct, 5, 80);
        SaveSetting("saver_threshold", _batterySaverThresholdPct.ToString(CultureInfo.InvariantCulture));
        _autoSaverTriggered = false;
        SaveSetting("saver_auto_suppressed", "0");
        EvaluateAutoBatterySaver();
        _needsRedraw = true;
    }

    private void EvaluateAutoBatterySaver()
    {
        if (_batteryMv <= 0 && !Directory.Exists("/sys/class/power_supply"))
        {
            return;
        }

        if (_batterySaverThresholdPct <= 0)
        {
            if (_autoSaverTriggered)
            {
                _autoSaverTriggered = false;
                SaveSetting("saver_auto_suppressed", "0");
            }

            return;
        }

        if (_batteryCharging)
        {
            if (_autoSaverTriggered)
            {
                _autoSaverTriggered = false;
                SaveSetting("saver_auto_suppressed", "0");
            }

            if (_batterySaver && _batterySaverWasAuto && _batteryPct > _batterySaverThresholdPct)
            {
                SetBatterySaverEnabled(false, isAuto: true);
            }

            return;
        }

        if (_batteryPct > _batterySaverThresholdPct + 3)
        {
            if (_autoSaverTriggered)
            {
                _autoSaverTriggered = false;
                SaveSetting("saver_auto_suppressed", "0");
            }

            return;
        }

        if (_batteryPct <= _batterySaverThresholdPct && !_batterySaver && !_autoSaverTriggered)
        {
            SetBatterySaverEnabled(true, isAuto: true);
        }
    }

    public void SetAutoRotateEnabled(Boolean enabled)
    {
        _autoRotateEnabled = enabled;
        SaveSetting("auto_rotate", _autoRotateEnabled ? "1" : "0");
        _pendingAutoOri = _fb.Orientation;
        _pendingAutoOriSinceMs = Environment.TickCount64;
        if (_autoRotateEnabled && !_isSleeping && !_isLocked)
        {
            LumosHardwareSensors.KeepBackgroundAccelAlive();
        }
        else
        {
            LumosHardwareSensors.PauseBackgroundAccel();
        }

        _needsRedraw = true;
    }

    public void SetManualOrientation(DisplayOrientation orientation)
    {
        _preferredOrientation = orientation;
        _autoRotateEnabled = false;
        SaveSetting("auto_rotate", "0");
        ApplyOrientation(orientation, persist: true);
    }

    public void ApplyOrientation(DisplayOrientation orientation, Boolean persist)
    {
        Boolean changed = _fb.Orientation != orientation;
        _preferredOrientation = orientation;
        if (persist)
        {
            SaveSetting("orientation", ((Int32)orientation).ToString(CultureInfo.InvariantCulture));
        }

        if (!changed)
        {
            return;
        }

        _fb.SetOrientation(orientation);
        _dragOffsetX = 0;
        _dragOffsetY = 0;
        _scrollFlingActive = false;
        _scrollVelX = 0.0f;
        _scrollVelY = 0.0f;
        if (_standaloneAppId is null)
        {
            LoadVisualAssets();
        }

        _needsRedraw = true;
    }

    private void PollAutoRotate(Int64 nowMs)
    {
        if (!_autoRotateEnabled || _isSleeping || _isLocked)
        {
            return;
        }

        LumosHardwareSensors.KeepBackgroundAccelAlive();

        if (_touchActive || _draggingStartTile)
        {
            return;
        }

        if (nowMs - _lastAutoRotatePollMs < 120)
        {
            return;
        }

        _lastAutoRotatePollMs = nowMs;
        AccelReading snap = LumosHardwareSensors.GetCachedAccel();
        if (!snap.HasAccel)
        {
            return;
        }

        // Ignore orientation flips while phone rests flat on a desk (|az| > 7.4 m/s^2)
        if (Math.Abs(snap.AccelZ) > 7.4)
        {
            return;
        }

        // Live silicon-verified RM-940 LIS2HH12 axes after DT mount_matrix (0,1,0; 1,0,0; 0,0,1):
        // Portrait0: ay ~ -9.98; LandscapeLeft90 (earpiece LEFT, shutter TOP): ax ~ -9.77; LandscapeRight270: ax ~ +9.83
        DisplayOrientation? cand = null;
        if (snap.AccelY < -6.0 && Math.Abs(snap.AccelX) < 4.4)
        {
            cand = DisplayOrientation.Portrait0;
        }
        else if (snap.AccelX < -6.0 && Math.Abs(snap.AccelY) < 4.4)
        {
            cand = DisplayOrientation.LandscapeLeft90;
        }
        else if (snap.AccelX > 6.0 && Math.Abs(snap.AccelY) < 4.4)
        {
            cand = DisplayOrientation.LandscapeRight270;
        }

        if (cand is null || cand.Value == _fb.Orientation)
        {
            _pendingAutoOri = _fb.Orientation;
            _pendingAutoOriSinceMs = nowMs;
            return;
        }

        if (_pendingAutoOri != cand.Value)
        {
            _pendingAutoOri = cand.Value;
            _pendingAutoOriSinceMs = nowMs;
            return;
        }

        if (nowMs - _pendingAutoOriSinceMs >= 320)
        {
            ApplyOrientation(cand.Value, persist: true);
        }
    }

    private void DrawShellStatusBar(LiteTheme statusTh, Boolean onLightHero, Boolean fmOn)
    {
        Boolean headset = _wiredHeadsetConnected || LumosAlsaAudioEngine.IsHeadphonesSelected();
        Boolean btAudio = LumosBluetoothA2dpStreamer.IsConnected || LumosAlsaAudioEngine.IsBluetoothSelected();
        Boolean usbAudio = LumosAlsaAudioEngine.IsUsbSelected() && LumosCompanionAudioBridge.IsCompanionConnected;
        LiteUiPrimitives.DrawStatusBar(
            _fb,
            statusTh,
            onLightHero,
            _wifiOn,
            fmOn,
            _batterySaver,
            _batteryPct,
            _batteryCharging,
            headsetConnected: headset,
            bluetoothConnected: btAudio,
            usbAudioActive: usbAudio);
    }

    private void PollAudioJack(Int64 nowMs)
    {
        if (nowMs - _lastAudioJackPollMs < 500)
        {
            return;
        }

        _lastAudioJackPollMs = nowMs;

        // Pick up cross-process audio output or volume updates (e.g. from Settings standalone process)
        String latestOut = LumosAlsaAudioEngine.GetActiveOutputKey();
        if (!String.Equals(latestOut, _lastSyncedAudioKey, StringComparison.Ordinal))
        {
            _lastSyncedAudioKey = latestOut;
            _volumePct = LumosAudioVolumeStore.Shared.GetVolume(latestOut);
            LumosFmAudioBridge.SyncState(FmRadio.ReadStatus().IsPoweredOn, latestOut, () => _volumePct);
            _needsRedraw = true;
        }
        else
        {
            Int32 storedVol = LumosAudioVolumeStore.Shared.GetVolume(latestOut);
            if (storedVol != _volumePct && LumosAudioVolumeStore.Shared.HasSavedVolume(latestOut))
            {
                _volumePct = storedVol;
                _needsRedraw = true;
            }
        }

        if (!LumosAudioHal.TryDetectHardwareHeadphones(out Boolean connected))
        {
            return;
        }

        Boolean? prev = _lastJackConnected;
        _lastJackConnected = connected;
        if (_wiredHeadsetConnected != connected)
        {
            _wiredHeadsetConnected = connected;
            _needsRedraw = true;
        }

        if (prev is null || prev.Value == connected)
        {
            return;
        }

        if (connected)
        {
            SelectAudioOutput(LumosAudioOutputStore.OutputHeadphones);
            ShowToast("settings:sound", "Audio", "Headphones connected", logToTimeline: false);
        }
        else
        {
            String activeKey = LumosAlsaAudioEngine.GetActiveOutputKey();
            if (activeKey == LumosAudioOutputStore.OutputHeadphones)
            {
                String fallback = LumosBluetoothA2dpStreamer.ConnectedAddress is String btAddr
                    ? LumosAudioOutputStore.FormatBluetoothKey(btAddr)
                    : LumosAudioOutputStore.OutputSpeaker;
                SelectAudioOutput(fallback);
            }

            ShowToast("settings:sound", "Audio", "Headphones disconnected", logToTimeline: false);
        }

        _needsRedraw = true;
    }

    public void ExecuteSystemPowerAction(Int32 action)
    {
        if (action == 0)
        {
            EnterSleep();
        }
        else if (action == 1)
        {
            RunQuickShell("reboot -f");
        }
        else if (action == 2)
        {
            ShowGoodbyeAndPowerOff(executePoweroff: true);
        }
    }

    public String T(String key, String fallback)
    {
        String lang = LiteUiPrimitives.LangCodes[Math.Clamp(_langIdx, 0, LiteUiPrimitives.LangCodes.Length - 1)];
        if (GettextCatalog.TryTranslate(lang, key, out String translated) && !String.IsNullOrEmpty(translated))
        {
            return translated;
        }

        return fallback;
    }

    public Int32 Run()
    {
        if (!_fb.Open("/dev/fb0"))
        {
            Console.Error.WriteLine("lumos-shell: failed to open /dev/fb0");
            return 1;
        }

        DetectHardwareCapabilities();
        LoadPersistedSettings();
        RefreshTelemetry(force: true);
        OpenInputDevices();

        if (_standaloneAppId is not null)
        {
            // Standalone App Mode: skip heavy home hero/photos decode & app scan for <90ms instant launch + ~15MB RAM!
            LoadNavIconOnly();
            return RunStandaloneAppLoop();
        }

        LoadVisualAssets();
        DiscoverInstalledApps();
        RebuildTimeline();
        InitializeBootLockSecurity();
        LumosTimeSync.TriggerBackgroundSync();
        LumosCalendarFeed.TriggerBackgroundRefresh();
        ApplyCapacitiveGlow(_capGlowEnabled);
        if (_wifiOn && LumosWifiManager.HasWifiInterface())
        {
            LumosWifiManager.SetPower(true);
            LumosWifiManager.TryAutoReconnectSaved();
        }

        return RunShellLoop();
    }

    public Int32 RenderOffscreenSnapshot(String outPngPath, Boolean darkTheme, Int32 waitMs, Int32 tabIndex, Boolean landscape = false, Int32 scrollPx = 0, Int32 dragX = 0, Int32 dragY = 0, Boolean dumpBlocks = false)
    {
        if (!_fb.OpenOffscreen(1080, 1920))
        {
            return 1;
        }

        _isDark = darkTheme;
        _hasPhysicalNavKeys = true;
        _isLocked = false;
        _isSleeping = false;
        LoadPersistedSettings();
        RefreshTelemetry(force: true);
        _isDark = darkTheme;
        _fb.SetOrientation(landscape ? DisplayOrientation.LandscapeLeft90 : DisplayOrientation.Portrait0);

        if (_standaloneAppId == "aura")
        {
            String prevPack = LumosPresentationRegistry.Current.Pack.Id;
            try
            {
                LumosPresentationRegistry.SetActivePack("aura", persist: false);
                LiteUiPrimitives.RefreshAccentCatalog();
                _accentIdx = 0;
                LoadVisualAssets();
                DiscoverInstalledApps();
                RebuildTimeline();
                RefreshLiveTileMetricsIfStale(force: true);
                String auraSub = (InitialAppSubArg ?? "home").Trim().ToLowerInvariant();
                if (auraSub == "lock")
                {
                    _isLocked = true;
                    _lockCurtainDismissed = false;
                    RenderShellFrame();
                }
                else if (auraSub == "shade")
                {
                    _plane = ShellPlane.Today;
                    _shadeOpen = true;
                    _shadeRevealPx = _fb.Height;
                    RenderShellFrame();
                }
                else if (auraSub == "allapps")
                {
                    _plane = ShellPlane.AllApps;
                    RenderShellFrame();
                }
                else if (auraSub == "timeline")
                {
                    _plane = ShellPlane.Timeline;
                    RenderShellFrame();
                }
                else if (auraSub.StartsWith("app:", StringComparison.Ordinal))
                {
                    String targetApp = auraSub[4..].Trim();
                    LoadNavIconOnly();
                    _appHost = new StandaloneAppHost(targetApp, this);
                    RenderAppFrame();
                }
                else if (auraSub == "wallpaper")
                {
                    String sampleWall = "/opt/lumos/media/Wallpapers/Emerald Aurora.png";
                    if (File.Exists(sampleWall)) _homeWallpaperPath = sampleWall;
                    _plane = ShellPlane.Today;
                    _auraHomePage = 0;
                    RenderShellFrame();
                }
                else
                {
                    _plane = ShellPlane.Today;
                    _auraHomePage = 0;
                    RenderShellFrame();
                }

                return _fb.SaveBackbufferPng(outPngPath) ? 0 : 1;
            }
            finally
            {
                LumosPresentationRegistry.SetActivePack(prevPack, persist: false);
                LiteUiPrimitives.RefreshAccentCatalog();
            }
        }

        if (_standaloneAppId == "desktop")
        {
            LoadVisualAssets();
            if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "wallpaper", StringComparison.OrdinalIgnoreCase))
            {
                String sampleWall = "/opt/lumos/media/Wallpapers/Cobalt Silk.png";
                if (File.Exists(sampleWall)) _homeWallpaperPath = sampleWall;
            }

            DiscoverInstalledApps();
            RebuildTimeline();
            String sub = (InitialAppSubArg ?? "start").Trim().ToLowerInvariant();
            String? restorePackAfterDesk = null;
            if (sub.StartsWith("aura", StringComparison.Ordinal))
            {
                restorePackAfterDesk = LumosPresentationRegistry.Current.Pack.Id;
                LumosPresentationRegistry.SetActivePack("aura", persist: false);
                sub = sub.Length > 5 && sub[4] == '-' ? sub[5..] : "start";
            }

            if (sub.StartsWith("showcase", StringComparison.Ordinal))
            {
                ApplyShowcaseStartLayout(forDesktop: true);
                sub = sub.Length > 9 && sub[8] == '-' ? sub[9..] : "start";
            }

            try
            {
                using LumosDesktopSession snapDesk = new(this, lowRamMode: false);
                if (sub == "lock")
                {
                    _isLocked = true;
                    _pinEnabled = true;
                    _pinRequiredForUnlock = true;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start, showLockPin: false);
                }
                else if (sub == "pin")
                {
                    _isLocked = true;
                    _pinEnabled = true;
                    _pinRequiredForUnlock = true;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start, showLockPin: true);
                }
                else if (sub == "top")
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start, topDrawerOpen: true);
                }
                else if (sub == "bottom")
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start, bottomDrawerOpen: true);
                }
                else if (sub == "split")
                {
                    _isLocked = false;
                    snapDesk.EnterSplitMultitask("notes", "calculator");
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.SplitMultitask);
                }
                else if (sub == "allapps")
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.AllApps);
                }
                else if (sub == "edit")
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start, startEditMode: true);
                }
                else if (sub.StartsWith("app:", StringComparison.Ordinal))
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.SingleApp, singleAppId: sub[4..].Trim());
                }
                else
                {
                    _isLocked = false;
                    snapDesk.SetSnapshotStateForTest(DesktopViewMode.Start);
                }

                return snapDesk.RenderSnapshotToPng(outPngPath, width: 1280, height: 720, scale: 1.0f) ? 0 : 1;
            }
            finally
            {
                if (restorePackAfterDesk is not null)
                {
                    LumosPresentationRegistry.SetActivePack(restorePackAfterDesk, persist: false);
                }
            }
        }

        if (_standaloneAppId is "split" or "split-h")
        {
            LoadVisualAssets();
            if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "wallpaper", StringComparison.OrdinalIgnoreCase))
            {
                String sampleWall = "/opt/lumos/media/Wallpapers/Cobalt Silk.png";
                if (File.Exists(sampleWall)) _homeWallpaperPath = sampleWall;
            }

            DiscoverInstalledApps();
            String topId = "browser";
            String botId = "battery";
            if (!String.IsNullOrWhiteSpace(InitialAppSubArg))
            {
                String[] sp = InitialAppSubArg.Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (sp.Length >= 1) topId = sp[0].Trim();
                if (sp.Length >= 2) botId = sp[1].Trim();
            }

            EnterSplitScreen(topId, botId);
            if (_standaloneAppId == "split-h")
            {
                _splitHost?.SetLayoutMode(SplitLayoutMode.Horizontal);
            }

            RenderShellFrame();
            if (waitMs > 0)
            {
                Int64 deadline = Environment.TickCount64 + Math.Clamp(waitMs, 50, 12000);
                while (Environment.TickCount64 < deadline)
                {
                    _splitHost?.Tick();
                    if (_splitHost?.ConsumeAsyncDirty() == true)
                    {
                        RenderShellFrame();
                    }

                    Thread.Sleep(40);
                }
            }

            RenderShellFrame();
            return _fb.SaveBackbufferPng(outPngPath) ? 0 : 1;
        }

        if (_standaloneAppId is null || _standaloneAppId is "today" or "allapps" or "search" or "shade" or "timeline")
        {
            if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "mixed", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("calendar", 0, 0, StartTileSize.Wide),
                    new StartTileEntry("photos", 0, 2, StartTileSize.Small),
                    new StartTileEntry("battery", 1, 2, StartTileSize.Small),
                    new StartTileEntry("recorder", 0, 3, StartTileSize.Small),
                    new StartTileEntry("compass", 1, 3, StartTileSize.Small),
                    new StartTileEntry("clock", 2, 2, StartTileSize.Medium),
                    new StartTileEntry("camera", 0, 4, StartTileSize.Medium),
                    new StartTileEntry("maps", 2, 4, StartTileSize.Medium)
                ]);
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "showcase", StringComparison.OrdinalIgnoreCase))
            {
                ApplyShowcaseStartLayout(forDesktop: false);
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "wallpaper", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("messenger", 0, 0, StartTileSize.Wide, Page: 0),
                    new StartTileEntry("mail", 0, 2, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("browser", 2, 2, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("photos", 0, 4, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("maps", 2, 4, StartTileSize.Small, Page: 0),
                    new StartTileEntry("files", 3, 4, StartTileSize.Small, Page: 0),
                    new StartTileEntry("notes", 2, 5, StartTileSize.Small, Page: 0),
                    new StartTileEntry("settings", 3, 5, StartTileSize.Small, Page: 0),
                    new StartTileEntry("video", 0, 6, StartTileSize.Wide, Page: 0)
                ]);
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "hero-photos", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("photos", 0, 0, StartTileSize.Hero),
                    new StartTileEntry("calendar", 0, 4, StartTileSize.Small),
                    new StartTileEntry("battery", 1, 4, StartTileSize.Small),
                    new StartTileEntry("tasks", 0, 5, StartTileSize.Small),
                    new StartTileEntry("notes", 1, 5, StartTileSize.Small),
                    new StartTileEntry("weather", 2, 4, StartTileSize.Medium)
                ]);
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "bespoke", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("maps", 0, 0, StartTileSize.Wide, Page: 0),
                    new StartTileEntry("battery", 0, 2, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("compass", 2, 2, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("radio", 0, 4, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("clock", 2, 4, StartTileSize.Medium, Page: 0)
                ]);
                _startScrollPx = 0;
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "live-showcase", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("compass", 0, 0, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("radio", 2, 0, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("weather", 0, 2, StartTileSize.Wide, Page: 0),
                    new StartTileEntry("battery", 0, 4, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("clock", 2, 4, StartTileSize.Medium, Page: 0)
                ]);
                _startScrollPx = 0;
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "full-width", StringComparison.OrdinalIgnoreCase))
            {
                _wp7StartGutter = false;
                StartLayout.ReserveRightGutter = false;
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "tilesettings-browser", StringComparison.OrdinalIgnoreCase))
            {
                OpenTileSettingsFor("browser");
                _tileSiteUrlDraft = "https://nos.nl";
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "tilesettings-calendar", StringComparison.OrdinalIgnoreCase))
            {
                OpenTileSettingsFor("calendar");
            }
            else if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "multipage", StringComparison.OrdinalIgnoreCase))
            {
                StartLayout.ReplaceInMemoryForSnapshot(
                [
                    new StartTileEntry("calendar", 0, 0, StartTileSize.Hero, Page: 0),
                    new StartTileEntry("music", 0, 4, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("photos", 2, 4, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("weather", 0, 6, StartTileSize.Wide, Page: 0),
                    new StartTileEntry("browser", 0, 8, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("maps", 2, 8, StartTileSize.Medium, Page: 0),
                    new StartTileEntry("battery", 0, 10, StartTileSize.Small, Page: 0),
                    new StartTileEntry("calculator", 1, 10, StartTileSize.Small, Page: 0),
                    new StartTileEntry("notes", 2, 10, StartTileSize.Medium, Page: 0)
                ]);
                _startScrollPx = ComputeStartMaxScroll();
            }

            LoadVisualAssets();
            if (_standaloneAppId == "today" && String.Equals(InitialAppSubArg, "wallpaper", StringComparison.OrdinalIgnoreCase))
            {
                String sampleWall = "/opt/lumos/media/Wallpapers/Cobalt Silk.png";
                if (File.Exists(sampleWall)) _homeWallpaperPath = sampleWall;
            }

            DiscoverInstalledApps();
            RebuildTimeline();
            RefreshLiveTileMetricsIfStale(force: true);
            _plane = _standaloneAppId switch
            {
                "allapps" => ShellPlane.AllApps,
                "timeline" => ShellPlane.Timeline,
                _ => ShellPlane.Today
            };
            if (_standaloneAppId is "search" or "shade")
            {
                _shadeOpen = true;
                _shadeRevealPx = _fb.Height;
            }

            _searchKeyboardOpen = false;
            RenderShellFrame();
            if (scrollPx != 0)
            {
                if (_shadeOpen) _searchScrollPx = Math.Clamp(scrollPx, 0, ComputeSearchMaxScroll());
                else if (_plane == ShellPlane.Today) _startScrollPx = Math.Clamp(scrollPx, 0, ComputeStartMaxScroll());
                else if (_plane == ShellPlane.AllApps) _allAppsScrollPx = Math.Clamp(scrollPx, 0, ComputeAllAppsMaxScroll());
                else if (_plane == ShellPlane.Timeline) _timelineScrollPx = Math.Clamp(scrollPx, 0, ComputeTimelineMaxScroll());
            }

            _dragOffsetX = dragX;
            _dragOffsetY = dragY;
            RenderShellFrame();
            return _fb.SaveBackbufferPng(outPngPath) ? 0 : 1;
        }

        LoadNavIconOnly();
        _appHost = new StandaloneAppHost(_standaloneAppId, this);
        // Prime one render so viewport dimensions (e.g. Maps tile requests) are triggered before waiting
        RenderAppFrame();

        if (tabIndex > 0)
        {
            LiteAction tabAct = _standaloneAppId switch
            {
                "compass" => LiteAction.CompassTab,
                "people" => LiteAction.PeopleTab,
                "recorder" => LiteAction.RecorderTab,
                "weather" => LiteAction.WeatherTab,
                "calculator" => LiteAction.CalcTab,
                "tasks" => LiteAction.TasksTab,
                _ => LiteAction.None
            };
            if (tabAct != LiteAction.None)
            {
                _appHost.HandleAction(new HitBox(0, 0, 1, 1, tabAct, tabIndex), 0, 0);
            }
        }

        if (waitMs > 0)
        {
            Int64 deadline = Environment.TickCount64 + Math.Clamp(waitMs, 50, 12000);
            while (Environment.TickCount64 < deadline)
            {
                _appHost.Tick();
                if (_appHost.ConsumeAsyncDirty())
                {
                    RenderAppFrame();
                }

                Thread.Sleep(80);
            }
        }

        RenderAppFrame();
        if (scrollPx != 0)
        {
            _appHost.OnVerticalScroll(-scrollPx);
            RenderAppFrame();
        }

        if (dumpBlocks && _appHost.DumpBrowserSummary() is String summary)
        {
            Console.WriteLine(summary);
        }

        if (String.Equals(outPngPath, "-", StringComparison.Ordinal))
        {
            return 0;
        }

        return _fb.SaveBackbufferPng(outPngPath) ? 0 : 1;
    }

    private Int32 RunShellLoop()
    {
        _desktopSession ??= new LumosDesktopSession(this, _totalRamMb > 0 && _totalRamMb <= 800);
        _desktopSession.Start();
        Stopwatch frameSw = new();
        while (!_shouldExit)
        {
            Int64 nowMs = Environment.TickCount64;
            if (nowMs - _lastTelemetryMs >= 4000)
            {
                RefreshTelemetry(force: false);
                ReadNowPlayingState();
                EnforceLowMemoryGuardian();
                // Keep WPE WebKit silently pre-warmed & always connected on >= 900 MB devices (e.g. Lumia 1520)
                if (_totalRamMb >= 900 && nowMs - _shellStartedMs >= 2200)
                {
                    Int32 estVpH = Math.Max(320, _fb.Height - LumuiChrome.StatusBarHeight(_fb) - NavBarHeight - _fb.Sc(50));
                    LumosWpeEngine.EnsurePrewarmedInBackground(_fb.Width, estVpH, _fb.Scale);
                }

                _needsRedraw = true;
            }

            if (LumosCalendarFeed.ConsumeFreshUpdate())
            {
                LoadHeroImageIfChanged();
                _needsRedraw = true;
            }

            // Live hardware-driven Start tiles (Compass magnetometer heading + FM Radio tuner state)
            if (!_isSleeping && !_isLocked && _plane == ShellPlane.Today && !IsShadeVisible && _editingStartAppId is null)
            {
                Boolean hasCompassOnPage = false;
                Boolean hasRadioOnPage = false;
                for (Int32 ti = 0; ti < _renderedStartTiles.Count; ti++)
                {
                    String tid = _renderedStartTiles[ti].AppId;
                    if (tid.Equals("compass", StringComparison.OrdinalIgnoreCase)) hasCompassOnPage = true;
                    else if (tid.Equals("radio", StringComparison.OrdinalIgnoreCase)) hasRadioOnPage = true;
                }

                if (hasCompassOnPage && nowMs - _lastCompassPollMs >= 480)
                {
                    _lastCompassPollMs = nowMs;
                    LumosHardwareSensors.RequestAsyncSnapshotRefresh();
                    HardwareSensorsSnapshot cSnap = LumosHardwareSensors.GetCachedSnapshotOrDefault();
                    if (cSnap.HasMag)
                    {
                        Int32 curDeg = (((Int32)Math.Round(cSnap.HeadingDegrees) % 360) + 360) % 360;
                        if (curDeg != _lastCompassHeadingDeg)
                        {
                            _lastCompassHeadingDeg = curDeg;
                            _needsRedraw = true;
                        }
                    }
                }

                if (hasRadioOnPage && nowMs - _lastFmLivePollMs >= 2000)
                {
                    _lastFmLivePollMs = nowMs;
                    if (RefreshLiveFmTileState())
                    {
                        _needsRedraw = true;
                    }
                }
            }

            if (LumosToastBridge.TryConsume(out String ipcAppId, out String ipcAppName, out String ipcMsg))
            {
                ShowToast(ipcAppId, ipcAppName, ipcMsg, logToTimeline: false);
            }

            if (_toastAppId is not null && nowMs >= _toastExpireMs)
            {
                _toastAppId = null;
                _needsRedraw = true;
            }

            if (_volumeHudExpireMs > 0 && nowMs >= _volumeHudExpireMs)
            {
                _volumeHudExpireMs = 0;
                _needsRedraw = true;
            }

            Int32 curMin = LumosClockSettings.GetLocalNow().Minute;
            if (curMin != _lastClockMinute)
            {
                _lastClockMinute = curMin;
                _needsRedraw = true;
            }

            // Live multi-photo Start tile slideshow tick & periodic live web-monitor tile refresh
            if (!_isSleeping && !_isLocked)
            {
                Boolean isLowRam = _totalRamMb > 0 && _totalRamMb <= 800;
                _webTileRefresher.Tick(nowMs, StartLayout, isLowRam);
                if (_webTileRefresher.ConsumeDirty())
                {
                    RefreshLiveTileMetricsIfStale(force: true);
                    _webTileImgCache.Clear();
                    _needsRedraw = true;
                }

                if (_plane == ShellPlane.Today)
                {
                    Int32 minCycle = LumosTilePrefsStore.GetMinActiveCycleSeconds();
                    if (minCycle > 0)
                    {
                        Int64 elapsedSec = Math.Max(0, (nowMs - _tileSlideshowEpochMs) / 1000L);
                        Int64 bucket = elapsedSec / minCycle;
                        if (bucket != _lastSlideshowCheckSec)
                        {
                            _lastSlideshowCheckSec = bucket;
                            _needsRedraw = true;
                        }
                    }
                }
            }

            PruneExitedChildren();
            PollLockSecurity(nowMs);
            ProcessRemoteCommands();
            PollAutoRotate(nowMs);
            PollAutoBrightness(nowMs);
            PollAudioJack(nowMs);
            if (_splitHost is { IsActive: true })
            {
                if (_splitHost.NeedsPeriodicTick)
                {
                    _splitHost.Tick();
                    _needsRedraw = true;
                }

                if (_splitHost.ConsumeAsyncDirty())
                {
                    _needsRedraw = true;
                }
            }

            StepKineticScroll(isAppMode: false);
            StepStartTileDragLoop(nowMs);

            Boolean desktopActive = _desktopSession?.IsActive ?? false;
            if (desktopActive)
            {
                _desktopSession!.Tick(nowMs);
            }
            else
            {
                _desktopSession?.PollIdle(nowMs);
            }

            // Drain all pending input events BEFORE rendering so finger tracking is 1:1 zero-lag!
            Int32 shellPollTimeout = desktopActive
                ? (_desktopSession!.IsBusyOrAnimating ? 2 : 6)
                : (_isSleeping
                    ? 200
                    : (_needsRedraw ? 0 : ((_scrollFlingActive || _tileDragAnimating || _tileDragAutoScrollDir != 0 || _auraDraggingIcon) ? 4 : (_splitHost is { NeedsPeriodicTick: true } ? 40 : 16))));
            PollInputs(timeoutMs: shellPollTimeout, isAppMode: false);
            CheckLongPressTimers(Environment.TickCount64, isAppMode: false);

            if (_needsRedraw && !_isSleeping)
            {
                frameSw.Restart();
                _pendingPresentDirtyY = 0;
                _pendingPresentDirtyH = -1;
                RenderShellFrame();
                if (_pendingPresentDirtyH > 0)
                {
                    _fb.PresentBandFast(_pendingPresentDirtyY, _pendingPresentDirtyH);
                }
                else if (_shadeDragging || _draggingStartTile || _auraDraggingIcon || _tileDragAnimating || _dragOffsetX != 0 || _dragOffsetY != 0 ||
                         _dismissOpenAppDy != 0 || _powerCurtainDy != 0 || _scrollFlingActive ||
                         _gesture is GestureMode.ListScroll or GestureMode.ShadeScroll or GestureMode.OpenAppDismissDrag)
                {
                    _fb.PresentFast();
                }
                else
                {
                    _fb.Present();
                }

                frameSw.Stop();
                RecordFrameTiming(frameSw.Elapsed.TotalMilliseconds);
                _needsRedraw = false;
            }
            else if (!_isSleeping && !_isLocked && _gesture == GestureMode.None && !_touchPendingDown && !IsShadeVisible && !desktopActive &&
                     _plane == ShellPlane.Today && LumosPresentationRegistry.Current.IsAuraLauncher &&
                     !_auraDraggingIcon && _dragOffsetX == 0 && _dragOffsetY == 0 &&
                     _shellContextMenu is null && _shellConfirm is null && _tileSettingsAppId is null)
            {
                PrewarmOneAuraSwipeAssetIfIdle();
            }
        }

        return 0;
    }

    private Int32 RunStandaloneAppLoop()
    {
        _appHost = new StandaloneAppHost(_standaloneAppId!, this);
        DrainAllPendingInputEvents();
        Stopwatch frameSw = new();
        Int64 lastPeriodicTickMs = 0;
        Boolean isBrowserApp = String.Equals(_standaloneAppId, "browser", StringComparison.OrdinalIgnoreCase);
        Boolean isCameraApp = String.Equals(_standaloneAppId, "camera", StringComparison.OrdinalIgnoreCase);

        while (!_shouldExit)
        {
            Int64 nowMs = Environment.TickCount64;
            HandleAppWakeupIfPending();

            Int32 tickInterval = isCameraApp ? 120 : 30;
            if (_appHost.NeedsPeriodicTick && (nowMs - lastPeriodicTickMs) >= tickInterval)
            {
                lastPeriodicTickMs = nowMs;
                _appHost.Tick();
                if (!isCameraApp)
                {
                    _needsRedraw = true;
                }
            }

            if (_appHost.ConsumeAsyncDirty())
            {
                _needsRedraw = true;
            }

            if (nowMs - _lastTelemetryMs >= 5000)
            {
                RefreshTelemetry(force: false);
                _needsRedraw = true;
            }

            if (_volumeHudExpireMs > 0 && nowMs >= _volumeHudExpireMs)
            {
                _volumeHudExpireMs = 0;
                _needsRedraw = true;
            }

            if (_toastAppId is not null && nowMs >= _toastExpireMs)
            {
                _toastAppId = null;
                _needsRedraw = true;
            }

            ProcessRemoteCommands();
            PollAutoRotate(nowMs);
            PollAutoBrightness(nowMs);
            PollAudioJack(nowMs);
            StepKineticScroll(isAppMode: true);
            Int32 appPollMs = _needsRedraw ? 0 : (_scrollFlingActive ? 4 : ((isBrowserApp || isCameraApp) ? 4 : (_appHost.NeedsPeriodicTick ? 28 : 16)));
            PollInputs(timeoutMs: appPollMs, isAppMode: true);
            CheckLongPressTimers(Environment.TickCount64, isAppMode: true);

            if (_needsRedraw)
            {
                frameSw.Restart();
                RenderAppFrame();
                if (isBrowserApp || isCameraApp || _shadeDragging || _scrollFlingActive || _gesture is GestureMode.ListScroll or GestureMode.AppCustomDrag or GestureMode.ShadeScroll)
                {
                    _fb.PresentFast();
                }
                else
                {
                    _fb.Present();
                }

                frameSw.Stop();
                RecordFrameTiming(frameSw.Elapsed.TotalMilliseconds);
                _needsRedraw = false;
            }
        }

        _appHost.Dispose();
        return 0;
    }

    private void RenderAppFrame()
    {
        _hits.Clear();
        _bSliderW = 0;
        _vSliderW = 0;
        _fb.ResetTransformAndClip();
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);

        if (_shadeDragging && _shadeRevealPx > 0)
        {
            RenderCachedShadeComposite(th, isAppMode: true);
            return;
        }

        if (_animCacheKind == AnimCacheKind.Shade) ClearAnimLayerCache();

        if (_screenTorchOn)
        {
            _fb.FillRect(0, 0, _fb.Width, _fb.Height, FramebufferCanvas.Hex(0xFFFFFF));
            Int32 pw = _fb.Sc(220);
            Int32 ph = _fb.Sc(40);
            Int32 px = (_fb.Width - pw) / 2;
            Int32 py = _fb.Height - NavBarHeight - _fb.Sc(88);
            _fb.FillRect(px, py, pw, ph, FramebufferCanvas.Hex(0x14171F));
            String msg = "Tap anywhere to turn off";
            Int32 mw = _fb.MeasureText(msg, _fb.Sc(12), 1);
            _fb.DrawText(px + ((pw - mw) / 2), py + _fb.Sc(25), msg, _fb.Sc(12), 1, FramebufferCanvas.Hex(0xFFFFFF), pw - _fb.Sc(12));
            LiteUiPrimitives.AddHit(_fb, _hits, 0, 0, _fb.Width, _fb.Height, LiteAction.ToggleScreenTorch);
            return;
        }

        _appHost?.Render(_fb, _hits, th);
        LiteTheme statusTh = (_appHost?.PreferDarkStatusBar ?? (_standaloneAppId == "camera"))
            ? LiteUiPrimitives.ResolveTheme(isDark: true, _accentIdx)
            : th;
        if (!IsShadeVisible)
        {
            Boolean hasToast = _toastAppId is not null && _toastAppName is not null && _toastMessage is not null;
            LumosResolvedPresentation tPres = LumosPresentationRegistry.Current;
            Boolean overlayToast = hasToast && (tPres.IsAuraToasts || tPres.FloatingToasts);
            if (!hasToast || overlayToast)
            {
                DrawShellStatusBar(statusTh, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
            }

            if (hasToast)
            {
                LiteUiPrimitives.DrawToastBanner(_fb, _hits, th, _toastAppId!, _toastAppName!, _toastMessage!, _lumosIconWhite, NavBarHeight);
            }
        }

        if (IsShadeVisible)
        {
            // Clear underlying app hitboxes when shade is open so taps never bleed through to the app!
            _hits.Clear();
            _bSliderW = 0;
            _vSliderW = 0;
            RenderQuickActionsShade(th, isAppMode: true);
        }

        if (_volumeHudExpireMs > 0)
        {
            LiteUiPrimitives.DrawVolumeOverlay(_fb, statusTh, _volumePct);
        }

        LiteUiPrimitives.DrawSoftNavBar(
            _fb, _hits, NavBarHeight, _lumosIconWhite,
            LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
    }

    private void RenderShellFrame()
    {
        _hits.Clear();
        _bSliderW = 0;
        _vSliderW = 0;
        _fb.ResetTransformAndClip();
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);

        if (_screenTorchOn)
        {
            _fb.FillRect(0, 0, _fb.Width, _fb.Height, FramebufferCanvas.Hex(0xFFFFFF));
            Int32 pw = _fb.Sc(220);
            Int32 ph = _fb.Sc(40);
            Int32 px = (_fb.Width - pw) / 2;
            Int32 py = _fb.Height - NavBarHeight - _fb.Sc(88);
            _fb.FillRect(px, py, pw, ph, FramebufferCanvas.Hex(0x14171F));
            String msg = "Tap anywhere to turn off";
            Int32 mw = _fb.MeasureText(msg, _fb.Sc(12), 1);
            _fb.DrawText(px + ((pw - mw) / 2), py + _fb.Sc(25), msg, _fb.Sc(12), 1, FramebufferCanvas.Hex(0xFFFFFF), pw - _fb.Sc(12));
            LiteUiPrimitives.AddHit(_fb, _hits, 0, 0, _fb.Width, _fb.Height, LiteAction.ToggleScreenTorch);
            return;
        }

        if (_isShuttingDown || _goodbyePreviewOpen)
        {
            RenderGoodbyeScreen();
            return;
        }

        if (_powerMenuOpen)
        {
            RenderPowerMenu(th);
            return;
        }

        if (_isLocked)
        {
            RenderLockScreenComposite(th);
            return;
        }

        if (_shadeDragging && _shadeRevealPx > 0)
        {
            RenderCachedShadeComposite(th, isAppMode: false);
            return;
        }

        if (_animCacheKind == AnimCacheKind.Shade || _animCacheKind == AnimCacheKind.LockCurtain)
        {
            ClearAnimLayerCache();
        }

        if (_splitHost is { IsActive: true })
        {
            ClearAnimLayerCache();
            Int32 splitBarH = LumuiChrome.StatusBarHeight(_fb);
            _splitHost.Render(_fb, _hits, th, splitBarH, NavBarHeight, _apps);
            if (!IsShadeVisible)
            {
                DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
            }
            else
            {
                _hits.Clear();
                _bSliderW = 0;
                _vSliderW = 0;
                RenderQuickActionsShade(th, isAppMode: false);
            }

            if (_volumeHudExpireMs > 0)
            {
                LiteUiPrimitives.DrawVolumeOverlay(_fb, th, _volumePct);
            }

            LiteUiPrimitives.DrawSoftNavBar(
                _fb, _hits, NavBarHeight, _lumosIconWhite,
                LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            return;
        }

        // Live 60 FPS 2-layer cached plane, Start-page, and Start-tile dragging!
        if (_dragOffsetX != 0)
        {
            RenderCachedHorizontalPlaneDrag(th);
            return;
        }
        else if (_dragOffsetY != 0)
        {
            RenderCachedVerticalPlaneDrag(th);
            return;
        }
        else if (_plane == ShellPlane.OpenApps && _dismissOpenAppIdx >= 0 && _dismissOpenAppIdx < _runningApps.Count && _dismissOpenAppDy != 0)
        {
            RenderCachedOpenAppDismissFrame(th);
            return;
        }
        else if (_plane == ShellPlane.Today && _draggingStartTile && _editingStartAppId is not null)
        {
            RenderCachedTileDragFrame(th);
            return;
        }
        else if (_plane == ShellPlane.Today && LumosPresentationRegistry.Current.IsAuraLauncher && _auraDraggingIcon && _auraDragMoved && _auraDragItem is not null)
        {
            RenderCachedAuraDragFrame(th);
            return;
        }
        else
        {
            if (_animCacheKind is AnimCacheKind.PlaneH or AnimCacheKind.PlaneV or AnimCacheKind.TileDrag or AnimCacheKind.OpenAppDismiss or AnimCacheKind.AuraDrag)
            {
                ClearAnimLayerCache();
            }

            RenderSinglePlane(_plane, th);
        }

        if (!IsShadeVisible)
        {
            Boolean hasToast = _toastAppId is not null && _toastAppName is not null && _toastMessage is not null;
            LumosResolvedPresentation tPres = LumosPresentationRegistry.Current;
            Boolean overlayToast = hasToast && (tPres.IsAuraToasts || tPres.FloatingToasts);
            if (!hasToast || overlayToast)
            {
                DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
            }

            if (hasToast)
            {
                LiteUiPrimitives.DrawToastBanner(_fb, _hits, th, _toastAppId!, _toastAppName!, _toastMessage!, _lumosIconWhite, NavBarHeight);
            }
        }

        if (_tileSettingsAppId is not null && !IsShadeVisible)
        {
            RenderStartTileSettingsOverlay(th);
        }

        if (IsShadeVisible)
        {
            _hits.Clear();
            _bSliderW = 0;
            _vSliderW = 0;
            RenderQuickActionsShade(th, isAppMode: false);
        }

        if (_volumeHudExpireMs > 0)
        {
            LiteUiPrimitives.DrawVolumeOverlay(_fb, th, _volumePct);
        }

        if (_shellConfirm is not null)
        {
            LumuiChrome.DrawConfirmSheet(_fb, _hits, th, NavBarHeight, _shellConfirm);
        }
        else if (_shellContextMenu is not null)
        {
            LumuiChrome.DrawContextMenu(_fb, _hits, th, NavBarHeight, _shellContextMenu, scrollPx: _shellContextMenuScrollPx);
        }

        LiteUiPrimitives.DrawSoftNavBar(
            _fb, _hits, NavBarHeight, _lumosIconWhite,
            LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
    }

    private ShellPlane? ResolveHorizontalNeighbor(ShellPlane cur, Int32 dx)
    {
        if (LumosPresentationRegistry.Current.IsAuraLauncher)
        {
            if (cur == ShellPlane.Today)
            {
                if (dx < 0)
                {
                    // Swipe right-to-left advances Aura Home pages (never opens All Apps — App Drawer handles All Apps!)
                    return (_auraHomePage + 1) < AuraLayout.PageCount ? ShellPlane.Today : null;
                }

                // Swipe left-to-right returns to previous Aura Home page, or opens Timeline from Page 0
                return _auraHomePage > 0 ? ShellPlane.Today : ShellPlane.Timeline;
            }

            if (cur == ShellPlane.AllApps)
            {
                return null;
            }
        }

        return cur switch
        {
            ShellPlane.Today => dx > 0 ? ShellPlane.Timeline : ShellPlane.AllApps,
            ShellPlane.AllApps => dx > 0 ? ShellPlane.Today : null,
            ShellPlane.Timeline => dx < 0 ? ShellPlane.Today : null,
            ShellPlane.OpenApps => dx < 0 ? ShellPlane.Today : null,
            _ => null
        };
    }

    private Int32 ResolveAuraDragTargetPage(Int32 dx)
    {
        if (!LumosPresentationRegistry.Current.IsAuraLauncher || _plane != ShellPlane.Today) return -1;
        if (dx < 0 && (_auraHomePage + 1) < AuraLayout.PageCount) return _auraHomePage + 1;
        if (dx > 0 && _auraHomePage > 0) return _auraHomePage - 1;
        return -1;
    }

    private ShellPlane? ResolveVerticalNeighbor(ShellPlane cur, Int32 dy) => null;

    private Int32 ComputeStartMaxScroll(Boolean allowDragTail = false)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        IReadOnlyList<StartTileEntry>? src = _draggingStartTile && _dragPreviewTiles is not null
            ? _dragPreviewTiles
            : null;
        return StartLayout.ComputeMaxScrollPx(_fb, barH, NavBarHeight, extraRows: allowDragTail ? 2 : 0, overrideTiles: src);
    }

    private void ClearTileDragSession(Boolean disposeSprites)
    {
        _draggingStartTile = false;
        _tileDragAnimating = false;
        _tileDragAutoScrollDir = 0;
        _tileDragAutoScrollTickMs = 0;
        _tileDragAutoScrollRem = 0.0f;
        _liveDragLastCol = -1;
        _liveDragLastRow = -1;
        _dragBaseline = null;
        _dragPreviewTiles = null;
        _tileDragAnims.Clear();
        if (disposeSprites)
        {
            foreach (TileDragSprite sp in _tileDragSprites.Values)
            {
                sp.Layer?.Dispose();
            }

            _tileDragSprites.Clear();
            if (_animCacheKind == AnimCacheKind.TileDrag)
            {
                ClearAnimLayerCache();
            }
        }
    }

    private static Single EaseOutCubic(Single t)
    {
        Single inv = 1.0f - Math.Clamp(t, 0.0f, 1.0f);
        return 1.0f - (inv * inv * inv);
    }

    private void RenderSinglePlane(ShellPlane p, LiteTheme th)
    {
        switch (p)
        {
            case ShellPlane.Today: RenderTodayPlane(th); break;
            case ShellPlane.AllApps: RenderAllAppsPlane(th); break;
            case ShellPlane.OpenApps: RenderOpenAppsPlane(th); break;
            case ShellPlane.Timeline: RenderTimelinePlane(th); break;
            case ShellPlane.Search: RenderSearchPlane(th); break;
        }
    }

    // =========================================================================
    // START SCREEN (Continuous Vertically Scrolling 4-Column Tile Grid!)
    // =========================================================================
    private void RenderTodayPlane(LiteTheme th)
    {
        if (LumosPresentationRegistry.Current.IsAuraLauncher)
        {
            RenderAuraHomePlane(th);
            return;
        }

        Int32 maxScroll = ComputeStartMaxScroll();
        if (_startScrollPx > maxScroll && !_draggingStartTile)
        {
            _startScrollPx = maxScroll;
        }
        else if (_startScrollPx < 0)
        {
            _startScrollPx = 0;
        }

        RenderTodayPage(th, includeStaticOverlay: true);
    }

    private void RenderAuraHomePlane(LiteTheme th)
    {
        Int32 pageCount = AuraLayout.PageCount;
        _auraHomePage = Math.Clamp(_auraHomePage, 0, pageCount - 1);
        RenderAuraHomePlaneForPage(th, _auraHomePage, recordInteractiveRects: true);
    }

    private void RenderAuraHomePlaneForPage(LiteTheme th, Int32 pageIdx, Boolean recordInteractiveRects, Boolean drawWallpaper = true, Boolean drawDock = true, Boolean drawDraggedOverlay = true)
    {
        RefreshLiveTileMetricsIfStale();
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = _fb.Sc(14);
        Int32 fw = w - (pad * 2);
        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        Boolean glossy = pres.AuraGlossyIcons;
        Boolean useAuraIcons = pres.IsAuraAppIcons;
        Boolean showDock = pres.HasAuraBottomDock;

        if (recordInteractiveRects)
        {
            _renderedStartTiles.Clear();
            _renderedAuraItems.Clear();
            _auraDockLeftRect = default;
            _auraDockRightRect = default;
        }

        // 1. Stationary Home wallpaper (custom chosen wallpaper or Aura silk backdrop)
        if (drawWallpaper)
        {
            DrawAuraWallpaperBackdrop(0, 0, w, h, isDark: th.IsDark);
        }

        Int32 dockH = showDock ? (_fb.IsLandscape ? _fb.Sc(54) : _fb.Sc(64)) : 0;
        Int32 dockY = h - navH - dockH;

        // 2. Adaptive launcher grid: Portrait uses sparse 4x5 grid; Landscape reflows widgets (left)
        // and icons (right) into a crisp non-overlapping two-zone widescreen layout.
        Int32 cols = AuraHomeLayoutStore.GridCols;
        Int32 rows = AuraHomeLayoutStore.GridRows;
        Int32 gridTop = barH + _fb.Sc(8);
        Int32 gridBottom = dockY - _fb.Sc(8);
        Int32 gridH = Math.Max(_fb.Sc(160), gridBottom - gridTop);
        Int32 cellW = Math.Max(_fb.Sc(48), fw / cols);
        Int32 rowH = Math.Max(_fb.Sc(56), gridH / rows);
        Int32 gridX = (w - (cellW * cols)) / 2;
        Int32 iconSz = Math.Clamp(Math.Min(cellW - _fb.Sc(18), rowH - _fb.Sc(30)), _fb.Sc(40), _fb.Sc(56));

        if (recordInteractiveRects)
        {
            _auraGridGeom = (gridX, gridTop, cellW, rowH, cols, rows, iconSz, dockY, dockH);
        }

        List<AuraHomeItem> pageItems = AuraLayout.GetItemsOnPage(pageIdx, _apps);
        AuraHomeItem? dragged = ((recordInteractiveRects || !drawDraggedOverlay) && _auraDraggingIcon) ? _auraDragItem : null;

        if (_fb.IsLandscape && pageItems.Count > 0 && !(dragged is not null && _auraDragMoved))
        {
            List<AuraHomeItem> widgets = [];
            List<AuraHomeItem> icons = [];
            for (Int32 i = 0; i < pageItems.Count; i++)
            {
                if (pageItems[i].IsWidget) widgets.Add(pageItems[i]);
                else icons.Add(pageItems[i]);
            }

            widgets.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col.CompareTo(b.Col));
            icons.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col.CompareTo(b.Col));

            Int32 zoneGap = _fb.Sc(14);
            Int32 wGap = _fb.Sc(8);
            Int32 iconAreaX = pad;
            Int32 iconAreaW = fw;

            if (widgets.Count > 0)
            {
                Boolean hasIcons = icons.Count > 0;
                Int32 widgetAreaW = hasIcons
                    ? Math.Clamp((fw * 44) / 100, _fb.Sc(240), _fb.Sc(360))
                    : fw;
                Int32 wCols = (hasIcons && widgets.Count <= 3) || widgets.Count == 1 ? 1 : 2;
                Int32 wRows = Math.Max(1, (widgets.Count + wCols - 1) / wCols);
                Int32 wCardW = (widgetAreaW - ((wCols - 1) * wGap)) / wCols;
                Int32 maxCardH = Math.Max(_fb.Sc(56), (gridH - ((wRows - 1) * wGap)) / wRows);
                Int32 wCardH = Math.Min(maxCardH, _fb.Sc(92));
                Int32 totalWH = (wRows * wCardH) + ((wRows - 1) * wGap);
                Int32 wStartY = gridTop + Math.Max(0, (gridH - totalWH) / 2);

                for (Int32 wi = 0; wi < widgets.Count; wi++)
                {
                    AuraHomeItem wItem = widgets[wi];
                    Int32 wr = wi / wCols;
                    Int32 wc = wi % wCols;
                    Int32 wx = pad + (wc * (wCardW + wGap));
                    Int32 wy = wStartY + (wr * (wCardH + wGap));
                    if (wy + wCardH > gridBottom + _fb.Sc(2)) break;

                    Boolean isLifted = dragged is not null && wItem == dragged;
                    RenderAuraLiveWidgetCard(th, wItem, wx, wy, wCardW, wCardH, pres.IsAuraLiveWidgets, recordInteractiveRects);
                    if (isLifted)
                    {
                        _fb.StrokeRoundedRect(wx - _fb.Sc(2), wy - _fb.Sc(2), wCardW + _fb.Sc(4), wCardH + _fb.Sc(4), _fb.Sc(9), _fb.Sc(2), th.Accent);
                    }

                    if (recordInteractiveRects)
                    {
                        _renderedAuraItems.Add((wItem, wx, wy, wCardW, wCardH));
                    }
                }

                iconAreaX = pad + widgetAreaW + zoneGap;
                iconAreaW = Math.Max(_fb.Sc(160), (pad + fw) - iconAreaX);
            }

            if (icons.Count > 0)
            {
                Int32 lRows = Math.Clamp(gridH / _fb.Sc(74), 2, 3);
                Int32 minCols = widgets.Count > 0 ? 4 : 6;
                Int32 maxCols = widgets.Count > 0 ? 6 : 8;
                Int32 lCols = Math.Clamp(Math.Max(minCols, (icons.Count + lRows - 1) / lRows), minCols, maxCols);
                Int32 lCellW = Math.Max(_fb.Sc(54), iconAreaW / lCols);
                Int32 lRowH = Math.Max(_fb.Sc(64), gridH / lRows);
                Int32 lIconSz = Math.Clamp(Math.Min(lCellW - _fb.Sc(16), lRowH - _fb.Sc(28)), _fb.Sc(34), _fb.Sc(50));
                Int32 usedRows = Math.Min(lRows, (icons.Count + lCols - 1) / lCols);
                Int32 lStartY = gridTop + Math.Max(0, (gridH - (usedRows * lRowH)) / 2);
                Int32 lStartX = iconAreaX + Math.Max(0, (iconAreaW - (lCols * lCellW)) / 2);

                if (recordInteractiveRects)
                {
                    _auraGridGeom = (lStartX, lStartY, lCellW, lRowH, lCols, lRows, lIconSz, dockY, dockH);
                }

                for (Int32 ii = 0; ii < icons.Count; ii++)
                {
                    Int32 ir = ii / lCols;
                    Int32 ic = ii % lCols;
                    if (ir >= lRows) break;
                    AuraHomeItem item = icons[ii];
                    Int32 cX = lStartX + (ic * lCellW);
                    Int32 cY = lStartY + (ir * lRowH);
                    Int32 cx = cX + (lCellW / 2);
                    Int32 totalIconBlockH = lIconSz + _fb.Sc(23);
                    Int32 iy = cY + Math.Max(_fb.Sc(2), (lRowH - totalIconBlockH) / 2);
                    Int32 ix = cx - (lIconSz / 2);

                    if (useAuraIcons)
                    {
                        LiteUiPrimitives.DrawAuraBespokeIcon(_fb, item.AppId, ix, iy, lIconSz, glossy);
                    }
                    else
                    {
                        _fb.FillRect(ix, iy, lIconSz, lIconSz, LiteUiPrimitives.BrandColorForApp(item.AppId, th.Accent));
                        _fb.DrawGlyphCentered(cx, iy + (lIconSz / 2), LiteUiPrimitives.IconForApp(item.AppId), (lIconSz * 46) / 100, 3, FramebufferCanvas.Hex(0xFFFFFF));
                    }

                    Boolean isLifted = dragged is not null && item == dragged;
                    if (isLifted)
                    {
                        _fb.StrokeRoundedRect(ix - _fb.Sc(3), iy - _fb.Sc(3), lIconSz + _fb.Sc(6), lIconSz + _fb.Sc(6), _fb.Sc(11), _fb.Sc(2), th.Accent);
                    }

                    String lbl = ResolveAppDisplayName(item.AppId);
                    LiteUiPrimitives.DrawAuraPillLabel(_fb, cx, iy + lIconSz + _fb.Sc(4), lbl, lCellW - _fb.Sc(4), isDark: th.IsDark);
                    if (recordInteractiveRects)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, cX, cY, lCellW, lRowH, LiteAction.LaunchApp, 0, item.AppId);
                        _renderedAuraItems.Add((item, cX, cY, lCellW, lRowH));
                    }
                }
            }

            if (drawDock && showDock)
            {
                RenderAuraWaveDockOverlay(th, pageIdx, recordInteractiveRects, false, false);
            }

            return;
        }

        // Compute live drop target cell footprint while dragging any lifted Aura icon or widget
        Int32 hoverCol = -1;
        Int32 hoverRow = -1;
        Boolean hoverRemove = false;
        Boolean hoverDockLeft = false;
        Boolean hoverDockRight = false;
        if (dragged is not null && _auraDragMoved)
        {
            hoverRemove = _auraDragY < barH + _fb.Sc(58);
            hoverDockLeft = !dragged.IsWidget && showDock && _auraDragY >= dockY && _auraDragX < (w / 3);
            hoverDockRight = !dragged.IsWidget && showDock && _auraDragY >= dockY && _auraDragX >= ((w * 2) / 3);
            if (!hoverRemove && !hoverDockLeft && !hoverDockRight && cellW > 0 && rowH > 0)
            {
                Int32 colOffsetPx = ((dragged.ColSpan - 1) * cellW) / 2;
                hoverCol = Math.Clamp((_auraDragX - gridX - colOffsetPx) / cellW, 0, Math.Max(0, cols - dragged.ColSpan));
                hoverRow = Math.Clamp((_auraDragY - gridTop) / rowH, 0, Math.Max(0, rows - dragged.RowSpan));
            }
        }

        if (pageItems.Count == 0 && dragged is null)
        {
            Int32 cardH = _fb.Sc(78);
            Int32 cardY = gridTop + Math.Max(_fb.Sc(40), ((gridH - cardH) / 2) - _fb.Sc(12));
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, cardY, fw, cardH, _fb.Sc(8), alpha: 175, isDark: th.IsDark);
            String emptyTitle = LumuiLocale.T("Empty Home page");
            String emptySub = LumuiLocale.T("Long-press here to add widgets, or drag items across");
            Int32 etw = _fb.MeasureText(emptyTitle, _fb.Sc(13.5f), 1);
            Int32 esw = _fb.MeasureText(emptySub, _fb.Sc(11.5f), 0);
            _fb.DrawText((w - Math.Min(fw - _fb.Sc(20), etw)) / 2, cardY + _fb.Sc(32), emptyTitle, _fb.Sc(13.5f), 1, th.Ink, fw - _fb.Sc(20));
            _fb.DrawText((w - Math.Min(fw - _fb.Sc(20), esw)) / 2, cardY + _fb.Sc(54), emptySub, _fb.Sc(11.5f), 0, th.Ink2, fw - _fb.Sc(20));
        }
        else
        {
            // Subtle cell-grid alignment hints while dragging so sparse 4x5 placement feels effortless
            if (dragged is not null && _auraDragMoved)
            {
                UInt32 hintBorder = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 36) : FramebufferCanvas.Rgba(24, 34, 48, 48);
                for (Int32 r = 0; r < rows; r++)
                {
                    for (Int32 c = 0; c < cols; c++)
                    {
                        Int32 gx = gridX + (c * cellW) + _fb.Sc(4);
                        Int32 gy = gridTop + (r * rowH) + _fb.Sc(4);
                        _fb.StrokeRoundedRect(gx, gy, cellW - _fb.Sc(8), rowH - _fb.Sc(8), _fb.Sc(8), 1, hintBorder);
                    }
                }
            }

            // Live accent-tinted drop-target ghost matching exact item footprint (1x1, 2x1, or 4x1)
            if (dragged is not null && hoverCol >= 0 && hoverRow >= 0)
            {
                Int32 hx = gridX + (hoverCol * cellW) + _fb.Sc(3);
                Int32 hy = gridTop + (hoverRow * rowH) + _fb.Sc(3);
                Int32 hw = (dragged.ColSpan * cellW) - _fb.Sc(6);
                Int32 hh = (dragged.RowSpan * rowH) - _fb.Sc(6);
                _fb.FillRoundedRect(hx, hy, hw, hh, _fb.Sc(10), (th.Accent & 0x00FFFFFFU) | 0x4C000000U);
                _fb.StrokeRoundedRect(hx, hy, hw, hh, _fb.Sc(10), _fb.Sc(2), th.Accent);
            }

            for (Int32 i = 0; i < pageItems.Count; i++)
            {
                AuraHomeItem item = pageItems[i];
                Int32 cellX = gridX + (item.Col * cellW);
                Int32 cellY = gridTop + (item.Row * rowH);
                Int32 itemW = item.ColSpan * cellW;
                Int32 itemH = item.RowSpan * rowH;

                Boolean isLiftedSource = dragged is not null && item == dragged;
                if (isLiftedSource && _auraDragMoved)
                {
                    UInt32 liftFill = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 42) : FramebufferCanvas.Rgba(24, 34, 48, 32);
                    UInt32 liftBorder = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 118) : FramebufferCanvas.Rgba(24, 34, 48, 108);
                    _fb.FillRoundedRect(cellX + _fb.Sc(4), cellY + _fb.Sc(4), itemW - _fb.Sc(8), itemH - _fb.Sc(8), _fb.Sc(10), liftFill);
                    _fb.StrokeRoundedRect(cellX + _fb.Sc(4), cellY + _fb.Sc(4), itemW - _fb.Sc(8), itemH - _fb.Sc(8), _fb.Sc(10), 1, liftBorder);
                    continue;
                }

                if (item.IsWidget)
                {
                    Int32 wx = cellX + _fb.Sc(2);
                    Int32 ww = itemW - _fb.Sc(4);
                    Int32 wh = Math.Min(itemH - _fb.Sc(6), _fb.Sc(92));
                    Int32 wy = cellY + Math.Max(0, (itemH - wh) / 2);
                    RenderAuraLiveWidgetCard(th, item, wx, wy, ww, wh, pres.IsAuraLiveWidgets, recordInteractiveRects);
                    if (isLiftedSource)
                    {
                        _fb.StrokeRoundedRect(wx - _fb.Sc(2), wy - _fb.Sc(2), ww + _fb.Sc(4), wh + _fb.Sc(4), _fb.Sc(9), _fb.Sc(2), th.Accent);
                    }

                    if (recordInteractiveRects)
                    {
                        _renderedAuraItems.Add((item, wx, wy, ww, wh));
                    }
                }
                else
                {
                    Int32 cx = cellX + (cellW / 2);
                    Int32 totalIconBlockH = iconSz + _fb.Sc(24);
                    Int32 iy = cellY + Math.Max(_fb.Sc(2), (rowH - totalIconBlockH) / 2);
                    Int32 ix = cx - (iconSz / 2);

                    if (useAuraIcons)
                    {
                        LiteUiPrimitives.DrawAuraBespokeIcon(_fb, item.AppId, ix, iy, iconSz, glossy);
                    }
                    else
                    {
                        _fb.FillRect(ix, iy, iconSz, iconSz, LiteUiPrimitives.BrandColorForApp(item.AppId, th.Accent));
                        _fb.DrawGlyphCentered(cx, iy + (iconSz / 2), LiteUiPrimitives.IconForApp(item.AppId), (iconSz * 46) / 100, 3, FramebufferCanvas.Hex(0xFFFFFF));
                    }

                    if (isLiftedSource)
                    {
                        _fb.StrokeRoundedRect(ix - _fb.Sc(3), iy - _fb.Sc(3), iconSz + _fb.Sc(6), iconSz + _fb.Sc(6), _fb.Sc(11), _fb.Sc(2), th.Accent);
                    }

                    String lbl = ResolveAppDisplayName(item.AppId);
                    LiteUiPrimitives.DrawAuraPillLabel(_fb, cx, iy + iconSz + _fb.Sc(5), lbl, cellW - _fb.Sc(4), isDark: th.IsDark);
                    if (recordInteractiveRects)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, cellX, cellY, cellW, rowH, LiteAction.LaunchApp, 0, item.AppId);
                        _renderedAuraItems.Add((item, cellX, cellY, cellW, rowH));
                    }
                }
            }
        }

        // 3. Separate Translucent Curved-Valley Bottom Dock Overlay (\___/) floating above the wallpaper
        if (drawDock && showDock)
        {
            RenderAuraWaveDockOverlay(th, pageIdx, recordInteractiveRects, hoverDockLeft, hoverDockRight);
        }

        // 4. Floating Direct Drag-and-Drop Overlay (top Remove bar + lifted icon/widget tracking finger!)
        if (dragged is not null)
        {
            Int32 remH = _fb.Sc(46);
            Int32 remY = barH + _fb.Sc(6);
            Int32 remW = Math.Min(fw, _fb.Sc(210));
            Int32 remX = (w - remW) / 2;
            UInt32 remTop = hoverRemove
                ? FramebufferCanvas.Rgba(214, 52, 52, 232)
                : (th.IsDark ? FramebufferCanvas.Rgba(34, 40, 48, 224) : FramebufferCanvas.Rgba(250, 252, 255, 232));
            UInt32 remBot = hoverRemove
                ? FramebufferCanvas.Rgba(158, 28, 28, 240)
                : (th.IsDark ? FramebufferCanvas.Rgba(18, 22, 28, 234) : FramebufferCanvas.Rgba(226, 233, 243, 242));
            UInt32 remInk = hoverRemove ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink;
            UInt32 remBorder = hoverRemove ? FramebufferCanvas.Hex(0xFFFFFF) : (th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 92) : th.Hairline);
            _fb.FillGlossyRoundedRect(remX, remY, remW, remH, _fb.Sc(9), remTop, remBot, glossySheen: hoverRemove);
            _fb.StrokeRoundedRect(remX, remY, remW, remH, _fb.Sc(9), 1, remBorder);
            String remLbl = LumuiLocale.T("Remove from Home");
            Int32 rpx = _fb.Sc(12.5f);
            Int32 rtw = _fb.MeasureText(remLbl, rpx, 1);
            Int32 rStart = remX + Math.Max(_fb.Sc(10), (remW - (rtw + _fb.Sc(20))) / 2);
            _fb.DrawGlyphCentered(rStart + _fb.Sc(6), remY + (remH / 2), LumuiDesignTokens.Glyphs.Trash, _fb.Sc(13), 3, remInk);
            _fb.DrawText(rStart + _fb.Sc(20), remY + _fb.Sc(28), remLbl, rpx, 1, remInk, remW - _fb.Sc(30));

            if (_auraDragMoved && drawDraggedOverlay)
            {
                if (dragged.IsWidget)
                {
                    Int32 fwDrag = Math.Min(fw, (dragged.ColSpan * cellW) - _fb.Sc(4));
                    Int32 fhDrag = Math.Min(rowH - _fb.Sc(8), _fb.Sc(88));
                    Int32 fx = Math.Clamp(_auraDragX - (fwDrag / 2), _fb.Sc(4), w - fwDrag - _fb.Sc(4));
                    Int32 fy = Math.Clamp(_auraDragY - (fhDrag / 2), barH, h - navH - fhDrag);
                    _fb.FillRoundedRect(fx + _fb.Sc(3), fy + _fb.Sc(6), fwDrag, fhDrag, _fb.Sc(9), FramebufferCanvas.Rgba(0, 0, 0, 132));
                    RenderAuraLiveWidgetCard(th, dragged, fx, fy, fwDrag, fhDrag, pres.IsAuraLiveWidgets, recordHits: false);
                    _fb.StrokeRoundedRect(fx, fy, fwDrag, fhDrag, _fb.Sc(7), _fb.Sc(2), th.Accent);
                }
                else
                {
                    Int32 floatSz = (iconSz * 116) / 100;
                    Int32 fx = Math.Clamp(_auraDragX - (floatSz / 2), _fb.Sc(4), w - floatSz - _fb.Sc(4));
                    Int32 fy = Math.Clamp(_auraDragY - (floatSz / 2) - _fb.Sc(14), barH, h - navH - floatSz);
                    _fb.FillRoundedRect(fx + _fb.Sc(3), fy + _fb.Sc(6), floatSz, floatSz, _fb.Sc(12), FramebufferCanvas.Rgba(0, 0, 0, 128));
                    if (useAuraIcons)
                    {
                        LiteUiPrimitives.DrawAuraBespokeIcon(_fb, dragged.AppId, fx, fy, floatSz, glossy);
                    }
                    else
                    {
                        _fb.FillRect(fx, fy, floatSz, floatSz, LiteUiPrimitives.BrandColorForApp(dragged.AppId, th.Accent));
                        _fb.DrawGlyphCentered(fx + (floatSz / 2), fy + (floatSz / 2), LiteUiPrimitives.IconForApp(dragged.AppId), (floatSz * 46) / 100, 3, FramebufferCanvas.Hex(0xFFFFFF));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Unified LUMUI Live Widget renderer for Aura Home (4x1 full-width or 2x1 half-width).
    /// Reads 100% from LumuiLiveDataHub — the EXACT same live data source powering Mosaic Live Tiles!
    /// </summary>
    private void RenderAuraLiveWidgetCard(LiteTheme th, AuraHomeItem item, Int32 x, Int32 y, Int32 w, Int32 h, Boolean useAuraSmokedStyle, Boolean recordHits)
    {
        String appId = item.AppId;
        LumuiLiveCardData? card = LumuiLiveDataHub.Get(appId);
        UInt32 brand = LiteUiPrimitives.BrandColorForApp(appId, th.Accent);
        Boolean isWide = w >= _fb.Sc(220) && (item.ColSpan >= 4 || _fb.IsLandscape);
        Boolean compact = h < _fb.Sc(78);
        Int32 y1 = y + Math.Clamp((h * 30) / 100, _fb.Sc(16), _fb.Sc(27));
        Int32 y2 = y + Math.Clamp((h * 58) / 100, _fb.Sc(32), _fb.Sc(49));
        Int32 y3 = y + Math.Clamp((h * 84) / 100, _fb.Sc(46), _fb.Sc(68));

        if (useAuraSmokedStyle)
        {
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, x, y, w, h, _fb.Sc(7), alpha: 188, isDark: th.IsDark);
        }
        else
        {
            _fb.FillRect(x, y, w, h, brand);
            _fb.StrokeRect(x, y, w, h, 1, FramebufferCanvas.Rgba(255, 255, 255, 52));
        }

        UInt32 cardInk = useAuraSmokedStyle ? th.Ink : FramebufferCanvas.Hex(0xFFFFFF);
        UInt32 cardInk2 = useAuraSmokedStyle ? th.Ink2 : FramebufferCanvas.Hex(0xDCE4EE);
        UInt32 cardInkSub = useAuraSmokedStyle ? th.Ink2 : FramebufferCanvas.Hex(0xB8C6D6);
        UInt32 cardDiv = (useAuraSmokedStyle && !th.IsDark) ? th.Hairline : FramebufferCanvas.Rgba(255, 255, 255, 42);

        // Specialized rich wide Media widget (still 100% driven by LumuiLiveDataHub["video"])
        if (isWide && String.Equals(appId, "video", StringComparison.OrdinalIgnoreCase))
        {
            Int32 thH = Math.Max(_fb.Sc(32), Math.Min(h - _fb.Sc(16), _fb.Sc(52)));
            Int32 thW = Math.Min(_fb.Sc(68), (thH * 13) / 10);
            Int32 thX = x + _fb.Sc(10);
            Int32 thY = y + ((h - thH) / 2);
            _fb.FillVGradAlpha(thX, thY, thW, thH, FramebufferCanvas.Hex(0x883A76), FramebufferCanvas.Hex(0x283C58));
            _fb.StrokeRect(thX, thY, thW, thH, 1, FramebufferCanvas.Rgba(255, 255, 255, 110));
            _fb.DrawGlyphCentered(thX + (thW / 2), thY + (thH / 2), LumuiDesignTokens.Glyphs.Play, _fb.Sc(14), 4, FramebufferCanvas.Hex(0xFFFFFF));

            Int32 actW = compact ? _fb.Sc(36) : _fb.Sc(42);
            Int32 act2X = x + w - actW;
            Int32 act1X = act2X - actW;
            _fb.FillRect(act1X, y + _fb.Sc(10), 1, h - _fb.Sc(20), cardDiv);
            _fb.FillRect(act2X, y + _fb.Sc(10), 1, h - _fb.Sc(20), cardDiv);
            _fb.DrawGlyphCentered(act1X + (actW / 2), y + (h / 2), LumuiDesignTokens.Glyphs.Camera, _fb.Sc(14), 4, cardInk2);
            _fb.DrawGlyphCentered(act2X + (actW / 2), y + (h / 2), LumuiDesignTokens.Glyphs.Search, _fb.Sc(14), 3, cardInk);

            Int32 txtX = thX + thW + _fb.Sc(10);
            Int32 txtW = Math.Max(_fb.Sc(48), act1X - txtX - _fb.Sc(8));
            String mTitle = !String.IsNullOrWhiteSpace(card?.PrimaryMetric) ? card.PrimaryMetric : LumuiLocale.T("Media Library");
            String mSub = !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumuiLocale.T("Watch videos and play music");
            String mMeta = !String.IsNullOrWhiteSpace(card?.TertiaryLine) ? card.TertiaryLine : LumuiLocale.T("Tap to open");
            _fb.DrawText(txtX, y1, mTitle, _fb.Sc(compact ? 12.5f : 13.5f), 1, cardInk, txtW);
            _fb.DrawText(txtX, y2, mSub, _fb.Sc(compact ? 10.5f : 11f), 0, cardInk2, txtW);
            if (h >= _fb.Sc(64))
            {
                _fb.DrawText(txtX, y3, mMeta, _fb.Sc(10f), 1, cardInk, txtW);
            }

            if (recordHits)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, x, y, act1X - x, h, LiteAction.LaunchApp, 0, "video");
                LiteUiPrimitives.AddHit(_fb, _hits, act1X, y, actW, h, LiteAction.LaunchApp, 0, "camera");
                LiteUiPrimitives.AddHit(_fb, _hits, act2X, y, actW, h, LiteAction.GotoPlane, (Int32)ShellPlane.Search);
            }

            return;
        }

        // Specialized rich wide Weather widget (100% driven by LumuiLiveDataHub["weather"])
        if (isWide && String.Equals(appId, "weather", StringComparison.OrdinalIgnoreCase))
        {
            Int32 sunSz = Math.Max(_fb.Sc(38), Math.Min(_fb.Sc(62), h - _fb.Sc(14)));
            LiteUiPrimitives.DrawAuraWeatherSunCloud(_fb, x + (sunSz / 2) + _fb.Sc(12), y + (h / 2), sunSz);
            String tempStr = !String.IsNullOrWhiteSpace(card?.PrimaryMetric) ? card.PrimaryMetric : "--°";
            Int32 tempPx = _fb.Sc(compact ? 30 : 42);
            Int32 tempX = x + sunSz + _fb.Sc(20);
            _fb.DrawText(tempX, y + (h / 2) + (tempPx / 3), tempStr, tempPx, 0, cardInk, _fb.Sc(96));

            Int32 infoX = tempX + _fb.MeasureText(tempStr, tempPx, 0) + _fb.Sc(10);
            Int32 infoW = Math.Max(_fb.Sc(60), (x + w) - infoX - _fb.Sc(10));
            DateTime localNow = LumosClockSettings.GetLocalNow();
            String wxCity = !String.IsNullOrWhiteSpace(card?.BadgeText) ? card.BadgeText : LumuiLocale.T("Weather");
            String wxCond = !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumosClockSettings.FormatTime(localNow);
            String wxDate = !String.IsNullOrWhiteSpace(card?.TertiaryLine) ? card.TertiaryLine : LumosClockSettings.FormatDate(localNow);
            _fb.DrawText(infoX, y1, wxCity, _fb.Sc(compact ? 12.5f : 14f), 1, cardInk, infoW);
            _fb.DrawText(infoX, y2, wxCond, _fb.Sc(compact ? 11f : 12f), 0, cardInk2, infoW);
            if (h >= _fb.Sc(64))
            {
                _fb.DrawText(infoX, y3, wxDate, _fb.Sc(10f), 0, cardInkSub, infoW);
            }

            if (recordHits)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, x, y, w, h, LiteAction.LaunchApp, 0, "weather");
            }

            return;
        }

        // Universal Unified LUMUI Live Widget card — supports EVERY OS app in LumuiLiveDataHub (4x1 & 2x1)!
        Int32 badgeSz = Math.Max(_fb.Sc(28), Math.Min(h - _fb.Sc(18), isWide ? _fb.Sc(46) : _fb.Sc(38)));
        Int32 badgeX = x + _fb.Sc(10);
        Int32 badgeY = y + ((h - badgeSz) / 2);
        if (useAuraSmokedStyle)
        {
            _fb.FillRoundedRect(badgeX, badgeY, badgeSz, badgeSz, _fb.Sc(9), brand);
            _fb.StrokeRoundedRect(badgeX, badgeY, badgeSz, badgeSz, _fb.Sc(9), 1, FramebufferCanvas.Rgba(255, 255, 255, 96));
        }

        _fb.DrawGlyphCentered(badgeX + (badgeSz / 2), badgeY + (badgeSz / 2), LiteUiPrimitives.IconForApp(appId), (badgeSz * 50) / 100, 3, FramebufferCanvas.Hex(0xFFFFFF));

        Int32 contentX = badgeX + badgeSz + _fb.Sc(10);
        Int32 contentW = Math.Max(_fb.Sc(44), (x + w) - contentX - _fb.Sc(10));
        String title = ResolveAppDisplayName(appId);
        String primary = !String.IsNullOrWhiteSpace(card?.PrimaryMetric) ? card.PrimaryMetric : title;
        String secondary = !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumuiLocale.T("Tap to open");
        String tertiary = !String.IsNullOrWhiteSpace(card?.TertiaryLine) ? card.TertiaryLine : (card?.BadgeText ?? String.Empty);

        if (isWide)
        {
            String headerTag = !String.IsNullOrWhiteSpace(card?.BadgeText) ? $"{title} · {card.BadgeText}" : title;
            _fb.DrawText(contentX, y1, headerTag, _fb.Sc(compact ? 10f : 11f), 1, cardInkSub, contentW);
            _fb.DrawText(contentX, y2, primary, _fb.Sc(compact ? 14.5f : 17f), 1, cardInk, contentW);
            if (h >= _fb.Sc(64))
            {
                String detailLine = !String.IsNullOrWhiteSpace(tertiary) && !String.Equals(tertiary, card?.BadgeText, StringComparison.OrdinalIgnoreCase)
                    ? $"{secondary} · {tertiary}"
                    : secondary;
                _fb.DrawText(contentX, y3, detailLine, _fb.Sc(10.5f), 0, cardInk2, contentW);
            }
        }
        else
        {
            _fb.DrawText(contentX, y1, title, _fb.Sc(10f), 1, cardInkSub, contentW);
            _fb.DrawText(contentX, y2, primary, _fb.Sc(compact ? 13.5f : 15f), 1, cardInk, contentW);
            if (h >= _fb.Sc(64))
            {
                _fb.DrawText(contentX, y3, secondary, _fb.Sc(10f), 0, cardInk2, contentW);
            }
        }

        if (recordHits)
        {
            LiteUiPrimitives.AddHit(_fb, _hits, x, y, w, h, LiteAction.LaunchApp, 0, appId);
        }
    }

    private void RenderAuraWaveDockOverlay(LiteTheme th, Int32 pageIdx, Boolean recordInteractiveRects, Boolean hoverDockLeft, Boolean hoverDockRight)
    {
        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        if (!pres.HasAuraBottomDock) return;

        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 dockH = _fb.IsLandscape ? _fb.Sc(54) : _fb.Sc(64);
        Int32 dockY = h - NavBarHeight - dockH;
        Int32 pageCount = AuraLayout.PageCount;

        LiteUiPrimitives.DrawAuraWaveDock(_fb, 0, dockY, w, dockH, pageIdx, pageCount, valleyHalfWidth: _fb.IsLandscape ? 0.18f : 0.34f, isDark: th.IsDark);

        String leftApp = pres.AuraDockLeftAppId;
        String rightApp = pres.AuraDockRightAppId;
        Int32 leftCx = w / 6;
        Int32 midCx = w / 2;
        Int32 rightCx = w - (w / 6);
        Int32 sideCy = dockY + (dockH / 2) + _fb.Sc(2);
        Int32 midCy = dockY + (dockH / 2) - _fb.Sc(2);
        Int32 leftGlyph = LiteUiPrimitives.IconForApp(leftApp);
        Int32 rightGlyph = LiteUiPrimitives.IconForApp(rightApp);
        UInt32 dockHoverFill = (th.Accent & 0x00FFFFFFU) | 0x5C000000U;
        UInt32 dockFg = th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x18202C);

        if (hoverDockLeft)
        {
            _fb.FillRoundedRect(_fb.Sc(10), dockY + _fb.Sc(8), (w / 3) - _fb.Sc(20), dockH - _fb.Sc(16), _fb.Sc(10), dockHoverFill);
            _fb.StrokeRoundedRect(_fb.Sc(10), dockY + _fb.Sc(8), (w / 3) - _fb.Sc(20), dockH - _fb.Sc(16), _fb.Sc(10), _fb.Sc(2), th.Accent);
        }

        if (hoverDockRight)
        {
            Int32 rx = ((w * 2) / 3) + _fb.Sc(10);
            _fb.FillRoundedRect(rx, dockY + _fb.Sc(8), (w / 3) - _fb.Sc(20), dockH - _fb.Sc(16), _fb.Sc(10), dockHoverFill);
            _fb.StrokeRoundedRect(rx, dockY + _fb.Sc(8), (w / 3) - _fb.Sc(20), dockH - _fb.Sc(16), _fb.Sc(10), _fb.Sc(2), th.Accent);
        }

        if (th.IsDark) _fb.DrawGlyphCentered(leftCx, sideCy + 1, leftGlyph, _fb.Sc(24), 4, FramebufferCanvas.Rgba(0, 0, 0, 120));
        _fb.DrawGlyphCentered(leftCx, sideCy, leftGlyph, _fb.Sc(24), 4, dockFg);
        LiteUiPrimitives.AddHit(_fb, _hits, 0, dockY, w / 3, dockH, LiteAction.LaunchApp, 0, leftApp);
        if (recordInteractiveRects)
        {
            _auraDockLeftRect = (0, dockY, w / 3, dockH);
        }

        LiteUiPrimitives.DrawAuraGridLauncherGlyph(_fb, midCx, midCy, _fb.Sc(28), dockFg);
        LiteUiPrimitives.AddHit(_fb, _hits, w / 3, dockY, w / 3, dockH, LiteAction.GotoPlane, (Int32)ShellPlane.AllApps);

        if (th.IsDark) _fb.DrawGlyphCentered(rightCx, sideCy + 1, rightGlyph, _fb.Sc(24), 4, FramebufferCanvas.Rgba(0, 0, 0, 120));
        _fb.DrawGlyphCentered(rightCx, sideCy, rightGlyph, _fb.Sc(24), 4, dockFg);
        LiteUiPrimitives.AddHit(_fb, _hits, (w * 2) / 3, dockY, w - ((w * 2) / 3), dockH, LiteAction.LaunchApp, 0, rightApp);
        if (recordInteractiveRects)
        {
            _auraDockRightRect = ((w * 2) / 3, dockY, w - ((w * 2) / 3), dockH);
        }

        if (pageCount > 1)
        {
            if (pageIdx > 0)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, 0, dockY - _fb.Sc(24), _fb.Sc(72), _fb.Sc(24), LiteAction.AuraSelectPage, pageIdx - 1);
            }

            if (pageIdx + 1 < pageCount)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, w - _fb.Sc(72), dockY - _fb.Sc(24), _fb.Sc(72), _fb.Sc(24), LiteAction.AuraSelectPage, pageIdx + 1);
            }
        }
    }

    private void DrawStartScrollIndicator(LiteTheme th, Int32 barH, Int32 availH, Int32 maxScroll)
    {
        if (maxScroll <= 0 || _fb.IsLandscape) return;
        Int32 trackTop = barH + _fb.Sc(56);
        Int32 trackBot = availH - _fb.Sc(14);
        Int32 trackH = Math.Max(_fb.Sc(40), trackBot - trackTop);
        Int32 viewH = Math.Max(1, availH - barH);
        Int32 thumbH = Math.Clamp((Int32)(((Int64)viewH * trackH) / (viewH + maxScroll)), _fb.Sc(24), trackH);
        Int32 travel = Math.Max(1, trackH - thumbH);
        Int32 thumbY = trackTop + (Int32)(((Int64)Math.Clamp(_startScrollPx, 0, maxScroll) * travel) / maxScroll);
        Int32 thumbW = Math.Max(2, _fb.Sc(2.5f));
        Int32 thumbX = _fb.Width - _fb.Sc(5);
        _fb.FillRect(thumbX, thumbY, thumbW, thumbH, th.Ink2);
    }

    private void DrawStartStaticRightOverlay(
        LiteTheme th,
        Boolean editMode,
        StartTileEntry? selectedTile,
        StartTileRect selectedRect,
        Boolean selectedVisible)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 availH = _fb.Height - navH;
        Boolean hasGutter = StartLayout.ReserveRightGutter;
        Int32 headCy = _toastAppId is not null ? (barH + _fb.Sc(46)) : (barH + _fb.Sc(28));
        Int32 gutterW = LumosStartLayoutStore.ComputeRightGutterWidth(_fb);
        Int32 btnR = LumuiChrome.TopActionRadius(_fb);
        Int32 arrowCx = _fb.Width - pad - btnR;

        if (!editMode)
        {
            if (hasGutter)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, _fb.Width - gutterW, barH, gutterW, Math.Max(1, availH - barH), LiteAction.GotoPlane, (Int32)ShellPlane.AllApps);
                LiteUiPrimitives.DrawCircleAction(_fb, _hits, arrowCx, headCy, btnR, th.Ink2, th.Ink, LumuiDesignTokens.Glyphs.ArrowRight, _fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp), LiteAction.GotoPlane, (Int32)ShellPlane.AllApps);
            }
            else
            {
                DrawFloatingTileOverlayButton(arrowCx, headCy, btnR, LumuiDesignTokens.Glyphs.ArrowRight, LiteAction.GotoPlane, (Int32)ShellPlane.AllApps, th);
            }
        }
        else if (selectedTile is not null)
        {
            Boolean tileReachesTopRight = !hasGutter &&
                                          selectedVisible &&
                                          selectedRect.Y <= barH + _fb.Sc(72) &&
                                          selectedRect.X + selectedRect.W >= _fb.Width - _fb.Sc(96);
            if (!tileReachesTopRight)
            {
                if (hasGutter)
                {
                    LiteUiPrimitives.DrawCircleAction(_fb, _hits, arrowCx, headCy, btnR, th.Accent, th.Accent, LumuiDesignTokens.Glyphs.Check, _fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp), LiteAction.StartEditDone, 0);
                }
                else
                {
                    DrawFloatingTileOverlayButton(arrowCx, headCy, btnR, LumuiDesignTokens.Glyphs.Check, LiteAction.StartEditDone, 0, th);
                }
            }
        }

        if (!editMode)
        {
            DrawStartScrollIndicator(th, barH, availH, ComputeStartMaxScroll());
        }
    }

    private void RenderTodayPage(LiteTheme th, Boolean includeStaticOverlay = true, Boolean captureHitRects = false)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);
        Int32 availH = _fb.Height - navH;
        Boolean editMode = _editingStartAppId is not null;
        IReadOnlyList<StartTileEntry> tiles = StartLayout.Tiles;

        Boolean recordTiles = (_fb.TransformX == 0 && _fb.TransformY == 0) || captureHitRects;
        if (recordTiles)
        {
            _renderedStartTiles.Clear();
        }

        _fb.FillRect(0, 0, _fb.Width, availH, th.Bg);

        // In Edit Mode, show subtle slot outlines for currently visible empty grid cells
        if (editMode)
        {
            Int32 pitch = StartLayout.ComputeRowPitch(_fb, barH, navH);
            Int32 visStartRow = Math.Max(0, (_startScrollPx / pitch) - 1);
            Int32 visRows = Math.Max(8, ((availH - barH) / pitch) + 3);
            Int32 maxSlotRow = Math.Min(LumosStartLayoutStore.MaxTotalRows, Math.Max(StartLayout.TotalRows + 2, visStartRow + visRows));
            UInt32 slotBorder = th.Hairline;
            _fb.SetClip(_fb.TransformX, _fb.TransformY + barH, _fb.TransformX + _fb.Width, _fb.TransformY + availH);
            for (Int32 r = visStartRow; r < maxSlotRow; r++)
            {
                for (Int32 c = 0; c < LumosStartLayoutStore.GridCols; c++)
                {
                    if (!StartLayout.IsCellOccupied(c, r, _draggingStartTile ? _editingStartAppId : null))
                    {
                        StartTileRect cr = StartLayout.ComputeTileRect(_fb, barH, navH, c, r, StartTileSize.Small, _startScrollPx);
                        if (cr.Y + cr.H <= barH || cr.Y >= availH || cr.X + cr.W <= 0 || cr.X >= _fb.Width) continue;
                        _fb.StrokeRect(cr.X, cr.Y, cr.W, cr.H, _fb.Sc(1.0f), slotBorder);
                    }
                }
            }

            _fb.ResetClip();
        }

        StartTileEntry? selectedTile = null;
        StartTileRect selectedRect = default;
        Boolean selectedVisible = false;

        // Render all visible tiles on the continuous scrolling Start grid
        for (Int32 i = 0; i < tiles.Count; i++)
        {
            StartTileEntry tile = tiles[i];
            StartTileRect rect = StartLayout.ComputeTileRect(_fb, barH, navH, tile.Col, tile.Row, tile.Size, _startScrollPx);
            Boolean visible = rect.Y + rect.H > barH && rect.Y < availH && rect.X + rect.W > 0 && rect.X < _fb.Width;
            Boolean isSelected = editMode && tile.AppId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase);
            if (isSelected)
            {
                selectedTile = tile;
                selectedRect = rect;
                selectedVisible = visible;
            }

            if (!visible) continue;

            if (recordTiles)
            {
                Int32 vx0 = Math.Max(0, rect.X);
                Int32 vy0 = Math.Max(barH, rect.Y);
                Int32 vx1 = Math.Min(_fb.Width, rect.X + rect.W);
                Int32 vy1 = Math.Min(availH, rect.Y + rect.H);
                if (vx1 > vx0 && vy1 > vy0)
                {
                    _renderedStartTiles.Add((tile.AppId, new StartTileRect(vx0, vy0, vx1 - vx0, vy1 - vy0)));
                }
            }

            Boolean isPressed = !editMode && String.Equals(_pressedStartAppId, tile.AppId, StringComparison.OrdinalIgnoreCase);
            RenderStartTile(tile, rect, th, barH, pad, fw, editMode, isSelected, isPressed);

            if (editMode && !isSelected)
            {
                Int32 dx0 = Math.Max(0, rect.X);
                Int32 dy0 = Math.Max(barH, rect.Y);
                Int32 dx1 = Math.Min(_fb.Width, rect.X + rect.W);
                Int32 dy1 = Math.Min(availH, rect.Y + rect.H);
                if (dx1 > dx0 && dy1 > dy0)
                {
                    _fb.FillRect(dx0, dy0, dx1 - dx0, dy1 - dy0, FramebufferCanvas.Rgba(10, 12, 18, 92));
                }
            }
        }

        // Top-right All Apps arrow (->) remains 100% static while Start tiles scroll underneath/beside it!
        if (includeStaticOverlay)
        {
            DrawStartStaticRightOverlay(th, editMode, selectedTile, selectedRect, selectedVisible);
        }

        // Edit Mode controls on selected tile (corner Unpin ×, Settings ⚙, Resize ⤢)
        if (editMode && selectedTile is not null && selectedVisible)
        {
            LiteUiPrimitives.AddHit(_fb, _hits, 0, barH, _fb.Width, availH - barH, LiteAction.StartEditDone);

            _fb.SetClip(_fb.TransformX, _fb.TransformY + barH, _fb.TransformX + _fb.Width, _fb.TransformY + availH);
            _fb.StrokeRect(selectedRect.X + _fb.Sc(1), selectedRect.Y + _fb.Sc(1), selectedRect.W - _fb.Sc(2), selectedRect.H - _fb.Sc(2), _fb.Sc(1.2f), FramebufferCanvas.Rgba(16, 20, 30, 145));
            _fb.StrokeRect(selectedRect.X + _fb.Sc(2), selectedRect.Y + _fb.Sc(2), selectedRect.W - _fb.Sc(4), selectedRect.H - _fb.Sc(4), _fb.Sc(2.5f), FramebufferCanvas.Hex(0xFFFFFF));
            _fb.ResetClip();

            Boolean isSmall = selectedTile.Size == StartTileSize.Small;
            Boolean canResize = StartLayout.PeekNextResize(selectedTile.AppId, out _, out Boolean willGrow, out _, out _);
            Int32 badgeR = isSmall ? _fb.Sc(12.5f) : _fb.Sc(16);
            Int32 insetB = isSmall ? _fb.Sc(4) : _fb.Sc(8);
            Int32 leftX = Math.Max(badgeR + _fb.Sc(6), selectedRect.X + badgeR + insetB);
            Int32 rightX = Math.Min(_fb.Width - badgeR - _fb.Sc(6), selectedRect.X + selectedRect.W - badgeR - insetB);
            Int32 topY = Math.Clamp(selectedRect.Y + badgeR + insetB, barH + badgeR + _fb.Sc(6), availH - badgeR - _fb.Sc(6));
            Int32 botY = Math.Clamp(selectedRect.Y + selectedRect.H - badgeR - insetB, barH + badgeR + _fb.Sc(6), availH - badgeR - _fb.Sc(6));

            DrawStartEditBadge(rightX, topY, badgeR, FramebufferCanvas.Hex(0x14171F), LumuiDesignTokens.Glyphs.Close, LiteAction.StartTileUnpin, selectedTile.AppId);
            Int32 settingsY = selectedTile.Size == StartTileSize.Hero ? botY : topY;
            DrawStartEditBadge(leftX, settingsY, badgeR, FramebufferCanvas.Hex(0x14171F), LumuiDesignTokens.Glyphs.Gear, LiteAction.StartTileSettings, selectedTile.AppId);
            DrawStartResizeBadge(rightX, botY, badgeR, FramebufferCanvas.Hex(0x14171F), pointOutward: canResize && willGrow, enabled: canResize, selectedTile.AppId);
        }
    }

    private void DrawFloatingTileOverlayButton(Int32 cx, Int32 cy, Int32 r, Int32 glyph, LiteAction action, Int32 param, LiteTheme th)
    {
        UInt32 bg = th.IsDark ? FramebufferCanvas.Rgba(16, 19, 27, 175) : FramebufferCanvas.Rgba(244, 242, 236, 200);
        UInt32 ring = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 190) : FramebufferCanvas.Rgba(20, 23, 31, 165);
        UInt32 fg = th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x14171F);
        _fb.FillCircle(cx, cy, r, bg);
        LiteUiPrimitives.DrawCircleAction(_fb, _hits, cx, cy, r, ring, fg, glyph, _fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp), action, param);
    }

    private void ComputeFloatingTileRect(out Int32 fx, out Int32 fy)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 availH = _fb.Height - NavBarHeight;
        Int32 padEdge = _fb.Sc(4);
        fx = Math.Clamp(_dragStartX - _dragGrabOffX, padEdge, Math.Max(padEdge, _fb.Width - _dragFloatW - padEdge));
        fy = Math.Clamp(_dragStartY - _dragGrabOffY, barH + padEdge, Math.Max(barH + padEdge, availH - _dragFloatH - padEdge));
    }

    private void BeginTileDrag(String appId, Int32 grabX, Int32 grabY, Int32 curX, Int32 curY)
    {
        StartTileEntry? moving = StartLayout.Find(appId);
        if (moving is null) return;

        ClearTileDragSession(disposeSprites: true);
        _scrollFlingActive = false;
        _scrollVelX = 0.0f;
        _scrollVelY = 0.0f;

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);
        Int32 availH = _fb.Height - navH;
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);

        _dragBaseline = StartLayout.SnapshotTiles();
        _dragPreviewTiles = [.. _dragBaseline];

        StartTileRect screenRect = StartLayout.ComputeTileRect(_fb, barH, navH, moving.Col, moving.Row, moving.Size, _startScrollPx);
        _dragFloatW = Math.Min(screenRect.W, _fb.Width - _fb.Sc(8));
        _dragFloatH = Math.Min(screenRect.H, Math.Max(_fb.Sc(140), availH - barH - _fb.Sc(12)));
        _dragGrabOffX = Math.Clamp(grabX - screenRect.X, 0, _dragFloatW);
        _dragGrabOffY = Math.Clamp(grabY - screenRect.Y, 0, _dragFloatH);
        _dragStartX = curX;
        _dragStartY = curY;

        // Capture each tile's sprite ONCE and initialize document-space animation state
        _fb.ResetTransformAndClip();
        _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
        Int64 nowMs = Environment.TickCount64;
        for (Int32 i = 0; i < _dragBaseline.Count; i++)
        {
            StartTileEntry t = _dragBaseline[i];
            StartTileRect docRect = StartLayout.ComputeTileRect(_fb, barH, navH, t.Col, t.Row, t.Size, scrollPx: 0);
            _tileDragAnims[t.AppId] = new TileAnimState
            {
                FromX = docRect.X,
                FromY = docRect.Y,
                ToX = docRect.X,
                ToY = docRect.Y,
                CurX = docRect.X,
                CurY = docRect.Y,
                StartMs = nowMs,
                DurationMs = 0
            };

            Boolean isDragged = t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase);
            Int32 sw = Math.Min(docRect.W, _fb.Width);
            Int32 sh = Math.Min(docRect.H, Math.Max(16, availH - barH));
            _fb.FillRect(0, barH, sw, sh, th.Bg);
            RenderStartTile(t, new StartTileRect(0, barH, sw, sh), th, barH, pad, fw, editMode: true, isSelected: isDragged, isPressed: false);
            if (!isDragged)
            {
                _fb.FillRect(0, barH, sw, sh, FramebufferCanvas.Rgba(10, 12, 18, 76));
            }

            ILumosRenderLayer? layer = null;
            _fb.CaptureSubRectLayer(0, barH, sw, sh, ref layer);
            _tileDragSprites[t.AppId] = new TileDragSprite { Layer = layer, Width = sw, Height = sh };
        }

        // Capture static chrome canvas (background + status bar + soft nav bar) ONCE into _animLayerBg
        _hits.Clear();
        _fb.ResetTransformAndClip();
        _fb.FillRect(0, 0, _fb.Width, availH, th.Bg);
        DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
        LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, navH, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        _hits.Clear();

        _animCacheKind = AnimCacheKind.TileDrag;
        _animCacheW = _fb.Width;
        _animCacheH = _fb.Height;
        _draggingStartTile = true;
        _pressedStartAppId = null;
        _editModeSwitchedTileOnDown = false;
        _gesture = GestureMode.StartTileDrag;
        _liveDragLastCol = moving.Col;
        _liveDragLastRow = moving.Row;

        UpdateTileDragPreview(nowMs, force: true);
    }

    private void UpdateTileDragPreview(Int64 nowMs, Boolean force = false)
    {
        if (!_draggingStartTile || _editingStartAppId is null || _dragBaseline is null)
        {
            return;
        }

        StartTileEntry? origMoving = _dragBaseline.Find(t => t.AppId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase));
        if (origMoving is null) return;

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        ComputeFloatingTileRect(out Int32 fx, out Int32 fy);
        Int32 centerX = fx + (_dragFloatW / 2);
        Int32 centerY = fy + (_dragFloatH / 2);

        Int32 bottomOfOthers = 0;
        for (Int32 i = 0; i < _dragBaseline.Count; i++)
        {
            StartTileEntry bt = _dragBaseline[i];
            if (bt.AppId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase)) continue;
            Int32 bot = bt.Row + bt.SpanRows;
            if (bot > bottomOfOthers) bottomOfOthers = bot;
        }

        Int32 maxDropRow = Math.Max(origMoving.Row, bottomOfOthers);
        (Int32 dropC, Int32 dropR) = StartLayout.PixelToDropOrigin(
            _fb, barH, navH, centerX, centerY, origMoving.Size, _startScrollPx, maxRow: maxDropRow);

        if (!force && dropC == _liveDragLastCol && dropR == _liveDragLastRow)
        {
            return;
        }

        _liveDragLastCol = dropC;
        _liveDragLastRow = dropR;

        List<StartTileEntry> preview = LumosStartLayoutStore.PreviewDragFromBaseline(_dragBaseline, _editingStartAppId, dropC, dropR);
        _dragPreviewTiles = preview;

        // Smoothly glide every displaced or returning tile from its CURRENT interpolated position!
        const Int32 glideMs = 175;
        for (Int32 i = 0; i < preview.Count; i++)
        {
            StartTileEntry t = preview[i];
            StartTileRect targetRect = StartLayout.ComputeTileRect(_fb, barH, navH, t.Col, t.Row, t.Size, scrollPx: 0);
            if (_tileDragAnims.TryGetValue(t.AppId, out TileAnimState? anim))
            {
                if (MathF.Abs(anim.ToX - targetRect.X) > 0.5f || MathF.Abs(anim.ToY - targetRect.Y) > 0.5f)
                {
                    if (_reducedMotion)
                    {
                        anim.FromX = anim.ToX = anim.CurX = targetRect.X;
                        anim.FromY = anim.ToY = anim.CurY = targetRect.Y;
                        anim.DurationMs = 0;
                    }
                    else
                    {
                        anim.FromX = anim.CurX;
                        anim.FromY = anim.CurY;
                        anim.ToX = targetRect.X;
                        anim.ToY = targetRect.Y;
                        anim.StartMs = nowMs;
                        anim.DurationMs = glideMs;
                        _tileDragAnimating = true;
                    }
                }
            }
        }
    }

    private void StepStartTileDragLoop(Int64 nowMs)
    {
        if (!_draggingStartTile || _editingStartAppId is null || _plane != ShellPlane.Today)
        {
            _tileDragAutoScrollDir = 0;
            _tileDragAnimating = false;
            return;
        }

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 availH = _fb.Height - NavBarHeight;
        Int32 maxDragScroll = ComputeStartMaxScroll(allowDragTail: true);

        // 1. Proportional edge auto-scroll (top/bottom in portrait; left/right in landscape)
        Int32 edgeZone = _fb.Sc(64);
        Single autoSpeedPxPerSec = 0.0f;
        Int32 desiredDir = 0;

        if (!_fb.IsLandscape)
        {
            if (_dragStartY < barH + edgeZone && _startScrollPx > 0)
            {
                desiredDir = -1;
                Single intensity = Math.Clamp((barH + edgeZone - _dragStartY) / (Single)Math.Max(1, edgeZone), 0.18f, 1.0f);
                autoSpeedPxPerSec = -(_fb.Sc(520) * intensity);
            }
            else if (_dragStartY > availH - edgeZone && _startScrollPx < maxDragScroll)
            {
                desiredDir = +1;
                Single intensity = Math.Clamp((_dragStartY - (availH - edgeZone)) / (Single)Math.Max(1, edgeZone), 0.18f, 1.0f);
                autoSpeedPxPerSec = _fb.Sc(520) * intensity;
            }
        }
        else
        {
            if (_dragStartX < edgeZone && _startScrollPx > 0)
            {
                desiredDir = -1;
                Single intensity = Math.Clamp((edgeZone - _dragStartX) / (Single)Math.Max(1, edgeZone), 0.18f, 1.0f);
                autoSpeedPxPerSec = -(_fb.Sc(520) * intensity);
            }
            else if (_dragStartX > _fb.Width - edgeZone && _startScrollPx < maxDragScroll)
            {
                desiredDir = +1;
                Single intensity = Math.Clamp((_dragStartX - (_fb.Width - edgeZone)) / (Single)Math.Max(1, edgeZone), 0.18f, 1.0f);
                autoSpeedPxPerSec = _fb.Sc(520) * intensity;
            }
        }

        if (desiredDir != 0)
        {
            if (_tileDragAutoScrollDir != desiredDir || _tileDragAutoScrollTickMs == 0)
            {
                _tileDragAutoScrollDir = desiredDir;
                _tileDragAutoScrollTickMs = nowMs;
                _tileDragAutoScrollRem = 0.0f;
            }
            else
            {
                Int64 dtMs = nowMs - _tileDragAutoScrollTickMs;
                if (dtMs >= 8)
                {
                    _tileDragAutoScrollTickMs = nowMs;
                    Single dt = Math.Clamp(dtMs / 1000.0f, 0.008f, 0.050f);
                    _tileDragAutoScrollRem += autoSpeedPxPerSec * dt;
                    Int32 step = (Int32)MathF.Truncate(_tileDragAutoScrollRem);
                    _tileDragAutoScrollRem -= step;
                    if (step != 0)
                    {
                        Int32 prev = _startScrollPx;
                        _startScrollPx = Math.Clamp(_startScrollPx + step, 0, maxDragScroll);
                        if (_startScrollPx != prev)
                        {
                            UpdateTileDragPreview(nowMs, force: false);
                            _needsRedraw = true;
                        }
                    }
                }
            }
        }
        else
        {
            _tileDragAutoScrollDir = 0;
            _tileDragAutoScrollTickMs = 0;
            _tileDragAutoScrollRem = 0.0f;
        }

        // 2. Step per-tile smooth glide animations
        Boolean anyActive = false;
        foreach (TileAnimState anim in _tileDragAnims.Values)
        {
            if (anim.DurationMs <= 0) continue;
            Single t = Math.Clamp((nowMs - anim.StartMs) / (Single)anim.DurationMs, 0.0f, 1.0f);
            Single e = EaseOutCubic(t);
            anim.CurX = anim.FromX + ((anim.ToX - anim.FromX) * e);
            anim.CurY = anim.FromY + ((anim.ToY - anim.FromY) * e);
            if (t < 1.0f)
            {
                anyActive = true;
            }
            else
            {
                anim.CurX = anim.ToX;
                anim.CurY = anim.ToY;
                anim.DurationMs = 0;
            }
        }

        if (anyActive || _tileDragAnimating)
        {
            _needsRedraw = true;
        }

        _tileDragAnimating = anyActive;
    }

    /// <summary>
    /// 60 FPS per-tile sprite compositor for Start tile dragging: renders smooth glide animations
    /// for all displaced/returning tiles, proportional auto-scroll, target slot highlight, and the
    /// lifted dragged tile without re-rendering tile content on every frame.
    /// </summary>
    private void RenderCachedTileDragFrame(LiteTheme th)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 availH = _fb.Height - navH;

        if (_editingStartAppId is null || _dragPreviewTiles is null || _animLayerBg is null || _tileDragSprites.Count == 0)
        {
            ClearTileDragSession(disposeSprites: true);
            RenderTodayPlane(th);
            return;
        }

        StartTileEntry? previewMoving = _dragPreviewTiles.Find(t => t.AppId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase));
        if (previewMoving is null)
        {
            ClearTileDragSession(disposeSprites: true);
            RenderTodayPlane(th);
            return;
        }

        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame();
        rb.DrawLayerQuad(_animLayerBg, 0, 0, w, h, 0, 0, w, h);

        rb.SetClipRect(0, barH, w, Math.Max(1, availH - barH));

        // 1. Subtle grid cell hints for visible rows
        Int32 pitch = StartLayout.ComputeRowPitch(_fb, barH, navH);
        Int32 visStartRow = Math.Max(0, (_startScrollPx / pitch) - 1);
        Int32 visRows = Math.Max(8, ((availH - barH) / pitch) + 3);
        Int32 maxSlotRow = Math.Min(LumosStartLayoutStore.MaxTotalRows, visStartRow + visRows);
        UInt32 slotBorder = th.Hairline;
        for (Int32 r = visStartRow; r < maxSlotRow; r++)
        {
            for (Int32 c = 0; c < LumosStartLayoutStore.GridCols; c++)
            {
                if (!StartLayout.IsCellOccupied(c, r, _editingStartAppId, _dragPreviewTiles))
                {
                    StartTileRect cr = StartLayout.ComputeTileRect(_fb, barH, navH, c, r, StartTileSize.Small, _startScrollPx);
                    if (cr.Y + cr.H <= barH || cr.Y >= availH || cr.X + cr.W <= 0 || cr.X >= w) continue;
                    rb.DrawRectOutline(cr.X, cr.Y, cr.W, cr.H, 1, slotBorder);
                }
            }
        }

        // 2. Target drop slot highlight at the preview destination of the dragged tile
        StartTileRect dropRect = StartLayout.ComputeTileRect(_fb, barH, navH, previewMoving.Col, previewMoving.Row, previewMoving.Size, _startScrollPx);
        rb.DrawSolidRect(dropRect.X, dropRect.Y, dropRect.W, dropRect.H, FramebufferCanvas.Rgba((Byte)((th.Accent >> 16) & 0xFF), (Byte)((th.Accent >> 8) & 0xFF), (Byte)(th.Accent & 0xFF), 38));
        rb.DrawRectOutline(dropRect.X, dropRect.Y, dropRect.W, dropRect.H, Math.Max(2, _fb.Sc(2.2f)), th.Accent);

        // 3. All non-dragged tiles gliding smoothly at their animated document positions
        Int32 scrollOffX = _fb.IsLandscape ? _startScrollPx : 0;
        Int32 scrollOffY = _fb.IsLandscape ? 0 : _startScrollPx;
        for (Int32 i = 0; i < _dragPreviewTiles.Count; i++)
        {
            StartTileEntry t = _dragPreviewTiles[i];
            if (t.AppId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!_tileDragSprites.TryGetValue(t.AppId, out TileDragSprite? sp) || sp.Layer is null) continue;
            if (!_tileDragAnims.TryGetValue(t.AppId, out TileAnimState? anim)) continue;

            Int32 sx = (Int32)MathF.Round(anim.CurX) - scrollOffX;
            Int32 sy = (Int32)MathF.Round(anim.CurY) - scrollOffY;
            if (sx + sp.Width <= 0 || sx >= w || sy + sp.Height <= barH || sy >= availH) continue;
            rb.DrawLayerQuad(sp.Layer, 0, 0, sp.Width, sp.Height, sx, sy, sp.Width, sp.Height);
        }

        // 4. Lifted floating dragged tile following the user's finger with exact relative grab offset
        ComputeFloatingTileRect(out Int32 fx, out Int32 fy);
        Int32 shX = _fb.Sc(6);
        Int32 shY = _fb.Sc(8);
        rb.DrawSolidRect(fx + shX, fy + shY, _dragFloatW, _dragFloatH, FramebufferCanvas.Rgba(0, 0, 0, 120));
        if (_tileDragSprites.TryGetValue(_editingStartAppId, out TileDragSprite? dragSp) && dragSp.Layer is not null)
        {
            rb.DrawLayerQuad(dragSp.Layer, 0, 0, dragSp.Width, dragSp.Height, fx, fy, _dragFloatW, _dragFloatH);
        }

        rb.DrawRectOutline(fx, fy, _dragFloatW, _dragFloatH, Math.Max(2, _fb.Sc(2.2f)), FramebufferCanvas.Hex(0xFFFFFF));

        // 5. Sleek vertical scroll thumb while dragging across a tall Start screen
        Int32 maxDragScroll = ComputeStartMaxScroll(allowDragTail: true);
        if (maxDragScroll > 0 && !_fb.IsLandscape)
        {
            Int32 trackTop = barH + _fb.Sc(14);
            Int32 trackBot = availH - _fb.Sc(14);
            Int32 trackH = Math.Max(_fb.Sc(40), trackBot - trackTop);
            Int32 viewH = Math.Max(1, availH - barH);
            Int32 thumbH = Math.Clamp((Int32)(((Int64)viewH * trackH) / (viewH + maxDragScroll)), _fb.Sc(24), trackH);
            Int32 travel = Math.Max(1, trackH - thumbH);
            Int32 thumbY = trackTop + (Int32)(((Int64)Math.Clamp(_startScrollPx, 0, maxDragScroll) * travel) / maxDragScroll);
            rb.DrawSolidRect(w - _fb.Sc(5), thumbY, Math.Max(2, _fb.Sc(2.5f)), thumbH, th.Accent);
        }

        rb.ResetClipRect();
        _fb.EndCompositorFrame();
    }

    private void CommitTileDragAndAnimateSettle()
    {
        if (_editingStartAppId is null)
        {
            ClearTileDragSession(disposeSprites: true);
            _needsRedraw = true;
            return;
        }

        String draggedId = _editingStartAppId;
        Int64 nowMs = Environment.TickCount64;
        UpdateTileDragPreview(nowMs, force: true);
        ComputeFloatingTileRect(out Int32 startFx, out Int32 startFy);

        List<StartTileEntry> finalLayout = _dragPreviewTiles ?? StartLayout.SnapshotTiles();
        StartLayout.ApplyLayout(finalLayout, compactEmptyRows: true, save: true);

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 availH = _fb.Height - navH;
        Int32 startScroll = _startScrollPx;
        Int32 targetScroll = Math.Clamp(_startScrollPx, 0, StartLayout.ComputeMaxScrollPx(_fb, barH, navH));
        StartTileEntry? finalDragged = StartLayout.Find(draggedId);

        if (!_reducedMotion && finalDragged is not null && _animLayerBg is not null && _tileDragSprites.Count > 0)
        {
            StartTileRect endDragRect = StartLayout.ComputeTileRect(_fb, barH, navH, finalDragged.Col, finalDragged.Row, finalDragged.Size, targetScroll);

            // Capture start & final compacted document coordinates for every non-dragged tile
            Dictionary<String, (Single Sx, Single Sy, Single Ex, Single Ey)> settlePaths = new(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<StartTileEntry> committed = StartLayout.Tiles;
            for (Int32 i = 0; i < committed.Count; i++)
            {
                StartTileEntry t = committed[i];
                if (t.AppId.Equals(draggedId, StringComparison.OrdinalIgnoreCase)) continue;
                StartTileRect endDoc = StartLayout.ComputeTileRect(_fb, barH, navH, t.Col, t.Row, t.Size, scrollPx: 0);
                if (_tileDragAnims.TryGetValue(t.AppId, out TileAnimState? anim))
                {
                    settlePaths[t.AppId] = (anim.CurX, anim.CurY, endDoc.X, endDoc.Y);
                }
                else
                {
                    settlePaths[t.AppId] = (endDoc.X, endDoc.Y, endDoc.X, endDoc.Y);
                }
            }

            Int32 w = _fb.Width;
            Int32 h = _fb.Height;
            ILumosRenderBackend rb = _fb.RenderBackend;
            Int32 shX = _fb.Sc(6);
            Int32 shY = _fb.Sc(8);
            const Double settleDurationMs = 155.0;
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                Double frameStart = sw.Elapsed.TotalMilliseconds;
                Single t = Math.Clamp((Single)(frameStart / settleDurationMs), 0.0f, 1.0f);
                Single ease = EaseOutCubic(t);
                Int32 curScroll = startScroll + (Int32)MathF.Round((targetScroll - startScroll) * ease);
                Int32 sOffX = _fb.IsLandscape ? curScroll : 0;
                Int32 sOffY = _fb.IsLandscape ? 0 : curScroll;

                _fb.BeginCompositorFrame();
                rb.DrawLayerQuad(_animLayerBg, 0, 0, w, h, 0, 0, w, h);
                rb.SetClipRect(0, barH, w, Math.Max(1, availH - barH));

                for (Int32 i = 0; i < committed.Count; i++)
                {
                    StartTileEntry ct = committed[i];
                    if (ct.AppId.Equals(draggedId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!_tileDragSprites.TryGetValue(ct.AppId, out TileDragSprite? sp) || sp.Layer is null) continue;
                    if (!settlePaths.TryGetValue(ct.AppId, out (Single Sx, Single Sy, Single Ex, Single Ey) path)) continue;
                    Int32 px = (Int32)MathF.Round(path.Sx + ((path.Ex - path.Sx) * ease)) - sOffX;
                    Int32 py = (Int32)MathF.Round(path.Sy + ((path.Ey - path.Sy) * ease)) - sOffY;
                    if (px + sp.Width <= 0 || px >= w || py + sp.Height <= barH || py >= availH) continue;
                    rb.DrawLayerQuad(sp.Layer, 0, 0, sp.Width, sp.Height, px, py, sp.Width, sp.Height);
                }

                Int32 dx = startFx + (Int32)MathF.Round((endDragRect.X - startFx) * ease);
                Int32 dy = startFy + (Int32)MathF.Round((endDragRect.Y - startFy) * ease);
                Byte shadowAlpha = (Byte)Math.Clamp((Int32)MathF.Round(120.0f * (1.0f - ease)), 0, 120);
                if (shadowAlpha > 4)
                {
                    rb.DrawSolidRect(dx + shX, dy + shY, _dragFloatW, _dragFloatH, FramebufferCanvas.Rgba(0, 0, 0, shadowAlpha));
                }

                if (_tileDragSprites.TryGetValue(draggedId, out TileDragSprite? dragSp) && dragSp.Layer is not null)
                {
                    rb.DrawLayerQuad(dragSp.Layer, 0, 0, dragSp.Width, dragSp.Height, dx, dy, _dragFloatW, _dragFloatH);
                }

                rb.DrawRectOutline(dx, dy, _dragFloatW, _dragFloatH, Math.Max(2, _fb.Sc(2.2f)), FramebufferCanvas.Hex(0xFFFFFF));
                rb.ResetClipRect();
                _fb.EndCompositorFrame();
                _fb.PresentFast();
                RecordFrameTiming(sw.Elapsed.TotalMilliseconds - frameStart);
                if (t >= 1.0f) break;
                PaceAnimationFrame(sw, frameStart);
            }
        }

        _startScrollPx = targetScroll;
        ClearTileDragSession(disposeSprites: true);
        _needsRedraw = true;
    }

    private void AnimateStartScrollTo(Int32 targetScrollPx)
    {
        Int32 clampedTarget = Math.Clamp(targetScrollPx, 0, ComputeStartMaxScroll());
        if (_reducedMotion || _startScrollPx == clampedTarget)
        {
            _startScrollPx = clampedTarget;
            _needsRedraw = true;
            return;
        }

        Int32 startScroll = _startScrollPx;
        Int32 span = Math.Abs(clampedTarget - startScroll);
        Double durationMs = Math.Clamp(140.0 + ((110.0 * span) / Math.Max(1, _fb.Height)), 140.0, 260.0);
        Stopwatch sw = Stopwatch.StartNew();
        Int32 lastDrawn = startScroll;
        while (true)
        {
            Double frameStart = sw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);
            Int32 cur = startScroll + (Int32)MathF.Round((clampedTarget - startScroll) * ease);
            if (cur != lastDrawn || t >= 1.0f)
            {
                lastDrawn = cur;
                _startScrollPx = cur;
                RenderShellFrame();
                _fb.PresentFast();
                RecordFrameTiming(sw.Elapsed.TotalMilliseconds - frameStart);
            }

            if (t >= 1.0f) break;
            PaceAnimationFrame(sw, frameStart);
        }

        _startScrollPx = clampedTarget;
        _needsRedraw = false;
    }

    private void OpenTileSettingsFor(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        _tileSettingsAppId = norm;
        _tileSettingsScrollPx = 0;
        _tileSiteUrlEditing = false;
        _tileSettingsPhotos.Clear();
        _tileSettingsPhotos.AddRange(LumosTilePrefsStore.DiscoverAvailablePhotos());
        _tileSettingsThumbCache.Clear();
        ClearTileDragSession(disposeSprites: true);

        StartTilePrefs? prefs = LumosTilePrefsStore.Get(norm);
        if (prefs is not null && !String.IsNullOrWhiteSpace(prefs.WebUrl))
        {
            _tileSiteUrlDraft = prefs.WebUrl;
        }
        else if (LumosPinnedSitesStore.Find(norm) is { } pinned)
        {
            _tileSiteUrlDraft = pinned.Url;
        }
        else
        {
            _tileSiteUrlDraft = String.Empty;
        }
    }

    private void CommitTileSiteUrlAndRefresh()
    {
        if (String.IsNullOrEmpty(_tileSettingsAppId)) return;
        String appId = _tileSettingsAppId;
        String raw = _tileSiteUrlDraft.Trim();
        _tileSiteUrlEditing = false;
        if (String.IsNullOrEmpty(raw))
        {
            LumosTilePrefsStore.SetWebMonitor(appId, String.Empty, 0);
            _webTileImgCache.Remove(appId);
            return;
        }

        String normUrl = LumosUrlHelper.NormalizeUserInputToUrl(raw);
        _tileSiteUrlDraft = normUrl;
        StartTilePrefs? cur = LumosTilePrefsStore.Get(appId);
        Int32 refSec = (cur is not null && cur.WebRefreshSeconds > 0) ? cur.WebRefreshSeconds : 300;
        LumosTilePrefsStore.SetWebMonitor(appId, normUrl, refSec);
        Boolean isLowRam = _totalRamMb > 0 && _totalRamMb <= 800;
        _webTileRefresher.RequestImmediateRefresh(appId, normUrl, isLowRam);
    }

    private RgbaImage? LoadWebTilePreview(String appId, Int32 targetW, Int32 targetH)
    {
        String path = LumosTilePrefsStore.GetWebTileImagePath(appId);
        if (!File.Exists(path)) return null;
        try
        {
            DateTime mtime = File.GetLastWriteTimeUtc(path);
            String key = $"{appId}:{targetW}x{targetH}";
            if (_webTileImgCache.TryGetValue(key, out (DateTime Mtime, RgbaImage Img) cached) && cached.Mtime == mtime)
            {
                return cached.Img;
            }

            RgbaImage? img = FramebufferCanvas.LoadPngScaled(path, Math.Max(120, targetW), Math.Max(120, targetH), uniformFill: true);
            if (img is not null)
            {
                FramebufferCanvas.BakeVerticalGradient(img, 0, Math.Min(img.Height, _fb.Sc(46)), FramebufferCanvas.Rgba(10, 14, 22, 130), FramebufferCanvas.Rgba(10, 14, 22, 0));
                FramebufferCanvas.BakeVerticalGradient(img, Math.Max(0, img.Height - _fb.Sc(78)), Math.Min(img.Height, _fb.Sc(78)), FramebufferCanvas.Rgba(10, 14, 22, 0), FramebufferCanvas.Rgba(10, 14, 22, 205));
                _webTileImgCache[key] = (mtime, img);
                return img;
            }
        }
        catch { }

        return null;
    }

    private void RenderStartTileSettingsOverlay(LiteTheme th)
    {
        if (String.IsNullOrEmpty(_tileSettingsAppId)) return;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 availBot = _fb.Height - NavBarHeight;
        _hits.Clear();

        // Full-screen native LUMUI page matching Settings, Library, and Calendar (zero popup box or scrim!)
        _fb.FillRect(0, barH, _fb.Width, availBot - barH, th.Bg);

        String appId = _tileSettingsAppId;
        String tileName = ResolveAppDisplayName(appId);
        StartTilePrefs? curPrefs = LumosTilePrefsStore.Get(appId);
        Boolean isWebTile = LumosTilePrefsStore.IsWebMonitorCapable(appId);
        List<String> selectedPaths = curPrefs?.PhotoPaths ?? [];
        Int32 curCycleSec = curPrefs?.CycleSeconds ?? 30;
        String curWebUrl = curPrefs?.WebUrl ?? String.Empty;
        Int32 curWebRefresh = curPrefs?.WebRefreshSeconds ?? 0;
        Boolean hasCustom = selectedPaths.Count > 0 || !String.IsNullOrEmpty(curWebUrl) || curWebRefresh > 0;

        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);

        Int32 y = LumuiChrome.DrawPageHeader(
            _fb, _hits, th, barH,
            "START TILE", tileName,
            LiteAction.StartTileSettingsClose, LumuiDesignTokens.Glyphs.ArrowLeft, 0,
            hasCustom ? LiteAction.StartTileSettingsReset : LiteAction.None,
            hasCustom ? LumuiDesignTokens.Glyphs.Trash : 0);

        if (isWebTile)
        {
            Boolean showKb = _tileSiteUrlEditing;
            Int32 kbH = showKb ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: false) : 0;
            Int32 bodyBot = availBot - kbH;

            // Live non-interactable preview card (hidden only while keyboard is open on portrait so input stays uncluttered)
            if (!showKb || _fb.IsLandscape)
            {
                Int32 prevH = _fb.IsLandscape ? _fb.Sc(106) : _fb.Sc(164);
                RgbaImage? liveSnap = LoadWebTilePreview(appId, fw, prevH);
                _fb.FillRect(pad, y, fw, prevH, FramebufferCanvas.Hex(0x0E4A5C));
                if (liveSnap is not null)
                {
                    _fb.BlitScaledFill(liveSnap, pad, y, fw, prevH);
                }
                else
                {
                    _fb.DrawGlyphCentered(pad + (fw / 2), y + (prevH / 2) - _fb.Sc(8), LumuiDesignTokens.Glyphs.Globe, _fb.Sc(34), 3, FramebufferCanvas.Rgba(255, 255, 255, 110));
                }

                _fb.StrokeRect(pad, y, fw, prevH, 1, th.Hairline);

                String dispHost = !String.IsNullOrWhiteSpace(curWebUrl)
                    ? LumosUrlHelper.FormatDisplayAddress(curWebUrl, curWebUrl)
                    : (!String.IsNullOrWhiteSpace(_tileBrowserUrl) ? LumosUrlHelper.FormatDisplayAddress(_tileBrowserUrl, "google.nl") : "No site set");
                String statusLbl = _webTileRefresher.GetStatusLabel(appId);
                String metaLine = String.IsNullOrEmpty(statusLbl) ? dispHost : $"{dispHost} · {statusLbl}";
                _fb.DrawText(pad + _fb.Sc(12), y + prevH - _fb.Sc(14), metaLine, _fb.Sc(12), 1, FramebufferCanvas.Hex(0xFFFFFF), fw - _fb.Sc(64));

                if (!String.IsNullOrWhiteSpace(curWebUrl) || !String.IsNullOrWhiteSpace(_tileSiteUrlDraft))
                {
                    Int32 rBtn = _fb.Sc(16);
                    LiteUiPrimitives.DrawCircleAction(
                        _fb, _hits, pad + fw - rBtn - _fb.Sc(10), y + rBtn + _fb.Sc(10), rBtn,
                        FramebufferCanvas.Rgba(255, 255, 255, 180), FramebufferCanvas.Hex(0xFFFFFF),
                        LumuiDesignTokens.Glyphs.Refresh, _fb.Sc(12), LiteAction.StartTileSettingsRefreshNow, 0, appId);
                }

                y += prevH + _fb.Sc(18);
            }

            // SITE URL field
            _fb.DrawText(pad, y + _fb.Sc(11), "SITE", _fb.Sc(10), 1, th.InkAccent, fw);
            y += _fb.Sc(20);

            Int32 boxH = _fb.Sc(44);
            _fb.FillRect(pad, y, fw, boxH, th.Surface);
            _fb.StrokeRect(pad, y, fw, boxH, _tileSiteUrlEditing ? Math.Max(2, _fb.Sc(1.5f)) : 1, _tileSiteUrlEditing ? th.Accent : th.Hairline);
            String shown = _tileSiteUrlDraft.Length > 0
                ? (_tileSiteUrlEditing ? _tileSiteUrlDraft + "|" : _tileSiteUrlDraft)
                : "Enter website URL";
            Int32 clearW = _tileSiteUrlDraft.Length > 0 ? _fb.Sc(38) : 0;
            _fb.DrawText(pad + _fb.Sc(12), y + _fb.Sc(27), shown, _fb.Sc(14), 0, _tileSiteUrlDraft.Length > 0 ? th.Ink : th.Ink2, fw - clearW - _fb.Sc(18));
            LiteUiPrimitives.AddHit(_fb, _hits, pad, y, fw - clearW, boxH, LiteAction.StartTileSettingsFocusUrl);
            if (_tileSiteUrlDraft.Length > 0)
            {
                LiteUiPrimitives.DrawIconButton(_fb, _hits, pad + fw - clearW, y, clearW, boxH, 0, 0, th.Ink2, LumuiDesignTokens.Glyphs.Close, _fb.Sc(12), 3, LiteAction.StartTileSettingsClearUrl);
            }

            y += boxH + _fb.Sc(22);

            // REFRESH interval strip
            if (y + _fb.Sc(58) <= bodyBot)
            {
                _fb.DrawText(pad, y + _fb.Sc(11), "REFRESH", _fb.Sc(10), 1, th.InkAccent, fw);
                y += _fb.Sc(20);

                Int32[] refOpts = LumosTilePrefsStore.WebRefreshOptionsSeconds;
                Int32 rGap = _fb.Sc(6);
                Int32 rW = (fw - (rGap * (refOpts.Length - 1))) / refOpts.Length;
                Int32 rH = _fb.Sc(36);
                for (Int32 i = 0; i < refOpts.Length; i++)
                {
                    Int32 rx = pad + (i * (rW + rGap));
                    Boolean activeOpt = curWebRefresh == refOpts[i];
                    _fb.FillRect(rx, y, rW, rH, activeOpt ? th.Accent : th.Surface);
                    if (!activeOpt) _fb.StrokeRect(rx, y, rW, rH, 1, th.Hairline);
                    String lbl = LumosTilePrefsStore.FormatCycleLabel(refOpts[i]);
                    Int32 lw = _fb.MeasureText(lbl, _fb.Sc(11.5f), 1);
                    _fb.DrawText(rx + Math.Max(2, (rW - lw) / 2), y + _fb.Sc(22), lbl, _fb.Sc(11.5f), 1, activeOpt ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, rW - 4);
                    LiteUiPrimitives.AddHit(_fb, _hits, rx, y, rW, rH, LiteAction.StartTileSettingsWebRefresh, refOpts[i], appId);
                }
            }

            if (showKb)
            {
                LiteUiPrimitives.DrawWp75Keyboard(_fb, _hits, th, availBot - kbH, _keyboardLayer, "EN", suggestions: null, kbState: KbInteraction);
            }

            return;
        }

        // Standard tile background page (Calendar, Photos, Music, etc.) — crisp, minimal, zero verbosity!
        if (selectedPaths.Count >= 2)
        {
            _fb.DrawText(pad, y + _fb.Sc(11), "CYCLE", _fb.Sc(10), 1, th.InkAccent, fw);
            y += _fb.Sc(20);

            Int32[] opts = LumosTilePrefsStore.CycleOptionsSeconds;
            Int32 chipGap = _fb.Sc(6);
            Int32 chipW = (fw - (chipGap * (opts.Length - 1))) / opts.Length;
            Int32 chipH = _fb.Sc(34);
            for (Int32 i = 0; i < opts.Length; i++)
            {
                Int32 cx = pad + (i * (chipW + chipGap));
                Boolean activeOpt = curCycleSec == opts[i];
                _fb.FillRect(cx, y, chipW, chipH, activeOpt ? th.Accent : th.Surface);
                if (!activeOpt) _fb.StrokeRect(cx, y, chipW, chipH, 1, th.Hairline);
                String lbl = LumosTilePrefsStore.FormatCycleLabel(opts[i]);
                Int32 lw = _fb.MeasureText(lbl, _fb.Sc(11), 1);
                _fb.DrawText(cx + Math.Max(2, (chipW - lw) / 2), y + _fb.Sc(21), lbl, _fb.Sc(11), 1, activeOpt ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, chipW - 4);
                LiteUiPrimitives.AddHit(_fb, _hits, cx, y, chipW, chipH, LiteAction.StartTileSettingsCycle, opts[i], appId);
            }

            y += chipH + _fb.Sc(18);
        }

        _fb.DrawText(pad, y + _fb.Sc(11), "BACKGROUND", _fb.Sc(10), 1, th.InkAccent, fw);
        y += _fb.Sc(22);

        Int32 gridTop = y;
        Int32 gridBot = availBot - _fb.Sc(8);

        _fb.SetClip(0, gridTop, _fb.Width, gridBot);
        Int32 cols = _fb.IsLandscape ? 4 : 3;
        Int32 gap = _fb.Sc(8);
        Int32 cellW = (fw - (gap * (cols - 1))) / cols;
        Int32 cellH = _fb.Sc(112);

        for (Int32 i = 0; i < _tileSettingsPhotos.Count; i++)
        {
            AvailableTilePhoto item = _tileSettingsPhotos[i];
            Int32 col = i % cols;
            Int32 row = i / cols;
            Int32 cx = pad + (col * (cellW + gap));
            Int32 cy = gridTop + (row * (cellH + gap)) - _tileSettingsScrollPx;
            if (cy + cellH < gridTop || cy > gridBot) continue;

            Int32 selIdx = selectedPaths.FindIndex(p => p.Equals(item.Path, StringComparison.Ordinal));
            Boolean isSel = selIdx >= 0;

            if (!_tileSettingsThumbCache.TryGetValue(item.Path, out RgbaImage? thumb))
            {
                thumb = LoadTilePhotoAny(item.Path, cellW, cellH - _fb.Sc(22));
                _tileSettingsThumbCache[item.Path] = thumb;
            }

            _fb.FillRect(cx, cy, cellW, cellH, th.Surface);
            if (thumb is not null)
            {
                _fb.BlitScaledFill(thumb, cx, cy, cellW, cellH - _fb.Sc(22));
            }
            else
            {
                _fb.FillRect(cx, cy, cellW, cellH - _fb.Sc(22), th.Surface2);
                _fb.DrawGlyphCentered(cx + (cellW / 2), cy + ((cellH - _fb.Sc(22)) / 2), LumuiDesignTokens.Glyphs.Image, _fb.Sc(20), 3, th.Ink2);
            }

            _fb.FillRect(cx, cy + cellH - _fb.Sc(22), cellW, _fb.Sc(22), isSel ? th.Accent : th.Surface);
            _fb.DrawText(cx + _fb.Sc(6), cy + cellH - _fb.Sc(7), item.Label, _fb.Sc(10), 1, isSel ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, cellW - _fb.Sc(12));
            _fb.StrokeRect(cx, cy, cellW, cellH, isSel ? _fb.Sc(2.2f) : 1, isSel ? th.Accent : th.Hairline);

            if (isSel)
            {
                Int32 br = _fb.Sc(10);
                Int32 bx = cx + cellW - br - _fb.Sc(6);
                Int32 by = cy + br + _fb.Sc(6);
                _fb.FillCircle(bx, by, br, th.Accent);
                _fb.CircleOutline(bx, by, br, 1.5f, FramebufferCanvas.Hex(0xFFFFFF));
                String ord = selectedPaths.Count > 1 ? (selIdx + 1).ToString(CultureInfo.InvariantCulture) : "✓";
                Int32 ow = _fb.MeasureText(ord, _fb.Sc(9.5f), 1);
                _fb.DrawText(bx - (ow / 2), by + _fb.Sc(3.5f), ord, _fb.Sc(9.5f), 1, FramebufferCanvas.Hex(0xFFFFFF), br * 2);
            }

            Int32 ht = Math.Max(gridTop, cy);
            Int32 hb = Math.Min(gridBot, cy + cellH);
            if (hb > ht)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, cx, ht, cellW, hb - ht, LiteAction.StartTileSettingsTogglePhoto, i, item.Path);
            }
        }

        _fb.ResetClip();
    }

    private static RgbaImage? LoadTilePhotoAny(String path, Int32 dstW, Int32 dstH)
    {
        if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return FramebufferCanvas.LoadPngScaled(path, dstW, dstH, uniformFill: true);
        }

        try
        {
            Byte[] bytes = File.ReadAllBytes(path);
            return LumosWebImageDecoder.DecodeWebImageScaled(bytes, Math.Max(dstW, dstH), Math.Max(dstW, dstH), 0xFF14171FU);
        }
        catch
        {
            return null;
        }
    }

    private RgbaImage? ResolveCustomTilePhoto(String appId, StartTileSize size, LiteTheme th, Boolean bakeTopScrim)
    {
        Int64 elapsedSec = Math.Max(0, (Environment.TickCount64 - _tileSlideshowEpochMs) / 1000L);
        String? activePath = LumosTilePrefsStore.GetActivePhotoPath(appId, elapsedSec);
        if (String.IsNullOrEmpty(activePath)) return null;

        Int32 targetW = size is StartTileSize.Hero or StartTileSize.Wide ? Math.Max(_fb.Sc(260), _fb.Width - _fb.Sc(16)) : Math.Max(_fb.Sc(140), (_fb.Width - _fb.Sc(24)) / 2);
        Int32 targetH = size == StartTileSize.Hero ? _fb.Sc(380) : _fb.Sc(190);
        String cacheKey = $"{activePath}|{targetW}x{targetH}|{(bakeTopScrim ? 1 : 0)}|{(th.IsDark ? 1 : 0)}";
        if (_customTilePhotoCache.TryGetValue(cacheKey, out RgbaImage? cached))
        {
            return cached;
        }

        RgbaImage? img = LoadTilePhotoAny(activePath, targetW, targetH);
        if (img is not null)
        {
            if (bakeTopScrim)
            {
                FramebufferCanvas.BakeVerticalGradient(img, 0, Math.Min(img.Height, _fb.Sc(110)), FramebufferCanvas.Rgba(10, 12, 18, 175), FramebufferCanvas.Rgba(10, 12, 18, 0));
            }

            Int32 botScrimH = Math.Min(img.Height, size == StartTileSize.Hero ? _fb.Sc(185) : _fb.Sc(92));
            FramebufferCanvas.BakeVerticalGradient(img, Math.Max(0, img.Height - botScrimH), botScrimH, FramebufferCanvas.Rgba(10, 12, 18, 0), FramebufferCanvas.Rgba(10, 12, 18, 235));
        }

        if (_customTilePhotoCache.Count > 24)
        {
            _customTilePhotoCache.Clear();
        }

        _customTilePhotoCache[cacheKey] = img;
        return img;
    }

    private void DrawStartEditBadge(Int32 cx, Int32 cy, Int32 r, UInt32 fill, Int32 glyph, LiteAction action, String appId)
    {
        _fb.FillCircle(cx, cy, r, fill);
        _fb.CircleOutline(cx, cy, r, _fb.Sc(1.8f), FramebufferCanvas.Hex(0xFFFFFF));
        _fb.DrawGlyphCentered(cx, cy, glyph, _fb.Sc(13), 4, FramebufferCanvas.Hex(0xFFFFFF));
        LiteUiPrimitives.AddHit(_fb, _hits, cx - r - _fb.Sc(10), cy - r - _fb.Sc(10), (r * 2) + _fb.Sc(20), (r * 2) + _fb.Sc(20), action, 0, appId);
    }

    private void DrawStartResizeBadge(Int32 cx, Int32 cy, Int32 r, UInt32 fill, Boolean pointOutward, Boolean enabled, String appId)
    {
        UInt32 fg = enabled ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Rgba(255, 255, 255, 110);
        _fb.FillCircle(cx, cy, r, fill);
        _fb.CircleOutline(cx, cy, r, _fb.Sc(1.8f), fg);
        _fb.DrawDiagonalResizeArrow(cx, cy, r * 0.38f, pointOutward, MathF.Max(2.2f, _fb.Sc(1.8f)), fg);
        LiteUiPrimitives.AddHit(_fb, _hits, cx - r - _fb.Sc(10), cy - r - _fb.Sc(10), (r * 2) + _fb.Sc(20), (r * 2) + _fb.Sc(20), LiteAction.StartTileResize, 0, appId);
    }

    private readonly record struct StartLiveTileModel(
        String AppId,
        String Title,
        Int32 Glyph,
        UInt32 BrandPrimary,
        RgbaImage? Photo,
        String HeroEyebrow,
        String HeroHeadline1,
        String HeroHeadline2,
        String HeroSubtitle,
        String PrimaryLine,
        String SecondaryLine,
        String CompactBadge,
        String? ActionLinkUrl = null,
        Boolean CustomPhotoApplied = false);

    private Boolean RefreshLiveFmTileState()
    {
        try
        {
            FmRadioStatus st = FmRadio.ReadStatus();
            Boolean changed = Math.Abs(st.FrequencyMhz - _tileFmFreqMhz) >= 0.05 ||
                              st.IsPoweredOn != _tileFmPoweredOn ||
                              st.EarphoneAntennaConnected != _tileFmHeadset ||
                              !String.Equals(st.RdsStationName, _tileFmRds, StringComparison.Ordinal) ||
                              st.SignalStrengthPercent != _tileFmSignalPct;
            _tileFmFreqMhz = st.FrequencyMhz;
            _tileFmPoweredOn = st.IsPoweredOn;
            _tileFmHeadset = st.EarphoneAntennaConnected;
            _tileFmRds = st.RdsStationName;
            _tileFmSignalPct = st.SignalStrengthPercent;
            return changed;
        }
        catch
        {
            return false;
        }
    }

    internal void RefreshLiveTileMetricsIfStale(Boolean force = false)
    {
        Int64 nowMs = Environment.TickCount64;
        if (!force && nowMs - _lastTileMetricsRefreshMs < 4000)
        {
            return;
        }

        _lastTileMetricsRefreshMs = nowMs;
        RefreshLiveFmTileState();

        try
        {
            _tileNextMeeting = LumosCalendarStore.GetFirstUpcomingForTodayOrNext(LumosClockSettings.GetLocalNow());
        }
        catch { _tileNextMeeting = null; }

        try
        {
            const String metaPath = "/data/lumos/browser_tile_meta.cfg";
            if (File.Exists(metaPath))
            {
                String[] parts = File.ReadAllText(metaPath, Encoding.UTF8).Trim().Split('|');
                if (parts.Length >= 2)
                {
                    if (!String.IsNullOrWhiteSpace(parts[0])) _tileBrowserTitle = parts[0].Trim();
                    if (!String.IsNullOrWhiteSpace(parts[1])) _tileBrowserUrl = parts[1].Trim();
                    if (parts.Length >= 3 && Int32.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tc))
                    {
                        _tileBrowserTabCount = Math.Max(1, tc);
                    }
                }
            }

            const String prevPath = "/data/lumos/browser_tile_preview.png";
            if (File.Exists(prevPath))
            {
                DateTime mtime = File.GetLastWriteTimeUtc(prevPath);
                if (mtime != _tileBrowserPreviewMtime || _tileBrowserPreviewImg is null)
                {
                    RgbaImage? preview = FramebufferCanvas.LoadPngScaled(prevPath, _fb.Sc(220), _fb.Sc(220), uniformFill: true);
                    if (preview is not null)
                    {
                        FramebufferCanvas.BakeVerticalGradient(preview, 0, Math.Min(preview.Height, _fb.Sc(64)), FramebufferCanvas.Rgba(10, 14, 22, 185), FramebufferCanvas.Rgba(10, 14, 22, 0));
                        FramebufferCanvas.BakeVerticalGradient(preview, Math.Max(0, preview.Height - _fb.Sc(92)), Math.Min(preview.Height, _fb.Sc(92)), FramebufferCanvas.Rgba(10, 14, 22, 0), FramebufferCanvas.Rgba(10, 14, 22, 235));
                        _tileBrowserPreviewImg = preview;
                        _tileBrowserPreviewMtime = mtime;
                    }
                }
            }
        }
        catch { }

        try
        {
            _tilePhotoCount = Directory.Exists("/data/lumos/Photos")
                ? Directory.GetFiles("/data/lumos/Photos", "*.png").Length
                : 0;
        }
        catch { _tilePhotoCount = 0; }

        try
        {
            _tileRecordingCount = Directory.Exists("/data/lumos/Recordings")
                ? Directory.GetFiles("/data/lumos/Recordings", "*.wav").Length
                : 0;
        }
        catch { _tileRecordingCount = 0; }

        try
        {
            Int32 openTasks = 0;
            if (File.Exists("/data/lumos/tasks.cfg"))
            {
                String[] lines = File.ReadAllLines("/data/lumos/tasks.cfg", Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String[] p = lines[i].Split('|');
                    if (p.Length >= 5 && p[4].Trim() != "1")
                    {
                        openTasks++;
                    }
                }
            }

            _tileTaskOpenCount = openTasks;
        }
        catch { _tileTaskOpenCount = 0; }

        try
        {
            _tileNoteCount = Directory.Exists("/data/lumos/notes")
                ? Directory.GetFiles("/data/lumos/notes", "*.txt").Length
                : 0;
        }
        catch { _tileNoteCount = 0; }

        try
        {
            Int32 people = 0;
            if (File.Exists("/data/lumos/contacts.cfg"))
            {
                String[] lines = File.ReadAllLines("/data/lumos/contacts.cfg", Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    if (!String.IsNullOrWhiteSpace(lines[i])) people++;
                }
            }

            _tilePeopleCount = people;
        }
        catch { _tilePeopleCount = 0; }

        try
        {
            if (File.Exists("/data/lumos/map_pins.cfg"))
            {
                String[] lines = File.ReadAllLines("/data/lumos/map_pins.cfg", Encoding.UTF8);
                Int32 cnt = 0;
                String firstCity = "Amsterdam";
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String[] p = lines[i].Split('|');
                    if (p.Length >= 5)
                    {
                        if (cnt == 0 && !String.IsNullOrWhiteSpace(p[1])) firstCity = p[1].Trim();
                        cnt++;
                    }
                }

                if (cnt > 0)
                {
                    _tileMapPinCount = cnt;
                    _tileMapCity = firstCity;
                }
            }
        }
        catch { }

        try
        {
            String cityName = "Amsterdam";
            String cachePath = String.Empty;
            if (File.Exists("/data/lumos/weather_cities.cfg"))
            {
                String[] clines = File.ReadAllLines("/data/lumos/weather_cities.cfg", Encoding.UTF8);
                for (Int32 i = 0; i < clines.Length; i++)
                {
                    String[] p = clines[i].Split('|');
                    if (p.Length >= 4 &&
                        Double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out Double lat) &&
                        Double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out Double lon))
                    {
                        cityName = p[0].Trim();
                        String key = $"{lat:F2}_{lon:F2}".Replace('-', 'm').Replace('.', '_');
                        cachePath = Path.Combine("/data/lumos/weather_cache", $"om_{key}.json");
                        break;
                    }
                }
            }

            if (String.IsNullOrEmpty(cachePath) && Directory.Exists("/data/lumos/weather_cache"))
            {
                String[] files = Directory.GetFiles("/data/lumos/weather_cache", "om_*.json");
                if (files.Length > 0) cachePath = files[0];
            }

            _tileWeatherCity = cityName;
            if (!String.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
            {
                String json = File.ReadAllText(cachePath, Encoding.UTF8);
                using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("current", out System.Text.Json.JsonElement cur))
                {
                    Double tc = cur.TryGetProperty("temperature_2m", out System.Text.Json.JsonElement te) ? te.GetDouble() : 0.0;
                    Int32 wmo = cur.TryGetProperty("weather_code", out System.Text.Json.JsonElement we) ? we.GetInt32() : 0;
                    String unitRaw = File.Exists("/data/lumos/weather_unit.cfg")
                        ? File.ReadAllText("/data/lumos/weather_unit.cfg").Trim()
                        : "C";
                    if (unitRaw.Equals("K", StringComparison.OrdinalIgnoreCase))
                    {
                        Int32 dispK = (Int32)Math.Round(tc + 273.15);
                        _tileWeatherTemp = $"{dispK} K";
                    }
                    else
                    {
                        Boolean useF = unitRaw.Equals("F", StringComparison.OrdinalIgnoreCase);
                        Int32 dispT = (Int32)Math.Round(useF ? ((tc * 9.0 / 5.0) + 32.0) : tc);
                        _tileWeatherTemp = $"{dispT}°";
                    }
                    _tileWeatherCond = wmo switch
                    {
                        0 => "Clear sky",
                        1 or 2 => "Partly cloudy",
                        3 => "Overcast",
                        45 or 48 => "Fog",
                        51 or 53 or 55 or 61 or 63 or 65 or 80 or 81 or 82 => "Rain",
                        71 or 73 or 75 or 77 or 85 or 86 => "Snow",
                        95 or 96 or 99 => "Storm",
                        _ => "Cloudy"
                    };
                    _tileWeatherGlyph = wmo switch
                    {
                        0 => LumuiDesignTokens.Glyphs.Sun,
                        1 or 2 => LumuiDesignTokens.Glyphs.CloudSun,
                        51 or 53 or 55 or 61 or 63 or 65 or 80 or 81 or 82 => LumuiDesignTokens.Glyphs.CloudRain,
                        71 or 73 or 75 or 77 or 85 or 86 => LumuiDesignTokens.Glyphs.Snowflake,
                        95 or 96 or 99 => LumuiDesignTokens.Glyphs.CloudBolt,
                        _ => LumuiDesignTokens.Glyphs.Cloud
                    };
                }
            }
        }
        catch { }

        PublishUnifiedLiveCards();
    }

    /// <summary>
    /// Publishes canonical LUMUI live card payloads for ALL live-data OS apps.
    /// Both Mosaic Live Tiles and Aura Live Widgets read from this single shared source.
    /// </summary>
    private void PublishUnifiedLiveCards()
    {
        DateTime localNow = LumosClockSettings.GetLocalNow();
        String timeStr = LumosClockSettings.FormatTime(localNow);
        String dateStr = LumosClockSettings.FormatDate(localNow);

        String mTitle = _nowPlayingActive && !String.IsNullOrWhiteSpace(_nowPlayingTitle)
            ? _nowPlayingTitle
            : LumuiLocale.T("Media Library");
        String mSub = _nowPlayingActive
            ? LumuiLocale.T("Now playing")
            : LumuiLocale.T("Watch videos and play music");
        String mMeta = _tilePhotoCount > 0
            ? $"{_tilePhotoCount} {LumuiLocale.T(_tilePhotoCount == 1 ? "item" : "items")}"
            : LumuiLocale.T("Tap to open");
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "video",
            DisplayName: "Media Library",
            PrimaryMetric: mTitle,
            SecondaryLine: mSub,
            TertiaryLine: mMeta,
            BadgeText: "Video",
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Video,
            IsActive: _nowPlayingActive,
            QuickActions:
            [
                new LumuiLiveCardAction("camera", LumuiDesignTokens.Glyphs.Video, "Camera", "camera"),
                new LumuiLiveCardAction("search", LumuiDesignTokens.Glyphs.Search, "Search", "search")
            ]));

        String wxTemp = String.IsNullOrWhiteSpace(_tileWeatherTemp) ? "--°" : _tileWeatherTemp;
        String wxCity = String.IsNullOrWhiteSpace(_tileWeatherCity) ? LumuiLocale.T("Weather") : _tileWeatherCity;
        String wxCond = String.IsNullOrWhiteSpace(_tileWeatherCond) ? timeStr : LumuiLocale.T(_tileWeatherCond);
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "weather",
            DisplayName: "Weather",
            PrimaryMetric: wxTemp,
            SecondaryLine: wxCond,
            TertiaryLine: dateStr,
            BadgeText: wxCity,
            PrimaryGlyph: _tileWeatherGlyph,
            IsActive: !String.IsNullOrWhiteSpace(_tileWeatherTemp)));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "calendar",
            DisplayName: "Calendar",
            PrimaryMetric: _tileNextMeeting is not null ? _tileNextMeeting.Title : LumuiLocale.T("Clear schedule"),
            SecondaryLine: _tileNextMeeting is not null
                ? (String.IsNullOrWhiteSpace(_tileNextMeeting.Time) ? LumuiLocale.T("All day") : _tileNextMeeting.Time)
                : LumuiLocale.T("No upcoming meetings"),
            TertiaryLine: dateStr,
            BadgeText: localNow.Day.ToString(CultureInfo.InvariantCulture),
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Calendar,
            IsActive: _tileNextMeeting is not null));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "music",
            DisplayName: "Music",
            PrimaryMetric: _nowPlayingActive ? _nowPlayingTitle : LumuiLocale.T("Music"),
            SecondaryLine: _nowPlayingActive ? LumuiLocale.T("Now playing") : LumuiLocale.T("Your soundtrack"),
            TertiaryLine: _nowPlayingTitle,
            BadgeText: _nowPlayingActive ? "Playing" : String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Music,
            IsActive: _nowPlayingActive));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "clock",
            DisplayName: "Clock",
            PrimaryMetric: timeStr,
            SecondaryLine: dateStr,
            TertiaryLine: LumuiLocale.T("Local time"),
            BadgeText: timeStr,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Clock,
            IsActive: true));

        String batState = _batteryCharging ? LumuiLocale.T("Charging") : (_batterySaver ? LumuiLocale.T("Saver on") : LumuiLocale.T("On battery"));
        String batVolt = _batteryMv > 0 ? $"{_batteryMv / 1000.0:F2} V" : batState;
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "battery",
            DisplayName: "Battery",
            PrimaryMetric: $"{_batteryPct}%",
            SecondaryLine: batState,
            TertiaryLine: batVolt,
            BadgeText: $"{_batteryPct}%",
            PrimaryGlyph: LumuiDesignTokens.Glyphs.BatteryFull,
            IsActive: _batteryCharging));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "photos",
            DisplayName: "Photos",
            PrimaryMetric: _tilePhotoCount > 0 ? $"{_tilePhotoCount} {LumuiLocale.T(_tilePhotoCount == 1 ? "photo" : "photos")}" : LumuiLocale.T("Gallery"),
            SecondaryLine: LumuiLocale.T("Recent moments"),
            TertiaryLine: dateStr,
            BadgeText: _tilePhotoCount > 0 ? _tilePhotoCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Image,
            IsActive: _tilePhotoCount > 0));

        HardwareSensorsSnapshot sens = LumosHardwareSensors.GetCachedSnapshotOrDefault();
        Int32 deg = sens.HasMag ? (((Int32)Math.Round(sens.HeadingDegrees) % 360) + 360) % 360 : 0;
        String card = sens.HasMag ? LumosHardwareSensors.DegreesToCardinal(deg) : "N";
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "compass",
            DisplayName: "Compass",
            PrimaryMetric: $"{deg}° {card}",
            SecondaryLine: sens.HasMag ? $"{sens.MagFieldUt:F0} µT" : LumuiLocale.T("Magnetic north"),
            TertiaryLine: LumuiLocale.T("Sensors"),
            BadgeText: $"{deg}°",
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Compass,
            IsActive: sens.HasMag));

        String fmFreq = _tileFmFreqMhz.ToString("0.0", CultureInfo.InvariantCulture);
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "radio",
            DisplayName: "FM Radio",
            PrimaryMetric: $"{fmFreq} MHz",
            SecondaryLine: _tileFmPoweredOn ? (!String.IsNullOrWhiteSpace(_tileFmRds) ? _tileFmRds : LumuiLocale.T("On air")) : LumuiLocale.T("FM tuner"),
            TertiaryLine: "87.5–108 MHz",
            BadgeText: fmFreq,
            PrimaryGlyph: LiteUiPrimitives.IconForApp("radio"),
            IsActive: _tileFmPoweredOn));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "tasks",
            DisplayName: "Tasks",
            PrimaryMetric: _tileTaskOpenCount > 0 ? $"{_tileTaskOpenCount} {LumuiLocale.T("open")}" : LumuiLocale.T("All clear"),
            SecondaryLine: _tileTaskOpenCount > 0 ? LumuiLocale.T("Pending tasks") : LumuiLocale.T("Tap to add a task"),
            TertiaryLine: LumuiLocale.T("To-do list"),
            BadgeText: _tileTaskOpenCount > 0 ? _tileTaskOpenCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.ListCheck,
            IsActive: _tileTaskOpenCount > 0));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "notes",
            DisplayName: "Notes",
            PrimaryMetric: _tileNoteCount > 0 ? $"{_tileNoteCount} {LumuiLocale.T(_tileNoteCount == 1 ? "note" : "notes")}" : LumuiLocale.T("Quick note"),
            SecondaryLine: LumuiLocale.T("Plain text drafts"),
            TertiaryLine: LumuiLocale.T("Notebook"),
            BadgeText: _tileNoteCount > 0 ? _tileNoteCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
            PrimaryGlyph: LiteUiPrimitives.IconForApp("notes"),
            IsActive: _tileNoteCount > 0));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "people",
            DisplayName: "People",
            PrimaryMetric: _tilePeopleCount > 0 ? $"{_tilePeopleCount} {LumuiLocale.T(_tilePeopleCount == 1 ? "contact" : "contacts")}" : LumuiLocale.T("Contacts"),
            SecondaryLine: LumuiLocale.T("Address book"),
            TertiaryLine: String.Empty,
            BadgeText: _tilePeopleCount > 0 ? _tilePeopleCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
            PrimaryGlyph: LiteUiPrimitives.IconForApp("people"),
            IsActive: _tilePeopleCount > 0));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "maps",
            DisplayName: "Maps",
            PrimaryMetric: String.IsNullOrWhiteSpace(_tileMapCity) ? LumuiLocale.T("Maps") : _tileMapCity,
            SecondaryLine: _tileMapPinCount > 0 ? $"{_tileMapPinCount} {LumuiLocale.T(_tileMapPinCount == 1 ? "saved place" : "saved places")}" : "OpenStreetMap",
            TertiaryLine: LumuiLocale.T("Explore"),
            BadgeText: String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Map,
            IsActive: _tileMapPinCount > 0));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "recorder",
            DisplayName: "Recorder",
            PrimaryMetric: _tileRecordingCount > 0 ? $"{_tileRecordingCount} {LumuiLocale.T(_tileRecordingCount == 1 ? "clip" : "clips")}" : LumuiLocale.T("Voice notes"),
            SecondaryLine: "48 kHz WAV",
            TertiaryLine: LumuiLocale.T("Studio mic"),
            BadgeText: _tileRecordingCount > 0 ? _tileRecordingCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Microphone,
            IsActive: _tileRecordingCount > 0));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "camera",
            DisplayName: "Camera",
            PrimaryMetric: "20 MP",
            SecondaryLine: _tilePhotoCount > 0 ? $"{_tilePhotoCount} {LumuiLocale.T(_tilePhotoCount == 1 ? "capture" : "captures")}" : LumuiLocale.T("Dual lens"),
            TertiaryLine: LumuiLocale.T("Pro Camera"),
            BadgeText: String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Camera,
            IsActive: false));

        String brHost = LumosUrlHelper.FormatDisplayAddress(_tileBrowserUrl, "google.nl");
        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "browser",
            DisplayName: "Browser",
            PrimaryMetric: String.IsNullOrWhiteSpace(_tileBrowserTitle) ? brHost : _tileBrowserTitle,
            SecondaryLine: brHost,
            TertiaryLine: LumuiLocale.T("Web"),
            BadgeText: String.Empty,
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Globe,
            IsActive: false));

        LumuiLiveDataHub.Publish(new LumuiLiveCardData(
            AppId: "settings",
            DisplayName: "Settings",
            PrimaryMetric: $"{_batteryPct}%",
            SecondaryLine: _wifiOn ? LumuiLocale.T("Wi-Fi connected") : LumuiLocale.T("Offline"),
            TertiaryLine: batState,
            BadgeText: $"{_batteryPct}%",
            PrimaryGlyph: LumuiDesignTokens.Glyphs.Gear,
            IsActive: _wifiOn));
    }

    private StartLiveTileModel BuildUnifiedTileModel(String appId, String appName, StartTileSize size, LiteTheme th)
    {
        if (LumuiLiveDataHub.Get("weather") is null)
        {
            PublishUnifiedLiveCards();
        }

        LumuiLiveCardData? liveCard = LumuiLiveDataHub.Get(appId);
        UInt32 brand = LiteUiPrimitives.BrandColorForApp(appId, th.Accent);
        Int32 glyph = LiteUiPrimitives.IconForApp(appId);
        DateTime now = LumosClockSettings.GetLocalNow();

        switch (appId)
        {
            case "calendar":
            {
                RgbaImage? customPhoto = ResolveCustomTilePhoto(appId, size, th, bakeTopScrim: true);
                RgbaImage? calPhoto = customPhoto ?? (size == StartTileSize.Hero
                    ? (th.IsDark ? _heroDarkImg : _heroLightImg)
                    : (_heroDarkImg ?? _heroLightImg));

                CalendarMeeting? next = _tileNextMeeting;
                String todayKey = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                String tomorrowKey = now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                String fullDate = LumosClockSettings.FormatDate(now);
                String shortDate = now.ToString("ddd, MMM d", CultureInfo.InvariantCulture);

                String eyebrow;
                String head1;
                String head2 = String.Empty;
                String heroSub;
                String secondaryLine;
                String? linkUrl = null;

                if (next is not null)
                {
                    String timeLabel;
                    if (next.DateKey == todayKey)
                    {
                        timeLabel = String.IsNullOrWhiteSpace(next.Time) ? "All day" : next.Time;
                    }
                    else
                    {
                        String dayPrefix = next.DateKey == tomorrowKey ? "Tomorrow" : next.DateKey;
                        timeLabel = String.IsNullOrWhiteSpace(next.Time)
                            ? $"{dayPrefix} · All day"
                            : $"{dayPrefix} · {next.Time}";
                    }

                    eyebrow = $"{fullDate}  ·  {timeLabel}";
                    SplitHeroHeadline(next.Title, out head1, out head2);
                    heroSub = !String.IsNullOrWhiteSpace(next.Description)
                        ? next.Description
                        : (!String.IsNullOrWhiteSpace(next.Url)
                            ? LumosUrlHelper.FormatDisplayAddress(next.Url, next.Url)
                            : "Open Calendar");
                    secondaryLine = String.IsNullOrWhiteSpace(next.Time)
                        ? next.Title
                        : $"{next.Time} · {next.Title}";
                    linkUrl = String.IsNullOrWhiteSpace(next.Url) ? null : next.Url;
                }
                else
                {
                    eyebrow = fullDate;
                    head1 = "Clear";
                    head2 = "schedule";
                    heroSub = "No upcoming meetings";
                    secondaryLine = "No upcoming meetings";
                }

                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Calendar",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: calPhoto,
                    HeroEyebrow: eyebrow,
                    HeroHeadline1: head1,
                    HeroHeadline2: head2,
                    HeroSubtitle: heroSub,
                    PrimaryLine: size == StartTileSize.Wide ? fullDate : shortDate,
                    SecondaryLine: secondaryLine,
                    CompactBadge: now.Day.ToString(CultureInfo.InvariantCulture),
                    ActionLinkUrl: linkUrl,
                    CustomPhotoApplied: customPhoto is not null);
            }

            case "photos":
            {
                RgbaImage? photo = size == StartTileSize.Hero
                    ? (_photosHeroImg ?? _photosTileImg)
                    : (_photosTileImg ?? _photosHeroImg);
                String primary = _tilePhotoCount > 0
                    ? $"{_tilePhotoCount} photo{(_tilePhotoCount == 1 ? String.Empty : "s")} saved"
                    : "Recent moments";
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: T("photos", "Photos"),
                    Glyph: glyph,
                    BrandPrimary: FramebufferCanvas.Hex(0x8C6B3F),
                    Photo: photo,
                    HeroEyebrow: "GALLERY",
                    HeroHeadline1: T("photos", "Photos"),
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: primary,
                    PrimaryLine: primary,
                    SecondaryLine: String.Empty,
                    CompactBadge: _tilePhotoCount > 0 ? _tilePhotoCount.ToString(CultureInfo.InvariantCulture) : String.Empty);
            }

            case "music":
            {
                String mHead = liveCard is not null && !String.IsNullOrWhiteSpace(liveCard.PrimaryMetric) ? liveCard.PrimaryMetric : _nowPlayingTitle;
                String mSub = liveCard is not null && !String.IsNullOrWhiteSpace(liveCard.SecondaryLine) ? liveCard.SecondaryLine : (_nowPlayingActive ? "Now playing" : "Your soundtrack");
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: T("music", "Music"),
                    Glyph: liveCard?.PrimaryGlyph ?? glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: _nowPlayingActive ? "NOW PLAYING" : "YOUR SOUNDTRACK",
                    HeroHeadline1: mHead,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: mSub,
                    PrimaryLine: mSub,
                    SecondaryLine: $"{mHead} ↗",
                    CompactBadge: _nowPlayingActive ? "▶" : String.Empty);
            }

            case "video":
            {
                String vHead = liveCard is not null && !String.IsNullOrWhiteSpace(liveCard.PrimaryMetric) ? liveCard.PrimaryMetric : LumuiLocale.T("Media Library");
                String vSub = liveCard is not null && !String.IsNullOrWhiteSpace(liveCard.SecondaryLine) ? liveCard.SecondaryLine : LumuiLocale.T("Watch videos and play music");
                String vMeta = liveCard is not null && !String.IsNullOrWhiteSpace(liveCard.TertiaryLine) ? liveCard.TertiaryLine : LumuiLocale.T("Tap to open");
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: T("video", "Video"),
                    Glyph: liveCard?.PrimaryGlyph ?? glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "VIDEO",
                    HeroHeadline1: vHead,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: vSub,
                    PrimaryLine: vHead,
                    SecondaryLine: vMeta,
                    CompactBadge: _nowPlayingActive ? "▶" : String.Empty);
            }

            case "weather":
            {
                Boolean hasTemp = liveCard?.IsActive == true || !String.IsNullOrEmpty(_tileWeatherTemp);
                String wxCity = !String.IsNullOrWhiteSpace(liveCard?.BadgeText) ? liveCard.BadgeText : _tileWeatherCity;
                String wxTemp = !String.IsNullOrWhiteSpace(liveCard?.PrimaryMetric) && liveCard.PrimaryMetric != "--°" ? liveCard.PrimaryMetric : _tileWeatherTemp;
                String wxCond = !String.IsNullOrWhiteSpace(liveCard?.SecondaryLine) ? liveCard.SecondaryLine : _tileWeatherCond;
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Weather",
                    Glyph: liveCard?.PrimaryGlyph ?? _tileWeatherGlyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: LumuiText.Eyebrow(wxCity),
                    HeroHeadline1: hasTemp ? wxTemp : wxCity,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: hasTemp ? wxCond : "Live forecast",
                    PrimaryLine: hasTemp ? $"{wxTemp} · {wxCond}" : wxCity,
                    SecondaryLine: hasTemp ? wxCity : "Live forecast",
                    CompactBadge: hasTemp ? wxTemp : String.Empty);
            }

            case "clock":
            {
                String timeStr = LumosClockSettings.FormatTime(now);
                String dateShort = now.ToString("ddd, MMM d", CultureInfo.InvariantCulture);
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Clock",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "LOCAL TIME",
                    HeroHeadline1: timeStr,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: dateShort,
                    PrimaryLine: timeStr,
                    SecondaryLine: dateShort,
                    CompactBadge: timeStr);
            }

            case "camera":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Camera",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "PRO CAMERA",
                    HeroHeadline1: "20 MP",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: _tilePhotoCount > 0 ? $"{_tilePhotoCount} capture{(_tilePhotoCount == 1 ? String.Empty : "s")}" : "Dual lens viewfinder",
                    PrimaryLine: _tilePhotoCount > 0 ? $"{_tilePhotoCount} capture{(_tilePhotoCount == 1 ? String.Empty : "s")}" : "Dual lens",
                    SecondaryLine: "20 MP Pro Camera",
                    CompactBadge: String.Empty);

            case "maps":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Maps",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "EXPLORE",
                    HeroHeadline1: _tileMapCity,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: _tileMapPinCount > 0 ? $"{_tileMapPinCount} saved place{(_tileMapPinCount == 1 ? String.Empty : "s")}" : "OpenStreetMap",
                    PrimaryLine: _tileMapCity,
                    SecondaryLine: _tileMapPinCount > 0 ? $"{_tileMapPinCount} saved place{(_tileMapPinCount == 1 ? String.Empty : "s")}" : "OpenStreetMap",
                    CompactBadge: String.Empty);

            case "recorder":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Recorder",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "STUDIO MIC",
                    HeroHeadline1: _tileRecordingCount > 0 ? $"{_tileRecordingCount} clip{(_tileRecordingCount == 1 ? String.Empty : "s")}" : "Voice notes",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "48 kHz WAV",
                    PrimaryLine: _tileRecordingCount > 0 ? $"{_tileRecordingCount} recording{(_tileRecordingCount == 1 ? String.Empty : "s")}" : "Voice notes",
                    SecondaryLine: "48 kHz WAV",
                    CompactBadge: _tileRecordingCount > 0 ? _tileRecordingCount.ToString(CultureInfo.InvariantCulture) : String.Empty);

            case "compass":
            {
                HardwareSensorsSnapshot snap = LumosHardwareSensors.GetCachedSnapshotOrDefault();
                Int32 degInt = snap.HasMag ? (((Int32)Math.Round(snap.HeadingDegrees) % 360) + 360) % 360 : 0;
                String card = snap.HasMag ? LumosHardwareSensors.DegreesToCardinal(degInt) : "N";
                String cardFull = card switch
                {
                    "N" => "North",
                    "NE" => "Northeast",
                    "E" => "East",
                    "SE" => "Southeast",
                    "S" => "South",
                    "SW" => "Southwest",
                    "W" => "West",
                    "NW" => "Northwest",
                    _ => "North"
                };
                String deg = $"{degInt}° {card}";
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Compass",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: snap.HasMag ? "LIVE HEADING" : "COMPASS",
                    HeroHeadline1: deg,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: snap.HasMag ? $"{cardFull} · {snap.MagFieldUt:F0} µT" : "Magnetic north",
                    PrimaryLine: deg,
                    SecondaryLine: snap.HasMag ? $"{cardFull} · {snap.MagFieldUt:F0} µT" : cardFull,
                    CompactBadge: $"{degInt}°");
            }

            case "settings":
            {
                String sub = _batterySaver ? $"Battery saver · {_batteryPct}%" : $"{_batteryPct}% battery";
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Settings",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "SYSTEM",
                    HeroHeadline1: $"{_batteryPct}%",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: sub,
                    PrimaryLine: "System",
                    SecondaryLine: sub,
                    CompactBadge: $"{_batteryPct}%");
            }

            case "tasks":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Tasks",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "TO-DO",
                    HeroHeadline1: _tileTaskOpenCount > 0 ? $"{_tileTaskOpenCount} open" : "All clear",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: _tileTaskOpenCount > 0 ? "Pending tasks" : "Tap to add a task",
                    PrimaryLine: _tileTaskOpenCount > 0 ? $"{_tileTaskOpenCount} open" : "All clear",
                    SecondaryLine: _tileTaskOpenCount > 0 ? "Pending tasks" : "To-do list",
                    CompactBadge: _tileTaskOpenCount > 0 ? _tileTaskOpenCount.ToString(CultureInfo.InvariantCulture) : String.Empty);

            case "notes":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Notes",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "NOTEBOOK",
                    HeroHeadline1: _tileNoteCount > 0 ? $"{_tileNoteCount} note{(_tileNoteCount == 1 ? String.Empty : "s")}" : "Quick note",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Plain text drafts",
                    PrimaryLine: _tileNoteCount > 0 ? $"{_tileNoteCount} note{(_tileNoteCount == 1 ? String.Empty : "s")}" : "Quick note",
                    SecondaryLine: "Plain text drafts",
                    CompactBadge: _tileNoteCount > 0 ? _tileNoteCount.ToString(CultureInfo.InvariantCulture) : String.Empty);

            case "people":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "People",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "CONTACTS",
                    HeroHeadline1: _tilePeopleCount > 0 ? $"{_tilePeopleCount} people" : "Address book",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Favorites & contacts",
                    PrimaryLine: _tilePeopleCount > 0 ? $"{_tilePeopleCount} people" : "Address book",
                    SecondaryLine: "Favorites & contacts",
                    CompactBadge: _tilePeopleCount > 0 ? _tilePeopleCount.ToString(CultureInfo.InvariantCulture) : String.Empty);

            case "radio":
            {
                String freqText = _tileFmFreqMhz.ToString("0.0", CultureInfo.InvariantCulture);
                String statusSub = _tileFmPoweredOn
                    ? (!String.IsNullOrWhiteSpace(_tileFmRds)
                        ? $"On air · {_tileFmRds}"
                        : $"On air · {LumosAlsaAudioEngine.GetActiveOutputShortLabel()}")
                    : (_tileFmHeadset ? "Headset antenna ready" : "FM tuner · 87.5-108");
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "FM Radio",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: _tileFmPoweredOn ? "ON AIR" : "FM TUNER",
                    HeroHeadline1: $"{freqText} MHz",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: statusSub,
                    PrimaryLine: $"{freqText} MHz",
                    SecondaryLine: statusSub,
                    CompactBadge: freqText);
            }

            case "battery":
            {
                UInt32 batPrimary = _batteryPct <= 15
                    ? FramebufferCanvas.Hex(0xC22836)
                    : (_batterySaver || _batteryPct <= 25 ? FramebufferCanvas.Hex(0xC86B14) : brand);
                String stateLabel = _batteryCharging
                    ? "Charging"
                    : (_batterySaver ? "Battery saver" : "On battery");
                String voltSub = _batteryMv > 0 ? $"{_batteryMv / 1000.0:F2}V" : stateLabel;
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Battery",
                    Glyph: glyph,
                    BrandPrimary: batPrimary,
                    Photo: null,
                    HeroEyebrow: stateLabel.ToUpperInvariant(),
                    HeroHeadline1: $"{_batteryPct}%",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: _batteryMv > 0 ? $"{stateLabel} · {voltSub}" : stateLabel,
                    PrimaryLine: $"{_batteryPct}% · {stateLabel}",
                    SecondaryLine: _batteryMv > 0 ? voltSub : String.Empty,
                    CompactBadge: $"{_batteryPct}%");
            }

            case "browser":
            {
                StartTilePrefs? brPrefs = LumosTilePrefsStore.Get("browser");
                Boolean hasMonitor = brPrefs is not null && !String.IsNullOrWhiteSpace(brPrefs.WebUrl);
                String activeUrl = hasMonitor ? brPrefs!.WebUrl : _tileBrowserUrl;
                Int32 targetPx = size == StartTileSize.Hero ? _fb.Sc(400) : (size == StartTileSize.Wide ? _fb.Sc(380) : _fb.Sc(220));
                RgbaImage? webPhoto = LoadWebTilePreview("browser", targetPx, targetPx)
                    ?? ResolveCustomTilePhoto(appId, size, th, bakeTopScrim: true)
                    ?? _tileBrowserPreviewImg;
                String host = LumosUrlHelper.FormatDisplayAddress(activeUrl, "google.nl");
                String head = hasMonitor
                    ? host
                    : (String.IsNullOrWhiteSpace(_tileBrowserTitle) ? host : _tileBrowserTitle);
                if (head.Length > 26) head = head[..26].Trim();
                String statusLbl = hasMonitor ? _webTileRefresher.GetStatusLabel("browser") : String.Empty;
                String sub = hasMonitor
                    ? statusLbl
                    : (_tileBrowserTabCount > 1 ? $"{host} · {_tileBrowserTabCount} tabs" : host);
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Browser",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: webPhoto,
                    HeroEyebrow: "WEB",
                    HeroHeadline1: head,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: String.IsNullOrEmpty(sub) ? host : sub,
                    PrimaryLine: head,
                    SecondaryLine: String.Equals(head, sub, StringComparison.OrdinalIgnoreCase) ? String.Empty : sub,
                    CompactBadge: !hasMonitor && _tileBrowserTabCount > 1 ? _tileBrowserTabCount.ToString(CultureInfo.InvariantCulture) : String.Empty,
                    CustomPhotoApplied: webPhoto is not null);
            }

            case "files":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Files",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "STORAGE",
                    HeroHeadline1: "/data/lumos",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Local files & media",
                    PrimaryLine: "Local storage",
                    SecondaryLine: "Files & media",
                    CompactBadge: String.Empty);

            case "calculator":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Calculator",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "SCIENTIFIC",
                    HeroHeadline1: "Calculator",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Standard · Scientific · Units",
                    PrimaryLine: "Math & units",
                    SecondaryLine: "Standard · Scientific",
                    CompactBadge: String.Empty);

            case "terminal":
                return new StartLiveTileModel(
                    AppId: appId,
                    Title: "Terminal",
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "SHELL",
                    HeroHeadline1: "Terminal",
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Interactive shell",
                    PrimaryLine: "Interactive shell",
                    SecondaryLine: "Linux",
                    CompactBadge: String.Empty);

            default:
                if (LumosPinnedSitesStore.Find(appId) is { } pinnedSite)
                {
                    StartTilePrefs? sitePrefs = LumosTilePrefsStore.Get(appId);
                    String monUrl = (sitePrefs is not null && !String.IsNullOrWhiteSpace(sitePrefs.WebUrl)) ? sitePrefs.WebUrl : pinnedSite.Url;
                    Int32 targetPx = size == StartTileSize.Hero ? _fb.Sc(400) : (size == StartTileSize.Wide ? _fb.Sc(380) : _fb.Sc(220));
                    RgbaImage? siteSnap = LoadWebTilePreview(appId, targetPx, targetPx);
                    String host = LumosUrlHelper.FormatDisplayAddress(monUrl, pinnedSite.Title);
                    String st = _webTileRefresher.GetStatusLabel(appId);
                    return new StartLiveTileModel(
                        AppId: appId,
                        Title: pinnedSite.Title,
                        Glyph: LumuiDesignTokens.Glyphs.Globe,
                        BrandPrimary: FramebufferCanvas.Hex(0x0F6E8C),
                        Photo: siteSnap,
                        HeroEyebrow: "PINNED SITE",
                        HeroHeadline1: pinnedSite.Title,
                        HeroHeadline2: String.Empty,
                        HeroSubtitle: String.IsNullOrEmpty(st) ? host : $"{host} · {st}",
                        PrimaryLine: host,
                        SecondaryLine: st,
                        CompactBadge: String.Empty,
                        CustomPhotoApplied: siteSnap is not null);
                }

                return new StartLiveTileModel(
                    AppId: appId,
                    Title: appName,
                    Glyph: glyph,
                    BrandPrimary: brand,
                    Photo: null,
                    HeroEyebrow: "APP",
                    HeroHeadline1: appName,
                    HeroHeadline2: String.Empty,
                    HeroSubtitle: "Open app",
                    PrimaryLine: "Open app",
                    SecondaryLine: String.Empty,
                    CompactBadge: String.Empty);
        }
    }

    private static void SplitHeroHeadline(String title, out String line1, out String line2)
    {
        String clean = title.Trim();
        line2 = String.Empty;
        if (clean.Length <= 15 || !clean.Contains(' '))
        {
            line1 = clean;
            return;
        }

        Int32 mid = clean.Length / 2;
        Int32 bestSplit = -1;
        Int32 bestDist = Int32.MaxValue;
        for (Int32 i = 1; i < clean.Length - 1; i++)
        {
            if (clean[i] == ' ')
            {
                Int32 d = Math.Abs(i - mid);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestSplit = i;
                }
            }
        }

        if (bestSplit > 0)
        {
            line1 = clean[..bestSplit].Trim();
            line2 = clean[(bestSplit + 1)..].Trim();
        }
        else
        {
            line1 = clean;
        }
    }

    private void RenderStartTile(StartTileEntry tile, StartTileRect r, LiteTheme th, Int32 barH, Int32 pad, Int32 fw, Boolean editMode, Boolean isSelected, Boolean isPressed = false)
    {
        RefreshLiveTileMetricsIfStale();

        // Subtle tactile press-in feedback while finger rests on a tile
        if (isPressed && r.W > _fb.Sc(20) && r.H > _fb.Sc(20))
        {
            Int32 pi = Math.Max(2, _fb.Sc(2.5f));
            r = new StartTileRect(r.X + pi, r.Y + pi, r.W - (pi * 2), r.H - (pi * 2));
        }

        String appId = tile.AppId.ToLowerInvariant();
        String appName = ResolveAppDisplayName(appId);
        UInt32 titleCol = LumuiDesignTokens.StartTile.TitleColor;
        UInt32 primaryCol = LumuiDesignTokens.StartTile.PrimaryColor;
        UInt32 eyebrowCol = LumuiDesignTokens.StartTile.EyebrowColor;
        UInt32 secondaryCol = LumuiDesignTokens.StartTile.SecondaryColor;

        StartLiveTileModel model = BuildUnifiedTileModel(appId, appName, tile.Size, th);
        // Allow ANY tile (Music, Photos, Notes, etc.) to render user-chosen custom background photo(s) from Tile Settings!
        if (!model.CustomPhotoApplied && appId is not "calendar" and not "browser")
        {
            RgbaImage? userPhoto = ResolveCustomTilePhoto(appId, tile.Size, th, bakeTopScrim: true);
            if (userPhoto is not null)
            {
                model = model with { Photo = userPhoto, CustomPhotoApplied = true };
            }
        }

        // =====================================================================
        // STAGE 1: GENERIC LUMUI BACKDROP (Full-bleed photography OR clean flat solid editorial fill!)
        // Every tile on every page shares the exact same refined Page 1 aesthetic.
        // =====================================================================
        Int32 availH = _fb.Height - NavBarHeight;
        Int32 clipX0 = Math.Max(0, r.X);
        Int32 clipX1 = Math.Min(_fb.Width, r.X + r.W);
        Int32 clipY0 = Math.Max(barH, r.Y);
        Int32 clipY1 = Math.Min(availH, r.Y + r.H);
        if (clipX1 <= clipX0 || clipY1 <= clipY0) return;
        _fb.SetClip(_fb.TransformX + clipX0, _fb.TransformY + clipY0, _fb.TransformX + clipX1, _fb.TransformY + clipY1);
        if (model.Photo is not null)
        {
            _fb.BlitScaledFill(model.Photo, r.X, r.Y, r.W, r.H);
            if (tile.Size == StartTileSize.Small)
            {
                _fb.FillVGradAlpha(r.X, r.Y + (r.H / 3), r.W, r.H - (r.H / 3), FramebufferCanvas.Rgba(10, 12, 16, 20), FramebufferCanvas.Rgba(10, 12, 16, 195));
            }
            else if (tile.Size == StartTileSize.Wide && appId == "photos")
            {
                _fb.FillVGradAlpha(r.X, r.Y, r.W, _fb.Sc(52), FramebufferCanvas.Rgba(12, 12, 16, 125), FramebufferCanvas.Rgba(12, 12, 16, 0));
                _fb.FillVGradAlpha(r.X, r.Y + r.H - _fb.Sc(64), r.W, _fb.Sc(64), FramebufferCanvas.Rgba(12, 12, 16, 0), FramebufferCanvas.Rgba(12, 12, 16, 205));
            }
        }
        else
        {
            RgbaImage? mosaicWall = GetMosaicParallaxWallpaper(_fb.Width, _fb.Height);
            if (mosaicWall is not null && !IsMosaicOpaqueLiveTile(appId, tile.Size))
            {
                // Iconic parallax cutout tile window: normal tiles reveal the exact overlapping slice of the Start wallpaper
                // while gaps/gutters between tiles remain solid background (th.Bg).
                Int32 maxParallax = Math.Max(0, mosaicWall.Height - _fb.Height);
                Int32 parallaxY = -Math.Clamp((Int32)MathF.Round(_startScrollPx * 0.42f), 0, maxParallax);
                _fb.BlitOpaque(mosaicWall, 0, parallaxY);
                _fb.FillVGradAlpha(r.X, r.Y, r.W, r.H, FramebufferCanvas.Rgba(8, 10, 14, 30), FramebufferCanvas.Rgba(8, 10, 14, 122));
            }
            else
            {
                _fb.FillRect(r.X, r.Y, r.W, r.H, model.BrandPrimary);
            }

            if (tile.Size != StartTileSize.Small)
            {
                RenderLiveTileArtwork(appId, tile.Size, r, th);
            }
        }

        // =====================================================================
        // STAGE 2: UNIFIED GENERIC LUMUI TYPOGRAPHY (Identical font, size, color across ALL tiles!)
        // - Top-left ALWAYS shows the app name (including Calendar!)
        // - Top-right shows the app icon (never occluded when WP7 right gutter is active!)
        // - Bottom-left shows the unified LUMUI editorial hierarchy (Calendar places its date here!)
        // =====================================================================
        Int32 inset = _fb.Sc(LumuiDesignTokens.StartTile.InsetDp);
        Int32 glyphFont = appId == "music" ? 4 : 3;
        Boolean overlapsTopRightOverlay = !StartLayout.ReserveRightGutter &&
                                          r.Y <= barH + _fb.Sc(48) &&
                                          (r.X + r.W) >= (_fb.Width - _fb.Sc(88));

        if (tile.Size == StartTileSize.Small)
        {
            if (!String.IsNullOrEmpty(model.CompactBadge))
            {
                Int32 badgePx = model.CompactBadge.Length <= 2 ? _fb.Sc(24) : (model.CompactBadge.Length <= 4 ? _fb.Sc(18) : _fb.Sc(15));
                Int32 bw = _fb.MeasureText(model.CompactBadge, badgePx, LumuiDesignTokens.StartTile.SmallValueFont);
                _fb.DrawText(r.X + Math.Max(_fb.Sc(4), (r.W - bw) / 2), r.Y + (r.H / 2) + _fb.Sc(4), model.CompactBadge, badgePx, LumuiDesignTokens.StartTile.SmallValueFont, primaryCol, r.W - _fb.Sc(8));
            }
            else
            {
                _fb.DrawGlyphCentered(r.X + (r.W / 2), r.Y + (r.H / 2) - _fb.Sc(6), model.Glyph, _fb.Sc(21), glyphFont, primaryCol);
            }

            String shortLbl = model.Title.Length > 10 ? model.Title[..10] : model.Title;
            Int32 sw = _fb.MeasureText(shortLbl, _fb.Sc(LumuiDesignTokens.StartTile.SmallLabelDp), LumuiDesignTokens.StartTile.SmallLabelFont);
            _fb.DrawText(r.X + Math.Max(_fb.Sc(4), (r.W - sw) / 2), r.Y + r.H - _fb.Sc(8), shortLbl, _fb.Sc(LumuiDesignTokens.StartTile.SmallLabelDp), LumuiDesignTokens.StartTile.SmallLabelFont, titleCol, r.W - _fb.Sc(8));
        }
        else if (tile.Size == StartTileSize.Hero)
        {
            Int32 hPad = Math.Max(pad, inset);
            Int32 maxW = r.W - (hPad * 2);

            // Top-left: ALWAYS the app name using canonical LUMUI StartTile title token!
            Int32 titleRightGuard = overlapsTopRightOverlay ? _fb.Sc(68) : _fb.Sc(46);
            _fb.DrawText(
                r.X + hPad,
                r.Y + _fb.Sc(LumuiDesignTokens.StartTile.TitleBaselineDp + 4.0f),
                model.Title,
                _fb.Sc(LumuiDesignTokens.StartTile.TitleDp),
                LumuiDesignTokens.StartTile.TitleFont,
                titleCol,
                Math.Max(_fb.Sc(80), r.W - hPad - titleRightGuard));

            if (!overlapsTopRightOverlay)
            {
                _fb.DrawGlyphCentered(
                    r.X + r.W - _fb.Sc(24),
                    r.Y + _fb.Sc(26),
                    model.Glyph,
                    _fb.Sc(LumuiDesignTokens.StartTile.GlyphDp),
                    glyphFont,
                    titleCol);
            }

            // Bottom-left: unified LUMUI Hero editorial stack (eyebrow/date -> headline -> subtitle)
            Boolean twoLineHead = !String.IsNullOrEmpty(model.HeroHeadline2);
            Int32 storyY = r.Y + r.H - _fb.Sc(twoLineHead ? 128 : 96);
            if (!String.IsNullOrEmpty(model.HeroEyebrow))
            {
                _fb.DrawText(
                    r.X + hPad,
                    storyY,
                    model.HeroEyebrow,
                    _fb.Sc(LumuiDesignTokens.StartTile.HeroEyebrowDp),
                    LumuiDesignTokens.StartTile.HeroEyebrowFont,
                    eyebrowCol,
                    maxW);
            }

            _fb.DrawText(
                r.X + hPad,
                storyY + _fb.Sc(38),
                model.HeroHeadline1,
                _fb.Sc(LumuiDesignTokens.StartTile.HeroHeadlineDp),
                LumuiDesignTokens.StartTile.HeroHeadlineFont,
                primaryCol,
                maxW);
            if (twoLineHead)
            {
                _fb.DrawText(
                    r.X + hPad,
                    storyY + _fb.Sc(74),
                    model.HeroHeadline2,
                    _fb.Sc(LumuiDesignTokens.StartTile.HeroHeadlineDp),
                    LumuiDesignTokens.StartTile.HeroHeadlineFont,
                    primaryCol,
                    maxW);
            }

            Int32 subIndent = (isSelected && !_draggingStartTile) ? _fb.Sc(46) : 0;
            String subLine = !String.IsNullOrEmpty(model.ActionLinkUrl) ? $"{model.HeroSubtitle}  ›" : model.HeroSubtitle;
            _fb.DrawText(
                r.X + hPad + subIndent,
                r.Y + r.H - _fb.Sc(18),
                subLine,
                _fb.Sc(LumuiDesignTokens.StartTile.HeroSubtitleDp),
                LumuiDesignTokens.StartTile.HeroSubtitleFont,
                secondaryCol,
                Math.Max(_fb.Sc(80), maxW - (subIndent * 2)));
        }
        else
        {
            // Mosaic Medium (2x2) & Wide (4x2) Tile Anatomy:
            // - Consistent bottom-left App Name (13.5dp regular white) across EVERY tile on the Start grid.
            // - Photo tiles (Photos, Browser web-snap, custom photo) let photography breathe cleanly with bottom scrim.
            // - Live Tiles (Compass, FM Radio, Clock, Weather, Battery, Calendar solid, Music playing) show bold,
            //   uncluttered live visuals & ExtraLight numerals in the center/upper canvas + optional bottom-right readout.
            // - Iconic App Tiles (Calculator, Camera, Files, Settings, Maps, Notes, Music idle, Browser solid, etc.)
            //   feature one large, crisp, centered white glyph with zero marketing filler subtitles!
            Int32 wpInset = _fb.Sc(11);
            Int32 maxW = r.W - (wpInset * 2);
            Int32 labelPx = _fb.Sc(13.5f);
            Int32 labelBaseY = r.Y + r.H - _fb.Sc(12);
            Boolean isLiveSolid = model.Photo is null &&
                (appId is "compass" or "radio" or "clock" or "weather" or "battery" or "calendar" ||
                 (appId == "music" && _nowPlayingActive));

            if (model.Photo is not null)
            {
                // Clean bottom legibility scrim over photography (Photos, Browser web preview, custom tile photo)
                Int32 scrimH = Math.Max(_fb.Sc(46), (r.H * 36) / 100);
                _fb.FillVGradAlpha(r.X, r.Y + r.H - scrimH, r.W, scrimH, FramebufferCanvas.Rgba(10, 12, 16, 0), FramebufferCanvas.Rgba(10, 12, 16, 175));
                _fb.DrawText(r.X + wpInset, labelBaseY, model.Title, labelPx, 0, titleCol, maxW);
            }
            else if (isLiveSolid)
            {
                // Live artwork already rendered in Stage 1; align bottom-left app title + optional crisp bottom-right live readout
                String rightStat = appId switch
                {
                    "compass" => model.CompactBadge,
                    "clock"   => LumosClockSettings.GetLocalNow().ToString("HH:mm", CultureInfo.InvariantCulture),
                    "battery" => _batteryCharging ? "Charging" : String.Empty,
                    _         => String.Empty
                };

                Int32 titleMaxW = maxW;
                if (!String.IsNullOrEmpty(rightStat))
                {
                    Int32 statPx = _fb.Sc(13.0f);
                    Int32 sw = _fb.MeasureText(rightStat, statPx, 1);
                    Int32 titleW = _fb.MeasureText(model.Title, labelPx, 0);
                    if (titleW + sw + _fb.Sc(10) <= maxW)
                    {
                        _fb.DrawText(r.X + r.W - wpInset - sw, labelBaseY, rightStat, statPx, 1, FramebufferCanvas.Rgba(255, 255, 255, 232), sw + 4);
                        titleMaxW = Math.Max(_fb.Sc(44), maxW - sw - _fb.Sc(10));
                    }
                }

                _fb.DrawText(r.X + wpInset, labelBaseY, model.Title, labelPx, 0, titleCol, titleMaxW);
            }
            else
            {
                // Classic Iconic Mosaic Tile: bold centered white glyph + crisp bottom-left app title
                Int32 iconDp = tile.Size == StartTileSize.Wide ? 48 : 44;
                Int32 iconCx = r.X + (r.W / 2);
                Int32 iconCy = r.Y + ((r.H * 43) / 100);
                _fb.DrawGlyphCentered(iconCx, iconCy, model.Glyph, _fb.Sc(iconDp), glyphFont, primaryCol);

                // Optional live count badge (ONLY when real user data exists — zero filler text!)
                String rightBadge = appId switch
                {
                    "tasks"  => model.CompactBadge,
                    "people" => model.CompactBadge,
                    "notes"  => model.CompactBadge,
                    "maps"   => !String.IsNullOrWhiteSpace(model.PrimaryLine) && !model.PrimaryLine.Equals("Offline maps", StringComparison.OrdinalIgnoreCase) ? model.PrimaryLine : String.Empty,
                    _        => String.Empty
                };

                Int32 titleMaxW = maxW;
                if (!String.IsNullOrEmpty(rightBadge))
                {
                    Int32 badgePx = _fb.Sc(12.5f);
                    Int32 bw = _fb.MeasureText(rightBadge, badgePx, 0);
                    Int32 tw = _fb.MeasureText(model.Title, labelPx, 0);
                    if (tw + bw + _fb.Sc(10) <= maxW)
                    {
                        _fb.DrawText(r.X + r.W - wpInset - bw, labelBaseY, rightBadge, badgePx, 0, FramebufferCanvas.Rgba(255, 255, 255, 200), bw + 4);
                        titleMaxW = Math.Max(_fb.Sc(44), maxW - bw - _fb.Sc(10));
                    }
                }

                _fb.DrawText(r.X + wpInset, labelBaseY, model.Title, labelPx, 0, titleCol, titleMaxW);
            }
        }

        _fb.ResetClip();

        if (!editMode)
        {
            // Full visible tile hitbox launches the app; on Calendar with a meeting URL, tapping the bottom link band opens that URL in Browser!
            LiteUiPrimitives.AddHit(_fb, _hits, r.X, clipY0, r.W, clipY1 - clipY0, LiteAction.LaunchApp, 0, appId);
            if (appId == "calendar" && tile.Size != StartTileSize.Small && !String.IsNullOrEmpty(model.ActionLinkUrl))
            {
                Int32 linkBandH = _fb.Sc(36);
                Int32 linkY0 = Math.Max(clipY0, r.Y + r.H - linkBandH);
                if (clipY1 > linkY0)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, r.X, linkY0, r.W, clipY1 - linkY0, LiteAction.LaunchApp, 0, $"browser:{LumosUrlHelper.NormalizeUserInputToUrl(model.ActionLinkUrl)}");
                }
            }
        }

        if (LumosPresentationRegistry.Current.ShowTileBorders)
        {
            _fb.StrokeRect(r.X, r.Y, r.W, r.H, Math.Max(1, _fb.Sc(1.0f)), FramebufferCanvas.Rgba(255, 255, 255, 58));
        }

        _fb.ResetClip();
    }

    private void ApplyShowcaseStartLayout(Boolean forDesktop)
    {
        if (forDesktop)
        {
            StartLayout.ReplaceInMemoryForSnapshot(
            [
                new StartTileEntry("calendar", 0, 0, StartTileSize.Hero),
                new StartTileEntry("photos", 0, 4, StartTileSize.Wide),
                new StartTileEntry("weather", 0, 6, StartTileSize.Wide),
                new StartTileEntry("messenger", 0, 8, StartTileSize.Medium),
                new StartTileEntry("mail", 2, 8, StartTileSize.Medium),
                new StartTileEntry("browser", 0, 10, StartTileSize.Wide),
                new StartTileEntry("video", 0, 12, StartTileSize.Medium),
                new StartTileEntry("music", 2, 12, StartTileSize.Medium),
                new StartTileEntry("maps", 0, 14, StartTileSize.Small),
                new StartTileEntry("notes", 1, 14, StartTileSize.Small),
                new StartTileEntry("files", 2, 14, StartTileSize.Small),
                new StartTileEntry("settings", 3, 14, StartTileSize.Small)
            ]);
            return;
        }

        StartLayout.ReplaceInMemoryForSnapshot(
        [
            new StartTileEntry("calendar", 0, 0, StartTileSize.Hero),
            new StartTileEntry("photos", 0, 4, StartTileSize.Medium),
            new StartTileEntry("weather", 2, 4, StartTileSize.Medium),
            new StartTileEntry("messenger", 0, 6, StartTileSize.Wide),
            new StartTileEntry("mail", 0, 8, StartTileSize.Medium),
            new StartTileEntry("video", 2, 8, StartTileSize.Small),
            new StartTileEntry("music", 3, 8, StartTileSize.Small),
            new StartTileEntry("maps", 2, 9, StartTileSize.Small),
            new StartTileEntry("settings", 3, 9, StartTileSize.Small),
            new StartTileEntry("browser", 0, 10, StartTileSize.Medium),
            new StartTileEntry("files", 2, 10, StartTileSize.Medium),
            new StartTileEntry("clock", 0, 12, StartTileSize.Medium),
            new StartTileEntry("battery", 2, 12, StartTileSize.Medium)
        ]);
    }

    /// <summary>
    /// Renders live visuals directly inside solid Mosaic tiles
    /// (Compass rotating rose + needle, FM Radio frequency + ruler,
    /// Clock live analog face, Weather temperature + glyph, Battery gauge, Music playing EQ, Calendar date).
    /// </summary>
    private void RenderLiveTileArtwork(String appId, StartTileSize size, StartTileRect r, LiteTheme th)
    {
        UInt32 softWhite = FramebufferCanvas.Rgba(255, 255, 255, 72);
        UInt32 midWhite = FramebufferCanvas.Rgba(255, 255, 255, 152);
        UInt32 brightWhite = FramebufferCanvas.Rgba(255, 255, 255, 242);
        UInt32 accentNeedle = FramebufferCanvas.Hex(0xFFE066); // High-contrast luminous gold-white N pointer works on EVERY accent color (including Crimson/Rose/Red!)
        Int32 inset = _fb.Sc(11);

        switch (appId)
        {
            case "compass":
            {
                HardwareSensorsSnapshot snap = LumosHardwareSensors.GetCachedSnapshotOrDefault();
                Single headingDeg = snap.HasMag ? (Single)snap.HeadingDegrees : 0.0f;
                Int32 rad = size == StartTileSize.Hero
                    ? Math.Min(r.W, r.H) / 4
                    : (size == StartTileSize.Wide ? Math.Min((r.H * 30) / 100, _fb.Sc(50)) : (Math.Min(r.W, r.H) * 26) / 100);
                rad = Math.Max(_fb.Sc(24), rad);
                Int32 cx = size == StartTileSize.Wide ? (r.X + r.W - rad - _fb.Sc(22)) : (r.X + (r.W / 2));
                Int32 cy = size == StartTileSize.Hero ? (r.Y + (r.H * 42 / 100)) : (r.Y + (r.H * 41 / 100));

                // Clean concentric compass rings
                _fb.CircleOutline(cx, cy, rad, _fb.Sc(1.6f), midWhite);
                _fb.CircleOutline(cx, cy, Math.Max(4, rad - _fb.Sc(6.5f)), _fb.Sc(1.0f), softWhite);

                // 24 radial degree ticks rotated by -heading so magnetic North visibly orbits!
                Single northRad = (-headingDeg - 90.0f) * (MathF.PI / 180.0f);
                for (Int32 k = 0; k < 24; k++)
                {
                    Single a = northRad + (k * (MathF.PI / 12.0f));
                    Boolean major = (k % 6) == 0;
                    Boolean isNorth = k == 0;
                    Single rOut = rad - _fb.Sc(1.5f);
                    Single rIn = rad - (major ? _fb.Sc(8.5f) : _fb.Sc(4.2f));
                    Single ca = MathF.Cos(a);
                    Single sa = MathF.Sin(a);
                    _fb.DrawThickLine(
                        cx + (rIn * ca), cy + (rIn * sa),
                        cx + (rOut * ca), cy + (rOut * sa),
                        major ? _fb.Sc(2.0f) : _fb.Sc(1.1f),
                        isNorth ? accentNeedle : (major ? brightWhite : softWhite));
                }

                // Live magnetic North needle
                Single needleLen = rad * 0.72f;
                Single nx = MathF.Cos(northRad);
                Single ny = MathF.Sin(northRad);
                _fb.DrawThickLine(cx, cy, cx + (nx * needleLen), cy + (ny * needleLen), _fb.Sc(3.0f), accentNeedle);
                _fb.DrawThickLine(cx, cy, cx - (nx * (needleLen * 0.65f)), cy - (ny * (needleLen * 0.65f)), _fb.Sc(2.2f), midWhite);
                _fb.FillCircle(cx, cy, _fb.Sc(3.5f), brightWhite);

                // Rotating "N" cardinal label inside the North tick
                Single nLblR = MathF.Max(_fb.Sc(10), rad - _fb.Sc(16));
                Int32 nPx = _fb.Sc(10.0f);
                Int32 nw = _fb.MeasureText("N", nPx, 1);
                _fb.DrawText(
                    cx + (Int32)MathF.Round(nx * nLblR) - (nw / 2),
                    cy + (Int32)MathF.Round(ny * nLblR) + (nPx / 3),
                    "N", nPx, 1, brightWhite, nw + 4);

                if (size == StartTileSize.Wide)
                {
                    Int32 hDeg = (((Int32)Math.Round(headingDeg) % 360) + 360) % 360;
                    String card = hDeg switch
                    {
                        >= 338 or < 23 => "North",
                        < 68 => "Northeast",
                        < 113 => "East",
                        < 158 => "Southeast",
                        < 203 => "South",
                        < 248 => "Southwest",
                        < 293 => "West",
                        _ => "Northwest"
                    };
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(54), $"{hDeg}°", _fb.Sc(36), 6, brightWhite, r.W / 2);
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(78), snap.HasMag ? $"{card} · {snap.MagFieldUt:F0} µT" : card, _fb.Sc(12.5f), 0, midWhite, r.W / 2);
                }

                break;
            }

            case "radio":
            {
                // ExtraLight frequency readout + analog tuner scale (87.5 -> 108.0 MHz)
                Int32 dialX = r.X + inset;
                Int32 dialW = Math.Max(_fb.Sc(60), r.W - (inset * 2));
                String freqNum = _tileFmFreqMhz.ToString("0.0", CultureInfo.InvariantCulture);
                if (size != StartTileSize.Hero)
                {
                    Int32 freqPx = _fb.Sc(size == StartTileSize.Wide ? 36 : 30);
                    Int32 freqBaseY = r.Y + _fb.Sc(40);
                    _fb.DrawText(dialX, freqBaseY, freqNum, freqPx, 6, brightWhite, dialW - _fb.Sc(34));
                    Int32 fwNum = _fb.MeasureText(freqNum, freqPx, 6);
                    _fb.DrawText(dialX + fwNum + _fb.Sc(4), freqBaseY - _fb.Sc(2), "MHz", _fb.Sc(11.5f), 0, midWhite, _fb.Sc(34));
                }

                Int32 dialY = size == StartTileSize.Hero ? (r.Y + (r.H * 48 / 100)) : (r.Y + (r.H * 53 / 100));
                Int32 tickBaseH = _fb.Sc(13);

                _fb.FillRect(dialX, dialY - _fb.Sc(5), dialW, tickBaseH + _fb.Sc(14), FramebufferCanvas.Rgba(0, 0, 0, 36));
                _fb.FillRect(dialX, dialY + tickBaseH + _fb.Sc(2), dialW, Math.Max(1, _fb.Sc(1.0f)), softWhite);

                for (Int32 f = 88; f <= 108; f++)
                {
                    Single ratio = (f - 87.5f) / 20.5f;
                    Int32 tx = dialX + (Int32)MathF.Round(ratio * (dialW - 2));
                    Boolean major = (f % 4) == 0;
                    Int32 thPx = major ? tickBaseH : (tickBaseH * 55 / 100);
                    _fb.FillRect(tx, dialY + (tickBaseH - thPx), major ? Math.Max(2, _fb.Sc(1.4f)) : 1, thPx, major ? midWhite : softWhite);
                }

                Single needleRatio = Math.Clamp((Single)((_tileFmFreqMhz - 87.5) / 20.5), 0.0f, 1.0f);
                Int32 needleX = dialX + (Int32)MathF.Round(needleRatio * (dialW - 4));
                UInt32 needleCol = _tileFmPoweredOn ? FramebufferCanvas.Hex(0xFFE066) : brightWhite;
                _fb.FillRect(needleX - _fb.Sc(2), dialY - _fb.Sc(8), _fb.Sc(5), tickBaseH + _fb.Sc(12), FramebufferCanvas.Rgba(255, 255, 255, 48));
                _fb.FillRect(needleX, dialY - _fb.Sc(10), Math.Max(2, _fb.Sc(2.2f)), tickBaseH + _fb.Sc(16), needleCol);
                _fb.FillCircle(needleX + 1, dialY - _fb.Sc(10), _fb.Sc(3.0f), needleCol);

                if (_tileFmPoweredOn)
                {
                    Int32 pillY = r.Y + _fb.Sc(17);
                    Int32 bars = Math.Clamp((_tileFmSignalPct + 19) / 20, 1, 5);
                    for (Int32 b = 0; b < 5; b++)
                    {
                        Int32 bh = _fb.Sc(4 + (b * 2.0f));
                        Int32 bx = dialX + dialW - _fb.Sc(26) + (b * _fb.Sc(5.2f));
                        _fb.FillRect(bx, pillY + _fb.Sc(4) - bh, _fb.Sc(3.0f), bh, b < bars ? brightWhite : softWhite);
                    }
                }

                break;
            }

            case "battery":
            {
                Int32 barX = r.X + inset;
                Int32 barW = Math.Max(_fb.Sc(60), r.W - (inset * 2));
                Int32 barH = _fb.Sc(7);
                Int32 barY = size == StartTileSize.Hero ? (r.Y + (r.H * 48 / 100)) : (r.Y + (r.H * 60 / 100));
                _fb.FillRect(barX, barY, barW, barH, FramebufferCanvas.Rgba(0, 0, 0, 48));
                Int32 fillW = Math.Max(_fb.Sc(4), (barW * Math.Clamp(_batteryPct, 0, 100)) / 100);
                _fb.FillRect(barX, barY, fillW, barH, brightWhite);

                if (size != StartTileSize.Hero)
                {
                    String bigPct = $"{_batteryPct}%";
                    _fb.DrawText(barX, barY - _fb.Sc(12), bigPct, _fb.Sc(36), 6, brightWhite, barW);
                }

                break;
            }

            case "weather":
            {
                Int32 embX = r.X + r.W - _fb.Sc(size == StartTileSize.Wide ? 56 : 36);
                Int32 embY = r.Y + (r.H * 40 / 100);
                _fb.DrawGlyphCentered(embX, embY, _tileWeatherGlyph, _fb.Sc(size == StartTileSize.Wide ? 42 : 30), 3, brightWhite);
                if (!String.IsNullOrEmpty(_tileWeatherTemp) && size != StartTileSize.Hero)
                {
                    _fb.DrawText(r.X + inset, r.Y + (r.H * 52 / 100), _tileWeatherTemp, _fb.Sc(36), 6, brightWhite, r.W - (inset * 2));
                }

                break;
            }

            case "clock":
            {
                DateTime now = LumosClockSettings.GetLocalNow();
                Int32 rad = size == StartTileSize.Wide
                    ? Math.Min((r.H * 28) / 100, _fb.Sc(44))
                    : Math.Max(_fb.Sc(22), (Math.Min(r.W, r.H) * 24) / 100);
                Int32 cx = size == StartTileSize.Wide ? (r.X + r.W - rad - _fb.Sc(22)) : (r.X + (r.W / 2));
                Int32 cy = r.Y + (r.H * 41 / 100);
                _fb.CircleOutline(cx, cy, rad, _fb.Sc(1.6f), midWhite);
                for (Int32 hTick = 0; hTick < 12; hTick++)
                {
                    Single a = (hTick * 30.0f - 90.0f) * (MathF.PI / 180.0f);
                    Boolean cardinal = (hTick % 3) == 0;
                    Single rOut = rad - _fb.Sc(1.5f);
                    Single rIn = rad - (cardinal ? _fb.Sc(6.5f) : _fb.Sc(3.5f));
                    _fb.DrawThickLine(
                        cx + (rIn * MathF.Cos(a)), cy + (rIn * MathF.Sin(a)),
                        cx + (rOut * MathF.Cos(a)), cy + (rOut * MathF.Sin(a)),
                        cardinal ? _fb.Sc(1.6f) : _fb.Sc(1.0f),
                        cardinal ? brightWhite : softWhite);
                }

                Single minAng = ((now.Minute * 6.0f) - 90.0f) * (MathF.PI / 180.0f);
                Single hrAng = ((((now.Hour % 12) + (now.Minute / 60.0f)) * 30.0f) - 90.0f) * (MathF.PI / 180.0f);
                _fb.DrawThickLine(cx, cy, cx + (MathF.Cos(hrAng) * (rad * 0.54f)), cy + (MathF.Sin(hrAng) * (rad * 0.54f)), _fb.Sc(2.6f), brightWhite);
                _fb.DrawThickLine(cx, cy, cx + (MathF.Cos(minAng) * (rad * 0.78f)), cy + (MathF.Sin(minAng) * (rad * 0.78f)), _fb.Sc(1.8f), brightWhite);
                _fb.FillCircle(cx, cy, _fb.Sc(2.8f), brightWhite);

                if (size == StartTileSize.Wide)
                {
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(54), now.ToString("HH:mm", CultureInfo.InvariantCulture), _fb.Sc(36), 6, brightWhite, r.W / 2);
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(78), now.ToString("ddd, MMM d", CultureInfo.InvariantCulture), _fb.Sc(13.0f), 0, midWhite, r.W / 2);
                }

                break;
            }

            case "calendar":
            {
                if (size != StartTileSize.Hero)
                {
                    DateTime now = LumosClockSettings.GetLocalNow();
                    String dayNum = now.Day.ToString(CultureInfo.InvariantCulture);
                    String dayName = now.ToString("dddd", CultureInfo.InvariantCulture);
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(54), dayNum, _fb.Sc(42), 6, brightWhite, r.W - (inset * 2));
                    _fb.DrawText(r.X + inset, r.Y + _fb.Sc(76), dayName, _fb.Sc(13.5f), 0, midWhite, r.W - (inset * 2));
                }

                break;
            }

            case "music":
            {
                if (_nowPlayingActive)
                {
                    Int32 barW = _fb.Sc(5.0f);
                    Int32 barGap = _fb.Sc(4.5f);
                    Single[] heights = [0.48f, 0.94f, 0.66f, 1.0f, 0.58f];
                    Int32 totalW = (heights.Length * barW) + ((heights.Length - 1) * barGap);
                    Int32 eqX = r.X + ((r.W - totalW) / 2);
                    Int32 eqBaseY = r.Y + (r.H * 50 / 100);
                    Int32 maxH = _fb.Sc(30);
                    for (Int32 b = 0; b < heights.Length; b++)
                    {
                        Int32 bh = Math.Max(_fb.Sc(5), (Int32)(maxH * heights[b]));
                        _fb.FillRect(eqX + (b * (barW + barGap)), eqBaseY - bh, barW, bh, brightWhite);
                    }

                    if (!String.IsNullOrWhiteSpace(_nowPlayingTitle))
                    {
                        _fb.DrawText(r.X + inset, r.Y + (r.H * 68 / 100), _nowPlayingTitle, _fb.Sc(12.5f), 0, midWhite, r.W - (inset * 2));
                    }
                }

                break;
            }
        }
    }

    private String ResolveAppDisplayName(String appId)
    {
        if (LumosPinnedSitesStore.Find(appId) is { } site) return site.Title;
        InstalledAppDescriptor? found = _apps.Find(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return LumuiLocale.T(found.Name);
        return LumuiLocale.T(LumuiText.Sentence(appId));
    }

    // =========================================================================
    // APP LIST (Compact Inline Search + Alphabetical List + Context Menu)
    // =========================================================================
    private List<InstalledAppDescriptor> GetFilteredAllApps()
    {
        List<InstalledAppDescriptor> sorted = new(_apps);
        sorted.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(LumuiLocale.T(a.Name), LumuiLocale.T(b.Name)));
        if (String.IsNullOrWhiteSpace(_allAppsSearchQuery))
        {
            return sorted;
        }

        String q = _allAppsSearchQuery.Trim();
        List<InstalledAppDescriptor> list = [];
        for (Int32 i = 0; i < sorted.Count; i++)
        {
            InstalledAppDescriptor app = sorted[i];
            if (app.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                LumuiLocale.T(app.Name).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                app.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(app);
            }
        }

        return list;
    }

    private void RenderAllAppsPlane(LiteTheme th)
    {
        if (LumosPresentationRegistry.Current.IsAuraAppDrawer)
        {
            RenderAuraAllAppsPlane(th);
            return;
        }

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);

        _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);

        if (_fb.TransformX == 0 && _fb.TransformY == 0)
        {
            _allAppsRowRects.Clear();
        }

        if (_letterJumpOpen)
        {
            RenderLetterJumpGrid(th, barH, navH, pad, fw);
            return;
        }

        Boolean showKb = _allAppsSearchActive && _allAppsSearchKeyboardOpen;
        Int32 kbH = showKb ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: false) : 0;
        Int32 viewTop = barH;
        Int32 listBottom = _fb.Height - navH - kbH - _fb.Sc(6);
        Int32 viewH = Math.Max(1, listBottom - viewTop);

        // Fixed compact top bar: inline search input on the left + circular back/clear button on the right (no verbose "All apps" title)
        Int32 topBarH = _fb.Sc(54);
        Int32 btnR = LumuiChrome.TopActionRadius(_fb);
        Int32 btnCx = _fb.Width - pad - btnR;
        Int32 btnCy = barH + (topBarH / 2);
        Int32 searchW = Math.Max(_fb.Sc(120), fw - (btnR * 2) - _fb.Sc(14));
        Int32 searchBoxY = barH + _fb.Sc(8);
        Int32 searchBoxH = _fb.Sc(38);

        Boolean hasQuery = !String.IsNullOrWhiteSpace(_allAppsSearchQuery);
        UInt32 lineCol = _allAppsSearchActive ? th.Accent : th.Hairline;
        _fb.FillRect(pad, searchBoxY + searchBoxH - _fb.Sc(2), searchW, _fb.Sc(_allAppsSearchActive ? 2.0f : 1.2f), lineCol);
        _fb.DrawGlyphCentered(pad + _fb.Sc(12), searchBoxY + (searchBoxH / 2), LumuiDesignTokens.Glyphs.Search, _fb.Sc(15), 3, _allAppsSearchActive ? th.Accent : th.Ink2);

        String displayQuery = hasQuery
            ? (_allAppsSearchKeyboardOpen ? $"{_allAppsSearchQuery}|" : _allAppsSearchQuery)
            : (_allAppsSearchActive ? "|" : LumuiLocale.T("Search"));
        UInt32 textCol = (hasQuery || _allAppsSearchActive) ? th.Ink : th.Ink2;
        _fb.DrawText(pad + _fb.Sc(32), searchBoxY + _fb.Sc(25), displayQuery, _fb.Sc(17), 0, textCol, searchW - _fb.Sc(36));
        LiteUiPrimitives.AddHit(_fb, _hits, pad, barH, searchW, topBarH, LiteAction.AllAppsSearchFocus);

        if (_allAppsSearchActive)
        {
            LiteUiPrimitives.DrawCircleAction(_fb, _hits, btnCx, btnCy, btnR, th.Ink2, th.Ink, LumuiDesignTokens.Glyphs.Close, _fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp), LiteAction.AllAppsSearchClose);
        }
        else
        {
            LiteUiPrimitives.DrawCircleAction(_fb, _hits, btnCx, btnCy, btnR, th.Ink2, th.Ink, LumuiDesignTokens.Glyphs.ArrowLeft, _fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp), LiteAction.GotoPlane, (Int32)ShellPlane.Today);
        }

        Int32 listTop = barH + topBarH + _fb.Sc(4);
        Int32 listViewH = Math.Max(1, listBottom - listTop);
        _fb.SetClip(_fb.TransformX, _fb.TransformY + listTop, _fb.TransformX + _fb.Width, _fb.TransformY + listBottom);

        List<InstalledAppDescriptor> items = GetFilteredAllApps();
        Int32 maxS = ComputeAllAppsMaxScroll();
        _allAppsScrollPx = Math.Clamp(_allAppsScrollPx, 0, maxS);
        Int32 y = listTop - _allAppsScrollPx;
        Int32 startY = y;

        if (items.Count == 0)
        {
            LumuiChrome.DrawEmptyState(_fb, _hits, th, listTop, listBottom, LumuiDesignTokens.Glyphs.Search, "No matching apps");
            _fb.ResetClip();
        }
        else
        {
            Char currentBucket = '\0';
            Int32 badgeSz = _fb.Sc(32);
            Int32 rowH = _fb.Sc(50);

            for (Int32 i = 0; i < items.Count; i++)
            {
                InstalledAppDescriptor app = items[i];
                String locAppName = LumuiLocale.T(app.Name);
                if (!hasQuery)
                {
                    Char bucket = ResolveAppBucket(locAppName);
                    if (bucket != currentBucket)
                    {
                        currentBucket = bucket;
                        if (y + badgeSz >= listTop && y <= listBottom)
                        {
                            _fb.StrokeRect(pad, y, badgeSz, badgeSz, _fb.Sc(1.5f), th.InkAccent);
                            String letter = bucket.ToString();
                            Int32 lw = _fb.MeasureText(letter, _fb.Sc(16), 0);
                            _fb.DrawText(pad + ((badgeSz - lw) / 2), y + _fb.Sc(22), letter, _fb.Sc(16), 0, th.InkAccent, badgeSz);
                            Int32 hitTop = Math.Max(listTop, y - _fb.Sc(4));
                            Int32 hitBot = Math.Min(listBottom, y + badgeSz + _fb.Sc(4));
                            if (hitBot > hitTop)
                            {
                                LiteUiPrimitives.AddHit(_fb, _hits, pad - _fb.Sc(4), hitTop, fw, hitBot - hitTop, LiteAction.OpenLetterJump);
                            }
                        }

                        y += badgeSz + _fb.Sc(10);
                    }
                }

                if (y + rowH >= listTop && y <= listBottom)
                {
                    Int32 iconBox = _fb.Sc(40);
                    UInt32 brand = LiteUiPrimitives.BrandColorForApp(app.Id, th.Accent);
                    _fb.FillRect(pad, y + _fb.Sc(4), iconBox, iconBox, brand);
                    _fb.DrawGlyphCentered(pad + (iconBox / 2), y + _fb.Sc(4) + (iconBox / 2), LiteUiPrimitives.IconForApp(app.Id), _fb.Sc(18), 3, FramebufferCanvas.Hex(0xFFFFFF));

                    _fb.DrawText(pad + iconBox + _fb.Sc(16), y + _fb.Sc(30), locAppName, _fb.TSc(18), 0, th.Ink, fw - iconBox - _fb.Sc(24));
                    Int32 hitTop = Math.Max(listTop, y);
                    Int32 hitBot = Math.Min(listBottom, y + rowH);
                    if (hitBot > hitTop)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, pad, hitTop, fw, hitBot - hitTop, LiteAction.LaunchApp, i, app.Id);
                        if (_fb.TransformX == 0 && _fb.TransformY == 0)
                        {
                            _allAppsRowRects.Add((app.Id, locAppName, pad, hitTop, fw, hitBot - hitTop));
                        }
                    }
                }

                y += rowH + _fb.Sc(6);
            }

            Int32 totalContentH = Math.Max(0, (y - startY) + _fb.Sc(12));
            if (totalContentH > listViewH)
            {
                Int32 thumbH = Math.Max(_fb.Sc(28), (listViewH * listViewH) / totalContentH);
                Int32 sMax = Math.Max(1, totalContentH - listViewH);
                Int32 thumbY = listTop + (Int32)(((Int64)Math.Min(_allAppsScrollPx, sMax) * (listViewH - thumbH)) / sMax);
                _fb.FillRect(_fb.Width - _fb.Sc(5), thumbY, Math.Max(2, _fb.Sc(2.0f)), thumbH, th.Ink2);
            }

            _fb.ResetClip();
        }

        if (showKb)
        {
            Int32 kbTop = _fb.Height - navH - kbH;
            LiteUiPrimitives.DrawWp75Keyboard(_fb, _hits, th, kbTop, _keyboardLayer, LiteUiPrimitives.LangNames[_langIdx], suggestions: null, kbState: KbInteraction);
        }
    }

    private void RenderAuraAllAppsPlane(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = _fb.Sc(14);
        Int32 fw = w - (pad * 2);
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;

        _allAppsRowRects.Clear();

        // Softly dimmed Home wallpaper backdrop behind translucent glass overlay
        DrawAuraWallpaperBackdrop(0, 0, w, h, dimAlpha: (Byte)(th.IsDark ? 192 : 176), isDark: th.IsDark);

        Int32 y = barH + _fb.Sc(10);
        Int32 searchH = _fb.Sc(38);
        LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, y, fw, searchH, _fb.Sc(7), alpha: 210, isDark: th.IsDark);
        _fb.DrawGlyphCentered(pad + _fb.Sc(18), y + (searchH / 2), LumuiDesignTokens.Glyphs.Search, _fb.Sc(13.5f), 3, th.Ink2);
        String qLbl = String.IsNullOrEmpty(_allAppsSearchQuery) ? LumuiLocale.T("All apps") : _allAppsSearchQuery;
        _fb.DrawText(pad + _fb.Sc(36), y + _fb.Sc(24), qLbl, _fb.Sc(13.5f), 0, String.IsNullOrEmpty(_allAppsSearchQuery) ? th.Ink2 : th.Ink, fw - _fb.Sc(74));
        if (!String.IsNullOrEmpty(_allAppsSearchQuery))
        {
            Int32 clrX = pad + fw - _fb.Sc(34);
            _fb.DrawGlyphCentered(clrX + _fb.Sc(14), y + (searchH / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(13), 3, th.Ink2);
            LiteUiPrimitives.AddHit(_fb, _hits, clrX, y, _fb.Sc(34), searchH, LiteAction.AllAppsSearchClose);
            LiteUiPrimitives.AddHit(_fb, _hits, pad, y, fw - _fb.Sc(36), searchH, LiteAction.AllAppsSearchFocus);
        }
        else
        {
            LiteUiPrimitives.AddHit(_fb, _hits, pad, y, fw, searchH, LiteAction.AllAppsSearchFocus);
        }

        y += searchH + _fb.Sc(14);

        Boolean kbOpen = _allAppsSearchActive && _allAppsSearchKeyboardOpen;
        Int32 kbH = kbOpen ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: false) : 0;
        Int32 dockH = kbOpen ? 0 : _fb.Sc(60);
        Int32 dockY = h - navH - kbH - dockH;
        Int32 gridBot = dockY - _fb.Sc(10);

        List<InstalledAppDescriptor> sorted = GetFilteredAllApps();
        Int32 cols = _fb.IsLandscape ? 6 : 4;
        Int32 cellW = fw / cols;
        Int32 iconSz = Math.Min(_fb.Sc(52), cellW - _fb.Sc(18));
        Int32 rowH = iconSz + _fb.Sc(34);

        Int32 maxS = ComputeAllAppsMaxScroll();
        _allAppsScrollPx = Math.Clamp(_allAppsScrollPx, 0, maxS);

        _fb.SetClip(_fb.TransformX, _fb.TransformY + y, _fb.TransformX + w, _fb.TransformY + Math.Max(y + 1, gridBot));
        for (Int32 i = 0; i < sorted.Count; i++)
        {
            InstalledAppDescriptor app = sorted[i];
            Int32 col = i % cols;
            Int32 row = i / cols;
            Int32 cx = pad + (col * cellW) + (cellW / 2);
            Int32 iy = y + (row * rowH) - _allAppsScrollPx;
            if (iy + rowH < y || iy > gridBot) continue;

            LiteUiPrimitives.DrawAuraBespokeIcon(_fb, app.Id, cx - (iconSz / 2), iy, iconSz, glossy);
            String lbl = ResolveAppDisplayName(app.Id);
            Int32 lw = Math.Min(cellW - _fb.Sc(6), _fb.MeasureText(lbl, _fb.Sc(11), 1));
            if (th.IsDark)
            {
                _fb.DrawText(cx - (lw / 2) + 1, iy + iconSz + _fb.Sc(18), lbl, _fb.Sc(11), 1, FramebufferCanvas.Rgba(0, 0, 0, 180), cellW - _fb.Sc(4));
                _fb.DrawText(cx - (lw / 2), iy + iconSz + _fb.Sc(17), lbl, _fb.Sc(11), 1, FramebufferCanvas.Hex(0xF4F7FA), cellW - _fb.Sc(4));
            }
            else
            {
                _fb.DrawText(cx - (lw / 2), iy + iconSz + _fb.Sc(17), lbl, _fb.Sc(11), 1, th.Ink, cellW - _fb.Sc(4));
            }

            Int32 ht = Math.Max(y, iy);
            Int32 hb = Math.Min(gridBot, iy + rowH - _fb.Sc(4));
            if (hb > ht)
            {
                Int32 hx = pad + (col * cellW);
                LiteUiPrimitives.AddHit(_fb, _hits, hx, ht, cellW, hb - ht, LiteAction.LaunchApp, i, app.Id);
                _allAppsRowRects.Add((app.Id, lbl, hx, ht, cellW, hb - ht));
            }
        }

        Int32 totalRows = Math.Max(1, (sorted.Count + cols - 1) / cols);
        LumuiChrome.DrawScrollbar(_fb, th, y, gridBot, (totalRows * rowH) + _fb.Sc(16), _allAppsScrollPx);
        _fb.ResetClip();

        if (kbOpen)
        {
            Int32 kbTop = h - navH - kbH;
            LiteUiPrimitives.DrawWp75Keyboard(_fb, _hits, th, kbTop, _keyboardLayer, LiteUiPrimitives.LangNames[_langIdx], suggestions: null, kbState: KbInteraction);
        }
        else
        {
            LiteUiPrimitives.DrawAuraWaveDock(_fb, 0, dockY, w, dockH, 0, 1, bgDimAlpha: 0, valleyHalfWidth: _fb.IsLandscape ? 0.18f : 0.34f, isDark: th.IsDark);
            _fb.DrawGlyphCentered(w / 2, dockY + (dockH / 2), LumuiDesignTokens.Glyphs.House, _fb.Sc(22), 4, th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x18202C));
            LiteUiPrimitives.AddHit(_fb, _hits, w / 3, dockY, w / 3, dockH, LiteAction.GotoPlane, (Int32)ShellPlane.Today);
        }
    }

    private void RenderLetterJumpGrid(LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        HashSet<Char> available = [];
        for (Int32 i = 0; i < _apps.Count; i++)
        {
            available.Add(ResolveAppBucket(LumuiLocale.T(_apps[i].Name)));
        }

        const String letters = "#abcdefghijklmnopqrstuvwxyz";
        const Int32 cols = 4;
        const Int32 rows = 7;
        Int32 gap = _fb.Sc(10);
        Int32 gridTop = barH + _fb.Sc(8);
        Int32 availH = _fb.Height - navH - gridTop - _fb.Sc(10);
        Int32 cellW = (fw - (gap * (cols - 1))) / cols;
        Int32 cellH = Math.Min(cellW, (availH - (gap * (rows - 1))) / rows);
        UInt32 mutedInk = th.IsDark ? FramebufferCanvas.Hex(0x3F4656) : FramebufferCanvas.Hex(0xC2C6CE);

        for (Int32 i = 0; i < letters.Length; i++)
        {
            Char ch = letters[i];
            Boolean hasApps = available.Contains(ch);
            Int32 col = i % cols;
            Int32 row = i / cols;
            Int32 cx = pad + (col * (cellW + gap));
            Int32 cy = gridTop + (row * (cellH + gap));

            if (hasApps)
            {
                _fb.FillRect(cx, cy, cellW, cellH, th.Accent);
                _fb.DrawText(cx + _fb.Sc(12), cy + cellH - _fb.Sc(14), ch.ToString(), _fb.Sc(24), 1, FramebufferCanvas.Hex(0xFFFFFF), cellW - _fb.Sc(16));
                LiteUiPrimitives.AddHit(_fb, _hits, cx, cy, cellW, cellH, LiteAction.SelectJumpLetter, ch);
            }
            else
            {
                _fb.FillRect(cx, cy, cellW, cellH, th.Surface);
                _fb.StrokeRect(cx, cy, cellW, cellH, _fb.Sc(1.0f), th.Hairline);
                _fb.DrawText(cx + _fb.Sc(12), cy + cellH - _fb.Sc(14), ch.ToString(), _fb.Sc(24), 0, mutedInk, cellW - _fb.Sc(16));
            }
        }
    }

    private static Char ResolveAppBucket(String appName)
    {
        if (String.IsNullOrEmpty(appName)) return '#';
        Char c = Char.ToLowerInvariant(appName[0]);
        return (c >= 'a' && c <= 'z') ? c : '#';
    }

    private Int32 ComputeAllAppsScrollForBucket(Char target)
    {
        Int32 y = 0;
        Char cur = '\0';
        Int32 badgeSz = _fb.Sc(32);
        Int32 rowH = _fb.Sc(50);

        List<InstalledAppDescriptor> sorted = GetFilteredAllApps();
        for (Int32 i = 0; i < sorted.Count; i++)
        {
            Char bucket = ResolveAppBucket(LumuiLocale.T(sorted[i].Name));
            if (bucket != cur)
            {
                cur = bucket;
                if (bucket == target)
                {
                    Int32 maxS = ComputeAllAppsMaxScroll();
                    return Math.Clamp(Math.Max(0, y - _fb.Sc(4)), 0, maxS);
                }

                y += badgeSz + _fb.Sc(10);
            }

            y += rowH + _fb.Sc(6);
        }

        return 0;
    }

    private Int32 ComputeAllAppsMaxScroll()
    {
        List<InstalledAppDescriptor> items = GetFilteredAllApps();
        Boolean kbOpen = _allAppsSearchActive && _allAppsSearchKeyboardOpen;
        Int32 kbH = kbOpen ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: false) : 0;

        if (LumosPresentationRegistry.Current.IsAuraAppDrawer)
        {
            Int32 pad = _fb.Sc(14);
            Int32 fw = _fb.Width - (pad * 2);
            Int32 cols = _fb.IsLandscape ? 6 : 4;
            Int32 cellW = fw / cols;
            Int32 iconSz = Math.Min(_fb.Sc(52), cellW - _fb.Sc(18));
            Int32 rowH = iconSz + _fb.Sc(34);
            Int32 rows = Math.Max(1, (items.Count + cols - 1) / cols);
            Int32 totalAura = (rows * rowH) + _fb.Sc(16);
            Int32 gridTop = LumuiChrome.StatusBarHeight(_fb) + _fb.Sc(62);
            Int32 dockH = kbOpen ? 0 : _fb.Sc(60);
            Int32 viewAura = Math.Max(_fb.Sc(80), _fb.Height - NavBarHeight - kbH - dockH - gridTop - _fb.Sc(10));
            return Math.Max(0, totalAura - viewAura);
        }

        Boolean hasQuery = !String.IsNullOrWhiteSpace(_allAppsSearchQuery);
        Int32 total = 0;
        Char cur = '\0';
        Int32 badgeSz = _fb.Sc(32);
        Int32 rowHList = _fb.Sc(50);
        for (Int32 i = 0; i < items.Count; i++)
        {
            if (!hasQuery)
            {
                Char bucket = ResolveAppBucket(LumuiLocale.T(items[i].Name));
                if (bucket != cur)
                {
                    cur = bucket;
                    total += badgeSz + _fb.Sc(10);
                }
            }

            total += rowHList + _fb.Sc(6);
        }

        total += _fb.Sc(12);
        Int32 listTop = LumuiChrome.StatusBarHeight(_fb) + _fb.Sc(58);
        Int32 viewH = Math.Max(_fb.Sc(80), _fb.Height - NavBarHeight - kbH - listTop - _fb.Sc(6));
        return Math.Max(0, total - viewH);
    }

    private Int32 ComputeTimelineMaxScroll()
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Boolean hasDismissible = false;
        for (Int32 i = 0; i < _timeline.Count; i++)
        {
            if (_timeline[i].IsDismissible) { hasDismissible = true; break; }
        }

        Int32 viewH;
        if (LumosPresentationRegistry.Current.IsAuraChrome)
        {
            Int32 listTop = barH + _fb.Sc(52);
            Int32 listBot = _fb.Height - NavBarHeight - _fb.Sc(70);
            viewH = Math.Max(_fb.Sc(120), listBot - listTop);
        }
        else
        {
            Int32 appBarH = hasDismissible ? LumuiChrome.AppBarHeight(_fb) : 0;
            viewH = Math.Max(_fb.Sc(120), _fb.Height - NavBarHeight - appBarH - barH - _fb.Sc(8));
        }
        Int32 contentH = _timelineContentHeight > 0
            ? _timelineContentHeight
            : (_fb.Sc(8) + (_timeline.Count * _fb.Sc(106)) + _fb.Sc(14));
        return Math.Max(0, contentH - viewH);
    }

    private Int32 ComputeSearchMaxScroll()
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 handleH = _fb.Sc(24);
        Int32 kbH = _searchKeyboardOpen ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: !String.IsNullOrEmpty(_searchQuery)) : 0;
        Int32 clipBot = _fb.Height - NavBarHeight - kbH - (_searchKeyboardOpen ? _fb.Sc(4) : handleH);
        Int32 viewH = Math.Max(_fb.Sc(120), clipBot - barH);
        return Math.Max(0, _searchContentHeight - viewH);
    }

    private void ComputeOpenAppsCardGeometry(out Int32 cardsTop, out Int32 cardW, out Int32 cardH, out Int32 hdrH, out Int32 cardGap)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 appBarH = LumuiChrome.AppBarHeight(_fb);
        cardsTop = barH + _fb.Sc(8);
        hdrH = _fb.Sc(44);
        cardGap = _fb.Sc(16);

        Int32 srcH = Math.Max(64, _fb.Height - barH - navH);
        Single screenAspect = (Single)_fb.Width / srcH;

        Int32 maxCardH = Math.Max(_fb.Sc(280), _fb.Height - navH - appBarH - cardsTop - _fb.Sc(10));
        Int32 maxBodyH = Math.Max(_fb.Sc(180), maxCardH - hdrH - 1);
        Int32 maxBodyW = Math.Max(_fb.Sc(160), (Int32)(_fb.Width * 0.78f));

        Int32 bodyW = (Int32)MathF.Round(maxBodyH * screenAspect);
        Int32 bodyH = maxBodyH;
        if (bodyW > maxBodyW)
        {
            bodyW = maxBodyW;
            bodyH = Math.Max(_fb.Sc(160), (Int32)MathF.Round(bodyW / screenAspect));
        }

        cardW = bodyW + 2;
        cardH = hdrH + bodyH + 1;
    }

    private Boolean TryFindOpenAppCardAt(Int32 x, Int32 y, out Int32 cardIdx, out Int32 cardX, out Int32 cardY, out Int32 cardW, out Int32 cardH)
    {
        cardIdx = -1;
        cardX = 0;
        cardY = 0;
        cardW = 0;
        cardH = 0;
        if (_runningApps.Count == 0)
        {
            return false;
        }

        Int32 pad = LumuiChrome.PagePad(_fb);
        ComputeOpenAppsCardGeometry(out Int32 cardsTop, out Int32 cw, out Int32 ch, out _, out Int32 cardGap);
        if (y < cardsTop || y > cardsTop + ch)
        {
            return false;
        }

        Int32 maxScroll = Math.Max(0, (_runningApps.Count - 1) * (cw + cardGap));
        Int32 scroll = Math.Clamp(_openAppsScrollPx, 0, maxScroll);
        for (Int32 i = 0; i < _runningApps.Count; i++)
        {
            Int32 cx = pad + (i * (cw + cardGap)) - scroll;
            if (x >= cx && x <= cx + cw)
            {
                cardIdx = i;
                cardX = cx;
                cardY = cardsTop;
                cardW = cw;
                cardH = ch;
                return true;
            }
        }

        return false;
    }

    private void RenderCachedOpenAppDismissFrame(LiteTheme th)
    {
        Int32 idx = _dismissOpenAppIdx;
        if (idx < 0 || idx >= _runningApps.Count)
        {
            RenderOpenAppsPlane(th);
            return;
        }

        Int32 pid = _runningApps[idx].Pid;
        Int32 cacheKey = (pid * 31) ^ (idx << 3) ^ (_openAppsScrollPx << 6) ^ (_isDark ? 1 : 0);
        if (_animCacheKind != AnimCacheKind.OpenAppDismiss || _animCacheKey != cacheKey || _animCacheW != _fb.Width || _animCacheH != _fb.Height)
        {
            _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
            _fb.ResetTransformAndClip();
            RenderOpenAppsPlane(th);
            Int32 capX = Math.Clamp(_dismissCardX, 0, Math.Max(0, _fb.Width - 1));
            Int32 capRight = Math.Clamp(_dismissCardX + _dismissCardW, capX, _fb.Width);
            Int32 capW = Math.Max(1, capRight - capX);
            Int32 capY = Math.Clamp(_dismissCardY, 0, Math.Max(0, _fb.Height - 1));
            Int32 capH = Math.Clamp(_dismissCardH, 1, _fb.Height - capY);
            _dismissCardCapX = capX;
            _dismissCardCapW = capW;
            _fb.CaptureSubRectLayer(capX, capY, capW, capH, ref _dismissCardLayer);

            _hits.Clear();
            _fb.ResetTransformAndClip();
            RenderOpenAppsPlane(th, skipCardIdx: idx);
            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerBg);
            _hits.Clear();

            _animCacheKind = AnimCacheKind.OpenAppDismiss;
            _animCacheKey = cacheKey;
            _animCacheW = _fb.Width;
            _animCacheH = _fb.Height;
        }

        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 appBarH = _runningApps.Count > 0 ? LumuiChrome.AppBarHeight(_fb) : 0;
        Int32 contentBot = Math.Max(barH, h - NavBarHeight - appBarH);
        Int32 drawY = _dismissCardY + _dismissOpenAppDy;
        Single progress = Math.Clamp(MathF.Abs(_dismissOpenAppDy) / Math.Max(1.0f, _dismissCardH * 0.72f), 0.0f, 1.0f);
        Byte dimAlpha = (Byte)Math.Clamp((Int32)MathF.Round(progress * 145.0f), 0, 210);
        UInt32 bgRgb = th.Bg & 0x00FFFFFFU;

        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame();
        rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
        rb.SetClipRect(0, barH, w, Math.Max(0, contentBot - barH));
        if (_dismissCardLayer is not null && _dismissCardCapW > 0 && _dismissCardH > 0)
        {
            rb.DrawLayerQuad(
                _dismissCardLayer,
                0, 0, _dismissCardCapW, _dismissCardH,
                _dismissCardCapX, drawY, _dismissCardCapW, _dismissCardH,
                shade: 1.0f,
                dimAlpha: dimAlpha,
                dimColorRgb: bgRgb);
        }

        rb.ResetClipRect();
        _fb.EndCompositorFrame();
    }

    // =========================================================================
    // OPEN APPS MULTITASKING (Full-Top Aspect-Accurate Cards + Swipe Up/Down!)
    // =========================================================================
    private void RenderOpenAppsPlane(LiteTheme th, Int32 skipCardIdx = -1)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Boolean auraTasks = LumosPresentationRegistry.Current.IsAuraTaskSwitcher;

        if (auraTasks)
        {
            DrawAuraWallpaperBackdrop(0, 0, _fb.Width, _fb.Height, dimAlpha: (Byte)(th.IsDark ? 196 : 178), isDark: th.IsDark);
        }
        else
        {
            _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);
        }

        ComputeOpenAppsCardGeometry(out Int32 cardsTop, out Int32 cardW, out Int32 cardH, out Int32 hdrH, out Int32 cardGap);

        if (_runningApps.Count == 0)
        {
            LumuiChrome.DrawEmptyState(_fb, _hits, th, barH, _fb.Height - navH, LumuiDesignTokens.Glyphs.WindowRestore, "No open apps");
            return;
        }

        Int32 maxScroll = Math.Max(0, (_runningApps.Count - 1) * (cardW + cardGap));
        _openAppsScrollPx = Math.Clamp(_openAppsScrollPx, 0, maxScroll);
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;

        _fb.SetClip(_fb.TransformX, _fb.TransformY + cardsTop - 4, _fb.TransformX + _fb.Width, _fb.TransformY + cardsTop + cardH + 4);
        for (Int32 i = 0; i < _runningApps.Count; i++)
        {
            if (i == skipCardIdx) continue;
            Int32 cx = pad + (i * (cardW + cardGap)) - _openAppsScrollPx;
            if (cx + cardW < 0 || cx > _fb.Width) continue;

            ManagedChildApp child = _runningApps[i];
            Int32 rssMb = ReadProcessRssMb(child.Pid);
            UInt32 brand = LiteUiPrimitives.BrandColorForApp(child.AppId, th.Accent);

            if (auraTasks)
            {
                LiteUiPrimitives.DrawAuraSmokedCard(_fb, cx, cardsTop, cardW, cardH, _fb.Sc(10), alpha: 215, isDark: th.IsDark);
                Int32 sq = _fb.Sc(28);
                LiteUiPrimitives.DrawAuraBespokeIcon(_fb, child.AppId, cx + _fb.Sc(10), cardsTop + ((hdrH - sq) / 2), sq, glossy);
                _fb.DrawText(cx + _fb.Sc(46), cardsTop + (hdrH / 2) + _fb.Sc(6), LumuiLocale.T(child.Title), _fb.Sc(14.5f), 1, th.Ink, cardW - _fb.Sc(92));

                Int32 kx = cx + cardW - _fb.Sc(36);
                Int32 ky = cardsTop + ((hdrH - _fb.Sc(26)) / 2);
                Int32 ksz = _fb.Sc(26);
                UInt32 kTop = th.IsDark ? FramebufferCanvas.Rgba(70, 78, 92, 220) : FramebufferCanvas.Rgba(248, 251, 255, 232);
                UInt32 kBot = th.IsDark ? FramebufferCanvas.Rgba(32, 37, 46, 235) : FramebufferCanvas.Rgba(220, 228, 238, 240);
                UInt32 kBrd = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 72) : th.Hairline;
                _fb.FillGlossyRoundedRect(kx, ky, ksz, ksz, _fb.Sc(6), kTop, kBot, glossySheen: false);
                _fb.StrokeRoundedRect(kx, ky, ksz, ksz, _fb.Sc(6), 1, kBrd);
                _fb.DrawGlyphCentered(kx + (ksz / 2), ky + (ksz / 2), 0xF00D, _fb.Sc(11), 3, th.Ink);
                LiteUiPrimitives.AddHit(_fb, _hits, kx - _fb.Sc(6), ky - _fb.Sc(6), ksz + _fb.Sc(12), ksz + _fb.Sc(12), LiteAction.KillTask, child.Pid, child.AppId);
            }
            else
            {
                _fb.FillRect(cx, cardsTop, cardW, cardH, th.Surface);
                _fb.StrokeRect(cx, cardsTop, cardW, cardH, _fb.Sc(1.0f), th.Hairline);

                Int32 sq = _fb.Sc(24);
                _fb.FillRect(cx + _fb.Sc(12), cardsTop + ((hdrH - sq) / 2), sq, sq, brand);
                _fb.DrawGlyphCentered(cx + _fb.Sc(12) + (sq / 2), cardsTop + (hdrH / 2), LiteUiPrimitives.IconForApp(child.AppId), _fb.Sc(12), 3, FramebufferCanvas.Hex(0xFFFFFF));
                _fb.DrawText(cx + _fb.Sc(46), cardsTop + (hdrH / 2) + _fb.Sc(6), LumuiLocale.T(child.Title), _fb.Sc(15), 1, th.Ink, cardW - _fb.Sc(92));

                Int32 kx = cx + cardW - _fb.Sc(36);
                Int32 ky = cardsTop + ((hdrH - _fb.Sc(26)) / 2);
                Int32 ksz = _fb.Sc(26);
                _fb.StrokeRect(kx, ky, ksz, ksz, _fb.Sc(1.0f), th.Hairline);
                _fb.DrawGlyphCentered(kx + (ksz / 2), ky + (ksz / 2), 0xF00D, _fb.Sc(11), 3, th.Ink);
                LiteUiPrimitives.AddHit(_fb, _hits, kx - _fb.Sc(6), ky - _fb.Sc(6), ksz + _fb.Sc(12), ksz + _fb.Sc(12), LiteAction.KillTask, child.Pid, child.AppId);
            }

            // Exact-aspect-ratio Preview Body (zero cropping, crisp 2x2 box-filtered live snapshot + PID & RAM footer)
            Int32 pInset = auraTasks ? _fb.Sc(6) : 1;
            Int32 bodyX = cx + pInset;
            Int32 bodyY = cardsTop + hdrH;
            Int32 bodyW = Math.Max(16, cardW - (pInset * 2));
            Int32 bodyH = Math.Max(24, cardH - hdrH - pInset);
            if (child.Snapshot is not null)
            {
                _fb.BlitOpaqueFit(child.Snapshot, bodyX, bodyY, bodyW, bodyH, th.Bg);
                _fb.FillVGradAlpha(bodyX, bodyY + bodyH - _fb.Sc(44), bodyW, _fb.Sc(44), FramebufferCanvas.Rgba(10, 12, 16, 0), FramebufferCanvas.Rgba(10, 12, 16, 224));
                _fb.DrawText(bodyX + _fb.Sc(10), bodyY + bodyH - _fb.Sc(12), $"PID {child.Pid}  •  {rssMb} MB", _fb.Sc(11), 1, FramebufferCanvas.Hex(0xDCE4F0), bodyW - _fb.Sc(20));
            }
            else if (auraTasks)
            {
                UInt32 pvTop = th.IsDark ? LiteUiPrimitives.DarkenColor(brand, 0.45f) : LiteUiPrimitives.LightenColor(brand, 0.55f);
                UInt32 pvBot = th.IsDark ? FramebufferCanvas.Hex(0x10141C) : FramebufferCanvas.Hex(0xE8EEF6);
                _fb.FillGlossyRoundedRect(bodyX, bodyY, bodyW, bodyH, _fb.Sc(7), pvTop, pvBot, glossySheen: false);
                Int32 bigIco = _fb.Sc(58);
                LiteUiPrimitives.DrawAuraBespokeIcon(_fb, child.AppId, bodyX + ((bodyW - bigIco) / 2), bodyY + ((bodyH - bigIco) / 2) - _fb.Sc(14), bigIco, glossy);
                _fb.DrawText(bodyX + _fb.Sc(14), bodyY + bodyH - _fb.Sc(14), $"PID {child.Pid}  •  {rssMb} MB RAM", _fb.Sc(12), 0, th.Ink2, bodyW - _fb.Sc(28));
            }
            else
            {
                _fb.FillVGradAlpha(bodyX, bodyY, bodyW, bodyH, brand, FramebufferCanvas.Hex(0x10131A));
                _fb.DrawText(bodyX + _fb.Sc(16), bodyY + _fb.Sc(30), LumuiLocale.T(child.IsSuspended ? "PAUSED" : "ACTIVE"), _fb.Sc(10), 1, FramebufferCanvas.Hex(0xDCE4F0), bodyW - _fb.Sc(32));
                _fb.DrawText(bodyX + _fb.Sc(16), bodyY + _fb.Sc(68), LumuiLocale.T(child.Title), _fb.Sc(28), 2, FramebufferCanvas.Hex(0xFFFFFF), bodyW - _fb.Sc(32));
                _fb.DrawText(bodyX + _fb.Sc(16), bodyY + _fb.Sc(96), $"PID {child.Pid}  •  {rssMb} MB RAM", _fb.Sc(13), 0, FramebufferCanvas.Hex(0xD0DAE8), bodyW - _fb.Sc(32));
            }

            if (auraTasks)
            {
                _fb.StrokeRoundedRect(bodyX, bodyY, bodyW, bodyH, _fb.Sc(7), 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 48) : th.Hairline);
            }

            LiteUiPrimitives.AddHit(_fb, _hits, cx, bodyY, cardW, bodyH, LiteAction.ResumeTask, child.Pid, child.AppId);
        }

        _fb.ResetClip();

        ReadOnlySpan<LumuiAppBarItem> bar =
        [
            new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Trash, "Close all", LiteAction.KillAllTasks)
        ];
        LumuiChrome.DrawBottomAppBar(_fb, _hits, th, navH, bar);
    }

    // =========================================================================
    // TIMELINE (Full-Top Notifications & Toast History)
    // =========================================================================
    private void RenderTimelinePlane(LiteTheme th)
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);
        Boolean aura = LumosPresentationRegistry.Current.IsAuraTimeline;

        if (aura)
        {
            RenderAuraTimelinePlane(th, barH, navH, pad, fw);
            return;
        }

        _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);
        Int32 listTop = barH;

        if (_timeline.Count == 0)
        {
            LumuiChrome.DrawEmptyState(_fb, _hits, th, barH, _fb.Height - navH - _fb.Sc(8), LumuiDesignTokens.Glyphs.Bell, "All caught up");
            return;
        }

        Boolean hasDismissible = false;
        for (Int32 i = 0; i < _timeline.Count; i++)
        {
            if (_timeline[i].IsDismissible) { hasDismissible = true; break; }
        }

        Int32 appBarH = hasDismissible ? LumuiChrome.AppBarHeight(_fb) : 0;
        Int32 listBot = _fb.Height - navH - appBarH - _fb.Sc(8);

        _fb.SetClip(_fb.TransformX, _fb.TransformY + listTop, _fb.TransformX + _fb.Width, _fb.TransformY + listBot);

        Int32 y = listTop + _fb.Sc(8) - _timelineScrollPx;
        Int32 startY = listTop - _timelineScrollPx;
        Int32 railX = pad + _fb.Sc(6);
        Int32 cardX = pad + _fb.Sc(32);
        Int32 cardW = _fb.Width - cardX - pad;
        String lastSec = String.Empty;

        for (Int32 i = 0; i < _timeline.Count; i++)
        {
            TimelineEntry item = _timeline[i];
            if (!String.Equals(item.Section, lastSec, StringComparison.Ordinal))
            {
                lastSec = item.Section;
                if (y + _fb.Sc(20) >= listTop && y <= listBot)
                {
                    _fb.DrawText(pad, y + _fb.Sc(14), LumuiLocale.T(item.Section), _fb.Sc(10), 1, th.InkAccent, fw);
                }

                y += _fb.Sc(24);
            }

            Int32 ch = _fb.Sc(88);
            if (y + ch >= listTop && y <= listBot)
            {
                Int32 railW = Math.Max(2, _fb.Sc(1.0f));
                _fb.FillRect(railX + ((_fb.Sc(8) - railW) / 2), y, railW, ch + _fb.Sc(10), th.Hairline);
                Int32 sqNode = _fb.Sc(8);
                if (item.IsUnread)
                {
                    _fb.FillRect(railX, y + _fb.Sc(14), sqNode, sqNode, th.Accent);
                }
                else
                {
                    _fb.FillRect(railX, y + _fb.Sc(14), sqNode, sqNode, th.Bg);
                    _fb.StrokeRect(railX, y + _fb.Sc(14), sqNode, sqNode, _fb.Sc(1.2f), th.Ink2);
                }

                _fb.FillRect(cardX, y, cardW, ch, th.Surface);
                if (item.IsUnread)
                {
                    _fb.FillRect(cardX, y, _fb.Sc(3), ch, th.Accent);
                }

                Int32 iconSz = _fb.Sc(20);
                Boolean isSys = item.AppId.Equals("lumos", StringComparison.OrdinalIgnoreCase) || item.AppId.Equals("system", StringComparison.OrdinalIgnoreCase);
                _fb.FillRect(cardX + _fb.Sc(12), y + _fb.Sc(10), iconSz, iconSz, isSys ? th.Accent : LiteUiPrimitives.BrandColorForApp(item.AppId, th.Accent));
                if (isSys && _lumosIconWhite is not null)
                {
                    Int32 sz = _fb.Sc(14);
                    LiteUiPrimitives.BlitIconFitTinted(_fb, _lumosIconWhite, cardX + _fb.Sc(12) + ((iconSz - sz) / 2), y + _fb.Sc(10) + ((iconSz - sz) / 2), sz, sz, 0xFFFFFFU);
                }
                else
                {
                    _fb.DrawGlyphCentered(cardX + _fb.Sc(12) + (iconSz / 2), y + _fb.Sc(10) + (iconSz / 2), LiteUiPrimitives.IconForApp(item.AppId), _fb.Sc(10), 3, FramebufferCanvas.Hex(0xFFFFFF));
                }

                _fb.DrawText(cardX + _fb.Sc(40), y + _fb.Sc(24), LumuiLocale.T(item.AppName), _fb.Sc(12), 0, th.Ink2, cardW - _fb.Sc(124));

                Int32 rightPad = item.IsDismissible ? _fb.Sc(36) : _fb.Sc(12);
                Int32 tw = _fb.MeasureText(item.TimeLabel, _fb.Sc(11), 0);
                _fb.DrawText(cardX + cardW - tw - rightPad, y + _fb.Sc(24), item.TimeLabel, _fb.Sc(11), 0, th.Ink2, tw + 6);

                _fb.DrawText(cardX + _fb.Sc(12), y + _fb.Sc(48), LumuiLocale.T(item.Title), _fb.Sc(15), 1, th.Ink, cardW - _fb.Sc(28));
                _fb.DrawText(cardX + _fb.Sc(12), y + _fb.Sc(70), LumuiLocale.T(item.Body), _fb.Sc(12), 0, th.Ink2, cardW - _fb.Sc(28));

                Int32 ht = Math.Max(listTop, y);
                Int32 hb = Math.Min(listBot, y + ch);
                if (hb > ht)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, cardX, ht, item.IsDismissible ? (cardW - _fb.Sc(34)) : cardW, hb - ht, LiteAction.TimelineTap, i, item.AppId);
                }

                if (item.IsDismissible)
                {
                    Int32 dx = cardX + cardW - _fb.Sc(30);
                    Int32 dy = y + _fb.Sc(6);
                    Int32 dsz = _fb.Sc(24);
                    _fb.DrawGlyphCentered(dx + (dsz / 2), dy + (dsz / 2), 0xF00D, _fb.Sc(11), 3, th.Ink2);
                    Int32 dht = Math.Max(listTop, dy - _fb.Sc(4));
                    Int32 dhb = Math.Min(listBot, dy + dsz + _fb.Sc(8));
                    if (dhb > dht)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, dx - _fb.Sc(6), dht, dsz + _fb.Sc(12), dhb - dht, LiteAction.TimelineDismiss, i, item.Id);
                    }
                }
            }

            y += ch + _fb.Sc(10);
        }

        _timelineContentHeight = Math.Max(0, (y - startY) + _fb.Sc(14));
        LumuiChrome.DrawScrollbar(_fb, th, listTop, listBot, _timelineContentHeight, _timelineScrollPx);
        _fb.ResetClip();

        if (hasDismissible)
        {
            ReadOnlySpan<LumuiAppBarItem> bar =
            [
                new LumuiAppBarItem(LumuiDesignTokens.Glyphs.Trash, "Clear all", LiteAction.TimelineClearAll)
            ];
            LumuiChrome.DrawBottomAppBar(_fb, _hits, th, navH, bar);
        }
    }

    private void RenderAuraTimelinePlane(LiteTheme th, Int32 barH, Int32 navH, Int32 pad, Int32 fw)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;

        DrawAuraWallpaperBackdrop(0, 0, w, h, dimAlpha: (Byte)(th.IsDark ? 196 : 180), isDark: th.IsDark);

        Boolean hasDismissible = false;
        for (Int32 i = 0; i < _timeline.Count; i++)
        {
            if (_timeline[i].IsDismissible) { hasDismissible = true; break; }
        }

        // Translucent Timeline top bar
        Int32 hdrH = _fb.Sc(44);
        UInt32 hdrTop = th.IsDark ? FramebufferCanvas.Rgba(44, 51, 62, 224) : FramebufferCanvas.Rgba(246, 249, 253, 234);
        UInt32 hdrBot = th.IsDark ? FramebufferCanvas.Rgba(24, 29, 36, 232) : FramebufferCanvas.Rgba(226, 233, 242, 242);
        _fb.FillVGradAlpha(0, barH, w, hdrH, hdrTop, hdrBot);
        _fb.FillRect(0, barH + hdrH - 1, w, 1, th.Hairline);
        _fb.DrawGlyphCentered(pad + _fb.Sc(10), barH + (hdrH / 2), LumuiDesignTokens.Glyphs.Bell, _fb.Sc(15), 4, th.Accent);
        _fb.DrawText(pad + _fb.Sc(28), barH + _fb.Sc(28), LumuiLocale.T("Timeline"), _fb.Sc(16), 1, th.Ink, fw - _fb.Sc(110));

        if (hasDismissible)
        {
            String clrLbl = LumuiLocale.T("Clear all");
            Int32 clrPx = _fb.Sc(11.5f);
            Int32 clrW = Math.Max(_fb.Sc(66), _fb.MeasureText(clrLbl, clrPx, 1) + _fb.Sc(20));
            Int32 clrH = _fb.Sc(28);
            Int32 clrX = w - pad - clrW;
            Int32 clrY = barH + ((hdrH - clrH) / 2);
            UInt32 cTop = th.IsDark ? FramebufferCanvas.Rgba(68, 76, 90, 225) : FramebufferCanvas.Rgba(250, 252, 255, 234);
            UInt32 cBot = th.IsDark ? FramebufferCanvas.Rgba(34, 40, 50, 238) : FramebufferCanvas.Rgba(224, 232, 242, 242);
            _fb.FillGlossyRoundedRect(clrX, clrY, clrW, clrH, _fb.Sc(6), cTop, cBot, glossySheen: false);
            _fb.StrokeRoundedRect(clrX, clrY, clrW, clrH, _fb.Sc(6), 1, th.Hairline);
            Int32 twClr = _fb.MeasureText(clrLbl, clrPx, 1);
            _fb.DrawText(clrX + ((clrW - twClr) / 2), clrY + _fb.Sc(19), clrLbl, clrPx, 1, th.Ink, clrW - _fb.Sc(8));
            LiteUiPrimitives.AddHit(_fb, _hits, clrX - _fb.Sc(4), barH, clrW + _fb.Sc(8), hdrH, LiteAction.TimelineClearAll);
        }

        Int32 dockH = _fb.Sc(60);
        Int32 dockY = h - navH - dockH;
        Int32 listTop = barH + hdrH + _fb.Sc(8);
        Int32 listBot = dockY - _fb.Sc(10);

        if (_timeline.Count == 0)
        {
            Int32 cardH = _fb.Sc(84);
            Int32 cardY = listTop + Math.Max(_fb.Sc(24), ((listBot - listTop - cardH) / 2) - _fb.Sc(12));
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, cardY, fw, cardH, _fb.Sc(9), alpha: 196, isDark: th.IsDark);
            _fb.DrawGlyphCentered(w / 2, cardY + _fb.Sc(28), LumuiDesignTokens.Glyphs.Bell, _fb.Sc(20), 3, th.Accent);
            String caughtUp = LumuiLocale.T("All caught up");
            Int32 cw = _fb.MeasureText(caughtUp, _fb.Sc(14), 1);
            _fb.DrawText((w - cw) / 2, cardY + _fb.Sc(60), caughtUp, _fb.Sc(14), 1, th.Ink, fw - _fb.Sc(24));
        }
        else
        {
            _fb.SetClip(_fb.TransformX, _fb.TransformY + listTop, _fb.TransformX + w, _fb.TransformY + Math.Max(listTop + 1, listBot));
            Int32 y = listTop + _fb.Sc(4) - _timelineScrollPx;
            Int32 startY = listTop - _timelineScrollPx;
            String lastSec = String.Empty;

            for (Int32 i = 0; i < _timeline.Count; i++)
            {
                TimelineEntry item = _timeline[i];
                if (!String.Equals(item.Section, lastSec, StringComparison.Ordinal))
                {
                    lastSec = item.Section;
                    if (y + _fb.Sc(22) >= listTop && y <= listBot)
                    {
                        _fb.FillRect(pad, y + _fb.Sc(4), _fb.Sc(3), _fb.Sc(12), th.Accent);
                        _fb.DrawText(pad + _fb.Sc(10), y + _fb.Sc(14), LumuiLocale.T(item.Section).ToUpperInvariant(), _fb.Sc(10.5f), 1, th.InkAccent, fw - _fb.Sc(12));
                    }

                    y += _fb.Sc(24);
                }

                Int32 ch = _fb.Sc(84);
                if (y + ch >= listTop && y <= listBot)
                {
                    LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, y, fw, ch, _fb.Sc(9), alpha: 198, isDark: th.IsDark);
                    if (item.IsUnread)
                    {
                        _fb.FillRoundedRect(pad + _fb.Sc(2), y + _fb.Sc(10), _fb.Sc(3), ch - _fb.Sc(20), _fb.Sc(2), th.Accent);
                    }

                    Int32 iconSz = _fb.Sc(38);
                    Int32 ix = pad + _fb.Sc(12);
                    Int32 iy = y + ((ch - iconSz) / 2);
                    Boolean isSys = item.AppId.Equals("lumos", StringComparison.OrdinalIgnoreCase) || item.AppId.Equals("system", StringComparison.OrdinalIgnoreCase);
                    if (isSys)
                    {
                        LiteUiPrimitives.DrawAuraAppIcon(_fb, ix, iy, iconSz, th.Accent, LumuiDesignTokens.Glyphs.Lightbulb, _fb.Sc(18), glossy);
                    }
                    else
                    {
                        LiteUiPrimitives.DrawAuraBespokeIcon(_fb, item.AppId, ix, iy, iconSz, glossy);
                    }

                    Int32 tx = ix + iconSz + _fb.Sc(12);
                    Int32 rightPad = item.IsDismissible ? _fb.Sc(36) : _fb.Sc(12);
                    Int32 tw = _fb.MeasureText(item.TimeLabel, _fb.Sc(11), 1);
                    _fb.DrawText(pad + fw - tw - rightPad, y + _fb.Sc(24), item.TimeLabel, _fb.Sc(11), 1, th.InkAccent, tw + 6);

                    Int32 txtW = Math.Max(_fb.Sc(60), (pad + fw - rightPad - tw - _fb.Sc(10)) - tx);
                    _fb.DrawText(tx, y + _fb.Sc(24), LumuiLocale.T(item.AppName), _fb.Sc(11.5f), 1, th.Ink2, txtW);
                    _fb.DrawText(tx, y + _fb.Sc(46), LumuiLocale.T(item.Title), _fb.Sc(14.5f), 1, th.Ink, (pad + fw - rightPad) - tx);
                    _fb.DrawText(tx, y + _fb.Sc(66), LumuiLocale.T(item.Body), _fb.Sc(12), 0, th.Ink2, (pad + fw - rightPad) - tx);

                    Int32 ht = Math.Max(listTop, y);
                    Int32 hb = Math.Min(listBot, y + ch);
                    if (hb > ht)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, pad, ht, item.IsDismissible ? (fw - _fb.Sc(36)) : fw, hb - ht, LiteAction.TimelineTap, i, item.AppId);
                    }

                    if (item.IsDismissible)
                    {
                        Int32 dx = pad + fw - _fb.Sc(30);
                        Int32 dy = y + _fb.Sc(8);
                        Int32 dsz = _fb.Sc(22);
                        _fb.DrawGlyphCentered(dx + (dsz / 2), dy + (dsz / 2), 0xF00D, _fb.Sc(11), 3, th.Ink2);
                        Int32 dht = Math.Max(listTop, dy - _fb.Sc(4));
                        Int32 dhb = Math.Min(listBot, dy + dsz + _fb.Sc(8));
                        if (dhb > dht)
                        {
                            LiteUiPrimitives.AddHit(_fb, _hits, dx - _fb.Sc(6), dht, dsz + _fb.Sc(12), dhb - dht, LiteAction.TimelineDismiss, i, item.Id);
                        }
                    }
                }

                y += ch + _fb.Sc(10);
            }

            _timelineContentHeight = Math.Max(0, (y - startY) + _fb.Sc(14));
            LumuiChrome.DrawScrollbar(_fb, th, listTop, listBot, _timelineContentHeight, _timelineScrollPx);
            _fb.ResetClip();
        }

        LiteUiPrimitives.DrawAuraWaveDock(_fb, 0, dockY, w, dockH, 0, 1, bgDimAlpha: 0, isDark: th.IsDark);
        _fb.DrawGlyphCentered(w / 2, dockY + (dockH / 2), LumuiDesignTokens.Glyphs.House, _fb.Sc(22), 4, th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x18202C));
        LiteUiPrimitives.AddHit(_fb, _hits, w / 3, dockY, w / 3, dockH, LiteAction.GotoPlane, (Int32)ShellPlane.Today);
    }

    // =========================================================================
    // UNIVERSAL TOP STATUS BAR PULL-DOWN SHADE (Shell, Split Screen & In-App!)
    // Search + Pinnable Quick Actions + Brightness Slider + Live Notifications
    // =========================================================================
    private void OpenQuickActionsShade(Boolean focusSearch = false, Boolean animate = false, Boolean isAppMode = false)
    {
        if (_apps.Count == 0) DiscoverInstalledApps();
        RebuildTimeline();
        QuickActions.Load();
        _searchScrollPx = 0;
        _searchKeyboardOpen = focusSearch;
        if (animate && !_reducedMotion)
        {
            _shadeOpen = false;
            _shadeDragging = true;
            _shadeDragFromOpen = false;
            _shadeRevealPx = 0;
            AnimateShadeFinish(open: true, isAppMode);
            return;
        }

        _shadeOpen = true;
        _shadeDragging = false;
        _shadeDragFromOpen = false;
        _shadeRevealPx = _fb.Height;
        _needsRedraw = true;
    }

    private void CloseQuickActionsShade()
    {
        _shadeOpen = false;
        _shadeDragging = false;
        _shadeDragFromOpen = false;
        _shadeRevealPx = 0;
        _searchKeyboardOpen = false;
        _searchQuery = String.Empty;
        _searchScrollPx = 0;
        ClearAnimLayerCache();
        _needsRedraw = true;
    }

    private void RenderSearchPlane(LiteTheme th)
    {
        RenderQuickActionsShadeContent(th, isAppMode: false);
    }

    private void RenderCachedShadeComposite(LiteTheme th, Boolean isAppMode)
    {
        Int32 reveal = Math.Clamp(_shadeRevealPx, 0, _fb.Height);
        Int32 cacheKey = (isAppMode ? 1 : 0) | ((Int32)_plane << 2) | ((_startScrollPx & 0x3FF) << 6) | (_isDark ? (1 << 16) : 0);
        if (_animCacheKind != AnimCacheKind.Shade || _animCacheKey != cacheKey || _animCacheW != _fb.Width || _animCacheH != _fb.Height)
        {
            // Render static background screen ONCE into _animLayerBg (including Status Bar + Soft Nav Bar)
            _fb.ResetTransformAndClip();
            if (isAppMode)
            {
                _appHost?.Render(_fb, _hits, th);
                LiteTheme statusTh = (_appHost?.PreferDarkStatusBar ?? (_standaloneAppId == "camera"))
                    ? LiteUiPrimitives.ResolveTheme(isDark: true, _accentIdx)
                    : th;
                DrawShellStatusBar(statusTh, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
            }
            else if (_splitHost is { IsActive: true })
            {
                _splitHost.Render(_fb, _hits, th, LumuiChrome.StatusBarHeight(_fb), NavBarHeight, _apps);
                DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
            }
            else
            {
                RenderSinglePlane(_plane, th);
                DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
                if (_tileSettingsAppId is not null)
                {
                    RenderStartTileSettingsOverlay(th);
                }
            }

            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerBg);

            // Render static Quick Actions Shade ONCE into _animLayerFg
            _hits.Clear();
            _fb.ResetTransformAndClip();
            RenderQuickActionsShadeContent(th, isAppMode);
            _fb.CaptureBackbufferLayer(ref _animLayerFg);
            _hits.Clear();

            _animCacheKind = AnimCacheKind.Shade;
            _animCacheKey = cacheKey;
            _animCacheW = _fb.Width;
            _animCacheH = _fb.Height;
        }

        // 60 FPS GPU-or-software 2-layer composite with hardware dim scrim
        Int32 w = _fb.Width;
        Int32 maxContentY = Math.Max(0, _fb.Height - NavBarHeight);
        Int32 clampedReveal = Math.Clamp(reveal, 0, maxContentY);
        Byte scrimAlpha = (Byte)Math.Clamp((clampedReveal * 165) / Math.Max(1, _fb.Height), 0, 165);
        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame();
        if (clampedReveal > 0)
        {
            rb.DrawLayerQuad(_animLayerFg!, 0, Math.Max(0, maxContentY - clampedReveal), w, clampedReveal, 0, 0, w, clampedReveal);
        }

        Int32 botRows = maxContentY - clampedReveal;
        if (botRows > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, clampedReveal, w, botRows, 0, clampedReveal, w, botRows, dimAlpha: scrimAlpha);
        }

        if (NavBarHeight > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, maxContentY, w, NavBarHeight, 0, maxContentY, w, NavBarHeight);
        }

        _fb.EndCompositorFrame();
    }

    private void RenderCachedAuraDragFrame(LiteTheme th)
    {
        AuraHomeItem? dragged = _auraDragItem;
        if (dragged is null)
        {
            RenderAuraHomePlane(th);
            return;
        }

        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Boolean showDock = LumosPresentationRegistry.Current.HasAuraBottomDock;
        (Int32 GridX, Int32 GridY, Int32 CellW, Int32 RowH, Int32 Cols, Int32 Rows, Int32 IconSz, Int32 DockY, Int32 DockH) g = _auraGridGeom;
        Int32 hoverCol = -1;
        Int32 hoverRow = -1;
        Boolean hoverRemove = _auraDragY < barH + _fb.Sc(58);
        Boolean hoverDockLeft = !dragged.IsWidget && showDock && _auraDragY >= g.DockY && _auraDragX < (w / 3);
        Boolean hoverDockRight = !dragged.IsWidget && showDock && _auraDragY >= g.DockY && _auraDragX >= ((w * 2) / 3);
        if (!hoverRemove && !hoverDockLeft && !hoverDockRight && g.CellW > 0 && g.RowH > 0)
        {
            Int32 colOffsetPx = ((dragged.ColSpan - 1) * g.CellW) / 2;
            hoverCol = Math.Clamp((_auraDragX - g.GridX - colOffsetPx) / g.CellW, 0, Math.Max(0, g.Cols - dragged.ColSpan));
            hoverRow = Math.Clamp((_auraDragY - g.GridY) / g.RowH, 0, Math.Max(0, g.Rows - dragged.RowSpan));
        }

        Int32 cacheKey = HashCode.Combine(
            HashCode.Combine(_auraHomePage, hoverCol, hoverRow, hoverRemove, hoverDockLeft, hoverDockRight),
            dragged.AppId, dragged.IsWidget, _isDark);

        if (_animCacheKind != AnimCacheKind.AuraDrag || _animCacheKey != cacheKey || _animCacheW != w || _animCacheH != h)
        {
            _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
            _hits.Clear();
            _fb.ResetTransformAndClip();
            RenderAuraHomePlaneForPage(th, _auraHomePage, recordInteractiveRects: false, drawWallpaper: true, drawDock: true, drawDraggedOverlay: false);
            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, navH, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerBg);
            _animCacheKind = AnimCacheKind.AuraDrag;
            _animCacheKey = cacheKey;
            _animCacheW = w;
            _animCacheH = h;
        }

        _fb.BeginCompositorFrame();
        _fb.RenderBackend.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
        _fb.EndCompositorFrame();

        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        Int32 pad = _fb.Sc(12);
        Int32 fw = w - (pad * 2);
        if (dragged.IsWidget)
        {
            Int32 fwDrag = Math.Min(fw, (dragged.ColSpan * g.CellW) - _fb.Sc(4));
            Int32 fhDrag = Math.Min(g.RowH - _fb.Sc(8), _fb.Sc(88));
            Int32 fx = Math.Clamp(_auraDragX - (fwDrag / 2), _fb.Sc(4), w - fwDrag - _fb.Sc(4));
            Int32 fy = Math.Clamp(_auraDragY - (fhDrag / 2), barH, h - navH - fhDrag);
            _fb.FillRoundedRect(fx + _fb.Sc(3), fy + _fb.Sc(6), fwDrag, fhDrag, _fb.Sc(9), FramebufferCanvas.Rgba(0, 0, 0, 132));
            RenderAuraLiveWidgetCard(th, dragged, fx, fy, fwDrag, fhDrag, pres.IsAuraLiveWidgets, recordHits: false);
            _fb.StrokeRoundedRect(fx, fy, fwDrag, fhDrag, _fb.Sc(7), _fb.Sc(2), th.Accent);
        }
        else
        {
            Int32 floatSz = (g.IconSz * 116) / 100;
            Int32 fx = Math.Clamp(_auraDragX - (floatSz / 2), _fb.Sc(4), w - floatSz - _fb.Sc(4));
            Int32 fy = Math.Clamp(_auraDragY - (floatSz / 2) - _fb.Sc(14), barH, h - navH - floatSz);
            _fb.FillRoundedRect(fx + _fb.Sc(3), fy + _fb.Sc(6), floatSz, floatSz, _fb.Sc(12), FramebufferCanvas.Rgba(0, 0, 0, 128));
            if (pres.IsAuraAppIcons)
            {
                LiteUiPrimitives.DrawAuraBespokeIcon(_fb, dragged.AppId, fx, fy, floatSz, pres.AuraGlossyIcons);
            }
            else
            {
                _fb.FillRect(fx, fy, floatSz, floatSz, LiteUiPrimitives.BrandColorForApp(dragged.AppId, th.Accent));
                _fb.DrawGlyphCentered(fx + (floatSz / 2), fy + (floatSz / 2), LiteUiPrimitives.IconForApp(dragged.AppId), (floatSz * 46) / 100, 3, FramebufferCanvas.Hex(0xFFFFFF));
            }
        }
    }

    private Int32 ComputeAuraSwipeSignature()
    {
        HashCode hc = new();
        hc.Add(0x41555241);
        hc.Add(_isDark);
        hc.Add(_accentIdx);
        hc.Add(LumosPresentationRegistry.Current.HasAuraBottomDock);
        hc.Add(LumosPresentationRegistry.Current.IsAuraAppIcons);
        hc.Add(LumosPresentationRegistry.Current.AuraGlossyIcons);
        hc.Add(LumosPresentationRegistry.Current.IsAuraLiveWidgets);
        hc.Add(AuraLayout.PageCount);
        hc.Add(_homeWallpaperPath);
        hc.Add(_tileWeatherTemp);
        hc.Add(_batteryPct);
        hc.Add(LumosClockSettings.GetLocalNow().Minute);
        for (Int32 p = 0; p < AuraLayout.PageCount; p++)
        {
            List<AuraHomeItem> pageItems = AuraLayout.GetItemsOnPage(p, _apps);
            hc.Add(pageItems.Count);
            for (Int32 i = 0; i < pageItems.Count; i++)
            {
                AuraHomeItem it = pageItems[i];
                hc.Add(it.Page);
                hc.Add(it.Col);
                hc.Add(it.Row);
                hc.Add(it.ColSpan);
                hc.Add(it.RowSpan);
                hc.Add(it.IsWidget);
                hc.Add(it.AppId);
            }
        }

        return hc.ToHashCode();
    }

    private void ValidateAuraPrewarmCache(Int32 sig, Int32 w, Int32 h)
    {
        if (_auraPrewarmSig != sig || _auraPrewarmW != w || _auraPrewarmH != h)
        {
            _auraPrewarmedPages.Clear();
            _auraPrewarmBackdropPage = -1;
            _auraPrewarmSig = sig;
            _auraPrewarmW = w;
            _auraPrewarmH = h;
        }
    }

    private void CaptureAuraBackdropLayer(LiteTheme th, Int32 pipPage)
    {
        Int32 aw = _fb.Width;
        Int32 ah = _fb.Height;
        Boolean showDock = LumosPresentationRegistry.Current.HasAuraBottomDock;
        _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
        _fb.ResetTransformAndClip();
        DrawAuraWallpaperBackdrop(0, 0, aw, ah, isDark: th.IsDark);
        if (showDock)
        {
            RenderAuraWaveDockOverlay(th, pipPage, recordInteractiveRects: false, hoverDockLeft: false, hoverDockRight: false);
        }

        DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
        List<HitBox> scratchHits = [];
        LiteUiPrimitives.DrawSoftNavBar(_fb, scratchHits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
        _fb.CaptureBackbufferLayer(ref _auraPrewarmedBackdrop);
        _auraPrewarmBackdropPage = pipPage;
    }

    private PremulSprite CaptureAuraPageSprite(LiteTheme th, Int32 pageIdx, Int32 abarH, Int32 aDockClipBot)
    {
        Int32 aw = _fb.Width;
        _fb.SetClip(0, abarH, aw, aDockClipBot);
        _fb.FillRect(0, abarH, aw, aDockClipBot - abarH, 0xFF000000U);
        RenderAuraHomePlaneForPage(th, pageIdx, recordInteractiveRects: false, drawWallpaper: false, drawDock: false);
        _fb.CopyBackbufferBand(abarH, aDockClipBot, ref _animAuraBlackScratch);

        _fb.FillRect(0, abarH, aw, aDockClipBot - abarH, 0xFFFFFFFFU);
        RenderAuraHomePlaneForPage(th, pageIdx, recordInteractiveRects: false, drawWallpaper: false, drawDock: false);
        PremulSprite sprite = _fb.ExtractPremulSpriteFromBlackWhite(_animAuraBlackScratch!, abarH, aDockClipBot);
        _fb.ResetTransformAndClip();
        _auraPrewarmedPages[pageIdx] = sprite;
        return sprite;
    }

    /// <summary>
    /// Incrementally pre-warms the Aura static backdrop and current/neighbor page sprites during idle
    /// (one asset per idle tick, preserving the live backbuffer) so horizontal homescreen swipes start
    /// with 0 ms delay at 60 FPS from the very first finger pixel!
    /// </summary>
    private void PrewarmOneAuraSwipeAssetIfIdle()
    {
        Int32 aw = _fb.Width;
        Int32 ah = _fb.Height;
        if (aw <= 0 || ah <= 0) return;
        Int32 sig = ComputeAuraSwipeSignature();
        ValidateAuraPrewarmCache(sig, aw, ah);

        Int32 abarH = LumuiChrome.StatusBarHeight(_fb);
        Int32 acontentY = Math.Max(abarH, ah - NavBarHeight);
        Boolean showDock = LumosPresentationRegistry.Current.HasAuraBottomDock;
        Int32 aDockClipBot = showDock ? Math.Max(abarH, acontentY - (_fb.IsLandscape ? _fb.Sc(64) : _fb.Sc(76))) : acontentY;
        if (aDockClipBot <= abarH) return;

        Boolean needBackdrop = _auraPrewarmedBackdrop is null || _auraPrewarmBackdropPage != _auraHomePage;
        Int32 pageToWarm = -1;
        if (!needBackdrop)
        {
            if (!_auraPrewarmedPages.ContainsKey(_auraHomePage)) pageToWarm = _auraHomePage;
            else if (_auraHomePage + 1 < AuraLayout.PageCount && !_auraPrewarmedPages.ContainsKey(_auraHomePage + 1)) pageToWarm = _auraHomePage + 1;
            else if (_auraHomePage - 1 >= 0 && !_auraPrewarmedPages.ContainsKey(_auraHomePage - 1)) pageToWarm = _auraHomePage - 1;
            else return;
        }

        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        _fb.CopyBackbufferTo(ref _auraPrewarmBbBackup);
        if (needBackdrop)
        {
            CaptureAuraBackdropLayer(th, _auraHomePage);
        }
        else if (pageToWarm >= 0)
        {
            CaptureAuraPageSprite(th, pageToWarm, abarH, aDockClipBot);
        }

        // Restore the exact presented backbuffer so screenshots & hit testing remain 100% intact
        _fb.RestoreBackbufferFrom(_auraPrewarmBbBackup);
    }

    private void RenderCachedHorizontalPlaneDrag(LiteTheme th)
    {
        ShellPlane? neighbor = ResolveHorizontalNeighbor(_plane, _dragOffsetX);
        Int32 auraTargetPage = _auraPageDragTarget >= 0 ? _auraPageDragTarget : ResolveAuraDragTargetPage(_dragOffsetX);
        Boolean auraPageSlide = LumosPresentationRegistry.Current.IsAuraLauncher &&
            _plane == ShellPlane.Today &&
            (neighbor == ShellPlane.Today || neighbor is null);

        // 0-delay 60 FPS Aura Home multi-page swipe & edge bounce:
        // Reuses idle-prewarmed static backdrop + row-span-trimmed premultiplied page sprites so swipes
        // engage instantly with 0 ms startup hitch and composite only the active body band (<1.5 ms/frame)!
        if (auraPageSlide)
        {
            Int32 aw = _fb.Width;
            Int32 ah = _fb.Height;
            Int32 abarH = LumuiChrome.StatusBarHeight(_fb);
            Int32 acontentY = Math.Max(abarH, ah - NavBarHeight);
            Int32 adx = Math.Clamp(_dragOffsetX, -aw, aw);
            Boolean showDock = LumosPresentationRegistry.Current.HasAuraBottomDock;
            Int32 aDockClipBot = showDock ? Math.Max(abarH, acontentY - (_fb.IsLandscape ? _fb.Sc(64) : _fb.Sc(76))) : acontentY;
            Int32 sig = ComputeAuraSwipeSignature();
            ValidateAuraPrewarmCache(sig, aw, ah);

            if (_auraPrewarmedBackdrop is null || _auraPrewarmBackdropPage != _auraHomePage)
            {
                CaptureAuraBackdropLayer(th, _auraHomePage);
            }

            if (aDockClipBot > abarH)
            {
                if (!_auraPrewarmedPages.TryGetValue(_auraHomePage, out _animAuraPageCurSprite))
                {
                    _animAuraPageCurSprite = CaptureAuraPageSprite(th, _auraHomePage, abarH, aDockClipBot);
                }

                if (auraTargetPage >= 0)
                {
                    if (!_auraPrewarmedPages.TryGetValue(auraTargetPage, out _animAuraPageNextSprite))
                    {
                        _animAuraPageNextSprite = CaptureAuraPageSprite(th, auraTargetPage, abarH, aDockClipBot);
                    }
                }
                else
                {
                    _animAuraPageNextSprite = null;
                }
            }

            Int32 auraCacheKey = HashCode.Combine(sig, _auraHomePage, auraTargetPage);
            if (_animCacheKind != AnimCacheKind.PlaneH || _animCacheKey != auraCacheKey || _animCacheW != aw || _animCacheH != ah)
            {
                _hits.Clear();
                _animCacheKind = AnimCacheKind.PlaneH;
                _animCacheKey = auraCacheKey;
                _animCacheW = aw;
                _animCacheH = ah;
                _animAuraLastPipPage = -1;
            }

            Int32 pipPage = (auraTargetPage >= 0 && Math.Abs(adx) > (aw / 2)) ? auraTargetPage : _auraHomePage;
            ILumosRenderBackend arb = _fb.RenderBackend;
            _fb.BeginCompositorFrame();
            if (_animAuraLastPipPage != pipPage || aDockClipBot <= abarH)
            {
                arb.DrawLayerQuad(_auraPrewarmedBackdrop!, 0, 0, aw, ah, 0, 0, aw, ah);
                _pendingPresentDirtyY = 0;
                _pendingPresentDirtyH = -1;
            }
            else
            {
                Int32 bandH = aDockClipBot - abarH;
                arb.DrawLayerQuad(_auraPrewarmedBackdrop!, 0, abarH, aw, bandH, 0, abarH, aw, bandH);
                _pendingPresentDirtyY = abarH;
                _pendingPresentDirtyH = bandH;
            }

            _fb.EndCompositorFrame();

            // If user crossed the midpoint to another page, redraw ONLY the dock pip strip in 0.05 ms
            if (showDock && pipPage != _auraHomePage && _animAuraLastPipPage != pipPage)
            {
                Int32 dockY = acontentY - _fb.Sc(64);
                Int32 pipBandTop = Math.Max(abarH, dockY - _fb.Sc(14));
                _fb.SetClip(0, pipBandTop, aw, dockY);
                DrawAuraWallpaperBackdrop(0, 0, aw, ah, isDark: th.IsDark);
                Int32 pipSz = Math.Max(4, _fb.Sc(4.5f));
                Int32 pipGap = Math.Max(4, _fb.Sc(4.5f));
                Int32 pipY = dockY - _fb.Sc(9);
                _fb.FillRect(0, pipY + (pipSz / 2), aw, 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 76) : FramebufferCanvas.Rgba(24, 34, 48, 64));
                if (AuraLayout.PageCount > 1)
                {
                    Int32 leftPips = Math.Max(1, pipPage + 1);
                    Int32 rightPips = Math.Max(1, AuraLayout.PageCount - pipPage);
                    for (Int32 i = 0; i < leftPips; i++)
                    {
                        UInt32 pCol = i == leftPips - 1
                            ? (th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x161D26))
                            : (th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 130) : FramebufferCanvas.Rgba(24, 34, 48, 110));
                        _fb.FillRect(_fb.Sc(10) + (i * (pipSz + pipGap)), pipY, pipSz, pipSz, pCol);
                    }

                    for (Int32 i = 0; i < rightPips; i++)
                    {
                        UInt32 pCol = i == 0 && pipPage + 1 < AuraLayout.PageCount
                            ? (th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 190) : FramebufferCanvas.Rgba(24, 34, 48, 165))
                            : (th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 120) : FramebufferCanvas.Rgba(24, 34, 48, 100));
                        _fb.FillRect(aw - _fb.Sc(10) - pipSz - (i * (pipSz + pipGap)), pipY, pipSz, pipSz, pCol);
                    }
                }

                _fb.ResetClip();
            }

            _animAuraLastPipPage = pipPage;

            if (aDockClipBot > abarH)
            {
                _fb.SetClip(0, abarH, aw, aDockClipBot);
                _fb.BlitPremulSprite(_animAuraPageCurSprite, adx, abarH);
                if (_animAuraPageNextSprite is not null)
                {
                    Int32 nextOffX = adx > 0 ? (adx - aw) : (adx + aw);
                    _fb.BlitPremulSprite(_animAuraPageNextSprite, nextOffX, abarH);
                }

                _fb.ResetTransformAndClip();
            }

            return;
        }

        Int32 dir = _dragOffsetX > 0 ? 1 : -1;
        Int32 nbVal = neighbor.HasValue ? (Int32)neighbor.Value : 15;
        Int32 auraBits = auraPageSlide ? (((_auraHomePage & 7) << 20) | ((auraTargetPage & 7) << 23) | (1 << 26)) : 0;
        Int32 cacheKey = ((Int32)_plane) | (nbVal << 4) | ((dir > 0 ? 1 : 0) << 8) | (_isDark ? 512 : 0) | ((_startScrollPx & 0x3FF) << 10) | auraBits;
        if (_animCacheKind != AnimCacheKind.PlaneH || _animCacheKey != cacheKey || _animCacheW != _fb.Width || _animCacheH != _fb.Height)
        {
            _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
            _hits.Clear();
            _fb.ResetTransformAndClip();
            if (auraPageSlide)
            {
                RenderAuraHomePlaneForPage(th, _auraHomePage, recordInteractiveRects: false);
            }
            else
            {
                RenderSinglePlane(_plane, th);
            }

            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerBg);
            _animBgHits.Clear();
            _animBgHits.AddRange(_hits);
            _animBgStartTiles.Clear();
            if (_plane == ShellPlane.Today) _animBgStartTiles.AddRange(_renderedStartTiles);
            _animBgAllAppsRows.Clear();
            if (_plane == ShellPlane.AllApps) _animBgAllAppsRows.AddRange(_allAppsRowRects);

            _hits.Clear();
            _fb.ResetTransformAndClip();
            if (auraPageSlide)
            {
                RenderAuraHomePlaneForPage(th, auraTargetPage, recordInteractiveRects: false);
            }
            else if (neighbor is { } nb)
            {
                RenderSinglePlane(nb, th);
            }
            else if (LumosPresentationRegistry.Current.IsAuraLauncher)
            {
                DrawAuraWallpaperBackdrop(0, 0, _fb.Width, _fb.Height, isDark: th.IsDark);
            }
            else
            {
                _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);
            }

            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerFg);
            _animFgHits.Clear();
            _animFgHits.AddRange(_hits);
            _animFgStartTiles.Clear();
            if (neighbor == ShellPlane.Today) _animFgStartTiles.AddRange(_renderedStartTiles);
            _animFgAllAppsRows.Clear();
            if (neighbor == ShellPlane.AllApps) _animFgAllAppsRows.AddRange(_allAppsRowRects);
            _hits.Clear();

            _animCacheKind = AnimCacheKind.PlaneH;
            _animCacheKey = cacheKey;
            _animCacheW = _fb.Width;
            _animCacheH = _fb.Height;
        }

        Int32 w = _fb.Width;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 contentY = Math.Max(barH, _fb.Height - NavBarHeight);
        Boolean keepAuraDockStatic = auraPageSlide && LumosPresentationRegistry.Current.HasAuraBottomDock;
        Int32 staticDockH = keepAuraDockStatic ? Math.Min(Math.Max(0, contentY - barH), _fb.Sc(76)) : 0;
        Int32 dockTopY = contentY - staticDockH;
        Int32 bodyH = Math.Max(0, dockTopY - barH);
        Int32 dx = Math.Clamp(_dragOffsetX, -w, w);
        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame();
        if (barH > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
        }

        if (bodyH > 0)
        {
            if (dx > 0)
            {
                // Swiping right: neighbor enters from left [0..dx), current slides right [dx..w)
                rb.DrawLayerQuad(_animLayerFg!, w - dx, barH, dx, bodyH, 0, barH, dx, bodyH);
                if (w - dx > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, barH, w - dx, bodyH, dx, barH, w - dx, bodyH);
                }
            }
            else
            {
                // Swiping left: current slides left [0..w+dx), neighbor enters from right [w+dx..w)
                Int32 splitX = w + dx;
                if (splitX > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, -dx, barH, splitX, bodyH, 0, barH, splitX, bodyH);
                }

                Int32 rightW = w - splitX;
                if (rightW > 0)
                {
                    rb.DrawLayerQuad(_animLayerFg!, 0, barH, rightW, bodyH, splitX, barH, rightW, bodyH);
                }
            }
        }

        // Keep the Aura bottom dock and page-pip strip anchored in place while Home pages slide above it
        if (staticDockH > 0)
        {
            ILumosRenderLayer dockLayer = Math.Abs(dx) > (w / 2) ? _animLayerFg! : _animLayerBg!;
            rb.DrawLayerQuad(dockLayer, 0, dockTopY, w, staticDockH, 0, dockTopY, w, staticDockH);
        }

        if (NavBarHeight > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, contentY, w, NavBarHeight, 0, contentY, w, NavBarHeight);
        }

        _fb.EndCompositorFrame();
    }

    private void RenderCachedVerticalPlaneDrag(LiteTheme th)
    {
        ShellPlane? planeNb = ResolveVerticalNeighbor(_plane, _dragOffsetY);
        Int32 dir = _dragOffsetY > 0 ? 1 : -1;
        Int32 nbCode = planeNb.HasValue ? (Int32)planeNb.Value : 15;
        Int32 cacheKey = ((Int32)_plane) | (nbCode << 8) | ((dir > 0 ? 1 : 0) << 15) | (_isDark ? 65536 : 0);

        if (_animCacheKind != AnimCacheKind.PlaneV || _animCacheKey != cacheKey || _animCacheW != _fb.Width || _animCacheH != _fb.Height)
        {
            _animCacheFmOn = FmRadio.ReadStatus().IsPoweredOn;
            _hits.Clear();
            _fb.ResetTransformAndClip();
            RenderSinglePlane(_plane, th);
            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerBg);
            _animBgHits.Clear();
            _animBgHits.AddRange(_hits);
            _animBgStartTiles.Clear();
            if (_plane == ShellPlane.Today) _animBgStartTiles.AddRange(_renderedStartTiles);

            _hits.Clear();
            _fb.ResetTransformAndClip();
            if (planeNb is { } nb)
            {
                RenderSinglePlane(nb, th);
            }
            else
            {
                _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);
            }

            DrawShellStatusBar(th, onLightHero: false, _animCacheFmOn);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.CaptureBackbufferLayer(ref _animLayerFg);
            _animFgHits.Clear();
            _animFgHits.AddRange(_hits);
            _animFgStartTiles.Clear();
            if (planeNb == ShellPlane.Today) _animFgStartTiles.AddRange(_renderedStartTiles);
            _hits.Clear();

            _animCacheKind = AnimCacheKind.PlaneV;
            _animCacheKey = cacheKey;
            _animCacheW = _fb.Width;
            _animCacheH = _fb.Height;
        }

        Int32 w = _fb.Width;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 contentY = Math.Max(barH, _fb.Height - NavBarHeight);
        Int32 bodyH = Math.Max(0, contentY - barH);
        Int32 dy = Math.Clamp(_dragOffsetY, -bodyH, bodyH);
        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame();
        if (barH > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
        }

        if (bodyH > 0)
        {
            if (dy > 0)
            {
                // Dragging downward: neighbor enters from top, current slides down
                rb.DrawLayerQuad(_animLayerFg!, 0, contentY - dy, w, dy, 0, barH, w, dy);
                if (bodyH - dy > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, barH, w, bodyH - dy, 0, barH + dy, w, bodyH - dy);
                }
            }
            else
            {
                // Dragging upward: current slides up, neighbor enters from bottom
                Int32 splitH = bodyH + dy;
                if (splitH > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, barH - dy, w, splitH, 0, barH, w, splitH);
                }

                Int32 botH = bodyH - splitH;
                if (botH > 0)
                {
                    rb.DrawLayerQuad(_animLayerFg!, 0, barH, w, botH, 0, barH + splitH, w, botH);
                }
            }
        }

        if (NavBarHeight > 0)
        {
            rb.DrawLayerQuad(_animLayerBg!, 0, contentY, w, NavBarHeight, 0, contentY, w, NavBarHeight);
        }

        _fb.EndCompositorFrame();
    }

    private void RenderQuickActionsShade(LiteTheme th, Boolean isAppMode)
    {
        Int32 reveal = Math.Clamp(_shadeDragging ? _shadeRevealPx : (_shadeOpen ? _fb.Height : 0), 0, _fb.Height);
        if (reveal <= 0) return;

        // Only dim the uncovered region below the shade (zero wasted blend under opaque shade!)
        Int32 maxContentY = _fb.Height - NavBarHeight;
        if (reveal < maxContentY)
        {
            Byte scrimAlpha = (Byte)Math.Clamp((reveal * 165) / Math.Max(1, _fb.Height), 0, 165);
            _fb.ResetTransformAndClip();
            _fb.FillRect(0, reveal, _fb.Width, maxContentY - reveal, FramebufferCanvas.Rgba(8, 10, 16, scrimAlpha));
        }

        Int32 shiftY = reveal - _fb.Height;
        _fb.SetTransform(0, shiftY);
        RenderQuickActionsShadeContent(th, isAppMode);
        _fb.ResetTransformAndClip();
    }

    private void RenderQuickActionsShadeContent(LiteTheme th, Boolean isAppMode)
    {
        if (LumosPresentationRegistry.Current.IsAuraActionCenter && String.IsNullOrEmpty(_searchQuery))
        {
            RenderAuraShadeContent(th, isAppMode);
            return;
        }

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        Int32 fw = _fb.Width - (pad * 2);
        Int32 handleH = _fb.Sc(24);
        Int32 kbH = _searchKeyboardOpen ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: !String.IsNullOrEmpty(_searchQuery)) : 0;
        Int32 kbTop = _fb.Height - navH - kbH;
        Int32 contentBot = kbTop - (_searchKeyboardOpen ? _fb.Sc(4) : handleH);

        _fb.FillRect(0, 0, _fb.Width, _fb.Height - navH, th.Bg);
        DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);

        if (_fb.TransformX == 0 && _fb.TransformY == 0)
        {
            _searchQaRects.Clear();
        }

        Int32 sh = _fb.Sc(44);
        Int32 clearW = _fb.Sc(36);

        if (!String.IsNullOrEmpty(_searchQuery))
        {
            Int32 sy = barH + _fb.Sc(8);
            _fb.FillRect(pad, sy, fw, sh, th.Surface);
            _fb.DrawGlyphCentered(pad + _fb.Sc(16), sy + (sh / 2), 0xF002, _fb.Sc(15), 3, th.Accent);
            String disp = _searchKeyboardOpen ? _searchQuery + "|" : _searchQuery;
            _fb.DrawText(pad + _fb.Sc(38), sy + _fb.Sc(28), disp, _fb.Sc(17), 0, th.Ink, fw - clearW - _fb.Sc(46));
            _fb.FillRect(pad, sy + sh - _fb.Sc(2), fw, _fb.Sc(2), _searchKeyboardOpen ? th.Accent : th.Hairline);
            LiteUiPrimitives.AddHit(_fb, _hits, pad, sy, fw - clearW, sh, LiteAction.SearchFocusInput);
            LiteUiPrimitives.DrawIconButton(_fb, _hits, pad + fw - clearW, sy + _fb.Sc(4), clearW, sh - _fb.Sc(8), 0, 0, th.Ink, 0xF00D, _fb.Sc(15), 3, LiteAction.ClearSearch, 1);

            Int32 y = sy + sh + _fb.Sc(14);
            _fb.DrawText(pad, y + _fb.Sc(10), LumuiLocale.T("RESULTS"), _fb.Sc(10), 1, th.InkAccent, fw);
            y += _fb.Sc(20);
            Int32 shown = 0;
            for (Int32 i = 0; i < _apps.Count && shown < 7 && y + _fb.Sc(46) < contentBot - _fb.Sc(48); i++)
            {
                String locName = LumuiLocale.T(_apps[i].Name);
                if (_apps[i].Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    locName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                    _apps[i].Id.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    Int32 rh = _fb.Sc(44);
                    Int32 sq = _fb.Sc(30);
                    _fb.FillRect(pad, y + _fb.Sc(7), sq, sq, LiteUiPrimitives.BrandColorForApp(_apps[i].Id, th.Accent));
                    _fb.DrawGlyphCentered(pad + (sq / 2), y + _fb.Sc(7) + (sq / 2), LiteUiPrimitives.IconForApp(_apps[i].Id), _fb.Sc(13), 3, FramebufferCanvas.Hex(0xFFFFFF));
                    _fb.DrawText(pad + sq + _fb.Sc(12), y + _fb.Sc(28), locName, _fb.Sc(15), 0, th.Ink, fw - sq - _fb.Sc(20));
                    _fb.FillRect(pad, y + rh - 1, fw, 1, th.Hairline);
                    LiteUiPrimitives.AddHit(_fb, _hits, pad, y, fw, rh, LiteAction.LaunchApp, i, _apps[i].Id);
                    y += rh + _fb.Sc(2);
                    shown++;
                }
            }

            if (y + _fb.Sc(44) < contentBot)
            {
                Int32 rh = _fb.Sc(42);
                _fb.FillRect(pad, y, fw, rh, th.Surface);
                _fb.DrawGlyphCentered(pad + _fb.Sc(18), y + (rh / 2), 0xF0AC, _fb.Sc(15), 3, th.Accent);
                _fb.DrawText(pad + _fb.Sc(38), y + _fb.Sc(26), LumuiLocale.T($"Search web for \"{_searchQuery}\""), _fb.Sc(13), 1, th.Ink, fw - _fb.Sc(48));
                LiteUiPrimitives.AddHit(_fb, _hits, pad, y, fw, rh, LiteAction.LaunchApp, 0, $"browser:search:{_searchQuery}");
            }
        }
        else
        {
            // Full-page smooth scroll: Search bar + Quick Actions + Brightness Slider + Live Notifications!
            Int32 clipTop = barH;
            Int32 clipBot = contentBot;
            Int32 viewH = Math.Max(_fb.Sc(120), clipBot - clipTop);
            _searchScrollPx = Math.Clamp(_searchScrollPx, 0, Math.Max(0, _searchContentHeight - viewH));

            _fb.SetClip(_fb.TransformX, _fb.TransformY + clipTop, _fb.TransformX + _fb.Width, _fb.TransformY + clipBot);
            Int32 cy = clipTop - _searchScrollPx;
            Int32 startY = cy;

            // 1. Search Bar
            Int32 sy = cy + _fb.Sc(8);
            if (sy + sh >= clipTop && sy <= clipBot)
            {
                _fb.FillRect(pad, sy, fw, sh, th.Surface);
                _fb.DrawGlyphCentered(pad + _fb.Sc(16), sy + (sh / 2), 0xF002, _fb.Sc(15), 3, th.Accent);
                String disp = _searchKeyboardOpen ? "|" : LumuiLocale.T("Search apps, actions, web");
                _fb.DrawText(pad + _fb.Sc(38), sy + _fb.Sc(28), disp, _fb.Sc(16), 0, !_searchKeyboardOpen ? th.Ink2 : th.Ink, fw - clearW - _fb.Sc(46));
                _fb.FillRect(pad, sy + sh - _fb.Sc(2), fw, _fb.Sc(2), _searchKeyboardOpen ? th.Accent : th.Hairline);
                Int32 ht = Math.Max(clipTop, sy);
                Int32 hb = Math.Min(clipBot, sy + sh);
                if (hb > ht)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, pad, ht, fw - clearW, hb - ht, LiteAction.SearchFocusInput);
                    LiteUiPrimitives.DrawIconButton(_fb, _hits, pad + fw - clearW, Math.Max(clipTop, sy + _fb.Sc(4)), clearW, Math.Max(1, Math.Min(clipBot, sy + sh - _fb.Sc(4)) - Math.Max(clipTop, sy + _fb.Sc(4))), 0, 0, th.Ink, 0xF00D, _fb.Sc(15), 3, LiteAction.ShadeClose);
                }
            }

            cy = sy + sh + _fb.Sc(14);

            // 2. Pinnable Quick Actions Grid
            if (cy + _fb.Sc(22) >= clipTop && cy <= clipBot)
            {
                _fb.DrawText(pad, cy + _fb.Sc(10), LumuiLocale.T("QUICK ACTIONS"), _fb.Sc(10), 1, th.InkAccent, fw - _fb.Sc(96));
                String editLbl = LumuiLocale.T("Customize ›");
                Int32 editW = _fb.MeasureText(editLbl, _fb.Sc(11), 1);
                _fb.DrawText(pad + fw - editW, cy + _fb.Sc(10), editLbl, _fb.Sc(11), 1, th.Ink2, editW + 6);
                Int32 htTop = Math.Max(cy - _fb.Sc(6), clipTop);
                Int32 htBot = Math.Min(cy + _fb.Sc(20), clipBot);
                if (htBot > htTop)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, pad + fw - editW - _fb.Sc(14), htTop, editW + _fb.Sc(20), htBot - htTop, LiteAction.OpenQuickActionsCustomizer);
                }
            }

            cy += _fb.Sc(18);

            IReadOnlyList<String> pinned = QuickActions.PinnedIds;
            Int32 qaCols = _fb.IsLandscape ? 6 : 3;
            Int32 qGap = _fb.Sc(8);
            Int32 qw = (fw - (qGap * (qaCols - 1))) / qaCols;
            Int32 qh = _fb.Sc(56);
            Int32 count = Math.Min(LumosQuickActionStore.MaxPinned, pinned.Count);
            Int32 rows = Math.Max(1, (count + qaCols - 1) / qaCols);

            for (Int32 i = 0; i < count; i++)
            {
                Int32 col = i % qaCols;
                Int32 row = i / qaCols;
                Int32 tx = pad + (col * (qw + qGap));
                Int32 ty = cy + (row * (qh + qGap));
                if (ty + qh < clipTop || ty > clipBot) continue;

                (Int32 Glyph, String State, String Label, Boolean Active, LiteAction Act, String? Str) tile = ResolveQuickActionTile(pinned[i]);
                UInt32 bg = tile.Active ? th.Accent : th.Surface;
                UInt32 fg = tile.Active ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink;
                UInt32 sub = tile.Active ? FramebufferCanvas.Hex(0xF0DCE6) : th.Ink2;

                _fb.FillRect(tx, ty, qw, qh, bg);
                _fb.StrokeRect(tx, ty, qw, qh, _fb.Sc(1.0f), tile.Active ? th.Accent : th.Hairline);
                _fb.DrawGlyphCentered(tx + _fb.Sc(18), ty + _fb.Sc(18), tile.Glyph, _fb.Sc(13.5f), 3, fg);

                String locState = LumuiLocale.T(tile.State);
                String locLabel = LumuiLocale.T(tile.Label);
                Int32 sw = _fb.MeasureText(locState, _fb.Sc(10), 0);
                _fb.DrawText(tx + qw - Math.Min(sw, qw - _fb.Sc(38)) - _fb.Sc(8), ty + _fb.Sc(20), locState, _fb.Sc(10), 0, sub, qw - _fb.Sc(38));
                _fb.DrawText(tx + _fb.Sc(10), ty + qh - _fb.Sc(11), locLabel, _fb.Sc(11), 1, fg, qw - _fb.Sc(16));

                Int32 visTop = Math.Max(ty, clipTop);
                Int32 visBot = Math.Min(ty + qh, clipBot);
                if (visBot > visTop)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, tx, visTop, qw, visBot - visTop, tile.Act, 0, tile.Str);
                    if (_fb.TransformX == 0 && _fb.TransformY == 0)
                    {
                        _searchQaRects.Add((pinned[i], tx, visTop, qw, visBot - visTop));
                    }
                }
            }

            cy += (rows * (qh + qGap)) + _fb.Sc(6);

            // 3. Smooth touch Brightness Slider
            Int32 slH = _fb.Sc(46);
            if (cy + slH >= clipTop && cy <= clipBot)
            {
                String bLbl = _brightnessPreset == BrightnessPresetMode.Automatic ? "Brightness (Auto)" : "Brightness";
                LiteUiPrimitives.DrawSlider(_fb, th, pad, cy, fw, 0xF185, bLbl, _brightnessPct, 5, out slH);
                if (_fb.TransformX == 0 && _fb.TransformY == 0)
                {
                    Int32 slVisTop = Math.Max(cy, clipTop);
                    Int32 slVisBot = Math.Min(cy + slH, clipBot);
                    if (slVisBot > slVisTop)
                    {
                        SetBrightnessSliderBounds(pad + _fb.Sc(12), slVisTop, fw - _fb.Sc(24), slVisBot - slVisTop);
                    }
                }
            }
            else if (_fb.TransformX == 0 && _fb.TransformY == 0)
            {
                SetBrightnessSliderBounds(0, 0, 0, 0);
            }

            cy += slH + _fb.Sc(18);

            // 4. Clean LUMUI Notifications Center directly in the Shade!
            Boolean hasDismissible = false;
            for (Int32 i = 0; i < _timeline.Count; i++)
            {
                if (_timeline[i].IsDismissible) { hasDismissible = true; break; }
            }

            if (cy + _fb.Sc(22) >= clipTop && cy <= clipBot)
            {
                String notifTitle = _timeline.Count > 0 ? LumuiLocale.T($"NOTIFICATIONS  ·  {_timeline.Count}") : LumuiLocale.T("NOTIFICATIONS");
                _fb.DrawText(pad, cy + _fb.Sc(10), notifTitle, _fb.Sc(10), 1, th.InkAccent, fw - _fb.Sc(128));
                Int32 rightX = pad + fw;
                if (!isAppMode)
                {
                    String tlLbl = LumuiLocale.T("Timeline ›");
                    Int32 tlW = _fb.MeasureText(tlLbl, _fb.Sc(11), 1);
                    rightX -= tlW;
                    _fb.DrawText(rightX, cy + _fb.Sc(10), tlLbl, _fb.Sc(11), 1, th.Ink2, tlW + 4);
                    Int32 htTop = Math.Max(cy - _fb.Sc(6), clipTop);
                    Int32 htBot = Math.Min(cy + _fb.Sc(20), clipBot);
                    if (htBot > htTop)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, rightX - _fb.Sc(6), htTop, tlW + _fb.Sc(12), htBot - htTop, LiteAction.ShadeOpenTimeline);
                    }

                    rightX -= _fb.Sc(14);
                }

                if (hasDismissible)
                {
                    String clrLbl = LumuiLocale.T("Clear all");
                    Int32 clrW = _fb.MeasureText(clrLbl, _fb.Sc(11), 1);
                    rightX -= clrW;
                    _fb.DrawText(rightX, cy + _fb.Sc(10), clrLbl, _fb.Sc(11), 1, th.InkAccent, clrW + 4);
                    Int32 htTop = Math.Max(cy - _fb.Sc(6), clipTop);
                    Int32 htBot = Math.Min(cy + _fb.Sc(20), clipBot);
                    if (htBot > htTop)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, rightX - _fb.Sc(6), htTop, clrW + _fb.Sc(12), htBot - htTop, LiteAction.ShadeNotificationClearAll);
                    }
                }
            }

            cy += _fb.Sc(20);

            if (_timeline.Count == 0)
            {
                Int32 emptyH = _fb.Sc(54);
                if (cy + emptyH >= clipTop && cy <= clipBot)
                {
                    _fb.FillRect(pad, cy, fw, emptyH, th.Surface);
                    _fb.StrokeRect(pad, cy, fw, emptyH, Math.Max(1, _fb.Sc(1.0f)), th.Hairline);
                    _fb.DrawGlyphCentered(pad + _fb.Sc(22), cy + (emptyH / 2), LumuiDesignTokens.Glyphs.Bell, _fb.Sc(14), 3, th.Ink2);
                    _fb.DrawText(pad + _fb.Sc(42), cy + _fb.Sc(31), LumuiLocale.T("No new notifications"), _fb.Sc(13.5f), 0, th.Ink2, fw - _fb.Sc(54));
                }

                cy += emptyH + _fb.Sc(12);
            }
            else
            {
                Int32 cardH = _fb.Sc(78);
                Int32 maxShow = Math.Min(12, _timeline.Count);
                for (Int32 i = 0; i < maxShow; i++)
                {
                    TimelineEntry item = _timeline[i];
                    if (cy + cardH >= clipTop && cy <= clipBot)
                    {
                        _fb.FillRect(pad, cy, fw, cardH, th.Surface);
                        _fb.StrokeRect(pad, cy, fw, cardH, Math.Max(1, _fb.Sc(1.0f)), th.Hairline);
                        if (item.IsUnread)
                        {
                            _fb.FillRect(pad, cy, _fb.Sc(3), cardH, th.Accent);
                        }

                        Int32 iconSz = _fb.Sc(20);
                        Boolean isSys = item.AppId.Equals("lumos", StringComparison.OrdinalIgnoreCase) || item.AppId.Equals("system", StringComparison.OrdinalIgnoreCase);
                        _fb.FillRect(pad + _fb.Sc(12), cy + _fb.Sc(10), iconSz, iconSz, isSys ? th.Accent : LiteUiPrimitives.BrandColorForApp(item.AppId, th.Accent));
                        if (isSys && _lumosIconWhite is not null)
                        {
                            Int32 sz = _fb.Sc(13);
                            LiteUiPrimitives.BlitIconFitTinted(_fb, _lumosIconWhite, pad + _fb.Sc(12) + ((iconSz - sz) / 2), cy + _fb.Sc(10) + ((iconSz - sz) / 2), sz, sz, 0xFFFFFFU);
                        }
                        else
                        {
                            _fb.DrawGlyphCentered(pad + _fb.Sc(12) + (iconSz / 2), cy + _fb.Sc(10) + (iconSz / 2), LiteUiPrimitives.IconForApp(item.AppId), _fb.Sc(10), 3, FramebufferCanvas.Hex(0xFFFFFF));
                        }

                        _fb.DrawText(pad + _fb.Sc(38), cy + _fb.Sc(24), LumuiLocale.T(item.AppName), _fb.Sc(11.5f), 0, th.Ink2, fw - _fb.Sc(120));
                        Int32 rPad = item.IsDismissible ? _fb.Sc(34) : _fb.Sc(12);
                        Int32 tw = _fb.MeasureText(item.TimeLabel, _fb.Sc(10.5f), 0);
                        _fb.DrawText(pad + fw - tw - rPad, cy + _fb.Sc(24), item.TimeLabel, _fb.Sc(10.5f), 0, th.Ink2, tw + 6);

                        _fb.DrawText(pad + _fb.Sc(12), cy + _fb.Sc(45), LumuiLocale.T(item.Title), _fb.Sc(14), 1, th.Ink, fw - _fb.Sc(28));
                        _fb.DrawText(pad + _fb.Sc(12), cy + _fb.Sc(64), LumuiLocale.T(item.Body), _fb.Sc(11.5f), 0, th.Ink2, fw - _fb.Sc(28));

                        Int32 ht = Math.Max(clipTop, cy);
                        Int32 hb = Math.Min(clipBot, cy + cardH);
                        if (hb > ht)
                        {
                            LiteUiPrimitives.AddHit(_fb, _hits, pad, ht, item.IsDismissible ? (fw - _fb.Sc(34)) : fw, hb - ht, LiteAction.ShadeNotificationTap, i, item.AppId);
                        }

                        if (item.IsDismissible)
                        {
                            Int32 dx = pad + fw - _fb.Sc(30);
                            Int32 dy = cy + _fb.Sc(6);
                            Int32 dsz = _fb.Sc(24);
                            _fb.DrawGlyphCentered(dx + (dsz / 2), dy + (dsz / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(11), 3, th.Ink2);
                            Int32 dht = Math.Max(clipTop, dy - _fb.Sc(4));
                            Int32 dhb = Math.Min(clipBot, dy + dsz + _fb.Sc(8));
                            if (dhb > dht)
                            {
                                LiteUiPrimitives.AddHit(_fb, _hits, dx - _fb.Sc(6), dht, dsz + _fb.Sc(12), dhb - dht, LiteAction.ShadeNotificationDismiss, i, item.Id);
                            }
                        }
                    }

                    cy += cardH + _fb.Sc(8);
                }
            }

            _searchContentHeight = (cy - startY) + _fb.Sc(16);
            LumuiChrome.DrawScrollbar(_fb, th, clipTop, clipBot, _searchContentHeight, _searchScrollPx);
            _fb.ResetClip();
        }

        // Sleek LUMUI bottom pull-up handle strip
        if (!_searchKeyboardOpen)
        {
            Int32 hy = _fb.Height - navH - handleH;
            _fb.FillRect(0, hy, _fb.Width, handleH, th.Bg);
            _fb.FillRect(0, hy, _fb.Width, 1, th.Hairline);
            Int32 pillW = _fb.Sc(46);
            Int32 pillH = Math.Max(3, _fb.Sc(3.5f));
            _fb.FillRect((_fb.Width - pillW) / 2, hy + ((handleH - pillH) / 2), pillW, pillH, th.Ink2);
            LiteUiPrimitives.AddHit(_fb, _hits, 0, hy, _fb.Width, handleH, LiteAction.ShadeClose);
        }

        if (_searchKeyboardOpen)
        {
            String[]? suggestions = String.IsNullOrEmpty(_searchQuery)
                ? null
                : BuildSearchSuggestions(_searchQuery);
            LiteUiPrimitives.DrawWp75Keyboard(_fb, _hits, th, kbTop, _keyboardLayer, LiteUiPrimitives.LangNames[_langIdx], suggestions, KbInteraction);
        }
    }

    internal (Int32 Glyph, String State, String Label, Boolean Active, LiteAction Act, String? Str) ResolveQuickActionTileForDesktop(String id)
        => ResolveQuickActionTile(id);

    internal Boolean ExecuteQuickActionFromDesktop(String id, out String? launchAppTarget)
    {
        launchAppTarget = null;
        (_, _, _, _, LiteAction act, String? str) = ResolveQuickActionTile(id);
        if (act == LiteAction.LaunchApp && !String.IsNullOrEmpty(str))
        {
            launchAppTarget = str;
            return true;
        }

        if (act == LiteAction.LockSleep)
        {
            LockFromDesktop();
            return true;
        }

        DispatchAction(new HitBox(0, 0, 0, 0, act, 0, str), isAppMode: false, 0, 0);
        return false;
    }

    private (Int32 Glyph, String State, String Label, Boolean Active, LiteAction Act, String? Str) ResolveQuickActionTile(String id)
    {
        if (id == "wifi")
        {
            WifiLiveSnapshot w = LumosWifiManager.ReadSnapshot();
            String st = w.IsConnected && !String.IsNullOrEmpty(w.ConnectedSsid)
                ? (w.ConnectedSsid.Length > 7 ? w.ConnectedSsid[..7] : w.ConnectedSsid)
                : (_wifiOn ? "On" : "Off");
            return (0xF1EB, st, "Wi-Fi", _wifiOn || w.IsConnected, LiteAction.ToggleWifi, null);
        }

        if (id == "bluetooth")
        {
            BluetoothLiveSnapshot bt = LumosBluetoothManager.ReadSnapshot();
            String st = !bt.HasAdapter ? "N/A" : (bt.IsEnabled ? "On" : "Off");
            return (LumuiDesignTokens.Glyphs.Bluetooth, st, "Bluetooth", bt.IsEnabled, LiteAction.ToggleBluetooth, null);
        }

        if (id == "location")
        {
            Boolean on = AppContext.Location.IsEnabled;
            return (LumuiDesignTokens.Glyphs.LocationDot, on ? "On" : "Off", "Location", on, LiteAction.ToggleLocation, null);
        }

        if (id == "torch")
        {
            Boolean hw = LumosFlashlightController.HasHardwareFlashLed;
            Boolean on = hw ? LumosFlashlightController.IsTorchOn() : _screenTorchOn;
            return (LumuiDesignTokens.Glyphs.Bolt, on ? "On" : "Off", "Flashlight", on, LiteAction.ToggleScreenTorch, null);
        }

        if (id == "brightness")
        {
            String st = _brightnessPreset switch
            {
                BrightnessPresetMode.Low => "Low",
                BrightnessPresetMode.Medium => "Medium",
                BrightnessPresetMode.High => "High",
                BrightnessPresetMode.VeryHigh => "Very high",
                BrightnessPresetMode.Automatic => "Auto",
                _ => $"{_brightnessPct}%"
            };
            Boolean active = _brightnessPreset is BrightnessPresetMode.Automatic or BrightnessPresetMode.High or BrightnessPresetMode.VeryHigh;
            return (LumuiDesignTokens.Glyphs.Sun, st, "Brightness", active, LiteAction.CycleBrightnessPreset, null);
        }

        return id switch
        {
            "audio_out" => BuildAudioOutQuickAction(),
            "dark" => (0xF186, _isDark ? "Dark" : "Light", _isDark ? "Dark" : "Light", _isDark, LiteAction.ToggleDark, null),
            "auto_rotate" => (LumuiDesignTokens.Glyphs.Refresh, _autoRotateEnabled ? "On" : "Off", "Auto-rotate", _autoRotateEnabled, LiteAction.ToggleAutoRotate, null),
            "cap_glow" => (0xF0EB, _capGlowEnabled ? "On" : "Off", "Key glow", _capGlowEnabled, LiteAction.ToggleCapGlow, null),
            "saver" => (0xF06C, _batterySaver ? "On" : "Off", "Battery saver", _batterySaver, LiteAction.ToggleSaver, null),
            "camera" => (0xF030, "Open", "Camera", false, LiteAction.LaunchApp, "camera"),
            "browser" => (0xF0AC, "Web", "Browser", false, LiteAction.LaunchApp, "browser"),
            "nav_bar" => (0xF0C9, _navBarMode == VirtualNavBarMode.AlwaysOn ? "On" : (_navBarMode == VirtualNavBarMode.AlwaysOff ? "Off" : "Auto"), "Nav bar", _navBarMode == VirtualNavBarMode.AlwaysOn, LiteAction.CycleNavBarMode, null),
            "music" => (0xF001, _nowPlayingActive ? "Play" : "Open", "Music", _nowPlayingActive, LiteAction.LaunchApp, "music"),
            "settings" => (0xF53F, "Style", "Personalize", false, LiteAction.LaunchApp, "settings:personalization"),
            "compass" => (LumuiDesignTokens.Glyphs.Compass, "Open", "Compass", false, LiteAction.LaunchApp, "compass"),
            "recorder" => (LumuiDesignTokens.Glyphs.Microphone, "Open", "Recorder", false, LiteAction.LaunchApp, "recorder"),
            "calculator" => (LumuiDesignTokens.Glyphs.Calculator, "Open", "Calculator", false, LiteAction.LaunchApp, "calculator"),
            "notes" => (LumuiDesignTokens.Glyphs.StickyNote, "Open", "Notes", false, LiteAction.LaunchApp, "notes"),
            "clock" => (LumuiDesignTokens.Glyphs.Clock, "Open", "Clock", false, LiteAction.LaunchApp, "clock"),
            "battery" => (LumuiDesignTokens.Glyphs.BatteryFull, $"{_batteryPct}%", "Battery", false, LiteAction.LaunchApp, "battery"),
            _ => (0xF023, "Sleep", "Lock", false, LiteAction.LockSleep, null)
        };
    }

    private (Int32 Glyph, String State, String Label, Boolean Active, LiteAction Action, String? StrParam) BuildAudioOutQuickAction()
    {
        String key = LumosAlsaAudioEngine.GetActiveOutputKey();
        if (key == LumosAudioOutputStore.OutputUsb)
        {
            String st = LumosCompanionAudioBridge.IsCompanionConnected ? "Connected" : "PC";
            return (LumuiDesignTokens.Glyphs.Usb, st, "USB", true, LiteAction.ToggleAudioOutput, null);
        }

        if (LumosAudioOutputStore.IsBluetoothKey(key))
        {
            String btName = LumosAlsaAudioEngine.GetActiveOutputShortLabel();
            String label = btName.Length > 12 ? btName[..12] : btName;
            return (LumuiDesignTokens.Glyphs.Bluetooth, "Connected", label, true, LiteAction.ToggleAudioOutput, null);
        }

        if (key == LumosAudioOutputStore.OutputHeadphones)
        {
            return (LumuiDesignTokens.Glyphs.Headphones, _wiredHeadsetConnected ? "Connected" : "On", "Headphones", true, LiteAction.ToggleAudioOutput, null);
        }

        return (LumuiDesignTokens.Glyphs.VolumeHigh, $"{_volumePct}%", "Speaker", false, LiteAction.ToggleAudioOutput, null);
    }

    private String[] BuildSearchSuggestions(String query)
    {
        List<String> list = [];
        for (Int32 i = 0; i < _apps.Count && list.Count < 4; i++)
        {
            if (_apps[i].Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
                _apps[i].Id.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(_apps[i].Name.ToLowerInvariant());
            }
        }

        if (list.Count == 0)
        {
            list.Add(query.ToLowerInvariant());
            list.Add("browser");
            list.Add("settings");
        }

        return [.. list];
    }

    private Boolean IsPinRequiredActive() => _pinEnabled && _pinRequiredForUnlock && LumosPasscodeStore.HasPin();

    private void ComputePasscodeLayout(out Int32 pad, out Int32 gap, out Int32 fw, out Int32 kw, out Int32 kh, out Int32 keypadY, out Int32 panelY, out Int32 panelH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        pad = _fb.Sc(14);
        gap = _fb.Sc(8);
        fw = w - (pad * 2);
        kw = (fw - (gap * 2)) / 3;
        kh = _fb.Sc(58);
        Int32 keypadH = (4 * kh) + (3 * gap);
        Int32 bottomPad = navH + _fb.Sc(22);
        keypadY = h - bottomPad - keypadH;
        Int32 promptBandH = _fb.Sc(76);
        panelY = Math.Max(barH + _fb.Sc(72), keypadY - promptBandH);
        panelH = Math.Max(1, h - panelY);
    }

    private void RenderAuraShadeContent(LiteTheme th, Boolean isAppMode)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = _fb.Sc(12);
        Int32 fw = w - (pad * 2);
        UInt32 indicatorCol = th.Accent;
        UInt32 inkAccentCol = th.InkAccent;
        Int32 gripH = _fb.Sc(24);
        Int32 kbH = _searchKeyboardOpen ? LiteUiPrimitives.KeyboardHeight(_fb, showSuggestions: !String.IsNullOrEmpty(_searchQuery)) : 0;
        Int32 kbTop = h - navH - kbH;
        Int32 contentBot = kbTop - (_searchKeyboardOpen ? _fb.Sc(4) : gripH);

        DrawAuraWallpaperBackdrop(0, 0, w, h - navH, dimAlpha: (Byte)(th.IsDark ? 214 : 196), isDark: th.IsDark);
        DrawShellStatusBar(th, onLightHero: !th.IsDark, FmRadio.ReadStatus().IsPoweredOn);

        if (_fb.TransformX == 0 && _fb.TransformY == 0)
        {
            _searchQaRects.Clear();
        }

        Int32 clipTop = barH;
        Int32 clipBot = Math.Max(clipTop + _fb.Sc(80), contentBot);
        Int32 viewH = Math.Max(_fb.Sc(120), clipBot - clipTop);
        _searchScrollPx = Math.Clamp(_searchScrollPx, 0, Math.Max(0, _searchContentHeight - viewH));

        _fb.SetClip(_fb.TransformX, _fb.TransformY + clipTop, _fb.TransformX + w, _fb.TransformY + clipBot);
        Int32 y = clipTop + _fb.Sc(8) - _searchScrollPx;
        Int32 startY = clipTop - _searchScrollPx;

        // 1. Translucent Search bar
        Int32 sh = _fb.Sc(40);
        Int32 clearW = _fb.Sc(34);
        if (y + sh >= clipTop && y <= clipBot)
        {
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, y, fw, sh, _fb.Sc(6), alpha: 216, isDark: th.IsDark);
            _fb.DrawGlyphCentered(pad + _fb.Sc(16), y + (sh / 2), LumuiDesignTokens.Glyphs.Search, _fb.Sc(14), 3, indicatorCol);
            String disp = _searchKeyboardOpen ? "|" : LumuiLocale.T("Search apps, actions, web");
            _fb.DrawText(pad + _fb.Sc(36), y + _fb.Sc(25), disp, _fb.Sc(14), 0, _searchKeyboardOpen ? th.Ink : th.Ink2, fw - clearW - _fb.Sc(44));
            Int32 ht = Math.Max(clipTop, y);
            Int32 hb = Math.Min(clipBot, y + sh);
            if (hb > ht)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, pad, ht, fw - clearW, hb - ht, LiteAction.SearchFocusInput);
                _fb.DrawGlyphCentered(pad + fw - (clearW / 2), y + (sh / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(13), 3, th.Ink2);
                LiteUiPrimitives.AddHit(_fb, _hits, pad + fw - clearW, ht, clearW, hb - ht, LiteAction.ShadeClose);
            }
        }

        y += sh + _fb.Sc(10);

        // 2. Quick Actions header + Customize link
        if (y + _fb.Sc(20) >= clipTop && y <= clipBot)
        {
            _fb.DrawText(pad, y + _fb.Sc(11), LumuiLocale.T("QUICK ACTIONS"), _fb.Sc(10), 1, inkAccentCol, fw - _fb.Sc(96));
            String editLbl = LumuiLocale.T("Customize ›");
            Int32 editW = _fb.MeasureText(editLbl, _fb.Sc(11), 1);
            _fb.DrawText(pad + fw - editW, y + _fb.Sc(11), editLbl, _fb.Sc(11), 1, th.Ink2, editW + 6);
            Int32 htTop = Math.Max(y - _fb.Sc(6), clipTop);
            Int32 htBot = Math.Min(y + _fb.Sc(20), clipBot);
            if (htBot > htTop)
            {
                LiteUiPrimitives.AddHit(_fb, _hits, pad + fw - editW - _fb.Sc(14), htTop, editW + _fb.Sc(20), htBot - htTop, LiteAction.OpenQuickActionsCustomizer);
            }
        }

        y += _fb.Sc(18);

        // 3. Dynamic Aura Power Control Bar(s) driven 100% by QuickActions.PinnedIds!
        IReadOnlyList<String> pinned = QuickActions.PinnedIds;
        Int32 count = Math.Min(LumosQuickActionStore.MaxPinned, pinned.Count);
        Int32 cols = count <= 5
            ? Math.Max(1, count)
            : (_fb.IsLandscape ? 6 : (count == 6 || count == 9 ? 3 : 4));
        Int32 rows = Math.Max(1, (count + cols - 1) / cols);
        Int32 rowH = _fb.Sc(64);
        Int32 rowGap = _fb.Sc(8);
        Int32 segW = fw / Math.Max(1, cols);

        for (Int32 r = 0; r < rows; r++)
        {
            Int32 rowY = y + (r * (rowH + rowGap));
            if (rowY + rowH < clipTop || rowY > clipBot) continue;

            Int32 rowStart = r * cols;
            Int32 rowCount = Math.Min(cols, count - rowStart);
            if (rowCount <= 0) break;

            Int32 cardW = (rowCount == cols) ? fw : (rowCount * segW);
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, rowY, cardW, rowH, _fb.Sc(6), alpha: 224, isDark: th.IsDark);

            for (Int32 c = 0; c < rowCount; c++)
            {
                Int32 idx = rowStart + c;
                String qaId = pinned[idx];
                (Int32 Glyph, String State, String Label, Boolean Active, LiteAction Act, String? Str) tile = ResolveQuickActionTile(qaId);
                Int32 sx = pad + (c * segW);
                Int32 cw = (c == rowCount - 1 && rowCount == cols) ? ((pad + fw) - sx) : segW;
                Int32 scx = sx + (cw / 2);

                if (c > 0)
                {
                    _fb.FillRect(sx, rowY + _fb.Sc(6), 1, rowH - _fb.Sc(12), th.Hairline);
                }

                UInt32 icoCol = tile.Active ? th.Ink : th.Ink2;
                _fb.DrawGlyphCentered(scx, rowY + _fb.Sc(22), tile.Glyph, _fb.Sc(16), 4, icoCol);

                String loc = LumuiLocale.T(tile.Label);
                Int32 lblPx = _fb.Sc(9.5f);
                Int32 lw = Math.Min(cw - _fb.Sc(6), _fb.MeasureText(loc, lblPx, 0));
                _fb.DrawText(scx - (lw / 2), rowY + _fb.Sc(43), loc, lblPx, 0, icoCol, cw - _fb.Sc(4));

                Int32 barW = Math.Max(_fb.Sc(16), cw - _fb.Sc(14));
                _fb.FillRect(sx + ((cw - barW) / 2), rowY + rowH - _fb.Sc(8), barW, _fb.Sc(4),
                    tile.Active ? indicatorCol : (th.IsDark ? FramebufferCanvas.Hex(0x3B414A) : th.Hairline));

                Int32 visTop = Math.Max(rowY, clipTop);
                Int32 visBot = Math.Min(rowY + rowH, clipBot);
                if (visBot > visTop)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, sx, visTop, cw, visBot - visTop, tile.Act, 0, tile.Str);
                    if (_fb.TransformX == 0 && _fb.TransformY == 0)
                    {
                        _searchQaRects.Add((qaId, sx, visTop, cw, visBot - visTop));
                    }
                }
            }
        }

        y += (rows * rowH) + (Math.Max(0, rows - 1) * rowGap) + _fb.Sc(12);

        // 4. Smoked-glass Brightness Slider
        Int32 slH = _fb.Sc(46);
        if (y + slH >= clipTop && y <= clipBot)
        {
            String bLbl = _brightnessPreset == BrightnessPresetMode.Automatic ? "Brightness (Auto)" : "Brightness";
            LiteUiPrimitives.DrawSlider(_fb, th, pad, y, fw, LumuiDesignTokens.Glyphs.Sun, bLbl, _brightnessPct, 0, out slH);
            if (_fb.TransformX == 0 && _fb.TransformY == 0)
            {
                Int32 slVisTop = Math.Max(y, clipTop);
                Int32 slVisBot = Math.Min(y + slH, clipBot);
                if (slVisBot > slVisTop)
                {
                    SetBrightnessSliderBounds(pad + _fb.Sc(12), slVisTop, fw - _fb.Sc(24), slVisBot - slVisTop);
                }
            }
        }
        else if (_fb.TransformX == 0 && _fb.TransformY == 0)
        {
            SetBrightnessSliderBounds(0, 0, 0, 0);
        }

        y += slH + _fb.Sc(14);

        // 5. Notifications satin divider bar with Clear all & Timeline links
        Boolean hasDismissible = false;
        for (Int32 i = 0; i < _timeline.Count; i++)
        {
            if (_timeline[i].IsDismissible) { hasDismissible = true; break; }
        }

        Int32 secH = _fb.Sc(24);
        if (y + secH >= clipTop && y <= clipBot)
        {
            UInt32 secTop = th.IsDark ? FramebufferCanvas.Rgba(56, 62, 72, 220) : FramebufferCanvas.Rgba(240, 244, 250, 232);
            UInt32 secBot = th.IsDark ? FramebufferCanvas.Rgba(34, 38, 46, 230) : FramebufferCanvas.Rgba(222, 230, 240, 240);
            _fb.FillVGradAlpha(0, y, w, secH, secTop, secBot);
            _fb.FillRect(0, y, w, 1, th.Hairline);
            _fb.FillRect(0, y + secH - 1, w, 1, th.Hairline);
            String notifTitle = _timeline.Count > 0 ? LumuiLocale.T($"NOTIFICATIONS  ·  {_timeline.Count}") : LumuiLocale.T("NOTIFICATIONS");
            _fb.DrawText(pad, y + _fb.Sc(16), notifTitle, _fb.Sc(10.5f), 1, th.Ink, fw - _fb.Sc(130));

            Int32 rightX = pad + fw;
            Int32 htTop = Math.Max(y - _fb.Sc(4), clipTop);
            Int32 htBot = Math.Min(y + secH + _fb.Sc(4), clipBot);
            if (!isAppMode)
            {
                String tlLbl = LumuiLocale.T("Timeline ›");
                Int32 tlW = _fb.MeasureText(tlLbl, _fb.Sc(10.5f), 1);
                rightX -= tlW;
                _fb.DrawText(rightX, y + _fb.Sc(16), tlLbl, _fb.Sc(10.5f), 1, th.Ink2, tlW + 4);
                if (htBot > htTop)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, rightX - _fb.Sc(6), htTop, tlW + _fb.Sc(12), htBot - htTop, LiteAction.ShadeOpenTimeline);
                }

                rightX -= _fb.Sc(14);
            }

            if (hasDismissible)
            {
                String clrLbl = LumuiLocale.T("Clear all");
                Int32 clrW = _fb.MeasureText(clrLbl, _fb.Sc(10.5f), 1);
                rightX -= clrW;
                _fb.DrawText(rightX, y + _fb.Sc(16), clrLbl, _fb.Sc(10.5f), 1, inkAccentCol, clrW + 4);
                if (htBot > htTop)
                {
                    LiteUiPrimitives.AddHit(_fb, _hits, rightX - _fb.Sc(6), htTop, clrW + _fb.Sc(12), htBot - htTop, LiteAction.ShadeNotificationClearAll);
                }
            }
        }

        y += secH + _fb.Sc(8);

        if (_timeline.Count == 0)
        {
            Int32 emptyH = _fb.Sc(58);
            if (y + emptyH >= clipTop && y <= clipBot)
            {
                LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, y, fw, emptyH, _fb.Sc(6), alpha: 196, isDark: th.IsDark);
                _fb.DrawGlyphCentered(pad + _fb.Sc(24), y + (emptyH / 2), LumuiDesignTokens.Glyphs.Bell, _fb.Sc(15), 3, th.Ink2);
                _fb.DrawText(pad + _fb.Sc(46), y + _fb.Sc(35), LumuiLocale.T("No new notifications"), _fb.Sc(13.5f), 0, th.Ink2, fw - _fb.Sc(58));
            }

            y += emptyH + _fb.Sc(10);
        }
        else
        {
            Int32 cardH = _fb.Sc(62);
            Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;
            for (Int32 i = 0; i < _timeline.Count; i++)
            {
                TimelineEntry ev = _timeline[i];
                if (y + cardH >= clipTop && y <= clipBot)
                {
                    LiteUiPrimitives.DrawAuraSmokedCard(_fb, pad, y, fw, cardH, _fb.Sc(6), alpha: 204, isDark: th.IsDark);
                    LiteUiPrimitives.DrawAuraBespokeIcon(_fb, ev.AppId, pad + _fb.Sc(10), y + _fb.Sc(12), _fb.Sc(38), glossy);
                    Int32 rightPad = ev.IsDismissible ? _fb.Sc(34) : _fb.Sc(12);
                    _fb.DrawText(pad + _fb.Sc(58), y + _fb.Sc(26), LumuiLocale.T(ev.Title), _fb.Sc(13.5f), 1, th.Ink, fw - _fb.Sc(58) - rightPad);
                    _fb.DrawText(pad + _fb.Sc(58), y + _fb.Sc(46), LumuiLocale.T(ev.Body), _fb.Sc(11.5f), 0, th.Ink2, fw - _fb.Sc(58) - rightPad);

                    Int32 visTop = Math.Max(y, clipTop);
                    Int32 visBot = Math.Min(y + cardH, clipBot);
                    if (visBot > visTop)
                    {
                        LiteUiPrimitives.AddHit(_fb, _hits, pad, visTop, ev.IsDismissible ? (fw - _fb.Sc(36)) : fw, visBot - visTop, LiteAction.ShadeNotificationTap, i, ev.AppId);
                        if (ev.IsDismissible)
                        {
                            Int32 dx = pad + fw - _fb.Sc(28);
                            _fb.DrawGlyphCentered(dx + _fb.Sc(10), y + (cardH / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(12), 3, th.Ink2);
                            LiteUiPrimitives.AddHit(_fb, _hits, dx - _fb.Sc(6), visTop, _fb.Sc(34), visBot - visTop, LiteAction.ShadeNotificationDismiss, i, ev.Id);
                        }
                    }
                }

                y += cardH + _fb.Sc(8);
            }
        }

        _searchContentHeight = Math.Max(0, (y - startY) + _fb.Sc(10));
        LumuiChrome.DrawScrollbar(_fb, th, clipTop, clipBot, _searchContentHeight, _searchScrollPx);
        _fb.ResetClip();

        if (_searchKeyboardOpen)
        {
            LiteUiPrimitives.DrawWp75Keyboard(_fb, _hits, th, kbTop, _keyboardLayer, LiteUiPrimitives.LangNames[_langIdx], suggestions: null, kbState: KbInteraction);
            return;
        }

        // Bottom shade pull bar with subtle etched grip lines
        Int32 gripY = h - navH - gripH;
        UInt32 gripTop = th.IsDark ? FramebufferCanvas.Hex(0x464E59) : FramebufferCanvas.Hex(0xD8E2EE);
        UInt32 gripBot = th.IsDark ? FramebufferCanvas.Hex(0x1E2228) : FramebufferCanvas.Hex(0xC0CCD9);
        _fb.FillVGradAlpha(0, gripY, w, gripH, gripTop, gripBot);
        _fb.FillRect(0, gripY, w, 1, th.Hairline);
        Int32 gw = _fb.Sc(44);
        Int32 gx = (w - gw) / 2;
        _fb.FillRect(gx, gripY + _fb.Sc(8), gw, _fb.Sc(2), th.IsDark ? FramebufferCanvas.Hex(0xBCC6D4) : FramebufferCanvas.Hex(0x526072));
        _fb.FillRect(gx, gripY + _fb.Sc(13), gw, _fb.Sc(2), th.IsDark ? FramebufferCanvas.Hex(0x8892A0) : FramebufferCanvas.Hex(0x768598));
        LiteUiPrimitives.AddHit(_fb, _hits, 0, gripY - _fb.Sc(8), w, gripH + _fb.Sc(8), LiteAction.ShadeClose);
    }

    private void RenderLockScreenComposite(LiteTheme th)
    {
        Boolean requirePin = IsPinRequiredActive();
        if (requirePin && _lockCurtainDismissed && _dragOffsetY == 0)
        {
            ClearAnimLayerCache();
            RenderPasscodeScreen(th);
            return;
        }

        ComputePasscodeLayout(out _, out _, out _, out _, out _, out _, out Int32 panelY, out Int32 panelH);
        Int32 maxTravel = requirePin ? panelH : _fb.Height;
        Int32 curtainOffY = Math.Clamp(_dragOffsetY, -maxTravel, 0);

        if (curtainOffY < 0)
        {
            Int32 w = _fb.Width;
            Int32 h = _fb.Height;
            Int32 barH = LumuiChrome.StatusBarHeight(_fb);

            // 60 FPS cached 2-layer Lock Curtain drag:
            // - When PIN is required: PIN panel glides UP attached directly underneath the Lock Screen curtain!
            // - When PIN is not required: full Lock Screen curtain slides up to reveal the Start screen.
            Int32 cacheKey = (requirePin ? 1 : 0) | ((Int32)_plane << 2) | ((_startScrollPx & 0x3FF) << 6) | (_isDark ? (1 << 16) : 0) | ((_pinBuffer.Length & 31) << 17);
            if (_animCacheKind != AnimCacheKind.LockCurtain || _animCacheKey != cacheKey || _animCacheW != w || _animCacheH != h)
            {
                _fb.ResetTransformAndClip();
                if (requirePin)
                {
                    RenderPasscodeScreen(th);
                }
                else
                {
                    RenderSinglePlane(_plane, th);
                    DrawShellStatusBar(th, onLightHero: false, FmRadio.ReadStatus().IsPoweredOn);
                    LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
                }

                _fb.CaptureBackbufferLayer(ref _animLayerBg);
                _hits.Clear();

                _fb.ResetTransformAndClip();
                if (requirePin)
                {
                    // Clean opaque wallpaper layer so lock typography can ride upward & dissolve smoothly with zero landing pop
                    _fb.FillRect(0, 0, w, h, FramebufferCanvas.Hex(0x0B0D14));
                    if (_heroDarkImg is not null)
                    {
                        _fb.BlitScaledFill(_heroDarkImg, 0, 0, w, h);
                    }
                }
                else
                {
                    RenderLockScreenCurtain(th);
                }

                _fb.CaptureBackbufferLayer(ref _animLayerFg);
                _hits.Clear();

                _animCacheKind = AnimCacheKind.LockCurtain;
                _animCacheKey = cacheKey;
                _animCacheW = w;
                _animCacheH = h;
            }

            Int32 shift = Math.Clamp(-curtainOffY, 0, maxTravel);
            Int32 splitY = Math.Clamp(h - shift, 0, h);
            ILumosRenderBackend rb = _fb.RenderBackend;

            if (requirePin)
            {
                _fb.BeginCompositorFrame();
                // 1. Lock screen wallpaper glides upward 1:1 with the drag as one physical sheet
                if (splitY > 0)
                {
                    rb.DrawLayerQuad(_animLayerFg!, 0, shift, w, splitY, 0, 0, w, splitY);
                }

                // 2. Solid dark PIN keypad panel stuck directly underneath the bottom edge of the Lock Screen!
                if (shift > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, panelY, w, shift, 0, splitY, w, shift);
                }

                _fb.EndCompositorFrame();

                // 3. Lock Screen clock/date/scrim gliding upward with the drag and fading cleanly to 0 at docked panelY
                Single progress = (Single)shift / Math.Max(1, panelH);
                Single alphaScale = MathF.Pow(Math.Clamp(1.0f - progress, 0.0f, 1.0f), 1.35f);
                if (alphaScale > 0.01f && splitY > 0)
                {
                    _fb.SetClip(0, 0, w, splitY);
                    RenderLockScreenCurtainOverlay(th, offsetY: -shift, alphaScale: alphaScale);
                    _fb.ResetTransformAndClip();
                }

                // 4. Keep status bar anchored cleanly at the very top of the wallpaper throughout the drag
                _fb.FillVGradAlpha(0, 0, w, barH + _fb.Sc(18), FramebufferCanvas.Rgba(0, 0, 0, LumosPresentationRegistry.Current.IsAuraLockScreen && !th.IsDark ? (Byte)0 : (Byte)115), FramebufferCanvas.Rgba(0, 0, 0, 0));
                LiteTheme lockStatus = LumosPresentationRegistry.Current.IsAuraLockScreen ? th : LiteUiPrimitives.ResolveTheme(isDark: true, _accentIdx);
                DrawShellStatusBar(lockStatus, onLightHero: LumosPresentationRegistry.Current.IsAuraLockScreen && !th.IsDark, FmRadio.ReadStatus().IsPoweredOn);
                return;
            }

            _fb.BeginCompositorFrame();
            if (splitY > 0)
            {
                rb.DrawLayerQuad(_animLayerFg!, 0, Math.Max(0, -curtainOffY), w, splitY, 0, 0, w, splitY);
            }

            if (h - splitY > 0)
            {
                rb.DrawLayerQuad(_animLayerBg!, 0, splitY, w, h - splitY, 0, splitY, w, h - splitY);
            }

            // Subtle tactile shadow along bottom edge of sliding curtain
            if (splitY > 0 && splitY < h)
            {
                Int32 sh = Math.Min(_fb.Sc(14), h - splitY);
                rb.DrawSolidRect(0, splitY, w, Math.Max(2, sh / 3), FramebufferCanvas.Rgba(0, 0, 0, 105));
                rb.DrawSolidRect(0, splitY + Math.Max(2, sh / 3), w, Math.Max(2, sh - (sh / 3)), FramebufferCanvas.Rgba(0, 0, 0, 48));
            }

            _fb.EndCompositorFrame();
            return;
        }

        if (_animCacheKind == AnimCacheKind.LockCurtain) ClearAnimLayerCache();
        _fb.ResetTransformAndClip();
        RenderLockScreenCurtain(th);
    }

    private void RenderLockScreenCurtainOverlay(LiteTheme th, Int32 offsetY, Single alphaScale)
    {
        Byte ScaleA(Int32 a) => (Byte)Math.Clamp((Int32)MathF.Round(a * alphaScale), 0, 255);

        _fb.FillVGradAlpha(0, offsetY, _fb.Width, _fb.Height, FramebufferCanvas.Rgba(8, 10, 16, ScaleA(65)), FramebufferCanvas.Rgba(8, 10, 16, ScaleA(232)));

        Int32 pad = _fb.Sc(26);
        Int32 fw = _fb.Width - (pad * 2);
        DateTime localNow = LumosClockSettings.GetLocalNow();
        String timeStr = LumosClockSettings.FormatTime(localNow);
        String dateStr = LumosClockSettings.FormatDate(localNow);

        // Presentation-aware lock typography (both Mosaic and Aura unlock smoothly via vertical swipe-up!)
        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        if (pres.IsAuraLockScreen)
        {
            DrawAuraWallpaperBackdrop(0, offsetY, _fb.Width, _fb.Height, isDark: th.IsDark);

            Int32 cardW = Math.Min(fw, _fb.Sc(320));
            Int32 cardH = _fb.Sc(146);
            Int32 cardX = (_fb.Width - cardW) / 2;
            Int32 cardY = _fb.Sc(92) + offsetY;
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, cardX, cardY, cardW, cardH, _fb.Sc(9), alpha: ScaleA(192), isDark: th.IsDark);

            Int32 twA = _fb.MeasureText(timeStr, _fb.Sc(62), 0);
            Int32 dwA = _fb.MeasureText(dateStr, _fb.Sc(16), 0);
            UInt32 lockPrimary = (th.Ink & 0x00FFFFFFU) | ((UInt32)ScaleA(255) << 24);
            UInt32 lockSub = (th.Ink2 & 0x00FFFFFFU) | ((UInt32)ScaleA(255) << 24);
            UInt32 lockAccent = (th.InkAccent & 0x00FFFFFFU) | ((UInt32)ScaleA(255) << 24);
            _fb.DrawText((_fb.Width - twA) / 2, cardY + _fb.Sc(74), timeStr, _fb.Sc(62), 0, lockPrimary, cardW - _fb.Sc(24));
            _fb.DrawText((_fb.Width - dwA) / 2, cardY + _fb.Sc(106), dateStr, _fb.Sc(16), 0, lockSub, cardW - _fb.Sc(24));

            String auraStatus = _batteryCharging ? $"{_batteryPct}%  ·  {LumuiLocale.T("Charging")}" : $"{_batteryPct}%";
            if (_nowPlayingActive) auraStatus = $"♪  {_nowPlayingTitle}";
            Int32 swA = _fb.MeasureText(auraStatus, _fb.Sc(12.5f), 1);
            _fb.DrawText((_fb.Width - swA) / 2, cardY + _fb.Sc(131), auraStatus, _fb.Sc(12.5f), 1, lockAccent, cardW - _fb.Sc(24));

            Int32 cxA = _fb.Width / 2;
            Int32 cyA = _fb.Height - _fb.Sc(34) + offsetY;
            UInt32 cueRgb = th.IsDark ? 0x00FFFFFFU : 0x00161D26U;
            _fb.DrawGlyphCentered(cxA, cyA - _fb.Sc(8), LumuiDesignTokens.Glyphs.ChevronUp, _fb.Sc(14), 3, cueRgb | ((UInt32)ScaleA(210) << 24));
            _fb.FillRoundedRect(cxA - _fb.Sc(26), cyA + _fb.Sc(7), _fb.Sc(52), _fb.Sc(3), _fb.Sc(2), cueRgb | ((UInt32)ScaleA(155) << 24));
            return;
        }

        Int32 timeSz = pres.MinimalLockClock ? _fb.Sc(58) : _fb.Sc(74);
        Int32 dateSz = pres.MinimalLockClock ? _fb.Sc(19) : _fb.Sc(22);
        Int32 baseY = pres.CenteredLockClock
            ? ((_fb.Height / 2) - _fb.Sc(40) + offsetY)
            : (_fb.Height - _fb.Sc(180) + offsetY);
        if (pres.CenteredLockClock)
        {
            Int32 tw = _fb.MeasureText(timeStr, timeSz, 6);
            Int32 dw = _fb.MeasureText(dateStr, dateSz, 2);
            _fb.DrawText((_fb.Width - tw) / 2, baseY, timeStr, timeSz, 6, FramebufferCanvas.Rgba(255, 255, 255, ScaleA(255)), fw);
            _fb.DrawText((_fb.Width - dw) / 2, baseY + _fb.Sc(38), dateStr, dateSz, 2, FramebufferCanvas.Rgba(232, 238, 246, ScaleA(255)), fw);
        }
        else
        {
            _fb.DrawText(pad, baseY, timeStr, timeSz, 6, FramebufferCanvas.Rgba(255, 255, 255, ScaleA(255)), fw);
            _fb.DrawText(pad, baseY + _fb.Sc(40), dateStr, dateSz, 2, FramebufferCanvas.Rgba(232, 238, 246, ScaleA(255)), fw);
        }

        String statusLine = _batteryCharging
            ? $"{_batteryPct}%  •  {LumuiLocale.T("Charging")}"
            : $"{_batteryPct}%  •  {_deviceModelName}";
        if (_nowPlayingActive)
        {
            statusLine = $"♪  {_nowPlayingTitle}";
        }

        _fb.DrawText(pad, baseY + _fb.Sc(72), statusLine, _fb.Sc(13.5f), 0, FramebufferCanvas.Rgba(188, 198, 214, ScaleA(255)), fw);

        // Minimal upward slide cue at bottom center (NO bulky Unlock button!)
        Int32 cx = _fb.Width / 2;
        Int32 cy = _fb.Height - _fb.Sc(34) + offsetY;
        _fb.DrawGlyphCentered(cx, cy - _fb.Sc(8), LumuiDesignTokens.Glyphs.ChevronUp, _fb.Sc(14), 3, FramebufferCanvas.Rgba(255, 255, 255, ScaleA(175)));
        _fb.FillRect(cx - _fb.Sc(24), cy + _fb.Sc(8), _fb.Sc(48), _fb.Sc(2.5f), FramebufferCanvas.Rgba(255, 255, 255, ScaleA(110)));
    }

    private void RenderLockScreenCurtain(LiteTheme th)
    {
        _fb.FillRect(0, 0, _fb.Width, _fb.Height, FramebufferCanvas.Hex(0x0A0C12));
        if (_heroDarkImg is not null)
        {
            _fb.BlitScaledFill(_heroDarkImg, 0, 0, _fb.Width, _fb.Height);
        }

        RenderLockScreenCurtainOverlay(th, offsetY: 0, alphaScale: 1.0f);

        // Clean top status bar on Lock Screen
        LiteTheme statusTh = LumosPresentationRegistry.Current.IsAuraLockScreen ? th : LiteUiPrimitives.ResolveTheme(isDark: true, _accentIdx);
        DrawShellStatusBar(statusTh, onLightHero: LumosPresentationRegistry.Current.IsAuraLockScreen && !th.IsDark, FmRadio.ReadStatus().IsPoweredOn);
    }

    private void RenderPasscodeScreen(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);

        // Bottom-docked keypad panel matching Mosaic geometry
        ComputePasscodeLayout(out Int32 pad, out Int32 gap, out Int32 fw, out Int32 kw, out Int32 kh, out Int32 keypadY, out Int32 panelY, out Int32 panelH);

        // Opaque lock screen wallpaper shifted up by panelH so landing from the upward Lock Screen drag has zero jump!
        Boolean auraPin = LumosPresentationRegistry.Current.IsAuraLockScreen || LumosPresentationRegistry.Current.IsAuraChrome;
        if (auraPin)
        {
            DrawAuraWallpaperBackdrop(0, -panelH, w, h, isDark: th.IsDark);
        }
        else
        {
            _fb.FillRect(0, 0, w, h, FramebufferCanvas.Hex(0x0B0D14));
            if (_heroDarkImg is not null)
            {
                _fb.BlitScaledFill(_heroDarkImg, 0, -panelH, w, h);
            }
        }

        // Subtle scrim behind top status bar icons only when rendering a dark lock screen
        if (!auraPin || th.IsDark)
        {
            _fb.FillVGradAlpha(0, 0, w, barH + _fb.Sc(18), FramebufferCanvas.Rgba(0, 0, 0, 115), FramebufferCanvas.Rgba(0, 0, 0, 0));
        }

        LiteTheme pinStatusTh = auraPin ? th : LiteUiPrimitives.ResolveTheme(isDark: true, _accentIdx);
        DrawShellStatusBar(pinStatusTh, onLightHero: auraPin && !th.IsDark, FmRadio.ReadStatus().IsPoweredOn);

        UInt32 panelBg = auraPin ? (th.IsDark ? FramebufferCanvas.Hex(0x161B22) : FramebufferCanvas.Hex(0xE8EEF5)) : FramebufferCanvas.Hex(0x1E2025);
        UInt32 keyBg = auraPin ? (th.IsDark ? FramebufferCanvas.Hex(0x2F3744) : FramebufferCanvas.Hex(0xFFFFFF)) : FramebufferCanvas.Hex(0x464B53);
        UInt32 keyMutedBg = auraPin ? (th.IsDark ? FramebufferCanvas.Hex(0x212730) : FramebufferCanvas.Hex(0xCFD8E4)) : FramebufferCanvas.Hex(0x2B2E35);
        UInt32 white = FramebufferCanvas.Hex(0xFFFFFF);
        UInt32 pinFg = auraPin ? th.Ink : white;
        UInt32 pinDisabledFg = auraPin ? th.Ink2 : FramebufferCanvas.Rgba(255, 255, 255, 95);
        UInt32 auraKeyTop = th.IsDark ? FramebufferCanvas.Hex(0x3B4454) : FramebufferCanvas.Hex(0xFFFFFF);
        UInt32 auraKeyBot = th.IsDark ? FramebufferCanvas.Hex(0x212732) : FramebufferCanvas.Hex(0xDCE4EF);
        UInt32 auraKeyBorder = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 58) : th.Hairline;
        UInt32 errorColor = th.Danger;

        _fb.FillRect(0, panelY, w, h - panelY, panelBg);
        if (auraPin)
        {
            _fb.FillRect(0, panelY, w, 1, th.Hairline);
        }

        // Centered prompt / variable-length masked dots / error feedback (never reveals PIN length)
        (_, Int64 cooldownRemSec) = LumosPinAttemptTracker.GetStatus();
        Boolean inCooldown = cooldownRemSec > 0;
        Int32 promptMidY = panelY + ((keypadY - panelY) / 2);

        if (inCooldown)
        {
            String waitMsg = LumuiLocale.T($"Try again in {LumosLockPolicy.FormatWaitDuration(cooldownRemSec)}");
            Int32 waitSz = _fb.Sc(17);
            Int32 waitW = _fb.MeasureText(waitMsg, waitSz, 1);
            _fb.DrawText((w - waitW) / 2, promptMidY + (waitSz / 3), waitMsg, waitSz, 1, errorColor, fw);
        }
        else if (_pinBuffer.Length > 0)
        {
            Int32 count = _pinBuffer.Length;
            Int32 dotR = count > 10 ? _fb.Sc(5) : _fb.Sc(6);
            Int32 dotStep = count > 12 ? _fb.Sc(17) : (count > 8 ? _fb.Sc(21) : _fb.Sc(26));
            Int32 spanW = (count - 1) * dotStep;
            Int32 startX = (w - spanW) / 2;
            UInt32 dotCol = auraPin ? th.Accent : white;
            for (Int32 d = 0; d < count; d++)
            {
                _fb.FillCircle(startX + (d * dotStep), promptMidY, dotR, dotCol);
            }
        }
        else if (!String.IsNullOrEmpty(_pinError))
        {
            String errMsg = LumuiLocale.T(_pinError);
            Int32 errSz = _fb.Sc(17);
            Int32 errW = _fb.MeasureText(errMsg, errSz, 1);
            _fb.DrawText((w - errW) / 2, promptMidY + (errSz / 3), errMsg, errSz, 1, errorColor, fw);
        }
        else
        {
            String promptText = LumuiLocale.T("Enter pin");
            Int32 pSz = _fb.Sc(18);
            Int32 pW = _fb.MeasureText(promptText, pSz, 1);
            _fb.DrawText((w - pW) / 2, promptMidY + (pSz / 3), promptText, pSz, 1, pinFg, fw);
        }

        // Bottom-docked 3x4 keypad: 1-9, Confirm (✓), 0, Backspace (⌫)
        String[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "OK", "0", "B"];
        Int32 keyRad = _fb.Sc(8);
        for (Int32 i = 0; i < keys.Length; i++)
        {
            Int32 col = i % 3;
            Int32 row = i / 3;
            Int32 kx = pad + (col * (kw + gap));
            Int32 ky = keypadY + (row * (kh + gap));
            if (keys[i] == "OK")
            {
                Boolean canSubmit = !inCooldown && _pinBuffer.Length >= LumosPasscodeStore.MinPinLength;
                UInt32 okBg = canSubmit ? th.Accent : keyMutedBg;
                UInt32 okFg = canSubmit ? LiteUiPrimitives.ContrastInkFor(th.Accent) : pinDisabledFg;
                if (auraPin)
                {
                    _fb.FillGlossyRoundedRect(kx, ky, kw, kh, keyRad, canSubmit ? LiteUiPrimitives.LightenColor(okBg, 0.14f) : keyMutedBg, canSubmit ? LiteUiPrimitives.DarkenColor(okBg, 0.80f) : auraKeyBot, glossySheen: canSubmit);
                    _fb.StrokeRoundedRect(kx, ky, kw, kh, keyRad, 1, canSubmit ? FramebufferCanvas.Rgba(255, 255, 255, 110) : auraKeyBorder);
                    _fb.DrawGlyphCentered(kx + (kw / 2), ky + (kh / 2), LumuiDesignTokens.Glyphs.Check, _fb.Sc(18), 3, okFg);
                    if (canSubmit) LiteUiPrimitives.AddHit(_fb, _hits, kx, ky, kw, kh, LiteAction.PinDigit, i, "OK");
                }
                else
                {
                    LiteUiPrimitives.DrawIconButton(_fb, _hits, kx, ky, kw, kh, okBg, 0, okFg, LumuiDesignTokens.Glyphs.Check, _fb.Sc(18), 3, canSubmit ? LiteAction.PinDigit : LiteAction.None, i, "OK");
                }
            }
            else if (keys[i] == "B")
            {
                Boolean canBack = !inCooldown && _pinBuffer.Length > 0;
                UInt32 backFg = canBack ? pinFg : pinDisabledFg;
                if (auraPin)
                {
                    _fb.FillGlossyRoundedRect(kx, ky, kw, kh, keyRad, auraKeyTop, auraKeyBot, glossySheen: false);
                    _fb.StrokeRoundedRect(kx, ky, kw, kh, keyRad, 1, auraKeyBorder);
                    _fb.DrawGlyphCentered(kx + (kw / 2), ky + (kh / 2), LumuiDesignTokens.Glyphs.DeleteLeft, _fb.Sc(18), 3, backFg);
                    if (canBack) LiteUiPrimitives.AddHit(_fb, _hits, kx, ky, kw, kh, LiteAction.PinDigit, i, "B");
                }
                else
                {
                    LiteUiPrimitives.DrawIconButton(_fb, _hits, kx, ky, kw, kh, keyBg, 0, backFg, LumuiDesignTokens.Glyphs.DeleteLeft, _fb.Sc(18), 3, canBack ? LiteAction.PinDigit : LiteAction.None, i, "B");
                }
            }
            else
            {
                UInt32 numBg = inCooldown ? keyMutedBg : keyBg;
                UInt32 numFg = inCooldown ? pinDisabledFg : pinFg;
                if (auraPin)
                {
                    _fb.FillGlossyRoundedRect(kx, ky, kw, kh, keyRad, auraKeyTop, auraKeyBot, glossySheen: false);
                    _fb.StrokeRoundedRect(kx, ky, kw, kh, keyRad, 1, auraKeyBorder);
                    Int32 kpx = _fb.Sc(24);
                    Int32 kwTxt = _fb.MeasureText(keys[i], kpx, 1);
                    _fb.DrawText(kx + ((kw - kwTxt) / 2), ky + ((kh + ((kpx * 7) / 10)) / 2), keys[i], kpx, 1, numFg, kw - 4);
                    if (!inCooldown) LiteUiPrimitives.AddHit(_fb, _hits, kx, ky, kw, kh, LiteAction.PinDigit, i, keys[i]);
                }
                else
                {
                    LiteUiPrimitives.DrawButton(_fb, _hits, kx, ky, kw, kh, numBg, 0, numFg, keys[i], _fb.Sc(24), 0, inCooldown ? LiteAction.None : LiteAction.PinDigit, i, keys[i]);
                }
            }
        }
    }

    private void RenderPowerMenu(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 curtainH = Math.Max(_fb.Sc(180), h / 2);
        Int32 cacheKey = (_isDark ? 1 : 0) | ((_langIdx & 0xF) << 1) | ((_heroDarkImg?.Width ?? 0) << 5) | (curtainH << 16);

        if (_animCacheKind != AnimCacheKind.PowerCurtain || _animCacheKey != cacheKey || _animCacheW != w || _animCacheH != h)
        {
            // Render the descending half-screen Lock Screen curtain once into _animLayerFg for 60 FPS pull-down
            _fb.ResetTransformAndClip();
            _fb.FillRect(0, 0, w, h, FramebufferCanvas.Hex(0x000000));

            // Show the Lock Screen wallpaper filling the descending half-screen curtain cleanly
            _fb.FillRect(0, 0, w, curtainH, FramebufferCanvas.Hex(0x0A0C12));
            if (_heroDarkImg is not null)
            {
                _fb.BlitScaledFill(_heroDarkImg, 0, 0, w, curtainH);
            }

            Int32 scrimH = Math.Min(curtainH, _fb.Sc(128));
            _fb.FillVGradAlpha(0, curtainH - scrimH, w, scrimH, FramebufferCanvas.Rgba(4, 6, 10, 0), FramebufferCanvas.Rgba(4, 6, 10, 195));

            // Clean centered Mosaic slide-down prompt near the bottom edge of the half-screen curtain
            String prompt = LumuiLocale.T("Slide down to power off").ToLowerInvariant();
            Int32 promptPx = _fb.Sc(22);
            Int32 pw = _fb.MeasureText(prompt, promptPx, 6);
            Int32 px = Math.Max(_fb.Sc(16), (w - pw) / 2);
            _fb.DrawText(px, curtainH - _fb.Sc(46), prompt, promptPx, 6, FramebufferCanvas.Hex(0xFFFFFF), w - _fb.Sc(32));
            _fb.DrawGlyphCentered(w / 2, curtainH - _fb.Sc(20), LumuiDesignTokens.Glyphs.ChevronDown, _fb.Sc(14), 3, FramebufferCanvas.Rgba(255, 255, 255, 190));

            // Crisp hairline along the curtain's bottom edge
            _fb.FillRect(0, curtainH - 1, w, 1, FramebufferCanvas.Rgba(255, 255, 255, 52));

            _fb.CaptureSubRectLayer(0, 0, w, curtainH, ref _animLayerFg);
            _animCacheKind = AnimCacheKind.PowerCurtain;
            _animCacheKey = cacheKey;
            _animCacheW = w;
            _animCacheH = h;
        }

        // Composite the half-screen Lock Screen curtain over pure black (#000000) at 60 FPS
        Int32 drawY = Math.Clamp(_powerCurtainDy, -curtainH, h);
        ILumosRenderBackend rb = _fb.RenderBackend;
        _fb.BeginCompositorFrame(clear: true, clearColorArgb: 0xFF000000U);
        if (drawY < h && drawY + curtainH > 0)
        {
            Int32 srcY = drawY < 0 ? -drawY : 0;
            Int32 dstY = Math.Max(0, drawY);
            Int32 visH = Math.Min(curtainH - srcY, h - dstY);
            if (visH > 0)
            {
                rb.DrawLayerQuad(_animLayerFg!, 0, srcY, w, visH, 0, dstY, w, visH);
            }
        }

        _fb.EndCompositorFrame();
    }

    private void RenderGoodbyeScreen()
    {
        _fb.ResetTransformAndClip();
        _fb.FillRect(0, 0, _fb.Width, _fb.Height, FramebufferCanvas.Hex(0x000000));
        String msg = LumuiLocale.T("Goodbye");
        Int32 px = _fb.Sc(42);
        Int32 tw = _fb.MeasureText(msg, px, 6);
        Int32 tx = Math.Max(_fb.Sc(16), (_fb.Width - tw) / 2);
        Int32 ty = (_fb.Height / 2) + _fb.Sc(12);
        _fb.DrawText(tx, ty, msg, px, 6, FramebufferCanvas.Hex(0xFFFFFF), _fb.Width - _fb.Sc(32));
    }

    private void ShowGoodbyeAndPowerOff(Boolean executePoweroff)
    {
        _powerMenuOpen = false;
        _powerCurtainDy = 0;
        _goodbyePreviewOpen = !executePoweroff;
        _isShuttingDown = executePoweroff;
        ClearAnimLayerCache();

        RenderGoodbyeScreen();
        _fb.PresentFast();

        if (!executePoweroff)
        {
            _needsRedraw = false;
            return;
        }

        // Terminate managed background apps cleanly while keeping "Goodbye" visible on screen
        while (_runningApps.Count > 0)
        {
            KillManagedChild(_runningApps[0].Pid);
        }

        RenderGoodbyeScreen();
        _fb.PresentFast();

        RunQuickShell("sync");
        Thread.Sleep(900);
        RunQuickShell("poweroff -f");
        // Keep "Goodbye" displayed without further shell redraws until hardware power cuts
        Thread.Sleep(5000);
    }

    private void OpenPowerCurtainAnimated()
    {
        CloseQuickActionsShade();
        _goodbyePreviewOpen = false;
        _powerMenuOpen = true;
        Int32 curtainH = Math.Max(_fb.Sc(180), _fb.Height / 2);

        if (_reducedMotion)
        {
            _powerCurtainDy = 0;
            _needsRedraw = true;
            return;
        }

        Int32 startDy = -curtainH;
        const Int32 endDy = 0;
        const Double durationMs = 215.0;
        Stopwatch animSw = Stopwatch.StartNew();
        Int32 lastDrawn = startDy;
        while (true)
        {
            Double frameStart = animSw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);
            Int32 cur = startDy + (Int32)MathF.Round((endDy - startDy) * ease);
            if (cur != lastDrawn || t >= 1.0f)
            {
                lastDrawn = cur;
                _powerCurtainDy = cur;
                RenderShellFrame();
                _fb.PresentFast();
                RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
            }

            if (t >= 1.0f) break;
            PaceAnimationFrame(animSw, frameStart);
        }

        _powerCurtainDy = 0;
        _needsRedraw = false;
    }

    private void AnimatePowerCurtainFinish(Int32 targetAction)
    {
        // targetAction: +1 = power off (slide off bottom -> Goodbye), -1 = dismiss (slide up off top), 0 = spring back to halfway
        Int32 curtainH = Math.Max(_fb.Sc(180), _fb.Height / 2);
        Int32 startDy = _powerCurtainDy;
        Int32 endDy = targetAction > 0 ? _fb.Height : (targetAction < 0 ? -curtainH : 0);

        if (!_reducedMotion && startDy != endDy)
        {
            Int32 span = Math.Abs(endDy - startDy);
            Double durationMs = Math.Clamp(155.0 + ((95.0 * span) / Math.Max(1, _fb.Height)), 155.0, 240.0);
            Stopwatch animSw = Stopwatch.StartNew();
            Int32 lastDrawn = startDy;
            while (true)
            {
                Double frameStart = animSw.Elapsed.TotalMilliseconds;
                Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
                Single ease = targetAction > 0 ? EaseInCubic(t) : EaseOutQuint(t);
                Int32 cur = startDy + (Int32)MathF.Round((endDy - startDy) * ease);
                if (cur != lastDrawn || t >= 1.0f)
                {
                    lastDrawn = cur;
                    _powerCurtainDy = cur;
                    RenderShellFrame();
                    _fb.PresentFast();
                    RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
                }

                if (t >= 1.0f) break;
                PaceAnimationFrame(animSw, frameStart);
            }
        }

        if (targetAction > 0)
        {
            ShowGoodbyeAndPowerOff(executePoweroff: true);
        }
        else if (targetAction < 0)
        {
            _powerMenuOpen = false;
            _powerCurtainDy = 0;
            ClearAnimLayerCache();
            _needsRedraw = true;
        }
        else
        {
            _powerCurtainDy = 0;
            _needsRedraw = false;
        }
    }

    // =========================================================================
    // ACTIONS, TOASTS & INTERACTIVE TRANSITIONS
    // =========================================================================
    private void ShowToast(String appId, String appName, String message, Boolean logToTimeline = true)
    {
        _toastAppId = String.IsNullOrWhiteSpace(appId) ? "lumos" : appId;
        _toastAppName = appName;
        _toastMessage = message;
        _toastExpireMs = Environment.TickCount64 + 3500;
        if (logToTimeline)
        {
            LumosTimelineStore.AppendEvent(_toastAppId, appName, appName, message);
            if (_plane == ShellPlane.Timeline)
            {
                RebuildTimeline();
            }
        }

        _needsRedraw = true;
    }

    private void LaunchTargetFromContext(String target, Boolean isAppMode)
    {
        if (String.IsNullOrWhiteSpace(target)) return;
        CloseQuickActionsShade();
        if (isAppMode)
        {
            BackgroundSelfToShell($"launch:{target}");
        }
        else
        {
            if (_splitHost is { IsActive: true }) ExitSplitScreen();
            LaunchOrResumeApp(target);
        }
    }

    private void DispatchAction(HitBox hit, Boolean isAppMode, Int32 tapX = 0, Int32 tapY = 0)
    {
        // Universal screen torch dismissal (works in BOTH Shell and App Mode!)
        if (_screenTorchOn && hit.Action == LiteAction.ToggleScreenTorch)
        {
            _screenTorchOn = false;
            ApplyBacklightHardware(_brightnessPct);
            _needsRedraw = true;
            return;
        }

        // Universal Quick Actions & Notifications Shade actions (identical in Shell, Split Screen & App Mode!)
        if (IsShadeVisible)
        {
            if (hit.Action == LiteAction.ShadeClose)
            {
                AnimateShadeFinish(open: false, isAppMode);
                return;
            }

            if (hit.Action == LiteAction.ShadeOpenTimeline)
            {
                CloseQuickActionsShade();
                if (isAppMode) BackgroundSelfToShell("timeline");
                else { if (_splitHost is { IsActive: true }) ExitSplitScreen(); _plane = ShellPlane.Timeline; RebuildTimeline(); }
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.ShadeNotificationDismiss)
            {
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    LumosTimelineStore.RemoveEvent(hit.StrParam);
                    RebuildTimeline();
                }

                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.ShadeNotificationClearAll)
            {
                LumosTimelineStore.ClearAll();
                RebuildTimeline();
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.ShadeNotificationTap)
            {
                if (!String.IsNullOrEmpty(hit.StrParam) &&
                    !hit.StrParam.Equals("lumos", StringComparison.OrdinalIgnoreCase) &&
                    !hit.StrParam.Equals("system", StringComparison.OrdinalIgnoreCase))
                {
                    LaunchTargetFromContext(hit.StrParam, isAppMode);
                }
                else
                {
                    AnimateShadeFinish(open: false, isAppMode);
                }

                return;
            }

            if (hit.Action == LiteAction.OpenQuickActionsCustomizer)
            {
                LaunchTargetFromContext("settings:quickactions", isAppMode);
                return;
            }

            if (hit.Action == LiteAction.LaunchApp && !String.IsNullOrEmpty(hit.StrParam))
            {
                LaunchTargetFromContext(hit.StrParam, isAppMode);
                return;
            }

            if (hit.Action == LiteAction.CloseApp)
            {
                if (_searchKeyboardOpen) { _searchKeyboardOpen = false; _needsRedraw = true; }
                else AnimateShadeFinish(open: false, isAppMode);
                return;
            }

            if (hit.Action == LiteAction.GotoPlane)
            {
                CloseQuickActionsShade();
                if (isAppMode) BackgroundSelfToShell("home");
                else { if (_splitHost is { IsActive: true }) ExitSplitScreen(); _plane = ShellPlane.Today; _startScrollPx = 0; }
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.ClearSearch)
            {
                if (!String.IsNullOrEmpty(_searchQuery)) { _searchQuery = String.Empty; _searchScrollPx = 0; }
                else AnimateShadeFinish(open: false, isAppMode);
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.KeySuggestion && !String.IsNullOrEmpty(hit.StrParam))
            {
                _searchQuery = hit.StrParam;
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.KeyChar)
            {
                _searchQuery += (Char)hit.Param;
                if (_keyboardLayer == 1) _keyboardLayer = 0;
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.KeyBackspace)
            {
                if (_searchQuery.Length > 0) _searchQuery = _searchQuery[..^1];
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.KeyEnter && !String.IsNullOrWhiteSpace(_searchQuery))
            {
                InstalledAppDescriptor? match = _apps.Find(a => a.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) || a.Id.Equals(_searchQuery, StringComparison.OrdinalIgnoreCase));
                LaunchTargetFromContext(match?.Id ?? $"browser:search:{_searchQuery}", isAppMode);
                return;
            }

            if (hit.Action == LiteAction.LockSleep && isAppMode)
            {
                CloseQuickActionsShade();
                BackgroundSelfToShell("sleep");
                return;
            }

            // Hardware & shell quick-action toggles inside the Shade fall through cleanly below
            // (bypassing _appHost so toggles work identically inside apps!).
        }
        else if (isAppMode)
        {
            if (hit.Action == LiteAction.CloseApp)
            {
                if (_appHost is null || !_appHost.OnHardwareBack())
                {
                    _shouldExit = true;
                }

                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.GotoPlane)
            {
                BackgroundSelfToShell("home");
                return;
            }

            if (hit.Action == LiteAction.ClearSearch)
            {
                OpenQuickActionsShade(focusSearch: false);
                return;
            }

            if (hit.Action == LiteAction.DismissToast)
            {
                _toastAppId = null;
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.KeyToggleAccents)
            {
                _keyboardLayer = _keyboardLayer == 4 ? 0 : 4;
                _needsRedraw = true;
                return;
            }

            if (_appHost is not null && _appHost.HandleAction(hit, tapX, tapY))
            {
                if (hit.Action == LiteAction.KeyChar && _keyboardLayer == 1)
                {
                    _keyboardLayer = 0;
                }

                _needsRedraw = true;
                return;
            }
        }
        else
        {
            if (_shellConfirm is not null)
            {
                if (hit.Action == LiteAction.ConfirmCancel)
                {
                    _shellConfirm = null;
                    _needsRedraw = true;
                    return;
                }

                if (hit.Action == LiteAction.ConfirmAccept)
                {
                    LumuiConfirmDialog d = _shellConfirm;
                    _shellConfirm = null;
                    if (!String.IsNullOrEmpty(d.ConfirmStrParam))
                    {
                        String id = d.ConfirmStrParam;
                        String name = ResolveAppDisplayName(id);
                        if (LumosUninstalledAppsStore.UninstallApp(id))
                        {
                            StartLayout.UnpinApp(id);
                            DiscoverInstalledApps();
                            ShowToast("lumos", "LUMOS", $"Uninstalled {name}");
                        }
                    }

                    _needsRedraw = true;
                    return;
                }

                return;
            }

            if (_shellContextMenu is not null)
            {
                String? kind = _shellContextKind;
                String? targetId = _shellContextTargetId;
                _shellContextMenu = null;
                _shellContextKind = null;
                _shellContextTargetId = null;
                if (hit.Action == LiteAction.ContextMenuSelect && !String.IsNullOrEmpty(hit.StrParam))
                {
                    ExecuteShellContextMenu(kind ?? String.Empty, targetId ?? String.Empty, hit.StrParam);
                }

                _needsRedraw = true;
                return;
            }
        }

        if (!isAppMode && !IsShadeVisible && _splitHost is { IsActive: true })
        {
            if (_splitHost.HandleShellSplitAction(hit))
            {
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.SplitExpandPane && !String.IsNullOrEmpty(hit.StrParam))
            {
                String target = hit.StrParam;
                ExitSplitScreen();
                LaunchOrResumeApp(target);
                return;
            }

            if (hit.Action is LiteAction.KeyChar or LiteAction.KeyBackspace or LiteAction.KeyEnter)
            {
                _splitHost.HandleKeyAction(hit);
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.CloseApp)
            {
                _splitHost.OnHardwareBack();
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.GotoPlane)
            {
                ExitSplitScreen();
                _plane = ShellPlane.Today;
                _startScrollPx = 0;
                _needsRedraw = true;
                return;
            }

            if (hit.Action == LiteAction.ClearSearch)
            {
                OpenQuickActionsShade(focusSearch: false);
                return;
            }
        }

        switch (hit.Action)
        {
            case LiteAction.AuraSelectPage:
            {
                Int32 targetPage = Math.Clamp(hit.Param, 0, AuraLayout.PageCount - 1);
                if (targetPage != _auraHomePage && _plane == ShellPlane.Today && LumosPresentationRegistry.Current.IsAuraLauncher)
                {
                    _auraPageDragTarget = targetPage;
                    _dragOffsetX = targetPage > _auraHomePage ? -1 : 1;
                    AnimatePlaneFinish(horizontal: true, ShellPlane.Today);
                }
                else
                {
                    _auraHomePage = targetPage;
                    _needsRedraw = true;
                }

                return;
            }

            case LiteAction.GotoPlane:
            {
                ShellPlane targetPlane = (ShellPlane)Math.Clamp(hit.Param, 0, 4);
                _editingStartAppId = null;
                _draggingStartTile = false;
                _letterJumpOpen = false;
                _searchKeyboardOpen = false;
                _allAppsSearchActive = false;
                _allAppsSearchKeyboardOpen = false;
                _allAppsSearchQuery = String.Empty;
                if (targetPlane == ShellPlane.Search)
                {
                    if (_plane != ShellPlane.Today)
                    {
                        NavigateToPlaneAnimated(ShellPlane.Today);
                    }

                    OpenQuickActionsShade(focusSearch: false, animate: true, isAppMode: false);
                }
                else
                {
                    NavigateToPlaneAnimated(targetPlane);
                }

                break;
            }
            case LiteAction.StartGotoPage:
            {
                Int32 viewH = Math.Max(1, _fb.Height - NavBarHeight - LumuiChrome.StatusBarHeight(_fb));
                Int32 targetScroll = Math.Clamp(Math.Max(0, hit.Param) * viewH, 0, ComputeStartMaxScroll());
                AnimateStartScrollTo(targetScroll);
                break;
            }
            case LiteAction.StartEditDone:
                _editingStartAppId = null;
                ClearTileDragSession(disposeSprites: true);
                break;
            case LiteAction.StartTileUnpin:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    StartLayout.UnpinApp(hit.StrParam);
                    _editingStartAppId = null;
                    ClearTileDragSession(disposeSprites: true);
                    _startScrollPx = Math.Clamp(_startScrollPx, 0, ComputeStartMaxScroll());
                }

                break;
            case LiteAction.StartTileResize:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    if (!StartLayout.TryCycleResize(hit.StrParam, out _))
                    {
                        ShowToast("lumos", "LUMOS", "Not enough space");
                    }
                    else
                    {
                        _startScrollPx = Math.Clamp(_startScrollPx, 0, ComputeStartMaxScroll());
                    }
                }

                break;
            case LiteAction.StartTileSettings:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    OpenTileSettingsFor(hit.StrParam);
                }

                break;
            case LiteAction.StartTileSettingsClose:
                _tileSettingsAppId = null;
                _tileSettingsScrollPx = 0;
                _tileSiteUrlEditing = false;
                _editingStartAppId = null;
                break;
            case LiteAction.StartTileSettingsFocusUrl:
                _tileSiteUrlEditing = true;
                break;
            case LiteAction.StartTileSettingsClearUrl:
                _tileSiteUrlDraft = String.Empty;
                if (!String.IsNullOrEmpty(_tileSettingsAppId))
                {
                    LumosTilePrefsStore.SetWebMonitor(_tileSettingsAppId, String.Empty, 0);
                    _webTileImgCache.Clear();
                }

                break;
            case LiteAction.StartTileSettingsPickUrl:
                if (!String.IsNullOrEmpty(_tileSettingsAppId) && !String.IsNullOrEmpty(hit.StrParam))
                {
                    _tileSiteUrlDraft = hit.StrParam;
                    CommitTileSiteUrlAndRefresh();
                }

                break;
            case LiteAction.StartTileSettingsWebRefresh:
                if (!String.IsNullOrEmpty(_tileSettingsAppId))
                {
                    String curUrl = !String.IsNullOrWhiteSpace(_tileSiteUrlDraft)
                        ? LumosUrlHelper.NormalizeUserInputToUrl(_tileSiteUrlDraft)
                        : (LumosTilePrefsStore.Get(_tileSettingsAppId)?.WebUrl ?? String.Empty);
                    Int32 refSec = Math.Max(0, hit.Param);
                    LumosTilePrefsStore.SetWebMonitor(_tileSettingsAppId, curUrl, refSec);
                    if (!String.IsNullOrWhiteSpace(curUrl) && refSec > 0)
                    {
                        _tileSiteUrlDraft = curUrl;
                        Boolean isLowRam = _totalRamMb > 0 && _totalRamMb <= 800;
                        _webTileRefresher.RequestImmediateRefresh(_tileSettingsAppId, curUrl, isLowRam);
                    }
                }

                break;
            case LiteAction.StartTileSettingsRefreshNow:
                if (!String.IsNullOrEmpty(_tileSettingsAppId))
                {
                    CommitTileSiteUrlAndRefresh();
                }

                break;
            case LiteAction.StartTileSettingsTogglePhoto:
                if (!String.IsNullOrEmpty(_tileSettingsAppId) && !String.IsNullOrEmpty(hit.StrParam))
                {
                    StartTilePrefs? curP = LumosTilePrefsStore.Get(_tileSettingsAppId);
                    List<String> paths = curP?.PhotoPaths ?? [];
                    Int32 cycleSec = curP?.CycleSeconds ?? 30;
                    Int32 existing = paths.FindIndex(p => p.Equals(hit.StrParam, StringComparison.Ordinal));
                    if (existing >= 0) paths.RemoveAt(existing);
                    else paths.Add(hit.StrParam);
                    LumosTilePrefsStore.Set(_tileSettingsAppId, cycleSec, paths);
                    _customTilePhotoCache.Clear();
                }

                break;
            case LiteAction.StartTileSettingsCycle:
                if (!String.IsNullOrEmpty(_tileSettingsAppId))
                {
                    StartTilePrefs? curP = LumosTilePrefsStore.Get(_tileSettingsAppId);
                    List<String> paths = curP?.PhotoPaths ?? [];
                    if (paths.Count == 0 && _tileSettingsPhotos.Count > 0)
                    {
                        paths.Add(_tileSettingsPhotos[0].Path);
                    }

                    LumosTilePrefsStore.Set(_tileSettingsAppId, Math.Max(0, hit.Param), paths);
                    _lastSlideshowCheckSec = -1;
                }

                break;
            case LiteAction.StartTileSettingsReset:
                if (!String.IsNullOrEmpty(_tileSettingsAppId))
                {
                    LumosTilePrefsStore.Clear(_tileSettingsAppId);
                    _tileSiteUrlDraft = String.Empty;
                    _tileSiteUrlEditing = false;
                    _customTilePhotoCache.Clear();
                    _webTileImgCache.Clear();
                    ShowToast(_tileSettingsAppId, ResolveAppDisplayName(_tileSettingsAppId), "Reset to default");
                }

                break;
            case LiteAction.CloseApp:
                if (_goodbyePreviewOpen)
                {
                    _goodbyePreviewOpen = false;
                }
                else if (_powerMenuOpen)
                {
                    AnimatePowerCurtainFinish(-1);
                    return;
                }
                else if (_isLocked && _pinEnabled && _lockCurtainDismissed)
                {
                    _lockCurtainDismissed = false;
                    _pinBuffer = String.Empty;
                }
                else if (_tileSettingsAppId is not null)
                {
                    if (_tileSiteUrlEditing) _tileSiteUrlEditing = false;
                    else _tileSettingsAppId = null;
                }
                else if (_editingStartAppId is not null) { _editingStartAppId = null; ClearTileDragSession(disposeSprites: true); }
                else if (_letterJumpOpen) _letterJumpOpen = false;
                else if (_plane == ShellPlane.AllApps && _allAppsSearchKeyboardOpen) _allAppsSearchKeyboardOpen = false;
                else if (_plane == ShellPlane.AllApps && _allAppsSearchActive)
                {
                    _allAppsSearchActive = false;
                    _allAppsSearchQuery = String.Empty;
                    _allAppsScrollPx = 0;
                }
                else if (_screenTorchOn) { _screenTorchOn = false; ApplyBacklightHardware(_brightnessPct); }
                else if (_plane == ShellPlane.Today && _startScrollPx > 0)
                {
                    AnimateStartScrollTo(0);
                }
                else if (_plane != ShellPlane.Today)
                {
                    _searchKeyboardOpen = false;
                    NavigateToPlaneAnimated(ShellPlane.Today);
                }

                break;
            case LiteAction.AllAppsSearchFocus:
                _allAppsSearchActive = true;
                _allAppsSearchKeyboardOpen = true;
                _allAppsScrollPx = 0;
                break;
            case LiteAction.AllAppsSearchClose:
                _allAppsSearchActive = false;
                _allAppsSearchKeyboardOpen = false;
                _allAppsSearchQuery = String.Empty;
                _allAppsScrollPx = 0;
                break;
            case LiteAction.OpenLetterJump:
                _letterJumpOpen = true;
                break;
            case LiteAction.CloseLetterJump:
                _letterJumpOpen = false;
                break;
            case LiteAction.SelectJumpLetter:
                _allAppsScrollPx = ComputeAllAppsScrollForBucket((Char)hit.Param);
                _letterJumpOpen = false;
                break;
            case LiteAction.OpenQuickActionsCustomizer:
                LaunchOrResumeApp("settings:quickactions");
                break;
            case LiteAction.ToggleAudioOutput:
                CycleAudioOutput();
                break;
            case LiteAction.ToggleScreenTorch:
                if (LumosFlashlightController.HasHardwareFlashLed)
                {
                    LumosFlashlightController.ToggleTorch(levelPct: 75);
                }
                else
                {
                    _screenTorchOn = !_screenTorchOn;
                    ApplyBacklightHardware(_screenTorchOn ? 100 : _brightnessPct);
                }

                break;
            case LiteAction.TimelineDismiss:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    LumosTimelineStore.RemoveEvent(hit.StrParam);
                    RebuildTimeline();
                }

                break;
            case LiteAction.TimelineClearAll:
                LumosTimelineStore.ClearAll();
                RebuildTimeline();
                break;
            case LiteAction.DismissToast:
                _toastAppId = null;
                break;
            case LiteAction.OpenToastApp:
                _toastAppId = null;
                if (!String.IsNullOrEmpty(hit.StrParam)) LaunchOrResumeApp(hit.StrParam);
                break;
            case LiteAction.SearchFocusInput:
                _searchKeyboardOpen = true;
                _searchScrollPx = 0;
                break;
            case LiteAction.ClearSearch:
                if (IsShadeVisible)
                {
                    _searchQuery = String.Empty;
                    _searchScrollPx = 0;
                }
                else if (isAppMode)
                {
                    BackgroundSelfToShell("apps");
                }
                else if (!_isLocked)
                {
                    if (_plane != ShellPlane.AllApps)
                    {
                        NavigateToPlaneAnimated(ShellPlane.AllApps);
                    }
                    else
                    {
                        _allAppsSearchActive = true;
                        _allAppsSearchKeyboardOpen = true;
                    }
                }

                break;
            case LiteAction.LaunchApp:
            case LiteAction.ResumeTask:
            case LiteAction.TimelineTap:
                if (!String.IsNullOrEmpty(hit.StrParam))
                {
                    String launchTarget = hit.StrParam;
                    if (hit.Action == LiteAction.LaunchApp &&
                        launchTarget.Equals("browser", StringComparison.OrdinalIgnoreCase) &&
                        LumosTilePrefsStore.Get("browser") is { } brMon &&
                        !String.IsNullOrWhiteSpace(brMon.WebUrl))
                    {
                        launchTarget = $"browser:{brMon.WebUrl}";
                    }

                    LaunchOrResumeApp(launchTarget);
                }

                break;
            case LiteAction.KillTask:
                KillManagedChild(hit.Param);
                break;
            case LiteAction.KillAllTasks:
                while (_runningApps.Count > 0) KillManagedChild(_runningApps[0].Pid);
                break;
            case LiteAction.TasksPrev:
            {
                ComputeOpenAppsCardGeometry(out _, out Int32 cw, out _, out _, out Int32 cg);
                _openAppsScrollPx = Math.Max(0, _openAppsScrollPx - (cw + cg));
                break;
            }
            case LiteAction.TasksNext:
            {
                ComputeOpenAppsCardGeometry(out _, out Int32 cw, out _, out _, out Int32 cg);
                _openAppsScrollPx += cw + cg;
                break;
            }
            case LiteAction.ToggleDark:
                _isDark = !_isDark;
                SaveSetting("theme", _isDark ? "dark" : "light");
                break;
            case LiteAction.SetDarkMode:
                _isDark = hit.Param != 0;
                SaveSetting("theme", _isDark ? "dark" : "light");
                break;
            case LiteAction.ToggleSaver:
                SetBatterySaverEnabled(!_batterySaver, isAuto: false);
                break;
            case LiteAction.BatteryOpenSettings:
                LaunchOrResumeApp("settings:battery");
                break;
            case LiteAction.SetBatterySaverThreshold:
                if (Int32.TryParse(hit.StrParam, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 threshPct))
                {
                    SetBatterySaverThresholdPercent(threshPct);
                }
                else
                {
                    SetBatterySaverThresholdPercent(hit.Param);
                }

                break;
            case LiteAction.ToggleWifi:
                _wifiOn = !_wifiOn;
                SaveSetting("wifi", _wifiOn ? "1" : "0");
                LumosWifiManager.SetPower(_wifiOn);
                break;
            case LiteAction.ToggleBluetooth:
            {
                BluetoothLiveSnapshot bt = LumosBluetoothManager.ReadSnapshot();
                Boolean target = !bt.IsEnabled;
                LumosBluetoothManager.SetEnabled(target);
                SaveSetting("bluetooth", target ? "1" : "0");
                break;
            }
            case LiteAction.ToggleLocation:
            {
                Boolean target = !AppContext.Location.IsEnabled;
                AppContext.Location.SetEnabled(target);
                ShowAppToast("settings", "Location", target ? "Location enabled" : "Location disabled");
                break;
            }
            case LiteAction.ToggleCapGlow:
                SetCapacitiveGlowEnabled(!_capGlowEnabled);
                break;
            case LiteAction.CycleBrightnessPreset:
                CycleBrightnessPreset();
                break;
            case LiteAction.SetBrightnessPreset:
                SetBrightnessPreset((BrightnessPresetMode)Math.Clamp(hit.Param, 0, 4));
                break;
            case LiteAction.ToggleAutoRotate:
                SetAutoRotateEnabled(!_autoRotateEnabled);
                break;
            case LiteAction.SetOrientation:
                SetManualOrientation((DisplayOrientation)Math.Clamp(hit.Param, 0, 2));
                break;
            case LiteAction.CycleNavBarMode:
                _navBarMode = _navBarMode switch
                {
                    VirtualNavBarMode.Auto => VirtualNavBarMode.AlwaysOn,
                    VirtualNavBarMode.AlwaysOn => VirtualNavBarMode.AlwaysOff,
                    _ => VirtualNavBarMode.Auto
                };
                SaveSetting("nav_mode", _navBarMode switch { VirtualNavBarMode.AlwaysOn => "always", VirtualNavBarMode.AlwaysOff => "hidden", _ => "auto" });
                break;
            case LiteAction.SetAccent:
                if (LiteUiPrimitives.Accents.Length > 0)
                {
                    _accentIdx = Math.Clamp(hit.Param, 0, LiteUiPrimitives.Accents.Length - 1);
                    SaveSetting("accent", _accentIdx.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case LiteAction.CycleAccent:
                if (LiteUiPrimitives.Accents.Length > 0)
                {
                    _accentIdx = (_accentIdx + 1) % LiteUiPrimitives.Accents.Length;
                    SaveSetting("accent", _accentIdx.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case LiteAction.SetTextSize:
                _textSizeIdx = Math.Clamp(hit.Param, 0, 2);
                _fb.TextScale = _textSizeIdx switch { 1 => 1.14f, 2 => 1.28f, _ => 1.0f };
                SaveSetting("text_size", _textSizeIdx.ToString(CultureInfo.InvariantCulture));
                break;
            case LiteAction.ToggleReducedMotion:
                _reducedMotion = !_reducedMotion;
                SaveSetting("reduced_motion", _reducedMotion ? "1" : "0");
                break;
            case LiteAction.ToggleWp7StartGutter:
                SetWp7StartGutter(!_wp7StartGutter);
                break;
            case LiteAction.CycleLang:
                SetLanguageByIndex((_langIdx + 1) % LiteUiPrimitives.LangCodes.Length);
                break;
            case LiteAction.PinToggle:
                SetPinEnabled(!_pinEnabled);
                break;
            case LiteAction.LockSleep:
                EnterSleep();
                break;
            case LiteAction.Unlock:
                AnimateLockCurtainFinish(unlock: true);
                break;
            case LiteAction.PinDigit:
                HandlePinDigit(hit.StrParam ?? String.Empty);
                break;
            case LiteAction.KeyToggleShift:
                _keyboardLayer = _keyboardLayer switch { 0 => 1, 1 => 0, 2 => 3, 3 => 4, _ => 2 };
                break;
            case LiteAction.KeyToggleSymbols:
                _keyboardLayer = _keyboardLayer < 2 ? 2 : 0;
                break;
            case LiteAction.KeyToggleAccents:
                _keyboardLayer = _keyboardLayer == 4 ? 0 : 4;
                break;
            case LiteAction.KeySuggestion:
                if (!isAppMode && _plane == ShellPlane.Search && !String.IsNullOrEmpty(hit.StrParam))
                {
                    _searchQuery = hit.StrParam;
                }

                break;
            case LiteAction.KeyChar:
                if (!isAppMode && _tileSettingsAppId is not null && _tileSiteUrlEditing)
                {
                    _tileSiteUrlDraft += (Char)hit.Param;
                    if (_keyboardLayer == 1) _keyboardLayer = 0;
                }
                else if (!isAppMode && !IsShadeVisible && _plane == ShellPlane.AllApps && _allAppsSearchActive)
                {
                    _allAppsSearchQuery += (Char)hit.Param;
                    _allAppsScrollPx = 0;
                    if (_keyboardLayer == 1) _keyboardLayer = 0;
                }
                else if (!isAppMode && _plane == ShellPlane.Search)
                {
                    _searchQuery += (Char)hit.Param;
                    if (_keyboardLayer == 1) _keyboardLayer = 0;
                }

                break;
            case LiteAction.KeyBackspace:
                if (!isAppMode && _tileSettingsAppId is not null && _tileSiteUrlEditing)
                {
                    if (_tileSiteUrlDraft.Length > 0) _tileSiteUrlDraft = _tileSiteUrlDraft[..^1];
                }
                else if (!isAppMode && !IsShadeVisible && _plane == ShellPlane.AllApps && _allAppsSearchActive)
                {
                    if (_allAppsSearchQuery.Length > 0)
                    {
                        _allAppsSearchQuery = _allAppsSearchQuery[..^1];
                        _allAppsScrollPx = 0;
                    }
                }
                else if (!isAppMode && _plane == ShellPlane.Search && _searchQuery.Length > 0)
                {
                    _searchQuery = _searchQuery[..^1];
                }

                break;
            case LiteAction.KeyEnter:
                if (!isAppMode && _tileSettingsAppId is not null && _tileSiteUrlEditing)
                {
                    CommitTileSiteUrlAndRefresh();
                }
                else if (!isAppMode && !IsShadeVisible && _plane == ShellPlane.AllApps && _allAppsSearchActive)
                {
                    List<InstalledAppDescriptor> filtered = GetFilteredAllApps();
                    if (filtered.Count > 0 && !String.IsNullOrWhiteSpace(_allAppsSearchQuery))
                    {
                        String topAppId = filtered[0].Id;
                        _allAppsSearchKeyboardOpen = false;
                        LaunchOrResumeApp(topAppId);
                    }
                    else
                    {
                        _allAppsSearchKeyboardOpen = false;
                    }
                }
                else if (!isAppMode && _plane == ShellPlane.Search && !String.IsNullOrWhiteSpace(_searchQuery))
                {
                    InstalledAppDescriptor? match = _apps.Find(a => a.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) || a.Id.Equals(_searchQuery, StringComparison.OrdinalIgnoreCase));
                    LaunchOrResumeApp(match?.Id ?? $"browser:search:{_searchQuery}");
                }

                break;
            case LiteAction.PowerAction:
                _powerMenuOpen = false;
                _powerCurtainDy = 0;
                if (hit.Param == 0) EnterSleep();
                else if (hit.Param == 1) RunQuickShell("reboot -f");
                else if (hit.Param == 2) ShowGoodbyeAndPowerOff(executePoweroff: true);
                break;
        }

        _needsRedraw = true;
    }

    private void ExecuteShellContextMenu(String kind, String targetId, String choiceId)
    {
        if (kind == "allapps")
        {
            String appName = ResolveAppDisplayName(targetId);
            if (choiceId == "pin")
            {
                if (LumosPresentationRegistry.Current.IsAuraLauncher)
                {
                    if (AuraLayout.PinApp(targetId, _auraHomePage))
                    {
                        ShowToast(targetId, appName, "Added to Home");
                    }
                    else
                    {
                        ShowToast(targetId, appName, "Already on Home");
                    }
                }
                else if (StartLayout.TryPinApp(targetId, out _, out _))
                {
                    ShowToast(targetId, appName, "Pinned to Start");
                }
                else
                {
                    ShowToast("lumos", "LUMOS", "Start screen is full");
                }
            }
            else if (choiceId == "unpin")
            {
                if (LumosPresentationRegistry.Current.IsAuraLauncher)
                {
                    AuraLayout.Unpin(targetId);
                    ShowToast(targetId, appName, "Removed from Home");
                }
                else
                {
                    StartLayout.UnpinApp(targetId);
                    ShowToast(targetId, appName, "Unpinned from Start");
                }
            }
            else if (choiceId == "aura_dock_left")
            {
                LumosPresentationRegistry.SetPackSetting("aura.dock_left", targetId);
                ShowToast(targetId, appName, "Set as left dock shortcut");
            }
            else if (choiceId == "aura_dock_right")
            {
                LumosPresentationRegistry.SetPackSetting("aura.dock_right", targetId);
                ShowToast(targetId, appName, "Set as right dock shortcut");
            }
            else if (choiceId == "perms")
            {
                LaunchOrResumeApp("settings:permissions");
            }
            else if (choiceId == "uninstall" && LumosUninstalledAppsStore.CanUninstall(targetId))
            {
                _shellConfirm = new LumuiConfirmDialog(
                    $"Uninstall {appName}?",
                    "Removes this app from All apps and Start.",
                    "Uninstall",
                    LumuiDesignTokens.Glyphs.Trash,
                    IsDanger: true,
                    LiteAction.ConfirmAccept,
                    ConfirmStrParam: targetId);
            }
        }
        else if (kind == "aura_home_icon")
        {
            AuraHomeItem? ctx = _auraContextItem;
            _auraContextItem = null;
            String appName = ResolveAppDisplayName(targetId);
            if (choiceId == "move_page_next" && ctx is not null)
            {
                if (AuraLayout.MoveItemToNextPage(ctx))
                {
                    ShowToast(targetId, appName, "Moved to next page");
                }
            }
            else if (choiceId == "aura_dock_left")
            {
                LumosPresentationRegistry.SetPackSetting("aura.dock_left", targetId);
                ShowToast(targetId, appName, "Set as left dock shortcut");
            }
            else if (choiceId == "aura_dock_right")
            {
                LumosPresentationRegistry.SetPackSetting("aura.dock_right", targetId);
                ShowToast(targetId, appName, "Set as right dock shortcut");
            }
            else if (choiceId == "unpin")
            {
                if (ctx is not null) AuraLayout.RemoveItem(ctx);
                else AuraLayout.Unpin(targetId);
                ShowToast(targetId, appName, "Removed from Home");
            }
        }
        else if (kind == "aura_home_widget")
        {
            AuraHomeItem? ctx = _auraContextItem;
            _auraContextItem = null;
            String appName = ResolveAppDisplayName(targetId);
            if (choiceId == "toggle_width" && ctx is not null)
            {
                if (AuraLayout.ToggleWidgetWidth(ctx))
                {
                    ShowToast(targetId, appName, ctx.ColSpan >= 4 ? "Resized to half width" : "Resized to full width");
                }
                else
                {
                    ShowToast(targetId, appName, "Not enough space on this row");
                }
            }
            else if (choiceId == "move_page_next" && ctx is not null)
            {
                if (AuraLayout.MoveItemToNextPage(ctx))
                {
                    ShowToast(targetId, appName, "Moved to next page");
                }
            }
            else if (choiceId == "unpin" && ctx is not null)
            {
                AuraLayout.RemoveItem(ctx);
                ShowToast(targetId, appName, "Widget removed");
            }
        }
        else if (kind is "aura_dock_left" or "aura_dock_right")
        {
            String settingKey = kind == "aura_dock_left" ? "aura.dock_left" : "aura.dock_right";
            if (choiceId == "open_personalize")
            {
                LaunchOrResumeApp("settings:personalization");
            }
            else if (!String.IsNullOrWhiteSpace(choiceId))
            {
                LumosPresentationRegistry.SetPackSetting(settingKey, choiceId);
                ShowToast(choiceId, ResolveAppDisplayName(choiceId), kind == "aura_dock_left" ? "Left dock updated" : "Right dock updated");
            }
        }
        else if (kind == "aura_home_bg")
        {
            if (choiceId == "add_widget")
            {
                String[] liveApps = ["weather", "calendar", "video", "music", "clock", "battery", "compass", "radio", "photos", "tasks", "notes", "people", "maps", "recorder", "camera", "browser", "settings"];
                List<LumuiContextMenuItemSpec> wItems = [];
                for (Int32 i = 0; i < liveApps.Length; i++)
                {
                    String id = liveApps[i];
                    wItems.Add(new LumuiContextMenuItemSpec(id, ResolveAppDisplayName(id), LiteUiPrimitives.IconForApp(id)));
                }

                _shellContextKind = "aura_add_widget";
                _shellContextTargetId = "home";
                _shellContextMenu = new LumuiContextMenuSpec("Add live widget", _fb.Height / 2, wItems);
                AnimateShellContextMenuOpen();
            }
            else if (choiceId == "open_personalize")
            {
                LaunchOrResumeApp("settings:personalization");
            }
            else if (choiceId == "reset_aura_home")
            {
                AuraLayout.ResetToDefaults();
                LumosPresentationRegistry.SetPackSetting("aura.dock_left", "messenger");
                LumosPresentationRegistry.SetPackSetting("aura.dock_right", "mail");
                _auraHomePage = 0;
                ShowToast("lumos", "Aura", "Home screen reset");
            }
        }
        else if (kind == "aura_add_widget")
        {
            if (!String.IsNullOrWhiteSpace(choiceId))
            {
                String appName = ResolveAppDisplayName(choiceId);
                if (AuraLayout.AddWidget(choiceId, _auraHomePage, colSpan: 4))
                {
                    ShowToast(choiceId, appName, "Live widget added");
                }
                else
                {
                    ShowToast("lumos", "Aura", "No open slot for widget");
                }
            }
        }
        else if (kind == "search_qa")
        {
            if (choiceId == "qa_unpin")
            {
                if (QuickActions.Unpin(targetId))
                {
                    QuickActionDescriptor? qa = LumosQuickActionStore.Find(targetId);
                    ShowToast("lumos", "LUMOS", $"Unpinned {qa?.Label ?? targetId}");
                }
                else
                {
                    ShowToast("lumos", "LUMOS", "Keep at least one action");
                }
            }
            else if (choiceId == "qa_custom")
            {
                LaunchOrResumeApp("settings:quickactions");
            }
        }
    }

    private Boolean TryHandleShadeLongPress(Int32 x, Int32 y, Boolean isAppMode)
    {
        if (!_shadeOpen) return false;
        for (Int32 i = 0; i < _searchQaRects.Count; i++)
        {
            (String qaId, Int32 qx, Int32 qy, Int32 qw, Int32 qh) = _searchQaRects[i];
            if (x >= qx && x <= qx + qw && y >= qy && y <= qy + qh)
            {
                QuickActionDescriptor? qa = LumosQuickActionStore.Find(qaId);
                if (qa is not null && !String.IsNullOrEmpty(qa.SettingsRoute))
                {
                    LaunchTargetFromContext(qa.SettingsRoute, isAppMode);
                    return true;
                }

                if (!isAppMode)
                {
                    Boolean canUnpin = QuickActions.PinnedIds.Count > 1;
                    _shellContextKind = "search_qa";
                    _shellContextTargetId = qaId;
                    _shellContextMenu = new LumuiContextMenuSpec(
                        qa?.Label ?? "Quick action",
                        qy + (qh / 2),
                        [
                            new LumuiContextMenuItemSpec("qa_unpin", "Unpin", LumuiDesignTokens.Glyphs.Close, Enabled: canUnpin),
                            new LumuiContextMenuItemSpec("qa_custom", "Customize quick actions", LumuiDesignTokens.Glyphs.Sliders)
                        ]);
                    AnimateShellContextMenuOpen();
                    return true;
                }
            }
        }

        return false;
    }

    private Boolean TryHandleShellLongPress(Int32 x, Int32 y)
    {
        if (_isLocked || _powerMenuOpen || _screenTorchOn || _letterJumpOpen || _tileSettingsAppId is not null || _shellContextMenu is not null || _shellConfirm is not null)
        {
            return false;
        }

        if (_shadeOpen)
        {
            return TryHandleShadeLongPress(x, y, isAppMode: false);
        }

        if (_plane == ShellPlane.Today)
        {
            if (LumosPresentationRegistry.Current.IsAuraLauncher)
            {
                // 1. Long-press on Left or Right dock shortcut -> quick shortcut picker
                Boolean hitLeftDock = _auraDockLeftRect.W > 0 && x >= _auraDockLeftRect.X && x <= _auraDockLeftRect.X + _auraDockLeftRect.W && y >= _auraDockLeftRect.Y && y <= _auraDockLeftRect.Y + _auraDockLeftRect.H;
                Boolean hitRightDock = _auraDockRightRect.W > 0 && x >= _auraDockRightRect.X && x <= _auraDockRightRect.X + _auraDockRightRect.W && y >= _auraDockRightRect.Y && y <= _auraDockRightRect.Y + _auraDockRightRect.H;
                if (hitLeftDock || hitRightDock)
                {
                    String curKey = hitLeftDock ? "aura.dock_left" : "aura.dock_right";
                    String curApp = LumosPresentationRegistry.GetPackSetting(curKey, hitLeftDock ? "messenger" : "mail");
                    List<LumuiContextMenuItemSpec> dockItems = [];
                    foreach ((String id, String name) in EnumerateInstalledApps())
                    {
                        String lbl = id.Equals(curApp, StringComparison.OrdinalIgnoreCase) ? $"{name}  ·  Current" : name;
                        dockItems.Add(new LumuiContextMenuItemSpec(id, lbl, LiteUiPrimitives.IconForApp(id)));
                    }

                    dockItems.Add(new LumuiContextMenuItemSpec("open_personalize", "More in Personalization", LumuiDesignTokens.Glyphs.Sliders));
                    _shellContextKind = hitLeftDock ? "aura_dock_left" : "aura_dock_right";
                    _shellContextTargetId = hitLeftDock ? "left" : "right";
                    _shellContextMenuScrollPx = 0;
                    _shellContextMenu = new LumuiContextMenuSpec(hitLeftDock ? "Left dock shortcut" : "Right dock shortcut", y, dockItems);
                    AnimateShellContextMenuOpen();
                    return true;
                }

                // 2. Long-press on ANY Aura Home icon OR live widget -> lift directly for sparse 4x5 drag-and-drop!
                //    (releasing without moving opens its quick action menu automatically)
                for (Int32 i = _renderedAuraItems.Count - 1; i >= 0; i--)
                {
                    (AuraHomeItem item, Int32 rx, Int32 ry, Int32 rw, Int32 rh) = _renderedAuraItems[i];
                    if (x >= rx && x <= rx + rw && y >= ry && y <= ry + rh)
                    {
                        _auraDraggingIcon = true;
                        _auraDragItem = item;
                        _auraDragOriginPage = item.Page;
                        _auraDragX = x;
                        _auraDragY = y;
                        _auraDragStartX = x;
                        _auraDragStartY = y;
                        _auraDragMoved = false;
                        _auraDragEdgeHoldMs = 0;
                        _auraDragEdgeDir = 0;
                        _needsRedraw = true;
                        return true;
                    }
                }

                // 3. Long-press on empty Home wallpaper -> Add unified LUMUI live widget / Customize / Reset
                List<LumuiContextMenuItemSpec> bgItems =
                [
                    new LumuiContextMenuItemSpec("add_widget", "Add live widget", LumuiDesignTokens.Glyphs.Plus),
                    new LumuiContextMenuItemSpec("open_personalize", "Customize Home", LumuiDesignTokens.Glyphs.Palette),
                    new LumuiContextMenuItemSpec("reset_aura_home", "Reset Home layout", LumuiDesignTokens.Glyphs.Refresh)
                ];
                _shellContextKind = "aura_home_bg";
                _shellContextTargetId = "home";
                _shellContextMenu = new LumuiContextMenuSpec("Home screen", y, bgItems);
                AnimateShellContextMenuOpen();
                return true;
            }

            for (Int32 i = _renderedStartTiles.Count - 1; i >= 0; i--)
            {
                (String appId, StartTileRect r) = _renderedStartTiles[i];
                if (x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H)
                {
                    _editingStartAppId = appId;
                    _draggingStartTile = false;
                    _downOnStartTile = true;
                    _downX = x;
                    _downY = y;
                    _dragStartX = x;
                    _dragStartY = y;
                    return true;
                }
            }

            return false;
        }

        if (_plane == ShellPlane.AllApps)
        {
            Boolean auraAll = LumosPresentationRegistry.Current.IsAuraLauncher;
            for (Int32 i = 0; i < _allAppsRowRects.Count; i++)
            {
                (String appId, String appName, Int32 rx, Int32 ry, Int32 rw, Int32 rh) = _allAppsRowRects[i];
                if (x >= rx && x <= rx + rw && y >= ry && y <= ry + rh)
                {
                    Boolean isPinned = auraAll ? AuraLayout.ContainsApp(appId) : StartLayout.IsPinned(appId);
                    List<LumuiContextMenuItemSpec> items =
                    [
                        new LumuiContextMenuItemSpec(
                            isPinned ? "unpin" : "pin",
                            auraAll ? (isPinned ? "Remove from Home" : "Add to Home") : (isPinned ? "Unpin from start" : "Pin to start"),
                            isPinned ? LumuiDesignTokens.Glyphs.Close : LumuiDesignTokens.Glyphs.Thumbtack)
                    ];
                    if (auraAll)
                    {
                        items.Add(new LumuiContextMenuItemSpec("aura_dock_left", "Set as left dock shortcut", LumuiDesignTokens.Glyphs.ArrowLeft));
                        items.Add(new LumuiContextMenuItemSpec("aura_dock_right", "Set as right dock shortcut", LumuiDesignTokens.Glyphs.ArrowRight));
                    }

                    items.Add(new LumuiContextMenuItemSpec("perms", "Permissions", LumuiDesignTokens.Glyphs.Shield));
                    if (LumosUninstalledAppsStore.CanUninstall(appId))
                    {
                        items.Add(new LumuiContextMenuItemSpec("uninstall", "Uninstall", LumuiDesignTokens.Glyphs.Trash));
                    }

                    _shellContextKind = "allapps";
                    _shellContextTargetId = appId;
                    _allAppsSearchKeyboardOpen = false;
                    _shellContextMenu = new LumuiContextMenuSpec(appName, ry + (rh / 2), items);
                    AnimateShellContextMenuOpen();
                    return true;
                }
            }

            return false;
        }

        if (_plane == ShellPlane.Search)
        {
            for (Int32 i = 0; i < _searchQaRects.Count; i++)
            {
                (String qaId, Int32 qx, Int32 qy, Int32 qw, Int32 qh) = _searchQaRects[i];
                if (x >= qx && x <= qx + qw && y >= qy && y <= qy + qh)
                {
                    QuickActionDescriptor? qa = LumosQuickActionStore.Find(qaId);
                    if (qa is not null && !String.IsNullOrEmpty(qa.SettingsRoute))
                    {
                        LaunchOrResumeApp(qa.SettingsRoute);
                        return true;
                    }

                    Boolean canUnpin = QuickActions.PinnedIds.Count > 1;
                    _shellContextKind = "search_qa";
                    _shellContextTargetId = qaId;
                    _shellContextMenu = new LumuiContextMenuSpec(
                        qa?.Label ?? "Quick action",
                        qy + (qh / 2),
                        [
                            new LumuiContextMenuItemSpec("qa_unpin", "Unpin", LumuiDesignTokens.Glyphs.Close, Enabled: canUnpin),
                            new LumuiContextMenuItemSpec("qa_custom", "Customize quick actions", LumuiDesignTokens.Glyphs.Sliders)
                        ]);
                    AnimateShellContextMenuOpen();
                    return true;
                }
            }
        }

        return false;
    }
    // =========================================================================
    private Boolean HandleAppWakeupIfPending()
    {
        if (_standaloneAppId is null) return false;
        String wakeupFlag = $"/run/lumos-app-wakeup-{Environment.ProcessId}";
        if (!File.Exists(wakeupFlag)) return false;

        try { File.Delete(wakeupFlag); } catch { }
        DrainAllPendingInputEvents();
        LoadPersistedSettings();
        Permissions.ReloadOverrides();
        _fb.InvalidatePresentCache();
        _needsRedraw = true;
        return true;
    }

    private void DrainAllPendingInputEvents()
    {
        NativeLinuxInterop.InputEvent32 ev = default;
        for (Int32 i = 0; i < _evFds.Count; i++)
        {
            Int32 fd = _evFds[i];
            if (fd < 0) continue;
            while (NativeLinuxInterop.Read(fd, &ev, (UIntPtr)sizeof(NativeLinuxInterop.InputEvent32)) == (IntPtr)sizeof(NativeLinuxInterop.InputEvent32))
            {
                // Discard stale events queued in the kernel evdev ring buffer while process was backgrounded/suspended.
            }
        }

        _touchActive = false;
        _touchPendingDown = false;
        _touchPendingUp = false;
        _touchLongPressHandled = false;
        _gesture = GestureMode.None;
        _scrollFlingActive = false;
        _scrollVelX = 0.0f;
        _scrollVelY = 0.0f;
        _scrollRemX = 0.0f;
        _scrollRemY = 0.0f;
        _dragOffsetX = 0;
        _dragOffsetY = 0;
        _dismissOpenAppIdx = -1;
        _dismissOpenAppPid = 0;
        _dismissOpenAppDy = 0;
        _powerCurtainDy = 0;
        _powerDownMs = 0;
        _powerLongHandled = false;
        _backDownMs = 0;
        _backLongHandled = false;
        _homeDownMs = 0;
        _homeLongHandled = false;
        _searchDownMs = 0;
        _searchLongHandled = false;
        _kbLongPressFired = false;
        _kbRepeatNextMs = 0;
        KbInteraction.Clear();
    }

    private void BackgroundSelfToShell(String target)
    {
        try { File.WriteAllText(ShellIpcFile, target); } catch { }
        NativeLinuxInterop.Kill(Environment.ProcessId, NativeLinuxInterop.SIGSTOP);
        String wakeupFlag = $"/run/lumos-app-wakeup-{Environment.ProcessId}";
        try { if (File.Exists(wakeupFlag)) File.Delete(wakeupFlag); } catch { }
        DrainAllPendingInputEvents();
        LoadPersistedSettings();
        Permissions.ReloadOverrides();
        _fb.InvalidatePresentCache();
        _needsRedraw = true;
    }

    private void LaunchOrResumeApp(String rawTarget)
    {
        PruneExitedChildren();
        String rawTrim = rawTarget.Trim();
        if (LumosPinnedSitesStore.Find(rawTrim) is { } pinnedSite)
        {
            rawTrim = $"browser:{pinnedSite.Url}";
        }

        String normId = rawTrim.ToLowerInvariant();
        String? subArg = null;
        Int32 colon = rawTrim.IndexOf(':');
        if (colon > 0)
        {
            normId = rawTrim[..colon].ToLowerInvariant();
            subArg = rawTrim[(colon + 1)..];
        }

        InstalledAppDescriptor? desc = _apps.Find(a => a.Id.Equals(normId, StringComparison.OrdinalIgnoreCase));
        if (desc is null) return;

        // Play smooth launch transition before handing /dev/fb0 to the child app!
        PlayAppLaunchTransition(desc.Id);

        ManagedChildApp? existing = _runningApps.Find(r => r.AppId.Equals(normId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && IsProcessAlive(existing.Pid))
        {
            if (subArg is not null)
            {
                // Restart settings cleanly if jumping to a specific tab (e.g. settings:3 Permissions!)
                KillManagedChild(existing.Pid);
            }
            else
            {
                existing.IsSuspended = false;
                existing.LastActiveMs = Environment.TickCount64;
                try { File.WriteAllText($"/run/lumos-app-wakeup-{existing.Pid}", "1"); } catch { }
                NativeLinuxInterop.Kill(existing.Pid, NativeLinuxInterop.SIGCONT);
                MonitorForegroundChild(existing);
                return;
            }
        }

        EnforceLowMemoryGuardian();

        try
        {
            Permissions.ReloadOverrides();
            if (desc.IsExternal && desc.Id == "browser" && !Permissions.IsGranted("browser", LumosPermission.HardwareNetwork))
            {
                ShowToast("settings:permissions", "Browser", "Network permission disabled — tap to open Settings");
                return;
            }

            String grantedPerms = Permissions.BuildGrantedEnvCsv(desc.Id);
            ProcessStartInfo psi = new()
            {
                FileName = desc.ExecPath,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (!desc.IsExternal && subArg is not null)
            {
                psi.ArgumentList.Add("--app");
                psi.ArgumentList.Add($"{desc.Id}:{subArg}");
            }
            else if (desc.IsExternal && desc.Id == "browser" && String.Equals(subArg, "weekend", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("file:///opt/lumos/weekend.html");
            }

            psi.Environment["LUMOS_APP_ID"] = subArg is not null ? $"{desc.Id}:{subArg}" : desc.Id;
            psi.Environment["LUMOS_GRANTED_PERMS"] = grantedPerms;
            psi.Environment["SDL_VIDEODRIVER"] = "fbcon";
            psi.Environment["SDL_FBDEV"] = "/dev/fb0";

            Process? proc = Process.Start(psi);
            if (proc is null) return;

            ManagedChildApp managed = new(desc.Id, desc.Name, desc.ExecPath, desc.IsExternal, proc.Id, proc);
            _runningApps.Insert(0, managed);
            MonitorForegroundChild(managed);
        }
        catch
        {
            ShowToast(desc.Id, desc.Name, "Could not start app");
        }
    }

    private void MonitorForegroundChild(ManagedChildApp child)
    {
        try { if (File.Exists(ShellIpcFile)) File.Delete(ShellIpcFile); } catch { }
        String? nextLaunchTarget = null;

        while (!_shouldExit)
        {
            if (!IsProcessAlive(child.Pid))
            {
                _runningApps.Remove(child);
                break;
            }

            if (File.Exists(ShellIpcFile))
            {
                String req = String.Empty;
                try { req = File.ReadAllText(ShellIpcFile, Encoding.UTF8).Trim().ToLowerInvariant(); File.Delete(ShellIpcFile); } catch { }
                CaptureChildSnapshot(child);
                child.IsSuspended = true;
                if (req.StartsWith("launch:", StringComparison.Ordinal))
                {
                    nextLaunchTarget = req["launch:".Length..];
                }
                else if (req.StartsWith("split:", StringComparison.Ordinal))
                {
                    String splitTop = req["split:".Length..].Trim();
                    EnterSplitScreen(String.IsNullOrEmpty(splitTop) ? child.AppId : splitTop);
                }
                else if (req == "split")
                {
                    EnterSplitScreen(child.AppId);
                }
                else if (req == "search") { _plane = ShellPlane.Today; OpenQuickActionsShade(focusSearch: false); }
                else if (req == "apps") _plane = ShellPlane.AllApps;
                else if (req == "sleep") { _plane = ShellPlane.Today; EnterSleep(); }
                else if (req == "powermenu") { OpenPowerCurtainAnimated(); }
                else if (req == "tasks") _plane = ShellPlane.OpenApps;
                else if (req == "timeline") _plane = ShellPlane.Timeline;
                else _plane = ShellPlane.Today;
                break;
            }

            if (File.Exists(CmdFile))
            {
                String cmd = String.Empty;
                try { cmd = File.ReadAllText(CmdFile, Encoding.UTF8).Trim(); } catch { }
                String low = cmd.ToLowerInvariant();
                if (IsShellControlCommand(low))
                {
                    CaptureChildSnapshot(child);
                    NativeLinuxInterop.Kill(child.Pid, NativeLinuxInterop.SIGSTOP);
                    child.IsSuspended = true;
                    break;
                }
            }

            if (PollHardwareKeysWhileChildRuns(child))
            {
                break;
            }

            NativeLinuxInterop.Usleep(20000);
        }

        DrainAllPendingInputEvents();
        LoadPersistedSettings();
        StartLayout.Load();
        RefreshLiveTileMetricsIfStale(force: true);
        Permissions.ReloadOverrides();
        LoadHeroImageIfChanged();
        ReadNowPlayingState();
        ApplyCapacitiveGlow(_capGlowEnabled && !_isSleeping);
        _fb.InvalidatePresentCache();

        if (!String.IsNullOrEmpty(nextLaunchTarget))
        {
            _needsRedraw = true;
            LaunchOrResumeApp(nextLaunchTarget);
            return;
        }

        // Play smooth return transition (Turnstile In for Home, Card Zoom-Out for Open Apps!)
        if (!_isSleeping && !_isLocked && !IsShadeVisible && (_splitHost is null || !_splitHost.IsActive))
        {
            if (_plane == ShellPlane.Today && !LumosPresentationRegistry.Current.IsAuraLauncher)
            {
                AnimateMosaicTurnstileIn();
            }
            else if (_plane == ShellPlane.OpenApps && child.Snapshot is not null)
            {
                AnimateOpenAppsZoomOut(child.Snapshot);
            }
        }

        _needsRedraw = true;
    }

    private static Boolean IsShellControlCommand(String low)
    {
        return low is "home" or "apps" or "jump" or "qa" or "tasks" or "search" or "timeline" or "lock" or "pinpad" or "unlock" or "powermenu" or "goodbye" or "killall" or "split" ||
               low.StartsWith("startpage ", StringComparison.Ordinal) ||
               low.StartsWith("launch ", StringComparison.Ordinal) ||
               low.StartsWith("split ", StringComparison.Ordinal) ||
               low.StartsWith("kill ", StringComparison.Ordinal);
    }

    private void CaptureChildSnapshot(ManagedChildApp child)
    {
        // Sync Shell orientation to match child app before reading /dev/fb0
        if (Int32.TryParse(ReadSetting("orientation"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 oriVal))
        {
            DisplayOrientation childOri = (DisplayOrientation)Math.Clamp(oriVal, 0, 2);
            if (_fb.Orientation != childOri)
            {
                _fb.SetOrientation(childOri);
            }
        }

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        ComputeOpenAppsCardGeometry(out _, out Int32 cardW, out Int32 cardH, out Int32 hdrH, out _);
        Int32 thumbW = Math.Max(_fb.Sc(140), cardW - 2);
        Int32 thumbH = Math.Max(_fb.Sc(160), cardH - hdrH - 1);
        child.Snapshot = _fb.CaptureLiveFbThumbnail(thumbW, thumbH, srcTopOffset: barH, srcBottomTrim: NavBarHeight);
    }

    /// <summary>
    /// Polls ALL evdev fds (INCLUDING event3 Synaptics RMI4 which carries BOTH touch AND capacitive keys!)
    /// while ignoring EV_ABS so the foreground app handles touch cleanly.
    /// </summary>
    private Boolean PollHardwareKeysWhileChildRuns(ManagedChildApp child)
    {
        Int32 n = Math.Min(_evFds.Count, 16);
        if (n == 0) return false;

        Span<NativeLinuxInterop.PollFd> pfds = stackalloc NativeLinuxInterop.PollFd[n];
        for (Int32 i = 0; i < n; i++)
        {
            pfds[i].Fd = _evFds[i];
            pfds[i].Events = NativeLinuxInterop.POLLIN;
            pfds[i].Revents = 0;
        }

        Int32 pollMs = _desktopSession is { IsActive: true }
            ? (_desktopSession.IsBusyOrAnimating ? 2 : 6)
            : 10;
        fixed (NativeLinuxInterop.PollFd* ptr = pfds)
        {
            if (NativeLinuxInterop.Poll(ptr, (UIntPtr)n, pollMs) > 0)
            {
                NativeLinuxInterop.InputEvent32 ev = default;
                for (Int32 i = 0; i < n; i++)
                {
                    if ((pfds[i].Revents & NativeLinuxInterop.POLLIN) == 0) continue;
                    while (NativeLinuxInterop.Read(pfds[i].Fd, &ev, (UIntPtr)sizeof(NativeLinuxInterop.InputEvent32)) == (IntPtr)sizeof(NativeLinuxInterop.InputEvent32))
                    {
                        if (ev.Type != NativeLinuxInterop.EV_KEY || ev.Code == NativeLinuxInterop.BTN_TOUCH) continue;

                        if (ev.Code == NativeLinuxInterop.KEY_HOMEPAGE || ev.Code == NativeLinuxInterop.KEY_HOME)
                        {
                            if (ev.Value == 1) { _homeDownMs = Environment.TickCount64; _homeLongHandled = false; }
                            else if (ev.Value == 0)
                            {
                                Boolean wasLong = _homeLongHandled;
                                _homeDownMs = 0;
                                if (!wasLong)
                                {
                                    SuspendChildAndSwitch(child, ShellPlane.Today);
                                    return true;
                                }
                            }
                        }
                        else if (ev.Code == NativeLinuxInterop.KEY_SEARCH)
                        {
                            if (ev.Value == 1) { _searchDownMs = Environment.TickCount64; _searchLongHandled = false; }
                            else if (ev.Value == 0)
                            {
                                Boolean wasLong = _searchLongHandled;
                                _searchDownMs = 0;
                                if (!wasLong && child.IsExternal)
                                {
                                    SuspendChildAndSwitch(child, ShellPlane.AllApps);
                                    return true;
                                }
                            }
                        }
                        else if (ev.Code == NativeLinuxInterop.KEY_BACK)
                        {
                            if (ev.Value == 1) { _backDownMs = Environment.TickCount64; _backLongHandled = false; }
                            else if (ev.Value == 0)
                            {
                                Boolean wasLong = _backLongHandled;
                                _backDownMs = 0;
                                if (!wasLong && child.IsExternal)
                                {
                                    // External Linux apps (like NetSurf) return cleanly on short Back!
                                    SuspendChildAndSwitch(child, ShellPlane.Today);
                                    return true;
                                }
                            }
                        }
                        else if (ev.Code == NativeLinuxInterop.KEY_VOLUMEUP && ev.Value == 1)
                        {
                            AdjustVolume(+10);
                        }
                        else if (ev.Code == NativeLinuxInterop.KEY_VOLUMEDOWN)
                        {
                            if (ev.Value == 1)
                            {
                                _volDownHeld = true;
                                _volDownPressMs = Environment.TickCount64;
                                if (_powerDownMs > 0)
                                {
                                    _screenshotComboConsumed = true;
                                    _powerLongHandled = true;
                                    CaptureSystemScreenshot(isAppMode: false, captureFromLiveFb: true);
                                }
                                else
                                {
                                    _volBeforeDownPct = _volumePct;
                                    AdjustVolume(-10);
                                }
                            }
                            else if (ev.Value == 0)
                            {
                                _volDownHeld = false;
                                _volDownPressMs = 0;
                                _volBeforeDownPct = -1;
                            }
                        }
                        else if (ev.Code == NativeLinuxInterop.KEY_POWER)
                        {
                            if (ev.Value == 1)
                            {
                                _powerDownMs = Environment.TickCount64;
                                _powerLongHandled = false;
                                if (_volDownHeld || (_volDownPressMs > 0 && (Environment.TickCount64 - _volDownPressMs) <= 220))
                                {
                                    _screenshotComboConsumed = true;
                                    _powerLongHandled = true;
                                    if (_volBeforeDownPct >= 0) SetVolume(_volBeforeDownPct);
                                    CaptureSystemScreenshot(isAppMode: false, captureFromLiveFb: true);
                                }
                            }
                            else if (ev.Value == 0)
                            {
                                Boolean wasLong = _powerLongHandled || _screenshotComboConsumed;
                                Boolean hadDown = _powerDownMs > 0;
                                _powerDownMs = 0;
                                _screenshotComboConsumed = false;
                                if (!wasLong && hadDown)
                                {
                                    SuspendChildAndSwitch(child, ShellPlane.Today);
                                    EnterSleep();
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
        }

        Int64 now = Environment.TickCount64;
        if (_desktopSession is { IsActive: true })
        {
            _desktopSession.Tick(now);
        }

        if (_powerDownMs > 0 && !_powerLongHandled && (now - _powerDownMs) >= 1500)
        {
            _powerLongHandled = true;
            SuspendChildAndSwitch(child, ShellPlane.Today);
            OpenPowerCurtainAnimated();
            return true;
        }

        if (_backDownMs > 0 && !_backLongHandled && (now - _backDownMs) >= 420)
        {
            _backLongHandled = true;
            SuspendChildAndSwitch(child, ShellPlane.OpenApps);
            return true;
        }

        if (_homeDownMs > 0 && !_homeLongHandled && (now - _homeDownMs) >= 450)
        {
            _homeLongHandled = true;
            if (_desktopSession is { IsActive: true })
            {
                _desktopSession.ToggleMultitaskSplitView();
                return false;
            }

            SuspendChildAndSwitch(child, ShellPlane.Today);
            EnterSplitScreen(child.AppId);
            return true;
        }

        if (_searchDownMs > 0 && !_searchLongHandled && (now - _searchDownMs) >= 480)
        {
            _searchLongHandled = true;
            SuspendChildAndSwitch(child, ShellPlane.Today);
            OpenQuickActionsShade(focusSearch: false);
            return true;
        }

        return false;
    }

    private void SuspendChildAndSwitch(ManagedChildApp child, ShellPlane target)
    {
        CaptureChildSnapshot(child);
        NativeLinuxInterop.Kill(child.Pid, NativeLinuxInterop.SIGSTOP);
        child.IsSuspended = true;
        child.LastActiveMs = Environment.TickCount64;
        _plane = target;
        _searchKeyboardOpen = false;
        if (target == ShellPlane.Timeline) RebuildTimeline();
        _openAppsScrollPx = 0;
    }

    private void KillManagedChild(Int32 pid)
    {
        if (pid <= 1) return;
        KillChildSubtree(pid, NativeLinuxInterop.SIGTERM);
        NativeLinuxInterop.Kill(pid, NativeLinuxInterop.SIGTERM);
        NativeLinuxInterop.Kill(pid, NativeLinuxInterop.SIGCONT);
        for (Int32 i = 0; i < 4 && IsProcessAlive(pid); i++) NativeLinuxInterop.Usleep(15000);
        if (IsProcessAlive(pid))
        {
            KillChildSubtree(pid, NativeLinuxInterop.SIGKILL);
            NativeLinuxInterop.Kill(pid, NativeLinuxInterop.SIGKILL);
            NativeLinuxInterop.Usleep(15000);
        }

        ManagedChildApp? found = _runningApps.Find(r => r.Pid == pid);
        if (found is not null)
        {
            if (found.AppId.Equals("music", StringComparison.OrdinalIgnoreCase))
            {
                _nowPlayingActive = false;
                try { File.WriteAllText("/run/lumos-nowplaying.cfg", $"playing=0\ntitle={_nowPlayingTitle}\nartist=LUMOS Sound\n"); } catch { }
            }

            try { found.ProcessHandle?.WaitForExit(100); } catch { }
            found.ProcessHandle?.Dispose();
            found.Snapshot = null;
            _runningApps.Remove(found);
        }
    }

    private static void KillChildSubtree(Int32 parentPid, Int32 sig)
    {
        try
        {
            String[] dirs = Directory.GetDirectories("/proc");
            for (Int32 i = 0; i < dirs.Length; i++)
            {
                String name = Path.GetFileName(dirs[i]);
                if (!Int32.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pid) || pid <= 1) continue;
                String statPath = Path.Combine(dirs[i], "stat");
                if (!File.Exists(statPath)) continue;
                String stat = File.ReadAllText(statPath);
                Int32 closeIdx = stat.LastIndexOf(')');
                if (closeIdx <= 0 || closeIdx + 3 >= stat.Length) continue;
                String[] rest = stat[(closeIdx + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (rest.Length >= 2 && Int32.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 ppid) && ppid == parentPid)
                {
                    NativeLinuxInterop.Kill(pid, sig);
                    if (sig == NativeLinuxInterop.SIGTERM) NativeLinuxInterop.Kill(pid, NativeLinuxInterop.SIGCONT);
                }
            }
        }
        catch
        {
            // Ignore proc scan race.
        }
    }

    private void EnforceLowMemoryGuardian()
    {
        if (_availRamMb >= 64 || _runningApps.Count <= 1) return;
        // Reap the oldest suspended background app cleanly on 256/512 MB devices!
        ManagedChildApp? victim = null;
        for (Int32 i = 0; i < _runningApps.Count; i++)
        {
            if (_runningApps[i].IsSuspended && (victim is null || _runningApps[i].LastActiveMs < victim.LastActiveMs))
            {
                victim = _runningApps[i];
            }
        }

        if (victim is not null)
        {
            KillManagedChild(victim.Pid);
        }
    }

    private void PruneExitedChildren()
    {
        for (Int32 i = _runningApps.Count - 1; i >= 0; i--)
        {
            if (!IsProcessAlive(_runningApps[i].Pid))
            {
                try { _runningApps[i].ProcessHandle?.WaitForExit(10); } catch { }
                _runningApps[i].ProcessHandle?.Dispose();
                _runningApps[i].Snapshot = null;
                _runningApps.RemoveAt(i);
                _needsRedraw = true;
            }
        }
    }

    private static Boolean IsProcessAlive(Int32 pid)
    {
        if (pid <= 1) return false;
        String statPath = $"/proc/{pid}/stat";
        if (!File.Exists(statPath)) return false;
        try
        {
            String stat = File.ReadAllText(statPath);
            Int32 closeIdx = stat.LastIndexOf(')');
            return !(closeIdx > 0 && closeIdx + 2 < stat.Length && stat[closeIdx + 2] == 'Z');
        }
        catch
        {
            return false;
        }
    }

    // =========================================================================
    // INPUT & LIVE GESTURE ENGINE (Touch + Capacitive Keys on Synaptics event3!)
    // =========================================================================
    private void PollInputs(Int32 timeoutMs, Boolean isAppMode)
    {
        if (isAppMode && HandleAppWakeupIfPending()) return;

        if (_evFds.Count == 0)
        {
            if (timeoutMs > 0) NativeLinuxInterop.Usleep((UInt32)(timeoutMs * 1000));
            return;
        }

        Int32 n = Math.Min(_evFds.Count, 16);
        Span<NativeLinuxInterop.PollFd> pfds = stackalloc NativeLinuxInterop.PollFd[n];
        for (Int32 i = 0; i < n; i++)
        {
            pfds[i].Fd = _evFds[i];
            pfds[i].Events = NativeLinuxInterop.POLLIN;
            pfds[i].Revents = 0;
        }

        fixed (NativeLinuxInterop.PollFd* ptr = pfds)
        {
            if (NativeLinuxInterop.Poll(ptr, (UIntPtr)n, timeoutMs) <= 0)
            {
                if (isAppMode) HandleAppWakeupIfPending();
                return;
            }
        }

        // CRITICAL: If this child app was suspended (SIGSTOP) while inside Poll() and just resumed (SIGCONT),
        // discard every touch/key event queued in the kernel evdev ring buffer while backgrounded BEFORE dispatching!
        if (isAppMode && HandleAppWakeupIfPending()) return;

        NativeLinuxInterop.InputEvent32 ev = default;
        for (Int32 i = 0; i < n; i++)
        {
            if ((pfds[i].Revents & NativeLinuxInterop.POLLIN) == 0) continue;
            while (NativeLinuxInterop.Read(pfds[i].Fd, &ev, (UIntPtr)sizeof(NativeLinuxInterop.InputEvent32)) == (IntPtr)sizeof(NativeLinuxInterop.InputEvent32))
            {
                if (isAppMode && HandleAppWakeupIfPending()) return;
                if (_evIsTouch[i])
                {
                    if (ev.Type == NativeLinuxInterop.EV_KEY && ev.Code != NativeLinuxInterop.BTN_TOUCH)
                    {
                        // CRITICAL: Synaptics RMI4 puts capacitive KEY_BACK, KEY_HOMEPAGE, KEY_SEARCH on event3!
                        HandleKeyEvent(ev, isAppMode);
                    }
                    else
                    {
                        HandleTouchEvent(i, ev, isAppMode);
                    }
                }
                else if (ev.Type == NativeLinuxInterop.EV_KEY)
                {
                    HandleKeyEvent(ev, isAppMode);
                }
            }
        }
    }

    private void HandleTouchEvent(Int32 devIdx, NativeLinuxInterop.InputEvent32 ev, Boolean isAppMode)
    {
        (Int32 minX, Int32 maxX, Int32 minY, Int32 maxY) = _touchBounds[devIdx];
        if (ev.Type == NativeLinuxInterop.EV_ABS)
        {
            if (ev.Code == NativeLinuxInterop.ABS_MT_POSITION_X || ev.Code == NativeLinuxInterop.ABS_X)
            {
                _touchX = MapAxis(ev.Value, minX, maxX, _fb.PhysicalWidth);
            }
            else if (ev.Code == NativeLinuxInterop.ABS_MT_POSITION_Y || ev.Code == NativeLinuxInterop.ABS_Y)
            {
                _touchY = MapAxis(ev.Value, minY, maxY, _fb.PhysicalHeight);
            }
            else if (ev.Code == NativeLinuxInterop.ABS_MT_TRACKING_ID)
            {
                if (ev.Value >= 0) _touchPendingDown = true;
                else _touchPendingUp = true;
            }
        }
        else if (ev.Type == NativeLinuxInterop.EV_KEY && ev.Code == NativeLinuxInterop.BTN_TOUCH)
        {
            if (ev.Value != 0) _touchPendingDown = true;
            else _touchPendingUp = true;
        }
        else if (ev.Type == NativeLinuxInterop.EV_SYN && ev.Code == NativeLinuxInterop.SYN_REPORT)
        {
            (Int32 lx, Int32 ly) = _fb.MapPhysicalToLogical(_touchX, _touchY);
            if (_touchPendingDown)
            {
                _touchPendingDown = false;
                _touchActive = true;
                OnPointerDown(lx, ly, isAppMode);
            }
            else if (_touchActive && !_touchPendingUp)
            {
                OnPointerMove(lx, ly, isAppMode);
            }

            if (_touchPendingUp)
            {
                _touchPendingUp = false;
                if (_touchActive)
                {
                    _touchActive = false;
                    OnPointerUp(lx, ly, isAppMode);
                }
            }
        }
    }

    private static Boolean IsKeyboardAction(LiteAction a) =>
        a is LiteAction.KeyChar or LiteAction.KeyBackspace or LiteAction.KeyEnter
            or LiteAction.KeyToggleShift or LiteAction.KeyToggleSymbols or LiteAction.KeyToggleAccents;

    private void ResetVelocitySamples(Int64 nowMs, Int32 x, Int32 y)
    {
        _velHead = 0;
        _velCount = 1;
        _velTimes[0] = nowMs;
        _velXs[0] = x;
        _velYs[0] = y;
        _scrollVelX = 0.0f;
        _scrollVelY = 0.0f;
        _scrollRemX = 0.0f;
        _scrollRemY = 0.0f;
    }

    private void RecordVelocitySample(Int64 nowMs, Int32 x, Int32 y)
    {
        _velHead = (_velHead + 1) % VelSampleCap;
        _velTimes[_velHead] = nowMs;
        _velXs[_velHead] = x;
        _velYs[_velHead] = y;
        if (_velCount < VelSampleCap)
        {
            _velCount++;
        }
    }

    private void ComputeReleaseVelocity(Int64 nowMs, out Single vx, out Single vy)
    {
        vx = 0.0f;
        vy = 0.0f;
        if (_velCount < 2)
        {
            return;
        }

        Int64 newestT = _velTimes[_velHead];
        if (nowMs - newestT > 110)
        {
            return;
        }

        Int32 newestX = _velXs[_velHead];
        Int32 newestY = _velYs[_velHead];
        Int32 refIdx = _velHead;
        for (Int32 k = 1; k < _velCount; k++)
        {
            Int32 idx = (_velHead - k + VelSampleCap) % VelSampleCap;
            Int64 age = newestT - _velTimes[idx];
            if (age > 115 && k > 1)
            {
                break;
            }

            refIdx = idx;
            if (age >= 70)
            {
                break;
            }
        }

        Int64 dtMs = newestT - _velTimes[refIdx];
        if (dtMs <= 0)
        {
            return;
        }

        Single dtSec = Math.Clamp(dtMs / 1000.0f, 0.008f, 0.140f);
        vx = Math.Clamp((newestX - _velXs[refIdx]) / dtSec, -6200.0f, 6200.0f);
        vy = Math.Clamp((newestY - _velYs[refIdx]) / dtSec, -6200.0f, 6200.0f);
    }

    private void StepKineticScroll(Boolean isAppMode)
    {
        if (!_scrollFlingActive || _touchActive || _isSleeping)
        {
            return;
        }

        Int64 nowMs = Environment.TickCount64;
        Int64 elapsedMs = nowMs - _scrollFlingTickMs;
        if (elapsedMs < 8)
        {
            return;
        }

        _scrollFlingTickMs = nowMs;
        Single dt = Math.Clamp(elapsedMs / 1000.0f, 0.008f, 0.045f);
        Single decay = MathF.Pow(0.955f, dt / 0.016f);
        Single minSpeed = _fb.Sc(10);

        if (_shadeOpen && !_shadeDragging)
        {
            Int32 maxS = ComputeSearchMaxScroll();
            Int32 prev = _searchScrollPx;
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0)
            {
                _searchScrollPx = Math.Clamp(_searchScrollPx - stepY, 0, maxS);
                if (_searchScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelY = 0.0f;
                    _scrollRemY = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }

            return;
        }

        if (isAppMode)
        {
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0 && _appHost is not null)
            {
                _appHost.OnVerticalScroll(stepY);
                if (!String.Equals(_standaloneAppId, "browser", StringComparison.OrdinalIgnoreCase))
                {
                    _needsRedraw = true;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }

            return;
        }

        if (_plane == ShellPlane.Today)
        {
            Int32 maxS = ComputeStartMaxScroll();
            Int32 prev = _startScrollPx;
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0)
            {
                _startScrollPx = Math.Clamp(_startScrollPx - stepY, 0, maxS);
                if (_startScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelY = 0.0f;
                    _scrollRemY = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }
        }
        else if (_plane == ShellPlane.AllApps)
        {
            Int32 maxS = ComputeAllAppsMaxScroll();
            Int32 prev = _allAppsScrollPx;
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0)
            {
                _allAppsScrollPx = Math.Clamp(_allAppsScrollPx - stepY, 0, maxS);
                if (_allAppsScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelY = 0.0f;
                    _scrollRemY = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }
        }
        else if (_plane == ShellPlane.Timeline)
        {
            Int32 maxS = ComputeTimelineMaxScroll();
            Int32 prev = _timelineScrollPx;
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0)
            {
                _timelineScrollPx = Math.Clamp(_timelineScrollPx - stepY, 0, maxS);
                if (_timelineScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelY = 0.0f;
                    _scrollRemY = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }
        }
        else if (_plane == ShellPlane.Search)
        {
            Int32 maxS = ComputeSearchMaxScroll();
            Int32 prev = _searchScrollPx;
            _scrollRemY += _scrollVelY * dt;
            Int32 stepY = (Int32)MathF.Truncate(_scrollRemY);
            _scrollRemY -= stepY;
            _scrollVelY *= decay;
            if (stepY != 0)
            {
                _searchScrollPx = Math.Clamp(_searchScrollPx - stepY, 0, maxS);
                if (_searchScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelY = 0.0f;
                    _scrollRemY = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelY) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelY = 0.0f;
                _scrollRemY = 0.0f;
            }
        }
        else if (_plane == ShellPlane.OpenApps)
        {
            ComputeOpenAppsCardGeometry(out _, out Int32 cw, out _, out _, out Int32 cg);
            Int32 cardStep = cw + cg;
            Int32 maxS = Math.Max(0, (_runningApps.Count - 1) * cardStep);
            Int32 prev = _openAppsScrollPx;
            _scrollRemX += _scrollVelX * dt;
            Int32 stepX = (Int32)MathF.Truncate(_scrollRemX);
            _scrollRemX -= stepX;
            _scrollVelX *= decay;
            if (stepX != 0)
            {
                _openAppsScrollPx = Math.Clamp(_openAppsScrollPx - stepX, 0, maxS);
                if (_openAppsScrollPx != prev)
                {
                    _needsRedraw = true;
                }
                else
                {
                    _scrollFlingActive = false;
                    _scrollVelX = 0.0f;
                    _scrollRemX = 0.0f;
                }
            }

            if (MathF.Abs(_scrollVelX) < minSpeed)
            {
                _scrollFlingActive = false;
                _scrollVelX = 0.0f;
                _scrollRemX = 0.0f;
            }
        }
        else
        {
            _scrollFlingActive = false;
            _scrollVelX = 0.0f;
            _scrollVelY = 0.0f;
            _scrollRemX = 0.0f;
            _scrollRemY = 0.0f;
        }
    }

    private void OnPointerDown(Int32 x, Int32 y, Boolean isAppMode = false)
    {
        _downX = x;
        _downY = y;
        _lastMoveX = x;
        _lastMoveY = y;
        _downMs = Environment.TickCount64;
        _lastMoveTimeMs = _downMs;
        ResetVelocitySamples(_downMs, x, y);
        _scrollFlingActive = false;
        _dragOffsetX = 0;
        _dragOffsetY = 0;
        _dismissOpenAppIdx = -1;
        _dismissOpenAppPid = 0;
        _dismissOpenAppDy = 0;
        _touchLongPressHandled = false;
        _kbLongPressFired = false;
        _kbRepeatNextMs = 0;
        _editModeSwitchedTileOnDown = false;
        if (_pressedStartAppId is not null)
        {
            _pressedStartAppId = null;
            _needsRedraw = true;
        }

        _gesture = GestureMode.PotentialTap;
        _startedInStatusBar = !_isSleeping && !_isLocked && !_powerMenuOpen && !_screenTorchOn && !IsShadeVisible && y <= StatusBarGrabZoneH;
        KbInteraction.Clear();

        if (!isAppMode && !IsShadeVisible && _plane == ShellPlane.OpenApps)
        {
            ComputeOpenAppsCardGeometry(out _, out Int32 cw, out _, out _, out Int32 cg);
            Int32 cardStep = cw + cg;
            Int32 maxS = Math.Max(0, (_runningApps.Count - 1) * cardStep);
            _openAppsStartedAtRightEdge = _runningApps.Count <= 1 || _openAppsScrollPx >= maxS - _fb.Sc(6);
        }
        else
        {
            _openAppsStartedAtRightEdge = false;
        }

        if (_isSleeping || _isLocked || _powerMenuOpen || _goodbyePreviewOpen || _isShuttingDown) return;

        // Instant keyboard key highlight & floating WP preview popup (works in Shell, Shade, AND ALL Standalone Apps!)
        for (Int32 i = _hits.Count - 1; i >= 0; i--)
        {
            HitBox hb = _hits[i];
            if (x >= hb.X && x <= hb.X + hb.W && y >= hb.Y && y <= hb.Y + hb.H)
            {
                if (IsKeyboardAction(hb.Action))
                {
                    KbInteraction.HasPressedKey = true;
                    KbInteraction.KeyX = hb.X;
                    KbInteraction.KeyY = hb.Y;
                    KbInteraction.KeyW = hb.W;
                    KbInteraction.KeyH = hb.H;
                    KbInteraction.KeyAction = hb.Action;
                    KbInteraction.KeyChar = hb.Action == LiteAction.KeyChar ? (Char)hb.Param : '\0';
                    _gesture = GestureMode.KeyboardPress;
                    _needsRedraw = true;
                    return;
                }

                break;
            }
        }

        // Direct touch-drag on Brightness or Volume slider (works inside Shade in BOTH Shell & App Mode!)
        if (_bSliderW > 0 && x >= _bSliderX - _fb.Sc(14) && x <= _bSliderX + _bSliderW + _fb.Sc(14) && y >= _bSliderY - _fb.Sc(8) && y <= _bSliderY + _bSliderH + _fb.Sc(10))
        {
            _gesture = GestureMode.BrightnessDrag;
            UpdateBrightnessFromX(x);
            return;
        }

        if (_vSliderW > 0 && x >= _vSliderX - _fb.Sc(14) && x <= _vSliderX + _vSliderW + _fb.Sc(14) && y >= _vSliderY - _fb.Sc(8) && y <= _vSliderY + _vSliderH + _fb.Sc(10))
        {
            _gesture = GestureMode.VolumeDrag;
            UpdateVolumeFromX(x);
            return;
        }

        if (IsShadeVisible)
        {
            // Keep all touches inside the Shade; never leak to Split Screen or underlying App!
            return;
        }

        // Split-screen vertical/horizontal multitasking: direct divider resize, drag-to-reorder & pane scrolling
        if (!isAppMode && !_isLocked && !_powerMenuOpen && !_goodbyePreviewOpen && !_isShuttingDown && _splitHost is { IsActive: true })
        {
            Boolean inSoftNav = NavBarHeight > 0 && y >= _fb.Height - NavBarHeight;
            if (!inSoftNav && !_startedInStatusBar && _splitHost.TryPointerDown(x, y))
            {
                return;
            }
        }

        // App-custom drag start (e.g. Settings -> Quick actions grid, Maps pan, Browser touch coordinate!)
        if (isAppMode && !_startedInStatusBar && _appHost is not null && _appHost.TryBeginPointerDown(x, y))
        {
            return;
        }

        // Start Screen Edit Mode: grab & move ANY tile (or tap another tile to switch selection), while Normal Mode shows subtle press-in feedback!
        _downOnStartTile = false;
        if (!isAppMode && _plane == ShellPlane.Today && _tileSettingsAppId is null && _shellContextMenu is null && _shellConfirm is null)
        {
            if (_editingStartAppId is not null)
            {
                // Do not hijack corner badge taps (Unpin / Resize / Tile Settings) or top-right Checkmark
                for (Int32 i = _hits.Count - 1; i >= 0; i--)
                {
                    HitBox hb = _hits[i];
                    if (hb.Action is LiteAction.StartTileResize or LiteAction.StartTileUnpin or LiteAction.StartTileSettings &&
                        x >= hb.X && x <= hb.X + hb.W && y >= hb.Y && y <= hb.Y + hb.H)
                    {
                        return;
                    }
                }

                for (Int32 i = _renderedStartTiles.Count - 1; i >= 0; i--)
                {
                    StartTileRect r = _renderedStartTiles[i].Rect;
                    if (x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H)
                    {
                        String touchedId = _renderedStartTiles[i].AppId;
                        if (!touchedId.Equals(_editingStartAppId, StringComparison.OrdinalIgnoreCase))
                        {
                            _editingStartAppId = touchedId;
                            _editModeSwitchedTileOnDown = true;
                            _needsRedraw = true;
                        }

                        _downOnStartTile = true;
                        _dragStartX = x;
                        _dragStartY = y;
                        break;
                    }
                }
            }
            else
            {
                for (Int32 i = _renderedStartTiles.Count - 1; i >= 0; i--)
                {
                    StartTileRect r = _renderedStartTiles[i].Rect;
                    if (x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H)
                    {
                        _pressedStartAppId = _renderedStartTiles[i].AppId;
                        _needsRedraw = true;
                        break;
                    }
                }
            }
        }
    }

    private void OnPointerMove(Int32 x, Int32 y, Boolean isAppMode)
    {
        if (_isSleeping) return;

        Int32 dx = x - _downX;
        Int32 dy = y - _downY;
        Int32 stepX = x - _lastMoveX;
        Int32 stepY = y - _lastMoveY;
        _lastMoveX = x;
        _lastMoveY = y;
        Int64 moveNowMs = Environment.TickCount64;
        _lastMoveTimeMs = moveNowMs;
        if (stepX != 0 || stepY != 0)
        {
            RecordVelocitySample(moveNowMs, x, y);
        }

        // Direct 1:1 Aura Home Icon Drag-and-Drop (tracks finger, supports edge-hold page flipping)
        if (_auraDraggingIcon && !isAppMode)
        {
            _auraDragX = x;
            _auraDragY = y;
            Int32 moveDist = Math.Abs(x - _auraDragStartX) + Math.Abs(y - _auraDragStartY);
            if (moveDist > _fb.Sc(10))
            {
                _auraDragMoved = true;
            }

            if (_auraDragMoved)
            {
                Int32 edgeMargin = _fb.Sc(36);
                Int32 edgeDir = x < edgeMargin ? -1 : (x > _fb.Width - edgeMargin ? 1 : 0);
                if (edgeDir == 0)
                {
                    _auraDragEdgeDir = 0;
                    _auraDragEdgeHoldMs = 0;
                }
                else if (edgeDir != _auraDragEdgeDir)
                {
                    _auraDragEdgeDir = edgeDir;
                    _auraDragEdgeHoldMs = moveNowMs;
                }
                else if (moveNowMs - _auraDragEdgeHoldMs >= 420)
                {
                    Int32 nextPage = Math.Clamp(_auraHomePage + edgeDir, 0, AuraHomeLayoutStore.MaxPages - 1);
                    if (nextPage != _auraHomePage)
                    {
                        _auraHomePage = nextPage;
                        _auraDragEdgeHoldMs = moveNowMs + 240;
                    }
                    else
                    {
                        _auraDragEdgeHoldMs = moveNowMs;
                    }
                }
            }

            _needsRedraw = true;
            return;
        }

        if (_gesture == GestureMode.KeyboardPress)
        {
            if (KbInteraction.IsAltPopupOpen && KbInteraction.AltChars.Length > 0 && KbInteraction.AltCellW > 0)
            {
                Int32 idx = Math.Clamp((x - KbInteraction.AltStripX) / KbInteraction.AltCellW, 0, KbInteraction.AltChars.Length - 1);
                if (idx != KbInteraction.AltSelectedIdx)
                {
                    KbInteraction.AltSelectedIdx = idx;
                    _needsRedraw = true;
                }
            }

            return;
        }

        if (_gesture == GestureMode.BrightnessDrag)
        {
            UpdateBrightnessFromX(x);
            return;
        }

        if (_gesture == GestureMode.VolumeDrag)
        {
            UpdateVolumeFromX(x);
            return;
        }

        Int32 slop = (!isAppMode && _plane == ShellPlane.Today && LumosPresentationRegistry.Current.IsAuraLauncher)
            ? _fb.Sc(11)
            : _fb.Sc(14);

        // Universal Top Status Bar Pull-Down Shade gesture (works in Shell, Split Screen, AND ALL Standalone Apps!)
        if (_gesture == GestureMode.PotentialTap && _startedInStatusBar && !IsShadeVisible && dy > slop && dy > Math.Abs(dx))
        {
            if (_apps.Count == 0) DiscoverInstalledApps();
            RebuildTimeline();
            QuickActions.Load();
            _gesture = GestureMode.ShadeDrag;
            _shadeDragging = true;
            _shadeDragFromOpen = false;
            _shadeOpen = false;
            _searchKeyboardOpen = false;
            _searchScrollPx = 0;
            _shadeRevealPx = Math.Clamp(dy, 0, ShadeMaxReveal);
            _needsRedraw = true;
            return;
        }

        if (_gesture == GestureMode.ShadeDrag)
        {
            _shadeRevealPx = _shadeDragFromOpen
                ? Math.Clamp(ShadeMaxReveal + dy, 0, ShadeMaxReveal)
                : Math.Clamp(dy, 0, ShadeMaxReveal);
            _needsRedraw = true;
            return;
        }

        if (_shadeOpen && !_shadeDragging)
        {
            if (_gesture == GestureMode.PotentialTap && (Math.Abs(dx) > slop || Math.Abs(dy) > slop))
            {
                if (Math.Abs(dy) >= Math.Abs(dx))
                {
                    Int32 maxS = ComputeSearchMaxScroll();
                    Boolean startedOnBottomHandle = _downY >= _fb.Height - NavBarHeight - _fb.Sc(46);
                    if (startedOnBottomHandle && dy < 0)
                    {
                        _gesture = GestureMode.ShadeDrag;
                        _shadeDragging = true;
                        _shadeDragFromOpen = true;
                        _shadeRevealPx = Math.Clamp(ShadeMaxReveal + dy, 0, ShadeMaxReveal);
                    }
                    else if (!_searchKeyboardOpen && String.IsNullOrEmpty(_searchQuery) && maxS > 0 && !(dy < 0 && _searchScrollPx >= maxS))
                    {
                        _gesture = GestureMode.ShadeScroll;
                    }
                    else if (dy < 0)
                    {
                        _gesture = GestureMode.ShadeDrag;
                        _shadeDragging = true;
                        _shadeDragFromOpen = true;
                        _shadeRevealPx = Math.Clamp(ShadeMaxReveal + dy, 0, ShadeMaxReveal);
                    }
                    else
                    {
                        _gesture = GestureMode.None;
                    }
                }
                else
                {
                    _gesture = GestureMode.None;
                }
            }

            if (_gesture == GestureMode.ShadeScroll)
            {
                Int32 maxS = ComputeSearchMaxScroll();
                if (_searchScrollPx >= maxS && dy < -_fb.Sc(28))
                {
                    _gesture = GestureMode.ShadeDrag;
                    _shadeDragging = true;
                    _shadeDragFromOpen = true;
                    _shadeRevealPx = Math.Clamp(ShadeMaxReveal + dy + _fb.Sc(28), 0, ShadeMaxReveal);
                }
                else
                {
                    _searchScrollPx = Math.Clamp(_searchScrollPx - stepY, 0, maxS);
                }

                _needsRedraw = true;
            }

            return;
        }

        if (_powerMenuOpen)
        {
            if (_gesture == GestureMode.PotentialTap && (Math.Abs(dx) > slop || Math.Abs(dy) > slop))
            {
                _gesture = GestureMode.VerticalDrag;
            }

            if (_gesture == GestureMode.VerticalDrag)
            {
                Int32 curtainH = Math.Max(_fb.Sc(180), _fb.Height / 2);
                _powerCurtainDy = Math.Clamp(dy, -curtainH, _fb.Height);
                _needsRedraw = true;
            }

            return;
        }

        if (_goodbyePreviewOpen || _isShuttingDown) return;

        // Context menu vertical scroll (e.g., full installed-app dock shortcut picker & live widget picker)
        if (!isAppMode && _shellContextMenu is not null)
        {
            Int32 maxCtxScroll = LumuiChrome.ContextMenuMaxScroll(_fb, NavBarHeight, _shellContextMenu);
            if (maxCtxScroll > 0 && Math.Abs(dy) > slop && stepY != 0)
            {
                _gesture = GestureMode.ListScroll;
                _shellContextMenuScrollPx = Math.Clamp(_shellContextMenuScrollPx - stepY, 0, maxCtxScroll);
                _needsRedraw = true;
            }

            return;
        }

        // Tile Settings modal scroll
        if (!isAppMode && _tileSettingsAppId is not null)
        {
            if (Math.Abs(dy) > slop && stepY != 0)
            {
                _gesture = GestureMode.ListScroll;
                _tileSettingsScrollPx = Math.Clamp(_tileSettingsScrollPx - stepY, 0, _fb.Sc(640));
                _needsRedraw = true;
            }

            return;
        }

        if (!isAppMode && !_isLocked && !_powerMenuOpen && !_goodbyePreviewOpen && !_isShuttingDown && _splitHost is { IsActive: true })
        {
            if (_splitHost.TryPointerMove(x, y, dx, dy, stepX, stepY))
            {
                _gesture = GestureMode.AppCustomDrag;
                _needsRedraw = true;
                return;
            }

            return;
        }

        if (isAppMode && _appHost is not null && _appHost.TryDragMove(x, y, dx, dy))
        {
            _gesture = GestureMode.AppCustomDrag;
            _needsRedraw = true;
            return;
        }

        if (!isAppMode && _plane == ShellPlane.Today && _editingStartAppId is not null && (_draggingStartTile || _downOnStartTile))
        {
            if (!_draggingStartTile && (Math.Abs(dx) > _fb.Sc(8) || Math.Abs(dy) > _fb.Sc(8)))
            {
                BeginTileDrag(_editingStartAppId, _downX, _downY, x, y);
            }

            if (_draggingStartTile)
            {
                _dragStartX = x;
                _dragStartY = y;
                UpdateTileDragPreview(moveNowMs, force: false);
                _needsRedraw = true;
                return;
            }
        }

        if (_gesture == GestureMode.PotentialTap && (Math.Abs(dx) > slop || Math.Abs(dy) > slop))
        {
            _pressedStartAppId = null;
            // Lock gesture axis — NEVER fire a button click once dragging starts!
            if (isAppMode)
            {
                _gesture = Math.Abs(dx) > Math.Abs(dy) ? GestureMode.HorizontalDrag : GestureMode.ListScroll;
            }
            else if (_letterJumpOpen || _screenTorchOn || _tileSettingsAppId is not null || _shellContextMenu is not null || _shellConfirm is not null)
            {
                _gesture = GestureMode.None;
            }
            else if (_editingStartAppId is not null)
            {
                // In Start Edit Mode, dragging empty background/gutter vertically still scrolls the Start screen!
                _gesture = (!_downOnStartTile && Math.Abs(dy) >= Math.Abs(dx)) ? GestureMode.ListScroll : GestureMode.None;
            }
            else if (_isLocked || _powerMenuOpen)
            {
                _gesture = GestureMode.VerticalDrag;
            }
            else if (Math.Abs(dx) > Math.Abs(dy))
            {
                _gesture = (_plane == ShellPlane.OpenApps && _runningApps.Count > 1) ? GestureMode.ListScroll : GestureMode.HorizontalDrag;
            }
            else if (_plane == ShellPlane.OpenApps && _runningApps.Count > 0 &&
                     TryFindOpenAppCardAt(_downX, _downY, out Int32 cardIdx, out Int32 cardX, out Int32 cardY, out Int32 cardW, out Int32 cardH))
            {
                _gesture = GestureMode.OpenAppDismissDrag;
                _dismissOpenAppIdx = cardIdx;
                _dismissOpenAppPid = _runningApps[cardIdx].Pid;
                _dismissCardX = cardX;
                _dismissCardY = cardY;
                _dismissCardW = cardW;
                _dismissCardH = cardH;
                _dismissOpenAppDy = 0;
            }
            else
            {
                _gesture = _plane is ShellPlane.Today or ShellPlane.AllApps or ShellPlane.Timeline ? GestureMode.ListScroll : GestureMode.VerticalDrag;
            }
        }

        if (isAppMode)
        {
            Boolean isBrowser = String.Equals(_standaloneAppId, "browser", StringComparison.OrdinalIgnoreCase);
            if (_gesture == GestureMode.ListScroll && stepY != 0)
            {
                _appHost?.OnVerticalScroll(stepY);
                if (!isBrowser) _needsRedraw = true;
            }
            else if (isBrowser && _gesture == GestureMode.HorizontalDrag && stepX != 0)
            {
                _appHost?.OnHorizontalSwipe(stepX);
            }

            return;
        }

        if (_isLocked && _gesture == GestureMode.VerticalDrag)
        {
            Boolean requirePin = IsPinRequiredActive();
            ComputePasscodeLayout(out _, out _, out _, out _, out _, out Int32 keypadY, out _, out Int32 panelH);
            if (!_lockCurtainDismissed)
            {
                // Smooth 1:1 bottom-to-top Lock Screen drag (attached PIN panel rises from bottom when PIN is active)
                Int32 maxTravel = requirePin ? panelH : _fb.Height;
                _dragOffsetY = dy < 0 ? Math.Clamp(dy, -maxTravel, 0) : 0;
                _needsRedraw = true;
                return;
            }
            else if (requirePin && _downY < keypadY && dy > 0)
            {
                // Dragging down from wallpaper/header slides the attached PIN panel smoothly back down!
                _dragOffsetY = Math.Clamp(-panelH + dy, -panelH, 0);
                _needsRedraw = true;
                return;
            }
        }

        if (_powerMenuOpen && _gesture == GestureMode.VerticalDrag)
        {
            Int32 curtainH = Math.Max(_fb.Sc(180), _fb.Height / 2);
            _powerCurtainDy = Math.Clamp(dy, -curtainH, _fb.Height);
            _needsRedraw = true;
            return;
        }

        if (_gesture == GestureMode.OpenAppDismissDrag && !_isLocked && !_powerMenuOpen)
        {
            _dismissOpenAppDy = Math.Clamp(dy, -_fb.Height, _fb.Height);
            _needsRedraw = true;
            return;
        }

        if (_gesture == GestureMode.HorizontalDrag && !_isLocked && !_powerMenuOpen)
        {
            ShellPlane? nb = ResolveHorizontalNeighbor(_plane, dx);
            _dragOffsetX = nb is not null ? Math.Clamp(dx, -_fb.Width, _fb.Width) : (dx / 4);
            _needsRedraw = true;
        }
        else if (_gesture == GestureMode.VerticalDrag && !_isLocked && !_powerMenuOpen)
        {
            ShellPlane? nb = ResolveVerticalNeighbor(_plane, dy);
            _dragOffsetY = nb is not null ? Math.Clamp(dy, -_fb.Height, _fb.Height) : (dy / 4);
            _needsRedraw = true;
        }
        else if (_gesture == GestureMode.ListScroll)
        {
            if (_plane == ShellPlane.Today)
            {
                Int32 maxS = ComputeStartMaxScroll();
                Int32 delta = _fb.IsLandscape ? stepX : stepY;
                _startScrollPx = Math.Clamp(_startScrollPx - delta, 0, maxS);
                _needsRedraw = true;
            }
            else if (_plane == ShellPlane.AllApps)
            {
                if (_allAppsSearchKeyboardOpen)
                {
                    _allAppsSearchKeyboardOpen = false;
                }

                Int32 maxS = ComputeAllAppsMaxScroll();
                _allAppsScrollPx = Math.Clamp(_allAppsScrollPx - stepY, 0, maxS);
                _needsRedraw = true;
            }
            else if (_plane == ShellPlane.Timeline)
            {
                Int32 maxS = ComputeTimelineMaxScroll();
                _timelineScrollPx = Math.Clamp(_timelineScrollPx - stepY, 0, maxS);
                _needsRedraw = true;
            }
            else if (_plane == ShellPlane.Search)
            {
                Int32 maxS = ComputeSearchMaxScroll();
                if ((maxS == 0 && dy > 0) || (_searchScrollPx == 0 && dy > _fb.Sc(24)))
                {
                    _gesture = GestureMode.VerticalDrag;
                    _dragOffsetY = dy;
                }
                else
                {
                    _searchScrollPx = Math.Clamp(_searchScrollPx - stepY, 0, maxS);
                }

                _needsRedraw = true;
            }
            else if (_plane == ShellPlane.OpenApps)
            {
                // Scroll hysteresis: only return to Today if the swipe STARTED at the right edge AND dragged past 56dp!
                ComputeOpenAppsCardGeometry(out _, out Int32 cw, out _, out _, out Int32 cg);
                Int32 cardStep = cw + cg;
                Int32 maxS = Math.Max(0, (_runningApps.Count - 1) * cardStep);
                if (_openAppsStartedAtRightEdge && dx < -_fb.Sc(56))
                {
                    _gesture = GestureMode.HorizontalDrag;
                    _dragOffsetX = dx + _fb.Sc(56);
                }
                else
                {
                    _openAppsScrollPx = Math.Clamp(_openAppsScrollPx - stepX, 0, maxS);
                }

                _needsRedraw = true;
            }
        }
    }

    private void OnPointerUp(Int32 x, Int32 y, Boolean isAppMode)
    {
        Int64 nowMs = Environment.TickCount64;
        GestureMode finishedGesture = _gesture;
        _gesture = GestureMode.None;
        if (_pressedStartAppId is not null)
        {
            _pressedStartAppId = null;
            _needsRedraw = true;
        }

        if (_isSleeping)
        {
            if (nowMs - _lastTapUpMs <= 450)
            {
                WakeFromSleep();
                _lastTapUpMs = 0;
            }
            else
            {
                _lastTapUpMs = nowMs;
            }

            return;
        }

        if (finishedGesture == GestureMode.KeyboardPress)
        {
            Boolean wasAlt = KbInteraction.IsAltPopupOpen;
            Char[] alts = KbInteraction.AltChars;
            Int32 altIdx = KbInteraction.AltSelectedIdx;
            LiteAction kAct = KbInteraction.KeyAction;
            Char kChar = KbInteraction.KeyChar;
            Boolean repeatedBs = kAct == LiteAction.KeyBackspace && _kbLongPressFired;
            KbInteraction.Clear();
            _kbLongPressFired = false;
            _needsRedraw = true;

            if (wasAlt && alts.Length > 0)
            {
                Char chosen = alts[Math.Clamp(altIdx, 0, alts.Length - 1)];
                DispatchAction(new HitBox(0, 0, 0, 0, LiteAction.KeyChar, chosen), isAppMode, x, y);
            }
            else if (!repeatedBs && kAct != LiteAction.None)
            {
                DispatchAction(new HitBox(0, 0, 0, 0, kAct, kAct == LiteAction.KeyChar ? kChar : 0), isAppMode, x, y);
            }

            return;
        }

        // ALWAYS commit Start tile drag-drop with smooth settle glide + empty-row compaction!
        if ((finishedGesture == GestureMode.StartTileDrag || _draggingStartTile) && !isAppMode && _editingStartAppId is not null)
        {
            _touchLongPressHandled = false;
            _editModeSwitchedTileOnDown = false;
            _downOnStartTile = false;
            _dragStartX = x;
            _dragStartY = y;
            CommitTileDragAndAnimateSettle();
            return;
        }

        // Commit direct Aura Home Icon / Widget Drag-and-Drop (or open quick context menu if released without dragging)
        if (_auraDraggingIcon && !isAppMode)
        {
            AuraHomeItem? dragItem = _auraDragItem;
            Boolean moved = _auraDragMoved;
            _auraDraggingIcon = false;
            _auraDragItem = null;
            _auraDragMoved = false;
            _auraDragEdgeHoldMs = 0;
            _auraDragEdgeDir = 0;
            _touchLongPressHandled = false;

            if (dragItem is not null)
            {
                String dragId = dragItem.AppId;
                if (!moved)
                {
                    _auraContextItem = dragItem;
                    Int32 nextPageNum = ((dragItem.Page + 1) % Math.Max(2, AuraLayout.PageCount)) + 1;
                    if (dragItem.IsWidget)
                    {
                        List<LumuiContextMenuItemSpec> wItems =
                        [
                            new LumuiContextMenuItemSpec("toggle_width", dragItem.ColSpan >= 4 ? "Resize to half width (2x1)" : "Resize to full width (4x1)", LumuiDesignTokens.Glyphs.Expand),
                            new LumuiContextMenuItemSpec("move_page_next", $"Move to page {nextPageNum}", LumuiDesignTokens.Glyphs.Columns),
                            new LumuiContextMenuItemSpec("unpin", "Remove widget", LumuiDesignTokens.Glyphs.Close)
                        ];
                        _shellContextKind = "aura_home_widget";
                        _shellContextTargetId = dragId;
                        _shellContextMenu = new LumuiContextMenuSpec($"{ResolveAppDisplayName(dragId)} widget", y, wItems);
                    }
                    else
                    {
                        List<LumuiContextMenuItemSpec> items =
                        [
                            new LumuiContextMenuItemSpec("move_page_next", $"Move to page {nextPageNum}", LumuiDesignTokens.Glyphs.Columns),
                            new LumuiContextMenuItemSpec("aura_dock_left", "Set as left dock shortcut", LumuiDesignTokens.Glyphs.Thumbtack),
                            new LumuiContextMenuItemSpec("aura_dock_right", "Set as right dock shortcut", LumuiDesignTokens.Glyphs.Thumbtack),
                            new LumuiContextMenuItemSpec("unpin", "Remove from Home", LumuiDesignTokens.Glyphs.Close)
                        ];
                        _shellContextKind = "aura_home_icon";
                        _shellContextTargetId = dragId;
                        _shellContextMenu = new LumuiContextMenuSpec(ResolveAppDisplayName(dragId), y, items);
                    }

                    AnimateShellContextMenuOpen();
                    return;
                }

                Int32 barH = LumuiChrome.StatusBarHeight(_fb);
                Int32 w = _fb.Width;
                Boolean showDock = LumosPresentationRegistry.Current.HasAuraBottomDock;
                if (y < barH + _fb.Sc(58))
                {
                    AuraLayout.RemoveItem(dragItem);
                    ShowToast(dragId, ResolveAppDisplayName(dragId), LumuiLocale.T(dragItem.IsWidget ? "Widget removed" : "Removed from Home"), logToTimeline: false);
                }
                else if (!dragItem.IsWidget && showDock && _auraGridGeom.DockH > 0 && y >= _auraGridGeom.DockY && x < (w / 3))
                {
                    LumosPresentationRegistry.SetPackSetting("aura.dock_left", dragId);
                    ShowToast(dragId, ResolveAppDisplayName(dragId), LumuiLocale.T("Left dock updated"), logToTimeline: false);
                }
                else if (!dragItem.IsWidget && showDock && _auraGridGeom.DockH > 0 && y >= _auraGridGeom.DockY && x >= ((w * 2) / 3))
                {
                    LumosPresentationRegistry.SetPackSetting("aura.dock_right", dragId);
                    ShowToast(dragId, ResolveAppDisplayName(dragId), LumuiLocale.T("Right dock updated"), logToTimeline: false);
                }
                else if (_auraGridGeom.CellW > 0 && _auraGridGeom.RowH > 0 && _auraGridGeom.Cols > 0)
                {
                    Int32 colOffsetPx = ((dragItem.ColSpan - 1) * _auraGridGeom.CellW) / 2;
                    Int32 hc = Math.Clamp((x - _auraGridGeom.GridX - colOffsetPx) / _auraGridGeom.CellW, 0, Math.Max(0, _auraGridGeom.Cols - dragItem.ColSpan));
                    Int32 hr = Math.Clamp((y - _auraGridGeom.GridY) / _auraGridGeom.RowH, 0, Math.Max(0, _auraGridGeom.Rows - dragItem.RowSpan));
                    AuraLayout.MoveOrSwap(dragItem, _auraHomePage, hc, hr);
                }
            }

            _needsRedraw = true;
            return;
        }

        if (_touchLongPressHandled)
        {
            _touchLongPressHandled = false;
            return;
        }

        Int32 dx0 = x - _downX;
        Int32 dy0 = y - _downY;
        Int64 dur0 = Math.Max(1, nowMs - _downMs);

        if (finishedGesture == GestureMode.ShadeDrag)
        {
            ComputeReleaseVelocity(nowMs, out _, out Single shadeVy);
            Boolean commitOpen;
            if (!_shadeDragFromOpen)
            {
                Boolean fastDown = dy0 > _fb.Sc(34) && (shadeVy > _fb.Sc(380) || ((dy0 * 1000) / dur0) > _fb.Sc(420));
                commitOpen = _shadeRevealPx > (ShadeMaxReveal * 18 / 100) || fastDown;
            }
            else
            {
                Int32 closedPx = ShadeMaxReveal - Math.Clamp(_shadeRevealPx, 0, ShadeMaxReveal);
                Boolean fastUp = dy0 < -_fb.Sc(34) && (shadeVy < -_fb.Sc(380) || ((-dy0 * 1000) / dur0) > _fb.Sc(420));
                commitOpen = !(closedPx > (ShadeMaxReveal * 18 / 100) || fastUp);
            }

            AnimateShadeFinish(open: commitOpen, isAppMode);
            return;
        }

        if (finishedGesture == GestureMode.ShadeScroll)
        {
            ComputeReleaseVelocity(nowMs, out _, out Single relVy);
            if (MathF.Abs(relVy) > _fb.Sc(55))
            {
                _scrollVelY = relVy;
                _scrollRemY = 0.0f;
                _scrollFlingActive = true;
                _scrollFlingTickMs = nowMs;
            }

            return;
        }

        if (_shadeOpen)
        {
            if (finishedGesture == GestureMode.BrightnessDrag)
            {
                UpdateBrightnessFromX(x);
                return;
            }

            if (finishedGesture == GestureMode.VolumeDrag)
            {
                UpdateVolumeFromX(x);
                return;
            }

            if (finishedGesture == GestureMode.PotentialTap)
            {
                for (Int32 i = _hits.Count - 1; i >= 0; i--)
                {
                    HitBox hb = _hits[i];
                    if (x >= hb.X && x <= hb.X + hb.W && y >= hb.Y && y <= hb.Y + hb.H)
                    {
                        DispatchAction(hb, isAppMode, x, y);
                        return;
                    }
                }
            }

            return;
        }

        if (!isAppMode && !_isLocked && !_powerMenuOpen && !_goodbyePreviewOpen && !_isShuttingDown && _splitHost is { IsActive: true })
        {
            Boolean wasDrag = _splitHost.IsDraggingPane || finishedGesture == GestureMode.AppCustomDrag;
            Boolean handledUp = _splitHost.TryPointerUp(x, y);
            if (wasDrag)
            {
                _needsRedraw = true;
                return;
            }

            if (finishedGesture == GestureMode.PotentialTap)
            {
                // First check split-screen chrome hits (Change / Swap / Close / Picker / Soft Nav Bar)
                for (Int32 i = _hits.Count - 1; i >= 0; i--)
                {
                    HitBox hb = _hits[i];
                    if (x >= hb.X && x <= hb.X + hb.W && y >= hb.Y && y <= hb.Y + hb.H)
                    {
                        DispatchAction(hb, isAppMode: false, x, y);
                        return;
                    }
                }

                // Otherwise route tap straight into the touched Top or Bottom live app pane!
                if (_splitHost.HandleTapInPane(x, y))
                {
                    _needsRedraw = true;
                    return;
                }
            }

            if (handledUp)
            {
                _needsRedraw = true;
            }

            return;
        }

        if (finishedGesture == GestureMode.AppCustomDrag && isAppMode && _appHost is not null)
        {
            _appHost.TryDragEnd(x, y);
            _needsRedraw = true;
            return;
        }

        if (finishedGesture == GestureMode.BrightnessDrag)
        {
            UpdateBrightnessFromX(x);
            return;
        }

        if (finishedGesture == GestureMode.VolumeDrag)
        {
            UpdateVolumeFromX(x);
            return;
        }

        if (isAppMode && _appHost is not null)
        {
            _appHost.TryDragEnd(x, y);
        }

        Int32 dx = x - _downX;
        Int32 dy = y - _downY;
        Int64 durMs = Math.Max(1, nowMs - _downMs);

        if (isAppMode)
        {
            if (finishedGesture == GestureMode.ListScroll)
            {
                ComputeReleaseVelocity(nowMs, out _, out Single relVy);
                if (MathF.Abs(relVy) > _fb.Sc(55))
                {
                    _scrollVelY = relVy;
                    _scrollRemY = 0.0f;
                    _scrollFlingActive = true;
                    _scrollFlingTickMs = nowMs;
                    return;
                }
            }

            if (finishedGesture == GestureMode.HorizontalDrag && Math.Abs(dx) > _fb.Sc(55))
            {
                if (_appHost is not null && _appHost.OnHorizontalSwipe(dx)) _needsRedraw = true;
                return;
            }

            if (finishedGesture != GestureMode.PotentialTap) return;
        }
        else
        {
            if (finishedGesture == GestureMode.ListScroll)
            {
                ComputeReleaseVelocity(nowMs, out Single relVx, out Single relVy);
                Boolean fastY = _plane is ShellPlane.Today or ShellPlane.AllApps or ShellPlane.Timeline or ShellPlane.Search && MathF.Abs(relVy) > _fb.Sc(55);
                Boolean fastX = _plane == ShellPlane.OpenApps && MathF.Abs(relVx) > _fb.Sc(55);
                if (fastY || fastX)
                {
                    _scrollVelX = fastX ? relVx : 0.0f;
                    _scrollVelY = fastY ? relVy : 0.0f;
                    _scrollRemX = 0.0f;
                    _scrollRemY = 0.0f;
                    _scrollFlingActive = true;
                    _scrollFlingTickMs = nowMs;
                    _dragOffsetX = 0;
                    _dragOffsetY = 0;
                    return;
                }
            }

            if (_goodbyePreviewOpen)
            {
                _goodbyePreviewOpen = false;
                _needsRedraw = true;
                return;
            }

            if (_powerMenuOpen)
            {
                if (finishedGesture == GestureMode.VerticalDrag)
                {
                    ComputeReleaseVelocity(nowMs, out _, out Single relVy);
                    if (ShouldPowerOffFromDrag(_powerCurtainDy, _fb.Height, relVy, durMs, _fb.Scale))
                    {
                        AnimatePowerCurtainFinish(+1);
                    }
                    else if (ShouldCancelPowerCurtainFromDrag(_powerCurtainDy, _fb.Height, relVy, durMs, _fb.Scale))
                    {
                        AnimatePowerCurtainFinish(-1);
                    }
                    else
                    {
                        AnimatePowerCurtainFinish(0);
                    }
                }
                else if (finishedGesture == GestureMode.PotentialTap && y > (_fb.Height / 2))
                {
                    AnimatePowerCurtainFinish(-1);
                }
                else
                {
                    AnimatePowerCurtainFinish(0);
                }

                return;
            }

            if (_isLocked && !_lockCurtainDismissed)
            {
                if (finishedGesture == GestureMode.VerticalDrag)
                {
                    Boolean requirePin = IsPinRequiredActive();
                    ComputePasscodeLayout(out _, out _, out _, out _, out _, out _, out _, out Int32 panelH);
                    // Pocket & ghost-touch protection: user must drag past 50% of travel height (or panelH for attached PIN panel)
                    Boolean commit = ShouldUnlockFromDrag(_dragOffsetY, requirePin ? panelH : _fb.Height);
                    AnimateLockCurtainFinish(unlock: commit);
                }
                else
                {
                    ClearAnimLayerCache();
                    _dragOffsetY = 0;
                    _needsRedraw = true;
                }

                return;
            }

            if (_isLocked && _lockCurtainDismissed && IsPinRequiredActive() && _dragOffsetY < 0)
            {
                ComputePasscodeLayout(out _, out _, out _, out _, out _, out _, out _, out Int32 panelH);
                Boolean keepPinOpen = (-_dragOffsetY) > (panelH * 65 / 100);
                AnimateLockCurtainFinish(unlock: keepPinOpen);
                return;
            }

            if (finishedGesture == GestureMode.OpenAppDismissDrag)
            {
                ComputeReleaseVelocity(nowMs, out _, out Single relVy);
                Boolean validCard = _dismissOpenAppIdx >= 0 && _dismissOpenAppIdx < _runningApps.Count && _runningApps[_dismissOpenAppIdx].Pid == _dismissOpenAppPid;
                Boolean commitDismiss = validCard && ShouldDismissOpenAppCard(_dismissOpenAppDy, _dismissCardH, relVy, durMs, _fb.Scale);
                AnimateOpenAppDismissFinish(commitDismiss);
                return;
            }

            if (finishedGesture == GestureMode.HorizontalDrag)
            {
                ComputeReleaseVelocity(nowMs, out Single relVx, out _);
                ShellPlane? nb = ResolveHorizontalNeighbor(_plane, dx);
                Boolean fastFlick = Math.Abs(dx) > _fb.Sc(38) && (MathF.Abs(relVx) > _fb.Sc(420) || (Math.Abs(dx) * 1000 / durMs) > _fb.Sc(500));
                Boolean commit = nb is not null && (Math.Abs(dx) > (_fb.Width * 26 / 100) || fastFlick);
                AnimatePlaneFinish(horizontal: true, commit ? nb : null);
                return;
            }

            if (finishedGesture == GestureMode.VerticalDrag)
            {
                ComputeReleaseVelocity(nowMs, out _, out Single relVy);
                Boolean fastFlick = Math.Abs(dy) > _fb.Sc(38) && (MathF.Abs(relVy) > _fb.Sc(420) || (Math.Abs(dy) * 1000 / durMs) > _fb.Sc(500));
                ShellPlane? nb = ResolveVerticalNeighbor(_plane, dy);
                Boolean commit = nb is not null && (Math.Abs(dy) > (_fb.Height * 20 / 100) || fastFlick);
                AnimatePlaneFinish(horizontal: false, commit ? nb : null);
                return;
            }

            if (finishedGesture != GestureMode.PotentialTap)
            {
                _dragOffsetX = 0;
                _dragOffsetY = 0;
                _needsRedraw = true;
                return;
            }
        }

        // Clean tap only (NEVER fired after a swipe/scroll!)
        if (_editModeSwitchedTileOnDown)
        {
            _editModeSwitchedTileOnDown = false;
            _needsRedraw = true;
            return;
        }

        for (Int32 i = _hits.Count - 1; i >= 0; i--)
        {
            HitBox hb = _hits[i];
            if (x >= hb.X && x <= hb.X + hb.W && y >= hb.Y && y <= hb.Y + hb.H)
            {
                DispatchAction(hb, isAppMode, x, y);
                return;
            }
        }
    }

    private static Single EaseOutQuint(Single t)
    {
        Single inv = 1.0f - Math.Clamp(t, 0.0f, 1.0f);
        Single inv2 = inv * inv;
        return 1.0f - (inv2 * inv2 * inv);
    }

    private static Single EaseInCubic(Single t)
    {
        Single c = Math.Clamp(t, 0.0f, 1.0f);
        return c * c * c;
    }

    internal static Boolean ShouldUseMosaicLaunchTurnstile(Boolean isAuraLauncher) => !isAuraLauncher;

    /// <summary>
    /// Plays an appropriate app-launch transition before handing the framebuffer to an app:
    ///  - In Open Apps: zooms the tapped app's card preview smoothly up to full screen
    ///  - In Aura: smoothly expands an Aura app surface from the tapped icon (never Mosaic tiles)
    ///  - In Mosaic Start / All Apps: 3D tile turnstile / horizontal turnstile slide-out
    /// </summary>
    private void PlayAppLaunchTransition(String targetAppId)
    {
        if (_reducedMotion || _isSleeping || _isLocked || IsShadeVisible)
        {
            return;
        }

        if (_plane == ShellPlane.OpenApps)
        {
            Int32 cardIdx = _runningApps.FindIndex(r => r.AppId.Equals(targetAppId, StringComparison.OrdinalIgnoreCase));
            if (cardIdx >= 0 && _runningApps[cardIdx].Snapshot is { } snap)
            {
                AnimateOpenAppsZoomIn(cardIdx, snap);
            }

            return;
        }

        Boolean isAura = LumosPresentationRegistry.Current.IsAuraLauncher;
        if (!ShouldUseMosaicLaunchTurnstile(isAura))
        {
            AnimateAuraAppLaunch(targetAppId);
            return;
        }

        if (_plane == ShellPlane.Today && _renderedStartTiles.Count > 0)
        {
            AnimateMosaicTurnstileOut(targetAppId);
        }
        else if (_plane == ShellPlane.AllApps)
        {
            AnimateAllAppsSlideOut();
        }
    }

    private void AnimateAuraAppLaunch(String targetAppId)
    {
        if (_reducedMotion) return;

        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 bodyH = Math.Max(64, h - barH - navH);
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        ILumosRenderBackend rb = _fb.RenderBackend;

        // Upload a compact 64x64 surface swatch matching active Aura theme background
        const Int32 texSz = 64;
        UInt32[] px = new UInt32[texSz * texSz];
        Array.Fill(px, th.Bg | 0xFF000000U);
        RgbaImage surfaceSwatch = new(texSz, texSz, px);
        _fb.UploadImageLayer(surfaceSwatch, ref _zoomCardLayer);

        // Locate tapped icon rect if launched from Aura Home
        Int32 defSz = _fb.Sc(72);
        Int32 startX = (w - defSz) / 2;
        Int32 startY = barH + ((bodyH - defSz) / 2);
        Int32 startW = defSz;
        Int32 startH = defSz;
        if (_plane == ShellPlane.Today)
        {
            for (Int32 i = 0; i < _renderedAuraItems.Count; i++)
            {
                (AuraHomeItem item, Int32 ix, Int32 iy, Int32 iw, Int32 ih) = _renderedAuraItems[i];
                if (item.AppId.Equals(targetAppId, StringComparison.OrdinalIgnoreCase))
                {
                    startX = ix;
                    startY = iy;
                    startW = Math.Max(24, iw);
                    startH = Math.Max(24, ih);
                    break;
                }
            }
        }

        const Double durationMs = 145.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(elapsed / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);

            Int32 curX = startX + (Int32)MathF.Round((0 - startX) * ease);
            Int32 curY = startY + (Int32)MathF.Round((barH - startY) * ease);
            Int32 curW = Math.Max(16, startW + (Int32)MathF.Round((w - startW) * ease));
            Int32 curH = Math.Max(16, startH + (Int32)MathF.Round((bodyH - startH) * ease));

            _fb.BeginCompositorFrame();
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
            rb.SetClipRect(0, barH, w, bodyH);
            rb.DrawLayerQuad(_zoomCardLayer!, 0, 0, texSz, texSz, curX, curY, curW, curH, bilinear: true, shade: 1.0f);
            rb.ResetClipRect();
            if (barH > 0) rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
            if (navH > 0) rb.DrawLayerQuad(_animLayerBg!, 0, h - navH, w, navH, 0, h - navH, w, navH);
            _fb.EndCompositorFrameAndPresent(fast: true);

            if (elapsed >= durationMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    private void AnimateMosaicTurnstileOut(String tappedAppId)
    {
        if (_reducedMotion || _renderedStartTiles.Count == 0) return;

        // Upload current rendered Start screen once to the active render backend
        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        ILumosRenderBackend rb = _fb.RenderBackend;

        // Assign staggered Mosaic turnstile delays (top-to-bottom cascade; tapped tile lingers)
        Int32 count = _renderedStartTiles.Count;
        (String AppId, StartTileRect Rect, Double DelayMs)[] items = new (String, StartTileRect, Double)[count];
        Int32 minY = Int32.MaxValue;
        Int32 maxY = 1;
        for (Int32 i = 0; i < count; i++)
        {
            StartTileRect r = _renderedStartTiles[i].Rect;
            if (r.Y < minY) minY = r.Y;
            if (r.Y > maxY) maxY = r.Y;
        }

        Int32 ySpan = Math.Max(1, maxY - minY);
        for (Int32 i = 0; i < count; i++)
        {
            (String aid, StartTileRect r) = _renderedStartTiles[i];
            Boolean isTapped = aid.Equals(tappedAppId, StringComparison.OrdinalIgnoreCase);
            Double delay = isTapped ? 78.0 : (((r.Y - minY) * 58.0) / ySpan);
            items[i] = (aid, r, delay);
        }

        const Double tileSwingMs = 150.0;
        const Double totalMs = 228.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            _fb.BeginCompositorFrame(clear: true, clearColorArgb: th.Bg);

            if (barH > 0)
            {
                rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
            }
            if (navH > 0)
            {
                rb.DrawLayerQuad(_animLayerBg!, 0, h - navH, w, navH, 0, h - navH, w, navH);
            }

            rb.SetClipRect(0, barH, w, Math.Max(1, h - barH - navH));
            for (Int32 i = 0; i < count; i++)
            {
                (_, StartTileRect r, Double delay) = items[i];
                Single localT = Math.Clamp((Single)((elapsed - delay) / tileSwingMs), 0.0f, 1.0f);
                if (localT >= 1.0f) continue;

                Single e = EaseInCubic(localT);
                Single angle = e * (MathF.PI * 0.49f);
                Int32 dstW = (Int32)MathF.Round(r.W * MathF.Cos(angle));
                if (dstW <= 2) continue;

                Int32 swingLeft = (Int32)MathF.Round(e * (r.X + (r.W * 0.28f)));
                Int32 dstX = r.X - swingLeft;
                Int32 yTilt = (Int32)MathF.Round(MathF.Sin(angle) * Math.Min(_fb.Sc(24), r.H * 0.08f));
                Single shade = 1.0f - (0.34f * MathF.Sin(angle));
                rb.DrawLayerPerspectiveQuad(_animLayerBg!, r.X, r.Y, r.W, r.H, dstX, r.Y, dstW, r.H, yTilt, shade);
            }

            rb.ResetClipRect();
            _fb.EndCompositorFrameAndPresent(fast: true);

            if (elapsed >= totalMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    private void AnimateMosaicTurnstileIn()
    {
        if (_reducedMotion) return;

        // Render the target Start screen offscreen first so _renderedStartTiles & pixels are fresh
        RenderShellFrame();
        if (_renderedStartTiles.Count == 0) return;

        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        ILumosRenderBackend rb = _fb.RenderBackend;

        Int32 count = _renderedStartTiles.Count;
        (StartTileRect Rect, Double DelayMs)[] items = new (StartTileRect, Double)[count];
        Int32 minY = Int32.MaxValue;
        Int32 maxY = 1;
        for (Int32 i = 0; i < count; i++)
        {
            StartTileRect r = _renderedStartTiles[i].Rect;
            if (r.Y < minY) minY = r.Y;
            if (r.Y > maxY) maxY = r.Y;
        }

        Int32 ySpan = Math.Max(1, maxY - minY);
        for (Int32 i = 0; i < count; i++)
        {
            StartTileRect r = _renderedStartTiles[i].Rect;
            Double delay = ((r.Y - minY) * 65.0) / ySpan;
            items[i] = (r, delay);
        }

        const Double tileSwingMs = 175.0;
        const Double totalMs = 240.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            _fb.BeginCompositorFrame(clear: true, clearColorArgb: th.Bg);

            if (barH > 0)
            {
                rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
            }
            if (navH > 0)
            {
                rb.DrawLayerQuad(_animLayerBg!, 0, h - navH, w, navH, 0, h - navH, w, navH);
            }

            rb.SetClipRect(0, barH, w, Math.Max(1, h - barH - navH));
            for (Int32 i = 0; i < count; i++)
            {
                (StartTileRect r, Double delay) = items[i];
                Single localT = Math.Clamp((Single)((elapsed - delay) / tileSwingMs), 0.0f, 1.0f);
                if (localT <= 0.0f) continue;

                Single inv = 1.0f - EaseOutQuint(localT);
                Single angle = inv * (MathF.PI * 0.44f);
                Int32 dstW = Math.Max(2, (Int32)MathF.Round(r.W * MathF.Cos(angle)));
                Int32 offsetRight = (Int32)MathF.Round(inv * ((w - r.X) * 0.36f + _fb.Sc(42)));
                Int32 dstX = r.X + offsetRight;
                Int32 yTilt = -(Int32)MathF.Round(MathF.Sin(angle) * Math.Min(_fb.Sc(22), r.H * 0.07f));
                Single shade = 1.0f - (0.30f * MathF.Sin(angle));
                rb.DrawLayerPerspectiveQuad(_animLayerBg!, r.X, r.Y, r.W, r.H, dstX, r.Y, dstW, r.H, yTilt, shade);
            }

            rb.ResetClipRect();
            _fb.EndCompositorFrameAndPresent(fast: true);

            if (elapsed >= totalMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        // Restore final crisp un-distorted frame
        _fb.BeginCompositorFrame();
        rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
        _fb.EndCompositorFrameAndPresent(fast: true);
        ClearAnimLayerCache();
    }

    private void AnimateOpenAppsZoomOut(RgbaImage appSnap)
    {
        if (_reducedMotion) return;

        // Render the Open Apps multitasking view offscreen as backdrop and upload both layers once
        RenderShellFrame();
        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        _fb.UploadImageLayer(appSnap, ref _zoomCardLayer);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        ComputeOpenAppsCardGeometry(out Int32 cardsTop, out Int32 cardW, out Int32 cardH, out Int32 hdrH, out _);

        Int32 endX = pad + 1;
        Int32 endY = cardsTop + hdrH;
        Int32 endW = Math.Max(32, cardW - 2);
        Int32 endH = Math.Max(32, cardH - hdrH - 1);
        Int32 startY = barH;
        Int32 startH = Math.Max(64, h - barH - navH);
        ILumosRenderBackend rb = _fb.RenderBackend;

        const Double durationMs = 195.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            Single ease = EaseOutQuint((Single)(elapsed / durationMs));
            Int32 curX = (Int32)MathF.Round(endX * ease);
            Int32 curY = startY + (Int32)MathF.Round((endY - startY) * ease);
            Int32 curW = w + (Int32)MathF.Round((endW - w) * ease);
            Int32 curH = startH + (Int32)MathF.Round((endH - startH) * ease);

            _fb.BeginCompositorFrame();
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
            rb.DrawLayerQuad(_zoomCardLayer!, 0, 0, appSnap.Width, appSnap.Height, curX, curY, Math.Max(16, curW), Math.Max(16, curH), bilinear: true);
            _fb.EndCompositorFrameAndPresent(fast: true);

            if (elapsed >= durationMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    private void AnimateOpenAppsZoomIn(Int32 cardIndex, RgbaImage appSnap)
    {
        if (_reducedMotion) return;

        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        _fb.UploadImageLayer(appSnap, ref _zoomCardLayer);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 pad = LumuiChrome.PagePad(_fb);
        ComputeOpenAppsCardGeometry(out Int32 cardsTop, out Int32 cardW, out Int32 cardH, out Int32 hdrH, out Int32 cardGap);

        Int32 startX = pad + (cardIndex * (cardW + cardGap)) - _openAppsScrollPx + 1;
        Int32 startY = cardsTop + hdrH;
        Int32 startW = Math.Max(32, cardW - 2);
        Int32 startH = Math.Max(32, cardH - hdrH - 1);
        Int32 endY = barH;
        Int32 endH = Math.Max(64, h - barH - navH);
        ILumosRenderBackend rb = _fb.RenderBackend;

        const Double durationMs = 175.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            Single ease = EaseOutQuint((Single)(elapsed / durationMs));
            Int32 curX = startX + (Int32)MathF.Round((0 - startX) * ease);
            Int32 curY = startY + (Int32)MathF.Round((endY - startY) * ease);
            Int32 curW = startW + (Int32)MathF.Round((w - startW) * ease);
            Int32 curH = startH + (Int32)MathF.Round((endH - startH) * ease);

            _fb.BeginCompositorFrame();
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
            rb.DrawLayerQuad(_zoomCardLayer!, 0, 0, appSnap.Width, appSnap.Height, curX, curY, Math.Max(16, curW), Math.Max(16, curH), bilinear: true);
            _fb.EndCompositorFrameAndPresent(fast: true);

            if (elapsed >= durationMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    private void AnimateAllAppsSlideOut()
    {
        if (_reducedMotion) return;

        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 navH = NavBarHeight;
        Int32 bodyH = Math.Max(1, h - barH - navH);
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        ILumosRenderBackend rb = _fb.RenderBackend;

        const Double durationMs = 155.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            Single e = EaseInCubic((Single)(elapsed / durationMs));
            Single angle = e * (MathF.PI * 0.48f);
            Int32 dstW = (Int32)MathF.Round(w * MathF.Cos(angle));
            Int32 dstX = -(Int32)MathF.Round(e * w * 0.28f);
            Int32 yTilt = (Int32)MathF.Round(MathF.Sin(angle) * _fb.Sc(22));
            Single shade = 1.0f - (0.35f * MathF.Sin(angle));

            _fb.BeginCompositorFrame(clear: true, clearColorArgb: th.Bg);
            if (barH > 0) rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
            if (navH > 0) rb.DrawLayerQuad(_animLayerBg!, 0, h - navH, w, navH, 0, h - navH, w, navH);
            if (dstW > 2)
            {
                rb.SetClipRect(0, barH, w, bodyH);
                rb.DrawLayerPerspectiveQuad(_animLayerBg!, 0, barH, w, bodyH, dstX, barH, dstW, bodyH, yTilt, shade);
                rb.ResetClipRect();
            }

            _fb.EndCompositorFrameAndPresent(fast: true);
            if (elapsed >= durationMs) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    /// <summary>
    /// Smooth 60 FPS pop-open reveal animation when long-pressing an app or quick action to show its context menu.
    /// </summary>
    private List<(String Id, String Name)> EnumerateInstalledApps()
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

        List<(String Id, String Name)> list = [];
        foreach (KeyValuePair<String, String> kv in apps.OrderBy(static k => k.Value, StringComparer.OrdinalIgnoreCase))
        {
            list.Add((kv.Key, kv.Value));
        }

        return list;
    }

    private void AnimateShellContextMenuOpen()
    {
        _shellContextMenuScrollPx = 0;
        if (_reducedMotion || _shellContextMenu is null) return;

        // Snapshot current screen once as static backdrop
        _fb.CaptureBackbufferLayer(ref _animLayerBg);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        Int32 navH = NavBarHeight;
        ILumosRenderBackend rb = _fb.RenderBackend;
        const Double durationMs = 165.0;
        Stopwatch animSw = Stopwatch.StartNew();
        while (true)
        {
            Double elapsed = animSw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(elapsed / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);

            _fb.BeginCompositorFrame();
            rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, h, 0, 0, w, h);
            _fb.EndCompositorFrame();
            _fb.ResetTransformAndClip();
            LumuiChrome.DrawContextMenu(_fb, _hits, th, navH, _shellContextMenu, revealProgress: ease);
            LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, navH, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
            _fb.PresentFast();

            if (t >= 1.0f) break;
            PaceAnimationFrame(animSw, elapsed);
        }

        ClearAnimLayerCache();
    }

    private void PaceAnimationFrame(Stopwatch sw, Double frameStartMs)
    {
        // When hardware display VSYNC pacing is active inside PresentFast(), avoid redundant
        // Thread.Sleep calls that overshoot the 16.6 ms refresh window and drop animations to 30 FPS.
        if (_fb.HasHardwareVsync)
        {
            return;
        }

        Double spent = sw.Elapsed.TotalMilliseconds - frameStartMs;
        Int32 sleepMs = (Int32)(15.5 - spent);
        if (sleepMs >= 2 && sleepMs <= 16)
        {
            Thread.Sleep(sleepMs);
        }
    }

    private void NavigateToPlaneAnimated(ShellPlane dest)
    {
        if (dest == _plane)
        {
            return;
        }

        if (_plane == ShellPlane.AllApps && dest != ShellPlane.AllApps)
        {
            _allAppsSearchActive = false;
            _allAppsSearchKeyboardOpen = false;
            _allAppsSearchQuery = String.Empty;
        }

        if (!_reducedMotion)
        {
            if (_plane == ShellPlane.Today && dest == ShellPlane.AllApps)
            {
                if (LumosPresentationRegistry.Current.IsAuraAppDrawer)
                {
                    AnimateAuraDrawerTransition(opening: true);
                    return;
                }

                _dragOffsetX = -1;
                AnimatePlaneFinish(horizontal: true, ShellPlane.AllApps);
                return;
            }

            if (_plane == ShellPlane.AllApps && dest == ShellPlane.Today)
            {
                if (LumosPresentationRegistry.Current.IsAuraAppDrawer)
                {
                    AnimateAuraDrawerTransition(opening: false);
                    return;
                }

                _dragOffsetX = +1;
                AnimatePlaneFinish(horizontal: true, ShellPlane.Today);
                return;
            }

            if (_plane == ShellPlane.Today && dest == ShellPlane.Timeline)
            {
                RebuildTimeline();
                _dragOffsetX = +1;
                AnimatePlaneFinish(horizontal: true, ShellPlane.Timeline);
                return;
            }

            if (_plane == ShellPlane.Timeline && dest == ShellPlane.Today)
            {
                _dragOffsetX = -1;
                AnimatePlaneFinish(horizontal: true, ShellPlane.Today);
                return;
            }

            if (_plane == ShellPlane.OpenApps && dest == ShellPlane.Today)
            {
                _dragOffsetX = -1;
                AnimatePlaneFinish(horizontal: true, ShellPlane.Today);
                return;
            }
        }

        _plane = dest;
        _searchKeyboardOpen = false;
        _allAppsScrollPx = 0;
        _timelineScrollPx = 0;
        _searchScrollPx = 0;
        if (_plane == ShellPlane.Timeline) RebuildTimeline();
        _needsRedraw = true;
    }

    /// <summary>
    /// Smoothly slides the Aura App Drawer vertically bottom-to-top when opening
    /// and top-to-bottom when closing over the cached Home screen.
    /// </summary>
    private void AnimateAuraDrawerTransition(Boolean opening)
    {
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_isDark, _accentIdx);
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        Int32 contentY = Math.Max(barH, h - NavBarHeight);
        Int32 bodyH = Math.Max(1, contentY - barH);
        Boolean fmOn = FmRadio.ReadStatus().IsPoweredOn;

        // Capture Home screen into _animLayerBg
        _hits.Clear();
        _fb.ResetTransformAndClip();
        RenderSinglePlane(ShellPlane.Today, th);
        DrawShellStatusBar(th, onLightHero: false, fmOn);
        LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
        _fb.CaptureBackbufferLayer(ref _animLayerBg);

        // Capture App Drawer into _animLayerFg
        if (opening)
        {
            _allAppsScrollPx = 0;
        }

        _hits.Clear();
        _fb.ResetTransformAndClip();
        RenderSinglePlane(ShellPlane.AllApps, th);
        DrawShellStatusBar(th, onLightHero: false, fmOn);
        LiteUiPrimitives.DrawSoftNavBar(_fb, _hits, NavBarHeight, _lumosIconWhite, LiteAction.CloseApp, LiteAction.GotoPlane, LiteAction.ClearSearch);
        _fb.CaptureBackbufferLayer(ref _animLayerFg);
        _hits.Clear();
        _animCacheKind = AnimCacheKind.None;

        Double durationMs = 215.0;
        Stopwatch animSw = Stopwatch.StartNew();
        Int32 lastTop = opening ? contentY : barH;
        ILumosRenderBackend rb = _fb.RenderBackend;

        while (true)
        {
            Double frameStart = animSw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);
            Int32 drawerTop = opening
                ? contentY - (Int32)MathF.Round(bodyH * ease)
                : barH + (Int32)MathF.Round(bodyH * ease);
            drawerTop = Math.Clamp(drawerTop, barH, contentY);

            if (drawerTop != lastTop || t >= 1.0f)
            {
                lastTop = drawerTop;
                _fb.BeginCompositorFrame();
                if (barH > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, 0, w, barH, 0, 0, w, barH);
                }

                Int32 exposedHomeH = drawerTop - barH;
                if (exposedHomeH > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, barH, w, exposedHomeH, 0, barH, w, exposedHomeH);
                }

                Int32 visibleDrawerH = contentY - drawerTop;
                if (visibleDrawerH > 0)
                {
                    rb.DrawLayerQuad(_animLayerFg!, 0, barH, w, visibleDrawerH, 0, drawerTop, w, visibleDrawerH);
                }

                if (NavBarHeight > 0)
                {
                    rb.DrawLayerQuad(_animLayerBg!, 0, contentY, w, NavBarHeight, 0, contentY, w, NavBarHeight);
                }

                _fb.EndCompositorFrame();
                _fb.PresentFast();
                RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
            }

            if (t >= 1.0f) break;
            Double remainMs = 16.0 - (animSw.Elapsed.TotalMilliseconds - frameStart);
            if (remainMs >= 2.0) Thread.Sleep((Int32)remainMs);
        }

        _plane = opening ? ShellPlane.AllApps : ShellPlane.Today;
        _searchKeyboardOpen = false;
        _allAppsSearchActive = false;
        _allAppsSearchKeyboardOpen = false;
        _allAppsSearchQuery = String.Empty;
        if (!opening) _allAppsScrollPx = 0;
        _needsRedraw = true;
    }

    private void AnimateOpenAppDismissFinish(Boolean commitDismiss)
    {
        Int32 idx = _dismissOpenAppIdx;
        Int32 pid = _dismissOpenAppPid;
        Int32 startDy = _dismissOpenAppDy;
        Boolean validCard = idx >= 0 && idx < _runningApps.Count && _runningApps[idx].Pid == pid;

        if (!_reducedMotion && validCard && _dismissCardH > 0)
        {
            Int32 endDy = !commitDismiss
                ? 0
                : (startDy < 0
                    ? -(_dismissCardY + _dismissCardH + _fb.Sc(16))
                    : (_fb.Height - _dismissCardY + _fb.Sc(16)));
            Int32 span = Math.Abs(endDy - startDy);
            Double durationMs = Math.Clamp(145.0 + ((95.0 * span) / Math.Max(1, _fb.Height)), 145.0, 235.0);
            Stopwatch animSw = Stopwatch.StartNew();
            Int32 lastDrawn = startDy;
            while (true)
            {
                Double frameStart = animSw.Elapsed.TotalMilliseconds;
                Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
                Single ease = EaseOutQuint(t);
                Int32 cur = startDy + (Int32)MathF.Round((endDy - startDy) * ease);
                if (cur != lastDrawn || t >= 1.0f)
                {
                    lastDrawn = cur;
                    _dismissOpenAppDy = cur;
                    if (_dismissOpenAppDy == 0) _dismissOpenAppDy = startDy < 0 ? -1 : 1;
                    RenderShellFrame();
                    _fb.PresentFast();
                    RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
                }

                if (t >= 1.0f) break;
                PaceAnimationFrame(animSw, frameStart);
            }
        }

        _dismissOpenAppIdx = -1;
        _dismissOpenAppPid = 0;
        _dismissOpenAppDy = 0;
        ClearAnimLayerCache();

        if (commitDismiss && pid > 0)
        {
            KillManagedChild(pid);
        }

        _needsRedraw = true;
    }

    private void AnimatePlaneFinish(Boolean horizontal, ShellPlane? targetPlane)
    {
        Int32 auraCommittedPage = -1;
        if (horizontal && targetPlane == ShellPlane.Today && _plane == ShellPlane.Today && LumosPresentationRegistry.Current.IsAuraLauncher)
        {
            auraCommittedPage = _auraPageDragTarget >= 0 ? _auraPageDragTarget : ResolveAuraDragTargetPage(_dragOffsetX);
        }

        if (_reducedMotion)
        {
            if (auraCommittedPage >= 0)
            {
                _auraHomePage = Math.Clamp(auraCommittedPage, 0, AuraLayout.PageCount - 1);
            }
            else if (targetPlane is { } tp)
            {
                _plane = tp;
                if (_plane == ShellPlane.Timeline) RebuildTimeline();
            }

            _auraPageDragTarget = -1;
            _dragOffsetX = 0;
            _dragOffsetY = 0;
            _needsRedraw = true;
            return;
        }

        Int32 startOff = horizontal ? _dragOffsetX : _dragOffsetY;
        Int32 fullDim = horizontal ? _fb.Width : ShadeMaxReveal;
        Int32 endOff = targetPlane is null
            ? 0
            : (startOff >= 0 ? fullDim : -fullDim);

        Int32 span = Math.Abs(endOff - startOff);
        Double durationMs = Math.Clamp(165.0 + ((105.0 * span) / Math.Max(1, fullDim)), 165.0, 270.0);
        Stopwatch animSw = Stopwatch.StartNew();
        Int32 lastDrawn = startOff;
        Boolean drewFinalFrame = false;
        while (true)
        {
            Double frameStart = animSw.Elapsed.TotalMilliseconds;
            Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
            Single ease = EaseOutQuint(t);
            Int32 cur = startOff + (Int32)MathF.Round((endOff - startOff) * ease);
            if (cur != lastDrawn || t >= 1.0f)
            {
                lastDrawn = cur;
                if (horizontal) _dragOffsetX = cur;
                else _dragOffsetY = cur;
                _pendingPresentDirtyY = 0;
                _pendingPresentDirtyH = -1;
                RenderShellFrame();
                if (_pendingPresentDirtyH > 0)
                {
                    _fb.PresentBandFast(_pendingPresentDirtyY, _pendingPresentDirtyH);
                }
                else
                {
                    _fb.PresentFast();
                }

                RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
                if (t >= 1.0f) drewFinalFrame = true;
            }

            if (t >= 1.0f)
            {
                break;
            }

            PaceAnimationFrame(animSw, frameStart);
        }

        Boolean canRestoreCachedHits = drewFinalFrame &&
            ((horizontal && _animCacheKind == AnimCacheKind.PlaneH) || (!horizontal && _animCacheKind == AnimCacheKind.PlaneV)) &&
            (targetPlane is not null ? _animFgHits.Count > 0 : _animBgHits.Count > 0);
        Boolean alreadySettledZero = drewFinalFrame && targetPlane is null && lastDrawn == 0;
        Boolean scrollResetNeeded = targetPlane is not null && (_allAppsScrollPx != 0 || _timelineScrollPx != 0 || _searchScrollPx != 0);

        if (auraCommittedPage >= 0)
        {
            _auraHomePage = Math.Clamp(auraCommittedPage, 0, AuraLayout.PageCount - 1);
            _auraPageDragTarget = -1;
            _dragOffsetX = 0;
            _dragOffsetY = 0;
            ClearAnimLayerCache();
            _needsRedraw = true;
            return;
        }

        _auraPageDragTarget = -1;

        if (targetPlane is { } dest)
        {
            _plane = dest;
            _searchKeyboardOpen = false;
            _allAppsScrollPx = 0;
            _timelineScrollPx = 0;
            _searchScrollPx = 0;
            if (_plane == ShellPlane.Timeline && (!canRestoreCachedHits || scrollResetNeeded)) RebuildTimeline();
        }

        _dragOffsetX = 0;
        _dragOffsetY = 0;

        if (alreadySettledZero)
        {
            ClearAnimLayerCache();
            _needsRedraw = false;
            WritePerfSnapshot();
        }
        else if (canRestoreCachedHits && !scrollResetNeeded)
        {
            Boolean committed = targetPlane is not null;
            _hits.Clear();
            _hits.AddRange(committed ? _animFgHits : _animBgHits);
            if (_plane == ShellPlane.Today)
            {
                _renderedStartTiles.Clear();
                _renderedStartTiles.AddRange(committed ? _animFgStartTiles : _animBgStartTiles);
            }
            else if (_plane == ShellPlane.AllApps)
            {
                _allAppsRowRects.Clear();
                _allAppsRowRects.AddRange(committed ? _animFgAllAppsRows : _animBgAllAppsRows);
            }

            ClearAnimLayerCache();
            _needsRedraw = false;
            WritePerfSnapshot();
        }
        else
        {
            ClearAnimLayerCache();
            _needsRedraw = true;
        }
    }

    private void AnimateShadeFinish(Boolean open, Boolean isAppMode)
    {
        Int32 maxReveal = ShadeMaxReveal;
        Int32 startReveal = _shadeDragging ? Math.Clamp(_shadeRevealPx, 0, maxReveal) : (_shadeOpen ? maxReveal : 0);
        Int32 endReveal = open ? maxReveal : 0;
        if (!_reducedMotion && startReveal != endReveal)
        {
            _shadeDragging = true;
            Int32 span = Math.Abs(endReveal - startReveal);
            Double durationMs = Math.Clamp(155.0 + ((105.0 * span) / Math.Max(1, maxReveal)), 155.0, 260.0);
            Stopwatch animSw = Stopwatch.StartNew();
            Int32 lastDrawn = startReveal;
            while (true)
            {
                Double frameStart = animSw.Elapsed.TotalMilliseconds;
                Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
                Single ease = EaseOutQuint(t);
                Int32 cur = startReveal + (Int32)MathF.Round((endReveal - startReveal) * ease);
                if (cur != lastDrawn || t >= 1.0f)
                {
                    lastDrawn = cur;
                    _shadeRevealPx = cur;
                    if (isAppMode) RenderAppFrame();
                    else RenderShellFrame();
                    _fb.PresentFast();
                    RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
                }

                if (t >= 1.0f) break;
                PaceAnimationFrame(animSw, frameStart);
            }
        }

        if (open)
        {
            _shadeOpen = true;
            _shadeDragging = false;
            _shadeDragFromOpen = false;
            _shadeRevealPx = maxReveal;
            ClearAnimLayerCache();
        }
        else
        {
            CloseQuickActionsShade();
        }

        _needsRedraw = true;
    }

    private void AnimateLockCurtainFinish(Boolean unlock)
    {
        Boolean requirePin = IsPinRequiredActive();
        ComputePasscodeLayout(out _, out _, out _, out _, out _, out _, out _, out Int32 panelH);
        Int32 maxTravel = requirePin ? panelH : _fb.Height;

        if (!_reducedMotion)
        {
            Int32 startOff = Math.Clamp(_dragOffsetY, -maxTravel, 0);
            Int32 endOff = unlock ? -maxTravel : 0;
            Int32 span = Math.Abs(endOff - startOff);
            if (span > 0)
            {
                Double durationMs = Math.Clamp(155.0 + ((100.0 * span) / Math.Max(1, maxTravel)), 155.0, 255.0);
                Stopwatch animSw = Stopwatch.StartNew();
                Int32 lastDrawn = startOff;
                while (true)
                {
                    Double frameStart = animSw.Elapsed.TotalMilliseconds;
                    Single t = Math.Clamp((Single)(frameStart / durationMs), 0.0f, 1.0f);
                    Single ease = EaseOutQuint(t);
                    Int32 cur = startOff + (Int32)MathF.Round((endOff - startOff) * ease);
                    if (cur != lastDrawn || t >= 1.0f)
                    {
                        lastDrawn = cur;
                        _dragOffsetY = cur;
                        RenderShellFrame();
                        _fb.PresentFast();
                        RecordFrameTiming(animSw.Elapsed.TotalMilliseconds - frameStart);
                    }

                    if (t >= 1.0f)
                    {
                        break;
                    }

                    PaceAnimationFrame(animSw, frameStart);
                }
            }
        }

        _dragOffsetY = 0;
        ClearAnimLayerCache();
        if (unlock)
        {
            if (requirePin)
            {
                _lockCurtainDismissed = true;
                _pinBuffer = String.Empty;
                _pinError = String.Empty;
            }
            else
            {
                UnlockSession();
            }
        }
        else
        {
            _lockCurtainDismissed = false;
            _pinBuffer = String.Empty;
            _pinError = String.Empty;
        }

        _needsRedraw = true;
    }

    private void CaptureSystemScreenshot(Boolean isAppMode, Boolean captureFromLiveFb = false)
    {
        try
        {
            const String dir = "/data/lumos/Screenshots";
            Directory.CreateDirectory(dir);
            String stamp = LumosClockSettings.GetLocalNow().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            String path = Path.Combine(dir, $"Screenshot_{stamp}.png");
            for (Int32 n = 1; File.Exists(path) && n < 100; n++)
            {
                path = Path.Combine(dir, $"Screenshot_{stamp}_{n}.png");
            }

            Boolean saved;
            if (captureFromLiveFb)
            {
                RgbaImage? live = _fb.CaptureLiveFbThumbnail(_fb.Width, _fb.Height, srcTopOffset: 0, srcBottomTrim: 0);
                saved = live is not null && FramebufferCanvas.SavePng(path, live);
            }
            else
            {
                saved = _fb.SaveBackbufferPng(path);
            }

            if (saved && !captureFromLiveFb)
            {
                // Brief subtle white shutter flash border + non-intrusive toast confirmation
                Int32 border = Math.Max(4, _fb.Sc(6));
                UInt32 flash = FramebufferCanvas.Rgba(255, 255, 255, 235);
                _fb.ResetTransformAndClip();
                _fb.StrokeRect(0, 0, _fb.Width, _fb.Height, border, flash);
                _fb.PresentFast();
                Thread.Sleep(55);
                if (!isAppMode)
                {
                    ShowToast("photos", "Photos", LumuiLocale.T("Screenshot saved"));
                }

                _needsRedraw = true;
            }
        }
        catch
        {
        }
    }

    private void HandleKeyEvent(NativeLinuxInterop.InputEvent32 ev, Boolean isAppMode)
    {
        if (ev.Code == NativeLinuxInterop.KEY_POWER)
        {
            if (ev.Value == 1)
            {
                _powerDownMs = Environment.TickCount64;
                _powerLongHandled = false;
                if (!_isSleeping && (_volDownHeld || (_volDownPressMs > 0 && (Environment.TickCount64 - _volDownPressMs) <= 220)))
                {
                    _screenshotComboConsumed = true;
                    _powerLongHandled = true;
                    if (_volBeforeDownPct >= 0) SetVolume(_volBeforeDownPct);
                    CaptureSystemScreenshot(isAppMode, captureFromLiveFb: false);
                }
            }
            else if (ev.Value == 0)
            {
                if (!_powerLongHandled && !_screenshotComboConsumed && _powerDownMs > 0)
                {
                    if (_isSleeping) WakeFromSleep();
                    else if (_goodbyePreviewOpen) { _goodbyePreviewOpen = false; _needsRedraw = true; }
                    else if (_powerMenuOpen) AnimatePowerCurtainFinish(-1);
                    else if (isAppMode) BackgroundSelfToShell("sleep");
                    else EnterSleep();
                }

                _powerDownMs = 0;
                _screenshotComboConsumed = false;
            }

            return;
        }

        if (_isSleeping) return;

        if (ev.Code == NativeLinuxInterop.KEY_VOLUMEUP && ev.Value == 1)
        {
            AdjustVolume(+10);
            return;
        }

        if (ev.Code == NativeLinuxInterop.KEY_VOLUMEDOWN)
        {
            if (ev.Value == 1)
            {
                _volDownHeld = true;
                _volDownPressMs = Environment.TickCount64;
                if (_powerDownMs > 0)
                {
                    _screenshotComboConsumed = true;
                    _powerLongHandled = true;
                    CaptureSystemScreenshot(isAppMode, captureFromLiveFb: false);
                }
                else
                {
                    _volBeforeDownPct = _volumePct;
                    AdjustVolume(-10);
                }
            }
            else if (ev.Value == 0)
            {
                _volDownHeld = false;
                _volDownPressMs = 0;
                _volBeforeDownPct = -1;
            }

            return;
        }

        if (ev.Code == NativeLinuxInterop.KEY_CAMERA_FOCUS && ev.Value == 1)
        {
            if (isAppMode)
            {
                _appHost?.OnHardwareCameraFocus();
                _needsRedraw = true;
            }

            return;
        }

        if (ev.Code == NativeLinuxInterop.KEY_CAMERA && ev.Value == 1)
        {
            if (isAppMode)
            {
                _appHost?.OnHardwareCameraShutter();
                _needsRedraw = true;
            }
            else if (!_isLocked)
            {
                LaunchOrResumeApp("camera");
            }

            return;
        }

        if (ev.Code == NativeLinuxInterop.KEY_BACK)
        {
            if (ev.Value == 1) { _backDownMs = Environment.TickCount64; _backLongHandled = false; }
            else if (ev.Value == 0)
            {
                if (!_backLongHandled && _backDownMs > 0)
                {
                    if (_goodbyePreviewOpen)
                    {
                        _goodbyePreviewOpen = false;
                        _needsRedraw = true;
                    }
                    else if (_powerMenuOpen)
                    {
                        AnimatePowerCurtainFinish(-1);
                    }
                    else if (IsShadeVisible)
                    {
                        if (_searchKeyboardOpen) { _searchKeyboardOpen = false; _needsRedraw = true; }
                        else AnimateShadeFinish(open: false, isAppMode);
                    }
                    else if (isAppMode)
                    {
                        if (_appHost is null || !_appHost.OnHardwareBack()) _shouldExit = true;
                        _needsRedraw = true;
                    }
                    else if (_isLocked)
                    {
                        if (IsPinRequiredActive() && _lockCurtainDismissed)
                        {
                            ComputePasscodeLayout(out _, out _, out _, out _, out _, out _, out _, out Int32 panelH);
                            _dragOffsetY = -panelH;
                            AnimateLockCurtainFinish(unlock: false);
                        }
                    }
                    else if (_shellConfirm is not null)
                    {
                        _shellConfirm = null;
                        _needsRedraw = true;
                    }
                    else if (_shellContextMenu is not null)
                    {
                        _shellContextMenu = null;
                        _shellContextKind = null;
                        _shellContextTargetId = null;
                        _needsRedraw = true;
                    }
                    else if (_tileSettingsAppId is not null)
                    {
                        if (_tileSiteUrlEditing) _tileSiteUrlEditing = false;
                        else _tileSettingsAppId = null;
                        _needsRedraw = true;
                    }
                    else if (_editingStartAppId is not null)
                    {
                        _editingStartAppId = null;
                        ClearTileDragSession(disposeSprites: true);
                        _needsRedraw = true;
                    }
                    else if (_letterJumpOpen)
                    {
                        _letterJumpOpen = false;
                        _needsRedraw = true;
                    }
                    else if (_plane == ShellPlane.AllApps && _allAppsSearchKeyboardOpen)
                    {
                        _allAppsSearchKeyboardOpen = false;
                        _needsRedraw = true;
                    }
                    else if (_plane == ShellPlane.AllApps && _allAppsSearchActive)
                    {
                        _allAppsSearchActive = false;
                        _allAppsSearchQuery = String.Empty;
                        _allAppsScrollPx = 0;
                        _needsRedraw = true;
                    }
                    else if (_screenTorchOn)
                    {
                        _screenTorchOn = false;
                        ApplyBacklightHardware(_brightnessPct);
                        _needsRedraw = true;
                    }
                    else if (_splitHost is { IsActive: true })
                    {
                        _splitHost.OnHardwareBack();
                        _needsRedraw = true;
                    }
                    else if (_plane == ShellPlane.Today && _startScrollPx > 0)
                    {
                        AnimateStartScrollTo(0);
                    }
                    else if (_plane != ShellPlane.Today)
                    {
                        _searchKeyboardOpen = false;
                        NavigateToPlaneAnimated(ShellPlane.Today);
                    }
                }

                _backDownMs = 0;
            }
        }
        else if (ev.Code == NativeLinuxInterop.KEY_HOMEPAGE || ev.Code == NativeLinuxInterop.KEY_HOME)
        {
            if (ev.Value == 1) { _homeDownMs = Environment.TickCount64; _homeLongHandled = false; }
            else if (ev.Value == 0)
            {
                if (!_homeLongHandled && _homeDownMs > 0)
                {
                    if (_goodbyePreviewOpen)
                    {
                        _goodbyePreviewOpen = false;
                        _needsRedraw = true;
                        _homeDownMs = 0;
                        return;
                    }
                    else if (_powerMenuOpen)
                    {
                        AnimatePowerCurtainFinish(-1);
                        _homeDownMs = 0;
                        return;
                    }
                    else if (IsShadeVisible)
                    {
                        AnimateShadeFinish(open: false, isAppMode);
                    }

                    if (!isAppMode && _isLocked)
                    {
                        _homeDownMs = 0;
                        return;
                    }

                    if (isAppMode)
                    {
                        BackgroundSelfToShell("home");
                    }
                    else
                    {
                        if (_splitHost is { IsActive: true }) ExitSplitScreen();
                        _tileSettingsAppId = null;
                        _editingStartAppId = null;
                        ClearTileDragSession(disposeSprites: true);
                        _letterJumpOpen = false;
                        _shellContextMenu = null;
                        _shellConfirm = null;
                        _allAppsSearchKeyboardOpen = false;
                        if (_plane != ShellPlane.Today)
                        {
                            _startScrollPx = 0;
                            NavigateToPlaneAnimated(ShellPlane.Today);
                        }
                        else if (_startScrollPx > 0)
                        {
                            AnimateStartScrollTo(0);
                        }
                        else
                        {
                            _needsRedraw = true;
                        }
                    }
                }

                _homeDownMs = 0;
            }
        }
        else if (ev.Code == NativeLinuxInterop.KEY_SEARCH)
        {
            if (ev.Value == 1) { _searchDownMs = Environment.TickCount64; _searchLongHandled = false; }
            else if (ev.Value == 0)
            {
                if (!_searchLongHandled && _searchDownMs > 0)
                {
                    if (_goodbyePreviewOpen)
                    {
                        _goodbyePreviewOpen = false;
                        _needsRedraw = true;
                    }
                    else if (_powerMenuOpen)
                    {
                        AnimatePowerCurtainFinish(-1);
                    }
                    else if (!isAppMode && _isLocked)
                    {
                        // Ignore Search hardware key while locked
                    }
                    else if (IsShadeVisible) AnimateShadeFinish(open: false, isAppMode);
                    else if (isAppMode) BackgroundSelfToShell("apps");
                    else if (_plane != ShellPlane.AllApps) NavigateToPlaneAnimated(ShellPlane.AllApps);
                    else
                    {
                        _allAppsSearchActive = true;
                        _allAppsSearchKeyboardOpen = true;
                        _needsRedraw = true;
                    }
                }

                _searchDownMs = 0;
            }
        }
    }

    private void CheckLongPressTimers(Int64 nowMs, Boolean isAppMode)
    {
        // 1. Ergonomic WP Keyboard long-press (alternates + repeating Backspace!) in BOTH Shell & App Mode!
        if (_touchActive && _gesture == GestureMode.KeyboardPress && KbInteraction.HasPressedKey)
        {
            if (KbInteraction.KeyAction == LiteAction.KeyBackspace)
            {
                if (!_kbLongPressFired && (nowMs - _downMs) >= 360)
                {
                    _kbLongPressFired = true;
                    _kbRepeatNextMs = nowMs + 75;
                    DispatchAction(new HitBox(0, 0, 0, 0, LiteAction.KeyBackspace), isAppMode);
                }
                else if (_kbLongPressFired && nowMs >= _kbRepeatNextMs)
                {
                    _kbRepeatNextMs = nowMs + 75;
                    DispatchAction(new HitBox(0, 0, 0, 0, LiteAction.KeyBackspace), isAppMode);
                }
            }
            else if (KbInteraction.KeyAction == LiteAction.KeyChar && !_kbLongPressFired && (nowMs - _downMs) >= 360)
            {
                Char[] alts = LiteUiPrimitives.GetAlternateChars(KbInteraction.KeyChar);
                if (alts.Length > 0)
                {
                    KbInteraction.IsAltPopupOpen = true;
                    KbInteraction.AltChars = alts;
                    KbInteraction.AltSelectedIdx = 0;
                    _kbLongPressFired = true;
                    _needsRedraw = true;
                }
            }
        }

        // 2. Touch Long-Press (450 ms) — On-screen Soft Navigation Bar matches Capacitive Keys 1:1
        if (_touchActive && _gesture == GestureMode.PotentialTap && !_touchLongPressHandled && !_isSleeping && (nowMs - _downMs) >= 450)
        {
            Int32 navH = NavBarHeight;
            Boolean inSoftNavBar = navH > 0 && _downY >= _fb.Height - navH;
            if (inSoftNavBar && !_isLocked)
            {
                Int32 thirdW = _fb.Width / 3;
                _touchLongPressHandled = true;
                _gesture = GestureMode.None;
                if (_downX < thirdW)
                {
                    // Left soft key long-press -> Open apps
                    if (isAppMode) BackgroundSelfToShell("tasks");
                    else
                    {
                        if (_splitHost is { IsActive: true }) ExitSplitScreen();
                        _openAppsScrollPx = 0;
                        NavigateToPlaneAnimated(ShellPlane.OpenApps);
                    }
                }
                else if (_downX <= thirdW * 2)
                {
                    // Center soft key long-press -> Desktop 2-App Side-by-Side Multitask (when Desktop is active) or Phone Split screen
                    if (!isAppMode && _desktopSession is { IsActive: true })
                    {
                        _desktopSession.ToggleMultitaskSplitView();
                    }
                    else if (isAppMode) BackgroundSelfToShell($"split:{_standaloneAppId}");
                    else if (_splitHost is { IsActive: true }) ExitSplitScreen();
                    else EnterSplitScreen();
                }
                else
                {
                    // Right soft key (Search) long-press -> Action Center / top status menu
                    if (IsShadeVisible) AnimateShadeFinish(open: false, isAppMode);
                    else OpenQuickActionsShade(focusSearch: false, animate: true, isAppMode: isAppMode);
                }

                _needsRedraw = true;
                return;
            }

            Boolean handled = _shadeOpen
                ? TryHandleShadeLongPress(_downX, _downY, isAppMode)
                : (isAppMode
                    ? (_appHost is not null && _appHost.TryHandleLongPress(_downX, _downY))
                    : TryHandleShellLongPress(_downX, _downY));
            if (handled)
            {
                _touchLongPressHandled = true;
                _gesture = GestureMode.None;
                _needsRedraw = true;
            }
        }

        // Edge-hold page flip while dragging an Aura Home icon and holding steady near screen edge
        if (_auraDraggingIcon && _auraDragMoved && _auraDragEdgeDir != 0 && _auraDragEdgeHoldMs > 0 && (nowMs - _auraDragEdgeHoldMs) >= 420)
        {
            Int32 nextPage = Math.Clamp(_auraHomePage + _auraDragEdgeDir, 0, AuraHomeLayoutStore.MaxPages - 1);
            if (nextPage != _auraHomePage)
            {
                _auraHomePage = nextPage;
                _auraDragEdgeHoldMs = nowMs + 240;
                _needsRedraw = true;
            }
            else
            {
                _auraDragEdgeHoldMs = nowMs;
            }
        }

        if (_powerDownMs > 0 && !_powerLongHandled && (nowMs - _powerDownMs) >= 1500)
        {
            _powerLongHandled = true;
            if (isAppMode)
            {
                BackgroundSelfToShell("powermenu");
            }
            else
            {
                if (_isSleeping) WakeFromSleep();
                OpenPowerCurtainAnimated();
            }

            return;
        }

        if (isAppMode) return;

        if (_backDownMs > 0 && !_backLongHandled && (nowMs - _backDownMs) >= 420)
        {
            _backLongHandled = true;
            if (!_isLocked)
            {
                if (_splitHost is { IsActive: true }) ExitSplitScreen();
                _openAppsScrollPx = 0;
                NavigateToPlaneAnimated(ShellPlane.OpenApps);
            }
        }

        if (_homeDownMs > 0 && !_homeLongHandled && (nowMs - _homeDownMs) >= 450)
        {
            _homeLongHandled = true;
            if (!_isLocked)
            {
                if (_desktopSession is { IsActive: true })
                {
                    _desktopSession.ToggleMultitaskSplitView();
                }
                else if (_splitHost is { IsActive: true }) ExitSplitScreen();
                else EnterSplitScreen();
                _needsRedraw = true;
            }
        }

        if (_searchDownMs > 0 && !_searchLongHandled && (nowMs - _searchDownMs) >= 480)
        {
            _searchLongHandled = true;
            if (!_isLocked)
            {
                if (IsShadeVisible) AnimateShadeFinish(open: false, isAppMode: false);
                else OpenQuickActionsShade(focusSearch: false, animate: true, isAppMode: false);
            }
        }
    }

    // =========================================================================
    // REMOTE COMMANDS (Shell vs App isolation!)
    // =========================================================================
    private void ProcessRemoteCommands()
    {
        if (!File.Exists(CmdFile)) return;
        Boolean isAppMode = _standaloneAppId is not null;
        String raw;
        try
        {
            raw = File.ReadAllText(CmdFile, Encoding.UTF8).Trim();
        }
        catch
        {
            return;
        }

        if (String.IsNullOrEmpty(raw))
        {
            try { File.Delete(CmdFile); } catch { }
            return;
        }

        String low = raw.ToLowerInvariant();
        if (isAppMode && IsShellControlCommand(low))
        {
            // NEVER swallow shell navigation commands from App Mode — leave CmdFile for parent Shell!
            return;
        }

        try { File.Delete(CmdFile); } catch { }
        String[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        String cmd = parts[0].ToLowerInvariant();

        switch (cmd)
        {
            case "home":
                if (!isAppMode) { StartLayout.Load(); CloseQuickActionsShade(); ExitSplitScreen(); _isLocked = false; _powerMenuOpen = false; _powerCurtainDy = 0; _goodbyePreviewOpen = false; _tileSettingsAppId = null; _editingStartAppId = null; ClearTileDragSession(disposeSprites: true); _plane = ShellPlane.Today; _startScrollPx = 0; }
                break;
            case "tilesettings":
                if (!isAppMode)
                {
                    CloseQuickActionsShade();
                    ExitSplitScreen();
                    _isLocked = false;
                    _plane = ShellPlane.Today;
                    String tid = parts.Length >= 2 ? parts[1].Trim().ToLowerInvariant() : "calendar";
                    _editingStartAppId = tid;
                    OpenTileSettingsFor(tid);
                }

                break;
            case "webtile":
                if (!isAppMode && parts.Length >= 3)
                {
                    String wtId = parts[1].Trim().ToLowerInvariant();
                    String wtUrl = LumosUrlHelper.NormalizeUserInputToUrl(parts[2].Trim());
                    Int32 wtSec = parts.Length >= 4 && Int32.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedS) ? Math.Max(0, parsedS) : 300;
                    LumosTilePrefsStore.SetWebMonitor(wtId, wtUrl, wtSec);
                    Boolean isLowRam = _totalRamMb > 0 && _totalRamMb <= 800;
                    _webTileRefresher.RequestImmediateRefresh(wtId, wtUrl, isLowRam);
                }

                break;
            case "allapps":
                if (!isAppMode)
                {
                    CloseQuickActionsShade();
                    ExitSplitScreen();
                    _isLocked = false;
                    _editingStartAppId = null;
                    _draggingStartTile = false;
                    _allAppsSearchActive = false;
                    _allAppsSearchKeyboardOpen = false;
                    _allAppsSearchQuery = String.Empty;
                    _allAppsScrollPx = 0;
                    _plane = ShellPlane.AllApps;
                }

                break;
            case "allappssearch":
                if (!isAppMode)
                {
                    CloseQuickActionsShade();
                    ExitSplitScreen();
                    _isLocked = false;
                    _editingStartAppId = null;
                    _draggingStartTile = false;
                    _plane = ShellPlane.AllApps;
                    _allAppsSearchActive = true;
                    _allAppsSearchKeyboardOpen = true;
                    _allAppsSearchQuery = parts.Length >= 2 ? String.Join(' ', parts[1..]) : String.Empty;
                    _allAppsScrollPx = 0;
                }

                break;
            case "edittile":
                if (!isAppMode)
                {
                    CloseQuickActionsShade();
                    ExitSplitScreen();
                    _isLocked = false;
                    _plane = ShellPlane.Today;
                    _tileSettingsAppId = null;
                    _editingStartAppId = parts.Length >= 2 ? parts[1].Trim().ToLowerInvariant() : "calendar";
                }

                break;
            case "startpage":
                if (!isAppMode && parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 spIdx))
                {
                    CloseQuickActionsShade();
                    ExitSplitScreen();
                    _isLocked = false;
                    _plane = ShellPlane.Today;
                    Int32 viewH = Math.Max(1, _fb.Height - NavBarHeight - LumuiChrome.StatusBarHeight(_fb));
                    _startScrollPx = Math.Clamp(Math.Max(0, spIdx) * viewH, 0, ComputeStartMaxScroll());
                }

                break;
            case "split":
                if (!isAppMode)
                {
                    CloseQuickActionsShade();
                    _isLocked = false;
                    _powerMenuOpen = false;
                    if (parts.Length >= 2 && parts[1].Equals("exit", StringComparison.OrdinalIgnoreCase))
                    {
                        ExitSplitScreen();
                    }
                    else if (parts.Length >= 2 && parts[1].Equals("swap", StringComparison.OrdinalIgnoreCase))
                    {
                        _splitHost?.SwapPanes();
                    }
                    else if (parts.Length >= 2 && parts[1].Equals("toggle", StringComparison.OrdinalIgnoreCase))
                    {
                        _splitHost?.ToggleLayoutMode();
                    }
                    else if (parts.Length >= 2 && parts[1].Equals("horizontal", StringComparison.OrdinalIgnoreCase))
                    {
                        _splitHost?.SetLayoutMode(SplitLayoutMode.Horizontal);
                    }
                    else if (parts.Length >= 2 && parts[1].Equals("vertical", StringComparison.OrdinalIgnoreCase))
                    {
                        _splitHost?.SetLayoutMode(SplitLayoutMode.Vertical);
                    }
                    else
                    {
                        String? topArg = parts.Length >= 2 ? parts[1] : null;
                        String? botArg = parts.Length >= 3 ? parts[2] : null;
                        EnterSplitScreen(topArg, botArg);
                    }
                }

                break;
            case "apps":
                if (!isAppMode) { _isLocked = false; _letterJumpOpen = false; _plane = ShellPlane.AllApps; }
                break;
            case "jump":
                if (!isAppMode) { _isLocked = false; _plane = ShellPlane.AllApps; _letterJumpOpen = true; }
                break;
            case "qa":
                if (!isAppMode) { _isLocked = false; LaunchOrResumeApp("settings:quickactions"); }
                break;
            case "lock":
                if (!isAppMode) { LockDeviceImmediately(dismissCurtainToPin: false); }
                break;
            case "pinpad":
                if (!isAppMode) { LockDeviceImmediately(dismissCurtainToPin: true); }
                break;
            case "lockdrag":
                if (!isAppMode && parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 ldy))
                {
                    _powerMenuOpen = false;
                    _isLocked = true;
                    _lockCurtainDismissed = false;
                    _dragOffsetY = Math.Clamp(ldy, -_fb.Height, 0);
                }

                break;
            case "unlock":
                if (!isAppMode && (!IsPinRequiredActive() || LumosUsbSecurityGate.IsUsbUnlockedMarkerPresent()))
                {
                    UnlockSession();
                }

                break;
            case "flashlight":
                if (LumosFlashlightController.HasHardwareFlashLed) LumosFlashlightController.ToggleTorch(levelPct: 75);
                else { _screenTorchOn = !_screenTorchOn; ApplyBacklightHardware(_screenTorchOn ? 100 : _brightnessPct); }
                break;
            case "powermenu":
                if (!isAppMode) { OpenPowerCurtainAnimated(); }
                break;
            case "goodbye":
                if (!isAppMode) { ShowGoodbyeAndPowerOff(executePoweroff: false); }
                break;
            case "page":
                if (isAppMode && parts.Length >= 2)
                {
                    if (parts[1].Equals("perm_app", StringComparison.OrdinalIgnoreCase))
                    {
                        Int32 pIdx = parts.Length >= 3 && Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsed) ? parsed : 1;
                        _appHost?.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.SettingsSelectPermApp, pIdx));
                    }
                    else
                    {
                        _appHost?.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.SettingsNavigate, 0, parts[1]));
                    }
                }

                break;
            case "scroll":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 sdy))
                {
                    if (_shadeOpen) _searchScrollPx = Math.Clamp(_searchScrollPx - sdy, 0, ComputeSearchMaxScroll());
                    else if (isAppMode) _appHost?.OnVerticalScroll(sdy);
                    else if (_plane == ShellPlane.Today) _startScrollPx = Math.Clamp(_startScrollPx - sdy, 0, ComputeStartMaxScroll());
                    else if (_plane == ShellPlane.AllApps) _allAppsScrollPx = Math.Clamp(_allAppsScrollPx - sdy, 0, ComputeAllAppsMaxScroll());
                    else if (_plane == ShellPlane.Timeline) _timelineScrollPx = Math.Clamp(_timelineScrollPx - sdy, 0, ComputeTimelineMaxScroll());
                }

                break;
            case "camkey":
                if (isAppMode) _appHost?.OnHardwareCameraShutter();
                break;
            case "rotate":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 rIdx))
                {
                    ApplyOrientation((DisplayOrientation)Math.Clamp(rIdx, 0, 2), persist: true);
                }

                break;
            case "autorotate":
                if (parts.Length >= 2)
                {
                    SetAutoRotateEnabled(parts[1] is "1" or "on" or "true");
                }

                break;
            case "tasks":
                if (!isAppMode) { _isLocked = false; _plane = ShellPlane.OpenApps; _openAppsScrollPx = 0; }
                break;
            case "timeline":
                if (!isAppMode) { _isLocked = false; _plane = ShellPlane.Timeline; RebuildTimeline(); }
                break;
            case "search":
            case "shade":
                _isLocked = false;
                OpenQuickActionsShade(focusSearch: false);
                break;
            case "closeshade":
                CloseQuickActionsShade();
                break;
            case "launch":
                if (!isAppMode && parts.Length >= 2) LaunchOrResumeApp(parts[1]);
                break;
            case "kill":
                if (!isAppMode && parts.Length >= 2)
                {
                    if (Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pid)) KillManagedChild(pid);
                    else
                    {
                        ManagedChildApp? match = _runningApps.Find(r => r.AppId.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
                        if (match is not null) KillManagedChild(match.Pid);
                    }
                }

                break;
            case "killall":
                if (!isAppMode) { while (_runningApps.Count > 0) KillManagedChild(_runningApps[0].Pid); }
                break;
            case "tab":
                if (isAppMode && parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tab))
                {
                    _appHost?.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.SettingsTab, tab));
                }

                break;
            case "kblayer":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 kl))
                {
                    _keyboardLayer = Math.Clamp(kl, 0, 4);
                }

                break;
            case "dark": _isDark = true; SaveSetting("theme", "dark"); break;
            case "light": _isDark = false; SaveSetting("theme", "light"); break;
            case "wp7gutter":
                if (parts.Length >= 2)
                {
                    SetWp7StartGutter(parts[1] is "1" or "on" or "true");
                }

                break;
            case "accent":
                if (LiteUiPrimitives.Accents.Length > 0 && parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 acc))
                {
                    _accentIdx = Math.Clamp(acc, 0, LiteUiPrimitives.Accents.Length - 1);
                    SaveSetting("accent", _accentIdx.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case "nav":
                if (parts.Length >= 2)
                {
                    _navBarMode = parts[1].ToLowerInvariant() switch
                    {
                        "always" or "on" => VirtualNavBarMode.AlwaysOn,
                        "hidden" or "off" => VirtualNavBarMode.AlwaysOff,
                        _ => VirtualNavBarMode.Auto
                    };
                    SaveSetting("nav_mode", _navBarMode switch { VirtualNavBarMode.AlwaysOn => "always", VirtualNavBarMode.AlwaysOff => "hidden", _ => "auto" });
                }

                break;
            case "capglow":
                if (parts.Length >= 2)
                {
                    SetCapacitiveGlowEnabled(parts[1] is "1" or "on" or "true");
                }

                break;
            case "saver":
                if (parts.Length >= 2)
                {
                    SetBatterySaverEnabled(parts[1] is "1" or "on" or "true", isAuto: false);
                }

                break;
            case "saverthreshold":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 stPct))
                {
                    SetBatterySaverThresholdPercent(stPct);
                }

                break;
            case "bl":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pct)) SetBrightness(pct);
                break;
            case "vol":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 vp)) SetVolume(vp);
                break;
            case "toast":
                if (parts.Length >= 3)
                {
                    String tApp = parts[1];
                    String tName = tApp.Equals("lumos", StringComparison.OrdinalIgnoreCase) ? "LUMOS" : ResolveAppDisplayName(tApp);
                    String tMsg = String.Join(' ', parts[2..]);
                    ShowToast(tApp, tName, tMsg);
                }
                else
                {
                    ShowToast("music", "Music", "Horizon ready to play");
                }

                break;
            case "back":
                DispatchAction(new HitBox(0, 0, 0, 0, LiteAction.CloseApp), isAppMode);
                break;
            case "resetstart":
                if (!isAppMode)
                {
                    StartLayout.ResetDefaults(save: true);
                    _editingStartAppId = null;
                    _draggingStartTile = false;
                }

                break;
            case "longpress":
                if (parts.Length >= 3 &&
                    Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 lpx) &&
                    Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 lpy))
                {
                    if (isAppMode) _appHost?.TryHandleLongPress(lpx, lpy);
                    else TryHandleShellLongPress(lpx, lpy);
                }

                break;
            case "drag":
                if (parts.Length >= 5 &&
                    Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 dx1) &&
                    Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 dy1) &&
                    Int32.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 dx2) &&
                    Int32.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 dy2))
                {
                    OnPointerDown(dx1, dy1, isAppMode);
                    OnPointerMove((dx1 + dx2) / 2, (dy1 + dy2) / 2, isAppMode);
                    OnPointerMove(dx2, dy2, isAppMode);
                    OnPointerUp(dx2, dy2, isAppMode);
                }

                break;
            case "kbhold":
                if (parts.Length >= 3 &&
                    Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 kx) &&
                    Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 ky))
                {
                    OnPointerDown(kx, ky, isAppMode);
                    if (_gesture == GestureMode.KeyboardPress && KbInteraction.KeyAction == LiteAction.KeyChar)
                    {
                        Char[] alts = LiteUiPrimitives.GetAlternateChars(KbInteraction.KeyChar);
                        if (alts.Length > 0)
                        {
                            KbInteraction.IsAltPopupOpen = true;
                            KbInteraction.AltChars = alts;
                            KbInteraction.AltSelectedIdx = Math.Min(1, alts.Length - 1);
                            _kbLongPressFired = true;
                        }
                    }
                }

                break;
            case "tap":
                if (parts.Length >= 3 &&
                    Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tx) &&
                    Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 ty))
                {
                    OnPointerDown(tx, ty, isAppMode);
                    OnPointerUp(tx, ty, isAppMode);
                }

                break;
            case "wake": WakeFromSleep(); break;
            case "sleep": EnterSleep(); break;
        }

        _needsRedraw = true;
    }

    // =========================================================================
    // HARDWARE CONTROLS, TELEMETRY, SETTINGS & TIMELINE DATA
    // =========================================================================
    private void UpdateBrightnessFromX(Int32 x)
    {
        if (_bSliderW <= 0) return;
        Single ratio = Math.Clamp((x - _bSliderX) / (Single)_bSliderW, 0.0f, 1.0f);
        _brightnessPreset = BrightnessPresetMode.Manual;
        SaveSetting("brightness_mode", "manual");
        SetBrightness(5 + (Int32)MathF.Round(ratio * 95.0f));
        _needsRedraw = true;
    }

    public void CycleBrightnessPreset()
    {
        BrightnessPresetMode next = _brightnessPreset switch
        {
            BrightnessPresetMode.Low => BrightnessPresetMode.Medium,
            BrightnessPresetMode.Medium => BrightnessPresetMode.High,
            BrightnessPresetMode.High => BrightnessPresetMode.VeryHigh,
            BrightnessPresetMode.VeryHigh => BrightnessPresetMode.Automatic,
            BrightnessPresetMode.Automatic => BrightnessPresetMode.Low,
            _ => _brightnessPct switch
            {
                < 35 => BrightnessPresetMode.Medium,
                < 65 => BrightnessPresetMode.High,
                < 90 => BrightnessPresetMode.VeryHigh,
                _ => BrightnessPresetMode.Automatic
            }
        };
        SetBrightnessPreset(next);
    }

    public void SetBrightnessPreset(BrightnessPresetMode mode)
    {
        _brightnessPreset = mode;
        String key = mode switch
        {
            BrightnessPresetMode.Low => "low",
            BrightnessPresetMode.Medium => "medium",
            BrightnessPresetMode.High => "high",
            BrightnessPresetMode.VeryHigh => "very_high",
            BrightnessPresetMode.Automatic => "auto",
            _ => "manual"
        };
        SaveSetting("brightness_mode", key);

        if (mode == BrightnessPresetMode.Automatic)
        {
            _lastAutoBrightnessPollMs = 0;
            LumosHardwareSensors.RequestAsyncAmbientLuxRefresh();
            if (LumosHardwareSensors.TryGetCachedAmbientLux(out Int32 lux))
            {
                SetBrightness(ComputeAutoBrightnessFromLux(lux));
            }
            else
            {
                SetBrightness(Math.Clamp(_brightnessPct, 25, 85));
            }
        }
        else if (mode != BrightnessPresetMode.Manual)
        {
            Int32 targetPct = mode switch
            {
                BrightnessPresetMode.Low => 20,
                BrightnessPresetMode.Medium => 50,
                BrightnessPresetMode.High => 80,
                BrightnessPresetMode.VeryHigh => 100,
                _ => _brightnessPct
            };
            SetBrightness(targetPct);
        }

        _needsRedraw = true;
    }

    private void PollAutoBrightness(Int64 nowMs)
    {
        if (_brightnessPreset != BrightnessPresetMode.Automatic || _isSleeping || _screenTorchOn)
        {
            return;
        }

        if (nowMs - _lastAutoBrightnessPollMs < 1500)
        {
            return;
        }

        _lastAutoBrightnessPollMs = nowMs;
        LumosHardwareSensors.RequestAsyncAmbientLuxRefresh();
        if (LumosHardwareSensors.TryGetCachedAmbientLux(out Int32 lux))
        {
            Int32 target = ComputeAutoBrightnessFromLux(lux);
            if (_batterySaver)
            {
                target = Math.Min(target, 35);
            }

            if (Math.Abs(target - _brightnessPct) >= 6)
            {
                _brightnessPct = target;
                SaveSetting("brightness", _brightnessPct.ToString(CultureInfo.InvariantCulture));
                ApplyBacklightHardware(_brightnessPct);
                _needsRedraw = true;
            }
        }
    }

    private static Int32 ComputeAutoBrightnessFromLux(Int32 lux)
    {
        Int32 clamped = Math.Max(0, lux);
        if (clamped <= 5) return 18;
        if (clamped <= 40) return 24 + ((clamped - 5) * 20) / 35;
        if (clamped <= 250) return 44 + ((clamped - 40) * 26) / 210;
        if (clamped <= 1200) return 70 + ((clamped - 250) * 22) / 950;
        if (clamped <= 3000) return 92 + ((clamped - 1200) * 8) / 1800;
        return 100;
    }

    private void UpdateVolumeFromX(Int32 x)
    {
        if (_vSliderW <= 0) return;
        Single ratio = Math.Clamp((x - _vSliderX) / (Single)_vSliderW, 0.0f, 1.0f);
        SetVolume((Int32)MathF.Round(ratio * 100.0f));
        _needsRedraw = true;
    }

    private void SetBrightness(Int32 pct)
    {
        _brightnessPct = Math.Clamp(pct, 5, 100);
        SaveSetting("brightness", _brightnessPct.ToString(CultureInfo.InvariantCulture));
        ApplyBacklightHardware(_brightnessPct);
    }

    private void AdjustVolume(Int32 delta)
    {
        SetVolume(_volumePct + delta);
        _volumeHudExpireMs = Environment.TickCount64 + 1800;
        _needsRedraw = true;
    }

    private void SetVolume(Int32 pct)
    {
        _volumePct = Math.Clamp(pct, 0, 100);
        String activeKey = LumosAlsaAudioEngine.GetActiveOutputKey();
        _lastSyncedAudioKey = activeKey;
        LumosAudioVolumeStore.Shared.SetVolume(activeKey, _volumePct);
        SaveSetting("volume", _volumePct.ToString(CultureInfo.InvariantCulture));
        LumosAlsaAudioEngine.SetHardwareVolume(_volumePct);
    }

    private static void ApplyBacklightHardware(Int32 pct)
    {
        try
        {
            String[] dirs = ["/sys/class/leds/wpo:lcd_backlight", "/sys/class/backlight/wled"];
            for (Int32 i = 0; i < dirs.Length; i++)
            {
                String bPath = Path.Combine(dirs[i], "brightness");
                String mPath = Path.Combine(dirs[i], "max_brightness");
                if (!File.Exists(bPath)) continue;
                Int32 max = 4095;
                if (File.Exists(mPath) && Int32.TryParse(File.ReadAllText(mPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsed) && parsed > 0) max = parsed;
                // Keep PM8941 WLED3 MOD_EN alive at minimum PWM=1 during sleep (pitch black with zero OVP latch on wake!)
                Int32 val = pct <= 0 ? 1 : Math.Max(1, (max * pct) / 100);
                File.WriteAllText(bPath, val.ToString(CultureInfo.InvariantCulture));
            }
        }
        catch { }
    }

    private static void ApplyCapacitiveGlow(Boolean on)
    {
        try
        {
            if (!Directory.Exists("/sys/class/leds")) return;
            String[] leds = Directory.GetDirectories("/sys/class/leds");
            for (Int32 i = 0; i < leds.Length; i++)
            {
                String name = Path.GetFileName(leds[i]);
                if (name.Contains("kbd", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("button", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("key", StringComparison.OrdinalIgnoreCase))
                {
                    String bPath = Path.Combine(leds[i], "brightness");
                    String mPath = Path.Combine(leds[i], "max_brightness");
                    if (!File.Exists(bPath)) continue;
                    Int32 max = 255;
                    if (File.Exists(mPath) && Int32.TryParse(File.ReadAllText(mPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsed) && parsed > 0) max = parsed;
                    File.WriteAllText(bPath, on ? max.ToString(CultureInfo.InvariantCulture) : "0");
                }
            }
        }
        catch { }
    }

    private void InitializeBootLockSecurity()
    {
        LumosPasscodeStore.EnsureMigrated();
        Boolean hasPin = _pinEnabled && LumosPasscodeStore.HasPin();
        if (hasPin)
        {
            if (LumosUsbSecurityGate.IsUsbUnlockedMarkerPresent())
            {
                LumosUsbSecurityGate.TryConsumeUsbUnlockEvent();
                _isLocked = false;
                _pinRequiredForUnlock = false;
                _lockCurtainDismissed = false;
            }
            else
            {
                // Cold boot with PIN enabled always requires unlock and gates USB until authenticated
                _isLocked = true;
                _pinRequiredForUnlock = true;
                _lockCurtainDismissed = false;
                _pinGraceDeadlineMs = 0;
                LumosUsbSecurityGate.SetUsbAccessAllowed(false);
            }
        }
        else
        {
            _isLocked = false;
            _pinRequiredForUnlock = false;
            _pinGraceDeadlineMs = 0;
            LumosUsbSecurityGate.SetUsbAccessAllowed(true);
        }

        PublishLockSecurityState();
    }

    private void PollLockSecurity(Int64 nowMs)
    {
        if (nowMs - _lastLockSecurityPollMs < 180)
        {
            return;
        }

        _lastLockSecurityPollMs = nowMs;

        // 1. Silent USB unlock event from host authentication (leaves screen OFF if sleeping!)
        if (LumosUsbSecurityGate.TryConsumeUsbUnlockEvent())
        {
            _isLocked = false;
            _pinRequiredForUnlock = false;
            _lockCurtainDismissed = false;
            _dragOffsetY = 0;
            _pinGraceDeadlineMs = 0;
            _pinBuffer = String.Empty;
            _pinError = String.Empty;
            _lastPinCooldownDisplayedSec = -1;
            LumosPinAttemptTracker.Reset();
            LumosUsbSecurityGate.SetUsbAccessAllowed(true);
            PublishLockSecurityState();
            if (!_isSleeping)
            {
                _needsRedraw = true;
            }

            return;
        }

        // 2. Grace period expiration after Power-button sleep (engages PIN + USB lockout automatically)
        if (_isLocked && _pinEnabled && !_pinRequiredForUnlock && _pinGraceDeadlineMs > 0 && nowMs >= _pinGraceDeadlineMs)
        {
            _pinGraceDeadlineMs = 0;
            if (LumosPasscodeStore.HasPin())
            {
                _pinRequiredForUnlock = true;
                LumosUsbSecurityGate.SetUsbAccessAllowed(false);
                PublishLockSecurityState();
                if (!_isSleeping)
                {
                    _needsRedraw = true;
                }
            }
        }

        // 3. Shared PIN cooldown countdown on keypad screen (synchronized across touch & USB!)
        if (_isLocked && _lockCurtainDismissed)
        {
            (_, Int64 remSec) = LumosPinAttemptTracker.GetStatus();
            if (remSec > 0)
            {
                if (remSec != _lastPinCooldownDisplayedSec)
                {
                    _lastPinCooldownDisplayedSec = remSec;
                    if (!_isSleeping) _needsRedraw = true;
                }
            }
            else if (_lastPinCooldownDisplayedSec > 0)
            {
                _lastPinCooldownDisplayedSec = -1;
                _pinError = String.Empty;
                if (!_isSleeping) _needsRedraw = true;
            }
        }
    }

    private void LockDeviceImmediately(Boolean dismissCurtainToPin)
    {
        LoadPersistedSettings();
        LumosPasscodeStore.EnsureMigrated();
        _powerMenuOpen = false;
        _isLocked = true;
        _dragOffsetY = 0;
        _pinBuffer = String.Empty;
        _pinError = String.Empty;
        _pinGraceDeadlineMs = 0;
        _pinRequiredForUnlock = _pinEnabled && LumosPasscodeStore.HasPin();
        _lockCurtainDismissed = dismissCurtainToPin && _pinRequiredForUnlock;
        if (_pinRequiredForUnlock)
        {
            LumosUsbSecurityGate.SetUsbAccessAllowed(false);
        }

        PublishLockSecurityState();
        _desktopSession?.MarkDirty();
        _needsRedraw = true;
    }

    private void UnlockSession()
    {
        _isLocked = false;
        _pinRequiredForUnlock = false;
        _lockCurtainDismissed = false;
        _dragOffsetY = 0;
        _powerMenuOpen = false;
        _pinGraceDeadlineMs = 0;
        _pinBuffer = String.Empty;
        _pinError = String.Empty;
        _lastPinCooldownDisplayedSec = -1;
        LumosPinAttemptTracker.Reset();
        LumosUsbSecurityGate.SetUsbAccessAllowed(true);
        PublishLockSecurityState();
        _desktopSession?.MarkDirty();
        _needsRedraw = true;
    }

    private void PublishLockSecurityState()
    {
        Int64 remSec = 0;
        if (_pinGraceDeadlineMs > 0)
        {
            Int64 remMs = _pinGraceDeadlineMs - Environment.TickCount64;
            if (remMs > 0) remSec = (remMs + 999) / 1000;
        }

        Boolean usbUnlocked = !_pinEnabled || !_pinRequiredForUnlock || LumosUsbSecurityGate.IsUsbUnlockedMarkerPresent();
        LumosUsbSecurityGate.PublishLockState(
            pinEnabled: _pinEnabled,
            isLocked: _isLocked,
            pinRequired: _pinRequiredForUnlock,
            usbUnlocked: usbUnlocked,
            screenOn: !_isSleeping,
            graceRemainingSec: remSec);
    }

    private void EnterSleep()
    {
        LoadPersistedSettings();
        LumosPasscodeStore.EnsureMigrated();
        _isSleeping = true;
        _isLocked = true;
        LumosHardwareSensors.PauseBackgroundAccel();
        _lockCurtainDismissed = false;
        _dragOffsetY = 0;
        _powerMenuOpen = false;
        _pinBuffer = String.Empty;
        _pinError = String.Empty;

        if (_pinEnabled && LumosPasscodeStore.HasPin())
        {
            if (_pinGraceSeconds <= 0)
            {
                _pinRequiredForUnlock = true;
                _pinGraceDeadlineMs = 0;
                LumosUsbSecurityGate.SetUsbAccessAllowed(false);
            }
            else
            {
                _pinRequiredForUnlock = false;
                _pinGraceDeadlineMs = Environment.TickCount64 + (_pinGraceSeconds * 1000L);
            }
        }
        else
        {
            _pinRequiredForUnlock = false;
            _pinGraceDeadlineMs = 0;
        }

        ClearAnimLayerCache();
        _fb.ResetTransformAndClip();
        _fb.FillRect(0, 0, _fb.Width, _fb.Height, FramebufferCanvas.Hex(0x000000));
        _fb.Present();
        ApplyBacklightHardware(0);
        ApplyCapacitiveGlow(false);
        PublishLockSecurityState();
    }

    private void WakeFromSleep()
    {
        _isSleeping = false;
        _lastLockSecurityPollMs = 0;
        PollLockSecurity(Environment.TickCount64);
        ApplyBacklightHardware(_brightnessPct);
        ApplyCapacitiveGlow(_capGlowEnabled);
        PublishLockSecurityState();
        _needsRedraw = true;
    }

    private void HandlePinDigit(String key)
    {
        (_, Int64 cooldownRemSec) = LumosPinAttemptTracker.GetStatus();
        if (cooldownRemSec > 0)
        {
            return;
        }

        if (key == "C")
        {
            _pinBuffer = String.Empty;
            _pinError = String.Empty;
        }
        else if (key == "B")
        {
            if (_pinBuffer.Length > 0) _pinBuffer = _pinBuffer[..^1];
            _pinError = String.Empty;
        }
        else if (key == "OK")
        {
            if (_pinBuffer.Length < LumosPasscodeStore.MinPinLength) return;
            if (LumosPasscodeStore.VerifyPin(_pinBuffer))
            {
                UnlockSession();
            }
            else
            {
                _pinBuffer = String.Empty;
                (_, Int64 backoffSec) = LumosPinAttemptTracker.RecordWrongAttempt();
                if (backoffSec > 0)
                {
                    _lastPinCooldownDisplayedSec = backoffSec;
                    _pinError = $"Try again in {LumosLockPolicy.FormatWaitDuration(backoffSec)}";
                }
                else
                {
                    _pinError = "Incorrect pin";
                }

                _needsRedraw = true;
            }
        }
        else if (key.Length == 1 && key[0] >= '0' && key[0] <= '9' && _pinBuffer.Length < LumosPasscodeStore.MaxPinLength)
        {
            _pinError = String.Empty;
            _pinBuffer += key;
        }
    }

    private void RebuildTimeline()
    {
        _timeline.Clear();
        String nowStr = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());

        if (_nowPlayingActive)
        {
            _timeline.Add(new("now-playing", "NOW", "music", "Music", nowStr, _nowPlayingTitle, "Playing audio", IsUnread: true, IsDismissible: false));
        }

        if (_batteryCharging)
        {
            String chgDetail = _batteryCurrentMa > 0
                ? $"Charging at {_batteryCurrentMa} mA  •  {_batteryMv / 1000.0:F2} V"
                : (_batteryPct >= 100 ? "Battery full" : "Connected to power");
            _timeline.Add(new("power-chg", "POWER", "settings:battery", "Battery", nowStr, _batteryPct >= 100 ? "Fully charged" : $"Charging · {_batteryPct}%", chgDetail, IsUnread: false, IsDismissible: false));
        }
        else if (_batteryPct <= 20)
        {
            _timeline.Add(new("power-low", "POWER", "settings:battery", "Battery", nowStr, $"Low battery · {_batteryPct}%", "Connect a charger or turn on Battery saver", IsUnread: true, IsDismissible: false));
        }

        List<StoredTimelineEvent> stored = LumosTimelineStore.LoadEvents();
        for (Int32 i = 0; i < stored.Count; i++)
        {
            StoredTimelineEvent ev = stored[i];
            _timeline.Add(new(ev.Id, ev.Section, ev.AppId, ev.AppName, ev.TimeLabel, ev.Title, ev.Body, ev.IsUnread, IsDismissible: true));
        }

        if (!LumosTimelineStore.IsWelcomeDismissed() && stored.Count == 0)
        {
            _timeline.Add(new("welcome", "WELCOME", "lumos", "LUMOS", nowStr, "Welcome to LUMOS", "Connect Wi-Fi or personalize your Start screen", IsUnread: true, IsDismissible: true));
        }
    }

    private void ReadNowPlayingState()
    {
        try
        {
            const String np = "/run/lumos-nowplaying.cfg";
            if (!File.Exists(np)) return;
            String[] lines = File.ReadAllLines(np);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("playing=", StringComparison.Ordinal)) _nowPlayingActive = lines[i][8..].Trim() == "1";
                else if (lines[i].StartsWith("title=", StringComparison.Ordinal) && lines[i].Length > 6) _nowPlayingTitle = lines[i][6..].Trim();
            }

            if (_nowPlayingActive && !_runningApps.Exists(r => r.AppId.Equals("music", StringComparison.OrdinalIgnoreCase) && IsProcessAlive(r.Pid)))
            {
                _nowPlayingActive = false;
            }
        }
        catch { }
    }

    private void DetectHardwareCapabilities()
    {
        _hasPhysicalNavKeys = false;
        try
        {
            if (Directory.Exists("/sys/class/leds"))
            {
                String[] leds = Directory.GetDirectories("/sys/class/leds");
                for (Int32 i = 0; i < leds.Length; i++)
                {
                    String name = Path.GetFileName(leds[i]);
                    if (name.Contains("kbd", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("button", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("key", StringComparison.OrdinalIgnoreCase))
                    {
                        _hasPhysicalNavKeys = true;
                        break;
                    }
                }
            }
        }
        catch { }
    }

    private void LoadNavIconOnly()
    {
        Int32 iconPx = _fb.Sc(26);
        _lumosIconWhite = FramebufferCanvas.LoadPngScaled("/opt/lumos/images/lumos_icon.png", iconPx, iconPx, uniformFill: false);
        _lumosIconLight = FramebufferCanvas.LoadPngScaled("/opt/lumos/images/lumos_icon_light.png", iconPx, iconPx, uniformFill: false);
    }

    private void LoadVisualAssets()
    {
        String? savedWallInit = ReadSetting("home_wallpaper");
        _homeWallpaperPath = (!String.IsNullOrEmpty(savedWallInit) && File.Exists(savedWallInit)) ? savedWallInit : String.Empty;
        try { Directory.CreateDirectory("/data/lumos/Wallpapers"); } catch { }

        String? savedHero = ReadSetting("hero_image");
        if (!String.IsNullOrEmpty(savedHero) && File.Exists(savedHero)) _heroImgPath = savedHero;
        RebuildBakedHeroImages();

        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        StartTileRect photosRect = StartLayout.ComputeTileRect(_fb, barH, NavBarHeight, 2, 4, StartTileSize.Medium);
        Int32 pW = Math.Max(_fb.Sc(140), photosRect.W);
        Int32 pH = Math.Max(_fb.Sc(140), photosRect.H);
        _photosTileImg = FramebufferCanvas.LoadPngScaled("/opt/lumos/images/magazine_photos_tile.png", pW, pH, uniformFill: true);
        if (_photosTileImg is not null)
        {
            FramebufferCanvas.BakeVerticalGradient(_photosTileImg, 0, _fb.Sc(56), FramebufferCanvas.Rgba(12, 12, 16, 125), FramebufferCanvas.Rgba(12, 12, 16, 0));
            FramebufferCanvas.BakeVerticalGradient(_photosTileImg, Math.Max(0, pH - _fb.Sc(64)), _fb.Sc(64), FramebufferCanvas.Rgba(12, 12, 16, 0), FramebufferCanvas.Rgba(12, 12, 16, 210));
        }

        StartTileRect heroRect = StartLayout.ComputeTileRect(_fb, barH, NavBarHeight, 0, 0, StartTileSize.Hero);
        Int32 hW = Math.Max(_fb.Sc(240), heroRect.W);
        Int32 hH = Math.Max(_fb.Sc(240), heroRect.H);
        _photosHeroImg = FramebufferCanvas.LoadPngScaled("/opt/lumos/images/magazine_photos_tile.png", hW, hH, uniformFill: true);
        if (_photosHeroImg is not null)
        {
            FramebufferCanvas.BakeVerticalGradient(_photosHeroImg, 0, _fb.Sc(130), FramebufferCanvas.Rgba(10, 12, 18, 170), FramebufferCanvas.Rgba(10, 12, 18, 0));
            FramebufferCanvas.BakeVerticalGradient(_photosHeroImg, Math.Max(0, hH - _fb.Sc(185)), _fb.Sc(185), FramebufferCanvas.Rgba(10, 12, 18, 0), FramebufferCanvas.Rgba(10, 12, 18, 240));
        }

        LoadNavIconOnly();
    }

    private void RebuildBakedHeroImages()
    {
        Int32 barH = LumuiChrome.StatusBarHeight(_fb);
        StartTileRect heroRect = StartLayout.ComputeTileRect(_fb, barH, NavBarHeight, 0, 0, StartTileSize.Hero);
        Int32 heroW = Math.Max(_fb.Sc(240), heroRect.W);
        Int32 heroH = Math.Max(_fb.Sc(240), heroRect.H);
        RgbaImage? raw = FramebufferCanvas.LoadPngScaled(_heroImgPath, heroW, heroH, uniformFill: true);
        if (raw is null)
        {
            _heroLightImg = null;
            _heroDarkImg = null;
            return;
        }

        // Pre-bake deep bottom twilight scrim once onto shared base
        FramebufferCanvas.BakeVerticalGradient(raw, Math.Max(0, heroH - _fb.Sc(185)), _fb.Sc(185), FramebufferCanvas.Rgba(10, 12, 16, 0), FramebufferCanvas.Rgba(10, 12, 16, 245));

        _heroDarkImg = FramebufferCanvas.CloneImage(raw);
        FramebufferCanvas.BakeVerticalGradient(_heroDarkImg, 0, _fb.Sc(118), FramebufferCanvas.Rgba(12, 14, 19, 195), FramebufferCanvas.Rgba(12, 14, 19, 0));

        _heroLightImg = raw;
        FramebufferCanvas.BakeVerticalGradient(_heroLightImg, 0, _fb.Sc(118), FramebufferCanvas.Rgba(14, 17, 24, 150), FramebufferCanvas.Rgba(14, 17, 24, 0));
    }

    private void LoadHeroImageIfChanged()
    {
        String savedWall = (ReadSetting("home_wallpaper") ?? String.Empty).Trim();
        String desiredWall = (!String.IsNullOrEmpty(savedWall) && File.Exists(savedWall)) ? savedWall : String.Empty;
        if (!String.Equals(desiredWall, _homeWallpaperPath, StringComparison.Ordinal))
        {
            _homeWallpaperPath = desiredWall;
            _auraWallpaperImg = null;
            _auraWallpaperImgPath = String.Empty;
            _mosaicWallpaperImg = null;
            _mosaicWallpaperImgPath = String.Empty;
            _desktopWallpaperImg = null;
            _desktopWallpaperImgPath = String.Empty;
        }

        String? savedHero = ReadSetting("hero_image");
        String desired = (!String.IsNullOrEmpty(savedHero) && File.Exists(savedHero))
            ? savedHero
            : LumosCalendarFeed.Current.ImagePath;
        if (!String.IsNullOrEmpty(desired) && File.Exists(desired) && !String.Equals(desired, _heroImgPath, StringComparison.Ordinal))
        {
            _heroImgPath = desired;
            RebuildBakedHeroImages();
        }
    }

    private void LoadPersistedSettings()
    {
        // Reload active LUMUI presentation pack & slot overrides persisted by Settings
        LumosPresentationRegistry.ReloadConfig();
        LiteUiPrimitives.RefreshAccentCatalog();
        AuraLayout.Load();

        // Load declarative OEM / Device Partner / Carrier customization manifest first (if present on device)
        _oemCustomization = LumosOemCustomization.LoadActive();
        if (_oemCustomization.OemAccent is { } oemAcc)
        {
            WpoThemeCatalog.RegisterOemAccent(oemAcc.Id, oemAcc.DisplayName, oemAcc.Hex);
            LiteUiPrimitives.RefreshAccentCatalog();
        }

        String? savedTheme = ReadSetting("theme");
        if (savedTheme is not null)
        {
            _isDark = String.Equals(savedTheme, "dark", StringComparison.OrdinalIgnoreCase);
        }
        else if (!String.IsNullOrWhiteSpace(_oemCustomization.DefaultAppearance))
        {
            _isDark = String.Equals(_oemCustomization.DefaultAppearance, "dark", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            _isDark = false;
        }

        _batterySaver = ReadSetting("saver") == "1";
        _autoSaverTriggered = ReadSetting("saver_auto_suppressed") == "1";
        String? saverThresh = ReadSetting("saver_threshold");
        if (Int32.TryParse(saverThresh, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedThresh))
        {
            _batterySaverThresholdPct = parsedThresh <= 0 ? 0 : Math.Clamp(parsedThresh, 5, 80);
        }
        else
        {
            _batterySaverThresholdPct = 20;
        }

        LumosPasscodeStore.EnsureMigrated();
        _pinEnabled = ReadSetting("pin_enabled") == "1";
        if (Int32.TryParse(ReadSetting("pin_grace_sec"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedGrace))
        {
            _pinGraceSeconds = LumosLockPolicy.NormalizeGraceSeconds(parsedGrace);
        }
        else
        {
            _pinGraceSeconds = 0;
        }

        _reducedMotion = ReadSetting("reduced_motion") == "1";
        String? wp7Gutter = ReadSetting("wp7_gutter");
        if (wp7Gutter is not null)
        {
            _wp7StartGutter = wp7Gutter != "0";
        }
        else
        {
            _wp7StartGutter = _oemCustomization.DefaultStartRightMargin ?? true;
        }

        StartLayout.ReserveRightGutter = _wp7StartGutter;

        String? cap = ReadSetting("cap_glow");
        _capGlowEnabled = cap is null || cap != "0";
        _capGlowRestoreAfterBatterySaver = ReadSetting("cap_glow_bs_restore") == "1";

        String? wifi = ReadSetting("wifi");
        _wifiOn = wifi is null || wifi != "0";

        String? nav = ReadSetting("nav_mode");
        _navBarMode = nav switch
        {
            "always" => VirtualNavBarMode.AlwaysOn,
            "hidden" => VirtualNavBarMode.AlwaysOff,
            _ => VirtualNavBarMode.Auto
        };

        String? savedAccent = ReadSetting("accent");
        if (LiteUiPrimitives.Accents.Length > 0 && Int32.TryParse(savedAccent, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 a))
        {
            _accentIdx = Math.Clamp(a, 0, LiteUiPrimitives.Accents.Length - 1);
        }
        else if (LiteUiPrimitives.Accents.Length > 0 && !String.IsNullOrWhiteSpace(_oemCustomization.DefaultAccentId))
        {
            Int32 oemIdx = LiteUiPrimitives.FindAccentIndex(_oemCustomization.DefaultAccentId);
            if (oemIdx >= 0) _accentIdx = oemIdx;
        }

        if (Int32.TryParse(ReadSetting("text_size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 ts))
        {
            _textSizeIdx = Math.Clamp(ts, 0, 2);
            _fb.TextScale = _textSizeIdx switch { 1 => 1.14f, 2 => 1.28f, _ => 1.0f };
        }

        String? lang = ReadSetting("lang");
        if (String.IsNullOrEmpty(lang) && !String.IsNullOrWhiteSpace(_oemCustomization.DefaultLocale))
        {
            lang = _oemCustomization.DefaultLocale;
        }

        if (!String.IsNullOrEmpty(lang))
        {
            Int32 idx = Array.FindIndex(LiteUiPrimitives.LangCodes, l => l.Equals(lang, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _langIdx = idx;
        }

        LumuiLocale.SetLanguage(LiteUiPrimitives.LangCodes[Math.Clamp(_langIdx, 0, LiteUiPrimitives.LangCodes.Length - 1)]);

        // First-boot OEM hero wallpaper & Start tile layout seeding (never overwrites user choices)
        if (ReadSetting("hero_image") is null &&
            !String.IsNullOrWhiteSpace(_oemCustomization.HeroWallpaperPath) &&
            File.Exists(_oemCustomization.HeroWallpaperPath))
        {
            _heroImgPath = _oemCustomization.HeroWallpaperPath;
        }

        if (!File.Exists(LumosStartLayoutStore.StorePath) &&
            _oemCustomization.StartTiles is { Count: > 0 })
        {
            StartLayout.ApplyOemStartTiles(_oemCustomization.StartTiles);
        }

        if (Int32.TryParse(ReadSetting("brightness"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 b))
        {
            _brightnessPct = Math.Clamp(b, 5, 100);
        }

        String? bMode = ReadSetting("brightness_mode");
        _brightnessPreset = (bMode ?? String.Empty).ToLowerInvariant() switch
        {
            "low" => BrightnessPresetMode.Low,
            "medium" => BrightnessPresetMode.Medium,
            "high" => BrightnessPresetMode.High,
            "very_high" => BrightnessPresetMode.VeryHigh,
            "auto" => BrightnessPresetMode.Automatic,
            "manual" => BrightnessPresetMode.Manual,
            _ => _brightnessPct switch
            {
                <= 28 => BrightnessPresetMode.Low,
                <= 60 => BrightnessPresetMode.Medium,
                <= 88 => BrightnessPresetMode.High,
                _ => BrightnessPresetMode.VeryHigh
            }
        };

        if (Int32.TryParse(ReadSetting("volume"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 v))
        {
            LumosAudioVolumeStore.Shared.ImportLegacyVolumeIfEmpty(Math.Clamp(v, 0, 100));
        }

        _wiredHeadsetConnected = LumosAlsaAudioEngine.IsHeadphonesHardwareConnected();
        _lastJackConnected = _wiredHeadsetConnected;
        String activeOut = LumosAlsaAudioEngine.GetActiveOutputKey();
        _lastSyncedAudioKey = activeOut;
        _volumePct = LumosAudioVolumeStore.Shared.GetVolume(activeOut);
        LumosAlsaAudioEngine.EnsurePlaybackRoutingForOutput(activeOut, _volumePct);
        LumosAlsaAudioEngine.SetHardwareVolume(_volumePct);

        String? autoRot = ReadSetting("auto_rotate");
        _autoRotateEnabled = autoRot is null || autoRot != "0";

        if (Int32.TryParse(ReadSetting("orientation"), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 oriIdx))
        {
            DisplayOrientation savedOri = (DisplayOrientation)Math.Clamp(oriIdx, 0, 2);
            _preferredOrientation = savedOri;
            if (_fb.Orientation != savedOri)
            {
                _fb.SetOrientation(savedOri);
                if (_standaloneAppId is null && _heroLightImg is not null)
                {
                    LoadVisualAssets();
                }
            }
        }

        QuickActions.Load();
        LumosClockSettings.ForceReload();
    }

    private void DiscoverInstalledApps()
    {
        _apps.Clear();
        HashSet<String> hidden = LumosUninstalledAppsStore.LoadHiddenSet();
        String[] roots = ["/opt/lumos/apps", "/data/lumos/apps"];

        for (Int32 r = 0; r < roots.Length; r++)
        {
            if (!Directory.Exists(roots[r])) continue;
            try
            {
                String[] dirs = Directory.GetDirectories(roots[r]);
                for (Int32 i = 0; i < dirs.Length; i++)
                {
                    String cfg = Path.Combine(dirs[i], "app.cfg");
                    if (!File.Exists(cfg)) continue;
                    String id = Path.GetFileName(dirs[i]).ToLowerInvariant();

                    String name = id;
                    String exec = String.Empty;
                    String perms = String.Empty;
                    Boolean isExternal = false;
                    String[] lines = File.ReadAllLines(cfg);
                    for (Int32 j = 0; j < lines.Length; j++)
                    {
                        Int32 eq = lines[j].IndexOf('=');
                        if (eq <= 0) continue;
                        String k = lines[j][..eq].Trim().ToLowerInvariant();
                        String v = lines[j][(eq + 1)..].Trim();
                        if (k == "id" && v.Length > 0) id = v.ToLowerInvariant();
                        else if (k == "name" && v.Length > 0) name = v;
                        else if (k == "exec" && v.Length > 0) exec = v;
                        else if (k == "permissions") perms = v;
                        else if (k == "external") isExternal = v is "1" or "true";
                    }

                    if (!String.IsNullOrEmpty(exec) && !hidden.Contains(id))
                    {
                        if (!isExternal) isExternal = !exec.Contains("lumos-", StringComparison.Ordinal);
                        Permissions.ParseManifestPermissions(id, perms);
                        _apps.Add(new InstalledAppDescriptor(id, name, exec, perms, isExternal));
                    }
                }
            }
            catch { }
        }

        // Supplement with any compiled-in LUMOS.Sdk app modules not yet listed on disk
        IReadOnlyList<LumosAppManifest> manifests = LumosAppRegistry.AllManifests;
        for (Int32 i = 0; i < manifests.Count; i++)
        {
            LumosAppManifest m = manifests[i];
            if (hidden.Contains(m.Id)) continue;
            if (_apps.Exists(a => a.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))) continue;
            String permCsv = String.Join(',', m.RequiredPermissions.Select(LumosPermissionManager.GetCode));
            Permissions.ParseManifestPermissions(m.Id, permCsv);
            _apps.Add(new InstalledAppDescriptor(m.Id, m.DisplayName, $"lumos-{m.Id}", permCsv, IsExternal: false));
        }

        _apps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
    }

    private void OpenInputDevices()
    {
        if (!Directory.Exists("/dev/input")) return;
        Byte* evBits = stackalloc Byte[8];
        for (Int32 i = 0; i < 12; i++)
        {
            String path = $"/dev/input/event{i}";
            if (!File.Exists(path)) continue;
            Int32 fd = NativeLinuxInterop.Open(path, NativeLinuxInterop.O_RDONLY | NativeLinuxInterop.O_NONBLOCK);
            if (fd < 0) continue;

            for (Int32 b = 0; b < 8; b++) evBits[b] = 0;
            if (NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.EviocGbit(0, 8), evBits) < 0)
            {
                NativeLinuxInterop.Close(fd);
                continue;
            }

            Boolean hasAbs = (evBits[0] & (1 << NativeLinuxInterop.EV_ABS)) != 0;
            Boolean hasKey = (evBits[0] & (1 << NativeLinuxInterop.EV_KEY)) != 0;
            if (!hasAbs && !hasKey)
            {
                NativeLinuxInterop.Close(fd);
                continue;
            }

            Boolean isTouch = false;
            Int32 minX = 0, maxX = _fb.PhysicalWidth, minY = 0, maxY = _fb.PhysicalHeight;
            if (hasAbs)
            {
                NativeLinuxInterop.InputAbsInfo ax = default;
                NativeLinuxInterop.InputAbsInfo ay = default;
                if (NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.EviocGabs(NativeLinuxInterop.ABS_MT_POSITION_X), &ax) >= 0 &&
                    NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.EviocGabs(NativeLinuxInterop.ABS_MT_POSITION_Y), &ay) >= 0 &&
                    ax.Maximum > 0 && ay.Maximum > 0)
                {
                    isTouch = true; minX = ax.Minimum; maxX = ax.Maximum; minY = ay.Minimum; maxY = ay.Maximum;
                }
                else if (NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.EviocGabs(NativeLinuxInterop.ABS_X), &ax) >= 0 &&
                         NativeLinuxInterop.Ioctl(fd, NativeLinuxInterop.EviocGabs(NativeLinuxInterop.ABS_Y), &ay) >= 0 &&
                         ax.Maximum > 0 && ay.Maximum > 0)
                {
                    isTouch = true; minX = ax.Minimum; maxX = ax.Maximum; minY = ay.Minimum; maxY = ay.Maximum;
                }
            }

            _evFds.Add(fd);
            _evIsTouch.Add(isTouch);
            _touchBounds.Add((minX, maxX, minY, maxY));
        }
    }

    private void RefreshTelemetry(Boolean force)
    {
        _lastTelemetryMs = Environment.TickCount64;
        _selfRssMb = ReadProcessRssMb(Environment.ProcessId);
        ReadMemoryAndStorage();
        ReadBatteryTelemetry();
        EvaluateAutoBatterySaver();
        if (force || _standaloneAppId is null) WritePerfSnapshot();
    }

    private void ReadBatteryTelemetry()
    {
        _batteryCharging = false;
        _usbOnline = false;
        _batteryCurrentMa = 0;
        Boolean isFull = false;
        try
        {
            if (Directory.Exists("/sys/bus/iio/devices"))
            {
                String[] devs = Directory.GetDirectories("/sys/bus/iio/devices", "iio:device*");
                for (Int32 i = 0; i < devs.Length; i++)
                {
                    // PM8941 IADC real battery current (raw * scale = mA; scale=0.001 => uA to mA)
                    String cRawPath = Path.Combine(devs[i], "in_current0_raw");
                    if (File.Exists(cRawPath) &&
                        Double.TryParse(File.ReadAllText(cRawPath).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Double cRaw))
                    {
                        Double cScale = 0.001;
                        String cScalePath = Path.Combine(devs[i], "in_current0_scale");
                        if (File.Exists(cScalePath) &&
                            Double.TryParse(File.ReadAllText(cScalePath).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Double parsedScale) &&
                            parsedScale > 0)
                        {
                            cScale = parsedScale;
                        }

                        _batteryCurrentMa = (Int32)Math.Round(cRaw * cScale);
                    }

                    String v6 = Path.Combine(devs[i], "in_voltage6_raw");
                    String v9 = Path.Combine(devs[i], "in_voltage9_raw");
                    String v10 = Path.Combine(devs[i], "in_voltage10_raw");
                    String v14 = Path.Combine(devs[i], "in_voltage14_raw");
                    if (!File.Exists(v6) || !File.Exists(v10)) continue;
                    if (!Int32.TryParse(File.ReadAllText(v6).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 r6)) continue;
                    if (!Int32.TryParse(File.ReadAllText(v10).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 r10)) continue;

                    Double mv = 0.0;
                    if (File.Exists(v9) &&
                        Int32.TryParse(File.ReadAllText(v9).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 r9) &&
                        r10 > r9 + 500)
                    {
                        // Exact Linux qcom-spmi-vadc.c absolute calibration (625mV..1250mV) with 1:3 VBAT_SNS prescaler
                        Double adcMv = (((r6 - r9) * 625.0) / (r10 - r9)) + 625.0;
                        mv = adcMv * 3.0;
                    }
                    else if (File.Exists(v14) &&
                        Int32.TryParse(File.ReadAllText(v14).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 r14) &&
                        r10 > r14 + 1000)
                    {
                        mv = ((r6 - r14) / (Double)(r10 - r14)) * 1250.0 * 3.0;
                    }

                    if (mv is >= 2800.0 and <= 4500.0)
                    {
                        _batteryMv = (Int32)Math.Round(mv);
                    }
                }
            }

            if (Directory.Exists("/sys/class/power_supply"))
            {
                String[] ps = Directory.GetDirectories("/sys/class/power_supply");
                for (Int32 i = 0; i < ps.Length; i++)
                {
                    String name = Path.GetFileName(ps[i]);
                    if (name.Contains("usb", StringComparison.OrdinalIgnoreCase))
                    {
                        String onPath = Path.Combine(ps[i], "online");
                        if (File.Exists(onPath) && File.ReadAllText(onPath).Trim() == "1")
                        {
                            _usbOnline = true;
                        }
                    }

                    String st = Path.Combine(ps[i], "status");
                    if (File.Exists(st))
                    {
                        String s = File.ReadAllText(st).Trim();
                        if (s.Equals("Charging", StringComparison.OrdinalIgnoreCase))
                        {
                            _batteryCharging = true;
                        }
                        else if (s.Equals("Full", StringComparison.OrdinalIgnoreCase))
                        {
                            _batteryCharging = true;
                            isFull = true;
                        }
                    }

                    String cap = Path.Combine(ps[i], "capacity");
                    if (_batteryMv == 0 && File.Exists(cap) && Int32.TryParse(File.ReadAllText(cap).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pct))
                    {
                        _batteryPct = Math.Clamp(pct, 0, 100);
                    }
                }
            }

            if (_batteryMv > 0)
            {
                // Compensate ~85 mOhm BV-4BW internal resistance so charging boost doesn't inflate SoC
                Double irDropMv = _batteryCharging ? Math.Clamp(Math.Abs(_batteryCurrentMa) * 0.085, 0.0, 140.0) : 0.0;
                Int32 ocvMv = (Int32)Math.Round(_batteryMv - irDropMv);
                _batteryPct = EstimateLiHvPercent(ocvMv);
            }

            if (isFull)
            {
                _batteryPct = 100;
            }
        }
        catch { }
    }

    private static Int32 EstimateLiHvPercent(Int32 mv)
    {
        // Piecewise Li-HV 3.0V-4.35V single-cell OCV curve (Nokia BV-4BW / Lumia series)
        ReadOnlySpan<(Int32 Mv, Int32 Pct)> table =
        [
            (3250, 1),
            (3420, 5),
            (3520, 12),
            (3620, 20),
            (3690, 30),
            (3740, 40),
            (3790, 50),
            (3860, 60),
            (3950, 70),
            (4060, 80),
            (4180, 90),
            (4300, 100)
        ];

        if (mv <= table[0].Mv) return table[0].Pct;
        if (mv >= table[^1].Mv) return table[^1].Pct;
        for (Int32 i = 1; i < table.Length; i++)
        {
            if (mv <= table[i].Mv)
            {
                Int32 loMv = table[i - 1].Mv;
                Int32 hiMv = table[i].Mv;
                Int32 loPct = table[i - 1].Pct;
                Int32 hiPct = table[i].Pct;
                return loPct + (((mv - loMv) * (hiPct - loPct)) / Math.Max(1, hiMv - loMv));
            }
        }

        return 100;
    }

    private void ReadMemoryAndStorage()
    {
        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                String[] lines = File.ReadAllLines("/proc/meminfo");
                Int32 totKb = 0, availKb = 0;
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        String[] p = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 2) Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out totKb);
                    }
                    else if (lines[i].StartsWith("MemAvailable:", StringComparison.Ordinal))
                    {
                        String[] p = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 2) Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out availKb);
                    }
                }

                if (totKb > 0)
                {
                    _totalRamMb = totKb / 1024;
                    _availRamMb = availKb / 1024;
                    _usedRamMb = Math.Max(0, _totalRamMb - _availRamMb);
                }
            }

            DriveInfo di = new(Directory.Exists("/data") ? "/data" : "/");
            _freeStorageBytes = Math.Max(0L, di.AvailableFreeSpace);
            _totalStorageBytes = Math.Max(_freeStorageBytes, di.TotalSize);
            _freeStorageMb = (Int32)(_freeStorageBytes / (1024L * 1024L));
        }
        catch { }
    }

    private static Int32 ReadProcessRssMb(Int32 pid)
    {
        try
        {
            String path = $"/proc/{pid}/status";
            if (!File.Exists(path)) return 0;
            String[] lines = File.ReadAllLines(path);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("VmRSS:", StringComparison.Ordinal))
                {
                    String[] p = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 2 && Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 kb))
                    {
                        return Math.Max(1, (kb + 512) / 1024);
                    }
                }
            }
        }
        catch { }

        return 0;
    }

    private void RecordFrameTiming(Double frameMs)
    {
        _lastFrameMs = frameMs;
        Double instantFps = frameMs > 0.1 ? Math.Min(60.0, 1000.0 / frameMs) : 60.0;
        _avgFps = (_avgFps * 0.7) + (instantFps * 0.3);
        Int64 nowMs = Environment.TickCount64;
        if (nowMs - _lastPerfWriteMs >= 150L)
        {
            _lastPerfWriteMs = nowMs;
            WritePerfSnapshot();
        }
    }

    private void WritePerfSnapshot()
    {
        if (_standaloneAppId is not null) return;
        try
        {
            String text = $"fps={_avgFps:F1}\nframe_ms={_lastFrameMs:F1}\nrss_mb={_selfRssMb}\nused_ram_mb={_usedRamMb}\ntotal_ram_mb={_totalRamMb}\nbattery_pct={_batteryPct}\nbattery_mv={_batteryMv}\nbattery_ma={_batteryCurrentMa}\nusb_online={(_usbOnline ? 1 : 0)}\ncharging={(_batteryCharging ? 1 : 0)}\nnav_mode={_navBarMode}\ncap_glow={(_capGlowEnabled ? 1 : 0)}\nopen_apps={_runningApps.Count}\n";
            File.WriteAllText(PerfFile, text);
        }
        catch { }
    }

    private static String? ReadSetting(String key)
    {
        try
        {
            String path = Path.Combine(DataRoot, key);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveSetting(String key, String value)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(Path.Combine(DataRoot, key), value);
        }
        catch { }
    }

    private static Int32 MapAxis(Int32 raw, Int32 min, Int32 max, Int32 screenSize)
    {
        if (max <= min) return 0;
        Int32 clamped = Math.Clamp(raw, min, max);
        return (Int32)(((Int64)(clamped - min) * (screenSize - 1)) / (max - min));
    }

    private static void RunQuickShell(String cmd)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "/bin/sh",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(cmd);
            using Process? p = Process.Start(psi);
            p?.WaitForExit(2000);
        }
        catch { }
    }

    public void HandleKeyboardLayerToggle(LiteAction act)
    {
        if (act == LiteAction.KeyToggleShift) _keyboardLayer = _keyboardLayer == 1 ? 0 : 1;
        else if (act == LiteAction.KeyToggleSymbols) _keyboardLayer = _keyboardLayer == 2 ? 3 : (_keyboardLayer == 3 ? 0 : 2);
        else if (act == LiteAction.KeyToggleAccents) _keyboardLayer = _keyboardLayer == 4 ? 0 : 4;
        _needsRedraw = true;
    }

    private void EnterSplitScreen(String? preferredTopAppId = null, String? preferredBottomAppId = null)
    {
        _splitHost ??= new LumosSplitScreenHost(this);
        String? top = preferredTopAppId;
        String? bot = preferredBottomAppId;

        if (String.IsNullOrWhiteSpace(top))
        {
            for (Int32 i = 0; i < _runningApps.Count; i++)
            {
                if (!_runningApps[i].AppId.Equals("camera", StringComparison.OrdinalIgnoreCase))
                {
                    top = _runningApps[i].AppId;
                    break;
                }
            }
        }

        if (String.IsNullOrWhiteSpace(bot))
        {
            for (Int32 i = 0; i < _runningApps.Count; i++)
            {
                String id = _runningApps[i].AppId;
                if (!id.Equals("camera", StringComparison.OrdinalIgnoreCase) &&
                    !id.Equals(top ?? String.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    bot = id;
                    break;
                }
            }
        }

        _editingStartAppId = null;
        ClearTileDragSession(disposeSprites: true);
        _letterJumpOpen = false;
        _searchKeyboardOpen = false;
        _shellContextMenu = null;
        _shellConfirm = null;
        _splitHost.Enter(top, bot);
        _needsRedraw = true;
    }

    private void ExitSplitScreen()
    {
        if (_splitHost is { IsActive: true })
        {
            _splitHost.Exit();
            _needsRedraw = true;
        }
    }

    public void Dispose()
    {
        LumosBluetoothManager.AudioConnectionChanged -= OnBluetoothAudioChanged;
        LumosCompanionAudioBridge.RemoteControlChanged -= OnCompanionRemoteAudioChanged;
        LumosFmAudioBridge.Stop();
        ClearTileDragSession(disposeSprites: true);
        _animLayerBg?.Dispose();
        _animLayerFg?.Dispose();
        _dismissCardLayer?.Dispose();
        _zoomCardLayer?.Dispose();
        _webTileRefresher.Dispose();
        _desktopSession?.Dispose();
        _splitHost?.Dispose();
        for (Int32 i = 0; i < _evFds.Count; i++) NativeLinuxInterop.Close(_evFds[i]);
        _evFds.Clear();
        _fb.Dispose();
    }
}
