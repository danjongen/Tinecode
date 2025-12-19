using System.Runtime.InteropServices;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Audio;

/// <summary>
/// Factory for creating platform-appropriate audio capture implementations.
/// </summary>
public static class AudioCaptureFactory
{
    /// <summary>
    /// Creates an audio capture instance for the current platform.
    /// </summary>
    /// <returns>Platform-appropriate IAudioCapture implementation.</returns>
    /// <exception cref="PlatformNotSupportedException">Thrown if the current platform is not supported.</exception>
    public static IAudioCapture Create()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return new WasapiCaptureDevice();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return new CoreAudioCaptureDevice();
        }
        else
        {
            throw new PlatformNotSupportedException(
                $"Audio capture is not supported on {RuntimeInformation.OSDescription}. " +
                "Supported platforms: Windows, macOS.");
        }
    }

    /// <summary>
    /// Lists available audio input devices for the current platform.
    /// </summary>
    /// <returns>Collection of available audio devices.</returns>
    public static IReadOnlyList<AudioDeviceInfo> ListInputDevices()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return WasapiCaptureDevice.ListInputDevices();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return CoreAudioCaptureDevice.ListInputDevices();
        }
        else
        {
            return Array.Empty<AudioDeviceInfo>();
        }
    }

    /// <summary>
    /// Gets the default audio input device for the current platform.
    /// </summary>
    /// <returns>Default device info, or null if none available.</returns>
    public static AudioDeviceInfo? GetDefaultInputDevice()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return WasapiCaptureDevice.GetDefaultInputDevice();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return CoreAudioCaptureDevice.GetDefaultInputDevice();
        }
        else
        {
            return null;
        }
    }

    /// <summary>
    /// Gets the current platform name.
    /// </summary>
    public static string CurrentPlatform
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "Windows";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "macOS";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "Linux";
            return "Unknown";
        }
    }

    /// <summary>
    /// Returns true if the current platform is supported.
    /// </summary>
    public static bool IsPlatformSupported =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
}
