namespace WasapiLtcDecoder.Models;

/// <summary>
/// Configuration options for the timecode provider.
/// </summary>
public sealed class TimecodeConfig
{
    /// <summary>
    /// The ID of the audio input device to use.
    /// Use ListInputDevices() to get available device IDs.
    /// </summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>
    /// The channel index to decode LTC from (0-based).
    /// 0 = Left/First channel, 1 = Right/Second channel, etc.
    /// </summary>
    public int ChannelIndex { get; set; } = 0;

    /// <summary>
    /// Force a specific frame rate. Set to null for auto-detection.
    /// Valid values: 24.0, 25.0, 29.97, 30.0
    /// </summary>
    public double? ForcedFps { get; set; } = null;

    /// <summary>
    /// Force drop frame mode. Set to null for auto-detection (only applicable at 29.97fps).
    /// </summary>
    public bool? ForcedDropFrame { get; set; } = null;

    /// <summary>
    /// How to handle signal loss.
    /// </summary>
    public JamSyncMode JamMode { get; set; } = JamSyncMode.ContinueWithClock;

    /// <summary>
    /// How long to hold/continue timecode during signal loss (milliseconds).
    /// After this duration, the provider will report no signal.
    /// </summary>
    public int JamHoldMilliseconds { get; set; } = 5000;

    /// <summary>
    /// How to re-synchronize when signal returns after a dropout.
    /// </summary>
    public ResyncMode Resync { get; set; } = ResyncMode.Snap;

    /// <summary>
    /// Number of frames over which to slew when ResyncMode is Slew.
    /// </summary>
    public int SlewFrames { get; set; } = 10;

    /// <summary>
    /// WASAPI capture mode.
    /// </summary>
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Shared;

    /// <summary>
    /// Buffer size in milliseconds for audio capture.
    /// Lower values = lower latency but more CPU usage.
    /// </summary>
    public int BufferMilliseconds { get; set; } = 50;

    /// <summary>
    /// Minimum confidence threshold (0-100) for accepting a decoded frame.
    /// Frames below this threshold will be treated as errors.
    /// </summary>
    public int MinConfidenceThreshold { get; set; } = 50;

    /// <summary>
    /// Enable DC offset removal in signal processing.
    /// </summary>
    public bool EnableDcRemoval { get; set; } = true;

    /// <summary>
    /// Enable automatic gain control for the LTC signal.
    /// </summary>
    public bool EnableAgc { get; set; } = true;

    /// <summary>
    /// AGC target level (0.0 to 1.0).
    /// </summary>
    public double AgcTargetLevel { get; set; } = 0.5;

    /// <summary>
    /// Number of consecutive good frames required before trusting signal.
    /// </summary>
    public int GoodFramesRequired { get; set; } = 3;

    /// <summary>
    /// Number of consecutive bad frames before declaring signal lost.
    /// </summary>
    public int BadFramesBeforeLost { get; set; } = 5;

    /// <summary>
    /// Size of the sliding window for error rate calculation (in frames).
    /// </summary>
    public int ErrorRateWindowSize { get; set; } = 100;

    /// <summary>
    /// Enable logging of decoded frames (for debugging).
    /// </summary>
    public bool EnableFrameLogging { get; set; } = false;

    /// <summary>
    /// Maximum rate at which to emit timecode events (frames per second).
    /// Set to 0 for no throttling (emit every frame).
    /// </summary>
    public int MaxEventRateFps { get; set; } = 0;

    /// <summary>
    /// Creates a default configuration.
    /// </summary>
    public static TimecodeConfig Default => new();

    /// <summary>
    /// Creates a configuration optimized for low latency.
    /// </summary>
    public static TimecodeConfig LowLatency => new()
    {
        BufferMilliseconds = 20,
        JamHoldMilliseconds = 2000,
        GoodFramesRequired = 2,
        BadFramesBeforeLost = 3
    };

    /// <summary>
    /// Creates a configuration optimized for stability.
    /// </summary>
    public static TimecodeConfig HighStability => new()
    {
        BufferMilliseconds = 100,
        JamHoldMilliseconds = 10000,
        GoodFramesRequired = 5,
        BadFramesBeforeLost = 10,
        MinConfidenceThreshold = 70
    };

    /// <summary>
    /// Validates the configuration and returns any error messages.
    /// </summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(DeviceId))
        {
            errors.Add("DeviceId is required.");
        }

        if (ChannelIndex < 0)
        {
            errors.Add("ChannelIndex must be non-negative.");
        }

        if (ForcedFps.HasValue && ForcedFps.Value != 24.0 && ForcedFps.Value != 25.0 &&
            Math.Abs(ForcedFps.Value - 29.97) > 0.01 && ForcedFps.Value != 30.0)
        {
            errors.Add("ForcedFps must be 24, 25, 29.97, or 30.");
        }

        if (JamHoldMilliseconds < 0)
        {
            errors.Add("JamHoldMilliseconds must be non-negative.");
        }

        if (SlewFrames < 1)
        {
            errors.Add("SlewFrames must be at least 1.");
        }

        if (BufferMilliseconds < 10 || BufferMilliseconds > 1000)
        {
            errors.Add("BufferMilliseconds must be between 10 and 1000.");
        }

        if (MinConfidenceThreshold < 0 || MinConfidenceThreshold > 100)
        {
            errors.Add("MinConfidenceThreshold must be between 0 and 100.");
        }

        if (AgcTargetLevel < 0.1 || AgcTargetLevel > 1.0)
        {
            errors.Add("AgcTargetLevel must be between 0.1 and 1.0.");
        }

        return errors;
    }
}
