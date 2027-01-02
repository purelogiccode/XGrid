using System;
using System.Collections.Generic;
using System.Threading;

namespace XGrid.Core.Xemu;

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
/// configuration and the separate game window. All members are called on the
/// UI thread; the only background work is a 500 ms liveness poll.
/// </summary>
public sealed class XemuCoreSession : IDisposable
{
    private const long FocusRetryMilliseconds = 10_000;

    private readonly Lock _gate = new();
    private readonly Lock _inputGate = new();
    private IXemuCoreRuntime? _runtime;
    private XemuInputSink? _input;
    private Timer? _monitor;
    private volatile bool _gameWindowReported;
    private volatile bool _gameWindowFocused;
    private bool _keepWindowAboveFrontend;
    private IntPtr _frontendWindow;
    private IntPtr _gameWindow;
    private IntPtr _gameWindowFrontend;
    private long _gameWindowFocusDeadline;
    private long _stopDeadline;
    private bool _stopping;
    private bool _stopDeadlineReported;
    private bool _startWaitReported;
    private uint _coreEventSequence;
    private int _polling;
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
    /// speed. The shared input section is written immediately by the core's
    /// speed request; the control channel is the fallback for launches without
    /// the input section.
    /// </summary>
    public bool HasSpeedReadback => HasInputSink || _runtime?.Playback is not null;

    /// <summary>Gets the core's current speed multiplier (1 is real time).</summary>
    public int SpeedMultiplier
    {
        get
        {
            lock (_inputGate)
            {
                if (_input is not null)
                {
                    return _input.ReadSpeed();
                }
            }

            if (_runtime?.Playback is { } playback)
            {
                return playback.SpeedMultiplier;
            }

            return 1;
        }
    }

    /// <summary>Reads one pad's rumble output from the core.</summary>
    /// <param name="port">Xbox port index, 0 to 3.</param>
    /// <returns>The latest strengths and sequence, or the default value when unavailable.</returns>
    public XemuInputSink.RumbleReport ReadRumble(int port)
    {
        lock (_inputGate)
        {
            return _input?.ReadRumble(port) ?? default;
        }
    }

    /// <summary>Publishes one pad's button state to the core's input sink.</summary>
    /// <param name="port">Xbox port index, 0 to 3.</param>
    /// <param name="buttons">xemu's XID button mask.</param>
    public void WritePadButtons(int port, uint buttons)
    {
        lock (_inputGate)
        {
            _input?.Write(port, buttons, 0, 0, 0, 0, 0, 0);
        }
    }

    /// <summary>Reads the core's relative mouse motion and buttons.</summary>
    /// <returns>The accumulated motion since the previous read and held buttons.</returns>
    public XemuInputSink.MouseReport ReadMouseInput()
    {
        lock (_inputGate)
        {
            return _input?.ReadMouse() ?? default;
        }
    }

    /// <summary>
    /// Enables or disables click-to-capture of the mouse in the core game
    /// window for the mouse stick and mouse button bindings.
    /// </summary>
    /// <param name="requested">True when the active input wants the mouse.</param>
    public void SetMouseCaptureRequested(bool requested)
    {
        lock (_inputGate)
        {
            _input?.SetMouseCaptureRequested(requested);
        }
    }

    /// <summary>
    /// Gets a value indicating whether the shell publishes pads to this launch.
    /// A Chihiro launch reads its cabinet controls through the core's SDL
    /// path, so the shell must not also poll or rumble host pads.
    /// </summary>
    public bool HasInputSink
    {
        get
        {
            lock (_inputGate)
            {
                return _input is not null;
            }
        }
    }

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
    /// Gets the core's media probe controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ICoreMedia? Media => _runtime?.Media;

    /// <summary>
    /// Gets the core's memory-unit controls, or null when the running core
    /// cannot reach them (an older build or a failed control channel).
    /// </summary>
    public ICoreMemoryCards? MemoryCards => _runtime?.MemoryCards;

    /// <summary>
    /// Gets the core's recording controls, or null when the
    /// running core cannot reach them (a failed control channel or an older build).
    /// </summary>
    public ICoreRecorder? Recorder => _runtime?.Recorder;

    /// <summary>
    /// Gets the core's input recording and replay controls, or null when the
    /// running core cannot reach them (a failed control channel or an older build).
    /// </summary>
    public ICoreInputRecording? InputRecording => _runtime?.InputRecording;

    /// <summary>Gets the core's frame-hash service, or null when unavailable.</summary>
    public ICoreFrameHash? FrameHash => _runtime?.FrameHash;

    /// <summary>Gets the core's scripted cheat service, or null when unavailable.</summary>
    public ICoreCheats? Cheats => _runtime?.Cheats;

    /// <summary>Reads the running machine's diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the running core filled the snapshot.</returns>
    public bool TryGetCoreStatistics(out CoreStatistics stats)
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is null)
        {
            stats = default;
            return false;
        }

        return runtime.TryGetCoreStatistics(out stats);
    }

    /// <summary>Reads the running machine's extended diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the running core filled the snapshot.</returns>
    public bool TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats)
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is null)
        {
            stats = default;
            return false;
        }

        return runtime.TryGetExtendedCoreStatistics(out stats);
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
        lock (_inputGate)
        {
            _input?.Write(port, buttons, lx, ly, rx, ry, lt, rt);
        }
    }

    /// <summary>Publishes one port's Steel Battalion controller state.</summary>
    /// <param name="port">Xbox port index, 0 to 3.</param>
    /// <param name="state">Steel Battalion controller state.</param>
    public void SetSbcPad(int port, SbcPadState state)
    {
        lock (_inputGate)
        {
            _input?.WriteSbc(port, state);
        }
    }

    /// <summary>
    /// Sets the frontend window that the running core window must stay above.
    /// </summary>
    /// <param name="window">Native shell window handle, or zero when unavailable.</param>
    public void SetFrontendWindow(IntPtr window)
    {
        if (window == _frontendWindow)
        {
            return;
        }

        _frontendWindow = window;
        _gameWindowFrontend = IntPtr.Zero;
    }

    /// <summary>Brings the core's own game window to the foreground.</summary>
    /// <returns>True when a live core window was found and focused.</returns>
    public bool TryFocusCoreWindow()
    {
        IXemuCoreRuntime? runtime = _runtime;
        if (runtime is null)
        {
            return false;
        }

        IntPtr window;
        try
        {
            window = runtime is XemuCoreProcess process
                ? process.TryFindWindow()
                : IntPtr.Zero;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }

        if (window == IntPtr.Zero)
        {
            return false;
        }

        _ = KeepGameWindowAbove(window);
        _gameWindowReported = true;
        _gameWindowFocusDeadline = Environment.TickCount64 + FocusRetryMilliseconds;
        _gameWindowFocused = false;
        if (XemuHostWindow.TryFocus(window))
        {
            _gameWindowFocused = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns whether a launch owns a game window the shell should try to
    /// focus. The counters-only display sink is headless and has no visible
    /// core window.
    /// </summary>
    /// <param name="launch">Validated launch settings.</param>
    /// <returns>True when the shell should focus the core window.</returns>
    internal static bool ShouldFocusGameWindow(XemuLaunchSettings launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        return !launch.DisplaySinkCountersOnly && XemuHostWindow.IsSupported;
    }

    /// <summary>Starts the core and its separate top-level game window.</summary>
    /// <param name="launch">Validated launch settings.</param>
    public void Start(XemuLaunchSettings launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_runtime is not null)
        {
            throw new InvalidOperationException("The core is already running.");
        }

        bool gameWindowExpected = ShouldFocusGameWindow(launch);
        _gameWindowReported = !gameWindowExpected;
        // A counters-only (headless) run has no game window to focus; on X11
        // an XSetInputFocus against the hidden core window is a fatal BadMatch.
        _gameWindowFocused = !gameWindowExpected;
        _keepWindowAboveFrontend = gameWindowExpected;
        _gameWindow = IntPtr.Zero;
        _gameWindowFrontend = IntPtr.Zero;
        _gameWindowFocusDeadline = 0;
        _coreEventSequence = 0;

        // The core owns the picture. The shell never creates a frame reader;
        // filters and the overlay are selected through the core command channel/env.
        bool publishesPads;
        lock (_inputGate)
        {
            _input?.Dispose();
            _input = null;
            if (XemuInputSink.IsSupported && !string.IsNullOrWhiteSpace(launch.InputSinkName))
            {
                _input = new XemuInputSink(launch.InputSinkName);
                // Publish neutral states immediately so the core never reads garbage.
                _input.WriteNeutral();
                _input.SetMouseCaptureRequested(launch.MouseCaptureRequested);
            }

            publishesPads = _input is not null;
        }

        if (publishesPads)
        {
            Log?.Invoke(this, "Four player pads are published to the core.");
        }

        IXemuCoreRuntime runtime;
        try
        {
            runtime = StartProcess(launch);
        }
        catch
        {
            lock (_inputGate)
            {
                _input?.Dispose();
                _input = null;
            }
            throw;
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

    /// <summary>Returns the active host audio backend name, or an empty string.</summary>
    public string GetAudioBackendName()
    {
        return _runtime?.GetAudioBackendName() ?? string.Empty;
    }

    /// <summary>Records a host audio backend choice for the next launch.</summary>
    /// <param name="backend">Backend key understood by the core.</param>
    /// <returns>True when the running core accepted the request.</returns>
    public bool TrySetAudioBackend(string backend)
    {
        return _runtime?.TrySetAudioBackend(backend) == true;
    }

    /// <summary>Records a host audio device choice for the next launch.</summary>
    /// <param name="device">Backend-specific device name.</param>
    /// <returns>True when the running core accepted the request.</returns>
    public bool TrySetAudioDevice(string device)
    {
        return _runtime?.TrySetAudioDevice(device) == true;
    }

    /// <summary>Reopens the running host audio output endpoint.</summary>
    /// <returns>True when the running core reopened the endpoint.</returns>
    public bool TryReopenAudio()
    {
        return _runtime?.TryReopenAudio() == true;
    }

    /// <summary>Sets the running host audio output volume.</summary>
    /// <param name="volume">Output gain from 0 to 1.</param>
    /// <returns>True when the running core accepted the volume.</returns>
    public bool TrySetAudioVolume(double volume)
    {
        return _runtime?.TrySetAudioVolume(volume) == true;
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

    /// <summary>Turns the core-drawn statistics overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetStatsOverlay(bool enabled)
    {
        return _runtime?.TrySetStatsOverlay(enabled) == true;
    }

    /// <summary>Turns the core-drawn input display overlay on or off.</summary>
    /// <param name="enabled">True to draw the input display.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetInputOverlay(bool enabled)
    {
        return _runtime?.TrySetInputOverlay(enabled) == true;
    }

    /// <summary>Changes the core-drawn overlay style while the machine runs.</summary>
    /// <param name="position">Corner: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.</param>
    /// <param name="scale">Glyph scale: 0 automatic, 1 to 4 fixed.</param>
    /// <param name="opacity">Background opacity, 20 to 100 percent.</param>
    /// <param name="detail">Detail: 0 compact, 1 standard, 2 full.</param>
    /// <param name="intervalMs">Minimum update interval, 100 to 2000 ms.</param>
    /// <param name="margin">Distance from the picture edge, 0 to 96 pixels.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetOverlayOptions(int position, int scale, int opacity, int detail, int intervalMs, int margin)
    {
        return _runtime?.TrySetOverlayOptions(position, scale, opacity, detail, intervalMs, margin) == true;
    }

    /// <summary>Caps presented frames per second (-1 is Auto, 0 is unlimited).</summary>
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

    /// <summary>Applies integer scaling and signed overscan to a running core.</summary>
    /// <param name="integerScale">True to use whole-multiple scaling.</param>
    /// <param name="overscan">Signed percentage: positive crops, negative adds a border (-20 to 20).</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return _runtime?.TrySetGeometry(integerScale, overscan) == true;
    }

    /// <summary>Applies the picture aspect ratio and fit mode to a running core.</summary>
    /// <param name="aspect">auto, native, 4x3 or 16x9.</param>
    /// <param name="fit">scale, center or stretch.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetAspectFit(string aspect, string fit)
    {
        return _runtime?.TrySetAspectFit(aspect, fit) == true;
    }

    /// <summary>Applies the exclusive-fullscreen preference to a running core.</summary>
    /// <param name="exclusive">True to request exclusive fullscreen.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetFullscreenExclusive(bool exclusive)
    {
        return _runtime?.TrySetFullscreenExclusive(exclusive) == true;
    }

    /// <summary>Applies per-edge cropping to a running core.</summary>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetCrop(int left, int right, int top, int bottom)
    {
        return _runtime?.TrySetCrop(left, right, top, bottom) == true;
    }

    /// <summary>Applies host-forced anisotropic filtering to a running core.</summary>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetAnisotropy(int anisotropy)
    {
        return _runtime?.TrySetAnisotropy(anisotropy) == true;
    }

    /// <summary>Enables or disables presentation anti-aliasing on a running core.</summary>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetFxaa(bool enabled)
    {
        return _runtime?.TrySetFxaa(enabled) == true;
    }

    /// <summary>Applies the downsampling target to a running core.</summary>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetDownsample(int factor)
    {
        return _runtime?.TrySetDownsample(factor) == true;
    }

    /// <summary>Selects or disables the Vulkan shader preset on a running core.</summary>
    /// <param name="preset">Preset path (.slangp), or empty to disable.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetShaderPreset(string? preset)
    {
        return _runtime?.TrySetShaderPreset(preset) == true;
    }

    /// <summary>Applies the shader preset tuning text to a running core.</summary>
    /// <param name="parameters">Semicolon-separated name=value pairs, or empty to reset.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetShaderPresetParams(string? parameters)
    {
        return _runtime?.TrySetShaderPresetParams(parameters) == true;
    }

    /// <summary>Selects the Vulkan presentation mode on a running core.</summary>
    /// <param name="mode">auto, vsync, mailbox, immediate or vrr.</param>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetPresentMode(string mode)
    {
        return _runtime?.TrySetPresentMode(mode) == true;
    }

    /// <summary>Applies HDR output settings to a running core.</summary>
    /// <returns>True when the running core accepted the change.</returns>
    public bool TrySetHdr(
        bool enabled,
        string format,
        int paperWhiteNits,
        int peakWhiteNits,
        string toneMap)
    {
        return _runtime?.TrySetHdr(enabled, format, paperWhiteNits, peakWhiteNits, toneMap) == true;
    }

    /// <summary>
    /// Gets guest memory access for the running core over the control channel,
    /// or null when the running core does not expose the command.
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

        if (events.Count == 0)
        {
            return;
        }

        // Advance past every polled event, including coalesced statistics
        // ticks, so the next poll does not read them again.
        _coreEventSequence = events[events.Count - 1].Sequence;
        foreach (CoreEvent coreEvent in CoalesceMonitorEvents(events))
        {
            OnCoreEvent(coreEvent);
        }
    }

    /// <summary>
    /// Keeps only the newest statistics tick in one monitor poll batch. The
    /// core emits a tick every 100 ms while the session polls every 250 ms, so
    /// earlier ticks in the same batch would only trigger duplicate STATS
    /// requests and UI callbacks for the same live snapshot.
    /// </summary>
    /// <param name="events">Events polled in sequence order.</param>
    /// <returns>The events to deliver, preserving their order.</returns>
    internal static IReadOnlyList<CoreEvent> CoalesceMonitorEvents(
        IReadOnlyList<CoreEvent> events)
    {
        int statsTicks = 0;
        CoreEvent? newestTick = null;
        for (int index = 0; index < events.Count; index++)
        {
            CoreEvent coreEvent = events[index];
            if (coreEvent.Code == CoreEventCode.StatsTick)
            {
                statsTicks++;
                newestTick = coreEvent;
            }
        }

        if (statsTicks <= 1 || newestTick is null)
        {
            return events;
        }

        var delivered = new List<CoreEvent>(events.Count - statsTicks + 1);
        for (int index = 0; index < events.Count; index++)
        {
            CoreEvent coreEvent = events[index];
            if (coreEvent.Code != CoreEventCode.StatsTick
                || coreEvent.Sequence == newestTick.Sequence)
            {
                delivered.Add(coreEvent);
            }
        }

        return delivered;
    }

    private void OnCoreEvent(CoreEvent coreEvent)
    {
        if (coreEvent.Code == CoreEventCode.StatsTick)
        {
            // A stats tick is flow control for the shell's statistics mirror,
            // not an Activity entry. Skip the Serilog line so the 10 Hz tick
            // does not flood the rolling log.
            CoreEventReceived?.Invoke(this, coreEvent);
            return;
        }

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
        runtime.InputRecording?.StopRecording();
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

    /// <summary>Reads the core's diagnostics snapshot when the control channel is ready.</summary>
    /// <param name="diagnostics">Receives the snapshot when the call succeeds.</param>
    public bool TryGetDiagnostics(out CoreDiagnostics diagnostics)
    {
        diagnostics = null!;
        IXemuCoreRuntime? runtime = _runtime;
        return runtime is not null && runtime.TryGetDiagnostics(out diagnostics);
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
                _stopDeadline = Environment.TickCount64 + 10000;
                _stopDeadlineReported = false;
            }

            // Dispose is the one place a blocking wait is correct: the core
            // must not outlive the shell window. A paused machine cannot run
            // the shutdown path, so resume it first.
            _ = runtime.Playback?.TrySetPaused(false, out _);
            runtime.Recorder?.Stop();
            runtime.InputRecording?.StopRecording();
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
                // Never tear down a live GL/Vulkan swapchain: the driver can
                // fault while it is still in use. The process is exiting.
                Serilog.Log.Warning("The core did not stop; leaving its game window open until process exit");
            }
        }

        _monitor?.Dispose();
        _monitor = null;
        lock (_inputGate)
        {
            _input?.Dispose();
            _input = null;
        }
        _runtime?.Dispose();
        _runtime = null;
    }

    private bool KeepGameWindowAbove(IntPtr window)
    {
        IntPtr frontend = _frontendWindow;
        if (!_keepWindowAboveFrontend || frontend == IntPtr.Zero || window == IntPtr.Zero)
        {
            return false;
        }

        if (_gameWindow == window && _gameWindowFrontend == frontend)
        {
            return true;
        }

        if (!XemuHostWindow.TryKeepAbove(window, frontend))
        {
            return false;
        }

        _gameWindow = window;
        _gameWindowFrontend = frontend;
        Serilog.Log.Debug(
            "core window 0x{Window:X} kept above shell window 0x{Frontend:X}",
            window.ToInt64(),
            frontend.ToInt64());
        return true;
    }

    private void FocusGameWindow(IXemuCoreRuntime runtime)
    {
        IntPtr frontend = _frontendWindow;
        bool needsOwner = _keepWindowAboveFrontend
                          && frontend != IntPtr.Zero
                          && (_gameWindow == IntPtr.Zero || _gameWindowFrontend != frontend);

        // A window that was found but refused the foreground gets another
        // chance while it finishes creating. The retry window is bounded so a
        // later click on the shell is not stolen back on every poll.
        bool canFocus = !_gameWindowFocused
                        && (!_gameWindowReported
                            || Environment.TickCount64 <= _gameWindowFocusDeadline);
        if (!needsOwner && !canFocus)
        {
            return;
        }

        IntPtr window;
        try
        {
            window = runtime is XemuCoreProcess process
                ? process.TryFindWindow()
                : IntPtr.Zero;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            return;
        }

        if (window == IntPtr.Zero)
        {
            Serilog.Log.Debug("core window not found yet (pid {ProcessId})", runtime.ProcessId);
            return;
        }

        _ = KeepGameWindowAbove(window);
        if (!canFocus)
        {
            return;
        }

        if (!_gameWindowReported)
        {
            _gameWindowReported = true;
            _gameWindowFocusDeadline = Environment.TickCount64 + FocusRetryMilliseconds;
            Serilog.Log.Debug("core window 0x{Window:X} found", window.ToInt64());
            Log?.Invoke(this, "The game is running in its own window.");
        }

        if (XemuHostWindow.TryFocus(window))
        {
            _gameWindowFocused = true;
            Serilog.Log.Debug("core window 0x{Window:X} focused", window.ToInt64());
        }
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) != 0)
        {
            // A slow control request must not queue overlapping liveness
            // callbacks; the active poll finishes and the next tick runs.
            return;
        }

        try
        {
            IXemuCoreRuntime? runtime = _runtime;
            if (runtime is null)
            {
                return;
            }

            if (runtime.IsRunning)
            {
                if (_stopping && Environment.TickCount64 > _stopDeadline)
                {
                    if (!_stopDeadlineReported)
                    {
                        _stopDeadlineReported = true;
                        Log?.Invoke(this, "The core did not close in time; terminating it.");
                        runtime.Kill();
                    }

                    return;
                }

                if (!_startWaitReported
                    && !_gameWindowReported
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

                if (runtime is XemuCoreProcess process)
                {
                    PollCoreEvents(process);
                }

                FocusGameWindow(runtime);
                return;
            }

            Finish(runtime);
        }
        catch (ObjectDisposedException exception)
        {
            Serilog.Log.Debug(exception, "The core session was disposed while the start timer was queued");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private void Finish(IXemuCoreRuntime runtime)
    {
        // The guest can power itself off without going through Stop(), so make
        // sure an active recording is finalized.
        runtime.Recorder?.Stop();
        runtime.InputRecording?.StopRecording();

        int exitCode;
        bool requested;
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
            _coreEventSequence = 0;
            _keepWindowAboveFrontend = false;
            _gameWindow = IntPtr.Zero;
            _gameWindowFrontend = IntPtr.Zero;
        }

        // The runtime is detached from the session above, so read the tail
        // through this local before it is disposed. The output readers may
        // still be flushing the crash handler's last lines.
        if (runtime is XemuCoreProcess process)
        {
            process.WaitForOutput();
        }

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
        lock (_inputGate)
        {
            _input?.Dispose();
            _input = null;
        }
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
