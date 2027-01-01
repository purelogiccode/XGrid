using System;
using System.Globalization;
using System.Threading;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Testing;

namespace XGrid.Cli;

/// <summary>
/// Implements <c>xgrid test</c> for scripted headless render tests and
/// <c>xgrid record</c> for headless gameplay-proof recordings.
/// </summary>
internal static class TestCommand
{
    internal static int Run(string[] args)
    {
        return RunCommand(args, recording: false);
    }

    internal static int RunRecord(string[] args)
    {
        return RunCommand(args, recording: true);
    }

    private static int RunCommand(string[] args, bool recording)
    {
        var request = new TestRunRequest
        {
            Scenario = recording
                ? TestRunRequest.GameplayProofScenario
                : TestRunRequest.RenderSmokeScenario,
            RequireRecording = recording,
        };
        if (args.Length == 1)
        {
            PrintUsage(recording);
            return 0;
        }

        for (int index = 1; index < args.Length; index++)
        {
            string argument = args[index];
            string name = argument;
            string? inline = null;
            int equals = argument.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                name = argument[..equals];
                inline = argument[(equals + 1)..];
            }

            string lower = name.ToLowerInvariant();
            if (lower is "--help" or "-h")
            {
                PrintUsage(recording);
                return 0;
            }

            if (string.Equals(lower, "--resume", StringComparison.Ordinal))
            {
                request.Resume = true;
                continue;
            }

            if (string.Equals(lower, "--rerun-failed", StringComparison.Ordinal))
            {
                request.RerunFailed = true;
                continue;
            }

            if (string.Equals(lower, "--fail-fast", StringComparison.Ordinal))
            {
                request.FailFast = true;
                continue;
            }

            if (string.Equals(lower, "--keep-scratch", StringComparison.Ordinal))
            {
                request.KeepScratch = true;
                continue;
            }

            if (string.Equals(lower, "--no-dashboard", StringComparison.Ordinal))
            {
                request.SkipDashboardBaseline = true;
                continue;
            }

            if (string.Equals(lower, "--no-html", StringComparison.Ordinal))
            {
                request.NoHtml = true;
                continue;
            }

            if (!TryTakeValue(args, ref index, name, inline, out string value, out int code))
            {
                return code;
            }

            switch (lower)
            {
                case "--out":
                    request.OutputDirectory = value;
                    break;
                case "--disc":
                    request.Discs.Add(value);
                    break;
                case "--folder":
                    request.Folders.Add(value);
                    break;
                case "--list":
                    request.Lists.Add(value);
                    break;
                case "--scenario":
                    request.Scenario = value;
                    break;
                case "--core":
                    request.CorePath = value;
                    break;
                case "--data-dir":
                    request.DataDirectory = value;
                    break;
                case "--bios":
                    request.BiosPath = value;
                    break;
                case "--mcpx":
                    request.McpxPath = value;
                    break;
                case "--eeprom":
                    request.EepromPath = value;
                    break;
                case "--hdd":
                    request.HddPath = value;
                    break;
                case "--renderer":
                    request.Renderer = value;
                    break;
                case "--filtering":
                    request.Filtering = value;
                    break;
                case "--filter":
                    request.PresentationFilter = value;
                    break;
                case "--audio":
                    request.AudioBackend = value;
                    break;
                case "--audio-device":
                    request.AudioDevice = value;
                    break;
                case "--scale":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int scale))
                    {
                        return BadValue("--scale", value);
                    }

                    request.SurfaceScale = scale;
                    break;
                case "--seconds":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                    {
                        return BadValue("--seconds", value);
                    }

                    request.MaxSeconds = seconds;
                    break;
                case "--dashboard-distance":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int distance))
                    {
                        return BadValue("--dashboard-distance", value);
                    }

                    request.DashboardDistance = distance;
                    break;
                case "--encoder":
                    if (!RecordingEncoders.IsKnown(value))
                    {
                        Console.Error.WriteLine(
                            "xgrid: unknown recording encoder '" + value
                            + "'. Use auto, hardware, software, x264, nvenc, amf, qsv, videotoolbox or av1.");
                        return 2;
                    }

                    request.RecordingEncoder = value;
                    break;
                case "--record-fps":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int recordFps))
                    {
                        return BadValue("--record-fps", value);
                    }

                    request.RecordingFps = recordFps;
                    break;
                case "--record-quality":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int recordQuality))
                    {
                        return BadValue("--record-quality", value);
                    }

                    request.RecordingQuality = recordQuality;
                    break;
                case "--record-start":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double recordStart))
                    {
                        return BadValue("--record-start", value);
                    }

                    request.RecordingStartSeconds = recordStart;
                    break;
                case "--record-seconds":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double recordSeconds))
                    {
                        return BadValue("--record-seconds", value);
                    }

                    request.RecordingDurationSeconds = recordSeconds;
                    break;
                default:
                    Console.Error.WriteLine("xgrid: unknown " + (recording ? "record" : "test") + " option: " + argument);
                    PrintUsage(recording);
                    return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            Console.Error.WriteLine("xgrid: --out <directory> is required.");
            return 2;
        }

        if (request.Discs.Count == 0 && request.Folders.Count == 0 && request.Lists.Count == 0)
        {
            Console.Error.WriteLine("xgrid: pass at least one --disc, --folder or --list.");
            return 2;
        }

        // Keep automated runs offline and free of bug-report traffic.
        Environment.SetEnvironmentVariable("XGRID_DISABLE_STATISTICS", "1");
        Environment.SetEnvironmentVariable("XGRID_DISABLE_UPDATE_CHECK", "1");
        Environment.SetEnvironmentVariable("XGRID_DISABLE_BUG_REPORTS", "1");

        var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            if (!cancellation.IsCancellationRequested)
            {
                Console.Error.WriteLine("xgrid: stopping the current core...");
                cancellation.Cancel();
            }
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            return RenderTestBatchRunner.Run(
                request,
                static line => Console.WriteLine("xgrid: " + line),
                cancellation.Token);
        }
        catch (TestConfigurationException exception)
        {
            Log.Warning("Test configuration rejected: {Message}", exception.Message);
            Console.Error.WriteLine("xgrid: " + exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "The render test batch failed unexpectedly");
            Console.Error.WriteLine("xgrid: fatal error: " + exception.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static bool TryTakeValue(
        string[] args,
        ref int index,
        string name,
        string? inline,
        out string value,
        out int exitCode)
    {
        if (inline is not null)
        {
            value = inline;
            exitCode = 0;
            return true;
        }

        if (index + 1 >= args.Length)
        {
            Console.Error.WriteLine($"xgrid: {name} needs a value.");
            value = string.Empty;
            exitCode = 2;
            return false;
        }

        index++;
        value = args[index];
        exitCode = 0;
        return true;
    }

    private static int BadValue(string name, string value)
    {
        Console.Error.WriteLine($"xgrid: {name} needs a number, not '{value}'.");
        return 2;
    }

    private static void PrintUsage(bool recording)
    {
        if (recording)
        {
            Console.WriteLine("Usage: XGrid.Cli record --out <directory> (--disc <path> | --folder <dir> | --list <file>)... [options]");
            Console.WriteLine();
            Console.WriteLine("Records gameplay proof videos through the core's own recorder while the");
            Console.WriteLine("console runs headlessly (no Avalonia window and no visible game window).");
            Console.WriteLine("The core encodes the video; this command only sends the path and settings.");
            Console.WriteLine("Outputs report.json, report.html, proofs.md, youtube.json, videos/ and titles/.");
            Console.WriteLine();
        }
        else
        {
            Console.WriteLine("Usage: XGrid.Cli test --out <directory> (--disc <path> | --folder <dir> | --list <file>)... [options]");
            Console.WriteLine();
            Console.WriteLine("Runs scripted headless render tests through the native core. No Avalonia window");
            Console.WriteLine("or game window is shown; screenshots are written by the core and reports land");
            Console.WriteLine("in the output directory.");
            Console.WriteLine();
        }

        Console.WriteLine("Inputs:");
        Console.WriteLine(recording
            ? "  --disc <path>              Record one disc image (repeatable)."
            : "  --disc <path>              Test one disc image (repeatable).");
        Console.WriteLine("  --folder <dir>             Recursively find Xbox disc images (repeatable).");
        Console.WriteLine("  --list <file>              Read disc image paths from a text file, one per line.");
        Console.WriteLine(recording
            ? "  --out <dir>                Output folder for report.json, report.html, proofs.md, videos/ and titles/."
            : "  --out <dir>                Output folder for report.json, report.html, titles/ and dashboard/.");
        Console.WriteLine(recording
            ? "  --scenario <name|file>     Built-in gameplay-proof (default) or a JSON scenario file with a recording section."
            : "  --scenario <name|file>     Built-in render-smoke (default), gameplay-proof or a JSON scenario file.");
        Console.WriteLine();
        Console.WriteLine("Batch:");
        Console.WriteLine("  --resume                   Reuse completed results from an existing report.json.");
        Console.WriteLine("  --rerun-failed             With --resume, retry titles that failed before.");
        Console.WriteLine("  --fail-fast                Stop after the first failed title.");
        Console.WriteLine("  --keep-scratch             Keep per-attempt scratch HDD/EEPROM folders.");
        Console.WriteLine("  --no-dashboard             Skip the dashboard baseline comparison.");
        Console.WriteLine("  --no-html                  Skip report.html.");
        Console.WriteLine("  --dashboard-distance <n>   Dashboard dHash Hamming distance 0-64 (default 8).");
        Console.WriteLine();
        Console.WriteLine("Recording:");
        Console.WriteLine("  --encoder <preference>     auto, hardware, software, x264, nvenc, amf, qsv, videotoolbox or av1.");
        Console.WriteLine("  --record-fps <1-120>       Recording frame rate (default from the scenario: 60).");
        Console.WriteLine("  --record-quality <1-100>   Recording quality (default from the scenario: 80).");
        Console.WriteLine("  --record-start <seconds>   Recording start time (default from the scenario: 18).");
        Console.WriteLine("  --record-seconds <n>       Recording duration in seconds (default from the scenario: 27).");
        Console.WriteLine();
        Console.WriteLine("Core and firmware:");
        Console.WriteLine("  --core <path>              Emulator binary; otherwise settings.json / XGRID_CORE / core/dist.");
        Console.WriteLine("  --data-dir <dir>           Shell data folder to read saved firmware paths (settings.json).");
        Console.WriteLine("  --bios <path> --mcpx <path> --eeprom <path> --hdd <path>");
        Console.WriteLine("                             Override firmware and hard-disk images for this batch.");
        Console.WriteLine();
        Console.WriteLine("Graphics and limits:");
        Console.WriteLine("  --renderer <AUTO|OPENGL|VULKAN|NULL>");
        Console.WriteLine("  --scale <1-8>              Internal surface scale.");
        Console.WriteLine("  --filtering <linear|nearest> Core texture filtering.");
        Console.WriteLine("  --filter <mode>            Presentation filter.");
        Console.WriteLine("  --audio <backend>          Audio backend; tests default to none.");
        Console.WriteLine("  --audio-device <id>        Backend-specific audio device.");
        Console.WriteLine("  --seconds <n>              Longest wall-clock time for one attempt.");
        Console.WriteLine();
        Console.WriteLine("For Core2 pass --renderer VULKAN; Core2 writes MJPEG AVI and the primary core writes H.264 MP4 when x264 is built in.");
        Console.WriteLine("Exit codes: 0 all passed, 1 one or more titles failed or the run was canceled, 2 invalid configuration.");
        Console.WriteLine(recording
            ? "The built-in gameplay-proof scenario records from 18s to 45s and captures at 47s and 49s."
            : "The built-in render-smoke scenario captures at 20s and 30s, then retries at 45s/60s when needed.");
    }
}
