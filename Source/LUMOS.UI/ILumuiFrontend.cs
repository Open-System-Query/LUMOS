using System.Globalization;

namespace LUMOS.UI;

/// <summary>
/// Pluggable UI frontend contract adhering to the LUMUI specification.
/// Powers the pure .NET 11 NativeAOT LUMOS LiteShell framebuffer frontend across
/// 256 MB - 2 GB+ devices with consistent editorial typography, theme tokens, and surfaces.
/// </summary>
public interface ILumuiFrontend
{
    String FrontendId { get; }

    String DisplayName { get; }

    Int32 MinimumRamMegabytes { get; }

    Boolean SupportsHardwareGpu { get; }

    void ApplyTheme(WpoThemePalette palette);

    void RenderSurface(LumuiSurfaceDocument surface);
}

public sealed record LumuiFrontendDescriptor(
    String Id,
    String Name,
    Int32 MinimumRamMegabytes,
    Boolean SupportsGpu,
    String ExecutablePath);

public static class LumosUiBackendSelector
{
    public const String ConfigPath = "/data/lumos/ui-backend";
    public const String SystemConfigPath = "/etc/lumos/ui-backend";

    public static IReadOnlyList<LumuiFrontendDescriptor> AvailableFrontends { get; } =
    [
        new(
            Id: "liteshell",
            Name: "LUMOS .NET 11 NativeAOT LUMUI Frontend (60 FPS, 256 MB RAM ready)",
            MinimumRamMegabytes: 64,
            SupportsGpu: true,
            ExecutablePath: "/opt/lumos/bin/lumos-shell")
    ];

    public static String ReadConfiguredMode()
    {
        String[] candidates = [ConfigPath, SystemConfigPath];
        for (Int32 i = 0; i < candidates.Length; i++)
        {
            try
            {
                if (File.Exists(candidates[i]))
                {
                    String val = File.ReadAllText(candidates[i]).Trim().ToLowerInvariant();
                    if (val is "auto" or "liteshell")
                    {
                        return val;
                    }
                }
            }
            catch
            {
                // Ignore read failure on read-only paths.
            }
        }

        return "auto";
    }

    public static void SaveConfiguredMode(String mode)
    {
        String normalized = mode.Trim().ToLowerInvariant();
        if (normalized is not ("auto" or "liteshell"))
        {
            normalized = "auto";
        }

        try
        {
            String? dir = Path.GetDirectoryName(ConfigPath);
            if (!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(ConfigPath, normalized + "\n");
        }
        catch
        {
            // Ignore when running outside Linux device storage.
        }
    }

    public static Int32 ReadTotalRamMegabytes()
    {
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                String[] lines = File.ReadAllLines("/proc/meminfo");
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        String[] parts = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && Int64.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int64 kb))
                        {
                            return (Int32)(kb / 1024);
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to default when /proc/meminfo is unavailable.
        }

        return 1024;
    }

    public static String ResolveActiveFrontendId()
    {
        return "liteshell";
    }
}
