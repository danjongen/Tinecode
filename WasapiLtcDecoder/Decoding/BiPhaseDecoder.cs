namespace WasapiLtcDecoder.Decoding;

/// <summary>
/// Bi-phase mark (FM1/differential Manchester) decoder for LTC.
/// Recovers clock and data from audio transitions.
/// </summary>
public sealed class BiPhaseDecoder
{
    // State for transition detection
    private float _lastSample;
    private bool _lastPolarity;
    private int _samplesSinceTransition;
    private int _samplesPerBit;
    private int _halfBitSamples;

    // Clock recovery state
    private int _bitPeriodAccumulator;
    private int _bitPeriodCount;
    private int _estimatedBitPeriod;
    private readonly int[] _periodHistory = new int[16];
    private int _periodHistoryIndex;

    // Bit decoding state
    private bool _inBitCell;
    private bool _midCellTransition;
    private int _cellStartSample;

    // Output buffer
    private readonly List<bool> _bitBuffer = new();
    private int _consecutiveValidBits;

    // Configuration
    private int _sampleRate;
    private int _minBitPeriod;
    private int _maxBitPeriod;

    // Signal quality metrics
    private int _goodTransitions;
    private int _badTransitions;
    private int _totalTransitions;

    /// <summary>
    /// Raised when bits are decoded.
    /// </summary>
    public event Action<bool[], int>? BitsDecoded;

    /// <summary>
    /// Current estimated bit period in samples.
    /// </summary>
    public int EstimatedBitPeriod => _estimatedBitPeriod;

    /// <summary>
    /// Current estimated baud rate.
    /// </summary>
    public double EstimatedBaudRate => _sampleRate > 0 && _estimatedBitPeriod > 0
        ? (double)_sampleRate / _estimatedBitPeriod
        : 0;

    /// <summary>
    /// Signal quality (0.0 to 1.0) based on transition timing.
    /// </summary>
    public double SignalQuality => _totalTransitions > 0
        ? (double)_goodTransitions / _totalTransitions
        : 0;

    /// <summary>
    /// Number of consecutive valid bits decoded.
    /// </summary>
    public int ConsecutiveValidBits => _consecutiveValidBits;

    /// <summary>
    /// Initializes the decoder for a given sample rate.
    /// </summary>
    /// <param name="sampleRate">Audio sample rate in Hz.</param>
    public void Initialize(int sampleRate)
    {
        _sampleRate = sampleRate;

        // LTC bit rates: 1920 (24fps) to 2400 (30fps) baud
        // With tolerance for 23.976fps and other non-standard rates
        _minBitPeriod = sampleRate / 2800; // ~17 samples at 48kHz
        _maxBitPeriod = sampleRate / 1600; // ~30 samples at 48kHz

        // Initial estimate for 25fps (2000 baud)
        _estimatedBitPeriod = sampleRate / 2000;
        _halfBitSamples = _estimatedBitPeriod / 2;

        Reset();
    }

    /// <summary>
    /// Resets decoder state while keeping configuration.
    /// </summary>
    public void Reset()
    {
        _lastSample = 0;
        _lastPolarity = false;
        _samplesSinceTransition = 0;
        _bitPeriodAccumulator = 0;
        _bitPeriodCount = 0;
        _inBitCell = false;
        _midCellTransition = false;
        _cellStartSample = 0;
        _bitBuffer.Clear();
        _consecutiveValidBits = 0;
        _goodTransitions = 0;
        _badTransitions = 0;
        _totalTransitions = 0;
        Array.Clear(_periodHistory);
        _periodHistoryIndex = 0;
    }

    /// <summary>
    /// Processes audio samples and decodes bits.
    /// </summary>
    /// <param name="samples">Audio samples to process.</param>
    /// <returns>Confidence score (0-100) for this batch.</returns>
    public int ProcessSamples(ReadOnlySpan<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = samples[i];
            _samplesSinceTransition++;

            // Zero-crossing detection with hysteresis
            bool currentPolarity = sample > 0.05f;
            bool wasNegative = _lastPolarity == false && _lastSample < -0.05f;
            bool isPositive = currentPolarity && sample > 0.05f;

            bool transition = (wasNegative && isPositive) ||
                             (_lastPolarity && _lastSample > 0.05f && !currentPolarity && sample < -0.05f);

            if (transition)
            {
                ProcessTransition();
            }

            _lastSample = sample;
            if (Math.Abs(sample) > 0.05f)
            {
                _lastPolarity = currentPolarity;
            }
        }

        // Flush any accumulated bits
        if (_bitBuffer.Count >= 80)
        {
            FlushBits();
        }

        return (int)(SignalQuality * 100);
    }

    private void ProcessTransition()
    {
        int period = _samplesSinceTransition;
        _samplesSinceTransition = 0;
        _totalTransitions++;

        // Classify transition period
        bool isHalfBit = period >= _halfBitSamples * 0.7 && period <= _halfBitSamples * 1.3;
        bool isFullBit = period >= _estimatedBitPeriod * 0.7 && period <= _estimatedBitPeriod * 1.3;

        if (!isHalfBit && !isFullBit)
        {
            // Invalid timing - could be noise or signal loss
            _badTransitions++;
            _consecutiveValidBits = 0;

            // If period is way off, try to resync
            if (period > _maxBitPeriod * 2 || period < _minBitPeriod / 2)
            {
                _inBitCell = false;
                return;
            }
        }
        else
        {
            _goodTransitions++;
        }

        // Update clock recovery
        UpdateClockRecovery(period, isHalfBit, isFullBit);

        // Decode bits using bi-phase mark rules
        DecodeBit(isHalfBit, isFullBit);
    }

    private void UpdateClockRecovery(int period, bool isHalfBit, bool isFullBit)
    {
        int measuredPeriod;
        if (isHalfBit)
        {
            measuredPeriod = period * 2;
        }
        else if (isFullBit)
        {
            measuredPeriod = period;
        }
        else
        {
            return;
        }

        // Add to history
        _periodHistory[_periodHistoryIndex] = measuredPeriod;
        _periodHistoryIndex = (_periodHistoryIndex + 1) % _periodHistory.Length;

        // Update estimate using weighted moving average
        _bitPeriodAccumulator += measuredPeriod;
        _bitPeriodCount++;

        if (_bitPeriodCount >= 8)
        {
            // Calculate median of recent periods for robustness
            var sorted = _periodHistory.Where(p => p > 0).OrderBy(p => p).ToArray();
            if (sorted.Length > 0)
            {
                int median = sorted[sorted.Length / 2];
                if (median >= _minBitPeriod && median <= _maxBitPeriod)
                {
                    // Smooth update
                    _estimatedBitPeriod = (_estimatedBitPeriod * 3 + median) / 4;
                    _halfBitSamples = _estimatedBitPeriod / 2;
                }
            }

            _bitPeriodAccumulator = 0;
            _bitPeriodCount = 0;
        }
    }

    private void DecodeBit(bool isHalfBit, bool isFullBit)
    {
        // Bi-phase mark encoding:
        // - Every bit cell starts with a transition
        // - A '1' bit has an additional mid-cell transition
        // - A '0' bit has no mid-cell transition

        if (!_inBitCell)
        {
            // This transition starts a new bit cell
            _inBitCell = true;
            _midCellTransition = false;
            _cellStartSample = 0;
            return;
        }

        if (isHalfBit)
        {
            if (!_midCellTransition)
            {
                // This is a mid-cell transition -> '1' bit
                _midCellTransition = true;
            }
            else
            {
                // Second half-bit transition -> end of cell, emit '1'
                EmitBit(true);
                _inBitCell = true;
                _midCellTransition = false;
            }
        }
        else if (isFullBit)
        {
            // Full bit period without mid-cell -> '0' bit
            EmitBit(false);
            _inBitCell = true;
            _midCellTransition = false;
        }
    }

    private void EmitBit(bool bit)
    {
        _bitBuffer.Add(bit);
        _consecutiveValidBits++;

        // Emit bits in chunks for frame parsing
        if (_bitBuffer.Count >= 160) // 2 frames worth
        {
            FlushBits();
        }
    }

    private void FlushBits()
    {
        if (_bitBuffer.Count == 0) return;

        var bits = _bitBuffer.ToArray();
        int quality = (int)(SignalQuality * 100);

        // Reset quality counters periodically
        if (_totalTransitions > 1000)
        {
            _goodTransitions = _goodTransitions * 100 / _totalTransitions;
            _badTransitions = _badTransitions * 100 / _totalTransitions;
            _totalTransitions = 100;
        }

        BitsDecoded?.Invoke(bits, quality);
        _bitBuffer.Clear();
    }

    /// <summary>
    /// Estimates the frame rate based on current baud rate.
    /// </summary>
    public double EstimateFrameRate()
    {
        double baud = EstimatedBaudRate;
        if (baud < 100) return 0;

        // Baud rate = 80 bits * frame rate
        double fps = baud / 80.0;

        // Round to nearest standard rate
        if (fps > 23 && fps < 25) return Math.Abs(fps - 23.976) < Math.Abs(fps - 24) ? 23.976 : 24;
        if (fps >= 24.5 && fps < 26) return 25;
        if (fps >= 29 && fps < 31)
        {
            if (Math.Abs(fps - 29.97) < 0.5) return 29.97;
            return 30;
        }

        return fps;
    }
}
