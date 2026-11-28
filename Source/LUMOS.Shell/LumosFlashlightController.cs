using System.Globalization;
using System.Text;

namespace LUMOS.Shell;

/// <summary>
/// Hardware Camera Flash / Flashlight LED controller for LUMOS OS (PM8941 0xD300 / sysfs LED class).
/// Drives /sys/class/leds/wpo:flash_torch (or any *flash* / *torch* sysfs LED) with safe continuous
/// torch current and synchronizes on/off state across Shell Quick Actions and Camera via /run/lumos-flashlight.
/// </summary>
internal static class LumosFlashlightController
{
    private const String RuntimeStatePath = "/run/lumos-flashlight";

    private static String? _cachedLedDir;
    private static Boolean _probed;

    public static Boolean HasHardwareFlashLed => ResolveLedDirectory() is not null;

    public static String? ResolveLedDirectory()
    {
        if (_probed) return _cachedLedDir;
        _probed = true;

        try
        {
            const String preferred = "/sys/class/leds/wpo:flash_torch";
            if (Directory.Exists(preferred) && File.Exists(Path.Combine(preferred, "brightness")))
            {
                _cachedLedDir = preferred;
                return _cachedLedDir;
            }

            if (!Directory.Exists("/sys/class/leds")) return null;
            String[] dirs = Directory.GetDirectories("/sys/class/leds");
            for (Int32 i = 0; i < dirs.Length; i++)
            {
                String name = Path.GetFileName(dirs[i]);
                if ((name.Contains("flash", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("torch", StringComparison.OrdinalIgnoreCase)) &&
                    File.Exists(Path.Combine(dirs[i], "brightness")))
                {
                    _cachedLedDir = dirs[i];
                    return _cachedLedDir;
                }
            }
        }
        catch { }

        return null;
    }

    public static Boolean IsTorchOn()
    {
        String? dir = ResolveLedDirectory();
        if (dir is not null)
        {
            try
            {
                String raw = File.ReadAllText(Path.Combine(dir, "brightness"), Encoding.UTF8).Trim();
                if (Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 val))
                {
                    return val > 0;
                }
            }
            catch { }
        }

        try
        {
            if (File.Exists(RuntimeStatePath))
            {
                return File.ReadAllText(RuntimeStatePath, Encoding.UTF8).Trim() == "1";
            }
        }
        catch { }

        return false;
    }

    public static Boolean SetTorch(Boolean on, Int32 levelPct = 70)
    {
        String? dir = ResolveLedDirectory();
        if (dir is null)
        {
            WriteRuntimeState(false);
            return false;
        }

        try
        {
            String bPath = Path.Combine(dir, "brightness");
            String mPath = Path.Combine(dir, "max_brightness");
            Int32 max = 200;
            if (File.Exists(mPath) &&
                Int32.TryParse(File.ReadAllText(mPath, Encoding.UTF8).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 parsed) &&
                parsed > 0)
            {
                max = parsed;
            }

            Int32 val = on ? Math.Clamp((max * Math.Clamp(levelPct, 10, 100)) / 100, 1, max) : 0;
            File.WriteAllText(bPath, val.ToString(CultureInfo.InvariantCulture) + "\n");
            WriteRuntimeState(on);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Boolean ToggleTorch(Int32 levelPct = 70)
    {
        Boolean next = !IsTorchOn();
        return SetTorch(next, levelPct);
    }

    public static void PulseCameraFlash(Int32 durationMs = 150)
    {
        if (!HasHardwareFlashLed) return;
        Boolean wasOn = IsTorchOn();
        SetTorch(true, levelPct: 100);
        Thread t = new(() =>
        {
            Thread.Sleep(Math.Clamp(durationMs, 40, 400));
            SetTorch(wasOn, levelPct: 70);
        })
        {
            IsBackground = true,
            Name = "lumos-flash-pulse"
        };
        t.Start();
    }

    private static void WriteRuntimeState(Boolean on)
    {
        try
        {
            File.WriteAllText(RuntimeStatePath, on ? "1\n" : "0\n");
        }
        catch { }
    }
}
