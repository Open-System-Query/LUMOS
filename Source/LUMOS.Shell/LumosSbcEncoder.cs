using System.Buffers.Binary;

namespace LUMOS.Shell;

public enum SbcSamplingFrequency : Byte
{
    Freq16000 = 0,
    Freq32000 = 1,
    Freq44100 = 2,
    Freq48000 = 3
}

public enum SbcChannelMode : Byte
{
    Mono = 0,
    DualChannel = 1,
    Stereo = 2,
    JointStereo = 3
}

/// <summary>
/// Pure C# A2DP SBC (Subband Codec, 8 subbands, 16 blocks, Loudness allocation)
/// encoder &amp; RTP media packetizer implementing A2DP Specification Section 12 &amp; Appendix B.
/// Zero external libbsbc / BlueZ / GStreamer dependencies.
/// </summary>
internal sealed class LumosSbcEncoder
{
    public const Int32 Subbands = 8;
    public const Int32 Blocks = 16;
    public const Int32 SamplesPerChannelPerFrame = Subbands * Blocks; // 128 frames
    public const Int32 MaxBitpool = 53;
    public const Int32 MinBitpool = 2;

    // A2DP Specification Appendix B Table B.3: 8-subband (80-tap) prototype filter coefficients
    // normalized in double precision for direct float/double polyphase analysis.
    private static readonly Double[] Proto8 =
    [
         0.00000000E+00,  1.56575398E-04,  3.43256425E-04,  5.54620202E-04,
         8.23919506E-04,  1.13992507E-03,  1.47640169E-03,  1.78371725E-03,
         2.01182542E-03,  2.10371989E-03,  1.99454554E-03,  1.61656283E-03,
         9.02154502E-04, -1.78805361E-04, -1.64973098E-03, -3.49717454E-03,
        -5.65949473E-03, -8.02941163E-03, -1.04584443E-02, -1.27472335E-02,
        -1.46525263E-02, -1.59045603E-02, -1.62208471E-02, -1.53184106E-02,
        -1.29371806E-02, -8.85757540E-03, -2.92408442E-03,  4.91578024E-03,
         1.46404076E-02,  2.61098752E-02,  3.90751381E-02,  5.31873032E-02,
         6.79989431E-02,  8.29847578E-02,  9.75753918E-02,  1.11196689E-01,
         1.23264548E-01,  1.33264415E-01,  1.40753505E-01,  1.45389847E-01,
         1.46955068E-01,  1.45389847E-01,  1.40753505E-01,  1.33264415E-01,
         1.23264548E-01,  1.11196689E-01,  9.75753918E-02,  8.29847578E-02,
         6.79989431E-02,  5.31873032E-02,  3.90751381E-02,  2.61098752E-02,
         1.46404076E-02,  4.91578024E-03, -2.92408442E-03, -8.85757540E-03,
        -1.29371806E-02, -1.53184106E-02, -1.62208471E-02, -1.59045603E-02,
        -1.46525263E-02, -1.27472335E-02, -1.04584443E-02, -8.02941163E-03,
        -5.65949473E-03, -3.49717454E-03, -1.64973098E-03, -1.78805361E-04,
         9.02154502E-04,  1.61656283E-03,  1.99454554E-03,  2.10371989E-03,
         2.01182542E-03,  1.78371725E-03,  1.47640169E-03,  1.13992507E-03,
         8.23919506E-04,  5.54620202E-04,  3.43256425E-04,  1.56575398E-04
    ];

    // A2DP Specification Table B.2: Loudness offset matrix (M = 8 subbands) [freq][sb]
    private static readonly Int32[,] LoudnessOffset8 =
    {
        { -2,  0,  0,  0,  0,  0,  0,  1 }, // 16 kHz
        { -3,  0,  0,  0,  0,  0,  1,  2 }, // 32 kHz
        { -4,  0,  0,  0,  0,  0,  1,  2 }, // 44.1 kHz
        { -4,  0,  0,  0,  0,  0,  1,  2 }  // 48 kHz
    };

    // CRC-8 table with generator polynomial 0x1D (x^8 + x^4 + x^3 + x^2 + 1)
    private static readonly Byte[] Crc8Table = BuildCrc8Table();

    // Cosine analysis matrix [k, i] for k=0..7, i=0..15
    private static readonly Double[,] AnalysisMatrix = BuildAnalysisMatrix();

    private readonly Double[,] _x = new Double[2, 80];
    private readonly Double[,,] _sbSamples = new Double[2, Blocks, Subbands];
    private readonly Double[,] _msSubband = new Double[2, Blocks];
    private readonly Int32[,] _scaleFactor = new Int32[2, Subbands];
    private readonly Int32[,] _bits = new Int32[2, Subbands];
    private readonly Int32[,] _bitneed = new Int32[2, Subbands];
    private readonly Byte[] _join = new Byte[Subbands];

    public SbcSamplingFrequency Frequency { get; }
    public SbcChannelMode ChannelMode { get; }
    public Byte Bitpool { get; }
    public Int32 Channels => ChannelMode == SbcChannelMode.Mono ? 1 : 2;
    public Int32 FrameBytes => CalculateFrameBytes(ChannelMode, Bitpool);

    public LumosSbcEncoder(
        SbcSamplingFrequency frequency = SbcSamplingFrequency.Freq48000,
        SbcChannelMode channelMode = SbcChannelMode.JointStereo,
        Byte bitpool = 35)
    {
        Frequency = frequency;
        ChannelMode = channelMode;
        Bitpool = (Byte)Math.Clamp(bitpool, (Byte)MinBitpool, (Byte)MaxBitpool);
    }

    public static Int32 CalculateFrameBytes(SbcChannelMode channelMode, Byte bitpool)
    {
        Int32 ch = channelMode == SbcChannelMode.Mono ? 1 : 2;
        Int32 joinBits = channelMode == SbcChannelMode.JointStereo ? Subbands : 0;
        Int32 payloadBits = (Blocks * (channelMode is SbcChannelMode.Mono or SbcChannelMode.DualChannel ? ch * bitpool : bitpool));
        Int32 bitCount = 4 * Subbands * ch + joinBits + payloadBits;
        return 4 + ((bitCount + 7) / 8);
    }

    /// <summary>
    /// Encodes 128 stereo interleaved S16_LE PCM frames (256 Int16 samples) into 1 SBC frame.
    /// Returns number of bytes written to dst.
    /// </summary>
    public Int32 EncodeFrame(ReadOnlySpan<Int16> stereo128Frames, Span<Byte> dst)
    {
        Int32 chCount = Channels;
        Int32 frameSize = FrameBytes;
        if (dst.Length < frameSize || stereo128Frames.Length < SamplesPerChannelPerFrame * 2)
        {
            return 0;
        }

        // 1. Subband analysis filtering (16 blocks x 8 samples per channel)
        Double[] z = new Double[80];
        Double[] y = new Double[16];
        for (Int32 ch = 0; ch < chCount; ch++)
        {
            for (Int32 blk = 0; blk < Blocks; blk++)
            {
                // Shift X[79..8] <- X[71..0]
                for (Int32 i = 79; i >= 8; i--)
                {
                    _x[ch, i] = _x[ch, i - 8];
                }

                // Load 8 samples: oldest at X[7], newest at X[0]
                Int32 baseSample = blk * Subbands;
                for (Int32 i = 0; i < 8; i++)
                {
                    Int32 sampleIdx = (baseSample + i) * 2 + ch;
                    _x[ch, 7 - i] = stereo128Frames[sampleIdx];
                }

                for (Int32 i = 0; i < 80; i++)
                {
                    z[i] = Proto8[i] * _x[ch, i];
                }

                for (Int32 i = 0; i < 16; i++)
                {
                    y[i] = z[i] + z[i + 16] + z[i + 32] + z[i + 48] + z[i + 64];
                }

                for (Int32 k = 0; k < Subbands; k++)
                {
                    Double sum = 0.0;
                    for (Int32 i = 0; i < 16; i++)
                    {
                        sum += AnalysisMatrix[k, i] * y[i];
                    }

                    _sbSamples[ch, blk, k] = sum;
                }
            }
        }

        // 2. Joint Stereo M/S selection (subbands 0..6 only; subband 7 join bit is always 0)
        Array.Clear(_join, 0, Subbands);
        for (Int32 ch = 0; ch < chCount; ch++)
        {
            for (Int32 sb = 0; sb < Subbands; sb++)
            {
                _scaleFactor[ch, sb] = ComputeScaleFactor(ch, sb, useMs: false);
            }
        }

        if (ChannelMode == SbcChannelMode.JointStereo)
        {
            for (Int32 sb = 0; sb < Subbands - 1; sb++)
            {
                Double maxM = 0.0;
                Double maxS = 0.0;
                for (Int32 blk = 0; blk < Blocks; blk++)
                {
                    Double l = _sbSamples[0, blk, sb];
                    Double r = _sbSamples[1, blk, sb];
                    Double m = (l + r) * 0.5;
                    Double s = (l - r) * 0.5;
                    _msSubband[0, blk] = m;
                    _msSubband[1, blk] = s;
                    Double am = Math.Abs(m);
                    Double @as = Math.Abs(s);
                    if (am > maxM) maxM = am;
                    if (@as > maxS) maxS = @as;
                }

                Int32 sfM = ComputeScaleFactorFromPeak(maxM);
                Int32 sfS = ComputeScaleFactorFromPeak(maxS);
                if (sfM + sfS < _scaleFactor[0, sb] + _scaleFactor[1, sb])
                {
                    _join[sb] = 1;
                    _scaleFactor[0, sb] = sfM;
                    _scaleFactor[1, sb] = sfS;
                    for (Int32 blk = 0; blk < Blocks; blk++)
                    {
                        _sbSamples[0, blk, sb] = _msSubband[0, blk];
                        _sbSamples[1, blk, sb] = _msSubband[1, blk];
                    }
                }
            }
        }

        // 3. Bit allocation (Loudness, A2DP Section 12.6.3)
        ComputeBitAllocation();

        // 4. Write SBC header + scale factors + quantized samples + padding
        dst.Slice(0, frameSize).Clear();
        dst[0] = 0x9C;
        dst[1] = (Byte)(((Byte)Frequency << 6) | (3 << 4) | ((Byte)ChannelMode << 2) | (0 << 1) | 1); // 16 blocks, Loudness, 8 subbands
        dst[2] = Bitpool;

        Int32 bitPos = 32; // Skip 4-byte header (CRC byte at dst[3] filled after join+scale_factors)
        if (ChannelMode == SbcChannelMode.JointStereo)
        {
            for (Int32 sb = 0; sb < Subbands - 1; sb++)
            {
                WriteBits(dst, ref bitPos, _join[sb], 1);
            }

            WriteBits(dst, ref bitPos, 0U, 1); // RFA bit
        }

        for (Int32 ch = 0; ch < chCount; ch++)
        {
            for (Int32 sb = 0; sb < Subbands; sb++)
            {
                WriteBits(dst, ref bitPos, (UInt32)_scaleFactor[ch, sb], 4);
            }
        }

        // Compute CRC-8 over header[1..2] + join bits + scale factors
        Int32 crcBytesEnd = 4 + ((chCount * Subbands) / 2) + (ChannelMode == SbcChannelMode.JointStereo ? 1 : 0);
        dst[3] = ComputeSbcCrc8(dst.Slice(1, 2), dst.Slice(4, crcBytesEnd - 4));

        // Quantize and pack audio samples
        for (Int32 blk = 0; blk < Blocks; blk++)
        {
            for (Int32 ch = 0; ch < chCount; ch++)
            {
                for (Int32 sb = 0; sb < Subbands; sb++)
                {
                    Int32 b = _bits[ch, sb];
                    if (b <= 0)
                    {
                        continue;
                    }

                    Int32 levels = (1 << b) - 1;
                    Double scale = Math.Pow(2.0, _scaleFactor[ch, sb] + 1);
                    Double norm = (_sbSamples[ch, blk, sb] / scale + 1.0) * 0.5;
                    Int64 q = (Int64)Math.Floor(norm * levels);
                    if (q < 0) q = 0;
                    if (q >= levels) q = levels - 1;
                    WriteBits(dst, ref bitPos, (UInt32)q, b);
                }
            }
        }

        return frameSize;
    }

    public static Int32 BuildRtpSbcPacket(
        ReadOnlySpan<Byte> sbcFrames,
        Int32 frameCount,
        ref UInt16 sequenceNumber,
        ref UInt32 timestamp,
        UInt32 ssrc,
        Span<Byte> dst)
    {
        Int32 totalLen = 13 + sbcFrames.Length;
        if (dst.Length < totalLen || frameCount <= 0 || frameCount > 15)
        {
            return 0;
        }

        dst[0] = 0x80; // V=2, P=0, X=0, CC=0
        dst[1] = 0x60; // M=0, PT=96 (dynamic A2DP SBC)
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(2, 2), sequenceNumber++);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(4, 4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(8, 4), ssrc);
        dst[12] = (Byte)(frameCount & 0x0F); // F=0, S=0, L=0, Number of frames
        sbcFrames.CopyTo(dst.Slice(13));
        timestamp += (UInt32)(frameCount * SamplesPerChannelPerFrame);
        return totalLen;
    }

    /// <summary>Verify A2DP CRC-8 across a full encoded SBC frame buffer.</summary>
    public static Boolean VerifyFrameCrc(ReadOnlySpan<Byte> frame)
    {
        if (frame.Length < 12 || frame[0] != 0x9C)
        {
            return false;
        }

        Byte mode = (Byte)((frame[1] >> 2) & 0x03);
        Int32 ch = mode == (Byte)SbcChannelMode.Mono ? 1 : 2;
        Int32 sb = (frame[1] & 1) != 0 ? 8 : 4;
        Int32 joinBytes = mode == (Byte)SbcChannelMode.JointStereo ? (sb / 8) : 0;
        Int32 sfBytes = (ch * sb) / 2;
        Int32 tailLen = joinBytes + sfBytes;
        if (frame.Length < 4 + tailLen)
        {
            return false;
        }

        Byte expected = ComputeSbcCrc8(frame.Slice(1, 2), frame.Slice(4, tailLen));
        return expected == frame[3];
    }

    private Int32 ComputeScaleFactor(Int32 ch, Int32 sb, Boolean useMs)
    {
        Double maxAbs = 0.0;
        for (Int32 blk = 0; blk < Blocks; blk++)
        {
            Double v = Math.Abs(useMs ? _msSubband[ch, blk] : _sbSamples[ch, blk, sb]);
            if (v > maxAbs)
            {
                maxAbs = v;
            }
        }

        return ComputeScaleFactorFromPeak(maxAbs);
    }

    private static Int32 ComputeScaleFactorFromPeak(Double maxAbs)
    {
        for (Int32 sf = 0; sf < 15; sf++)
        {
            Double limit = 1 << (sf + 1);
            if (maxAbs < limit)
            {
                return sf;
            }
        }

        return 15;
    }

    private void ComputeBitAllocation()
    {
        Int32 freqIdx = (Int32)Frequency;
        if (ChannelMode is SbcChannelMode.Stereo or SbcChannelMode.JointStereo)
        {
            Int32 maxBitneed = 0;
            for (Int32 ch = 0; ch < 2; ch++)
            {
                for (Int32 sb = 0; sb < Subbands; sb++)
                {
                    Int32 sf = _scaleFactor[ch, sb];
                    Int32 bn;
                    if (sf == 0)
                    {
                        bn = -5;
                    }
                    else
                    {
                        Int32 loudness = sf - LoudnessOffset8[freqIdx, sb];
                        bn = loudness > 0 ? loudness / 2 : loudness;
                    }

                    _bitneed[ch, sb] = bn;
                    if (bn > maxBitneed) maxBitneed = bn;
                }
            }

            DistributeStereoBits(maxBitneed);
        }
        else
        {
            for (Int32 ch = 0; ch < Channels; ch++)
            {
                Int32 maxBitneed = 0;
                for (Int32 sb = 0; sb < Subbands; sb++)
                {
                    Int32 sf = _scaleFactor[ch, sb];
                    Int32 bn = sf == 0 ? -5 : ((sf - LoudnessOffset8[freqIdx, sb]) is Int32 l && l > 0 ? l / 2 : sf - LoudnessOffset8[freqIdx, sb]);
                    _bitneed[ch, sb] = bn;
                    if (bn > maxBitneed) maxBitneed = bn;
                }

                DistributeChannelBits(ch, maxBitneed);
            }
        }
    }

    private void DistributeStereoBits(Int32 maxBitneed)
    {
        Int32 bitcount = 0;
        Int32 slicecount = 0;
        Int32 bitslice = maxBitneed + 1;

        do
        {
            bitslice--;
            bitcount += slicecount;
            slicecount = 0;
            for (Int32 ch = 0; ch < 2; ch++)
            {
                for (Int32 sb = 0; sb < Subbands; sb++)
                {
                    Int32 bn = _bitneed[ch, sb];
                    if (bn > bitslice + 1 && bn < bitslice + 16)
                    {
                        slicecount++;
                    }
                    else if (bn == bitslice + 1)
                    {
                        slicecount += 2;
                    }
                }
            }
        }
        while (bitcount + slicecount < Bitpool);

        if (bitcount + slicecount == Bitpool)
        {
            bitcount += slicecount;
            bitslice--;
        }

        for (Int32 ch = 0; ch < 2; ch++)
        {
            for (Int32 sb = 0; sb < Subbands; sb++)
            {
                Int32 bn = _bitneed[ch, sb];
                if (bn < bitslice + 2)
                {
                    _bits[ch, sb] = 0;
                }
                else
                {
                    Int32 b = bn - bitslice;
                    _bits[ch, sb] = b > 16 ? 16 : b;
                }
            }
        }

        for (Int32 ch = 0, sb = 0; sb < Subbands && bitcount < Bitpool;)
        {
            if (_bits[ch, sb] >= 2 && _bits[ch, sb] < 16)
            {
                _bits[ch, sb]++;
                bitcount++;
            }
            else if (_bitneed[ch, sb] == bitslice + 1 && Bitpool > bitcount + 1)
            {
                _bits[ch, sb] = 2;
                bitcount += 2;
            }

            if (ch == 1)
            {
                ch = 0;
                sb++;
            }
            else
            {
                ch = 1;
            }
        }

        for (Int32 ch = 0, sb = 0; sb < Subbands && bitcount < Bitpool;)
        {
            if (_bits[ch, sb] < 16)
            {
                _bits[ch, sb]++;
                bitcount++;
            }

            if (ch == 1)
            {
                ch = 0;
                sb++;
            }
            else
            {
                ch = 1;
            }
        }
    }

    private void DistributeChannelBits(Int32 ch, Int32 maxBitneed)
    {
        Int32 bitcount = 0;
        Int32 slicecount = 0;
        Int32 bitslice = maxBitneed + 1;

        do
        {
            bitslice--;
            bitcount += slicecount;
            slicecount = 0;
            for (Int32 sb = 0; sb < Subbands; sb++)
            {
                Int32 bn = _bitneed[ch, sb];
                if (bn > bitslice + 1 && bn < bitslice + 16) slicecount++;
                else if (bn == bitslice + 1) slicecount += 2;
            }
        }
        while (bitcount + slicecount < Bitpool);

        if (bitcount + slicecount == Bitpool)
        {
            bitcount += slicecount;
            bitslice--;
        }

        for (Int32 sb = 0; sb < Subbands; sb++)
        {
            Int32 bn = _bitneed[ch, sb];
            _bits[ch, sb] = bn < bitslice + 2 ? 0 : Math.Min(16, bn - bitslice);
        }

        for (Int32 sb = 0; sb < Subbands && bitcount < Bitpool; sb++)
        {
            if (_bits[ch, sb] >= 2 && _bits[ch, sb] < 16)
            {
                _bits[ch, sb]++;
                bitcount++;
            }
            else if (_bitneed[ch, sb] == bitslice + 1 && Bitpool > bitcount + 1)
            {
                _bits[ch, sb] = 2;
                bitcount += 2;
            }
        }

        for (Int32 sb = 0; sb < Subbands && bitcount < Bitpool; sb++)
        {
            if (_bits[ch, sb] < 16)
            {
                _bits[ch, sb]++;
                bitcount++;
            }
        }
    }

    private static void WriteBits(Span<Byte> dst, ref Int32 bitPos, UInt32 value, Int32 bitCount)
    {
        for (Int32 i = bitCount - 1; i >= 0; i--)
        {
            if (((value >> i) & 1U) != 0U)
            {
                dst[bitPos >> 3] |= (Byte)(1 << (7 - (bitPos & 7)));
            }

            bitPos++;
        }
    }

    private static Byte ComputeSbcCrc8(ReadOnlySpan<Byte> hdr12, ReadOnlySpan<Byte> tail)
    {
        Byte crc = 0x0F;
        for (Int32 i = 0; i < hdr12.Length; i++)
        {
            crc = Crc8Table[crc ^ hdr12[i]];
        }

        for (Int32 i = 0; i < tail.Length; i++)
        {
            crc = Crc8Table[crc ^ tail[i]];
        }

        return crc;
    }

    private static Byte[] BuildCrc8Table()
    {
        Byte[] table = new Byte[256];
        for (Int32 i = 0; i < 256; i++)
        {
            Byte crc = (Byte)i;
            for (Int32 b = 0; b < 8; b++)
            {
                crc = (crc & 0x80) != 0 ? (Byte)((crc << 1) ^ 0x1D) : (Byte)(crc << 1);
            }

            table[i] = crc;
        }

        return table;
    }

    private static Double[,] BuildAnalysisMatrix()
    {
        Double[,] m = new Double[Subbands, 16];
        for (Int32 k = 0; k < Subbands; k++)
        {
            for (Int32 i = 0; i < 16; i++)
            {
                m[k, i] = Math.Cos((i - 4.0) * (k + 0.5) * Math.PI / Subbands);
            }
        }

        return m;
    }
}
