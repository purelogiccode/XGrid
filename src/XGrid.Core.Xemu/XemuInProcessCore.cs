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
    private const int CommandUnknown = 2;
    private const uint PauseCommandId = 1;
    private const uint StepCommandId = 2;
    private const uint SpeedGetCommandId = 3;
    private const uint SpeedSetCommandId = 4;
    private const uint ScreenshotCommandId = 5;
    private const uint StatsCommandId = 7;
    private const uint StatsSubscribeCommandId = 9;
    private const uint SnapshotRefreshCommandId = 10;
    private const uint SnapshotStatusCommandId = 11;
    private const uint SnapshotCountCommandId = 12;
    private const uint SnapshotErrorCommandId = 13;
    private const uint SnapshotNameCommandId = 14;
    private const uint SnapshotSaveCommandId = 15;
    private const uint SnapshotLoadCommandId = 16;
    private const uint SnapshotDeleteCommandId = 17;
    private const uint DiscLoadCommandId = 20;
    private const uint DiscEjectCommandId = 21;
    private const uint DiscStatusCommandId = 22;
    private const uint DiscErrorCommandId = 23;
    private const uint XmuStatusCommandId = 30;
    private const uint XmuErrorCommandId = 31;
    private const uint XmuAttachCommandId = 32;
    private const uint XmuDetachCommandId = 33;
    private const uint XmuAttachedCommandId = 34;
    private const uint XmuPathCommandId = 35;
    private const uint WindowFullscreenCommandId = 50;
    private const uint RecordStartCommandId = 70;
    private const uint RecordStopCommandId = 71;
    private const uint RecordStatusCommandId = 72;
    private const uint RecordErrorCommandId = 73;
    private const uint ReplayStartCommandId = 75;
    private const uint ReplayStopCommandId = 76;
    private const uint ReplayStatusCommandId = 77;
    private const uint ReplayCountCommandId = 78;
    private const uint ReplaySaveCommandId = 79;
    private const uint InputRecordStartCommandId = 80;
    private const uint InputRecordStopCommandId = 81;
    private const uint InputRecordStateCommandId = 82;
    private const uint InputPlayStartCommandId = 83;
    private const uint InputPlayStopCommandId = 84;
    private const uint InputPlayStateCommandId = 85;
    private const uint InputErrorCommandId = 86;
    private const uint PresentFilterCommandId = 100;
    private const uint PresentFpsLimitCommandId = 101;
    private const uint PresentFpsOverlayCommandId = 102;
    private const uint PresentDiagnosticCommandId = 103;
    private const uint PresentFrameSkipCommandId = 104;
    private const uint PresentColorCommandId = 105;
    private const uint PresentGeometryCommandId = 106;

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
        int status = SendCommand(PresentFilterCommandId, 1, filter, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value == 0;
        }

        return status == CommandUnknown && _setPresentFilter is not null
            && _setPresentFilter(filter) == 0;
    }

    /// <summary>Turns the core-drawn frame-rate overlay on or off.</summary>
    /// <param name="enabled">True to draw the overlay.</param>
    /// <returns>True when the running core supports the overlay.</returns>
    public bool SetFpsOverlay(bool enabled)
    {
        int status = SendCommand(PresentFpsOverlayCommandId, 1, enabled ? 1 : 0, out _);
        if (status == 0)
        {
            return true;
        }

        if (status != CommandUnknown || _setFpsOverlay is null)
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
        int status = SendCommand(PresentDiagnosticCommandId, 1, enabled ? 1 : 0, out _);
        if (status == 0)
        {
            return true;
        }

        if (status != CommandUnknown || _setDiagnosticOverlay is null)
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
        int status = SendCommand(PresentFpsLimitCommandId, 1, fps, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value == 0;
        }

        return status == CommandUnknown && _setFpsLimit is not null && _setFpsLimit(fps) == 0;
    }

    /// <summary>Enables or disables dropping missed presentation deadlines.</summary>
    /// <param name="enabled">True to skip missed frames.</param>
    /// <returns>True when the running core supports frame skipping.</returns>
    public bool SetFrameSkip(bool enabled)
    {
        int status = SendCommand(PresentFrameSkipCommandId, 1, enabled ? 1 : 0, out _);
        if (status == 0)
        {
            return true;
        }

        if (status != CommandUnknown || _setFrameSkip is null)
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
        int status = SendCommand(
            PresentColorCommandId,
            4,
            brightness,
            contrast,
            saturation,
            gamma,
            out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value == 0;
        }

        return status == CommandUnknown && _setColorAdjust is not null
            && _setColorAdjust(brightness, contrast, saturation, gamma) == 0;
    }

    /// <summary>Applies integer scaling and overscan cropping.</summary>
    /// <returns>True when the running core accepted the values.</returns>
    public bool SetGeometry(bool integerScale, int overscan)
    {
        int status = SendCommand(
            PresentGeometryCommandId, 2, integerScale ? 1 : 0, overscan,
            out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value == 0;
        }

        return status == CommandUnknown && _setGeometry is not null
            && _setGeometry(integerScale ? 1 : 0, overscan) == 0;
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
        int status = SendCommand(ScreenshotCommandId, 0, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value == 0;
        }

        return status == CommandUnknown && _requestScreenshot is not null
            && _requestScreenshot() == 0;
    }

    /// <summary>Reads the running machine's diagnostic counters.</summary>
    /// <param name="stats">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the core filled the snapshot.</returns>
    public bool TryGetStatistics(out CoreStatistics stats)
    {
        if (TryGetExtendedStatistics(out ExtendedCoreStatistics extended))
        {
            stats = extended.ToCoreStatistics();
            return true;
        }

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

        if (_command is not null)
        {
            int status = SendCommand(StatsCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                ExtendedCoreStatistics extended = CommandStruct<ExtendedCoreStatistics>(result);
                if (extended.StructSize >= Marshal.SizeOf<ExtendedCoreStatistics>()
                    && extended.Version >= 2)
                {
                    stats = extended;
                    return true;
                }
            }
            else if (status != CommandUnknown)
            {
                return false;
            }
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
        int status = SendCommand(StatsSubscribeCommandId, 1, intervalMs, out _);
        if (status == 0)
        {
            return true;
        }

        return status == CommandUnknown && !_disposed && _statsSubscribe is not null
            && _statsSubscribe(intervalMs) == 0;
    }

    /// <summary>Starts a live core-side recording.</summary>
    /// <param name="path">Destination video path.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    public int RecordStart(string path, int fps, int quality)
    {
        int status = SendCommand(
            RecordStartCommandId, 2, fps, quality, text: path,
            out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _recordStart is not null
            ? _recordStart(path, fps, quality)
            : -1;
    }

    /// <summary>Stops and finalizes the live recording, if any.</summary>
    public void RecordStop()
    {
        int status = SendCommand(RecordStopCommandId, 0, out _);
        if (status == 0)
        {
            return;
        }

        if (status == CommandUnknown && !_disposed)
        {
            _recordStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether a live recording is active.</summary>
    public bool IsRecording
    {
        get
        {
            int status = SendCommand(RecordStatusCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value == 1;
            }

            return status == CommandUnknown && !_disposed
                && _recordIsActive?.Invoke() == 1;
        }
    }

    /// <summary>Starts or replaces the in-memory instant-replay ring.</summary>
    /// <param name="seconds">Seconds of history to keep, 1 to 120.</param>
    /// <param name="fps">Frames per second, 1 to 120.</param>
    /// <param name="quality">Encoder quality, 1 to 100.</param>
    public int ReplayStart(int seconds, int fps, int quality)
    {
        int status = SendCommand(
            ReplayStartCommandId, 3, seconds, fps, quality,
            out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _replayStart is not null
            ? _replayStart(seconds, fps, quality)
            : -1;
    }

    /// <summary>Drops the instant-replay ring and its frames.</summary>
    public void ReplayStop()
    {
        int status = SendCommand(ReplayStopCommandId, 0, out _);
        if (status == 0)
        {
            return;
        }

        if (status == CommandUnknown && !_disposed)
        {
            _replayStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether the replay ring is collecting frames.</summary>
    public bool IsReplayActive
    {
        get
        {
            int status = SendCommand(ReplayStatusCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value == 1;
            }

            return status == CommandUnknown && !_disposed
                && _replayIsActive?.Invoke() == 1;
        }
    }

    /// <summary>Gets the number of frames currently buffered for replay.</summary>
    public int ReplayFrameCount
    {
        get
        {
            int status = SendCommand(ReplayCountCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value;
            }

            return status == CommandUnknown && !_disposed && _replayFrameCount is not null
                ? _replayFrameCount()
                : 0;
        }
    }

    /// <summary>Writes the current replay ring using the core's container.</summary>
    /// <param name="path">Destination video path.</param>
    public int ReplaySave(string path)
    {
        int status = SendCommand(ReplaySaveCommandId, 0, text: path, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _replaySave is not null
            ? _replaySave(path)
            : -1;
    }

    /// <summary>Gets the last recording or replay error, or an empty string.</summary>
    public string RecordError
    {
        get
        {
            int status = SendCommand(RecordErrorCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return CommandText(result);
            }

            return status == CommandUnknown && !_disposed && _recordError is not null
                ? Marshal.PtrToStringUTF8(_recordError()) ?? string.Empty
                : string.Empty;
        }
    }

    /// <summary>Starts recording the core's input stream.</summary>
    /// <param name="path">Destination input-recording path.</param>
    /// <returns>0 when started; a negative ABI status otherwise.</returns>
    public int InputRecordStart(string path)
    {
        int status = SendCommand(
            InputRecordStartCommandId, 0, text: path, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _inputRecordStart is not null
            ? _inputRecordStart(path)
            : -1;
    }

    /// <summary>Stops and finalizes the input recording, if any.</summary>
    public void InputRecordStop()
    {
        int status = SendCommand(InputRecordStopCommandId, 0, out _);
        if (status == 0)
        {
            return;
        }

        if (status == CommandUnknown && !_disposed)
        {
            _inputRecordStop?.Invoke();
        }
    }

    /// <summary>Gets a value indicating whether an input recording is active.</summary>
    public bool IsInputRecording
    {
        get
        {
            int status = SendCommand(
                InputRecordStateCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value == 1;
            }

            return status == CommandUnknown && !_disposed
                && _inputRecordState?.Invoke() == 1;
        }
    }

    /// <summary>Starts replaying an input-recording file.</summary>
    /// <param name="path">Input recording written by the core.</param>
    /// <returns>0 when started; a negative ABI status otherwise.</returns>
    public int InputPlayStart(string path)
    {
        int status = SendCommand(
            InputPlayStartCommandId, 0, text: path, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _inputPlayStart is not null
            ? _inputPlayStart(path)
            : -1;
    }

    /// <summary>Stops the input replay, if any.</summary>
    public void InputPlayStop()
    {
        int status = SendCommand(InputPlayStopCommandId, 0, out _);
        if (status == 0)
        {
            return;
        }

        if (status == CommandUnknown && !_disposed)
        {
            _inputPlayStop?.Invoke();
        }
    }

    /// <summary>Gets the core's input-replay state.</summary>
    public CoreInputPlayState InputPlayState
    {
        get
        {
            int status = SendCommand(InputPlayStateCommandId, 0, out NativeCommandResult result);
            int state;
            if (status == 0)
            {
                state = result.Value;
            }
            else if (status == CommandUnknown && !_disposed && _inputPlayState is not null)
            {
                state = _inputPlayState();
            }
            else
            {
                return CoreInputPlayState.Idle;
            }

            return Enum.IsDefined(typeof(CoreInputPlayState), state)
                ? (CoreInputPlayState)state
                : CoreInputPlayState.Idle;
        }
    }

    /// <summary>Gets the last input recording or replay error, or an empty string.</summary>
    public string InputRecordingError
    {
        get
        {
            int status = SendCommand(InputErrorCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return CommandText(result);
            }

            return status == CommandUnknown && !_disposed && _inputError is not null
                ? Marshal.PtrToStringUTF8(_inputError()) ?? string.Empty
                : string.Empty;
        }
    }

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
        int status = SendCommand(PauseCommandId, 1, paused ? 1 : 0, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _setPaused is not null
            ? _setPaused(paused ? 1 : 0)
            : -1;
    }

    /// <summary>Queues one frame step while paused (0 accepted, negative refused).</summary>
    public int StepFrame()
    {
        int status = SendCommand(StepCommandId, 0, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _frameStep is not null ? _frameStep() : -1;
    }

    /// <summary>Sets the presentation pace (1 is real time); 0 accepted, negative refused.</summary>
    /// <param name="multiplier">Speed multiplier from 1 to 8.</param>
    public int SetSpeed(int multiplier)
    {
        int status = SendCommand(SpeedSetCommandId, 1, multiplier, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _setSpeed is not null
            ? _setSpeed(multiplier)
            : -1;
    }

    /// <summary>Gets the current presentation pace (1 is real time).</summary>
    public int Speed
    {
        get
        {
            int status = SendCommand(SpeedGetCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value;
            }

            return status == CommandUnknown && _getSpeed is not null ? _getSpeed() : 1;
        }
    }

    /// <summary>
    /// Queues a fullscreen change for the core's own game window through the
    /// shared command dispatcher.
    /// </summary>
    /// <param name="mode">0 toggles, 1 enters and 2 leaves fullscreen.</param>
    /// <returns>0 when queued, or a negative value when the core refused it.</returns>
    public int RequestFullscreen(int mode)
    {
        if (mode is < 0 or > 2)
        {
            return -1;
        }

        int status = SendCommand(WindowFullscreenCommandId, 1, mode, out NativeCommandResult result);
        return status == 0 ? result.Value : -1;
    }

    /// <summary>Queues a disc change (0 accepted, negative refused).</summary>
    /// <param name="path">ISO/XISO, CHD or ZArchive image.</param>
    public int DiscLoad(string path)
    {
        int status = SendCommand(DiscLoadCommandId, 0, text: path, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _discLoad is not null ? _discLoad(path) : -1;
    }

    /// <summary>Queues a disc eject (0 accepted, negative refused).</summary>
    public int DiscEject()
    {
        int status = SendCommand(DiscEjectCommandId, 0, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _discEject is not null ? _discEject() : -1;
    }

    /// <summary>Gets the last disc request's state.</summary>
    public int DiscStatus
    {
        get
        {
            int status = SendCommand(DiscStatusCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value;
            }

            return status == CommandUnknown && _discStatus is not null ? _discStatus() : 0;
        }
    }

    /// <summary>Gets the last disc request's error text, or an empty string.</summary>
    public string DiscError
    {
        get
        {
            int status = SendCommand(DiscErrorCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return CommandText(result);
            }

            return status == CommandUnknown && _discError is not null
                ? Marshal.PtrToStringUTF8(_discError()) ?? string.Empty
                : string.Empty;
        }
    }

    /// <summary>Queues attachment of a memory-unit image (0 accepted, negative refused).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    /// <param name="path">Writable FATX image.</param>
    public int XmuAttach(int player, int slot, string path)
    {
        int status = SendCommand(
            XmuAttachCommandId, 2, player, slot, text: path,
            out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _xmuAttach is not null
            ? _xmuAttach(player, slot, path)
            : -1;
    }

    /// <summary>Queues detachment of a memory unit (0 accepted, negative refused).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public int XmuDetach(int player, int slot)
    {
        int status = SendCommand(
            XmuDetachCommandId, 2, player, slot, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _xmuDetach is not null
            ? _xmuDetach(player, slot)
            : -1;
    }

    /// <summary>Gets the last memory-unit request's state.</summary>
    public int XmuStatus
    {
        get
        {
            int status = SendCommand(XmuStatusCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return result.Value;
            }

            return status == CommandUnknown && _xmuStatus is not null ? _xmuStatus() : 0;
        }
    }

    /// <summary>Gets the last memory-unit request's error text, or an empty string.</summary>
    public string XmuError
    {
        get
        {
            int status = SendCommand(XmuErrorCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return CommandText(result);
            }

            return status == CommandUnknown && _xmuError is not null
                ? Marshal.PtrToStringUTF8(_xmuError()) ?? string.Empty
                : string.Empty;
        }
    }

    /// <summary>Reports whether a memory-unit slot holds a card (1 yes, 0 no, -1 invalid).</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public int XmuAttached(int player, int slot)
    {
        int status = SendCommand(
            XmuAttachedCommandId, 2, player, slot, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _xmuAttached is not null
            ? _xmuAttached(player, slot)
            : -1;
    }

    /// <summary>Gets an attached card's image path, or an empty string.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public string XmuPath(int player, int slot)
    {
        int status = SendCommand(
            XmuPathCommandId, 2, player, slot, out NativeCommandResult result);
        if (status == 0)
        {
            return CommandText(result);
        }

        if (status != CommandUnknown || _xmuPath is null)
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
        int status = SendCommand(
            SnapshotSaveCommandId, 0, text: name, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _snapshotSave is not null
            ? _snapshotSave(name)
            : -1;
    }

    /// <summary>Queues a snapshot load (0 accepted, negative refused).</summary>
    /// <param name="name">Snapshot name.</param>
    public int SnapshotLoad(string name)
    {
        int status = SendCommand(
            SnapshotLoadCommandId, 0, text: name, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _snapshotLoad is not null
            ? _snapshotLoad(name)
            : -1;
    }

    /// <summary>Queues a snapshot delete (0 accepted, negative refused).</summary>
    /// <param name="name">Snapshot name.</param>
    public int SnapshotDelete(string name)
    {
        int status = SendCommand(
            SnapshotDeleteCommandId, 0, text: name, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _snapshotDelete is not null
            ? _snapshotDelete(name)
            : -1;
    }

    /// <summary>Queues a refresh of the snapshot list (0 accepted).</summary>
    public int SnapshotRefresh()
    {
        int status = SendCommand(
            SnapshotRefreshCommandId, 0, out NativeCommandResult result);
        if (status == 0)
        {
            return result.Value;
        }

        return status == CommandUnknown && _snapshotRefresh is not null
            ? _snapshotRefresh()
            : -1;
    }

    /// <summary>Gets the last request's state.</summary>
    public XemuSaveStateStatus SnapshotStatus
    {
        get
        {
            int status = SendCommand(
                SnapshotStatusCommandId, 0, out NativeCommandResult result);
            int value;
            if (status == 0)
            {
                value = result.Value;
            }
            else if (status == CommandUnknown && _snapshotStatus is not null)
            {
                value = _snapshotStatus();
            }
            else
            {
                return XemuSaveStateStatus.Idle;
            }

            return Enum.IsDefined(typeof(XemuSaveStateStatus), value)
                ? (XemuSaveStateStatus)value
                : XemuSaveStateStatus.Failed;
        }
    }

    /// <summary>Gets the last request's error text, or an empty string.</summary>
    public string SnapshotError
    {
        get
        {
            int status = SendCommand(
                SnapshotErrorCommandId, 0, out NativeCommandResult result);
            if (status == 0)
            {
                return CommandText(result);
            }

            return status == CommandUnknown && _snapshotError is not null
                ? Marshal.PtrToStringUTF8(_snapshotError()) ?? string.Empty
                : string.Empty;
        }
    }

    /// <summary>Gets the snapshot names the last refresh found.</summary>
    public IReadOnlyList<string> SnapshotNames
    {
        get
        {
            int status = SendCommand(
                SnapshotCountCommandId, 0, out NativeCommandResult result);
            int count;
            if (status == 0)
            {
                count = result.Value;
            }
            else if (status == CommandUnknown && _snapshotCount is not null)
            {
                count = _snapshotCount();
            }
            else
            {
                return Array.Empty<string>();
            }

            if (count <= 0)
            {
                return Array.Empty<string>();
            }

            if (status == 0)
            {
                var names = new List<string>(count);
                for (int i = 0; i < count; i++)
                {
                    int nameStatus = SendCommand(
                        SnapshotNameCommandId, 1, i, out NativeCommandResult nameResult);
                    if (nameStatus != 0)
                    {
                        break;
                    }

                    string name = CommandText(nameResult);
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }

                return names;
            }

            if (_snapshotName is null)
            {
                return Array.Empty<string>();
            }

            var fallbackNames = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                string? name = Marshal.PtrToStringUTF8(_snapshotName(i));
                if (!string.IsNullOrEmpty(name))
                {
                    fallbackNames.Add(name);
                }
            }

            return fallbackNames;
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

    private int SendCommand(uint id, int argc, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, 0, 0, 0, 0, null, out result);
    }

    private int SendCommand(uint id, int argc, int arg0, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, 0, 0, 0, null, out result);
    }

    private int SendCommand(uint id, int argc, int arg0, int arg1, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, arg1, 0, 0, null, out result);
    }

    private int SendCommand(
        uint id, int argc, int arg0, int arg1, int arg2, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, arg1, arg2, 0, null, out result);
    }

    private int SendCommand(
        uint id, int argc, int arg0, int arg1, int arg2, int arg3,
        out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, arg1, arg2, arg3, null, out result);
    }

    private int SendCommand(
        uint id, int argc, string? text, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, 0, 0, 0, 0, text, out result);
    }

    private int SendCommand(
        uint id, int argc, int arg0, string? text, out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, 0, 0, 0, text, out result);
    }

    private int SendCommand(
        uint id, int argc, int arg0, int arg1, string? text,
        out NativeCommandResult result)
    {
        return SendCommandFull(id, argc, arg0, arg1, 0, 0, text, out result);
    }

    private int SendCommandFull(
        uint id,
        int argc,
        int arg0,
        int arg1,
        int arg2,
        int arg3,
        string? text,
        out NativeCommandResult result)
    {
        result = default;
        if (_disposed)
        {
            return -1;
        }

        if (_command is null)
        {
            /* An older core has no dispatcher; the caller falls back to the
             * flat export when it sees this status. */
            return CommandUnknown;
        }

        IntPtr nativeText = IntPtr.Zero;
        try
        {
            if (text is not null)
            {
                nativeText = Marshal.StringToCoTaskMemUTF8(text);
            }

            var command = new NativeCommand
            {
                Version = ProtocolVersion,
                Id = id,
                Argc = (uint)argc,
                Arg0 = arg0,
                Arg1 = arg1,
                Arg2 = arg2,
                Arg3 = arg3,
                Text = nativeText,
            };
            return _command(ref command, out result);
        }
        finally
        {
            if (nativeText != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(nativeText);
            }
        }
    }

    private static string CommandText(NativeCommandResult result)
    {
        return result.Text != IntPtr.Zero
            ? Marshal.PtrToStringUTF8(result.Text) ?? string.Empty
            : string.Empty;
    }

    private static T CommandStruct<T>(NativeCommandResult result)
        where T : struct
    {
        int size = Marshal.SizeOf<T>();
        if (result.Data == IntPtr.Zero || result.Size < size)
        {
            return default;
        }

        byte[] bytes = new byte[size];
        Marshal.Copy(result.Data, bytes, 0, size);
        return MemoryMarshal.Read<T>(bytes);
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
