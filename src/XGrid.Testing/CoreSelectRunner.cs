using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>
/// Benchmarks each supplied Xbox disc headlessly on the primary core and Core2,
/// selects the better core from guest FPS and cadence hitch ratio, and can
/// write the winning core into each title's per-title Core override.
/// </summary>
public sealed class CoreSelectRunner
{
    /// <summary>Exit code when every title resolved and any requested override write succeeded.</summary>
    public const int Success = 0;

    /// <summary>Exit code when a title could not be resolved, a write failed or the run was canceled.</summary>
    public const int Failure = 1;

    private const int MinimumMeasureSeconds = 1;
    private const int MaximumWindowSeconds = 3600;

    /// <summary>Runs a core-selection batch.</summary>
    /// <param name="options">Parsed command-line options.</param>
    /// <param name="progress">Receives one human-readable progress line at a time, or null.</param>
    /// <param name="cancellationToken">Stops the active core cleanly and keeps a partial report when canceled.</param>
    /// <returns>0 when every title resolved and wrote cleanly, 1 when unresolved titles or write errors remain.</returns>
    /// <exception cref="TestConfigurationException">The configuration, cores, firmware or media inputs are invalid.</exception>
    public static int Run(
        CoreSelectOptions options,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        string outputDirectory = Path.GetFullPath(options.OutputDirectory);
        string dataDirectory = TestStoredSettings.ResolveDataDirectory(options.DataDirectory);
        TestStoredSettings stored = TestStoredSettings.Load(dataDirectory);
        string primaryCore = ResolveCore(options.PrimaryCorePath, XemuPaths.FindCore(), "primary");
        string secondaryCore = ResolveCore(options.SecondaryCorePath, XemuPaths.FindSecondaryCore(), "secondary");
        CoreCapabilities? primaryCapabilities = CoreCapabilities.Read(primaryCore);
        CoreCapabilities? secondaryCapabilities = CoreCapabilities.Read(secondaryCore);
        string? primaryUnsupported = CoreCapabilities.DescribeHeadlessUnsupported(primaryCapabilities);
        if (primaryUnsupported is not null)
        {
            throw new TestConfigurationException(primaryUnsupported);
        }

        string? secondaryUnsupported = CoreCapabilities.DescribeHeadlessUnsupported(secondaryCapabilities);
        if (secondaryUnsupported is not null)
        {
            throw new TestConfigurationException(secondaryUnsupported);
        }

        var firmwareRequest = new TestRunRequest
        {
            DataDirectory = options.DataDirectory,
            CorePath = primaryCore,
            BiosPath = options.BiosPath,
            McpxPath = options.McpxPath,
            EepromPath = options.EepromPath,
            HddPath = options.HddPath,
        };
        TestFirmwareFiles primaryFirmware = TestFirmwareFiles.Resolve(firmwareRequest, stored);
        var secondaryFirmware = new TestFirmwareFiles
        {
            CorePath = secondaryCore,
            BiosPath = primaryFirmware.BiosPath,
            McpxPath = primaryFirmware.McpxPath,
            EepromPath = primaryFirmware.EepromPath,
            HddPath = primaryFirmware.HddPath,
        };
        List<TestMediaFile> mediaFiles = DiscoverMedia(options);
        string reportPath = Path.Combine(outputDirectory, "report.json");
        string settingsPath = Path.Combine(dataDirectory, "settings.json");
        var report = new CoreSelectBatchReport
        {
            GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            XGridVersion = typeof(CoreSelectRunner).Assembly.GetName().Version?.ToString(3) ?? "unknown",
            Renderer = NormalizeRenderer(options.Renderer),
            SurfaceScale = options.SurfaceScale,
            Filtering = options.Filtering.Trim().ToLowerInvariant(),
            PresentationFilter = XemuPresentationFilter.Normalize(options.PresentationFilter),
            WarmupSeconds = options.WarmupSeconds,
            MeasureSeconds = options.MeasureSeconds,
            MinSecondaryGainPercent = options.MinSecondaryGainPercent,
            PrimaryCore = primaryCore,
            PrimaryCoreVersion = primaryCapabilities?.Version,
            PrimaryCoreBuild = primaryCapabilities?.Build,
            SecondaryCore = secondaryCore,
            SecondaryCoreVersion = secondaryCapabilities?.Version,
            SecondaryCoreBuild = secondaryCapabilities?.Build,
            SettingsPath = settingsPath,
            ApplyRequested = options.Apply,
            OverwriteExisting = options.Overwrite,
        };

        Directory.CreateDirectory(outputDirectory);
        Dictionary<string, CoreSelectTitleReport> existingBySlug = LoadResumeResults(options, reportPath, report);
        progress?.Invoke($"output={outputDirectory}");
        progress?.Invoke(
            "primary=" + primaryCore
            + " secondary=" + secondaryCore
            + " renderer=" + report.Renderer
            + " titles=" + mediaFiles.Count.ToString(CultureInfo.InvariantCulture)
            + " warmup=" + options.WarmupSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "s"
            + " measure=" + options.MeasureSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "s"
            + " switch-threshold=" + options.MinSecondaryGainPercent.ToString("0.#", CultureInfo.InvariantCulture) + "%");
        if (options.Apply)
        {
            progress?.Invoke("apply=on settings=" + settingsPath + (options.Overwrite ? " (overwrite existing)" : " (keep existing cores)"));
        }

        string scratchRoot = Path.Combine(outputDirectory, ".scratch");
        string sharedHddPath = primaryCapabilities?.IsXBased == true
            ? string.Empty
            : Path.Combine(scratchRoot, "primary-hdd" + Path.GetExtension(primaryFirmware.HddPath));
        bool sharedHddReady = primaryCapabilities?.IsXBased == true;
        using var probeHost = new MediaServiceHost(primaryCore, Path.Combine(outputDirectory, ".media-service"));
        bool probeAvailable = true;
        string? probeStartupProblem = null;
        var orderedTitles = new List<CoreSelectTitleReport>(mediaFiles.Count);
        for (int index = 0; index < mediaFiles.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                report.Canceled = true;
                break;
            }

            TestMediaFile media = mediaFiles[index];
            if (existingBySlug.TryGetValue(media.Slug, out CoreSelectTitleReport? previous)
                && string.Equals(previous.Disc, media.Path, StringComparison.OrdinalIgnoreCase)
                && previous.Status is "primary" or "secondary" or "unresolved")
            {
                RefreshDecision(previous, options.MinSecondaryGainPercent);
                if (options.Apply
                    && previous.Status is "primary" or "secondary"
                    && !string.IsNullOrWhiteSpace(previous.WinnerCore))
                {
                    ApplyWinner(options, report.SettingsPath, previous);
                }

                orderedTitles.Add(previous);
                progress?.Invoke(
                    $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: skipped (previous result {previous.Status}, core {DisplayCore(previous.WinnerCore)})");
                continue;
            }

            CoreMediaInfo? info = ProbeTitle(probeHost, ref probeAvailable, ref probeStartupProblem, media.Path, out string? probeError);
            string titleName = info is { Ok: true } && !string.IsNullOrWhiteSpace(info.TitleName)
                ? info.TitleName
                : media.FileName;
            uint titleId = info is { Ok: true } ? info.TitleId : 0;
            var title = new CoreSelectTitleReport
            {
                Slug = media.Slug,
                Disc = media.Path,
                FileName = media.FileName,
                TitleId = titleId,
                TitleName = titleName,
                ProbeError = probeError,
                OverrideKey = OverrideKey(titleId, media.Path),
            };
            string titleDirectory = Path.Combine(outputDirectory, "titles", media.Slug);
            try
            {
                if (Directory.Exists(titleDirectory))
                {
                    Directory.Delete(titleDirectory, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or DirectoryNotFoundException)
            {
                // Replacing the previous title evidence is best-effort; files are overwritten below.
            }

            _ = Directory.CreateDirectory(titleDirectory);
            progress?.Invoke(
                $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: measuring primary and Core2 ({media.FileName})");
            if (!sharedHddReady)
            {
                EnsureSharedHdd(primaryFirmware.HddPath, sharedHddPath, progress);
                sharedHddReady = true;
            }

            title.Primary = RunCore(
                options,
                stored,
                media,
                info,
                "primary",
                CoreCapabilities.CoreXGrid,
                primaryCore,
                primaryCapabilities,
                primaryFirmware,
                sharedHddPath,
                outputDirectory,
                titleDirectory,
                progress,
                cancellationToken);
            progress?.Invoke(
                $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: primary {FormatRun(title.Primary)}");

            if (!cancellationToken.IsCancellationRequested)
            {
                title.Secondary = RunCore(
                    options,
                    stored,
                    media,
                    info,
                    "secondary",
                    CoreCapabilities.CoreXBased,
                    secondaryCore,
                    secondaryCapabilities,
                    secondaryFirmware,
                    sharedHddPath,
                    outputDirectory,
                    titleDirectory,
                    progress,
                    cancellationToken);
                progress?.Invoke(
                    $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: Core2 {FormatRun(title.Secondary)}");
            }

            if (title.Primary is null || title.Secondary is null)
            {
                title.Status = "canceled";
                title.Reason = "Canceled before both cores completed.";
                report.Canceled = true;
            }
            else
            {
                CoreSelectDecision decision = CoreSelectDecider.Decide(
                    title.Primary,
                    title.Secondary,
                    options.MinSecondaryGainPercent);
                title.Status = decision.Status;
                title.WinnerCore = decision.WinnerCore ?? string.Empty;
                title.Reason = decision.Reason;
                if (string.Equals(decision.Status, "unresolved", StringComparison.Ordinal))
                {
                    title.Error = JoinErrors(title.Primary.Error, title.Secondary.Error);
                }

                if (options.Apply
                    && !string.IsNullOrWhiteSpace(title.WinnerCore)
                    && !cancellationToken.IsCancellationRequested)
                {
                    ApplyWinner(options, report.SettingsPath, title);
                }
                else if (!options.Apply)
                {
                    title.ApplyStatus = "not-requested";
                }
                else if (string.IsNullOrWhiteSpace(title.WinnerCore))
                {
                    title.ApplyStatus = "skipped";
                }
            }

            title.Seconds = (title.Primary?.Seconds ?? 0) + (title.Secondary?.Seconds ?? 0);
            orderedTitles.Add(title);
            report.Titles = [.. orderedTitles];
            report.GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            UpdateTotals(report);
            CoreSelectReportStore.WriteJson(reportPath, report);
            progress?.Invoke(
                $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: {title.Status} core={DisplayCore(title.WinnerCore)} | {title.Reason}"
                + FormatApply(title));

            if (report.Canceled)
            {
                break;
            }
        }

        report.Titles = orderedTitles;
        report.Canceled |= cancellationToken.IsCancellationRequested;
        report.GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        UpdateTotals(report);
        CoreSelectReportStore.WriteJson(reportPath, report);
        if (!options.KeepScratch)
        {
            DeleteScratch(scratchRoot);
        }

        progress?.Invoke(
            "summary total=" + report.Totals.Total.ToString(CultureInfo.InvariantCulture)
            + " primary=" + report.Totals.PrimaryWins.ToString(CultureInfo.InvariantCulture)
            + " secondary=" + report.Totals.SecondaryWins.ToString(CultureInfo.InvariantCulture)
            + " unresolved=" + report.Totals.Unresolved.ToString(CultureInfo.InvariantCulture)
            + " applied=" + report.Totals.Applied.ToString(CultureInfo.InvariantCulture)
            + " keptExisting=" + report.Totals.KeptExisting.ToString(CultureInfo.InvariantCulture)
            + " applyErrors=" + report.Totals.ApplyErrors.ToString(CultureInfo.InvariantCulture)
            + (report.Canceled ? " canceled=true" : string.Empty));
        progress?.Invoke("report=" + reportPath);
        if (options.Apply)
        {
            progress?.Invoke("settings=" + report.SettingsPath);
        }

        return report.Canceled || report.Totals.Unresolved > 0 || report.Totals.ApplyErrors > 0
            ? Failure
            : Success;
    }

    internal static string OverrideKey(uint titleId, string discPath)
    {
        return titleId != 0
            ? "title:" + titleId.ToString("X8", CultureInfo.InvariantCulture)
            : Path.GetFullPath(discPath);
    }

    internal static bool SettingsMatch(CoreSelectBatchReport? previous, CoreSelectBatchReport current)
    {
        return previous is not null
               && string.Equals(previous.Renderer, current.Renderer, StringComparison.OrdinalIgnoreCase)
               && previous.SurfaceScale == current.SurfaceScale
               && string.Equals(previous.Filtering, current.Filtering, StringComparison.OrdinalIgnoreCase)
               && string.Equals(previous.PresentationFilter, current.PresentationFilter, StringComparison.OrdinalIgnoreCase)
               && Math.Abs(previous.WarmupSeconds - current.WarmupSeconds) < 0.001
               && Math.Abs(previous.MeasureSeconds - current.MeasureSeconds) < 0.001
               && Math.Abs(previous.MinSecondaryGainPercent - current.MinSecondaryGainPercent) < 0.001
               && string.Equals(previous.PrimaryCore, current.PrimaryCore, StringComparison.OrdinalIgnoreCase)
               && string.Equals(previous.PrimaryCoreVersion, current.PrimaryCoreVersion, StringComparison.Ordinal)
               && string.Equals(previous.PrimaryCoreBuild, current.PrimaryCoreBuild, StringComparison.Ordinal)
               && string.Equals(previous.SecondaryCore, current.SecondaryCore, StringComparison.OrdinalIgnoreCase)
               && string.Equals(previous.SecondaryCoreVersion, current.SecondaryCoreVersion, StringComparison.Ordinal)
               && string.Equals(previous.SecondaryCoreBuild, current.SecondaryCoreBuild, StringComparison.Ordinal);
    }

    private static CoreMediaInfo? ProbeTitle(
        MediaServiceHost probeHost,
        ref bool probeAvailable,
        ref string? probeStartupProblem,
        string path,
        out string? error)
    {
        error = null;
        if (!probeAvailable)
        {
            error = probeStartupProblem ?? "The media probe is unavailable.";
            return null;
        }

        if (probeHost.TryProbe(path, out CoreMediaInfo? info, out string problem))
        {
            return info;
        }

        error = problem;
        if (!probeHost.IsStarted)
        {
            probeAvailable = false;
            probeStartupProblem = problem;
        }

        return null;
    }

    private static CoreSelectRunReport RunCore(
        CoreSelectOptions options,
        TestStoredSettings stored,
        TestMediaFile media,
        CoreMediaInfo? info,
        string attemptLabel,
        string coreId,
        string corePath,
        CoreCapabilities? capabilities,
        TestFirmwareFiles firmware,
        string sharedHddPath,
        string outputDirectory,
        string titleDirectory,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        string scratchRoot = Path.Combine(outputDirectory, ".scratch", attemptLabel);
        string effectiveHddPath = capabilities?.IsXBased == true ? string.Empty : sharedHddPath;
        using TestScratch scratch = TestScratch.CreateWithSharedHdd(
            scratchRoot,
            media.Slug + "-" + attemptLabel,
            firmware.EepromPath,
            effectiveHddPath,
            options.KeepScratch);
        XemuLaunchSettings launch;
        try
        {
            var scenario = new TestScenario
            {
                Name = "core-select",
                Description = "Automatic core-selection measurement.",
                Renderer = options.Renderer,
                SurfaceScale = options.SurfaceScale,
                Filtering = options.Filtering,
                PresentationFilter = options.PresentationFilter,
                Audio = "none",
                StartupSize = "640x480",
                MaxSeconds = options.WarmupSeconds + options.MeasureSeconds + 120,
                RequireRendered = false,
            };
            var request = new TestRunRequest { CorePath = corePath, DataDirectory = options.DataDirectory };
            launch = TestLaunchPlanner.Build(
                request,
                stored,
                firmware,
                scratch,
                scenario,
                media.Path,
                info,
                Path.Combine(outputDirectory, "shader-cache", media.Slug + "-" + attemptLabel));
            launch = launch with
            {
                FrameRateLimit = -1,
                FrameSkip = true,
                InputSinkName = XemuInputSink.IsSupported ? XemuInputSink.CreateName() : string.Empty,
            };
        }
        catch (TestConfigurationException exception)
        {
            return new CoreSelectRunReport
            {
                Core = coreId,
                CorePath = corePath,
                CoreVersion = capabilities?.Version,
                CoreBuild = capabilities?.Build,
                Status = "configuration",
                Stop = "configuration",
                Error = exception.Message,
            };
        }

        IReadOnlyList<string> errors = launch.Validate();
        if (errors.Count > 0)
        {
            return new CoreSelectRunReport
            {
                Core = coreId,
                CorePath = corePath,
                CoreVersion = capabilities?.Version,
                CoreBuild = capabilities?.Build,
                Status = "configuration",
                Stop = "configuration",
                Error = string.Join("; ", errors),
            };
        }

        string captureDirectory = Path.Combine(titleDirectory, attemptLabel);
        string relativeCaptureDirectory = "titles/" + media.Slug + "/" + attemptLabel;
        CoreSelectRunReport report = CoreSelectAttemptRunner.Run(
            launch,
            options,
            coreId,
            capabilities,
            captureDirectory,
            relativeCaptureDirectory,
            cancellationToken);
        string logSource = Path.Combine(scratch.WorkDirectory, "xgrid.log");
        if (File.Exists(logSource))
        {
            try
            {
                File.Copy(logSource, Path.Combine(titleDirectory, attemptLabel + ".log"), overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                progress?.Invoke("could not copy the " + attemptLabel + " core log: " + exception.Message);
            }
        }

        return report;
    }

    private static void RefreshDecision(CoreSelectTitleReport title, double minSecondaryGainPercent)
    {
        if (title.Primary is not null)
        {
            title.Primary.Score = CoreSelectDecider.ComputeScore(
                title.Primary.GuestFps,
                title.Primary.HitchRatio);
        }

        if (title.Secondary is not null)
        {
            title.Secondary.Score = CoreSelectDecider.ComputeScore(
                title.Secondary.GuestFps,
                title.Secondary.HitchRatio);
        }

        if (title.Primary is null || title.Secondary is null)
        {
            return;
        }

        CoreSelectDecision decision = CoreSelectDecider.Decide(
            title.Primary,
            title.Secondary,
            minSecondaryGainPercent);
        title.Status = decision.Status;
        title.WinnerCore = decision.WinnerCore ?? string.Empty;
        title.Reason = decision.Reason;
        title.Error = string.Equals(decision.Status, "unresolved", StringComparison.Ordinal)
            ? JoinErrors(title.Primary.Error, title.Secondary.Error)
            : null;
    }

    private static void ApplyWinner(CoreSelectOptions options, string settingsPath, CoreSelectTitleReport title)
    {
        CoreSelectApplyResult result = CoreSelectSettingsWriter.Apply(
            settingsPath,
            title.OverrideKey,
            title.WinnerCore,
            options.Overwrite);
        title.ApplyStatus = result.Status;
        title.PreviousCore = result.PreviousCore;
        title.ApplyError = result.Error;
    }

    private static void ValidateOptions(CoreSelectOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            throw new TestConfigurationException("--out <directory> is required.");
        }

        if (options.Discs.Count == 0 && options.Folders.Count == 0 && options.Lists.Count == 0)
        {
            throw new TestConfigurationException("Pass at least one --disc, --folder or --list.");
        }

        if (double.IsNaN(options.WarmupSeconds)
            || double.IsInfinity(options.WarmupSeconds)
            || options.WarmupSeconds is < 0 or > MaximumWindowSeconds)
        {
            throw new TestConfigurationException("The warm-up time must be between 0 and 3600 seconds.");
        }

        if (double.IsNaN(options.MeasureSeconds)
            || double.IsInfinity(options.MeasureSeconds)
            || options.MeasureSeconds is < MinimumMeasureSeconds or > MaximumWindowSeconds)
        {
            throw new TestConfigurationException("The measured window must be between 1 and 3600 seconds.");
        }

        if (double.IsNaN(options.MinSecondaryGainPercent)
            || double.IsInfinity(options.MinSecondaryGainPercent)
            || options.MinSecondaryGainPercent is < 0 or > 1000)
        {
            throw new TestConfigurationException("The Core2 switch threshold must be between 0 and 1000 percent.");
        }

        _ = NormalizeRenderer(options.Renderer);
        if (options.SurfaceScale is < 1 or > 8)
        {
            throw new TestConfigurationException("The surface scale must be between 1 and 8.");
        }

        string filtering = options.Filtering.Trim().ToLowerInvariant();
        if (filtering is not ("linear" or "nearest"))
        {
            throw new TestConfigurationException("The texture filtering must be 'linear' or 'nearest'.");
        }

        if (XemuPresentationFilter.ToCoreValue(options.PresentationFilter) < 0)
        {
            throw new TestConfigurationException(
                "The presentation filter '" + options.PresentationFilter + "' is not known.");
        }

        if (options.ShardCount < 1 || options.ShardCount > 1000)
        {
            throw new TestConfigurationException("The shard count must be between 1 and 1000.");
        }

        if (options.ShardIndex < 0 || options.ShardIndex >= options.ShardCount)
        {
            throw new TestConfigurationException("The shard index must be from 0 to shardCount - 1.");
        }
    }

    private static string NormalizeRenderer(string? renderer)
    {
        string key = (renderer ?? string.Empty).Trim().ToUpperInvariant();
        if (key is CoreCapabilities.RendererAuto
            or CoreCapabilities.RendererOpenGl
            or CoreCapabilities.RendererVulkan
            or CoreCapabilities.RendererNull)
        {
            return key;
        }

        throw new TestConfigurationException(
            "The renderer '" + renderer + "' is not AUTO, OPENGL, VULKAN or NULL.");
    }

    private static string ResolveCore(string? explicitPath, string? foundPath, string label)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(explicitPath.Trim());
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException)
            {
                throw new TestConfigurationException(
                    "The " + label + " core path is not valid: " + exception.Message,
                    exception);
            }

            if (!File.Exists(fullPath))
            {
                throw new TestConfigurationException(
                    "The " + label + " core binary was not found: " + fullPath);
            }

            return fullPath;
        }

        if (string.IsNullOrWhiteSpace(foundPath))
        {
            throw new TestConfigurationException(
                "The " + label + " core binary was not found. Build it, set it in Settings or pass "
                + (string.Equals(label, "primary", StringComparison.Ordinal)
                    ? "--core1 <path>."
                    : "--core2 <path>."));
        }

        return Path.GetFullPath(foundPath);
    }

    private static List<TestMediaFile> DiscoverMedia(CoreSelectOptions options)
    {
        var request = new TestRunRequest();
        foreach (string disc in options.Discs)
        {
            request.Discs.Add(disc);
        }

        foreach (string folder in options.Folders)
        {
            request.Folders.Add(folder);
        }

        foreach (string list in options.Lists)
        {
            request.Lists.Add(list);
        }

        List<TestMediaFile> all = TestMediaDiscovery.Discover(request);
        if (options.ShardCount == 1)
        {
            return all;
        }

        var shard = new List<TestMediaFile>();
        for (int index = options.ShardIndex; index < all.Count; index += options.ShardCount)
        {
            shard.Add(all[index]);
        }

        if (shard.Count == 0)
        {
            throw new TestConfigurationException(
                "No media matched shard " + options.ShardIndex + " of " + options.ShardCount + ".");
        }

        return shard;
    }

    private static Dictionary<string, CoreSelectTitleReport> LoadResumeResults(
        CoreSelectOptions options,
        string reportPath,
        CoreSelectBatchReport current)
    {
        var results = new Dictionary<string, CoreSelectTitleReport>(StringComparer.OrdinalIgnoreCase);
        if (!options.Resume)
        {
            return results;
        }

        CoreSelectBatchReport? previous = CoreSelectReportStore.TryLoad(reportPath);
        if (previous is null || !SettingsMatch(previous, current))
        {
            return results;
        }

        foreach (CoreSelectTitleReport title in previous.Titles)
        {
            if (!string.IsNullOrWhiteSpace(title.Slug))
            {
                results[title.Slug] = title;
            }
        }

        return results;
    }

    private static void EnsureSharedHdd(string source, string destination, Action<string>? progress)
    {
        try
        {
            if (File.Exists(destination)
                && new FileInfo(destination).Length == new FileInfo(source).Length)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                _ = Directory.CreateDirectory(directory);
            }

            progress?.Invoke("copying the shared primary hard-disk image to " + destination + " ...");
            string temporaryPath = destination + ".tmp";
            File.Copy(source, temporaryPath, overwrite: true);
            File.Move(temporaryPath, destination, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            throw new TestConfigurationException(
                "The shared hard-disk image could not be prepared: " + exception.Message,
                exception);
        }
    }

    private static void DeleteScratch(string scratchRoot)
    {
        try
        {
            if (Directory.Exists(scratchRoot))
            {
                Directory.Delete(scratchRoot, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or DirectoryNotFoundException)
        {
            // Best effort; a leftover scratch copy does not affect the report.
        }
    }

    private static void UpdateTotals(CoreSelectBatchReport report)
    {
        var totals = new CoreSelectTotals { Total = report.Titles.Count };
        foreach (CoreSelectTitleReport title in report.Titles)
        {
            switch (title.Status)
            {
                case "primary":
                    totals.PrimaryWins++;
                    break;
                case "secondary":
                    totals.SecondaryWins++;
                    break;
                case "unresolved":
                    totals.Unresolved++;
                    break;
            }

            switch (title.ApplyStatus)
            {
                case "applied":
                case "unchanged":
                    totals.Applied++;
                    break;
                case "kept-existing":
                    totals.KeptExisting++;
                    break;
                case "error":
                    totals.ApplyErrors++;
                    break;
            }
        }

        report.Totals = totals;
    }

    private static string FormatRun(CoreSelectRunReport run)
    {
        return run.Status
               + " guestFps=" + run.GuestFps.ToString("0.0#", CultureInfo.InvariantCulture)
               + " presentedFps=" + run.PresentedFps.ToString("0.0#", CultureInfo.InvariantCulture)
               + " hitch=" + (run.HitchRatio * 100.0).ToString("0.0#", CultureInfo.InvariantCulture) + "%"
               + " score=" + run.Score.ToString("0.0#", CultureInfo.InvariantCulture)
               + (run.Error is { Length: > 0 } error ? " error=" + error : string.Empty);
    }

    private static string FormatApply(CoreSelectTitleReport title)
    {
        if (title.ApplyStatus is "not-requested" or "skipped")
        {
            return string.Empty;
        }

        return " apply=" + title.ApplyStatus
               + (title.PreviousCore is { Length: > 0 } previous ? " previous=" + previous : string.Empty)
               + (title.ApplyError is { Length: > 0 } error ? " applyError=" + error : string.Empty);
    }

    private static string DisplayCore(string? core)
    {
        return core switch
        {
            CoreCapabilities.CoreXGrid => "primary",
            CoreCapabilities.CoreXBased => "Core2",
            _ => "unresolved",
        };
    }

    private static string JoinErrors(string? primary, string? secondary)
    {
        if (string.IsNullOrWhiteSpace(primary))
        {
            return secondary ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(secondary))
        {
            return primary;
        }

        return "primary: " + primary + "; Core2: " + secondary;
    }
}
