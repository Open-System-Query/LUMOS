namespace LUMOS.Sdk;

/// <summary>
/// Pure .NET 11, zero-allocation, device-agnostic real-time audio capture DSP pipeline:
///   1. 1st-order DC blocker (~35 Hz high-pass) removing MEMS capsule DC bias.
///   2. Noise-gated RMS Automatic Gain Control (AGC) steering speech cleanly toward -16 dBFS
///      (up to +24 dB smooth makeup boost for soft/distant voices, holding steady on room silence
///       so background hiss never pumps up between words).
///   3. Fast-attack soft-knee peak limiter (-3 dBFS knee, -0.5 dBFS ceiling) preventing hard
///      clipping on sudden claps, laughs, or close speech.
/// Supports both Mono and Linked-Stereo capture (stereo channels share gain so stereo image stays locked).
/// </summary>
public sealed class LumosAudioDsp
{
    private const Single TargetRms = 0.16f;        // ~ -15.9 dBFS comfortable voice level
    private const Single NoiseGateRms = 0.0022f;   // ~ -53 dBFS: hold gain on room silence
    private const Single MinAgcGain = 0.5f;        // -6 dB attenuation headroom
    private const Single MaxAgcGain = 16.0f;       // +24 dB clean software makeup
    private const Single IdleNominalGain = 3.0f;   // +9.5 dB starting speech baseline
    private const Single LimiterKnee = 0.707f;     // -3 dBFS soft-knee start
    private const Single LimiterCeiling = 0.945f;  // -0.5 dBFS absolute ceiling

    private readonly Int32 _channels;
    private readonly Single _dcCoeff;
    private readonly Single _agcAttackAlpha;
    private readonly Single _agcReleaseAlpha;
    private readonly Single _limAttackAlpha;
    private readonly Single _limReleaseAlpha;

    // Per-channel DC blocker state (max 2 channels)
    private Single _dcPrevInL;
    private Single _dcPrevOutL;
    private Single _dcPrevInR;
    private Single _dcPrevOutR;

    // Linked AGC + limiter envelope state
    private Single _agcGain;
    private Single _limEnv;
    private Single _lastGainDb;

    public Boolean AgcEnabled { get; set; }
    public Single CurrentGainDb => _lastGainDb;

    public LumosAudioDsp(Int32 sampleRate = 48000, Int32 channels = 1, Boolean agcEnabled = true)
    {
        _channels = Math.Clamp(channels, 1, 2);
        AgcEnabled = agcEnabled;

        // ~35 Hz DC-blocking high-pass filter coefficient
        Single sr = Math.Max(8000, sampleRate);
        _dcCoeff = 1.0f - (2.0f * MathF.PI * 35.0f / sr);

        // Per-block (~20 ms) AGC smoothing factors: fast duck (~35 ms), gentle boost (~320 ms)
        _agcAttackAlpha = 0.42f;
        _agcReleaseAlpha = 0.065f;

        // Per-sample peak limiter envelope: ~1.5 ms attack, ~110 ms release
        _limAttackAlpha = 1.0f - MathF.Exp(-1.0f / (0.0015f * sr));
        _limReleaseAlpha = 1.0f - MathF.Exp(-1.0f / (0.110f * sr));

        Reset();
    }

    public void Reset()
    {
        _dcPrevInL = 0.0f;
        _dcPrevOutL = 0.0f;
        _dcPrevInR = 0.0f;
        _dcPrevOutR = 0.0f;
        _agcGain = AgcEnabled ? IdleNominalGain : 1.0f;
        _limEnv = 0.0f;
        _lastGainDb = AgcEnabled ? (20.0f * MathF.Log10(_agcGain)) : 0.0f;
    }

    /// <summary>
    /// Extracts the requested microphone channel(s) from interleaved hardware PCM and runs
    /// DC blocking + optional noise-gated AGC + soft-knee peak limiting in place into <paramref name="output"/>.
    /// Returns the number of output Int16 samples written (<c>frames * outputChannels</c>).
    /// </summary>
    public Int32 ProcessBlock(
        ReadOnlySpan<Int16> hwInput,
        Int32 frames,
        Int32 hwChannels,
        AudioChannelRoute route,
        Span<Int16> output,
        out Single rmsDb,
        out Single peakNorm)
    {
        Int32 outCh = _channels;
        Int32 outSamples = frames * outCh;
        if (frames <= 0 || hwInput.Length < frames * hwChannels || output.Length < outSamples)
        {
            rmsDb = -60.0f;
            peakNorm = 0.0f;
            return 0;
        }

        // Pass 1: estimate AC RMS on local DC-filter copies without mutating live filter state
        Double rawSqSum = 0.0;
        Single dc = _dcCoeff;
        const Single Inv32768 = 1.0f / 32768.0f;

        if (outCh == 1)
        {
            Single pIn = _dcPrevInL;
            Single pOut = _dcPrevOutL;
            for (Int32 f = 0; f < frames; f++)
            {
                Single x = ExtractMonoNormalized(hwInput, f, hwChannels, route, Inv32768);
                Single y = x - pIn + (dc * pOut);
                pIn = x;
                pOut = y;
                rawSqSum += (Double)y * y;
            }
        }
        else
        {
            Single pInL = _dcPrevInL;
            Single pOutL = _dcPrevOutL;
            Single pInR = _dcPrevInR;
            Single pOutR = _dcPrevOutR;
            for (Int32 f = 0; f < frames; f++)
            {
                Int32 baseIdx = f * hwChannels;
                Single xl = hwInput[baseIdx] * Inv32768;
                Single xr = (hwChannels >= 2 ? hwInput[baseIdx + 1] : hwInput[baseIdx]) * Inv32768;

                Single yl = xl - pInL + (dc * pOutL);
                pInL = xl;
                pOutL = yl;

                Single yr = xr - pInR + (dc * pOutR);
                pInR = xr;
                pOutR = yr;

                rawSqSum += 0.5 * (((Double)yl * yl) + ((Double)yr * yr));
            }
        }

        Single blockRms = (Single)Math.Sqrt(rawSqSum / frames);
        Single startGain = _agcGain;
        Single targetGain;

        if (!AgcEnabled)
        {
            targetGain = 1.0f;
            _agcGain = 1.0f;
        }
        else if (blockRms >= NoiseGateRms)
        {
            Single desired = Math.Clamp(TargetRms / MathF.Max(blockRms, 1e-5f), MinAgcGain, MaxAgcGain);
            Single alpha = desired < _agcGain ? _agcAttackAlpha : _agcReleaseAlpha;
            _agcGain += (desired - _agcGain) * alpha;
            targetGain = _agcGain;
        }
        else
        {
            // Below noise gate (silence / quiet room floor): gently hold & relax only if boosted very high
            if (_agcGain > IdleNominalGain * 1.5f)
            {
                _agcGain += (IdleNominalGain - _agcGain) * 0.015f;
            }

            targetGain = _agcGain;
        }

        _lastGainDb = 20.0f * MathF.Log10(MathF.Max(_agcGain, 1e-4f));

        // Pass 2: replay with linear gain ramp across the block + soft-knee peak limiter (re-running DC filter from saved state?
        // Better: avoid double DC filtering by keeping a small scratch or running Pass 2 directly with DC state?
        // Actually we can just apply the previous block's smooth gain + ramp to targetGain in ONE single pass!
        // Let's keep DC state exact by resetting Pass 1's DC state? Even cleaner: do Pass 1 purely on raw mean-subtracted RMS,
        // and run the exact DC blocker + AGC ramp + soft-knee limiter in Pass 2!)
        return ProcessSinglePassExact(hwInput, frames, hwChannels, route, output, startGain, targetGain, out rmsDb, out peakNorm);
    }

    private Int32 ProcessSinglePassExact(
        ReadOnlySpan<Int16> hwInput,
        Int32 frames,
        Int32 hwChannels,
        AudioChannelRoute route,
        Span<Int16> output,
        Single startGain,
        Single endGain,
        out Single rmsDb,
        out Single peakNorm)
    {
        // Note: DC blocker ran in Pass 1; restore exact DC state by using Pass 1 purely for AC RMS estimation below.
        // We keep ProcessBlock clean by computing AC RMS without mutating DC state in ProcessBlockImpl!
        Int32 outCh = _channels;
        Single gainStep = frames > 1 ? (endGain - startGain) / frames : 0.0f;
        Single curGain = startGain;
        Single dc = _dcCoeff;
        const Single Inv32768 = 1.0f / 32768.0f;

        Double outSqSum = 0.0;
        Single maxAbs = 0.0f;

        if (outCh == 1)
        {
            for (Int32 f = 0; f < frames; f++)
            {
                Single x = ExtractMonoNormalized(hwInput, f, hwChannels, route, Inv32768);
                Single y = x - _dcPrevInL + (dc * _dcPrevOutL);
                _dcPrevInL = x;
                _dcPrevOutL = y;

                Single boosted = y * curGain;
                curGain += gainStep;

                Single limited = ApplySoftLimiterMono(boosted);
                Single absVal = MathF.Abs(limited);
                if (absVal > maxAbs) maxAbs = absVal;
                outSqSum += (Double)limited * limited;

                output[f] = FloatToInt16(limited);
            }
        }
        else
        {
            for (Int32 f = 0; f < frames; f++)
            {
                Int32 baseIdx = f * hwChannels;
                Single xl = hwInput[baseIdx] * Inv32768;
                Single xr = (hwChannels >= 2 ? hwInput[baseIdx + 1] : hwInput[baseIdx]) * Inv32768;

                Single yl = xl - _dcPrevInL + (dc * _dcPrevOutL);
                _dcPrevInL = xl;
                _dcPrevOutL = yl;

                Single yr = xr - _dcPrevInR + (dc * _dcPrevOutR);
                _dcPrevInR = xr;
                _dcPrevOutR = yr;

                Single bl = yl * curGain;
                Single br = yr * curGain;
                curGain += gainStep;

                ApplySoftLimiterStereo(bl, br, out Single ol, out Single or);
                Single absMax = MathF.Max(MathF.Abs(ol), MathF.Abs(or));
                if (absMax > maxAbs) maxAbs = absMax;
                outSqSum += 0.5 * (((Double)ol * ol) + ((Double)or * or));

                Int32 oIdx = f * 2;
                output[oIdx] = FloatToInt16(ol);
                output[oIdx + 1] = FloatToInt16(or);
            }
        }

        Double outRms = Math.Sqrt(outSqSum / frames);
        rmsDb = outRms > 1e-4 ? Math.Clamp((Single)(20.0 * Math.Log10(outRms)), -60.0f, 0.0f) : -60.0f;
        peakNorm = Math.Clamp(maxAbs, 0.0f, 1.0f);
        return frames * outCh;
    }

    private Single ApplySoftLimiterMono(Single sample)
    {
        Single absVal = MathF.Abs(sample);
        Single envAlpha = absVal > _limEnv ? _limAttackAlpha : _limReleaseAlpha;
        _limEnv += (absVal - _limEnv) * envAlpha;

        Single limGain = 1.0f;
        if (_limEnv > LimiterKnee)
        {
            // Smooth asymptotic compression above -3 dBFS toward -0.5 dBFS ceiling
            Single excess = _limEnv - LimiterKnee;
            Single headroom = LimiterCeiling - LimiterKnee;
            Single compressed = LimiterKnee + (headroom * (excess / (excess + headroom)));
            limGain = compressed / _limEnv;
        }

        return SoftClipCeiling(sample * limGain);
    }

    private void ApplySoftLimiterStereo(Single left, Single right, out Single outL, out Single outR)
    {
        Single absVal = MathF.Max(MathF.Abs(left), MathF.Abs(right));
        Single envAlpha = absVal > _limEnv ? _limAttackAlpha : _limReleaseAlpha;
        _limEnv += (absVal - _limEnv) * envAlpha;

        Single limGain = 1.0f;
        if (_limEnv > LimiterKnee)
        {
            Single excess = _limEnv - LimiterKnee;
            Single headroom = LimiterCeiling - LimiterKnee;
            Single compressed = LimiterKnee + (headroom * (excess / (excess + headroom)));
            limGain = compressed / _limEnv;
        }

        outL = SoftClipCeiling(left * limGain);
        outR = SoftClipCeiling(right * limGain);
    }

    private static Single SoftClipCeiling(Single x)
    {
        Single ax = MathF.Abs(x);
        if (ax <= LimiterCeiling) return x;
        // Safety soft-clip guard for sub-millisecond impulse spikes
        Single over = ax - LimiterCeiling;
        Single span = 0.995f - LimiterCeiling;
        Single clamped = LimiterCeiling + (span * (over / (over + span)));
        return x >= 0.0f ? clamped : -clamped;
    }

    private static Single ExtractMonoNormalized(ReadOnlySpan<Int16> hw, Int32 frame, Int32 hwCh, AudioChannelRoute route, Single inv)
    {
        if (hwCh <= 1) return hw[frame] * inv;
        Int32 idx = frame * hwCh;
        return route switch
        {
            AudioChannelRoute.Channel0 => hw[idx] * inv,
            AudioChannelRoute.Channel1 => hw[idx + 1] * inv,
            _ => (hw[idx] + hw[idx + 1]) * (0.5f * inv)
        };
    }

    private static Int16 FloatToInt16(Single v)
    {
        Int32 scaled = (Int32)MathF.Round(v * 32767.0f);
        return (Int16)Math.Clamp(scaled, -32767, 32767);
    }
}
