using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>
/// Runs one core on one title for the automatic core chooser. After a warm-up
/// period it measures a fixed guest-frame window, captures warm-up and end
/// screenshots through the core, and reports guest/presented FPS, frame-time
/// percentiles and late-presentation counters.
/// </summary>
internal static class CoreSelectAttemptRunner
{
    private const double PressPeriodSeconds = 22.0;
    private const int CaptureWaitSeconds = 10;

    private static readonly (double OffsetSeconds, uint Buttons, int HoldMilliseconds)[] PressPattern =
    [
        (1.0, 1u << 9, 250),
        (3.5, 1u << 0, 200),
        (6.0, 1u << 0, 200),
        (8.5, 1u << 9, 250),
        (11.0, 1u << 0, 200),
        (13.5, 1u << 0, 200),
        (16.0, 1u << 6, 250),
        (18.5, 1u << 0, 200),
    ];

    public static CoreSelectRunReport Run(
        XemuLaunchSettings launch,
        CoreSelectOptions options,
        string coreId,
        CoreCapabilities? capabilities,
        string captureDirectory,
        string relativeCaptureDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(options);

        var report = new CoreSelectRunReport
        {
            Core = coreId,
            CorePath = launch.CorePath,
            CoreVersion = capabilities?.Version,
            CoreBuild = capabilities?.Build,
            Status = "pending",
        };

        var clock = Stopwatch.StartNew();
        long frames = 0;
        ulong lastCounter = 0;
        double firstFrameSeconds = 0;
        double lastFrameSeconds = 0;
        bool canceled = false;
        bool measurementStarted = false;
        bool haveStartStats = false;
        bool haveEndStats = false;
        bool warmupCaptured = false;
        ExtendedCoreStatistics startStats = default;
        ExtendedCoreStatistics endStats = default;
        long framesAtMeasureStart = 0;
        double measureStartSeconds = 0;
        double measureEndSeconds = 0;
        double measureWallSeconds = 0;
        string stop;
        XemuCoreStoppedEventArgs? stopped = null;
        var exitSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint[] lastPadButtons = new uint[XemuInputSink.PadCount];
        var captures = new List<CoreSelectCaptureReport>(2);

        _ = Directory.CreateDirectory(captureDirectory);
        string warmupPath = Path.Combine(captureDirectory, "warmup.png");
        string endPath = Path.Combine(captureDirectory, "end.png");

        using var sink = new XemuDisplaySink(launch.DisplaySinkName);
        var session = new XemuCoreSession();
        session.Stopped += (_, args) =>
        {
            stopped = args;
            exitSignal.TrySetResult(true);
        };

        try
        {
            try
            {
                session.Start(launch);
            }
            catch (XemuConfigurationException exception)
            {
                report.Error = exception.Message;
                stop = "configuration";
                return Finish(report, clock, frames, firstFrameSeconds, captures, haveStartStats, haveEndStats, measurementStarted, stop, canceled, stopped);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or InvalidOperationException)
            {
                report.Error = "The emulator could not start: " + exception.Message;
                stop = "start-failed";
                report.Faulted = true;
                return Finish(report, clock, frames, firstFrameSeconds, captures, haveStartStats, haveEndStats, measurementStarted, stop, canceled, stopped);
            }

            while (true)
            {
                CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);

                if (stopped is not null)
                {
                    stop = "core";
                    break;
                }

                if (!session.IsRunning)
                {
                    stop = "core";
                    report.Error ??= "The core exited before the measurement completed.";
                    break;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    canceled = true;
                    stop = "cancel";
                    break;
                }

                double elapsed = clock.Elapsed.TotalSeconds;
                if (!warmupCaptured && elapsed >= options.WarmupSeconds)
                {
                    Capture(
                        session,
                        sink,
                        launch,
                        warmupPath,
                        "warmup",
                        elapsed,
                        relativeCaptureDirectory,
                        captures);
                    warmupCaptured = true;
                    elapsed = clock.Elapsed.TotalSeconds;
                }

                if (!measurementStarted && elapsed >= options.WarmupSeconds)
                {
                    if (session.TryGetExtendedCoreStatistics(out startStats))
                    {
                        haveStartStats = true;
                        framesAtMeasureStart = frames;
                        measureStartSeconds = clock.Elapsed.TotalSeconds;
                        measureEndSeconds = measureStartSeconds + options.MeasureSeconds;
                        measurementStarted = true;
                    }
                    else if (elapsed >= options.WarmupSeconds + CaptureWaitSeconds)
                    {
                        stop = "guest-stats-unavailable";
                        report.Error = "The core does not expose guest frame statistics.";
                        break;
                    }
                }

                if (measurementStarted)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    if (now >= measureEndSeconds)
                    {
                        measureWallSeconds = now - measureStartSeconds;
                        stop = "duration";
                        break;
                    }

                    ApplyPressState(session, now - measureStartSeconds, lastPadButtons);
                }

                Thread.Sleep(5);
            }

            if (measurementStarted && session.IsRunning && !canceled)
            {
                measureWallSeconds = Math.Max(0, clock.Elapsed.TotalSeconds - measureStartSeconds);
                haveEndStats = session.TryGetExtendedCoreStatistics(out endStats);
            }

            if (measurementStarted && session.IsRunning && !canceled)
            {
                Capture(
                    session,
                    sink,
                    launch,
                    endPath,
                    "end",
                    clock.Elapsed.TotalSeconds,
                    relativeCaptureDirectory,
                    captures);
            }

            if (session.IsRunning)
            {
                session.Stop();
            }

            int exitWaitSeconds = session.IsRunning ? 12 : 3;
            if (stopped is null && !exitSignal.Task.Wait(TimeSpan.FromSeconds(exitWaitSeconds), CancellationToken.None))
            {
                report.Error ??= "The emulator did not shut down in time.";
                report.Faulted = true;
            }
            else if (stopped is null)
            {
                _ = exitSignal.Task.Wait(TimeSpan.FromSeconds(2), CancellationToken.None);
            }

            if (stopped is not null)
            {
                report.ExitCode = stopped.ExitCode;
                report.Faulted |= stopped.Faulted;
                if (stopped.Faulted && report.Error is null)
                {
                    report.Error = stopped.Message;
                }
            }
            else
            {
                report.Error ??= "The emulator did not stop cleanly.";
                report.Faulted = true;
            }

            CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);
            return Finish(
                report,
                clock,
                frames,
                firstFrameSeconds,
                captures,
                haveStartStats,
                haveEndStats,
                measurementStarted,
                stop,
                canceled,
                stopped,
                startStats,
                endStats,
                framesAtMeasureStart,
                measureWallSeconds,
                options.MeasureSeconds);
        }
        finally
        {
            session.Dispose();
        }
    }

    private static CoreSelectRunReport Finish(
        CoreSelectRunReport report,
        Stopwatch clock,
        long frames,
        double firstFrameSeconds,
        List<CoreSelectCaptureReport> captures,
        bool haveStartStats,
        bool haveEndStats,
        bool measurementStarted,
        string stop,
        bool canceled,
        XemuCoreStoppedEventArgs? stopped,
        ExtendedCoreStatistics startStats = default,
        ExtendedCoreStatistics endStats = default,
        long framesAtMeasureStart = 0,
        double measureWallSeconds = 0,
        double requestedMeasureSeconds = 0)
    {
        report.Captures = captures;
        report.Seconds = clock.Elapsed.TotalSeconds;
        report.FirstFrameSeconds = firstFrameSeconds;
        report.PresentedFramesTotal = frames;
        report.Stop = stop;
        report.Canceled = canceled;
        report.Completed = !canceled
                           && !report.Faulted
                           && report.Error is null
                           && stop is "duration" or "core";
        report.RenderStatus = CombineRenderStatus(captures);
        report.RenderValid = string.Equals(report.RenderStatus, "rendered", StringComparison.Ordinal);

        if (haveStartStats && haveEndStats && measurementStarted)
        {
            double window = measureWallSeconds > 0 ? measureWallSeconds : requestedMeasureSeconds;
            long presentedDelta = Math.Max(0, frames - framesAtMeasureStart);
            ulong guestDelta = endStats.FrameCount >= startStats.FrameCount
                ? endStats.FrameCount - startStats.FrameCount
                : endStats.FrameCount;
            uint lateDelta = endStats.PresentLateCount >= startStats.PresentLateCount
                ? endStats.PresentLateCount - startStats.PresentLateCount
                : endStats.PresentLateCount;
            double guestFps = window > 0 ? guestDelta / window : 0;
            double presentedFps = window > 0 ? presentedDelta / window : 0;
            double presentedP50 = endStats.PresentedP50Milliseconds;
            double presentedP99 = endStats.PresentedP99Milliseconds;
            if (presentedP50 <= 0 || presentedP99 <= 0)
            {
                presentedP50 = endStats.FrameTimeP50Milliseconds;
                presentedP99 = endStats.FrameTimeP99Milliseconds;
            }

            double hitchRatio = CoreSelectDecider.ComputeHitchRatio(presentedP50, presentedP99);
            report.PresentedFrames = presentedDelta;
            report.GuestFrames = guestDelta;
            report.GuestFramesTotal = endStats.FrameCount;
            report.GuestFps = guestFps;
            report.PresentedFps = presentedFps;
            report.OnePercentLowFps = endStats.OnePercentLowFps;
            report.FrameTimeP50Ms = endStats.FrameTimeP50Milliseconds;
            report.FrameTimeP95Ms = endStats.FrameTimeP95Milliseconds;
            report.FrameTimeP99Ms = endStats.FrameTimeP99Milliseconds;
            report.PresentLateCount = lateDelta;
            report.PresentLateMaxMs = endStats.PresentLateMaxMilliseconds;
            report.PresentedSamples = endStats.PresentedSamples;
            report.PresentedP50Ms = presentedP50 > 0 ? presentedP50 : null;
            report.PresentedP95Ms = endStats.PresentedP95Milliseconds;
            report.PresentedP99Ms = presentedP99 > 0 ? presentedP99 : null;
            report.PresentedMaxMs = endStats.PresentedMaxMicroseconds / 1000.0;
            report.PresentedMeanMs = endStats.PresentedMeanMilliseconds;
            report.HitchRatio = hitchRatio;
            report.Score = CoreSelectDecider.ComputeScore(guestFps, hitchRatio);
        }
        else if (haveEndStats)
        {
            report.GuestFramesTotal = endStats.FrameCount;
        }

        bool windowReached = measurementStarted
                             && requestedMeasureSeconds > 0
                             && measureWallSeconds >= requestedMeasureSeconds * 0.95;
        report.Valid = report.Completed
                       && !report.Faulted
                       && report.Error is null
                       && report.ExitCode == 0
                       && haveStartStats
                       && haveEndStats
                       && windowReached
                       && report.PresentedFrames > 0
                       && report.GuestFrames > 0
                       && report.RenderValid;

        report.Status = report.Valid
            ? "valid"
            : report.Error is { Length: > 0 }
                ? report.Stop
                : !report.RenderValid
                    ? report.RenderStatus
                    : report.GuestFrames == 0
                        ? "no-guest-frames"
                        : !report.Completed
                            ? report.Stop
                            : "invalid";
        if (stopped is not null
            && !report.Valid
            && report.Error is null
            && string.Equals(report.Status, "invalid", StringComparison.Ordinal))
        {
            report.Status = "core";
        }

        return report;
    }

    private static void Capture(
        XemuCoreSession session,
        XemuDisplaySink sink,
        XemuLaunchSettings launch,
        string destination,
        string label,
        double atSeconds,
        string relativeCaptureDirectory,
        List<CoreSelectCaptureReport> captures)
    {
        string relative = CombineRelative(relativeCaptureDirectory, Path.GetFileName(destination));
        var capture = new CoreSelectCaptureReport
        {
            Label = label,
            AtSeconds = atSeconds,
            Path = relative,
            Status = "no-capture",
        };
        captures.Add(capture);

        if (!TestAttemptRunner.TryCaptureScreenshot(session, sink, launch, destination, out string problem))
        {
            capture.Error = problem;
            capture.Status = "no-capture";
            return;
        }

        capture.Captured = true;
        CaptureImageInfo analysis = ImageAnalyzer.Analyze(destination, null, 8);
        capture.Status = analysis.Status;
        capture.Valid = analysis.Ok && analysis.Valid;
        if (analysis.Ok)
        {
            capture.AverageLuma = analysis.AverageLuma;
            capture.BrightFraction = analysis.BrightFraction;
            capture.MaximumLuma = analysis.MaximumLuma;
        }
        else
        {
            capture.Error = analysis.Error;
        }
    }

    private static string CombineRenderStatus(List<CoreSelectCaptureReport> captures)
    {
        foreach (string wanted in new[] { "rendered", "boot", "black", "unreadable" })
        {
            foreach (CoreSelectCaptureReport capture in captures)
            {
                if (capture.Valid && string.Equals(wanted, "rendered", StringComparison.Ordinal))
                {
                    return "rendered";
                }

                if (!capture.Valid && string.Equals(capture.Status, wanted, StringComparison.Ordinal))
                {
                    return wanted;
                }
            }
        }

        return "no-capture";
    }

    private static void CountFrames(
        XemuDisplaySink sink,
        Stopwatch elapsed,
        ref long frames,
        ref ulong previousCounter,
        ref double firstFrameSeconds,
        ref double lastFrameSeconds)
    {
        if (!sink.TryReadCounter(out ulong counter))
        {
            return;
        }

        frames += counter >= previousCounter ? (long)(counter - previousCounter) : (long)counter;
        previousCounter = counter;
        if (frames > 0)
        {
            double now = elapsed.Elapsed.TotalSeconds;
            if (firstFrameSeconds == 0)
            {
                firstFrameSeconds = now;
            }

            lastFrameSeconds = now;
        }
    }

    private static void ApplyPressState(XemuCoreSession session, double relativeSeconds, uint[] last)
    {
        uint buttons = 0;
        if (relativeSeconds >= 0)
        {
            double cycle = relativeSeconds % PressPeriodSeconds;
            foreach ((double offset, uint mask, int holdMs) in PressPattern)
            {
                if (cycle >= offset && cycle < offset + (holdMs / 1000.0))
                {
                    buttons |= mask;
                }
            }
        }

        for (int pad = 0; pad < last.Length; pad++)
        {
            if (last[pad] == buttons)
            {
                continue;
            }

            last[pad] = buttons;
            uint mask = buttons & ~((1u << 30) | (1u << 31));
            session.SetPad(pad, mask, 0, 0, 0, 0, 0, 0);
        }
    }

    private static string CombineRelative(string directory, string fileName)
    {
        return (directory.TrimEnd('/', '\\') + "/" + fileName).Replace('\\', '/');
    }
}
