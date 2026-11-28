using System.Text;
using System.Text.Json;

namespace LUMOS.Core;

public sealed record LumosOemAccentSpec(
    String Id,
    String DisplayName,
    String Hex);

public sealed record LumosOemStartTileSpec(
    String AppId,
    Int32 Col,
    Int32 Row,
    String Size,
    Int32 Page = 0);

public sealed record LumosOemBookmarkSpec(
    String Title,
    String Url);

/// <summary>
/// Declarative OEM, device-partner, and operator customization manifest for LUMOS.
/// Loaded from /opt/lumos/oem/customization.json and optionally overridden by /data/lumos/oem_customization.json.
/// User preferences always take precedence once personalized; device branding, extra assets, and custom accent
/// remain available across boots.
/// </summary>
public sealed record LumosOemCustomization(
    String OemName = "",
    String DeviceName = "",
    String ModelNumber = "",
    String CarrierName = "",
    String DefaultAppearance = "",
    String DefaultAccentId = "",
    LumosOemAccentSpec? OemAccent = null,
    Boolean? DefaultStartRightMargin = null,
    String DefaultLocale = "",
    String LockWallpaperPath = "",
    String HeroWallpaperPath = "",
    IReadOnlyList<String>? ExtraWallpaperDirs = null,
    String DefaultRingtonePath = "",
    IReadOnlyList<String>? ExtraRingtoneDirs = null,
    String BrowserHomeUrl = "",
    String BrowserSearchUrlTemplate = "",
    IReadOnlyList<LumosOemBookmarkSpec>? BrowserBookmarks = null,
    String FmRegion = "",
    IReadOnlyList<LumosOemStartTileSpec>? StartTiles = null,
    IReadOnlyList<String>? QuickActions = null)
{
    public const String ImageManifestPath = "/opt/lumos/oem/customization.json";
    public const String DataOverridePath = "/data/lumos/oem_customization.json";
    public const String SeededMarkerPath = "/data/lumos/.oem_seeded";

    public static LumosOemCustomization Empty { get; } = new();

    public Boolean HasAnyCustomization =>
        !String.IsNullOrWhiteSpace(OemName) ||
        !String.IsNullOrWhiteSpace(DeviceName) ||
        !String.IsNullOrWhiteSpace(DefaultAppearance) ||
        !String.IsNullOrWhiteSpace(DefaultAccentId) ||
        OemAccent is not null ||
        DefaultStartRightMargin.HasValue ||
        !String.IsNullOrWhiteSpace(DefaultLocale) ||
        !String.IsNullOrWhiteSpace(LockWallpaperPath) ||
        !String.IsNullOrWhiteSpace(HeroWallpaperPath) ||
        (StartTiles is { Count: > 0 }) ||
        !String.IsNullOrWhiteSpace(BrowserHomeUrl) ||
        (BrowserBookmarks is { Count: > 0 });

    public static LumosOemCustomization LoadActive(
        String imagePath = ImageManifestPath,
        String dataPath = DataOverridePath)
    {
        LumosOemCustomization? baseSpec = TryLoadFile(imagePath);
        LumosOemCustomization? overrideSpec = TryLoadFile(dataPath);
        if (baseSpec is null && overrideSpec is null) return Empty;
        if (baseSpec is null) return overrideSpec!;
        if (overrideSpec is null) return baseSpec;
        return Merge(baseSpec, overrideSpec);
    }

    public static LumosOemCustomization? TryLoadFile(String path)
    {
        try
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            String json = File.ReadAllText(path, Encoding.UTF8);
            return ParseJson(json);
        }
        catch
        {
            return null;
        }
    }

    public static LumosOemCustomization? ParseJson(String json)
    {
        if (String.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            LumosOemAccentSpec? oemAccent = null;
            if (root.TryGetProperty("oemAccent", out JsonElement accEl) && accEl.ValueKind == JsonValueKind.Object)
            {
                String id = ReadStr(accEl, "id");
                String name = ReadStr(accEl, "displayName");
                String hex = NormalizeHex(ReadStr(accEl, "hex"));
                if (!String.IsNullOrEmpty(id) && !String.IsNullOrEmpty(name) && !String.IsNullOrEmpty(hex))
                {
                    oemAccent = new LumosOemAccentSpec(id.ToLowerInvariant(), name, hex);
                }
            }

            List<LumosOemStartTileSpec>? tiles = null;
            if (root.TryGetProperty("startTiles", out JsonElement tilesEl) && tilesEl.ValueKind == JsonValueKind.Array)
            {
                tiles = [];
                foreach (JsonElement t in tilesEl.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object) continue;
                    String appId = ReadStr(t, "appId").ToLowerInvariant();
                    if (String.IsNullOrEmpty(appId)) continue;
                    Int32 col = ReadInt(t, "col", 0);
                    Int32 row = ReadInt(t, "row", 0);
                    String sz = ReadStr(t, "size");
                    if (String.IsNullOrEmpty(sz)) sz = "medium";
                    Int32 page = ReadInt(t, "page", 0);
                    tiles.Add(new LumosOemStartTileSpec(appId, col, row, sz.ToLowerInvariant(), page));
                }
            }

            List<LumosOemBookmarkSpec>? bookmarks = null;
            if (root.TryGetProperty("browserBookmarks", out JsonElement bmEl) && bmEl.ValueKind == JsonValueKind.Array)
            {
                bookmarks = [];
                foreach (JsonElement b in bmEl.EnumerateArray())
                {
                    if (b.ValueKind != JsonValueKind.Object) continue;
                    String title = ReadStr(b, "title");
                    String url = ReadStr(b, "url");
                    if (!String.IsNullOrEmpty(title) && !String.IsNullOrEmpty(url))
                    {
                        bookmarks.Add(new LumosOemBookmarkSpec(title, url));
                    }
                }
            }

            return new LumosOemCustomization(
                OemName: ReadStr(root, "oemName"),
                DeviceName: ReadStr(root, "deviceName"),
                ModelNumber: ReadStr(root, "modelNumber"),
                CarrierName: ReadStr(root, "carrierName"),
                DefaultAppearance: ReadStr(root, "defaultAppearance").ToLowerInvariant(),
                DefaultAccentId: ReadStr(root, "defaultAccentId").ToLowerInvariant(),
                OemAccent: oemAccent,
                DefaultStartRightMargin: ReadBool(root, "defaultStartRightMargin") ?? ReadBool(root, "defaultWp7StartMargin"),
                DefaultLocale: ReadStr(root, "defaultLocale").ToLowerInvariant(),
                LockWallpaperPath: ReadStr(root, "lockWallpaperPath"),
                HeroWallpaperPath: ReadStr(root, "heroWallpaperPath"),
                ExtraWallpaperDirs: ReadStrArray(root, "extraWallpaperDirs"),
                DefaultRingtonePath: ReadStr(root, "defaultRingtonePath"),
                ExtraRingtoneDirs: ReadStrArray(root, "extraRingtoneDirs"),
                BrowserHomeUrl: ReadStr(root, "browserHomeUrl"),
                BrowserSearchUrlTemplate: ReadStr(root, "browserSearchUrlTemplate"),
                BrowserBookmarks: bookmarks,
                FmRegion: ReadStr(root, "fmRegion").ToUpperInvariant(),
                StartTiles: tiles,
                QuickActions: ReadStrArray(root, "quickActions"));
        }
        catch
        {
            return null;
        }
    }

    private static LumosOemCustomization Merge(LumosOemCustomization b, LumosOemCustomization o) => new(
        OemName: Pick(o.OemName, b.OemName),
        DeviceName: Pick(o.DeviceName, b.DeviceName),
        ModelNumber: Pick(o.ModelNumber, b.ModelNumber),
        CarrierName: Pick(o.CarrierName, b.CarrierName),
        DefaultAppearance: Pick(o.DefaultAppearance, b.DefaultAppearance),
        DefaultAccentId: Pick(o.DefaultAccentId, b.DefaultAccentId),
        OemAccent: o.OemAccent ?? b.OemAccent,
        DefaultStartRightMargin: o.DefaultStartRightMargin ?? b.DefaultStartRightMargin,
        DefaultLocale: Pick(o.DefaultLocale, b.DefaultLocale),
        LockWallpaperPath: Pick(o.LockWallpaperPath, b.LockWallpaperPath),
        HeroWallpaperPath: Pick(o.HeroWallpaperPath, b.HeroWallpaperPath),
        ExtraWallpaperDirs: o.ExtraWallpaperDirs ?? b.ExtraWallpaperDirs,
        DefaultRingtonePath: Pick(o.DefaultRingtonePath, b.DefaultRingtonePath),
        ExtraRingtoneDirs: o.ExtraRingtoneDirs ?? b.ExtraRingtoneDirs,
        BrowserHomeUrl: Pick(o.BrowserHomeUrl, b.BrowserHomeUrl),
        BrowserSearchUrlTemplate: Pick(o.BrowserSearchUrlTemplate, b.BrowserSearchUrlTemplate),
        BrowserBookmarks: o.BrowserBookmarks ?? b.BrowserBookmarks,
        FmRegion: Pick(o.FmRegion, b.FmRegion),
        StartTiles: o.StartTiles ?? b.StartTiles,
        QuickActions: o.QuickActions ?? b.QuickActions);

    private static String Pick(String a, String b) => !String.IsNullOrWhiteSpace(a) ? a : b;

    private static String ReadStr(JsonElement obj, String prop) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString()?.Trim() ?? String.Empty)
            : String.Empty;

    private static Int32 ReadInt(JsonElement obj, String prop, Int32 fallback) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out Int32 v)
            ? v
            : fallback;

    private static Boolean? ReadBool(JsonElement obj, String prop)
    {
        if (!obj.TryGetProperty(prop, out JsonElement el)) return null;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        return null;
    }

    private static IReadOnlyList<String>? ReadStrArray(JsonElement obj, String prop)
    {
        if (!obj.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.Array) return null;
        List<String> list = [];
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                String? s = item.GetString()?.Trim();
                if (!String.IsNullOrEmpty(s)) list.Add(s);
            }
        }

        return list.Count > 0 ? list : null;
    }

    private static String NormalizeHex(String raw)
    {
        String s = raw.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return String.Empty;
        for (Int32 i = 0; i < 6; i++)
        {
            Char c = s[i];
            Boolean ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return String.Empty;
        }

        return "#" + s.ToUpperInvariant();
    }
}
