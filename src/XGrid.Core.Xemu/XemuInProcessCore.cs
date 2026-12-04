using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// The in-process core: <c>xgrid_core.dll</c> loaded into the shell's own
/// process. Frames and pad state use the same shared sections as the
/// out-of-process core, so the session's presentation path does not change.
/// </summary>
/// <remarks>
/// QEMU keeps global state that is initialised once, so a process hosts one
/// machine: <see cref="Start"/> is accepted once and the library stays loaded
/// for the life of the shell. Loading a DLL (not the EXE) is deliberate - the
/// Windows loader initialises a DLL's CRT, which an EXE loaded with
/// <c>LoadLibrary</c> does not do.
/// </remarks>
public sealed class XemuInProcessCore : IDisposable, ICoreMemory
{
    private const string LibraryFileName = "xgrid_core.dll";
    private const uint ProtocolVersion = 1;
    private const uint WindowFullscreenCommandId = 50;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StartDelegate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string configPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? displaySink,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? inputSink,
        IntPtr extraArgv,
        int extraArgc);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void StopDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NameRequestDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XmuAttachDelegate(
        int player,
        int slot,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XmuSlotDelegate(int player, int slot);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XmuPathDelegate(int player, int slot, IntPtr buffer, UIntPtr size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntValueDelegate(int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ColorAdjustDelegate(
        int brightness,
        int contrast,
        int saturation,
        int gamma);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GeometryDelegate(int integerScale, int overscan);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MemoryReadDelegate(uint address, IntPtr buffer, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MemoryWriteDelegate(uint address, IntPtr buffer, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MemoryHashDelegate(uint address, uint size, out uint hash);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint MemorySizeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidIntDelegate(int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NoArgIntDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr NoArgStringDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr IndexedStringDelegate(int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void StringValueDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void EventCallback(IntPtr coreEvent, IntPtr opaque);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetEventCallbackDelegate(EventCallback? callback, IntPtr opaque);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEvent
    {
        public uint Version;
        public uint Type;
        public uint Level;
        public uint Sequence;
        public ulong TimestampMs;
        public int Value;
        public uint Code;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)]
        public byte[] Subsystem;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] Message;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RecordStartDelegate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int fps,
        int quality);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ReplayStartDelegate(int seconds, int fps, int quality);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StatisticsDelegate(out CoreStatistics stats);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ExtendedStatisticsDelegate(ref ExtendedCoreStatistics stats, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StatsSubscribeDelegate(int intervalMs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CommandDelegate(ref NativeCommand command, out NativeCommandResult result);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCommand
    {
        public uint Version;
        public uint Id;
        public uint Argc;
        public int Arg0;
        public int Arg1;
        public int Arg2;
        public int Arg3;
        public IntPtr Text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCommandResult
    {
        public int Status;
        public int Value;
        public IntPtr Data;
        public uint Size;
        public IntPtr Text;
        public IntPtr Release;
        public IntPtr ReleaseOpaque;
    }

    private readonly IntPtr _library;
    private readonly StartDelegate _start;
    private readonly StopDelegate _requestStop;
    private readonly IntDelegate _isRunning;
    private readonly IntDelegate _exitCode;
    private readonly IntDelegate _join;
    private readonly VersionDelegate _version;
    private readonly AbiVersionDelegate? _abiVersion;
    private readonly NameRequestDelegate? _snapshotSave;
    private readonly NameRequestDelegate? _snapshotLoad;
    private readonly NameRequestDelegate? _snapshotDelete;
    private readonly NoArgIntDelegate? _snapshotRefresh;
    private readonly NoArgIntDelegate? _snapshotStatus;
    private readonly NoArgIntDelegate? _snapshotCount;
    private readonly NoArgStringDelegate? _snapshotError;
    private readonly IndexedStringDelegate? _snapshotName;
    private readonly IntValueDelegate? _setPaused;
    private readonly NoArgIntDelegate? _frameStep;
    private readonly IntValueDelegate? _setSpeed;
    private readonly NoArgIntDelegate? _getSpeed;
    private readonly IntValueDelegate? _setPresentFilter;
    private readonly VoidIntDelegate? _setFpsOverlay;
    private readonly VoidIntDelegate? _setDiagnosticOverlay;
    private readonly IntValueDelegate? _setFpsLimit;
    private readonly VoidIntDelegate? _setFrameSkip;
    private readonly ColorAdjustDelegate? _setColorAdjust;
    private readonly GeometryDelegate? _setGeometry;
    private readonly MemoryReadDelegate? _memoryRead;
    private readonly MemoryWriteDelegate? _memoryWrite;
    private readonly MemoryHashDelegate? _memoryHash;
    private readonly MemorySizeDelegate? _memorySize;
    private readonly StringValueDelegate? _setCrashDirectory;
    private readonly SetEventCallbackDelegate? _setEventCallback;
    private EventCallback? _eventCallback;

    /*
     * The core stores a bare function pointer for the life of the loaded DLL.
     * Keep the registered callback rooted for the process so a shell-side
     * release can never leave native code calling a collected delegate.
     */
    private static EventCallback? s_nativeEventCallback;

    private Action<CoreEvent>? _eventSink;
    private readonly NoArgIntDelegate? _requestScreenshot;
    private readonly NameRequestDelegate? _discLoad;
    private readonly NoArgIntDelegate? _discEject;
    private readonly NoArgIntDelegate? _discStatus;
    private readonly NoArgStringDelegate? _discError;
    private readonly XmuAttachDelegate? _xmuAttach;
    private readonly XmuSlotDelegate? _xmuDetach;
    private readonly NoArgIntDelegate? _xmuStatus;
    private readonly NoArgStringDelegate? _xmuError;
    private readonly XmuSlotDelegate? _xmuAttached;
    private readonly XmuPathDelegate? _xmuPath;
    private readonly RecordStartDelegate? _recordStart;
    private readonly StopDelegate? _recordStop;
    private readonly NoArgIntDelegate? _recordIsActive;
    private readonly NoArgStringDelegate? _recordExtension;
    private readonly ReplayStartDelegate? _replayStart;
    private readonly StopDelegate? _replayStop;
    private readonly NoArgIntDelegate? _replayIsActive;
    private readonly NoArgIntDelegate? _replayFrameCount;
    private readonly NameRequestDelegate? _replaySave;
    private readonly NoArgStringDelegate? _recordError;
    private readonly NameRequestDelegate? _inputRecordStart;
    private readonly StopDelegate? _inputRecordStop;
    private readonly NoArgIntDelegate? _inputRecordState;
    private readonly NameRequestDelegate? _inputPlayStart;
    private readonly StopDelegate? _inputPlayStop;
    private readonly NoArgIntDelegate? _inputPlayState;
    private readonly NoArgStringDelegate? _inputError;
    private readonly StatisticsDelegate? _getStats;
    private readonly ExtendedStatisticsDelegate? _getExtendedStats;
    private readonly StatsSubscribeDelegate? _statsSubscribe;
    private readonly CommandDelegate? _command;
    private bool _started;
    private bool _disposed;

    private XemuInProcessCore(string libraryPath)
    {
        _library = NativeLibrary.Load(libraryPath);
        try
        {
            _start = Get<StartDelegate>("xgrid_core_start");
            _requestStop = Get<StopDelegate>("xgrid_core_request_stop");
            _isRunning = Get<IntDelegate>("xgrid_core_is_running");
            _exitCode = Get<IntDelegate>("xgrid_core_exit_code");
            _join = Get<IntDelegate>("xgrid_core_join");
            _version = Get<VersionDelegate>("xgrid_core_version");
            _abiVersion = TryGet<AbiVersionDelegate>("xgrid_core_abi_version");

            // Save states are optional: a core built before the ABI existed
            // still runs, and the shell reports that it cannot save.
            _snapshotSave = TryGet<NameRequestDelegate>("xgrid_core_snapshot_save");
            _snapshotLoad = TryGet<NameRequestDelegate>("xgrid_core_snapshot_load");
            _snapshotDelete = TryGet<NameRequestDelegate>("xgrid_core_snapshot_delete");
            _snapshotRefresh = TryGet<NoArgIntDelegate>("xgrid_core_snapshot_refresh");
            _snapshotStatus = TryGet<NoArgIntDelegate>("xgrid_core_snapshot_status");
            _snapshotCount = TryGet<NoArgIntDelegate>("xgrid_core_snapshot_count");
            _snapshotError = TryGet<NoArgStringDelegate>("xgrid_core_snapshot_error");
            _snapshotName = TryGet<IndexedStringDelegate>("xgrid_core_snapshot_name");

            // Playback is optional for the same reason: an older core still
            // boots, the shell just has no pause control for it.
            _setPaused = TryGet<IntValueDelegate>("xgrid_core_set_paused");
            _frameStep = TryGet<NoArgIntDelegate>("xgrid_core_frame_step");

            // Fast-forward is optional too: the shell keeps the key reserved
            // but reports that the core cannot change its pace.
            _setSpeed = TryGet<IntValueDelegate>("xgrid_core_set_speed");
            _getSpeed = TryGet<NoArgIntDelegate>("xgrid_core_get_speed");

            // Presentation filters and the overlay are core features. Older
            // cores simply ignore the selection.
            _setPresentFilter = TryGet<IntValueDelegate>("xgrid_core_set_present_filter");
            _setFpsOverlay = TryGet<VoidIntDelegate>("xgrid_core_set_fps_overlay");
            _setDiagnosticOverlay =
                TryGet<VoidIntDelegate>("xgrid_core_set_diagnostic_overlay");
            _setFpsLimit = TryGet<IntValueDelegate>("xgrid_core_set_fps_limit");
            _setFrameSkip = TryGet<VoidIntDelegate>("xgrid_core_set_frame_skip");
            _setColorAdjust =
                TryGet<ColorAdjustDelegate>("xgrid_core_set_color_adjust");
            _setGeometry = TryGet<GeometryDelegate>("xgrid_core_set_geometry");
            _memoryRead = TryGet<MemoryReadDelegate>("xgrid_core_memory_read");
            _memoryWrite = TryGet<MemoryWriteDelegate>("xgrid_core_memory_write");
            _memoryHash = TryGet<MemoryHashDelegate>("xgrid_core_memory_hash");
            _memorySize = TryGet<MemorySizeDelegate>("xgrid_core_memory_size");
            _setCrashDirectory = TryGet<StringValueDelegate>("xgrid_core_set_crash_directory");
            _setEventCallback = TryGet<SetEventCallbackDelegate>("xgrid_core_set_event_callback");
            _requestScreenshot = TryGet<NoArgIntDelegate>("xgrid_core_request_screenshot");
            _command = TryGet<CommandDelegate>("xgrid_core_command");

            // Disc change is also optional: a core built before the disc ABI
            // still boots, the shell just cannot swap while it runs.
            _discLoad = TryGet<NameRequestDelegate>("xgrid_core_disc_load");
            _discEject = TryGet<NoArgIntDelegate>("xgrid_core_disc_eject");
            _discStatus = TryGet<NoArgIntDelegate>("xgrid_core_disc_status");
            _discError = TryGet<NoArgStringDelegate>("xgrid_core_disc_error");

            // Memory units are optional for the same reason.
            _xmuAttach = TryGet<XmuAttachDelegate>("xgrid_core_xmu_attach");
            _xmuDetach = TryGet<XmuSlotDelegate>("xgrid_core_xmu_detach");
            _xmuStatus = TryGet<NoArgIntDelegate>("xgrid_core_xmu_status");
            _xmuError = TryGet<NoArgStringDelegate>("xgrid_core_xmu_error");
            _xmuAttached = TryGet<XmuSlotDelegate>("xgrid_core_xmu_attached");
            _xmuPath = TryGet<XmuPathDelegate>("xgrid_core_xmu_path");

            // Recording and instant replay are core features. The shell only
            // selects them and receives the written path; it never sees frames.
            _recordStart = TryGet<RecordStartDelegate>("xgrid_core_record_start");
            _recordStop = TryGet<StopDelegate>("xgrid_core_record_stop");
            _recordIsActive = TryGet<NoArgIntDelegate>("xgrid_core_record_is_active");
            _recordExtension = TryGet<NoArgStringDelegate>("xgrid_core_record_extension");
            _replayStart = TryGet<ReplayStartDelegate>("xgrid_core_replay_start");
            _replayStop = TryGet<StopDelegate>("xgrid_core_replay_stop");
            _replayIsActive = TryGet<NoArgIntDelegate>("xgrid_core_replay_is_active");
            _replayFrameCount = TryGet<NoArgIntDelegate>("xgrid_core_replay_frame_count");
            _replaySave = TryGet<NameRequestDelegate>("xgrid_core_replay_save");
            _recordError = TryGet<NoArgStringDelegate>("xgrid_core_record_error");

            // Input recording and replay are core-side tools. Older cores
            // simply do not offer them.
            _inputRecordStart = TryGet<NameRequestDelegate>("xgrid_core_input_record_start");
            _inputRecordStop = TryGet<StopDelegate>("xgrid_core_input_record_stop");
            _inputRecordState = TryGet<NoArgIntDelegate>("xgrid_core_input_record_state");
            _inputPlayStart = TryGet<NameRequestDelegate>("xgrid_core_input_play_start");
            _inputPlayStop = TryGet<StopDelegate>("xgrid_core_input_play_stop");
            _inputPlayState = TryGet<NoArgIntDelegate>("xgrid_core_input_play_state");
            _inputError = TryGet<NoArgStringDelegate>("xgrid_core_input_error");
            _getStats = TryGet<StatisticsDelegate>("xgrid_core_get_stats");
            _getExtendedStats = TryGet<ExtendedStatisticsDelegate>("xgrid_core_get_stats_ex");
            _statsSubscribe = TryGet<StatsSubscribeDelegate>("xgrid_core_stats_subscribe");
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "The in-process core exports could not be resolved");
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
            throw;
        }
    }

    /// <summary>Gets the core version string (for example <c>0.8.139</c>).</summary>
    public string Version { get; private set; } = string.Empty;

    /// <summary>Gets the ABI layout version the core reports, or 0 for an older core.</summary>
    public uint AbiVersion => _abiVersion?.Invoke() ?? 0;

    /// <summary>Gets the newest ABI layout this shell understands.</summary>
    public const uint SupportedAbiVersion = 2;

    /// <summary>Gets a value indicating whether the machine is running.</summary>
    public bool IsRunning => !_disposed && _isRunning() != 0;

    /// <summary>Gets the run's exit status (0 before it finishes).</summary>
    public int ExitCode => _disposed ? -1 : _exitCode();

    /// <summary>Gets the core DLL that is loaded, or an empty string.</summary>
    public string LibraryPath { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the core can save and load states.</summary>
    public bool SupportsSaveStates =>
        _snapshotSave is not null && _snapshotLoad is not null && _snapshotDelete is not null
        && _snapshotStatus is not null && _snapshotError is not null;

    /// <summary>Gets a value indicating whether the core can pause and step.</summary>
    public bool SupportsPlayback => _setPaused is not null && _frameStep is not null;

    /// <summary>Gets a value indicating whether the core can change its pace.</summary>
    public bool SupportsSpeed => _setSpeed is not null && _getSpeed is not null;

    /// <summary>Gets a value indicating whether the core can change discs while it runs.</summary>
    public bool SupportsDiscChange =>
        _discLoad is not null && _discEject is not null && _discStatus is not null && _discError is not null;

    /// <summary>Gets a value indicating whether the core exposes memory units.</summary>
    public bool SupportsMemoryCards =>
        _xmuAttach is not null && _xmuDetach is not null && _xmuStatus is not null
        && _xmuError is not null && _xmuAttached is not null && _xmuPath is not null;

    /// <summary>Gets a value indicating whether the core takes a presentation filter.</summary>
    public bool SupportsPresentationFilter => _setPresentFilter is not null;

    /// <summary>Gets a value indicating whether the core draws the frame-rate overlay.</summary>
    public bool SupportsFpsOverlay => _setFpsOverlay is not null;

    /// <summary>Gets a value indicating whether the core can cap presented frames.</summary>
    public bool SupportsFrameRateLimit => _setFpsLimit is not null;

    /// <summary>Gets a value indicating whether the core can drop missed frames.</summary>
    public bool SupportsFrameSkip => _setFrameSkip is not null;

    /// <summary>Gets a value indicating whether the core accepts live colour adjustments.</summary>
    public bool SupportsColorAdjust => _setColorAdjust is not null;

    /// <summary>Gets a value indicating whether the core accepts live geometry changes.</summary>
    public bool SupportsGeometry => _setGeometry is not null;

    /// <summary>Gets a value indicating whether the core exposes guest memory.</summary>
    public bool SupportsMemory =>
        _memoryRead is not null && _memoryWrite is not null
        && _memoryHash is not null && _memorySize is not null;

    /// <summary>Gets a value indicating whether the core can capture its picture.</summary>
    public bool SupportsScreenshot => _requestScreenshot is not null;

    /// <summary>Gets a value indicating whether the core records video and keeps a replay ring.</summary>
    public bool SupportsRecording =>
        _recordStart is not null && _recordStop is not null && _recordIsActive is not null
        && _replayStart is not null && _replayStop is not null && _replayIsActive is not null
        && _replayFrameCount is not null && _replaySave is not null && _recordError is not null;

    /// <summary>Gets a value indicating whether the core records and replays input.</summary>
    public bool SupportsInputRecording =>
        _inputRecordStart is not null && _inputRecordStop is not null
        && _inputRecordState is not null && _inputPlayStart is not null
        && _inputPlayStop is not null && _inputPlayState is not null
        && _inputError is not null;

    /// <summary>Gets a value indicating whether the core reports diagnostic counters.</summary>
    public bool SupportsStatistics => _getStats is not null;

    /// <summary>
    /// Gets the container extension the loaded core writes (<c>mp4</c> or
    /// <c>avi</c>). Cores built before the extension query fall back to AVI.
    /// </summary>
    public string RecordingFileExtension
    {
        get
        {
            if (_disposed || _recordExtension is null)
            {
                return "avi";
            }

            string extension = Marshal.PtrToStringUTF8(_recordExtension()) ?? string.Empty;
            return extension.Length == 0 ? "avi" : extension;
        }
    }

    /// <summary>
    /// Sets the directory the core writes a crash report to when it dies. The
    /// ABI call is the reliable path for an in-process run: the DLL's CRT may
    /// not see an environment variable set after it was loaded.
    /// </summary>
    /// <param name="directory">Absolute directory for minidumps or backtraces.</param>
    /// <returns>True when the loaded core supports crash reports.</returns>
    public bool SetCrashDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (_setCrashDirectory is null)
        {
            return false;
        }

        _setCrashDirectory(directory);
        return true;
    }

    /// <summary>
    /// Subscribes to the core event ring. The callback runs on the core thread;
    /// the handler must marshal before touching UI state.
    /// </summary>
    /// <param name="sink">Receives each event, or null to unsubscribe.</param>
    /// <returns>True when the loaded core supports events.</returns>
    public bool SetEventSink(Action<CoreEvent>? sink)
    {
        if (_setEventCallback is null)
        {
            return false;
        }

        _eventSink = sink;
        _eventCallback ??= OnNativeEvent;

        // The DLL stores the raw function pointer until it is replaced or the
        // process exits. Keep the delegate (and with it this wrapper) rooted so
        // a native event can never land on collected memory.
        s_nativeEventCallback = _eventCallback;
        _setEventCallback(sink is null ? null : _eventCallback, IntPtr.Zero);
        return true;
    }

    private void OnNativeEvent(IntPtr coreEvent, IntPtr opaque)
    {
        try
        {
            NativeEvent native = Marshal.PtrToStructure<NativeEvent>(coreEvent);
            _eventSink?.Invoke(new CoreEvent(
                native.Version,
                native.Type,
                native.Level,
                native.Sequence,
                native.TimestampMs,
                native.Value,
                native.Code,
                DecodeText(native.Subsystem),
                DecodeText(native.Message)));
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "Could not decode a core event");
        }
    }

    private static string DecodeText(byte[]? bytes)
    {
        return bytes is null
            ? string.Empty
            : Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }

    /// <summary>Selects the core-side presentation filter.</summary>
    /// <param name="filter">Core filter value (see <see cref="XemuPresentationFilter"/>).</param>
    /// <returns>True when the core accepted the value.</returns>
    public bool SetPresentationFilter(int filter)
    {
        return _setPresentFilter is not null && _setPresentFilter(filter) == 0;
    }

    /// <summary>Turns the core-drawn frame-rate overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core supports the overlay.</returns>
    public bool SetFpsOverlay(bool enabled)
    {
        if (_setFpsOverlay is null)
        {
            return false;
        }

        _setFpsOverlay(enabled ? 1 : 0);
        return true;
    }

    /// <summary>Turns the core-drawn diagnostics overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core supports the overlay.</returns>
    public bool SetDiagnosticOverlay(bool enabled)
    {
        if (_setDiagnosticOverlay is null)
        {
            return false;
        }

        _setDiagnosticOverlay(enabled ? 1 : 0);
        return true;
    }

    /// <summary>Caps presented frames per second (0 is unlimited).</summary>
    /// <param name="fps">Frame-rate limit.</param>
    /// <returns>True when the running core accepted the value.</returns>
    public bool SetFrameRateLimit(int fps)
    {
        return _setFpsLimit is not null && _setFpsLimit(fps) == 0;
    }

    /// <summary>Enables or disables dropping missed presentation deadlines.</summary>
    /// <param name="enabled">True to skip missed frames.</param>
    /// <returns>True when the running core supports frame skipping.</returns>
    public bool SetFrameSkip(bool enabled)
    {
        if (_setFrameSkip is null)
        {
            return false;
        }

        _setFrameSkip(enabled ? 1 : 0);
        return true;
    }

    /// <summary>Applies final-blit colour adjustments.</summary>
    /// <returns>True when the running core accepted the values.</returns>
    public bool SetColorAdjust(int brightness, int contrast, int saturation, int gamma)
    {
        return _setColorAdjust is not null
            && _setColorAdjust(brightness, contrast, saturation, gamma) == 0;
    }

    /// <summary>Applies integer scaling and overscan cropping.</summary>
    /// <returns>True when the running core accepted the values.</returns>
    public bool SetGeometry(bool integerScale, int overscan)
    {
        return _setGeometry is not null && _setGeometry(integerScale ? 1 : 0, overscan) == 0;
    }

    /// <summary>Largest read or write the core accepts in one request.</summary>
    public const int MaxMemoryTransfer = 1024 * 1024;

    /// <inheritdoc />
    public uint RamSize => _disposed || _memorySize is null ? 0 : _memorySize();

    /// <inheritdoc />
    public bool TryRead(uint address, byte[] destination, out string problem)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        if (_disposed || _memoryRead is null)
        {
            problem = "This core does not expose guest memory.";
            return false;
        }

        if (destination.Length > MaxMemoryTransfer)
        {
            problem = "A single memory read is limited to 1 MiB.";
            return false;
        }

        IntPtr buffer = Marshal.AllocHGlobal(destination.Length);
        try
        {
            int status = _memoryRead(address, buffer, (uint)destination.Length);
            if (status != 0)
            {
                problem = DescribeMemoryStatus(status);
                return false;
            }

            Marshal.Copy(buffer, destination, 0, destination.Length);
            problem = string.Empty;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <inheritdoc />
    public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
    {
        if (data.Length == 0)
        {
            problem = string.Empty;
            return true;
        }

        if (_disposed || _memoryWrite is null)
        {
            problem = "This core does not expose guest memory.";
            return false;
        }

        if (data.Length > MaxMemoryTransfer)
        {
            problem = "A single memory write is limited to 1 MiB.";
            return false;
        }

        byte[] copy = data.ToArray();
        IntPtr buffer = Marshal.AllocHGlobal(copy.Length);
        try
        {
            Marshal.Copy(copy, 0, buffer, copy.Length);
            int status = _memoryWrite(address, buffer, (uint)copy.Length);
            problem = status == 0 ? string.Empty : DescribeMemoryStatus(status);
            return status == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <inheritdoc />
    public bool TryHash(uint address, uint size, out uint hash, out string problem)
    {
        if (_disposed || _memoryHash is null)
        {
            hash = 0;
            problem = "This core does not expose guest memory.";
            return false;
        }

        int status = _memoryHash(address, size, out hash);
        problem = status == 0 ? string.Empty : DescribeMemoryStatus(status);
        return status == 0;
    }

    private static string DescribeMemoryStatus(int status)
    {
        return status switch
        {
            -1 => "The machine is not running.",
            -2 => "The address range is outside guest RAM.",
            -3 => "The memory request is invalid.",
            -4 => "The guest memory transaction failed.",
            -5 => "The core did not answer the memory request.",
            _ => $"The core refused the memory request (status {status}).",
        };
    }

    /// <summary>Queues a screenshot of the core's current picture.</summary>
    /// <returns>True when the running core accepted the request.</returns>
    public bool RequestScreenshot()
    {
        return _requestScreenshot is not null && _requestScreenshot() == 0;
    }

    /// <summary>Reads the running machine's diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the core filled the snapshot.</returns>
    public bool TryGetStatistics(out CoreStatistics stats)
    {
        if (_disposed || _getStats is null)
        {
            stats = default;
            return false;
        }

        return _getStats(out stats) == 0;
    }

    /// <summary>Reads the running machine's extended diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the core filled the snapshot.</returns>
    public bool TryGetExtendedStatistics(out ExtendedCoreStatistics stats)
    {
        stats = default;
        if (_disposed)
        {
            return false;
        }

        if (_getExtendedStats is { } get)
        {
            stats.StructSize = (uint)Marshal.SizeOf<ExtendedCoreStatistics>();
            return get(ref stats, stats.StructSize) == 0 && stats.Version >= 2;
        }

        return false;
    }

    /// <summary>Selects the core-driven statistics tick interval.</summary>
    /// <param name="intervalMs">Tick interval in milliseconds; zero disables.</param>
    /// <returns>True when the core accepted the interval.</returns>
    public bool TrySubscribeStatistics(int intervalMs)
    {
        return !_disposed && _statsSubscribe is not null &&
               _statsSubscribe(intervalMs) == 0;
    }

    /// <summary>Starts a live core-side recording.</summary>
    /// <param name="path">Destination video path.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    public int RecordStart(string path, int fps, int quality)
    {
        return _disposed || _recordStart is null ? -1 : _recordStart(path, fps, quality);
    }

    /// <summary>Stops and finalizes the live recording, if any.</summary>
    public void RecordStop()
    {
        if (!_disposed)
        {
            _recordStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether a live recording is active.</summary>
    public bool IsRecording => !_disposed && _recordIsActive?.Invoke() == 1;

    /// <summary>Starts or replaces the in-memory instant-replay ring.</summary>
    /// <param name="seconds">Seconds of history to keep, 1 to 120.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    public int ReplayStart(int seconds, int fps, int quality)
    {
        return _disposed || _replayStart is null ? -1 : _replayStart(seconds, fps, quality);
    }

    /// <summary>Drops the instant-replay ring and its frames.</summary>
    public void ReplayStop()
    {
        if (!_disposed)
        {
            _replayStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether the replay ring is collecting frames.</summary>
    public bool IsReplayActive => !_disposed && _replayIsActive?.Invoke() == 1;

    /// <summary>Gets the number of frames currently buffered for replay.</summary>
    public int ReplayFrameCount => _disposed || _replayFrameCount is null ? 0 : _replayFrameCount();

    /// <summary>Writes the current replay ring using the core's container.</summary>
    /// <param name="path">Destination video path.</param>
    public int ReplaySave(string path)
    {
        return _disposed || _replaySave is null ? -1 : _replaySave(path);
    }

    /// <summary>Gets the last recording or replay error, or an empty string.</summary>
    public string RecordError =>
        _disposed || _recordError is null ? string.Empty : Marshal.PtrToStringUTF8(_recordError()) ?? string.Empty;

    /// <summary>Starts recording the core's input stream.</summary>
    /// <param name="path">Destination input-recording path.</param>
    /// <returns>0 when started; a negative ABI status otherwise.</returns>
    public int InputRecordStart(string path)
    {
        return _disposed || _inputRecordStart is null ? -1 : _inputRecordStart(path);
    }

    /// <summary>Stops and finalizes the input recording, if any.</summary>
    public void InputRecordStop()
    {
        if (!_disposed)
        {
            _inputRecordStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether an input recording is active.</summary>
    public bool IsInputRecording => !_disposed && _inputRecordState?.Invoke() == 1;

    /// <summary>Starts replaying an input-recording file.</summary>
    /// <param name="path">Input recording written by the core.</param>
    /// <returns>0 when started; a negative ABI status otherwise.</returns>
    public int InputPlayStart(string path)
    {
        return _disposed || _inputPlayStart is null ? -1 : _inputPlayStart(path);
    }

    /// <summary>Stops the input replay, if any.</summary>
    public void InputPlayStop()
    {
        if (!_disposed)
        {
            _inputPlayStop?.Invoke();
        }
    }

    /// <summary>Gets the core's input-replay state.</summary>
    public CoreInputPlayState InputPlayState
    {
        get
        {
            if (_disposed || _inputPlayState is null)
            {
                return CoreInputPlayState.Idle;
            }

            int state = _inputPlayState();
            return Enum.IsDefined(typeof(CoreInputPlayState), state)
                ? (CoreInputPlayState)state
                : CoreInputPlayState.Idle;
        }
    }

    /// <summary>Gets the last input recording or replay error, or an empty string.</summary>
    public string InputRecordingError =>
        _disposed || _inputError is null ? string.Empty : Marshal.PtrToStringUTF8(_inputError()) ?? string.Empty;

    /// <summary>
    /// Loads the core DLL when it exists beside the executable, returning null
    /// when it is absent or does not export the ABI.
    /// </summary>
    /// <param name="coreExecutablePath">Path to the core executable.</param>
    /// <param name="libraryPath">Resolved DLL path.</param>
    public static XemuInProcessCore? TryLoad(string coreExecutablePath, out string libraryPath)
    {
        libraryPath = string.Empty;
        if (string.IsNullOrWhiteSpace(coreExecutablePath))
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(coreExecutablePath);
        if (directory is null)
        {
            return null;
        }

        string candidate = Path.Combine(directory, LibraryFileName);
        if (!File.Exists(candidate))
        {
            return null;
        }

        try
        {
            var core = new XemuInProcessCore(candidate)
            {
                LibraryPath = candidate,
            };
            core.Version = Marshal.PtrToStringUTF8(core._version()) ?? string.Empty;
            uint abi = core.AbiVersion;
            if (abi > SupportedAbiVersion)
            {
                core.Dispose();
                Log.Warning(
                    "Core ABI {CoreAbi} is newer than this shell supports ({ShellAbi}); the in-process core will not be used.",
                    abi,
                    SupportedAbiVersion);
                return null;
            }

            libraryPath = candidate;
            return core;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Debug(exception, "The in-process core library could not be loaded: {Path}", candidate);
            return null;
        }
    }

    /// <summary>
    /// Starts the machine on the core's own thread.
    /// </summary>
    /// <param name="configPath">Generated xemu settings file.</param>
    /// <param name="displaySink">Shared-section name for presented frames.</param>
    /// <param name="inputSink">Shared-section name for port 1.</param>
    /// <param name="extraArguments">Additional command-line arguments.</param>
    /// <returns>0 on success; a negative ABI status otherwise.</returns>
    public int Start(
        string configPath,
        string? displaySink,
        string? inputSink,
        IReadOnlyList<string> extraArguments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("The in-process core was already started.");
        }

        IntPtr argv = IntPtr.Zero;
        IntPtr[]? strings = null;
        try
        {
            if (extraArguments.Count > 0)
            {
                strings = new IntPtr[extraArguments.Count];
                argv = Marshal.AllocHGlobal(IntPtr.Size * extraArguments.Count);
                for (int i = 0; i < extraArguments.Count; i++)
                {
                    strings[i] = Marshal.StringToCoTaskMemUTF8(extraArguments[i]);
                    Marshal.WriteIntPtr(argv, i * IntPtr.Size, strings[i]);
                }
            }

            int status = _start(configPath, displaySink, inputSink, argv, extraArguments.Count);
            _started = status == 0;
            return status;
        }
        finally
        {
            if (strings is not null)
            {
                foreach (IntPtr value in strings)
                {
                    Marshal.FreeCoTaskMem(value);
                }
            }

            if (argv != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(argv);
            }
        }
    }

    /// <summary>Asks the machine to power off.</summary>
    public void RequestStop()
    {
        if (!_disposed && _started)
        {
            _requestStop();
        }
    }

    /// <summary>
    /// Joins the stopped run thread and returns its exit status, or -2 while
    /// the machine is still running.
    /// </summary>
    public int Join()
    {
        return _disposed ? -1 : _join();
    }

    /// <summary>Queues a pause (true) or resume (false); 0 accepted, negative refused.</summary>
    /// <param name="paused">True to pause, false to resume.</param>
    public int SetPaused(bool paused)
    {
        return _disposed || _setPaused is null ? -1 : _setPaused(paused ? 1 : 0);
    }

    /// <summary>Queues one frame step while paused (0 accepted, negative refused).</summary>
    public int StepFrame()
    {
        return _disposed || _frameStep is null ? -1 : _frameStep();
    }

    /// <summary>Sets the presentation pace (1 is real time); 0 accepted, negative refused.</summary>
    /// <param name="multiplier">Speed multiplier from 1 to 8.</param>
    public int SetSpeed(int multiplier)
    {
        return _disposed || _setSpeed is null ? -1 : _setSpeed(multiplier);
    }

    /// <summary>Gets the current presentation pace (1 is real time).</summary>
    public int Speed => _disposed || _getSpeed is null ? 1 : _getSpeed();

    /// <summary>
    /// Queues a fullscreen change for the core's own game window through the
    /// shared command dispatcher.
    /// </summary>
    /// <param name="mode">0 toggles, 1 enters and 2 leaves fullscreen.</param>
    /// <returns>0 when queued, or a negative value when the core refused it.</returns>
    public int RequestFullscreen(int mode)
    {
        if (_disposed || _command is null || mode is < 0 or > 2)
        {
            return -1;
        }

        var command = new NativeCommand
        {
            Version = ProtocolVersion,
            Id = WindowFullscreenCommandId,
            Argc = 1,
            Arg0 = mode,
        };
        int status = _command(ref command, out NativeCommandResult result);
        return status == 0 ? result.Value : -1;
    }

    /// <summary>Queues a disc change (0 accepted, negative refused).</summary>
    /// <param name="path">ISO/XISO, CHD or ZArchive image.</param>
    public int DiscLoad(string path)
    {
        return _disposed || _discLoad is null ? -1 : _discLoad(path);
    }

    /// <summary>Queues a disc eject (0 accepted, negative refused).</summary>
    public int DiscEject()
    {
        return _disposed || _discEject is null ? -1 : _discEject();
    }

    /// <summary>Gets the last disc request's state.</summary>
    public int DiscStatus => _disposed || _discStatus is null ? 0 : _discStatus();

    /// <summary>Gets the last disc request's error text, or an empty string.</summary>
    public string DiscError =>
        _disposed || _discError is null ? string.Empty : Marshal.PtrToStringUTF8(_discError()) ?? string.Empty;

    /// <summary>Queues attachment of a memory-unit image (0 accepted, negative refused).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="path">Writable FATX image.</param>
    public int XmuAttach(int player, int slot, string path)
    {
        return _disposed || _xmuAttach is null ? -1 : _xmuAttach(player, slot, path);
    }

    /// <summary>Queues detachment of a memory unit (0 accepted, negative refused).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public int XmuDetach(int player, int slot)
    {
        return _disposed || _xmuDetach is null ? -1 : _xmuDetach(player, slot);
    }

    /// <summary>Gets the last memory-unit request's state.</summary>
    public int XmuStatus => _disposed || _xmuStatus is null ? 0 : _xmuStatus();

    /// <summary>Gets the last memory-unit request's error text, or an empty string.</summary>
    public string XmuError =>
        _disposed || _xmuError is null ? string.Empty : Marshal.PtrToStringUTF8(_xmuError()) ?? string.Empty;

    /// <summary>Reports whether a memory-unit slot holds a card (1 yes, 0 no, -1 invalid).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public int XmuAttached(int player, int slot)
    {
        return _disposed || _xmuAttached is null ? -1 : _xmuAttached(player, slot);
    }

    /// <summary>Gets an attached card's image path, or an empty string.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public string XmuPath(int player, int slot)
    {
        if (_disposed || _xmuPath is null)
        {
            return string.Empty;
        }

        const int capacity = 4096;
        IntPtr buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            int length = _xmuPath(player, slot, buffer, capacity);
            return length > 0 ? Marshal.PtrToStringUTF8(buffer) ?? string.Empty : string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Queues a snapshot save (0 accepted, negative refused).</summary>
    /// <param name="name">Snapshot name; an existing one is replaced.</param>
    public int SnapshotSave(string name)
    {
        return _disposed || _snapshotSave is null ? -1 : _snapshotSave(name);
    }

    /// <summary>Queues a snapshot load (0 accepted, negative refused).</summary>
    /// <param name="name">Snapshot name.</param>
    public int SnapshotLoad(string name)
    {
        return _disposed || _snapshotLoad is null ? -1 : _snapshotLoad(name);
    }

    /// <summary>Queues a snapshot delete (0 accepted, negative refused).</summary>
    /// <param name="name">Snapshot name.</param>
    public int SnapshotDelete(string name)
    {
        return _disposed || _snapshotDelete is null ? -1 : _snapshotDelete(name);
    }

    /// <summary>Queues a refresh of the snapshot list (0 accepted).</summary>
    public int SnapshotRefresh()
    {
        return _disposed || _snapshotRefresh is null ? -1 : _snapshotRefresh();
    }

    /// <summary>Gets the last request's state.</summary>
    public XemuSaveStateStatus SnapshotStatus
    {
        get
        {
            if (_disposed || _snapshotStatus is null)
            {
                return XemuSaveStateStatus.Idle;
            }

            int status = _snapshotStatus();
            return Enum.IsDefined(typeof(XemuSaveStateStatus), status)
                ? (XemuSaveStateStatus)status
                : XemuSaveStateStatus.Failed;
        }
    }

    /// <summary>Gets the last request's error text, or an empty string.</summary>
    public string SnapshotError
    {
        get
        {
            if (_disposed || _snapshotError is null)
            {
                return string.Empty;
            }

            return Marshal.PtrToStringUTF8(_snapshotError()) ?? string.Empty;
        }
    }

    /// <summary>Gets the snapshot names the last refresh found.</summary>
    public IReadOnlyList<string> SnapshotNames
    {
        get
        {
            if (_disposed || _snapshotCount is null || _snapshotName is null)
            {
                return Array.Empty<string>();
            }

            int count = _snapshotCount();
            if (count <= 0)
            {
                return Array.Empty<string>();
            }

            var names = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                string? name = Marshal.PtrToStringUTF8(_snapshotName(i));
                if (!string.IsNullOrEmpty(name))
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    /// <summary>Releases the wrapper. The module stays loaded for the process.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _eventSink = null;

        // The DLL outlives this wrapper. Clear its callback before the delegate
        // target can be collected, or the next launch calls collected memory.
        if (_setEventCallback is not null && _eventCallback is not null)
        {
            _setEventCallback(null, IntPtr.Zero);
            if (ReferenceEquals(s_nativeEventCallback, _eventCallback))
            {
                s_nativeEventCallback = null;
            }
        }
    }

    private T Get<T>(string name)
        where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
    }

    private T? TryGet<T>(string name)
        where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(_library, name, out IntPtr address) || address == IntPtr.Zero)
        {
            return null;
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }
}
