using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LUMOS.Core;

public sealed record LumosPackageEntry(
    String Id,
    String Name,
    String Summary,
    String Category,
    String Version,
    String Backend,
    String PackageName,
    String ExecCommand,
    String IconGlyph,
    String BrandHex,
    Boolean IsInstalled);

public sealed record LumosRunningProcess(
    String AppId,
    String Title,
    Int32 Pid,
    Int32 RssMegabytes,
    String CommandLine);

/// <summary>
/// Two-layer LUMOS application &amp; package manager:
///   Layer 1: First-party .lumosapp manifests in /opt/lumos/apps/&lt;id&gt;/app.cfg (zero third-party lock-in)
///   Layer 2: Pluggable xbps backend for installing upstream ARMv7 Linux apps (Firefox, VLC, etc.)
///            which automatically registers .lumosapp launcher manifests on install.
/// Also launches real separate Linux OS processes and tracks real PIDs for Multitasking.
/// </summary>
public sealed class LumosPackageManager
{
    public const String AppsRoot = "/opt/lumos/apps";
    public const String DataAppsRoot = "/data/lumos/apps";

    private readonly List<LumosRunningProcess> _trackedProcesses = [];

    public static IReadOnlyList<LumosPackageEntry> FeaturedStoreCatalog { get; } =
    [
        new("firefox", "Firefox", "Full-featured open-source web browser", "Internet", "xbps", "xbps", "firefox", "/usr/bin/firefox", "\uf0ac", "#E66000", false),
        new("netsurf", "NetSurf", "Ultra-lightweight core browser for 256-512 MB devices", "Internet", "3.11", "lumos", "netsurf", "/usr/bin/netsurf-gtk", "\uf0ac", "#0F6E8C", false),
        new("vlc", "VLC", "Universal media player for audio and video", "Media", "xbps", "xbps", "vlc", "/usr/bin/vlc", "\uf001", "#FF8800", false),
        new("gimp", "GIMP", "Open-source image editor", "Graphics", "xbps", "xbps", "gimp", "/usr/bin/gimp", "\uf03e", "#5C5543", false),
        new("weston-terminal", "Terminal", "Wayland local shell terminal", "Utilities", "14.0", "lumos", "weston-terminal", "/usr/bin/weston-terminal", "\uf120", "#1F262E", false),
        new("htop", "htop", "Interactive real-time process and CPU monitor", "Utilities", "xbps", "xbps", "htop", "/usr/bin/weston-terminal -- htop", "\uf1de", "#2F5D62", false)
    ];

    public static Boolean IsXbpsAvailable()
    {
        return File.Exists("/usr/bin/xbps-install") || File.Exists("/opt/wpo/bin/xbps-install");
    }

    public static Boolean HasWorkingCameraHardware()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            return Directory.Exists("/dev") && Directory.GetFiles("/dev", "video*").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static Boolean HasFmRadioHardware()
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        try
        {
            if (File.Exists("/dev/radio0"))
            {
                return true;
            }

            if (Directory.Exists("/sys/bus/rpmsg/devices"))
            {
                String[] devs = Directory.GetDirectories("/sys/bus/rpmsg/devices");
                for (Int32 i = 0; i < devs.Length; i++)
                {
                    if (devs[i].Contains("APPS_FM", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore probe errors.
        }

        return false;
    }

    public IReadOnlyList<OsAppEntry> DiscoverInstalledApps()
    {
        Dictionary<String, OsAppEntry> byId = new(StringComparer.OrdinalIgnoreCase);

        // 1. Discover first-party .lumosapp manifests from /opt/lumos/apps and /data/lumos/apps
        String[] appDirs = [AppsRoot, DataAppsRoot];
        for (Int32 r = 0; r < appDirs.Length; r++)
        {
            if (!Directory.Exists(appDirs[r]))
            {
                continue;
            }

            try
            {
                String[] subDirs = Directory.GetDirectories(appDirs[r]);
                for (Int32 i = 0; i < subDirs.Length; i++)
                {
                    String cfgPath = Path.Combine(subDirs[i], "app.cfg");
                    if (!File.Exists(cfgPath))
                    {
                        continue;
                    }

                    OsAppEntry? entry = ParseLumosAppManifest(cfgPath);
                    if (entry is not null)
                    {
                        byId[entry.Id] = entry;
                    }
                }
            }
            catch
            {
                // Ignore unreadable directories.
            }
        }

        // 2. Discover standard /usr/share/applications/*.desktop entries (installed via xbps or Buildroot)
        if (OperatingSystem.IsLinux() && Directory.Exists("/usr/share/applications"))
        {
            try
            {
                String[] desktopFiles = Directory.GetFiles("/usr/share/applications", "*.desktop");
                for (Int32 i = 0; i < desktopFiles.Length; i++)
                {
                    OsAppEntry? entry = ParseDesktopEntry(desktopFiles[i]);
                    if (entry is not null && !byId.ContainsKey(entry.Id))
                    {
                        byId[entry.Id] = entry;
                    }
                }
            }
            catch
            {
                // Ignore unreadable .desktop files.
            }
        }

        // 3. Ensure core LUMOS OS apps exist as real standalone entries (and hide Camera unless /dev/video* exists!)
        IReadOnlyList<OsAppEntry> defaults = OsCatalogData.CreateInstalledApps();
        for (Int32 i = 0; i < defaults.Count; i++)
        {
            OsAppEntry app = defaults[i];
            if (String.Equals(app.Id, "camera", StringComparison.OrdinalIgnoreCase) && !HasWorkingCameraHardware())
            {
                continue;
            }

            if (String.Equals(app.Id, "radio", StringComparison.OrdinalIgnoreCase) && !HasFmRadioHardware())
            {
                continue;
            }

            if (!byId.ContainsKey(app.Id))
            {
                byId[app.Id] = app;
            }
        }

        List<OsAppEntry> sorted = [.. byId.Values];
        sorted.Sort((a, b) => String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return sorted;
    }

    public Boolean TryLaunchExternalProcess(String appId, String title, out Int32 pid, out String statusMessage)
    {
        pid = 0;
        statusMessage = String.Empty;
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        String? execLine = ResolveExecutableForApp(appId);
        if (String.IsNullOrWhiteSpace(execLine))
        {
            return false;
        }

        // Only spawn separate Wayland/GUI windows when a Wayland/X11 display server is active
        Boolean hasWaylandOrX11 = !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
                                  !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        if (!hasWaylandOrX11)
        {
            return false;
        }

        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "/bin/sh",
                Arguments = $"-c \"{execLine.Replace("\"", "\\\"", StringComparison.Ordinal)}\"",
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };

            Process? proc = Process.Start(psi);
            if (proc is not null)
            {
                pid = proc.Id;
                _trackedProcesses.Add(new LumosRunningProcess(appId, title, pid, ReadProcessRssMb(pid), execLine));
                statusMessage = $"Launched {title} (PID {pid})";
                return true;
            }
        }
        catch (Exception ex)
        {
            statusMessage = $"Launch failed: {ex.Message}";
        }

        return false;
    }

    public IReadOnlyList<LumosRunningProcess> GetLiveProcesses()
    {
        List<LumosRunningProcess> alive = [];
        for (Int32 i = 0; i < _trackedProcesses.Count; i++)
        {
            LumosRunningProcess p = _trackedProcesses[i];
            if (OperatingSystem.IsLinux() && Directory.Exists($"/proc/{p.Pid}"))
            {
                alive.Add(p with { RssMegabytes = ReadProcessRssMb(p.Pid) });
            }
        }

        _trackedProcesses.Clear();
        _trackedProcesses.AddRange(alive);
        return alive;
    }

    public Boolean TerminateProcess(Int32 pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
            _trackedProcesses.RemoveAll(p => p.Pid == pid);
            return true;
        }
        catch
        {
            _trackedProcesses.RemoveAll(p => p.Pid == pid);
            return false;
        }
    }

    public static (Boolean Success, String Output) SearchStorePackages(String query)
    {
        if (!OperatingSystem.IsLinux() || !IsXbpsAvailable())
        {
            StringBuilder sb = new();
            for (Int32 i = 0; i < FeaturedStoreCatalog.Count; i++)
            {
                LumosPackageEntry p = FeaturedStoreCatalog[i];
                if (String.IsNullOrWhiteSpace(query) ||
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Summary.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"{p.PackageName} ({p.Version}) - {p.Summary}");
                }
            }

            return (true, sb.ToString());
        }

        String xbpsQuery = File.Exists("/usr/bin/xbps-query") ? "/usr/bin/xbps-query" : "/opt/wpo/bin/xbps-query";
        String safeQ = SanitizeArg(query);
        return RunTool(xbpsQuery, $"-R -s {safeQ}");
    }

    public static (Boolean Success, String Output) InstallPackage(String packageName, String displayName)
    {
        String safePkg = SanitizeArg(packageName);
        if (String.IsNullOrEmpty(safePkg))
        {
            return (false, "Invalid package name");
        }

        if (!OperatingSystem.IsLinux())
        {
            return (false, "Package install runs on LUMOS Linux hardware");
        }

        if (!IsXbpsAvailable())
        {
            return (false, "xbps package backend not installed in rootfs");
        }

        String xbpsInstall = File.Exists("/usr/bin/xbps-install") ? "/usr/bin/xbps-install" : "/opt/wpo/bin/xbps-install";
        (Boolean ok, String output) = RunTool(xbpsInstall, $"-Sy -r /data/lumos/xbps {safePkg}");
        if (ok)
        {
            RegisterInstalledManifest(safePkg, displayName, $"/data/lumos/xbps/usr/bin/{safePkg}");
        }

        return (ok, output);
    }

    public static (Boolean Success, String Output) RemovePackage(String packageName)
    {
        String safePkg = SanitizeArg(packageName);
        if (!OperatingSystem.IsLinux() || !IsXbpsAvailable())
        {
            return (false, "xbps package backend unavailable");
        }

        String xbpsRemove = File.Exists("/usr/bin/xbps-remove") ? "/usr/bin/xbps-remove" : "/opt/wpo/bin/xbps-remove";
        (Boolean ok, String output) = RunTool(xbpsRemove, $"-Ry -r /data/lumos/xbps {safePkg}");
        try
        {
            String dir = Path.Combine(DataAppsRoot, safePkg);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }

        return (ok, output);
    }

    private static void RegisterInstalledManifest(String id, String name, String execPath)
    {
        try
        {
            String dir = Path.Combine(DataAppsRoot, id);
            Directory.CreateDirectory(dir);
            String cfg = $"id={id}\nname={name}\nexec={execPath}\nicon=\\uf135\nbrand=#0F6E8C\nruntime=xbps\n";
            File.WriteAllText(Path.Combine(dir, "app.cfg"), cfg);
        }
        catch
        {
            // Ignore manifest write failure.
        }
    }

    private static String? ResolveExecutableForApp(String appId)
    {
        String[] cfgCandidates =
        [
            Path.Combine(DataAppsRoot, appId, "app.cfg"),
            Path.Combine(AppsRoot, appId, "app.cfg")
        ];
        for (Int32 i = 0; i < cfgCandidates.Length; i++)
        {
            if (File.Exists(cfgCandidates[i]))
            {
                String[] lines = File.ReadAllLines(cfgCandidates[i]);
                for (Int32 j = 0; j < lines.Length; j++)
                {
                    if (lines[j].StartsWith("exec=", StringComparison.OrdinalIgnoreCase))
                    {
                        return lines[j][5..].Trim();
                    }
                }
            }
        }

        return appId.ToLowerInvariant() switch
        {
            "browser" when File.Exists("/usr/bin/netsurf-gtk") => "/usr/bin/netsurf-gtk",
            "browser" when File.Exists("/usr/bin/netsurf") => "/usr/bin/netsurf",
            "browser" when File.Exists("/usr/bin/netsurf-fb") => "/usr/bin/netsurf-fb",
            "firefox" when File.Exists("/data/lumos/xbps/usr/bin/firefox") => "/data/lumos/xbps/usr/bin/firefox",
            "terminal" when File.Exists("/usr/bin/weston-terminal") => "/usr/bin/weston-terminal",
            "notes" or "tasks" or "calculator" or "calendar" or "clock" or "compass" or "people" or "recorder" or "weather" or "maps" or "files" or "music" or "photos" or "radio" or "settings"
                when File.Exists("/opt/wpo/bin/WPO-OS-Shell") => $"/opt/wpo/bin/WPO-OS-Shell --app {appId}",
            _ => null
        };
    }

    private static OsAppEntry? ParseLumosAppManifest(String cfgPath)
    {
        String id = String.Empty;
        String name = String.Empty;
        String brand = "#0F6E8C";
        String icon = "\uf135";
        String runtime = "LUMOS App";
        String exec = String.Empty;

        String[] lines = File.ReadAllLines(cfgPath);
        for (Int32 i = 0; i < lines.Length; i++)
        {
            Int32 eq = lines[i].IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            String k = lines[i][..eq].Trim();
            String v = lines[i][(eq + 1)..].Trim();
            switch (k)
            {
                case "id": id = v; break;
                case "name": name = v; break;
                case "brand": brand = v; break;
                case "icon": icon = v.StartsWith("\\u", StringComparison.Ordinal) && Int32.TryParse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out Int32 cp) ? Char.ConvertFromUtf32(cp) : v; break;
                case "runtime": runtime = v; break;
                case "exec": exec = v; break;
            }
        }

        if (String.IsNullOrWhiteSpace(id) || String.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return new OsAppEntry(
            Id: id,
            Name: name,
            BrandHex: brand,
            IconGlyph: icon,
            IsBrandIcon: false,
            RuntimeLabel: runtime,
            CompatibilityNote: $"Standalone OS executable ({exec})",
            SupportedActions: [$"Open {name}"]);
    }

    private static OsAppEntry? ParseDesktopEntry(String desktopPath)
    {
        String name = String.Empty;
        String exec = String.Empty;
        Boolean noDisplay = false;

        String[] lines = File.ReadAllLines(desktopPath);
        for (Int32 i = 0; i < lines.Length; i++)
        {
            String line = lines[i].Trim();
            if (line.StartsWith("Name=", StringComparison.Ordinal) && name.Length == 0)
            {
                name = line[5..].Trim();
            }
            else if (line.StartsWith("Exec=", StringComparison.Ordinal) && exec.Length == 0)
            {
                exec = line[5..].Trim();
            }
            else if (String.Equals(line, "NoDisplay=true", StringComparison.OrdinalIgnoreCase))
            {
                noDisplay = true;
            }
        }

        if (noDisplay || String.IsNullOrWhiteSpace(name) || String.IsNullOrWhiteSpace(exec))
        {
            return null;
        }

        String id = Path.GetFileNameWithoutExtension(desktopPath).ToLowerInvariant();
        return new OsAppEntry(
            Id: id,
            Name: name,
            BrandHex: "#1E5F8A",
            IconGlyph: "\uf135",
            IsBrandIcon: false,
            RuntimeLabel: "Linux Wayland App",
            CompatibilityNote: exec,
            SupportedActions: [$"Open {name}"]);
    }

    private static Int32 ReadProcessRssMb(Int32 pid)
    {
        try
        {
            String statm = File.ReadAllText($"/proc/{pid}/statm").Trim();
            String[] parts = statm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && Int64.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int64 pages))
            {
                return (Int32)Math.Max(1, (pages * 4096L) / (1024L * 1024L));
            }
        }
        catch
        {
            // Ignore proc read errors.
        }

        return 0;
    }

    private static (Boolean Success, String Output) RunTool(String fileName, String arguments)
    {
        try
        {
            using Process proc = new()
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            String stdout = proc.StandardOutput.ReadToEnd();
            String stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(30_000);
            String combined = String.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (proc.ExitCode == 0, combined.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static String SanitizeArg(String input)
    {
        StringBuilder sb = new();
        for (Int32 i = 0; i < input.Length; i++)
        {
            Char ch = input[i];
            if (Char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' or '+')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
