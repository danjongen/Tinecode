namespace WasapiLtcDecoder.Models;

/// <summary>
/// Represents the health status of the timecode signal and decoder.
/// </summary>
public readonly struct TimecodeHealth
{
    /// <summary>
    /// True if a valid LTC signal is currently being received.
    /// </summary>
    public bool SignalPresent { get; init; }

    /// <summary>
    /// Overall confidence score (0-100) for the current signal quality.
    /// </summary>
    public int Confidence { get; init; }

    /// <summary>
    /// Total number of signal dropouts since the provider was started.
    /// </summary>
    public int DropoutCount { get; init; }

    /// <summary>
    /// Frame error rate as a ratio (0.0 to 1.0) over a sliding window.
    /// </summary>
    public double FrameErrorRate { get; init; }

    /// <summary>
    /// UTC timestamp of the last successfully decoded frame.
    /// </summary>
    public DateTime LastGoodFrameUtc { get; init; }

    /// <summary>
    /// Duration since the last good frame was received.
    /// </summary>
    public TimeSpan TimeSinceLastGoodFrame => DateTime.UtcNow - LastGoodFrameUtc;

    /// <summary>
    /// True if the decoder is currently in jam sync mode (freewheeling).
    /// </summary>
    public bool IsJamSyncing { get; init; }

    /// <summary>
    /// Signal level in dB (approximate, for diagnostics).
    /// </summary>
    public double SignalLevelDb { get; init; }

    /// <summary>
    /// Detected or configured frame rate.
    /// </summary>
    public double DetectedFps { get; init; }

    /// <summary>
    /// True if drop frame was detected or configured.
    /// </summary>
    public bool DetectedDropFrame { get; init; }

    /// <summary>
    /// Number of consecutive good frames received.
    /// </summary>
    public int ConsecutiveGoodFrames { get; init; }

    /// <summary>
    /// Number of consecutive bad/missing frames.
    /// </summary>
    public int ConsecutiveBadFrames { get; init; }

    /// <summary>
    /// Total frames decoded since start.
    /// </summary>
    public long TotalFramesDecoded { get; init; }

    /// <summary>
    /// Total frames with errors since start.
    /// </summary>
    public long TotalFrameErrors { get; init; }

    /// <summary>
    /// Current state of the provider.
    /// </summary>
    public ProviderState State { get; init; }

    /// <summary>
    /// Last error message, if any.
    /// </summary>
    public string? LastError { get; init; }

    /// <summary>
    /// Returns a summary of the health status.
    /// </summary>
    public override string ToString()
    {
        string signalStatus = SignalPresent ? "OK" : "LOST";
        string jamStatus = IsJamSyncing ? " [JAM SYNC]" : "";
        return $"Signal: {signalStatus}{jamStatus} | Confidence: {Confidence}% | " +
               $"Level: {SignalLevelDb:F1}dB | Dropouts: {DropoutCount} | " +
               $"Error Rate: {FrameErrorRate:P1}";
    }

    /// <summary>
    /// Creates a health status indicating no signal.
    /// </summary>
    public static TimecodeHealth NoSignal(int dropoutCount = 0, string? error = null) => new()
    {
        SignalPresent = false,
        Confidence = 0,
        DropoutCount = dropoutCount,
        FrameErrorRate = 1.0,
        LastGoodFrameUtc = DateTime.MinValue,
        IsJamSyncing = false,
        SignalLevelDb = double.NegativeInfinity,
        DetectedFps = 0,
        DetectedDropFrame = false,
        ConsecutiveGoodFrames = 0,
        ConsecutiveBadFrames = 0,
        TotalFramesDecoded = 0,
        TotalFrameErrors = 0,
        State = ProviderState.Running,
        LastError = error
    };
}
