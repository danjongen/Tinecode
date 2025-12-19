namespace WasapiLtcDecoder.Models;

/// <summary>
/// Defines how the timecode provider behaves when LTC signal is lost.
/// </summary>
public enum JamSyncMode
{
    /// <summary>
    /// No jam sync - timecode stops when signal is lost.
    /// </summary>
    Off,

    /// <summary>
    /// Hold the last valid timecode value while signal is lost.
    /// </summary>
    HoldLast,

    /// <summary>
    /// Continue generating timecode based on local clock when signal is lost.
    /// </summary>
    ContinueWithClock
}

/// <summary>
/// Defines how to re-synchronize when LTC signal returns after a dropout.
/// </summary>
public enum ResyncMode
{
    /// <summary>
    /// Immediately snap to the incoming timecode value.
    /// </summary>
    Snap,

    /// <summary>
    /// Gradually slew to the incoming timecode over a configured number of frames.
    /// </summary>
    Slew
}

/// <summary>
/// Standard SMPTE timecode frame rates.
/// </summary>
public enum FrameRate
{
    /// <summary>
    /// 24 fps - Film standard
    /// </summary>
    Fps24 = 24,

    /// <summary>
    /// 25 fps - PAL/SECAM broadcast standard
    /// </summary>
    Fps25 = 25,

    /// <summary>
    /// 29.97 fps Non-Drop Frame - NTSC color
    /// </summary>
    Fps2997NDF = 2997,

    /// <summary>
    /// 29.97 fps Drop Frame - NTSC color with frame dropping for time accuracy
    /// </summary>
    Fps2997DF = 29970,

    /// <summary>
    /// 30 fps - NTSC black and white / digital
    /// </summary>
    Fps30 = 30
}

/// <summary>
/// Represents the state of the timecode provider.
/// </summary>
public enum ProviderState
{
    /// <summary>
    /// Provider is stopped and not capturing audio.
    /// </summary>
    Stopped,

    /// <summary>
    /// Provider is starting up.
    /// </summary>
    Starting,

    /// <summary>
    /// Provider is running and actively decoding timecode.
    /// </summary>
    Running,

    /// <summary>
    /// Provider is stopping.
    /// </summary>
    Stopping,

    /// <summary>
    /// Provider encountered an error.
    /// </summary>
    Error
}

/// <summary>
/// Audio capture mode for WASAPI.
/// </summary>
public enum CaptureMode
{
    /// <summary>
    /// Shared mode - allows multiple applications to use the device.
    /// </summary>
    Shared,

    /// <summary>
    /// Exclusive mode - lowest latency but locks the device.
    /// </summary>
    Exclusive
}
