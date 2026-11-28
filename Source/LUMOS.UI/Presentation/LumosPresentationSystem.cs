using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LUMOS.UI;

/// <summary>
/// Individual customizable presentation surfaces in the LUMUI dynamic UI system.
/// Users can choose a full presentation pack (such as Mosaic) and independently override
/// any individual component without restarting the shell.
/// </summary>
public enum LumosPresentationSlot
{
    HomeScreen = 0,
    AppDrawer = 1,
    BottomDock = 2,
    LiveWidgets = 3,
    AppChrome = 4,
    AppIcons = 5,
    DesktopWorkspace = 6,
    StatusBar = 7,
    NotificationShade = 8,
    Timeline = 9,
    LockScreen = 10,
    TaskSwitcher = 11,
    Keyboard = 12,
    Toasts = 13
}

public sealed record LumosComponentVariant(
    String Id,
    String Name,
    String Description);

/// <summary>
/// Named accent color swatch contributed by a presentation pack (for example Mosaic).
/// Presentations that do not use accent colors simply leave <see cref="LumosPresentationPack.AccentPalette"/> empty.
/// </summary>
public sealed record LumosAccentSwatch(
    String Id,
    String DisplayName,
    String Hex);

/// <summary>
/// Kind of dynamic setting a presentation pack can contribute to Settings -&gt; Theme -&gt; Personalization.
/// </summary>
public enum LumosPresentationSettingKind
{
    AccentSwatches = 0,
    Toggle = 1,
    Choice = 2,
    ActionLink = 3,
    AppPicker = 4
}

/// <summary>
/// Declarative personalization option dynamically contributed by the active presentation pack.
/// </summary>
public sealed record LumosPresentationSetting(
    String Id,
    LumosPresentationSettingKind Kind,
    String SectionTitle,
    String Label,
    String Description = "",
    String DefaultValue = "",
    IReadOnlyList<LumosComponentVariant>? Choices = null,
    String? TargetRoute = null);

/// <summary>
/// Declarative descriptor for a swappable LUMUI presentation pack (built-in or installed from Store
/// under /data/lumos/presentations/*.json).
/// </summary>
public sealed record LumosPresentationPack(
    String Id,
    String Name,
    String Author,
    String Version,
    String Description,
    Boolean IsBuiltIn,
    String DefaultLauncher,
    String DefaultDesktopShell,
    String DefaultStatusBar,
    String DefaultKeyboard,
    String DefaultToasts,
    String DefaultLockScreen,
    String DefaultActionCenter,
    String DefaultTaskSwitcher,
    Int32 TileGapDp = 10,
    Int32 StatusBarHeightDp = 34,
    Boolean ShowTileBorders = false,
    Boolean ShowKeyboardBorders = false,
    IReadOnlyList<LumosAccentSwatch>? AccentPalette = null,
    IReadOnlyList<LumosPresentationSetting>? PersonalizationSettings = null,
    IReadOnlyDictionary<LumosPresentationSlot, String>? SlotDefaults = null)
{
    public Boolean SupportsAccentColors => AccentPalette is { Count: > 0 };

    public String ResolvePackDefault(LumosPresentationSlot slot, String fallback) =>
        SlotDefaults is not null && SlotDefaults.TryGetValue(slot, out String? v) && !String.IsNullOrWhiteSpace(v)
            ? v
            : fallback;
}

/// <summary>
/// Resolved effective presentation configuration combining the active pack with any user-selected
/// per-component overrides. Read live on every shell, phone, and desktop frame with zero allocations.
/// </summary>
public sealed record LumosResolvedPresentation(
    LumosPresentationPack Pack,
    String HomeScreenStyle,
    String AppDrawerStyle,
    String BottomDockStyle,
    String LiveWidgetsStyle,
    String AppChromeStyle,
    String AppIconsStyle,
    String DesktopWorkspaceStyle,
    String StatusBarStyle,
    String NotificationShadeStyle,
    String TimelineStyle,
    String LockScreenStyle,
    String TaskSwitcherStyle,
    String KeyboardStyle,
    String ToastStyle)
{
    public String LauncherStyle => HomeScreenStyle;
    public String DesktopShellStyle => DesktopWorkspaceStyle;
    public String ActionCenterStyle => NotificationShadeStyle;

    public Int32 TileGapDp => HomeScreenStyle switch
    {
        "compact" => 6,
        "airy" => 14,
        _ => Pack.TileGapDp
    };

    public Boolean ShowTileBorders =>
        HomeScreenStyle == "framed" ||
        DesktopWorkspaceStyle == "framed" ||
        Pack.ShowTileBorders;

    public Int32 DesktopStatusBarDp => StatusBarStyle switch
    {
        "compact" => 28,
        "minimal" => 30,
        _ => Pack.StatusBarHeightDp
    };

    public Boolean ShowKeyboardBorders =>
        KeyboardStyle == "outlined" || Pack.ShowKeyboardBorders;

    public Boolean CompactKeyboard => KeyboardStyle == "compact";

    public Boolean FloatingToasts => ToastStyle is "floating" or "bottom_pill";
    public Boolean BottomPillToasts => ToastStyle == "bottom_pill";

    public Boolean CenteredLockClock => LockScreenStyle == "centered";
    public Boolean MinimalLockClock => LockScreenStyle == "minimal";

    public Boolean CompactActionCenter => NotificationShadeStyle == "compact";
    public Boolean CompactTaskSwitcher => TaskSwitcherStyle == "compact";

    // Atomic per-surface presentation selectors (every single component can be mixed independently!)
    public Boolean IsAuraPack => String.Equals(Pack.Id, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraHomeScreen => String.Equals(HomeScreenStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraLauncher => IsAuraHomeScreen;
    public Boolean IsAuraAppDrawer => String.Equals(AppDrawerStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean HasAuraBottomDock => String.Equals(BottomDockStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraLiveWidgets => String.Equals(LiveWidgetsStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraAppChrome => String.Equals(AppChromeStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraChrome => IsAuraAppChrome;
    public Boolean IsAuraAppIcons => String.Equals(AppIconsStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraDesktop => String.Equals(DesktopWorkspaceStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraStatusBar => String.Equals(StatusBarStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraActionCenter => String.Equals(NotificationShadeStyle, "aura_power", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraTimeline => String.Equals(TimelineStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraLockScreen =>
        String.Equals(LockScreenStyle, "aura", StringComparison.OrdinalIgnoreCase) ||
        String.Equals(LockScreenStyle, "aura_slide", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraTaskSwitcher => String.Equals(TaskSwitcherStyle, "aura_cards", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraKeyboard => String.Equals(KeyboardStyle, "aura", StringComparison.OrdinalIgnoreCase);
    public Boolean IsAuraToasts => String.Equals(ToastStyle, "aura_pill", StringComparison.OrdinalIgnoreCase);
    public Boolean AuraGlossyIcons =>
        !String.Equals(LumosPresentationRegistry.GetPackSetting("aura.glossy_icons", "true"), "false", StringComparison.OrdinalIgnoreCase);
    public Boolean AuraShowMediaWidget =>
        !String.Equals(LumosPresentationRegistry.GetPackSetting("aura.show_media_widget", "true"), "false", StringComparison.OrdinalIgnoreCase);
    public Boolean AuraShowWeatherWidget =>
        !String.Equals(LumosPresentationRegistry.GetPackSetting("aura.show_weather_widget", "true"), "false", StringComparison.OrdinalIgnoreCase);
    public String AuraDockLeftAppId
    {
        get
        {
            String v = LumosPresentationRegistry.GetPackSetting("aura.dock_left", "messenger").Trim().ToLowerInvariant();
            return String.IsNullOrEmpty(v) ? "messenger" : v;
        }
    }

    public String AuraDockRightAppId
    {
        get
        {
            String v = LumosPresentationRegistry.GetPackSetting("aura.dock_right", "mail").Trim().ToLowerInvariant();
            return String.IsNullOrEmpty(v) ? "mail" : v;
        }
    }
}

/// <summary>
/// Pluggable LUMUI presentation registry and persistent user configuration store
/// (/data/lumos/presentation.cfg + /data/lumos/presentations/*.json).
/// </summary>
public static class LumosPresentationRegistry
{
    private const String ConfigPath = "/data/lumos/presentation.cfg";
    private const String StorePacksDir = "/data/lumos/presentations";

    private static readonly Object Sync = new();
    private static readonly Dictionary<String, LumosPresentationPack> Packs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<LumosPresentationSlot, String> SlotOverrides = [];
    private static readonly Dictionary<String, String> PackSettings = new(StringComparer.OrdinalIgnoreCase);
    private static String _activePackId = "mosaic";
    private static LumosResolvedPresentation? _cached;
    private static Boolean _initialized;

    public static event Action? ActivePackChanged;

    /// <summary>
    /// 20-color Fruit accent palette contributed dynamically by the Mosaic presentation pack.
    /// </summary>
    public static readonly IReadOnlyList<LumosAccentSwatch> MosaicAccentPalette =
    [
        new("dragonfruit", "Dragonfruit", "#D10878"),
        new("apple", "Apple", "#529E16"),
        new("blueberry", "Blueberry", "#1E64D8"),
        new("mango", "Mango", "#F06418"),
        new("banana", "Banana", "#D9A100"),
        new("peach", "Peach", "#EB6D52"),
        new("strawberry", "Strawberry", "#DC1D38"),
        new("cherry", "Cherry", "#9C0A2E"),
        new("raspberry", "Raspberry", "#DE5C9D"),
        new("watermelon", "Watermelon", "#E23C59"),
        new("kiwi", "Kiwi", "#7EB81E"),
        new("lime", "Lime", "#098412"),
        new("avocado", "Avocado", "#5C7C4B"),
        new("juniper", "Juniper", "#0B9999"),
        new("huckleberry", "Huckleberry", "#1B8FD6"),
        new("plum", "Plum", "#8A1FE0"),
        new("grape", "Grape", "#6024D8"),
        new("blackberry", "Blackberry", "#4B326B"),
        new("fig", "Fig", "#745068"),
        new("coconut", "Coconut", "#8B5A3C")
    ];

    /// <summary>
    /// Dynamic Settings -&gt; Personalization entries exported by the Mosaic presentation pack.
    /// </summary>
    public static readonly IReadOnlyList<LumosPresentationSetting> MosaicPersonalizationSettings =
    [
        new(
            Id: "mosaic.accent",
            Kind: LumosPresentationSettingKind.AccentSwatches,
            SectionTitle: "ACCENT COLOR",
            Label: "Accent color",
            Description: "Highlight color for Mosaic tiles, headers, and active controls"),
        new(
            Id: "mosaic.start_gutter",
            Kind: LumosPresentationSettingKind.Toggle,
            SectionTitle: "START SCREEN",
            Label: "App list right margin",
            Description: "Reserved right margin for the App list arrow",
            DefaultValue: "true"),
        new(
            Id: "mosaic.start_background",
            Kind: LumosPresentationSettingKind.ActionLink,
            SectionTitle: "START SCREEN",
            Label: "Start background",
            Description: "Choose from Photos",
            TargetRoute: "photos")
    ];

    public static readonly LumosPresentationPack DefaultMosaicPack = new(
        Id: "mosaic",
        Name: "Mosaic",
        Author: "Open System Query",
        Version: "1.0.0",
        Description: "Flat live-tile canvas and bold editorial typography.",
        IsBuiltIn: true,
        DefaultLauncher: "mosaic",
        DefaultDesktopShell: "mosaic",
        DefaultStatusBar: "standard",
        DefaultKeyboard: "flat",
        DefaultToasts: "top_banner",
        DefaultLockScreen: "editorial",
        DefaultActionCenter: "tiles",
        DefaultTaskSwitcher: "cards",
        TileGapDp: 10,
        StatusBarHeightDp: 34,
        ShowTileBorders: false,
        ShowKeyboardBorders: false,
        AccentPalette: MosaicAccentPalette,
        PersonalizationSettings: MosaicPersonalizationSettings);

    /// <summary>
    /// Signature 12-color tactile palette owned by the Aura presentation pack.
    /// </summary>
    public static readonly IReadOnlyList<LumosAccentSwatch> AuraAccentPalette =
    [
        new("spring-lime", "Spring Lime", "#8CC63F"),
        new("sky-aqua", "Sky Aqua", "#33B5E5"),
        new("cobalt-wave", "Cobalt Wave", "#3B74D4"),
        new("orchid-silk", "Orchid Silk", "#A855A8"),
        new("sunbeam", "Sunbeam", "#F5B800"),
        new("tangerine-pop", "Tangerine Pop", "#E87A24"),
        new("crimson-spark", "Crimson Spark", "#D93B3B"),
        new("fresh-mint", "Fresh Mint", "#48B884"),
        new("periwinkle", "Periwinkle", "#6E85D8"),
        new("berry-rose", "Berry Rose", "#C43E78"),
        new("brushed-steel", "Brushed Steel", "#5B6B7C"),
        new("slate-graphite", "Slate Graphite", "#464E58")
    ];

    public static readonly IReadOnlyList<LumosComponentVariant> AuraDockAppChoices =
    [
        new("messenger", "Messenger", "Chats and messaging"),
        new("mail", "Mail", "Email accounts and inbox"),
        new("browser", "Browser", "Web browser"),
        new("camera", "Camera", "Take photos and videos"),
        new("photos", "Photos", "Photo gallery"),
        new("music", "Music", "Audio player"),
        new("video", "Video", "Video library"),
        new("maps", "Maps", "Maps and location"),
        new("weather", "Weather", "Forecasts"),
        new("calendar", "Calendar", "Schedule and events"),
        new("notes", "Notes", "Quick notes"),
        new("files", "Files", "File browser"),
        new("people", "People", "Contacts"),
        new("clock", "Clock", "Alarms and timer"),
        new("calculator", "Calculator", "Calculator"),
        new("settings", "Settings", "System settings")
    ];

    public static readonly IReadOnlyList<LumosPresentationSetting> AuraPersonalizationSettings =
    [
        new(
            Id: "aura.accent",
            Kind: LumosPresentationSettingKind.AccentSwatches,
            SectionTitle: "ACCENT",
            Label: "Aura indicator color",
            Description: "Highlight for power control bars, active tabs, and controls"),
        new(
            Id: "aura.dock_left",
            Kind: LumosPresentationSettingKind.AppPicker,
            SectionTitle: "DOCK SHORTCUTS",
            Label: "Left dock shortcut",
            Description: "Shortcut to the left of the App Drawer button",
            DefaultValue: "messenger"),
        new(
            Id: "aura.dock_right",
            Kind: LumosPresentationSettingKind.AppPicker,
            SectionTitle: "DOCK SHORTCUTS",
            Label: "Right dock shortcut",
            Description: "Shortcut to the right of the App Drawer button",
            DefaultValue: "mail"),
        new(
            Id: "aura.quick_actions",
            Kind: LumosPresentationSettingKind.ActionLink,
            SectionTitle: "HOME SCREEN",
            Label: "Quick actions",
            Description: "Choose and reorder toggles in the shade",
            TargetRoute: "settings:quickactions"),
        new(
            Id: "aura.glossy_icons",
            Kind: LumosPresentationSettingKind.Toggle,
            SectionTitle: "HOME SCREEN",
            Label: "Tactile icon sheen",
            Description: "Subtle glass highlight on bespoke app icons and widgets",
            DefaultValue: "true"),
        new(
            Id: "aura.wallpaper",
            Kind: LumosPresentationSettingKind.ActionLink,
            SectionTitle: "HOME SCREEN",
            Label: "Wallpaper",
            Description: "Choose from Photos",
            TargetRoute: "photos")
    ];

    public static readonly LumosPresentationPack DefaultAuraPack = new(
        Id: "aura",
        Name: "Aura",
        Author: "Open System Query",
        Version: "1.0.0",
        Description: "Layered glass cards, curved bottom dock, quick control shade, light or dark appearance.",
        IsBuiltIn: true,
        DefaultLauncher: "aura",
        DefaultDesktopShell: "aura",
        DefaultStatusBar: "aura",
        DefaultKeyboard: "aura",
        DefaultToasts: "aura_pill",
        DefaultLockScreen: "aura",
        DefaultActionCenter: "aura_power",
        DefaultTaskSwitcher: "aura_cards",
        TileGapDp: 12,
        StatusBarHeightDp: 32,
        ShowTileBorders: true,
        ShowKeyboardBorders: true,
        AccentPalette: AuraAccentPalette,
        PersonalizationSettings: AuraPersonalizationSettings);

    public static IReadOnlyList<LumosComponentVariant> GetVariantsForSlot(LumosPresentationSlot slot) => slot switch
    {
        LumosPresentationSlot.HomeScreen =>
        [
            new("mosaic", "Mosaic tiles", "Vertically scrolling live-tile canvas"),
            new("aura", "Aura pages", "Multi-page icon grid home canvas")
        ],
        LumosPresentationSlot.AppDrawer =>
        [
            new("mosaic", "Mosaic list", "Alphabetical vertical app list"),
            new("aura", "Aura grid", "Four-column app icon grid")
        ],
        LumosPresentationSlot.BottomDock =>
        [
            new("none", "Hidden", "Full-height home canvas without a dock"),
            new("aura", "Aura wave dock", "Curved translucent bottom dock")
        ],
        LumosPresentationSlot.LiveWidgets =>
        [
            new("mosaic", "Mosaic tiles", "Flat solid live-updating tiles"),
            new("aura", "Aura glass widgets", "Translucent horizontal glass widgets")
        ],
        LumosPresentationSlot.AppChrome =>
        [
            new("mosaic", "Mosaic flat", "Editorial flat headers with wire bars"),
            new("aura", "Aura glass bar", "Brushed headers with segmented controls")
        ],
        LumosPresentationSlot.AppIcons =>
        [
            new("mosaic", "Mosaic glyphs", "Clean monochrome vector symbols"),
            new("aura", "Aura tactile icons", "Tactile glossy rounded icons")
        ],
        LumosPresentationSlot.DesktopWorkspace =>
        [
            new("mosaic", "Mosaic wall", "Horizontal full-bleed tile wall"),
            new("aura", "Aura workspace", "Widescreen desktop canvas with widgets")
        ],
        LumosPresentationSlot.StatusBar =>
        [
            new("standard", "Mosaic bar", "Clean monochrome top bar"),
            new("aura", "Aura status bar", "Translucent bar honoring light or dark theme")
        ],
        LumosPresentationSlot.NotificationShade =>
        [
            new("tiles", "Mosaic tiles", "Spacious quick-action tile grid"),
            new("aura_power", "Aura power bar", "Translucent shade with top power strip")
        ],
        LumosPresentationSlot.Timeline =>
        [
            new("mosaic", "Mosaic rail", "Editorial left-rail activity stream"),
            new("aura", "Aura glass cards", "Rounded translucent notification cards")
        ],
        LumosPresentationSlot.LockScreen =>
        [
            new("editorial", "Mosaic clock", "Bottom-left light typography clock"),
            new("aura", "Aura glass card", "Centered frosted glass clock card")
        ],
        LumosPresentationSlot.TaskSwitcher =>
        [
            new("cards", "Mosaic cards", "Flat live-preview app cards"),
            new("aura_cards", "Aura glass cards", "Rounded translucent preview cards")
        ],
        LumosPresentationSlot.Keyboard =>
        [
            new("flat", "Mosaic flat", "Flat borderless key rows"),
            new("aura", "Aura keycaps", "Rounded keycaps in light or dark mode")
        ],
        LumosPresentationSlot.Toasts =>
        [
            new("top_banner", "Mosaic banner", "Full-width top notification bar"),
            new("aura_pill", "Aura glass pill", "Floating translucent notification pill")
        ],
        _ => []
    };

    public static String GetSlotDisplayName(LumosPresentationSlot slot) => slot switch
    {
        LumosPresentationSlot.HomeScreen => "Home screen",
        LumosPresentationSlot.AppDrawer => "App drawer",
        LumosPresentationSlot.BottomDock => "Bottom dock",
        LumosPresentationSlot.LiveWidgets => "Live widgets",
        LumosPresentationSlot.AppChrome => "App layout",
        LumosPresentationSlot.AppIcons => "App icons",
        LumosPresentationSlot.DesktopWorkspace => "Desktop workspace",
        LumosPresentationSlot.StatusBar => "Status bar",
        LumosPresentationSlot.NotificationShade => "Notification shade",
        LumosPresentationSlot.Timeline => "Timeline",
        LumosPresentationSlot.LockScreen => "Lock screen",
        LumosPresentationSlot.TaskSwitcher => "Open apps",
        LumosPresentationSlot.Keyboard => "Keyboard",
        LumosPresentationSlot.Toasts => "Toasts",
        _ => slot.ToString()
    };

    public static Boolean TryParseSlotKey(String raw, out LumosPresentationSlot slot)
    {
        if (Enum.TryParse(raw, ignoreCase: true, out slot))
        {
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "launcher": slot = LumosPresentationSlot.HomeScreen; return true;
            case "desktopshell": slot = LumosPresentationSlot.DesktopWorkspace; return true;
            case "actioncenter": slot = LumosPresentationSlot.NotificationShade; return true;
            default: slot = default; return false;
        }
    }

    public static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_initialized) return;
            _initialized = true;
            RegisterPackLocked(DefaultMosaicPack);
            RegisterPackLocked(DefaultAuraPack);
            LoadExternalPacksLocked();
            LoadConfigLocked();
            _cached = null;
        }
    }

    public static void RegisterPack(LumosPresentationPack pack)
    {
        lock (Sync)
        {
            RegisterPackLocked(pack);
            _cached = null;
        }
    }

    public static IReadOnlyList<LumosPresentationPack> InstalledPacks
    {
        get
        {
            EnsureInitialized();
            lock (Sync)
            {
                return [.. Packs.Values];
            }
        }
    }

    public static LumosResolvedPresentation Current
    {
        get
        {
            EnsureInitialized();
            lock (Sync)
            {
                if (_cached is not null) return _cached;
                if (!Packs.TryGetValue(_activePackId, out LumosPresentationPack? pack))
                {
                    pack = DefaultMosaicPack;
                }

                Boolean packIsAura = String.Equals(pack.ResolvePackDefault(LumosPresentationSlot.HomeScreen, pack.DefaultLauncher), "aura", StringComparison.OrdinalIgnoreCase);
                String defAuraOrMosaic = packIsAura ? "aura" : "mosaic";
                _cached = new LumosResolvedPresentation(
                    Pack: pack,
                    HomeScreenStyle: ResolveSlotLocked(LumosPresentationSlot.HomeScreen, pack.ResolvePackDefault(LumosPresentationSlot.HomeScreen, pack.DefaultLauncher)),
                    AppDrawerStyle: ResolveSlotLocked(LumosPresentationSlot.AppDrawer, pack.ResolvePackDefault(LumosPresentationSlot.AppDrawer, defAuraOrMosaic)),
                    BottomDockStyle: ResolveSlotLocked(LumosPresentationSlot.BottomDock, pack.ResolvePackDefault(LumosPresentationSlot.BottomDock, packIsAura ? "aura" : "none")),
                    LiveWidgetsStyle: ResolveSlotLocked(LumosPresentationSlot.LiveWidgets, pack.ResolvePackDefault(LumosPresentationSlot.LiveWidgets, defAuraOrMosaic)),
                    AppChromeStyle: ResolveSlotLocked(LumosPresentationSlot.AppChrome, pack.ResolvePackDefault(LumosPresentationSlot.AppChrome, defAuraOrMosaic)),
                    AppIconsStyle: ResolveSlotLocked(LumosPresentationSlot.AppIcons, pack.ResolvePackDefault(LumosPresentationSlot.AppIcons, defAuraOrMosaic)),
                    DesktopWorkspaceStyle: ResolveSlotLocked(LumosPresentationSlot.DesktopWorkspace, pack.ResolvePackDefault(LumosPresentationSlot.DesktopWorkspace, pack.DefaultDesktopShell)),
                    StatusBarStyle: ResolveSlotLocked(LumosPresentationSlot.StatusBar, pack.ResolvePackDefault(LumosPresentationSlot.StatusBar, pack.DefaultStatusBar)),
                    NotificationShadeStyle: ResolveSlotLocked(LumosPresentationSlot.NotificationShade, pack.ResolvePackDefault(LumosPresentationSlot.NotificationShade, pack.DefaultActionCenter)),
                    TimelineStyle: ResolveSlotLocked(LumosPresentationSlot.Timeline, pack.ResolvePackDefault(LumosPresentationSlot.Timeline, defAuraOrMosaic)),
                    LockScreenStyle: ResolveSlotLocked(LumosPresentationSlot.LockScreen, pack.ResolvePackDefault(LumosPresentationSlot.LockScreen, pack.DefaultLockScreen)),
                    TaskSwitcherStyle: ResolveSlotLocked(LumosPresentationSlot.TaskSwitcher, pack.ResolvePackDefault(LumosPresentationSlot.TaskSwitcher, pack.DefaultTaskSwitcher)),
                    KeyboardStyle: ResolveSlotLocked(LumosPresentationSlot.Keyboard, pack.ResolvePackDefault(LumosPresentationSlot.Keyboard, pack.DefaultKeyboard)),
                    ToastStyle: ResolveSlotLocked(LumosPresentationSlot.Toasts, pack.ResolvePackDefault(LumosPresentationSlot.Toasts, pack.DefaultToasts)));
                return _cached;
            }
        }
    }

    public static String GetEffectiveSlotStyle(LumosPresentationSlot slot)
    {
        LumosResolvedPresentation cur = Current;
        return slot switch
        {
            LumosPresentationSlot.HomeScreen => cur.HomeScreenStyle,
            LumosPresentationSlot.AppDrawer => cur.AppDrawerStyle,
            LumosPresentationSlot.BottomDock => cur.BottomDockStyle,
            LumosPresentationSlot.LiveWidgets => cur.LiveWidgetsStyle,
            LumosPresentationSlot.AppChrome => cur.AppChromeStyle,
            LumosPresentationSlot.AppIcons => cur.AppIconsStyle,
            LumosPresentationSlot.DesktopWorkspace => cur.DesktopWorkspaceStyle,
            LumosPresentationSlot.StatusBar => cur.StatusBarStyle,
            LumosPresentationSlot.NotificationShade => cur.NotificationShadeStyle,
            LumosPresentationSlot.Timeline => cur.TimelineStyle,
            LumosPresentationSlot.LockScreen => cur.LockScreenStyle,
            LumosPresentationSlot.TaskSwitcher => cur.TaskSwitcherStyle,
            LumosPresentationSlot.Keyboard => cur.KeyboardStyle,
            LumosPresentationSlot.Toasts => cur.ToastStyle,
            _ => "mosaic"
        };
    }

    public static String GetPackSetting(String settingId, String fallback = "")
    {
        if (String.IsNullOrWhiteSpace(settingId)) return fallback;
        EnsureInitialized();
        lock (Sync)
        {
            return PackSettings.TryGetValue(settingId.Trim(), out String? val) ? val : fallback;
        }
    }

    public static void SetPackSetting(String settingId, String value)
    {
        if (String.IsNullOrWhiteSpace(settingId)) return;
        EnsureInitialized();
        lock (Sync)
        {
            PackSettings[settingId.Trim()] = value ?? String.Empty;
            _cached = null;
            SaveConfigLocked();
        }
    }

    public static void SetActivePack(String packId, Boolean clearOverrides = true, Boolean persist = true)
    {
        EnsureInitialized();
        Boolean changed = false;
        lock (Sync)
        {
            if (!Packs.ContainsKey(packId)) return;
            _activePackId = packId;
            if (clearOverrides) SlotOverrides.Clear();
            _cached = null;
            if (persist) SaveConfigLocked();
            changed = true;
        }

        if (changed)
        {
            ActivePackChanged?.Invoke();
        }
    }

    public static void SetSlotOverride(LumosPresentationSlot slot, String variantId)
    {
        EnsureInitialized();
        lock (Sync)
        {
            if (String.IsNullOrWhiteSpace(variantId))
            {
                SlotOverrides.Remove(slot);
            }
            else
            {
                SlotOverrides[slot] = variantId.Trim().ToLowerInvariant();
            }

            _cached = null;
            SaveConfigLocked();
        }
    }

    public static void ResetOverrides()
    {
        EnsureInitialized();
        lock (Sync)
        {
            SlotOverrides.Clear();
            _cached = null;
            SaveConfigLocked();
        }
    }

    public static void ReloadExternalPacks()
    {
        lock (Sync)
        {
            LoadExternalPacksLocked();
            _cached = null;
        }
    }

    /// <summary>
    /// Reloads persisted presentation pack, slot overrides, and dynamic pack settings
    /// from disk so separate processes (e.g. parent lumos-shell returning from Settings)
    /// reflect presentation switches immediately without restarting.
    /// </summary>
    public static void ReloadConfig()
    {
        EnsureInitialized();
        Boolean changed = false;
        lock (Sync)
        {
            String prevPack = _activePackId;
            LoadExternalPacksLocked();
            _activePackId = DefaultMosaicPack.Id;
            SlotOverrides.Clear();
            PackSettings.Clear();
            LoadConfigLocked();
            _cached = null;
            changed = !String.Equals(prevPack, _activePackId, StringComparison.OrdinalIgnoreCase);
        }

        if (changed)
        {
            ActivePackChanged?.Invoke();
        }
    }

    public static LumosPresentationPack? ParsePackJson(String json, Boolean isBuiltIn = false)
    {
        if (String.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            String id = GetStr(root, "id", String.Empty);
            String name = GetStr(root, "name", id);
            if (String.IsNullOrWhiteSpace(id)) return null;

            List<LumosAccentSwatch>? accents = null;
            if (root.TryGetProperty("accentPalette", out JsonElement accEl) && accEl.ValueKind == JsonValueKind.Array)
            {
                accents = [];
                foreach (JsonElement item in accEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    String aid = GetStr(item, "id", String.Empty).Trim().ToLowerInvariant();
                    String aname = GetStr(item, "name", aid).Trim();
                    String ahex = GetStr(item, "hex", String.Empty).Trim();
                    if (!String.IsNullOrEmpty(aid) && ahex.Length == 7 && ahex[0] == '#')
                    {
                        accents.Add(new LumosAccentSwatch(aid, aname, ahex));
                    }
                }
            }

            List<LumosPresentationSetting>? settings = null;
            if (root.TryGetProperty("personalizationSettings", out JsonElement setEl) && setEl.ValueKind == JsonValueKind.Array)
            {
                settings = [];
                foreach (JsonElement item in setEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    String sid = GetStr(item, "id", String.Empty).Trim();
                    String kindStr = GetStr(item, "kind", String.Empty).Trim().ToLowerInvariant();
                    LumosPresentationSettingKind kind = kindStr switch
                    {
                        "accentswatches" or "accent_swatches" or "accents" => LumosPresentationSettingKind.AccentSwatches,
                        "toggle" => LumosPresentationSettingKind.Toggle,
                        "choice" => LumosPresentationSettingKind.Choice,
                        "actionlink" or "action_link" or "link" => LumosPresentationSettingKind.ActionLink,
                        "apppicker" or "app_picker" or "app" => LumosPresentationSettingKind.AppPicker,
                        _ => LumosPresentationSettingKind.Toggle
                    };
                    if (String.IsNullOrEmpty(sid)) continue;

                    List<LumosComponentVariant>? choices = null;
                    if (item.TryGetProperty("choices", out JsonElement chEl) && chEl.ValueKind == JsonValueKind.Array)
                    {
                        choices = [];
                        foreach (JsonElement ch in chEl.EnumerateArray())
                        {
                            if (ch.ValueKind != JsonValueKind.Object) continue;
                            String cid = GetStr(ch, "id", String.Empty).Trim();
                            String cname = GetStr(ch, "name", cid).Trim();
                            String cdesc = GetStr(ch, "description", String.Empty).Trim();
                            if (!String.IsNullOrEmpty(cid))
                            {
                                choices.Add(new LumosComponentVariant(cid, cname, cdesc));
                            }
                        }
                    }

                    settings.Add(new LumosPresentationSetting(
                        Id: sid,
                        Kind: kind,
                        SectionTitle: GetStr(item, "section", "PRESENTATION"),
                        Label: GetStr(item, "label", sid),
                        Description: GetStr(item, "description", String.Empty),
                        DefaultValue: GetStr(item, "defaultValue", String.Empty),
                        Choices: choices,
                        TargetRoute: GetStr(item, "targetRoute", String.Empty)));
                }
            }

            Dictionary<LumosPresentationSlot, String> slotDefaults = [];
            void ReadSlot(String jsonKey, LumosPresentationSlot slot)
            {
                String val = GetStr(root, jsonKey, String.Empty).Trim();
                if (!String.IsNullOrEmpty(val)) slotDefaults[slot] = val;
            }

            ReadSlot("homeScreen", LumosPresentationSlot.HomeScreen);
            ReadSlot("appDrawer", LumosPresentationSlot.AppDrawer);
            ReadSlot("bottomDock", LumosPresentationSlot.BottomDock);
            ReadSlot("liveWidgets", LumosPresentationSlot.LiveWidgets);
            ReadSlot("appChrome", LumosPresentationSlot.AppChrome);
            ReadSlot("appIcons", LumosPresentationSlot.AppIcons);
            ReadSlot("desktopWorkspace", LumosPresentationSlot.DesktopWorkspace);
            ReadSlot("statusBar", LumosPresentationSlot.StatusBar);
            ReadSlot("notificationShade", LumosPresentationSlot.NotificationShade);
            ReadSlot("timeline", LumosPresentationSlot.Timeline);
            ReadSlot("lockScreen", LumosPresentationSlot.LockScreen);
            ReadSlot("taskSwitcher", LumosPresentationSlot.TaskSwitcher);
            ReadSlot("keyboard", LumosPresentationSlot.Keyboard);
            ReadSlot("toasts", LumosPresentationSlot.Toasts);

            if (root.TryGetProperty("slots", out JsonElement slotsEl) && slotsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in slotsEl.EnumerateObject())
                {
                    if (TryParseSlotKey(prop.Name, out LumosPresentationSlot slot) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                    {
                        String? val = prop.Value.GetString()?.Trim();
                        if (!String.IsNullOrEmpty(val)) slotDefaults[slot] = val;
                    }
                }
            }

            String defLauncher = slotDefaults.TryGetValue(LumosPresentationSlot.HomeScreen, out String? hs) ? hs : GetStr(root, "launcher", "mosaic");
            String defDesktop = slotDefaults.TryGetValue(LumosPresentationSlot.DesktopWorkspace, out String? dw) ? dw : GetStr(root, "desktopShell", defLauncher);
            String defStatusBar = slotDefaults.TryGetValue(LumosPresentationSlot.StatusBar, out String? sb) ? sb : GetStr(root, "statusBar", "standard");
            String defKeyboard = slotDefaults.TryGetValue(LumosPresentationSlot.Keyboard, out String? kb) ? kb : GetStr(root, "keyboard", "flat");
            String defToasts = slotDefaults.TryGetValue(LumosPresentationSlot.Toasts, out String? ts) ? ts : GetStr(root, "toasts", "top_banner");
            String defLock = slotDefaults.TryGetValue(LumosPresentationSlot.LockScreen, out String? ls) ? ls : GetStr(root, "lockScreen", "editorial");
            String defShade = slotDefaults.TryGetValue(LumosPresentationSlot.NotificationShade, out String? ns) ? ns : GetStr(root, "actionCenter", "tiles");
            String defSwitcher = slotDefaults.TryGetValue(LumosPresentationSlot.TaskSwitcher, out String? sw) ? sw : GetStr(root, "taskSwitcher", "cards");

            return new LumosPresentationPack(
                Id: id,
                Name: name,
                Author: GetStr(root, "author", "Community"),
                Version: GetStr(root, "version", "1.0.0"),
                Description: GetStr(root, "description", "Custom LUMUI presentation pack."),
                IsBuiltIn: isBuiltIn,
                DefaultLauncher: defLauncher,
                DefaultDesktopShell: defDesktop,
                DefaultStatusBar: defStatusBar,
                DefaultKeyboard: defKeyboard,
                DefaultToasts: defToasts,
                DefaultLockScreen: defLock,
                DefaultActionCenter: defShade,
                DefaultTaskSwitcher: defSwitcher,
                TileGapDp: Math.Clamp(GetInt(root, "tileGapDp", 10), 4, 20),
                StatusBarHeightDp: Math.Clamp(GetInt(root, "statusBarHeightDp", 34), 24, 44),
                ShowTileBorders: GetBool(root, "showTileBorders", false),
                ShowKeyboardBorders: GetBool(root, "showKeyboardBorders", false),
                AccentPalette: accents,
                PersonalizationSettings: settings,
                SlotDefaults: slotDefaults.Count > 0 ? slotDefaults : null);
        }
        catch
        {
            return null;
        }
    }

    private static void RegisterPackLocked(LumosPresentationPack pack)
    {
        if (!String.IsNullOrWhiteSpace(pack.Id))
        {
            Packs[pack.Id] = pack;
        }
    }

    private static String ResolveSlotLocked(LumosPresentationSlot slot, String packDefault) =>
        SlotOverrides.TryGetValue(slot, out String? ov) && !String.IsNullOrWhiteSpace(ov) ? ov : packDefault;

    public static void UnregisterPack(String packId)
    {
        if (String.IsNullOrWhiteSpace(packId)) return;
        lock (Sync)
        {
            if (Packs.TryGetValue(packId, out LumosPresentationPack? p) && !p.IsBuiltIn)
            {
                Packs.Remove(packId);
                if (String.Equals(_activePackId, packId, StringComparison.OrdinalIgnoreCase))
                {
                    _activePackId = DefaultMosaicPack.Id;
                    SaveConfigLocked();
                }

                _cached = null;
            }
        }
    }

    private static void LoadExternalPacksLocked()
    {
        String[] jsonDirs = [StorePacksDir, "/opt/lumos/presentations"];
        for (Int32 d = 0; d < jsonDirs.Length; d++)
        {
            try
            {
                if (!Directory.Exists(jsonDirs[d])) continue;
                foreach (String file in Directory.GetFiles(jsonDirs[d], "*.json"))
                {
                    try
                    {
                        LumosPresentationPack? pack = ParsePackJson(File.ReadAllText(file, Encoding.UTF8), isBuiltIn: false);
                        if (pack is not null) RegisterPackLocked(pack);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Also scan installed .lumos design-pack directories (/opt/lumos/packs/<id>/pack.json & /data/lumos/packs/<id>/pack.json)
        String[] packRoots = ["/opt/lumos/packs", "/data/lumos/packs"];
        for (Int32 r = 0; r < packRoots.Length; r++)
        {
            try
            {
                if (!Directory.Exists(packRoots[r])) continue;
                foreach (String sub in Directory.GetDirectories(packRoots[r]))
                {
                    String pj = Path.Combine(sub, "pack.json");
                    if (!File.Exists(pj)) pj = Path.Combine(sub, "payload", "pack.json");
                    if (!File.Exists(pj)) continue;
                    try
                    {
                        LumosPresentationPack? pack = ParsePackJson(File.ReadAllText(pj, Encoding.UTF8), isBuiltIn: false);
                        if (pack is not null) RegisterPackLocked(pack);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static void LoadConfigLocked()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return;
            foreach (String rawLine in File.ReadAllLines(ConfigPath, Encoding.UTF8))
            {
                String line = rawLine.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith('#')) continue;
                Int32 eq = line.IndexOf('=');
                if (eq <= 0) continue;
                String k = line[..eq].Trim();
                String v = line[(eq + 1)..].Trim();
                if (k.Equals("active_pack", StringComparison.OrdinalIgnoreCase) && Packs.ContainsKey(v))
                {
                    _activePackId = v;
                }
                else if (k.StartsWith("slot.", StringComparison.OrdinalIgnoreCase) &&
                         TryParseSlotKey(k[5..], out LumosPresentationSlot slot) &&
                         !String.IsNullOrWhiteSpace(v))
                {
                    SlotOverrides[slot] = v.ToLowerInvariant();
                }
                else if (k.StartsWith("setting.", StringComparison.OrdinalIgnoreCase) && k.Length > 8)
                {
                    PackSettings[k[8..].Trim()] = v;
                }
            }
        }
        catch { }
    }

    private static void SaveConfigLocked()
    {
        try
        {
            String? dir = Path.GetDirectoryName(ConfigPath);
            if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            StringBuilder sb = new();
            sb.Append("active_pack=").AppendLine(_activePackId);
            foreach (KeyValuePair<LumosPresentationSlot, String> kv in SlotOverrides)
            {
                sb.Append("slot.").Append(kv.Key).Append('=').AppendLine(kv.Value);
            }

            foreach (KeyValuePair<String, String> kv in PackSettings)
            {
                sb.Append("setting.").Append(kv.Key).Append('=').AppendLine(kv.Value);
            }

            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch { }
    }

    private static String GetStr(JsonElement root, String prop, String fallback) =>
        root.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? fallback) : fallback;

    private static Int32 GetInt(JsonElement root, String prop, Int32 fallback) =>
        root.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out Int32 v) ? v : fallback;

    private static Boolean GetBool(JsonElement root, String prop, Boolean fallback) =>
        root.TryGetProperty(prop, out JsonElement el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False) ? el.GetBoolean() : fallback;
}
