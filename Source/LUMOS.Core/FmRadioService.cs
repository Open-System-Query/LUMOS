using System.Globalization;

namespace LUMOS.Core;

public sealed record FmRadioStatus(
    Boolean IsPoweredOn,
    Boolean HardwareDetected,
    Boolean EarphoneAntennaConnected,
    Boolean SpeakerOutputEnabled,
    Double FrequencyMhz,
    String RdsStationName,
    Int32 SignalStrengthPercent,
    String StatusNote,
    String ActiveOutputKey = "headphones");

/// <summary>
/// Hardware FM Radio service targeting V4L2 /dev/radio0 or platform FM RPMSG backends,
/// with wired 3.5 mm headset antenna detection via extcon / switch / Audio HAL sysfs.
/// </summary>
public sealed class FmRadioService
{
    private const String PresetsPath = "/data/lumos/fm_presets.txt";
    private const String StatePath = "/data/lumos/fm_state.cfg";
    private const String FmRequestPath = "/run/wpo-fm-req";
    private const String FmStatusPath = "/run/wpo-fm-status.txt";

    /// <summary>Optional BSP/HAL headset jack probe injected by host runtime.</summary>
    public static Func<Boolean>? HardwareHeadsetDetector { get; set; }

    private Boolean _poweredOn;
    private Boolean _speakerOutput;
    private Boolean _allowWithoutHeadset;
    private String _activeOutputKey = "headphones";
    private Double _frequencyMhz = 98.9;
    private readonly List<Double> _presets = [];
    private FmRadioStatus? _cachedStatus;
    private Int64 _cachedStatusMs;

    /// <summary>Returns the current active system audio output key (speaker, headphones, usb, bt:&lt;MAC&gt;).</summary>
    public Func<String>? SystemOutputKeyProvider { get; set; }

    public FmRadioService()
    {
        LoadPresets();
        LoadPersistedState();
    }

    public IReadOnlyList<Double> Presets => _presets;

    public Boolean AllowWithoutHeadset
    {
        get => _allowWithoutHeadset;
        set => _allowWithoutHeadset = value;
    }

    public FmRadioStatus ReadStatus()
    {
        Int64 nowMs = Environment.TickCount64;
        if (_cachedStatus is not null && (nowMs - _cachedStatusMs) < 400L)
        {
            return _cachedStatus;
        }

        LoadPersistedState();
        Boolean hw = LumosPackageManager.HasFmRadioHardware();
        Boolean headset = DetectWiredEarphones();
        String rds = String.Empty;
        Int32 rssi = 0;

        try
        {
            if (OperatingSystem.IsLinux() && File.Exists(FmStatusPath))
            {
                String[] lines = File.ReadAllLines(FmStatusPath);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("RDS=", StringComparison.Ordinal))
                    {
                        rds = lines[i][4..].Trim();
                    }
                    else if (lines[i].StartsWith("RSSI=", StringComparison.Ordinal) &&
                             Int32.TryParse(lines[i][5..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 r))
                    {
                        rssi = Math.Clamp(r, 0, 100);
                    }
                    else if (lines[i].StartsWith("FREQ=", StringComparison.Ordinal) &&
                             Double.TryParse(lines[i][5..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Double fKhz) &&
                             fKhz is >= 87500.0 and <= 108000.0)
                    {
                        _frequencyMhz = Math.Round(fKhz / 1000.0, 1);
                    }
                    else if (lines[i].StartsWith("POWER=", StringComparison.Ordinal))
                    {
                        _poweredOn = lines[i][6..].Trim() == "1";
                    }
                }
            }
        }
        catch
        {
            // Ignore status file read error.
        }

        String note = !hw
            ? "No FM tuner hardware detected on this device"
            : (!headset && !_allowWithoutHeadset
                ? "Connect wired 3.5mm earphones to act as the FM antenna"
                : (_poweredOn ? "FM tuner active" : "Tuner ready (87.5 - 108.0 MHz)"));

        String sysKey = SystemOutputKeyProvider?.Invoke() ?? _activeOutputKey;
        if (!String.IsNullOrWhiteSpace(sysKey))
        {
            _activeOutputKey = sysKey;
            _speakerOutput = String.Equals(sysKey, "speaker", StringComparison.OrdinalIgnoreCase);
        }

        FmRadioStatus status = new(
            IsPoweredOn: _poweredOn,
            HardwareDetected: hw,
            EarphoneAntennaConnected: headset,
            SpeakerOutputEnabled: _speakerOutput,
            FrequencyMhz: _frequencyMhz,
            RdsStationName: rds,
            SignalStrengthPercent: rssi,
            StatusNote: note,
            ActiveOutputKey: _activeOutputKey);
        _cachedStatus = status;
        _cachedStatusMs = Environment.TickCount64;
        return status;
    }

    public Boolean SetPower(Boolean on)
    {
        _cachedStatus = null;
        if (on && !DetectWiredEarphones() && !_allowWithoutHeadset)
        {
            _poweredOn = false;
            SavePersistedState();
            return false;
        }

        _poweredOn = on;
        SavePersistedState();
        SendHardwareCommand(on ? $"on {(Int32)Math.Round(_frequencyMhz * 1000.0)}" : "off");
        if (on)
        {
            ApplySystemOutputRoute(SystemOutputKeyProvider?.Invoke() ?? (DetectWiredEarphones() ? "headphones" : "speaker"));
        }

        return true;
    }

    public void Tune(Double frequencyMhz)
    {
        _cachedStatus = null;
        _frequencyMhz = Math.Round(Math.Clamp(frequencyMhz, 87.5, 108.0), 1);
        SavePersistedState();
        if (_poweredOn)
        {
            SendHardwareCommand($"tune {(Int32)Math.Round(_frequencyMhz * 1000.0)}");
        }
    }

    public void Step(Double deltaMhz)
    {
        Double next = Math.Round(_frequencyMhz + deltaMhz, 1);
        if (next > 108.0)
        {
            next = 87.5;
        }
        else if (next < 87.5)
        {
            next = 108.0;
        }

        Tune(next);
    }

    public void Seek(Boolean up)
    {
        _cachedStatus = null;
        if (_poweredOn)
        {
            SendHardwareCommand(up ? "seek up" : "seek down");
        }

        Step(up ? 0.2 : -0.2);
    }

    public void ApplySystemOutputRoute(String? outputDeviceKey)
    {
        _cachedStatus = null;
        String key = String.IsNullOrWhiteSpace(outputDeviceKey) ? "speaker" : outputDeviceKey.Trim().ToLowerInvariant();
        _activeOutputKey = key;
        _speakerOutput = key == "speaker";
        SavePersistedState();

        String cmd = key switch
        {
            "speaker" => "route speaker",
            "usb" => "route usb",
            _ when key.StartsWith("bt:", StringComparison.Ordinal) => "route bluetooth",
            _ => "route headset"
        };

        if (_poweredOn)
        {
            SendHardwareCommand(cmd);
        }
    }

    private void LoadPersistedState()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (!File.Exists(StatePath)) return;
            String[] lines = File.ReadAllLines(StatePath);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                String line = lines[i].Trim();
                if (line.StartsWith("freq=", StringComparison.Ordinal) &&
                    Double.TryParse(line[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out Double f))
                {
                    _frequencyMhz = Math.Round(Math.Clamp(f, 87.5, 108.0), 1);
                }
                else if (line.StartsWith("power=", StringComparison.Ordinal))
                {
                    _poweredOn = line[6..] == "1";
                }
                else if (line.StartsWith("speaker=", StringComparison.Ordinal))
                {
                    _speakerOutput = line[8..] == "1";
                }
            }
        }
        catch
        {
            // Ignore state file read error.
        }
    }

    private void SavePersistedState()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText(
                StatePath,
                $"freq={_frequencyMhz.ToString("0.0", CultureInfo.InvariantCulture)}\npower={(_poweredOn ? "1" : "0")}\nspeaker={(_speakerOutput ? "1" : "0")}\n");
        }
        catch
        {
            // Ignore state file write error.
        }
    }

    public void TogglePreset(Double frequencyMhz)
    {
        Double rounded = Math.Round(Math.Clamp(frequencyMhz, 87.5, 108.0), 1);
        Int32 idx = _presets.FindIndex(f => Math.Abs(f - rounded) < 0.05);
        if (idx >= 0)
        {
            _presets.RemoveAt(idx);
        }
        else
        {
            _presets.Add(rounded);
            _presets.Sort();
        }

        SavePresets();
    }

    public static Boolean DetectWiredEarphones()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            if (HardwareHeadsetDetector is not null && HardwareHeadsetDetector())
            {
                return true;
            }

            if (File.Exists("/run/wpo-jack.txt"))
            {
                String txt = File.ReadAllText("/run/wpo-jack.txt").Trim();
                if (txt.Contains("HEADPHONE=1", StringComparison.OrdinalIgnoreCase) ||
                    txt.Contains("HEADSET=1", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(txt, "1", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (File.Exists("/sys/class/switch/h2w/state"))
            {
                String st = File.ReadAllText("/sys/class/switch/h2w/state").Trim();
                if (st is "1" or "2")
                {
                    return true;
                }
            }

            if (Directory.Exists("/sys/class/extcon"))
            {
                String[] dirs = Directory.GetDirectories("/sys/class/extcon");
                for (Int32 i = 0; i < dirs.Length; i++)
                {
                    String stateFile = Path.Combine(dirs[i], "state");
                    if (File.Exists(stateFile))
                    {
                        String st = File.ReadAllText(stateFile);
                        if (st.Contains("HEADPHONE=1", StringComparison.OrdinalIgnoreCase) ||
                            st.Contains("MICROPHONE=1", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore sysfs read errors.
        }

        return false;
    }

    private static void SendHardwareCommand(String cmd)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            File.WriteAllText(FmRequestPath, cmd + "\n");
        }
        catch
        {
            // Ignore when wpo-fm daemon is not listening yet.
        }
    }

    private void LoadPresets()
    {
        try
        {
            if (!File.Exists(PresetsPath))
            {
                return;
            }

            String[] lines = File.ReadAllLines(PresetsPath);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                if (Double.TryParse(lines[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Double freq))
                {
                    Double rounded = Math.Round(Math.Clamp(freq, 87.5, 108.0), 1);
                    if (!_presets.Contains(rounded))
                    {
                        _presets.Add(rounded);
                    }
                }
            }

            _presets.Sort();
        }
        catch
        {
            // Ignore unreadable presets file.
        }
    }

    private void SavePresets()
    {
        try
        {
            String? dir = Path.GetDirectoryName(PresetsPath);
            if (!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            List<String> lines = [];
            for (Int32 i = 0; i < _presets.Count; i++)
            {
                lines.Add(_presets[i].ToString("0.0", CultureInfo.InvariantCulture));
            }

            File.WriteAllLines(PresetsPath, lines);
        }
        catch
        {
            // Ignore write errors outside Linux device storage.
        }
    }
}
