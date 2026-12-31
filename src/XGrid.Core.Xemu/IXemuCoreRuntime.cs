using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// One running core in its own process. The session drives the runtime over
/// the loopback control channel.
/// </summary>
public interface IXemuCoreRuntime : IDisposable
{
    /// <summary>Gets a value indicating whether the machine is alive.</summary>
    bool IsRunning { get; }

    /// <summary>Gets the exit code once the machine has stopped.</summary>
    int ExitCode { get; }

    /// <summary>Gets how long the machine has been running.</summary>
    TimeSpan Uptime { get; }

    /// <summary>Gets the operating-system process id that hosts the machine.</summary>
    int ProcessId { get; }

    /// <summary>
    /// Gets the core's save-state controls, or null when the running core
    /// cannot reach them.
    /// </summary>
    ISaveStateService? SaveStates { get; }

    /// <summary>
    /// Gets the core's pause/step controls, or null when the running core (or
    /// an older core build) cannot reach them.
    /// </summary>
    ICorePlayback? Playback { get; }

    /// <summary>
    /// Gets the core's disc-change controls, or null when the running core
    /// (or an older core build) cannot reach them.
    /// </summary>
    ICoreDiscs? Discs { get; }

    /// <summary>
    /// Gets the core's media probe and browse controls, or null when the core
    /// build cannot reach them. A running session can identify a swapped disc
    /// without opening it in the shell.
    /// </summary>
    ICoreMedia? Media { get; }

    /// <summary>
    /// Gets the core's memory-unit controls, or null when the running core
    /// (or an older core build) cannot reach them.
    /// </summary>
    ICoreMemoryCards? MemoryCards { get; }

    /// <summary>
    /// Gets the core's recording controls, or null when the running core (or
    /// an older core build) cannot reach them.
    /// </summary>
    ICoreRecorder? Recorder { get; }

    /// <summary>
    /// Gets the core's guest memory access over the control channel, or null
    /// when the running core or an older build cannot reach it.
    /// </summary>
    ICoreMemory? Memory { get; }

    /// <summary>
    /// Gets the core's input recording and replay controls, or null when the
    /// running core or core build cannot reach them.
    /// </summary>
    ICoreInputRecording? InputRecording { get; }

    /// <summary>
    /// Gets the core's frame-hash service for deterministic replay checks, or
    /// null when the running core or core build cannot reach it.
    /// </summary>
    ICoreFrameHash? FrameHash { get; }

    /// <summary>
    /// Gets the core's scripted cheat service, or null when the running core
    /// or core build cannot reach it.
    /// </summary>
    ICoreCheats? Cheats { get; }

    /// <summary>
    /// Reads the running machine's diagnostic counters. Returns false when the
    /// running core or its build does not expose them.
    /// </summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    bool TryGetCoreStatistics(out CoreStatistics stats);

    /// <summary>
    /// Reads the running machine's extended diagnostic counters. Returns false
    /// when the running core or its build does not expose them.
    /// </summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    bool TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats);

    /// <summary>
    /// Reads the running machine's diagnostics snapshot: core identity, host
    /// and renderer strings, recent structured logs and the newest crash report.
    /// Returns false when the running core or core build does not expose the
    /// command.
    /// </summary>
    /// <param name="diagnostics">Receives the snapshot when the call succeeds.</param>
    bool TryGetDiagnostics(out CoreDiagnostics diagnostics);

    /// <summary>
    /// Selects the core-driven statistics tick interval. Zero disables ticks.
    /// Returns false when the running core or its build does not support
    /// subscriptions.
    /// </summary>
    /// <param name="intervalMs">Tick interval in milliseconds.</param>
    bool TrySubscribeStatistics(int intervalMs);

    /// <summary>Starts the machine.</summary>
    void Start();

    /// <summary>
    /// Sets the presentation pace (1 is real time, up to 8). Returns false when
    /// the running core cannot reach its speed control.
    /// </summary>
    /// <param name="multiplier">Speed multiplier.</param>
    bool TrySetSpeed(int multiplier);

    /// <summary>
    /// Selects the core-side presentation filter. Returns false when this
    /// the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="filter">Filter key understood by the core.</param>
    bool TrySetPresentationFilter(string filter);

    /// <summary>
    /// Returns the active host audio backend name, or an empty string when the
    /// core cannot report it.
    /// </summary>
    string GetAudioBackendName();

    /// <summary>
    /// Records a host audio backend choice for the next launch. QEMU builds its
    /// audio backend once, so a running machine cannot replace it.
    /// </summary>
    /// <param name="backend">Backend key understood by the core.</param>
    bool TrySetAudioBackend(string backend);

    /// <summary>
    /// Records a host audio device choice for the next launch.
    /// </summary>
    /// <param name="device">
    /// Backend-specific device or server name; empty selects the system
    /// default on cores that support clearing a selected device.
    /// </param>
    bool TrySetAudioDevice(string device);

    /// <summary>
    /// Reopens the running host audio output endpoint. Returns false when the
    /// active backend cannot re-resolve its device.
    /// </summary>
    bool TryReopenAudio();

    /// <summary>
    /// Applies the picture aspect ratio and fit mode while the machine runs.
    /// </summary>
    /// <param name="aspect">auto, native, 4x3 or 16x9.</param>
    /// <param name="fit">scale, center or stretch.</param>
    bool TrySetAspectFit(string aspect, string fit);

    /// <summary>
    /// Applies the exclusive-fullscreen preference for future fullscreen entries
    /// while the machine runs.
    /// </summary>
    /// <param name="exclusive">True to request exclusive fullscreen.</param>
    bool TrySetFullscreenExclusive(bool exclusive);

    /// <summary>
    /// Sets the running host audio output volume.
    /// </summary>
    /// <param name="volume">Output gain from 0 to 1.</param>
    bool TrySetAudioVolume(double volume);

    /// <summary>
    /// Enables or disables the core-drawn frame-rate overlay. Returns false
    /// when the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="enabled">True to draw the overlay.</param>
    bool TrySetFpsOverlay(bool enabled);

    /// <summary>
    /// Enables or disables the core-drawn diagnostics overlay. Returns false
    /// when the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="enabled">True to draw the diagnostics overlay.</param>
    bool TrySetDiagnosticOverlay(bool enabled);

    /// <summary>
    /// Enables or disables the core-drawn statistics overlay. Returns false
    /// when the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="enabled">True to draw the statistics overlay.</param>
    bool TrySetStatsOverlay(bool enabled);

    /// <summary>
    /// Enables or disables the core-drawn input display overlay. Returns false
    /// when the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="enabled">True to draw the input display.</param>
    bool TrySetInputOverlay(bool enabled);

    /// <summary>
    /// Changes the core-drawn overlay position, scale, opacity, detail, update
    /// interval and margin while the machine runs. Returns false when this
    /// the running core cannot change them live.
    /// </summary>
    /// <param name="position">Corner: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.</param>
    /// <param name="scale">Glyph scale: 0 automatic, 1 to 4 fixed.</param>
    /// <param name="opacity">Background opacity, 20 to 100 percent.</param>
    /// <param name="detail">Detail: 0 compact, 1 standard, 2 full.</param>
    /// <param name="intervalMs">Minimum update interval, 100 to 2000 ms.</param>
    /// <param name="margin">Distance from the picture edge, 0 to 96 pixels.</param>
    bool TrySetOverlayOptions(int position, int scale, int opacity, int detail, int intervalMs, int margin);

    /// <summary>
    /// Caps presented frames per second (-1 Auto follows the active display
    /// refresh; 0 is unlimited). Returns false when
    /// the running core cannot change the limit while the machine runs.
    /// </summary>
    /// <param name="fps">Frame-rate limit.</param>
    bool TrySetFrameRateLimit(int fps);

    /// <summary>
    /// Enables or disables dropping missed presentation deadlines. Returns
    /// false when the running core cannot change it while the machine runs.
    /// </summary>
    /// <param name="enabled">True to skip missed frames.</param>
    bool TrySetFrameSkip(bool enabled);

    /// <summary>
    /// Applies final-blit colour adjustments while the machine runs. Returns
    /// false when the running core cannot change them live.
    /// </summary>
    /// <param name="brightness">Brightness percentage (-100 to 100).</param>
    /// <param name="contrast">Contrast percentage (-100 to 100).</param>
    /// <param name="saturation">Saturation percentage (-100 to 100).</param>
    /// <param name="gamma">Gamma percentage (50 to 300).</param>
    bool TrySetColorAdjust(int brightness, int contrast, int saturation, int gamma);

    /// <summary>
    /// Applies integer scaling and overscan while the machine runs. Returns
    /// false when the running core cannot change them live.
    /// </summary>
    /// <param name="integerScale">True to use whole-multiple scaling.</param>
    /// <param name="overscan">Signed percentage: positive crops each edge, negative adds a border (-20 to 20).</param>
    bool TrySetGeometry(bool integerScale, int overscan);

    /// <summary>
    /// Applies per-edge cropping while the machine runs. Returns false when
    /// the running core cannot change it live.
    /// </summary>
    /// <param name="left">Left crop in console pixels (0 to 96).</param>
    /// <param name="right">Right crop in console pixels (0 to 96).</param>
    /// <param name="top">Top crop in console pixels (0 to 72).</param>
    /// <param name="bottom">Bottom crop in console pixels (0 to 72).</param>
    bool TrySetCrop(int left, int right, int top, int bottom);

    /// <summary>
    /// Applies host-forced anisotropic filtering while the machine runs.
    /// </summary>
    /// <param name="anisotropy">0 for guest-only, or 2, 4, 8 or 16.</param>
    bool TrySetAnisotropy(int anisotropy);

    /// <summary>
    /// Enables or disables presentation anti-aliasing while the machine runs.
    /// </summary>
    /// <param name="enabled">True to enable FXAA.</param>
    bool TrySetFxaa(bool enabled);

    /// <summary>
    /// Applies the downsampling target while the machine runs.
    /// </summary>
    /// <param name="factor">0 off, or 1, 2 or 4 times the console resolution.</param>
    bool TrySetDownsample(int factor);

    /// <summary>
    /// Selects the Vulkan shader preset path while the machine runs. An empty
    /// or null value disables the preset on the command layer.
    /// </summary>
    /// <param name="preset">Preset path (.slangp), or null/empty to disable.</param>
    bool TrySetShaderPreset(string? preset);

    /// <summary>
    /// Selects the Vulkan shader preset tuning text while the machine runs.
    /// </summary>
    /// <param name="parameters">Semicolon-separated name=value pairs, or empty to reset.</param>
    bool TrySetShaderPresetParams(string? parameters);

    /// <summary>
    /// Selects the Vulkan presentation mode while the machine runs. Returns
    /// false when the running core does not support the mode or the request.
    /// </summary>
    /// <param name="mode">auto, vsync, mailbox, immediate or vrr.</param>
    bool TrySetPresentMode(string mode);

    /// <summary>
    /// Applies HDR output settings while the machine runs. Returns false when
    /// the values are invalid or the core refuses the request.
    /// </summary>
    /// <param name="enabled">True to enable HDR output.</param>
    /// <param name="format">hdr10 or scrg.</param>
    /// <param name="paperWhiteNits">Paper-white level in nits (100 to 1000).</param>
    /// <param name="peakWhiteNits">Peak-white level in nits (400 to 4000).</param>
    /// <param name="toneMap">clip or soft.</param>
    bool TrySetHdr(
        bool enabled,
        string format,
        int paperWhiteNits,
        int peakWhiteNits,
        string toneMap);

    /// <summary>
    /// Asks the core to write a screenshot of the current picture. Returns
    /// false when the running core cannot capture the core's picture.
    /// </summary>
    bool TryRequestScreenshot();

    /// <summary>Asks the guest to power off through its own shutdown path.</summary>
    void RequestStop();

    /// <summary>Terminates a machine that ignored <see cref="RequestStop"/>.</summary>
    void Kill();

    /// <summary>Reads the tail of the core's own log.</summary>
    /// <param name="maxChars">Maximum number of characters to return.</param>
    string ReadLogTail(int maxChars);
}
