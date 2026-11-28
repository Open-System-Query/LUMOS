namespace LUMOS.UI;

public enum WpoAppearanceMode
{
    Dark = 0,
    Light = 1
}

public sealed record WpoAccentOption(
    String Id,
    String DisplayName,
    String SwatchHex,
    String DarkCanvasTop,
    String DarkCanvasBottom,
    String LightCanvasTop,
    String LightCanvasBottom,
    String ToneOneDark,
    String ToneTwoDark,
    String ToneThreeDark,
    String ToneFourDark,
    String ToneFiveDark,
    String ToneOneLight,
    String ToneTwoLight,
    String ToneThreeLight,
    String ToneFourLight,
    String ToneFiveLight,
    String HighlightDark,
    String HighlightLight);

public sealed record WpoThemePalette(
    String Id,
    String DisplayName,
    Boolean IsDark,
    Boolean IsHighContrast,
    String CanvasTop,
    String CanvasBottom,
    String SubtleSurface,
    String SubtleBorder,
    String PrimaryText,
    String SecondaryText,
    String MutedText,
    String Accent,
    String AccentTextOnFill,
    String ToneOne,
    String ToneTwo,
    String ToneThree,
    String ToneFour,
    String ToneFive,
    String ToneText,
    String ToneSubtext,
    String WarningAccent,
    String DangerAccent);

public sealed class LumuiViewerPreferences
{
    public WpoAppearanceMode Appearance { get; set; } = WpoAppearanceMode.Light;

    public String AccentId { get; set; } = WpoThemeCatalog.Cerise.Id;

    public String LanguageCode { get; set; } = "en";

    public Double TextScale { get; set; } = 1.0;

    public Boolean HighContrast { get; set; }

    public Boolean ReducedMotion { get; set; }

    public Boolean ScreenReaderEnabled { get; set; }

    public Boolean GuidedNavigationMode { get; set; }

    public Boolean SpokenFeedbackEnabled { get; set; } = true;

    public String RenderProfile { get; set; } = "smartphone.portrait.default";

    public WpoThemePalette ResolveActivePalette()
    {
        return WpoThemeCatalog.Resolve(Appearance, AccentId, HighContrast);
    }
}

public static class WpoThemeCatalog
{
    // Original 20-color Mosaic accent palette (contributed by the Mosaic presentation pack + optional 21st OEM slot)
    public static WpoAccentOption Cerise { get; } = CreateAccent("cerise", "Cerise", "#D10878");
    public static WpoAccentOption Skyline { get; } = CreateAccent("skyline", "Skyline", "#1F9AD9");
    public static WpoAccentOption Sapphire { get; } = CreateAccent("sapphire", "Sapphire", "#0B58E4");
    public static WpoAccentOption Lagoon { get; } = CreateAccent("lagoon", "Lagoon", "#07A3A1");
    public static WpoAccentOption Clover { get; } = CreateAccent("clover", "Clover", "#098412");
    public static WpoAccentOption Meadow { get; } = CreateAccent("meadow", "Meadow", "#3A943B");
    public static WpoAccentOption Chartreuse { get; } = CreateAccent("chartreuse", "Chartreuse", "#84B82C");
    public static WpoAccentOption Marigold { get; } = CreateAccent("marigold", "Marigold", "#E89112");
    public static WpoAccentOption Tangerine { get; } = CreateAccent("tangerine", "Tangerine", "#F16D0C");
    public static WpoAccentOption Vermilion { get; } = CreateAccent("vermilion", "Vermilion", "#DC1D0C");
    public static WpoAccentOption Garnet { get; } = CreateAccent("garnet", "Garnet", "#9C0A2E");
    public static WpoAccentOption Blossom { get; } = CreateAccent("blossom", "Blossom", "#DE74B2");
    public static WpoAccentOption Amethyst { get; } = CreateAccent("amethyst", "Amethyst", "#9812F2");
    public static WpoAccentOption Iris { get; } = CreateAccent("iris", "Iris", "#6410F2");
    public static WpoAccentOption Ochre { get; } = CreateAccent("ochre", "Ochre", "#CF870A");
    public static WpoAccentOption Chestnut { get; } = CreateAccent("chestnut", "Chestnut", "#91620C");
    public static WpoAccentOption Terracotta { get; } = CreateAccent("terracotta", "Terracotta", "#995534");
    public static WpoAccentOption Sage { get; } = CreateAccent("sage", "Sage", "#688261");
    public static WpoAccentOption Heather { get; } = CreateAccent("heather", "Heather", "#725E86");
    public static WpoAccentOption Slate { get; } = CreateAccent("slate", "Slate", "#5F7284");

    // Neutral monochrome fallback used when the active presentation pack opts out of accent colors
    public static WpoAccentOption NeutralMonochrome { get; } = CreateAccent("neutral", "Neutral", "#4A5668");

    private static WpoAccentOption? _oemCustomAccent;
    private static WpoAccentOption[] _accentsCache = BuildAccentArray(null);

    static WpoThemeCatalog()
    {
        LumosPresentationRegistry.ActivePackChanged += RefreshFromActivePresentation;
    }

    public static void RefreshFromActivePresentation()
    {
        _accentsCache = BuildAccentArray(_oemCustomAccent);
    }

    private static WpoAccentOption[] BuildAccentArray(WpoAccentOption? oemAccent)
    {
        IReadOnlyList<LumosAccentSwatch>? packPalette = LumosPresentationRegistry.Current.Pack.AccentPalette;
        if (packPalette is null || packPalette.Count == 0)
        {
            return [];
        }

        Int32 extra = oemAccent is not null ? 1 : 0;
        WpoAccentOption[] arr = new WpoAccentOption[packPalette.Count + extra];
        for (Int32 i = 0; i < packPalette.Count; i++)
        {
            LumosAccentSwatch sw = packPalette[i];
            arr[i] = CreateAccent(sw.Id, sw.DisplayName, sw.Hex);
        }

        if (oemAccent is not null)
        {
            arr[^1] = oemAccent;
        }

        return arr;
    }

    /// <summary>
    /// Registers an optional OEM / operator custom accent color in an additional palette slot
    /// whenever the active presentation supports accent colors.
    /// </summary>
    public static void RegisterOemAccent(String? id, String? displayName, String? swatchHex)
    {
        if (String.IsNullOrWhiteSpace(id) || String.IsNullOrWhiteSpace(displayName) || String.IsNullOrWhiteSpace(swatchHex))
        {
            _oemCustomAccent = null;
            _accentsCache = BuildAccentArray(null);
            return;
        }

        _oemCustomAccent = CreateAccent(id.Trim().ToLowerInvariant(), displayName.Trim(), swatchHex.Trim());
        _accentsCache = BuildAccentArray(_oemCustomAccent);
    }

    public static WpoAccentOption? OemAccent => _oemCustomAccent;

    public static Boolean ActivePresentationUsesAccents => _accentsCache.Length > 0;

    public static WpoAccentOption CreateAccent(String id, String displayName, String swatchHex)
    {
        return new WpoAccentOption(
            Id: id,
            DisplayName: displayName,
            SwatchHex: swatchHex,
            DarkCanvasTop: "#0B0D12",
            DarkCanvasBottom: "#0B0D12",
            LightCanvasTop: "#F4F2EC",
            LightCanvasBottom: "#F4F2EC",
            ToneOneDark: swatchHex,
            ToneTwoDark: ScaleHex(swatchHex, 0.82),
            ToneThreeDark: ScaleHex(swatchHex, 0.66),
            ToneFourDark: ScaleHex(swatchHex, 0.50),
            ToneFiveDark: ScaleHex(swatchHex, 0.36),
            ToneOneLight: swatchHex,
            ToneTwoLight: ScaleHex(swatchHex, 0.84),
            ToneThreeLight: BlendToWhiteHex(swatchHex, 0.14),
            ToneFourLight: BlendToWhiteHex(swatchHex, 0.28),
            ToneFiveLight: BlendToWhiteHex(swatchHex, 0.42),
            HighlightDark: swatchHex,
            HighlightLight: swatchHex);
    }

    private static String ScaleHex(String hex, Double factor)
    {
        (Int32 r, Int32 g, Int32 b) = ParseRgb(hex);
        Int32 nr = Math.Clamp((Int32)Math.Round(r * factor), 0, 255);
        Int32 ng = Math.Clamp((Int32)Math.Round(g * factor), 0, 255);
        Int32 nb = Math.Clamp((Int32)Math.Round(b * factor), 0, 255);
        return $"#{nr:X2}{ng:X2}{nb:X2}";
    }

    private static String BlendToWhiteHex(String hex, Double amount)
    {
        (Int32 r, Int32 g, Int32 b) = ParseRgb(hex);
        Int32 nr = Math.Clamp((Int32)Math.Round(r + ((255 - r) * amount)), 0, 255);
        Int32 ng = Math.Clamp((Int32)Math.Round(g + ((255 - g) * amount)), 0, 255);
        Int32 nb = Math.Clamp((Int32)Math.Round(b + ((255 - b) * amount)), 0, 255);
        return $"#{nr:X2}{ng:X2}{nb:X2}";
    }

    private static (Int32 R, Int32 G, Int32 B) ParseRgb(String hex)
    {
        String s = hex.TrimStart('#');
        if (s.Length != 6) return (0xD1, 0x08, 0x78);
        Int32 r = Convert.ToInt32(s[0..2], 16);
        Int32 g = Convert.ToInt32(s[2..4], 16);
        Int32 b = Convert.ToInt32(s[4..6], 16);
        return (r, g, b);
    }

    public static IReadOnlyList<WpoAccentOption> Accents => _accentsCache;

    public static WpoAccentOption FindAccent(String? id)
    {
        if (_accentsCache.Length == 0)
        {
            return NeutralMonochrome;
        }

        if (String.IsNullOrWhiteSpace(id)) return _accentsCache[0];
        String norm = NormalizeSavedAccentId(id);

        for (Int32 i = 0; i < _accentsCache.Length; i++)
        {
            if (String.Equals(_accentsCache[i].Id, norm, StringComparison.OrdinalIgnoreCase))
            {
                return _accentsCache[i];
            }
        }

        return _accentsCache[0];
    }

    private static String NormalizeSavedAccentId(String raw) => raw.Trim().ToLowerInvariant() switch
    {
        "cerise" or "magenta" or "rose" => "dragonfruit",
        "skyline" or "blue" or "cyan" => "huckleberry",
        "sapphire" or "cobalt" => "blueberry",
        "lagoon" or "teal" or "fjord" => "juniper",
        "clover" or "emerald" or "moss" => "lime",
        "meadow" or "green" => "apple",
        "chartreuse" => "kiwi",
        "marigold" or "amber" or "ochre" => "banana",
        "tangerine" or "orange" => "mango",
        "vermilion" or "red" => "strawberry",
        "garnet" or "crimson" => "cherry",
        "blossom" or "pink" => "raspberry",
        "amethyst" or "purple" => "plum",
        "iris" or "indigo" => "grape",
        "chestnut" or "brown" or "terracotta" or "sienna" => "coconut",
        "sage" or "olive" => "avocado",
        "heather" or "mauve" => "fig",
        "slate" or "steel" => "blackberry",
        String other => other
    };

    public static WpoThemePalette Resolve(WpoAppearanceMode appearance, String? accentId, Boolean highContrast)
    {
        if (highContrast)
        {
            return new WpoThemePalette(
                Id: "high-contrast",
                DisplayName: "High contrast",
                IsDark: true,
                IsHighContrast: true,
                CanvasTop: "#000000",
                CanvasBottom: "#000000",
                SubtleSurface: "#141414",
                SubtleBorder: "#FFFFFF",
                PrimaryText: "#FFFFFF",
                SecondaryText: "#FFE600",
                MutedText: "#CFCFCF",
                Accent: "#FFE600",
                AccentTextOnFill: "#000000",
                ToneOne: "#141414",
                ToneTwo: "#141414",
                ToneThree: "#141414",
                ToneFour: "#141414",
                ToneFive: "#141414",
                ToneText: "#FFFFFF",
                ToneSubtext: "#FFE600",
                WarningAccent: "#FFE600",
                DangerAccent: "#FF5C7A");
        }

        WpoAccentOption acc = FindAccent(accentId);
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        (Int32 ar, Int32 ag, Int32 ab) = ParseRgb(acc.HighlightDark);
        Single accLuma = ((0.299f * ar) + (0.587f * ag) + (0.114f * ab)) / 255.0f;
        String accentTextOnFill = accLuma > 0.62f ? "#12180E" : "#FFFFFF";

        if (appearance == WpoAppearanceMode.Light)
        {
            return new WpoThemePalette(
                Id: auraChrome ? $"aura-light-{acc.Id}" : $"light-{acc.Id}",
                DisplayName: $"Light, {acc.DisplayName}",
                IsDark: false,
                IsHighContrast: false,
                CanvasTop: auraChrome ? "#E5EBF2" : acc.LightCanvasTop,
                CanvasBottom: auraChrome ? "#DCE4EE" : acc.LightCanvasBottom,
                SubtleSurface: auraChrome ? "#F4F7FB" : "#EAE7DE",
                SubtleBorder: auraChrome ? "#D4DEE9" : "#DFDCD1",
                PrimaryText: auraChrome ? "#181E27" : "#14171F",
                SecondaryText: auraChrome ? "#515F70" : "#525866",
                MutedText: auraChrome ? "#7E8C9E" : "#8E94A2",
                Accent: acc.HighlightLight,
                AccentTextOnFill: accentTextOnFill,
                ToneOne: acc.ToneOneLight,
                ToneTwo: acc.ToneTwoLight,
                ToneThree: acc.ToneThreeLight,
                ToneFour: acc.ToneFourLight,
                ToneFive: acc.ToneFiveLight,
                ToneText: "#FFFFFF",
                ToneSubtext: "#E6EEF0",
                WarningAccent: "#D9822B",
                DangerAccent: "#C93B3B");
        }

        return new WpoThemePalette(
            Id: auraChrome ? $"aura-dark-{acc.Id}" : $"dark-{acc.Id}",
            DisplayName: $"Dark, {acc.DisplayName}",
            IsDark: true,
            IsHighContrast: false,
            CanvasTop: auraChrome ? "#14181F" : acc.DarkCanvasTop,
            CanvasBottom: auraChrome ? "#101319" : acc.DarkCanvasBottom,
            SubtleSurface: auraChrome ? "#222832" : "#181C26",
            SubtleBorder: auraChrome ? "#2E3644" : "#262C3A",
            PrimaryText: auraChrome ? "#F4F7FA" : "#FFFFFF",
            SecondaryText: auraChrome ? "#A2AEBC" : "#C5CBD8",
            MutedText: auraChrome ? "#768292" : "#8A92A3",
            Accent: acc.HighlightDark,
            AccentTextOnFill: accentTextOnFill,
            ToneOne: acc.ToneOneDark,
            ToneTwo: acc.ToneTwoDark,
            ToneThree: acc.ToneThreeDark,
            ToneFour: acc.ToneFourDark,
            ToneFive: acc.ToneFiveDark,
            ToneText: "#FFFFFF",
            ToneSubtext: "#E6EEF0",
            WarningAccent: "#E2953B",
            DangerAccent: "#DF5656");
    }
}
