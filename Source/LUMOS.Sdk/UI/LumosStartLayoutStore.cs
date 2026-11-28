using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LUMOS.Core;

namespace LUMOS.Sdk;

public enum StartTileSize
{
    Small = 0,  // 1x1 (1/4 of Medium)
    Medium = 1, // 2x2 (Music / Photos standard tile)
    Wide = 2,   // 4x2 (Full-width medium height)
    Hero = 3    // 4x4 (Full editorial top tile, e.g. Calendar / Today's Edition)
}

public sealed record StartTileEntry(
    String AppId,
    Int32 Col,
    Int32 Row,
    StartTileSize Size,
    Int32 Page = 0)
{
    public Int32 SpanCols => SpanColsFor(Size);
    public Int32 SpanRows => SpanRowsFor(Size);

    public static Int32 SpanColsFor(StartTileSize size) => size switch
    {
        StartTileSize.Small => 1,
        StartTileSize.Medium => 2,
        StartTileSize.Wide => 4,
        StartTileSize.Hero => 4,
        _ => 2
    };

    public static Int32 SpanRowsFor(StartTileSize size) => size switch
    {
        StartTileSize.Small => 1,
        StartTileSize.Medium => 2,
        StartTileSize.Wide => 2,
        StartTileSize.Hero => 4,
        _ => 2
    };
}

public readonly record struct StartTileRect(Int32 X, Int32 Y, Int32 W, Int32 H);

public sealed record PinnedWebSite(String AppId, String Title, String Url);

public sealed record CalendarMeeting(
    String DateKey,
    String Time,
    String Title,
    String Description,
    String Url);

/// <summary>
/// Shared persisted calendar meetings store (/data/lumos/calendar_events.cfg).
/// Format: DateKey|Time|Title|Description|Url (backwards-compatible with legacy DateKey|Title).
/// Powers both the Calendar app and the Calendar Start Screen live tile.
/// </summary>
public static class LumosCalendarStore
{
    public const String StorePath = "/data/lumos/calendar_events.cfg";

    public static List<CalendarMeeting> Load()
    {
        List<CalendarMeeting> list = [];
        Boolean fileExists = File.Exists(StorePath);
        if (fileExists)
        {
            try
            {
                String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String ln = lines[i];
                    if (String.IsNullOrWhiteSpace(ln)) continue;
                    String[] p = ln.Split('|');
                    if (p.Length >= 5)
                    {
                        String dk = p[0].Trim();
                        String title = p[2].Trim();
                        if (!String.IsNullOrEmpty(dk) && !String.IsNullOrEmpty(title))
                        {
                            list.Add(new CalendarMeeting(dk, p[1].Trim(), title, p[3].Trim(), p[4].Trim()));
                        }
                    }
                    else if (p.Length >= 2)
                    {
                        String dk = p[0].Trim();
                        String title = p[1].Trim();
                        if (!String.IsNullOrEmpty(dk) && !String.IsNullOrEmpty(title))
                        {
                            list.Add(new CalendarMeeting(dk, String.Empty, title, String.Empty, String.Empty));
                        }
                    }
                }
            }
            catch { }
        }
        else
        {
            // Seed one realistic upcoming meeting on first run so Calendar & Start tile show the layout immediately
            DateTime now = LumosClockSettings.GetLocalNow();
            Int32 nextHour = Math.Clamp(now.Hour + 1, 9, 20);
            String todayKey = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            list.Add(new CalendarMeeting(
                DateKey: todayKey,
                Time: $"{nextHour:D2}:00",
                Title: "Design Sync",
                Description: "Review LUMOS sprint & release checklist",
                Url: "https://github.com"));
        }

        SortMeetings(list);
        return list;
    }

    public static void Save(IReadOnlyList<CalendarMeeting> meetings)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            for (Int32 i = 0; i < meetings.Count; i++)
            {
                CalendarMeeting m = meetings[i];
                sb.Append(Sanitize(m.DateKey)).Append('|')
                  .Append(Sanitize(m.Time)).Append('|')
                  .Append(Sanitize(m.Title)).Append('|')
                  .Append(Sanitize(m.Description)).Append('|')
                  .Append(Sanitize(m.Url)).Append('\n');
            }

            File.WriteAllText(StorePath, sb.ToString());
        }
        catch { }
    }

    /// <summary>
    /// Returns the first upcoming meeting for today (time &gt;= now), falling back to today's first meeting
    /// if all today's meetings have passed, or the next upcoming future-day meeting.
    /// </summary>
    public static CalendarMeeting? GetFirstUpcomingForTodayOrNext(DateTime now)
    {
        List<CalendarMeeting> all = Load();
        if (all.Count == 0) return null;

        String todayKey = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Int32 nowMin = (now.Hour * 60) + now.Minute;

        CalendarMeeting? firstTodayUpcoming = null;
        CalendarMeeting? firstTodayAny = null;
        CalendarMeeting? firstFuture = null;

        for (Int32 i = 0; i < all.Count; i++)
        {
            CalendarMeeting m = all[i];
            Int32 cmp = String.CompareOrdinal(m.DateKey, todayKey);
            if (cmp == 0)
            {
                firstTodayAny ??= m;
                Int32 mMin = ParseMinutesOrDefault(m.Time, 24 * 60);
                if (mMin >= nowMin && firstTodayUpcoming is null)
                {
                    firstTodayUpcoming = m;
                }
            }
            else if (cmp > 0 && firstFuture is null)
            {
                firstFuture = m;
            }
        }

        return firstTodayUpcoming ?? firstFuture ?? firstTodayAny;
    }

    public static void SortMeetings(List<CalendarMeeting> list)
    {
        list.Sort((a, b) =>
        {
            Int32 d = String.CompareOrdinal(a.DateKey, b.DateKey);
            if (d != 0) return d;
            return ParseMinutesOrDefault(a.Time, -1).CompareTo(ParseMinutesOrDefault(b.Time, -1));
        });
    }

    public static Int32 ParseMinutesOrDefault(String time, Int32 fallback)
    {
        if (String.IsNullOrWhiteSpace(time)) return fallback;
        String[] parts = time.Trim().Split(':');
        if (parts.Length >= 2 &&
            Int32.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 hh) &&
            Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 mm) &&
            hh >= 0 && hh <= 23 && mm >= 0 && mm <= 59)
        {
            return (hh * 60) + mm;
        }

        return fallback;
    }

    private static String Sanitize(String? s) =>
        String.IsNullOrWhiteSpace(s) ? String.Empty : s.Trim().Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ');
}

public sealed record StartTilePrefs(
    String AppId,
    Int32 CycleSeconds,
    List<String> PhotoPaths,
    String WebUrl = "",
    Int32 WebRefreshSeconds = 0);

public readonly record struct AvailableTilePhoto(String Label, String Path);

/// <summary>
/// Persisted per-tile background photo(s), slideshow cycle, and live web-monitor settings (/data/lumos/tile_prefs.cfg).
/// Format: appId|cycleSec|path1;path2;...|webUrl|webRefreshSec
/// </summary>
public static class LumosTilePrefsStore
{
    public const String StorePath = "/data/lumos/tile_prefs.cfg";
    public static readonly Int32[] CycleOptionsSeconds = [0, 15, 30, 60, 300, 900, 3600];
    public static readonly Int32[] WebRefreshOptionsSeconds = [0, 60, 300, 900, 1800, 3600];

    private static readonly Object Sync = new();
    private static Dictionary<String, StartTilePrefs> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _lastWriteUtc = DateTime.MinValue;

    public static String FormatCycleLabel(Int32 seconds) => seconds switch
    {
        <= 0 => "Off",
        < 60 => $"{seconds}s",
        < 3600 => $"{seconds / 60}m",
        _ => $"{seconds / 3600}h"
    };

    public static Boolean IsWebMonitorCapable(String appId) =>
        appId.Equals("browser", StringComparison.OrdinalIgnoreCase) ||
        appId.StartsWith("site:", StringComparison.OrdinalIgnoreCase);

    public static String GetWebTileImagePath(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        if (norm.Equals("browser", StringComparison.Ordinal))
        {
            return "/data/lumos/browser_tile_preview.png";
        }

        String safe = SanitizeFileToken(norm);
        return $"/data/lumos/web_tile_{safe}.png";
    }

    public static String GetWebTileMetaPath(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        if (norm.Equals("browser", StringComparison.Ordinal))
        {
            return "/data/lumos/browser_tile_meta.cfg";
        }

        String safe = SanitizeFileToken(norm);
        return $"/data/lumos/web_tile_{safe}.cfg";
    }

    private static String SanitizeFileToken(String raw)
    {
        StringBuilder sb = new(raw.Length);
        for (Int32 i = 0; i < raw.Length; i++)
        {
            Char c = raw[i];
            sb.Append(Char.IsLetterOrDigit(c) ? c : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "tile";
    }

    public static StartTilePrefs? Get(String appId)
    {
        lock (Sync)
        {
            ReloadLocked();
            if (_cache.TryGetValue(appId, out StartTilePrefs? p))
            {
                return new StartTilePrefs(p.AppId, p.CycleSeconds, [.. p.PhotoPaths], p.WebUrl, p.WebRefreshSeconds);
            }

            return null;
        }
    }

    public static void Set(String appId, Int32 cycleSeconds, List<String> photoPaths)
    {
        String norm = appId.Trim().ToLowerInvariant();
        if (String.IsNullOrEmpty(norm)) return;
        lock (Sync)
        {
            ReloadLocked();
            List<String> clean = [];
            for (Int32 i = 0; i < photoPaths.Count; i++)
            {
                String path = photoPaths[i].Trim();
                if (!String.IsNullOrEmpty(path) && !clean.Contains(path, StringComparer.Ordinal))
                {
                    clean.Add(path);
                }
            }

            _cache.TryGetValue(norm, out StartTilePrefs? prev);
            String webUrl = prev?.WebUrl ?? String.Empty;
            Int32 webRef = prev?.WebRefreshSeconds ?? 0;

            if (clean.Count == 0 && String.IsNullOrEmpty(webUrl) && webRef <= 0)
            {
                _cache.Remove(norm);
            }
            else
            {
                _cache[norm] = new StartTilePrefs(norm, Math.Max(0, cycleSeconds), clean, webUrl, webRef);
            }

            SaveLocked();
        }
    }

    public static void SetWebMonitor(String appId, String webUrl, Int32 refreshSeconds)
    {
        String norm = appId.Trim().ToLowerInvariant();
        if (String.IsNullOrEmpty(norm)) return;
        String cleanUrl = (webUrl ?? String.Empty).Trim().Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ');
        Int32 cleanRef = Math.Max(0, refreshSeconds);
        lock (Sync)
        {
            ReloadLocked();
            _cache.TryGetValue(norm, out StartTilePrefs? prev);
            List<String> photos = prev?.PhotoPaths ?? [];
            Int32 cycle = prev?.CycleSeconds ?? 30;

            if (photos.Count == 0 && String.IsNullOrEmpty(cleanUrl) && cleanRef <= 0)
            {
                _cache.Remove(norm);
            }
            else
            {
                _cache[norm] = new StartTilePrefs(norm, cycle, [.. photos], cleanUrl, cleanRef);
            }

            SaveLocked();
        }
    }

    public static List<StartTilePrefs> GetWebMonitorTiles()
    {
        lock (Sync)
        {
            ReloadLocked();
            List<StartTilePrefs> list = [];
            foreach (StartTilePrefs p in _cache.Values)
            {
                if (!String.IsNullOrWhiteSpace(p.WebUrl))
                {
                    list.Add(new StartTilePrefs(p.AppId, p.CycleSeconds, [.. p.PhotoPaths], p.WebUrl, p.WebRefreshSeconds));
                }
            }

            return list;
        }
    }

    public static void Clear(String appId)
    {
        lock (Sync)
        {
            ReloadLocked();
            if (_cache.Remove(appId.Trim().ToLowerInvariant()))
            {
                SaveLocked();
            }
        }
    }

    public static String? GetActivePhotoPath(String appId, Int64 elapsedSeconds)
    {
        lock (Sync)
        {
            ReloadLocked();
            if (!_cache.TryGetValue(appId, out StartTilePrefs? pref) || pref.PhotoPaths.Count == 0)
            {
                return null;
            }

            List<String> existing = [];
            for (Int32 i = 0; i < pref.PhotoPaths.Count; i++)
            {
                if (File.Exists(pref.PhotoPaths[i])) existing.Add(pref.PhotoPaths[i]);
            }

            if (existing.Count == 0) return null;
            if (existing.Count == 1 || pref.CycleSeconds <= 0) return existing[0];
            Int32 idx = (Int32)((Math.Max(0, elapsedSeconds) / pref.CycleSeconds) % existing.Count);
            return existing[idx];
        }
    }

    public static Int32 GetMinActiveCycleSeconds()
    {
        lock (Sync)
        {
            ReloadLocked();
            Int32 minSec = 0;
            foreach (StartTilePrefs p in _cache.Values)
            {
                if (p.PhotoPaths.Count >= 2 && p.CycleSeconds > 0)
                {
                    if (minSec == 0 || p.CycleSeconds < minSec) minSec = p.CycleSeconds;
                }
            }

            return minSec;
        }
    }

    public static List<AvailableTilePhoto> DiscoverAvailablePhotos()
    {
        List<AvailableTilePhoto> list = [];
        void TryAdd(String label, String path)
        {
            if (File.Exists(path) && !list.Exists(x => x.Path.Equals(path, StringComparison.Ordinal)))
            {
                list.Add(new AvailableTilePhoto(label, path));
            }
        }

        TryAdd("Alpine Twilight", "/opt/lumos/images/magazine_hero.png");
        TryAdd("Golden Valley", "/opt/lumos/images/magazine_photos_tile.png");
        TryAdd("Last Web Page", "/data/lumos/browser_tile_preview.png");

        String[] dirs = ["/data/lumos/Photos", "/data/lumos/Camera", "/data/lumos/Pictures"];
        for (Int32 d = 0; d < dirs.Length; d++)
        {
            if (!Directory.Exists(dirs[d])) continue;
            try
            {
                String[] files = Directory.GetFiles(dirs[d]);
                Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                for (Int32 i = 0; i < files.Length && list.Count < 24; i++)
                {
                    String ext = Path.GetExtension(files[i]).ToLowerInvariant();
                    if (ext is ".png" or ".jpg" or ".jpeg")
                    {
                        TryAdd(Path.GetFileNameWithoutExtension(files[i]), files[i]);
                    }
                }
            }
            catch { }
        }

        return list;
    }

    private static void ReloadLocked()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                if (_lastWriteUtc != DateTime.MinValue)
                {
                    _cache.Clear();
                    _lastWriteUtc = DateTime.MinValue;
                }

                return;
            }

            DateTime mtime = File.GetLastWriteTimeUtc(StorePath);
            if (mtime == _lastWriteUtc && _cache.Count > 0) return;

            Dictionary<String, StartTilePrefs> next = new(StringComparer.OrdinalIgnoreCase);
            String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                String[] p = lines[i].Split('|');
                if (p.Length >= 3)
                {
                    String id = p[0].Trim().ToLowerInvariant();
                    Int32 sec = Int32.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 s) ? Math.Max(0, s) : 30;
                    String[] rawPaths = p[2].Split(';', StringSplitOptions.RemoveEmptyEntries);
                    List<String> paths = [];
                    for (Int32 j = 0; j < rawPaths.Length; j++)
                    {
                        String trimmed = rawPaths[j].Trim();
                        if (!String.IsNullOrEmpty(trimmed)) paths.Add(trimmed);
                    }

                    String webUrl = p.Length >= 4 ? p[3].Trim() : String.Empty;
                    Int32 webRef = (p.Length >= 5 && Int32.TryParse(p[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 wr)) ? Math.Max(0, wr) : 0;

                    if (!String.IsNullOrEmpty(id) && (paths.Count > 0 || !String.IsNullOrEmpty(webUrl) || webRef > 0))
                    {
                        next[id] = new StartTilePrefs(id, sec, paths, webUrl, webRef);
                    }
                }
            }

            _cache = next;
            _lastWriteUtc = mtime;
        }
        catch { }
    }

    private static void SaveLocked()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            foreach (StartTilePrefs p in _cache.Values)
            {
                if (p.PhotoPaths.Count == 0 && String.IsNullOrEmpty(p.WebUrl) && p.WebRefreshSeconds <= 0) continue;
                sb.Append(p.AppId).Append('|')
                  .Append(p.CycleSeconds.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(String.Join(';', p.PhotoPaths)).Append('|')
                  .Append(p.WebUrl).Append('|')
                  .Append(p.WebRefreshSeconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            File.WriteAllText(StorePath, sb.ToString());
            _lastWriteUtc = File.GetLastWriteTimeUtc(StorePath);
        }
        catch { }
    }
}

/// <summary>
/// Persisted websites pinned from LUMOS Browser to the Start Screen (/data/lumos/pinned_sites.cfg).
/// </summary>
public static class LumosPinnedSitesStore
{
    private const String StorePath = "/data/lumos/pinned_sites.cfg";
    private static readonly Object Sync = new();
    private static Dictionary<String, PinnedWebSite> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _lastWriteUtc = DateTime.MinValue;

    public static Boolean IsWebTileId(String? appId) =>
        !String.IsNullOrEmpty(appId) && appId.StartsWith("web:", StringComparison.OrdinalIgnoreCase);

    public static String PinSite(String title, String url)
    {
        String cleanUrl = url.Trim();
        String cleanTitle = String.IsNullOrWhiteSpace(title) ? cleanUrl : title.Trim().Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ');
        String appId = "web:" + ComputeShortHash(cleanUrl.ToLowerInvariant());

        lock (Sync)
        {
            ReloadLocked();
            _cache[appId] = new PinnedWebSite(appId, cleanTitle, cleanUrl);
            SaveLocked();
        }

        return appId;
    }

    public static PinnedWebSite? Find(String appId)
    {
        if (!IsWebTileId(appId)) return null;
        lock (Sync)
        {
            ReloadLocked();
            return _cache.TryGetValue(appId, out PinnedWebSite? site) ? site : null;
        }
    }

    public static void Remove(String appId)
    {
        if (!IsWebTileId(appId)) return;
        lock (Sync)
        {
            ReloadLocked();
            if (_cache.Remove(appId))
            {
                SaveLocked();
            }
        }
    }

    private static void ReloadLocked()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                _cache.Clear();
                _lastWriteUtc = DateTime.MinValue;
                return;
            }

            DateTime mtime = File.GetLastWriteTimeUtc(StorePath);
            if (mtime == _lastWriteUtc && _cache.Count > 0) return;

            Dictionary<String, PinnedWebSite> next = new(StringComparer.OrdinalIgnoreCase);
            String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                String[] p = lines[i].Split('|');
                if (p.Length >= 3)
                {
                    String id = p[0].Trim().ToLowerInvariant();
                    if (IsWebTileId(id))
                    {
                        next[id] = new PinnedWebSite(id, p[1].Trim(), p[2].Trim());
                    }
                }
            }

            _cache = next;
            _lastWriteUtc = mtime;
        }
        catch { }
    }

    private static void SaveLocked()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            foreach (PinnedWebSite s in _cache.Values)
            {
                sb.Append(s.AppId).Append('|').Append(s.Title).Append('|').Append(s.Url).Append('\n');
            }

            File.WriteAllText(StorePath, sb.ToString());
            _lastWriteUtc = File.GetLastWriteTimeUtc(StorePath);
        }
        catch { }
    }

    private static String ComputeShortHash(String s)
    {
        UInt32 h = 2166136261U;
        for (Int32 i = 0; i < s.Length; i++)
        {
            h ^= s[i];
            h *= 16777619U;
        }

        return h.ToString("x8", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Persisted continuous 4-column scrolling Start Screen tile layout (/data/lumos/start_tiles.cfg).
/// Preserves LUMOS's signature Today editorial aesthetic (Calendar Hero 4x4 + Music 2x2 + Photos 2x2)
/// on a single continuous vertically scrolling grid with Small (1x1), Medium (2x2), Wide (4x2), and
/// Hero (4x4) tiles, deterministic column-preserving push-down drag previews, empty-row compaction,
/// and pinned websites.
/// </summary>
public sealed class LumosStartLayoutStore
{
    public const Int32 GridCols = 4;
    public const Int32 GridRows = 6;
    public const Int32 MaxTotalRows = 128;
    public const String StorePath = "/data/lumos/start_tiles.cfg";

    private readonly List<StartTileEntry> _tiles = [];

    public IReadOnlyList<StartTileEntry> Tiles => _tiles;

    public LumosStartLayoutStore()
    {
        Load();
    }

    /// <summary>
    /// Total occupied row height across all Start tiles (0 when empty).
    /// </summary>
    public Int32 TotalRows
    {
        get
        {
            Int32 maxRow = 0;
            for (Int32 i = 0; i < _tiles.Count; i++)
            {
                Int32 bot = _tiles[i].Row + _tiles[i].SpanRows;
                if (bot > maxRow) maxRow = bot;
            }

            return maxRow;
        }
    }

    public StartTileEntry? TopHeroTile =>
        _tiles.Find(t => t.Col == 0 && t.Row == 0 && t.Size == StartTileSize.Hero);

    public Boolean HasHeroAtTop => TopHeroTile is not null;

    public Boolean IsPinned(String appId) =>
        _tiles.Exists(t => t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));

    public StartTileEntry? Find(String appId) =>
        _tiles.Find(t => t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));

    public List<StartTileEntry> SnapshotTiles()
    {
        List<StartTileEntry> copy = new(_tiles.Count);
        for (Int32 i = 0; i < _tiles.Count; i++)
        {
            copy.Add(_tiles[i] with { Page = 0 });
        }

        return copy;
    }

    public void Load()
    {
        _tiles.Clear();
        List<StartTileEntry> raw = [];
        try
        {
            if (File.Exists(StorePath))
            {
                String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String[] p = lines[i].Split('|');
                    if (p.Length >= 4 &&
                        Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 col) &&
                        Int32.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 row) &&
                        Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 szInt))
                    {
                        Int32 page = 0;
                        if (p.Length >= 5 && Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsedPage))
                        {
                            page = Math.Max(0, parsedPage);
                        }

                        String id = p[0].Trim().ToLowerInvariant();
                        StartTileSize sz = (StartTileSize)Math.Clamp(szInt, 0, 3);
                        Int32 sc = StartTileEntry.SpanColsFor(sz);
                        Int32 cleanCol = Math.Clamp(col, 0, GridCols - sc);
                        Int32 cleanRow = Math.Clamp(row, 0, MaxTotalRows - StartTileEntry.SpanRowsFor(sz));

                        if (!String.IsNullOrEmpty(id) && !raw.Exists(t => t.AppId.Equals(id, StringComparison.OrdinalIgnoreCase)))
                        {
                            raw.Add(new StartTileEntry(id, cleanCol, cleanRow, sz, page));
                        }
                    }
                }
            }
        }
        catch { }

        if (raw.Count == 0)
        {
            ResetDefaults(save: false);
            return;
        }

        FlattenAndNormalizeInto(raw, _tiles, compactEmptyRows: true);
        if (_tiles.Count == 0)
        {
            ResetDefaults(save: false);
        }
    }

    public void ResetDefaults(Boolean save = true)
    {
        _tiles.Clear();
        _tiles.Add(new StartTileEntry("calendar", 0, 0, StartTileSize.Hero, Page: 0));
        _tiles.Add(new StartTileEntry("music", 0, 4, StartTileSize.Medium, Page: 0));
        _tiles.Add(new StartTileEntry("photos", 2, 4, StartTileSize.Medium, Page: 0));
        if (save)
        {
            Save();
        }
    }

    public void ReplaceInMemoryForSnapshot(ReadOnlySpan<StartTileEntry> entries)
    {
        List<StartTileEntry> raw = new(entries.Length);
        for (Int32 i = 0; i < entries.Length; i++)
        {
            raw.Add(entries[i]);
        }

        FlattenAndNormalizeInto(raw, _tiles, compactEmptyRows: false);
    }

    /// <summary>
    /// Flattens any legacy multi-page entries (Page &gt; 0) cleanly into a single continuous vertical
    /// 4-column grid while preserving column alignment and resolving any overlaps downward.
    /// </summary>
    private static void FlattenAndNormalizeInto(List<StartTileEntry> raw, List<StartTileEntry> dest, Boolean compactEmptyRows)
    {
        dest.Clear();
        if (raw.Count == 0) return;

        Boolean hasLegacyPages = false;
        for (Int32 i = 0; i < raw.Count; i++)
        {
            if (raw[i].Page > 0)
            {
                hasLegacyPages = true;
                break;
            }
        }

        List<StartTileEntry> flattened = new(raw.Count);
        if (!hasLegacyPages)
        {
            for (Int32 i = 0; i < raw.Count; i++)
            {
                StartTileEntry t = raw[i];
                Int32 c = Math.Clamp(t.Col, 0, GridCols - t.SpanCols);
                Int32 r = Math.Clamp(t.Row, 0, MaxTotalRows - t.SpanRows);
                flattened.Add(t with { Col = c, Row = r, Page = 0 });
            }
        }
        else
        {
            List<Int32> pages = [];
            for (Int32 i = 0; i < raw.Count; i++)
            {
                Int32 p = Math.Max(0, raw[i].Page);
                if (!pages.Contains(p)) pages.Add(p);
            }

            pages.Sort();
            Int32 nextBaseRow = 0;
            for (Int32 pi = 0; pi < pages.Count; pi++)
            {
                Int32 p = pages[pi];
                Int32 minPageRow = Int32.MaxValue;
                for (Int32 i = 0; i < raw.Count; i++)
                {
                    if (Math.Max(0, raw[i].Page) == p && raw[i].Row < minPageRow)
                    {
                        minPageRow = raw[i].Row;
                    }
                }

                if (minPageRow == Int32.MaxValue) continue;
                Int32 pageShift = (p == 0) ? 0 : (nextBaseRow - minPageRow);
                Int32 pageMaxBot = nextBaseRow;
                for (Int32 i = 0; i < raw.Count; i++)
                {
                    if (Math.Max(0, raw[i].Page) != p) continue;
                    StartTileEntry t = raw[i];
                    Int32 c = Math.Clamp(t.Col, 0, GridCols - t.SpanCols);
                    Int32 r = Math.Clamp(t.Row + pageShift, 0, MaxTotalRows - t.SpanRows);
                    flattened.Add(t with { Col = c, Row = r, Page = 0 });
                    if (r + t.SpanRows > pageMaxBot) pageMaxBot = r + t.SpanRows;
                }

                nextBaseRow = pageMaxBot;
            }
        }

        // Resolve any overlaps deterministically in reading order via column-preserving push-down
        flattened.Sort((a, b) =>
        {
            Int32 rCmp = a.Row.CompareTo(b.Row);
            return rCmp != 0 ? rCmp : a.Col.CompareTo(b.Col);
        });

        for (Int32 i = 0; i < flattened.Count; i++)
        {
            StartTileEntry t = flattened[i];
            Int32 row = t.Row;
            Boolean moved = true;
            while (moved)
            {
                moved = false;
                Int32 pushTo = row;
                for (Int32 j = 0; j < dest.Count; j++)
                {
                    StartTileEntry p = dest[j];
                    if (RectsOverlap(t.Col, row, t.SpanCols, t.SpanRows, p.Col, p.Row, p.SpanCols, p.SpanRows))
                    {
                        Int32 candidate = p.Row + p.SpanRows;
                        if (candidate > pushTo) pushTo = candidate;
                    }
                }

                if (pushTo > row)
                {
                    row = pushTo;
                    moved = true;
                }
            }

            if (row + t.SpanRows <= MaxTotalRows)
            {
                dest.Add(t with { Row = row, Page = 0 });
            }
        }

        if (compactEmptyRows)
        {
            CompactEmptyRowsInList(dest);
        }
    }

    public Boolean TryPinApp(String appId, out StartTileSize placedSize) =>
        TryPinApp(appId, out placedSize, out _, preferredPage: -1);

    public Boolean TryPinApp(String appId, out StartTileSize placedSize, out Int32 placedPage, Int32 preferredPage = -1)
    {
        placedSize = StartTileSize.Medium;
        placedPage = 0;
        String norm = appId.Trim().ToLowerInvariant();
        if (String.IsNullOrEmpty(norm) || IsPinned(norm))
        {
            return false;
        }

        Int32 bottom = TotalRows;
        Int32 sc = StartTileEntry.SpanColsFor(StartTileSize.Medium);
        Int32 sr = StartTileEntry.SpanRowsFor(StartTileSize.Medium);
        // Prefer pairing onto the bottom partially-filled 2-row band first, then append cleanly below.
        Int32 scanStart = Math.Max(0, bottom - sr);
        for (Int32 r = scanStart; r <= MaxTotalRows - sr; r++)
        {
            for (Int32 c = 0; c <= GridCols - sc; c += 2)
            {
                if (CanPlace(c, r, StartTileSize.Medium, ignoreAppId: null))
                {
                    _tiles.Add(new StartTileEntry(norm, c, r, StartTileSize.Medium, Page: 0));
                    placedSize = StartTileSize.Medium;
                    placedPage = 0;
                    Save();
                    return true;
                }
            }

            for (Int32 c = 0; c <= GridCols - sc; c++)
            {
                if (CanPlace(c, r, StartTileSize.Medium, ignoreAppId: null))
                {
                    _tiles.Add(new StartTileEntry(norm, c, r, StartTileSize.Medium, Page: 0));
                    placedSize = StartTileSize.Medium;
                    placedPage = 0;
                    Save();
                    return true;
                }
            }
        }

        return false;
    }

    public Boolean UnpinApp(String appId)
    {
        Int32 idx = _tiles.FindIndex(t => t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return false;
        }

        String removedId = _tiles[idx].AppId;
        _tiles.RemoveAt(idx);
        if (LumosPinnedSitesStore.IsWebTileId(removedId))
        {
            LumosPinnedSitesStore.Remove(removedId);
        }

        CompactEmptyRows();
        Save();
        return true;
    }

    /// <summary>
    /// Removes completely empty full-width horizontal row bands across all 4 columns while preserving
    /// intentional partial-row tile placements (e.g., a single left-side tile with open space beside it).
    /// </summary>
    public void CompactEmptyRows() => CompactEmptyRowsInList(_tiles);

    public static void CompactEmptyRowsInList(List<StartTileEntry> list)
    {
        if (list.Count == 0) return;

        Int32 maxRow = 0;
        for (Int32 i = 0; i < list.Count; i++)
        {
            Int32 bot = list[i].Row + list[i].SpanRows;
            if (bot > maxRow) maxRow = bot;
        }

        Int32 r = 0;
        while (r < maxRow)
        {
            Boolean occupied = false;
            for (Int32 i = 0; i < list.Count; i++)
            {
                StartTileEntry t = list[i];
                if (r >= t.Row && r < t.Row + t.SpanRows)
                {
                    occupied = true;
                    break;
                }
            }

            if (!occupied)
            {
                Boolean shiftedAny = false;
                for (Int32 i = 0; i < list.Count; i++)
                {
                    if (list[i].Row > r)
                    {
                        list[i] = list[i] with { Row = list[i].Row - 1 };
                        shiftedAny = true;
                    }
                }

                maxRow--;
                if (!shiftedAny) break;
                continue;
            }

            r++;
        }
    }

    public Boolean PeekNextResize(
        String appId,
        out StartTileSize nextSize,
        out Boolean willGrow,
        out Int32 bestCol,
        out Int32 bestRow)
    {
        nextSize = StartTileSize.Medium;
        willGrow = false;
        bestCol = 0;
        bestRow = 0;

        Int32 idx = _tiles.FindIndex(t => t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return false;
        }

        StartTileEntry cur = _tiles[idx];
        StartTileSize cand;
        if (cur.Size == StartTileSize.Small)
        {
            cand = StartTileSize.Hero;
            willGrow = true;
        }
        else
        {
            cand = (StartTileSize)((Int32)cur.Size - 1);
            willGrow = false;
        }

        Int32 sc = StartTileEntry.SpanColsFor(cand);
        Int32 sr = StartTileEntry.SpanRowsFor(cand);
        bestCol = Math.Clamp(cur.Col, 0, GridCols - sc);
        bestRow = Math.Clamp(cur.Row, 0, MaxTotalRows - sr);
        nextSize = cand;
        return true;
    }

    public Boolean TryCycleResize(String appId, out StartTileSize newSize)
    {
        Int32 idx = _tiles.FindIndex(t => t.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            newSize = StartTileSize.Medium;
            return false;
        }

        if (!PeekNextResize(appId, out StartTileSize cand, out Boolean willGrow, out Int32 bestC, out Int32 bestR))
        {
            newSize = _tiles[idx].Size;
            return false;
        }

        List<StartTileEntry> working = SnapshotTiles();
        working[idx] = working[idx] with { Col = bestC, Row = bestR, Size = cand, Page = 0 };
        if (willGrow)
        {
            List<StartTileEntry>? pushed = ResolveColumnPreservingPushDown(working, idx);
            if (pushed is null)
            {
                newSize = _tiles[idx].Size;
                return false;
            }

            working = pushed;
        }

        CompactEmptyRowsInList(working);
        _tiles.Clear();
        _tiles.AddRange(working);
        newSize = cand;
        Save();
        return true;
    }

    /// <summary>
    /// Computes a deterministic, non-destructive drag preview strictly from an immutable pre-drag
    /// <paramref name="baseline"/> snapshot:
    /// 1. Same slot as origin -> returns baseline unchanged.
    /// 2. Empty target slot -> places moving tile there; ZERO other tiles move.
    /// 3. Immediately adjacent same-size single tile at exact target slot -> clean 1-to-1 swap; ZERO other tiles move.
    /// 4. Otherwise -> strict column-preserving push-down cascade: colliding tiles slide straight down in their own
    ///    columns while tiles above the drop row and tiles in non-overlapping columns remain untouched.
    /// </summary>
    public static List<StartTileEntry> PreviewDragFromBaseline(
        IReadOnlyList<StartTileEntry> baseline,
        String movingAppId,
        Int32 targetCol,
        Int32 targetRow)
    {
        List<StartTileEntry> result = new(baseline.Count);
        Int32 movingIdx = -1;
        Int32 bottomOfOthers = 0;

        for (Int32 i = 0; i < baseline.Count; i++)
        {
            StartTileEntry entry = baseline[i] with { Page = 0 };
            result.Add(entry);
            if (entry.AppId.Equals(movingAppId, StringComparison.OrdinalIgnoreCase))
            {
                movingIdx = i;
            }
            else
            {
                Int32 bot = entry.Row + entry.SpanRows;
                if (bot > bottomOfOthers) bottomOfOthers = bot;
            }
        }

        if (movingIdx < 0)
        {
            return result;
        }

        StartTileEntry orig = result[movingIdx];
        Int32 sc = orig.SpanCols;
        Int32 sr = orig.SpanRows;
        Int32 maxAllowedRow = Math.Min(MaxTotalRows - sr, Math.Max(orig.Row, bottomOfOthers));
        Int32 c = Math.Clamp(targetCol, 0, GridCols - sc);
        Int32 r = Math.Clamp(targetRow, 0, Math.Max(0, maxAllowedRow));

        // 1. Returned to original slot -> exact baseline restored!
        if (c == orig.Col && r == orig.Row)
        {
            return result;
        }

        // Collect all baseline tiles overlapping the target rectangle (c, r, sc, sr)
        List<Int32> overlaps = [];
        for (Int32 i = 0; i < result.Count; i++)
        {
            if (i == movingIdx) continue;
            StartTileEntry t = result[i];
            if (RectsOverlap(c, r, sc, sr, t.Col, t.Row, t.SpanCols, t.SpanRows))
            {
                overlaps.Add(i);
            }
        }

        // 2. Empty target slot -> place directly without touching any other tile!
        if (overlaps.Count == 0)
        {
            result[movingIdx] = orig with { Col = c, Row = r, Page = 0 };
            return result;
        }

        // 3. Immediately adjacent same-size single peer at exact slot -> clean 1-to-1 swap!
        if (overlaps.Count == 1)
        {
            Int32 otherIdx = overlaps[0];
            StartTileEntry other = result[otherIdx];
            Boolean exactSameSlot = other.Size == orig.Size && c == other.Col && r == other.Row;
            Boolean adjacentHorizontal = other.Row == orig.Row && Math.Abs(other.Col - orig.Col) == sc;
            Boolean adjacentVertical = other.Col == orig.Col && Math.Abs(other.Row - orig.Row) == sr;
            if (exactSameSlot && (adjacentHorizontal || adjacentVertical))
            {
                Boolean originFreeForOther = true;
                for (Int32 i = 0; i < result.Count; i++)
                {
                    if (i == movingIdx || i == otherIdx) continue;
                    StartTileEntry t = result[i];
                    if (RectsOverlap(orig.Col, orig.Row, other.SpanCols, other.SpanRows, t.Col, t.Row, t.SpanCols, t.SpanRows))
                    {
                        originFreeForOther = false;
                        break;
                    }
                }

                if (originFreeForOther)
                {
                    result[movingIdx] = orig with { Col = other.Col, Row = other.Row, Page = 0 };
                    result[otherIdx] = other with { Col = orig.Col, Row = orig.Row, Page = 0 };
                    return result;
                }
            }
        }

        // 4. Strict column-preserving push-down cascade!
        result[movingIdx] = orig with { Col = c, Row = r, Page = 0 };
        List<StartTileEntry>? cascaded = ResolveColumnPreservingPushDown(result, movingIdx);
        return cascaded ?? SnapshotListCopy(baseline);
    }

    private static List<StartTileEntry> SnapshotListCopy(IReadOnlyList<StartTileEntry> src)
    {
        List<StartTileEntry> copy = new(src.Count);
        for (Int32 i = 0; i < src.Count; i++)
        {
            copy.Add(src[i] with { Page = 0 });
        }

        return copy;
    }

    /// <summary>
    /// Keeps <paramref name="lockedIdx"/> fixed at its target position and resolves all collisions
    /// strictly downward in top-to-bottom baseline order while preserving every tile's column.
    /// </summary>
    private static List<StartTileEntry>? ResolveColumnPreservingPushDown(List<StartTileEntry> working, Int32 lockedIdx)
    {
        StartTileEntry locked = working[lockedIdx];
        List<Int32> otherIndices = new(working.Count - 1);
        for (Int32 i = 0; i < working.Count; i++)
        {
            if (i != lockedIdx) otherIndices.Add(i);
        }

        otherIndices.Sort((a, b) =>
        {
            Int32 rowCmp = working[a].Row.CompareTo(working[b].Row);
            return rowCmp != 0 ? rowCmp : working[a].Col.CompareTo(working[b].Col);
        });

        List<StartTileEntry> placed = new(working.Count) { locked };
        StartTileEntry[] resolved = new StartTileEntry[working.Count];
        resolved[lockedIdx] = locked;

        for (Int32 oi = 0; oi < otherIndices.Count; oi++)
        {
            Int32 idx = otherIndices[oi];
            StartTileEntry tile = working[idx];
            Int32 row = tile.Row;

            Boolean colliding = true;
            while (colliding)
            {
                colliding = false;
                Int32 nextRow = row;
                for (Int32 pi = 0; pi < placed.Count; pi++)
                {
                    StartTileEntry p = placed[pi];
                    if (RectsOverlap(tile.Col, row, tile.SpanCols, tile.SpanRows, p.Col, p.Row, p.SpanCols, p.SpanRows))
                    {
                        Int32 below = p.Row + p.SpanRows;
                        if (below > nextRow) nextRow = below;
                    }
                }

                if (nextRow > row)
                {
                    row = nextRow;
                    colliding = true;
                }
            }

            if (row + tile.SpanRows > MaxTotalRows)
            {
                return null;
            }

            StartTileEntry finalEntry = tile with { Row = row, Page = 0 };
            resolved[idx] = finalEntry;
            placed.Add(finalEntry);
        }

        return [.. resolved];
    }

    public void ApplyLayout(IReadOnlyList<StartTileEntry> layout, Boolean compactEmptyRows = true, Boolean save = true)
    {
        _tiles.Clear();
        for (Int32 i = 0; i < layout.Count; i++)
        {
            _tiles.Add(layout[i] with { Page = 0 });
        }

        if (compactEmptyRows)
        {
            CompactEmptyRows();
        }

        if (save)
        {
            Save();
        }
    }

    public Boolean TryMoveOrSwap(String appId, Int32 targetCol, Int32 targetRow, Boolean compactEmptyRows = true, Boolean saveToDisk = true)
    {
        StartTileEntry? cur = Find(appId);
        if (cur is null)
        {
            return false;
        }

        List<StartTileEntry> preview = PreviewDragFromBaseline(_tiles, appId, targetCol, targetRow);
        if (compactEmptyRows)
        {
            CompactEmptyRowsInList(preview);
        }

        Boolean changed = preview.Count != _tiles.Count;
        if (!changed)
        {
            for (Int32 i = 0; i < preview.Count; i++)
            {
                if (preview[i] != _tiles[i])
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return false;
        }

        _tiles.Clear();
        _tiles.AddRange(preview);
        if (saveToDisk) Save();
        return true;
    }

    public void SaveNow() => Save();

    /// <summary>
    /// Reorders pinned Start tiles by swapping/moving <paramref name="srcAppId"/> to the visual slot
    /// of <paramref name="dstAppId"/> and persisting immediately (shared between Desktop and Phone Start).
    /// </summary>
    public Boolean TryReorderTilesByAppId(String srcAppId, String dstAppId)
    {
        if (String.IsNullOrWhiteSpace(srcAppId) || String.IsNullOrWhiteSpace(dstAppId) ||
            srcAppId.Equals(dstAppId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Int32 srcIdx = -1;
        Int32 dstIdx = -1;
        for (Int32 i = 0; i < _tiles.Count; i++)
        {
            if (_tiles[i].AppId.Equals(srcAppId, StringComparison.OrdinalIgnoreCase)) srcIdx = i;
            if (_tiles[i].AppId.Equals(dstAppId, StringComparison.OrdinalIgnoreCase)) dstIdx = i;
        }

        if (srcIdx < 0 || dstIdx < 0) return false;
        StartTileEntry moved = _tiles[srcIdx];
        _tiles.RemoveAt(srcIdx);
        _tiles.Insert(dstIdx, moved);
        Save();
        return true;
    }

    public Boolean ApplyOemStartTiles(IReadOnlyList<LumosOemStartTileSpec> specs)
    {
        if (specs.Count == 0) return false;
        List<StartTileEntry> raw = [];
        for (Int32 i = 0; i < specs.Count; i++)
        {
            LumosOemStartTileSpec s = specs[i];
            StartTileSize sz = s.Size switch
            {
                "small" => StartTileSize.Small,
                "wide" => StartTileSize.Wide,
                "hero" => StartTileSize.Hero,
                _ => StartTileSize.Medium
            };

            if (!raw.Exists(t => t.AppId.Equals(s.AppId, StringComparison.OrdinalIgnoreCase)))
            {
                raw.Add(new StartTileEntry(s.AppId, s.Col, s.Row, sz, Math.Max(0, s.Page)));
            }
        }

        FlattenAndNormalizeInto(raw, _tiles, compactEmptyRows: true);
        if (_tiles.Count == 0)
        {
            ResetDefaults(save: false);
            return false;
        }

        Save();
        return true;
    }

    public Boolean CanPlace(Int32 col, Int32 row, StartTileSize size, String? ignoreAppId)
    {
        Int32 sc = StartTileEntry.SpanColsFor(size);
        Int32 sr = StartTileEntry.SpanRowsFor(size);
        if (col < 0 || row < 0 || col + sc > GridCols || row + sr > MaxTotalRows)
        {
            return false;
        }

        for (Int32 i = 0; i < _tiles.Count; i++)
        {
            StartTileEntry t = _tiles[i];
            if (ignoreAppId is not null && t.AppId.Equals(ignoreAppId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (RectsOverlap(col, row, sc, sr, t.Col, t.Row, t.SpanCols, t.SpanRows))
            {
                return false;
            }
        }

        return true;
    }

    public Boolean IsCellOccupied(Int32 col, Int32 row, String? ignoreAppId = null, IReadOnlyList<StartTileEntry>? overrideTiles = null)
    {
        IReadOnlyList<StartTileEntry> list = overrideTiles ?? _tiles;
        for (Int32 i = 0; i < list.Count; i++)
        {
            StartTileEntry t = list[i];
            if (ignoreAppId is not null && t.AppId.Equals(ignoreAppId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (col >= t.Col && col < t.Col + t.SpanCols && row >= t.Row && row < t.Row + t.SpanRows)
            {
                return true;
            }
        }

        return false;
    }

    private static Boolean RectsOverlap(Int32 c1, Int32 r1, Int32 w1, Int32 h1, Int32 c2, Int32 r2, Int32 w2, Int32 h2) =>
        c1 < c2 + w2 && c1 + w1 > c2 && r1 < r2 + h2 && r1 + h1 > r2;

    /// <summary>
    /// When enabled (default), reserves a right-side gutter around the static All Apps button and
    /// lays out Start tiles as crisp 1:1 squares on the continuously scrolling vertical grid.
    /// </summary>
    public Boolean ReserveRightGutter { get; set; } = true;

    /// <summary>
    /// Reserves space around the static top-right All Apps circle button:
    /// right PagePad + circle diameter + clean left breathing gap before the tiles' right edge.
    /// </summary>
    public static Int32 ComputeRightGutterWidth(FramebufferCanvas fb) =>
        LumuiChrome.PagePad(fb) + (2 * LumuiChrome.TopActionRadius(fb)) + fb.Sc(14);

    public Int32 ComputeSquareCellSize(FramebufferCanvas fb)
    {
        Int32 leftMargin = ReserveRightGutter ? fb.Sc(12) : fb.Sc(8);
        Int32 rightMargin = ReserveRightGutter ? ComputeRightGutterWidth(fb) : fb.Sc(8);
        Int32 gap = ReserveRightGutter ? fb.Sc(9) : fb.Sc(8);
        Int32 gridW = Math.Max(fb.Sc(120), fb.Width - leftMargin - rightMargin);
        return Math.Max(16, (gridW - (gap * (GridCols - 1))) / GridCols);
    }

    public Int32 ComputeRowPitch(FramebufferCanvas fb, Int32 barH, Int32 navH)
    {
        if (fb.IsLandscape)
        {
            Int32 availH = fb.Height - navH;
            Int32 margin = fb.Sc(8);
            Int32 rightMargin = ReserveRightGutter ? ComputeRightGutterWidth(fb) : margin;
            Int32 gap = fb.Sc(8);
            Int32 lGridW = Math.Max(fb.Sc(120), fb.Width - margin - rightMargin);
            Int32 lGridH = Math.Max(fb.Sc(180), availH - margin - barH);
            Int32 lCellW = (lGridW - (gap * (GridRows - 1))) / GridRows;
            Int32 lCellH = (lGridH - (gap * (GridCols - 1))) / GridCols;
            Int32 cell = ReserveRightGutter ? Math.Max(16, Math.Min(lCellW, lCellH)) : Math.Max(16, lCellW);
            return Math.Max(1, cell + gap);
        }

        Int32 pGap = ReserveRightGutter ? fb.Sc(9) : fb.Sc(8);
        return Math.Max(1, ComputeSquareCellSize(fb) + pGap);
    }

    public Int32 ComputeMaxScrollPx(FramebufferCanvas fb, Int32 barH, Int32 navH, Int32 extraRows = 0, IReadOnlyList<StartTileEntry>? overrideTiles = null)
    {
        IReadOnlyList<StartTileEntry> list = overrideTiles ?? _tiles;
        Int32 rows = 0;
        for (Int32 i = 0; i < list.Count; i++)
        {
            Int32 bot = list[i].Row + list[i].SpanRows;
            if (bot > rows) rows = bot;
        }

        rows += Math.Max(0, extraRows);
        if (rows <= 0) return 0;

        Int32 pitch = ComputeRowPitch(fb, barH, navH);
        Int32 gap = fb.IsLandscape ? fb.Sc(8) : (ReserveRightGutter ? fb.Sc(9) : fb.Sc(8));
        Int32 padEnd = fb.Sc(16);
        Int32 contentPx = (rows * pitch) - gap + padEnd;

        if (fb.IsLandscape)
        {
            Int32 margin = fb.Sc(8);
            Int32 rightMargin = ReserveRightGutter ? ComputeRightGutterWidth(fb) : margin;
            Int32 viewW = Math.Max(1, fb.Width - margin - rightMargin);
            return Math.Max(0, contentPx - viewW);
        }

        Int32 viewH = Math.Max(1, fb.Height - navH - barH);
        return Math.Max(0, contentPx - viewH);
    }

    public StartTileRect ComputeTileRect(FramebufferCanvas fb, Int32 barH, Int32 navH, Int32 col, Int32 row, StartTileSize size, Int32 scrollPx = 0)
    {
        Int32 availH = fb.Height - navH;
        Int32 margin = fb.Sc(8);
        Int32 rightMargin = ReserveRightGutter ? ComputeRightGutterWidth(fb) : margin;
        Int32 gap = fb.Sc(8);
        Int32 sc = StartTileEntry.SpanColsFor(size);
        Int32 sr = StartTileEntry.SpanRowsFor(size);

        if (fb.IsLandscape)
        {
            Int32 lGridTop = barH;
            Int32 lGridBot = availH - margin;
            Int32 lGridW = fb.Width - margin - rightMargin;
            Int32 lGridH = Math.Max(fb.Sc(180), lGridBot - lGridTop);
            Int32 lCellW = (lGridW - (gap * (GridRows - 1))) / GridRows;
            Int32 lCellH = (lGridH - (gap * (GridCols - 1))) / GridCols;
            if (ReserveRightGutter)
            {
                Int32 sq = Math.Max(16, Math.Min(lCellW, lCellH));
                lCellW = sq;
                lCellH = sq;
            }

            Int32 ltx = margin + (row * (lCellW + gap)) - scrollPx;
            Int32 lty = lGridTop + (col * (lCellH + gap));
            Int32 ltw = (sr * lCellW) + ((sr - 1) * gap);
            Int32 lth = (!ReserveRightGutter && col + sc == GridCols) ? (lGridBot - lty) : ((sc * lCellH) + ((sc - 1) * gap));
            return new StartTileRect(ltx, lty, Math.Max(16, ltw), Math.Max(16, lth));
        }

        Int32 pLeft = ReserveRightGutter ? fb.Sc(12) : margin;
        Int32 pGap = ReserveRightGutter ? fb.Sc(9) : gap;
        Int32 cell = ComputeSquareCellSize(fb);
        Int32 pitch = cell + pGap;
        Int32 tx = pLeft + (col * pitch);
        Int32 ty = barH + (row * pitch) - scrollPx;
        Int32 tw = (!ReserveRightGutter && col + sc == GridCols)
            ? (fb.Width - rightMargin - tx)
            : ((sc * cell) + ((sc - 1) * pGap));
        Int32 th = (sr * cell) + ((sr - 1) * pGap);
        return new StartTileRect(tx, ty, Math.Max(16, tw), Math.Max(16, th));
    }

    /// <summary>
    /// Maps a floating tile's center point (centerX, centerY) in screen coordinates (accounting for
    /// <paramref name="scrollPx"/>) to the target top-left grid cell (Col, Row) for a tile of <paramref name="size"/>.
    /// </summary>
    public (Int32 Col, Int32 Row) PixelToDropOrigin(
        FramebufferCanvas fb,
        Int32 barH,
        Int32 navH,
        Int32 centerX,
        Int32 centerY,
        StartTileSize size,
        Int32 scrollPx = 0,
        Int32 maxRow = MaxTotalRows)
    {
        (Single colF, Single rowF) = PixelToGridFractional(fb, barH, navH, centerX, centerY, scrollPx);
        Int32 sc = StartTileEntry.SpanColsFor(size);
        Int32 sr = StartTileEntry.SpanRowsFor(size);
        Int32 rowCap = Math.Clamp(maxRow, 0, MaxTotalRows - sr);
        Int32 col = Math.Clamp((Int32)MathF.Round(colF - (sc * 0.5f)), 0, GridCols - sc);
        Int32 row = Math.Clamp((Int32)MathF.Round(rowF - (sr * 0.5f)), 0, rowCap);
        return (col, row);
    }

    private (Single ColF, Single RowF) PixelToGridFractional(FramebufferCanvas fb, Int32 barH, Int32 navH, Int32 px, Int32 py, Int32 scrollPx)
    {
        Int32 availH = fb.Height - navH;
        Int32 margin = fb.Sc(8);
        Int32 rightMargin = ReserveRightGutter ? ComputeRightGutterWidth(fb) : margin;
        Int32 gap = fb.Sc(8);

        if (fb.IsLandscape)
        {
            Int32 lGridTop = barH;
            Int32 lGridW = Math.Max(1, fb.Width - margin - rightMargin);
            Int32 lGridH = Math.Max(1, availH - margin - lGridTop);
            Int32 lCellW = (lGridW - (gap * (GridRows - 1))) / GridRows;
            Int32 lCellH = (lGridH - (gap * (GridCols - 1))) / GridCols;
            if (ReserveRightGutter)
            {
                Single sqPitch = Math.Max(1.0f, Math.Max(16, Math.Min(lCellW, lCellH)) + gap);
                Single sqRowF = Math.Clamp((px + scrollPx - margin) / sqPitch, 0.0f, MaxTotalRows);
                Single sqColF = Math.Clamp((py - lGridTop) / sqPitch, 0.0f, GridCols);
                return (sqColF, sqRowF);
            }

            Single pitchX = Math.Max(1.0f, Math.Max(16, lCellW) + gap);
            Single lRowF = Math.Clamp((px + scrollPx - margin) / pitchX, 0.0f, MaxTotalRows);
            Single lColF = Math.Clamp(((py - lGridTop) * GridCols) / (Single)lGridH, 0.0f, GridCols);
            return (lColF, lRowF);
        }

        Int32 pLeft = ReserveRightGutter ? fb.Sc(12) : margin;
        Int32 pGap = ReserveRightGutter ? fb.Sc(9) : gap;
        Single pitch = Math.Max(1.0f, ComputeSquareCellSize(fb) + pGap);
        Single colF = Math.Clamp((px - pLeft) / pitch, 0.0f, GridCols);
        Single rowF = Math.Clamp((py + scrollPx - barH) / pitch, 0.0f, MaxTotalRows);
        return (colF, rowF);
    }

    private void Save()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            for (Int32 i = 0; i < _tiles.Count; i++)
            {
                StartTileEntry t = _tiles[i];
                sb.Append(t.AppId).Append('|')
                  .Append(t.Col).Append('|')
                  .Append(t.Row).Append('|')
                  .Append((Int32)t.Size).Append("|0\n");
            }

            File.WriteAllText(StorePath, sb.ToString());
        }
        catch { }
    }
}

public sealed record DailyTodayEdition(
    String Kicker,
    String TitleLine1,
    String TitleLine2,
    String Subtitle,
    String LinkUrl,
    String ImagePath,
    Boolean IsLiveFeed);

/// <summary>
/// Bing-style daily Today Edition feed fetched non-blockingly from https://lumosopensource.com/api/today
/// and cached under /data/lumos/today_feed.json + /data/lumos/today_hero.png, with seamless offline fallback
/// to the bundled LUMOS Weekend Escapes editorial artwork.
/// </summary>
public static class LumosCalendarFeed
{
    public const String FeedEndpoint = "https://lumosopensource.com/api/today";
    private const String CacheJsonPath = "/data/lumos/today_feed.json";
    private const String CacheImgPath = "/data/lumos/today_hero.png";
    private const String DefaultHeroPath = "/opt/lumos/images/magazine_hero.png";

    private static readonly HttpClient Http = CreateClient();
    private static volatile Boolean _fetchInFlight;
    private static volatile Boolean _hasFreshUpdate;
    private static Int64 _lastAttemptMs = -3600000;
    private static DailyTodayEdition _current = LoadCachedOrDefault();

    public static DailyTodayEdition Current => _current;

    public static Boolean ConsumeFreshUpdate()
    {
        if (!_hasFreshUpdate) return false;
        _hasFreshUpdate = false;
        return true;
    }

    private static HttpClient CreateClient()
    {
        SocketsHttpHandler handler = LumosNetHttp.CreateHandler(TimeSpan.FromSeconds(4));
        HttpClient c = new(handler) { Timeout = TimeSpan.FromSeconds(6) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LUMOS/1.0 (Mobile; Linux)");
        return c;
    }

    public static void TriggerBackgroundRefresh(Boolean force = false)
    {
        Int64 now = Environment.TickCount64;
        if (_fetchInFlight || (!force && now - _lastAttemptMs < 300_000))
        {
            return;
        }

        _fetchInFlight = true;
        _lastAttemptMs = now;

        _ = Task.Run(async () =>
        {
            try
            {
                using HttpResponseMessage resp = await Http.GetAsync(FeedEndpoint).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return;
                }

                String json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!TryParseFeedJson(json, out DailyTodayEdition parsed, out String? imageUrl))
                {
                    return;
                }

                Directory.CreateDirectory("/data/lumos");
                File.WriteAllText(CacheJsonPath, json);

                if (!String.IsNullOrWhiteSpace(imageUrl) &&
                    (imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     imageUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        Byte[] imgBytes = await Http.GetByteArrayAsync(imageUrl).ConfigureAwait(false);
                        if (imgBytes.Length > 256 && imgBytes[0] == 0x89 && imgBytes[1] == 0x50)
                        {
                            File.WriteAllBytes(CacheImgPath, imgBytes);
                            parsed = parsed with { ImagePath = CacheImgPath };
                        }
                    }
                    catch { }
                }

                _current = parsed;
                _hasFreshUpdate = true;
            }
            catch
            {
                // Offline or endpoint not yet live — keep bundled/cached edition silently.
            }
            finally
            {
                _fetchInFlight = false;
            }
        });
    }

    public static DailyTodayEdition LoadCachedOrDefault()
    {
        try
        {
            if (File.Exists(CacheJsonPath))
            {
                String json = File.ReadAllText(CacheJsonPath, Encoding.UTF8);
                if (TryParseFeedJson(json, out DailyTodayEdition parsed, out _))
                {
                    return parsed;
                }
            }
        }
        catch { }

        return new DailyTodayEdition(
            Kicker: "THE WEEKEND EDITION",
            TitleLine1: "Weekend",
            TitleLine2: "Escapes",
            Subtitle: "5 great getaways nearby",
            LinkUrl: "file:///opt/lumos/weekend.html",
            ImagePath: DefaultHeroPath,
            IsLiveFeed: false);
    }

    private static Boolean TryParseFeedJson(String json, out DailyTodayEdition edition, out String? imageUrl)
    {
        edition = default!;
        imageUrl = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            String kicker = ReadProp(root, "kicker") ?? "TODAY'S EDITION";
            String title = ReadProp(root, "title") ?? String.Empty;
            if (String.IsNullOrWhiteSpace(title)) return false;

            String subtitle = ReadProp(root, "subtitle") ?? String.Empty;
            String link = ReadProp(root, "link_url") ?? ReadProp(root, "url") ?? "https://lumosopensource.com/browse";
            imageUrl = ReadProp(root, "image_url");

            String line1 = title;
            String line2 = String.Empty;
            Int32 sp = title.IndexOf(' ');
            if (sp > 0 && title.Length > 10)
            {
                line1 = title[..sp].Trim();
                line2 = title[(sp + 1)..].Trim();
            }

            String imgPath = File.Exists(CacheImgPath) ? CacheImgPath : DefaultHeroPath;
            edition = new DailyTodayEdition(kicker.ToUpperInvariant(), line1, line2, subtitle, link, imgPath, IsLiveFeed: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static String? ReadProp(JsonElement obj, String name)
    {
        if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            String? s = el.GetString();
            if (!String.IsNullOrWhiteSpace(s)) return s.Trim();
        }

        return null;
    }
}

/// <summary>
/// Cross-process toast bridge so standalone apps can trigger the canonical slim LUMOS toast
/// and guarantee every toast is logged into Timeline.
/// </summary>
public static class LumosToastBridge
{
    public const String ToastIpcPath = "/run/lumos-toast.msg";

    public static void Emit(String appId, String appName, String message)
    {
        String cleanMsg = message.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        String cleanName = appName.Replace('|', ' ').Trim();
        String cleanId = String.IsNullOrWhiteSpace(appId) ? "lumos" : appId.Trim().ToLowerInvariant();
        try
        {
            File.WriteAllText(ToastIpcPath, $"{cleanId}|{cleanName}|{cleanMsg}\n");
        }
        catch { }

        LumosTimelineStore.AppendEvent(cleanId, cleanName, cleanName, cleanMsg);
    }

    public static Boolean TryConsume(out String appId, out String appName, out String message)
    {
        appId = String.Empty;
        appName = String.Empty;
        message = String.Empty;
        try
        {
            if (!File.Exists(ToastIpcPath)) return false;
            String raw = File.ReadAllText(ToastIpcPath, Encoding.UTF8).Trim();
            File.Delete(ToastIpcPath);
            String[] p = raw.Split('|', 3);
            if (p.Length == 3 && !String.IsNullOrWhiteSpace(p[2]))
            {
                appId = p[0].Trim();
                appName = p[1].Trim();
                message = p[2].Trim();
                return true;
            }
        }
        catch { }

        return false;
    }
}

/// <summary>
/// Tracks user-uninstalled optional apps (/data/lumos/uninstalled_apps.cfg) while protecting Settings.
/// User-installed apps under /data/lumos/apps/&lt;id&gt; are also removed from disk cleanly.
/// </summary>
public static class LumosUninstalledAppsStore
{
    private const String StorePath = "/data/lumos/uninstalled_apps.cfg";

    public static Boolean CanUninstall(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        return norm is not "settings" and not "marketplace";
    }

    public static HashSet<String> LoadHiddenSet()
    {
        HashSet<String> set = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(StorePath))
            {
                String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String id = lines[i].Trim().ToLowerInvariant();
                    if (!String.IsNullOrEmpty(id)) set.Add(id);
                }
            }
        }
        catch { }

        return set;
    }

    public static Boolean UninstallApp(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        if (!CanUninstall(norm)) return false;

        try
        {
            String userDir = Path.Combine("/data/lumos/apps", norm);
            if (Directory.Exists(userDir))
            {
                Directory.Delete(userDir, recursive: true);
            }

            HashSet<String> hidden = LoadHiddenSet();
            hidden.Add(norm);
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllLines(StorePath, hidden);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RestoreApp(String appId)
    {
        try
        {
            HashSet<String> hidden = LoadHiddenSet();
            if (hidden.Remove(appId.Trim().ToLowerInvariant()))
            {
                Directory.CreateDirectory("/data/lumos");
                File.WriteAllLines(StorePath, hidden);
            }
        }
        catch { }
    }
}
