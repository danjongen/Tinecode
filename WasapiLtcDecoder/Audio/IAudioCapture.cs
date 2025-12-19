using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Audio;

/// <summary>
/// Event arguments for audio data received events.
/// </summary>
public sealed class AudioDataEventArgs : EventArgs
{
    /// <summary>
    /// The audio samples (normalized to -1.0 to 1.0 range).
    /// </summary>
    public float[] Samples { get; }

    /// <summary>
    /// Number of channels in the audio data.
    /// </summary>
    public int Channels { get; }

    /// <summary>
    /// Sample rate in Hz.
    /// </summary>
    public int SampleRate { get; }

    /// <summary>
    /// High-resolution timestamp when this buffer was captured.
    /// </summary>
    public long TimestampTicks { get; }

    public AudioDataEventArgs(float[] samples, int channels, int sampleRate, long timestampTicks)
    {
        Samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
        TimestampTicks = timestampTicks;
    }
}

/// <summary>
/// Event arguments for capture stopped events.
/// </summary>
public sealed class CaptureStoppedEventArgs : EventArgs
{
    /// <summary>
    /// Exception that caused the stop, if any.
    /// </summary>
    public Exception? Exception { get; }

    public CaptureStoppedEventArgs(Exception? exception = null)
    {
        Exception = exception;
    }
}

/// <summary>
/// Cross-platform interface for audio capture.
/// </summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>
    /// Raised when audio data is received.
    /// </summary>
    event EventHandler<AudioDataEventArgs>? DataAvailable;

    /// <summary>
    /// Raised when capture stops.
    /// </summary>
    event EventHandler<CaptureStoppedEventArgs>? RecordingStopped;

    /// <summary>
    /// Current sample rate.
    /// </summary>
    int SampleRate { get; }

    /// <summary>
    /// Number of channels.
    /// </summary>
    int Channels { get; }

    /// <summary>
    /// Bits per sample.
    /// </summary>
    int BitsPerSample { get; }

    /// <summary>
    /// True if currently capturing.
    /// </summary>
    bool IsCapturing { get; }

    /// <summary>
    /// Initializes capture for the specified device.
    /// </summary>
    /// <param name="deviceId">Device ID to capture from.</param>
    /// <param name="bufferMs">Buffer size in milliseconds.</param>
    void Initialize(string deviceId, int bufferMs = 50);

    /// <summary>
    /// Starts audio capture.
    /// </summary>
    void Start();

    /// <summary>
    /// Stops audio capture.
    /// </summary>
    void Stop();

    /// <summary>
    /// Lists all available audio input devices.
    /// </summary>
    static abstract IReadOnlyList<AudioDeviceInfo> ListInputDevices();

    /// <summary>
    /// Gets the default audio input device.
    /// </summary>
    static abstract AudioDeviceInfo? GetDefaultInputDevice();
}
