using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace XGrid.Core.Xemu;

/// <summary>
/// Hosts the core inside the shell's own process. The machine runs on the
/// core's thread; the shell keeps presenting the shared-section frames and
/// publishing the pad exactly as it does for a separate process.
/// </summary>
public sealed class XemuInProcessRuntime : IXemuCoreRuntime
{
    private readonly XemuLaunchSettings _settings;
    private readonly XemuInProcessCore _core;
    private readonly string _configPath;
    private long _startedAt;
    private long _stoppedAt;
    private int? _exitCode;
    private IntPtr _window;

    /// <summary>Creates a runtime for one launch.</summary>
    /// <param name="settings">Validated launch settings.</param>
    /// <param name="core">Loaded core DLL.</param>
    public XemuInProcessRuntime(XemuLaunchSettings settings, XemuInProcessCore core)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(core);
        _settings = settings;
        _core = core;
        _configPath = XemuCoreProcess.WriteConfiguration(settings);
        SaveStates = new InProcessSaveStateService(core);
        Playback = new InProcessPlayback(core);
        Discs = new InProcessDiscs(core);
        MemoryCards = new InProcessMemoryCards(core);
        Recorder = new InProcessRecorder(core);
        InputRecording = new InProcessInputRecording(core);
    }

    /// <summary>
    /// Gets or sets the sink for core events. It runs on the core thread.
    /// </summary>
    public Action<CoreEvent>? EventReceived { get; set; }

    /// <summary>Gets the core version string.</summary>
    public string Version => _core.Version;

    /// <summary>Gets the generated configuration path.</summary>
    public string ConfigPath => _configPath;

    /// <inheritdoc />
    public bool IsRunning => _core.IsRunning;

    /// <inheritdoc />
    public int ExitCode
    {
        get
        {
            if (_exitCode is { } cached)
            {
                return cached;
            }

            if (_core.IsRunning)
            {
                return 0;
            }

            // The run loop has returned; joining releases the thread handle.
            _exitCode = _core.Join();
            _stoppedAt = Stopwatch.GetTimestamp();
            return _exitCode.Value;
        }
    }

    /// <inheritdoc />
    public TimeSpan Uptime
    {
        get
        {
            if (_startedAt == 0)
            {
                return TimeSpan.Zero;
            }

            long end = _stoppedAt != 0 ? _stoppedAt : Stopwatch.GetTimestamp();
            return Stopwatch.GetElapsedTime(_startedAt, end);
        }
    }

    /// <inheritdoc />
    public int ProcessId => Environment.ProcessId;

    /// <inheritdoc />
    public bool IsInProcess => true;

    /// <inheritdoc />
    public ISaveStateService SaveStates { get; }

    /// <inheritdoc />
    public ICorePlayback? Playback { get; }

    /// <inheritdoc />
    public ICoreDiscs? Discs { get; }

    /// <inheritdoc />
    public ICoreMemoryCards? MemoryCards { get; }

    /// <inheritdoc />
    public ICoreRecorder? Recorder { get; }

    /// <inheritdoc />
    public ICoreInputRecording? InputRecording { get; }

    /// <inheritdoc />
    public bool TryGetCoreStatistics(out CoreStatistics stats)
    {
        if (_core.IsRunning)
        {
            return _core.TryGetStatistics(out stats);
        }

        stats = default;
        return false;
    }

    /// <inheritdoc />
    public bool TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats)
    {
        if (_core.IsRunning)
        {
            return _core.TryGetExtendedStatistics(out stats);
        }

        stats = default;
        return false;
    }

    /// <inheritdoc />
    public bool TrySubscribeStatistics(int intervalMs)
    {
        return _core.TrySubscribeStatistics(intervalMs);
    }

    /// <inheritdoc />
    public void Start()
    {
        IReadOnlyList<string> extra = XemuCoreProcess.BuildExtraArguments(_settings);

        // Subscribe before starting the machine: the core keeps one
        // process-wide callback, and a previous launch's callback must be
        // replaced first.
        _ = _core.SetEventSink(coreEvent => EventReceived?.Invoke(coreEvent));

        // Crash reports land beside the core's other files. The ABI call is the
        // reliable path: the loaded library's CRT does not see the shell's
        // environment changes.
        _ = _core.SetCrashDirectory(Path.Combine(_settings.WorkingDirectory, "dumps"));

        int status = _core.Start(
            _configPath,
            _settings.DisplaySinkName,
            _settings.InputSinkName,
            extra);
        if (status != 0)
        {
            throw new XemuConfigurationException(status switch
            {
                -1 => "The in-process core can run one machine per shell. Restart XGrid to use in-process features, or switch Core hosting to Separate process.",
                -2 => "The in-process core rejected the configuration path.",
                -3 => "The in-process core rejected the command line.",
                _ => $"The in-process core refused to start (status {status}).",
            })
            {
                CoreStatus = status,
            };
        }

        _startedAt = Stopwatch.GetTimestamp();
        _stoppedAt = 0;
        _exitCode = null;

        // The core owns the picture. Apply the shell's selection now; the
        // separate-process path receives the same values through the environment.
        _ = _core.SetPresentationFilter(
            XemuPresentationFilter.ToCoreValue(_settings.PresentationFilter));
        _ = _core.SetFpsOverlay(_settings.FpsOverlay);
        _ = _core.SetDiagnosticOverlay(_settings.DiagnosticOverlay);
        _ = _core.SetFrameRateLimit(_settings.FrameRateLimit);
        _ = _core.SetFrameSkip(_settings.FrameSkip);
        _ = _core.SetColorAdjust(
            _settings.Brightness,
            _settings.Contrast,
            _settings.Saturation,
            _settings.Gamma);
        _ = _core.SetGeometry(_settings.IntegerScale, _settings.Overscan);
    }

    /// <inheritdoc />
    public bool TrySetSpeed(int multiplier)
    {
        return _core.SetSpeed(multiplier) == 0;
    }

    /// <inheritdoc />
    public bool TrySetPresentationFilter(string filter)
    {
        return _core.SetPresentationFilter(XemuPresentationFilter.ToCoreValue(filter));
    }

    /// <inheritdoc />
    public string GetAudioBackendName()
    {
        return _core.GetAudioBackendName();
    }

    /// <inheritdoc />
    public bool TrySetAudioBackend(string backend)
    {
        return _core.SetAudioBackend(backend);
    }

    /// <inheritdoc />
    public bool TrySetAudioDevice(string device)
    {
        return _core.SetAudioDevice(device);
    }

    /// <inheritdoc />
    public bool TryReopenAudio()
    {
        return _core.ReopenAudio();
    }

    /// <inheritdoc />
    public bool TrySetFpsOverlay(bool enabled)
    {
        return _core.SetFpsOverlay(enabled);
    }

    /// <inheritdoc />
    public bool TrySetDiagnosticOverlay(bool enabled)
    {
        return _core.SetDiagnosticOverlay(enabled);
    }

    /// <inheritdoc />
    public bool TrySetFrameRateLimit(int fps)
    {
        return _core.SetFrameRateLimit(fps);
    }

    /// <inheritdoc />
    public bool TrySetFrameSkip(bool enabled)
    {
        return _core.SetFrameSkip(enabled);
    }

    /// <inheritdoc />
    public bool TrySetColorAdjust(int brightness, int contrast, int saturation, int gamma)
    {
        return _core.SetColorAdjust(brightness, contrast, saturation, gamma);
    }

    /// <inheritdoc />
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return _core.SetGeometry(integerScale, overscan);
    }

    /// <inheritdoc />
    public ICoreMemory? Memory => _core;

    /// <inheritdoc />
    public bool TryRequestScreenshot()
    {
        return _core.RequestScreenshot();
    }

    /// <summary>
    /// Returns the core's own game window if it exists yet, without blocking.
    /// The window is created on the core's thread a second or two after start.
    /// </summary>
    /// <returns>The window handle, or <see cref="IntPtr.Zero"/>.</returns>
    /// <remarks>
    /// Only the core's own window is considered: the core gives it the
    /// <c>XGridCore</c> title. SDL also creates helper windows in this process,
    /// so a title match is safer than a class-only search. The title read is
    /// bounded by a short timeout.
    /// </remarks>
    public IntPtr TryFindWindow()
    {
        if (!XemuHostWindow.IsSupported || !_core.IsRunning)
        {
            return IntPtr.Zero;
        }

        if (_window != IntPtr.Zero && OperatingSystem.IsWindows()
            && !Win32Window.IsWindow(_window))
        {
            _window = IntPtr.Zero;
        }

        if (_window == IntPtr.Zero)
        {
            // The core always titles its game window XGridCore. Do not fall
            // back to a size search here: the shell's own window shares this
            // process and would be the largest match.
            _window = XemuWindowLocator.FindTitled(Environment.ProcessId, "XGridCore");
        }

        return _window;
    }

    /// <inheritdoc />
    public void RequestStop()
    {
        _core.RequestStop();
    }

    /// <inheritdoc />
    public void Kill()
    {
        // A thread cannot be terminated safely, so the request is repeated and
        // the session reports that the machine did not stop.
        _core.RequestStop();
        if (!_core.IsRunning)
        {
            _ = ExitCode;
        }
    }

    /// <inheritdoc />
    public string ReadLogTail(int maxChars)
    {
        // The in-process core shares the shell's streams and keeps no log file
        // of its own; the shell's activity log carries the session messages.
        _ = maxChars;
        return string.Empty;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _core.Dispose();
    }
}
