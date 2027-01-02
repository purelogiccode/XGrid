using System;
using System.Collections.Generic;
using System.Globalization;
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
        string videoDirectory,
        string videoRelativeDirectory,
        string videoBaseName,
        int attemptNumber,
        string kind,
        CancellationToken cancellationToken,
        Action<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(captures);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoRelativeDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoBaseName);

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
                               || scenario.StopAtGuestFrame is not null
                               || scenario.Recording?.StartAtGuestFrame is not null;
        DateTime guestStatsDeadline = DateTime.UtcNow.AddSeconds(10);
        bool guestStatsSeen = false;
        ExtendedCoreStatistics? latestStats = null;
        DateTime nextGuestPoll = DateTime.MinValue;
        XemuCoreStoppedEventArgs? stopped = null;
        var exitSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var sink = new XemuDisplaySink(launch.DisplaySinkName);
        var session = new XemuCoreSession();
        RecordingTracker? recording = scenario.Recording is { } recordingConfig
            ? new RecordingTracker(
                recordingConfig,
                session,
                videoDirectory,
                videoRelativeDirectory,
                attemptNumber <= 1
                    ? videoBaseName
                    : videoBaseName + "-attempt-" + attemptNumber.ToString(CultureInfo.InvariantCulture),
                progress)
            : null;
        if (recording is not null)
        {
            recording.Report.Core = Path.GetFileName(launch.CorePath);
            recording.Report.CoreFlavor = launch.CoreFlavor;
            recording.Report.CorePath = launch.CorePath;
            recording.Report.CoreVersion = CoreCapabilities.Read(launch.CorePath)?.Version;
            report.Recording = recording.Report;
        }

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

                if (recording is not null && !recording.Started && !recording.Finished
                    && recording.WantsStart(elapsed, guestFrame))
                {
                    if (!recording.TryStart(elapsed, out string? recordingProblem)
                        && recordingProblem is not null)
                    {
                        report.Error = recordingProblem;
                        stop = "recording-failed";
                        break;
                    }
                }

                recording?.Tick(elapsed);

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

                bool recordingSatisfied = recording is null || recording.Finished;
                bool stopAfterCaptures = scenario.StopAfterLastCapture
                                         && captures.Count > 0
                                         && captureIndex >= captures.Count;
                bool stopAfterRecording = recording is not null
                                          && recording.Finished
                                          && captures.Count == 0;
                if (recordingSatisfied
                    && (stopAfterCaptures || stopAfterRecording)
                    && pendingPresses.Count == 0
                    && activePresses.Count == 0)
                {
                    stop = recording is not null ? "recording" : "captures";
                    break;
                }

                Thread.Sleep(5);
            }

            recording?.Complete(clock.Elapsed.TotalSeconds);

            if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics snapshot))
            {
                latestStats = snapshot;
            }

            if (!string.Equals(stop, "core", StringComparison.Ordinal))
            {
                if (session.IsRunning)
                {
                    session.Stop();
                }

                if (stopped is null && !exitSignal.Task.Wait(TimeSpan.FromSeconds(12)))
                {
                    report.Error ??= "The emulator did not shut down in time.";
                    report.Faulted = true;
                }
            }
            else if (stopped is null)
            {
                // The loop saw the stopped state; let the event handler publish
                // the exit code before the report is closed.
                _ = exitSignal.Task.Wait(TimeSpan.FromSeconds(2));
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
            else
            {
                report.Error ??= "The emulator did not stop cleanly.";
                report.Faulted = true;
            }

            recording?.Verify();
            if (recording?.Report.Error is { } recordingError && report.Error is null)
            {
                report.Error = recordingError;
            }

            CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);
            report.Stop = stop;
            report.Canceled = canceled;
            report.Completed = !canceled
                               && !report.Faulted
                               && stop is "captures" or "duration" or "guest-frames" or "core" or "recording";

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

    internal static bool TryCaptureScreenshot(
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

    private sealed class RecordingTracker
    {
        private readonly TestRecording _config;
        private readonly XemuCoreSession _session;
        private readonly string _videoDirectory;
        private readonly string _videoRelativeDirectory;
        private readonly string _fileBaseName;
        private readonly Action<string>? _progress;
        private string? _fullPath;
        private double _scheduledEnd;
        private double _nextPoll;
        private double _waitingSince = -1;
        private ulong? _guestFramesAtStart;

        public RecordingTracker(
            TestRecording config,
            XemuCoreSession session,
            string videoDirectory,
            string videoRelativeDirectory,
            string fileBaseName,
            Action<string>? progress)
        {
            _config = config;
            _session = session;
            _videoDirectory = videoDirectory;
            _videoRelativeDirectory = videoRelativeDirectory;
            _fileBaseName = fileBaseName;
            _progress = progress;
            Report = new TestRecordingReport
            {
                EncoderPreference = config.Encoder,
                Fps = config.Fps,
                Quality = config.Quality,
            };
        }

        public TestRecordingReport Report { get; }

        public bool Started { get; private set; }

        public bool Finished { get; private set; }

        public bool WantsStart(double elapsed, ulong guestFrame)
        {
            if (_config.StartAtGuestFrame is { } frame)
            {
                return guestFrame != 0 && guestFrame >= (ulong)frame;
            }

            return _config.StartAtSeconds is not { } seconds || elapsed >= seconds;
        }

        public bool TryStart(double elapsed, out string? problem)
        {
            problem = null;
            ICoreRecorder? recorder = _session.Recorder;
            if (recorder is null)
            {
                problem = "The emulator does not expose the core recording controls.";
                Report.Error = problem;
                return false;
            }

            string extension = NormalizeExtension(recorder.FileExtension);
            string fileName = _fileBaseName + "." + extension;
            string relativePath = CombineRelative(_videoRelativeDirectory, fileName);
            string fullPath = Path.Combine(_videoDirectory, fileName);
            Report.Path = relativePath;
            Report.Format = extension;
            _fullPath = fullPath;
            try
            {
                _ = Directory.CreateDirectory(_videoDirectory);
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException
                                                  or ArgumentException)
            {
                problem = "Could not prepare the recording file: " + exception.Message;
                Report.Error = problem;
                return false;
            }

            if (!recorder.TryStart(fullPath, _config.Fps, _config.Quality, _config.Encoder, out string startProblem))
            {
                if (startProblem.Contains("not ready", StringComparison.OrdinalIgnoreCase))
                {
                    if (_waitingSince < 0)
                    {
                        _waitingSince = elapsed;
                    }

                    if (elapsed - _waitingSince < 10)
                    {
                        Report.Path = string.Empty;
                        Report.Format = string.Empty;
                        _fullPath = null;
                        return false;
                    }

                    problem = "The core control channel was not ready for recording.";
                }
                else
                {
                    problem = "Could not start recording: " + startProblem;
                }

                Report.Error = problem;
                return false;
            }

            _waitingSince = -1;
            UpdateEncoder(recorder);
            Started = true;
            Report.Started = true;
            Report.StartedAtSeconds = elapsed;
            _guestFramesAtStart = _session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics startStats)
                ? startStats.FrameCount
                : null;
            _scheduledEnd = elapsed + _config.DurationSeconds;
            _nextPoll = elapsed + 0.25;
            _progress?.Invoke($"recording {relativePath} at {elapsed:0.0}s (encoder {Report.Encoder})");
            return true;
        }

        public void Tick(double elapsed)
        {
            if (!Started || Finished)
            {
                return;
            }

            if (elapsed >= _scheduledEnd)
            {
                Complete(elapsed, requestStop: true);
                return;
            }

            if (elapsed < _nextPoll)
            {
                return;
            }

            _nextPoll = elapsed + 0.25;
            ICoreRecorder? recorder = _session.Recorder;
            if (recorder is null)
            {
                Report.Error ??= "The core control channel closed during the recording.";
                Complete(elapsed, requestStop: false);
                return;
            }

            UpdateEncoder(recorder);
            string coreError = recorder.Error;
            if (!string.IsNullOrWhiteSpace(coreError))
            {
                Report.Error ??= "The core reported a recording error: " + coreError;
            }

            if (!recorder.IsRecording)
            {
                bool early = elapsed + 0.25 < _scheduledEnd;
                Complete(elapsed, requestStop: false);
                if (early && Report.Error is null)
                {
                    Report.Error = "The core stopped recording before the planned end.";
                }
            }
        }

        public void Complete(double elapsed)
        {
            if (Started && !Finished)
            {
                Complete(elapsed, requestStop: true);
            }
        }

        public void Verify()
        {
            if (!Started)
            {
                Report.Error ??= "The recording did not start before the session ended.";
                Report.Verified = false;
                return;
            }

            if (_fullPath is null || !File.Exists(_fullPath))
            {
                Report.Error ??= "The core did not write a recording file.";
                Report.Verified = false;
                return;
            }

            try
            {
                long bytes = new FileInfo(_fullPath).Length;
                Report.Bytes = bytes;
                if (bytes == 0)
                {
                    Report.Error ??= "The recording file is empty.";
                    Report.Verified = false;
                    return;
                }

                if (!HasContainerSignature(_fullPath, Report.Format, out string signatureProblem))
                {
                    Report.Error ??= signatureProblem;
                    Report.Verified = false;
                    return;
                }

                Report.Verified = Report.Error is null;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                Report.Error ??= "Could not inspect the recording file: " + exception.Message;
                Report.Verified = false;
            }
        }

        private void Complete(double elapsed, bool requestStop)
        {
            if (!Started || Finished)
            {
                return;
            }

            ICoreRecorder? recorder = _session.Recorder;
            ulong? guestFramesAtEnd = _session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics endStats)
                ? endStats.FrameCount
                : null;
            if (requestStop)
            {
                recorder?.Stop();
            }

            Finished = true;
            Report.DurationSeconds = Math.Max(0, elapsed - Report.StartedAtSeconds);
            if (_guestFramesAtStart is { } startFrames
                && guestFramesAtEnd is { } endFrames
                && endFrames >= startFrames
                && Report.DurationSeconds > 0)
            {
                Report.MeasuredGuestFrames = endFrames - startFrames;
                Report.MeasuredFps = Report.MeasuredGuestFrames / Report.DurationSeconds;
            }

            if (recorder is not null)
            {
                UpdateEncoder(recorder);
                string coreError = recorder.Error;
                if (!string.IsNullOrWhiteSpace(coreError))
                {
                    Report.Error ??= "The core reported a recording error: " + coreError;
                }
            }

            if (_fullPath is not null)
            {
                WaitForFile(_fullPath, recorder, requestStop ? 8000 : 2000);
            }

            _progress?.Invoke(
                $"recording stopped at {elapsed:0.0}s ({Report.DurationSeconds:0.0}s, encoder {Report.Encoder})");
        }

        private void WaitForFile(string path, ICoreRecorder? recorder, int timeoutMilliseconds)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            long lastLength = -1;
            DateTime stableSince = DateTime.UtcNow;
            bool sawFile = false;
            bool finalized = false;
            while (DateTime.UtcNow < deadline)
            {
                string coreError = recorder?.Error ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(coreError))
                {
                    Report.Error ??= "The core reported a recording error: " + coreError;
                    break;
                }

                if (File.Exists(path))
                {
                    long length;
                    try
                    {
                        length = new FileInfo(path).Length;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        length = -1;
                    }

                    if (length > 0)
                    {
                        if (!sawFile || length != lastLength)
                        {
                            sawFile = true;
                            lastLength = length;
                            stableSince = DateTime.UtcNow;
                        }
                        else if ((DateTime.UtcNow - stableSince).TotalMilliseconds >= 200)
                        {
                            finalized = true;
                            break;
                        }
                    }
                }

                Thread.Sleep(50);
            }

            Report.Finalized = finalized;
            if (!finalized && Report.Error is null)
            {
                Report.Error = "The core did not finalize the recording file in time.";
            }
        }

        private void UpdateEncoder(ICoreRecorder recorder)
        {
            string encoder = recorder.ActiveEncoder;
            if (!string.IsNullOrWhiteSpace(encoder)
                && !string.Equals(encoder, "none", StringComparison.OrdinalIgnoreCase))
            {
                Report.Encoder = encoder;
            }
        }

        private static string NormalizeExtension(string? extension)
        {
            string trimmed = (extension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
            if (trimmed.Length is < 2 or > 8
                || trimmed.Any(static character => !char.IsAsciiLetterOrDigit(character)))
            {
                return "avi";
            }

            return trimmed;
        }

        private static bool HasContainerSignature(string path, string format, out string problem)
        {
            problem = string.Empty;
            try
            {
                using FileStream stream = File.OpenRead(path);
                byte[] header = new byte[12];
                if (stream.Read(header, 0, header.Length) != header.Length)
                {
                    problem = "The recording file is too short to hold a container header.";
                    return false;
                }

                if (string.Equals(format, "mp4", StringComparison.OrdinalIgnoreCase))
                {
                    if (header[4] != (byte)'f' || header[5] != (byte)'t'
                        || header[6] != (byte)'y' || header[7] != (byte)'p')
                    {
                        problem = "The recording file does not start with an MP4 ftyp box.";
                        return false;
                    }

                    return true;
                }

                if (string.Equals(format, "avi", StringComparison.OrdinalIgnoreCase))
                {
                    if (header[0] != (byte)'R' || header[1] != (byte)'I'
                        || header[2] != (byte)'F' || header[3] != (byte)'F'
                        || header[8] != (byte)'A' || header[9] != (byte)'V'
                        || header[10] != (byte)'I' || header[11] != (byte)' ')
                    {
                        problem = "The recording file does not start with a RIFF/AVI header.";
                        return false;
                    }

                    return true;
                }

                problem = $"Unknown recording container format '{format}'.";
                return false;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                problem = "Could not read the recording file: " + exception.Message;
                return false;
            }
        }
    }

    private sealed record ActivePress(TestPress Press, double ReleaseAtSeconds);
}
