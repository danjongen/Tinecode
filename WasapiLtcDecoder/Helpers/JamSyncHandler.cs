using System.Diagnostics;
using System.Runtime.InteropServices;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Helpers;

/// <summary>
/// Handles jam sync (freewheeling) behavior when LTC signal is lost,
/// and re-synchronization when signal returns.
/// </summary>
public sealed class JamSyncHandler
{
    private readonly Stopwatch _stopwatch = new();
    private readonly object _lock = new();

    // Jam sync state
    private TimecodeFrame? _lastGoodFrame;
    private DateTime _lastGoodFrameTime;
    private DateTime _signalLostTime;
    private bool _isJamSyncing;
    private long _lastQpcFrequency;

    // Slew state
    private bool _isSlewing;
    private TimecodeFrame _slewStartFrame;
    private TimecodeFrame _slewTargetFrame;
    private int _slewFramesRemaining;
    private int _slewTotalFrames;

    // Configuration
    private JamSyncMode _jamMode = JamSyncMode.ContinueWithClock;
    private int _jamHoldMs = 5000;
    private ResyncMode _resyncMode = ResyncMode.Snap;
    private int _slewFrames = 10;

    // Frame timing
    private double _fps = 25.0;
    private long _framePeriodTicks;

    /// <summary>
    /// Event raised when a jam sync frame is generated.
    /// </summary>
    public event Action<TimecodeFrame>? JamFrameGenerated;

    /// <summary>
    /// Event raised when jam sync starts.
    /// </summary>
    public event Action? JamSyncStarted;

    /// <summary>
    /// Event raised when jam sync ends (signal returns).
    /// </summary>
    public event Action<TimecodeFrame>? JamSyncEnded;

    /// <summary>
    /// True if currently in jam sync mode.
    /// </summary>
    public bool IsJamSyncing => _isJamSyncing;

    /// <summary>
    /// True if currently slewing to resync.
    /// </summary>
    public bool IsSlewing => _isSlewing;

    /// <summary>
    /// Last good frame received from LTC.
    /// </summary>
    public TimecodeFrame? LastGoodFrame => _lastGoodFrame;

    /// <summary>
    /// Time since signal was lost.
    /// </summary>
    public TimeSpan TimeSinceSignalLost => _isJamSyncing
        ? DateTime.UtcNow - _signalLostTime
        : TimeSpan.Zero;

    /// <summary>
    /// Time remaining in jam hold period.
    /// </summary>
    public TimeSpan JamHoldRemaining
    {
        get
        {
            if (!_isJamSyncing) return TimeSpan.Zero;
            var elapsed = DateTime.UtcNow - _signalLostTime;
            var remaining = TimeSpan.FromMilliseconds(_jamHoldMs) - elapsed;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Configures the jam sync handler.
    /// </summary>
    public void Configure(JamSyncMode mode, int holdMs, ResyncMode resync, int slewFrames)
    {
        lock (_lock)
        {
            _jamMode = mode;
            _jamHoldMs = holdMs;
            _resyncMode = resync;
            _slewFrames = slewFrames;
        }
    }

    /// <summary>
    /// Sets the frame rate for timing calculations.
    /// </summary>
    public void SetFrameRate(double fps)
    {
        lock (_lock)
        {
            _fps = fps;
            QueryPerformanceFrequency(out _lastQpcFrequency);
            _framePeriodTicks = (long)(_lastQpcFrequency / fps);
        }
    }

    /// <summary>
    /// Called when a valid frame is received from LTC.
    /// </summary>
    /// <param name="frame">The received frame.</param>
    /// <returns>The frame to output (may be modified for slewing).</returns>
    public TimecodeFrame OnFrameReceived(TimecodeFrame frame)
    {
        lock (_lock)
        {
            var outputFrame = frame;

            if (_isJamSyncing)
            {
                // Signal returned - handle resync
                _isJamSyncing = false;

                if (_resyncMode == ResyncMode.Slew && _lastGoodFrame.HasValue && _slewFrames > 1)
                {
                    // Start slewing from current jam position to incoming frame
                    var jamFrame = GenerateJamFrame();
                    if (jamFrame.HasValue)
                    {
                        long jamTotal = jamFrame.Value.TotalFrames;
                        long incomingTotal = frame.TotalFrames;
                        long diff = Math.Abs(incomingTotal - jamTotal);

                        // Only slew if difference is reasonable (within a few seconds)
                        if (diff > 0 && diff < _fps * 10)
                        {
                            _isSlewing = true;
                            _slewStartFrame = jamFrame.Value;
                            _slewTargetFrame = frame;
                            _slewFramesRemaining = _slewFrames;
                            _slewTotalFrames = _slewFrames;
                        }
                    }
                }

                JamSyncEnded?.Invoke(frame);
            }

            if (_isSlewing)
            {
                // Generate interpolated frame
                outputFrame = GenerateSlewFrame(frame);
            }

            // Update last good frame
            _lastGoodFrame = frame;
            _lastGoodFrameTime = DateTime.UtcNow;

            return outputFrame;
        }
    }

    /// <summary>
    /// Called when no valid frame was received (signal lost).
    /// </summary>
    /// <returns>A jam sync frame if enabled, or null.</returns>
    public TimecodeFrame? OnSignalLost()
    {
        lock (_lock)
        {
            if (_jamMode == JamSyncMode.Off)
            {
                _isJamSyncing = false;
                return null;
            }

            if (!_lastGoodFrame.HasValue)
            {
                return null;
            }

            if (!_isJamSyncing)
            {
                // Just lost signal
                _isJamSyncing = true;
                _signalLostTime = DateTime.UtcNow;
                JamSyncStarted?.Invoke();
            }

            // Check if we've exceeded hold time
            var elapsed = DateTime.UtcNow - _signalLostTime;
            if (elapsed.TotalMilliseconds > _jamHoldMs)
            {
                return null;
            }

            // Generate jam sync frame
            return GenerateJamFrame();
        }
    }

    /// <summary>
    /// Forces a specific timecode (for testing or manual override).
    /// </summary>
    public void SetTimecode(TimecodeFrame frame)
    {
        lock (_lock)
        {
            _lastGoodFrame = frame;
            _lastGoodFrameTime = DateTime.UtcNow;
            _isSlewing = false;
        }
    }

    /// <summary>
    /// Resets the handler state.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _lastGoodFrame = null;
            _isJamSyncing = false;
            _isSlewing = false;
            _stopwatch.Reset();
        }
    }

    private TimecodeFrame? GenerateJamFrame()
    {
        if (!_lastGoodFrame.HasValue) return null;

        var lastFrame = _lastGoodFrame.Value;

        if (_jamMode == JamSyncMode.HoldLast)
        {
            // Return the same frame with jam sync flag
            return new TimecodeFrame
            {
                Hours = lastFrame.Hours,
                Minutes = lastFrame.Minutes,
                Seconds = lastFrame.Seconds,
                Frames = lastFrame.Frames,
                Fps = lastFrame.Fps,
                DropFrame = lastFrame.DropFrame,
                SourceTimestampQpc = GetCurrentQpc(),
                Confidence = 50, // Lower confidence for jam sync
                IsJamSynced = true,
                UserBits = lastFrame.UserBits,
                BinaryGroupFlags = lastFrame.BinaryGroupFlags
            };
        }
        else // ContinueWithClock
        {
            // Calculate how many frames have elapsed since last good frame
            var elapsed = DateTime.UtcNow - _lastGoodFrameTime;
            int framesPassed = (int)(elapsed.TotalSeconds * _fps);

            if (framesPassed <= 0)
            {
                framesPassed = 1;
            }

            // Increment timecode
            var newFrame = lastFrame;
            for (int i = 0; i < framesPassed; i++)
            {
                newFrame = newFrame.Increment();
            }

            // Update internal tracking for next call
            _lastGoodFrame = new TimecodeFrame
            {
                Hours = newFrame.Hours,
                Minutes = newFrame.Minutes,
                Seconds = newFrame.Seconds,
                Frames = newFrame.Frames,
                Fps = newFrame.Fps,
                DropFrame = newFrame.DropFrame,
                SourceTimestampQpc = newFrame.SourceTimestampQpc,
                Confidence = newFrame.Confidence,
                IsJamSynced = false, // Internal tracking uses non-jam version
                UserBits = newFrame.UserBits,
                BinaryGroupFlags = newFrame.BinaryGroupFlags
            };
            _lastGoodFrameTime = DateTime.UtcNow;

            var jamFrame = new TimecodeFrame
            {
                Hours = newFrame.Hours,
                Minutes = newFrame.Minutes,
                Seconds = newFrame.Seconds,
                Frames = newFrame.Frames,
                Fps = newFrame.Fps,
                DropFrame = newFrame.DropFrame,
                SourceTimestampQpc = GetCurrentQpc(),
                Confidence = 50,
                IsJamSynced = true,
                UserBits = newFrame.UserBits,
                BinaryGroupFlags = newFrame.BinaryGroupFlags
            };

            JamFrameGenerated?.Invoke(jamFrame);
            return jamFrame;
        }
    }

    private TimecodeFrame GenerateSlewFrame(TimecodeFrame incomingFrame)
    {
        if (_slewFramesRemaining <= 0)
        {
            _isSlewing = false;
            return incomingFrame;
        }

        // Linear interpolation between slew start and target
        float progress = 1.0f - ((float)_slewFramesRemaining / _slewTotalFrames);

        long startTotal = _slewStartFrame.TotalFrames;
        long targetTotal = _slewTargetFrame.TotalFrames;
        long currentTotal = startTotal + (long)((targetTotal - startTotal) * progress);

        _slewFramesRemaining--;

        if (_slewFramesRemaining <= 0)
        {
            _isSlewing = false;
            return incomingFrame;
        }

        // Create interpolated frame
        return TimecodeFrame.FromTotalFrames(currentTotal, incomingFrame.Fps, incomingFrame.DropFrame);
    }

    private static long GetCurrentQpc()
    {
        QueryPerformanceCounter(out long qpc);
        return qpc;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceCounter(out long lpPerformanceCount);

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceFrequency(out long lpFrequency);
}
