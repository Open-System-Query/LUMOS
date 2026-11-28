namespace LUMOS.Core;

public static class OsCatalogData
{
    public static IReadOnlyList<OsAppEntry> CreateInstalledApps()
    {
        List<OsAppEntry> apps =
        [
            new(
                Id: "browser",
                Name: "Browser",
                BrandHex: "#0F6E8C",
                IconGlyph: "\uf0ac",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Lightweight web browser built for fast page loading on low-memory devices.",
                SupportedActions: ["Open Browser"]),
            new(
                Id: "calculator",
                Name: "Calculator",
                BrandHex: "#2F5D62",
                IconGlyph: "\uf1ec",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Standard, scientific calculator, and real-time unit converter.",
                SupportedActions: ["Open Calculator"]),
            new(
                Id: "calendar",
                Name: "Calendar",
                BrandHex: "#1E4E79",
                IconGlyph: "\uf073",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Monthly schedule, events, and live daily feature feed.",
                SupportedActions: ["Open Calendar", "Add event"]),
            new(
                Id: "camera",
                Name: "Camera",
                BrandHex: "#2D3642",
                IconGlyph: "\uf030",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Direct camera viewfinder wired to hardware focus and shutter buttons.",
                SupportedActions: ["Open Camera", "Take photo"],
                NativeAppId: "wpo.camera"),
            new(
                Id: "clock",
                Name: "Clock",
                BrandHex: "#2058B8",
                IconGlyph: "\uf017",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Alarms, world clocks, precision stopwatch, and countdown timer.",
                SupportedActions: ["Open Clock", "Set alarm"]),
            new(
                Id: "compass",
                Name: "Compass",
                BrandHex: "#1B6678",
                IconGlyph: "\uf14e",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Tilt-compensated magnetic compass, spirit level, and live hardware sensors.",
                SupportedActions: ["Open Compass"]),
            new(
                Id: "files",
                Name: "Files",
                BrandHex: "#1E5F8A",
                IconGlyph: "\uf07b",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Browse real local storage, media, and system files.",
                SupportedActions: ["Browse /data", "Browse /media"]),
            new(
                Id: "music",
                Name: "Music",
                BrandHex: "#A61C63",
                IconGlyph: "\uf001",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Direct ALSA audio playback for local music tracks.",
                SupportedActions: ["Open Music"],
                UseThemeAccent: true),
            new(
                Id: "notes",
                Name: "Notes",
                BrandHex: "#B5651D",
                IconGlyph: "\uf249",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Local persistent notes stored on device.",
                SupportedActions: ["New note"]),
            new(
                Id: "people",
                Name: "People",
                BrandHex: "#8E3B59",
                IconGlyph: "\uf2b9",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Local contacts directory with favorites and search.",
                SupportedActions: ["Open People", "Add contact"]),
            new(
                Id: "photos",
                Name: "Photos",
                BrandHex: "#4B5D67",
                IconGlyph: "\uf03e",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "View local images and captures stored on device.",
                SupportedActions: ["Open Photos"]),
            new(
                Id: "radio",
                Name: "FM Radio",
                BrandHex: "#0078D7",
                IconGlyph: "\uf519",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Hardware WCN3680 IRIS FM radio tuner (uses wired earphones as antenna).",
                SupportedActions: ["Open FM Radio"],
                NativeAppId: "wpo.radio"),
            new(
                Id: "recorder",
                Name: "Recorder",
                BrandHex: "#A83232",
                IconGlyph: "\uf130",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Direct ALSA 48 kHz voice recorder with live waveform and WAV library.",
                SupportedActions: ["Open Recorder", "New recording"]),
            new(
                Id: "settings",
                Name: "Settings",
                BrandHex: "#3A4252",
                IconGlyph: "\uf013",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS System",
                CompatibilityNote: "Display brightness, theme, accent, language, Wi-Fi, battery saver, and hardware diagnostics.",
                SupportedActions: ["Open Settings", "Open Personalization", "Open Battery"],
                NativeAppId: "wpo.settings"),
            new(
                Id: "tasks",
                Name: "Tasks",
                BrandHex: "#3D6B48",
                IconGlyph: "\uf0ae",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "To-do lists, reminders, priorities, and Timeline alerts.",
                SupportedActions: ["Open Tasks", "New task"]),
            new(
                Id: "terminal",
                Name: "Terminal",
                BrandHex: "#1F262E",
                IconGlyph: "\uf120",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Interactive local Linux shell with on-screen keyboard.",
                SupportedActions: ["Open Terminal"]),
            new(
                Id: "mail",
                Name: "Mail",
                BrandHex: "#0078D4",
                IconGlyph: "\uf0e0",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "POP3, IMAP, and SMTP email client with Gmail, Outlook, iCloud, Yahoo, and Fastmail presets.",
                SupportedActions: ["Open Mail", "Compose"]),
            new(
                Id: "maps",
                Name: "Maps",
                BrandHex: "#2D7A4E",
                IconGlyph: "\uf279",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "OpenStreetMap tile maps with offline cache, search, pins, and compass heading.",
                SupportedActions: ["Open Maps", "Search places"]),
            new(
                Id: "messenger",
                Name: "Messenger",
                BrandHex: "#0084FF",
                IconGlyph: "\uf086",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "End-to-end encrypted messaging with interoperable XMPP over TLS support.",
                SupportedActions: ["Open Messenger", "New chat"]),
            new(
                Id: "video",
                Name: "Video",
                BrandHex: "#7A2E8E",
                IconGlyph: "\uf03d",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Local video library and widescreen player with scrub, speed, and aspect controls.",
                SupportedActions: ["Open Video"]),
            new(
                Id: "marketplace",
                Name: "Marketplace",
                BrandHex: "#D9006C",
                IconGlyph: "\uf290",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Official Marketplace for signed .lumos apps and LUMUI design packs.",
                SupportedActions: ["Open Marketplace"]),
            new(
                Id: "weather",
                Name: "Weather",
                BrandHex: "#1F6FA3",
                IconGlyph: "\uf6c4",
                IsBrandIcon: false,
                RuntimeLabel: "LUMOS Native",
                CompatibilityNote: "Live Open-Meteo current conditions, hourly timeline, and 7-day forecast.",
                SupportedActions: ["Open Weather"])
        ];

        apps.Sort((a, b) => String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return apps;
    }

    public static List<RunningWindowInfo> CreateInitialOpenPreviews()
    {
        return [];
    }

    public static List<TimelineItemEntry> CreateInitialTimeline()
    {
        return [];
    }

    public static IReadOnlyList<OsLocalFileEntry> LocalFiles => CreateLocalFiles();

    public static IReadOnlyList<OsContactEntry> Contacts => CreateContacts();

    public static IReadOnlyList<OsLocalFileEntry> CreateLocalFiles()
    {
        List<OsLocalFileEntry> files = [];
        try
        {
            String[] roots = OperatingSystem.IsLinux()
                ? ["/data", "/data/media", "/tmp"]
                : [];
            for (Int32 r = 0; r < roots.Length; r++)
            {
                if (!Directory.Exists(roots[r]))
                {
                    continue;
                }

                String[] entries = Directory.GetFiles(roots[r]);
                for (Int32 i = 0; i < entries.Length && files.Count < 30; i++)
                {
                    FileInfo fi = new(entries[i]);
                    String sizeText = fi.Length >= 1048576
                        ? $"{fi.Length / 1048576.0:F1} MB"
                        : $"{Math.Max(1, fi.Length / 1024)} KB";
                    files.Add(new OsLocalFileEntry(
                        Name: fi.Name,
                        Detail: $"{roots[r]} ({sizeText})",
                        IconGlyph: "\uf15b"));
                }
            }
        }
        catch
        {
            // Ignore unreadable paths.
        }

        return files;
    }

    public static IReadOnlyList<OsContactEntry> CreateContacts()
    {
        List<OsContactEntry> list = [];
        try
        {
            const String path = "/data/lumos/contacts.cfg";
            if (!File.Exists(path)) return list;
            String[] lines = File.ReadAllLines(path);
            for (Int32 i = 0; i < lines.Length && list.Count < 100; i++)
            {
                String[] p = lines[i].Split('|');
                if (p.Length < 7) continue;
                String name = p[1].Trim();
                if (String.IsNullOrEmpty(name)) continue;
                String detail = !String.IsNullOrWhiteSpace(p[2]) ? p[2].Trim() : (!String.IsNullOrWhiteSpace(p[3]) ? p[3].Trim() : p[4].Trim());
                list.Add(new OsContactEntry(name, detail, "people"));
            }
        }
        catch
        {
            // Ignore unreadable contacts file.
        }

        return list;
    }
}
