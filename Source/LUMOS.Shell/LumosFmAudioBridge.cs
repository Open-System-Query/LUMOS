namespace LUMOS.Shell;

/// <summary>
/// Forwards captured FM Radio 48 kHz PCM audio to LUMOS Companion (USB) or Bluetooth A2DP
/// when FM Radio is active and the system audio output device is set to USB or Bluetooth.
/// </summary>
internal static class LumosFmAudioBridge
{
    private static readonly Object Sync = new();
    private static Thread? _thread;
    private static volatile Boolean _stopRequested;
    private static volatile String _activeTargetKey = String.Empty;
    private static Func<Int32>? _getVolumePercent;

    public static void SyncState(Boolean fmPoweredOn, String outputDeviceKey, Func<Int32> getVolumePercent)
    {
        String normalized = LumosAudioOutputStore.NormalizeDeviceKey(outputDeviceKey);
        Boolean needRemoteBridge = fmPoweredOn &&
                                   (normalized == LumosAudioOutputStore.OutputUsb ||
                                    LumosAudioOutputStore.IsBluetoothKey(normalized));

        if (!needRemoteBridge || !OperatingSystem.IsLinux() || IntPtr.Size != 4)
        {
            Stop();
            return;
        }

        lock (Sync)
        {
            _activeTargetKey = normalized;
            _getVolumePercent = getVolumePercent;
            if (_thread is { IsAlive: true })
            {
                return;
            }

            _stopRequested = false;
            _thread = new Thread(CaptureForwardLoop)
            {
                IsBackground = true,
                Name = "lumos-fm-bridge"
            };
            _thread.Start();
        }
    }

    public static void Stop()
    {
        Thread? t;
        lock (Sync)
        {
            _stopRequested = true;
            _activeTargetKey = String.Empty;
            t = _thread;
            _thread = null;
        }

        if (t is not null && t.IsAlive)
        {
            try { t.Join(350); } catch { }
        }
    }

    private static void CaptureForwardLoop()
    {
        Int32 pcmFd = -1;
        Int32 actualCh = 1;
        try
        {
            AudioHalProfile profile = LumosAudioHal.ActiveProfile;
            AudioMicProfile mic = profile.Microphones[0];
            pcmFd = LumosAlsaAudioEngine.OpenCapturePcm(mic, 18, out actualCh, out UInt32 periodFrames, out _, out _);
            if (pcmFd < 0)
            {
                return;
            }

            Int32 framesPerRead = (Int32)Math.Clamp(periodFrames, 256U, 1024U);
            Int16[] raw = new Int16[framesPerRead * Math.Max(1, actualCh)];
            Int16[] stereo = new Int16[framesPerRead * 2];

            while (!_stopRequested)
            {
                String target = _activeTargetKey;
                if (String.IsNullOrEmpty(target))
                {
                    break;
                }

                Int32 frames = LumosAlsaAudioEngine.ReadCaptureFrames(pcmFd, raw, framesPerRead, out _, actualCh);
                if (frames <= 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                Int32 volPct = Math.Clamp(_getVolumePercent?.Invoke() ?? LumosAudioOutputStore.DefaultNewDeviceVolume, 0, 100);
                Int32 scale = volPct <= 0 ? 0 : Math.Clamp((volPct * 256) / 100, 12, 256);

                if (actualCh == 2)
                {
                    for (Int32 i = 0; i < frames * 2; i++)
                    {
                        stereo[i] = scale == 0 ? (Int16)0 : (Int16)((raw[i] * scale) >> 8);
                    }
                }
                else
                {
                    for (Int32 i = 0; i < frames; i++)
                    {
                        Int16 s = scale == 0 ? (Int16)0 : (Int16)((raw[i] * scale) >> 8);
                        stereo[i * 2] = s;
                        stereo[(i * 2) + 1] = s;
                    }
                }

                Int32 sampleCount = frames * 2;
                if (LumosAudioOutputStore.IsBluetoothKey(target) && LumosBluetoothA2dpStreamer.IsConnected)
                {
                    LumosBluetoothA2dpStreamer.PublishStereo48kPcm(stereo, sampleCount);
                }
                else if (target == LumosAudioOutputStore.OutputUsb && LumosCompanionAudioBridge.ForwardToCompanion)
                {
                    LumosCompanionAudioBridge.PublishStereo48kPcm(stereo, sampleCount);
                }
            }
        }
        catch
        {
            // Exit capture forward cleanly when hardware capture isn't active.
        }
        finally
        {
            if (pcmFd >= 0)
            {
                LumosAlsaAudioEngine.DropAndClosePcm(pcmFd);
            }
        }
    }
}
