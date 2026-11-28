using System.Globalization;
using System.Text;

namespace LUMOS.Sdk;

public enum AudioChannelRoute
{
    MixMono = 0,
    Channel0 = 1,
    Channel1 = 2,
    Stereo = 3
}

public sealed record AudioMicProfile(
    String Id,
    String ShortLabel,
    String Description,
    Int32 RequestedHwChannels,
    AudioChannelRoute Route,
    Int32 HwGainAutoDb,
    Int32 HwGainRawDb,
    IReadOnlyList<String> SysfsRouteCommands)
{
    public Int32 OutputChannels => Route == AudioChannelRoute.Stereo ? 2 : 1;
}

public sealed record AudioMixerWrite(String ControlName, Int32 Value);

public sealed record AudioHalProfile(
    String DeviceLabel,
    Boolean HasHighSplCapsules,
    IReadOnlyList<String> CaptureDevices,
    IReadOnlyList<AudioMixerWrite> MixerInitWrites,
    String MixerGainControl,
    Int32 MixerGainMax,
    String? RegSysfsPath,
    IReadOnlyList<String> RegInitCommands,
    IReadOnlyList<String> RegGainCommandTemplates,
    Int32 HwGainMinDb,
    Int32 HwGainMaxDb,
    IReadOnlyList<AudioMicProfile> Microphones,
    String? HeadphoneDetectSysfs = null,
    Boolean HeadphoneDetectInvert = false);

/// <summary>
/// Device-agnostic Audio HAL configuration loader for LUMOS OS.
/// Reads an optional device-BSP descriptor from /etc/lumos/audio-hal.cfg or the BSP data path
/// so device-specific codec registers and multi-microphone topologies stay strictly inside each
/// device BSP package, while LUMOS falls back cleanly to standard generic Linux ALSA capture
/// on any device without a custom profile.
/// </summary>
public static class LumosAudioHal
{
    public const String DataHalConfigPath = "/data/wpo-audio-hal.cfg";
    public const String EtcHalConfigPath = "/etc/lumos/audio-hal.cfg";

    private static readonly Object Sync = new();
    private static AudioHalProfile? _cached;

    public static AudioHalProfile ActiveProfile
    {
        get
        {
            lock (Sync)
            {
                _cached ??= LoadProfileFromDisk();
                return _cached;
            }
        }
    }

    public static void Reload()
    {
        lock (Sync)
        {
            _cached = LoadProfileFromDisk();
        }
    }

    public static AudioHalProfile CreateGenericAlsaProfile()
    {
        return new AudioHalProfile(
            DeviceLabel: "Built-in microphone",
            HasHighSplCapsules: false,
            CaptureDevices: ["/dev/snd/pcmC0D0c", "/dev/snd/pcmC0D1c", "/dev/snd/pcmC0D2c", "/dev/snd/pcmC0D3c", "/dev/snd/pcmC0D4c"],
            MixerInitWrites: [],
            MixerGainControl: "Mic Capture Volume",
            MixerGainMax: 20,
            RegSysfsPath: null,
            RegInitCommands: [],
            RegGainCommandTemplates: [],
            HwGainMinDb: 0,
            HwGainMaxDb: 24,
            Microphones:
            [
                new AudioMicProfile(
                    Id: "default",
                    ShortLabel: "Default",
                    Description: "Built-in microphone",
                    RequestedHwChannels: 1,
                    Route: AudioChannelRoute.Channel0,
                    HwGainAutoDb: 20,
                    HwGainRawDb: 12,
                    SysfsRouteCommands: [])
            ]);
    }

    private static AudioHalProfile LoadProfileFromDisk()
    {
        try
        {
            String? path = File.Exists(DataHalConfigPath)
                ? DataHalConfigPath
                : (File.Exists(EtcHalConfigPath) ? EtcHalConfigPath : null);
            if (!String.IsNullOrEmpty(path))
            {
                return ParseProfileText(File.ReadAllText(path, Encoding.UTF8));
            }
        }
        catch
        {
            // Fall back cleanly to generic ALSA profile.
        }

        return CreateGenericAlsaProfile();
    }

    public static AudioHalProfile ParseProfileText(String text)
    {
        AudioHalProfile fallback = CreateGenericAlsaProfile();
        if (String.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        String deviceLabel = fallback.DeviceLabel;
        Boolean hasHighSpl = false;
        List<String> captureDevices = [];
        List<AudioMixerWrite> mixerInit = [];
        String mixerGainControl = fallback.MixerGainControl;
        Int32 mixerGainMax = fallback.MixerGainMax;
        String? regSysfs = null;
        List<String> regInit = [];
        List<String> regGainTemplates = [];
        Int32 hwGainMin = 0;
        Int32 hwGainMax = 40;
        List<AudioMicProfile> mics = [];
        String? headphoneDetectSysfs = null;
        Boolean headphoneDetectInvert = false;

        String[] lines = text.Split('\n');
        for (Int32 i = 0; i < lines.Length; i++)
        {
            String line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            Int32 eq = line.IndexOf('=');
            if (eq <= 0) continue;

            String key = line[..eq].Trim().ToLowerInvariant();
            String val = line[(eq + 1)..].Trim();

            switch (key)
            {
                case "device_label":
                    if (val.Length > 0) deviceLabel = val;
                    break;
                case "has_high_spl":
                    hasHighSpl = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "capture_devices":
                    foreach (String dev in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (dev.StartsWith("/dev/", StringComparison.Ordinal))
                        {
                            captureDevices.Add(dev);
                        }
                    }

                    break;
                case "mixer_init":
                    foreach (String item in val.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        Int32 sep = item.LastIndexOf(':');
                        if (sep > 0 && Int32.TryParse(item[(sep + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 mv))
                        {
                            mixerInit.Add(new AudioMixerWrite(item[..sep].Trim(), mv));
                        }
                    }

                    break;
                case "mixer_gain_ctl":
                    if (val.Length > 0) mixerGainControl = val;
                    break;
                case "mixer_gain_max":
                    if (Int32.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 mgm))
                    {
                        mixerGainMax = Math.Clamp(mgm, 0, 127);
                    }

                    break;
                case "reg_sysfs":
                    if (val.StartsWith("/sys/", StringComparison.Ordinal)) regSysfs = val;
                    break;
                case "headphone_detect_sysfs":
                    if (val.StartsWith("/sys/", StringComparison.Ordinal)) headphoneDetectSysfs = val;
                    break;
                case "headphone_detect_invert":
                    headphoneDetectInvert = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "reg_init":
                    foreach (String cmd in val.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        regInit.Add(cmd);
                    }

                    break;
                case "reg_gain_cmds":
                    foreach (String cmd in val.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        regGainTemplates.Add(cmd);
                    }

                    break;
                case "hw_gain_min":
                    if (Int32.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 gmin))
                    {
                        hwGainMin = Math.Clamp(gmin, 0, 60);
                    }

                    break;
                case "hw_gain_max":
                    if (Int32.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 gmax))
                    {
                        hwGainMax = Math.Clamp(gmax, hwGainMin, 60);
                    }

                    break;
                case "mic":
                    // Format: id|ShortLabel|Description|hwChannels|route(ch0/ch1/stereo/mix)|autoGainDb|rawGainDb[|sysfsCmd1;sysfsCmd2]
                    String[] p = val.Split('|');
                    if (p.Length >= 7)
                    {
                        String id = p[0].Trim().ToLowerInvariant();
                        String shortLbl = p[1].Trim();
                        String desc = p[2].Trim();
                        Int32 hwCh = Int32.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 hc) ? Math.Clamp(hc, 1, 2) : 1;
                        AudioChannelRoute route = p[4].Trim().ToLowerInvariant() switch
                        {
                            "ch0" or "left" => AudioChannelRoute.Channel0,
                            "ch1" or "right" => AudioChannelRoute.Channel1,
                            "stereo" => AudioChannelRoute.Stereo,
                            _ => AudioChannelRoute.MixMono
                        };
                        Int32 autoDb = Int32.TryParse(p[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 adb) ? Math.Clamp(adb, 0, 60) : 24;
                        Int32 rawDb = Int32.TryParse(p[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 rdb) ? Math.Clamp(rdb, 0, 60) : 12;
                        List<String> routeCmds = [];
                        if (p.Length >= 8 && !String.IsNullOrWhiteSpace(p[7]))
                        {
                            foreach (String rc in p[7].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            {
                                routeCmds.Add(rc);
                            }
                        }

                        if (!String.IsNullOrEmpty(id) && !String.IsNullOrEmpty(shortLbl))
                        {
                            mics.Add(new AudioMicProfile(id, shortLbl, desc, hwCh, route, autoDb, rawDb, routeCmds));
                        }
                    }

                    break;
            }
        }

        return new AudioHalProfile(
            DeviceLabel: deviceLabel,
            HasHighSplCapsules: hasHighSpl,
            CaptureDevices: captureDevices.Count > 0 ? captureDevices : fallback.CaptureDevices,
            MixerInitWrites: mixerInit,
            MixerGainControl: mixerGainControl,
            MixerGainMax: mixerGainMax,
            RegSysfsPath: regSysfs,
            RegInitCommands: regInit,
            RegGainCommandTemplates: regGainTemplates,
            HwGainMinDb: hwGainMin,
            HwGainMaxDb: Math.Max(hwGainMin, hwGainMax),
            Microphones: mics.Count > 0 ? mics : fallback.Microphones,
            HeadphoneDetectSysfs: headphoneDetectSysfs,
            HeadphoneDetectInvert: headphoneDetectInvert);
    }

    public static void ApplySysfsInitAndRoute(AudioHalProfile profile, AudioMicProfile mic, Int32 gainDb, StringBuilder? diag)
    {
        if (String.IsNullOrEmpty(profile.RegSysfsPath) || !File.Exists(profile.RegSysfsPath))
        {
            return;
        }

        try
        {
            for (Int32 i = 0; i < profile.RegInitCommands.Count; i++)
            {
                WriteSysfsCommand(profile.RegSysfsPath, profile.RegInitCommands[i]);
            }

            for (Int32 i = 0; i < mic.SysfsRouteCommands.Count; i++)
            {
                WriteSysfsCommand(profile.RegSysfsPath, mic.SysfsRouteCommands[i]);
            }

            ApplySysfsGain(profile, gainDb, diag);
            diag?.AppendLine($"HAL audio profile '{profile.DeviceLabel}' mic='{mic.Id}' applied ({profile.RegInitCommands.Count} init, {mic.SysfsRouteCommands.Count} route cmds)");
        }
        catch (Exception ex)
        {
            diag?.AppendLine($"WARN: HAL sysfs audio init exception: {ex.Message}");
        }
    }

    public static void ApplySysfsGain(AudioHalProfile profile, Int32 gainDb, StringBuilder? diag)
    {
        if (String.IsNullOrEmpty(profile.RegSysfsPath) ||
            profile.RegGainCommandTemplates.Count == 0 ||
            !File.Exists(profile.RegSysfsPath))
        {
            return;
        }

        Int32 clamped = Math.Clamp(gainDb, profile.HwGainMinDb, profile.HwGainMaxDb);
        String hex = $"0x{clamped:x2}";
        String dec = clamped.ToString(CultureInfo.InvariantCulture);
        Boolean allOk = true;
        for (Int32 i = 0; i < profile.RegGainCommandTemplates.Count; i++)
        {
            String cmd = profile.RegGainCommandTemplates[i]
                .Replace("{hex}", hex, StringComparison.OrdinalIgnoreCase)
                .Replace("{dec}", dec, StringComparison.OrdinalIgnoreCase);
            allOk &= WriteSysfsCommand(profile.RegSysfsPath, cmd);
        }

        diag?.AppendLine($"HAL gain <- +{clamped} dB ({hex}) ok={allOk}");
    }

    private static Boolean WriteSysfsCommand(String path, String cmd)
    {
        try
        {
            File.WriteAllText(path, cmd + "\n", Encoding.ASCII);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Boolean TryDetectHardwareHeadphones(out Boolean connected)
    {
        connected = false;
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        AudioHalProfile profile = ActiveProfile;
        if (!String.IsNullOrEmpty(profile.HeadphoneDetectSysfs) &&
            TryReadSysfsJackState(profile.HeadphoneDetectSysfs, profile.HeadphoneDetectInvert, out connected))
        {
            return true;
        }

        if (TryReadSysfsJackState("/sys/class/switch/h2w/state", invert: false, out connected))
        {
            return true;
        }

        try
        {
            const String extconRoot = "/sys/class/extcon";
            if (Directory.Exists(extconRoot))
            {
                foreach (String extDir in Directory.EnumerateDirectories(extconRoot))
                {
                    if (TryReadExtconHeadphones(extDir, out connected))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable extcon sysfs entries.
        }

        return false;
    }

    private static Boolean TryReadSysfsJackState(String path, Boolean invert, out Boolean connected)
    {
        connected = false;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            String raw = File.ReadAllText(path, Encoding.ASCII).Trim();
            if (raw.Length == 0)
            {
                return false;
            }

            Boolean state;
            if (Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 num))
            {
                state = num > 0;
            }
            else
            {
                state = raw.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                        raw.Equals("on", StringComparison.OrdinalIgnoreCase) ||
                        raw.Equals("headphone", StringComparison.OrdinalIgnoreCase) ||
                        raw.Equals("headphones", StringComparison.OrdinalIgnoreCase) ||
                        raw.Equals("headset", StringComparison.OrdinalIgnoreCase);
            }

            connected = invert ? !state : state;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Boolean TryReadExtconHeadphones(String extDir, out Boolean connected)
    {
        connected = false;
        try
        {
            foreach (String cableDir in Directory.EnumerateDirectories(extDir, "cable.*"))
            {
                String namePath = Path.Combine(cableDir, "name");
                String statePath = Path.Combine(cableDir, "state");
                if (!File.Exists(namePath) || !File.Exists(statePath)) continue;

                String name = File.ReadAllText(namePath, Encoding.ASCII).Trim();
                if (name.Contains("HEADPHONE", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("HEADSET", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryReadSysfsJackState(statePath, invert: false, out connected))
                    {
                        return true;
                    }
                }
            }

            String summaryPath = Path.Combine(extDir, "state");
            if (File.Exists(summaryPath))
            {
                String[] lines = File.ReadAllLines(summaryPath, Encoding.ASCII);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String line = lines[i].Trim();
                    Int32 eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    String key = line[..eq].Trim();
                    if (key.Contains("HEADPHONE", StringComparison.OrdinalIgnoreCase) ||
                        key.Contains("HEADSET", StringComparison.OrdinalIgnoreCase))
                    {
                        connected = line[(eq + 1)..].Trim() == "1";
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore sysfs read failure.
        }

        return false;
    }
}
