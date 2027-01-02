using System;
using System.Globalization;
using System.Threading;
using Serilog;
using XGrid.Testing;

namespace XGrid.Cli;

/// <summary>
/// Implements <c>xgrid core-select</c>: benchmarks each supplied title on the
/// primary core and Core2, chooses the better core from guest FPS and late
/// presentations, and optionally writes the per-title Core override.
/// </summary>
internal static class CoreSelectCommand
{
    internal static int Run(string[] args)
    {
        var options = new CoreSelectOptions();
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
                options.Resume = true;
                continue;
            }

            if (string.Equals(lower, "--keep-scratch", StringComparison.Ordinal))
            {
                options.KeepScratch = true;
                continue;
            }

            if (string.Equals(lower, "--apply", StringComparison.Ordinal))
            {
                options.Apply = true;
                continue;
            }

            if (string.Equals(lower, "--overwrite", StringComparison.Ordinal))
            {
                options.Overwrite = true;
                continue;
            }

            if (!TryTakeValue(args, ref index, name, inline, out string value, out int code))
            {
                return code;
            }

            switch (lower)
            {
                case "--out":
                    options.OutputDirectory = value;
                    break;
                case "--disc":
                    options.Discs.Add(value);
                    break;
                case "--folder":
                    options.Folders.Add(value);
                    break;
                case "--list":
                    options.Lists.Add(value);
                    break;
                case "--data-dir":
                    options.DataDirectory = value;
                    break;
                case "--core1":
                    options.PrimaryCorePath = value;
                    break;
                case "--core2":
                    options.SecondaryCorePath = value;
                    break;
                case "--bios":
                    options.BiosPath = value;
                    break;
                case "--mcpx":
                    options.McpxPath = value;
                    break;
                case "--eeprom":
                    options.EepromPath = value;
                    break;
                case "--hdd":
                    options.HddPath = value;
                    break;
                case "--renderer":
                    options.Renderer = value;
                    break;
                case "--scale":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int scale))
                    {
                        return BadValue("--scale", value);
                    }

                    options.SurfaceScale = scale;
                    break;
                case "--filtering":
                    options.Filtering = value;
                    break;
                case "--filter":
                    options.PresentationFilter = value;
                    break;
                case "--warmup":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double warmup))
                    {
                        return BadValue("--warmup", value);
                    }

                    options.WarmupSeconds = warmup;
                    break;
                case "--seconds":
                case "--measure-seconds":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                    {
                        return BadValue(lower, value);
                    }

                    options.MeasureSeconds = seconds;
                    break;
                case "--min-gain":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain))
                    {
                        return BadValue("--min-gain", value);
                    }

                    options.MinSecondaryGainPercent = gain;
                    break;
                case "--shard-index":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int shardIndex))
                    {
                        return BadValue("--shard-index", value);
                    }

                    options.ShardIndex = shardIndex;
                    break;
                case "--shard-count":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int shardCount))
                    {
                        return BadValue("--shard-count", value);
                    }

                    options.ShardCount = shardCount;
                    break;
                default:
                    Console.Error.WriteLine("xgrid: unknown core-select option: " + argument);
                    PrintUsage();
                    return 2;
            }
        }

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
            return CoreSelectRunner.Run(
                options,
                static line => Console.WriteLine("xgrid: " + line),
                cancellation.Token);
        }
        catch (TestConfigurationException exception)
        {
            Log.Warning("Core-selection configuration rejected: {Message}", exception.Message);
            Console.Error.WriteLine("xgrid: " + exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            Log.Fatal(exception, "The core-selection batch failed unexpectedly");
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
        Console.WriteLine(
            "Usage: XGrid.Cli core-select --out <directory> (--disc <path> | --folder <dir> | --list <file>)... [options]");
        Console.WriteLine();
        Console.WriteLine("Benchmarks each title headlessly on the primary xgrid core and Core2, then picks");
        Console.WriteLine("the better core. A core's score is guestFps / (1 + hitchRatio), where hitchRatio");
        Console.WriteLine("is max(0, presented-frame cadence p99 / p50 - 1) from the core's own rolling");
        Console.WriteLine("presentation window. A core that does not produce a valid rendered screenshot");
        Console.WriteLine("cannot win. Core2 must beat the primary score by --min-gain percent to switch;");
        Console.WriteLine("ties and near-ties stay on the primary core.");
        Console.WriteLine();
        Console.WriteLine("Inputs and output:");
        Console.WriteLine("  --disc <path>              Benchmark one disc image (repeatable).");
        Console.WriteLine("  --folder <dir>             Recursively find Xbox disc images (repeatable).");
        Console.WriteLine("  --list <file>              Read disc image paths from a text file, one per line.");
        Console.WriteLine("  --out <dir>                Output folder for report.json, titles/<slug>/ screenshots and logs.");
        Console.WriteLine();
        Console.WriteLine("Measurement:");
        Console.WriteLine("  --warmup <seconds>         Boot/title warm-up before measurement (default 20).");
        Console.WriteLine("  --seconds <seconds>        Measured window after warm-up (default 20).");
        Console.WriteLine("  --min-gain <percent>       Core2 must beat primary by this much to switch (default 2).");
        Console.WriteLine("  --renderer <AUTO|OPENGL|VULKAN|NULL>  Renderer for both cores (default AUTO -> Vulkan).");
        Console.WriteLine("  --scale <1-8>              Internal surface scale (default 1).");
        Console.WriteLine("  --filtering <linear|nearest>  Core texture filtering (default nearest).");
        Console.WriteLine("  --filter <mode>            Presentation filter (default nearest).");
        Console.WriteLine();
        Console.WriteLine("Batch:");
        Console.WriteLine("  --resume                   Reuse completed results from report.json while settings match.");
        Console.WriteLine("  --keep-scratch             Keep per-title scratch folders and the shared HDD copy.");
        Console.WriteLine("  --shard-index <n>          Zero-based shard index for splitting a large list across hosts.");
        Console.WriteLine("  --shard-count <n>          Number of shards (default 1).");
        Console.WriteLine();
        Console.WriteLine("Applying per-title defaults:");
        Console.WriteLine("  --apply                    Write the winning core to TitleOverrides in settings.json.");
        Console.WriteLine("  --overwrite                With --apply, replace an existing per-title Core value.");
        Console.WriteLine("                             Without --overwrite an existing Core value is kept.");
        Console.WriteLine();
        Console.WriteLine("Core, firmware and settings:");
        Console.WriteLine("  --core1 <path>             Primary XGridCore binary; otherwise the usual core lookup.");
        Console.WriteLine("  --core2 <path>             Core2 XGridCore2 binary; otherwise XGRID_CORE2 / core/dist/xgrid2.");
        Console.WriteLine("  --data-dir <dir>           Shell data folder for settings.json and firmware paths.");
        Console.WriteLine("  --bios <path> --mcpx <path> --eeprom <path> --hdd <path>");
        Console.WriteLine("                             Override primary firmware and hard-disk images for this batch.");
        Console.WriteLine();
        Console.WriteLine("Outputs report.json, titles/<slug>/primary/{warmup,end}.png, titles/<slug>/secondary/{warmup,end}.png,");
        Console.WriteLine("per-core logs, and the JSON comparison for every title.");
        Console.WriteLine("Exit codes: 0 every title resolved and wrote, 1 unresolved titles/write errors/cancel, 2 invalid configuration.");
    }
}
