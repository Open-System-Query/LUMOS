using System.Buffers.Binary;

namespace LUMOS.Sdk;

/// <summary>
/// Process-wide bridge connecting the active OS audio playback engine to an attached
/// Companion client over USB/TCP, with bidirectional USB output &amp; ducking sync.
/// </summary>
public static class LumosCompanionAudioBridge
{
    private static readonly Object Sync = new();
    private static Action<Byte[], Int32>? _sink;
    private static Action<Boolean, Boolean>? _hostStateNotifier;
    private static volatile Boolean _connected;
    private static volatile Boolean _localUsbRouting;
    private static volatile Boolean _remoteForwardToCompanion;
    private static volatile Boolean _remoteDuckPhoneSpeaker;

    public static Boolean IsCompanionConnected => _connected;
    public static Boolean LocalUsbRouting => _localUsbRouting;
    public static Boolean ForwardToCompanion => _connected && (_localUsbRouting || _remoteForwardToCompanion);
    public static Boolean DuckPhoneSpeaker => _connected && (_localUsbRouting || (_remoteForwardToCompanion && _remoteDuckPhoneSpeaker));

    public static event Action? StateChanged;
    public static event Action<Boolean, Boolean>? RemoteControlChanged;

    public static void SetHostStateNotifier(Action<Boolean, Boolean>? notifier)
    {
        lock (Sync)
        {
            _hostStateNotifier = notifier;
        }
    }

    public static void SetSink(Action<Byte[], Int32>? sink)
    {
        Boolean notifyRemote = false;
        Boolean fwdState = false;
        Boolean duckState = false;
        Action<Boolean, Boolean>? hostNotifier = null;

        lock (Sync)
        {
            _sink = sink;
            _connected = sink is not null;
            if (!_connected)
            {
                _localUsbRouting = false;
                _remoteForwardToCompanion = false;
                _remoteDuckPhoneSpeaker = false;
            }
            else if (_localUsbRouting && _hostStateNotifier is not null)
            {
                notifyRemote = true;
                fwdState = true;
                duckState = true;
                hostNotifier = _hostStateNotifier;
            }
        }

        if (notifyRemote)
        {
            try { hostNotifier?.Invoke(fwdState, duckState); } catch { }
        }

        StateChanged?.Invoke();
    }

    /// <summary>
    /// Called by phone system audio routing when user selects/deselects "USB" output.
    /// Synchronizes Companion desktop audio playback state back to the host.
    /// </summary>
    public static void SetLocalUsbRouting(Boolean enabled)
    {
        Boolean changed;
        Boolean notifyHost = false;
        Action<Boolean, Boolean>? hostNotifier;

        lock (Sync)
        {
            changed = _localUsbRouting != enabled || (!enabled && _remoteForwardToCompanion);
            _localUsbRouting = enabled;
            if (!enabled)
            {
                // Exiting USB output clears remote forwarding override so audio plays cleanly on phone speaker/BT/headphones.
                _remoteForwardToCompanion = false;
                _remoteDuckPhoneSpeaker = false;
            }

            hostNotifier = _hostStateNotifier;
            if (_connected && hostNotifier is not null)
            {
                notifyHost = true;
            }
        }

        if (notifyHost)
        {
            try { hostNotifier?.Invoke(enabled, enabled); } catch { }
        }

        if (changed)
        {
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Called when LUMOS Companion sends MsgAudioControl from the desktop PC.
    /// </summary>
    public static void SetRemoteControl(Boolean forwardEnabled, Boolean duckPhoneSpeaker)
    {
        Boolean changed;
        Boolean nextFwd;
        Boolean nextDuck;
        lock (Sync)
        {
            nextFwd = _connected && forwardEnabled;
            nextDuck = nextFwd && duckPhoneSpeaker;
            changed = nextFwd != _remoteForwardToCompanion ||
                      nextDuck != _remoteDuckPhoneSpeaker ||
                      nextFwd != _localUsbRouting;
            _remoteForwardToCompanion = nextFwd;
            _remoteDuckPhoneSpeaker = nextDuck;
            _localUsbRouting = nextFwd && nextDuck;
        }

        if (changed)
        {
            RemoteControlChanged?.Invoke(nextFwd, nextDuck);
            StateChanged?.Invoke();
        }
    }

    public static void ResetOnDisconnect()
    {
        Boolean hadState;
        lock (Sync)
        {
            hadState = _connected || _localUsbRouting || _remoteForwardToCompanion || _remoteDuckPhoneSpeaker;
            _sink = null;
            _connected = false;
            _localUsbRouting = false;
            _remoteForwardToCompanion = false;
            _remoteDuckPhoneSpeaker = false;
        }

        if (hadState)
        {
            StateChanged?.Invoke();
        }
    }

    public static void PublishStereo48kPcm(ReadOnlySpan<Int16> stereoSamples, Int32 sampleCount)
    {
        if (!ForwardToCompanion || sampleCount <= 0)
        {
            return;
        }

        Int32 clampedCount = Math.Min(sampleCount, stereoSamples.Length);
        if ((clampedCount & 1) != 0)
        {
            clampedCount--;
        }

        if (clampedCount <= 0)
        {
            return;
        }

        Action<Byte[], Int32>? sink;
        lock (Sync)
        {
            if (!_connected || (!_localUsbRouting && !_remoteForwardToCompanion))
            {
                return;
            }

            sink = _sink;
        }

        if (sink is null)
        {
            return;
        }

        Int32 byteLen = clampedCount * 2;
        Byte[] bytes = new Byte[byteLen];
        if (BitConverter.IsLittleEndian)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(stereoSamples.Slice(0, clampedCount)).CopyTo(bytes);
        }
        else
        {
            for (Int32 i = 0; i < clampedCount; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), stereoSamples[i]);
            }
        }

        try
        {
            sink(bytes, byteLen);
        }
        catch { }
    }
}
