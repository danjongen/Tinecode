using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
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
    public long TimestampQpc { get; }

    public AudioDataEventArgs(float[] samples, int channels, int sampleRate, long timestampQpc)
    {
        Samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
        TimestampQpc = timestampQpc;
    }
}

/// <summary>
/// WASAPI audio capture wrapper for Windows.
/// </summary>
public sealed class WasapiCaptureWrapper : IDisposable
{
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private readonly object _lock = new();
    private volatile bool _isCapturing;
    private bool _disposed;

    /// <summary>
    /// Raised when audio data is received.
    /// </summary>
    public event EventHandler<AudioDataEventArgs>? DataAvailable;

    /// <summary>
    /// Raised when capture stops.
    /// </summary>
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    /// <summary>
    /// Current sample rate.
    /// </summary>
    public int SampleRate { get; private set; }

    /// <summary>
    /// Number of channels.
    /// </summary>
    public int Channels { get; private set; }

    /// <summary>
    /// Bits per sample.
    /// </summary>
    public int BitsPerSample { get; private set; }

    /// <summary>
    /// True if currently capturing.
    /// </summary>
    public bool IsCapturing => _isCapturing;

    /// <summary>
    /// Lists all available audio input devices.
    /// </summary>
    public static IReadOnlyList<AudioDeviceInfo> ListInputDevices()
    {
        var devices = new List<AudioDeviceInfo>();

        try
        {
            using var enumerator = new MMDeviceEnumerator();

            // Get default device ID for comparison
            string? defaultDeviceId = null;
            try
            {
                using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                defaultDeviceId = defaultDevice?.ID;
            }
            catch
            {
                // No default device available
            }

            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

            foreach (var device in endpoints)
            {
                try
                {
                    var format = device.AudioClient.MixFormat;

                    devices.Add(new AudioDeviceInfo
                    {
                        DeviceId = device.ID,
                        FriendlyName = device.FriendlyName,
                        ChannelCount = format.Channels,
                        IsDefault = device.ID == defaultDeviceId,
                        SampleRate = format.SampleRate,
                        BitsPerSample = format.BitsPerSample,
                        State = device.State.ToString(),
                        Interface = GetDeviceInterface(device)
                    });
                }
                catch
                {
                    // Skip devices that can't be queried
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error enumerating devices: {ex.Message}");
        }

        return devices;
    }

    /// <summary>
    /// Gets the default audio input device.
    /// </summary>
    public static AudioDeviceInfo? GetDefaultInputDevice()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);

            if (device == null) return null;

            var format = device.AudioClient.MixFormat;

            return new AudioDeviceInfo
            {
                DeviceId = device.ID,
                FriendlyName = device.FriendlyName,
                ChannelCount = format.Channels,
                IsDefault = true,
                SampleRate = format.SampleRate,
                BitsPerSample = format.BitsPerSample,
                State = device.State.ToString(),
                Interface = GetDeviceInterface(device)
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? GetDeviceInterface(MMDevice device)
    {
        try
        {
            // Try to determine interface type from device name
            var name = device.FriendlyName.ToUpperInvariant();
            if (name.Contains("USB")) return "USB";
            if (name.Contains("HDMI")) return "HDMI";
            if (name.Contains("DISPLAYPORT") || name.Contains("DP")) return "DisplayPort";
            if (name.Contains("REALTEK") || name.Contains("HIGH DEFINITION")) return "Onboard";
            if (name.Contains("BLUETOOTH")) return "Bluetooth";
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Initializes capture for the specified device.
    /// </summary>
    /// <param name="deviceId">Device ID to capture from.</param>
    /// <param name="shareMode">Audio share mode.</param>
    /// <param name="bufferMs">Buffer size in milliseconds.</param>
    public void Initialize(string deviceId, AudioClientShareMode shareMode = AudioClientShareMode.Shared, int bufferMs = 50)
    {
        lock (_lock)
        {
            if (_isCapturing)
            {
                throw new InvalidOperationException("Cannot initialize while capturing.");
            }

            Cleanup();

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                _device = enumerator.GetDevice(deviceId);

                if (_device == null)
                {
                    throw new ArgumentException($"Device not found: {deviceId}");
                }

                // Create capture with event callback mode
                _capture = new WasapiCapture(_device, shareMode == AudioClientShareMode.Shared, bufferMs);
                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;

                var format = _capture.WaveFormat;
                SampleRate = format.SampleRate;
                Channels = format.Channels;
                BitsPerSample = format.BitsPerSample;
            }
            catch (Exception)
            {
                Cleanup();
                throw;
            }
        }
    }

    /// <summary>
    /// Starts audio capture.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_capture == null)
            {
                throw new InvalidOperationException("Capture not initialized. Call Initialize() first.");
            }

            if (_isCapturing)
            {
                return;
            }

            _capture.StartRecording();
            _isCapturing = true;
        }
    }

    /// <summary>
    /// Stops audio capture.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (!_isCapturing || _capture == null)
            {
                return;
            }

            _capture.StopRecording();
            _isCapturing = false;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;

        long timestamp = GetCurrentQpc();

        // Convert to float samples
        float[] samples;
        var format = _capture?.WaveFormat;

        if (format == null) return;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            // 32-bit float
            int sampleCount = e.BytesRecorded / 4;
            samples = new float[sampleCount];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, e.BytesRecorded);
        }
        else if (format.BitsPerSample == 16)
        {
            // 16-bit PCM
            int sampleCount = e.BytesRecorded / 2;
            samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = BitConverter.ToInt16(e.Buffer, i * 2);
                samples[i] = sample / 32768f;
            }
        }
        else if (format.BitsPerSample == 24)
        {
            // 24-bit PCM
            int sampleCount = e.BytesRecorded / 3;
            samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                int offset = i * 3;
                int sample = (e.Buffer[offset] << 8) | (e.Buffer[offset + 1] << 16) | (e.Buffer[offset + 2] << 24);
                sample >>= 8; // Sign extend
                samples[i] = sample / 8388608f;
            }
        }
        else if (format.BitsPerSample == 32)
        {
            // 32-bit PCM
            int sampleCount = e.BytesRecorded / 4;
            samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                int sample = BitConverter.ToInt32(e.Buffer, i * 4);
                samples[i] = sample / 2147483648f;
            }
        }
        else
        {
            return; // Unsupported format
        }

        DataAvailable?.Invoke(this, new AudioDataEventArgs(samples, Channels, SampleRate, timestamp));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _isCapturing = false;
        RecordingStopped?.Invoke(this, e);
    }

    private static long GetCurrentQpc()
    {
        QueryPerformanceCounter(out long qpc);
        return qpc;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceCounter(out long lpPerformanceCount);

    private void Cleanup()
    {
        if (_capture != null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
            _capture = null;
        }

        _device?.Dispose();
        _device = null;
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        Cleanup();
        _disposed = true;
    }
}
