namespace WasapiLtcDecoder.Models;

/// <summary>
/// Information about an available audio input device.
/// </summary>
public sealed class AudioDeviceInfo
{
    /// <summary>
    /// Unique device identifier used for configuration.
    /// </summary>
    public string DeviceId { get; init; } = string.Empty;

    /// <summary>
    /// User-friendly name of the device.
    /// </summary>
    public string FriendlyName { get; init; } = string.Empty;

    /// <summary>
    /// Number of input channels available on this device.
    /// </summary>
    public int ChannelCount { get; init; }

    /// <summary>
    /// True if this is the system default recording device.
    /// </summary>
    public bool IsDefault { get; init; }

    /// <summary>
    /// Sample rate of the device in Hz.
    /// </summary>
    public int SampleRate { get; init; }

    /// <summary>
    /// Bits per sample.
    /// </summary>
    public int BitsPerSample { get; init; }

    /// <summary>
    /// Device state (active, disabled, etc.).
    /// </summary>
    public string State { get; init; } = "Unknown";

    /// <summary>
    /// Device interface (USB, PCI, etc.) if available.
    /// </summary>
    public string? Interface { get; init; }

    /// <summary>
    /// Returns a string representation of the device.
    /// </summary>
    public override string ToString()
    {
        string defaultIndicator = IsDefault ? " [DEFAULT]" : "";
        return $"{FriendlyName}{defaultIndicator} - {ChannelCount}ch @ {SampleRate}Hz";
    }

    /// <summary>
    /// Returns a detailed description of the device.
    /// </summary>
    public string ToDetailedString()
    {
        return $"""
            Device: {FriendlyName}
            ID: {DeviceId}
            Channels: {ChannelCount}
            Sample Rate: {SampleRate} Hz
            Bit Depth: {BitsPerSample} bits
            State: {State}
            Interface: {Interface ?? "Unknown"}
            Default: {(IsDefault ? "Yes" : "No")}
            """;
    }
}
