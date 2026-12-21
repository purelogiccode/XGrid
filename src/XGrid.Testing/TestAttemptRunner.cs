using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

internal static class TestAttemptRunner
{
    private const int CaptureWaitMilliseconds = 5_000;

    public static TestAttemptReport Run(
        XemuLaunchSettings launch,
        TestScenario scenario,
        IReadOnlyList<TestCapture> captures,
        string captureDirectory,
        string captureRelativeDirectory,
        int attemptNumber,
        string kind,
        CancellationToken cancellationToken,
        Action<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(captures);

        var report = new TestAttemptReport
        {
            Attempt = attemptNumber,
            Kind = kind,
            CapturesExpected = captures.Count,
            Captures = BuildCaptureSkeletons(captures, attemptNumber, captureRelativeDirectory),
        };

        var pendingPresses = scenario.Presses.ToList();
        var activePresses = new List<ActivePress>();
        var lastPadButtons = new uint[XemuInputSink.PadCount];
        int pressesSent = 0;
        int captureIndex = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double firstFrameSeconds = 0;
        double lastFrameSeconds = 0;
        long frames = 0;
        ulong lastCounter = 0;
        bool canceled = false;
        bool needGuestFrames = captures.Any(static capture => capture.AtGuestFrame is not null)
                               || scenario.Presses.Any(static press => press.AtGuestFrame is not null)
                               || scenario.StopAtGuestFrame is not null;
        DateTime guestStatsDeadline = DateTime.UtcNow.AddSeconds(10);
        bool guestStatsSeen = false;
        ExtendedCoreStatistics? latestStats = null;
        DateTime nextGuestPoll = DateTime.MinValue;
        XemuCoreStoppedEventArgs? stopped = null;
        var exitSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var sink = new XemuDisplaySink(launch.DisplaySinkName);
        var session = new XemuCoreSession();
        session.Stopped += (_, args) =>
        {
            stopped = args;
            exitSignal.TrySetResult(true);
        };
        session.Log += (_, message) => Serilog.Log.Debug("Test core: {Message}", message);
        session.CoreEventReceived += (_, coreEvent) =>
        {
            if (coreEvent.IsError)
            {
                Serilog.Log.Warning("Test core event: {Message}", coreEvent.Format());
            }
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
                report.Stop = "configuration";
                return Finish(report, clock, frames, firstFrameSeconds, lastFrameSeconds);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or InvalidOperationException)
            {
                report.Error = "The emulator could not start: " + exception.Message;
                report.Stop = "start-failed";
                report.Faulted = true;
                return Finish(report, clock, frames, firstFrameSeconds, lastFrameSeconds);
            }

            string stop = "core";
            while (true)
            {
                CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);

                if (stopped is not null)
                {
                    stop = "core";
                    break;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    canceled = true;
                    stop = "cancel";
                    break;
                }

                double elapsed = clock.Elapsed.TotalSeconds;
                if (elapsed >= scenario.MaxSeconds)
                {
                    stop = "duration";
                    break;
                }

                ulong guestFrame = 0;
                if (needGuestFrames)
                {
                    DateTime now = DateTime.UtcNow;
                    if (now >= nextGuestPoll)
                    {
                        nextGuestPoll = now.AddMilliseconds(50);
                        if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats))
                        {
                            latestStats = stats;
                            guestFrame = stats.FrameCount;
                            guestStatsSeen = true;
                        }
                    }
                    else if (latestStats is { } cached)
                    {
                        guestFrame = cached.FrameCount;
                    }

                    if (!guestStatsSeen && DateTime.UtcNow >= guestStatsDeadline)
                    {
                        stop = "guest-frames-unavailable";
                        report.Error = "The core does not expose guest frame statistics.";
                        break;
                    }
                }

                // Release finished presses and apply newly due presses.
                for (int index = activePresses.Count - 1; index >= 0; index--)
                {
                    if (elapsed >= activePresses[index].ReleaseAtSeconds)
                    {
                        activePresses.RemoveAt(index);
                    }
                }

                for (int index = 0; index < pendingPresses.Count;)
                {
                    TestPress press = pendingPresses[index];
                    if (TriggerReached(press.AtSeconds, press.AtGuestFrame, elapsed, guestFrame))
                    {
                        pendingPresses.RemoveAt(index);
                        activePresses.Add(new ActivePress(press, elapsed + (press.HoldMilliseconds / 1000.0)));
                        pressesSent++;
                        continue;
                    }

                    index++;
                }

                ApplyPadState(session, activePresses, lastPadButtons);

                for (int index = 0; index < captures.Count; index++)
                {
                    TestCaptureReport captureReport = report.Captures[index];
                    if (captureReport.Captured || !string.IsNullOrEmpty(captureReport.Error))
                    {
                        continue;
                    }

                    TestCapture capture = captures[index];
                    if (!TriggerReached(capture.AtSeconds, capture.AtGuestFrame, elapsed, guestFrame))
                    {
                        continue;
                    }

                    string destination = Path.Combine(captureDirectory, capture.Label + ".png");
                    if (!TryCaptureScreenshot(session, sink, launch, destination, out string problem))
                    {
                        captureReport.Error = problem;
                        captureReport.Status = "capture-failed";
                        report.Error = $"Capture '{capture.Label}' failed: {problem}";
                        stop = "capture-failed";
                        break;
                    }

                    captureReport.Captured = true;
                    captureReport.Path = CombineRelative(captureRelativeDirectory, capture.Label + ".png");
                    captureReport.Status = "captured";
                    report.CapturesCaptured++;
                    captureIndex++;
                    progress?.Invoke($"captured {capture.Label} at {elapsed:0.0}s");
                }

                if (string.Equals(stop, "capture-failed", StringComparison.Ordinal))
                {
                    break;
                }

                if (scenario.StopAtGuestFrame is { } guestLimit && guestLimit > 0
                    && guestStatsSeen && guestFrame >= (ulong)guestLimit)
                {
                    stop = "guest-frames";
                    break;
                }

                if (scenario.StopAfterLastCapture
                    && captures.Count > 0
                    && captureIndex >= captures.Count
                    && pendingPresses.Count == 0
                    && activePresses.Count == 0)
                {
                    stop = "captures";
                    break;
                }

                Thread.Sleep(5);
            }

            if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics snapshot))
            {
                latestStats = snapshot;
            }

            if (!string.Equals(stop, "core", StringComparison.Ordinal) && session.IsRunning)
            {
                session.Stop();
                if (!exitSignal.Task.Wait(TimeSpan.FromSeconds(12)))
                {
                    report.Error ??= "The emulator did not shut down in time.";
                    report.Faulted = true;
                }
            }

            if (stopped is not null)
            {
                report.ExitCode = stopped.ExitCode;
                report.Faulted = stopped.Faulted;
                if (stopped.Faulted && report.Error is null)
                {
                    report.Error = stopped.Message;
                }
            }
            else if (session.IsRunning)
            {
                report.Error ??= "The emulator did not stop cleanly.";
                report.Faulted = true;
            }

            CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);
            report.Stop = stop;
            report.Canceled = canceled;
            report.Completed = !canceled
                               && !report.Faulted
                               && stop is "captures" or "duration" or "guest-frames" or "core";

            for (int index = 0; index < report.Captures.Count; index++)
            {
                TestCaptureReport captureReport = report.Captures[index];
                if (!captureReport.Captured && captureReport.Error is null)
                {
                    captureReport.Error = "The capture point was not reached.";
                }
            }

            return Finish(report, clock, frames, firstFrameSeconds, lastFrameSeconds, latestStats, pressesSent);
        }
        finally
        {
            session.Dispose();
        }
    }

    private static List<TestCaptureReport> BuildCaptureSkeletons(
        IReadOnlyList<TestCapture> captures,
        int attemptNumber,
        string relativeDirectory)
    {
        var list = new List<TestCaptureReport>(captures.Count);
        foreach (TestCapture capture in captures)
        {
            list.Add(new TestCaptureReport
            {
                Attempt = attemptNumber,
                Label = capture.Label,
                AtSeconds = capture.AtSeconds,
                AtGuestFrame = capture.AtGuestFrame,
                Path = CombineRelative(relativeDirectory, capture.Label + ".png"),
                Captured = false,
                Status = "no-capture",
            });
        }

        return list;
    }

    private static TestAttemptReport Finish(
        TestAttemptReport report,
        System.Diagnostics.Stopwatch clock,
        long frames,
        double firstFrameSeconds,
        double lastFrameSeconds,
        ExtendedCoreStatistics? stats = null,
        int pressesSent = 0)
    {
        report.Seconds = clock.Elapsed.TotalSeconds;
        report.FirstFrameSeconds = firstFrameSeconds;
        report.Frames = frames;
        report.PressesSent = pressesSent;
        double frameWindow = lastFrameSeconds - firstFrameSeconds;
        report.Fps = frames > 1 && frameWindow > 0 ? (frames - 1) / frameWindow : 0;
        if (stats is { } extended)
        {
            report.GuestFrames = extended.FrameCount;
            report.TitleId = extended.TitleId;
            report.DrawCalls = extended.DrawCalls;
            report.VramMb = extended.VramMegabytes;
        }

        return report;
    }

    private static bool TriggerReached(double? atSeconds, long? atGuestFrame, double elapsed, ulong guestFrame)
    {
        if (atGuestFrame is { } frame)
        {
            return guestFrame != 0 && guestFrame >= (ulong)frame;
        }

        return atSeconds is { } seconds && elapsed >= seconds;
    }

    private static void ApplyPadState(XemuCoreSession session, List<ActivePress> active, uint[] last)
    {
        var buttons = new uint[XemuInputSink.PadCount];
        foreach (ActivePress press in active)
        {
            int first = press.Press.Pad < 0 ? 0 : press.Press.Pad;
            int lastPad = press.Press.Pad < 0 ? XemuInputSink.PadCount - 1 : press.Press.Pad;
            for (int pad = first; pad <= lastPad; pad++)
            {
                buttons[pad] |= press.Press.Buttons;
            }
        }

        for (int pad = 0; pad < buttons.Length; pad++)
        {
            if (buttons[pad] == last[pad])
            {
                continue;
            }

            last[pad] = buttons[pad];
            uint mask = buttons[pad] & ~((1u << 30) | (1u << 31));
            int lt = (buttons[pad] & (1u << 30)) != 0 ? 32767 : 0;
            int rt = (buttons[pad] & (1u << 31)) != 0 ? 32767 : 0;
            session.SetPad(pad, mask, 0, 0, 0, 0, lt, rt);
        }
    }

    private static void CountFrames(
        XemuDisplaySink sink,
        System.Diagnostics.Stopwatch elapsed,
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

    private static void StepAndWaitForFrame(XemuCoreSession session, XemuDisplaySink sink)
    {
        if (!sink.TryReadCounter(out ulong before)
            || session.Playback?.TryStepFrame(out _) != true)
        {
            return;
        }

        for (int wait = 0; wait < 200; wait++)
        {
            if (sink.TryReadCounter(out ulong counter) && counter > before)
            {
                return;
            }

            Thread.Sleep(5);
        }
    }

    private static bool TryCaptureScreenshot(
        XemuCoreSession session,
        XemuDisplaySink sink,
        XemuLaunchSettings launch,
        string destination,
        out string problem)
    {
        problem = string.Empty;
        string directory = launch.ScreenshotDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            problem = "The core has no screenshot directory.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(directory);
            string? destinationDirectory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            var existing = new HashSet<string>(
                Directory.GetFiles(directory, "*.png"),
                StringComparer.OrdinalIgnoreCase);

            if (session.Playback is { } playback)
            {
                _ = playback.TrySetPaused(true, out _);
                Thread.Sleep(50);
            }

            if (!session.TryRequestScreenshot())
            {
                problem = "The core cannot capture a screenshot.";
                if (session.Playback is not null)
                {
                    _ = session.Playback.TrySetPaused(false, out _);
                }

                return false;
            }

            StepAndWaitForFrame(session, sink);
            Thread.Sleep(20);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(CaptureWaitMilliseconds);
            var stableLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            while (DateTime.UtcNow < deadline)
            {
                foreach (string candidate in Directory.GetFiles(directory, "*.png"))
                {
                    if (existing.Contains(candidate))
                    {
                        continue;
                    }

                    long length = new FileInfo(candidate).Length;
                    if (length == 0)
                    {
                        continue;
                    }

                    if (!stableLengths.TryGetValue(candidate, out long previous) || previous != length)
                    {
                        stableLengths[candidate] = length;
                        continue;
                    }

                    try
                    {
                        File.Copy(candidate, destination, overwrite: true);
                        try
                        {
                            File.Delete(candidate);
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            // One leftover core screenshot is harmless.
                        }

                        if (session.Playback is not null)
                        {
                            _ = session.Playback.TrySetPaused(false, out _);
                        }

                        return true;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // The core may still be writing the file.
                    }
                }

                Thread.Sleep(20);
            }

            problem = "The core did not write a screenshot.";
            if (session.Playback is not null)
            {
                _ = session.Playback.TrySetPaused(false, out _);
            }

            return false;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            problem = "Could not capture the screenshot: " + exception.Message;
            return false;
        }
    }

    private static string CombineRelative(string directory, string fileName)
    {
        return (directory.TrimEnd('/', '\\') + "/" + fileName).Replace('\\', '/');
    }

    private sealed record ActivePress(TestPress Press, double ReleaseAtSeconds);
}
