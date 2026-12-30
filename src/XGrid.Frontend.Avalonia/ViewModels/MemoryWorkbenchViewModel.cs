using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Memory;
using XGrid.Frontend.Avalonia.Services.Trainers;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One 16-byte row in the hex viewer.</summary>
public sealed class MemoryHexRow
{
    /// <summary>Creates a row from up to 16 bytes.</summary>
    /// <param name="address">Guest address of the first byte.</param>
    /// <param name="bytes">Bytes in the row.</param>
    public MemoryHexRow(uint address, ReadOnlySpan<byte> bytes)
    {
        AddressText = "0x" + address.ToString("X8", CultureInfo.InvariantCulture);
        HexText = FormatHex(bytes);
        AsciiText = FormatAscii(bytes);
    }

    /// <summary>Gets the formatted address.</summary>
    public string AddressText { get; }

    /// <summary>Gets the fixed-width hexadecimal byte columns.</summary>
    public string HexText { get; }

    /// <summary>Gets the printable ASCII columns.</summary>
    public string AsciiText { get; }

    private static string FormatHex(ReadOnlySpan<byte> bytes)
    {
        const int columns = 16;
        var text = new char[(columns * 3) - 1];
        int position = 0;
        for (int column = 0; column < columns; column++)
        {
            if (column > 0)
            {
                text[position++] = ' ';
            }

            if (column < bytes.Length)
            {
                text[position++] = "0123456789ABCDEF"[bytes[column] >> 4];
                text[position++] = "0123456789ABCDEF"[bytes[column] & 0x0F];
            }
            else
            {
                text[position++] = '-';
                text[position++] = '-';
            }
        }

        return new string(text);
    }

    private static string FormatAscii(ReadOnlySpan<byte> bytes)
    {
        const int columns = 16;
        var text = new char[columns];
        for (int column = 0; column < columns; column++)
        {
            text[column] = column < bytes.Length && bytes[column] is >= 0x20 and <= 0x7E
                ? (char)bytes[column]
                : '.';
        }

        return new string(text);
    }
}

/// <summary>One candidate address in the scan results list.</summary>
public sealed class MemoryCandidateItem
{
    /// <summary>Creates a candidate row.</summary>
    /// <param name="owner">Workbench that owns the list.</param>
    /// <param name="candidate">Scan candidate.</param>
    /// <param name="kind">Pattern kind of the scan.</param>
    internal MemoryCandidateItem(
        MemoryWorkbenchViewModel owner,
        MemoryScanCandidate candidate,
        MemoryScanKind kind)
    {
        Address = candidate.Address;
        Value = candidate.Value;
        AddressText = "0x" + candidate.Address.ToString("X8", CultureInfo.InvariantCulture);
        if (kind == MemoryScanKind.Values)
        {
            ValueText = MemoryValue.FormatValue(candidate.Value);
        }
        else
        {
            MemoryStringEncoding encoding = MemoryValue.EncodingForKind(kind);
            ValueText = "\"" + MemoryValue.FormatString(candidate.Value, encoding) + "\"";
        }

        ReadOnlySpan<byte> preview = candidate.Value.Length > 32
            ? candidate.Value.AsSpan(0, 32)
            : candidate.Value;
        BytesText = MemoryValue.FormatBytes(preview)
                    + (candidate.Value.Length > 32 ? " ..." : string.Empty);
        CanWatch = kind == MemoryScanKind.Values
                   && MemoryValue.IsSupportedWidth(candidate.Value.Length);
        WatchCommand = new RelayCommand(() => owner.WatchCandidate(this));
        InspectCommand = new RelayCommand(() => owner.InspectAddress(Address));
    }

    /// <summary>Gets the guest physical address.</summary>
    public uint Address { get; }

    /// <summary>Gets the value width in bytes.</summary>
    public int Width => Value.Length;

    /// <summary>Gets the formatted address.</summary>
    public string AddressText { get; }

    /// <summary>Gets the formatted value.</summary>
    public string ValueText { get; }

    /// <summary>Gets the raw value bytes as spaced hexadecimal.</summary>
    public string BytesText { get; }

    /// <summary>Gets a value indicating whether this candidate can be watched as a numeric value.</summary>
    public bool CanWatch { get; }

    /// <summary>Gets the command that adds this address to the watch list.</summary>
    public IRelayCommand WatchCommand { get; }

    /// <summary>Gets the command that jumps the hex viewer to this address.</summary>
    public IRelayCommand InspectCommand { get; }

    internal byte[] Value { get; }
}

/// <summary>Mutable runtime state for one watched or frozen address.</summary>
internal sealed class MemoryWatchEntry
{
    /// <summary>Gets the guest physical address.</summary>
    public required uint Address { get; init; }

    /// <summary>Gets the value width in bytes.</summary>
    public required int Width { get; init; }

    /// <summary>Gets or sets the optional label.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets the latest observed value.</summary>
    public required byte[] Value { get; set; }

    /// <summary>Gets or sets the bytes written while frozen.</summary>
    public required byte[] FrozenValue { get; set; }

    /// <summary>Gets or sets a value indicating whether the value is being frozen.</summary>
    public bool Frozen { get; set; }
}

/// <summary>One row in the watch list with its freeze toggle.</summary>
public sealed class MemoryWatchItem : ObservableObject
{
    private readonly MemoryWorkbenchViewModel _owner;
    private string _problemText = string.Empty;

    /// <summary>Creates a watch row.</summary>
    /// <param name="owner">Workbench that owns the list.</param>
    /// <param name="entry">Runtime entry.</param>
    internal MemoryWatchItem(MemoryWorkbenchViewModel owner, MemoryWatchEntry entry)
    {
        _owner = owner;
        Entry = entry;
        AddressText = "0x" + entry.Address.ToString("X8", CultureInfo.InvariantCulture);
        RemoveCommand = new RelayCommand(() => _owner.RemoveWatch(this));
        InspectCommand = new RelayCommand(() => _owner.InspectAddress(entry.Address));
    }

    /// <summary>Gets the guest physical address formatted as hex.</summary>
    public string AddressText { get; }

    /// <summary>Gets the width text.</summary>
    public string WidthText => Entry.Width == 1
        ? "1 byte"
        : Entry.Width.ToString(CultureInfo.InvariantCulture) + " bytes";

    /// <summary>Gets the latest observed value formatted as a little-endian integer.</summary>
    public string ValueText => MemoryValue.FormatValue(Entry.Value);

    /// <summary>Gets the latest observed bytes as spaced hexadecimal.</summary>
    public string BytesText => MemoryValue.FormatBytes(Entry.Value);

    /// <summary>Gets the optional imported label, or an empty string.</summary>
    public string Label => Entry.Label;

    /// <summary>Gets a value indicating whether a label is present.</summary>
    public bool HasLabel => Entry.Label.Length > 0;

    /// <summary>Gets the freeze status text.</summary>
    public string FreezeStateText => Entry.Frozen
        ? "Frozen; polling writes every " + MemoryAccess.FreezePollIntervalMs.ToString(CultureInfo.InvariantCulture) + " ms"
        : "Not frozen";

    /// <summary>Gets the last read or write problem, or an empty string.</summary>
    public string ProblemText => _problemText;

    /// <summary>Gets a value indicating whether a problem is shown.</summary>
    public bool HasProblem => _problemText.Length > 0;

    /// <summary>
    /// Gets or sets the freeze toggle. Enabling asks for confirmation and
    /// reads the current value before any write; disabling stops polling writes.
    /// </summary>
    public bool Frozen
    {
        get => Entry.Frozen;
        set
        {
            if (FreezeChanging || value == Entry.Frozen)
            {
                return;
            }

            _ = _owner.SetWatchFrozenAsync(this, value);
        }
    }

    /// <summary>Gets the command that jumps the hex viewer to this address.</summary>
    public IRelayCommand InspectCommand { get; }

    /// <summary>Gets the command that removes this entry from the watch list.</summary>
    public IRelayCommand RemoveCommand { get; }

    internal MemoryWatchEntry Entry { get; }

    internal bool FreezeChanging { get; set; }

    internal void SetValue(byte[] value)
    {
        Entry.Value = value;
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(BytesText));
    }

    internal void SetProblem(string problem)
    {
        if (string.Equals(_problemText, problem, StringComparison.Ordinal))
        {
            return;
        }

        _problemText = problem;
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(HasProblem));
    }

    internal void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(Frozen));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(BytesText));
        OnPropertyChanged(nameof(FreezeStateText));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(HasLabel));
    }

    internal void NotifyFrozenChanged()
    {
        OnPropertyChanged(nameof(Frozen));
        OnPropertyChanged(nameof(FreezeStateText));
    }
}

/// <summary>One scripted cheat row in the memory workbench.</summary>
public sealed class MemoryCheatScriptItem : ObservableObject
{
    private readonly MemoryWorkbenchViewModel _owner;
    private bool _enabled;
    private string _problemText = string.Empty;
    private MemoryCheatScript _script;
    private bool _compileFailed;

    /// <summary>Creates a script row.</summary>
    /// <param name="owner">Workbench that owns the row.</param>
    /// <param name="script">Parsed script definition.</param>
    internal MemoryCheatScriptItem(MemoryWorkbenchViewModel owner, MemoryCheatScript script)
    {
        _owner = owner;
        _script = script;
        _enabled = script.Enabled;
        Name = script.Name;
        Note = script.Note;
        LinesText = string.Join("  ", script.Lines);
    }

    /// <summary>Gets the display name.</summary>
    public string Name { get; }

    /// <summary>Gets the optional note.</summary>
    public string Note { get; }

    /// <summary>Gets a value indicating whether a note is present.</summary>
    public bool HasNote => Note.Length > 0;

    /// <summary>Gets the once/per-frame mode text.</summary>
    public string ModeText => _script.Once ? "Once per enable" : "Run every frame";

    /// <summary>Gets the script line preview.</summary>
    public string LinesText { get; }

    /// <summary>Gets the line count text.</summary>
    public string LineCountText => _script.Lines.Count == 1
        ? "1 line"
        : _script.Lines.Count.ToString(CultureInfo.InvariantCulture) + " lines";

    /// <summary>Gets the latest compile or runtime problem, or an empty string.</summary>
    public string ProblemText => _problemText;

    /// <summary>Gets a value indicating whether a problem is shown.</summary>
    public bool HasProblem => _problemText.Length > 0;

    /// <summary>Gets the enable-toggle tooltip.</summary>
    public string EnabledTooltip { get; } = "Enable or disable this scripted cheat in the core";

    /// <summary>
    /// Gets or sets whether the scripted cheat is enabled. Enabling asks for
    /// confirmation because scripted cheats write guest memory every frame.
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Approving || value == _enabled)
            {
                return;
            }

            _ = _owner.SetScriptEnabledAsync(this, value);
        }
    }

    internal bool Approving { get; set; }

    internal int CoreIndex { get; set; } = -1;

    internal bool RuntimeActive { get; set; }

    internal bool CompileFailed => _compileFailed;

    internal MemoryCheatScript Script => _script;

    internal void SetEnabledState(bool enabled)
    {
        _enabled = enabled;
        OnPropertyChanged(nameof(Enabled));
    }

    internal void SetScript(MemoryCheatScript script)
    {
        _script = script;
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(LineCountText));
    }

    internal void SetProblem(string problem)
    {
        if (string.Equals(_problemText, problem, StringComparison.Ordinal))
        {
            return;
        }

        _problemText = problem;
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(HasProblem));
    }

    internal void SetCompileProblem(string problem)
    {
        _compileFailed = problem.Length > 0;
        SetProblem(problem);
    }

    internal MemoryCheatScript Snapshot(bool enabled)
    {
        return new MemoryCheatScript
        {
            Name = Name,
            Note = Note,
            Enabled = enabled,
            Once = _script.Once,
            Lines = _script.Lines,
        };
    }
}

/// <summary>One option toggled in an Xbox console trainer file.</summary>
public sealed class MemoryTrainerOptionItem : ObservableObject
{
    private readonly MemoryWorkbenchViewModel _owner;
    private bool _enabled;

    /// <summary>Creates a trainer option row.</summary>
    /// <param name="owner">Workbench that owns the row.</param>
    /// <param name="file">Trainer file the option belongs to.</param>
    /// <param name="index">Option index in the trainer.</param>
    /// <param name="label">Option label.</param>
    /// <param name="enabled">Whether the option is armed.</param>
    internal MemoryTrainerOptionItem(
        MemoryWorkbenchViewModel owner,
        MemoryTrainerFileItem file,
        int index,
        string label,
        bool enabled)
    {
        _owner = owner;
        File = file;
        Index = index;
        Label = label;
        _enabled = enabled;
    }

    /// <summary>Gets the owning trainer file.</summary>
    internal MemoryTrainerFileItem File { get; }

    /// <summary>Gets the option index.</summary>
    internal int Index { get; }

    /// <summary>Gets the option label.</summary>
    public string Label { get; }

    /// <summary>Gets the option toggle tooltip.</summary>
    public string EnabledTooltip { get; } = "Enable this trainer option for the next launch";

    /// <summary>Gets or sets whether the option is armed for the next launch.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Approving || value == _enabled)
            {
                return;
            }

            _ = _owner.SetTrainerOptionAsync(this, value);
        }
    }

    internal bool Approving { get; set; }

    internal void SetEnabledState(bool enabled)
    {
        _enabled = enabled;
        OnPropertyChanged(nameof(Enabled));
    }
}

/// <summary>One Xbox console trainer file and its option toggles.</summary>
public sealed class MemoryTrainerFileItem
{
    /// <summary>Creates a trainer file row.</summary>
    /// <param name="entry">Discovered trainer file.</param>
    /// <param name="states">Normalized saved option states.</param>
    /// <param name="owner">Workbench that owns the row.</param>
    internal MemoryTrainerFileItem(
        TrainerFileEntry entry,
        string states,
        MemoryWorkbenchViewModel owner)
    {
        Entry = entry;
        FileName = entry.FileName;
        Name = string.IsNullOrWhiteSpace(entry.Trainer.Name)
            ? entry.FileName
            : entry.Trainer.Name;
        FormatText = entry.Trainer.IsXbtf ? "XBTF" : "ETM";
        OptionCountText = entry.Trainer.Labels.Count == 1
            ? "1 option"
            : entry.Trainer.Labels.Count.ToString(CultureInfo.InvariantCulture) + " options";
        CompatibilityText = entry.Trainer.BuildTimes.Count > 0
            ? "Build check: " + string.Join(
                ", ",
                entry.Trainer.BuildTimes.Select(XboxTrainerParser.FormatTimestamp))
            : entry.Trainer.ChecksBuild
                ? "Checks the XBE build timestamp"
                : "No build timestamp check";
        for (int index = 0; index < entry.Trainer.Labels.Count; index++)
        {
            string label = entry.Trainer.Labels[index];
            if (string.IsNullOrWhiteSpace(label))
            {
                label = "Option " + (index + 1).ToString(CultureInfo.InvariantCulture);
            }

            bool enabled = index < states.Length && states[index] == '1';
            Options.Add(new MemoryTrainerOptionItem(owner, this, index, label, enabled));
        }
    }

    /// <summary>Gets the discovered trainer file.</summary>
    internal TrainerFileEntry Entry { get; }

    /// <summary>Gets the file name.</summary>
    public string FileName { get; }

    /// <summary>Gets the trainer's own title.</summary>
    public string Name { get; }

    /// <summary>Gets the file format label.</summary>
    public string FormatText { get; }

    /// <summary>Gets the option count text.</summary>
    public string OptionCountText { get; }

    /// <summary>Gets the build-check description.</summary>
    public string CompatibilityText { get; }

    /// <summary>Gets the option toggles in option order.</summary>
    public ObservableCollection<MemoryTrainerOptionItem> Options { get; } = [];

    /// <summary>Gets a value indicating whether the trainer has any options.</summary>
    public bool HasOptions => Options.Count > 0;
}

/// <summary>
/// Memory and cheat workbench page: hex viewer with address jump and live
/// refresh, exact/changed value scans, watch list, freeze toggles and
/// per-title cheat files reusing the patch JSON shape for import/export.
/// </summary>
public sealed partial class MemoryWorkbenchViewModel : PageViewModel
{
    private readonly IMemoryWorkbenchHost _host;
    private readonly MemoryCheatStore _store;
    private readonly TrainerCatalog _trainerCatalog;
    private uint _titleId;
    private uint _titleVersion;
    private string _titleName = string.Empty;
    private uint _viewAddress;
    private MemoryScanState? _scanState;
    private CancellationTokenSource? _scanCancellation;
    private bool _scanInFlight;
    private bool _pollInFlight;
    private bool _hexRefreshInFlight;
    private bool _shutDown;
    private int _scanPercent;
    private int _sessionGeneration;
    private int _freezeRevision;
    private long _nextFreezeAt;
    private long _nextWatchReadAt;
    private long _nextHexRefreshAt;
    private bool _scriptsNeedUpload;
    private long _nextScriptUploadAttempt;
    private const int ScriptUploadRetryMs = 250;

    /// <summary>Creates the workbench for the shell.</summary>
    /// <param name="shell">Application shell.</param>
    public MemoryWorkbenchViewModel(MainWindowViewModel shell)
        : this(new MemoryWorkbenchHost(shell))
    {
    }

    /// <summary>Creates the workbench against an injected host (tests and tools).</summary>
    /// <param name="host">Host services.</param>
    internal MemoryWorkbenchViewModel(IMemoryWorkbenchHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _store = new MemoryCheatStore(host.DataDirectory);
        _trainerCatalog = new TrainerCatalog(host.DataDirectory);
    }

    /// <summary>Gets or sets the hex viewer's jump address text.</summary>
    [ObservableProperty]
    private string _addressText = "0x00000000";

    /// <summary>Gets or sets a value indicating whether the hex viewer refreshes while visible.</summary>
    [ObservableProperty]
    private bool _liveRefresh = true;

    /// <summary>Gets or sets the hex viewer status line.</summary>
    [ObservableProperty]
    private string _hexStatus = "Power on the console to read guest memory.";

    /// <summary>Gets or sets the direct-write address text.</summary>
    [ObservableProperty]
    private string _writeAddressText = "0x00000000";

    /// <summary>Gets or sets the direct-write hexadecimal bytes.</summary>
    [ObservableProperty]
    private string _writeBytesText = string.Empty;

    /// <summary>Gets or sets the direct-write status line.</summary>
    [ObservableProperty]
    private string _writeStatus = "Writes target guest RAM only; MMIO and device registers are refused.";

    /// <summary>Gets or sets the value text for exact or text scans.</summary>
    [ObservableProperty]
    private string _valueText = "0";

    /// <summary>Gets or sets the selected scan mode: 0 value, 1 UTF-8 text, 2 UTF-16LE text.</summary>
    [ObservableProperty]
    private int _selectedScanModeIndex;

    /// <summary>Gets or sets the selected value width in bytes: 1, 2 or 4.</summary>
    [ObservableProperty]
    private int _selectedWidth = 4;

    /// <summary>Gets or sets a value indicating whether a scan is running.</summary>
    [ObservableProperty]
    private bool _isScanning;

    /// <summary>Gets or sets the scan status line.</summary>
    [ObservableProperty]
    private string _scanStatus = "Enter a value and run First scan.";

    /// <summary>Gets or sets the loaded title heading.</summary>
    [ObservableProperty]
    private string _titleText = "No title loaded.";

    /// <summary>Gets or sets the per-title cheat file status.</summary>
    [ObservableProperty]
    private string _cheatStatus = "No per-title cheat file loaded.";

    /// <summary>Gets or sets the trainer files summary status.</summary>
    [ObservableProperty]
    private string _trainerStatus = "No trainer files loaded.";

    /// <summary>Gets or sets the trainer scan warning, or an empty string.</summary>
    [ObservableProperty]
    private string _trainerWarning = string.Empty;

    /// <summary>Gets or sets the file or import warning, or an empty string.</summary>
    [ObservableProperty]
    private string _warning = string.Empty;

    /// <summary>Gets the selectable value widths.</summary>
    public IReadOnlyList<int> WidthChoices { get; } = MemoryValue.Widths;

    /// <summary>Gets a value indicating whether the value width applies to the selected scan mode.</summary>
    public bool IsValueScan => SelectedScanModeIndex == 0;

    internal MemoryScanKind SelectedScanKind => SelectedScanModeIndex switch
    {
        1 => MemoryScanKind.TextUtf8,
        2 => MemoryScanKind.TextUtf16Le,
        _ => MemoryScanKind.Values,
    };

    partial void OnSelectedScanModeIndexChanged(int value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsValueScan));
    }

    /// <summary>Gets the hex viewer rows for the current page.</summary>
    public ObservableCollection<MemoryHexRow> HexRows { get; } = [];

    /// <summary>Gets the current scan candidates.</summary>
    public ObservableCollection<MemoryCandidateItem> Candidates { get; } = [];

    /// <summary>Gets the watched values.</summary>
    public ObservableCollection<MemoryWatchItem> Watches { get; } = [];

    /// <summary>Gets the scripted cheats loaded for the title.</summary>
    public ObservableCollection<MemoryCheatScriptItem> Scripts { get; } = [];

    /// <summary>Gets the Xbox console trainer files discovered for the title.</summary>
    public ObservableCollection<MemoryTrainerFileItem> Trainers { get; } = [];

    /// <summary>Gets the trainer card title.</summary>
    public string TrainersTitle { get; } = "Trainer files (.etm / .xbtf)";

    /// <summary>Gets the trainer card help text.</summary>
    public string TrainersHelpText { get; } =
        "Xbox scene trainer files run their guest x86 code once before the game's entry point. "
        + "Set them per title: put .etm or .xbtf files in trainers/<TITLEID>/ and toggle options here; "
        + "changes apply on the next launch. The game image is never modified. "
        + "Trainers can patch the game in ways that crash or corrupt a title; use files from a source you trust.";

    /// <summary>Gets a value indicating whether any trainer files are loaded.</summary>
    public bool HasTrainers => Trainers.Count > 0;

    /// <summary>Gets a value indicating whether the empty trainer state is shown.</summary>
    public bool HasNoTrainers => Trainers.Count == 0;

    /// <summary>Gets the empty-state text for trainer files.</summary>
    public string TrainersEmptyText => _titleId == 0
        ? "Load a title to discover its trainer files."
        : string.Create(
            CultureInfo.InvariantCulture,
            $"No trainer files for 0x{_titleId:X8}. Put .etm or .xbtf files in trainers/{_titleId:X8}/, then choose Refresh trainers.");

    /// <summary>Gets a value indicating whether a trainer warning is shown.</summary>
    public bool HasTrainerWarning => TrainerWarning.Length > 0;

    /// <summary>Gets the scripted cheats card title.</summary>
    public string ScriptsTitle { get; } = "Scripted cheats";

    /// <summary>Gets the scripted cheats syntax help text.</summary>
    public string ScriptsHelpText { get; } = "Scripted cheats follow the cheats.txt syntax: w8/w16/w32/wf writes, if8/if16/if32/iff comparisons with else/end, [A]+/-N pointer chains, and once or per-frame execution. Enabling asks for confirmation; a wrong address or value can crash or corrupt the game.";

    /// <summary>Gets the empty-state text for scripted cheats.</summary>
    public string ScriptsEmptyText { get; } = "No scripted cheats in this title's cheat file.";

    /// <summary>Gets a value indicating whether any scripted cheats are loaded.</summary>
    public bool HasScripts => Scripts.Count > 0;

    /// <summary>Gets the scripted cheat summary text.</summary>
    public string ScriptSummary
    {
        get
        {
            if (Scripts.Count == 0)
            {
                return "No scripted cheats loaded.";
            }

            int active = Scripts.Count(static item => item.RuntimeActive);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{Scripts.Count} scripted cheat(s), {active} active in the core. Scripts support w8/w16/w32/wf, if/else/end, pointer chains and once/per-frame semantics.");
        }
    }

    /// <summary>Gets a value indicating whether a scan returned candidates.</summary>
    public bool HasCandidates => Candidates.Count > 0;

    /// <summary>Gets a value indicating whether any watch entries exist.</summary>
    public bool HasWatches => Watches.Count > 0;

    /// <summary>Gets a value indicating whether a file warning is shown.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets the watch list summary text.</summary>
    public string WatchSummary
    {
        get
        {
            if (Watches.Count == 0)
            {
                return "No watched values.";
            }

            int frozen = 0;
            foreach (MemoryWatchItem item in Watches)
            {
                if (item.Entry.Frozen)
                {
                    frozen++;
                }
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{Watches.Count} watched value(s), {frozen} frozen; polling writes every {MemoryAccess.FreezePollIntervalMs} ms while the console runs.");
        }
    }

    /// <summary>Gets the current title id, or 0 when no title context is loaded.</summary>
    internal uint ActiveTitleId => _titleId;

    /// <summary>Gets the last requested hex viewer address.</summary>
    internal uint ViewAddress => _viewAddress;

    /// <summary>Gets the retained scan state, or null.</summary>
    internal MemoryScanState? ScanState => _scanState;

    partial void OnWarningChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasWarning));
    }

    partial void OnTrainerWarningChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(HasTrainerWarning));
    }

    /// <summary>Refreshes the page when navigation selects it.</summary>
    public void OnNavigatedTo()
    {
        if (_shutDown)
        {
            return;
        }

        SyncTitleFromHost();
        if (!_host.IsRunning)
        {
            HexStatus = "Power on the console to read guest memory.";
            return;
        }

        _nextHexRefreshAt = Environment.TickCount64 + MemoryAccess.HexRefreshIntervalMs;
        _ = RefreshHexAsync(_viewAddress);
    }

    /// <summary>Loads a title's cheat file when the shell navigates here for a title.</summary>
    /// <param name="game">Game to inspect, or null for the running title.</param>
    internal void FilterTo(GameEntry? game)
    {
        if (_shutDown)
        {
            return;
        }

        if (_host.IsRunning)
        {
            SyncTitleFromHost();
            return;
        }

        if (game is { TitleId: not 0 })
        {
            LoadTitle(game.TitleId, game.XbeVersion, game.Title, log: false);
        }
    }

    /// <summary>Notifies the workbench that a new console session started.</summary>
    internal void OnSessionStarted()
    {
        if (_shutDown)
        {
            return;
        }

        _ = Interlocked.Increment(ref _sessionGeneration);
        Interlocked.Increment(ref _freezeRevision);
        _scanCancellation?.Cancel();
        _nextFreezeAt = 0;
        _nextWatchReadAt = 0;
        _nextHexRefreshAt = 0;
        if (!_host.IsRunning)
        {
            return;
        }

        uint titleId = _host.CurrentTitleId;
        if (titleId != 0)
        {
            LoadTitle(titleId, _host.CurrentXbeVersion, _host.CurrentTitleName, log: true);
        }
        else
        {
            LoadTitle(0, 0, string.Empty, log: false);
            CheatStatus = "Waiting for the running title to report its title id...";
        }
    }

    /// <summary>Follows a title id reported by the running core.</summary>
    /// <param name="titleId">Title id reported by the core, or 0.</param>
    internal void OnTitleReported(uint titleId)
    {
        if (_shutDown || !_host.IsRunning || titleId == 0)
        {
            return;
        }

        if (titleId == _titleId)
        {
            if (_scriptsNeedUpload
                && Environment.TickCount64 >= _nextScriptUploadAttempt)
            {
                ApplyScriptsToCore(log: false);
            }

            return;
        }

        if (_titleId == 0 && Watches.Count > 0)
        {
            MemoryCheatEntry[] pending = Watches
                .Select(static item => new MemoryCheatEntry
                {
                    Address = item.Entry.Address,
                    Bytes = (item.Entry.Frozen
                             && item.Entry.FrozenValue.Length == item.Entry.Width
                            ? item.Entry.FrozenValue
                            : item.Entry.Value).ToArray(),
                    Label = item.Entry.Label,
                    Frozen = item.Entry.Frozen,
                })
                .ToArray();
            LoadTitle(titleId, _host.CurrentXbeVersion, _host.CurrentTitleName, log: true);
            bool added = false;
            foreach (MemoryCheatEntry entry in pending)
            {
                if (Watches.Any(item =>
                        item.Entry.Address == entry.Address
                        && item.Entry.Width == entry.Width))
                {
                    continue;
                }

                var runtime = new MemoryWatchEntry
                {
                    Address = entry.Address,
                    Width = entry.Bytes.Length,
                    Label = entry.Label,
                    Value = entry.Bytes.ToArray(),
                    FrozenValue = entry.Bytes.ToArray(),
                    Frozen = entry.Frozen,
                };
                Watches.Add(new MemoryWatchItem(this, runtime));
                added = true;
            }

            if (added)
            {
                if (!PersistWatches(out string problem))
                {
                    _host.LogWarning("Cheat file: " + problem);
                    _host.ShowToast("Could not save the cheat file.");
                }

                UpdateWatchSummary();
            }

            return;
        }

        LoadTitle(titleId, _host.CurrentXbeVersion, _host.CurrentTitleName, log: true);
    }

    /// <summary>Stops polling when the console powers off or stops.</summary>
    internal void OnSessionEnded()
    {
        _ = Interlocked.Increment(ref _sessionGeneration);
        Interlocked.Increment(ref _freezeRevision);
        _scanCancellation?.Cancel();
        _scanCancellation = null;
        _scanInFlight = false;
        IsScanning = false;
        _scanState = null;
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        ScanStatus = "Power on the console and run First scan.";
        _nextFreezeAt = 0;
        _nextWatchReadAt = 0;
        _nextHexRefreshAt = 0;
        HexStatus = _titleId != 0
            ? $"Powered off. Last view was 0x{_viewAddress:X8}; power on to refresh."
            : "Power on the console to read guest memory.";
        WriteStatus = "Power on the console before writing guest RAM.";
        _scriptsNeedUpload = false;
        _nextScriptUploadAttempt = 0;
        ClearCoreScripts();
        foreach (MemoryCheatScriptItem script in Scripts)
        {
            script.RuntimeActive = false;
            script.CoreIndex = -1;
        }

        UpdateScriptSummary();
        CheatStatus = Watches.Count == 0
            ? "No watched values."
            : WatchSummary + " Freeze polling stopped because the console is off.";
        OnPropertyChanged(nameof(WatchSummary));
    }

    /// <summary>Stops all workbench work before the shell shuts down.</summary>
    internal void Shutdown()
    {
        if (_shutDown)
        {
            return;
        }

        _shutDown = true;
        _ = Interlocked.Increment(ref _sessionGeneration);
        Interlocked.Increment(ref _freezeRevision);
        _scanCancellation?.Cancel();
        _scanCancellation = null;
        _scanInFlight = false;
        IsScanning = false;
    }

    /// <summary>Called from the shell UI tick to drive live refresh and freeze polling.</summary>
    public void Poll()
    {
        if (_shutDown || !_host.IsRunning)
        {
            return;
        }

        SyncTitleFromHost();
        if (_scriptsNeedUpload
            && Environment.TickCount64 >= _nextScriptUploadAttempt)
        {
            _nextScriptUploadAttempt = Environment.TickCount64 + ScriptUploadRetryMs;
            ApplyScriptsToCore(log: false);
        }

        long now = Environment.TickCount64;
        if (IsScanning)
        {
            int percent = Volatile.Read(ref _scanPercent);
            ScanStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Scanning guest RAM... {percent}%");
        }

        if (IsActive
            && LiveRefresh
            && !_scanInFlight
            && !_hexRefreshInFlight
            && !_host.IsSaveStateBusy
            && now >= _nextHexRefreshAt)
        {
            _nextHexRefreshAt = now + MemoryAccess.HexRefreshIntervalMs;
            _ = RefreshHexAsync(_viewAddress);
        }

        if (_host.Memory is null || _host.IsSaveStateBusy)
        {
            return;
        }

        bool writeDue = now >= _nextFreezeAt
                        && Watches.Any(static watch => watch.Entry.Frozen);
        bool readDue = now >= _nextWatchReadAt && Watches.Count > 0;
        if (!writeDue && !readDue)
        {
            return;
        }

        if (writeDue)
        {
            _nextFreezeAt = now + MemoryAccess.FreezePollIntervalMs;
        }

        if (readDue)
        {
            _nextWatchReadAt = now + MemoryAccess.WatchReadIntervalMs;
        }

        _ = RunWatchPollAsync(writeDue, readDue);
    }

    /// <summary>Runs one watch poll and freeze-write pass (tests and manual refresh).</summary>
    /// <param name="writeFreezes">True to write frozen entries.</param>
    /// <param name="readWatches">True to read current watch values.</param>
    /// <returns>A task that completes when the pass is applied.</returns>
    internal Task PollNowAsync(bool writeFreezes = true, bool readWatches = true)
    {
        if (_shutDown || !_host.IsRunning || _host.IsSaveStateBusy)
        {
            return Task.CompletedTask;
        }

        return RunWatchPollAsync(writeFreezes, readWatches);
    }

    /// <summary>
    /// Reapplies active freezes right after a save-state load completes, so a
    /// successful load keeps the user's freeze toggles and immediately
    /// overwrites the restored bytes with the frozen values.
    /// </summary>
    /// <returns>A task that completes when the reapply pass finishes.</returns>
    internal async Task ReapplyFreezesAfterSaveStateLoadAsync()
    {
        if (_shutDown || !_host.IsRunning || _host.Memory is not { } memory)
        {
            return;
        }

        MemoryWatchSnapshot[] frozen = Watches
            .Where(static watch => watch.Entry.Frozen)
            .Select(static watch => new MemoryWatchSnapshot
            {
                Address = watch.Entry.Address,
                Width = watch.Entry.Width,
                Frozen = true,
                FrozenValue = watch.Entry.FrozenValue,
            })
            .ToArray();
        if (frozen.Length == 0)
        {
            return;
        }

        int generation = _sessionGeneration;
        int revision = Volatile.Read(ref _freezeRevision);
        MemoryWatchPollResult result;
        try
        {
            result = await Task.Run(() => MemoryWatchOperations.Poll(
                    memory,
                    frozen,
                    writeFreezes: true,
                    readWatches: false,
                    () => generation == Volatile.Read(ref _sessionGeneration)
                          && !_shutDown
                          && revision == Volatile.Read(ref _freezeRevision)))
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!_shutDown && generation == _sessionGeneration)
            {
                _host.LogWarning("Could not reapply freezes after the save-state load: " + exception.Message);
            }

            return;
        }

        if (_shutDown || generation != _sessionGeneration || !_host.IsRunning)
        {
            return;
        }

        ApplyWatchPoll(result);
        if (result.FreezeFailures.Count == 0)
        {
            _host.LogInfo(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Reapplied {frozen.Length} active freeze(s) after the save-state load."));
            CheatStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Reapplied {frozen.Length} active freeze(s) after loading the save state.");
        }
    }

    private void SyncTitleFromHost()
    {
        if (_shutDown || !_host.IsRunning)
        {
            return;
        }

        uint titleId = _host.CurrentTitleId;
        if (titleId == 0 || titleId == _titleId)
        {
            return;
        }

        if (_titleId == 0 && Watches.Count > 0)
        {
            OnTitleReported(titleId);
            return;
        }

        LoadTitle(titleId, _host.CurrentXbeVersion, _host.CurrentTitleName, log: true);
    }

    private void LoadTitle(uint titleId, uint version, string name, bool log)
    {
        _ = Interlocked.Increment(ref _sessionGeneration);
        Interlocked.Increment(ref _freezeRevision);
        _scanCancellation?.Cancel();
        _scanCancellation = null;
        _scanInFlight = false;
        IsScanning = false;
        _scanState = null;
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        ScanStatus = "Enter a value and run First scan.";
        _nextFreezeAt = 0;
        _nextWatchReadAt = 0;
        _nextHexRefreshAt = 0;
        Warning = string.Empty;
        _titleId = titleId;
        _titleVersion = version;
        _titleName = name.Trim();
        UpdateTitleText();
        LoadTrainers(log);
        Watches.Clear();
        Scripts.Clear();
        _scriptsNeedUpload = false;
        _nextScriptUploadAttempt = 0;
        ClearCoreScripts();
        UpdateScriptSummary();
        if (titleId == 0)
        {
            CheatStatus = "No per-title cheat file loaded.";
            OnPropertyChanged(nameof(HasWatches));
            OnPropertyChanged(nameof(WatchSummary));
            return;
        }

        if (_store.TryLoadTitle(titleId, out MemoryCheatDocument document, out string problem))
        {
            foreach (MemoryCheatEntry entry in document.Entries)
            {
                var runtime = new MemoryWatchEntry
                {
                    Address = entry.Address,
                    Width = entry.Width,
                    Label = entry.Label,
                    Value = entry.Bytes.ToArray(),
                    FrozenValue = entry.Bytes.ToArray(),
                    Frozen = entry.Frozen,
                };
                Watches.Add(new MemoryWatchItem(this, runtime));
            }

            foreach (MemoryCheatScript script in document.Scripts)
            {
                Scripts.Add(new MemoryCheatScriptItem(this, script));
            }

            int frozen = document.Entries.Count(static entry => entry.Frozen);
            if (document.Entries.Count == 0 && document.Scripts.Count == 0)
            {
                CheatStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"No per-title cheats saved for 0x{titleId:X8} yet.");
            }
            else if (document.Entries.Count == 0)
            {
                CheatStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Loaded {document.Scripts.Count} scripted cheat(s) for 0x{titleId:X8}.");
            }
            else if (document.Scripts.Count == 0)
            {
                CheatStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Loaded {document.Entries.Count} watch entr{(document.Entries.Count == 1 ? "y" : "ies")} for 0x{titleId:X8}; {frozen} frozen.");
            }
            else
            {
                CheatStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Loaded {document.Entries.Count} watch entr{(document.Entries.Count == 1 ? "y" : "ies")} and {document.Scripts.Count} script(s) for 0x{titleId:X8}; {frozen} frozen.");
            }

            if (log && (document.Entries.Count > 0 || document.Scripts.Count > 0))
            {
                _host.LogInfo("Cheat file: " + CheatStatus);
            }

            if (Scripts.Count > 0)
            {
                ApplyScriptsToCore(log);
            }
        }
        else
        {
            Warning = problem;
            CheatStatus = "The per-title cheat file could not be read; no watches were loaded.";
            if (log)
            {
                _host.LogWarning("Cheat file: " + problem);
            }
        }

        UpdateScriptSummary();
        OnPropertyChanged(nameof(HasWatches));
        OnPropertyChanged(nameof(WatchSummary));
    }

    private void UpdateTitleText()
    {
        TitleText = _titleId == 0
            ? "No title loaded."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"0x{_titleId:X8} - {(_titleName.Length > 0 ? _titleName : "Unnamed title")}");
    }

    private void LoadTrainers(bool log)
    {
        Trainers.Clear();
        TrainerWarning = string.Empty;
        if (_titleId == 0)
        {
            TrainerStatus = "No trainer files loaded.";
            OnPropertyChanged(nameof(HasTrainers));
            OnPropertyChanged(nameof(HasNoTrainers));
            OnPropertyChanged(nameof(TrainersEmptyText));
            return;
        }

        TrainerScanResult scan = _trainerCatalog.ScanTitle(_titleId);
        foreach (TrainerFileEntry entry in scan.Files)
        {
            string states = scan.States.TryGetValue(entry.FileName, out string? saved)
                ? saved
                : TrainerCatalog.NormalizeStates(null, entry.Trainer.Labels.Count);
            Trainers.Add(new MemoryTrainerFileItem(entry, states, this));
        }

        if (scan.Problems.Count > 0)
        {
            TrainerWarning = string.Join(" ", scan.Problems);
            if (log)
            {
                _host.LogWarning("Trainer files: " + TrainerWarning);
            }
        }

        UpdateTrainerSummary();
        OnPropertyChanged(nameof(HasTrainers));
        OnPropertyChanged(nameof(HasNoTrainers));
        OnPropertyChanged(nameof(TrainersEmptyText));
        if (log && Trainers.Count > 0)
        {
            _host.LogInfo("Trainers: " + TrainerStatus);
        }
    }

    private void UpdateTrainerSummary()
    {
        int options = 0;
        int armedFiles = 0;
        foreach (MemoryTrainerFileItem file in Trainers)
        {
            int fileOptions = 0;
            bool armed = false;
            foreach (MemoryTrainerOptionItem option in file.Options)
            {
                if (option.Enabled)
                {
                    fileOptions++;
                    armed = true;
                }
            }

            options += fileOptions;
            if (armed)
            {
                armedFiles++;
            }
        }

        string prefix = _host.SupportsTrainers
            ? string.Empty
            : "The active core does not list trainer support. ";
        if (Trainers.Count == 0)
        {
            TrainerStatus = _titleId == 0
                ? prefix + "No trainer files loaded."
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{prefix}No trainer files found for 0x{_titleId:X8}.");
        }
        else
        {
            TrainerStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"{prefix}{Trainers.Count} trainer file(s), {options} option(s) enabled in {armedFiles} file(s). Changes apply on the next launch.");
        }
    }

    internal Task SetTrainerOptionAsync(MemoryTrainerOptionItem item, bool enabled)
    {
        if (_shutDown || item.Approving || _titleId == 0 || !Trainers.Contains(item.File))
        {
            return Task.CompletedTask;
        }

        item.Approving = true;
        try
        {
            bool previous = item.Enabled;
            item.SetEnabledState(enabled);
            var statesByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (MemoryTrainerFileItem file in Trainers)
            {
                var states = new char[file.Options.Count];
                for (int index = 0; index < file.Options.Count; index++)
                {
                    states[index] = file.Options[index].Enabled ? '1' : '0';
                }

                statesByFile[file.FileName] = new string(states);
            }

            if (!_trainerCatalog.SaveSelections(_titleId, statesByFile, out string problem))
            {
                item.SetEnabledState(previous);
                _host.LogWarning("Trainer selection: " + problem);
                _host.ShowToast("Could not save the trainer selection.");
                return Task.CompletedTask;
            }

            UpdateTrainerSummary();
            if (enabled)
            {
                _host.LogInfo(
                    $"Trainer '{item.File.Name}' option '{item.Label}' enabled for the next launch.");
            }
            else
            {
                _host.LogInfo(
                    $"Trainer '{item.File.Name}' option '{item.Label}' disabled.");
            }
        }
        finally
        {
            item.Approving = false;
        }

        return Task.CompletedTask;
    }

    /// <summary>Public command: re-scans the title's trainer folder.</summary>
    [RelayCommand]
    private void RefreshTrainers()
    {
        if (_shutDown)
        {
            return;
        }

        LoadTrainers(log: false);
    }

    /// <summary>Public command: opens the title's trainer folder.</summary>
    [RelayCommand]
    private async Task OpenTrainersFolderAsync()
    {
        if (!_shutDown)
        {
            await _host.OpenTrainersFolderAsync().ConfigureAwait(true);
        }
    }

    private bool PersistWatches(out string problem)
    {
        problem = string.Empty;
        if (_titleId == 0)
        {
            CheatStatus = "No title id reported yet; the watch list is not saved.";
            return true;
        }

        var entries = new MemoryCheatEntry[Watches.Count];
        for (int index = 0; index < Watches.Count; index++)
        {
            MemoryWatchEntry entry = Watches[index].Entry;
            byte[] bytes = entry.Frozen && entry.FrozenValue.Length == entry.Width
                ? entry.FrozenValue
                : entry.Value;
            entries[index] = new MemoryCheatEntry
            {
                Address = entry.Address,
                Bytes = bytes.ToArray(),
                Label = entry.Label,
                Frozen = entry.Frozen,
            };
        }

        MemoryCheatScript[] scripts = Scripts
            .Select(static item => item.Snapshot(item.Enabled))
            .ToArray();
        bool saved = _store.SaveTitle(
            _titleId,
            _titleVersion == 0 ? null : _titleVersion,
            _titleName,
            entries,
            scripts,
            out problem);
        if (!saved)
        {
            CheatStatus = "Could not save the per-title cheat file: " + problem;
            return false;
        }

        Warning = string.Empty;
        if (entries.Length == 0 && scripts.Length == 0)
        {
            CheatStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Removed the per-title cheat file for 0x{_titleId:X8}.");
        }
        else if (entries.Length == 0)
        {
            CheatStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Saved {scripts.Length} scripted cheat(s) to cheats/{_titleId:X8}.json.");
        }
        else if (scripts.Length == 0)
        {
            CheatStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Saved {entries.Length} cheat entr{(entries.Length == 1 ? "y" : "ies")} to cheats/{_titleId:X8}.json.");
        }
        else
        {
            CheatStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Saved {entries.Length} cheat entr{(entries.Length == 1 ? "y" : "ies")} and {scripts.Length} script(s) to cheats/{_titleId:X8}.json.");
        }

        return true;
    }

    private void UpdateScriptSummary()
    {
        OnPropertyChanged(nameof(HasScripts));
        OnPropertyChanged(nameof(ScriptSummary));
    }

    private void ClearCoreScripts()
    {
        ICoreCheats? cheats = _host.Cheats;
        if (cheats is not null && _host.IsRunning)
        {
            _ = cheats.TryClear(out _);
        }
    }

    private void ApplyScriptsToCore(bool log)
    {
        _scriptsNeedUpload = false;
        ICoreCheats? cheats = _host.Cheats;
        if (!_host.IsRunning || cheats is null)
        {
            ResetScriptRuntimeState();
            if (log && Scripts.Count > 0)
            {
                _host.LogWarning("Scripted cheats need a core with the scripted cheat service.");
            }

            UpdateScriptSummary();
            return;
        }

        if (!cheats.TryClear(out string clearProblem))
        {
            _scriptsNeedUpload = true;
            _nextScriptUploadAttempt = Environment.TickCount64 + ScriptUploadRetryMs;
            string message = "Scripted cheats: " + clearProblem;
            if (log || !string.Equals(Warning, message, StringComparison.Ordinal))
            {
                Warning = message;
                _host.LogWarning(message);
            }

            UpdateScriptSummary();
            return;
        }

        if (Warning.StartsWith("Scripted cheats:", StringComparison.Ordinal))
        {
            Warning = string.Empty;
        }

        ResetScriptRuntimeState();
        foreach (MemoryCheatScriptItem item in Scripts)
        {
            int index = cheats.Add(item.Name, item.Script.Once, enabled: false, out string problem);
            if (index < 0)
            {
                item.SetCompileProblem(problem);
                _host.LogWarning($"Scripted cheat '{item.Name}': {problem}");
                continue;
            }

            item.CoreIndex = index;
            bool compiled = true;
            int lineNumber = 0;
            foreach (string line in item.Script.Lines)
            {
                lineNumber++;
                if (line.Length == 0)
                {
                    continue;
                }

                if (!cheats.TryAddLine(index, line, out string lineProblem))
                {
                    compiled = false;
                    string message = string.Create(
                        CultureInfo.InvariantCulture,
                        $"line {lineNumber}: {lineProblem}");
                    item.SetCompileProblem(message);
                    _host.LogWarning($"Scripted cheat '{item.Name}' {message}");
                }
            }

            if (!compiled)
            {
                item.CoreIndex = -1;
                continue;
            }

            if (item.Enabled)
            {
                if (cheats.TrySetEnabled(index, true, out problem))
                {
                    item.RuntimeActive = true;
                }
                else
                {
                    item.SetProblem(problem);
                    _host.LogWarning($"Scripted cheat '{item.Name}': {problem}");
                }
            }
        }

        UpdateScriptSummary();
    }

    private void ResetScriptRuntimeState()
    {
        foreach (MemoryCheatScriptItem item in Scripts)
        {
            item.CoreIndex = -1;
            item.RuntimeActive = false;
            item.SetCompileProblem(string.Empty);
        }
    }

    internal async Task SetScriptEnabledAsync(MemoryCheatScriptItem item, bool enabled)
    {
        if (_shutDown || item.Approving || !Scripts.Contains(item))
        {
            return;
        }

        item.Approving = true;
        try
        {
            if (enabled)
            {
                if (item.CompileFailed)
                {
                    item.SetEnabledState(false);
                    _host.LogWarning(
                        $"Scripted cheat '{item.Name}' cannot be enabled until its compile problem is fixed.");
                    _host.ShowToast("Fix the script problem before enabling it.");
                    return;
                }

                if (item.CoreIndex < 0)
                {
                    item.SetEnabledState(false);
                    _host.LogWarning(
                        $"Scripted cheat '{item.Name}' has not been uploaded to the core yet.");
                    _host.ShowToast("The core has not accepted the scripted cheats yet.");
                    return;
                }

                if (!await _host.ConfirmWriteAsync(
                        "Enable scripted cheat?",
                        $"'{item.Name}' will patch guest memory while it runs. A wrong address or value can crash or corrupt the game.",
                        "Enable cheat").ConfigureAwait(true))
                {
                    item.SetEnabledState(false);
                    return;
                }

                if (_shutDown || !Scripts.Contains(item))
                {
                    return;
                }
            }

            ICoreCheats? cheats = _host.Cheats;
            bool coreAvailable = item.CoreIndex >= 0 && cheats is not null && _host.IsRunning;
            if (!enabled && !coreAvailable)
            {
                /*
                 * A persisted script can still be disabled while the core is
                 * unavailable or the upload had to wait for the channel.
                 */
                item.RuntimeActive = false;
                if (!item.CompileFailed)
                {
                    item.SetProblem(string.Empty);
                }

                item.SetEnabledState(false);
                item.SetScript(item.Snapshot(false));
                if (!PersistWatches(out string saveProblem))
                {
                    item.SetEnabledState(true);
                    item.SetScript(item.Snapshot(true));
                    _host.LogWarning("Cheat file: " + saveProblem);
                    _host.ShowToast("Could not save the cheat toggle.");
                }

                UpdateScriptSummary();
                return;
            }

            if (!coreAvailable || cheats is null)
            {
                item.SetEnabledState(!enabled);
                _host.LogWarning("The running core does not accept scripted cheat toggles.");
                _host.ShowToast("The core did not accept the cheat toggle.");
                return;
            }

            if (!cheats.TrySetEnabled(item.CoreIndex, enabled, out string problem))
            {
                item.SetEnabledState(!enabled);
                item.SetProblem(problem);
                _host.LogWarning($"Scripted cheat '{item.Name}': {problem}");
                _host.ShowToast("The core refused the scripted cheat toggle.");
                return;
            }

            item.RuntimeActive = enabled;
            if (!item.CompileFailed)
            {
                item.SetProblem(string.Empty);
            }

            item.SetEnabledState(enabled);
            item.SetScript(item.Snapshot(enabled));

            if (!PersistWatches(out string persistProblem))
            {
                item.SetEnabledState(!enabled);
                item.RuntimeActive = !enabled;
                item.SetScript(item.Snapshot(!enabled));
                _ = cheats.TrySetEnabled(item.CoreIndex, !enabled, out _);
                _host.LogWarning("Cheat file: " + persistProblem);
                _host.ShowToast("Could not save the cheat toggle.");
            }

            UpdateScriptSummary();
        }
        finally
        {
            item.Approving = false;
        }
    }

    private void UpdateWatchSummary()
    {
        OnPropertyChanged(nameof(HasWatches));
        OnPropertyChanged(nameof(WatchSummary));
    }

    // ---------------------------------------------------------------------
    // Hex viewer and direct writes
    // ---------------------------------------------------------------------

    /// <summary>Public command: jumps the hex viewer to the address text.</summary>
    [RelayCommand]
    private async Task JumpAsync()
    {
        if (_shutDown)
        {
            return;
        }

        if (!MemoryValue.TryParseAddress(AddressText, out uint address))
        {
            HexStatus = "Enter a hexadecimal address such as 0x00100000.";
            return;
        }

        if (!_host.IsRunning)
        {
            HexStatus = "Power on the console to read guest memory.";
            return;
        }

        _ = await RefreshHexAsync(address).ConfigureAwait(true);
    }

    /// <summary>Public command: moves the hex viewer back one page.</summary>
    [RelayCommand]
    private async Task PreviousPageAsync()
    {
        if (_shutDown || _viewAddress == 0)
        {
            return;
        }

        uint target = _viewAddress > MemoryAccess.HexViewBytes
            ? _viewAddress - MemoryAccess.HexViewBytes
            : 0;
        if (await RefreshHexAsync(target).ConfigureAwait(true))
        {
            AddressText = FormatAddress(target);
        }
    }

    /// <summary>Public command: moves the hex viewer forward one page.</summary>
    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (_shutDown)
        {
            return;
        }

        ulong next = (ulong)_viewAddress + MemoryAccess.HexViewBytes;
        if (next > uint.MaxValue)
        {
            HexStatus = "End of the 32-bit guest address space.";
            return;
        }

        uint target = (uint)next;
        if (await RefreshHexAsync(target).ConfigureAwait(true))
        {
            AddressText = FormatAddress(target);
        }
    }

    /// <summary>Public command: refreshes the current hex viewer page now.</summary>
    [RelayCommand]
    private async Task RefreshHexAsync()
    {
        _ = await RefreshHexAsync(_viewAddress).ConfigureAwait(true);
    }

    /// <summary>Reads one hex-viewer page from the running core.</summary>
    /// <param name="address">Guest physical address.</param>
    /// <returns>True when the page was read and shown.</returns>
    internal async Task<bool> RefreshHexAsync(uint address)
    {
        if (_shutDown || !_host.IsRunning || _host.Memory is not { } memory)
        {
            HexStatus = "Power on the console to read guest memory.";
            return false;
        }

        if (_hexRefreshInFlight)
        {
            return false;
        }

        int generation = _sessionGeneration;
        _hexRefreshInFlight = true;
        HexReadResult result;
        try
        {
            result = await Task.Run(() => ReadHexWindow(memory, address)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            result = HexReadResult.Failed("The guest-memory read failed: " + exception.Message);
        }
        finally
        {
            _hexRefreshInFlight = false;
        }

        if (_shutDown || generation != _sessionGeneration || !_host.IsRunning)
        {
            return false;
        }

        if (!result.Succeeded)
        {
            HexStatus = result.Problem;
            return false;
        }

        _viewAddress = result.Address;
        AddressText = FormatAddress(result.Address);
        HexRows.Clear();
        for (int offset = 0; offset < result.Bytes.Length; offset += 16)
        {
            int length = Math.Min(16, result.Bytes.Length - offset);
            HexRows.Add(new MemoryHexRow(
                unchecked(result.Address + (uint)offset),
                result.Bytes.AsSpan(offset, length)));
        }

        ulong end = (ulong)result.Address + (uint)result.Bytes.Length - 1;
        HexStatus = string.Create(
            CultureInfo.InvariantCulture,
            $"Showing 0x{result.Address:X8} - 0x{end:X8} ({result.Bytes.Length} byte(s) of {FormatRamSize(result.RamSize)} guest RAM).");
        return true;
    }

    private static HexReadResult ReadHexWindow(ICoreMemory memory, uint address)
    {
        uint ramSize = memory.RamSize;
        if (ramSize == 0)
        {
            return HexReadResult.Failed("The core did not report a guest RAM size.");
        }

        if (address >= ramSize)
        {
            return HexReadResult.Failed(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Address 0x{address:X8} is outside guest RAM (0x{ramSize:X8} bytes); MMIO and device windows are not accessible."));
        }

        int length = (int)Math.Min((ulong)MemoryAccess.HexViewBytes, ramSize - address);
        byte[] buffer = new byte[length];
        if (!MemoryAccess.TryReadRange(memory, ramSize, address, buffer, out string problem))
        {
            return HexReadResult.Failed(problem);
        }

        return new HexReadResult
        {
            Succeeded = true,
            Problem = string.Empty,
            Address = address,
            RamSize = ramSize,
            Bytes = buffer,
        };
    }

    /// <summary>Public command: writes hexadecimal bytes to guest RAM after confirmation.</summary>
    [RelayCommand]
    private async Task WriteBytesAsync()
    {
        _ = await TryWriteDirectAsync().ConfigureAwait(true);
    }

    /// <summary>Validates, confirms and writes one direct byte range.</summary>
    /// <returns>True when the write was accepted by the core.</returns>
    internal async Task<bool> TryWriteDirectAsync()
    {
        if (_shutDown)
        {
            return false;
        }

        if (!MemoryValue.TryParseAddress(WriteAddressText, out uint address))
        {
            WriteStatus = "Enter a hexadecimal address such as 0x00100000.";
            return false;
        }

        if (!MemoryValue.TryParseWriteBytes(WriteBytesText, out byte[] bytes, out string parseError))
        {
            WriteStatus = parseError;
            return false;
        }

        if (!_host.IsRunning || _host.Memory is not { } memory)
        {
            WriteStatus = "Power on the console before writing guest RAM.";
            return false;
        }

        uint ramSize;
        try
        {
            ramSize = await Task.Run(() => memory.RamSize).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            WriteStatus = "The core could not report its RAM size: " + exception.Message;
            return false;
        }

        if (_shutDown || !_host.IsRunning)
        {
            return false;
        }

        if (!MemoryAccess.ValidateRange(ramSize, address, (uint)bytes.Length, out string problem))
        {
            WriteStatus = problem;
            _host.LogWarning("Guest-memory write refused: " + problem);
            _host.ShowToast(problem);
            return false;
        }

        string preview = bytes.Length <= 16
            ? MemoryValue.FormatBytes(bytes)
            : MemoryValue.FormatBytes(bytes.AsSpan(0, 16)) + " ...";
        bool confirmed = await _host.ConfirmWriteAsync(
                "Write guest RAM?",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Write {bytes.Length} byte(s) ({preview}) to guest physical RAM at 0x{address:X8}? A wrong address or byte can crash or corrupt the running title. This never targets MMIO or device registers."),
                "Write bytes")
            .ConfigureAwait(true);
        if (!confirmed)
        {
            WriteStatus = "Write cancelled.";
            return false;
        }

        int generation = _sessionGeneration;
        WriteOutcome outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                bool ok = MemoryAccess.TryWriteRange(memory, ramSize, address, bytes, out string writeProblem);
                return new WriteOutcome(ok, writeProblem);
            }).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            outcome = new WriteOutcome(false, exception.Message);
        }

        if (_shutDown || generation != _sessionGeneration || !_host.IsRunning)
        {
            return false;
        }

        if (!outcome.Succeeded)
        {
            WriteStatus = "The core refused the write: " + outcome.Problem;
            _host.LogWarning("Guest-memory write failed: " + outcome.Problem);
            _host.ShowToast("The core refused the guest-memory write.");
            return false;
        }

        WriteStatus = string.Create(
            CultureInfo.InvariantCulture,
            $"Wrote {bytes.Length} byte(s) to guest RAM at 0x{address:X8}.");
        _host.LogInfo(WriteStatus);
        _host.ShowToast("Guest RAM bytes written.");
        _ = await RefreshHexAsync(_viewAddress).ConfigureAwait(true);
        return true;
    }

    // ---------------------------------------------------------------------
    // Scans and candidates
    // ---------------------------------------------------------------------

    /// <summary>Public command: starts a first exact scan.</summary>
    [RelayCommand]
    private async Task FirstScanAsync()
    {
        _ = await RunFirstScanAsync().ConfigureAwait(true);
    }

    /// <summary>Public command: filters candidates by an exact value.</summary>
    [RelayCommand]
    private async Task NextExactScanAsync()
    {
        _ = await RunNextScanAsync(changed: false).ConfigureAwait(true);
    }

    /// <summary>Public command: filters candidates by changed values.</summary>
    [RelayCommand]
    private async Task NextChangedScanAsync()
    {
        _ = await RunNextScanAsync(changed: true).ConfigureAwait(true);
    }

    /// <summary>Public command: cancels the running scan.</summary>
    [RelayCommand]
    private void CancelScan()
    {
        if (_scanCancellation is { } cancellation)
        {
            cancellation.Cancel();
            if (_scanInFlight)
            {
                ScanStatus = "Cancelling scan...";
            }
        }
    }

    /// <summary>Runs a first exact scan against guest RAM.</summary>
    /// <returns>True when the scan completed and its candidates replaced the list.</returns>
    internal async Task<bool> RunFirstScanAsync()
    {
        if (_shutDown || _scanInFlight)
        {
            return false;
        }

        if (!_host.IsRunning || _host.Memory is not { } memory)
        {
            ScanStatus = "Power on the console before scanning guest RAM.";
            return false;
        }

        MemoryScanKind kind = SelectedScanKind;
        byte[] pattern;
        if (kind == MemoryScanKind.Values)
        {
            if (!MemoryValue.IsSupportedWidth(SelectedWidth))
            {
                SelectedWidth = 4;
            }

            if (!MemoryValue.TryParseValue(ValueText, SelectedWidth, out pattern, out string parseError))
            {
                ScanStatus = parseError;
                return false;
            }
        }
        else
        {
            if (!MemoryValue.TryParseString(
                    ValueText,
                    MemoryValue.EncodingForKind(kind),
                    out pattern,
                    out string parseError))
            {
                ScanStatus = parseError;
                return false;
            }
        }

        var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        _scanInFlight = true;
        IsScanning = true;
        ScanStatus = kind == MemoryScanKind.Values
            ? "Scanning guest RAM..."
            : "Scanning guest RAM for text...";
        int generation = _sessionGeneration;
        Volatile.Write(ref _scanPercent, 0);
        Action<MemoryScanProgress> progress = report => Volatile.Write(ref _scanPercent, report.Percent);
        CancellationToken token = cancellation.Token;

        try
        {
            MemoryScanResult result;
            try
            {
                result = await Task.Run(
                        () =>
                        {
                            uint ramSize = memory.RamSize;
                            return kind == MemoryScanKind.Values
                                ? MemoryScanner.FirstExact(
                                    memory,
                                    ramSize,
                                    pattern,
                                    token,
                                    progress)
                                : MemoryScanner.FirstText(
                                    memory,
                                    ramSize,
                                    kind,
                                    pattern,
                                    token,
                                    progress);
                        },
                        token)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!_shutDown && generation == _sessionGeneration)
                {
                    ScanStatus = "Scan cancelled.";
                }

                return false;
            }

            if (_shutDown || generation != _sessionGeneration)
            {
                return false;
            }

            return ApplyScanResult(result, changed: false, first: true);
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation))
            {
                _scanCancellation = null;
                _scanInFlight = false;
                IsScanning = false;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>Filters the current candidates by an exact or changed value.</summary>
    /// <param name="changed">True to keep values that changed since the previous scan.</param>
    /// <returns>True when the next scan completed.</returns>
    internal async Task<bool> RunNextScanAsync(bool changed)
    {
        if (_shutDown || _scanInFlight)
        {
            return false;
        }

        if (_scanState is not { } previous)
        {
            ScanStatus = "Run First scan before a next scan.";
            return false;
        }

        MemoryScanKind kind = previous.Kind;
        if (kind == MemoryScanKind.Values && SelectedWidth != previous.Width)
        {
            ScanStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Choose the same value width as the first scan ({previous.Width} byte(s)).");
            return false;
        }

        if (kind != MemoryScanKind.Values && SelectedScanKind != kind)
        {
            ScanStatus = "Choose the same scan type as the first scan.";
            return false;
        }

        if (previous.Candidates.Count == 0)
        {
            ScanStatus = "No candidates to filter; run First scan again.";
            return false;
        }

        byte[] pattern = [];
        if (!changed)
        {
            bool parsed = kind == MemoryScanKind.Values
                ? MemoryValue.TryParseValue(ValueText, previous.Width, out pattern, out string parseError)
                : MemoryValue.TryParseString(
                    ValueText,
                    MemoryValue.EncodingForKind(kind),
                    out pattern,
                    out parseError);
            if (!parsed)
            {
                ScanStatus = parseError;
                return false;
            }

            if (kind != MemoryScanKind.Values && pattern.Length != previous.Width)
            {
                ScanStatus = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Choose text with the same encoded length as the first scan ({previous.Width} byte(s)).");
                return false;
            }
        }

        if (!_host.IsRunning || _host.Memory is not { } memory)
        {
            ScanStatus = "Power on the console before scanning guest RAM.";
            return false;
        }

        var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        _scanInFlight = true;
        IsScanning = true;
        ScanStatus = changed ? "Scanning for changed values..." : "Filtering candidates...";
        int generation = _sessionGeneration;
        Volatile.Write(ref _scanPercent, 0);
        Action<MemoryScanProgress> progress = report => Volatile.Write(ref _scanPercent, report.Percent);
        CancellationToken token = cancellation.Token;

        try
        {
            MemoryScanResult result;
            try
            {
                result = await Task.Run(
                        () =>
                        {
                            uint ramSize = memory.RamSize;
                            return changed
                                ? MemoryScanner.NextChanged(
                                    memory,
                                    ramSize,
                                    previous,
                                    token,
                                    progress)
                                : MemoryScanner.NextExact(
                                    memory,
                                    ramSize,
                                    previous,
                                    pattern,
                                    token,
                                    progress);
                        },
                        token)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!_shutDown && generation == _sessionGeneration)
                {
                    ScanStatus = "Scan cancelled.";
                }

                return false;
            }

            if (_shutDown || generation != _sessionGeneration)
            {
                return false;
            }

            return ApplyScanResult(result, changed, first: false);
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation))
            {
                _scanCancellation = null;
                _scanInFlight = false;
                IsScanning = false;
            }

            cancellation.Dispose();
        }
    }

    private bool ApplyScanResult(MemoryScanResult result, bool changed, bool first)
    {
        if (!result.Succeeded || result.State is not { } state)
        {
            ScanStatus = "Scan failed: " + result.Problem;
            _host.LogWarning("Guest-memory scan failed: " + result.Problem);
            return false;
        }

        _scanState = state;
        Candidates.Clear();
        foreach (MemoryScanCandidate candidate in state.Candidates)
        {
            Candidates.Add(new MemoryCandidateItem(this, candidate, state.Kind));
        }

        OnPropertyChanged(nameof(HasCandidates));
        int count = state.Candidates.Count;
        if (first)
        {
            ScanStatus = count == 0
                ? "No candidate addresses found."
                : state.Capped
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Found {count} candidate(s); the list is capped at {MemoryScanner.MaxCandidates}. Refine the value and run First scan again.")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"Found {count} candidate(s).");
            _host.LogInfo("Memory scan: " + ScanStatus);
        }
        else
        {
            string action = changed ? "changed scan" : "exact scan";
            ScanStatus = count == 0
                ? $"No candidates remain after the {action}."
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{count} candidate(s) remain after the {action}.");
            _host.LogInfo("Memory scan: " + ScanStatus);
        }

        return true;
    }

    /// <summary>Adds one scan candidate to the watch list and per-title file.</summary>
    /// <param name="item">Candidate row.</param>
    internal void WatchCandidate(MemoryCandidateItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_shutDown)
        {
            return;
        }

        if (!item.CanWatch)
        {
            _host.ShowToast("Watch values must be 1, 2 or 4 bytes wide.");
            return;
        }

        if (!TryAddWatch(item.Address, item.Value, string.Empty, frozen: false, out string problem))
        {
            _host.ShowToast(problem);
            return;
        }

        _host.LogInfo(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Watched 0x{item.Address:X8} ({item.Width}-byte value)."));
        _host.ShowToast("Added to the watch list.");
    }

    private bool TryAddWatch(
        uint address,
        byte[] value,
        string label,
        bool frozen,
        out string problem)
    {
        problem = string.Empty;
        if (Watches.Count >= MemoryAccess.MaxWatchEntries)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"The watch list is limited to {MemoryAccess.MaxWatchEntries} entries.");
            return false;
        }

        if (!MemoryValue.IsSupportedWidth(value.Length))
        {
            problem = "Watch values must be 1, 2 or 4 bytes wide.";
            return false;
        }

        if (Watches.Any(item => item.Entry.Address == address && item.Entry.Width == value.Length))
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"0x{address:X8} is already watched at this width.");
            return false;
        }

        var entry = new MemoryWatchEntry
        {
            Address = address,
            Width = value.Length,
            Label = label.Trim(),
            Value = value.ToArray(),
            FrozenValue = value.ToArray(),
            Frozen = frozen,
        };
        var watch = new MemoryWatchItem(this, entry);
        Watches.Add(watch);
        if (!PersistWatches(out problem))
        {
            Watches.Remove(watch);
            _host.LogWarning("Cheat file: " + problem);
            return false;
        }

        if (frozen)
        {
            Interlocked.Increment(ref _freezeRevision);
        }

        UpdateWatchSummary();
        return true;
    }

    internal void RemoveWatch(MemoryWatchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_shutDown)
        {
            return;
        }

        int index = Watches.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        Watches.RemoveAt(index);
        Interlocked.Increment(ref _freezeRevision);
        if (!PersistWatches(out string problem))
        {
            Watches.Insert(index, item);
            _host.LogWarning("Cheat file: " + problem);
            _host.ShowToast("Could not save the cheat file.");
            UpdateWatchSummary();
            return;
        }

        UpdateWatchSummary();
        _host.LogInfo(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Removed 0x{item.Entry.Address:X8} from the watch list."));
    }

    /// <summary>
    /// Toggles a watch entry's freeze state. Enabling reads the current value,
    /// asks for write confirmation and starts polling writes; disabling stops
    /// writes and persists the unfrozen state.
    /// </summary>
    /// <param name="item">Watch row.</param>
    /// <param name="frozen">True to freeze, false to unfreeze.</param>
    /// <returns>A task that completes when the change is applied or refused.</returns>
    internal async Task SetWatchFrozenAsync(MemoryWatchItem item, bool frozen)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_shutDown || item.FreezeChanging || !Watches.Contains(item))
        {
            item.NotifyFrozenChanged();
            return;
        }

        if (!frozen)
        {
            await UnfreezeAsync(item).ConfigureAwait(true);
            return;
        }

        await FreezeAsync(item).ConfigureAwait(true);
    }

    private async Task UnfreezeAsync(MemoryWatchItem item)
    {
        item.FreezeChanging = true;
        try
        {
            if (!item.Entry.Frozen)
            {
                item.NotifyFrozenChanged();
                return;
            }

            item.Entry.Frozen = false;
            if (item.Entry.Value.Length != item.Entry.Width)
            {
                item.Entry.Value = item.Entry.FrozenValue.ToArray();
            }

            item.NotifyStateChanged();
            Interlocked.Increment(ref _freezeRevision);
            if (!PersistWatches(out string problem))
            {
                item.Entry.Frozen = true;
                item.NotifyStateChanged();
                _host.LogWarning("Cheat file: " + problem);
                _host.ShowToast("Could not save the cheat file.");
                UpdateWatchSummary();
                return;
            }

            UpdateWatchSummary();
            _host.LogInfo(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Unfroze 0x{item.Entry.Address:X8}; polling writes stopped."));
            _host.ShowToast("Freeze removed.");
        }
        finally
        {
            item.FreezeChanging = false;
        }
    }

    private async Task FreezeAsync(MemoryWatchItem item)
    {
        item.FreezeChanging = true;
        try
        {
            if (item.Entry.Frozen)
            {
                item.NotifyStateChanged();
                return;
            }

            if (!_host.IsRunning || _host.Memory is not { } memory)
            {
                item.NotifyFrozenChanged();
                _host.ShowToast("Power on the console before freezing guest RAM.");
                return;
            }

            int generation = _sessionGeneration;
            byte[]? current = null;
            string readProblem;
            try
            {
                ReadValueResult read = await Task.Run(() =>
                {
                    uint ramSize = memory.RamSize;
                    if (!MemoryAccess.TryReadValue(
                            memory,
                            ramSize,
                            item.Entry.Address,
                            item.Entry.Width,
                            out byte[] value,
                            out string readFailure))
                    {
                        return new ReadValueResult(null, readFailure);
                    }

                    return new ReadValueResult(value, string.Empty);
                }).ConfigureAwait(true);
                current = read.Value;
                readProblem = read.Problem;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                readProblem = exception.Message;
            }

            if (_shutDown
                || generation != _sessionGeneration
                || !_host.IsRunning
                || !Watches.Contains(item))
            {
                item.NotifyFrozenChanged();
                return;
            }

            if (readProblem.Length > 0 || current is null)
            {
                item.SetProblem("Read failed: " + readProblem);
                item.NotifyFrozenChanged();
                _host.LogWarning(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Freeze read at 0x{item.Entry.Address:X8} failed: {readProblem}"));
                _host.ShowToast("Could not read the value to freeze.");
                return;
            }

            string valueText = MemoryValue.FormatValue(current);
            string bytesText = MemoryValue.FormatBytes(current);
            bool confirmed = await _host.ConfirmWriteAsync(
                    "Freeze guest RAM value?",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Freeze the {item.Entry.Width}-byte value at 0x{item.Entry.Address:X8} ({valueText})? XGrid will re-write {bytesText} to guest RAM every {MemoryAccess.FreezePollIntervalMs} ms while the title runs. A wrong address or value can crash or corrupt the running title; MMIO and device registers are never accessible."),
                    "Freeze value")
                .ConfigureAwait(true);
            if (!confirmed)
            {
                item.NotifyFrozenChanged();
                _host.LogInfo("Freeze cancelled.");
                return;
            }

            if (_shutDown
                || generation != _sessionGeneration
                || !_host.IsRunning
                || !Watches.Contains(item))
            {
                item.NotifyFrozenChanged();
                return;
            }

            item.Entry.Value = current;
            item.Entry.FrozenValue = current.ToArray();
            item.Entry.Frozen = true;
            item.SetProblem(string.Empty);
            item.NotifyStateChanged();
            Interlocked.Increment(ref _freezeRevision);
            if (!PersistWatches(out string problem))
            {
                item.Entry.Frozen = false;
                item.NotifyStateChanged();
                _host.LogWarning("Cheat file: " + problem);
                _host.ShowToast("Could not save the cheat file.");
                UpdateWatchSummary();
                return;
            }

            UpdateWatchSummary();
            _host.LogInfo(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Froze 0x{item.Entry.Address:X8} at {valueText}."));
            _host.ShowToast("Value frozen.");
            await RunWatchPollAsync(writeFreezes: true, readWatches: false).ConfigureAwait(true);
        }
        finally
        {
            item.FreezeChanging = false;
        }
    }

    private async Task RunWatchPollAsync(bool writeFreezes, bool readWatches)
    {
        if (_pollInFlight || _shutDown || !_host.IsRunning || _host.Memory is not { } memory)
        {
            return;
        }

        if (!writeFreezes && !readWatches)
        {
            return;
        }

        _pollInFlight = true;
        int generation = _sessionGeneration;
        int revision = Volatile.Read(ref _freezeRevision);
        var snapshots = new MemoryWatchSnapshot[Watches.Count];
        for (int index = 0; index < Watches.Count; index++)
        {
            MemoryWatchEntry entry = Watches[index].Entry;
            snapshots[index] = new MemoryWatchSnapshot
            {
                Address = entry.Address,
                Width = entry.Width,
                Frozen = entry.Frozen,
                FrozenValue = entry.FrozenValue,
            };
        }

        try
        {
            MemoryWatchPollResult result = await Task.Run(() => MemoryWatchOperations.Poll(
                    memory,
                    snapshots,
                    writeFreezes,
                    readWatches,
                    () => generation == Volatile.Read(ref _sessionGeneration)
                          && !_shutDown
                          && (!writeFreezes || revision == Volatile.Read(ref _freezeRevision))))
                .ConfigureAwait(true);
            if (_shutDown || generation != _sessionGeneration || !_host.IsRunning)
            {
                return;
            }

            ApplyWatchPoll(result);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!_shutDown && generation == _sessionGeneration)
            {
                _host.LogWarning("Watch polling failed: " + exception.Message);
            }
        }
        finally
        {
            _pollInFlight = false;
        }
    }

    private void ApplyWatchPoll(MemoryWatchPollResult result)
    {
        if (!_host.IsRunning)
        {
            return;
        }

        if (result.Problem.Length > 0)
        {
            _host.LogWarning("Watch polling: " + result.Problem);
        }

        foreach (MemoryWatchReadResult read in result.Values)
        {
            MemoryWatchItem? item = FindWatch(read.Address, read.Width);
            if (item is null)
            {
                continue;
            }

            if (read.Value.Length == read.Width)
            {
                item.SetValue(read.Value);
                if (!item.Entry.Frozen)
                {
                    item.SetProblem(string.Empty);
                }
            }
            else if (read.Problem.Length > 0)
            {
                string message = "Read failed: " + read.Problem;
                if (!string.Equals(item.ProblemText, message, StringComparison.Ordinal))
                {
                    item.SetProblem(message);
                    _host.LogWarning(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Watch read at 0x{item.Entry.Address:X8} failed: {read.Problem}"));
                }
            }
        }

        bool changed = false;
        foreach (MemoryWatchFreezeFailure failure in result.FreezeFailures)
        {
            MemoryWatchItem? item = FindWatch(failure.Address, failure.Width);
            if (item is null || !item.Entry.Frozen)
            {
                continue;
            }

            item.Entry.Frozen = false;
            item.SetProblem("Freeze refused: " + failure.Problem);
            item.NotifyStateChanged();
            changed = true;
            _host.LogWarning(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Freeze at 0x{item.Entry.Address:X8} was refused by the core: {failure.Problem}"));
            _host.ShowToast(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Freeze stopped at 0x{item.Entry.Address:X8}: {failure.Problem}"));
        }

        if (changed)
        {
            Interlocked.Increment(ref _freezeRevision);
            if (!PersistWatches(out string problem))
            {
                _host.LogWarning("Cheat file: " + problem);
            }

            UpdateWatchSummary();
        }
    }

    private MemoryWatchItem? FindWatch(uint address, int width)
    {
        foreach (MemoryWatchItem item in Watches)
        {
            if (item.Entry.Address == address && item.Entry.Width == width)
            {
                return item;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------------
    // Cheat file import/export and navigation helpers
    // ---------------------------------------------------------------------

    /// <summary>Public command: imports a cheat or patch JSON file into the watch list.</summary>
    [RelayCommand]
    private async Task ImportCheatFileAsync()
    {
        _ = await RunImportAsync().ConfigureAwait(true);
    }

    /// <summary>Imports a cheat or patch file into the current title's watch list.</summary>
    /// <returns>True when entries were imported.</returns>
    internal async Task<bool> RunImportAsync()
    {
        if (_shutDown)
        {
            return false;
        }

        string? path = await _host.PickImportFileAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (!MemoryCheatStore.TryLoadFile(path, out MemoryCheatDocument document, out string problem))
        {
            Warning = "Import: " + problem;
            _host.LogWarning("Cheat import: " + problem);
            _host.ShowToast("Could not import the cheat file.");
            return false;
        }

        if (_titleId != 0 && document.TitleId != _titleId)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"The file targets title 0x{document.TitleId:X8}, but the workbench is showing 0x{_titleId:X8}.");
            Warning = "Import: " + problem;
            _host.ShowToast(problem);
            return false;
        }

        if (_titleId == 0)
        {
            if (Watches.Count > 0 || Scripts.Count > 0)
            {
                Warning = "Import: load the target title before importing another file's cheats.";
                _host.ShowToast("Load the target title before importing.");
                return false;
            }

            _titleId = document.TitleId;
            _titleVersion = document.Version ?? 0;
            _titleName = document.Name;
            UpdateTitleText();
        }

        var additions = new List<MemoryCheatEntry>();
        var keys = new HashSet<(uint Address, int Width)>(
            Watches.Select(static item => (item.Entry.Address, item.Entry.Width)));
        foreach (MemoryCheatEntry entry in document.Entries)
        {
            if (keys.Add((entry.Address, entry.Width)))
            {
                additions.Add(entry);
            }
        }

        if (Watches.Count + additions.Count > MemoryAccess.MaxWatchEntries)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"Importing would exceed the {MemoryAccess.MaxWatchEntries}-entry watch-list limit.");
            Warning = "Import: " + problem;
            _host.ShowToast(problem);
            return false;
        }

        var scriptAdditions = new List<MemoryCheatScript>();
        foreach (MemoryCheatScript script in document.Scripts)
        {
            bool duplicate = Scripts.Any(
                item => string.Equals(item.Name, script.Name, StringComparison.OrdinalIgnoreCase) &&
                        item.Script.Lines.SequenceEqual(script.Lines, StringComparer.Ordinal));
            if (!duplicate)
            {
                scriptAdditions.Add(script);
            }
        }

        int totalScripts = Scripts.Count + scriptAdditions.Count;
        int totalScriptLines = Scripts.Sum(static item => item.Script.Lines.Count) +
                               scriptAdditions.Sum(static script => script.Lines.Count);
        if (totalScripts > MemoryCheatStore.MaxScripts
            || totalScriptLines > MemoryCheatStore.MaxScriptLines)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"Importing would exceed the {MemoryCheatStore.MaxScripts}-script or {MemoryCheatStore.MaxScriptLines}-line limit.");
            Warning = "Import: " + problem;
            _host.ShowToast(problem);
            return false;
        }

        int activeFreezes = additions.Count(static entry => entry.Frozen);
        bool keepFrozen = false;
        if (activeFreezes > 0)
        {
            keepFrozen = await _host.ConfirmWriteAsync(
                    "Import active freezes?",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The file contains {activeFreezes} active freeze(s) that will write guest RAM after import. Choose Freeze value to import them frozen, or Cancel to import them unfrozen."),
                    "Import and freeze")
                .ConfigureAwait(true);
            if (_shutDown)
            {
                return false;
            }
        }

        int activeScripts = scriptAdditions.Count(static script => script.Enabled);
        bool enableScripts = true;
        if (activeScripts > 0)
        {
            enableScripts = await _host.ConfirmWriteAsync(
                    "Import enabled scripted cheats?",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The file contains {activeScripts} enabled scripted cheat(s) that will run in the core and write guest memory. Choose Enable cheats to import them enabled, or Cancel to import them disabled."),
                    "Enable cheats")
                .ConfigureAwait(true);
            if (_shutDown)
            {
                return false;
            }
        }

        foreach (MemoryCheatEntry entry in additions)
        {
            bool frozen = entry.Frozen && keepFrozen;
            var runtime = new MemoryWatchEntry
            {
                Address = entry.Address,
                Width = entry.Width,
                Label = entry.Label,
                Value = entry.Bytes.ToArray(),
                FrozenValue = entry.Bytes.ToArray(),
                Frozen = frozen,
            };
            Watches.Add(new MemoryWatchItem(this, runtime));
        }

        var addedScripts = new List<MemoryCheatScriptItem>(scriptAdditions.Count);
        foreach (MemoryCheatScript script in scriptAdditions)
        {
            var normalized = new MemoryCheatScript
            {
                Name = script.Name,
                Note = script.Note,
                Enabled = script.Enabled && enableScripts,
                Once = script.Once,
                Lines = script.Lines,
            };
            var item = new MemoryCheatScriptItem(this, normalized);
            Scripts.Add(item);
            addedScripts.Add(item);
        }

        if (!PersistWatches(out problem))
        {
            for (int index = 0; index < additions.Count; index++)
            {
                Watches.RemoveAt(Watches.Count - 1);
            }

            for (int index = 0; index < addedScripts.Count; index++)
            {
                Scripts.RemoveAt(Scripts.Count - 1);
            }

            _host.LogWarning("Cheat file: " + problem);
            _host.ShowToast("Could not save the imported cheats.");
            UpdateWatchSummary();
            UpdateScriptSummary();
            return false;
        }

        if (keepFrozen)
        {
            Interlocked.Increment(ref _freezeRevision);
        }

        UpdateWatchSummary();
        UpdateScriptSummary();
        _host.LogInfo(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Imported {additions.Count} watch entr{(additions.Count == 1 ? "y" : "ies")} and {addedScripts.Count} scripted cheat(s) from {Path.GetFileName(path)}."));
        _host.ShowToast(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Imported {additions.Count} cheat entr{(additions.Count == 1 ? "y" : "ies")} and {addedScripts.Count} script(s)."));
        if (addedScripts.Count > 0)
        {
            ApplyScriptsToCore(log: true);
        }

        if (keepFrozen && additions.Any(static entry => entry.Frozen))
        {
            await RunWatchPollAsync(writeFreezes: true, readWatches: false).ConfigureAwait(true);
        }

        return true;
    }

    /// <summary>Public command: exports frozen entries as a per-title patch JSON file.</summary>
    [RelayCommand]
    private async Task ExportPatchAsync()
    {
        _ = await RunExportAsync().ConfigureAwait(true);
    }

    /// <summary>Exports frozen entries in the patch engine's JSON format.</summary>
    /// <returns>True when a patch file was written.</returns>
    internal async Task<bool> RunExportAsync()
    {
        if (_shutDown)
        {
            return false;
        }

        if (_titleId == 0)
        {
            Warning = "Export: load or run a title before exporting a patch.";
            _host.ShowToast("Load a title before exporting.");
            return false;
        }

        MemoryCheatEntry[] entries = Watches
            .Where(static item => item.Entry.Frozen)
            .Select(static item => new MemoryCheatEntry
            {
                Address = item.Entry.Address,
                Bytes = item.Entry.FrozenValue.ToArray(),
                Label = item.Entry.Label,
                Frozen = true,
            })
            .ToArray();
        if (entries.Length == 0)
        {
            Warning = "Export: freeze at least one watched value before exporting a patch.";
            _host.ShowToast("Freeze a value before exporting a patch.");
            return false;
        }

        string suggested = string.Create(
            CultureInfo.InvariantCulture,
            $"{_titleId:X8}-cheats.json");
        string? path = await _host.PickExportFileAsync(suggested).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (Path.GetExtension(path).Length == 0)
        {
            path += ".json";
        }

        if (!MemoryCheatStore.ExportPatch(
                path,
                _titleId,
                _titleVersion == 0 ? null : _titleVersion,
                _titleName,
                entries,
                out string problem))
        {
            Warning = "Export: " + problem;
            _host.LogWarning("Cheat export: " + problem);
            _host.ShowToast("Could not export the patch file.");
            return false;
        }

        Warning = string.Empty;
        CheatStatus = string.Create(
            CultureInfo.InvariantCulture,
            $"Exported {entries.Length} frozen entr{(entries.Length == 1 ? "y" : "ies")} as patch JSON to {path}.");
        _host.LogInfo("Cheat export: " + CheatStatus);
        _host.ShowToast("Patch file exported.");
        return true;
    }

    /// <summary>Public command: opens the per-title cheat folder.</summary>
    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (_shutDown)
        {
            return;
        }

        try
        {
            await _host.OpenCheatsFolderAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException)
        {
            Warning = "Cheat folder: " + exception.Message;
            _host.LogWarning("Could not open the cheat folder: " + exception.Message);
        }
    }

    internal void InspectAddress(uint address)
    {
        if (_shutDown)
        {
            return;
        }

        AddressText = FormatAddress(address);
        _ = RefreshHexAsync(address);
    }

    private static string FormatAddress(uint address)
    {
        return "0x" + address.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string FormatRamSize(uint ramSize)
    {
        const double mib = 1024 * 1024;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{ramSize / mib:0.#} MiB");
    }

    private sealed class HexReadResult
    {
        public required bool Succeeded { get; init; }

        public required string Problem { get; init; }

        public uint Address { get; init; }

        public uint RamSize { get; init; }

        public byte[] Bytes { get; init; } = [];

        public static HexReadResult Failed(string problem)
        {
            return new HexReadResult
            {
                Succeeded = false,
                Problem = problem,
            };
        }
    }

    private sealed class ReadValueResult(byte[]? value, string problem)
    {
        public byte[]? Value { get; } = value;

        public string Problem { get; } = problem;
    }

    private sealed class WriteOutcome(bool succeeded, string problem)
    {
        public bool Succeeded { get; } = succeeded;

        public string Problem { get; } = problem;
    }
}
