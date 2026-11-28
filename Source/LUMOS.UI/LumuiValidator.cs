using System.Text.RegularExpressions;

namespace LUMOS.UI;

public sealed record LumuiValidationIssue(
    String Path,
    String Severity,
    String Message);

public sealed record LumuiValidationResult(
    Boolean IsValid,
    IReadOnlyList<LumuiValidationIssue> Issues);

public static partial class LumuiValidator
{
    private const Int32 MaxPages = 50;
    private const Int32 MaxRegionsPerPage = 20;
    private const Int32 MaxItemsPerRegion = 500;
    private const Int32 MaxComponentDepth = 16;

    private static readonly HashSet<String> RegisteredComponentKinds = new(StringComparer.Ordinal)
    {
        "page", "section", "form", "list", "optionBar", "grid", "table", "tree", "tabs",
        "toolbar", "menu", "breadcrumb", "text", "valueDisplay", "richText", "codeBlock",
        "link", "quote", "image", "figure", "imageCollection", "icon", "badge", "status",
        "chart", "button", "toggle", "checkOption", "imageOption", "detailOption", "checkBox",
        "radioGroup", "choice", "multiSelect", "comboBox", "slider", "stepper", "rating",
        "textField", "textArea", "passwordField", "searchField", "numberField", "dateField",
        "timeField", "dateTimeField", "dateRangeField", "colorField", "otpField", "progress",
        "meter", "activity", "alert", "toast", "error", "emptyState", "audio", "audioPlayer",
        "video", "videoPlayer", "calendar", "mediaPicker", "map", "navigation", "locationPicker",
        "dialer", "contactPicker", "filePicker", "dialog", "notification", "graphic", "clock",
        "preview"
    };

    private static readonly HashSet<String> ValidRegionKinds = new(StringComparer.Ordinal)
    {
        "section", "form", "list", "grid", "table", "tree", "tabs", "toolbar", "menu", "media", "map"
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdRegex();

    public static LumuiValidationResult Validate(LumuiSurfaceDocument surface)
    {
        List<LumuiValidationIssue> issues = [];

        if (!String.Equals(surface.LumuiSurface, "1.0", StringComparison.Ordinal))
        {
            issues.Add(new LumuiValidationIssue("$.lumui_surface", "error", $"Unsupported LUMUI surface version '{surface.LumuiSurface}'. Expected '1.0'."));
        }

        if (String.IsNullOrWhiteSpace(surface.AppId) || !ValidIdRegex().IsMatch(surface.AppId))
        {
            issues.Add(new LumuiValidationIssue("$.app_id", "error", "Invalid or missing app_id."));
        }

        if (String.IsNullOrWhiteSpace(surface.SurfaceId) || !ValidIdRegex().IsMatch(surface.SurfaceId))
        {
            issues.Add(new LumuiValidationIssue("$.surface_id", "error", "Invalid or missing surface_id."));
        }

        if (surface.Revision < 1)
        {
            issues.Add(new LumuiValidationIssue("$.revision", "error", "Surface revision must be >= 1."));
        }

        if (surface.Pages.Count == 0 || surface.Pages.Count > MaxPages)
        {
            issues.Add(new LumuiValidationIssue("$.pages", "error", $"Surface must define between 1 and {MaxPages} pages."));
        }

        HashSet<String> pageIds = new(StringComparer.Ordinal);
        HashSet<String> componentIds = new(StringComparer.Ordinal);

        for (Int32 p = 0; p < surface.Pages.Count; p++)
        {
            LumuiPage page = surface.Pages[p];
            String pagePath = $"$.pages[{p}]";
            if (String.IsNullOrWhiteSpace(page.Id) || !ValidIdRegex().IsMatch(page.Id))
            {
                issues.Add(new LumuiValidationIssue($"{pagePath}.id", "error", "Invalid page ID."));
            }
            else if (!pageIds.Add(page.Id))
            {
                issues.Add(new LumuiValidationIssue($"{pagePath}.id", "error", $"Duplicate page ID '{page.Id}'."));
            }

            if (page.Regions.Count > MaxRegionsPerPage)
            {
                issues.Add(new LumuiValidationIssue($"{pagePath}.regions", "error", $"Page '{page.Id}' exceeds {MaxRegionsPerPage} regions."));
            }

            if (!String.IsNullOrEmpty(page.PrimaryAction) && !surface.Actions.ContainsKey(page.PrimaryAction))
            {
                issues.Add(new LumuiValidationIssue($"{pagePath}.primary_action", "error", $"Unknown primary_action '{page.PrimaryAction}'."));
            }

            for (Int32 r = 0; r < page.Regions.Count; r++)
            {
                LumuiRegion region = page.Regions[r];
                String regionPath = $"{pagePath}.regions[{r}]";
                if (!ValidRegionKinds.Contains(region.Kind))
                {
                    issues.Add(new LumuiValidationIssue($"{regionPath}.kind", "error", $"Invalid region kind '{region.Kind}'."));
                }

                if (region.Items.Count > MaxItemsPerRegion)
                {
                    issues.Add(new LumuiValidationIssue($"{regionPath}.items", "error", $"Region '{region.Id}' exceeds {MaxItemsPerRegion} items."));
                }

                for (Int32 c = 0; c < region.Items.Count; c++)
                {
                    ValidateComponent(region.Items[c], $"{regionPath}.items[{c}]", surface, componentIds, issues, 0);
                }
            }
        }

        if (!String.IsNullOrEmpty(surface.RequestedPageId) && !pageIds.Contains(surface.RequestedPageId))
        {
            issues.Add(new LumuiValidationIssue("$.requested_page_id", "error", $"Requested page '{surface.RequestedPageId}' does not exist."));
        }

        Boolean hasError = issues.Any(static issue => String.Equals(issue.Severity, "error", StringComparison.Ordinal));
        return new LumuiValidationResult(!hasError, issues);
    }

    private static void ValidateComponent(
        LumuiComponent component,
        String path,
        LumuiSurfaceDocument surface,
        HashSet<String> componentIds,
        List<LumuiValidationIssue> issues,
        Int32 depth)
    {
        if (depth > MaxComponentDepth)
        {
            issues.Add(new LumuiValidationIssue(path, "error", $"Component nesting exceeds max depth {MaxComponentDepth}."));
            return;
        }

        if (String.IsNullOrWhiteSpace(component.Id) || !ValidIdRegex().IsMatch(component.Id))
        {
            issues.Add(new LumuiValidationIssue($"{path}.id", "error", "Invalid component ID."));
        }
        else if (!componentIds.Add(component.Id))
        {
            issues.Add(new LumuiValidationIssue($"{path}.id", "error", $"Duplicate component ID '{component.Id}'."));
        }

        if (!RegisteredComponentKinds.Contains(component.Kind))
        {
            String severity = component.Required ? "error" : "warning";
            issues.Add(new LumuiValidationIssue($"{path}.kind", severity, $"Unregistered component kind '{component.Kind}'."));
        }

        if (!String.IsNullOrEmpty(component.ActionId) && !surface.Actions.ContainsKey(component.ActionId))
        {
            issues.Add(new LumuiValidationIssue($"{path}.action_id", "error", $"Component '{component.Id}' references unknown action '{component.ActionId}'."));
        }

        if (component.PreviewContent is not null)
        {
            ValidateComponent(component.PreviewContent, $"{path}.preview_content", surface, componentIds, issues, depth + 1);
        }

        if (component.Items is not null)
        {
            for (Int32 i = 0; i < component.Items.Count; i++)
            {
                ValidateComponent(component.Items[i], $"{path}.items[{i}]", surface, componentIds, issues, depth + 1);
            }
        }
    }
}
