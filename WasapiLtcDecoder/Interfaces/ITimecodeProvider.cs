using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Interfaces;

/// <summary>
/// Event arguments for timecode frame events.
/// </summary>
public sealed class TimecodeEventArgs : EventArgs
{
    /// <summary>
    /// The decoded timecode frame.
    /// </summary>
    public TimecodeFrame Frame { get; init; }

    /// <summary>
    /// Creates new timecode event arguments.
    /// </summary>
    public TimecodeEventArgs(TimecodeFrame frame)
    {
        Frame = frame;
    }
}

/// <summary>
/// Event arguments for health status events.
/// </summary>
public sealed class HealthEventArgs : EventArgs
{
    /// <summary>
    /// The current health status.
    /// </summary>
    public TimecodeHealth Health { get; init; }

    /// <summary>
    /// Creates new health event arguments.
    /// </summary>
    public HealthEventArgs(TimecodeHealth health)
    {
        Health = health;
    }
}

/// <summary>
/// Event arguments for provider state changes.
/// </summary>
public sealed class StateChangedEventArgs : EventArgs
{
    /// <summary>
    /// The previous state.
    /// </summary>
    public ProviderState OldState { get; init; }

    /// <summary>
    /// The new state.
    /// </summary>
    public ProviderState NewState { get; init; }

    /// <summary>
    /// Error message if transitioning to Error state.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Creates new state changed event arguments.
    /// </summary>
    public StateChangedEventArgs(ProviderState oldState, ProviderState newState, string? errorMessage = null)
    {
        OldState = oldState;
        NewState = newState;
        ErrorMessage = errorMessage;
    }
}

/// <summary>
/// Log levels for the timecode provider.
/// </summary>
public enum LogLevel
{
    /// <summary>
    /// Debug-level logging (very verbose).
    /// </summary>
    Debug,

    /// <summary>
    /// Informational messages.
    /// </summary>
    Info,

    /// <summary>
    /// Warning messages.
    /// </summary>
    Warning,

    /// <summary>
    /// Error messages.
    /// </summary>
    Error
}

/// <summary>
/// Event arguments for log messages.
/// </summary>
public sealed class LogEventArgs : EventArgs
{
    /// <summary>
    /// The log level.
    /// </summary>
    public LogLevel Level { get; init; }

    /// <summary>
    /// The log message.
    /// </summary>
    public string Message { get; init; }

    /// <summary>
    /// Timestamp of the log entry.
    /// </summary>
    public DateTime Timestamp { get; init; }

    /// <summary>
    /// Creates new log event arguments.
    /// </summary>
    public LogEventArgs(LogLevel level, string message)
    {
        Level = level;
        Message = message;
        Timestamp = DateTime.UtcNow;
    }
}

/// <summary>
/// Interface for timecode providers that decode SMPTE LTC from audio input.
/// </summary>
public interface ITimecodeProvider : IDisposable
{
    /// <summary>
    /// Raised when a timecode frame is decoded.
    /// </summary>
    event EventHandler<TimecodeEventArgs>? OnTimecode;

    /// <summary>
    /// Raised when health status changes.
    /// </summary>
    event EventHandler<HealthEventArgs>? OnHealth;

    /// <summary>
    /// Raised when the provider state changes.
    /// </summary>
    event EventHandler<StateChangedEventArgs>? OnStateChanged;

    /// <summary>
    /// Raised for log messages.
    /// </summary>
    event EventHandler<LogEventArgs>? OnLog;

    /// <summary>
    /// Current state of the provider.
    /// </summary>
    ProviderState State { get; }

    /// <summary>
    /// Current health status.
    /// </summary>
    TimecodeHealth CurrentHealth { get; }

    /// <summary>
    /// Last decoded timecode frame.
    /// </summary>
    TimecodeFrame? LastFrame { get; }

    /// <summary>
    /// Current configuration.
    /// </summary>
    TimecodeConfig Configuration { get; }

    /// <summary>
    /// Configures the provider. Must be called before Start() if not using defaults.
    /// </summary>
    /// <param name="config">The configuration to apply.</param>
    /// <exception cref="InvalidOperationException">Thrown if called while running.</exception>
    void Configure(TimecodeConfig config);

    /// <summary>
    /// Starts audio capture and timecode decoding.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if already running or not configured.</exception>
    void Start();

    /// <summary>
    /// Starts audio capture and timecode decoding asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops audio capture and timecode decoding.
    /// </summary>
    void Stop();

    /// <summary>
    /// Stops audio capture and timecode decoding asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists available audio input devices.
    /// </summary>
    /// <returns>Collection of available audio devices.</returns>
    IReadOnlyList<AudioDeviceInfo> ListInputDevices();

    /// <summary>
    /// Gets the default audio input device.
    /// </summary>
    /// <returns>The default device, or null if none available.</returns>
    AudioDeviceInfo? GetDefaultInputDevice();

    /// <summary>
    /// Forces a specific timecode value (for testing or manual override).
    /// The provider will continue from this value if jam sync is active.
    /// </summary>
    /// <param name="frame">The timecode to set.</param>
    void SetTimecode(TimecodeFrame frame);

    /// <summary>
    /// Resets all statistics (dropout count, error rate, etc.).
    /// </summary>
    void ResetStatistics();

    /// <summary>
    /// Simulates a dropout for testing jam sync behavior.
    /// </summary>
    /// <param name="durationMs">Duration of simulated dropout in milliseconds.</param>
    void SimulateDropout(int durationMs);
}
