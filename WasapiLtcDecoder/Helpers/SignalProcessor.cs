namespace WasapiLtcDecoder.Helpers;

/// <summary>
/// Audio signal processor for LTC decoding.
/// Provides DC removal, normalization, AGC, and filtering.
/// </summary>
public sealed class SignalProcessor
{
    // DC removal (high-pass filter state)
    private float _dcRemovalState;
    private const float DcRemovalAlpha = 0.995f; // ~10Hz cutoff at 48kHz

    // AGC state
    private float _agcGain = 1.0f;
    private float _peakLevel;
    private const float AgcAttackCoeff = 0.01f;
    private const float AgcReleaseCoeff = 0.0001f;
    private const float AgcMinGain = 0.1f;
    private const float AgcMaxGain = 100.0f;

    // Level measurement
    private float _rmsSum;
    private int _rmsSampleCount;
    private const int RmsWindowSamples = 4800; // 100ms at 48kHz

    // Band-pass filter state (for LTC frequency range: ~1200-2400 Hz)
    private float _bpState1, _bpState2, _bpState3, _bpState4;

    /// <summary>
    /// Configuration for signal processing.
    /// </summary>
    public bool EnableDcRemoval { get; set; } = true;

    /// <summary>
    /// Enable automatic gain control.
    /// </summary>
    public bool EnableAgc { get; set; } = true;

    /// <summary>
    /// Target level for AGC (0.0 to 1.0).
    /// </summary>
    public float AgcTargetLevel { get; set; } = 0.5f;

    /// <summary>
    /// Enable band-pass filtering for LTC.
    /// </summary>
    public bool EnableBandpass { get; set; } = false;

    /// <summary>
    /// Current signal level in dB.
    /// </summary>
    public double SignalLevelDb { get; private set; } = double.NegativeInfinity;

    /// <summary>
    /// Current peak level (0.0 to 1.0).
    /// </summary>
    public float PeakLevel => _peakLevel;

    /// <summary>
    /// Current AGC gain.
    /// </summary>
    public float CurrentGain => _agcGain;

    /// <summary>
    /// Processes audio samples in place.
    /// </summary>
    /// <param name="samples">Samples to process (modified in place).</param>
    /// <param name="sampleRate">Sample rate in Hz.</param>
    public void Process(Span<float> samples, int sampleRate)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = samples[i];

            // DC removal (single-pole high-pass filter)
            if (EnableDcRemoval)
            {
                float newState = sample + DcRemovalAlpha * _dcRemovalState;
                sample = newState - _dcRemovalState;
                _dcRemovalState = newState;
            }

            // Band-pass filter (optional, for noisy signals)
            if (EnableBandpass)
            {
                sample = ApplyBandpass(sample, sampleRate);
            }

            // Track peak level
            float absSample = Math.Abs(sample);
            if (absSample > _peakLevel)
            {
                _peakLevel = absSample;
            }
            else
            {
                _peakLevel *= 0.9999f; // Slow decay
            }

            // RMS level calculation
            _rmsSum += sample * sample;
            _rmsSampleCount++;
            if (_rmsSampleCount >= RmsWindowSamples)
            {
                float rms = MathF.Sqrt(_rmsSum / _rmsSampleCount);
                SignalLevelDb = rms > 0 ? 20.0 * Math.Log10(rms) : double.NegativeInfinity;
                _rmsSum = 0;
                _rmsSampleCount = 0;
            }

            // AGC
            if (EnableAgc)
            {
                sample = ApplyAgc(sample);
            }

            samples[i] = sample;
        }
    }

    /// <summary>
    /// Extracts a single channel from interleaved audio.
    /// </summary>
    /// <param name="interleavedSamples">Interleaved multi-channel audio.</param>
    /// <param name="channelCount">Number of channels.</param>
    /// <param name="channelIndex">Index of channel to extract (0-based).</param>
    /// <returns>Single-channel audio samples.</returns>
    public static float[] ExtractChannel(float[] interleavedSamples, int channelCount, int channelIndex)
    {
        if (channelIndex >= channelCount)
        {
            throw new ArgumentException($"Channel index {channelIndex} is out of range for {channelCount} channels.");
        }

        int outputLength = interleavedSamples.Length / channelCount;
        var output = new float[outputLength];

        for (int i = 0; i < outputLength; i++)
        {
            output[i] = interleavedSamples[i * channelCount + channelIndex];
        }

        return output;
    }

    /// <summary>
    /// Extracts a single channel from interleaved audio into an existing buffer.
    /// </summary>
    public static int ExtractChannel(ReadOnlySpan<float> interleavedSamples, int channelCount, int channelIndex, Span<float> output)
    {
        if (channelIndex >= channelCount)
        {
            throw new ArgumentException($"Channel index {channelIndex} is out of range for {channelCount} channels.");
        }

        int outputLength = interleavedSamples.Length / channelCount;
        if (output.Length < outputLength)
        {
            throw new ArgumentException("Output buffer too small.");
        }

        for (int i = 0; i < outputLength; i++)
        {
            output[i] = interleavedSamples[i * channelCount + channelIndex];
        }

        return outputLength;
    }

    private float ApplyAgc(float sample)
    {
        // Apply current gain
        float output = sample * _agcGain;

        // Update gain based on output level
        float absOutput = Math.Abs(output);
        if (absOutput > AgcTargetLevel)
        {
            // Attack: reduce gain quickly when too loud
            _agcGain -= AgcAttackCoeff * (absOutput - AgcTargetLevel);
        }
        else
        {
            // Release: increase gain slowly when too quiet
            _agcGain += AgcReleaseCoeff * (AgcTargetLevel - absOutput);
        }

        // Clamp gain
        _agcGain = Math.Clamp(_agcGain, AgcMinGain, AgcMaxGain);

        // Soft clip output to prevent harsh clipping
        return SoftClip(output);
    }

    private static float SoftClip(float x)
    {
        // Soft clipper using tanh-like function
        if (x > 1.0f) return 1.0f;
        if (x < -1.0f) return -1.0f;
        if (Math.Abs(x) < 0.5f) return x;
        return Math.Sign(x) * (0.5f + (1.0f - 0.5f) * (1.0f - MathF.Exp(-2.0f * (Math.Abs(x) - 0.5f))));
    }

    /// <summary>
    /// Simple 2nd-order band-pass filter for LTC frequencies (~1200-2400 Hz).
    /// </summary>
    private float ApplyBandpass(float input, int sampleRate)
    {
        // Cascaded high-pass and low-pass for band-pass effect
        // High-pass at ~800 Hz
        float hpAlpha = 0.95f; // Approximate
        _bpState1 = hpAlpha * (_bpState1 + input - _bpState2);
        _bpState2 = input;
        float hp = _bpState1;

        // Low-pass at ~3000 Hz
        float lpAlpha = 0.3f; // Approximate
        _bpState3 = _bpState3 + lpAlpha * (hp - _bpState3);
        _bpState4 = _bpState4 + lpAlpha * (_bpState3 - _bpState4);

        return _bpState4;
    }

    /// <summary>
    /// Resets all processor state.
    /// </summary>
    public void Reset()
    {
        _dcRemovalState = 0;
        _agcGain = 1.0f;
        _peakLevel = 0;
        _rmsSum = 0;
        _rmsSampleCount = 0;
        _bpState1 = _bpState2 = _bpState3 = _bpState4 = 0;
        SignalLevelDb = double.NegativeInfinity;
    }
}
