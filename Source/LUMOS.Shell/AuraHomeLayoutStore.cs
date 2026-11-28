using System.Globalization;
using System.Text;
using LUMOS.Sdk;

namespace LUMOS.Shell;

internal sealed record AuraHomeItem(
    String AppId,
    Int32 Page,
    Int32 Col,
    Int32 Row,
    Int32 ColSpan,
    Int32 RowSpan,
    Boolean IsWidget);

/// <summary>
/// Persistent multi-page sparse 4x5 Home launcher grid for the Aura presentation
/// (/data/lumos/aura_layout_v2.cfg). Treats app shortcuts (1x1) and unified LUMUI live widgets
/// (2x1 or 4x1) as first-class movable, swappable, resizable, and removable grid items.
/// </summary>
internal sealed class AuraHomeLayoutStore
{
    private const String ConfigPath = "/data/lumos/aura_layout_v2.cfg";
    public const Int32 GridCols = 4;
    public const Int32 GridRows = 5;
    public const Int32 MaxPages = 4;

    private readonly List<AuraHomeItem> _items = [];

    public AuraHomeLayoutStore()
    {
        ResetToDefaults(save: false);
    }

    public Int32 PageCount
    {
        get
        {
            Int32 maxPage = 1;
            for (Int32 i = 0; i < _items.Count; i++)
            {
                if (_items[i].Page > maxPage) maxPage = _items[i].Page;
            }

            return Math.Clamp(maxPage + 1, 2, MaxPages);
        }
    }

    public IReadOnlyList<AuraHomeItem> AllItems => _items;

    public void Load()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                ResetToDefaults(save: false);
                return;
            }

            List<AuraHomeItem> parsed = [];
            foreach (String raw in File.ReadAllLines(ConfigPath, Encoding.UTF8))
            {
                String line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (!line.StartsWith("item=", StringComparison.OrdinalIgnoreCase)) continue;
                String[] p = line[5..].Split(',', StringSplitOptions.TrimEntries);
                if (p.Length < 7) continue;
                if (!Int32.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 page)) continue;
                if (!Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 col)) continue;
                if (!Int32.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 row)) continue;
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 colSpan)) continue;
                if (!Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 rowSpan)) continue;
                Boolean isWidget = String.Equals(p[5], "W", StringComparison.OrdinalIgnoreCase);
                String appId = p[6].ToLowerInvariant();
                if (String.IsNullOrEmpty(appId)) continue;

                page = Math.Clamp(page, 0, MaxPages - 1);
                colSpan = isWidget ? Math.Clamp(colSpan, 2, GridCols) : 1;
                rowSpan = 1;
                col = Math.Clamp(col, 0, GridCols - colSpan);
                row = Math.Clamp(row, 0, GridRows - rowSpan);

                parsed.Add(new AuraHomeItem(appId, page, col, row, colSpan, rowSpan, isWidget));
            }

            if (parsed.Count == 0)
            {
                ResetToDefaults(save: false);
                return;
            }

            _items.Clear();
            _items.AddRange(parsed);
        }
        catch
        {
            ResetToDefaults(save: false);
        }
    }

    public void Save()
    {
        try
        {
            String? dir = Path.GetDirectoryName(ConfigPath);
            if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            StringBuilder sb = new();
            sb.AppendLine("# LUMOS Aura Home sparse 4x5 layout (page,col,row,colSpan,rowSpan,W|I,appId)");
            for (Int32 i = 0; i < _items.Count; i++)
            {
                AuraHomeItem it = _items[i];
                sb.Append("item=")
                  .Append(it.Page).Append(',')
                  .Append(it.Col).Append(',')
                  .Append(it.Row).Append(',')
                  .Append(it.ColSpan).Append(',')
                  .Append(it.RowSpan).Append(',')
                  .Append(it.IsWidget ? 'W' : 'I').Append(',')
                  .AppendLine(it.AppId);
            }

            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
        }
    }

    public void ResetToDefaults(Boolean save = true)
    {
        _items.Clear();

        // Page 0: Signature Aura layout — Media & Weather unified LUMUI live widgets at rows 0-1,
        // open breathing room on row 2, and 8 core tactile shortcuts on rows 3-4.
        _items.Add(new AuraHomeItem("video", 0, 0, 0, 4, 1, IsWidget: true));
        _items.Add(new AuraHomeItem("weather", 0, 0, 1, 4, 1, IsWidget: true));
        String[] p0Row3 = ["photos", "music", "calendar", "notes"];
        String[] p0Row4 = ["messenger", "maps", "camera", "settings"];
        for (Int32 c = 0; c < p0Row3.Length; c++) _items.Add(new AuraHomeItem(p0Row3[c], 0, c, 3, 1, 1, IsWidget: false));
        for (Int32 c = 0; c < p0Row4.Length; c++) _items.Add(new AuraHomeItem(p0Row4[c], 0, c, 4, 1, 1, IsWidget: false));

        // Page 1: Unified LUMUI Calendar live widget at row 0 + remaining core apps on rows 1-3
        _items.Add(new AuraHomeItem("calendar", 1, 0, 0, 4, 1, IsWidget: true));
        String[] p1Apps = ["browser", "files", "weather", "video", "clock", "calculator", "compass", "tasks", "people", "radio", "recorder", "terminal"];
        for (Int32 i = 0; i < p1Apps.Length; i++)
        {
            Int32 col = i % GridCols;
            Int32 row = 1 + (i / GridCols);
            if (row < GridRows)
            {
                _items.Add(new AuraHomeItem(p1Apps[i], 1, col, row, 1, 1, IsWidget: false));
            }
        }

        if (save) Save();
    }

    public List<AuraHomeItem> GetItemsOnPage(Int32 pageIdx, IReadOnlyList<InstalledAppDescriptor> installed)
    {
        List<AuraHomeItem> result = [];
        for (Int32 i = 0; i < _items.Count; i++)
        {
            AuraHomeItem it = _items[i];
            if (it.Page == pageIdx && IsInstalled(it.AppId, installed))
            {
                result.Add(it);
            }
        }

        return result;
    }

    public Boolean ContainsApp(String appId)
    {
        for (Int32 i = 0; i < _items.Count; i++)
        {
            if (!_items[i].IsWidget && String.Equals(_items[i].AppId, appId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public Boolean PinApp(String appId, Int32 preferredPage = 0)
    {
        if (String.IsNullOrWhiteSpace(appId)) return false;
        String norm = appId.Trim().ToLowerInvariant();
        if (ContainsApp(norm)) return false;

        if (TryFindFreeSlot(Math.Clamp(preferredPage, 0, MaxPages - 1), 1, 1, ignore: null, out Int32 p, out Int32 c, out Int32 r))
        {
            _items.Add(new AuraHomeItem(norm, p, c, r, 1, 1, IsWidget: false));
            Save();
            return true;
        }

        return false;
    }

    public Boolean AddWidget(String appId, Int32 preferredPage, Int32 colSpan = 4, Boolean save = true)
    {
        if (String.IsNullOrWhiteSpace(appId)) return false;
        String norm = appId.Trim().ToLowerInvariant();
        Int32 span = Math.Clamp(colSpan, 2, GridCols);
        Int32 startPage = Math.Clamp(preferredPage, 0, MaxPages - 1);

        if (TryFindFreeSlot(startPage, span, 1, ignore: null, out Int32 p, out Int32 c, out Int32 r))
        {
            _items.Add(new AuraHomeItem(norm, p, c, r, span, 1, IsWidget: true));
            if (save) Save();
            return true;
        }

        // Fall back to 2x1 half-width if 4x1 row wasn't empty on any page
        if (span > 2 && TryFindFreeSlot(startPage, 2, 1, ignore: null, out p, out c, out r))
        {
            _items.Add(new AuraHomeItem(norm, p, c, r, 2, 1, IsWidget: true));
            if (save) Save();
            return true;
        }

        return false;
    }

    public Boolean RemoveItem(AuraHomeItem target, Boolean save = true)
    {
        Int32 idx = _items.IndexOf(target);
        if (idx < 0) return false;
        _items.RemoveAt(idx);
        if (save) Save();
        return true;
    }

    public Boolean Unpin(String appId)
    {
        Boolean removed = false;
        for (Int32 i = _items.Count - 1; i >= 0; i--)
        {
            if (!_items[i].IsWidget && String.Equals(_items[i].AppId, appId, StringComparison.OrdinalIgnoreCase))
            {
                _items.RemoveAt(i);
                removed = true;
            }
        }

        if (removed) Save();
        return removed;
    }

    public Boolean ToggleWidgetWidth(AuraHomeItem target, Boolean save = true)
    {
        Int32 idx = _items.IndexOf(target);
        if (idx < 0 || !target.IsWidget) return false;

        Int32 nextSpan = target.ColSpan >= GridCols ? 2 : GridCols;
        Int32 nextCol = Math.Clamp(target.Col, 0, GridCols - nextSpan);
        if (IsAreaFree(target.Page, nextCol, target.Row, nextSpan, target.RowSpan, ignore: target))
        {
            _items[idx] = target with { Col = nextCol, ColSpan = nextSpan };
            if (save) Save();
            return true;
        }

        if (TryFindFreeSlotOnPage(target.Page, nextSpan, target.RowSpan, ignore: target, out Int32 fc, out Int32 fr))
        {
            _items[idx] = target with { Col = fc, Row = fr, ColSpan = nextSpan };
            if (save) Save();
            return true;
        }

        return false;
    }

    public Boolean MoveItemToNextPage(AuraHomeItem target, Boolean save = true)
    {
        Int32 nextPage = (target.Page + 1) % Math.Min(MaxPages, Math.Max(2, PageCount + (PageCount < MaxPages ? 1 : 0)));
        if (TryFindFreeSlotOnPage(nextPage, target.ColSpan, target.RowSpan, ignore: target, out Int32 fc, out Int32 fr))
        {
            return MoveOrSwap(target, nextPage, fc, fr, save);
        }

        return false;
    }

    /// <summary>
    /// Moves an icon or widget to the requested sparse (page, col, row) cell.
    /// - If target cells are empty: places directly at that exact coordinate.
    /// - If target overlaps a single compatible item (e.g. 1x1 icon onto 1x1 icon, or same-size widget onto widget): swaps cleanly.
    /// - If target overlaps other items: nudges displaced items to nearest free cells on the page (or aborts safely if full).
    /// </summary>
    public Boolean MoveOrSwap(AuraHomeItem target, Int32 targetPage, Int32 targetCol, Int32 targetRow, Boolean save = true)
    {
        Int32 idx = _items.IndexOf(target);
        if (idx < 0) return false;

        Int32 tp = Math.Clamp(targetPage, 0, MaxPages - 1);
        Int32 tc = Math.Clamp(targetCol, 0, GridCols - target.ColSpan);
        Int32 tr = Math.Clamp(targetRow, 0, GridRows - target.RowSpan);
        if (tp == target.Page && tc == target.Col && tr == target.Row) return false;

        List<Int32> colliding = [];
        for (Int32 i = 0; i < _items.Count; i++)
        {
            if (i == idx) continue;
            if (Overlaps(_items[i], tp, tc, tr, target.ColSpan, target.RowSpan))
            {
                colliding.Add(i);
            }
        }

        // Case 1: Empty destination -> direct exact drop!
        if (colliding.Count == 0)
        {
            _items[idx] = target with { Page = tp, Col = tc, Row = tr };
            if (save) Save();
            return true;
        }

        // Case 2: Single exact-size collision -> clean 1-for-1 swap!
        if (colliding.Count == 1)
        {
            Int32 otherIdx = colliding[0];
            AuraHomeItem other = _items[otherIdx];
            if (other.ColSpan == target.ColSpan && other.RowSpan == target.RowSpan)
            {
                _items[idx] = target with { Page = tp, Col = tc, Row = tr };
                _items[otherIdx] = other with { Page = target.Page, Col = target.Col, Row = target.Row };
                if (save) Save();
                return true;
            }
        }

        // Case 3: Multi-item / mixed-size collision -> place target at (tp, tc, tr) and nudge displaced items to nearest open cells
        List<AuraHomeItem> snapshot = [.. _items];
        AuraHomeItem moved = target with { Page = tp, Col = tc, Row = tr };
        _items[idx] = moved;

        Boolean allRelocated = true;
        foreach (Int32 cIdx in colliding)
        {
            AuraHomeItem displaced = _items[cIdx];
            if (TryFindNearestFreeSlotOnPage(tp, displaced.ColSpan, displaced.RowSpan, displaced.Col, displaced.Row, ignore: displaced, out Int32 nc, out Int32 nr))
            {
                _items[cIdx] = displaced with { Page = tp, Col = nc, Row = nr };
            }
            else if (TryFindFreeSlot(tp, displaced.ColSpan, displaced.RowSpan, ignore: displaced, out Int32 np, out nc, out nr))
            {
                _items[cIdx] = displaced with { Page = np, Col = nc, Row = nr };
            }
            else
            {
                allRelocated = false;
                break;
            }
        }

        if (!allRelocated)
        {
            _items.Clear();
            _items.AddRange(snapshot);
            return false;
        }

        if (save) Save();
        return true;
    }

    public Boolean IsAreaFree(Int32 page, Int32 col, Int32 row, Int32 colSpan, Int32 rowSpan, AuraHomeItem? ignore)
    {
        if (col < 0 || row < 0 || col + colSpan > GridCols || row + rowSpan > GridRows) return false;
        for (Int32 i = 0; i < _items.Count; i++)
        {
            AuraHomeItem it = _items[i];
            if (ReferenceEquals(it, ignore) || it == ignore) continue;
            if (Overlaps(it, page, col, row, colSpan, rowSpan)) return false;
        }

        return true;
    }

    private Boolean TryFindFreeSlot(Int32 startPage, Int32 colSpan, Int32 rowSpan, AuraHomeItem? ignore, out Int32 page, out Int32 col, out Int32 row)
    {
        for (Int32 offset = 0; offset < MaxPages; offset++)
        {
            Int32 p = (startPage + offset) % MaxPages;
            if (TryFindFreeSlotOnPage(p, colSpan, rowSpan, ignore, out col, out row))
            {
                page = p;
                return true;
            }
        }

        page = col = row = 0;
        return false;
    }

    private Boolean TryFindFreeSlotOnPage(Int32 page, Int32 colSpan, Int32 rowSpan, AuraHomeItem? ignore, out Int32 col, out Int32 row)
    {
        for (Int32 r = 0; r <= GridRows - rowSpan; r++)
        {
            for (Int32 c = 0; c <= GridCols - colSpan; c++)
            {
                if (IsAreaFree(page, c, r, colSpan, rowSpan, ignore))
                {
                    col = c;
                    row = r;
                    return true;
                }
            }
        }

        col = row = 0;
        return false;
    }

    private Boolean TryFindNearestFreeSlotOnPage(Int32 page, Int32 colSpan, Int32 rowSpan, Int32 prefCol, Int32 prefRow, AuraHomeItem? ignore, out Int32 bestCol, out Int32 bestRow)
    {
        Int32 bestDist = Int32.MaxValue;
        bestCol = 0;
        bestRow = 0;
        Boolean found = false;
        for (Int32 r = 0; r <= GridRows - rowSpan; r++)
        {
            for (Int32 c = 0; c <= GridCols - colSpan; c++)
            {
                if (!IsAreaFree(page, c, r, colSpan, rowSpan, ignore)) continue;
                Int32 d = Math.Abs(c - prefCol) + Math.Abs(r - prefRow);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestCol = c;
                    bestRow = r;
                    found = true;
                }
            }
        }

        return found;
    }

    private static Boolean Overlaps(AuraHomeItem it, Int32 page, Int32 col, Int32 row, Int32 colSpan, Int32 rowSpan)
    {
        if (it.Page != page) return false;
        return it.Col < col + colSpan &&
               it.Col + it.ColSpan > col &&
               it.Row < row + rowSpan &&
               it.Row + it.RowSpan > row;
    }

    private static Boolean IsInstalled(String appId, IReadOnlyList<InstalledAppDescriptor> installed)
    {
        if (String.Equals(appId, "settings", StringComparison.OrdinalIgnoreCase)) return true;
        for (Int32 i = 0; i < installed.Count; i++)
        {
            if (String.Equals(installed[i].Id, appId, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
