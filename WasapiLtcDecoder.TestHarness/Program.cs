using System.Runtime.InteropServices;
using WasapiLtcDecoder;
using WasapiLtcDecoder.Audio;
using WasapiLtcDecoder.Interfaces;
using WasapiLtcDecoder.Models;

namespace WasapiLtcDecoder.TestHarness;

/// <summary>
/// Test harness for the cross-platform LTC Timecode Decoder.
/// Supports Windows (WASAPI) and macOS (CoreAudio).
/// </summary>
public class Program
{
    private static LtcTimecodeProvider? _provider;
    private static DateTime _lastTimecodeDisplay = DateTime.MinValue;
    private static DateTime _lastHealthDisplay = DateTime.MinValue;
    private static readonly TimeSpan TimecodeDisplayInterval = TimeSpan.FromMilliseconds(100); // 10 fps max
    private static readonly TimeSpan HealthDisplayInterval = TimeSpan.FromSeconds(1);
    private static bool _verbose;
    private static int _timecodeCount;
    private static readonly object ConsoleLock = new();

    public static async Task Main(string[] args)
    {
        string platform = AudioCaptureFactory.CurrentPlatform;
        string title = $"LTC Decoder Test Harness ({platform})";

        try
        {
            Console.Title = title;
        }
        catch
        {
            // Console.Title may not be supported on all platforms
        }

        Console.WriteLine("╔══════════════════════════════════════════════════════════════╗");
        Console.WriteLine($"║        LTC Timecode Decoder Test Harness ({platform,7})        ║");
        Console.WriteLine("╚══════════════════════════════════════════════════════════════╝");
        Console.WriteLine();

        // Check platform support
        if (!AudioCaptureFactory.IsPlatformSupported)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"ERROR: {platform} is not currently supported.");
            Console.WriteLine("Supported platforms: Windows, macOS");
            Console.ResetColor();
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
            return;
        }

        _verbose = args.Contains("--verbose") || args.Contains("-v");

        using var provider = new LtcTimecodeProvider();
        _provider = provider;

        // Subscribe to events
        provider.OnTimecode += OnTimecode;
        provider.OnHealth += OnHealth;
        provider.OnStateChanged += OnStateChanged;
        provider.OnLog += OnLog;

        // List available devices
        var devices = provider.ListInputDevices();

        if (devices.Count == 0)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("ERROR: No audio input devices found!");
            Console.ResetColor();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Console.WriteLine("\nOn macOS, ensure:");
                Console.WriteLine("  - Terminal has microphone access (System Preferences > Security & Privacy > Privacy > Microphone)");
                Console.WriteLine("  - An audio input device is connected");
            }

            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
            return;
        }

        // Show device selection menu
        Console.WriteLine("Available Audio Input Devices:");
        Console.WriteLine("─────────────────────────────────────────────────────────────────");

        for (int i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            string defaultMark = device.IsDefault ? " [DEFAULT]" : "";
            Console.ForegroundColor = device.IsDefault ? ConsoleColor.Green : ConsoleColor.White;
            Console.WriteLine($"  [{i + 1}] {device.FriendlyName}{defaultMark}");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"      {device.ChannelCount}ch @ {device.SampleRate}Hz, {device.BitsPerSample}-bit");
            if (!string.IsNullOrEmpty(device.Interface))
            {
                Console.WriteLine($"      Interface: {device.Interface}");
            }
            Console.ResetColor();
        }

        Console.WriteLine();

        // Get device selection
        int deviceIndex;
        while (true)
        {
            Console.Write($"Select device (1-{devices.Count}) or press Enter for default: ");
            var input = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(input))
            {
                var defaultDevice = devices.FirstOrDefault(d => d.IsDefault) ?? devices[0];
                deviceIndex = devices.IndexOf(defaultDevice);
                break;
            }

            if (int.TryParse(input, out deviceIndex) && deviceIndex >= 1 && deviceIndex <= devices.Count)
            {
                deviceIndex--;
                break;
            }

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("Invalid selection. Please try again.");
            Console.ResetColor();
        }

        var selectedDevice = devices[deviceIndex];
        Console.WriteLine($"\nSelected: {selectedDevice.FriendlyName}");

        // Get channel selection
        int channelIndex = 0;
        if (selectedDevice.ChannelCount > 1)
        {
            Console.WriteLine($"\nDevice has {selectedDevice.ChannelCount} channels:");
            for (int i = 0; i < selectedDevice.ChannelCount; i++)
            {
                string channelName = i switch
                {
                    0 => "Left / Channel 1",
                    1 => "Right / Channel 2",
                    _ => $"Channel {i + 1}"
                };
                Console.WriteLine($"  [{i}] {channelName}");
            }

            while (true)
            {
                Console.Write($"Select channel (0-{selectedDevice.ChannelCount - 1}) or press Enter for 0: ");
                var input = Console.ReadLine();

                if (string.IsNullOrWhiteSpace(input))
                {
                    break;
                }

                if (int.TryParse(input, out channelIndex) && channelIndex >= 0 && channelIndex < selectedDevice.ChannelCount)
                {
                    break;
                }

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Invalid selection. Please try again.");
                Console.ResetColor();
            }
        }

        Console.WriteLine($"Using channel: {channelIndex}");

        // Get frame rate selection
        Console.WriteLine("\nFrame Rate Configuration:");
        Console.WriteLine("  [1] Auto-detect");
        Console.WriteLine("  [2] 24 fps (Film)");
        Console.WriteLine("  [3] 25 fps (PAL)");
        Console.WriteLine("  [4] 29.97 fps NDF (NTSC)");
        Console.WriteLine("  [5] 29.97 fps DF (NTSC Drop Frame)");
        Console.WriteLine("  [6] 30 fps");

        double? forcedFps = null;
        bool? forcedDropFrame = null;

        Console.Write("Select frame rate (1-6) or press Enter for auto: ");
        var fpsInput = Console.ReadLine();

        switch (fpsInput)
        {
            case "2":
                forcedFps = 24.0;
                break;
            case "3":
                forcedFps = 25.0;
                break;
            case "4":
                forcedFps = 29.97;
                forcedDropFrame = false;
                break;
            case "5":
                forcedFps = 29.97;
                forcedDropFrame = true;
                break;
            case "6":
                forcedFps = 30.0;
                break;
        }

        if (forcedFps.HasValue)
        {
            string dfStr = forcedDropFrame == true ? " DF" : "";
            Console.WriteLine($"Frame rate: {forcedFps.Value}{dfStr}");
        }
        else
        {
            Console.WriteLine("Frame rate: Auto-detect");
        }

        // Configure the provider
        var config = new TimecodeConfig
        {
            DeviceId = selectedDevice.DeviceId,
            ChannelIndex = channelIndex,
            ForcedFps = forcedFps,
            ForcedDropFrame = forcedDropFrame,
            JamMode = JamSyncMode.ContinueWithClock,
            JamHoldMilliseconds = 5000,
            Resync = ResyncMode.Snap,
            EnableDcRemoval = true,
            EnableAgc = true,
            MinConfidenceThreshold = 30,
            EnableFrameLogging = _verbose
        };

        try
        {
            provider.Configure(config);
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\nERROR configuring provider: {ex.Message}");
            Console.ResetColor();
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
            return;
        }

        // Start decoding
        Console.WriteLine();
        Console.WriteLine("═══════════════════════════════════════════════════════════════");
        Console.WriteLine("Starting LTC decoder...");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  [D]   - Simulate 3-second dropout (test jam sync)");
        Console.WriteLine("  [R]   - Reset statistics");
        Console.WriteLine("  [V]   - Toggle verbose logging");
        Console.WriteLine("  [Q]   - Quit");
        Console.WriteLine("═══════════════════════════════════════════════════════════════");
        Console.WriteLine();

        try
        {
            provider.Start();
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"ERROR starting capture: {ex.Message}");
            Console.ResetColor();
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
            return;
        }

        // Main loop
        var cts = new CancellationTokenSource();
        var keyTask = Task.Run(() => ProcessKeyCommands(cts.Token), cts.Token);

        try
        {
            await keyTask;
        }
        catch (OperationCanceledException)
        {
        }

        // Stop and cleanup
        Console.WriteLine("\nStopping...");
        provider.Stop();

        Console.WriteLine("\n═══════════════════════════════════════════════════════════════");
        Console.WriteLine("Final Statistics:");
        Console.WriteLine($"  Total frames decoded: {provider.CurrentHealth.TotalFramesDecoded}");
        Console.WriteLine($"  Total frame errors:   {provider.CurrentHealth.TotalFrameErrors}");
        Console.WriteLine($"  Dropout count:        {provider.CurrentHealth.DropoutCount}");
        Console.WriteLine($"  Error rate:           {provider.CurrentHealth.FrameErrorRate:P2}");
        Console.WriteLine("═══════════════════════════════════════════════════════════════");

        Console.WriteLine("\nPress any key to exit...");
        Console.ReadKey();
    }

    private static void ProcessKeyCommands(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!Console.KeyAvailable)
            {
                Thread.Sleep(50);
                continue;
            }

            var key = Console.ReadKey(true);

            switch (char.ToUpper(key.KeyChar))
            {
                case 'Q':
                    return;

                case 'D':
                    lock (ConsoleLock)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine("\n>> Simulating 3-second dropout...");
                        Console.ResetColor();
                    }
                    _provider?.SimulateDropout(3000);
                    break;

                case 'R':
                    _provider?.ResetStatistics();
                    _timecodeCount = 0;
                    lock (ConsoleLock)
                    {
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        Console.WriteLine("\n>> Statistics reset");
                        Console.ResetColor();
                    }
                    break;

                case 'V':
                    _verbose = !_verbose;
                    lock (ConsoleLock)
                    {
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        Console.WriteLine($"\n>> Verbose logging: {(_verbose ? "ON" : "OFF")}");
                        Console.ResetColor();
                    }
                    break;
            }
        }
    }

    private static void OnTimecode(object? sender, TimecodeEventArgs e)
    {
        var now = DateTime.UtcNow;
        if (now - _lastTimecodeDisplay < TimecodeDisplayInterval)
        {
            return;
        }
        _lastTimecodeDisplay = now;
        _timecodeCount++;

        lock (ConsoleLock)
        {
            Console.ForegroundColor = e.Frame.IsJamSynced ? ConsoleColor.Yellow : ConsoleColor.Green;

            string jamIndicator = e.Frame.IsJamSynced ? " [JAM]" : "";
            string dfIndicator = e.Frame.DropFrame ? " DF" : "";

            Console.Write($"\rTC: {e.Frame}  ");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write($"@ {e.Frame.Fps:F2}fps{dfIndicator}  ");
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write($"Conf: {e.Frame.Confidence,3}%{jamIndicator}  ");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write($"#{_timecodeCount}     ");

            Console.ResetColor();
        }
    }

    private static void OnHealth(object? sender, HealthEventArgs e)
    {
        var now = DateTime.UtcNow;
        if (now - _lastHealthDisplay < HealthDisplayInterval)
        {
            return;
        }
        _lastHealthDisplay = now;

        // Only show health updates when signal state changes or periodically
        if (!e.Health.SignalPresent || e.Health.IsJamSyncing)
        {
            lock (ConsoleLock)
            {
                Console.WriteLine();

                if (!e.Health.SignalPresent && !e.Health.IsJamSyncing)
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"SIGNAL LOST | Level: {e.Health.SignalLevelDb:F1}dB | Dropouts: {e.Health.DropoutCount}");
                }
                else if (e.Health.IsJamSyncing)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"JAM SYNC | Level: {e.Health.SignalLevelDb:F1}dB | Hold remaining: {(int)_provider!.CurrentHealth.TimeSinceLastGoodFrame.TotalMilliseconds}ms");
                }

                Console.ResetColor();
            }
        }
    }

    private static void OnStateChanged(object? sender, StateChangedEventArgs e)
    {
        lock (ConsoleLock)
        {
            Console.WriteLine();

            switch (e.NewState)
            {
                case ProviderState.Running:
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine(">> Provider running - waiting for LTC signal...");
                    break;

                case ProviderState.Error:
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($">> ERROR: {e.ErrorMessage}");
                    break;

                case ProviderState.Stopped:
                    Console.ForegroundColor = ConsoleColor.Gray;
                    Console.WriteLine(">> Provider stopped");
                    break;
            }

            Console.ResetColor();
        }
    }

    private static void OnLog(object? sender, LogEventArgs e)
    {
        if (!_verbose && e.Level == LogLevel.Debug)
        {
            return;
        }

        lock (ConsoleLock)
        {
            var color = e.Level switch
            {
                LogLevel.Error => ConsoleColor.Red,
                LogLevel.Warning => ConsoleColor.Yellow,
                LogLevel.Info => ConsoleColor.Cyan,
                LogLevel.Debug => ConsoleColor.DarkGray,
                _ => ConsoleColor.White
            };

            Console.ForegroundColor = color;
            Console.WriteLine($"\n[{e.Level}] {e.Message}");
            Console.ResetColor();
        }
    }
}
