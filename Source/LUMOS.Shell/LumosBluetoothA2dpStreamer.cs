using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace LUMOS.Shell;

/// <summary>
/// Pure .NET 11 NativeAOT Bluetooth A2DP Source over Linux kernel AF_BLUETOOTH L2CAP
/// (AVDTP signaling + media transport sockets, PSM 0x0019). Zero BlueZ/PulseAudio daemons needed.
/// </summary>
internal sealed unsafe class LumosBluetoothA2dpStreamer : IDisposable
{
    private const Int32 AfBluetooth = 31;
    private const Int32 SockSeqPacket = 5;
    private const Int32 BtProtoL2cap = 0;
    private const UInt16 PsmAvdtp = 0x0019;

    private const Int32 SolBluetooth = 274;
    private const Int32 BtSecurity = 4;
    private const Byte BtSecurityLow = 1;
    private const Byte BtSecurityMedium = 2;

    private const Int32 SolL2cap = 6;
    private const Int32 L2capOptions = 0x01;

    private const Byte AvdtpPktSingle = 0x00;
    private const Byte AvdtpMsgCommand = 0x00;
    private const Byte AvdtpMsgAccept = 0x02;
    private const Byte AvdtpMsgReject = 0x03;

    private const Byte AvdtpDiscover = 0x01;
    private const Byte AvdtpGetCapabilities = 0x02;
    private const Byte AvdtpSetConfiguration = 0x03;
    private const Byte AvdtpOpen = 0x06;
    private const Byte AvdtpStart = 0x07;
    private const Byte AvdtpClose = 0x08;
    private const Byte AvdtpSuspend = 0x09;
    private const Byte AvdtpAbort = 0x0A;
    private const Byte AvdtpGetAllCapabilities = 0x0C;

    private const Byte CatMediaTransport = 0x01;
    private const Byte CatMediaCodec = 0x07;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SockAddrL2
    {
        public UInt16 Family;
        public UInt16 Psm;
        public fixed Byte BdAddr[6];
        public UInt16 Cid;
        public Byte BdAddrType;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BtSecurityOpt
    {
        public Byte Level;
        public Byte KeySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct L2capOpts
    {
        public UInt16 Omtu;
        public UInt16 Imtu;
        public UInt16 FlushTo;
        public Byte Mode;
        public Byte Fcs;
        public Byte MaxTx;
        public UInt16 TxWinSize;
    }

    private static readonly Object GlobalSync = new();
    private static LumosBluetoothA2dpStreamer? _active;

    private readonly Object _ioSync = new();
    private Int32 _sigFd = -1;
    private Int32 _mediaFd = -1;
    private Byte _acpSeid = 1;
    private readonly Byte _intSeid = 1;
    private Byte _txLabel;
    private Int32 _omtu = 672;
    private Boolean _needResampleTo44100;
    private LumosSbcEncoder _encoder = new();
    private Int16[] _pcmAccum = new Int16[256 * 16];
    private Int32 _pcmAccumCount;
    private Double _resamplePos;
    private UInt16 _rtpSeq = 1;
    private UInt32 _rtpTimestamp;
    private readonly UInt32 _ssrc = (UInt32)(Environment.TickCount64 & 0x7FFFFFFF) | 0x10000000U;
    private volatile Boolean _connected;
    private Thread? _sigThread;
    private Action? _onDisconnected;

    public String Address { get; private set; } = String.Empty;
    public String DeviceName { get; private set; } = String.Empty;

    public static Boolean IsConnected
    {
        get
        {
            lock (GlobalSync)
            {
                return _active is { _connected: true };
            }
        }
    }

    public static String? ConnectedAddress
    {
        get
        {
            lock (GlobalSync)
            {
                return _active is { _connected: true } a ? a.Address : null;
            }
        }
    }

    public static String? ConnectedName
    {
        get
        {
            lock (GlobalSync)
            {
                return _active is { _connected: true } a ? a.DeviceName : null;
            }
        }
    }

    public static Boolean ConnectActive(String address, String deviceName, Action? onDisconnected, out String error)
    {
        DisconnectActive();

        LumosBluetoothA2dpStreamer? streamer = new();
        if (!streamer.Connect(address, deviceName, onDisconnected, out error))
        {
            streamer.Dispose();
            return false;
        }

        lock (GlobalSync)
        {
            _active = streamer;
        }

        return true;
    }

    public static void DisconnectActive()
    {
        LumosBluetoothA2dpStreamer? old;
        lock (GlobalSync)
        {
            old = _active;
            _active = null;
        }

        old?.Dispose();
    }

    public static void PublishStereo48kPcm(ReadOnlySpan<Int16> stereoSamples, Int32 sampleCount)
    {
        LumosBluetoothA2dpStreamer? cur;
        lock (GlobalSync)
        {
            cur = _active;
        }

        if (cur is not null && cur._connected)
        {
            cur.WriteStereo48kPcm(stereoSamples, sampleCount);
        }
    }

    public Boolean Connect(String address, String deviceName, Action? onDisconnected, out String error)
    {
        error = String.Empty;
        if (!OperatingSystem.IsLinux())
        {
            error = "Bluetooth audio requires Linux hardware";
            return false;
        }

        if (!TryParseBdAddrLe(address, out Byte[] bdAddrLe))
        {
            error = "Invalid Bluetooth address";
            return false;
        }

        Address = address.Trim().ToUpperInvariant();
        DeviceName = String.IsNullOrWhiteSpace(deviceName) ? Address : deviceName.Trim();
        _onDisconnected = onDisconnected;

        // 1. Connect AVDTP signaling L2CAP socket (MEDIUM security, fallback LOW if sink doesn't bond yet)
        _sigFd = ConnectL2capSocket(bdAddrLe, BtSecurityMedium, timeoutMs: 8000, out Int32 errNo);
        if (_sigFd < 0)
        {
            _sigFd = ConnectL2capSocket(bdAddrLe, BtSecurityLow, timeoutMs: 7000, out errNo);
        }

        if (_sigFd < 0)
        {
            error = errNo switch
            {
                110 or 115 => "Bluetooth speaker did not respond",
                111 => "Bluetooth speaker refused audio connection",
                112 or 113 => "Bluetooth speaker unreachable or out of range",
                _ => $"Bluetooth L2CAP failed (errno {errNo})"
            };
            return false;
        }

        // 2. Discover Audio Sink Stream Endpoints
        Byte[] discoverRsp = TransactAvdtp(AvdtpDiscover, []);
        if (discoverRsp.Length < 4 || !IsAcceptResponse(discoverRsp))
        {
            error = "Device has no A2DP audio sink";
            return false;
        }

        Byte chosenSeid = 0;
        Byte[] chosenSbcCaps = [];
        for (Int32 i = 2; i + 1 < discoverRsp.Length; i += 2)
        {
            Byte b0 = discoverRsp[i];
            Byte b1 = discoverRsp[i + 1];
            Byte seid = (Byte)(b0 >> 2);
            Boolean inUse = (b0 & 0x02) != 0;
            Byte mediaType = (Byte)(b1 >> 4);
            Byte tsep = (Byte)((b1 >> 3) & 0x01); // 0=SRC, 1=SNK
            if (seid == 0 || inUse || mediaType != 0 || tsep != 1)
            {
                continue;
            }

            Byte[] capRsp = TransactAvdtp(AvdtpGetAllCapabilities, [(Byte)(seid << 2)]);
            if (capRsp.Length < 4 || !IsAcceptResponse(capRsp))
            {
                capRsp = TransactAvdtp(AvdtpGetCapabilities, [(Byte)(seid << 2)]);
            }

            if (capRsp.Length >= 8 && IsAcceptResponse(capRsp) && TryExtractSbcCapabilities(capRsp.AsSpan(2), out Byte[] sbcCaps))
            {
                chosenSeid = seid;
                chosenSbcCaps = sbcCaps;
                break;
            }
        }

        if (chosenSeid == 0 || chosenSbcCaps.Length < 4)
        {
            error = "Device does not support SBC audio";
            return false;
        }

        _acpSeid = chosenSeid;
        Byte[] sbcConfig = NegotiateSbcConfiguration(chosenSbcCaps, out SbcSamplingFrequency freq, out SbcChannelMode chMode, out Byte bitpool);
        _encoder = new LumosSbcEncoder(freq, chMode, bitpool);
        _needResampleTo44100 = (freq == SbcSamplingFrequency.Freq44100);
        _pcmAccumCount = 0;
        _resamplePos = 0.0;

        // 3. AVDTP_SET_CONFIGURATION
        Byte[] setCfgPayload =
        [
            (Byte)(_acpSeid << 2),
            (Byte)(_intSeid << 2),
            CatMediaTransport, 0x00,
            CatMediaCodec, 0x06, 0x00, 0x00, // Media Type Audio (0x00), Codec SBC (0x00)
            sbcConfig[0], sbcConfig[1], sbcConfig[2], sbcConfig[3]
        ];
        Byte[] setCfgRsp = TransactAvdtp(AvdtpSetConfiguration, setCfgPayload);
        if (!IsAcceptResponse(setCfgRsp))
        {
            error = "Failed to configure Bluetooth SBC audio";
            return false;
        }

        // 4. AVDTP_OPEN
        Byte[] openRsp = TransactAvdtp(AvdtpOpen, [(Byte)(_acpSeid << 2)]);
        if (!IsAcceptResponse(openRsp))
        {
            error = "Failed to open Bluetooth audio stream";
            return false;
        }

        // 5. Connect AVDTP media transport L2CAP socket (second connection on PSM 0x0019)
        _mediaFd = ConnectL2capSocket(bdAddrLe, BtSecurityMedium, timeoutMs: 6000, out errNo);
        if (_mediaFd < 0)
        {
            _mediaFd = ConnectL2capSocket(bdAddrLe, BtSecurityLow, timeoutMs: 6000, out errNo);
        }

        if (_mediaFd < 0)
        {
            error = $"Failed to open Bluetooth media channel (errno {errNo})";
            return false;
        }

        L2capOpts l2opts = default;
        UInt32 optLen = (UInt32)sizeof(L2capOpts);
        if (NativeLinuxInterop.GetSockOpt(_mediaFd, SolL2cap, L2capOptions, &l2opts, &optLen) == 0 && l2opts.Omtu >= 256)
        {
            _omtu = Math.Clamp((Int32)l2opts.Omtu, 335, 672);
        }
        else
        {
            _omtu = 672;
        }

        // 6. AVDTP_START
        Byte[] startRsp = TransactAvdtp(AvdtpStart, [(Byte)(_acpSeid << 2)]);
        if (!IsAcceptResponse(startRsp))
        {
            error = "Bluetooth device declined stream start";
            return false;
        }

        _connected = true;
        _sigThread = new Thread(SignalingMonitorLoop)
        {
            IsBackground = true,
            Name = "lumos-bt-a2dp-sig"
        };
        _sigThread.Start();
        return true;
    }

    public void WriteStereo48kPcm(ReadOnlySpan<Int16> stereo48k, Int32 sampleCount)
    {
        if (!_connected || sampleCount < 2)
        {
            return;
        }

        Int32 clamped = Math.Min(sampleCount, stereo48k.Length) & ~1;
        if (clamped <= 0)
        {
            return;
        }

        lock (_ioSync)
        {
            if (!_connected || _mediaFd < 0)
            {
                return;
            }

            if (_needResampleTo44100)
            {
                AppendResampled44100(stereo48k.Slice(0, clamped));
            }
            else
            {
                EnsureCapacity(_pcmAccumCount + clamped);
                stereo48k.Slice(0, clamped).CopyTo(_pcmAccum.AsSpan(_pcmAccumCount));
                _pcmAccumCount += clamped;
            }

            const Int32 SamplesPerSbcFrame = LumosSbcEncoder.SamplesPerChannelPerFrame * 2; // 256 stereo samples
            Int32 sbcFrameLen = _encoder.FrameBytes;
            Int32 maxPayload = Math.Max(sbcFrameLen, _omtu - 13);
            Int32 maxFramesPerPkt = Math.Clamp(maxPayload / Math.Max(1, sbcFrameLen), 1, 7);

            Byte[]? pkt = null;
            Int32 consumed = 0;
            while (_pcmAccumCount - consumed >= maxFramesPerPkt * SamplesPerSbcFrame ||
                   (_pcmAccumCount - consumed >= SamplesPerSbcFrame && maxFramesPerPkt == 1))
            {
                Int32 framesAvail = (_pcmAccumCount - consumed) / SamplesPerSbcFrame;
                Int32 framesToPack = Math.Min(framesAvail, maxFramesPerPkt);
                if (framesToPack <= 0)
                {
                    break;
                }

                Byte[] sbcBuf = new Byte[framesToPack * sbcFrameLen];
                for (Int32 f = 0; f < framesToPack; f++)
                {
                    _encoder.EncodeFrame(
                        _pcmAccum.AsSpan(consumed + (f * SamplesPerSbcFrame), SamplesPerSbcFrame),
                        sbcBuf.AsSpan(f * sbcFrameLen, sbcFrameLen));
                }

                pkt ??= new Byte[13 + (maxFramesPerPkt * sbcFrameLen)];
                Int32 pktLen = LumosSbcEncoder.BuildRtpSbcPacket(
                    sbcBuf, framesToPack, ref _rtpSeq, ref _rtpTimestamp, _ssrc, pkt);

                fixed (Byte* pPkt = pkt)
                {
                    IntPtr sent = NativeLinuxInterop.Send(_mediaFd, pPkt, (UIntPtr)pktLen, 0);
                    if (sent <= 0)
                    {
                        Int32 err = Marshal.GetLastPInvokeError();
                        if (err != 11 && err != 4) // EAGAIN / EINTR
                        {
                            HandleLinkLost();
                            return;
                        }
                    }
                }

                consumed += framesToPack * SamplesPerSbcFrame;
            }

            // Also flush any leftover complete SBC frames (>0) so short chimes don't wait
            if (_pcmAccumCount - consumed >= SamplesPerSbcFrame)
            {
                Int32 framesToPack = Math.Min((_pcmAccumCount - consumed) / SamplesPerSbcFrame, maxFramesPerPkt);
                Byte[] sbcBuf = new Byte[framesToPack * sbcFrameLen];
                for (Int32 f = 0; f < framesToPack; f++)
                {
                    _encoder.EncodeFrame(
                        _pcmAccum.AsSpan(consumed + (f * SamplesPerSbcFrame), SamplesPerSbcFrame),
                        sbcBuf.AsSpan(f * sbcFrameLen, sbcFrameLen));
                }

                Byte[] rtp = new Byte[13 + sbcBuf.Length];
                Int32 pktLen = LumosSbcEncoder.BuildRtpSbcPacket(
                    sbcBuf, framesToPack, ref _rtpSeq, ref _rtpTimestamp, _ssrc, rtp);
                fixed (Byte* pRtp = rtp)
                {
                    _ = NativeLinuxInterop.Send(_mediaFd, pRtp, (UIntPtr)pktLen, 0);
                }

                consumed += framesToPack * SamplesPerSbcFrame;
            }

            if (consumed > 0)
            {
                Int32 rem = _pcmAccumCount - consumed;
                if (rem > 0)
                {
                    Array.Copy(_pcmAccum, consumed, _pcmAccum, 0, rem);
                }

                _pcmAccumCount = rem;
            }
        }
    }

    private void AppendResampled44100(ReadOnlySpan<Int16> stereo48k)
    {
        Int32 inFrames = stereo48k.Length / 2;
        if (inFrames < 2)
        {
            return;
        }

        const Double Ratio = 48000.0 / 44100.0;
        while (_resamplePos + 1.0 < inFrames)
        {
            Int32 i0 = (Int32)_resamplePos;
            Double frac = _resamplePos - i0;
            Int16 l0 = stereo48k[i0 * 2];
            Int16 r0 = stereo48k[(i0 * 2) + 1];
            Int16 l1 = stereo48k[(i0 + 1) * 2];
            Int16 r1 = stereo48k[((i0 + 1) * 2) + 1];

            EnsureCapacity(_pcmAccumCount + 2);
            _pcmAccum[_pcmAccumCount++] = (Int16)Math.Clamp((Int32)Math.Round(l0 + ((l1 - l0) * frac)), Int16.MinValue, Int16.MaxValue);
            _pcmAccum[_pcmAccumCount++] = (Int16)Math.Clamp((Int32)Math.Round(r0 + ((r1 - r0) * frac)), Int16.MinValue, Int16.MaxValue);
            _resamplePos += Ratio;
        }

        _resamplePos -= Math.Max(0, inFrames - 1);
    }

    private void EnsureCapacity(Int32 needed)
    {
        if (_pcmAccum.Length >= needed)
        {
            return;
        }

        Array.Resize(ref _pcmAccum, Math.Max(needed, _pcmAccum.Length * 2));
    }

    private Byte[] TransactAvdtp(Byte signalId, ReadOnlySpan<Byte> payload)
    {
        if (_sigFd < 0)
        {
            return [];
        }

        Byte label = (Byte)(_txLabel & 0x0F);
        _txLabel = (Byte)((_txLabel + 1) & 0x0F);

        Byte[] req = new Byte[2 + payload.Length];
        req[0] = (Byte)((label << 4) | (AvdtpPktSingle << 2) | AvdtpMsgCommand);
        req[1] = (Byte)(signalId & 0x3F);
        payload.CopyTo(req.AsSpan(2));

        fixed (Byte* pReq = req)
        {
            if (NativeLinuxInterop.Send(_sigFd, pReq, (UIntPtr)req.Length, 0) <= 0)
            {
                return [];
            }
        }

        Byte[] rsp = new Byte[256];
        Int64 deadline = Environment.TickCount64 + 3500;
        while (Environment.TickCount64 < deadline)
        {
            NativeLinuxInterop.PollFd pfd = new() { Fd = _sigFd, Events = NativeLinuxInterop.POLLIN };
            Int32 prc = NativeLinuxInterop.Poll(&pfd, 1, 400);
            if (prc <= 0)
            {
                continue;
            }

            if ((pfd.Revents & (NativeLinuxInterop.POLLERR | NativeLinuxInterop.POLLHUP)) != 0)
            {
                return [];
            }

            fixed (Byte* pRsp = rsp)
            {
                IntPtr got = NativeLinuxInterop.Recv(_sigFd, pRsp, (UIntPtr)rsp.Length, 0);
                if (got <= 0)
                {
                    return [];
                }

                Int32 n = (Int32)got;
                if (n >= 2)
                {
                    Byte rLabel = (Byte)((rsp[0] >> 4) & 0x0F);
                    Byte rType = (Byte)(rsp[0] & 0x03);
                    if (rType == AvdtpMsgCommand)
                    {
                        ReplyIncomingCommand(rsp[0], rsp[1]);
                        continue;
                    }

                    if (rLabel == label)
                    {
                        return rsp[..n];
                    }
                }
            }
        }

        return [];
    }

    private void SignalingMonitorLoop()
    {
        Byte[] buf = new Byte[256];
        while (_connected && _sigFd >= 0)
        {
            try
            {
                NativeLinuxInterop.PollFd pfd = new() { Fd = _sigFd, Events = NativeLinuxInterop.POLLIN };
                Int32 prc = NativeLinuxInterop.Poll(&pfd, 1, 500);
                if (prc < 0) break;
                if ((pfd.Revents & (NativeLinuxInterop.POLLERR | NativeLinuxInterop.POLLHUP)) != 0)
                {
                    HandleLinkLost();
                    break;
                }

                if (prc == 0) continue;

                fixed (Byte* pBuf = buf)
                {
                    IntPtr got = NativeLinuxInterop.Recv(_sigFd, pBuf, (UIntPtr)buf.Length, 0);
                    if (got <= 0)
                    {
                        HandleLinkLost();
                        break;
                    }

                    if ((Int32)got >= 2 && (buf[0] & 0x03) == AvdtpMsgCommand)
                    {
                        ReplyIncomingCommand(buf[0], buf[1]);
                        if (buf[1] == AvdtpClose || buf[1] == AvdtpAbort)
                        {
                            HandleLinkLost();
                            break;
                        }
                    }
                }
            }
            catch
            {
                HandleLinkLost();
                break;
            }
        }
    }

    private void ReplyIncomingCommand(Byte hdr0, Byte sigId)
    {
        if (_sigFd < 0) return;
        Byte tx = (Byte)(hdr0 & 0xF0);
        Byte* ack = stackalloc Byte[2];
        ack[0] = (Byte)(tx | (AvdtpPktSingle << 2) | AvdtpMsgAccept);
        ack[1] = sigId;
        _ = NativeLinuxInterop.Send(_sigFd, ack, 2, 0);
    }

    private void HandleLinkLost()
    {
        Boolean wasConnected = _connected;
        _connected = false;
        lock (GlobalSync)
        {
            if (ReferenceEquals(_active, this))
            {
                _active = null;
            }
        }

        CloseSockets();
        if (wasConnected)
        {
            try { _onDisconnected?.Invoke(); } catch { }
        }
    }

    private static Boolean IsAcceptResponse(Byte[] rsp) =>
        rsp.Length >= 2 && (rsp[0] & 0x03) == AvdtpMsgAccept;

    private static Boolean TryExtractSbcCapabilities(ReadOnlySpan<Byte> caps, out Byte[] sbc4Bytes)
    {
        sbc4Bytes = [];
        Int32 idx = 0;
        while (idx + 1 < caps.Length)
        {
            Byte cat = caps[idx];
            Byte losc = caps[idx + 1];
            idx += 2;
            if (idx + losc > caps.Length) break;

            if (cat == CatMediaCodec && losc >= 6 && (caps[idx] >> 4) == 0 && caps[idx + 1] == 0)
            {
                sbc4Bytes = caps.Slice(idx + 2, 4).ToArray();
                return true;
            }

            idx += losc;
        }

        return false;
    }

    private static Byte[] NegotiateSbcConfiguration(
        Byte[] sinkCaps,
        out SbcSamplingFrequency freq,
        out SbcChannelMode chMode,
        out Byte bitpool)
    {
        Byte b0 = sinkCaps[0];
        Byte b1 = sinkCaps[1];
        Byte minBp = Math.Clamp(sinkCaps[2], (Byte)2, (Byte)53);
        Byte maxBp = Math.Clamp(sinkCaps[3], minBp, (Byte)53);

        // Prefer 48 kHz (bit 4), fallback 44.1 kHz (bit 5), else 32/16
        Byte freqMask;
        if ((b0 & 0x10) != 0)
        {
            freq = SbcSamplingFrequency.Freq48000;
            freqMask = 0x10;
        }
        else if ((b0 & 0x20) != 0)
        {
            freq = SbcSamplingFrequency.Freq44100;
            freqMask = 0x20;
        }
        else if ((b0 & 0x40) != 0)
        {
            freq = SbcSamplingFrequency.Freq32000;
            freqMask = 0x40;
        }
        else
        {
            freq = SbcSamplingFrequency.Freq48000;
            freqMask = 0x10;
        }

        // Prefer Joint Stereo (0x01) -> Stereo (0x02) -> Dual (0x04) -> Mono (0x08)
        Byte chMask;
        if ((b0 & 0x01) != 0)
        {
            chMode = SbcChannelMode.JointStereo;
            chMask = 0x01;
        }
        else if ((b0 & 0x02) != 0)
        {
            chMode = SbcChannelMode.Stereo;
            chMask = 0x02;
        }
        else if ((b0 & 0x04) != 0)
        {
            chMode = SbcChannelMode.DualChannel;
            chMask = 0x04;
        }
        else
        {
            chMode = SbcChannelMode.Mono;
            chMask = 0x08;
        }

        // Prefer 16 blocks (0x10) + 8 subbands (0x04) + Loudness (0x01)
        Byte blkMask = (b1 & 0x10) != 0 ? (Byte)0x10 : (Byte)0x10;
        Byte sbMask = (b1 & 0x04) != 0 ? (Byte)0x04 : (Byte)0x04;
        Byte allocMask = (b1 & 0x01) != 0 ? (Byte)0x01 : (Byte)0x02;

        bitpool = Math.Clamp((Byte)35, minBp, Math.Min(maxBp, (Byte)53));
        return [(Byte)(freqMask | chMask), (Byte)(blkMask | sbMask | allocMask), minBp, bitpool];
    }

    private static Int32 ConnectL2capSocket(Byte[] bdAddrLe, Byte secLevel, Int32 timeoutMs, out Int32 errNo)
    {
        errNo = 0;
        Int32 fd = NativeLinuxInterop.Socket(AfBluetooth, SockSeqPacket, BtProtoL2cap);
        if (fd < 0)
        {
            errNo = Marshal.GetLastPInvokeError();
            return -1;
        }

        BtSecurityOpt sec = new() { Level = secLevel, KeySize = 0 };
        _ = NativeLinuxInterop.SetSockOpt(fd, SolBluetooth, BtSecurity, &sec, (UInt32)sizeof(BtSecurityOpt));

        Int32 oldFlags = NativeLinuxInterop.Fcntl(fd, NativeLinuxInterop.F_GETFL, 0);
        if (oldFlags >= 0)
        {
            _ = NativeLinuxInterop.Fcntl(fd, NativeLinuxInterop.F_SETFL, oldFlags | NativeLinuxInterop.O_NONBLOCK);
        }

        SockAddrL2 dst = default;
        dst.Family = (UInt16)AfBluetooth;
        dst.Psm = PsmAvdtp;
        for (Int32 i = 0; i < 6; i++)
        {
            dst.BdAddr[i] = bdAddrLe[i];
        }

        dst.BdAddrType = 0; // BDADDR_BREDR

        Int32 rc = NativeLinuxInterop.Connect(fd, &dst, (UInt32)sizeof(SockAddrL2));
        if (rc < 0)
        {
            Int32 err = Marshal.GetLastPInvokeError();
            if (err != NativeLinuxInterop.EINPROGRESS)
            {
                errNo = err;
                NativeLinuxInterop.Close(fd);
                return -1;
            }

            NativeLinuxInterop.PollFd pfd = new() { Fd = fd, Events = NativeLinuxInterop.POLLOUT };
            Int32 prc = NativeLinuxInterop.Poll(&pfd, 1, timeoutMs);
            if (prc <= 0 || (pfd.Revents & (NativeLinuxInterop.POLLERR | NativeLinuxInterop.POLLHUP)) != 0)
            {
                Int32 soErr = prc == 0 ? 110 : 111;
                UInt32 optLen = 4;
                _ = NativeLinuxInterop.GetSockOpt(fd, 1 /* SOL_SOCKET */, 4 /* SO_ERROR */, &soErr, &optLen);
                errNo = soErr != 0 ? soErr : 110;
                NativeLinuxInterop.Close(fd);
                return -1;
            }
        }

        if (oldFlags >= 0)
        {
            _ = NativeLinuxInterop.Fcntl(fd, NativeLinuxInterop.F_SETFL, oldFlags & ~NativeLinuxInterop.O_NONBLOCK);
        }

        return fd;
    }

    public static Boolean TryParseBdAddrLe(String address, out Byte[] bdAddrLe)
    {
        bdAddrLe = new Byte[6];
        if (String.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        String[] parts = address.Trim().Split(':');
        if (parts.Length != 6)
        {
            return false;
        }

        for (Int32 i = 0; i < 6; i++)
        {
            if (!Byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out Byte b))
            {
                return false;
            }

            bdAddrLe[5 - i] = b;
        }

        return true;
    }

    private void CloseSockets()
    {
        lock (_ioSync)
        {
            if (_mediaFd >= 0)
            {
                NativeLinuxInterop.Close(_mediaFd);
                _mediaFd = -1;
            }

            if (_sigFd >= 0)
            {
                NativeLinuxInterop.Close(_sigFd);
                _sigFd = -1;
            }
        }
    }

    public void Dispose()
    {
        Boolean wasConnected = _connected;
        _connected = false;
        if (_sigFd >= 0)
        {
            try
            {
                Byte[] cls = [(Byte)(((_txLabel & 0x0F) << 4) | AvdtpMsgCommand), AvdtpClose, (Byte)(_acpSeid << 2)];
                fixed (Byte* p = cls)
                {
                    _ = NativeLinuxInterop.Send(_sigFd, p, (UIntPtr)cls.Length, 0);
                }
            }
            catch { }
        }

        CloseSockets();
        if (wasConnected)
        {
            try { _onDisconnected?.Invoke(); } catch { }
        }
    }
}
