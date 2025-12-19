using System.Runtime.InteropServices;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.Decoding;

/// <summary>
/// Parses 80-bit LTC frames from decoded bits.
/// </summary>
public sealed class LtcFrameParser
{
    // LTC sync word: 0011 1111 1111 1101 (16 bits, LSB first)
    private const ushort SyncWord = 0xBFFC; // 1011 1111 1111 1100 as read LSB first
    private const ushort SyncWordReverse = 0x3FFD; // For reverse playback detection

    // Bit buffer for frame assembly
    private readonly List<bool> _bitBuffer = new(256);
    private int _syncSearchIndex;

    // Frame parsing state
    private bool _syncFound;
    private int _bitsAfterSync;
    private bool _reversePlayback;

    // Statistics
    private int _framesDecoded;
    private int _framesRejected;
    private int _syncLosses;

    // Configuration
    private double? _forcedFps;
    private bool? _forcedDropFrame;

    /// <summary>
    /// Raised when a valid frame is decoded.
    /// </summary>
    public event Action<TimecodeFrame>? FrameDecoded;

    /// <summary>
    /// Raised when a frame fails validation.
    /// </summary>
    public event Action<string>? FrameError;

    /// <summary>
    /// Total frames successfully decoded.
    /// </summary>
    public int FramesDecoded => _framesDecoded;

    /// <summary>
    /// Total frames rejected due to errors.
    /// </summary>
    public int FramesRejected => _framesRejected;

    /// <summary>
    /// Number of sync losses detected.
    /// </summary>
    public int SyncLosses => _syncLosses;

    /// <summary>
    /// True if currently in sync with LTC stream.
    /// </summary>
    public bool InSync => _syncFound;

    /// <summary>
    /// True if reverse playback was detected.
    /// </summary>
    public bool ReversePlayback => _reversePlayback;

    /// <summary>
    /// Last detected frame rate.
    /// </summary>
    public double DetectedFps { get; private set; }

    /// <summary>
    /// Last detected drop frame flag.
    /// </summary>
    public bool DetectedDropFrame { get; private set; }

    /// <summary>
    /// Sets forced frame rate (null for auto-detect).
    /// </summary>
    public void SetForcedFps(double? fps) => _forcedFps = fps;

    /// <summary>
    /// Sets forced drop frame mode (null for auto-detect).
    /// </summary>
    public void SetForcedDropFrame(bool? dropFrame) => _forcedDropFrame = dropFrame;

    /// <summary>
    /// Processes decoded bits and extracts frames.
    /// </summary>
    /// <param name="bits">Decoded bits from bi-phase decoder.</param>
    /// <param name="quality">Signal quality (0-100).</param>
    public void ProcessBits(bool[] bits, int quality)
    {
        // Add bits to buffer
        foreach (var bit in bits)
        {
            _bitBuffer.Add(bit);
        }

        // Search for sync words and parse frames
        while (_bitBuffer.Count >= 80)
        {
            if (!_syncFound)
            {
                // Search for sync word
                int syncPos = FindSyncWord();
                if (syncPos >= 0)
                {
                    _syncFound = true;
                    _bitsAfterSync = 0;

                    // Remove bits before sync
                    if (syncPos > 0)
                    {
                        _bitBuffer.RemoveRange(0, syncPos);
                    }
                }
                else
                {
                    // No sync found, keep last 79 bits for partial match
                    if (_bitBuffer.Count > 79)
                    {
                        _bitBuffer.RemoveRange(0, _bitBuffer.Count - 79);
                    }
                    break;
                }
            }

            if (_syncFound && _bitBuffer.Count >= 80)
            {
                // Try to parse a frame
                var frameData = new bool[80];
                for (int i = 0; i < 80; i++)
                {
                    frameData[i] = _bitBuffer[i];
                }

                if (TryParseFrame(frameData, quality, out var frame))
                {
                    _framesDecoded++;
                    FrameDecoded?.Invoke(frame);

                    // Remove the frame from buffer
                    _bitBuffer.RemoveRange(0, 80);
                }
                else
                {
                    _framesRejected++;

                    // Lost sync - search for next sync word
                    _syncFound = false;
                    _syncLosses++;
                    _bitBuffer.RemoveAt(0); // Skip one bit and retry
                }
            }
            else
            {
                break;
            }
        }

        // Prevent buffer from growing too large
        if (_bitBuffer.Count > 1000)
        {
            _bitBuffer.RemoveRange(0, _bitBuffer.Count - 200);
            _syncFound = false;
        }
    }

    private int FindSyncWord()
    {
        if (_bitBuffer.Count < 16) return -1;

        // Build 16-bit window and search
        for (int i = 0; i <= _bitBuffer.Count - 16; i++)
        {
            ushort window = 0;
            for (int j = 0; j < 16; j++)
            {
                if (_bitBuffer[i + j])
                {
                    window |= (ushort)(1 << j);
                }
            }

            if (window == SyncWord)
            {
                _reversePlayback = false;
                // Sync word is at end of frame, so frame starts 64 bits before
                return Math.Max(0, i - 64);
            }

            if (window == SyncWordReverse)
            {
                _reversePlayback = true;
                return Math.Max(0, i - 64);
            }
        }

        return -1;
    }

    private bool TryParseFrame(bool[] bits, int quality, out TimecodeFrame frame)
    {
        frame = default;

        // Verify sync word at bits 64-79
        ushort syncCheck = 0;
        for (int i = 0; i < 16; i++)
        {
            if (bits[64 + i])
            {
                syncCheck |= (ushort)(1 << i);
            }
        }

        if (syncCheck != SyncWord && syncCheck != SyncWordReverse)
        {
            FrameError?.Invoke("Invalid sync word");
            return false;
        }

        // If reverse playback, we need to reverse the bit order
        if (_reversePlayback)
        {
            Array.Reverse(bits);
        }

        // Extract timecode values (BCD encoded)
        int frameUnits = ExtractBcd(bits, 0, 4);
        int frameTens = ExtractBcd(bits, 8, 2);
        bool dropFrameFlag = bits[10];
        bool colorFrameFlag = bits[11];

        int secondUnits = ExtractBcd(bits, 16, 4);
        int secondTens = ExtractBcd(bits, 24, 3);
        bool phaseCorrection = bits[27];

        int minuteUnits = ExtractBcd(bits, 32, 4);
        int minuteTens = ExtractBcd(bits, 40, 3);
        bool bgf0 = bits[43];

        int hourUnits = ExtractBcd(bits, 48, 4);
        int hourTens = ExtractBcd(bits, 56, 2);
        bool bgf1 = bits[58];
        bool bgf2 = bits[59];

        // Extract user bits
        uint userBits = 0;
        userBits |= (uint)ExtractBcd(bits, 4, 4);
        userBits |= (uint)ExtractBcd(bits, 12, 4) << 4;
        userBits |= (uint)ExtractBcd(bits, 20, 4) << 8;
        userBits |= (uint)ExtractBcd(bits, 28, 4) << 12;
        userBits |= (uint)ExtractBcd(bits, 36, 4) << 16;
        userBits |= (uint)ExtractBcd(bits, 44, 4) << 20;
        userBits |= (uint)ExtractBcd(bits, 52, 4) << 24;
        userBits |= (uint)ExtractBcd(bits, 60, 4) << 28;

        // Calculate actual values
        int frames = frameTens * 10 + frameUnits;
        int seconds = secondTens * 10 + secondUnits;
        int minutes = minuteTens * 10 + minuteUnits;
        int hours = hourTens * 10 + hourUnits;

        // Validate ranges
        if (frames < 0 || frames > 29 ||
            seconds < 0 || seconds > 59 ||
            minutes < 0 || minutes > 59 ||
            hours < 0 || hours > 23)
        {
            FrameError?.Invoke($"Invalid timecode values: {hours:D2}:{minutes:D2}:{seconds:D2}:{frames:D2}");
            return false;
        }

        // Determine frame rate
        double fps;
        bool dropFrame;

        if (_forcedFps.HasValue)
        {
            fps = _forcedFps.Value;
            dropFrame = _forcedDropFrame ?? (Math.Abs(fps - 29.97) < 0.1 && dropFrameFlag);
        }
        else
        {
            // Auto-detect based on max frame number seen and drop frame flag
            fps = DetectFrameRate(frames, dropFrameFlag);
            dropFrame = dropFrameFlag && Math.Abs(fps - 29.97) < 0.1;
        }

        DetectedFps = fps;
        DetectedDropFrame = dropFrame;

        // Validate frame number against detected rate
        int maxFrames = fps switch
        {
            24.0 or 23.976 => 24,
            25.0 => 25,
            _ => 30
        };

        if (frames >= maxFrames)
        {
            FrameError?.Invoke($"Frame number {frames} exceeds max {maxFrames - 1} for {fps}fps");
            return false;
        }

        // Get high-resolution timestamp
        QueryPerformanceCounter(out long qpc);

        frame = new TimecodeFrame
        {
            Hours = hours,
            Minutes = minutes,
            Seconds = seconds,
            Frames = frames,
            Fps = fps,
            DropFrame = dropFrame,
            SourceTimestampQpc = qpc,
            Confidence = quality,
            IsJamSynced = false,
            UserBits = userBits,
            BinaryGroupFlags = (byte)((bgf0 ? 1 : 0) | (bgf1 ? 2 : 0) | (bgf2 ? 4 : 0))
        };

        return true;
    }

    private static int ExtractBcd(bool[] bits, int startBit, int numBits)
    {
        int value = 0;
        for (int i = 0; i < numBits; i++)
        {
            if (bits[startBit + i])
            {
                value |= 1 << i;
            }
        }
        return value;
    }

    private double DetectFrameRate(int currentFrameNum, bool dropFrameFlag)
    {
        // Use maximum observed frame number to guess rate
        // This is a simple heuristic - could be improved with timing analysis

        if (currentFrameNum >= 25)
        {
            // Must be 29.97 or 30 fps
            return dropFrameFlag ? 29.97 : 30.0;
        }
        else if (currentFrameNum >= 24)
        {
            // Could be 25, 29.97, or 30
            return dropFrameFlag ? 29.97 : 25.0;
        }
        else
        {
            // Could be 24, 25, 29.97, or 30
            // Default to 25fps if no other indication
            if (DetectedFps > 0) return DetectedFps;
            return dropFrameFlag ? 29.97 : 25.0;
        }
    }

    /// <summary>
    /// Resets parser state.
    /// </summary>
    public void Reset()
    {
        _bitBuffer.Clear();
        _syncFound = false;
        _bitsAfterSync = 0;
        _reversePlayback = false;
        _syncSearchIndex = 0;
    }

    /// <summary>
    /// Resets statistics.
    /// </summary>
    public void ResetStatistics()
    {
        _framesDecoded = 0;
        _framesRejected = 0;
        _syncLosses = 0;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceCounter(out long lpPerformanceCount);
}
