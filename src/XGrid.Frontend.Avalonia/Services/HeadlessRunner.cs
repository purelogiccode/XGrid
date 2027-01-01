using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Runs the console without the Avalonia shell, for automation and benchmark
/// jobs. The core still renders off-screen: the host display sink publishes
/// frames into a shared section, and this runner counts them without
/// presenting. The run ends on a wall-clock limit, a frame limit, a guest
/// power-off or Ctrl+C.
/// </summary>
public static class HeadlessRunner
{
    /// <summary>The run completed and the core shut down cleanly.</summary>
    public const int Success = 0;

    /// <summary>The core failed to start or ended with an error.</summary>
    public const int CoreFailure = 1;

    /// <summary>The settings, firmware or media could not be used.</summary>
    public const int ConfigurationError = 2;

    /// <summary>The core ran but published no frames (HEADLESS without a picture).</summary>
    public const int NoFrames = 3;

    /// <summary>Runs the console headlessly and prints one report line per field.</summary>
    /// <param name="options">Parsed command-line switches, without errors.</param>
    /// <returns>A process exit code; see the constants on this class.</returns>
    public static int Run(LaunchArguments options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.HasErrors)
        {
            foreach (string error in options.Errors)
            {
                HeadlessConsole.WriteError("xgrid: " + error);
            }

            return ConfigurationError;
        }

        EmulatorSettings stored = new SettingsStore().Load();
        if (options.CorePath is { Length: > 0 } corePath && !File.Exists(corePath))
        {
            return Fail("The emulator binary was not found: " + corePath);
        }

        string? configuredCore = options.CorePath
                                 ?? XemuPaths.ResolveCore(stored.XemuCorePath, stored.CoreSelection);
        string? unsupportedCore = CoreCapabilities.DescribeHeadlessUnsupported(configuredCore);
        if (unsupportedCore is not null)
        {
            return Fail(unsupportedCore);
        }

        string? disc = options.DiscPath
                       ?? (string.IsNullOrWhiteSpace(stored.DvdPath) ? null : stored.DvdPath);
        if (disc is not null && !File.Exists(disc) && !Directory.Exists(disc))
        {
            return Fail("The disc image does not exist: " + disc);
        }

        if (disc is not null
            && Path.GetExtension(disc).Equals(".xbe", StringComparison.OrdinalIgnoreCase)
            && !XboxGameFolder.TryResolve(disc, out _, out _))
        {
            return Fail("A loose .xbe is not bootable; use a game folder with default.xbe or wrap it in an ISO or CHD image.");
        }

        EmulatorSettings settings = BuildEffectiveSettings(
            stored,
            disc,
            options,
            out uint gameRegion,
            out GameIdentity identity);
        // A per-title core override can still select Core2 even when the global
        // selection is the primary core; reject it before opening any sink.
        unsupportedCore = CoreCapabilities.DescribeHeadlessUnsupported(
            XemuPaths.ResolveCore(settings.XemuCorePath, settings.CoreSelection));
        if (unsupportedCore is not null)
        {
            return Fail(unsupportedCore);
        }

        if (options.AudioBackend is null)
        {
            // A headless run has no device to play into; tests and benchmarks
            // should not depend on the host audio device.
            settings.Audio.Backend = AudioSettings.BackendNone;
            settings.Audio.Device = string.Empty;
        }

        string workingDirectory = Path.Combine(SettingsStore.ResolveDirectory(), "xemu");
        string? problem = XemuLaunchPlan.DescribeProblem(settings, disc, workingDirectory);
        if (problem is not null)
        {
            return Fail(problem);
        }

        (int width, int height) = ResolveWindowSize(settings.Graphics.StartupSize);
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
                settings,
                disc,
                width,
                height,
                workingDirectory,
                gameRegion: gameRegion,
                gameTitleId: identity.TitleId,
                gameXbeTimestamp: identity.ImageTimestamp,
                gameXbeImageSize: identity.ImageSize)
            with
        {
            // Headless always needs the frame sink; it never opens a game
            // window. The runner only reads the frame counter, so the core
            // publishes the header without reading back or copying pixels.
            DisplaySinkName = XemuDisplaySink.CreateName(),
            DisplaySinkCountersOnly = true,
            InputSinkName = (options.PressAtSeconds is not null
                             || options.Presses.Count > 0
                             || options.FramePresses.Count > 0)
                            && XemuInputSink.IsSupported
                ? XemuInputSink.CreateName()
                : string.Empty,
            GdbEnabled = options.GdbEnabled || settings.Developer.GdbEnabled,
            GdbPort = options.GdbPort
                ?? settings.Developer.GdbPort,
            GdbStartPaused = options.GdbWait || settings.Developer.GdbStartPaused,
            GdbAllowRemote = options.GdbRemote || settings.Developer.GdbAllowRemote,
            VSync = false,
            FullscreenOnStartup = false,
            FullscreenExclusive = false,
        };

        return Execute(options, settings, launch, width, height);
    }

    private static EmulatorSettings BuildEffectiveSettings(
        EmulatorSettings stored,
        string? disc,
        LaunchArguments options,
        out uint gameRegion,
        out GameIdentity identity)
    {
        EmulatorSettings settings;
        gameRegion = 0;
        identity = default;
        if (disc is not null && !XemuLaunchPlan.IsChihiroImage(disc))
        {
            GameIdentity? probed = ProbeIdentity(
                options.CorePath ?? XemuPaths.ResolveCore(stored.XemuCorePath, stored.CoreSelection),
                disc);
            if (probed is { } known)
            {
                identity = known;
                gameRegion = known.GameRegion;
            }
            else if (DiscTitleId.TryReadIdentity(disc, out DiscIdentity managed))
            {
                identity = new GameIdentity(
                    managed.TitleId,
                    managed.GameRegion,
                    managed.Version,
                    managed.ImageTimestamp,
                    managed.ImageSize);
                gameRegion = managed.GameRegion;
            }
        }

        if (identity.HasTitleId)
        {
            settings = stored.WithTitleOverride(disc!, identity.TitleId);
        }
        else if (disc is not null)
        {
            settings = stored.WithTitleOverride(disc);
        }
        else
        {
            settings = stored.Clone();
        }

        // The command line has the last word, including over a title override.
        options.ApplyTo(settings);
        if (disc is not null && XemuLaunchPlan.IsChihiroImage(disc))
        {
            settings.Chihiro.Enabled = true;
        }

        return settings;
    }

    /// <summary>
    /// Probes a disc through the machine-less media service. Returns null when
    /// the core is missing, the service cannot start or the image is not
    /// readable, so the caller falls back to the managed reader.
    /// </summary>
    private static GameIdentity? ProbeIdentity(string? corePath, string disc)
    {
        string? resolved = XemuPaths.FindCore(corePath);
        CoreCapabilities? capabilities = CoreCapabilities.Read(resolved);
        if (capabilities is { IsXBased: true }
            && !CoreFeatureSet.For(capabilities).Has(CoreFeature.Media))
        {
            resolved = XemuPaths.FindCore();
        }
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return null;
        }

        string workingDirectory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-media-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using var host = new MediaServiceHost(resolved, workingDirectory);
        if (!host.TryProbe(disc, out CoreMediaInfo? probe, out _) || probe is null)
        {
            return null;
        }

        return new GameIdentity(
            probe.TitleId,
            probe.GameRegion,
            probe.CertificateVersion,
            probe.ImageTimestamp,
            probe.ImageSize);
    }

    private static int Execute(
        LaunchArguments options,
        EmulatorSettings settings,
        XemuLaunchSettings launch,
        int width,
        int height)
    {
        // A frame-limited run has no natural wall-clock end. Keep a generous
        // guard so a title that never flips or a stuck guest cannot hang a
        // benchmark or CI job forever; --seconds still sets an explicit cap.
        TimeSpan? duration = options.Seconds is { } secondsLimit
            ? TimeSpan.FromSeconds(secondsLimit)
            : options.Frames is null && options.GuestFrames is null
                ? TimeSpan.FromSeconds(LaunchArguments.DefaultHeadlessSeconds)
                : TimeSpan.FromMinutes(30);
        long frameLimit = options.Frames ?? 0;
        long guestFrameLimit = options.GuestFrames ?? 0;

        using var sink = new XemuDisplaySink(launch.DisplaySinkName);
        using var session = new XemuCoreSession();
        var exitSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        XemuCoreStoppedEventArgs? stopped = null;
        ExtendedCoreStatistics? coreStats = null;
        long frames = 0;
        ulong lastCounter = 0;
        double firstFrameSeconds = 0;
        double lastFrameSeconds = 0;
        bool cancel = false;

        static void CountFrames(
            XemuDisplaySink source,
            Stopwatch elapsed,
            ref long frameCount,
            ref ulong previousCounter,
            ref double firstFrameTime,
            ref double lastFrameTime)
        {
            if (!source.TryReadCounter(out ulong counter))
            {
                return;
            }

            // The core resets the counter when it recreates the section for a
            // new geometry. Treat that as starting from zero, not as a wrap.
            frameCount += counter >= previousCounter
                ? (long)(counter - previousCounter)
                : (long)counter;
            previousCounter = counter;

            if (frameCount > 0)
            {
                double now = elapsed.Elapsed.TotalSeconds;
                if (firstFrameTime == 0)
                {
                    firstFrameTime = now;
                }

                lastFrameTime = now;
            }
        }

        session.Stopped += (_, args) =>
        {
            stopped = args;
            exitSignal.TrySetResult(true);
        };
        session.Log += (_, message) => HeadlessConsole.WriteLine("xgrid: " + message);
        session.CoreEventReceived += (_, coreEvent) =>
            HeadlessConsole.WriteLine("xgrid: " + coreEvent.Format());

        ConsoleCancelEventHandler cancelHandler = (_, args) =>
        {
            args.Cancel = true;
            cancel = true;
        };

        try
        {
            Console.CancelKeyPress += cancelHandler;
        }
        catch (Exception exception) when (exception is IOException
                                              or InvalidOperationException
                                              or PlatformNotSupportedException)
        {
            Log.Debug(exception, "The headless run cannot receive Ctrl+C");
        }

        try
        {
            try
            {
                session.Start(launch);
            }
            catch (XemuConfigurationException exception)
            {
                Log.Error(exception, "The headless core configuration is invalid");
                return Fail(exception.Message);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or InvalidOperationException)
            {
                Log.Error(exception, "The headless emulator could not start");
                HeadlessConsole.WriteError("xgrid: the emulator could not start: " + exception.Message);
                return CoreFailure;
            }

            string stop = "core";
            string? baseScreenshotPath = options.ScreenshotPath;
            string? screenshotPath = options.ScreenshotPath;
            IReadOnlyList<int> screenshotSeconds = options.ScreenshotAtSeconds;
            IReadOnlyList<long> screenshotFrames = options.ScreenshotAtFrames;
            int screenshotIndex = 0;
            int screenshotFrameIndex = 0;
            bool screenshotCaptured = false;
            string screenshotProblem = string.Empty;
            bool guestStatsSeen = false;
            DateTime guestStatsDeadline = DateTime.UtcNow.AddSeconds(10);
            var presses = new List<HeadlessPress>();
            if (options.PressAtSeconds is { } pressAtSeconds)
            {
                // The old single press remains a shortcut for the A button.
                presses.Add(new HeadlessPress(pressAtSeconds, 0x0001));
            }

            presses.AddRange(options.Presses);
            presses.Sort((left, right) => left.Seconds.CompareTo(right.Seconds));
            int pressIndex = 0;
            int framePressIndex = 0;
            var activePresses = new List<ActiveHeadlessPress>();
            int firstPad = options.PressPad >= 0 ? options.PressPad : 0;
            int lastPad = options.PressPad >= 0 ? options.PressPad : XemuInputSink.PadCount - 1;
            bool padsPressed = false;
            Log.Information(
                "Headless input has {Timed} timed and {Frame} frame presses.",
                presses.Count,
                options.FramePresses.Count);

            void ApplyPresses()
            {
                if (activePresses.Count == 0)
                {
                    if (!padsPressed)
                    {
                        return;
                    }

                    for (int pad = firstPad; pad <= lastPad; pad++)
                    {
                        session.SetPad(pad, 0, 0, 0, 0, 0, 0, 0);
                    }

                    padsPressed = false;
                    return;
                }

                uint combined = 0;
                foreach (ActiveHeadlessPress active in activePresses)
                {
                    combined |= active.Buttons;
                }

                // The EveolutionX dashboard selects "Launch DVD" by default. The
                // keyboard controller owns port 1, so press on every sink pad
                // to reach whichever port the guest reads. A scene that reads
                // all pads as menu input can select one pad instead.
                const uint triggerMasks = (1u << 30) | (1u << 31);
                uint buttonMask = combined & ~triggerMasks;
                int leftTrigger = (combined & (1u << 30)) != 0 ? 32767 : 0;
                int rightTrigger = (combined & (1u << 31)) != 0 ? 32767 : 0;
                for (int pad = firstPad; pad <= lastPad; pad++)
                {
                    session.SetPad(
                        pad, buttonMask, 0, 0, 0, 0, leftTrigger, rightTrigger);
                }

                padsPressed = true;
            }

            void StartPress(uint buttons, long guestFrame, int holdMilliseconds)
            {
                Log.Information(
                    "Headless press 0x{Buttons:X4} at guest frame {Frame}.",
                    buttons,
                    guestFrame);
                long end = clock.ElapsedMilliseconds + Math.Max(1, holdMilliseconds);
                activePresses.Add(new ActiveHeadlessPress(end, buttons));
                ApplyPresses();
            }

            while (!exitSignal.Task.IsCompleted)
            {
                CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);
                if (activePresses.Count > 0)
                {
                    long nowMs = clock.ElapsedMilliseconds;
                    _ = activePresses.RemoveAll(press => nowMs >= press.EndMilliseconds);
                    ApplyPresses();
                }

                if (cancel)
                {
                    stop = "cancel";
                    break;
                }

                if (frameLimit > 0 && frames >= frameLimit)
                {
                    stop = "frames";
                    break;
                }

                while (pressIndex < presses.Count
                       && clock.Elapsed.TotalSeconds >= presses[pressIndex].Seconds)
                {
                    HeadlessPress press = presses[pressIndex];
                    uint buttons = press.Buttons;
                    int hold = press.HoldMilliseconds > 0
                        ? press.HoldMilliseconds
                        : options.PressHoldMilliseconds;
                    pressIndex++;
                    StartPress(buttons, -1, hold);
                }

                if (screenshotSeconds.Count > 0 && screenshotIndex < screenshotSeconds.Count
                    && clock.Elapsed.TotalSeconds >= screenshotSeconds[screenshotIndex])
                {
                    _ = session.Playback?.TrySetPaused(true, out _);
                    Thread.Sleep(50);
                    if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics captureStats))
                    {
                        Log.Information(
                            "Headless screenshot at {Seconds}s, guest frame {Frame}.",
                            screenshotSeconds[screenshotIndex],
                            (long)captureStats.FrameCount);
                    }

                    string framePath = ScreenshotPathForFrame(
                        baseScreenshotPath!, screenshotSeconds[screenshotIndex]);
                    if (TryCaptureScreenshot(
                            session, sink, launch, framePath,
                            out screenshotProblem))
                    {
                        screenshotCaptured = true;
                        screenshotPath = framePath;
                        screenshotIndex++;
                    }
                    else
                    {
                        // The frame is past; retrying the same second would spin
                        // without waiting for the next scheduled capture.
                        stop = "screenshot-failed";
                        break;
                    }

                    if (screenshotIndex >= screenshotSeconds.Count)
                    {
                        stop = "screenshot-seconds";
                        break;
                    }

                    _ = session.Playback?.TrySetPaused(false, out _);
                }

                if (guestFrameLimit > 0 || options.FramePresses.Count > 0
                    || screenshotFrames.Count > 0)
                {
                    if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics live))
                    {
                        if (guestFrameLimit > 0)
                        {
                            guestStatsSeen = true;
                        }

                        while (framePressIndex < options.FramePresses.Count
                               && live.FrameCount >= (ulong)options.FramePresses[framePressIndex].Frame)
                        {
                            HeadlessFramePress press = options.FramePresses[framePressIndex];
                            uint buttons = press.Buttons;
                            int hold = press.HoldMilliseconds > 0
                                ? press.HoldMilliseconds
                                : options.PressHoldMilliseconds;
                            framePressIndex++;
                            StartPress(buttons, (long)live.FrameCount, hold);
                        }

                        while (screenshotFrameIndex < screenshotFrames.Count
                               && live.FrameCount >= (ulong)screenshotFrames[screenshotFrameIndex])
                        {
                            long requested = screenshotFrames[screenshotFrameIndex];
                            screenshotFrameIndex++;
                            _ = session.Playback?.TrySetPaused(true, out _);
                            Thread.Sleep(20);
                            string framePath = ScreenshotPathForFrame(
                                baseScreenshotPath!, requested, "f");
                            if (TryCaptureScreenshot(
                                    session, sink, launch, framePath,
                                    out screenshotProblem))
                            {
                                screenshotCaptured = true;
                                screenshotPath = framePath;
                                Log.Information(
                                    "Headless screenshot at guest frame {Requested}, captured at {Actual}.",
                                    requested,
                                    (long)live.FrameCount);
                            }
                            else
                            {
                                stop = "screenshot-failed";
                                break;
                            }

                            _ = session.Playback?.TrySetPaused(false, out _);
                        }

                        if (string.Equals(stop, "screenshot-failed", StringComparison.Ordinal))
                        {
                            break;
                        }

                        if (screenshotFrames.Count > 0
                            && screenshotFrameIndex >= screenshotFrames.Count)
                        {
                            stop = "screenshot-frames";
                            break;
                        }

                        if (guestFrameLimit > 0 &&
                            live.FrameCount >= (ulong)guestFrameLimit)
                        {
                            // Pause first so the guest cannot advance while the
                            // caller reads the picture. With no screenshot path,
                            // one step then publishes a frame for the capture.
                            _ = session.Playback?.TrySetPaused(true, out _);
                            Thread.Sleep(50);
                            if (screenshotPath is not null)
                            {
                                screenshotCaptured = TryCaptureScreenshot(
                                    session, sink, launch, screenshotPath,
                                    out screenshotProblem);
                            }
                            else
                            {
                                StepAndWaitForFrame(session, sink);
                            }

                            stop = "guest-frames";
                            break;
                        }
                    }
                    else if (guestFrameLimit > 0 && !guestStatsSeen
                             && DateTime.UtcNow >= guestStatsDeadline)
                    {
                        stop = "guest-frames-unavailable";
                        break;
                    }
                }

                if (duration is { } limit && clock.Elapsed >= limit)
                {
                    stop = "duration";
                    break;
                }

                if (!session.IsRunning)
                {
                    break;
                }

                // Poll faster near a frame limit so a short run does not
                // overshoot by several frames at high presentation rates.
                int delay = frameLimit > 0 && frameLimit - frames <= 3 ? 1 : 10;
                Thread.Sleep(delay);
            }

            if (screenshotPath is not null
                && !string.Equals(stop, "core", StringComparison.Ordinal)
                && !string.Equals(stop, "guest-frames-unavailable", StringComparison.Ordinal))
            {
                if (screenshotSeconds.Count > 0)
                {
                    while (screenshotIndex < screenshotSeconds.Count)
                    {
                        _ = session.Playback?.TrySetPaused(true, out _);
                        Thread.Sleep(50);
                        string framePath = ScreenshotPathForFrame(
                            baseScreenshotPath!, screenshotSeconds[screenshotIndex]);
                        if (!TryCaptureScreenshot(
                                session, sink, launch, framePath,
                                out screenshotProblem))
                        {
                            break;
                        }

                        screenshotCaptured = true;
                        screenshotPath = framePath;
                        screenshotIndex++;
                    }
                }
                else if (!screenshotCaptured)
                {
                    _ = session.Playback?.TrySetPaused(true, out _);
                    Thread.Sleep(50);
                    screenshotCaptured = TryCaptureScreenshot(
                        session, sink, launch, screenshotPath, out screenshotProblem);
                }
            }

            if (session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics snapshot))
            {
                coreStats = snapshot;
            }

            session.Stop();
            if (!exitSignal.Task.Wait(TimeSpan.FromSeconds(12)))
            {
                HeadlessConsole.WriteError("xgrid: the emulator did not shut down in time.");
                return CoreFailure;
            }

            CountFrames(sink, clock, ref frames, ref lastCounter, ref firstFrameSeconds, ref lastFrameSeconds);
            double seconds = clock.Elapsed.TotalSeconds;
            long presented = frames;
            double frameWindow = lastFrameSeconds - firstFrameSeconds;
            double fps = presented > 1 && frameWindow > 0
                ? (presented - 1) / frameWindow
                : seconds > 0
                    ? presented / seconds
                    : 0;
            int exitCode = stopped?.ExitCode ?? -1;
            int result = Success;
            if (stopped is null || stopped.Faulted || exitCode != 0)
            {
                result = CoreFailure;
            }
            else if (presented == 0
                     && !string.Equals(launch.Renderer, GraphicsSettings.RendererNull, StringComparison.Ordinal)
                     && !string.Equals(stop, "cancel", StringComparison.Ordinal))
            {
                result = NoFrames;
            }
            else if (string.Equals(stop, "guest-frames-unavailable", StringComparison.Ordinal))
            {
                result = CoreFailure;
                HeadlessConsole.WriteError(
                    "xgrid: the core does not expose guest frame statistics; use --frames or --seconds.");
            }
            else if (string.Equals(stop, "duration", StringComparison.Ordinal)
                     && (frameLimit > 0 || guestFrameLimit > 0))
            {
                result = CoreFailure;
                HeadlessConsole.WriteError(
                    "xgrid: the frame-limited run hit its wall-clock guard before reaching the limit; use --seconds to choose a longer cap or a scene that flips frames.");
            }
            else if (screenshotPath is not null && !screenshotCaptured)
            {
                result = CoreFailure;
                HeadlessConsole.WriteError("xgrid: " + screenshotProblem);
            }

            var report = new HeadlessReport
            {
                Core = launch.CorePath,
                Disc = string.IsNullOrEmpty(launch.DvdPath) ? null : launch.DvdPath,
                Renderer = launch.Renderer,
                SurfaceScale = launch.SurfaceScale,
                Filtering = launch.Filtering,
                PresentationFilter = settings.Filter,
                Width = width,
                Height = height,
                Audio = launch.AudioBackend,
                Frames = presented,
                GuestFrames = coreStats?.FrameCount,
                Seconds = seconds,
                FirstFrameSeconds = firstFrameSeconds,
                Fps = fps,
                FrameTimeP50Ms = coreStats?.FrameTimeP50Milliseconds,
                FrameTimeP95Ms = coreStats?.FrameTimeP95Milliseconds,
                FrameTimeP99Ms = coreStats?.FrameTimeP99Milliseconds,
                OnePercentLowFps = coreStats?.OnePercentLowFps,
                PresentLateCount = coreStats?.PresentLateCount,
                PresentLateMaxMs = coreStats?.PresentLateMaxMilliseconds,
                InputLatencySamples = coreStats is { InputLatencySamples: > 0 } inputStats
                    ? inputStats.InputLatencySamples
                    : null,
                InputLatencyP50Ms = coreStats is { InputLatencySamples: > 0 } inputP50
                    ? inputP50.InputLatencyP50Milliseconds
                    : null,
                InputLatencyP95Ms = coreStats is { InputLatencySamples: > 0 } inputP95
                    ? inputP95.InputLatencyP95Milliseconds
                    : null,
                InputLatencyP99Ms = coreStats is { InputLatencySamples: > 0 } inputP99
                    ? inputP99.InputLatencyP99Milliseconds
                    : null,
                InputLatencyMaxMs = coreStats is { InputLatencySamples: > 0 } inputMax
                    ? inputMax.InputLatencyMaxMilliseconds
                    : null,
                CaptureMs = coreStats?.CaptureMicroseconds / 1000.0,
                ReadbackMs = coreStats?.ReadbackMicroseconds / 1000.0,
                EncodeMs = coreStats?.EncodeMicroseconds / 1000.0,
                ShaderCompileMs = coreStats?.ShaderCompileMilliseconds,
                PipelineCompileMs = coreStats?.PipelineCompileMilliseconds,
                RecordQueueDepth = coreStats?.RecordQueueDepth,
                RecordDroppedFrames = coreStats?.RecordDroppedFrames,
                DisplayHz = coreStats?.DisplayHz,
                PresentationMode = string.IsNullOrEmpty(coreStats?.PresentModeText)
                    ? null
                    : coreStats.Value.PresentModeText,
                HdrMode = string.IsNullOrEmpty(coreStats?.PresentModeText)
                    ? null
                    : coreStats.Value.HdrModeText,
                TextureUploads = coreStats?.TextureUploads,
                SurfaceDownloads = coreStats?.SurfaceDownloads,
                SurfaceUploads = coreStats?.SurfaceUploads,
                SurfaceToTextureFallbacks = coreStats?.SurfaceToTextureFallbacks,
                ShaderGenerations = coreStats?.ShaderGenerations,
                Screenshot = screenshotCaptured ? screenshotPath : null,
                Stop = stop,
                ExitCode = exitCode,
                Result = result,
            };

            HeadlessConsole.WriteLine(report.ToText().TrimEnd());
            if (options.SummaryPath is { } summaryPath
                && !TryWriteSummary(summaryPath, report.ToJson()))
            {
                return CoreFailure;
            }

            if (result == NoFrames)
            {
                HeadlessConsole.WriteError(
                    "xgrid: the core published no frames; check the renderer and the core build.");
            }

            return result;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private sealed record ActiveHeadlessPress(long EndMilliseconds, uint Buttons);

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

    private static string ScreenshotPathForFrame(string basePath, int seconds)
    {
        return ScreenshotPathForFrame(basePath, seconds, "s");
    }

    private static string ScreenshotPathForFrame(string basePath, long value, string suffix)
    {
        string directory = Path.GetDirectoryName(basePath) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(basePath);
        string extension = Path.GetExtension(basePath);
        if (string.IsNullOrEmpty(extension))
        {
            extension = ".png";
        }

        return Path.Combine(directory, $"{name}-{value}{suffix}{extension}");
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

            if (!session.TryRequestScreenshot())
            {
                problem = "The core cannot capture a screenshot.";
                return false;
            }

            // The core serves a screenshot after the next presented frame. A
            // single step makes that frame deterministic even while paused.
            StepAndWaitForFrame(session, sink);
            Thread.Sleep(20);

            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            var stableLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            while (DateTime.UtcNow < deadline)
            {
                foreach (string candidate in Directory.GetFiles(directory, "*.png"))
                {
                    if (existing.Contains(candidate))
                    {
                        continue;
                    }

                    // Wait for the core to finish writing before copying.
                    long length = new FileInfo(candidate).Length;
                    if (length == 0)
                    {
                        continue;
                    }

                    if (!stableLengths.TryGetValue(candidate, out long previous)
                        || previous != length)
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
                        catch (IOException)
                        {
                            // The core's copy is no longer needed; one leftover
                            // file is harmless.
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }

                        return true;
                    }
                    catch (IOException)
                    {
                        // The core may still be writing the file.
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }

                Thread.Sleep(20);
            }

            problem = "The core did not write a screenshot.";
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

    private static bool TryWriteSummary(string path, string json)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                _ = Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, json);
            HeadlessConsole.WriteLine("xgrid: summary=" + path);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Error(exception, "Could not write the headless summary to {Path}", path);
            HeadlessConsole.WriteError("xgrid: could not write the summary: " + exception.Message);
            return false;
        }
    }

    private static (int Width, int Height) ResolveWindowSize(string startupSize)
    {
        int separator = startupSize.IndexOf('x', StringComparison.Ordinal);
        if (separator > 0
            && int.TryParse(
                startupSize.AsSpan(0, separator),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int width)
            && int.TryParse(
                startupSize.AsSpan(separator + 1),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int height)
            && width >= 64
            && height >= 64)
        {
            return (width, height);
        }

        // "last_used" has no prior session in a fresh automation folder.
        return (640, 480);
    }

    private static int Fail(string message)
    {
        HeadlessConsole.WriteError("xgrid: " + message);
        return ConfigurationError;
    }
}
