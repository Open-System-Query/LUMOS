using System.Globalization;
using System.Text;

namespace LUMOS.Sdk;

/// <summary>
/// Canonical audio output identifiers and per-device persisted volume storage for LUMOS OS.
/// Every new or unseen audio output device defaults to 20% volume so switching outputs never
/// blasts unexpectedly from another device's high volume setting.
/// </summary>
public static class LumosAudioOutputStore
{
    public const Int32 DefaultNewDeviceVolume = 20;
    public const String OutputSpeaker = "speaker";
    public const String OutputHeadphones = "headphones";
    public const String OutputUsb = "usb";
    public const String OutputBluetoothPrefix = "bt:";

    public static String NormalizeDeviceKey(String? key)
    {
        if (String.IsNullOrWhiteSpace(key))
        {
            return OutputSpeaker;
        }

        String trimmed = key.Trim();
        String lower = trimmed.ToLowerInvariant();
        if (lower is OutputSpeaker or "rear speaker" or "auto")
        {
            return OutputSpeaker;
        }

        if (lower is OutputHeadphones or "headset")
        {
            return OutputHeadphones;
        }

        if (lower is OutputUsb or "companion")
        {
            return OutputUsb;
        }

        if (lower.StartsWith(OutputBluetoothPrefix, StringComparison.Ordinal))
        {
            String mac = trimmed[OutputBluetoothPrefix.Length..].Trim().ToUpperInvariant();
            return String.IsNullOrEmpty(mac) ? OutputSpeaker : $"{OutputBluetoothPrefix}{mac}";
        }

        return OutputSpeaker;
    }

    public static Boolean IsBluetoothKey(String? key)
    {
        String normalized = NormalizeDeviceKey(key);
        return normalized.StartsWith(OutputBluetoothPrefix, StringComparison.Ordinal) &&
               normalized.Length > OutputBluetoothPrefix.Length;
    }

    public static Boolean TryGetBluetoothAddress(String? key, out String macAddress)
    {
        String normalized = NormalizeDeviceKey(key);
        if (normalized.StartsWith(OutputBluetoothPrefix, StringComparison.Ordinal) &&
            normalized.Length > OutputBluetoothPrefix.Length)
        {
            macAddress = normalized[OutputBluetoothPrefix.Length..];
            return true;
        }

        macAddress = String.Empty;
        return false;
    }

    public static String FormatBluetoothKey(String macAddress)
    {
        if (String.IsNullOrWhiteSpace(macAddress))
        {
            return OutputSpeaker;
        }

        return $"{OutputBluetoothPrefix}{macAddress.Trim().ToUpperInvariant()}";
    }

    public static String FormatDeviceLabel(String? key, String? bluetoothName = null)
    {
        String normalized = NormalizeDeviceKey(key);
        if (normalized == OutputHeadphones)
        {
            return "Headphones";
        }

        if (normalized == OutputUsb)
        {
            return "USB";
        }

        if (normalized.StartsWith(OutputBluetoothPrefix, StringComparison.Ordinal))
        {
            return !String.IsNullOrWhiteSpace(bluetoothName) ? bluetoothName.Trim() : "Bluetooth";
        }

        return "Speaker";
    }
}

public sealed class LumosAudioVolumeStore
{
    public const String DefaultPath = "/data/lumos/audio_volumes.cfg";

    public static LumosAudioVolumeStore Shared { get; } = new(DefaultPath);

    private readonly Object _sync = new();
    private readonly String _filePath;
    private readonly Dictionary<String, Int32> _volumes = new(StringComparer.Ordinal);
    private Boolean _loaded;
    private DateTime _loadedWriteUtc;
    private Int64 _lastStatTickMs;

    public LumosAudioVolumeStore(String filePath)
    {
        _filePath = filePath;
    }

    public Int32 GetVolume(String? deviceKey)
    {
        String normalized = LumosAudioOutputStore.NormalizeDeviceKey(deviceKey);
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _volumes.TryGetValue(normalized, out Int32 pct)
                ? pct
                : LumosAudioOutputStore.DefaultNewDeviceVolume;
        }
    }

    public Boolean HasSavedVolume(String? deviceKey)
    {
        String normalized = LumosAudioOutputStore.NormalizeDeviceKey(deviceKey);
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _volumes.ContainsKey(normalized);
        }
    }

    public void SetVolume(String? deviceKey, Int32 percent)
    {
        String normalized = LumosAudioOutputStore.NormalizeDeviceKey(deviceKey);
        Int32 clamped = Math.Clamp(percent, 0, 100);
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_volumes.TryGetValue(normalized, out Int32 cur) && cur == clamped)
            {
                return;
            }

            _volumes[normalized] = clamped;
            SaveLocked();
        }
    }

    public void ImportLegacyVolumeIfEmpty(Int32 legacySpeakerVolume)
    {
        Int32 clamped = Math.Clamp(legacySpeakerVolume, 0, 100);
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_volumes.Count > 0 || File.Exists(_filePath))
            {
                return;
            }

            _volumes[LumosAudioOutputStore.OutputSpeaker] = clamped;
            SaveLocked();
        }
    }

    public IReadOnlyDictionary<String, Int32> GetSnapshot()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return new Dictionary<String, Int32>(_volumes, StringComparer.Ordinal);
        }
    }

    public void Reload()
    {
        lock (_sync)
        {
            _loaded = false;
            EnsureLoadedLocked();
        }
    }

    private void EnsureLoadedLocked()
    {
        Int64 nowMs = Environment.TickCount64;
        if (_loaded && (nowMs - _lastStatTickMs) < 250)
        {
            return;
        }

        _lastStatTickMs = nowMs;
        try
        {
            if (!File.Exists(_filePath))
            {
                if (_loaded && _loadedWriteUtc == DateTime.MinValue)
                {
                    return;
                }

                _loaded = true;
                _loadedWriteUtc = DateTime.MinValue;
                return;
            }

            DateTime writeUtc = File.GetLastWriteTimeUtc(_filePath);
            if (_loaded && writeUtc == _loadedWriteUtc)
            {
                return;
            }

            _loaded = true;
            _loadedWriteUtc = writeUtc;
            _volumes.Clear();

            String[] lines = File.ReadAllLines(_filePath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                String line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                {
                    continue;
                }

                Int32 eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                String key = LumosAudioOutputStore.NormalizeDeviceKey(line[..eq]);
                if (Int32.TryParse(line[(eq + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 val))
                {
                    _volumes[key] = Math.Clamp(val, 0, 100);
                }
            }
        }
        catch
        {
            // Keep defaults if config file is unreadable.
        }
    }

    private void SaveLocked()
    {
        try
        {
            String? dir = Path.GetDirectoryName(_filePath);
            if (!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            StringBuilder sb = new();
            foreach (KeyValuePair<String, Int32> kv in _volumes.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            String tmpPath = _filePath + ".tmp";
            File.WriteAllText(tmpPath, sb.ToString(), Encoding.UTF8);
            File.Move(tmpPath, _filePath, overwrite: true);
            _loaded = true;
            _loadedWriteUtc = File.GetLastWriteTimeUtc(_filePath);
            _lastStatTickMs = Environment.TickCount64;
        }
        catch
        {
            // Ignore outside writable directories (e.g. Windows without /data).
        }
    }
}
