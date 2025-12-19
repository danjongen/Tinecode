using System.Collections.Concurrent;
using WasapiLtcDecoder.Audio;
using WasapiLtcDecoder.Decoding;
using WasapiLtcDecoder.Helpers;
using WasapiLtcDecoder.Interfaces;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder;

/// <summary>
/// Cross-platform LTC timecode provider.
/// Captures audio from a selected input device and decodes SMPTE LTC.
/// Supports Windows (WASAPI) and macOS (CoreAudio).
/// </summary>
public sealed class LtcTimecodeProvider : ITimecodeProvider
{
    private readonly object _lock = new();
    private IAudioCapture? _capture;
    private readonly SignalProcessor _signalProcessor;
    private readonly BiPhaseDecoder _biPhaseDecoder;
    private readonly LtcFrameParser _frameParser;
    private readonly JamSyncHandler _jamSyncHandler;

    // Threading
    private Thread? _processingThread;
    private CancellationTokenSource _cts = new();
    private readonly BlockingCollection<AudioDataEventArgs> _audioQueue = new(100);
    private readonly AutoResetEvent _frameEvent = new(false);

    // State
    private ProviderState _state = ProviderState.Stopped;
    private TimecodeConfig _config = new();
    private TimecodeFrame? _lastFrame;
    private TimecodeHealth _currentHealth;
    private bool _disposed;

    // Statistics
    private int _dropoutCount;
    private int _consecutiveGoodFrames;
    private int _consecutiveBadFrames;
    private long _totalFramesDecoded;
    private long _totalFrameErrors;
    private readonly Queue<bool> _errorWindow = new();
    private DateTime _lastGoodFrameUtc = DateTime.MinValue;
    private DateTime _lastHealthUpdate = DateTime.MinValue;

    // Dropout simulation
    private DateTime _simulatedDropoutEnd = DateTime.MinValue;

    // Event throttling
    private DateTime _lastTimecodeEvent = DateTime.MinValue;

    /// <inheritdoc />
    public event EventHandler<TimecodeEventArgs>? OnTimecode;

    /// <inheritdoc />
    public event EventHandler<HealthEventArgs>? OnHealth;

    /// <inheritdoc />
    public event EventHandler<StateChangedEventArgs>? OnStateChanged;

    /// <inheritdoc />
    public event EventHandler<LogEventArgs>? OnLog;

    /// <inheritdoc />
    public ProviderState State
    {
        get
        {
            lock (_lock) return _state;
        }
    }

    /// <inheritdoc />
    public TimecodeHealth CurrentHealth
    {
        get
        {
            lock (_lock) return _currentHealth;
        }
    }

    /// <inheritdoc />
    public TimecodeFrame? LastFrame
    {
        get
        {
            lock (_lock) return _lastFrame;
        }
    }

    /// <inheritdoc />
    public TimecodeConfig Configuration
    {
        get
        {
            lock (_lock) return _config;
        }
    }

    /// <summary>
    /// Creates a new cross-platform LTC timecode provider.
    /// </summary>
    public LtcTimecodeProvider()
    {
        _signalProcessor = new SignalProcessor();
        _biPhaseDecoder = new BiPhaseDecoder();
        _frameParser = new LtcFrameParser();
        _jamSyncHandler = new JamSyncHandler();

        // Wire up decoder events
        _biPhaseDecoder.BitsDecoded += OnBitsDecoded;
        _frameParser.FrameDecoded += OnFrameDecoded;
        _frameParser.FrameError += OnFrameError;
        _jamSyncHandler.JamFrameGenerated += OnJamFrameGenerated;
        _jamSyncHandler.JamSyncStarted += OnJamSyncStarted;
        _jamSyncHandler.JamSyncEnded += OnJamSyncEnded;

        _currentHealth = TimecodeHealth.NoSignal();

        Log(LogLevel.Info, $"LTC Timecode Provider initialized for {AudioCaptureFactory.CurrentPlatform}");
    }

    /// <inheritdoc />
    public void Configure(TimecodeConfig config)
    {
        lock (_lock)
        {
            if (_state == ProviderState.Running)
            {
                throw new InvalidOperationException("Cannot configure while running. Stop first.");
            }

            var errors = config.Validate();
            if (errors.Count > 0)
            {
                throw new ArgumentException($"Invalid configuration: {string.Join(", ", errors)}");
            }

            _config = config;

            // Configure components
            _signalProcessor.EnableDcRemoval = config.EnableDcRemoval;
            _signalProcessor.EnableAgc = config.EnableAgc;
            _signalProcessor.AgcTargetLevel = (float)config.AgcTargetLevel;

            _frameParser.SetForcedFps(config.ForcedFps);
            _frameParser.SetForcedDropFrame(config.ForcedDropFrame);

            _jamSyncHandler.Configure(
                config.JamMode,
                config.JamHoldMilliseconds,
                config.Resync,
                config.SlewFrames);

            if (config.ForcedFps.HasValue)
            {
                _jamSyncHandler.SetFrameRate(config.ForcedFps.Value);
            }

            Log(LogLevel.Info, $"Configured for device {config.DeviceId}, channel {config.ChannelIndex}");
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        lock (_lock)
        {
            if (_state == ProviderState.Running)
            {
                return;
            }

            if (string.IsNullOrEmpty(_config.DeviceId))
            {
                throw new InvalidOperationException("No device configured. Call Configure() first.");
            }

            if (!AudioCaptureFactory.IsPlatformSupported)
            {
                throw new PlatformNotSupportedException(
                    $"Audio capture is not supported on {AudioCaptureFactory.CurrentPlatform}");
            }

            SetState(ProviderState.Starting);

            try
            {
                // Create platform-specific capture
                _capture = AudioCaptureFactory.Create();
                _capture.DataAvailable += OnAudioDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;

                // Initialize capture
                _capture.Initialize(_config.DeviceId, _config.BufferMilliseconds);

                // Validate channel index
                if (_config.ChannelIndex >= _capture.Channels)
                {
                    throw new ArgumentException(
                        $"Channel index {_config.ChannelIndex} is out of range. Device has {_capture.Channels} channels.");
                }

                // Initialize decoders
                _biPhaseDecoder.Initialize(_capture.SampleRate);

                Log(LogLevel.Info, $"Initialized capture: {_capture.SampleRate}Hz, {_capture.Channels}ch, {_capture.BitsPerSample}bit");

                // Reset cancellation token
                _cts = new CancellationTokenSource();

                // Start processing thread
                _processingThread = new Thread(ProcessingLoop)
                {
                    Name = "LTC Decoder",
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal
                };
                _processingThread.Start();

                // Start capture
                _capture.Start();

                SetState(ProviderState.Running);
                Log(LogLevel.Info, "Started LTC decoding");
            }
            catch (Exception ex)
            {
                CleanupCapture();
                SetState(ProviderState.Error, ex.Message);
                Log(LogLevel.Error, $"Failed to start: {ex.Message}");
                throw;
            }
        }
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await Task.Run(() => Start(), cancellationToken);
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_lock)
        {
            if (_state != ProviderState.Running && _state != ProviderState.Error)
            {
                return;
            }

            SetState(ProviderState.Stopping);

            try
            {
                _capture?.Stop();
                _cts.Cancel();

                _processingThread?.Join(TimeSpan.FromSeconds(2));
                _processingThread = null;

                // Clear queue
                while (_audioQueue.TryTake(out _)) { }

                CleanupCapture();

                SetState(ProviderState.Stopped);
                Log(LogLevel.Info, "Stopped LTC decoding");
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"Error during stop: {ex.Message}");
                SetState(ProviderState.Error, ex.Message);
            }
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await Task.Run(() => Stop(), cancellationToken);
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioDeviceInfo> ListInputDevices()
    {
        return AudioCaptureFactory.ListInputDevices();
    }

    /// <inheritdoc />
    public AudioDeviceInfo? GetDefaultInputDevice()
    {
        return AudioCaptureFactory.GetDefaultInputDevice();
    }

    /// <inheritdoc />
    public void SetTimecode(TimecodeFrame frame)
    {
        lock (_lock)
        {
            _jamSyncHandler.SetTimecode(frame);
            _lastFrame = frame;
            Log(LogLevel.Info, $"Timecode set to {frame}");
        }
    }

    /// <inheritdoc />
    public void ResetStatistics()
    {
        lock (_lock)
        {
            _dropoutCount = 0;
            _consecutiveGoodFrames = 0;
            _consecutiveBadFrames = 0;
            _totalFramesDecoded = 0;
            _totalFrameErrors = 0;
            _errorWindow.Clear();
            _frameParser.ResetStatistics();
            _biPhaseDecoder.Reset();
            _signalProcessor.Reset();

            Log(LogLevel.Info, "Statistics reset");
        }
    }

    /// <inheritdoc />
    public void SimulateDropout(int durationMs)
    {
        lock (_lock)
        {
            _simulatedDropoutEnd = DateTime.UtcNow.AddMilliseconds(durationMs);
            Log(LogLevel.Info, $"Simulating dropout for {durationMs}ms");
        }
    }

    private void CleanupCapture()
    {
        if (_capture != null)
        {
            _capture.DataAvailable -= OnAudioDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
            _capture = null;
        }
    }

    private void OnAudioDataAvailable(object? sender, AudioDataEventArgs e)
    {
        // Queue audio for processing (don't block audio callback)
        if (!_audioQueue.TryAdd(e, 0))
        {
            // Queue full - drop oldest
            _audioQueue.TryTake(out _);
            _audioQueue.TryAdd(e, 0);
        }
    }

    private void OnRecordingStopped(object? sender, CaptureStoppedEventArgs e)
    {
        if (e.Exception != null)
        {
            Log(LogLevel.Error, $"Recording stopped with error: {e.Exception.Message}");
            SetState(ProviderState.Error, e.Exception.Message);
        }
    }

    private void ProcessingLoop()
    {
        var singleChannelBuffer = new float[48000]; // 1 second max

        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                if (_audioQueue.TryTake(out var audioData, 100, _cts.Token))
                {
                    ProcessAudioData(audioData, singleChannelBuffer);
                }
                else
                {
                    // No audio data - check for jam sync
                    CheckJamSync();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"Processing error: {ex.Message}");
            }
        }
    }

    private void ProcessAudioData(AudioDataEventArgs audioData, float[] singleChannelBuffer)
    {
        // Check for simulated dropout
        if (DateTime.UtcNow < _simulatedDropoutEnd)
        {
            CheckJamSync();
            return;
        }

        // Extract the configured channel
        int sampleCount;
        if (audioData.Channels == 1)
        {
            sampleCount = audioData.Samples.Length;
            Array.Copy(audioData.Samples, singleChannelBuffer, sampleCount);
        }
        else
        {
            sampleCount = SignalProcessor.ExtractChannel(
                audioData.Samples.AsSpan(),
                audioData.Channels,
                _config.ChannelIndex,
                singleChannelBuffer.AsSpan());
        }

        // Process signal
        _signalProcessor.Process(singleChannelBuffer.AsSpan(0, sampleCount), audioData.SampleRate);

        // Decode bi-phase mark
        int quality = _biPhaseDecoder.ProcessSamples(singleChannelBuffer.AsSpan(0, sampleCount));

        // Update health periodically
        UpdateHealth(quality);
    }

    private void CheckJamSync()
    {
        var jamFrame = _jamSyncHandler.OnSignalLost();
        if (jamFrame.HasValue)
        {
            EmitFrame(jamFrame.Value);
        }
        else if (_jamSyncHandler.IsJamSyncing && _jamSyncHandler.JamHoldRemaining <= TimeSpan.Zero)
        {
            // Jam hold expired
            lock (_lock)
            {
                _consecutiveBadFrames++;
                if (_consecutiveBadFrames >= _config.BadFramesBeforeLost)
                {
                    UpdateSignalLost();
                }
            }
        }
    }

    private void OnBitsDecoded(bool[] bits, int quality)
    {
        _frameParser.ProcessBits(bits, quality);
    }

    private void OnFrameDecoded(TimecodeFrame frame)
    {
        lock (_lock)
        {
            _totalFramesDecoded++;
            _consecutiveGoodFrames++;
            _consecutiveBadFrames = 0;
            _lastGoodFrameUtc = DateTime.UtcNow;

            // Update error window
            _errorWindow.Enqueue(false);
            while (_errorWindow.Count > _config.ErrorRateWindowSize)
            {
                _errorWindow.Dequeue();
            }

            // Update jam sync handler frame rate
            if (_frameParser.DetectedFps > 0)
            {
                _jamSyncHandler.SetFrameRate(_frameParser.DetectedFps);
            }
        }

        // Process through jam sync handler (handles resync)
        var outputFrame = _jamSyncHandler.OnFrameReceived(frame);

        // Emit if confidence meets threshold
        if (outputFrame.Confidence >= _config.MinConfidenceThreshold ||
            _consecutiveGoodFrames >= _config.GoodFramesRequired)
        {
            EmitFrame(outputFrame);
        }
    }

    private void OnFrameError(string error)
    {
        lock (_lock)
        {
            _totalFrameErrors++;
            _consecutiveBadFrames++;
            _consecutiveGoodFrames = 0;

            // Update error window
            _errorWindow.Enqueue(true);
            while (_errorWindow.Count > _config.ErrorRateWindowSize)
            {
                _errorWindow.Dequeue();
            }

            if (_consecutiveBadFrames >= _config.BadFramesBeforeLost)
            {
                CheckJamSync();
            }
        }

        if (_config.EnableFrameLogging)
        {
            Log(LogLevel.Debug, $"Frame error: {error}");
        }
    }

    private void OnJamFrameGenerated(TimecodeFrame frame)
    {
        if (_config.EnableFrameLogging)
        {
            Log(LogLevel.Debug, $"Jam frame: {frame}");
        }
    }

    private void OnJamSyncStarted()
    {
        lock (_lock)
        {
            _dropoutCount++;
        }

        Log(LogLevel.Warning, "Signal lost - entering jam sync");
        UpdateHealth(0);
    }

    private void OnJamSyncEnded(TimecodeFrame frame)
    {
        Log(LogLevel.Info, $"Signal returned - resync at {frame}");
    }

    private void EmitFrame(TimecodeFrame frame)
    {
        // Check event throttling
        if (_config.MaxEventRateFps > 0)
        {
            var minInterval = TimeSpan.FromSeconds(1.0 / _config.MaxEventRateFps);
            var now = DateTime.UtcNow;
            if (now - _lastTimecodeEvent < minInterval)
            {
                return;
            }
            _lastTimecodeEvent = now;
        }

        lock (_lock)
        {
            _lastFrame = frame;
        }

        OnTimecode?.Invoke(this, new TimecodeEventArgs(frame));
    }

    private void UpdateSignalLost()
    {
        _currentHealth = new TimecodeHealth
        {
            SignalPresent = false,
            Confidence = 0,
            DropoutCount = _dropoutCount,
            FrameErrorRate = CalculateErrorRate(),
            LastGoodFrameUtc = _lastGoodFrameUtc,
            IsJamSyncing = _jamSyncHandler.IsJamSyncing,
            SignalLevelDb = _signalProcessor.SignalLevelDb,
            DetectedFps = _frameParser.DetectedFps,
            DetectedDropFrame = _frameParser.DetectedDropFrame,
            ConsecutiveGoodFrames = _consecutiveGoodFrames,
            ConsecutiveBadFrames = _consecutiveBadFrames,
            TotalFramesDecoded = _totalFramesDecoded,
            TotalFrameErrors = _totalFrameErrors,
            State = _state,
            LastError = null
        };

        OnHealth?.Invoke(this, new HealthEventArgs(_currentHealth));
    }

    private void UpdateHealth(int signalQuality)
    {
        // Throttle health updates to ~10 per second
        var now = DateTime.UtcNow;
        if ((now - _lastHealthUpdate).TotalMilliseconds < 100)
        {
            return;
        }
        _lastHealthUpdate = now;

        lock (_lock)
        {
            bool signalPresent = _consecutiveGoodFrames >= _config.GoodFramesRequired ||
                                (_jamSyncHandler.IsJamSyncing && _jamSyncHandler.JamHoldRemaining > TimeSpan.Zero);

            int confidence = signalPresent
                ? Math.Max(signalQuality, (int)(_biPhaseDecoder.SignalQuality * 100))
                : 0;

            _currentHealth = new TimecodeHealth
            {
                SignalPresent = signalPresent,
                Confidence = confidence,
                DropoutCount = _dropoutCount,
                FrameErrorRate = CalculateErrorRate(),
                LastGoodFrameUtc = _lastGoodFrameUtc,
                IsJamSyncing = _jamSyncHandler.IsJamSyncing,
                SignalLevelDb = _signalProcessor.SignalLevelDb,
                DetectedFps = _frameParser.DetectedFps,
                DetectedDropFrame = _frameParser.DetectedDropFrame,
                ConsecutiveGoodFrames = _consecutiveGoodFrames,
                ConsecutiveBadFrames = _consecutiveBadFrames,
                TotalFramesDecoded = _totalFramesDecoded,
                TotalFrameErrors = _totalFrameErrors,
                State = _state,
                LastError = null
            };
        }

        OnHealth?.Invoke(this, new HealthEventArgs(_currentHealth));
    }

    private double CalculateErrorRate()
    {
        if (_errorWindow.Count == 0) return 0;
        return (double)_errorWindow.Count(e => e) / _errorWindow.Count;
    }

    private void SetState(ProviderState newState, string? error = null)
    {
        var oldState = _state;
        _state = newState;

        if (oldState != newState)
        {
            OnStateChanged?.Invoke(this, new StateChangedEventArgs(oldState, newState, error));
        }
    }

    private void Log(LogLevel level, string message)
    {
        OnLog?.Invoke(this, new LogEventArgs(level, message));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();
        CleanupCapture();

        _audioQueue.Dispose();
        _cts.Dispose();
        _frameEvent.Dispose();
    }
}

/// <summary>
/// Alias for backward compatibility with Windows-only code.
/// </summary>
public sealed class WasapiLtcTimecodeProvider : LtcTimecodeProvider
{
}
