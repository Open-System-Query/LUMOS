namespace LUMOS.UI;

/// <summary>
/// Declarative quick action button exposed by an app's live card / widget.
/// Rendered by the active presentation (for example as split hairline action buttons in an Aura glass widget).
/// </summary>
public sealed record LumuiLiveCardAction(
    String ActionId,
    Int32 Glyph,
    String Label,
    String TargetRoute);

/// <summary>
/// Unified LUMUI live information contract published by OS applications and services.
/// Both Mosaic Live Tiles and Aura Glass Widgets render this exact same underlying data
/// according to the active presentation language.
/// </summary>
public sealed record LumuiLiveCardData(
    String AppId,
    String DisplayName,
    String PrimaryMetric,
    String SecondaryLine = "",
    String TertiaryLine = "",
    String BadgeText = "",
    Int32 PrimaryGlyph = 0,
    Boolean IsActive = false,
    IReadOnlyList<LumuiLiveCardAction>? QuickActions = null);

/// <summary>
/// Thread-safe LUMUI hub storing the latest live card payloads published by OS apps and services.
/// Presentations (Mosaic live tiles, Aura widgets, desktop shells, custom packs) consume these
/// snapshots without duplicating app data logic.
/// </summary>
public static class LumuiLiveDataHub
{
    private static readonly Object Sync = new();
    private static readonly Dictionary<String, LumuiLiveCardData> Cards = new(StringComparer.OrdinalIgnoreCase);

    public static void Publish(LumuiLiveCardData card)
    {
        if (String.IsNullOrWhiteSpace(card.AppId)) return;
        lock (Sync)
        {
            Cards[card.AppId.Trim()] = card;
        }
    }

    public static LumuiLiveCardData? Get(String appId)
    {
        if (String.IsNullOrWhiteSpace(appId)) return null;
        lock (Sync)
        {
            return Cards.TryGetValue(appId.Trim(), out LumuiLiveCardData? card) ? card : null;
        }
    }

    public static IReadOnlyList<LumuiLiveCardData> GetAll()
    {
        lock (Sync)
        {
            return [.. Cards.Values];
        }
    }
}
