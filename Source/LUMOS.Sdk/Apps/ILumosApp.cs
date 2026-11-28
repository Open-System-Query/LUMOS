using LUMOS.Core;

namespace LUMOS.Sdk;

/// <summary>Declarative metadata for a standalone LUMOS application package.</summary>
public sealed record LumosAppManifest(
    String Id,
    String DisplayName,
    String Version,
    String Category,
    String BrandHex,
    Int32 IconGlyph,
    LumosPermission[] RequiredPermissions,
    Boolean SupportsSplitScreen = true,
    Boolean IsBrandIcon = false);

/// <summary>
/// Canonical lifecycle, input, hardware-event, and rendering contract implemented by every
/// LUMOS application repository.
/// </summary>
public interface ILumosApp : IDisposable
{
    String AppId { get; }
    LumosAppManifest Manifest { get; }

    Boolean IsCapturingDrag => false;
    Boolean PreferDarkStatusBar => false;
    Boolean NeedsPeriodicTick => false;
    Boolean ConsumeAsyncDirty() => false;

    void Render(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 barH, Int32 navH);
    Boolean HandleAction(HitBox hit, Int32 tapX = 0, Int32 tapY = 0);
    Boolean OnHardwareBack() => false;
    void OnVerticalScroll(Int32 deltaY) { }
    void OnHorizontalScroll(Int32 deltaX) { }
    Boolean OnHorizontalSwipe(Int32 dx) => false;
    Boolean TryBeginPointerDown(Int32 x, Int32 y) => false;
    Boolean TryDragMove(Int32 x, Int32 y, Int32 dx, Int32 dy) => false;
    Boolean TryDragEnd(Int32 x, Int32 y) => false;
    Boolean TryHandleLongPress(Int32 x, Int32 y) => false;
    IReadOnlyList<LumosContextMenuItem>? GetContextMenuAt(Int32 x, Int32 y) => null;
    Boolean HandleContextMenuAction(String actionId, Int32 x, Int32 y) => false;
    Boolean TryCopySelection() => false;
    Boolean TryCutSelection() => false;
    Boolean TryPasteClipboard() => false;
    void OnHardwareCameraFocus() { }
    void OnHardwareCameraShutter() { }
    String? DumpDiagnosticSummary() => null;
    void Tick() { }
}

/// <summary>
/// Central OS application registry decoupling the LUMOS shell from individual application repositories.
/// </summary>
public static class LumosAppRegistry
{
    private sealed record Entry(LumosAppManifest Manifest, Func<ILumosAppContext, String?, ILumosApp> Factory);
    private static readonly Dictionary<String, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(LumosAppManifest manifest, Func<ILumosAppContext, String?, ILumosApp> factory)
    {
        Entries[manifest.Id] = new Entry(manifest, factory);
    }

    public static Boolean IsRegistered(String appId) => Entries.ContainsKey(appId);

    public static LumosAppManifest? GetManifest(String appId) =>
        Entries.TryGetValue(appId, out Entry? entry) ? entry.Manifest : null;

    public static IReadOnlyList<LumosAppManifest> AllManifests =>
        Entries.Values.Select(static e => e.Manifest).OrderBy(static m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();

    public static ILumosApp? TryCreate(String appId, ILumosAppContext context, String? subArg = null)
    {
        return Entries.TryGetValue(appId, out Entry? entry) ? entry.Factory(context, subArg) : null;
    }
}
