using System;
using System.Globalization;
using System.Threading;
using Serilog;
using XGrid.Testing;

namespace XGrid.Cli;

/// <summary>Implements <c>xgrid test</c> for scripted headless render tests.</summary>
internal static class TestCommand
{
    internal static int Run(string[] args)
    {
        var request = new TestRunRequest();
        if (args.Length == 1)
        {
            PrintUsage();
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
                PrintUsage();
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
                default:
                    Console.Error.WriteLine("xgrid: unknown test option: " + argument);
                    PrintUsage();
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

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: XGrid.Cli test --out <directory> (--disc <path> | --folder <dir> | --list <file>)... [options]");
        Console.WriteLine();
        Console.WriteLine("Runs scripted headless render tests through the native core. No Avalonia window");
        Console.WriteLine("or game window is shown; screenshots are written by the core and reports land");
        Console.WriteLine("in the output directory.");
        Console.WriteLine();
        Console.WriteLine("Inputs:");
        Console.WriteLine("  --disc <path>              Test one disc image (repeatable).");
        Console.WriteLine("  --folder <dir>             Recursively find Xbox disc images (repeatable).");
        Console.WriteLine("  --list <file>              Read disc image paths from a text file, one per line.");
        Console.WriteLine("  --out <dir>                Output folder for report.json, report.html, titles/ and dashboard/.");
        Console.WriteLine("  --scenario <name|file>     Built-in render-smoke (default) or a JSON scenario file.");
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
        Console.WriteLine("Exit codes: 0 all passed, 1 one or more titles failed or the run was canceled, 2 invalid configuration.");
        Console.WriteLine("The built-in render-smoke scenario captures at 20s and 30s, then retries at 45s/60s when needed.");
    }
}
