using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>
/// Runs scripted headless render tests for one or many Xbox disc images.
/// Every title boots the native core without showing the Avalonia shell or
/// presenting a window, captures core-written screenshots and writes JSON and
/// HTML reports into the output folder.
/// </summary>
public sealed class RenderTestBatchRunner
{
    /// <summary>Exit code when every title passed its scenario checks.</summary>
    public const int Success = 0;

    /// <summary>Exit code when one or more titles failed.</summary>
    public const int TestFailure = 1;

    private static readonly JsonSerializerOptions CacheReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Runs the batch and returns the process exit code.</summary>
    /// <param name="request">Parsed command-line options.</param>
    /// <param name="progress">Receives one human-readable progress line at a time, or null.</param>
    /// <param name="cancellationToken">Stops the current core cleanly and keeps a partial report when canceled.</param>
    /// <returns>0 when every tested title passed, 1 when any title failed or the run was canceled.</returns>
    /// <exception cref="TestConfigurationException">The configuration, scenario or input set is invalid.</exception>
    public static int Run(TestRunRequest request, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            throw new TestConfigurationException("--out <directory> is required.");
        }

        if (request.DashboardDistance is < 0 or > 64)
        {
            throw new TestConfigurationException("--dashboard-distance must be between 0 and 64.");
        }

        TestScenario scenario;
        try
        {
            scenario = TestScenario.Load(request.Scenario).WithOverrides(request);
        }
        catch (ScenarioException exception)
        {
            throw new TestConfigurationException(exception.Message, exception);
        }

        if (request.RequireRecording && scenario.Recording is null)
        {
            throw new TestConfigurationException(
                "The selected scenario does not record video. Use the built-in gameplay-proof scenario "
                + "or a JSON scenario with a recording section.");
        }

        string outputDirectory = Path.GetFullPath(request.OutputDirectory);
        string dataDirectory = TestStoredSettings.ResolveDataDirectory(request.DataDirectory);
        TestStoredSettings stored = TestStoredSettings.Load(dataDirectory);
        TestFirmwareFiles firmware = TestFirmwareFiles.Resolve(request, stored);
        List<TestMediaFile> mediaFiles = TestMediaDiscovery.Discover(request);
        CoreCapabilities? capabilities = CoreCapabilities.Read(firmware.CorePath);
        string reportPath = Path.Combine(outputDirectory, "report.json");
        string htmlPath = Path.Combine(outputDirectory, "report.html");

        Directory.CreateDirectory(outputDirectory);
        var report = new TestBatchReport
        {
            GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            XGridVersion = typeof(RenderTestBatchRunner).Assembly.GetName().Version?.ToString(3) ?? "unknown",
            Core = firmware.CorePath,
            CoreVersion = capabilities?.Version,
            CoreBuild = capabilities?.Build,
            Scenario = scenario.Name,
            ScenarioDescription = scenario.Description,
            ScenarioSettings = scenario,
        };

        string dashboardSignature = DashboardSignature(scenario, stored, firmware, capabilities);
        TestBatchReport? existing = request.Resume ? TestReportStore.TryLoad(reportPath) : null;
        Dictionary<string, TitleTestReport> existingBySlug = new(StringComparer.OrdinalIgnoreCase);
        if (existing is not null
            && string.Equals(existing.Scenario, scenario.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Core, firmware.CorePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.CoreVersion, capabilities?.Version, StringComparison.Ordinal)
            && string.Equals(existing.CoreBuild, capabilities?.Build, StringComparison.Ordinal)
            && ScenarioSettingsEqual(existing.ScenarioSettings, scenario)
            && string.Equals(existing.Dashboard.Signature, dashboardSignature, StringComparison.Ordinal))
        {
            foreach (TitleTestReport title in existing.Titles)
            {
                existingBySlug[title.Slug] = title;
            }
        }

        progress?.Invoke($"output={outputDirectory}");
        progress?.Invoke(
            $"core={firmware.CorePath} scenario={scenario.Name} renderer={scenario.Renderer} "
            + $"scale={scenario.SurfaceScale} filter={scenario.PresentationFilter} titles={mediaFiles.Count}");

        using var probeHost = new MediaServiceHost(firmware.CorePath, Path.Combine(outputDirectory, ".media-service"));
        bool probeAvailable = true;
        string? probeStartupProblem = null;
        string scratchRoot = Path.Combine(outputDirectory, ".scratch");

        report.Dashboard = PrepareDashboardBaseline(
            request,
            stored,
            firmware,
            scenario,
            dashboardSignature,
            outputDirectory,
            scratchRoot,
            progress,
            cancellationToken);
        IReadOnlyList<DashboardBaselineCapture> dashboardCaptures =
            report.Dashboard.Status is "generated" or "cached" ? report.Dashboard.Captures : [];
        TestReportStore.WriteJson(reportPath, report);

        var orderedTitles = new List<TitleTestReport>(mediaFiles.Count);
        for (int index = 0; index < mediaFiles.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                report.Canceled = true;
                break;
            }

            TestMediaFile media = mediaFiles[index];
            if (existingBySlug.TryGetValue(media.Slug, out TitleTestReport? previous)
                && string.Equals(previous.Disc, media.Path, StringComparison.OrdinalIgnoreCase)
                && (previous.Passed || !request.RerunFailed))
            {
                orderedTitles.Add(previous);
                progress?.Invoke(
                    $"[{index + 1}/{mediaFiles.Count}] {media.Slug}: skipped (previous result {previous.Status})");
                continue;
            }

            CoreMediaInfo? info = null;
            string? probeError;
            if (probeAvailable && probeHost is not null)
            {
                if (probeHost.TryProbe(media.Path, out info, out string problem))
                {
                    probeError = null;
                }
                else
                {
                    probeError = problem;
                    if (!probeHost.IsStarted)
                    {
                        probeAvailable = false;
                        probeStartupProblem = problem;
                    }
                }
            }
            else
            {
                probeError = probeStartupProblem ?? "The media probe is unavailable.";
            }

            progress?.Invoke($"[{index + 1}/{mediaFiles.Count}] {media.Slug}: booting {media.FileName}");
            TitleTestReport title = RunTitle(
                request,
                stored,
                firmware,
                scenario,
                media,
                info,
                probeError,
                dashboardCaptures,
                outputDirectory,
                scratchRoot,
                progress,
                cancellationToken);
            orderedTitles.Add(title);
            report.Titles = [.. orderedTitles];
            report.GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            UpdateTotals(report);
            WriteReports(
                outputDirectory,
                reportPath,
                htmlPath,
                request.NoHtml,
                report,
                scenario.Recording is not null);
            progress?.Invoke(
                $"[{index + 1}/{mediaFiles.Count}] {title.Slug}: {title.Status} "
                + $"({title.Attempts.Sum(static attempt => attempt.CapturesCaptured)} captures, "
                + $"{title.Seconds.ToString("0.0", CultureInfo.InvariantCulture)}s)"
                + FormatRecordingSummary(title)
                + (title.Passed ? " PASS" : " FAIL"));

            if (!title.Passed && request.FailFast)
            {
                report.StoppedEarly = true;
                break;
            }
        }

        report.Titles = orderedTitles;
        report.Canceled = cancellationToken.IsCancellationRequested;
        report.GeneratedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        UpdateTotals(report);
        WriteReports(
            outputDirectory,
            reportPath,
            htmlPath,
            request.NoHtml,
            report,
            scenario.Recording is not null);

        progress?.Invoke(
            $"summary total={report.Totals.Total} passed={report.Totals.Passed} failed={report.Totals.Failed} "
            + $"rendered={report.Totals.Rendered} noRender={report.Totals.NoRender} "
            + $"recorded={report.Totals.Recorded}"
            + (report.Canceled ? " canceled=true" : string.Empty));
        progress?.Invoke($"report={reportPath}");
        if (!request.NoHtml)
        {
            progress?.Invoke($"html={htmlPath}");
        }

        if (scenario.Recording is not null)
        {
            progress?.Invoke($"proofs={Path.Combine(outputDirectory, "proofs.md")}");
            progress?.Invoke($"youtube={Path.Combine(outputDirectory, "youtube.json")}");
        }

        return report.Titles.Count > 0 && report.Titles.All(static title => title.Passed) && !report.Canceled
            ? Success
            : TestFailure;
    }

    private static TitleTestReport RunTitle(
        TestRunRequest request,
        TestStoredSettings stored,
        TestFirmwareFiles firmware,
        TestScenario scenario,
        TestMediaFile media,
        CoreMediaInfo? info,
        string? probeError,
        IReadOnlyList<DashboardBaselineCapture> dashboardBaseline,
        string outputDirectory,
        string scratchRoot,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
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
            // Replacing the old title folder is best-effort; files are overwritten below.
        }

        _ = Directory.CreateDirectory(titleDirectory);
        DeleteStaleVideos(Path.Combine(outputDirectory, "videos"), media.Slug);
        string shaderCache = Path.Combine(outputDirectory, "shader-cache", media.Slug);
        var title = new TitleTestReport
        {
            Slug = media.Slug,
            Disc = media.Path,
            FileName = media.FileName,
            TitleId = info?.Ok == true ? info.TitleId : 0,
            TitleName = info?.Ok == true && !string.IsNullOrWhiteSpace(info.TitleName)
                ? info.TitleName
                : media.FileName,
            ProbeError = string.IsNullOrWhiteSpace(probeError) ? null : probeError,
            Renderer = scenario.Renderer,
            SurfaceScale = scenario.SurfaceScale,
            Filtering = scenario.Filtering,
            PresentationFilter = scenario.PresentationFilter,
        };

        string capturesRelative = $"titles/{media.Slug}/captures";
        string capturesDirectory = Path.Combine(titleDirectory, "captures");
        _ = Directory.CreateDirectory(capturesDirectory);

        TestAttemptReport primary = RunAttempt(
            request,
            stored,
            firmware,
            scenario,
            scenario.Captures,
            media.Path,
            info,
            outputDirectory,
            scratchRoot,
            $"{media.Slug}-attempt-1",
            $"titles/{media.Slug}/attempt-1.log",
            titleDirectory,
            capturesRelative,
            shaderCache,
            media.Slug,
            1,
            "primary",
            progress,
            cancellationToken);
        AnalyzeCaptures(primary.Captures, outputDirectory, dashboardBaseline, request.DashboardDistance);
        title.Attempts.Add(primary);

        string primaryStatus = EvaluateAttempt(primary, scenario);
        string status = primaryStatus;
        if (scenario.RequireRendered
            && primaryStatus is "black" or "boot" or "dashboard" or "no-capture"
            && scenario.RetryCaptures.Count > 0
            && primary.Completed
            && primary.Error is null
            && !cancellationToken.IsCancellationRequested)
        {
            progress?.Invoke($"{media.Slug}: retrying with {scenario.RetryCaptures.Count} later captures");
            TestAttemptReport retry = RunAttempt(
                request,
                stored,
                firmware,
                scenario,
                scenario.RetryCaptures,
                media.Path,
                info,
                outputDirectory,
                scratchRoot,
                $"{media.Slug}-attempt-2",
                $"titles/{media.Slug}/attempt-2.log",
                titleDirectory,
                capturesRelative,
                shaderCache,
                media.Slug,
                2,
                "retry",
                progress,
                cancellationToken);
            AnalyzeCaptures(retry.Captures, outputDirectory, dashboardBaseline, request.DashboardDistance);
            title.Attempts.Add(retry);
            if (!retry.Completed || retry.Error is not null || retry.Faulted || retry.ExitCode != 0)
            {
                status = EvaluateAttempt(retry, scenario);
            }
            else
            {
                status = scenario.RequireRendered
                    ? CombineVerdict(title.Attempts.SelectMany(static attempt => attempt.Captures))
                    : primaryStatus;
            }
        }
        else if (scenario.RequireRendered
                 && primaryStatus is "black" or "boot" or "dashboard" or "no-capture")
        {
            status = CombineVerdict(primary.Captures);
        }

        title.Status = status;
        title.Error = title.Attempts
            .Select(static attempt => attempt.Error)
            .FirstOrDefault(static error => !string.IsNullOrWhiteSpace(error));
        title.Seconds = title.Attempts.Sum(static attempt => attempt.Seconds);
        title.Passed = status switch
        {
            "rendered" => scenario.RequireRendered,
            "captured" or "completed" => !scenario.RequireRendered,
            _ => false,
        };
        if (scenario.RequireRendered && string.Equals(status, "rendered", StringComparison.Ordinal))
        {
            title.Passed = title.Attempts.All(static attempt => attempt.Completed && !attempt.Faulted && attempt.Error is null);
        }

        if (scenario.Recording is not null)
        {
            title.Passed = title.Passed
                           && title.Attempts.Any(static attempt =>
                               attempt.Recording is { Verified: true, Error: null });
        }

        uint titleId = title.TitleId;
        if (titleId == 0)
        {
            uint? fromCore = title.Attempts.Select(static attempt => attempt.TitleId).FirstOrDefault(static id => id is > 0);
            if (fromCore is { } id)
            {
                titleId = id;
            }
        }

        title.TitleId = titleId;
        if (titleId != 0 && (info is null || !info.Ok || string.IsNullOrWhiteSpace(info.TitleName)))
        {
            title.TitleName = "Title " + TestReportStore.FormatTitleId(titleId);
        }

        return title;
    }

    private static TestAttemptReport RunAttempt(
        TestRunRequest request,
        TestStoredSettings stored,
        TestFirmwareFiles firmware,
        TestScenario scenario,
        IReadOnlyList<TestCapture> captures,
        string? discPath,
        CoreMediaInfo? media,
        string outputDirectory,
        string scratchRoot,
        string scratchLabel,
        string relativeLogPath,
        string titleDirectory,
        string capturesRelativeDirectory,
        string shaderCacheDirectory,
        string mediaSlug,
        int attemptNumber,
        string kind,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        using TestScratch scratch = TestScratch.Create(
            scratchRoot,
            scratchLabel,
            firmware.EepromPath,
            firmware.HddPath,
            request.KeepScratch);
        XemuLaunchSettings launch = TestLaunchPlanner.Build(
            request,
            stored,
            firmware,
            scratch,
            scenario,
            discPath,
            media,
            shaderCacheDirectory);
        IReadOnlyList<string> errors = launch.Validate();
        if (errors.Count > 0)
        {
            return new TestAttemptReport
            {
                Attempt = attemptNumber,
                Kind = kind,
                Error = string.Join("; ", errors),
                Stop = "configuration",
                CapturesExpected = captures.Count,
            };
        }

        string capturesDirectory = Path.Combine(outputDirectory, capturesRelativeDirectory.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(capturesDirectory);
        TestAttemptReport attempt = TestAttemptRunner.Run(
            launch,
            scenario,
            captures,
            capturesDirectory,
            capturesRelativeDirectory,
            Path.Combine(outputDirectory, "videos"),
            "videos",
            mediaSlug,
            attemptNumber,
            kind,
            cancellationToken,
            progress);
        string logSource = Path.Combine(scratch.WorkDirectory, "xgrid.log");
        if (File.Exists(logSource))
        {
            try
            {
                File.Copy(logSource, Path.Combine(titleDirectory, Path.GetFileName(relativeLogPath)), overwrite: true);
                attempt.Log = relativeLogPath;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                // A missing log copy must not invalidate captured evidence.
            }
        }

        return attempt;
    }

    private static void AnalyzeCaptures(
        IEnumerable<TestCaptureReport> captures,
        string outputDirectory,
        IReadOnlyList<DashboardBaselineCapture> dashboardBaseline,
        int dashboardDistance)
    {
        foreach (TestCaptureReport capture in captures)
        {
            if (!capture.Captured || string.IsNullOrWhiteSpace(capture.Path))
            {
                capture.Status = capture.Error is null ? "no-capture" : "capture-failed";
                capture.Valid = false;
                continue;
            }

            string fullPath = Path.Combine(outputDirectory, capture.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                capture.Status = "no-capture";
                capture.Error ??= "The screenshot file was not found.";
                capture.Valid = false;
                continue;
            }

            ulong? dashboardHash = FindDashboardHash(dashboardBaseline, capture.AtSeconds, capture.AtGuestFrame);
            CaptureImageInfo analysis = ImageAnalyzer.Analyze(fullPath, dashboardHash, dashboardDistance);
            capture.Status = analysis.Ok ? analysis.Status : "unreadable";
            capture.Error = analysis.Ok ? capture.Error : analysis.Error;
            capture.Width = analysis.Ok ? analysis.Width : null;
            capture.Height = analysis.Ok ? analysis.Height : null;
            capture.AverageLuma = analysis.Ok ? analysis.AverageLuma : null;
            capture.BrightFraction = analysis.Ok ? analysis.BrightFraction : null;
            capture.GreenFraction = analysis.Ok ? analysis.GreenFraction : null;
            capture.MaximumLuma = analysis.Ok ? analysis.MaximumLuma : null;
            capture.Hash = analysis.Ok ? analysis.Hash : null;
            capture.HashValue = analysis.HashValue;
            capture.Boot = analysis.Ok ? analysis.Boot : null;
            capture.Dashboard = analysis.Ok ? analysis.Dashboard : null;
            capture.Valid = analysis.Ok && analysis.Valid;
        }
    }

    internal static ulong? FindDashboardHash(
        IReadOnlyList<DashboardBaselineCapture> dashboardBaseline,
        double? atSeconds,
        long? atGuestFrame)
    {
        foreach (DashboardBaselineCapture baseline in dashboardBaseline)
        {
            if (atGuestFrame is { } frame && baseline.AtGuestFrame == frame)
            {
                return baseline.HashValue;
            }

            if (atSeconds is { } seconds && baseline.AtSeconds is { } baselineSeconds
                && Math.Abs(seconds - baselineSeconds) < 0.001)
            {
                return baseline.HashValue;
            }
        }

        return null;
    }

    internal static string EvaluateAttempt(TestAttemptReport attempt, TestScenario scenario)
    {
        if (attempt.Canceled || string.Equals(attempt.Stop, "cancel", StringComparison.Ordinal))
        {
            return "canceled";
        }

        if (string.Equals(attempt.Stop, "recording-failed", StringComparison.Ordinal))
        {
            return "recording-failed";
        }

        if (attempt.Faulted || attempt.ExitCode != 0)
        {
            return string.Equals(attempt.Stop, "duration", StringComparison.Ordinal) ? "timeout" : "core-error";
        }

        if (attempt.Recording is { Error: not null })
        {
            return "recording-failed";
        }

        if (attempt.Error is not null)
        {
            return string.Equals(attempt.Stop, "duration", StringComparison.Ordinal) ? "timeout" : "core-error";
        }

        if (!attempt.Completed)
        {
            return attempt.Stop is "duration" or "guest-frames" ? "timeout" : "core-error";
        }

        if (scenario.Recording is not null && attempt.Recording is not { Verified: true })
        {
            return "recording-failed";
        }

        if (!scenario.RequireRendered)
        {
            return attempt.CapturesCaptured > 0 || attempt.CapturesExpected == 0 ? "captured" : "no-capture";
        }

        return CombineVerdict(attempt.Captures);
    }

    internal static string CombineVerdict(IEnumerable<TestCaptureReport> captures)
    {
        List<TestCaptureReport> items = [.. captures];
        if (items.Count == 0)
        {
            return "no-capture";
        }

        if (items.Any(static capture => string.Equals(capture.Status, "rendered", StringComparison.Ordinal)))
        {
            return "rendered";
        }

        if (items.Any(static capture => string.Equals(capture.Status, "dashboard", StringComparison.Ordinal)))
        {
            return "dashboard";
        }

        if (items.Any(static capture => string.Equals(capture.Status, "boot", StringComparison.Ordinal)))
        {
            return "boot";
        }

        if (items.Any(static capture => string.Equals(capture.Status, "black", StringComparison.Ordinal)))
        {
            return "black";
        }

        return "no-capture";
    }

    private static DashboardBaselineReport PrepareDashboardBaseline(
        TestRunRequest request,
        TestStoredSettings stored,
        TestFirmwareFiles firmware,
        TestScenario scenario,
        string signature,
        string outputDirectory,
        string scratchRoot,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        string dashboardDirectory = Path.Combine(outputDirectory, "dashboard");
        string baselinePath = Path.Combine(dashboardDirectory, "baseline.json");
        if (!request.SkipDashboardBaseline && scenario.RequireRendered)
        {
            if (File.Exists(baselinePath))
            {
                try
                {
                    DashboardBaselineReport? cached = JsonSerializer.Deserialize<DashboardBaselineReport>(
                        File.ReadAllText(baselinePath),
                        CacheReadOptions);
                    if (cached is not null
                        && string.Equals(cached.Signature, signature, StringComparison.Ordinal)
                        && cached.Captures is { Count: > 0 } cachedCaptures)
                    {
                        foreach (DashboardBaselineCapture capture in cachedCaptures)
                        {
                            capture.HashValue = ParseHash(capture.Hash);
                        }

                        cached.Status = "cached";
                        progress?.Invoke($"dashboard baseline: cached ({cachedCaptures.Count} captures)");
                        return cached;
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or JsonException
                                                      or NotSupportedException
                                                      or NullReferenceException
                                                      or InvalidOperationException
                                                      or ArgumentException)
                {
                    // Regenerate below.
                }
            }
        }

        if (request.SkipDashboardBaseline || !scenario.RequireRendered)
        {
            return new DashboardBaselineReport
            {
                Status = "skipped",
                Signature = signature,
            };
        }

        List<TestCapture> captures = BuildDashboardCaptures(scenario);
        if (captures.Count == 0)
        {
            return new DashboardBaselineReport
            {
                Status = "unavailable",
                Error = "The scenario has no capture points to compare against the dashboard.",
                Signature = signature,
            };
        }

        double maxSeconds = scenario.MaxSeconds;
        foreach (TestCapture capture in captures)
        {
            if (capture.AtSeconds is { } seconds)
            {
                maxSeconds = Math.Max(maxSeconds, seconds + 15);
            }
        }

        maxSeconds = Math.Min(maxSeconds, 3600);
        TestScenario baselineScenario = scenario with
        {
            Name = scenario.Name + "-dashboard",
            Description = "Dashboard baseline for " + scenario.Name,
            MaxSeconds = maxSeconds,
            StopAfterLastCapture = true,
            RequireRendered = false,
            StopAtGuestFrame = null,
            Captures = captures,
            Presses = [],
            RetryCaptures = [],
            Recording = null,
        };

        progress?.Invoke($"dashboard baseline: capturing {captures.Count} dashboard frame(s)");
        Directory.CreateDirectory(dashboardDirectory);
        string capturesRelative = "dashboard/captures";
        string capturesDirectory = Path.Combine(outputDirectory, capturesRelative.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(capturesDirectory);
        TestAttemptReport attempt = RunAttempt(
            request,
            stored,
            firmware,
            baselineScenario,
            captures,
            null,
            null,
            outputDirectory,
            scratchRoot,
            "dashboard",
            "dashboard/baseline.log",
            dashboardDirectory,
            capturesRelative,
            Path.Combine(outputDirectory, "shader-cache", "dashboard"),
            "dashboard",
            1,
            "dashboard",
            progress,
            cancellationToken);
        if (!string.IsNullOrWhiteSpace(attempt.Log))
        {
            // RunAttempt copied the log beside the dashboard baseline already.
        }

        var report = new DashboardBaselineReport
        {
            Status = "generated",
            Signature = signature,
            Log = attempt.Log,
        };

        foreach (TestCaptureReport capture in attempt.Captures)
        {
            if (!capture.Captured || string.IsNullOrWhiteSpace(capture.Path))
            {
                continue;
            }

            string fullPath = Path.Combine(outputDirectory, capture.Path.Replace('/', Path.DirectorySeparatorChar));
            CaptureImageInfo analysis = ImageAnalyzer.Analyze(fullPath, null, request.DashboardDistance);
            if (!analysis.Ok)
            {
                continue;
            }

            report.Captures.Add(new DashboardBaselineCapture
            {
                Label = capture.Label,
                AtSeconds = capture.AtSeconds,
                AtGuestFrame = capture.AtGuestFrame,
                Path = capture.Path,
                Hash = analysis.Hash,
                HashValue = analysis.HashValue,
                Width = analysis.Width,
                Height = analysis.Height,
                AverageLuma = analysis.AverageLuma,
                BrightFraction = analysis.BrightFraction,
                GreenFraction = analysis.GreenFraction,
                MaximumLuma = analysis.MaximumLuma,
                Boot = analysis.Boot,
                Valid = analysis.Valid,
            });
        }

        if (report.Captures.Count == 0)
        {
            report.Status = "unavailable";
            report.Error = attempt.Error ?? "The dashboard baseline captured no frames.";
            progress?.Invoke("dashboard baseline: unavailable (" + report.Error + ")");
        }
        else
        {
            progress?.Invoke($"dashboard baseline: generated ({report.Captures.Count} captures)");
        }

        try
        {
            TestReportStore.WriteAtomic(baselinePath, JsonSerializer.Serialize(report, TestReportStore.JsonOptions) + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            progress?.Invoke("dashboard baseline: could not save cache (" + exception.Message + ")");
        }

        return report;
    }

    private static List<TestCapture> BuildDashboardCaptures(TestScenario scenario)
    {
        var result = new List<TestCapture>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TestCapture capture in scenario.Captures.Concat(scenario.RetryCaptures))
        {
            if (labels.Add(capture.Label))
            {
                result.Add(capture);
            }
        }

        return result;
    }

    private static void UpdateTotals(TestBatchReport report)
    {
        var totals = new BatchTotals { Total = report.Titles.Count };
        foreach (TitleTestReport title in report.Titles)
        {
            if (title.Passed)
            {
                totals.Passed++;
            }
            else
            {
                totals.Failed++;
            }

            if (title.Status is "rendered" or "captured" or "completed")
            {
                totals.Rendered++;
            }
            else if (title.Status is "black" or "boot" or "dashboard" or "no-capture" or "timeout" or "recording-failed")
            {
                totals.NoRender++;
            }

            if (title.Attempts.Any(static attempt =>
                    attempt.Recording is { Verified: true, Error: null }))
            {
                totals.Recorded++;
            }
        }

        report.Totals = totals;
    }

    private static void WriteReports(
        string outputDirectory,
        string reportPath,
        string htmlPath,
        bool noHtml,
        TestBatchReport report,
        bool proofMode)
    {
        if (proofMode)
        {
            ProofTable.UpdateYouTubeTemplate(outputDirectory, report.Titles);
            ProofTable.ApplyYouTubeLinks(report, ProofTable.LoadYouTubeLinks(outputDirectory));
        }

        TestReportStore.WriteJson(reportPath, report);
        if (!noHtml)
        {
            TestReportHtml.Write(htmlPath, report);
        }

        if (proofMode)
        {
            ProofTable.WriteMarkdown(outputDirectory, report);
            YouTubeUploadMetadata.Write(outputDirectory, report);
        }
    }

    private static void DeleteStaleVideos(string videoDirectory, string slug)
    {
        if (!Directory.Exists(videoDirectory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(videoDirectory))
        {
            string name = Path.GetFileName(file);
            if (!name.StartsWith(slug + ".", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith(slug + "-attempt-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                // A stale video is overwritten when the next recording starts.
            }
        }
    }

    private static string FormatRecordingSummary(TitleTestReport title)
    {
        foreach (TestAttemptReport attempt in title.Attempts)
        {
            if (attempt.Recording is not { Started: true } recording)
            {
                continue;
            }

            string size = recording.Bytes >= 1024 * 1024
                ? (recording.Bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB"
                : (recording.Bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
            return $", video={recording.Path} {recording.Format}/{recording.Encoder} "
                   + $"{recording.DurationSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s {size}";
        }

        return string.Empty;
    }

    internal static bool ScenarioSettingsEqual(TestScenario? stored, TestScenario current)
    {
        if (stored is null)
        {
            return false;
        }

        return string.Equals(
            JsonSerializer.Serialize(stored, TestReportStore.JsonOptions),
            JsonSerializer.Serialize(current, TestReportStore.JsonOptions),
            StringComparison.Ordinal);
    }

    internal static string DashboardSignature(
        TestScenario scenario,
        TestStoredSettings stored,
        TestFirmwareFiles firmware,
        CoreCapabilities? capabilities)
    {
        var builder = new StringBuilder(256);
        builder.Append(scenario.Renderer).Append('|')
            .Append(scenario.SurfaceScale.ToString(CultureInfo.InvariantCulture)).Append('|')
            .Append(scenario.Filtering).Append('|')
            .Append(scenario.PresentationFilter).Append('|')
            .Append(scenario.StartupSize).Append('|')
            .Append(scenario.MaxSeconds.ToString("R", CultureInfo.InvariantCulture)).Append('|')
            .Append(capabilities?.Version).Append('|')
            .Append(capabilities?.Build).Append('|')
            .Append(stored.RamMb.ToString(CultureInfo.InvariantCulture)).Append('|')
            .Append(stored.Eeprom.Region).Append('|')
            .Append(stored.Eeprom.Language).Append('|')
            .Append(stored.Eeprom.VideoStandard).Append('|')
            .Append(firmware.CorePath).Append('|')
            .Append(firmware.BiosPath).Append('|')
            .Append(firmware.McpxPath).Append('|')
            .Append(firmware.EepromPath).Append('|')
            .Append(firmware.HddPath).Append('|');
        foreach (TestCapture capture in scenario.Captures.Concat(scenario.RetryCaptures))
        {
            builder.Append(capture.Label).Append(':')
                .Append(capture.AtSeconds?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty).Append(':')
                .Append(capture.AtGuestFrame?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(';');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static ulong ParseHash(string? hash)
    {
        return !string.IsNullOrWhiteSpace(hash)
               && ulong.TryParse(hash, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : 0;
    }
}
