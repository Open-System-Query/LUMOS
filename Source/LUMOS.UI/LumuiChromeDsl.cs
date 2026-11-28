using System.Globalization;
using System.Text.Json.Serialization;

namespace LUMOS.UI;

/// <summary>
/// Canonical LUMUI typography casing helpers enforcing the LUMOS OS visual contract:
/// - Sentence case everywhere for titles, headers, list rows, context menus, buttons, and bottom app bar labels.
/// - Tracked micro-UPPERCASE strictly for tiny 10-11pt section eyebrows.
/// </summary>
public static class LumuiText
{
    /// <summary>
    /// Formats a tiny section eyebrow kicker in tracked micro-UPPERCASE (e.g., "SETTINGS", "THE WEEKEND EDITION").
    /// </summary>
    public static String Eyebrow(String? text)
    {
        return String.IsNullOrWhiteSpace(text) ? String.Empty : text.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Normalizes chrome labels to clean Sentence case without mangling proper nouns or acronyms.
    /// </summary>
    public static String Sentence(String? text)
    {
        if (String.IsNullOrWhiteSpace(text))
        {
            return String.Empty;
        }

        String trimmed = text.Trim();
        if (trimmed.Length == 1)
        {
            return trimmed.ToUpperInvariant();
        }

        return Char.ToUpper(trimmed[0], CultureInfo.InvariantCulture) + trimmed[1..];
    }
}

/// <summary>
/// Declarative top-right circular header action button in the LUMUI chrome DSL.
/// All LUMOS screens render these with identical radius, stroke, right margin, Y alignment, and spacing.
/// </summary>
public sealed record LumuiHeaderButtonSpec(
    [property: JsonPropertyName("id")] String Id,
    [property: JsonPropertyName("glyph")] Int32 Glyph,
    [property: JsonPropertyName("label")] String Label,
    [property: JsonPropertyName("enabled")] Boolean Enabled = true);

/// <summary>
/// Declarative page header specification (eyebrow + editorial title + aligned top-right circular buttons).
/// </summary>
public sealed record LumuiHeaderSpec(
    [property: JsonPropertyName("eyebrow")] String Eyebrow,
    [property: JsonPropertyName("title")] String Title,
    [property: JsonPropertyName("buttons")] IReadOnlyList<LumuiHeaderButtonSpec> Buttons);

/// <summary>
/// Declarative monochrome icon button for the LUMUI bottom Application Bar.
/// Buttons in the bottom bar are strictly monochrome by design contract (no colored circles).
/// </summary>
public sealed record LumuiAppBarActionSpec(
    [property: JsonPropertyName("id")] String Id,
    [property: JsonPropertyName("glyph")] Int32 Glyph,
    [property: JsonPropertyName("label")] String Label,
    [property: JsonPropertyName("active")] Boolean IsActive = false,
    [property: JsonPropertyName("enabled")] Boolean Enabled = true);

/// <summary>
/// Declarative text menu item shown inside the LUMUI Application Bar slide-up overflow drawer (...).
/// </summary>
public sealed record LumuiAppBarMenuItemSpec(
    [property: JsonPropertyName("id")] String Id,
    [property: JsonPropertyName("label")] String Label,
    [property: JsonPropertyName("glyph")] Int32 Glyph = 0,
    [property: JsonPropertyName("detail")] String? Detail = null,
    [property: JsonPropertyName("enabled")] Boolean Enabled = true);

/// <summary>
/// Declarative LUMUI Application Bar specification. Apps author this DSL and LUMOS renders it
/// consistently in the thumb zone at the bottom of the display (monochrome icons + optional ... menu).
/// </summary>
public sealed record LumuiAppBarSpec(
    [property: JsonPropertyName("actions")] IReadOnlyList<LumuiAppBarActionSpec> Actions,
    [property: JsonPropertyName("menu_items")] IReadOnlyList<LumuiAppBarMenuItemSpec>? MenuItems = null);

/// <summary>
/// Declarative long-press floating context menu item.
/// </summary>
public sealed record LumuiContextMenuItemSpec(
    [property: JsonPropertyName("id")] String Id,
    [property: JsonPropertyName("label")] String Label,
    [property: JsonPropertyName("glyph")] Int32 Glyph = 0,
    [property: JsonPropertyName("enabled")] Boolean Enabled = true);

/// <summary>
/// Declarative long-press context menu specification rendered universally by LUMUI.
/// </summary>
public sealed record LumuiContextMenuSpec(
    [property: JsonPropertyName("title")] String? Title,
    [property: JsonPropertyName("anchor_y")] Int32 AnchorY,
    [property: JsonPropertyName("items")] IReadOnlyList<LumuiContextMenuItemSpec> Items);
