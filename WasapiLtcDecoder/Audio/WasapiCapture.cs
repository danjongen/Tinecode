using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Audio;

/// <summary>
/// WASAPI audio capture implementation for Windows.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiCaptureDevice : IAudioCapture
{
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private readonly object _lock = new();
    private volatile bool _isCapturing;
    private bool _disposed;

    /// <inheritdoc />
    public event EventHandler<AudioDataEventArgs>? DataAvailable;

    /// <inheritdoc />
    public event EventHandler<CaptureStoppedEventArgs>? RecordingStopped;

    /// <inheritdoc />
    public int SampleRate { get; private set; }

    /// <inheritdoc />
    public int Channels { get; private set; }

    /// <inheritdoc />
    public int BitsPerSample { get; private set; }

    /// <inheritdoc />
    public bool IsCapturing => _isCapturing;

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Initialize(string deviceId, int bufferMs = 50)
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

                // Create capture with shared mode (most compatible)
                _capture = new WasapiCapture(_device, true, bufferMs);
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

        long timestamp = DateTime.UtcNow.Ticks;

        // Convert to float samples
        float[] samples;
        var format = _capture?.WaveFormat;

        if (format == null) return;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            int sampleCount = e.BytesRecorded / 4;
            samples = new float[sampleCount];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, e.BytesRecorded);
        }
        else if (format.BitsPerSample == 16)
        {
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
            int sampleCount = e.BytesRecorded / 3;
            samples = new float[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                int offset = i * 3;
                int sample = (e.Buffer[offset] << 8) | (e.Buffer[offset + 1] << 16) | (e.Buffer[offset + 2] << 24);
                sample >>= 8;
                samples[i] = sample / 8388608f;
            }
        }
        else if (format.BitsPerSample == 32)
        {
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
            return;
        }

        DataAvailable?.Invoke(this, new AudioDataEventArgs(samples, Channels, SampleRate, timestamp));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _isCapturing = false;
        RecordingStopped?.Invoke(this, new CaptureStoppedEventArgs(e.Exception));
    }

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
