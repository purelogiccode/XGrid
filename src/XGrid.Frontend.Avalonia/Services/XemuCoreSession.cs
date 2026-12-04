using System;
using System.Collections.Generic;
using System.Threading;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Reports that the core process ended.</summary>
/// <param name="faulted">True when the core exited with a non-zero code.</param>
/// <param name="message">Why it ended, for the shell log.</param>
/// <param name="exitCode">The process exit code.</param>
/// <param name="logTail">The final core log lines, used to classify the exit.</param>
/// <param name="uptime">How long the core ran.</param>
public sealed class XemuCoreStoppedEventArgs(bool faulted, string message, int exitCode,
    string logTail, TimeSpan uptime) : EventArgs
{
    /// <summary>Gets a value indicating whether the core ended unexpectedly.</summary>
    public bool Faulted { get; } = faulted;

    /// <summary>Gets the human-readable reason.</summary>
    public string Message { get; } = message;

    /// <summary>Gets the core's exit code.</summary>
    public int ExitCode { get; } = exitCode;

    /// <summary>Gets the final core log lines.</summary>
    public string LogTail { get; } = logTail;

    /// <summary>Gets how long the core ran.</summary>
    public TimeSpan Uptime { get; } = uptime;
}

/// <summary>
/// Owns one xemu core launch for the shell: the process, its generated
/// configuration and the embedded display. All members are called on the UI
/// thread; the only background work is a 500 ms liveness poll.
/// </summary>
public sealed class XemuCoreSession : IDisposable
{
    private readonly Lock _gate = new();
    private IXemuCoreRuntime? _runtime;
    private XemuWindowEmbedder? _embedder;
    private XemuInputSink? _input;
    private Timer? _monitor;
    private IntPtr _displayHost;
    private int _displayWidth;
    private int _displayHeight;
    private bool _displayVisible = true;
    private bool _takeFocus;
    private bool _overlayDisplay;
    private bool _separateWindow;
    private bool _separateWindowShown;
    private long _stopDeadline;
    private bool _stopping;
    private bool _stopDeadlineReported;
    private int _embedFailures;
    private bool _embedFailureReported;
    private bool _startWaitReported;
    private uint _coreEventSequence;
    private int _eventPollTicks;
    private bool _disposed;

    /// <summary>Creates a session that hosts one core launch.</summary>
    public XemuCoreSession()
    {
    }

    /// <summary>Raised for each shell diagnostic line the shell should log.</summary>
    public event EventHandler<string>? Log;

    /// <summary>Raised for each event the core emits.</summary>
    public event EventHandler<CoreEvent>? CoreEventReceived;

    /// <summary>Raised when the core process ends, by request or on its own.</summary>
    public event EventHandler<XemuCoreStoppedEventArgs>? Stopped;

    /// <summary>Gets a value indicating whether the core process is alive.</summary>
    public bool IsRunning => _runtime?.IsRunning == true;

    /// <summary>
    /// Gets a value indicating whether the shell can read the core's current
    /// speed. In-process uses the ABI; a separate process uses the control
    /// channel, with the shared input section as a fallback.
    /// </summary>
    public bool HasSpeedReadback => _runtime?.Playback is not null || _input is not null;

    /// <summary>Gets the core's current speed multiplier (1 is real time).</summary>
    public int SpeedMultiplier => _runtime?.Playback is { } playback
        ? playback.SpeedMultiplier
        : _input?.ReadSpeed() ?? 1;

    /// <summary>Reads one pad's rumble output from the core.</summary>
    /// <param name="port">Xbox port index, 0 to 3.</param>
    /// <returns>The latest strengths and sequence, or the default value when unavailable.</returns>
    public XemuInputSink.RumbleReport ReadRumble(int port)
    {
        return _input?.ReadRumble(port) ?? default;
    }

    /// <summary>
    /// Gets a value indicating whether the shell publishes pads to this launch.
    /// A Chihiro launch reads its cabinet controls through the core's SDL
    /// path, so the shell must not also poll or rumble host pads.
    /// </summary>
    public bool HasInputSink => _input is not null;

    /// <summary>Gets a value indicating whether the core shares the shell's process.</summary>
    public bool IsInProcess => _runtime?.IsInProcess == true;

    /// <summary>Gets a value indicating whether the core window is embedded in the shell.</summary>
    public bool IsEmbedded => _embedder?.IsEmbedded == true;

    /// <summary>
    /// Gets the core's save-state controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ISaveStateService? SaveStates => _runtime?.SaveStates;

    /// <summary>
    /// Gets the core's pause/step controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ICorePlayback? Playback => _runtime?.Playback;

    /// <summary>
    /// Gets the core's disc-change controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ICoreDiscs? Discs => _runtime?.Discs;

    /// <summary>
    /// Gets the core's memory-unit controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ICoreMemoryCards? MemoryCards => _runtime?.MemoryCards;

    /// <summary>
    /// Gets the core's recording and instant-replay controls, or null when the
    /// running core cannot reach them (a separate process or an older build).
    /// </summary>
    public ICoreRecorder? Recorder => _runtime?.Recorder;

    /// <summary>
    /// Gets the core's input recording and replay controls, or null when the
    /// running core cannot reach them (a separate process or an older build).
    /// </summary>
    public ICoreInputRecording? InputRecording => _runtime?.InputRecording;

    /// <summary>Reads the running machine's diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the running core filled the snapshot.</returns>
    public bool TryGetCoreStatistics(out CoreStatistics stats)
    {
        if (_runtime is null)
        {
            stats = default;
            return false;
        }

        return _runtime.TryGetCoreStatistics(out stats);
    }

    /// <summary>Reads the running machine's extended diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the running core filled the snapshot.</returns>
    public bool TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats)
    {
        if (_runtime is null)
        {
            stats = default;
            return false;
        }

        return _runtime.TryGetExtendedCoreStatistics(out stats);
    }

    /// <summary>
    /// Selects the core-driven statistics tick interval.
    /// </summary>
    /// <param name="intervalMs">Tick interval in milliseconds; zero disables.</param>
    /// <returns>True when the running core accepted the interval.</returns>
    public bool TrySubscribeStatistics(int intervalMs)
    {
        return _runtime?.TrySubscribeStatistics(intervalMs) == true;
    }

    /// <summary>Gets the process id that hosts the core, or 0.</summary>
    public int ProcessId => _runtime?.ProcessId ?? 0;

    /// <summary>Gets how long the core has been running.</summary>
    public TimeSpan Uptime => _runtime?.Uptime ?? TimeSpan.Zero;

    /// <summary>
    /// Reports the shell control that owns the display area. Calling it before
    /// a launch is fine: the window is embedded as soon as both exist.
    /// </summary>
    /// <param name="host">Native host window handle.</param>
    /// <param name="width">Display width in physical pixels.</param>
    /// <param name="height">Display height in physical pixels.</param>
    public void AttachDisplay(IntPtr host, int width, int height)
    {
        if (_disposed)
        {
            return;
        }

        _displayHost = host;
        // The control publishes before its first layout pass (1x1); keep the
        // last meaningful size until the real one arrives.
        if (width >= 64 && height >= 64)
        {
            _displayWidth = width;
            _displayHeight = height;
        }

        FrontendTrace.Write($"display attached hwnd=0x{host.ToInt64():X} {width}x{height}");
        if (_embedder is { IsEmbedded: true } embedder && embedder.IsEmbeddedIn(host))
        {
            embedder.Resize(_displayWidth, _displayHeight);
        }
        else
        {
            // The page host is new (the old one was destroyed), so the core
            // window must be moved into it rather than merely resized. The
            // 250 ms poll does the reparent; this UI call must not wait on the
            // core's window thread.
            _embedFailures = 0;
            _embedFailureReported = false;
            _embedder?.Detach();
        }
    }

    /// <summary>Forwards one pad state to the core.</summary>
    /// <param name="port">Xbox port index, 0 to 3.</param>
    /// <param name="buttons">xemu XID button mask.</param>
    /// <param name="lx">Left stick X.</param>
    /// <param name="ly">Left stick Y.</param>
    /// <param name="rx">Right stick X.</param>
    /// <param name="ry">Right stick Y.</param>
    /// <param name="lt">Left trigger 0..32767.</param>
    /// <param name="rt">Right trigger 0..32767.</param>
    public void SetPad(int port, uint buttons, int lx, int ly, int rx, int ry, int lt, int rt)
    {
        _input?.Write(port, buttons, lx, ly, rx, ry, lt, rt);
    }

    /// <summary>
    /// Gets the embedded core picture window for a canvas-only screenshot.
    /// </summary>
    /// <param name="window">Receives the native core window handle.</param>
    /// <param name="width">Receives the client width in physical pixels.</param>
    /// <param name="height">Receives the client height in physical pixels.</param>
    /// <returns><c>true</c> when the core picture is embedded and visible.</returns>
    public bool TryGetDisplayWindow(out IntPtr window, out int width, out int height)
    {
        if (_embedder is { IsEmbedded: true } embedder)
        {
            return embedder.TryGetDisplayWindow(out window, out width, out height);
        }

        window = IntPtr.Zero;
        width = 0;
        height = 0;
        return false;
    }

    /// <summary>Shows or hides the core picture without stopping the core.</summary>
    /// <param name="visible">True on the console page, false on any other page.</param>
    public void SetDisplayVisible(bool visible)
    {
        _displayVisible = visible;
        _embedder?.SetVisible(visible);
    }

    /// <summary>
    /// Gets a value indicating whether the running picture lives in the core's
    /// own top-level window instead of the shell's game view.
    /// </summary>
    public bool UsesSeparateWindow => _separateWindow;

    /// <summary>Brings the core's own game window to the foreground.</summary>
    /// <returns>True when a live core window was found.</returns>
    public bool TryFocusCoreWindow()
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is null || !_separateWindow)
        {
            return false;
        }

        IntPtr window;
        try
        {
            window = runtime is XemuCoreProcess process
                ? process.TryFindWindow()
                : ((XemuInProcessRuntime)runtime).TryFindWindow();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }

        if (window == IntPtr.Zero)
        {
            return false;
        }

        _separateWindowShown = true;
        XemuWindowEmbedder.Focus(window);
        return true;
    }

    /// <summary>Reports that the display control is gone (page change, closed window).</summary>
    public void DetachDisplay()
    {
        _displayHost = IntPtr.Zero;
        _embedder?.Detach();
    }

    /// <summary>
    /// Starts the core. The display is embedded when a host handle is attached;
    /// until then the core runs with its own window off-screen.
    /// </summary>
    /// <param name="launch">Validated launch settings.</param>
    public void Start(XemuLaunchSettings launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_runtime is not null)
        {
            throw new InvalidOperationException("The core is already running.");
        }

        // Xbox pads and the keyboard travel through the portable shell input
        // sink, so the shell keeps focus. A Chihiro cabinet reads its controls
        // through the core's SDL path and needs focus in the core window.
        _takeFocus = launch.IsChihiro;

        // Vulkan WSI needs a top-level window. The shell hosts the core window
        // as an owned overlay on Windows instead of reparenting it as a child;
        // OpenGL keeps the proven child embedding.
        _overlayDisplay = OperatingSystem.IsWindows()
            && string.Equals(launch.Renderer, GraphicsSettings.RendererVulkan,
                             StringComparison.OrdinalIgnoreCase);
        _separateWindow = launch.SeparateWindow;
        _separateWindowShown = false;

        // The core owns the picture. The shell never creates a frame reader;
        // filters and the overlay are selected through the core ABI/env.
        if (XemuInputSink.IsSupported && !string.IsNullOrWhiteSpace(launch.InputSinkName))
        {
            _input = new XemuInputSink(launch.InputSinkName);
            // Publish neutral states immediately so the core never reads garbage.
            _input.WriteNeutral();
            Log?.Invoke(this, "Four player pads are published to the core.");
        }

        IXemuCoreRuntime runtime;
        if (string.Equals(launch.HostMode, "in-process", StringComparison.OrdinalIgnoreCase))
        {
            XemuInProcessRuntime? inProcess = StartInProcess(launch);
            if (inProcess is not null)
            {
                runtime = inProcess;
            }
            else
            {
                runtime = StartProcess(launch);
            }
        }
        else
        {
            runtime = StartProcess(launch);
        }

        lock (_gate)
        {
            _runtime = runtime;
            _stopping = false;
            _stopDeadlineReported = false;
        }

        Log?.Invoke(this, "The core owns the picture; the shell does not read frames.");

        _monitor = new Timer(_ => Poll(), null, 250, 250);
        _startWaitReported = false;
    }

    /// <summary>Sets the presentation pace for a running core (1 is real time).</summary>
    /// <param name="multiplier">Speed multiplier from 1 to 8.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetSpeed(int multiplier)
    {
        return _runtime?.TrySetSpeed(multiplier) == true;
    }

    /// <summary>Selects the core-side presentation filter for a running core.</summary>
    /// <param name="filter">Filter key from <see cref="XemuPresentationFilter"/>.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetPresentationFilter(string filter)
    {
        return _runtime?.TrySetPresentationFilter(filter) == true;
    }

    /// <summary>Turns the core-drawn frame-rate overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetFpsOverlay(bool enabled)
    {
        return _runtime?.TrySetFpsOverlay(enabled) == true;
    }

    /// <summary>Turns the core-drawn diagnostics overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetDiagnosticOverlay(bool enabled)
    {
        return _runtime?.TrySetDiagnosticOverlay(enabled) == true;
    }

    /// <summary>Caps presented frames per second (0 is unlimited).</summary>
    /// <param name="fps">Frame-rate limit.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetFrameRateLimit(int fps)
    {
        return _runtime?.TrySetFrameRateLimit(fps) == true;
    }

    /// <summary>Enables or disables dropping missed presentation deadlines.</summary>
    /// <param name="enabled">True to skip missed frames.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetFrameSkip(bool enabled)
    {
        return _runtime?.TrySetFrameSkip(enabled) == true;
    }

    /// <summary>Applies final-blit colour adjustments to a running core.</summary>
    /// <param name="brightness">Brightness percentage (-100 to 100).</param>
    /// <param name="contrast">Contrast percentage (-100 to 100).</param>
    /// <param name="saturation">Saturation percentage (-100 to 100).</param>
    /// <param name="gamma">Gamma percentage (50 to 300).</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetColorAdjust(int brightness, int contrast, int saturation, int gamma)
    {
        return _runtime?.TrySetColorAdjust(brightness, contrast, saturation, gamma) == true;
    }

    /// <summary>Applies integer scaling and overscan cropping to a running core.</summary>
    /// <param name="integerScale">True to use whole-multiple scaling.</param>
    /// <param name="overscan">Percentage cropped from every edge (0 to 20).</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return _runtime?.TrySetGeometry(integerScale, overscan) == true;
    }

    /// <summary>
    /// Gets guest memory access for the running core, or null when the hosting
    /// mode cannot reach it. In-process runs expose it; separate-process runs
    /// do not have a control channel yet.
    /// </summary>
    public ICoreMemory? Memory => _runtime?.Memory;

    /// <summary>Queues a core-side screenshot of the running picture.</summary>
    /// <returns>True when the running core accepted the request.</returns>
    public bool TryRequestScreenshot()
    {
        return _runtime?.TryRequestScreenshot() == true;
    }

    /*
     * Core events arrive on the core thread. The session log handler marshals
     * to the UI thread, and Serilog is thread-safe, so both paths are safe.
     */
    private void PollCoreEvents(XemuCoreProcess process)
    {
        if (!process.TryReadEvents(_coreEventSequence,
                                   out IReadOnlyList<CoreEvent> events,
                                   out string problem))
        {
            if (!string.IsNullOrEmpty(problem))
            {
                Serilog.Log.Debug("Core event poll failed: {Problem}", problem);
            }

            return;
        }

        foreach (CoreEvent coreEvent in events)
        {
            _coreEventSequence = coreEvent.Sequence;
            OnCoreEvent(coreEvent);
        }
    }

    private void OnCoreEvent(CoreEvent coreEvent)
    {
        string text = coreEvent.Format();
        if (coreEvent.IsError)
        {
            Serilog.Log.Error("Core event: {Message}", text);
        }
        else if (coreEvent.IsWarning)
        {
            Serilog.Log.Warning("Core event: {Message}", text);
        }
        else
        {
            Serilog.Log.Information("Core event: {Message}", text);
        }

        CoreEventReceived?.Invoke(this, coreEvent);
    }

    private XemuInProcessRuntime? StartInProcess(XemuLaunchSettings launch)
    {
        XemuInProcessCore? core = XemuInProcessCore.TryLoad(launch.CorePath, out string libraryPath);
        if (core is null)
        {
            Log?.Invoke(this, "The in-process core library is not available; starting a separate core process.");
            return null;
        }

        try
        {
            var runtime = new XemuInProcessRuntime(launch, core);
            runtime.EventReceived = OnCoreEvent;
            runtime.Start();
            Log?.Invoke(this, $"Emulator started in-process ({libraryPath}).");
            return runtime;
        }
        catch (XemuConfigurationException exception)
        {
            core.Dispose();
            if (exception.CoreStatus == -1)
            {
                // Expected: the library can host one machine per process.
                // Later launches normally use a separate process, not an error.
                Serilog.Log.Information(
                    "The in-process core already ran a machine this session; using a separate core process.");
                Log?.Invoke(this,
                    "The console restarted in a separate core process (the in-process core is single-use per session).");
            }
            else
            {
                Serilog.Log.Warning(exception, "The in-process core did not start");
                Log?.Invoke(this, "The in-process core did not start: " + exception.Message
                                  + " Starting a separate core process for this session.");
            }

            return null;
        }
    }

    private XemuCoreProcess StartProcess(XemuLaunchSettings launch)
    {
        var process = new XemuCoreProcess(launch);
        process.Start();
        Log?.Invoke(this, $"Emulator started (pid {process.ProcessId}).");
        return process;
    }

    /// <summary>
    /// Asks the core to power off. The close request is the core's own
    /// shutdown path; the liveness poll reports the stop and terminates the
    /// process if it does not exit within eight seconds.
    /// </summary>
    public void Stop()
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is null)
        {
            return;
        }

        lock (_gate)
        {
            _stopping = true;
            _stopDeadline = Environment.TickCount64 + 8000;
            _stopDeadlineReported = false;
        }

        // A paused machine cannot process the shutdown path; resume first.
        _ = runtime.Playback?.TrySetPaused(false, out _);

        // Finalize an active recording before the picture loop stops; otherwise the
        // file header and index would stay unwritten.
        runtime.Recorder?.Stop();
        runtime.Recorder?.StopReplay();
        runtime.RequestStop();
    }

    /// <summary>Writes the core's log tail into the shell log.</summary>
    public void LogTail()
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is not null)
        {
            LogTail(runtime.ReadLogTail(2048));
        }
    }

    private void LogTail(string tail)
    {
        if (tail.Length == 0)
        {
            return;
        }

        foreach (string line in tail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Log?.Invoke(this, "[core] " + line);
        }
    }

    /// <summary>Stops the core and releases the process and display handles.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is not null)
        {
            lock (_gate)
            {
                _stopping = true;
            }

            // Dispose is the one place a blocking wait is correct: the core
            // must not outlive the shell window. A paused machine cannot run
            // the shutdown path, so resume it first.
            _ = runtime.Playback?.TrySetPaused(false, out _);
            runtime.Recorder?.Stop();
            runtime.Recorder?.StopReplay();
            runtime.RequestStop();
            long deadline = Environment.TickCount64 + 10000;
            while (runtime.IsRunning && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
            }

            if (runtime.IsRunning)
            {
                runtime.Kill();
                long killDeadline = Environment.TickCount64 + 2000;
                while (runtime.IsRunning && Environment.TickCount64 < killDeadline)
                {
                    Thread.Sleep(50);
                }
            }

            bool stopped = !runtime.IsRunning;
            Finish(runtime);
            if (!stopped)
            {
                // Never reparent a live GL window: the driver can fault while
                // its swapchain is still in use. The process is exiting.
                Serilog.Log.Warning("The in-process core did not stop; leaving its display attached until process exit");
                _monitor?.Dispose();
                _monitor = null;
                _input?.Dispose();
                _input = null;
                _runtime?.Dispose();
                _runtime = null;
                return;
            }
        }

        _monitor?.Dispose();
        _monitor = null;
        _input?.Dispose();
        _input = null;
        _embedder?.Dispose();
        _embedder = null;
        _runtime?.Dispose();
        _runtime = null;
    }

    private void FocusSeparateWindow(IXemuCoreRuntime runtime)
    {
        if (_separateWindowShown)
        {
            return;
        }

        IntPtr window;
        try
        {
            window = runtime is XemuCoreProcess process
                ? process.TryFindWindow()
                : ((XemuInProcessRuntime)runtime).TryFindWindow();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            return;
        }

        if (window == IntPtr.Zero)
        {
            return;
        }

        _separateWindowShown = true;
        XemuWindowEmbedder.Focus(window);
        Log?.Invoke(this, "The game is running in its own window.");
    }

    private void TryEmbed()
    {
        IXemuCoreRuntime? runtime;
        lock (_gate)
        {
            runtime = _runtime;
        }

        if (runtime is null)
        {
            return;
        }

        if (_separateWindow)
        {
            FocusSeparateWindow(runtime);
            return;
        }

        if (!XemuWindowEmbedder.IsSupported)
        {
            return;
        }

        IntPtr host;
        lock (_gate)
        {
            if (_displayHost == IntPtr.Zero || _embedder?.IsEmbedded == true)
            {
                return;
            }

            host = _displayHost;
        }

        if (runtime is not (XemuCoreProcess or XemuInProcessRuntime))
        {
            // The display host exists before the console is powered on.
            return;
        }

        // The window appears a second or two after the core starts; the 250 ms
        // poll retries, so the UI thread never waits for it. Never hold _gate
        // while looking: the core shares this process, and a title or message
        // query can wait on the core's busy boot thread.
        IntPtr window;
        try
        {
            window = runtime is XemuCoreProcess process
                ? process.TryFindWindow()
                : ((XemuInProcessRuntime)runtime).TryFindWindow();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            // The session stopped while the lookup was running.
            return;
        }

        if (window == IntPtr.Zero)
        {
            FrontendTrace.Write($"core window not found yet (pid {runtime.ProcessId})");
            return;
        }

        lock (_gate)
        {
            if (_displayHost != host || _embedder?.IsEmbedded == true)
            {
                return;
            }

            FrontendTrace.Write($"embed check host=0x{host.ToInt64():X} child=0x{window.ToInt64():X}");

            try
            {
                _embedder ??= new XemuWindowEmbedder();
                _embedder.TakeFocus = _takeFocus;
                _embedder.Overlay = _overlayDisplay;
                _embedder.Embed(host, window, _displayWidth, _displayHeight);
                // The embed may arrive while the user is on another page.
                _embedder.SetVisible(_displayVisible);
                _embedFailures = 0;
                _embedFailureReported = false;
                FrontendTrace.Write($"core window 0x{window.ToInt64():X} embedded in 0x{host.ToInt64():X}");
                Log?.Invoke(this, "Emulator display attached.");
            }
            catch (XemuConfigurationException exception)
            {
                // A fresh core can briefly expose a window handle that is
                // already being recreated. The next poll picks up the final
                // window; only a repeated failure is worth the activity log.
                _embedFailures++;
                Serilog.Log.Debug(exception, "The core display could not be attached");
                FrontendTrace.Write("embed failed: " + exception.Message);
                if (_embedFailures >= 3 && !_embedFailureReported)
                {
                    _embedFailureReported = true;
                    Log?.Invoke(this, "Could not attach the core display: " + exception.Message);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The timer callback must never fault: a display integration
                // failure should leave the game running and retry on the next
                // tick, not take down the shell.
                _embedder?.Dispose();
                _embedder = null;
                Serilog.Log.Warning(exception, "Unexpected core display failure");
                FrontendTrace.Write("embed failed: " + exception.Message);
                Log?.Invoke(this, "Could not attach the core display: " + exception.Message);
            }
        }
    }

    private void Poll()
    {
        try
        {
            IXemuCoreRuntime? runtime = _runtime;
            if (runtime is null)
            {
                return;
            }

            _embedder?.Reposition();

            if (runtime.IsRunning)
            {
                if (_stopping && Environment.TickCount64 > _stopDeadline)
                {
                    if (!_stopDeadlineReported)
                    {
                        _stopDeadlineReported = true;
                        Log?.Invoke(this, runtime.IsInProcess
                            ? "The in-process core did not stop in time; it is still shutting down."
                            : "The core did not close in time; terminating it.");
                        runtime.Kill();
                    }

                    return;
                }

                if (!_startWaitReported
                    && _embedder?.IsEmbedded != true
                    && runtime.Uptime > TimeSpan.FromSeconds(15))
                {
                    // A window normally appears in one to three seconds. This is
                    // a diagnostic, not a stop: a slow boot may still recover,
                    // and the shell stays responsive so the user can stop it.
                    _startWaitReported = true;
                    Log?.Invoke(
                        this,
                        "The emulator has not created its display yet. Stop the console and try again if the picture stays blank.");
                }

                if ((++_eventPollTicks % 4) == 0 &&
                    runtime is XemuCoreProcess process)
                {
                    PollCoreEvents(process);
                }

                TryEmbed();
                return;
            }

            Finish(runtime);
        }
        catch (ObjectDisposedException exception)
        {
            Serilog.Log.Debug(exception, "The core session was disposed while the start timer was queued");
        }
    }

    private void Finish(IXemuCoreRuntime runtime)
    {
        // The guest can power itself off without going through Stop(), so make
        // sure an active recording is finalized and the replay ring is released.
        runtime.Recorder?.Stop();
        runtime.Recorder?.StopReplay();

        int exitCode;
        bool requested;
        XemuWindowEmbedder? embedder = null;
        lock (_gate)
        {
            if (_runtime != runtime)
            {
                return;
            }

            _runtime = null;
            requested = _stopping;
            exitCode = runtime.ExitCode;
            _monitor?.Dispose();
            _monitor = null;
            if (!runtime.IsRunning)
            {
                embedder = _embedder;
                _embedder = null;
            }
        }

        // Reparenting can wait on the core's window thread; never do it while
        // holding the session lock, or a stuck core freezes the UI.
        embedder?.Dispose();

        // The runtime is detached from the session above, so read the tail
        // through this local before it is disposed.
        string tail = runtime.ReadLogTail(2048);
        bool faulted = !requested && exitCode != 0;
        string message = requested
            ? $"The emulator stopped after {runtime.Uptime.TotalSeconds:F1} s."
            : faulted
                ? DescribeFault(exitCode, tail)
                : "The emulator powered off.";

        LogTail(tail);
        Stopped?.Invoke(this,
            new XemuCoreStoppedEventArgs(faulted, message, exitCode, tail, runtime.Uptime));
        runtime.Dispose();
    }

    /// <summary>
    /// Builds the crash summary and appends the core's last log line, which is
    /// often the only explanation when the native process aborts.
    /// </summary>
    /// <param name="exitCode">Process exit code.</param>
    /// <param name="tail">Tail of the core log.</param>
    /// <returns>A one-line crash summary.</returns>
    internal static string DescribeFault(int exitCode, string tail)
    {
        string message = $"The emulator exited unexpectedly (code {exitCode}).";
        string[] lines = tail.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int index = lines.Length - 1; index >= 0; index--)
        {
            string line = lines[index];
            if (line.Length == 0)
            {
                continue;
            }

            const int maximum = 400;
            if (line.Length > maximum)
            {
                line = line[..maximum] + "...";
            }

            return message + " " + line;
        }

        return message;
    }
}
