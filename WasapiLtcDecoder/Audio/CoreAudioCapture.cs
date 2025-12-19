using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Audio;

/// <summary>
/// CoreAudio capture implementation for macOS.
/// Uses AudioQueue services for audio input.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class CoreAudioCaptureDevice : IAudioCapture
{
    private IntPtr _audioQueue;
    private IntPtr[] _buffers = new IntPtr[3];
    private GCHandle _callbackHandle;
    private readonly object _lock = new();
    private volatile bool _isCapturing;
    private bool _disposed;
    private bool _initialized;

    // Audio format info
    private int _sampleRate;
    private int _channels;
    private int _bitsPerSample;
    private int _bufferSize;
    private string? _deviceId;

    // Callback delegate (must be kept alive)
    private AudioQueueInputCallback? _callback;

    /// <inheritdoc />
    public event EventHandler<AudioDataEventArgs>? DataAvailable;

    /// <inheritdoc />
    public event EventHandler<CaptureStoppedEventArgs>? RecordingStopped;

    /// <inheritdoc />
    public int SampleRate => _sampleRate;

    /// <inheritdoc />
    public int Channels => _channels;

    /// <inheritdoc />
    public int BitsPerSample => _bitsPerSample;

    /// <inheritdoc />
    public bool IsCapturing => _isCapturing;

    /// <inheritdoc />
    public static IReadOnlyList<AudioDeviceInfo> ListInputDevices()
    {
        var devices = new List<AudioDeviceInfo>();

        try
        {
            // Get the default input device first
            var defaultDevice = GetDefaultInputDevice();
            uint defaultId = 0;
            if (defaultDevice != null)
            {
                defaultId = uint.Parse(defaultDevice.DeviceId);
            }

            // Get all audio devices
            uint propertySize = 0;
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioHardwarePropertyDevices,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            var status = AudioObjectGetPropertyDataSize(
                kAudioObjectSystemObject,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize);

            if (status != 0) return devices;

            int deviceCount = (int)(propertySize / sizeof(uint));
            var deviceIds = new uint[deviceCount];

            status = AudioObjectGetPropertyData(
                kAudioObjectSystemObject,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                deviceIds);

            if (status != 0) return devices;

            foreach (var deviceId in deviceIds)
            {
                // Check if device has input channels
                int inputChannels = GetDeviceInputChannelCount(deviceId);
                if (inputChannels <= 0) continue;

                string name = GetDeviceName(deviceId);
                int sampleRate = GetDeviceSampleRate(deviceId);

                devices.Add(new AudioDeviceInfo
                {
                    DeviceId = deviceId.ToString(),
                    FriendlyName = name,
                    ChannelCount = inputChannels,
                    IsDefault = deviceId == defaultId,
                    SampleRate = sampleRate,
                    BitsPerSample = 32, // CoreAudio typically uses float
                    State = "Active",
                    Interface = GetDeviceTransportType(deviceId)
                });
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
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioHardwarePropertyDefaultInputDevice,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = sizeof(uint);
            uint deviceId = 0;

            var status = AudioObjectGetPropertyData(
                kAudioObjectSystemObject,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                ref deviceId);

            if (status != 0 || deviceId == 0) return null;

            int inputChannels = GetDeviceInputChannelCount(deviceId);
            if (inputChannels <= 0) return null;

            return new AudioDeviceInfo
            {
                DeviceId = deviceId.ToString(),
                FriendlyName = GetDeviceName(deviceId),
                ChannelCount = inputChannels,
                IsDefault = true,
                SampleRate = GetDeviceSampleRate(deviceId),
                BitsPerSample = 32,
                State = "Active",
                Interface = GetDeviceTransportType(deviceId)
            };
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

            _deviceId = deviceId;

            // Get device info
            if (!uint.TryParse(deviceId, out uint audioDeviceId))
            {
                throw new ArgumentException($"Invalid device ID: {deviceId}");
            }

            _channels = GetDeviceInputChannelCount(audioDeviceId);
            if (_channels <= 0)
            {
                throw new ArgumentException($"Device has no input channels: {deviceId}");
            }

            _sampleRate = GetDeviceSampleRate(audioDeviceId);
            if (_sampleRate <= 0) _sampleRate = 48000;

            _bitsPerSample = 32; // We'll use float format
            _bufferSize = (_sampleRate * _channels * sizeof(float) * bufferMs) / 1000;

            // Create audio format description
            var format = new AudioStreamBasicDescription
            {
                mSampleRate = _sampleRate,
                mFormatID = kAudioFormatLinearPCM,
                mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked,
                mBytesPerPacket = (uint)(_channels * sizeof(float)),
                mFramesPerPacket = 1,
                mBytesPerFrame = (uint)(_channels * sizeof(float)),
                mChannelsPerFrame = (uint)_channels,
                mBitsPerChannel = 32,
                mReserved = 0
            };

            // Keep callback delegate alive
            _callback = AudioQueueCallback;
            _callbackHandle = GCHandle.Alloc(this);

            // Create audio queue
            var status = AudioQueueNewInput(
                ref format,
                _callback,
                GCHandle.ToIntPtr(_callbackHandle),
                IntPtr.Zero, // Use internal run loop
                IntPtr.Zero,
                0,
                out _audioQueue);

            if (status != 0)
            {
                Cleanup();
                throw new InvalidOperationException($"Failed to create audio queue: {status}");
            }

            // Set the input device
            var deviceUid = GetDeviceUID(audioDeviceId);
            if (!string.IsNullOrEmpty(deviceUid))
            {
                var cfString = CFStringCreateWithCString(IntPtr.Zero, deviceUid, kCFStringEncodingUTF8);
                if (cfString != IntPtr.Zero)
                {
                    uint size = (uint)IntPtr.Size;
                    AudioQueueSetProperty(_audioQueue, kAudioQueueProperty_CurrentDevice, ref cfString, size);
                    CFRelease(cfString);
                }
            }

            // Allocate buffers
            for (int i = 0; i < _buffers.Length; i++)
            {
                status = AudioQueueAllocateBuffer(_audioQueue, (uint)_bufferSize, out _buffers[i]);
                if (status != 0)
                {
                    Cleanup();
                    throw new InvalidOperationException($"Failed to allocate buffer: {status}");
                }
            }

            _initialized = true;
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        lock (_lock)
        {
            if (!_initialized)
            {
                throw new InvalidOperationException("Capture not initialized. Call Initialize() first.");
            }

            if (_isCapturing)
            {
                return;
            }

            // Enqueue buffers
            for (int i = 0; i < _buffers.Length; i++)
            {
                AudioQueueEnqueueBuffer(_audioQueue, _buffers[i], 0, IntPtr.Zero);
            }

            // Start recording
            var status = AudioQueueStart(_audioQueue, IntPtr.Zero);
            if (status != 0)
            {
                throw new InvalidOperationException($"Failed to start audio queue: {status}");
            }

            _isCapturing = true;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_lock)
        {
            if (!_isCapturing)
            {
                return;
            }

            AudioQueueStop(_audioQueue, true);
            _isCapturing = false;

            RecordingStopped?.Invoke(this, new CaptureStoppedEventArgs());
        }
    }

    private void AudioQueueCallback(
        IntPtr inUserData,
        IntPtr inAQ,
        IntPtr inBuffer,
        IntPtr inStartTime,
        uint inNumPackets,
        IntPtr inPacketDesc)
    {
        if (!_isCapturing) return;

        try
        {
            // Get buffer data
            var bufferPtr = Marshal.ReadIntPtr(inBuffer, 0); // mAudioData
            var bufferSize = Marshal.ReadInt32(inBuffer, IntPtr.Size); // mAudioDataByteSize

            if (bufferSize > 0 && bufferPtr != IntPtr.Zero)
            {
                int sampleCount = bufferSize / sizeof(float);
                var samples = new float[sampleCount];
                Marshal.Copy(bufferPtr, samples, 0, sampleCount);

                DataAvailable?.Invoke(this, new AudioDataEventArgs(
                    samples,
                    _channels,
                    _sampleRate,
                    DateTime.UtcNow.Ticks));
            }

            // Re-enqueue the buffer
            AudioQueueEnqueueBuffer(inAQ, inBuffer, 0, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Audio callback error: {ex.Message}");
        }
    }

    private void Cleanup()
    {
        if (_audioQueue != IntPtr.Zero)
        {
            AudioQueueDispose(_audioQueue, true);
            _audioQueue = IntPtr.Zero;
        }

        if (_callbackHandle.IsAllocated)
        {
            _callbackHandle.Free();
        }

        _buffers = new IntPtr[3];
        _initialized = false;
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        Cleanup();
        _disposed = true;
    }

    #region CoreAudio P/Invoke

    // Property selectors
    private const uint kAudioHardwarePropertyDevices = 0x64657623; // 'dev#'
    private const uint kAudioHardwarePropertyDefaultInputDevice = 0x64496E20; // 'dIn '
    private const uint kAudioDevicePropertyDeviceNameCFString = 0x6C6E616D; // 'lnam'
    private const uint kAudioDevicePropertyDeviceUID = 0x75696420; // 'uid '
    private const uint kAudioDevicePropertyNominalSampleRate = 0x6E737274; // 'nsrt'
    private const uint kAudioDevicePropertyStreamConfiguration = 0x73636667; // 'scfg'
    private const uint kAudioDevicePropertyTransportType = 0x7472616E; // 'tran'

    // Scopes
    private const uint kAudioObjectPropertyScopeGlobal = 0x676C6F62; // 'glob'
    private const uint kAudioObjectPropertyScopeInput = 0x696E7074; // 'inpt'
    private const uint kAudioObjectPropertyElementMain = 0;

    // System object
    private const uint kAudioObjectSystemObject = 1;

    // Audio format constants
    private const uint kAudioFormatLinearPCM = 0x6C70636D; // 'lpcm'
    private const uint kAudioFormatFlagIsFloat = 1;
    private const uint kAudioFormatFlagIsPacked = 8;

    // AudioQueue property
    private const uint kAudioQueueProperty_CurrentDevice = 0x61716364; // 'aqcd'

    // CFString encoding
    private const uint kCFStringEncodingUTF8 = 0x08000100;

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioObjectPropertyAddress
    {
        public uint mSelector;
        public uint mScope;
        public uint mElement;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioStreamBasicDescription
    {
        public double mSampleRate;
        public uint mFormatID;
        public uint mFormatFlags;
        public uint mBytesPerPacket;
        public uint mFramesPerPacket;
        public uint mBytesPerFrame;
        public uint mChannelsPerFrame;
        public uint mBitsPerChannel;
        public uint mReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioBufferList
    {
        public uint mNumberBuffers;
        // Followed by AudioBuffer structs
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioBuffer
    {
        public uint mNumberChannels;
        public uint mDataByteSize;
        public IntPtr mData;
    }

    private delegate void AudioQueueInputCallback(
        IntPtr inUserData,
        IntPtr inAQ,
        IntPtr inBuffer,
        IntPtr inStartTime,
        uint inNumPackets,
        IntPtr inPacketDesc);

    // AudioToolbox functions
    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueNewInput(
        ref AudioStreamBasicDescription inFormat,
        AudioQueueInputCallback inCallbackProc,
        IntPtr inUserData,
        IntPtr inCallbackRunLoop,
        IntPtr inCallbackRunLoopMode,
        uint inFlags,
        out IntPtr outAQ);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueAllocateBuffer(
        IntPtr inAQ,
        uint inBufferByteSize,
        out IntPtr outBuffer);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueEnqueueBuffer(
        IntPtr inAQ,
        IntPtr inBuffer,
        uint inNumPacketDescs,
        IntPtr inPacketDescs);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueStop(IntPtr inAQ, bool inImmediate);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueDispose(IntPtr inAQ, bool inImmediate);

    [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static extern int AudioQueueSetProperty(
        IntPtr inAQ,
        uint inID,
        ref IntPtr inData,
        uint inDataSize);

    // CoreAudio functions
    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyDataSize(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint outDataSize);

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        [Out] uint[] outData);

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        ref uint outData);

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        ref double outData);

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        ref IntPtr outData);

    [DllImport("/System/Library/Frameworks/CoreAudio.framework/CoreAudio")]
    private static extern int AudioObjectGetPropertyData(
        uint inObjectID,
        ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize,
        IntPtr inQualifierData,
        ref uint ioDataSize,
        IntPtr outData);

    // CoreFoundation functions
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, string cStr, uint encoding);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr cf);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern int CFStringGetLength(IntPtr theString);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern bool CFStringGetCString(IntPtr theString, IntPtr buffer, int bufferSize, uint encoding);

    #endregion

    #region Helper Methods

    private static string GetDeviceName(uint deviceId)
    {
        try
        {
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioDevicePropertyDeviceNameCFString,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = (uint)IntPtr.Size;
            IntPtr cfString = IntPtr.Zero;

            var status = AudioObjectGetPropertyData(
                deviceId,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                ref cfString);

            if (status != 0 || cfString == IntPtr.Zero) return $"Device {deviceId}";

            string result = CFStringToString(cfString);
            CFRelease(cfString);
            return result;
        }
        catch
        {
            return $"Device {deviceId}";
        }
    }

    private static string? GetDeviceUID(uint deviceId)
    {
        try
        {
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioDevicePropertyDeviceUID,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = (uint)IntPtr.Size;
            IntPtr cfString = IntPtr.Zero;

            var status = AudioObjectGetPropertyData(
                deviceId,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                ref cfString);

            if (status != 0 || cfString == IntPtr.Zero) return null;

            string result = CFStringToString(cfString);
            CFRelease(cfString);
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static string CFStringToString(IntPtr cfString)
    {
        int length = CFStringGetLength(cfString);
        if (length == 0) return string.Empty;

        IntPtr buffer = Marshal.AllocHGlobal(length * 4 + 1);
        try
        {
            if (CFStringGetCString(cfString, buffer, length * 4 + 1, kCFStringEncodingUTF8))
            {
                return Marshal.PtrToStringUTF8(buffer) ?? string.Empty;
            }
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int GetDeviceSampleRate(uint deviceId)
    {
        try
        {
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioDevicePropertyNominalSampleRate,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = sizeof(double);
            double sampleRate = 0;

            var status = AudioObjectGetPropertyData(
                deviceId,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                ref sampleRate);

            return status == 0 ? (int)sampleRate : 48000;
        }
        catch
        {
            return 48000;
        }
    }

    private static int GetDeviceInputChannelCount(uint deviceId)
    {
        try
        {
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioDevicePropertyStreamConfiguration,
                mScope = kAudioObjectPropertyScopeInput,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = 0;
            var status = AudioObjectGetPropertyDataSize(
                deviceId,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize);

            if (status != 0 || propertySize == 0) return 0;

            IntPtr bufferListPtr = Marshal.AllocHGlobal((int)propertySize);
            try
            {
                status = AudioObjectGetPropertyData(
                    deviceId,
                    ref propertyAddress,
                    0, IntPtr.Zero,
                    ref propertySize,
                    bufferListPtr);

                if (status != 0) return 0;

                var bufferList = Marshal.PtrToStructure<AudioBufferList>(bufferListPtr);
                int totalChannels = 0;

                int offset = Marshal.SizeOf<AudioBufferList>();
                for (int i = 0; i < bufferList.mNumberBuffers; i++)
                {
                    var buffer = Marshal.PtrToStructure<AudioBuffer>(bufferListPtr + offset);
                    totalChannels += (int)buffer.mNumberChannels;
                    offset += Marshal.SizeOf<AudioBuffer>();
                }

                return totalChannels;
            }
            finally
            {
                Marshal.FreeHGlobal(bufferListPtr);
            }
        }
        catch
        {
            return 0;
        }
    }

    private static string? GetDeviceTransportType(uint deviceId)
    {
        try
        {
            var propertyAddress = new AudioObjectPropertyAddress
            {
                mSelector = kAudioDevicePropertyTransportType,
                mScope = kAudioObjectPropertyScopeGlobal,
                mElement = kAudioObjectPropertyElementMain
            };

            uint propertySize = sizeof(uint);
            uint transportType = 0;

            var status = AudioObjectGetPropertyData(
                deviceId,
                ref propertyAddress,
                0, IntPtr.Zero,
                ref propertySize,
                ref transportType);

            if (status != 0) return null;

            return transportType switch
            {
                0x75736220 => "USB",        // 'usb '
                0x626C7565 => "Bluetooth",  // 'blue'
                0x62696C74 => "Built-in",   // 'bilt'
                0x70636920 => "PCI",        // 'pci '
                0x66697265 => "FireWire",   // 'fire'
                0x68646D69 => "HDMI",       // 'hdmi'
                0x64697370 => "DisplayPort",// 'disp'
                0x76697274 => "Virtual",    // 'virt'
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    #endregion
}
