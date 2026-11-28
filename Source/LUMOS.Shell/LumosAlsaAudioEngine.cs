using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace LUMOS.Shell;

/// <summary>
/// 100% pure .NET 11 NativeAOT direct-kernel-ioctl ALSA PCM playback and hardware mixer engine
/// talking directly to /dev/snd/controlC0 and /dev/snd/pcmC0D0p (zero libasound.so.2,
/// zero alsa.conf, zero external aplay/amixer binaries required).
/// Resolves control numids via SNDRV_CTL_IOCTL_ELEM_INFO before SNDRV_CTL_IOCTL_ELEM_WRITE.
/// </summary>
internal sealed unsafe class LumosAlsaAudioEngine : ILumosAudioPlayer
{
    private const String ControlDevPath = "/dev/snd/controlC0";
    private const String PlaybackDevPath = "/dev/snd/pcmC0D0p";
    private const String AudioOutPersistPath = "/data/lumos/audio_out";
    private const String AudioOutRuntimePath = "/run/wpo-audio-out";
    private const String AudioDiagPath = "/run/lumos-audio-diag.txt";

    // Linux ALSA kernel UAPI constants (linux/sound/asound.h)
    private const Int32 SNDRV_CTL_ELEM_IFACE_MIXER = 2;
    private const Int32 SNDRV_CTL_ELEM_TYPE_BOOLEAN = 1;
    private const Int32 SNDRV_CTL_ELEM_TYPE_INTEGER = 2;
    private const Int32 SNDRV_CTL_ELEM_TYPE_ENUMERATED = 3;

    private const UInt32 SNDRV_PCM_ACCESS_RW_INTERLEAVED = 3;
    private const UInt32 SNDRV_PCM_FORMAT_S16_LE = 2;
    private const UInt32 SNDRV_PCM_SUBFORMAT_STD = 0;

    // Mask indices (FIRST_MASK=0): 0=ACCESS, 1=FORMAT, 2=SUBFORMAT
    private const Int32 MASK_ACCESS = 0;
    private const Int32 MASK_FORMAT = 1;
    private const Int32 MASK_SUBFORMAT = 2;

    // Interval indices (FIRST_INTERVAL=8):
    // 0=SAMPLE_BITS(8), 1=FRAME_BITS(9), 2=CHANNELS(10), 3=RATE(11),
    // 4=PERIOD_TIME(12), 5=PERIOD_SIZE(13), 6=PERIOD_BYTES(14), 7=PERIODS(15),
    // 8=BUFFER_TIME(16), 9=BUFFER_SIZE(17), 10=BUFFER_BYTES(18), 11=TICK_TIME(19)
    private const Int32 IV_CHANNELS = 2;
    private const Int32 IV_RATE = 3;
    private const Int32 IV_PERIOD_SIZE = 5;
    private const Int32 IV_PERIODS = 7;
    private const Int32 IV_BUFFER_SIZE = 9;

    // Exact ARMv7 EABI 32-bit ioctl request codes (verified against linux-7.3.5 include/uapi/sound/asound.h):
    // _IOWR('U', 0x11, 272) = 0xC1105511, _IOWR('U', 0x13, 712) = 0xC2C85513
    // _IOWR('A', 0x11, 604) = 0xC25C4111, _IOWR('A', 0x13, 104) = 0xC0684113
    // _IO('A', 0x40) = 0x4140, _IO('A', 0x43) = 0x4143, _IO('A', 0x44) = 0x4144
    // _IOW('A', 0x50, 12) = 0x400C4150
    private const UInt32 SNDRV_CTL_IOCTL_ELEM_INFO = 0xC1105511U;
    private const UInt32 SNDRV_CTL_IOCTL_ELEM_WRITE = 0xC2C85513U;
    private const UInt32 SNDRV_PCM_IOCTL_HW_PARAMS = 0xC25C4111U;
    private const UInt32 SNDRV_PCM_IOCTL_SW_PARAMS = 0xC0684113U;
    private const UInt32 SNDRV_PCM_IOCTL_PREPARE = 0x00004140U;
    private const UInt32 SNDRV_PCM_IOCTL_DROP = 0x00004143U;
    private const UInt32 SNDRV_PCM_IOCTL_DRAIN = 0x00004144U;
    private const UInt32 SNDRV_PCM_IOCTL_WRITEI_FRAMES = 0x400C4150U;
    private const UInt32 SNDRV_PCM_IOCTL_READI_FRAMES = 0x800C4151U;

    private const Int32 EPIPE = 32;
    private const Int32 EINTR = 4;

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct SndCtlElemId
    {
        [FieldOffset(0)] public UInt32 Numid;
        [FieldOffset(4)] public Int32 Iface;
        [FieldOffset(8)] public UInt32 Device;
        [FieldOffset(12)] public UInt32 Subdevice;
        [FieldOffset(16)] public fixed Byte Name[44];
        [FieldOffset(60)] public UInt32 Index;
    }

    [StructLayout(LayoutKind.Explicit, Size = 272)]
    private struct SndCtlElemInfo32
    {
        [FieldOffset(0)] public SndCtlElemId Id;
        [FieldOffset(64)] public Int32 Type;
        [FieldOffset(68)] public UInt32 Access;
        [FieldOffset(72)] public UInt32 Count;
        [FieldOffset(76)] public Int32 Owner;
        [FieldOffset(80)] public Int32 IntMin;
        [FieldOffset(84)] public Int32 IntMax;
        [FieldOffset(88)] public Int32 IntStep;
        [FieldOffset(80)] public UInt32 EnumItems;
        [FieldOffset(84)] public UInt32 EnumItem;
    }

    [StructLayout(LayoutKind.Explicit, Size = 712)]
    private struct SndCtlElemValue32
    {
        [FieldOffset(0)] public SndCtlElemId Id;
        [FieldOffset(64)] public UInt32 Indirect;
        // 4 bytes ARM EABI padding (68..71) because union value contains 8-byte aligned long long[64]
        [FieldOffset(72)] public fixed Int32 IntValues[128];
        [FieldOffset(72)] public fixed UInt32 EnumItems[128];
    }

    [StructLayout(LayoutKind.Explicit, Size = 604)]
    private struct SndPcmHwParams32
    {
        [FieldOffset(0)] public UInt32 Flags;
        // masks[3] at offset 4 (each 32 bytes = 8 * uint32) -> 4..99
        [FieldOffset(4)] public fixed UInt32 Masks[24];
        // mres[5] at offset 100..259
        // intervals[12] at offset 260 (each 12 bytes = min, max, flags) -> 260..403
        [FieldOffset(260)] public fixed UInt32 Intervals[36];
        // ires[9] at offset 404..511
        [FieldOffset(512)] public UInt32 Rmask;
        [FieldOffset(516)] public UInt32 Cmask;
        [FieldOffset(520)] public UInt32 Info;
        [FieldOffset(524)] public UInt32 Msbits;
        [FieldOffset(528)] public UInt32 RateNum;
        [FieldOffset(532)] public UInt32 RateDen;
        [FieldOffset(536)] public UInt32 FifoSize;
    }

    [StructLayout(LayoutKind.Explicit, Size = 104)]
    private struct SndPcmSwParams32
    {
        [FieldOffset(0)] public Int32 TstampMode;
        [FieldOffset(4)] public UInt32 PeriodStep;
        [FieldOffset(8)] public UInt32 SleepMin;
        [FieldOffset(12)] public UInt32 AvailMin;
        [FieldOffset(16)] public UInt32 XferAlign;
        [FieldOffset(20)] public UInt32 StartThreshold;
        [FieldOffset(24)] public UInt32 StopThreshold;
        [FieldOffset(28)] public UInt32 SilenceThreshold;
        [FieldOffset(32)] public UInt32 SilenceSize;
        [FieldOffset(36)] public UInt32 Boundary;
        [FieldOffset(40)] public UInt32 Proto;
        [FieldOffset(44)] public UInt32 TstampType;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct SndXferi32
    {
        [FieldOffset(0)] public Int32 Result;
        [FieldOffset(4)] public void* Buf;
        [FieldOffset(8)] public UInt32 Frames;
    }

    private static String _cachedOutputKey = LumosAudioOutputStore.OutputSpeaker;
    private static Boolean _outputKeyLoaded;
    private static DateTime _outputFileWriteUtc;
    private static Int64 _lastOutputStatTickMs;

    private readonly Object _sync = new();
    private Thread? _playThread;
    private volatile Boolean _stopRequested;
    private volatile Boolean _isPlaying;
    private volatile Boolean _completedNaturally;
    private Double _elapsedSec;
    private Double _durationSec = 1.0;

    public Boolean IsPlaying => _isPlaying;
    public Double ElapsedSeconds => Volatile.Read(ref _elapsedSec);
    public Double DurationSeconds => Volatile.Read(ref _durationSec);

    public static Boolean IsHeadphonesHardwareConnected() =>
        LumosAudioHal.TryDetectHardwareHeadphones(out Boolean connected) && connected;

    public static String GetActiveOutputKey()
    {
        Int64 nowMs = Environment.TickCount64;
        if (_outputKeyLoaded && (nowMs - _lastOutputStatTickMs) < 250)
        {
            return _cachedOutputKey;
        }

        _lastOutputStatTickMs = nowMs;
        try
        {
            if (File.Exists(AudioOutPersistPath))
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(AudioOutPersistPath);
                if (_outputKeyLoaded && writeUtc == _outputFileWriteUtc)
                {
                    return _cachedOutputKey;
                }

                String raw = File.ReadAllText(AudioOutPersistPath, Encoding.UTF8).Trim();
                String lower = raw.ToLowerInvariant();
                if (lower == "auto" || lower.Length == 0)
                {
                    _cachedOutputKey = IsHeadphonesHardwareConnected()
                        ? LumosAudioOutputStore.OutputHeadphones
                        : LumosAudioOutputStore.OutputSpeaker;
                }
                else if (LumosAudioOutputStore.IsBluetoothKey(raw) && !LumosBluetoothA2dpStreamer.IsConnected)
                {
                    // If running in the Settings or shell process where A2DP lives, fall back only if BT really isn't connected;
                    // in a standalone child app process, keep the key if /run/wpo-audio-out says BLUETOOTH.
                    Boolean runtimeBt = false;
                    try
                    {
                        if (File.Exists(AudioOutRuntimePath))
                        {
                            runtimeBt = File.ReadAllText(AudioOutRuntimePath, Encoding.UTF8).Trim().Equals("BLUETOOTH", StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    catch { }

                    _cachedOutputKey = runtimeBt
                        ? LumosAudioOutputStore.NormalizeDeviceKey(raw)
                        : (IsHeadphonesHardwareConnected() ? LumosAudioOutputStore.OutputHeadphones : LumosAudioOutputStore.OutputSpeaker);
                }
                else
                {
                    _cachedOutputKey = LumosAudioOutputStore.NormalizeDeviceKey(raw);
                }

                _outputFileWriteUtc = writeUtc;
                _outputKeyLoaded = true;
                return _cachedOutputKey;
            }
        }
        catch
        {
            // Default cleanly.
        }

        _cachedOutputKey = IsHeadphonesHardwareConnected()
            ? LumosAudioOutputStore.OutputHeadphones
            : LumosAudioOutputStore.OutputSpeaker;
        _outputKeyLoaded = true;
        return _cachedOutputKey;
    }

    public static String GetActiveOutputShortLabel()
    {
        String key = GetActiveOutputKey();
        return LumosAudioOutputStore.FormatDeviceLabel(key, LumosBluetoothA2dpStreamer.ConnectedName);
    }

    public static Boolean IsUsbSelected() =>
        String.Equals(GetActiveOutputKey(), LumosAudioOutputStore.OutputUsb, StringComparison.Ordinal);

    public static Boolean IsBluetoothSelected() =>
        LumosAudioOutputStore.IsBluetoothKey(GetActiveOutputKey());

    public static String GetAudioOutputMode() => GetActiveOutputKey();

    public static Boolean IsAutoAudioOutputMode() => false;

    public static Boolean IsHeadphonesSelected()
    {
        String key = GetActiveOutputKey();
        if (key == LumosAudioOutputStore.OutputHeadphones)
        {
            return true;
        }

        if (key != LumosAudioOutputStore.OutputSpeaker &&
            key != LumosAudioOutputStore.OutputUsb &&
            !LumosAudioOutputStore.IsBluetoothKey(key))
        {
            return IsHeadphonesHardwareConnected();
        }

        return false;
    }

    public static void SetAudioOutputDevice(String deviceKey, out Int32 restoredVolume)
    {
        String normalized = LumosAudioOutputStore.NormalizeDeviceKey(deviceKey);
        _cachedOutputKey = normalized;
        _outputKeyLoaded = true;
        restoredVolume = LumosAudioVolumeStore.Shared.GetVolume(normalized);

        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText(AudioOutPersistPath, normalized + "\n");
            _outputFileWriteUtc = File.GetLastWriteTimeUtc(AudioOutPersistPath);
            _lastOutputStatTickMs = Environment.TickCount64;
        }
        catch
        {
            // Ignore outside writable /data.
        }

        String runtimeTag = normalized switch
        {
            LumosAudioOutputStore.OutputHeadphones => "HEADPHONES",
            LumosAudioOutputStore.OutputUsb => "USB",
            _ when LumosAudioOutputStore.IsBluetoothKey(normalized) => "BLUETOOTH",
            _ => "SPEAKER"
        };
        try
        {
            File.WriteAllText(AudioOutRuntimePath, runtimeTag + "\n");
        }
        catch
        {
            // Ignore outside /run.
        }

        LumosCompanionAudioBridge.SetLocalUsbRouting(normalized == LumosAudioOutputStore.OutputUsb);
        EnsurePlaybackRoutingForOutput(normalized, restoredVolume);
    }

    public static void SetAudioOutputAuto(Int32 volumePercent)
    {
        String target = IsHeadphonesHardwareConnected()
            ? LumosAudioOutputStore.OutputHeadphones
            : LumosAudioOutputStore.OutputSpeaker;
        LumosAudioVolumeStore.Shared.SetVolume(target, volumePercent);
        SetAudioOutputDevice(target, out _);
    }

    public static void SetAudioOutput(Boolean useHeadphones, Int32 volumePercent)
    {
        String target = useHeadphones
            ? LumosAudioOutputStore.OutputHeadphones
            : LumosAudioOutputStore.OutputSpeaker;
        LumosAudioVolumeStore.Shared.SetVolume(target, volumePercent);
        SetAudioOutputDevice(target, out _);
    }

    public Boolean ConsumeNaturalCompletion()
    {
        if (!_completedNaturally) return false;
        _completedNaturally = false;
        return true;
    }

    public static void SetHardwareVolume(Int32 volumePercent)
    {
        Int32 pct = Math.Clamp(volumePercent, 0, 100);
        try
        {
            File.WriteAllText("/run/wpo-vol", $"{pct}\n");
        }
        catch
        {
            // Ignore outside /run.
        }

        if (!OperatingSystem.IsLinux() || IntPtr.Size != 4) return;
        String activeKey = GetActiveOutputKey();
        if (activeKey != LumosAudioOutputStore.OutputSpeaker &&
            activeKey != LumosAudioOutputStore.OutputHeadphones)
        {
            // USB and Bluetooth volume scale the PCM frames directly; keep local hardware muted.
            return;
        }

        Int32 ctlFd = NativeLinuxInterop.Open(ControlDevPath, NativeLinuxInterop.O_RDWR);
        if (ctlFd < 0) return;
        try
        {
            ApplyVolumeControls(ctlFd, pct, null);
        }
        finally
        {
            NativeLinuxInterop.Close(ctlFd);
        }
    }

    public static void EnsurePlaybackRouting(Int32 volumePercent)
    {
        EnsurePlaybackRoutingForOutput(GetActiveOutputKey(), volumePercent);
    }

    public static void EnsurePlaybackRouting(Int32 volumePercent, Boolean useHeadphones)
    {
        String key = useHeadphones ? LumosAudioOutputStore.OutputHeadphones : LumosAudioOutputStore.OutputSpeaker;
        EnsurePlaybackRoutingForOutput(key, volumePercent);
    }

    public static void EnsurePlaybackRoutingForOutput(String outputKey, Int32 volumePercent)
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 4) return;
        Int32 ctlFd = NativeLinuxInterop.Open(ControlDevPath, NativeLinuxInterop.O_RDWR);
        if (ctlFd < 0)
        {
            WriteDiag($"EnsurePlaybackRouting: open {ControlDevPath} failed errno={Marshal.GetLastPInvokeError()}");
            return;
        }

        try
        {
            String normalized = LumosAudioOutputStore.NormalizeDeviceKey(outputKey);
            StringBuilder diag = new();
            diag.AppendLine($"Route: mode={normalized} vol={volumePercent}%");
            ApplyRoutesOnFd(ctlFd, normalized, Math.Clamp(volumePercent, 0, 100), diag);
            WriteDiag(diag.ToString());
        }
        finally
        {
            NativeLinuxInterop.Close(ctlFd);
        }
    }

    private static void ApplyRoutesOnFd(Int32 ctlFd, String outputKey, Int32 pct, StringBuilder? diag)
    {
        // QDSP6 q6adm-routing MultiMedia1 is MUTUALLY EXCLUSIVE between SEC_MI2S_RX (TAS2552 Loudspeaker)
        // and SLIMBUS_0_RX (WCD9320 Headphones). For USB/Bluetooth outputs, mute both local endpoints!
        if (outputKey == LumosAudioOutputStore.OutputHeadphones)
        {
            CtlSetByName(ctlFd, "SEC_MI2S_RX Audio Mixer MultiMedia1", 0, diag);
            CtlSetByName(ctlFd, "SLIMBUS_0_RX Audio Mixer MultiMedia1", 1, diag);
            CtlSetByName(ctlFd, "Headphone Playback Switch", 1, diag);
        }
        else if (outputKey == LumosAudioOutputStore.OutputSpeaker)
        {
            CtlSetByName(ctlFd, "Headphone Playback Switch", 0, diag);
            CtlSetByName(ctlFd, "SLIMBUS_0_RX Audio Mixer MultiMedia1", 0, diag);
            CtlSetByName(ctlFd, "SEC_MI2S_RX Audio Mixer MultiMedia1", 1, diag);
        }
        else
        {
            CtlSetByName(ctlFd, "Headphone Playback Switch", 0, diag);
            CtlSetByName(ctlFd, "SLIMBUS_0_RX Audio Mixer MultiMedia1", 0, diag);
            CtlSetByName(ctlFd, "SEC_MI2S_RX Audio Mixer MultiMedia1", 0, diag);
        }

        // TI TAS2552 Smart Amp digital input & mono mix configuration
        CtlSetByName(ctlFd, "Input selection", 0, diag); // 0 = Digital
        CtlSetByName(ctlFd, "DIN source", 3, diag);      // 3 = Left + Right average

        if (outputKey == LumosAudioOutputStore.OutputSpeaker || outputKey == LumosAudioOutputStore.OutputHeadphones)
        {
            ApplyVolumeControls(ctlFd, pct, diag);
        }
        else
        {
            ApplyVolumeControls(ctlFd, 0, diag);
        }
    }

    private static void ApplyVolumeControls(Int32 ctlFd, Int32 pct, StringBuilder? diag)
    {
        // Speaker PGA gain 0..31 (-7 dB .. +24 dB): map 1..100% -> 6..26 (-1 dB .. +19 dB)
        Int32 spkVal = pct <= 0 ? 0 : Math.Clamp(6 + ((pct * 20) / 100), 6, 26);
        // Headphone analog gain 0..20 (-30 dB .. 0 dB): keep 1..100% in upper 14..20 (-9 dB .. 0 dB)
        // window so digital PCM volume scaling does not double-attenuate headphones at low percentages.
        Int32 hpVal = pct <= 0 ? 0 : Math.Clamp(14 + ((pct * 6) / 100), 14, 20);
        CtlSetByName(ctlFd, "Speaker Driver Playback Volume", spkVal, diag);
        CtlSetByName(ctlFd, "Headphone Playback Volume", hpVal, diag);
    }

    private static Int32 CtlSetByName(Int32 ctlFd, String name, Int32 val, StringBuilder? diag)
    {
        SndCtlElemInfo32 info = default;
        info.Id.Iface = SNDRV_CTL_ELEM_IFACE_MIXER;
        Byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        Int32 copyLen = Math.Min(nameBytes.Length, 43);
        for (Int32 i = 0; i < copyLen; i++)
        {
            info.Id.Name[i] = nameBytes[i];
        }

        info.Id.Name[copyLen] = 0;

        Int32 infoRc = NativeLinuxInterop.Ioctl(ctlFd, SNDRV_CTL_IOCTL_ELEM_INFO, &info);
        if (infoRc < 0)
        {
            Int32 err = Marshal.GetLastPInvokeError();
            diag?.AppendLine($"  INFO '{name}' FAILED rc={infoRc} errno={err}");
            return -1;
        }

        SndCtlElemValue32 v = default;
        v.Id = info.Id; // Preserves kernel-resolved numid!

        UInt32 count = info.Count;
        if (count == 0) count = 1;
        if (count > 128) count = 128;

        if (info.Type == SNDRV_CTL_ELEM_TYPE_ENUMERATED)
        {
            UInt32 item = val < 0 ? 0U : (UInt32)val;
            for (UInt32 i = 0; i < count; i++)
            {
                v.EnumItems[i] = item;
            }
        }
        else
        {
            Int32 clamped = val;
            if (info.Type == SNDRV_CTL_ELEM_TYPE_INTEGER)
            {
                if (clamped < info.IntMin) clamped = info.IntMin;
                if (clamped > info.IntMax) clamped = info.IntMax;
            }
            else if (info.Type == SNDRV_CTL_ELEM_TYPE_BOOLEAN)
            {
                clamped = val != 0 ? 1 : 0;
            }

            for (UInt32 i = 0; i < count; i++)
            {
                v.IntValues[i] = clamped;
            }
        }

        Int32 wrRc = NativeLinuxInterop.Ioctl(ctlFd, SNDRV_CTL_IOCTL_ELEM_WRITE, &v);
        if (wrRc < 0)
        {
            Int32 err = Marshal.GetLastPInvokeError();
            diag?.AppendLine($"  WRITE '{name}' (numid={info.Id.Numid} type={info.Type} cnt={count}) <- {val} FAILED errno={err}");
            return -1;
        }

        diag?.AppendLine($"  OK '{name}' (numid={info.Id.Numid} type={info.Type} cnt={count}) <- {val}");
        return 0;
    }

    public Boolean StartWav(String path, Func<Int32> getVolumePercent)
    {
        Stop();
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        Int16[] stereo48k;
        Double durationSec;
        if (File.Exists(path) && TryLoadWavAsStereo48k(path, out stereo48k, out durationSec))
        {
            return StartPcm48kStereo(stereo48k, durationSec, getVolumePercent);
        }

        return false;
    }

    public Boolean StartTestChime(Func<Int32> getVolumePercent)
    {
        Stop();
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        const Int32 sampleRate = 48000;
        Int32 frames = (sampleRate * 85) / 100; // 0.85s crisp Lumia harmonic chord
        Int16[] stereo = new Int16[frames * 2];
        for (Int32 i = 0; i < frames; i++)
        {
            Double t = i / (Double)sampleRate;
            Double env1 = t < 0.42 ? Math.Sin(Math.Min(1.0, t / 0.015) * Math.PI * 0.5) * Math.Exp(-t * 5.2) : 0.0;
            Double t2 = t - 0.24;
            Double env2 = t2 >= 0.0 ? Math.Sin(Math.Min(1.0, t2 / 0.015) * Math.PI * 0.5) * Math.Exp(-t2 * 4.5) : 0.0;
            Double s1 = env1 * ((0.55 * Math.Sin(2.0 * Math.PI * 523.25 * t)) + (0.30 * Math.Sin(2.0 * Math.PI * 659.25 * t)));
            Double s2 = env2 * ((0.55 * Math.Sin(2.0 * Math.PI * 783.99 * t)) + (0.35 * Math.Sin(2.0 * Math.PI * 1046.50 * t)));
            Int16 val = (Int16)Math.Clamp((Int32)((s1 + s2) * 26000.0), Int16.MinValue, Int16.MaxValue);
            stereo[i * 2] = val;
            stereo[(i * 2) + 1] = val;
        }

        return StartPcm48kStereo(stereo, 0.85, getVolumePercent);
    }

    /// <summary>
    /// Plays a soft startup boot chime (e.g. Horizon.wav) once ALSA card 0 is ready,
    /// applying gentle fade-in/fade-out at a subtle speaker level without blocking UI startup,
    /// then restores the user's saved hardware volume.
    /// </summary>
    public static Int32 PlayBootChime(String wavPath, Int32 softVolumePercent = 28)
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 4)
        {
            return 0;
        }

        if (!File.Exists(wavPath) || !TryLoadWavAsStereo48k(wavPath, out Int16[] stereo48k, out _))
        {
            return 1;
        }

        // Wait up to 10 s for ADSP QDSP6 ALSA device nodes to register
        Boolean devReady = false;
        for (Int32 attempt = 0; attempt < 50; attempt++)
        {
            if (File.Exists(ControlDevPath) && File.Exists(PlaybackDevPath))
            {
                devReady = true;
                break;
            }

            Thread.Sleep(200);
        }

        if (!devReady)
        {
            return 2;
        }

        // Apply soft fade-in (0.45s) and gentle fade-out (1.2s) directly onto PCM samples
        Int32 totalFrames = stereo48k.Length / 2;
        Int32 fadeInFrames = Math.Min(totalFrames / 4, 21600);
        Int32 fadeOutFrames = Math.Min(totalFrames / 3, 57600);
        Int16[] shaped = new Int16[stereo48k.Length];
        for (Int32 f = 0; f < totalFrames; f++)
        {
            Double env = 1.0;
            if (f < fadeInFrames)
            {
                env = f / (Double)Math.Max(1, fadeInFrames);
            }
            else if (f > totalFrames - fadeOutFrames)
            {
                env = (totalFrames - f) / (Double)Math.Max(1, fadeOutFrames);
            }

            // Soft 0.42 PCM gain on top of gentle TAS2552 PGA level so boot chime is warm and unobtrusive
            Double gain = env * 0.42;
            shaped[f * 2] = (Int16)Math.Clamp((Int32)(stereo48k[f * 2] * gain), Int16.MinValue, Int16.MaxValue);
            shaped[(f * 2) + 1] = (Int16)Math.Clamp((Int32)(stereo48k[(f * 2) + 1] * gain), Int16.MinValue, Int16.MaxValue);
        }

        Int32 savedVol = 70;
        try
        {
            if (File.Exists("/run/wpo-vol") && Int32.TryParse(File.ReadAllText("/run/wpo-vol").Trim(), out Int32 parsed))
            {
                savedVol = Math.Clamp(parsed, 0, 100);
            }
        }
        catch
        {
            // Keep default 70%.
        }

        Int32 chimeVol = Math.Clamp(softVolumePercent, 10, 50);
        using LumosAlsaAudioEngine engine = new();
        if (!engine.StartPcm48kStereo(shaped, totalFrames / 48000.0, () => chimeVol))
        {
            return 3;
        }

        Int64 deadline = Environment.TickCount64 + 12000;
        while (engine.IsPlaying && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(50);
        }

        engine.Stop();
        SetHardwareVolume(savedVol);
        return 0;
    }

    private Boolean StartPcm48kStereo(Int16[] stereo48k, Double durationSec, Func<Int32> getVolumePercent)
    {
        lock (_sync)
        {
            _stopRequested = false;
            _completedNaturally = false;
            Volatile.Write(ref _elapsedSec, 0.0);
            Volatile.Write(ref _durationSec, Math.Max(0.1, durationSec));
            _isPlaying = true;

            _playThread = new Thread(() => PlaybackWorker(stereo48k, getVolumePercent))
            {
                IsBackground = true,
                Name = "lumos-alsa-ioctl"
            };
            _playThread.Start();
            return true;
        }
    }

    public void Stop()
    {
        Thread? t;
        lock (_sync)
        {
            _stopRequested = true;
            t = _playThread;
            _playThread = null;
        }

        if (t is not null && t.IsAlive)
        {
            try { t.Join(600); } catch { }
        }

        _isPlaying = false;
        _completedNaturally = false;
        Volatile.Write(ref _elapsedSec, 0.0);
    }

    private void PlaybackWorker(Int16[] stereo48k, Func<Int32> getVolumePercent)
    {
        Boolean canUseAlsa = OperatingSystem.IsLinux() && IntPtr.Size == 4;
        Boolean hasRemoteTarget = LumosCompanionAudioBridge.ForwardToCompanion || LumosBluetoothA2dpStreamer.IsConnected;
        if (!canUseAlsa && !hasRemoteTarget)
        {
            _isPlaying = false;
            return;
        }

        StringBuilder diag = new();
        Int32 ctlFd = -1;
        Int32 pcmFd = -1;

        try
        {
            Int32 lastVol = Math.Clamp(getVolumePercent(), 0, 100);
            String activeKey = GetActiveOutputKey();
            diag.AppendLine($"Playback start: mode={activeKey} vol={lastVol}% samples={stereo48k.Length}");

            if (canUseAlsa)
            {
                ctlFd = NativeLinuxInterop.Open(ControlDevPath, NativeLinuxInterop.O_RDWR);
                if (ctlFd >= 0)
                {
                    ApplyRoutesOnFd(ctlFd, activeKey, lastVol, diag);
                }
                else
                {
                    diag.AppendLine($"WARN: open {ControlDevPath} failed errno={Marshal.GetLastPInvokeError()}");
                }

                if (activeKey == LumosAudioOutputStore.OutputSpeaker ||
                    activeKey == LumosAudioOutputStore.OutputHeadphones)
                {
                    pcmFd = OpenAndConfigurePcm48kStereo(out UInt32 pf, diag);
                    if (pcmFd < 0 && !LumosCompanionAudioBridge.ForwardToCompanion && !LumosBluetoothA2dpStreamer.IsConnected)
                    {
                        WriteDiag(diag.ToString());
                        return;
                    }

                    Int32 chunkFrames = pcmFd >= 0 ? (Int32)Math.Clamp(pf, 512U, 2048U) : 1024;
                    RunPlaybackLoop(stereo48k, getVolumePercent, ctlFd, ref pcmFd, activeKey, chunkFrames, lastVol, diag);
                }
                else
                {
                    RunPlaybackLoop(stereo48k, getVolumePercent, ctlFd, ref pcmFd, activeKey, 1024, lastVol, diag);
                }
            }
            else
            {
                RunPlaybackLoop(stereo48k, getVolumePercent, -1, ref pcmFd, activeKey, 1024, lastVol, diag);
            }
        }
        catch (Exception ex)
        {
            diag.AppendLine($"Exception: {ex.Message}");
            WriteDiag(diag.ToString());
        }
        finally
        {
            if (pcmFd >= 0) NativeLinuxInterop.Close(pcmFd);
            if (ctlFd >= 0) NativeLinuxInterop.Close(ctlFd);
            _isPlaying = false;
        }
    }

    private void RunPlaybackLoop(
        Int16[] stereo48k,
        Func<Int32> getVolumePercent,
        Int32 ctlFd,
        ref Int32 pcmFd,
        String activeKey,
        Int32 chunkFrames,
        Int32 lastVol,
        StringBuilder diag)
    {
        Int32 totalFrames = stereo48k.Length / 2;
        Int16[] mixBuf = new Int16[chunkFrames * 2];
        Int32 framePos = 0;
        Int32 routeCheckCounter = 0;
        Int64 startTickMs = Environment.TickCount64;

        if (pcmFd >= 0)
        {
            WriteDiag(diag.ToString());
        }

        fixed (Int16* mixPtr = mixBuf)
        {
            while (!_stopRequested && framePos < totalFrames)
            {
                if ((++routeCheckCounter % 8) == 0)
                {
                    String targetKey = GetActiveOutputKey();
                    if (!String.Equals(targetKey, activeKey, StringComparison.Ordinal))
                    {
                        if (pcmFd >= 0)
                        {
                            NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_DROP, null);
                            NativeLinuxInterop.Close(pcmFd);
                            pcmFd = -1;
                        }

                        if (ctlFd >= 0)
                        {
                            ApplyRoutesOnFd(ctlFd, targetKey, Math.Clamp(getVolumePercent(), 0, 100), diag);
                        }

                        if ((targetKey == LumosAudioOutputStore.OutputSpeaker ||
                             targetKey == LumosAudioOutputStore.OutputHeadphones) &&
                            OperatingSystem.IsLinux() && IntPtr.Size == 4)
                        {
                            pcmFd = OpenAndConfigurePcm48kStereo(out _, diag);
                        }

                        // Re-anchor pacing clock when transitioning into or out of software pacing
                        startTickMs = Environment.TickCount64 - ((framePos * 1000L) / 48000L);
                        activeKey = targetKey;
                        diag.AppendLine($"Live route switch -> {activeKey} pcmFd={pcmFd}");
                    }
                }

                Int32 toSend = Math.Min(chunkFrames, totalFrames - framePos);
                Int32 volPct = Math.Clamp(getVolumePercent(), 0, 100);
                if (volPct != lastVol)
                {
                    lastVol = volPct;
                    if (ctlFd >= 0 &&
                        (activeKey == LumosAudioOutputStore.OutputSpeaker ||
                         activeKey == LumosAudioOutputStore.OutputHeadphones))
                    {
                        ApplyVolumeControls(ctlFd, volPct, null);
                    }
                }

                Int32 sampleCount = toSend * 2;
                Int32 srcBase = framePos * 2;
                if (volPct <= 0)
                {
                    Array.Clear(mixBuf, 0, sampleCount);
                }
                else
                {
                    Int32 scale = Math.Clamp((volPct * 256) / 100, 12, 256);
                    if (scale >= 250)
                    {
                        Array.Copy(stereo48k, srcBase, mixBuf, 0, sampleCount);
                    }
                    else
                    {
                        for (Int32 s = 0; s < sampleCount; s++)
                        {
                            mixBuf[s] = (Int16)((stereo48k[srcBase + s] * scale) >> 8);
                        }
                    }
                }

                Boolean sendBt = LumosAudioOutputStore.IsBluetoothKey(activeKey) && LumosBluetoothA2dpStreamer.IsConnected;
                Boolean sendUsb = (activeKey == LumosAudioOutputStore.OutputUsb || LumosCompanionAudioBridge.ForwardToCompanion) && !sendBt;

                if (sendBt)
                {
                    LumosBluetoothA2dpStreamer.PublishStereo48kPcm(mixBuf, sampleCount);
                    Array.Clear(mixBuf, 0, sampleCount);
                }
                else if (sendUsb)
                {
                    LumosCompanionAudioBridge.PublishStereo48kPcm(mixBuf, sampleCount);
                    if (activeKey == LumosAudioOutputStore.OutputUsb || LumosCompanionAudioBridge.DuckPhoneSpeaker)
                    {
                        Array.Clear(mixBuf, 0, sampleCount);
                    }
                }

                if (pcmFd >= 0 && !sendBt && activeKey != LumosAudioOutputStore.OutputUsb)
                {
                    Int32 sent = 0;
                    while (!_stopRequested && sent < toSend)
                    {
                        SndXferi32 x = default;
                        x.Buf = mixPtr + (sent * 2);
                        x.Frames = (UInt32)(toSend - sent);
                        Int32 rc = NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_WRITEI_FRAMES, &x);
                        if (rc < 0)
                        {
                            Int32 err = Marshal.GetLastPInvokeError();
                            if (err == EPIPE)
                            {
                                if (NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_PREPARE, null) < 0)
                                {
                                    diag.AppendLine($"PREPARE recovery failed errno={Marshal.GetLastPInvokeError()}");
                                    break;
                                }

                                continue;
                            }

                            if (err == EINTR) continue;
                            diag.AppendLine($"WRITEI failed errno={err} at frame={framePos}");
                            break;
                        }

                        if (x.Result <= 0) break;
                        sent += x.Result;
                    }
                }
                else
                {
                    if (!sendBt && !sendUsb) break;
                    Int64 targetMs = startTickMs + (((framePos + toSend) * 1000L) / 48000L);
                    Int32 waitMs = (Int32)(targetMs - Environment.TickCount64);
                    if (waitMs > 1) Thread.Sleep(waitMs);
                }

                framePos += toSend;
                Volatile.Write(ref _elapsedSec, framePos / 48000.0);
            }
        }

        if (pcmFd >= 0)
        {
            if (_stopRequested)
            {
                NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_DROP, null);
            }
            else
            {
                NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_DRAIN, null);
                _completedNaturally = true;
            }
        }
        else if (!_stopRequested && framePos >= totalFrames)
        {
            _completedNaturally = true;
        }

        diag.AppendLine($"Playback finished: frames={framePos}/{totalFrames} stop={_stopRequested}");
        WriteDiag(diag.ToString());
    }

    public static Boolean HasCaptureHardware()
    {
        if (!OperatingSystem.IsLinux()) return false;
        IReadOnlyList<String> devs = LumosAudioHal.ActiveProfile.CaptureDevices;
        for (Int32 i = 0; i < devs.Count; i++)
        {
            if (File.Exists(devs[i])) return true;
        }

        return false;
    }

    public static Int32 OpenCapturePcm48kMono(Int32 micGainLevel, out UInt32 periodFrames, out String usedDevice, out String diagnostic)
    {
        AudioHalProfile profile = LumosAudioHal.ActiveProfile;
        AudioMicProfile mic = profile.Microphones[0];
        return OpenCapturePcm(mic, micGainLevel, out _, out periodFrames, out usedDevice, out diagnostic);
    }

    public static Int32 OpenCapturePcm(
        AudioMicProfile mic,
        Int32 hwGainDb,
        out Int32 actualHwChannels,
        out UInt32 periodFrames,
        out String usedDevice,
        out String diagnostic)
    {
        actualHwChannels = 1;
        periodFrames = 1024;
        usedDevice = String.Empty;
        diagnostic = String.Empty;

        if (!OperatingSystem.IsLinux() || IntPtr.Size != 4)
        {
            diagnostic = "Capture requires Linux ARMv7 ALSA hardware";
            return -1;
        }

        AudioHalProfile profile = LumosAudioHal.ActiveProfile;
        StringBuilder diag = new();
        Int32 gainDb = Math.Clamp(hwGainDb, profile.HwGainMinDb, profile.HwGainMaxDb);

        Int32 ctlFd = NativeLinuxInterop.Open(ControlDevPath, NativeLinuxInterop.O_RDWR);
        if (ctlFd >= 0)
        {
            try
            {
                for (Int32 i = 0; i < profile.MixerInitWrites.Count; i++)
                {
                    AudioMixerWrite w = profile.MixerInitWrites[i];
                    CtlSetByName(ctlFd, w.ControlName, w.Value, diag);
                }

                if (!String.IsNullOrEmpty(profile.MixerGainControl))
                {
                    CtlSetByName(ctlFd, profile.MixerGainControl, Math.Min(gainDb, profile.MixerGainMax), diag);
                }
            }
            finally
            {
                NativeLinuxInterop.Close(ctlFd);
            }
        }
        else
        {
            diag.AppendLine($"WARN: open {ControlDevPath} failed errno={Marshal.GetLastPInvokeError()}");
        }

        UInt32 reqCh = (UInt32)Math.Clamp(mic.RequestedHwChannels, 1, 2);
        IReadOnlyList<String> devs = profile.CaptureDevices;
        for (Int32 i = 0; i < devs.Count; i++)
        {
            if (!File.Exists(devs[i])) continue;

            Int32 fd = OpenAndConfigurePcm(devs[i], 48000U, reqCh, out UInt32 pf, diag);
            UInt32 openedCh = reqCh;
            if (fd < 0 && reqCh > 1U)
            {
                // Clean fallback to 1-channel mono on single-microphone hardware
                fd = OpenAndConfigurePcm(devs[i], 48000U, 1U, out pf, diag);
                openedCh = 1U;
            }

            if (fd >= 0)
            {
                // Apply optional BSP-defined hardware codec init/route/gain AFTER HW_PARAMS/PREPARE
                LumosAudioHal.ApplySysfsInitAndRoute(profile, mic, gainDb, diag);
                actualHwChannels = (Int32)openedCh;
                periodFrames = pf;
                usedDevice = devs[i];
                diagnostic = diag.ToString();
                WriteDiag(diagnostic);
                return fd;
            }
        }

        diagnostic = $"No ALSA capture PCM device available ({profile.DeviceLabel})";
        diag.AppendLine(diagnostic);
        WriteDiag(diag.ToString());
        return -1;
    }

    public static void SetMicCaptureGain(Int32 micGainLevel)
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 4) return;
        AudioHalProfile profile = LumosAudioHal.ActiveProfile;
        Int32 gainDb = Math.Clamp(micGainLevel, profile.HwGainMinDb, profile.HwGainMaxDb);
        Int32 ctlFd = NativeLinuxInterop.Open(ControlDevPath, NativeLinuxInterop.O_RDWR);
        if (ctlFd >= 0)
        {
            try
            {
                if (!String.IsNullOrEmpty(profile.MixerGainControl))
                {
                    CtlSetByName(ctlFd, profile.MixerGainControl, Math.Min(gainDb, profile.MixerGainMax), null);
                }
            }
            finally
            {
                NativeLinuxInterop.Close(ctlFd);
            }
        }

        LumosAudioHal.ApplySysfsGain(profile, gainDb, null);
    }

    public static Int32 ReadCaptureFrames(Int32 pcmFd, Int16[] buffer, Int32 framesToRead, out Int32 lastErrno, Int32 channels = 1)
    {
        lastErrno = 0;
        Int32 ch = Math.Clamp(channels, 1, 2);
        if (pcmFd < 0 || buffer.Length < framesToRead * ch || framesToRead <= 0)
        {
            return -1;
        }

        fixed (Int16* ptr = buffer)
        {
            SndXferi32 x = default;
            x.Buf = ptr;
            x.Frames = (UInt32)framesToRead;
            Int32 rc = NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_READI_FRAMES, &x);
            if (rc < 0)
            {
                lastErrno = Marshal.GetLastPInvokeError();
                if (lastErrno == EPIPE)
                {
                    NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_PREPARE, null);
                    return 0;
                }

                if (lastErrno == EINTR)
                {
                    return 0;
                }

                return -1;
            }

            return x.Result;
        }
    }

    public static void DropAndClosePcm(Int32 pcmFd)
    {
        if (pcmFd < 0) return;
        try
        {
            NativeLinuxInterop.Ioctl(pcmFd, SNDRV_PCM_IOCTL_DROP, null);
        }
        catch
        {
            // Ignore drop errors on close.
        }

        NativeLinuxInterop.Close(pcmFd);
    }

    public static Boolean WriteMono48kWav(String path, Int16[] samples, Int32 sampleCount)
    {
        return WritePcm48kWav(path, samples, sampleCount, channels: 1);
    }

    public static Boolean WritePcm48kWav(String path, Int16[] samples, Int32 sampleCount, Int32 channels)
    {
        try
        {
            String? dir = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            UInt16 ch = (UInt16)Math.Clamp(channels, 1, 2);
            Int32 count = Math.Clamp(sampleCount, 0, samples.Length);
            if (ch == 2 && (count & 1) != 0) count--;
            UInt32 dataBytes = (UInt32)(count * 2);
            UInt32 riffSize = 36U + dataBytes;
            UInt16 blockAlign = (UInt16)(ch * 2);
            UInt32 byteRate = 48000U * blockAlign;
            Byte[] hdr = new Byte[44];
            hdr[0] = (Byte)'R'; hdr[1] = (Byte)'I'; hdr[2] = (Byte)'F'; hdr[3] = (Byte)'F';
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(4, 4), riffSize);
            hdr[8] = (Byte)'W'; hdr[9] = (Byte)'A'; hdr[10] = (Byte)'V'; hdr[11] = (Byte)'E';
            hdr[12] = (Byte)'f'; hdr[13] = (Byte)'m'; hdr[14] = (Byte)'t'; hdr[15] = (Byte)' ';
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(16, 4), 16U);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(20, 2), 1);          // PCM
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(22, 2), ch);         // 1=mono, 2=stereo
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(24, 4), 48000U);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(28, 4), byteRate);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(32, 2), blockAlign);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.AsSpan(34, 2), 16);         // bits per sample
            hdr[36] = (Byte)'d'; hdr[37] = (Byte)'a'; hdr[38] = (Byte)'t'; hdr[39] = (Byte)'a';
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(40, 4), dataBytes);

            using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
            fs.Write(hdr, 0, hdr.Length);
            if (count > 0)
            {
                Byte[] chunk = new Byte[8192];
                Int32 pos = 0;
                while (pos < count)
                {
                    Int32 n = Math.Min(count - pos, chunk.Length / 2);
                    for (Int32 i = 0; i < n; i++)
                    {
                        BinaryPrimitives.WriteInt16LittleEndian(chunk.AsSpan(i * 2, 2), samples[pos + i]);
                    }

                    fs.Write(chunk, 0, n * 2);
                    pos += n;
                }
            }

            fs.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Int32 OpenAndConfigurePcm48kStereo(out UInt32 periodFrames, StringBuilder diag)
    {
        return OpenAndConfigurePcm(PlaybackDevPath, 48000U, 2U, out periodFrames, diag);
    }

    private static Int32 OpenAndConfigurePcm(String devPath, UInt32 rate, UInt32 channels, out UInt32 periodFrames, StringBuilder diag)
    {
        periodFrames = 1024;
        Int32 fd = NativeLinuxInterop.Open(devPath, NativeLinuxInterop.O_RDWR);
        if (fd < 0)
        {
            diag.AppendLine($"open {devPath} FAILED errno={Marshal.GetLastPInvokeError()}");
            return -1;
        }

        SndPcmHwParams32 hw = default;
        // Initialize all masks to 0xFFFFFFFF and all intervals to [0..UINT_MAX]
        for (Int32 i = 0; i < 24; i++) hw.Masks[i] = 0xFFFFFFFFU;
        for (Int32 i = 0; i < 12; i++)
        {
            hw.Intervals[(i * 3) + 0] = 0U;
            hw.Intervals[(i * 3) + 1] = 0xFFFFFFFFU;
            hw.Intervals[(i * 3) + 2] = 0U;
        }

        hw.Rmask = 0xFFFFFFFFU;
        hw.Cmask = 0U;
        hw.Info = 0xFFFFFFFFU;

        // Set exact ACCESS=RW_INTERLEAVED, FORMAT=S16_LE, SUBFORMAT=STD
        SetMaskSingle(ref hw, MASK_ACCESS, SNDRV_PCM_ACCESS_RW_INTERLEAVED);
        SetMaskSingle(ref hw, MASK_FORMAT, SNDRV_PCM_FORMAT_S16_LE);
        SetMaskSingle(ref hw, MASK_SUBFORMAT, SNDRV_PCM_SUBFORMAT_STD);

        // Set exact CHANNELS, RATE, PERIOD_SIZE=[512..2048], PERIODS=[4..8]
        SetInterval(ref hw, IV_CHANNELS, channels, channels);
        SetInterval(ref hw, IV_RATE, rate, rate);
        SetInterval(ref hw, IV_PERIOD_SIZE, 512U, 2048U);
        SetInterval(ref hw, IV_PERIODS, 4U, 8U);

        if (NativeLinuxInterop.Ioctl(fd, SNDRV_PCM_IOCTL_HW_PARAMS, &hw) < 0)
        {
            diag.AppendLine($"HW_PARAMS({devPath} {rate}Hz {channels}ch) FAILED errno={Marshal.GetLastPInvokeError()}");
            NativeLinuxInterop.Close(fd);
            return -1;
        }

        periodFrames = hw.Intervals[(IV_PERIOD_SIZE * 3) + 0];
        UInt32 bufferFrames = hw.Intervals[(IV_BUFFER_SIZE * 3) + 0];
        if (periodFrames == 0) periodFrames = 1024;
        if (bufferFrames == 0) bufferFrames = periodFrames * 4;

        SndPcmSwParams32 sw = default;
        sw.TstampMode = 0;
        sw.PeriodStep = 1;
        sw.AvailMin = periodFrames;
        sw.StartThreshold = periodFrames;
        sw.StopThreshold = bufferFrames;
        sw.SilenceThreshold = 0;
        sw.SilenceSize = 0;
        sw.Boundary = bufferFrames;
        while (sw.Boundary * 2U <= 0x3FFFFFFFU)
        {
            sw.Boundary *= 2U;
        }

        if (NativeLinuxInterop.Ioctl(fd, SNDRV_PCM_IOCTL_SW_PARAMS, &sw) < 0)
        {
            diag.AppendLine($"SW_PARAMS({devPath}) FAILED errno={Marshal.GetLastPInvokeError()}");
            NativeLinuxInterop.Close(fd);
            return -1;
        }

        if (NativeLinuxInterop.Ioctl(fd, SNDRV_PCM_IOCTL_PREPARE, null) < 0)
        {
            diag.AppendLine($"PREPARE({devPath}) FAILED errno={Marshal.GetLastPInvokeError()}");
            NativeLinuxInterop.Close(fd);
            return -1;
        }

        diag.AppendLine($"PCM OK: {devPath} {rate}Hz {channels}ch S16_LE period={periodFrames} buffer={bufferFrames}");
        return fd;
    }

    private static void SetMaskSingle(ref SndPcmHwParams32 hw, Int32 maskIdx, UInt32 bit)
    {
        Int32 baseOff = maskIdx * 8;
        for (Int32 i = 0; i < 8; i++)
        {
            hw.Masks[baseOff + i] = 0U;
        }

        hw.Masks[baseOff + (Int32)(bit >> 5)] = 1U << (Int32)(bit & 31U);
    }

    private static void SetInterval(ref SndPcmHwParams32 hw, Int32 ivIdx, UInt32 minVal, UInt32 maxVal)
    {
        Int32 off = ivIdx * 3;
        hw.Intervals[off + 0] = minVal;
        hw.Intervals[off + 1] = maxVal;
        hw.Intervals[off + 2] = 0x04U; // integer = 1
    }

    private static Boolean TryLoadWavAsStereo48k(String path, out Int16[] stereo48k, out Double durationSec)
    {
        stereo48k = [];
        durationSec = 1.0;

        try
        {
            Byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 44 || Encoding.ASCII.GetString(raw, 0, 4) != "RIFF" || Encoding.ASCII.GetString(raw, 8, 4) != "WAVE")
            {
                return false;
            }

            Int32 pos = 12;
            Int32 channels = 2;
            Int32 sampleRate = 48000;
            Int32 bitsPerSample = 16;
            Int32 dataOffset = -1;
            Int32 dataLength = 0;

            while (pos + 8 <= raw.Length)
            {
                String chunkId = Encoding.ASCII.GetString(raw, pos, 4);
                Int32 chunkSize = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos + 4, 4));
                Int32 body = pos + 8;
                if (body + chunkSize > raw.Length) chunkSize = Math.Max(0, raw.Length - body);

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    Int16 fmt = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(body, 2));
                    if (fmt != 1) return false;
                    channels = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(body + 2, 2));
                    sampleRate = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(body + 4, 4));
                    bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(body + 14, 2));
                }
                else if (chunkId == "data")
                {
                    dataOffset = body;
                    dataLength = chunkSize;
                    break;
                }

                pos = body + chunkSize + (chunkSize & 1);
            }

            if (dataOffset < 0 || dataLength < 4 || bitsPerSample != 16 || channels is < 1 or > 2 || sampleRate < 8000)
            {
                return false;
            }

            Int32 srcFrames = dataLength / (2 * channels);
            if (srcFrames <= 0) return false;

            if (sampleRate == 48000 && channels == 2)
            {
                stereo48k = new Int16[srcFrames * 2];
                for (Int32 i = 0; i < stereo48k.Length; i++)
                {
                    stereo48k[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(dataOffset + (i * 2), 2));
                }
            }
            else if (sampleRate == 48000 && channels == 1)
            {
                stereo48k = new Int16[srcFrames * 2];
                for (Int32 i = 0; i < srcFrames; i++)
                {
                    Int16 s = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(dataOffset + (i * 2), 2));
                    stereo48k[i * 2] = s;
                    stereo48k[(i * 2) + 1] = s;
                }
            }
            else
            {
                Int32 dstFrames = (Int32)Math.Max(1, Math.Round(srcFrames * (48000.0 / sampleRate)));
                stereo48k = new Int16[dstFrames * 2];
                Double step = (Double)srcFrames / dstFrames;
                for (Int32 i = 0; i < dstFrames; i++)
                {
                    Int32 si = Math.Min(srcFrames - 1, (Int32)(i * step));
                    if (channels == 1)
                    {
                        Int16 s = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(dataOffset + (si * 2), 2));
                        stereo48k[i * 2] = s;
                        stereo48k[(i * 2) + 1] = s;
                    }
                    else
                    {
                        Int32 off = dataOffset + (si * 4);
                        stereo48k[i * 2] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(off, 2));
                        stereo48k[(i * 2) + 1] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(off + 2, 2));
                    }
                }
            }

            durationSec = (stereo48k.Length / 2.0) / 48000.0;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteDiag(String text)
    {
        try
        {
            File.WriteAllText(AudioDiagPath, text);
        }
        catch
        {
            // Ignore outside /run.
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
