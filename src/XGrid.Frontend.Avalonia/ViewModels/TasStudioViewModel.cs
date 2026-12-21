using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One editable pad button in the TAS input editor.</summary>
public sealed partial class TasPadButtonOption : ObservableObject
{
    /// <summary>Creates a button toggle.</summary>
    /// <param name="label">Short button label.</param>
    /// <param name="mask">XID button bit.</param>
    /// <param name="tooltip">Tooltip text.</param>
    public TasPadButtonOption(string label, uint mask, string tooltip)
    {
        Label = label;
        Mask = mask;
        Tooltip = tooltip;
    }

    /// <summary>Gets the short button label.</summary>
    public string Label { get; }

    /// <summary>Gets the XID button bit.</summary>
    public uint Mask { get; }

    /// <summary>Gets the tooltip text.</summary>
    public string Tooltip { get; }

    /// <summary>Gets or sets a value indicating whether the button is pressed.</summary>
    [ObservableProperty]
    private bool _isPressed;
}

/// <summary>One pad row in the shell-side input display.</summary>
public sealed partial class TasInputPadDisplay : ObservableObject
{
    /// <summary>Creates a pad display row.</summary>
    /// <param name="name">Pad label, such as P1.</param>
    public TasInputPadDisplay(string name)
    {
        Name = name;
    }

    /// <summary>Gets the pad label.</summary>
    public string Name { get; }

    /// <summary>Gets or sets the active button flags.</summary>
    [ObservableProperty]
    private string _buttons = "---------------";

    /// <summary>Gets or sets the stick and trigger values.</summary>
    [ObservableProperty]
    private string _axes = "LX +00000 LY +00000 RX +00000 RY +00000 LT 00000 RT 00000";
}

/// <summary>One marker row on the TAS timeline.</summary>
public sealed class TasMarkerItem
{
    /// <summary>Creates a marker row.</summary>
    /// <param name="marker">Backing marker.</param>
    public TasMarkerItem(InputRecordingMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        Marker = marker;
    }

    /// <summary>Gets the backing marker.</summary>
    public InputRecordingMarker Marker { get; }

    /// <summary>Gets the marker's relative frame.</summary>
    public ulong Frame => Marker.Frame;

    /// <summary>Gets the frame label.</summary>
    public string FrameText => "Frame " + Marker.Frame.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the marker label.</summary>
    public string Label => string.IsNullOrWhiteSpace(Marker.Label) ? "(marker)" : Marker.Label;
}

/// <summary>
/// TAS studio page: timeline editing over <c>.xgin</c> recordings, recording
/// from a bound save state, rerecording a tail from the cursor, segment export,
/// frame scrubbing, input display and deterministic replay verification.
/// </summary>
public sealed partial class TasStudioViewModel : PageViewModel
{
    private const int StableFramePolls = 2;

    private string _documentPath = string.Empty;
    private string _recordingPath = string.Empty;
    private string _recordingSnapshot = string.Empty;
    private string _rerecordCopyPath = string.Empty;
    private string _rerecordTailPath = string.Empty;
    private int _rerecordCutFrame;
    private bool _rerecordActive;
    private bool _rerecordSwitched;
    private bool _rerecordSpeedRaised;
    private int _rerecordPreviousSpeed = 1;
    private bool _sessionWasRunning;
    private bool _finishedReported;

    /// <summary>Creates the TAS studio page.</summary>
    /// <param name="shell">Application shell.</param>
    public TasStudioViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        BuildEditButtons();
        for (int port = 1; port <= InputRecordingFile.PadCount; port++)
        {
            InputDisplayPads.Add(new TasInputPadDisplay("P" + port.ToString(CultureInfo.InvariantCulture)));
        }

        RefreshInputDisplay();
    }

    /// <summary>Gets the loaded or edited recording document.</summary>
    [ObservableProperty]
    private InputRecordingDocument? _document;

    /// <summary>Gets or sets the counter that forces timeline redraws.</summary>
    [ObservableProperty]
    private int _timelineRevision;

    /// <summary>Gets the loaded recording's file name heading.</summary>
    [ObservableProperty]
    private string _movieTitle = "No recording loaded";

    /// <summary>Gets the loaded recording's metadata line.</summary>
    [ObservableProperty]
    private string _movieDetails =
        "Open a .xgin recording or record one from a bound save state. The core owns the picture; this timeline edits input metadata only.";

    /// <summary>Gets the current workflow status line.</summary>
    [ObservableProperty]
    private string _statusText =
        "Open a recording or start one from a bound save state.";

    /// <summary>Gets the last warning or error, or an empty string.</summary>
    [ObservableProperty]
    private string _problemText = string.Empty;

    /// <summary>Gets the scrub cursor frame.</summary>
    [ObservableProperty]
    private int _cursorFrame;

    /// <summary>Gets the segment selection start frame.</summary>
    [ObservableProperty]
    private int _selectionStartFrame;

    /// <summary>Gets the segment selection end frame.</summary>
    [ObservableProperty]
    private int _selectionEndFrame;

    /// <summary>Gets or sets the selected pad number, 1 to 4.</summary>
    [ObservableProperty]
    private int _selectedPad = 1;

    /// <summary>Gets or sets the edit left-stick X value.</summary>
    [ObservableProperty]
    private int _editLeftX;

    /// <summary>Gets or sets the edit left-stick Y value.</summary>
    [ObservableProperty]
    private int _editLeftY;

    /// <summary>Gets or sets the edit right-stick X value.</summary>
    [ObservableProperty]
    private int _editRightX;

    /// <summary>Gets or sets the edit right-stick Y value.</summary>
    [ObservableProperty]
    private int _editRightY;

    /// <summary>Gets or sets the edit left-trigger value.</summary>
    [ObservableProperty]
    private int _editLeftTrigger;

    /// <summary>Gets or sets the edit right-trigger value.</summary>
    [ObservableProperty]
    private int _editRightTrigger;

    /// <summary>Gets or sets the selected marker row.</summary>
    [ObservableProperty]
    private TasMarkerItem? _selectedMarker;

    /// <summary>Gets or sets the label for a new marker.</summary>
    [ObservableProperty]
    private string _markerLabel = "Marker";

    /// <summary>Gets a value indicating whether the core is recording input from TAS.</summary>
    [ObservableProperty]
    private bool _isRecordingMovie;

    /// <summary>Gets a value indicating whether the core is replaying a movie.</summary>
    [ObservableProperty]
    private bool _isPlayingMovie;

    /// <summary>Gets a value indicating whether a rerecord session is active.</summary>
    [ObservableProperty]
    private bool _isRerecording;

    /// <summary>Gets the core replay/rerecord progress text.</summary>
    [ObservableProperty]
    private string _playbackInfo = string.Empty;

    /// <summary>Gets the last determinism verification result.</summary>
    [ObservableProperty]
    private string _verificationText = string.Empty;

    /// <summary>Gets the source label of the shell input display.</summary>
    [ObservableProperty]
    private string _inputDisplaySource = "Live shell pads";

    /// <summary>Gets the pad buttons offered by the input editor.</summary>
    public ObservableCollection<TasPadButtonOption> EditButtons { get; } = [];

    /// <summary>Gets the four-pad shell input display rows.</summary>
    public ObservableCollection<TasInputPadDisplay> InputDisplayPads { get; } = [];

    /// <summary>Gets the timeline markers of the loaded document.</summary>
    public ObservableCollection<TasMarkerItem> Markers { get; } = [];

    /// <summary>Gets the pad choices for the input editor.</summary>
    public IReadOnlyList<int> PadChoices { get; } = [1, 2, 3, 4];

    /// <summary>Gets a value indicating whether a recording is loaded.</summary>
    public bool HasDocument => Document is not null;

    /// <summary>Gets a value indicating whether a warning is shown.</summary>
    public bool HasProblem => ProblemText.Length > 0;

    /// <summary>Gets a value indicating whether a verification result is shown.</summary>
    public bool HasVerification => VerificationText.Length > 0;

    /// <summary>Gets a value indicating whether replay progress text is shown.</summary>
    public bool HasPlaybackInfo => PlaybackInfo.Length > 0;

    /// <summary>Gets a value indicating whether recording can be started.</summary>
    public bool CanStartRecording => !IsRecordingMovie && !IsRerecording;

    /// <summary>Gets a value indicating whether rerecording can be started.</summary>
    public bool CanRerecord => HasDocument && !IsRecordingMovie && !IsRerecording && !IsPlayingMovie;

    /// <summary>Gets a value indicating whether playback can be started.</summary>
    public bool CanPlay => HasDocument && !IsRecordingMovie && !IsRerecording && !IsPlayingMovie;

    /// <summary>Gets a value indicating whether a scrub seek can run.</summary>
    public bool CanSeek => CanPlay;

    /// <summary>Gets a value indicating whether verification can run.</summary>
    public bool CanVerify => CanPlay;

    /// <summary>Gets the cursor and frame-count summary.</summary>
    public string CursorText
    {
        get
        {
            if (Document is not { } document)
            {
                return "Frame 0 / 0";
            }

            ulong total = document.FrameCount;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Frame {CursorFrame} / {(total == 0 ? 0 : total - 1)}  ({total} total)");
        }
    }

    /// <summary>Gets the duration summary of the loaded recording.</summary>
    public string DurationText => Document is { } document
        ? document.Duration.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s"
        : "0.000 s";

    /// <summary>Gets the selection summary.</summary>
    public string SelectionText => string.Create(
        CultureInfo.InvariantCulture,
        $"{SelectionStartFrame} .. {SelectionEndFrame}");

    /// <summary>Refreshes the page when it becomes visible.</summary>
    public void OnNavigatedTo()
    {
        RefreshTimeline();
        RefreshInputDisplay();
    }

    /// <summary>Polls core input state while the page or shell runs.</summary>
    public void Poll()
    {
        if (!Shell.IsRunning)
        {
            if (_sessionWasRunning)
            {
                _sessionWasRunning = false;
                OnSessionEnded();
            }

            RefreshInputDisplay();
            return;
        }

        _sessionWasRunning = true;
        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            return;
        }

        if (IsRecordingMovie && !IsRerecording && !input.IsRecording)
        {
            // The recording was stopped from another menu or the core side.
            IsRecordingMovie = false;
            ReloadStoppedRecording();
        }

        if (_rerecordActive && input.TryGetInfo(out CoreInputInfo rerecordInfo, out _))
        {
            UpdatePlaybackInfo(rerecordInfo);
            if (!_rerecordSwitched
                && rerecordInfo.IsRecording
                && rerecordInfo.PlayState == CoreInputPlayState.Idle)
            {
                _rerecordSwitched = true;
                RestoreRerecordSpeed();
                Shell.SyncTasPaused(true);
                StatusText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rerecording from frame {_rerecordCutFrame}: paused with the new tail recording active. Resume to author input, then stop rerecording.");
                Shell.AddLog(
                    LogLevel.Info,
                    $"Rerecord reached frame {_rerecordCutFrame}; the core paused and is recording new input.",
                    reportBug: false,
                    category: LogCategory.Input);
                Shell.ShowToast("Rerecording paused at the cut frame.");
                NotifyTimelineState();
            }
        }
        else if (IsPlayingMovie && input.TryGetInfo(out CoreInputInfo info, out _))
        {
            UpdatePlaybackInfo(info);
            if (Document is { } document && info.PlayState != CoreInputPlayState.Idle)
            {
                ulong relative = info.PlayFrame >= document.StartFrame
                    ? info.PlayFrame - document.StartFrame
                    : 0;
                int frame = (int)Math.Clamp(relative, 0UL, (ulong)Math.Max(0, (long)document.FrameCount - 1));
                if (CursorFrame != frame)
                {
                    CursorFrame = frame;
                }
            }

            if (info.PlayState == CoreInputPlayState.Finished && !_finishedReported)
            {
                _finishedReported = true;
                StatusText = "Replay reached the last sample and is holding the final input.";
                Shell.ShowToast("Replay finished.");
            }
        }

        RefreshInputDisplay();
    }

    /// <summary>Clears live TAS flags when the console session ends.</summary>
    public void OnSessionEnded()
    {
        if (IsRecordingMovie && !string.IsNullOrWhiteSpace(_recordingPath))
        {
            ReloadStoppedRecording();
        }

        DeleteTempTail(_rerecordTailPath);
        _rerecordSpeedRaised = false;
        IsRecordingMovie = false;
        IsPlayingMovie = false;
        IsRerecording = false;
        _rerecordActive = false;
        _rerecordSwitched = false;
        _rerecordTailPath = string.Empty;
        _rerecordCopyPath = string.Empty;
        _recordingPath = string.Empty;
        PlaybackInfo = string.Empty;
        NotifyTimelineState();
    }

    /// <summary>Opens a recording file into the timeline.</summary>
    [RelayCommand]
    private async Task OpenMovieAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose an input recording",
            FileDialogService.InputRecordingTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!InputRecordingDocument.TryLoad(path, out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail("Could not load the input recording: " + problem);
            return;
        }

        ApplyDocument(document, path);
        StatusText = "Loaded " + Path.GetFileName(path) + ".";
        ProblemText = string.Empty;
        if (Shell.IsRunning
            && Shell.TryGetTasCoreIdentity(out string coreVersion, out string coreCommit)
            && document.DescribeIncompatibility(
                coreVersion,
                coreCommit,
                Shell.CurrentTitleId,
                stateHash: null,
                requireBoundState: false) is { } mismatch)
        {
            ProblemText = "This launch cannot replay the recording: " + mismatch;
        }

        AddLog("Loaded " + path);
    }

    /// <summary>Saves the loaded recording and its timeline sidecar.</summary>
    [RelayCommand]
    private void SaveMovie()
    {
        if (!TrySaveDocument(out string problem))
        {
            Fail(problem);
            return;
        }

        StatusText = "Saved " + Path.GetFileName(_documentPath) + ".";
        AddLog("Saved " + _documentPath);
    }

    /// <summary>Records input from a fresh bound save state.</summary>
    [RelayCommand]
    private async Task RecordFromStateAsync()
    {
        if (!Shell.IsRunning)
        {
            Fail("Power on a game before recording input.");
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            Fail("Input recording needs the core control channel.");
            return;
        }

        if (IsRecordingMovie || IsRerecording || IsPlayingMovie
            || input.IsRecording || input.IsPlaying)
        {
            Fail("Stop the current recording or replay first.");
            return;
        }

        // Save while running: QEMU's snapshot save leaves the main loop
        // unavailable when it is called with the VM already stopped. Then
        // pause, load the saved state and start recording from that exact
        // paused state so the header hash matches the bound snapshot.
        if (Shell.IsPaused)
        {
            if (!Shell.TrySetTasPaused(false, out string resumeProblem))
            {
                Fail(resumeProblem);
                return;
            }

            _ = await Shell.WaitForCoreRunningAsync().ConfigureAwait(true);
        }

        string stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string snapshotName = "xgrid-tas-" + stamp + "-" + Guid.NewGuid().ToString("N")[..4];
        SaveStateResult save = await Shell.SaveTasSnapshotAsync(snapshotName).ConfigureAwait(true);
        if (!save.Succeeded)
        {
            Fail("Could not save the matching state: " + save.Message);
            return;
        }

        _ = Shell.TryRegisterTasSnapshot(snapshotName, "TAS start " + stamp, out _);
        if (!await EnsurePausedAsync().ConfigureAwait(true))
        {
            Fail("Could not pause the machine after saving the matching state.");
            return;
        }

        SaveStateResult restore = await Shell.LoadTasSnapshotAsync(snapshotName).ConfigureAwait(true);
        if (!restore.Succeeded)
        {
            Fail("Could not restore the saved matching state: " + restore.Message);
            return;
        }

        _ = Shell.TrySetTasPaused(true, out _);
        _ = await WaitForPausedAsync().ConfigureAwait(true);

        try
        {
            _ = Directory.CreateDirectory(Shell.TasRecordingsDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail("Could not create the recordings folder: " + exception.Message);
            return;
        }

        string path = RecordingNaming.NextInputPath(Shell.TasRecordingsDirectory, DateTimeOffset.Now);
        if (!input.TryStartRecording(path, out string problem))
        {
            Fail("Could not start input recording: " + problem);
            return;
        }

        _recordingPath = path;
        _recordingSnapshot = snapshotName;
        ProblemText = string.Empty;
        IsRecordingMovie = true;
        StatusText = "Recording from a bound save state; paused until you resume. Stop recording to load the timeline.";
        Shell.ShowToast("Recording started from the bound state.");
        AddLog("TAS recording started from state '" + snapshotName + "': " + path);
    }

    /// <summary>Stops the active TAS recording and loads it into the timeline.</summary>
    [RelayCommand]
    private async Task StopRecordingAsync()
    {
        if (!IsRecordingMovie || IsRerecording)
        {
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is not null && Shell.TrySetTasPaused(true, out _))
        {
            _ = await WaitForPausedAsync().ConfigureAwait(true);
        }

        input?.StopRecording();
        string path = _recordingPath;
        string snapshot = _recordingSnapshot;
        _recordingPath = string.Empty;
        _recordingSnapshot = string.Empty;
        IsRecordingMovie = false;
        NotifyTimelineState();

        if (string.IsNullOrWhiteSpace(path))
        {
            Fail("The input recording path was lost.");
            return;
        }

        if (!InputRecordingDocument.TryLoad(path, out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail("The recording could not be loaded: " + problem);
            return;
        }

        document.StateSnapshotName = snapshot;
        if (!document.Markers.Any(static marker => marker.Frame == 0))
        {
            document.AddMarker(0, "Start state");
        }

        if (!document.TrySave(path, out problem))
        {
            LogWarning("Could not save the recording sidecar: " + problem);
        }

        ApplyDocument(document, path);
        ProblemText = string.Empty;
        StatusText = "Recorded " + document.FrameCount.ToString(CultureInfo.InvariantCulture)
                      + " frames from the bound state.";
        Shell.ShowToast("Input recording loaded into the timeline.");
        AddLog("TAS recording saved to " + path);
    }

    /// <summary>Replays the current movie from its bound state and pauses at the cursor.</summary>
    [RelayCommand]
    private async Task SeekToCursorAsync()
    {
        if (!TryGetReplayDocument(out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail(problem);
            return;
        }

        ulong frame = (ulong)ClampCursor(document);
        if (await PrepareReplayAsync(document).ConfigureAwait(true) is { } prepareProblem)
        {
            Fail(prepareProblem);
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            Fail("Input replay needs the core control channel.");
            return;
        }

        if (frame == 0)
        {
            CursorFrame = 0;
            ProblemText = string.Empty;
            StatusText = "Scrubbed to frame 0 (the bound start state) and paused.";
            AddLog(StatusText);
            return;
        }

        if (!input.TryStartPlaybackUntil(_documentPath, frame, out problem))
        {
            Fail("Could not start the scrub replay: " + problem);
            return;
        }

        if (!Shell.TrySetTasPaused(false, out problem))
        {
            input.StopPlayback();
            Fail(problem);
            return;
        }

        int previousSpeed = Shell.TasSpeedMultiplier;
        _ = Shell.TrySetTasSpeed(8);
        StatusText = "Replaying to frame " + frame.ToString(CultureInfo.InvariantCulture) + " to scrub...";
        bool reached;
        string replayProblem;
        try
        {
            (reached, replayProblem) = await WaitForReplayStopAsync(input, frame).ConfigureAwait(true);
        }
        finally
        {
            input.StopPlayback();
            _ = Shell.TrySetTasSpeed(previousSpeed);
        }

        if (!reached)
        {
            Fail(replayProblem);
            return;
        }

        _ = await WaitForPausedAsync().ConfigureAwait(true);
        Shell.SyncTasPaused(true);
        CursorFrame = ClampCursor(document);
        ProblemText = string.Empty;
        StatusText = "Scrubbed to frame " + CursorFrame.ToString(CultureInfo.InvariantCulture) + " and paused.";
        AddLog(StatusText);
    }

    /// <summary>Replays the movie from the start state.</summary>
    [RelayCommand]
    private async Task PlayFromStartAsync()
    {
        if (!TryGetReplayDocument(out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail(problem);
            return;
        }

        if (await PrepareReplayAsync(document).ConfigureAwait(true) is { } prepareProblem)
        {
            Fail(prepareProblem);
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is null || !input.TryStartPlayback(_documentPath, out problem))
        {
            Fail("Could not start input replay: " + problem);
            return;
        }

        if (!Shell.TrySetTasPaused(false, out problem))
        {
            input.StopPlayback();
            Fail(problem);
            return;
        }

        CursorFrame = 0;
        IsPlayingMovie = true;
        _finishedReported = false;
        ProblemText = string.Empty;
        StatusText = "Replaying " + Path.GetFileName(_documentPath) + " from the bound state.";
        Shell.ShowToast("Replay started.");
        AddLog("TAS replay started from the bound save state: " + _documentPath);
        NotifyTimelineState();
    }

    /// <summary>Stops the active input replay and pauses the machine.</summary>
    [RelayCommand]
    private async Task StopPlaybackAsync()
    {
        Shell.TasInput?.StopPlayback();
        IsPlayingMovie = false;
        _finishedReported = false;
        if (Shell.IsRunning && Shell.TrySetTasPaused(true, out _))
        {
            _ = await WaitForPausedAsync().ConfigureAwait(true);
        }

        StatusText = "Input replay stopped.";
        NotifyTimelineState();
    }

    /// <summary>Starts rerecording from the timeline cursor.</summary>
    [RelayCommand]
    private async Task RerecordFromCursorAsync()
    {
        if (!TryGetReplayDocument(out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail(problem);
            return;
        }

        if (IsRecordingMovie || IsPlayingMovie || IsRerecording)
        {
            Fail("Stop the current recording or replay first.");
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            Fail("Rerecording needs the core control channel.");
            return;
        }

        if (string.IsNullOrWhiteSpace(document.StateSnapshotName))
        {
            Fail("Rerecording needs a bound save state. Record the movie from TAS studio first.");
            return;
        }

        if (!document.TrySave(_documentPath, out problem))
        {
            Fail(problem);
            return;
        }

        int cutFrame = ClampCursor(document);
        if (!await EnsurePausedAsync().ConfigureAwait(true))
        {
            Fail("Could not pause the machine before loading the bound state.");
            return;
        }

        SaveStateResult load = await Shell.LoadTasSnapshotAsync(document.StateSnapshotName).ConfigureAwait(true);
        if (!load.Succeeded)
        {
            Fail("Could not load the bound save state: " + load.Message);
            return;
        }

        if (Shell.TrySetTasPaused(true, out _))
        {
            _ = await WaitForPausedAsync().ConfigureAwait(true);
        }

        string tailPath = RecordingNaming.NextInputPath(Shell.TasRecordingsDirectory, DateTimeOffset.Now);
        if (!input.TryStartRerecord(_documentPath, tailPath, (ulong)cutFrame, out problem))
        {
            Fail("Could not start rerecording: " + problem);
            return;
        }

        _rerecordActive = true;
        _rerecordSwitched = false;
        _rerecordCutFrame = cutFrame;
        _rerecordTailPath = tailPath;
        _rerecordCopyPath = _documentPath;
        IsRerecording = true;
        ProblemText = string.Empty;

        if (cutFrame == 0)
        {
            _rerecordSwitched = true;
            StatusText = "Rerecording from frame 0: paused with the new tail recording active. Resume to author input, then stop rerecording.";
            NotifyTimelineState();
            AddLog("TAS rerecord started at frame 0.");
            return;
        }

        StatusText = "Replaying the prefix to frame " + cutFrame.ToString(CultureInfo.InvariantCulture)
                      + " before recording new input...";
        NotifyTimelineState();

        if (!Shell.TrySetTasPaused(false, out problem))
        {
            input.StopRecording();
            input.StopPlayback();
            ClearRerecordState();
            IsRerecording = false;
            DeleteTempTail(tailPath);
            NotifyTimelineState();
            Fail(problem);
            return;
        }

        _rerecordPreviousSpeed = Shell.TasSpeedMultiplier;
        _ = Shell.TrySetTasSpeed(8);
        _rerecordSpeedRaised = true;
        AddLog("TAS rerecord started at frame " + cutFrame.ToString(CultureInfo.InvariantCulture) + ".");
    }

    /// <summary>Stops rerecording and splices the new tail into the timeline.</summary>
    [RelayCommand]
    private async Task StopRerecordAsync()
    {
        if (!IsRerecording)
        {
            return;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (!_rerecordSwitched)
        {
            input?.StopRecording();
            input?.StopPlayback();
            if (Shell.TrySetTasPaused(true, out _))
            {
                _ = await WaitForPausedAsync().ConfigureAwait(true);
            }

            string cancelledTail = _rerecordTailPath;
            ClearRerecordState();
            DeleteTempTail(cancelledTail);
            IsRerecording = false;
            StatusText = "Rerecord cancelled before reaching the cut frame.";
            NotifyTimelineState();
            return;
        }

        if (Shell.TrySetTasPaused(true, out _))
        {
            _ = await WaitForPausedAsync().ConfigureAwait(true);
        }

        input?.StopRecording();
        string tailPath = _rerecordTailPath;
        int cutFrame = _rerecordCutFrame;
        string documentPath = _rerecordCopyPath;
        ClearRerecordState();
        IsRerecording = false;
        NotifyTimelineState();

        if (Document is not { } document || string.IsNullOrWhiteSpace(documentPath))
        {
            Fail("The rerecord target document is no longer loaded.");
            DeleteTempTail(tailPath);
            return;
        }

        if (!InputRecordingDocument.TryLoad(tailPath, out InputRecordingDocument? tail, out string problem)
            || tail is null)
        {
            Fail("The rerecord tail could not be loaded: " + problem);
            DeleteTempTail(tailPath);
            return;
        }

        try
        {
            document.SpliceRerecord((ulong)cutFrame, tail);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            Fail("The rerecord tail could not be spliced: " + exception.Message);
            DeleteTempTail(tailPath);
            return;
        }

        if (!document.TrySave(documentPath, out problem))
        {
            Fail(problem);
            DeleteTempTail(tailPath);
            return;
        }

        DeleteTempTail(tailPath);
        ProblemText = string.Empty;
        ApplyDocument(document, documentPath);
        StatusText = "Rerecorded from frame " + cutFrame.ToString(CultureInfo.InvariantCulture)
                      + " and saved the spliced recording.";
        Shell.ShowToast("Rerecorded segment spliced into the timeline.");
        AddLog(StatusText);
    }

    /// <summary>Replays the movie twice against the bound state and compares hashes.</summary>
    [RelayCommand]
    private async Task VerifyDeterminismAsync()
    {
        if (!TryGetReplayDocument(out InputRecordingDocument? document, out string problem)
            || document is null)
        {
            Fail(problem);
            return;
        }

        int targetFrame = ClampCursor(document);
        int previousSpeed = Shell.TasSpeedMultiplier;
        _ = Shell.TrySetTasSpeed(1);
        VerificationText = string.Empty;
        StatusText = "Running deterministic replay check (1/2)...";
        TasDeterminismCheck? first = await CaptureReplayHashesAsync(document, targetFrame).ConfigureAwait(true);
        if (first is null)
        {
            _ = Shell.TrySetTasSpeed(previousSpeed);
            Fail(ProblemText);
            return;
        }

        StatusText = "Running deterministic replay check (2/2)...";
        TasDeterminismCheck? second = await CaptureReplayHashesAsync(document, targetFrame).ConfigureAwait(true);
        _ = Shell.TrySetTasSpeed(previousSpeed);
        if (second is null)
        {
            Fail(ProblemText);
            return;
        }

        string? mismatch = first.DescribeMatch(second);
        if (mismatch is null)
        {
            VerificationText = string.Create(
                CultureInfo.InvariantCulture,
                $"Deterministic replay matched at frame {targetFrame}: RAM 0x{first.MemoryHash:X8}, core frame 0x{first.FrameHash.Hash:X8} ({first.FrameHash.Width}x{first.FrameHash.Height}), guest frame {first.FrameHash.FrameCount}.");
            StatusText = "Determinism verified: guest RAM and core frame hashes match.";
            Shell.ShowToast("Deterministic replay verified.");
            AddLog(StatusText + " " + VerificationText);
        }
        else
        {
            VerificationText = "Determinism check failed at frame "
                               + targetFrame.ToString(CultureInfo.InvariantCulture) + ": " + mismatch;
            StatusText = "Determinism check failed.";
            Shell.ShowToast("Determinism check failed.");
            LogWarning(VerificationText);
            ProblemText = VerificationText;
        }

        OnPropertyChanged(nameof(HasVerification));
    }

    /// <summary>Sets the selection start to the cursor.</summary>
    [RelayCommand]
    private void SetSelectionStart()
    {
        SelectionStartFrame = CursorFrame;
        NotifyTimelineState();
    }

    /// <summary>Sets the selection end to the cursor.</summary>
    [RelayCommand]
    private void SetSelectionEnd()
    {
        SelectionEndFrame = CursorFrame;
        NotifyTimelineState();
    }

    /// <summary>Selects the whole timeline.</summary>
    [RelayCommand]
    private void SelectAll()
    {
        if (Document is not { } document)
        {
            return;
        }

        SelectionStartFrame = 0;
        SelectionEndFrame = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue) - 1;
        NotifyTimelineState();
    }

    /// <summary>Exports the selected timeline range as a standalone recording.</summary>
    [RelayCommand]
    private async Task ExportSegmentAsync()
    {
        if (Document is not { } document)
        {
            Fail("Open or record a movie before exporting a segment.");
            return;
        }

        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        int start = Math.Clamp(SelectionStartFrame, 0, Math.Max(0, frameCount - 1));
        int end = Math.Clamp(SelectionEndFrame, 0, Math.Max(0, frameCount - 1));
        if (start > end)
        {
            (start, end) = (end, start);
        }

        string suggested = Path.GetFileNameWithoutExtension(_documentPath);
        if (string.IsNullOrWhiteSpace(suggested))
        {
            suggested = "input";
        }

        string? path = await Shell.Dialogs.PickSaveFileAsync(
            "Export recording segment",
            suggested + "-segment.xgin",
            FileDialogService.InputRecordingTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        uint stateHash = start == 0 ? document.StateHash : 0;
        string snapshot = start == 0 ? document.StateSnapshotName : string.Empty;
        InputRecordingDocument segment = document.CreateSegment(
            (ulong)start,
            (ulong)end,
            stateHash,
            snapshot);
        if (!segment.TrySave(path, out string problem))
        {
            Fail(problem);
            return;
        }

        ProblemText = string.Empty;
        StatusText = string.Create(
            CultureInfo.InvariantCulture,
            $"Exported frames {start}..{end} to {Path.GetFileName(path)}.");
        Shell.ShowToast("Segment exported.");
        AddLog(StatusText);
    }

    /// <summary>Adds a marker at the cursor.</summary>
    [RelayCommand]
    private void AddMarker()
    {
        if (Document is not { } document)
        {
            return;
        }

        string label = string.IsNullOrWhiteSpace(MarkerLabel) ? "Marker" : MarkerLabel.Trim();
        document.AddMarker((ulong)ClampCursor(document), label);
        RefreshTimeline();
        _ = TrySaveDocument(out _);
        StatusText = "Added marker at frame " + CursorFrame.ToString(CultureInfo.InvariantCulture) + ".";
    }

    /// <summary>Removes the selected marker.</summary>
    [RelayCommand]
    private void RemoveMarker()
    {
        if (Document is not { } document || SelectedMarker is null)
        {
            return;
        }

        document.RemoveMarker(SelectedMarker.Marker);
        RefreshTimeline();
        _ = TrySaveDocument(out _);
        StatusText = "Removed marker.";
    }

    /// <summary>Moves the cursor to the selected marker.</summary>
    [RelayCommand]
    private void JumpToMarker()
    {
        if (Document is not { } document || SelectedMarker is null)
        {
            return;
        }

        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        CursorFrame = (int)Math.Clamp(SelectedMarker.Frame, 0UL, (ulong)Math.Max(0, frameCount - 1));
        StatusText = "Jumped to marker '" + SelectedMarker.Label + "'.";
    }

    /// <summary>Loads the selected pad state at the cursor into the editor.</summary>
    [RelayCommand]
    private void LoadEditState()
    {
        if (Document is not { } document)
        {
            return;
        }

        int pad = Math.Clamp(SelectedPad - 1, 0, InputRecordingFile.PadCount - 1);
        InputPadState state = document.PadAtFrame((ulong)ClampCursor(document), pad);
        foreach (TasPadButtonOption option in EditButtons)
        {
            option.IsPressed = (state.Buttons & option.Mask) != 0;
        }

        EditLeftX = state.LeftX;
        EditLeftY = state.LeftY;
        EditRightX = state.RightX;
        EditRightY = state.RightY;
        EditLeftTrigger = state.LeftTrigger;
        EditRightTrigger = state.RightTrigger;
        StatusText = "Loaded pad " + SelectedPad.ToString(CultureInfo.InvariantCulture)
                      + " state at frame " + CursorFrame.ToString(CultureInfo.InvariantCulture) + ".";
    }

    /// <summary>Inserts the editor pad state at the cursor.</summary>
    [RelayCommand]
    private void InsertInput()
    {
        if (Document is not { } document)
        {
            return;
        }

        int pad = Math.Clamp(SelectedPad - 1, 0, InputRecordingFile.PadCount - 1);
        int frame = ClampCursor(document);
        if (document.InsertInput((ulong)frame, pad, BuildEditPadState()))
        {
            RefreshTimeline();
            _ = TrySaveDocument(out _);
            StatusText = "Inserted pad " + SelectedPad.ToString(CultureInfo.InvariantCulture)
                          + " input at frame " + frame.ToString(CultureInfo.InvariantCulture) + ".";
        }
    }

    /// <summary>Deletes the selected pad input change at the cursor.</summary>
    [RelayCommand]
    private void DeleteInput()
    {
        if (Document is not { } document)
        {
            return;
        }

        int pad = Math.Clamp(SelectedPad - 1, 0, InputRecordingFile.PadCount - 1);
        int frame = ClampCursor(document);
        if (document.DeleteInput((ulong)frame, pad))
        {
            RefreshTimeline();
            _ = TrySaveDocument(out _);
            StatusText = "Deleted pad " + SelectedPad.ToString(CultureInfo.InvariantCulture)
                          + " input change at frame " + frame.ToString(CultureInfo.InvariantCulture) + ".";
        }
        else
        {
            StatusText = "No pad input change to delete at frame "
                         + frame.ToString(CultureInfo.InvariantCulture) + ".";
        }
    }

    /// <summary>Clears all pad input in the selected frame range.</summary>
    [RelayCommand]
    private void ClearSelectionInput()
    {
        if (Document is not { } document)
        {
            return;
        }

        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        int start = Math.Clamp(Math.Min(SelectionStartFrame, SelectionEndFrame), 0, Math.Max(0, frameCount - 1));
        int end = Math.Clamp(Math.Max(SelectionStartFrame, SelectionEndFrame), start, Math.Max(0, frameCount - 1));
        document.ClearInput((ulong)start, (ulong)end);
        RefreshTimeline();
        _ = TrySaveDocument(out _);
        StatusText = string.Create(
            CultureInfo.InvariantCulture,
            $"Cleared input over frames {start}..{end}.");
    }

    /// <summary>Toggles pause/resume from the TAS transport.</summary>
    [RelayCommand]
    private void TogglePause()
    {
        if (!Shell.IsRunning)
        {
            Fail("Power on a game first.");
            return;
        }

        if (!Shell.TrySetTasPaused(!Shell.IsPaused, out string problem))
        {
            Fail(problem);
            return;
        }

        StatusText = Shell.IsPaused ? "Paused." : "Running.";
    }

    /// <summary>Steps one frame from the TAS transport.</summary>
    [RelayCommand]
    private void StepFrame()
    {
        if (!Shell.IsRunning || !Shell.IsPaused)
        {
            Fail("Pause the emulator before stepping a frame.");
            return;
        }

        if (!Shell.TryStepTasFrame(out string problem))
        {
            Fail(problem);
            return;
        }

        StatusText = "Stepped one frame.";
    }

    /// <summary>Updates the timeline and computed text after a document change.</summary>
    public void RefreshTimeline()
    {
        TimelineRevision++;
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(CursorText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(SelectionText));
        RefreshMovieDetails();
        RefreshMarkers();
        RefreshInputDisplay();
        NotifyTimelineState();
    }

    private void BuildEditButtons()
    {
        (string Label, uint Mask, string Tip)[] buttons =
        [
            ("A", InputPadButtons.A, "Face button A"),
            ("B", InputPadButtons.B, "Face button B"),
            ("X", InputPadButtons.X, "Face button X"),
            ("Y", InputPadButtons.Y, "Face button Y"),
            ("Left", InputPadButtons.DPadLeft, "D-pad left"),
            ("Up", InputPadButtons.DPadUp, "D-pad up"),
            ("Right", InputPadButtons.DPadRight, "D-pad right"),
            ("Down", InputPadButtons.DPadDown, "D-pad down"),
            ("Back", InputPadButtons.Back, "Back button"),
            ("Start", InputPadButtons.Start, "Start button"),
            ("White", InputPadButtons.White, "White button"),
            ("Black", InputPadButtons.Black, "Black button"),
            ("L3", InputPadButtons.LeftStick, "Left stick click"),
            ("R3", InputPadButtons.RightStick, "Right stick click"),
            ("Guide", InputPadButtons.Guide, "Guide button"),
        ];
        foreach ((string label, uint mask, string tip) in buttons)
        {
            EditButtons.Add(new TasPadButtonOption(label, mask, tip));
        }
    }

    private InputPadState BuildEditPadState()
    {
        uint mask = 0;
        foreach (TasPadButtonOption option in EditButtons)
        {
            if (option.IsPressed)
            {
                mask |= option.Mask;
            }
        }

        return new InputPadState(
            mask,
            EditLeftX,
            EditLeftY,
            EditRightX,
            EditRightY,
            EditLeftTrigger,
            EditRightTrigger);
    }

    private void ApplyDocument(InputRecordingDocument document, string path)
    {
        _documentPath = path;
        Document = document;
        SelectedMarker = null;
        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        CursorFrame = 0;
        SelectionStartFrame = 0;
        SelectionEndFrame = Math.Max(0, frameCount - 1);
        MovieTitle = Path.GetFileName(path);
        ProblemText = string.Empty;
        RefreshTimeline();
    }

    private void RefreshMovieDetails()
    {
        if (Document is not { } document)
        {
            MovieTitle = "No recording loaded";
            MovieDetails = "Open a .xgin recording or record one from a bound save state. The core owns the picture; this timeline edits input metadata only.";
            return;
        }

        string state = document.StateHash == 0
            ? "unbound state"
            : string.Create(CultureInfo.InvariantCulture, $"state 0x{document.StateHash:X8}");
        string snapshot = string.IsNullOrWhiteSpace(document.StateSnapshotName)
            ? "no bound snapshot"
            : "snapshot " + document.StateSnapshotName;
        string build = string.IsNullOrWhiteSpace(document.CoreCommit)
            ? "core " + (string.IsNullOrWhiteSpace(document.CoreVersion) ? "unknown" : document.CoreVersion)
            : "core " + document.CoreVersion + " / " + (document.CoreCommit.Length > 12 ? document.CoreCommit[..12] : document.CoreCommit);
        MovieDetails = string.Create(
            CultureInfo.InvariantCulture,
            $"title {document.TitleId:X8}  start frame {document.StartFrame}  {document.FrameCount} frames  {document.Duration.TotalSeconds:0.000} s  {document.SampleCount} samples  {document.Markers.Count} markers  {state}  {snapshot}  {build}");
    }

    private void RefreshMarkers()
    {
        Markers.Clear();
        if (Document is not { } document)
        {
            SelectedMarker = null;
            return;
        }

        foreach (InputRecordingMarker marker in document.Markers)
        {
            Markers.Add(new TasMarkerItem(marker));
        }

        SelectedMarker ??= Markers.FirstOrDefault();
    }

    private void RefreshInputDisplay()
    {
        InputPadState[] states;
        if (Document is { } document)
        {
            InputDisplaySource = "Timeline frame " + CursorFrame.ToString(CultureInfo.InvariantCulture);
            states = document.StateAtFrame((ulong)Math.Max(0, CursorFrame));
        }
        else if (Shell.IsRunning)
        {
            InputDisplaySource = "Live shell pads";
            states = new InputPadState[InputRecordingFile.PadCount];
            for (int port = 0; port < InputRecordingFile.PadCount; port++)
            {
                states[port] = FromHostPad(Shell.ReadInputPreview(port + 1).Pad);
            }
        }
        else
        {
            InputDisplaySource = "No session";
            states = [InputPadState.Neutral, InputPadState.Neutral, InputPadState.Neutral, InputPadState.Neutral];
        }

        for (int port = 0; port < InputDisplayPads.Count; port++)
        {
            InputPadState state = states[port];
            TasInputPadDisplay row = InputDisplayPads[port];
            row.Buttons = InputPadButtons.FormatFlags(state.Buttons);
            row.Axes = string.Create(
                CultureInfo.InvariantCulture,
                $"LX {state.LeftX,6} LY {state.LeftY,6} RX {state.RightX,6} RY {state.RightY,6} LT {state.LeftTrigger,5} RT {state.RightTrigger,5}");
        }
    }

    private static InputPadState FromHostPad(HostPad pad)
    {
        ReadOnlySpan<byte> analog = pad.Analog;
        ReadOnlySpan<short> sticks = pad.Sticks;
        if (analog.Length < 8 || sticks.Length < 4)
        {
            return InputPadState.Neutral;
        }

        uint mask = 0;
        if (analog[0] > 64) { mask |= InputPadButtons.A; }
        if (analog[1] > 64) { mask |= InputPadButtons.B; }
        if (analog[2] > 64) { mask |= InputPadButtons.X; }
        if (analog[3] > 64) { mask |= InputPadButtons.Y; }
        if ((pad.Buttons & 0x0004) != 0) { mask |= InputPadButtons.DPadLeft; }
        if ((pad.Buttons & 0x0001) != 0) { mask |= InputPadButtons.DPadUp; }
        if ((pad.Buttons & 0x0008) != 0) { mask |= InputPadButtons.DPadRight; }
        if ((pad.Buttons & 0x0002) != 0) { mask |= InputPadButtons.DPadDown; }
        if ((pad.Buttons & 0x0020) != 0) { mask |= InputPadButtons.Back; }
        if ((pad.Buttons & 0x0010) != 0) { mask |= InputPadButtons.Start; }
        if (analog[5] > 64) { mask |= InputPadButtons.White; }
        if (analog[4] > 64) { mask |= InputPadButtons.Black; }
        if ((pad.Buttons & 0x0040) != 0) { mask |= InputPadButtons.LeftStick; }
        if ((pad.Buttons & 0x0080) != 0) { mask |= InputPadButtons.RightStick; }
        return new InputPadState(
            mask,
            sticks[0],
            sticks[1],
            sticks[2],
            sticks[3],
            analog[6] * 32767 / 255,
            analog[7] * 32767 / 255);
    }

    private void UpdatePlaybackInfo(CoreInputInfo info)
    {
        string elapsed = (info.PlayElapsedNanoseconds / 1_000_000_000.0).ToString("0.000", CultureInfo.InvariantCulture);
        string state = info.IsRecording
            ? info.PlayState == CoreInputPlayState.Idle ? "recording new input" : "replaying then recording"
            : info.PlayState.ToString();
        PlaybackInfo = string.Create(
            CultureInfo.InvariantCulture,
            $"{(IsRerecording ? "Rerecord" : "Playback")}: {state}  frame {info.PlayFrame}  time {elapsed} s  elapsed offset {info.PlayOffsetNanoseconds} ns  samples {info.RecordEntries}");
    }

    private bool TryGetReplayDocument(out InputRecordingDocument? document, out string problem)
    {
        document = Document;
        if (!Shell.IsRunning)
        {
            problem = "Power on a game before replaying a recording.";
            return false;
        }

        if (document is null || string.IsNullOrWhiteSpace(_documentPath))
        {
            problem = "Open or record a movie first.";
            return false;
        }

        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            problem = "Input replay needs the core control channel.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(document.StateSnapshotName))
        {
            problem = "The recording has no bound save state. Record it from TAS studio to bind the matching state.";
            return false;
        }

        string coreVersion = string.Empty;
        string coreCommit = string.Empty;
        if (Shell.TryGetTasCoreIdentity(out string version, out string commit))
        {
            coreVersion = version;
            coreCommit = commit;
        }

        string? mismatch = document.DescribeIncompatibility(
            coreVersion,
            coreCommit,
            Shell.CurrentTitleId,
            stateHash: null,
            requireBoundState: true);
        if (mismatch is not null)
        {
            problem = "This recording cannot replay here: " + mismatch + ".";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    private async Task<string?> PrepareReplayAsync(InputRecordingDocument document)
    {
        ICoreInputRecording? input = Shell.TasInput;
        if (input is null)
        {
            return "Input replay needs the core control channel.";
        }

        if (!document.TrySave(_documentPath, out string problem))
        {
            return problem;
        }

        if (input.IsPlaying)
        {
            input.StopPlayback();
        }

        if (!Shell.TrySetTasPaused(true, out problem))
        {
            return problem;
        }

        _ = await WaitForPausedAsync().ConfigureAwait(true);
        SaveStateResult load = await Shell.LoadTasSnapshotAsync(document.StateSnapshotName).ConfigureAwait(true);
        if (!load.Succeeded)
        {
            return "Could not load the bound save state: " + load.Message;
        }

        if (!Shell.TrySetTasPaused(true, out problem))
        {
            return problem;
        }

        _ = await WaitForPausedAsync().ConfigureAwait(true);
        return null;
    }

    private async Task<bool> EnsurePausedAsync()
    {
        if (!Shell.TrySetTasPaused(true, out _))
        {
            return false;
        }

        return await WaitForPausedAsync().ConfigureAwait(true);
    }

    private async Task<bool> WaitForPausedAsync()
    {
        ulong lastFrame = ulong.MaxValue;
        int stable = 0;
        long deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            if (Shell.TryGetTasStatistics(out CoreStatistics stats))
            {
                if (stats.FrameCount == lastFrame)
                {
                    stable++;
                    if (stable >= StableFramePolls)
                    {
                        return true;
                    }
                }
                else
                {
                    stable = 0;
                    lastFrame = stats.FrameCount;
                }
            }

            await Task.Delay(45).ConfigureAwait(true);
        }

        return false;
    }

    private async Task<(bool Reached, string Problem)> WaitForReplayStopAsync(
        ICoreInputRecording input,
        ulong targetFrame)
    {
        long frameBudgetMs = (long)Math.Min(int.MaxValue, targetFrame) * 34;
        long timeoutMs = Math.Max(15_000, frameBudgetMs + 10_000);
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (!input.TryGetInfo(out CoreInputInfo info, out _))
            {
                return (false, "The core stopped answering during the replay.");
            }

            UpdatePlaybackInfo(info);
            if (info.PlayState == CoreInputPlayState.Idle)
            {
                _ = await WaitForPausedAsync().ConfigureAwait(true);
                Shell.SyncTasPaused(true);
                return (true, string.Empty);
            }

            await Task.Delay(20).ConfigureAwait(true);
        }

        return (false, "The replay did not reach the target frame in time.");
    }

    private async Task<TasDeterminismCheck?> CaptureReplayHashesAsync(
        InputRecordingDocument document,
        int targetFrame)
    {
        string problem = string.Empty;
        if (await PrepareReplayAsync(document).ConfigureAwait(true) is { } prepareProblem)
        {
            ProblemText = prepareProblem;
            return null;
        }

        if (targetFrame > 0)
        {
            ICoreInputRecording? input = Shell.TasInput;
            if (input is null || !input.TryStartPlaybackUntil(_documentPath, (ulong)targetFrame, out problem))
            {
                ProblemText = "Could not start the verification replay: " + problem;
                return null;
            }

            if (!Shell.TrySetTasPaused(false, out problem))
            {
                input.StopPlayback();
                ProblemText = problem;
                return null;
            }

            (bool reached, string replayProblem) = await WaitForReplayStopAsync(input, (ulong)targetFrame).ConfigureAwait(true);
            input.StopPlayback();
            if (!reached)
            {
                ProblemText = replayProblem;
                return null;
            }
        }

        if (!Shell.TryHashTasGuestMemory(out uint memoryHash, out problem))
        {
            ProblemText = "Guest RAM hash failed: " + problem;
            return null;
        }

        ICoreFrameHash? frameHashService = Shell.TasFrameHash;
        if (frameHashService is null || !frameHashService.TryGetFrameHash(out CoreFrameHash frameHash, out problem))
        {
            ProblemText = "Core frame hash failed: " + problem;
            return null;
        }

        return new TasDeterminismCheck((ulong)targetFrame, memoryHash, frameHash);
    }

    private bool TrySaveDocument(out string problem)
    {
        if (Document is not { } document || string.IsNullOrWhiteSpace(_documentPath))
        {
            problem = "Open or record a movie first.";
            return false;
        }

        return document.TrySave(_documentPath, out problem);
    }

    private int ClampCursor(InputRecordingDocument document)
    {
        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        return Math.Clamp(CursorFrame, 0, Math.Max(0, frameCount - 1));
    }

    private void ClearRerecordState()
    {
        RestoreRerecordSpeed();
        _rerecordActive = false;
        _rerecordSwitched = false;
        _rerecordTailPath = string.Empty;
        _rerecordCopyPath = string.Empty;
    }

    private void RestoreRerecordSpeed()
    {
        if (!_rerecordSpeedRaised)
        {
            return;
        }

        _rerecordSpeedRaised = false;
        if (Shell.IsRunning)
        {
            _ = Shell.TrySetTasSpeed(_rerecordPreviousSpeed);
        }
    }

    private static void DeleteTempTail(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
            File.Delete(InputRecordingDocument.SidecarPath(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary tail is harmless.
        }
    }

    private void ReloadStoppedRecording()
    {
        // The core finalized the recording externally; load what is on disk.
        if (string.IsNullOrWhiteSpace(_recordingPath))
        {
            return;
        }

        string path = _recordingPath;
        string snapshot = _recordingSnapshot;
        _recordingPath = string.Empty;
        _recordingSnapshot = string.Empty;
        if (InputRecordingDocument.TryLoad(path, out InputRecordingDocument? document, out string problem)
            && document is not null)
        {
            document.StateSnapshotName = snapshot;
            _ = document.TrySave(path, out _);
            ApplyDocument(document, path);
            StatusText = "Input recording stopped and loaded into the timeline.";
        }
        else
        {
            ProblemText = "The stopped recording could not be loaded: " + problem;
        }
    }

    private void NotifyTimelineState()
    {
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(HasVerification));
        OnPropertyChanged(nameof(CursorText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanStartRecording));
        OnPropertyChanged(nameof(CanRerecord));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(CanSeek));
        OnPropertyChanged(nameof(CanVerify));
    }

    private void Fail(string message)
    {
        ProblemText = message;
        StatusText = message;
        LogWarning(message);
        Shell.ShowToast(message);
    }

    private void LogWarning(string message)
    {
        Shell.AddLog(LogLevel.Warning, message, reportBug: false, category: LogCategory.Input);
    }

    private void AddLog(string message)
    {
        Shell.AddLog(LogLevel.Info, message, reportBug: false, category: LogCategory.Input);
    }

    partial void OnDocumentChanged(InputRecordingDocument? value)
    {
        _ = value;
        NotifyTimelineState();
    }

    partial void OnCursorFrameChanged(int value)
    {
        _ = value;
        OnPropertyChanged(nameof(CursorText));
        RefreshInputDisplay();
    }

    partial void OnSelectionStartFrameChanged(int value)
    {
        _ = value;
        OnPropertyChanged(nameof(SelectionText));
    }

    partial void OnSelectionEndFrameChanged(int value)
    {
        _ = value;
        OnPropertyChanged(nameof(SelectionText));
    }

    partial void OnProblemTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasProblem));
    }

    partial void OnVerificationTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasVerification));
    }

    partial void OnPlaybackInfoChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasPlaybackInfo));
    }

    partial void OnIsRecordingMovieChanged(bool value)
    {
        _ = value;
        NotifyTimelineState();
    }

    partial void OnIsPlayingMovieChanged(bool value)
    {
        _ = value;
        NotifyTimelineState();
    }

    partial void OnIsRerecordingChanged(bool value)
    {
        _ = value;
        NotifyTimelineState();
    }
}
