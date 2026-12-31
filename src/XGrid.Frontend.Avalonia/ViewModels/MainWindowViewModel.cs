using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Diagnostics.Donations;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.Memory;
using XGrid.Frontend.Avalonia.Services.Netplay;
using XGrid.Frontend.Avalonia.Services.Patches;
using XGrid.Frontend.Avalonia.Services.TexturePacks;
using XGrid.Frontend.Avalonia.Services.Trainers;
using XGrid.Frontend.Avalonia.Views;
using XGrid.Input;
using XGrid.Localization;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Application shell: owns settings, the xemu core session, navigation, and live status.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly LaunchArguments _launchOptions;
    private readonly XemuCoreSession _core;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _appNotificationTimer;

    /// <summary>The first fast-forward step (four times real time).</summary>
    public const int FastForwardMultiplier = 4;

    /// <summary>The highest step in the Space fast-forward cycle (8x).</summary>
    public const int FastForwardMaxMultiplier = 8;

    /// <summary>
    /// Returns the next speed in the Space cycle: normal (1x) -> 4x -> 8x ->
    /// normal (1x). A control-channel multiplier between steps advances to the
    /// next step in the same cycle.
    /// </summary>
    /// <param name="multiplier">The core's current speed multiplier.</param>
    /// <returns>The multiplier to request on the next press.</returns>
    internal static int NextFastForwardMultiplier(int multiplier)
    {
        if (multiplier < FastForwardMultiplier)
        {
            return FastForwardMultiplier;
        }

        return multiplier < FastForwardMaxMultiplier ? FastForwardMaxMultiplier : 1;
    }

    /// <summary>
    /// How many refresh ticks to wait for the core to open its HDD and report
    /// the session snapshot. The core is still initialising when the first
    /// refresh is accepted.
    /// </summary>
    private const int MaxSessionLoadAttempts = 50;

    /// <summary>
    /// How many refresh ticks to wait for the block layer to expose its
    /// snapshot-capable device. The first requests can arrive before the HDD
    /// or snapshot store is open.
    /// </summary>
    private const int MaxSaveStateRefreshAttempts = 50;

    /// <summary>
    /// Wait before restoring a session snapshot. The guest must have initialized
    /// the APU/DSP before the VM state can be loaded; loading during the first
    /// seconds of the retail boot trips a DSP state assertion.
    /// </summary>
    private const int SessionResumeDelayMs = 12_000;

    private GamepadMappingOptions _gamepadOptions;
    private InputSettings _activeInput;
    private string[] _sessionControllerKinds;
    private readonly IHostPadReader?[] _gamepads = new IHostPadReader?[XemuInputSink.PadCount];
    private readonly HostPad[] _gamepadPads = CreateNeutralPads();
    private readonly MouseStickMapper _mouseStick = new();
    private MouseButtonMask _mouseButtons;
    private long _lastMouseTimestamp;
    private readonly SteelBattalionInputState[] _sbcInputs =
    [
        new SteelBattalionInputState(),
        new SteelBattalionInputState(),
        new SteelBattalionInputState(),
        new SteelBattalionInputState(),
    ];
    private readonly bool[] _gamepadLogged = new bool[XemuInputSink.PadCount];
    private readonly bool[] _gamepadConnected = new bool[XemuInputSink.PadCount];
    private long _rumbleTestUntil;
    private int _rumbleTestPort = -1;
    private HashSet<Key> _pressedKeys = [];
    private int _coreDisplayWidth = 640;
    private int _coreDisplayHeight = 480;
    private bool _shuttingDown;
    private bool _closeWhenStopped;
    private bool _stopRequested;
    private bool _stopWhenSaveStateIdle;
    private bool _sessionSavePending;
    private SessionResumeTracker? _sessionResume;
    private SessionAutoSaveSchedule? _sessionAutoSave;
    private bool _sessionAutoSavePending;
    private bool _sessionDeleteAfterResume;
    private readonly Queue<string> _sessionDeleteQueue = new();
    private string? _sessionSnapshotName;
    private readonly SessionStateStore _sessionStateStore = new();
    private readonly SaveStateMetadataStore _slotStateStore = new();
    private readonly SaveStatePreviewStore _slotPreviews = new();
    private readonly CrashGuard _crashGuard = new();
    private CoreDiagnostics? _coreDiagnostics;
    private int _diagnosticsPollTicks;
    private int _diagnosticsPollAttempts;
    private bool _statisticsSubscribed;
    private int _statisticsSubscribeTicks;
    private int _statisticsPollPending;
    private ExtendedCoreStatistics? _lastCoreStats;
    private readonly ShaderCacheMaintenance _shaderCacheMaintenance =
        new(Path.Combine(SettingsStore.ResolveDirectory(), "xemu"));
    private readonly HostLoadSampler _hostLoadSampler = new();
    private readonly AutoPauseController _autoPause = new();
    private readonly DiscordPresence _discord = new();
    private readonly DisplaySleepGuard _displaySleep = new();
    private readonly GameModeGuard _gameMode = new();
    private TrayIconController? _tray;
    private bool _shellFocused = true;
    private bool _shellMinimized;
    private bool _gameFocused;
    private bool _gameMinimized;
    private bool _forceQuit;
    private DateTimeOffset _sessionStartedUtc = DateTimeOffset.UtcNow;
    private int _hostLoadTicks;
    private string _activeCorePath = string.Empty;
    private string _activeCoreVersion = string.Empty;
    private string _activeCoreBuild = string.Empty;
    private string _activeCoreId = CoreCapabilities.CoreXGrid;
    private CoreCapabilities? _activeCoreCapabilities;
    private string _activeHddPath = string.Empty;
    private string _activeSnapshotStorePath = string.Empty;
    private uint _lastTitleId;
    private GameEntry? _runningGame;
    private bool _safeModeActive;
    private bool _windowReady;
    private bool _overlayLiveWarningShown;
    private bool _donationBannerDismissed;
    private string? _lastScreenshotNotificationPath;
    private long _lastScreenshotNotificationTicks;
    private DateTime _previewScreenshotRequestedUtc = DateTime.MinValue;
    private SaveStateRunner? _saveStates;
    private PlaybackController? _playback;
    private DiscChangeRunner? _discs;
    private GameEntry? _playlistEntry;
    private int _playlistDiscIndex;
    private int _playlistPromptedDiscIndex = -1;
    private GameEntry? _pendingRestartGame;
    private string? _pendingRestartDiscPath;
    private int _pendingRestartPlaylistIndex;
    private bool _pendingRestartContinuation;
    private bool _firstRunPending;
    private bool _saveStatesNeedRefresh;
    private int _saveStateRefreshFailures;
    private CoreCapabilities? _coreCapabilities;
    private readonly Lock _mediaServiceGate = new();
    private MediaServiceHost? _mediaService;
    private bool _mediaServiceUnavailable;
    private NetplaySession? _netplay;
    private ChihiroLinkSession? _chihiroLink;
    private string _recordingPath = string.Empty;
    private string _inputRecordingPath = string.Empty;
    private string _inputRecordingSnapshot = string.Empty;
    private bool _inputFinishedReported;
    private string _lastInputError = string.Empty;
    private IReadOnlyList<TitlePatch> _pendingPatches = [];
    private uint _pendingPatchTitleId;
    private uint _pendingPatchVersion;
    private int _patchApplyState;
    private readonly TitlePatchManager _patchManager =
        new(SettingsStore.ResolveDirectory());
    private readonly PatchCatalogManager _patchCatalogManager =
        new(SettingsStore.ResolveDirectory());
    private string _lastPatchApplySummary = string.Empty;
    private bool _memorySaveStateBusy;
    private string? _bootStateName;
    private SaveStateEntry? _bootStateMetadata;
    private long _bootStateNotBefore;
    private int _bootStateAttempts;
    private bool _bootStateFound;
    private bool _bootStateArmed;
    private string _activeNetworkProfile = XemuLaunchSettings.NetworkProfileDefault;

    [ObservableProperty]
    private NavigationItem? _selectedNavigationItem;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _isFastForward;

    private int _fastForwardMultiplier = FastForwardMultiplier;
    private long _fastForwardRequestedAt;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private bool _isInputRecording;

    [ObservableProperty]
    private bool _isInputPlaying;

    [ObservableProperty]
    private string _coreStatsText = string.Empty;

    [ObservableProperty]
    private string _coreCacheText = string.Empty;

    [ObservableProperty]
    private string _coreAudioText = string.Empty;

    [ObservableProperty]
    private string _coreInputText = string.Empty;

    [ObservableProperty]
    private string _hostLoadText = string.Empty;

    [ObservableProperty]
    private int _selectedSaveSlot = 1;

    [ObservableProperty]
    private string _statusText = "Powered off";

    [ObservableProperty]
    private string _statusDetail = "No console powered on";

    /// <summary>The shell window, kept for window screenshots.</summary>
    private Window? _window;

    /// <summary>
    /// Raised when Esc was pressed in the core's own game window. The shell
    /// runs the same pause/stop/close sequence it uses for its own Esc key.
    /// </summary>
    public event EventHandler? EscapeRequested;

    [ObservableProperty]
    private GameEntry? _currentGame;

    /// <summary>The renderer the active launch asked for.</summary>
    private string _activeRenderer = string.Empty;

    /// <summary>The last Vulkan launch result, loaded from disk.</summary>
    private RendererState _rendererState = RendererState.Unknown;

    /// <summary>Set once a Vulkan launch reaches the running statistics path.</summary>
    private bool _vulkanReadyRecorded;

    /// <summary>Set before a restart so the next launch uses OpenGL.</summary>
    private bool _restartWithOpenGl;

    [ObservableProperty]
    private string? _toastMessage;

    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private bool _isAppNotificationVisible;

    [ObservableProperty]
    private string _appNotificationTitle = string.Empty;

    [ObservableProperty]
    private string _appNotificationDetail = string.Empty;

    [ObservableProperty]
    private Geometry? _appNotificationIcon;

    [ObservableProperty]
    private bool _isFullscreen;

    [ObservableProperty]
    private bool _showLogDock;

    [ObservableProperty]
    private bool _isNetplayActive;

    [ObservableProperty]
    private string _netplayStatusText = string.Empty;

    [ObservableProperty]
    private bool _isDonationCheckInProgress;

    [ObservableProperty]
    private string _donationStatus =
        "XGrid is free donationware. If it helps you, please consider supporting development.";

    /// <summary>Initializes the shell with the default per-user settings store.</summary>
    public MainWindowViewModel()
        : this(new SettingsStore())
    {
    }

    /// <summary>Initializes the shell with an explicit settings store (tests and tools).</summary>
    private MainWindowViewModel(SettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        _launchOptions = App.LaunchOptions;
        Config = settingsStore.Load();
        _firstRunPending = !settingsStore.ExistedAtLoad && !App.Autostart;
        _activeInput = Config.Input.Clone();
        _sessionControllerKinds = XemuControllerKinds.NormalizePorts(_activeInput.ControllerKinds);
        _gamepadOptions = InputMapping.Create(_activeInput);
        _core = new XemuCoreSession();
        _core.Log += OnCoreLog;
        _core.CoreEventReceived += OnCoreEvent;
        _core.Stopped += OnCoreStopped;

        Game = new GameViewModel(this);
        Logs = new LogsViewModel(this);
        Updates = new UpdatesViewModel(this);
        Settings = new SettingsViewModel(this);
        MemoryCards = new MemoryCardsViewModel(this);
        Hdd = new HddManagerViewModel(this);
        Library = new LibraryViewModel(this);
        Screenshots = new ScreenshotsViewModel(this);
        SaveStates = new SaveStatesViewModel(this);
        Tas = new TasStudioViewModel(this);
        Patches = new PatchesViewModel(this);
        History = new PlayHistoryViewModel(this);
        About = new AboutViewModel(this);
        Memory = new MemoryWorkbenchViewModel(this);

        // Gamepad probing can log a missing SDL3 backend (macOS bundles do not
        // ship it), so it must run after Logs exists.
        ConfigureGamepads();

        if (!string.IsNullOrWhiteSpace(settingsStore.LastLoadProblem))
        {
            AddLog(LogLevel.Warning, settingsStore.LastLoadProblem, reportBug: false);
        }

        LogEntries.CollectionChanged += (_, _) =>
            LogDockText = LogTextFormatter.Format(LogEntries);

        NavigationItems =
        [
            new NavigationItem(PageKind.Library, "Library", AppIcons.Library, Library),
            new NavigationItem(PageKind.Game, "Game", AppIcons.Home, Game),
            new NavigationItem(PageKind.History, "Play history", AppIcons.History, History),
            new NavigationItem(PageKind.Screenshots, "Screenshots", AppIcons.Gallery, Screenshots),
            new NavigationItem(PageKind.SaveStates, "Save states", AppIcons.Save, SaveStates),
            new NavigationItem(PageKind.TasStudio, "TAS studio", AppIcons.Record, Tas),
            new NavigationItem(PageKind.Patches, "Patches", AppIcons.List, Patches),
            new NavigationItem(PageKind.Memory, "Memory and cheats", AppIcons.Memory, Memory),
            new NavigationItem(PageKind.MemoryCards, "Memory cards", AppIcons.MemoryCard, MemoryCards),
            new NavigationItem(PageKind.Hdd, "Hard drive", AppIcons.HardDrive, Hdd),
            new NavigationItem(PageKind.Settings, "Settings", AppIcons.Settings, Settings),
            new NavigationItem(PageKind.Logs, "Activity", AppIcons.Logs, Logs),
            new NavigationItem(PageKind.About, "About", AppIcons.Info, About),
        ];
        SelectedNavigationItem = NavigationItems[0];

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _uiTimer.Tick += OnUiTick;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.4) };
        _toastTimer.Tick += OnToastTick;
        _appNotificationTimer =
            new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.0) };
        _appNotificationTimer.Tick += OnAppNotificationTick;
    }

    /// <summary>Gets the persisted configuration.</summary>
    public EmulatorSettings Config { get; private set; }

    /// <summary>Gets the game view shown while a session runs.</summary>
    public GameViewModel Game { get; }

    /// <summary>Gets the library page.</summary>
    public LibraryViewModel Library { get; }

    /// <summary>Gets the completed play-session page.</summary>
    public PlayHistoryViewModel History { get; }

    /// <summary>Gets the screenshots page.</summary>
    public ScreenshotsViewModel Screenshots { get; }

    /// <summary>Gets the save-state manager.</summary>
    public SaveStatesViewModel SaveStates { get; }

    /// <summary>Gets the TAS studio page.</summary>
    public TasStudioViewModel Tas { get; }

    /// <summary>Gets the per-title patch manager.</summary>
    public PatchesViewModel Patches { get; }

    /// <summary>Gets the guest-memory and cheat workbench.</summary>
    public MemoryWorkbenchViewModel Memory { get; }

    /// <summary>Gets the settings page.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>Gets the memory-cards and save-data page.</summary>
    public MemoryCardsViewModel MemoryCards { get; }

    /// <summary>Gets the offline hard-disk browser and editor page.</summary>
    public HddManagerViewModel Hdd { get; }

    /// <summary>Gets the activity log page.</summary>
    public LogsViewModel Logs { get; }

    /// <summary>Gets the update service and its settings surface.</summary>
    public UpdatesViewModel Updates { get; }

    /// <summary>Gets the about page.</summary>
    public AboutViewModel About { get; }

    /// <summary>Gets the page navigation items. Only some are exposed as menus.</summary>
    public ObservableCollection<NavigationItem> NavigationItems { get; }

    /// <summary>Gets all activity log entries (newest last).</summary>
    public ObservableCollection<LogEntry> LogEntries { get; } = [];

    /// <summary>Gets the newest core diagnostics snapshot, or null.</summary>
    public CoreDiagnostics? LastCoreDiagnostics => _coreDiagnostics;

    /// <summary>Gets the configured core identity and manifest version/build.</summary>
    public string ConfiguredCoreSummary =>
        "Configured core: " + CoreIdentity.Describe(ConfiguredCoreCapabilities(), ConfiguredCoreId);

    /// <summary>Gets the configured core executable path, or a missing-path notice.</summary>
    public string ConfiguredCorePathText =>
        XemuPaths.ResolveCore(Config.XemuCorePath, Config.CoreSelection) ?? "not found";

    /// <summary>Gets the configured core manifest feature list.</summary>
    public string ConfiguredCoreFeatures =>
        "Features: " + CoreIdentity.Features(ConfiguredCoreCapabilities());

    private CoreCapabilities? ConfiguredCoreCapabilities()
    {
        return _coreCapabilities
               ?? CoreCapabilities.Read(XemuPaths.ResolveCore(Config.XemuCorePath, Config.CoreSelection));
    }

    /// <summary>Gets the active session core identity and manifest version/build.</summary>
    public string ActiveCoreSummary => IsRunning
        ? "Active core: " + CoreIdentity.Describe(_activeCoreCapabilities, _activeCoreId)
        : "No active core session.";

    /// <summary>Gets the active session core executable path.</summary>
    public string ActiveCorePathText => _activeCorePath.Length > 0 ? _activeCorePath : "not resolved";

    private string ConfiguredCoreId
    {
        get
        {
            if (string.Equals(
                    Config.CoreSelection,
                    EmulatorSettings.CoreSelectionSecondary,
                    StringComparison.Ordinal))
            {
                return CoreCapabilities.CoreXBased;
            }

            CoreCapabilities? capabilities = ConfiguredCoreCapabilities();
            if (string.Equals(
                    Config.CoreSelection,
                    EmulatorSettings.CoreSelectionExplicit,
                    StringComparison.Ordinal))
            {
                return capabilities?.Core ?? string.Empty;
            }

            return capabilities?.Core ?? CoreCapabilities.CoreXGrid;
        }
    }

    /// <summary>Gets the dock's selectable plain-text log (newest last).</summary>
    [ObservableProperty]
    private string _logDockText = string.Empty;

    /// <summary>Gets the file dialog service.</summary>
    public FileDialogService Dialogs { get; } = new();

    /// <summary>Gets the settings file path shown in the UI.</summary>
    public string SettingsPath => _settingsStore.FilePath;

    /// <summary>Gets a value indicating whether a BIOS image is available for this session.</summary>
    public bool IsBiosReady => IsBiosReadyForSession;

    /// <summary>
    /// Gets a value indicating whether the game view should explain that the
    /// core window is outside XGrid.
    /// </summary>
    public bool ShowExternalDisplayHint => IsRunning;

    /// <summary>Gets a value indicating whether the game view is selected.</summary>
    public bool IsGamePage => SelectedNavigationItem?.Kind == PageKind.Game;

    /// <summary>Gets a value indicating whether the library page is selected.</summary>
    public bool IsLibraryPage => SelectedNavigationItem?.Kind == PageKind.Library;

    /// <summary>Gets a value indicating whether the play-history page is selected.</summary>
    public bool IsHistoryPage => SelectedNavigationItem?.Kind == PageKind.History;

    /// <summary>Gets a value indicating whether the screenshots page is selected.</summary>
    public bool IsScreenshotsPage => SelectedNavigationItem?.Kind == PageKind.Screenshots;

    /// <summary>Gets a value indicating whether the save-state manager is selected.</summary>
    public bool IsSaveStatesPage => SelectedNavigationItem?.Kind == PageKind.SaveStates;

    /// <summary>Gets a value indicating whether the TAS studio is selected.</summary>
    public bool IsTasStudioPage => SelectedNavigationItem?.Kind == PageKind.TasStudio;

    /// <summary>Gets a value indicating whether the patch manager is selected.</summary>
    public bool IsPatchesPage => SelectedNavigationItem?.Kind == PageKind.Patches;

    /// <summary>Gets a value indicating whether the memory workbench is selected.</summary>
    public bool IsMemoryPage => SelectedNavigationItem?.Kind == PageKind.Memory;

    /// <summary>Gets a value indicating whether the settings page is selected.</summary>
    public bool IsSettingsPage => SelectedNavigationItem?.Kind == PageKind.Settings;

    /// <summary>Gets a value indicating whether the memory-cards page is selected.</summary>
    public bool IsMemoryCardsPage => SelectedNavigationItem?.Kind == PageKind.MemoryCards;

    /// <summary>Gets a value indicating whether the hard-disk manager is selected.</summary>
    public bool IsHddPage => SelectedNavigationItem?.Kind == PageKind.Hdd;

    /// <summary>Gets a value indicating whether the activity page is selected.</summary>
    public bool IsLogsPage => SelectedNavigationItem?.Kind == PageKind.Logs;

    /// <summary>Gets a value indicating whether the about page is selected.</summary>
    public bool IsAboutPage => SelectedNavigationItem?.Kind == PageKind.About;

    /// <summary>Gets a value indicating whether firmware setup is needed.</summary>
    public bool NeedsSetup => !IsBiosReadyForSession;

    /// <summary>
    /// Returns true when the optional donation banner is visible. A confirmed
    /// donation hides it permanently; the close button hides it for this run
    /// only, and fullscreen gameplay hides the shell chrome.
    /// </summary>
    /// <param name="hasDonated">Whether the service confirmed a donation.</param>
    /// <param name="dismissedForSession">Whether the user closed it this run.</param>
    /// <param name="fullscreen">Whether the shell is fullscreen.</param>
    internal static bool ShouldShowDonationBanner(
        bool hasDonated, bool dismissedForSession, bool fullscreen)
    {
        return !hasDonated && !dismissedForSession && !fullscreen;
    }

    /// <summary>Gets a value indicating whether the optional donation banner is shown.</summary>
    public bool ShowDonationBanner =>
        ShouldShowDonationBanner(Config.HasDonated, _donationBannerDismissed, IsFullscreen);

    /// <summary>
    /// Gets the page padding. The library and the game view are edge to edge,
    /// matching the game-list-first layout; the other pages keep a small inset.
    /// Fullscreen removes every shell margin.
    /// </summary>
    public Thickness PageMargin => IsFullscreen || IsGamePage || IsLibraryPage
        ? default
        : new Thickness(16, 14, 16, 14);

    /// <summary>Gets a value indicating whether the log dock is visible (never in fullscreen).</summary>
    public bool IsLogDockVisible => ShowLogDock && !IsFullscreen;

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the frame-rate
    /// overlay. The choice is persisted in <c>settings.json</c> and applied to
    /// a running core; the core owns the overlay and the shell only toggles it.
    /// </summary>
    public bool ShowFpsOverlay
    {
        get => Config.ShowFpsOverlay;
        set
        {
            if (Config.ShowFpsOverlay == value)
            {
                return;
            }

            Config.ShowFpsOverlay = value;
            try
            {
                _settingsStore.Save(Config);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AddLog(LogLevel.Warning, "Could not save the FPS overlay setting: " + exception.Message);
            }

            OnPropertyChanged();
            if (IsRunning && !_core.TrySetFpsOverlay(value))
            {
                ShowToast("The FPS overlay takes effect on the next launch for this core.");
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the diagnostics
    /// overlay. The choice is persisted in <c>settings.json</c>; the core owns
    /// the overlay and the shell only toggles it.
    /// </summary>
    public bool ShowDiagnosticOverlay
    {
        get => Config.ShowDiagnosticOverlay;
        set
        {
            if (Config.ShowDiagnosticOverlay == value)
            {
                return;
            }

            Config.ShowDiagnosticOverlay = value;
            try
            {
                _settingsStore.Save(Config);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AddLog(LogLevel.Warning, "Could not save the diagnostics overlay setting: " + exception.Message);
            }

            OnPropertyChanged();
            if (IsRunning && !_core.TrySetDiagnosticOverlay(value))
            {
                ShowToast("The diagnostics overlay takes effect on the next launch for this core.");
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the 5DO-style
    /// statistics overlay. The choice is persisted in <c>settings.json</c>;
    /// the core owns the overlay and the shell only toggles it.
    /// </summary>
    public bool ShowStatsOverlay
    {
        get => Config.ShowStatsOverlay;
        set
        {
            if (Config.ShowStatsOverlay == value)
            {
                return;
            }

            Config.ShowStatsOverlay = value;
            try
            {
                _settingsStore.Save(Config);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AddLog(LogLevel.Warning, "Could not save the stats overlay setting: " + exception.Message);
            }

            OnPropertyChanged();
            if (IsRunning && !_core.TrySetStatsOverlay(value))
            {
                ShowToast("The stats overlay takes effect on the next launch for this core.");
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the input
    /// display overlay. The choice is persisted in <c>settings.json</c> and the
    /// core renders the pad display into its own picture.
    /// </summary>
    public bool ShowInputOverlay
    {
        get => Config.ShowInputOverlay;
        set
        {
            if (Config.ShowInputOverlay == value)
            {
                return;
            }

            Config.ShowInputOverlay = value;
            try
            {
                _settingsStore.Save(Config);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AddLog(LogLevel.Warning, "Could not save the input overlay setting: " + exception.Message);
            }

            OnPropertyChanged();
            if (IsRunning && !_core.TrySetInputOverlay(value))
            {
                ShowToast("The input display takes effect on the next launch for this core.");
            }
        }
    }

    /// <summary>Gets or sets the core-drawn overlay corner.</summary>
    /// <remarks>0 is top-left, 1 top-right, 2 bottom-left and 3 bottom-right.</remarks>
    public int OverlayPosition
    {
        get => Config.OverlayPosition;
        set
        {
            int clamped = Math.Clamp(value, 0, 3);
            if (Config.OverlayPosition == clamped)
            {
                return;
            }

            Config.OverlayPosition = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    /// <summary>Gets or sets the core-drawn overlay glyph scale; 0 is automatic.</summary>
    public int OverlayScale
    {
        get => Config.OverlayScale;
        set
        {
            int clamped = Math.Clamp(value, 0, 4);
            if (Config.OverlayScale == clamped)
            {
                return;
            }

            Config.OverlayScale = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    /// <summary>Gets or sets the core-drawn overlay background opacity percentage.</summary>
    public int OverlayOpacity
    {
        get => Config.OverlayOpacity;
        set
        {
            int clamped = Math.Clamp(value, 20, 100);
            if (Config.OverlayOpacity == clamped)
            {
                return;
            }

            Config.OverlayOpacity = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    /// <summary>Gets or sets the core-drawn overlay detail level.</summary>
    /// <remarks>0 is compact, 1 adds the frame-time graph and 2 adds the frame-rate graph.</remarks>
    public int OverlayDetail
    {
        get => Config.OverlayDetail;
        set
        {
            int clamped = Math.Clamp(value, 0, 2);
            if (Config.OverlayDetail == clamped)
            {
                return;
            }

            Config.OverlayDetail = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    /// <summary>Gets or sets the minimum core-drawn overlay update interval in milliseconds.</summary>
    public int OverlayUpdateMilliseconds
    {
        get => Config.OverlayUpdateMilliseconds;
        set
        {
            int clamped = Math.Clamp(value, 100, 2000);
            if (Config.OverlayUpdateMilliseconds == clamped)
            {
                return;
            }

            Config.OverlayUpdateMilliseconds = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    /// <summary>Gets or sets the core-drawn overlay distance from the picture edge in pixels.</summary>
    public int OverlayMargin
    {
        get => Config.OverlayMargin;
        set
        {
            int clamped = Math.Clamp(value, 0, 96);
            if (Config.OverlayMargin == clamped)
            {
                return;
            }

            Config.OverlayMargin = clamped;
            SaveOverlayOptions();
            OnPropertyChanged();
            ApplyOverlayOptions();
        }
    }

    private void SaveOverlayOptions()
    {
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the overlay settings: " + exception.Message);
        }
    }

    private void ApplyOverlayOptions()
    {
        if (!IsRunning)
        {
            return;
        }

        if (_core.TrySetOverlayOptions(
                Config.OverlayPosition,
                Config.OverlayScale,
                Config.OverlayOpacity,
                Config.OverlayDetail,
                Config.OverlayUpdateMilliseconds,
                Config.OverlayMargin))
        {
            _overlayLiveWarningShown = false;
            return;
        }

        if (!_overlayLiveWarningShown)
        {
            _overlayLiveWarningShown = true;
            ShowToast("The overlay style takes effect on the next launch for this core.");
        }
    }

    /// <summary>Gets the supporting copy shown in the game view header.</summary>
    public string GameDetail
    {
        get
        {
            if (!IsBiosReadyForSession)
            {
                return "Add your Xbox BIOS image to bring the emulated console to life.";
            }

            if (!IsRunning)
            {
                return "Choose a game from the library to start it.";
            }

            return CurrentGame is null
                ? "Xbox dashboard - " + RendererLabel
                : CurrentGameFormat + " - " + RendererLabel;
        }
    }

    /// <summary>Gets the current game title (or a console default).</summary>
    public string CurrentGameTitle => CurrentGame?.Title ?? Localizer.Translate("ui.xbox_dashboard");

    /// <summary>Gets a value indicating whether a disc is selected.</summary>
    public bool HasCurrentGame => CurrentGame is not null;

    /// <summary>Gets a value indicating whether the running title is a multi-disc playlist.</summary>
    public bool IsPlaylistRunning => _playlistEntry is { DiscCount: > 0 };

    /// <summary>Gets the current playlist position, or an empty string.</summary>
    public string PlaylistDiscText => _playlistEntry is { DiscCount: > 0 } playlist
        ? "Disc " + (_playlistDiscIndex + 1).ToString(CultureInfo.InvariantCulture)
          + " of " + playlist.DiscCount.ToString(CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>Gets a value indicating whether another disc can be inserted.</summary>
    public bool CanAdvanceDisc => IsRunning
        && !_stopRequested
        && _playlistEntry is { } playlist
        && _playlistDiscIndex + 1 < playlist.DiscCount;

    /// <summary>Gets the Next disc button hint for the running core.</summary>
    public string NextDiscHint => HasDiscChange
        ? "Insert the next disc from the running playlist"
        : "Restart the core with the next disc from the running playlist";

    /// <summary>Gets the current game format label.</summary>
    public string CurrentGameFormat => CurrentGame?.FormatText ?? Localizer.Translate("ui.no_disc");

    /// <summary>Gets the product label for the title bar badge and the status bar.</summary>
    public string AppLabel { get; } =
        "XGrid v" + (typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    /// <summary>Gets the renderer label for the status bar.</summary>
    public string RendererLabel => RendererName;

    /// <summary>Gets a value indicating whether the running core can save states.</summary>
    public bool HasSaveStates =>
        IsRunning && ActiveCoreFeatures.SupportsSaveStates && _saveStates?.IsSupported == true;

    /// <summary>Gets a value indicating whether the running core can pause and step.</summary>
    public bool HasPlayback =>
        IsRunning && ActiveCoreFeatures.SupportsPlayback && _playback?.IsSupported == true;

    /// <summary>Gets a value indicating whether the running core can change discs.</summary>
    public bool HasDiscChange => _discs?.IsSupported == true;

    /// <summary>Gets the running core's memory-unit controls, or null when unsupported.</summary>
    public ICoreMemoryCards? CoreMemoryCards => IsRunning && ActiveCoreFeatures.SupportsMemoryUnits
        ? _core.MemoryCards
        : null;

    /// <summary>Gets the feature view of the selected or running core.</summary>
    private CoreFeatureSet EffectiveCoreFeatures => IsRunning
        ? ActiveCoreFeatures
        : CoreFeatureSet.Resolve(Config);

    /// <summary>Gets a value indicating whether the selected or running core supports memory units.</summary>
    public bool SupportsMemoryUnits => EffectiveCoreFeatures.SupportsMemoryUnits;

    /// <summary>Gets a value indicating whether the selected or running core supports trainer files.</summary>
    public bool SupportsTrainers => EffectiveCoreFeatures.SupportsTrainers;

    /// <summary>Gets a value indicating whether the selected or running core supports texture packs.</summary>
    public bool SupportsTexturePacks => EffectiveCoreFeatures.SupportsTexturePacks;

    /// <summary>Gets a value indicating whether the selected or running core edits a xemu hard-disk image.</summary>
    public bool SupportsXemuHdd => EffectiveCoreFeatures.SupportsXemuHdd;

    /// <summary>Gets a value indicating whether the selected or running core is the secondary xbased core.</summary>
    public bool IsSecondaryCore => EffectiveCoreFeatures.IsSecondaryCore;

    /// <summary>Gets the folder-backed Core2 hard-disk directory under the shell data folder.</summary>
    internal string SecondaryHddDirectory =>
        Path.Combine(
            Path.GetDirectoryName(_settingsStore.FilePath) ?? SettingsStore.ResolveDirectory(),
            "xemu",
            "hdd");

    /// <summary>
    /// Returns true when the image at the given path is the hard disk the
    /// running core has open, so the offline editor must refuse to change it.
    /// </summary>
    /// <param name="path">Hard-disk image path.</param>
    public bool IsHddInUse(string path)
    {
        if (!IsRunning
            || string.IsNullOrWhiteSpace(path)
            || string.IsNullOrWhiteSpace(_activeHddPath))
        {
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        try
        {
            return string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(_activeHddPath),
                comparison);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(path, _activeHddPath, comparison);
        }
    }

    /// <summary>Gets the disc button hint for the current state.</summary>
    public string OpenDiscHint => IsRunning
        ? HasDiscChange
            ? "Change the inserted disc (Ctrl+O)"
            : "Choose a disc image; the core restarts with it (Ctrl+O)"
        : "Choose the disc image to boot";

    /// <summary>Gets the eject hint for the current state.</summary>
    public string EjectDiscHint => HasDiscChange
        ? "Eject the inserted disc (Ctrl+E)"
        : "This core does not expose disc control";

    /// <summary>Gets the pause button label for the current state.</summary>
    public string PauseButtonText => Localizer.Translate(IsPaused ? "ui.resume" : "ui.pause");

    /// <summary>Gets the pause toolbar hint for the current state.</summary>
    public string PauseHint => Localizer.Translate(IsPaused ? "ui.resume_console" : "ui.pause_console");

    /// <summary>Gets the translated bottom status detail.</summary>
    public string StatusDetailLocalized => Localizer.TranslateText(StatusDetail);

    [ObservableProperty]
    private string _saveStatePendingText = string.Empty;

    /// <summary>Gets a value indicating whether a save-state operation is pending.</summary>
    public bool HasSaveStatePending => SaveStatePendingText.Length != 0;

    /// <summary>Gets the translated donation banner text.</summary>
    public string DonationStatusLocalized => Localizer.TranslateText(DonationStatus);

    /// <summary>Gets the frame-step toolbar hint.</summary>
    public string StepFrameHint => IsPaused
        ? "Advance one frame (F10)"
        : "Pause the console to step one frame at a time (F10)";

    /// <summary>Gets the quick-save menu label for the selected slot.</summary>
    public string QuickSaveHeader => "Quick Save (Slot " + SelectedSaveSlot.ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>Gets the quick-load menu label for the selected slot.</summary>
    public string QuickLoadHeader => "Quick Load (Slot " + SelectedSaveSlot.ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>Gets a hint for the console page's save button.</summary>
    public string SaveStateHint =>
        "Save the machine to slot " + SelectedSaveSlot.ToString(CultureInfo.InvariantCulture) + " (F6)";

    /// <summary>Gets a hint for the console page's load button.</summary>
    public string LoadStateHint =>
        "Restore slot " + SelectedSaveSlot.ToString(CultureInfo.InvariantCulture) + " (F7)";

    private string RendererName => XemuLaunchPlan.ResolveRenderer(
        _launchOptions.Renderer ?? Config.Graphics.Renderer, _coreCapabilities,
        _rendererState) switch
    {
        GraphicsSettings.RendererVulkan => "Vulkan",
        GraphicsSettings.RendererNull => "Null",
        _ => "OpenGL",
    };

    /// <summary>Gets the active launch's network profile label, or an empty string.</summary>
    public string NetworkProfileText => _activeNetworkProfile switch
    {
        XemuLaunchSettings.NetworkProfileInsignia => "Network: Xbox Live (Insignia)",
        XemuLaunchSettings.NetworkProfileSystemLink => "Network: System Link",
        XemuLaunchSettings.NetworkProfileLan => "Network: LAN adapter",
        _ => string.Empty,
    };

    /// <summary>
    /// Gets a value indicating whether a Live-enabled title is running under
    /// the System Link profile, where the Insignia DNS override is not applied.
    /// </summary>
    public bool ShowInsigniaSystemLinkWarning => IsRunning
        && string.Equals(
            _activeNetworkProfile,
            XemuLaunchSettings.NetworkProfileSystemLink,
            StringComparison.Ordinal)
        && CurrentGame is { } game
        && InsigniaCatalog.IsSupported(game.TitleId, game.Title);

    /// <summary>Gets the warning shown for a Live-enabled title under System Link.</summary>
    public string InsigniaSystemLinkWarning { get; } =
        "This title supports Xbox Live (Insignia), but this launch uses the System Link LAN bridge. "
        + "The Insignia DNS profile is not applied; stop the game and launch it normally to use Insignia.";

    /// <summary>Gets the short run state shown in the status bar.</summary>
    public string RunStateLabel => _sessionSavePending
        ? Localizer.Translate("ui.saving_state")
        : _stopRequested
            ? Localizer.Translate("ui.stopping")
            : IsRunning
                ? IsPaused
                    ? Localizer.Translate("ui.paused")
                    : IsFastForward
                        ? Localizer.Format("ui.running_multiplier", _fastForwardMultiplier)
                        : Localizer.Translate("ui.running")
                : Localizer.Translate("ui.ready");

    /// <summary>Maps a keyboard key to the configured player-1 action.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="action">Mapped action.</param>
    public bool TryMapKey(Key key, out PadAction action)
    {
        return InputMapping.TryMapKey(_activeInput, key, out action);
    }

    /// <summary>Attaches the shell to the main window and performs first-run initialization.</summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        SyncFrontendWindow();
        Dialogs.Window = window;
        window.Closing += OnWindowClosing;
        _tray = new TrayIconController(
            ShowFromTray,
            () => TogglePauseCommand.Execute(null),
            () => StopSessionCommand.Execute(null),
            QuitFromTray);
        ApplyTrayIcon();

        ThemeService.Apply(Config.Theme, Config.Accent);
        Settings.LoadFrom(Config);
        RefreshCoreCapabilities();
        AddLog(LogLevel.Info, "XGrid frontend ready - " + RuntimeInformation.FrameworkDescription);
        AddLog(
            IsBiosReadyForSession ? LogLevel.Info : LogLevel.Warning,
            IsBiosReadyForSession
                ? "Firmware configured: " + (_launchOptions.BiosPath ?? Config.BiosPath)
                : "Firmware is not configured yet. Open Settings and choose a BIOS image.",
            reportBug: IsBiosReadyForSession);

        _uiTimer.Start();
        // Let the first frame render before the cache and folder scan work
        // starts, so the window opens promptly even on a large library.
        Dispatcher.UIThread.Post(
            () => _ = Library.RefreshAsync(useCache: true),
            DispatcherPriority.Background);

        if (window.IsVisible)
        {
            _ = OnWindowReadyAsync(window);
        }
        else
        {
            window.Opened += OnMainWindowOpenedAsync;
        }

        // A saved donation email is refreshed silently so a donation completed
        // after the last launch hides the banner without user action.
        if (!Config.HasDonated && !string.IsNullOrWhiteSpace(Config.DonationEmail))
        {
            if (window.IsVisible)
            {
                _ = RefreshDonationStatusAsync(showMessages: false);
            }
            else
            {
                window.Opened += OnDonationWindowOpened;
            }
        }
    }

    /// <summary>
    /// Gives the core session the shell window handle so the console window
    /// stays above the shell while a game runs.
    /// </summary>
    internal void SyncFrontendWindow()
    {
        if (_window is null)
        {
            return;
        }

        IntPtr handle = XemuHostWindow.IsSupported
            ? _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero
            : IntPtr.Zero;
        _core.SetFrontendWindow(handle);
    }

    private void OnDonationWindowOpened(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Opened -= OnDonationWindowOpened;
        }

        _ = RefreshDonationStatusAsync(showMessages: false);
    }

    private async void OnMainWindowOpenedAsync(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Opened -= OnMainWindowOpenedAsync;
            await OnWindowReadyAsync(window);
        }
    }

    /// <summary>
    /// Runs the once-per-window startup work: the first-run wizard, then the
    /// saved power-on choice. A command-line autostart is posted by the app and
    /// wins over <see cref="EmulatorSettings.PowerOnAtStartup"/>.
    /// </summary>
    private async Task OnWindowReadyAsync(Window window)
    {
        if (_windowReady)
        {
            return;
        }

        _windowReady = true;
        SyncFrontendWindow();
        try
        {
            try
            {
                UpdateStartupHandshakeResult handshake = new UpdateApplyService(AppDiagnostics.Options).ConfirmStartup();
                if (handshake.Status == UpdateStartupHandshakeStatus.Confirmed)
                {
                    AddLog(LogLevel.Info, handshake.Message, reportBug: false);
                }
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or InvalidDataException)
            {
                Log.Debug(exception, "The update startup handshake could not be recorded");
            }

            int crashes = _crashGuard.LoadStartupState();
            string? lastReport = CrashReports.Newest(
                SettingsStore.ResolveDirectory(),
                _crashGuard.LastFailureAtUtc);
            if (SafeModePolicy.ShouldOffer(crashes))
            {
                await ShowSafeModePromptAsync(window);
            }
            else if (crashes == 1)
            {
                AddLog(
                    LogLevel.Warning,
                    "The previous session ended unexpectedly: " + _crashGuard.LastLaunchSummary,
                    reportBug: false);
            }

            if (crashes >= 1 && lastReport is not null)
            {
                AddLog(LogLevel.Info, "Core crash report: " + lastReport, reportBug: false);
            }

            TrimShaderCacheInBackground();

            if (_firstRunPending)
            {
                await ShowFirstRunAsync(window);
            }

            if (SessionPolicy.ShouldPowerOnAtStartup(
                    Config,
                    commandLineAutostart: App.Autostart,
                    firstRunPending: _firstRunPending,
                    isRunning: IsRunning))
            {
                Dispatcher.UIThread.Post(StartFromCommandLine, DispatcherPriority.Background);
            }
        }
        catch (Exception exception)
        {
            Log.Error(exception, "The startup session work failed");
            AddLog(LogLevel.Error, "The startup session work failed: " + exception.Message);
        }
    }

    private void TrimShaderCacheInBackground()
    {
        _ = Task.Run(() =>
        {
            long freed = _shaderCacheMaintenance.Trim();
            if (freed <= 0)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
                AddLog(
                    LogLevel.Info,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Trimmed {freed / 1048576.0:0.0} MB of old shader cache."),
                    category: LogCategory.Display));
        });
    }

    /// <summary>Offers safe mode after two consecutive unexpected core exits.</summary>
    /// <param name="owner">The main window.</param>
    private async Task ShowSafeModePromptAsync(Window owner)
    {
        try
        {
            var prompt = new SafeModeWindow();
            var model = new SafeModeViewModel(_crashGuard.LastLaunchSummary);
            prompt.DataContext = model;
            bool? useSafeMode = await prompt.ShowDialog<bool?>(owner);
            if (useSafeMode == false)
            {
                _crashGuard.Reset();
                AddLog(LogLevel.Info, "Starting normally after repeated core exits.");
                return;
            }

            _safeModeActive = true;
            AddLog(
                LogLevel.Warning,
                "Safe mode enabled: OpenGL renderer and null audio.",
                reportBug: false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A prompt failure must not leave the next launch in the same
            // renderer/audio configuration that just crashed twice.
            _safeModeActive = true;
            AddLog(
                LogLevel.Warning,
                "Could not show the safe-mode prompt; safe mode is enabled: " + exception.Message,
                reportBug: false);
        }
    }

    /// <summary>Shows the first-run wizard once, on a fresh settings folder.</summary>
    /// <param name="owner">The main window.</param>
    private async Task ShowFirstRunAsync(Window owner)
    {
        try
        {
            var wizard = new FirstRunWindow();
            var model = new FirstRunViewModel(this, wizard);
            model.Completed += (_, _) => wizard.Close();
            wizard.DataContext = model;
            await wizard.ShowDialog(owner);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            AddLog(LogLevel.Warning, "Could not show the first-run setup: " + exception.Message);
        }
        finally
        {
            // Closing the window with the title-bar button is "set up later";
            // saving now keeps the wizard from returning on every launch.
            if (_firstRunPending)
            {
                CompleteFirstRun(null, null, null, null, null);
            }
        }
    }

    /// <summary>
    /// Applies the first-run choices, saves the settings and refreshes the
    /// pages that read firmware and library state.
    /// </summary>
    /// <param name="biosPath">Chosen BIOS image, or null to keep the current one.</param>
    /// <param name="mcpxRomPath">Chosen MCPX boot ROM, or null to keep the current one.</param>
    /// <param name="eepromPath">Chosen EEPROM image, or null to keep the current one.</param>
    /// <param name="hddPath">Chosen hard-disk image, or null to keep the current one.</param>
    /// <param name="libraryFolder">Game folder to add, or null.</param>
    public void CompleteFirstRun(
        string? biosPath,
        string? mcpxRomPath,
        string? eepromPath,
        string? hddPath,
        string? libraryFolder)
    {
        _firstRunPending = false;
        FirstRunSetup.Apply(Config, biosPath, mcpxRomPath, eepromPath, hddPath, libraryFolder);
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the first-run settings: " + exception.Message);
        }

        RefreshCoreCapabilities();
        Settings.LoadFrom(Config);
        NotifyConfigChanged();
        AddLog(LogLevel.Info, IsBiosReadyForSession
            ? "First-run setup finished; firmware configured: " + (_launchOptions.BiosPath ?? Config.BiosPath)
            : "First-run setup finished; add a BIOS image in Settings to power on.");
        if (Config.LibraryFolders.Count > 0)
        {
            _ = Library.RefreshAsync();
        }

        ShowToast("Welcome to XGrid");
    }

    /// <summary>
    /// Applies the earlier four-field first-run choices, keeping the current
    /// MCPX boot ROM.
    /// </summary>
    /// <param name="biosPath">Chosen BIOS image, or null to keep the current one.</param>
    /// <param name="eepromPath">Chosen EEPROM image, or null to keep the current one.</param>
    /// <param name="hddPath">Chosen hard-disk image, or null to keep the current one.</param>
    /// <param name="libraryFolder">Game folder to add, or null.</param>
    public void CompleteFirstRun(
        string? biosPath, string? eepromPath, string? hddPath, string? libraryFolder)
    {
        CompleteFirstRun(biosPath, null, eepromPath, hddPath, libraryFolder);
    }

    /// <summary>Stops the emulator and releases resources.</summary>
    private void Shutdown()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        _closeWhenStopped = false;
        _stopRequested = false;
        _sessionSavePending = false;
        _sessionAutoSave?.Stop();
        _sessionAutoSave = null;
        _sessionAutoSavePending = false;
        _sessionResume?.Cancel();
        _sessionResume = null;
        _sessionDeleteAfterResume = false;
        _sessionDeleteQueue.Clear();
        _uiTimer.Stop();
        _toastTimer.Stop();
        _appNotificationTimer.Stop();
        Memory.Shutdown();
        EndNetplay();
        StopGamepadVibration();
        History.CompleteSession(faulted: false);
        Library.CompletePlaySession();
        _core.Dispose();
        RefreshMediaService();
        Library.Dispose();
        Screenshots.Dispose();
        _hostLoadSampler.Dispose();
        _discord.Dispose();
        _displaySleep.Dispose();
        _gameMode.Dispose();
        _tray?.Dispose();
        _tray = null;
        foreach (IHostPadReader? reader in _gamepads)
        {
            reader?.Dispose();
        }

        try
        {
            Updates.LaunchQueuedInstallOnExit();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException)
        {
            Log.Warning(exception, "The queued update helper could not be started");
        }
    }

    /// <summary>Returns the shell work that must be idle before an update is applied.</summary>
    /// <returns>The current update activity.</returns>
    public UpdateActivity GetUpdateActivity()
    {
        bool saveStateBusy = _saveStates?.IsBusy == true
                             || _sessionSavePending
                             || _sessionAutoSavePending;
        return new UpdateActivity
        {
            GameRunning = IsRunning || _core.IsRunning,
            Recording = IsRecording,
            InputRecording = IsInputRecording,
            SaveStateWrite = saveStateBusy,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Shutdown();
    }

    /// <summary>Navigates to a destination.</summary>
    public void NavigateTo(PageKind kind)
    {
        foreach (NavigationItem item in NavigationItems)
        {
            if (item.Kind == kind)
            {
                SelectedNavigationItem = item;
                return;
            }
        }
    }

    /// <summary>
    /// Appends a line to the activity page and routes it through Serilog so the
    /// rolling file, the debugger and warnings or errors in the bug-report
    /// pipeline all see the same event.
    /// </summary>
    /// <param name="level">The severity shown in the activity page.</param>
    /// <param name="message">The message text.</param>
    /// <param name="reportBug">Whether a warning or error may become a bug report.</param>
    /// <param name="nativeSummary">Optional native core summary attached to the log event.</param>
    /// <param name="nativeStackTrace">Optional native backtrace attached to the log event.</param>
    /// <param name="category">The source category used by the Activity filter.</param>
    public void AddLog(LogLevel level, string message, bool reportBug = true,
                       string? nativeSummary = null, string? nativeStackTrace = null,
                       LogCategory category = LogCategory.General)
    {
        // The activity page keeps the original text, but the log sinks must
        // not receive line breaks that could forge extra entries (CWE-117).
        string logMessage = message.ReplaceLineEndings(" ");
        ILogger logger = reportBug
            ? Log.Logger
            : Log.ForContext(DiagnosticsOptions.SuppressBugReportProperty, true);
        if (!string.IsNullOrWhiteSpace(nativeSummary))
        {
            logger = logger.ForContext(DiagnosticsOptions.NativeSummaryProperty, nativeSummary);
        }

        if (!string.IsNullOrWhiteSpace(nativeStackTrace))
        {
            logger = logger.ForContext(DiagnosticsOptions.NativeStackTraceProperty, nativeStackTrace);
        }

        switch (level)
        {
            case LogLevel.Warning:
                logger.Warning("{Message}", logMessage);
                break;
            case LogLevel.Error:
                logger.Error("{Message}", logMessage);
                break;
            case LogLevel.Debug:
                logger.Debug("{Message}", logMessage);
                break;
            default:
                logger.Information("{Message}", logMessage);
                break;
        }

        var entry = new LogEntry(DateTimeOffset.Now, level, message, category);
        LogEntries.Add(entry);
        while (LogEntries.Count > 2000)
        {
            LogEntries.RemoveAt(0);
        }

        Logs.NotifyEntryAdded(entry);
    }

    /// <summary>Shows a transient toast message.</summary>
    public void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>
    /// Shows the screenshot overlay and plays the shutter sound. A capture
    /// requested by the shell is also reported by the core, so the same file
    /// can arrive from the event ring and from the folder poll; announce it
    /// only once.
    /// </summary>
    /// <param name="path">The saved PNG.</param>
    private void ShowScreenshotNotification(string path)
    {
        long now = Environment.TickCount64;
        if (string.Equals(_lastScreenshotNotificationPath, path, StringComparison.OrdinalIgnoreCase)
            && now - _lastScreenshotNotificationTicks < 5000)
        {
            return;
        }

        _lastScreenshotNotificationPath = path;
        _lastScreenshotNotificationTicks = now;
        ShowAppNotification(
            Localizer.Translate("ui.screenshot_saved"),
            Path.GetFileName(path),
            AppIcons.Camera,
            playScreenshotSound: true);
    }

    /// <summary>Shows a short notification in the bottom-right of the main window.</summary>
    /// <param name="title">Notification title.</param>
    /// <param name="detail">Secondary line, such as a file or device name.</param>
    /// <param name="icon">Icon geometry.</param>
    /// <param name="playScreenshotSound">Whether to play the screenshot shutter.</param>
    private void ShowAppNotification(
        string title,
        string detail,
        Geometry icon,
        bool playScreenshotSound = false)
    {
        IsToastVisible = false;
        _toastTimer.Stop();
        AppNotificationTitle = title;
        AppNotificationDetail = detail;
        AppNotificationIcon = icon;
        IsAppNotificationVisible = true;
        _appNotificationTimer.Stop();
        _appNotificationTimer.Start();
        if (playScreenshotSound)
        {
            ScreenshotSound.Play();
        }
    }

    /// <summary>
    /// Reads what the emulator build reports about itself. The renderer options
    /// and the labels follow this, so the shell never offers Vulkan for a core
    /// that was built without it.
    /// </summary>
    private void RefreshCoreCapabilities()
    {
        _coreCapabilities = CoreCapabilities.Read(
            XemuPaths.ResolveCore(Config.XemuCorePath, Config.CoreSelection));
        OnPropertyChanged(nameof(ConfiguredCoreSummary));
        OnPropertyChanged(nameof(ConfiguredCorePathText));
        OnPropertyChanged(nameof(ConfiguredCoreFeatures));
        RefreshMediaService();
        _rendererState = RendererStateStore.Load();
        string requested = _launchOptions.Renderer ?? Config.Graphics.Renderer;
        string effective = XemuLaunchPlan.ResolveRenderer(
            requested, _coreCapabilities, _rendererState);
        string? notice = RendererChoices.ResolutionNotice(
            requested, effective, _coreCapabilities, _rendererState);
        if (notice is not null)
        {
            AddLog(
                RendererChoices.IsResolutionWarning(requested, _coreCapabilities, _rendererState)
                    ? LogLevel.Warning
                    : LogLevel.Info,
                notice,
                reportBug: false);
        }

        OnPropertyChanged(nameof(RendererLabel));
        OnPropertyChanged(nameof(GameDetail));
    }

    /// <summary>
    /// Drops the machine-less media service so the next probe resolves the
    /// current core path and starts a fresh process.
    /// </summary>
    private void RefreshMediaService()
    {
        lock (_mediaServiceGate)
        {
            _mediaService?.Dispose();
            _mediaService = null;
            _mediaServiceUnavailable = false;
        }
    }

    /// <summary>
    /// Starts the media service on demand. A missing core, a failed start or a
    /// core without the machine-less mode leaves the managed reader as the
    /// fallback.
    /// </summary>
    private MediaServiceHost? EnsureMediaService()
    {
        lock (_mediaServiceGate)
        {
            if (_mediaService is not null)
            {
                return _mediaService;
            }

            if (_mediaServiceUnavailable)
            {
                return null;
            }

            string? corePath = XemuPaths.ResolveCore(Config.XemuCorePath, Config.CoreSelection);
            CoreCapabilities? capabilities = CoreCapabilities.Read(corePath);
            bool xbasedWithoutMedia = capabilities is { IsXBased: true }
                                      && !CoreFeatureSet.For(capabilities).Has(CoreFeature.Media);
            bool secondarySelected = string.Equals(
                Config.CoreSelection,
                EmulatorSettings.CoreSelectionSecondary,
                StringComparison.Ordinal);
            if (xbasedWithoutMedia || (secondarySelected && string.IsNullOrWhiteSpace(corePath)))
            {
                // Older Core2 builds and a missing secondary fall back to the
                // primary build for library scans; a Core2 manifest that lists
                // `media` serves probes and browses itself.
                corePath = XemuPaths.FindCore();
            }
            if (string.IsNullOrWhiteSpace(corePath))
            {
                _mediaServiceUnavailable = true;
                return null;
            }

            string workingDirectory = Path.Combine(
                SettingsStore.ResolveDirectory(),
                "xemu",
                "media-service",
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            var host = new MediaServiceHost(corePath, workingDirectory);
            if (!host.TryStart(out string problem))
            {
                _mediaServiceUnavailable = true;
                host.Dispose();
                Log.Debug("Media service unavailable: {Problem}", problem);
                return null;
            }

            _mediaService = host;
            return host;
        }
    }

    /// <summary>
    /// Probes one image through the machine-less media service. Returns null
    /// when the service is unavailable or the probe fails, so the caller can
    /// fall back to the managed reader.
    /// </summary>
    /// <param name="path">Disc image or loose executable.</param>
    /// <returns>The core's probe, or null.</returns>
    internal CoreMediaInfo? TryProbeMedia(string path)
    {
        MediaServiceHost? host = EnsureMediaService();
        return host is not null
               && host.TryProbe(path, out CoreMediaInfo? probe, out _)
            ? probe
            : null;
    }

    /// <summary>
    /// Probes one image through the machine-less media service and maps it to
    /// the shell's identity model.
    /// </summary>
    /// <param name="path">Disc image or loose executable.</param>
    /// <returns>The core's identity, or null.</returns>
    internal GameIdentity? TryProbeGameIdentity(string path)
    {
        return TryProbeMedia(path) is { } probe ? ToIdentity(probe) : null;
    }

    /// <summary>
    /// Builds a game entry for a launch, using the media service for the
    /// certificate identity and title and falling back to the managed reader.
    /// </summary>
    private GameEntry? CreateGameEntry(string path)
    {
        CoreMediaInfo? probe = TryProbeMedia(path);
        return GameEntry.FromFile(
            path,
            titleOverride: probe?.TitleName,
            identity: probe is null ? null : ToIdentity(probe));
    }

    private static GameIdentity ToIdentity(CoreMediaInfo probe)
    {
        return new GameIdentity(
            probe.TitleId,
            probe.GameRegion,
            probe.CertificateVersion,
            probe.ImageTimestamp,
            probe.ImageSize);
    }

    /// <summary>
    /// Lists one directory through the machine-less media service. Returns
    /// null when the service is unavailable or the browse fails.
    /// </summary>
    /// <param name="path">Disc or FATX memory-unit image.</param>
    /// <param name="indices">Directory indices from the previous listing.</param>
    /// <returns>The core's listing, or null.</returns>
    internal CoreMediaListing? TryBrowseMedia(string path, IReadOnlyList<int> indices)
    {
        MediaServiceHost? host = EnsureMediaService();
        return host is not null
               && host.TryBrowse(path, indices, out CoreMediaListing? listing, out _)
            ? listing
            : null;
    }

    /// <summary>Returns the per-title core override for a game, or null when it inherits.</summary>
    /// <param name="game">Library entry.</param>
    /// <returns><c>xgrid</c>, <c>xbased</c>, or null.</returns>
    public string? GetPerGameCoreOverride(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        Library.ResolveLibraryIdentity(game);
        TitleOverride? stored = Config.FindTitleOverride(
            game.Path,
            game.TitleId == 0 ? null : game.TitleId);
        return stored?.Core;
    }

    /// <summary>
    /// Sets or clears the per-title core override for a game and saves settings
    /// immediately. Used by the library context menu's Core submenu.
    /// </summary>
    /// <param name="game">Library entry.</param>
    /// <param name="core"><c>xgrid</c>, <c>xbased</c>, or null/empty to inherit.</param>
    /// <returns>True when settings were saved.</returns>
    public bool SetPerGameCoreOverride(GameEntry game, string? core)
    {
        ArgumentNullException.ThrowIfNull(game);
        Library.ResolveLibraryIdentity(game);
        string? normalized = NullSafe.Text(core).Trim().ToLowerInvariant() switch
        {
            CoreCapabilities.CoreXGrid => CoreCapabilities.CoreXGrid,
            CoreCapabilities.CoreXBased => CoreCapabilities.CoreXBased,
            _ => null,
        };
        string key = TitleOverrideKey(game);
        EmulatorSettings next = Config.Clone();
        if (!next.TitleOverrides.TryGetValue(key, out TitleOverride? existing))
        {
            existing = new TitleOverride();
        }
        else
        {
            existing = existing.Clone();
        }

        existing.Core = normalized;
        existing.Normalize();
        if (existing.IsEmpty)
        {
            next.TitleOverrides.Remove(key);
        }
        else
        {
            next.TitleOverrides[key] = existing;
        }

        if (!SaveSettings(next))
        {
            ShowToast("Could not save the per-game core selection.");
            return false;
        }

        ShowToast(normalized switch
        {
            CoreCapabilities.CoreXBased => "This game now uses the secondary core (xbased).",
            CoreCapabilities.CoreXGrid => "This game now uses the primary core (xgrid).",
            _ => "This game now inherits the global core selection.",
        });
        return true;
    }

    /// <summary>
    /// Opens the per-title settings dialog directly for a library game and
    /// saves the edited override when the user applies it.
    /// </summary>
    /// <param name="game">Library entry.</param>
    public async Task OpenPerGameSettingsAsync(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        Library.ResolveLibraryIdentity(game);
        Window? owner = Dialogs.Window;
        if (owner is null)
        {
            return;
        }

        string key = TitleOverrideKey(game);
        TitleOverride working = Config.FindTitleOverride(
                game.Path,
                game.TitleId == 0 ? null : game.TitleId)?.Clone()
            ?? new TitleOverride();
        working.Normalize();

        IReadOnlyList<string> rendererKeys = RendererChoices.KeysForSelection(Config, working.Core);
        var tuning = new TitleTuningViewModel(
            game.Title,
            key,
            working,
            Config,
            rendererKeys,
            ReadInputPreview,
            TryPulseRumble,
            CoreRecommendationCatalog.Find(game.TitleId),
            core => RendererChoices.KeysForSelection(Config, core),
            core => CoreFeatureSet.Resolve(Config, core));
        bool saved = await TitleTuningWindow.ShowAsync(owner, tuning).ConfigureAwait(true);
        if (!saved)
        {
            return;
        }

        TitleOverride updated = tuning.Build();
        EmulatorSettings next = Config.Clone();
        if (updated.IsEmpty)
        {
            next.TitleOverrides.Remove(key);
        }
        else
        {
            next.TitleOverrides[key] = updated;
        }

        if (SaveSettings(next))
        {
            ShowToast("Game settings saved.");
        }
        else
        {
            ShowToast("Could not save game settings.");
        }
    }

    private static string TitleOverrideKey(GameEntry game)
    {
        string key = game.HasDistinctTitleId
            ? EmulatorSettings.TitleIdKey(game.TitleId)
            : EmulatorSettings.NormalizeTitleKey(game.Path);
        return EmulatorSettings.CanonicalTitleKey(key);
    }

    /// <summary>Saves the supplied settings, applying them immediately.</summary>
    /// <returns>True when the settings were written; false when the save failed.</returns>
    public bool SaveSettings(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        EmulatorSettings previousEffective = IsRunning
            ? ResolveEffectiveSettings(CurrentGame, consumeRestartRenderer: false)
            : Config;
        string previousFilter = previousEffective.Filter;
        bool previousOverlay = Config.ShowFpsOverlay;
        bool previousDiagnosticOverlay = Config.ShowDiagnosticOverlay;
        bool previousStatsOverlay = Config.ShowStatsOverlay;
        bool previousInputOverlay = Config.ShowInputOverlay;
        string previousAudioBackend = Config.Audio.Backend;
        string previousAudioDevice = Config.Audio.Device;
        double previousAudioVolume = Config.Audio.VolumeLimit;
        int previousFrameRateLimit = previousEffective.Graphics.FrameRateLimit;
        bool previousFrameSkip = previousEffective.Graphics.FrameSkip;
        int previousBrightness = previousEffective.Graphics.Brightness;
        int previousContrast = previousEffective.Graphics.Contrast;
        int previousSaturation = previousEffective.Graphics.Saturation;
        int previousGamma = previousEffective.Graphics.Gamma;
        bool previousIntegerScale = previousEffective.Graphics.IntegerScale;
        int previousOverscan = previousEffective.Graphics.Overscan;
        int previousCropLeft = previousEffective.Graphics.CropLeft;
        int previousCropRight = previousEffective.Graphics.CropRight;
        int previousCropTop = previousEffective.Graphics.CropTop;
        int previousCropBottom = previousEffective.Graphics.CropBottom;
        string previousAspectRatio = previousEffective.Graphics.AspectRatio;
        string previousFit = previousEffective.Graphics.Fit;
        bool previousFullscreenExclusive = previousEffective.Graphics.FullscreenExclusive;
        int previousAnisotropy = previousEffective.Graphics.Anisotropy;
        bool previousFxaa = previousEffective.Graphics.Fxaa;
        int previousDownsample = previousEffective.Graphics.Downsample;
        string previousShaderPreset = previousEffective.Graphics.ShaderPreset;
        string previousShaderPresetParams = previousEffective.Graphics.ShaderPresetParams;
        string previousPresentMode = previousEffective.Graphics.PresentMode;
        bool previousVsync = previousEffective.Graphics.VSync;
        bool previousHdr = previousEffective.Graphics.Hdr;
        string previousHdrFormat = previousEffective.Graphics.HdrFormat;
        int previousHdrPaperWhite = previousEffective.Graphics.HdrPaperWhiteNits;
        int previousHdrPeak = previousEffective.Graphics.HdrPeakNits;
        string previousHdrToneMap = previousEffective.Graphics.HdrToneMap;
        string[] previousLibraryFolders = [.. Config.LibraryFolders];
        CoverSettings previousCovers = Config.Covers.Clone();
        string previousLanguage = Config.Language;
        settings.Normalize();
        Config = settings;
        Library.ApplyCouchLayout(Config.CouchLayout);
        if (IsRunning)
        {
            if (_sessionAutoSave is null)
            {
                StartSessionAutoSave();
            }
            else
            {
                _sessionAutoSave.Update(Config, Environment.TickCount64);
            }
        }

        bool libraryChanged = !previousLibraryFolders.SequenceEqual(
                                  Config.LibraryFolders,
                                  StringComparer.OrdinalIgnoreCase)
                              || CoverSettingsChanged(previousCovers, Config.Covers);
        RefreshCoreCapabilities();
        EmulatorSettings liveSettings = IsRunning
            ? ResolveEffectiveSettings(CurrentGame, consumeRestartRenderer: false)
            : Config;
        ApplySessionInput(IsRunning ? SessionInputFor(CurrentGame) : Config.Input);
        if (IsRunning && !string.Equals(previousFilter, liveSettings.Filter, StringComparison.Ordinal)
            && !_core.TrySetPresentationFilter(liveSettings.Filter))
        {
            AddLog(LogLevel.Info, "The presentation filter applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousOverlay != Config.ShowFpsOverlay
            && !_core.TrySetFpsOverlay(Config.ShowFpsOverlay))
        {
            AddLog(LogLevel.Info, "The FPS overlay applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousDiagnosticOverlay != Config.ShowDiagnosticOverlay
            && !_core.TrySetDiagnosticOverlay(Config.ShowDiagnosticOverlay))
        {
            AddLog(LogLevel.Info, "The diagnostics overlay applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousStatsOverlay != Config.ShowStatsOverlay
            && !_core.TrySetStatsOverlay(Config.ShowStatsOverlay))
        {
            AddLog(LogLevel.Info, "The stats overlay applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousInputOverlay != Config.ShowInputOverlay
            && !_core.TrySetInputOverlay(Config.ShowInputOverlay))
        {
            AddLog(LogLevel.Info, "The input display overlay applies on the next launch for a separate core process.");
        }

        if (IsRunning)
        {
            _ = _core.TrySetOverlayOptions(
                Config.OverlayPosition,
                Config.OverlayScale,
                Config.OverlayOpacity,
                Config.OverlayDetail,
                Config.OverlayUpdateMilliseconds,
                Config.OverlayMargin);
        }

        bool audioBackendChanged = !string.Equals(
            previousAudioBackend, Config.Audio.Backend, StringComparison.OrdinalIgnoreCase);
        bool audioDeviceChanged = !string.Equals(
            previousAudioDevice, Config.Audio.Device, StringComparison.Ordinal);
        if (IsRunning && (audioBackendChanged || audioDeviceChanged))
        {
            bool stored = _core.TrySetAudioBackend(Config.Audio.Backend);
            bool core2Device = ActiveCoreFeatures.IsSecondaryCore
                               && ActiveCoreFeatures.SupportsAudioDevice;
            if (Config.Audio.Device.Length > 0 || core2Device)
            {
                stored &= _core.TrySetAudioDevice(Config.Audio.Device);
            }

            bool wasapi = string.Equals(
                Config.Audio.Backend,
                AudioBackends.Wasapi,
                StringComparison.OrdinalIgnoreCase);
            bool sdlBackend = string.Equals(Config.Audio.Backend, AudioBackends.Auto, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(Config.Audio.Backend, AudioBackends.Sdl, StringComparison.OrdinalIgnoreCase);
            bool liveCore2Device = stored
                                   && core2Device
                                   && !audioBackendChanged
                                   && audioDeviceChanged
                                   && sdlBackend
                                   && ActiveCoreFeatures.SupportsAudioReopen;
            bool reopened = false;
            if (wasapi || liveCore2Device)
            {
                // WASAPI can re-resolve its endpoint without a restart; a
                // backend change still needs the next launch. Core2 can rebuild
                // its SDL stream on the newly selected device while it runs.
                reopened = _core.TryReopenAudio();
            }

            if (liveCore2Device && reopened)
            {
                AddLog(
                    stored ? LogLevel.Info : LogLevel.Warning,
                    "The audio device was switched live.",
                    reportBug: false);
            }
            else
            {
                AddLog(
                    stored ? LogLevel.Info : LogLevel.Warning,
                    "The audio backend and device are stored and apply on the next launch for a running core.",
                    reportBug: false);
            }
        }

        if (IsRunning && previousAudioVolume != Config.Audio.VolumeLimit)
        {
            if (ActiveCoreFeatures.IsSecondaryCore && ActiveCoreFeatures.SupportsAudioVolume)
            {
                if (!_core.TrySetAudioVolume(Config.Audio.VolumeLimit))
                {
                    AddLog(LogLevel.Info, "The audio volume applies on the next launch for a running core.");
                }
            }
            else if (!ActiveCoreFeatures.IsSecondaryCore)
            {
                AddLog(LogLevel.Info, "The audio volume applies on the next launch for a separate core process.");
            }
            else
            {
                AddLog(LogLevel.Info, "The audio volume applies on the next launch for a running core.");
            }
        }

        if (IsRunning && previousFrameRateLimit != liveSettings.Graphics.FrameRateLimit
            && !_core.TrySetFrameRateLimit(liveSettings.Graphics.FrameRateLimit))
        {
            AddLog(LogLevel.Info, "The frame-rate limit applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousFrameSkip != liveSettings.Graphics.FrameSkip
            && !_core.TrySetFrameSkip(liveSettings.Graphics.FrameSkip))
        {
            AddLog(LogLevel.Info, "Frame skipping applies on the next launch for a separate core process.");
        }

        if (IsRunning
            && (previousBrightness != liveSettings.Graphics.Brightness
                || previousContrast != liveSettings.Graphics.Contrast
                || previousSaturation != liveSettings.Graphics.Saturation
                || previousGamma != liveSettings.Graphics.Gamma)
            && !_core.TrySetColorAdjust(
                liveSettings.Graphics.Brightness,
                liveSettings.Graphics.Contrast,
                liveSettings.Graphics.Saturation,
                liveSettings.Graphics.Gamma))
        {
            AddLog(LogLevel.Info, "Colour adjustments apply on the next launch for a separate core process.");
        }

        if (IsRunning
            && (previousIntegerScale != liveSettings.Graphics.IntegerScale
                || previousOverscan != liveSettings.Graphics.Overscan)
            && !_core.TrySetGeometry(
                liveSettings.Graphics.IntegerScale,
                liveSettings.Graphics.Overscan))
        {
            AddLog(LogLevel.Info, "Picture geometry applies on the next launch for a separate core process.");
        }

        if (IsRunning
            && (previousCropLeft != liveSettings.Graphics.CropLeft
                || previousCropRight != liveSettings.Graphics.CropRight
                || previousCropTop != liveSettings.Graphics.CropTop
                || previousCropBottom != liveSettings.Graphics.CropBottom)
            && !_core.TrySetCrop(
                liveSettings.Graphics.CropLeft,
                liveSettings.Graphics.CropRight,
                liveSettings.Graphics.CropTop,
                liveSettings.Graphics.CropBottom))
        {
            AddLog(LogLevel.Info, "Picture cropping applies on the next launch for a separate core process.");
        }

        if (IsRunning
            && (!string.Equals(previousAspectRatio, liveSettings.Graphics.AspectRatio, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(previousFit, liveSettings.Graphics.Fit, StringComparison.OrdinalIgnoreCase)))
        {
            if (ActiveCoreFeatures.IsSecondaryCore && ActiveCoreFeatures.SupportsPresentAspectFit)
            {
                if (!_core.TrySetAspectFit(liveSettings.Graphics.AspectRatio, liveSettings.Graphics.Fit))
                {
                    AddLog(LogLevel.Info, "The aspect ratio and fit mode apply on the next launch for a running core.");
                }
            }
            else if (!ActiveCoreFeatures.IsSecondaryCore)
            {
                AddLog(LogLevel.Info, "The aspect ratio and fit mode apply on the next launch for a separate core process.");
            }
            else
            {
                AddLog(LogLevel.Info, "The aspect ratio and fit mode apply on the next launch for a running core.");
            }
        }

        if (IsRunning && previousFullscreenExclusive != liveSettings.Graphics.FullscreenExclusive)
        {
            if (ActiveCoreFeatures.IsSecondaryCore && ActiveCoreFeatures.SupportsExclusiveFullscreenLive)
            {
                if (!_core.TrySetFullscreenExclusive(liveSettings.Graphics.FullscreenExclusive))
                {
                    AddLog(LogLevel.Info, "Exclusive fullscreen applies on the next launch for a running core.");
                }
            }
            else if (!ActiveCoreFeatures.IsSecondaryCore)
            {
                AddLog(LogLevel.Info, "Exclusive fullscreen applies on the next launch for a separate core process.");
            }
            else
            {
                AddLog(LogLevel.Info, "Exclusive fullscreen applies on the next launch for a running core.");
            }
        }

        if (IsRunning && previousAnisotropy != liveSettings.Graphics.Anisotropy
            && !_core.TrySetAnisotropy(liveSettings.Graphics.Anisotropy))
        {
            AddLog(LogLevel.Info, "Anisotropic filtering applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousFxaa != liveSettings.Graphics.Fxaa
            && !_core.TrySetFxaa(liveSettings.Graphics.Fxaa))
        {
            AddLog(LogLevel.Info, "FXAA applies on the next launch for a separate core process.");
        }

        if (IsRunning && previousDownsample != liveSettings.Graphics.Downsample
            && !_core.TrySetDownsample(liveSettings.Graphics.Downsample))
        {
            AddLog(LogLevel.Info, "Downsampling applies on the next launch for a separate core process.");
        }

        if (IsRunning && !string.Equals(previousShaderPreset, liveSettings.Graphics.ShaderPreset, StringComparison.Ordinal)
            && !_core.TrySetShaderPreset(liveSettings.Graphics.ShaderPreset))
        {
            AddLog(LogLevel.Info, "The shader preset applies on the next launch for a separate core process.");
        }

        if (IsRunning
            && !string.Equals(previousShaderPresetParams, liveSettings.Graphics.ShaderPresetParams, StringComparison.Ordinal)
            && !_core.TrySetShaderPresetParams(liveSettings.Graphics.ShaderPresetParams))
        {
            AddLog(LogLevel.Info, "Shader preset parameters apply on the next launch for a separate core process.");
        }

        if (IsRunning
            && (!string.Equals(previousPresentMode, liveSettings.Graphics.PresentMode, StringComparison.OrdinalIgnoreCase)
                || previousVsync != liveSettings.Graphics.VSync))
        {
            if (ActiveCoreFeatures.IsSecondaryCore)
            {
                string mode = Core2LivePresentMode(
                    liveSettings.Graphics,
                    ActiveCoreFeatures.SupportsAdvancedPresentModes);
                if (!_core.TrySetPresentMode(mode))
                {
                    AddLog(LogLevel.Info, "The presentation mode applies on the next launch for a running core.");
                }
            }
            else
            {
                AddLog(LogLevel.Info, "The presentation mode applies on the next launch for a separate core process.");
            }
        }

        bool hdrChanged = previousHdr != liveSettings.Graphics.Hdr
                          || !string.Equals(previousHdrFormat, liveSettings.Graphics.HdrFormat, StringComparison.OrdinalIgnoreCase)
                          || previousHdrPaperWhite != liveSettings.Graphics.HdrPaperWhiteNits
                          || previousHdrPeak != liveSettings.Graphics.HdrPeakNits
                          || !string.Equals(previousHdrToneMap, liveSettings.Graphics.HdrToneMap, StringComparison.OrdinalIgnoreCase);
        if (IsRunning && hdrChanged)
        {
            if (ActiveCoreFeatures.IsSecondaryCore && ActiveCoreFeatures.SupportsHdr)
            {
                bool hdr = liveSettings.Graphics.Hdr;
                (int paperWhite, int peakWhite) = ResolveHdrWhitePoints(liveSettings.Graphics, hdr);
                if (!_core.TrySetHdr(
                        hdr,
                        liveSettings.Graphics.HdrFormat,
                        paperWhite,
                        peakWhite,
                        liveSettings.Graphics.HdrToneMap))
                {
                    AddLog(LogLevel.Info, "HDR output applies on the next launch for a running core.");
                }
            }
            else if (!ActiveCoreFeatures.IsSecondaryCore)
            {
                AddLog(LogLevel.Info, "HDR output applies on the next launch for a separate core process.");
            }
            else if (liveSettings.Graphics.Hdr)
            {
                AddLog(LogLevel.Info, "HDR output applies on the next launch for a running core.");
            }
        }

        try
        {
            _settingsStore.Save(Config);
            Settings.LoadFrom(Config);
            ThemeService.Apply(Config.Theme, Config.Accent);
            _autoPause.Reset();
            ApplyTrayIcon();
            if (!string.Equals(previousLanguage, Config.Language, StringComparison.OrdinalIgnoreCase))
            {
                App.ApplyLocale(Config.Language);
            }

            NotifyConfigChanged();
            AddLog(LogLevel.Info, "Settings saved to " + _settingsStore.FilePath, category: LogCategory.Settings);
            ShowToast("Settings saved");
            if (libraryChanged)
            {
                _ = Library.RefreshAsync();
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Error, "Could not save settings: " + exception.Message, category: LogCategory.Settings);
            ShowToast("Could not save settings");
            return false;
        }
    }

    /// <summary>
    /// Public command: selects the game page, or focuses the core's own window
    /// when the picture is presented outside the shell.
    /// </summary>
    [RelayCommand]
    private void ShowRunningGame()
    {
        if (!IsRunning)
        {
            NavigateTo(PageKind.Library);
            return;
        }

        if (!_core.TryFocusCoreWindow())
        {
            ShowToast("The game window is still opening.");
        }
    }

    /// <summary>
    /// Public command: leaves the settings page for the running game, or for
    /// the library when no console is active.
    /// </summary>
    [RelayCommand]
    private void ReturnToGameOrLibrary()
    {
        if (IsRunning)
        {
            ShowRunningGameCommand.Execute(null);
            return;
        }

        NavigateTo(PageKind.Library);
    }

    /// <summary>Applies an accent palette without persisting it (live preview).</summary>
    public static void PreviewAccent(string key)
    {
        AccentService.Apply(AccentPalette.Find(key));
    }

    /// <summary>Gets the current configurable shortcut map.</summary>
    public ShortcutSettings ShortcutMap => Config.Shortcuts;

    /// <summary>Gets the current shell UI scale percentage.</summary>
    public int UiScalePercent => Config.UiScalePercent;

    /// <summary>Finds the shell shortcut action bound to a key.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="action">Receives the matching action.</param>
    /// <returns>True when a shell shortcut uses the key.</returns>
    public bool TryMatchShortcut(Key key, out ShortcutAction action)
    {
        return Config.Shortcuts.TryMatch(key, out action);
    }

    /// <summary>Returns true when a shortcut action is bound to a key.</summary>
    /// <param name="action">Shortcut action.</param>
    /// <param name="key">Pressed key.</param>
    /// <returns>True when the action uses the key.</returns>
    public bool IsShortcutFor(ShortcutAction action, Key key)
    {
        return Config.Shortcuts.Matches(action, key);
    }

    /// <summary>Runs one shell shortcut action.</summary>
    /// <param name="action">Action to execute.</param>
    public void ExecuteShortcut(ShortcutAction action)
    {
        switch (action)
        {
            case ShortcutAction.PowerToggle:
                TogglePowerCommand.Execute(null);
                break;
            case ShortcutAction.PauseToggle:
                TogglePauseCommand.Execute(null);
                break;
            case ShortcutAction.StepFrame:
                StepFrameCommand.Execute(null);
                break;
            case ShortcutAction.QuickSave:
                QuickSaveCommand.Execute(null);
                break;
            case ShortcutAction.QuickLoad:
                QuickLoadCommand.Execute(null);
                break;
            case ShortcutAction.SaveScreenshot:
                SaveScreenshotCommand.Execute(null);
                break;
            case ShortcutAction.ToggleRecording:
                ToggleRecordingCommand.Execute(null);
                break;
            case ShortcutAction.ToggleFullscreen:
                _ = TryToggleGameFullscreen();
                break;
            case ShortcutAction.ToggleFastForward:
                ToggleFastForward();
                break;
        }
    }

    /// <summary>Updates the shell window's focus state for automatic pause.</summary>
    /// <param name="focused">True when the shell window is active.</param>
    public void SetShellFocused(bool focused)
    {
        _shellFocused = focused;
        EvaluateAutoPause();
    }

    /// <summary>Updates the shell window's minimized state for automatic pause.</summary>
    /// <param name="minimized">True when the shell window is minimized.</param>
    public void SetShellMinimized(bool minimized)
    {
        _shellMinimized = minimized;
        EvaluateAutoPause();
    }

    /// <summary>Hides the shell window to the tray when minimize-to-tray is enabled.</summary>
    public void NotifyShellMinimized()
    {
        if (_window is not null
            && _tray?.IsActive == true
            && TrayPolicy.ShouldHideOnMinimize(Config, trayActive: true))
        {
            _window.Hide();
        }
    }

    /// <summary>Updates the core game window's focus state.</summary>
    /// <param name="focused">True when the game window has focus.</param>
    public void SetGameFocused(bool focused)
    {
        _gameFocused = focused;
        EvaluateAutoPause();
    }

    /// <summary>Updates the core game window's minimized state.</summary>
    /// <param name="minimized">True when the game window is minimized.</param>
    public void SetGameMinimized(bool minimized)
    {
        _gameMinimized = minimized;
        EvaluateAutoPause();
    }

    /// <summary>Shows the shell from the tray, restoring and focusing it.</summary>
    public void ShowFromTray()
    {
        if (_window is not { } window)
        {
            return;
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        _ = WindowActivation.BringToForeground(window);
        SetShellMinimized(false);
    }

    private void ApplyTrayIcon()
    {
        _tray?.Apply(Config, IsRunning, IsPaused);
    }

    /// <summary>Exits XGrid even when the tray's close-to-tray option is enabled.</summary>
    public void RequestQuit()
    {
        _forceQuit = true;
        _tray?.Dispose();
        _tray = null;
        _window?.Close();
    }

    private void QuitFromTray()
    {
        RequestQuit();
    }

    private void EvaluateAutoPause()
    {
        if (!IsRunning || IsPaused || _playback is not { IsSupported: true } playback)
        {
            _ = _autoPause.Observe(
                new FocusSnapshot(_shellFocused, _shellMinimized, _gameFocused, _gameMinimized),
                Config,
                IsRunning,
                IsPaused,
                Environment.TickCount64);
            return;
        }

        AutoPauseReason reason = _autoPause.Observe(
            new FocusSnapshot(_shellFocused, _shellMinimized, _gameFocused, _gameMinimized),
            Config,
            IsRunning,
            IsPaused,
            Environment.TickCount64);
        if (reason == AutoPauseReason.None)
        {
            return;
        }

        if (!playback.SetPaused(true, out string problem))
        {
            AddLog(LogLevel.Info, "Automatic pause was refused: " + problem, reportBug: false);
            return;
        }

        string detail = reason == AutoPauseReason.Minimized
            ? "the window was minimized"
            : "neither window has focus";
        ApplyPausedState(isPaused: true, "Emulator paused automatically because " + detail + ".");
    }

    private bool _discordLastEnabled;
    private bool _discordLastRunning;
    private bool _discordLastPaused;
    private uint _discordLastTitleId;
    private string? _discordLastTitle;
    private DateTimeOffset _discordLastStarted;
    private long _discordLastUpdateMs;

    private void PollDiscordPresence()
    {
        bool enabled = Config.DiscordRichPresence;
        string title = CurrentGame?.Title ?? "Xbox Dashboard";
        uint titleId = CurrentTitleId;
        long now = Environment.TickCount64;
        bool unchanged = enabled == _discordLastEnabled
                         && IsRunning == _discordLastRunning
                         && IsPaused == _discordLastPaused
                         && titleId == _discordLastTitleId
                         && string.Equals(title, _discordLastTitle, StringComparison.Ordinal)
                         && _sessionStartedUtc == _discordLastStarted;
        bool retryDue = enabled && IsRunning && now - _discordLastUpdateMs >= 20_000;
        if (unchanged && !retryDue)
        {
            return;
        }

        _discordLastEnabled = enabled;
        _discordLastRunning = IsRunning;
        _discordLastPaused = IsPaused;
        _discordLastTitleId = titleId;
        _discordLastTitle = title;
        _discordLastStarted = _sessionStartedUtc;
        _discordLastUpdateMs = now;
        DiscordActivity? activity = IsRunning
            ? new DiscordActivity(title, titleId, IsPaused, _sessionStartedUtc)
            : null;
        _discord.Update(enabled, IsRunning, activity);
    }

    private void RememberRecentGame(GameEntry game)
    {
        RecentGame.Record(Config.RecentGames, game.Path, game.Title, DateTime.UtcNow);
        PersistRecentGames();
    }

    /// <summary>Removes one game from the recently played list and persists it.</summary>
    /// <param name="path">Image path to forget.</param>
    public void ForgetRecentGame(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Config.RecentGames.RemoveAll(
            entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        PersistRecentGames();
    }

    /// <summary>Removes every recently played entry and persists the change.</summary>
    public void ClearRecentGames()
    {
        Config.RecentGames.Clear();
        PersistRecentGames();
    }

    private void PersistRecentGames()
    {
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the recently played list: " + exception.Message);
        }
    }

    /// <summary>Persists favorites, play time and the library tile size.</summary>
    public void SaveLibraryState()
    {
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the library state: " + exception.Message, category: LogCategory.Library);
        }
    }

    /// <summary>Persists the library's tile or row presentation.</summary>
    /// <param name="gridView">True for thumbnail tiles, false for the detailed rows.</param>
    public void SetLibraryView(bool gridView)
    {
        if (Config.LibraryGridView == gridView)
        {
            return;
        }

        Config.LibraryGridView = gridView;
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the library view: " + exception.Message, category: LogCategory.Library);
        }
    }

    /// <summary>Persists the library's big-picture couch layout.</summary>
    /// <param name="couchLayout">True for large cover cards and the short action menu.</param>
    public void SetCouchLayout(bool couchLayout)
    {
        if (Config.CouchLayout == couchLayout)
        {
            return;
        }

        Config.CouchLayout = couchLayout;
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the couch layout: " + exception.Message, category: LogCategory.Library);
        }

        Settings.CouchLayout = couchLayout;
    }

    /// <summary>Adds a library folder, persists it, and rescans.</summary>
    public void AddLibraryFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)
            || Config.LibraryFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Config.LibraryFolders.Add(folder);
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the library folder: " + exception.Message, category: LogCategory.Library);
        }

        Settings.LoadFrom(Config);
        AddLog(LogLevel.Info, "Library folder added: " + folder, category: LogCategory.Library);
        _ = Library.RefreshAsync();
    }

    /// <summary>Public command: shows or hides the log dock.</summary>
    [RelayCommand]
    private void ToggleLogDock()
    {
        ShowLogDock = !ShowLogDock;
    }

    /// <summary>Navigates to a destination (menu and toolbar entry point).</summary>
    /// <param name="kind">Destination page.</param>
    [RelayCommand]
    private void Navigate(PageKind kind)
    {
        NavigateTo(kind);
    }

    /// <summary>
    /// Polls the gamepad assigned to each Xbox port and publishes all four pads.
    /// Player 1 also gets the keyboard overlay.
    /// </summary>
    /// <param name="primaryFilter">
    /// Optional filter for player 1's host report. The shell uses it to consume
    /// focus-navigation controls while its own window owns the pad and to read
    /// the shell chord without changing the other players' reports.
    /// </param>
    public void PollGamepads(Func<HostPad, HostPad>? primaryFilter = null)
    {
        // A launch without the shell sink (Chihiro) reads pads in the core.
        // Polling here would open the same device twice and zero its rumble.
        // While idle we still poll so Settings → Input can show live state.
        if (IsRunning && !_core.HasInputSink)
        {
            return;
        }

        bool publish = IsRunning && _core.HasInputSink;
        XemuInputSink.MouseReport mouse = default;
        double mouseElapsed = 0;
        if (publish)
        {
            mouse = _core.ReadMouseInput();
            long now = Stopwatch.GetTimestamp();
            mouseElapsed = _lastMouseTimestamp == 0
                ? 1.0 / 60.0
                : Stopwatch.GetElapsedTime(_lastMouseTimestamp, now).TotalSeconds;
            _lastMouseTimestamp = now;
        }
        else
        {
            _lastMouseTimestamp = 0;
            _mouseStick.Reset();
            _mouseButtons = MouseButtonMask.None;
        }

        for (int port = 0; port < _gamepads.Length; port++)
        {
            HostPad pad = HostPad.Neutral;
            IHostPadReader? reader = _gamepads[port];
            if (reader is not null && reader.TryRead(out HostPad read, _gamepadOptions))
            {
                pad = read;
                _gamepadConnected[port] = true;
                if (!_gamepadLogged[port])
                {
                    _gamepadLogged[port] = true;
                    string device = string.IsNullOrWhiteSpace(reader.DeviceName)
                        ? $"{reader.BackendName} slot {reader.AssignedSlot + 1}"
                        : reader.DeviceName;
                    AddLog(LogLevel.Info, $"{device} drives player {port + 1}.", category: LogCategory.Input);
                    ShowAppNotification(
                        Localizer.Translate("ui.gamepad_connected"),
                        device,
                        AppIcons.Controller);
                }
            }
            else
            {
                _gamepadLogged[port] = false;
                _gamepadConnected[port] = false;
            }

            if (port == 0 && primaryFilter is not null)
            {
                pad = primaryFilter(pad);
            }

            if (port == 0 && publish)
            {
                _mouseButtons = (MouseButtonMask)mouse.Buttons & MouseButtonMask.All;
                if (_mouseStick.TryUpdate(
                        mouse.DeltaX,
                        mouse.DeltaY,
                        mouseElapsed,
                        _gamepadOptions,
                        out short mouseX,
                        out short mouseY))
                {
                    pad = InputMapping.MergeMouseStick(pad, _gamepadOptions.MouseStick, mouseX, mouseY);
                }

                if (_mouseButtons != MouseButtonMask.None)
                {
                    pad = InputMapping.MergeMouseButtons(pad, _activeInput, _mouseButtons);
                }
            }

            _gamepadPads[port] = pad;
            if (publish)
            {
                PublishPad(port);
                ApplyRumble(port, reader);
            }
        }
    }

    /// <summary>Reads one player's live pad and backend metadata for the input test panel.</summary>
    /// <param name="player">Player number, 1 to 4.</param>
    internal InputPreview ReadInputPreview(int player)
    {
        if (IsRunning && !_core.HasInputSink)
        {
            return InputPreview.Unavailable;
        }

        int port = Math.Clamp(player - 1, 0, _gamepads.Length - 1);
        IHostPadReader? reader = _gamepads[port];
        int left = 0;
        int right = 0;
        if (IsRunning && !IsPaused)
        {
            XemuInputSink.RumbleReport report = _core.ReadRumble(port);
            left = report.Left;
            right = report.Right;
        }

        if (port == _rumbleTestPort && Environment.TickCount64 < _rumbleTestUntil)
        {
            left = 49152;
            right = 49152;
        }

        return new InputPreview(
            _gamepadPads[port],
            connected: _gamepadConnected[port],
            available: true,
            backend: reader?.BackendName ?? string.Empty,
            device: reader?.DeviceName,
            slot: reader?.AssignedSlot ?? -1,
            rumbleLeft: left,
            rumbleRight: right);
    }

    /// <summary>Pulses both rumble motors on one player's pad for a short test.</summary>
    /// <param name="player">Player number, 1 to 4.</param>
    /// <returns>True when the backend accepted the pulse.</returns>
    internal bool TryPulseRumble(int player)
    {
        int port = Math.Clamp(player - 1, 0, _gamepads.Length - 1);
        IHostPadReader? reader = _gamepads[port];
        if (reader is null || !reader.TrySetVibration(49152, 49152))
        {
            return false;
        }

        _rumbleTestPort = port;
        _rumbleTestUntil = Environment.TickCount64 + 450;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            reader.TrySetVibration(0, 0);
        };
        timer.Start();
        return true;
    }

    /// <summary>Applies the core's rumble output to one assigned host pad.</summary>
    /// <param name="port">Xbox port index.</param>
    /// <param name="reader">Assigned host pad reader, or null when the port is empty.</param>
    private void ApplyRumble(int port, IHostPadReader? reader)
    {
        int left = 0;
        int right = 0;
        if (!IsPaused && reader is not null)
        {
            XemuInputSink.RumbleReport report = _core.ReadRumble(port);
            left = report.Left;
            right = report.Right;
        }

        // SDL rumble needs a periodic refresh: the backend re-issues a running
        // effect every 500 ms so it does not expire between core updates.
        reader?.TrySetVibration(left, right);
    }

    /// <summary>Stops every assigned pad's rumble motors.</summary>
    private void StopGamepadVibration()
    {
        for (int port = 0; port < _gamepads.Length; port++)
        {
            _gamepads[port]?.StopVibration();
        }
    }

    /// <summary>Stores the pressed keyboard keys and republishes player 1.</summary>
    /// <param name="pressed">Currently pressed shell keys.</param>
    public void SetKeyboardKeys(IEnumerable<Key> pressed)
    {
        _pressedKeys = [.. pressed];
        if (IsRunning)
        {
            PublishPad(0);
        }
    }

    private void PublishPad(int port)
    {
        string kind = port < _activeInput.ControllerKinds.Length
            ? _activeInput.ControllerKinds[port]
            : XemuControllerKinds.Gamepad;
        if (string.Equals(kind, XemuControllerKinds.SteelBattalion, StringComparison.OrdinalIgnoreCase))
        {
            SbcPadState state = _sbcInputs[port].Update(
                _gamepadPads[port],
                port == 0 ? _pressedKeys : null);
            if (IsRunning)
            {
                _core.SetSbcPad(port, state);
            }

            return;
        }

        HostPad pad = port == 0
            ? InputMapping.MergeKeyboard(_gamepadPads[0], _activeInput, _pressedKeys)
            : _gamepadPads[port];
        ForwardCorePad(port, pad);
    }

    /// <summary>Applies one input configuration to the live readers and mappings.</summary>
    /// <param name="input">Global or per-title input configuration.</param>
    private void ApplySessionInput(InputSettings input)
    {
        ArgumentNullException.ThrowIfNull(input);
        InputSettings previous = _activeInput;
        _activeInput = input.Clone();
        _activeInput.Normalize();
        if (IsRunning)
        {
            /*
             * The core's emulated USB controller kinds are fixed when the
             * session's TOML is written. Keep the launch kinds while the
             * console runs so a settings save cannot switch a port's wire
             * protocol under the core.
             */
            _activeInput.ControllerKinds = [.. _sessionControllerKinds];
        }

        bool kindsChanged = !previous.ControllerKinds.SequenceEqual(
            _activeInput.ControllerKinds,
            StringComparer.Ordinal);
        _gamepadOptions = InputMapping.Create(_activeInput);
        _mouseStick.Reset();
        _mouseButtons = MouseButtonMask.None;
        if (IsRunning)
        {
            _core.SetMouseCaptureRequested(InputMapping.WantsMouseCapture(_activeInput));
        }

        if (!IsRunning || kindsChanged)
        {
            foreach (SteelBattalionInputState state in _sbcInputs)
            {
                state.Reset();
            }
        }

        ConfigureGamepads();
    }

    /// <summary>Gets the input configuration currently applied to the session.</summary>
    internal InputSettings ActiveSessionInput => _activeInput;

    /// <summary>Returns the input configuration that applies to a launch.</summary>
    /// <param name="game">Launched title, or null for the dashboard.</param>
    private InputSettings SessionInputFor(GameEntry? game)
    {
        if (game is null)
        {
            return Config.Input;
        }

        Library.ResolveLibraryIdentity(game);
        EmulatorSettings effective = Config.WithTitleOverride(
            game.Path,
            game.TitleId == 0 ? null : game.TitleId);
        return effective.Input;
    }

    /// <summary>Creates one reader per assigned slot; unassigned ports stay neutral.</summary>
    private void ConfigureGamepads()
    {
        StopGamepadVibration();
        for (int port = 0; port < _gamepads.Length; port++)
        {
            _gamepads[port]?.Dispose();
            _gamepads[port] = null;
            _gamepadPads[port] = HostPad.Neutral;
            _gamepadLogged[port] = false;
            _gamepadConnected[port] = false;
        }

        int[] slots = _activeInput.PlayerGamepads;
        for (int port = 0; port < _gamepads.Length && port < slots.Length; port++)
        {
            if (slots[port] is >= 0 and < HostPadReaders.MaxSlots)
            {
                _gamepads[port] = HostPadReaders.Create(slots[port], out string? problem);
                if (_gamepads[port] is null && !string.IsNullOrWhiteSpace(problem))
                {
                    AddLog(
                        LogLevel.Warning,
                        $"Player {port + 1} gamepad unavailable: {problem}",
                        reportBug: false,
                        category: LogCategory.Input);
                }
            }
        }
    }

    private static HostPad[] CreateNeutralPads()
    {
        var pads = new HostPad[XemuInputSink.PadCount];
        Array.Fill(pads, HostPad.Neutral);
        return pads;
    }

    /// <summary>Maps the shell pad onto xemu's XID mask and publishes it to the core.</summary>
    private void ForwardCorePad(int port, HostPad pad)
    {
        if (!IsRunning)
        {
            return;
        }

        ushort buttons = pad.Buttons;
        ReadOnlySpan<byte> analog = pad.Analog;
        ReadOnlySpan<short> sticks = pad.Sticks;
        if (analog.Length < 8 || sticks.Length < 4)
        {
            return;
        }

        uint mask = 0;
        if (analog[0] > 64) { mask |= 1u << 0; }  // A
        if (analog[1] > 64) { mask |= 1u << 1; }  // B
        if (analog[2] > 64) { mask |= 1u << 2; }  // X
        if (analog[3] > 64) { mask |= 1u << 3; }  // Y
        if ((buttons & 0x0004) != 0) { mask |= 1u << 4; } // LEFT
        if ((buttons & 0x0001) != 0) { mask |= 1u << 5; } // UP
        if ((buttons & 0x0008) != 0) { mask |= 1u << 6; } // RIGHT
        if ((buttons & 0x0002) != 0) { mask |= 1u << 7; } // DOWN
        if ((buttons & 0x0020) != 0) { mask |= 1u << 8; } // BACK
        if ((buttons & 0x0010) != 0) { mask |= 1u << 9; } // START
        if (analog[5] > 64) { mask |= 1u << 10; } // WHITE
        if (analog[4] > 64) { mask |= 1u << 11; } // BLACK
        if ((buttons & 0x0040) != 0) { mask |= 1u << 12; } // LTHUMB
        if ((buttons & 0x0080) != 0) { mask |= 1u << 13; } // RTHUMB

        int lt = analog[6] * 32767 / 255;
        int rt = analog[7] * 32767 / 255;
        _core.SetPad(port, mask, sticks[0], sticks[1], sticks[2], sticks[3], lt, rt);
    }

    /// <summary>
    /// Applies the live-tunable settings for the running guest program. Core2
    /// can change titles in place from the dashboard or a guest relaunch, so
    /// the new title's input profile and picture/pacing overrides replace the
    /// previous program's while launch-only settings still need a direct launch.
    /// </summary>
    /// <param name="game">Running title, or null for the dashboard.</param>
    private void ApplyGuestTitleSettings(GameEntry? game)
    {
        if (!IsRunning)
        {
            return;
        }

        ApplySessionInput(SessionInputFor(game));
        EmulatorSettings effective = ResolveEffectiveSettings(game, consumeRestartRenderer: false);
        BeginTitlePatches(game, effective);
        _ = _core.TrySetPresentationFilter(effective.Filter);
        _ = _core.TrySetFrameRateLimit(effective.Graphics.FrameRateLimit);
        _ = _core.TrySetFrameSkip(effective.Graphics.FrameSkip);
        _ = _core.TrySetColorAdjust(
            effective.Graphics.Brightness,
            effective.Graphics.Contrast,
            effective.Graphics.Saturation,
            effective.Graphics.Gamma);
        _ = _core.TrySetGeometry(effective.Graphics.IntegerScale, effective.Graphics.Overscan);
        _ = _core.TrySetCrop(
            effective.Graphics.CropLeft,
            effective.Graphics.CropRight,
            effective.Graphics.CropTop,
            effective.Graphics.CropBottom);
        _ = _core.TrySetAnisotropy(effective.Graphics.Anisotropy);
        _ = _core.TrySetFxaa(effective.Graphics.Fxaa);
        _ = _core.TrySetDownsample(effective.Graphics.Downsample);
        _ = _core.TrySetShaderPreset(effective.Graphics.ShaderPreset);
        _ = _core.TrySetShaderPresetParams(effective.Graphics.ShaderPresetParams);
        if (ActiveCoreFeatures.IsSecondaryCore)
        {
            if (ActiveCoreFeatures.SupportsPresentAspectFit)
            {
                _ = _core.TrySetAspectFit(effective.Graphics.AspectRatio, effective.Graphics.Fit);
            }
            if (ActiveCoreFeatures.SupportsExclusiveFullscreenLive)
            {
                _ = _core.TrySetFullscreenExclusive(effective.Graphics.FullscreenExclusive);
            }
            string presentMode = Core2LivePresentMode(
                effective.Graphics,
                ActiveCoreFeatures.SupportsAdvancedPresentModes);
            _ = _core.TrySetPresentMode(presentMode);
            if (ActiveCoreFeatures.SupportsHdr)
            {
                bool hdr = effective.Graphics.Hdr;
                (int paperWhite, int peakWhite) = ResolveHdrWhitePoints(effective.Graphics, hdr);
                _ = _core.TrySetHdr(
                    hdr,
                    effective.Graphics.HdrFormat,
                    paperWhite,
                    peakWhite,
                    effective.Graphics.HdrToneMap);
            }
        }
    }

    /// <summary>
    /// Maps the shell's presentation mode and VSync toggle to the Core2
    /// present mode applied live. Auto follows VSync as FIFO or immediate.
    /// </summary>
    /// <param name="graphics">Effective graphics settings.</param>
    /// <param name="advancedSupported">True when the manifest lists the advanced present modes.</param>
    private static string Core2LivePresentMode(GraphicsSettings graphics, bool advancedSupported)
    {
        string mode = graphics.PresentMode.Trim().ToLowerInvariant();
        return mode switch
        {
            GraphicsSettings.PresentModeVsync => GraphicsSettings.PresentModeVsync,
            GraphicsSettings.PresentModeMailbox when advancedSupported => GraphicsSettings.PresentModeMailbox,
            GraphicsSettings.PresentModeImmediate when advancedSupported => GraphicsSettings.PresentModeImmediate,
            GraphicsSettings.PresentModeVrr when advancedSupported => GraphicsSettings.PresentModeVrr,
            _ => graphics.VSync
                ? GraphicsSettings.PresentModeVsync
                : GraphicsSettings.PresentModeImmediate,
        };
    }

    /// <summary>Resolves the HDR white points for a live core update.</summary>
    /// <param name="graphics">Effective graphics settings.</param>
    /// <param name="enabled">True when HDR output is requested.</param>
    private static (int PaperWhite, int PeakWhite) ResolveHdrWhitePoints(GraphicsSettings graphics, bool enabled)
    {
        int paperWhite = HdrPaperWhite.Resolve(
            graphics.HdrPaperWhiteNits,
            enabled && graphics.HdrPaperWhiteNits == GraphicsSettings.HdrPaperWhiteAuto
                ? DisplayHdrProbe.ProbeInfo().SdrWhiteLevelNits
                : null);
        return (paperWhite, HdrPaperWhite.ResolvePeak(graphics.HdrPeakNits, paperWhite));
    }

    /// <summary>Creates the effective launch settings for a title before launch.</summary>
    /// <param name="game">Title being launched, or null for the dashboard.</param>
    /// <param name="consumeRestartRenderer">
    /// True to clear the one-shot OpenGL restart fallback after applying it.
    /// </param>
    private EmulatorSettings ResolveEffectiveSettings(GameEntry? game, bool consumeRestartRenderer)
    {
        EmulatorSettings effective = game is null
            ? Config.Clone()
            : Config.WithTitleOverride(game.Path, game.TitleId == 0 ? null : game.TitleId);
        // Command-line overrides are session-only and win over per-title values.
        _launchOptions.ApplyTo(effective);
        if (_safeModeActive)
        {
            SafeModePolicy.Apply(effective);
        }

        if (_restartWithOpenGl)
        {
            effective.Graphics.Renderer = GraphicsSettings.RendererOpenGl;
            if (consumeRestartRenderer)
            {
                _restartWithOpenGl = false;
            }
        }

        return effective;
    }

    /// <summary>Builds and starts the core for a title, logging why it cannot.</summary>
    private void StartCore(GameEntry? game, string? launchDiscPath)
    {
        // The library scan is metadata-only; resolve this one disc now so a
        // title-id override still applies to the launch.
        if (game is not null)
        {
            Library.ResolveLibraryIdentity(game);
        }

        string? discPath = launchDiscPath ?? game?.LaunchPath;
        string workingDirectory = Path.Combine(SettingsStore.ResolveDirectory(), "xemu");
        EmulatorSettings effective = ResolveEffectiveSettings(game, consumeRestartRenderer: true);

        bool deviceListBackend = string.Equals(
                effective.Audio.Backend,
                AudioBackends.DirectSound,
                StringComparison.Ordinal)
            || string.Equals(
                effective.Audio.Backend,
                AudioBackends.Wasapi,
                StringComparison.Ordinal);
        if (deviceListBackend && !string.IsNullOrWhiteSpace(effective.Audio.Device))
        {
            IReadOnlyList<AudioDeviceInfo> hostDevices = string.Equals(
                    effective.Audio.Backend,
                    AudioBackends.Wasapi,
                    StringComparison.Ordinal)
                ? AudioDeviceService.EnumerateWasapi()
                : AudioDeviceService.Enumerate();
            if (!hostDevices.Any(
                    device => string.Equals(device.Id, effective.Audio.Device, StringComparison.OrdinalIgnoreCase)))
            {
                AddLog(
                    LogLevel.Warning,
                    "The selected audio device is not connected; using the system default.");
                effective.Audio.Device = string.Empty;
            }
        }

        string? problem = XemuLaunchPlan.DescribeProblem(
            effective,
            discPath,
            workingDirectory,
            game?.ForceChihiro == true);
        if (problem is not null)
        {
            throw new XemuConfigurationException(problem);
        }

        // The core's game window is top-level, but matching the shell's client
        // area at launch keeps the first window a sensible size. "Last used"
        // still comes from the core's own saved dimensions.
        if (_window is { } window)
        {
            double scaling = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
            _coreDisplayWidth = Math.Max(640, (int)Math.Ceiling(window.ClientSize.Width * scaling));
            _coreDisplayHeight = Math.Max(480, (int)Math.Ceiling(window.ClientSize.Height * scaling));
        }

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            effective,
            discPath,
            _coreDisplayWidth,
            _coreDisplayHeight,
            workingDirectory,
            _netplay?.Tunnel,
            _chihiroLink?.LaunchLink,
            gameRegion: game?.GameRegion ?? 0,
            gameTitleId: game?.TitleId ?? 0,
            gameXbeTimestamp: game?.XbeTimestamp ?? 0,
            gameXbeImageSize: game?.XbeImageSize ?? 0,
            forceChihiro: game?.ForceChihiro == true);
        _activeRenderer = launch.Renderer;
        _activeNetworkProfile = launch.NetworkProfile;
        _vulkanReadyRecorded = false;
        FrontendTrace.Write(
            $"filter={launch.PresentationFilter} overlay={launch.FpsOverlay} "
            + $"diagnostics={launch.DiagnosticOverlay} stats={launch.StatsOverlay} "
            + $"netplay={launch.NetplayEnabled} cabinetLink={launch.ChihiroLinkEnabled} "
            + $"network={launch.NetworkProfile} dns={launch.NetworkDns}");
        if (string.Equals(
                launch.NetworkProfile,
                XemuLaunchSettings.NetworkProfileSystemLink,
                StringComparison.Ordinal)
            && string.Equals(
                effective.Network.Profile,
                NetworkSettings.ProfileInsignia,
                StringComparison.Ordinal))
        {
            AddLog(
                LogLevel.Warning,
                "System Link launch: the Insignia DNS profile is not applied because System Link and Insignia are mutually exclusive.",
                reportBug: false,
                category: LogCategory.Network);
        }

        OnPropertyChanged(nameof(NetworkProfileText));
        OnPropertyChanged(nameof(ShowInsigniaSystemLinkWarning));
        _sessionControllerKinds =
            XemuControllerKinds.NormalizePorts(effective.Input.ControllerKinds);
        ApplySessionInput(effective.Input);
        _crashGuard.BeginLaunch(DescribeLaunch(launch, game));
        try
        {
            SyncFrontendWindow();
            _core.Start(launch);
        }
        catch
        {
            ApplySessionInput(Config.Input);
            _crashGuard.AbortLaunch();
            throw;
        }

        _statisticsSubscribed = _core.TrySubscribeStatistics(100);
        _statisticsSubscribeTicks = 0;
        _sessionStartedUtc = DateTimeOffset.UtcNow;
        // Assume the freshly opened game window takes focus until the core
        // reports otherwise; this keeps a core without focus events from
        // auto-pausing when the shell hands focus to it.
        _gameFocused = true;
        _gameMinimized = false;
        _autoPause.Reset();

        _activeCorePath = launch.CorePath;
        CoreCapabilities? capabilities = CoreCapabilities.Read(launch.CorePath);
        _activeCoreCapabilities = capabilities;
        _activeCoreId = capabilities?.Core
                        ?? (launch.IsXBased ? CoreCapabilities.CoreXBased : CoreCapabilities.CoreXGrid);
        _activeCoreVersion = capabilities?.Version ?? string.Empty;
        _activeCoreBuild = capabilities?.Build ?? string.Empty;
        _activeHddPath = launch.HddPath;
        _activeSnapshotStorePath = SaveStateStoreFingerprint.ResolveStorePath(launch);
        OnPropertyChanged(nameof(ActiveCoreSummary));
        OnPropertyChanged(nameof(ActiveCorePathText));
        OnPropertyChanged(nameof(SupportsMemoryUnits));
        OnPropertyChanged(nameof(SupportsXemuHdd));
        OnPropertyChanged(nameof(IsSecondaryCore));
        AddLog(
            LogLevel.Info,
            "Core: " + CoreIdentity.Describe(capabilities, _activeCoreId) + " - " + launch.CorePath,
            reportBug: false,
            category: LogCategory.Core);
        BeginTitlePatches(game, effective);
        _saveStates = ActiveCoreFeatures.SupportsSaveStates
            ? new SaveStateRunner(_core.SaveStates)
            : null;
        _saveStatesNeedRefresh = _saveStates?.IsSupported == true;
        _saveStateRefreshFailures = 0;
        OnPropertyChanged(nameof(HasSaveStates));
        _playback = ActiveCoreFeatures.SupportsPlayback
            ? new PlaybackController(_core.Playback)
            : null;
        if (Config.ShowInputOverlay)
        {
            _ = _core.TrySetInputOverlay(true);
        }
        IsPaused = false;
        IsFastForward = false;
        _fastForwardMultiplier = FastForwardMultiplier;
        _fastForwardRequestedAt = 0;
        OnPropertyChanged(nameof(HasPlayback));
        TogglePauseCommand.NotifyCanExecuteChanged();
        StepFrameCommand.NotifyCanExecuteChanged();
        ToggleFastForwardCommand.NotifyCanExecuteChanged();
        _discs = ActiveCoreFeatures.SupportsDiscSwap
            ? new DiscChangeRunner(_core.Discs)
            : null;
        OnPropertyChanged(nameof(HasDiscChange));
        OnPropertyChanged(nameof(NextDiscHint));
        OnPropertyChanged(nameof(OpenDiscHint));
        OnPropertyChanged(nameof(EjectDiscHint));
        EjectDiscCommand.NotifyCanExecuteChanged();

        if (!string.Equals(launch.Renderer, effective.Graphics.Renderer,
                           StringComparison.OrdinalIgnoreCase))
        {
            RendererState rendererState = RendererStateStore.Load();
            string? notice = RendererChoices.ResolutionNotice(
                effective.Graphics.Renderer,
                launch.Renderer,
                capabilities,
                rendererState);
            if (notice is not null)
            {
                AddLog(
                    RendererChoices.IsResolutionWarning(
                        effective.Graphics.Renderer,
                        capabilities,
                        rendererState)
                        ? LogLevel.Warning
                        : LogLevel.Info,
                    notice,
                    reportBug: false);
            }
        }

        StatusText = "Running";
        StatusDetail = "Emulator - " + (game?.Title ?? "Xbox dashboard");
        AddLog(
            LogLevel.Info,
            $"Emulator - {launch.Renderer} - {launch.RamMb} MB - "
            + (string.IsNullOrEmpty(launch.DvdPath) ? "no disc" : Path.GetFileName(launch.DvdPath))
            + (string.Equals(launch.AudioBackend, "wav", StringComparison.Ordinal)
                ? " - WAV audio: " + Path.GetFileName(launch.AudioWavPath)
                : string.Empty)
            + " - network " + launch.NetworkProfile
            + (string.Equals(
                    launch.NetworkProfile,
                    XemuLaunchSettings.NetworkProfileInsignia,
                    StringComparison.Ordinal)
                ? " (DNS " + launch.NetworkDns + ")"
                : string.Empty));
    }

    /// <summary>Public command: powers the console on, or off when already running.</summary>
    [RelayCommand]
    private void TogglePower()
    {
        if (IsRunning)
        {
            StopSession();
        }
        else
        {
            StartGame(null);
        }
    }

    /// <summary>Public command: pauses a running console or resumes a paused one (P).</summary>
    [RelayCommand(CanExecute = nameof(CanTogglePause))]
    private void TogglePause()
    {
        PlaybackController? playback = _playback;
        if (playback is null)
        {
            ShowToast("Pause control is not available for this core.");
            return;
        }

        if (!playback.Toggle(out string problem))
        {
            AddLog(LogLevel.Warning, "Pause refused: " + problem);
            ShowToast(problem);
            return;
        }

        ApplyPausedState(
            playback.IsPaused,
            playback.IsPaused ? "Emulator paused." : "Emulator resumed.");
    }

    private void ApplyPausedState(bool isPaused, string logMessage)
    {
        // Pausing while Space is held must return the core to real time; the
        // key handler releases the flag separately.
        if (isPaused && IsFastForward && _playback is { } playback)
        {
            if (playback.TrySetSpeed(1, out string speedProblem))
            {
                _fastForwardMultiplier = FastForwardMultiplier;
                IsFastForward = false;
            }
            else
            {
                AddLog(LogLevel.Warning, "Could not leave fast-forward: " + speedProblem);
            }
        }

        IsPaused = isPaused;
        StatusText = IsPaused ? "Paused" : "Running";
        StatusDetail = (CurrentGame?.Title ?? "Xbox dashboard") + (IsPaused ? " - paused" : string.Empty);
        AddLog(LogLevel.Info, logMessage);
        if (IsPaused)
        {
            _sessionAutoSave?.RequestPauseSave();
            PollSessionAutoSave();
        }
    }

    private bool CanTogglePause()
    {
        return IsRunning && _playback?.IsSupported == true;
    }

    /// <summary>Cycles fast-forward 4x -> 8x -> normal (Space).</summary>
    [RelayCommand(CanExecute = nameof(CanToggleFastForward))]
    public void ToggleFastForward()
    {
        // Prefer the core's live speed over the shell's cached flag: Space in
        // the game window can change the pace before the UI poll catches up.
        int multiplier = IsRunning && _core.IsRunning && _core.HasSpeedReadback
            && Environment.TickCount64 - _fastForwardRequestedAt >= 250
            ? _core.SpeedMultiplier
            : IsFastForward ? _fastForwardMultiplier : 1;
        SetFastForwardMultiplier(NextFastForwardMultiplier(multiplier));
    }

    private bool CanToggleFastForward()
    {
        // Keep the control live even when the core cannot change the pace: a
        // press then explains why instead of the button silently doing nothing.
        return IsRunning && !IsPaused;
    }

    /// <summary>
    /// Toggles fullscreen on the core's own game window when the picture is
    /// presented outside the shell.
    /// </summary>
    /// <returns>
    /// True when the separate game window handled the request, so the shell
    /// window must not change its own fullscreen state. False when the shell
    /// owns the picture and should toggle its window instead.
    /// </returns>
    public bool TryToggleGameFullscreen()
    {
        if (!IsRunning)
        {
            return false;
        }

        PlaybackController? playback = _playback;
        string problem = playback is null ? "Fullscreen control is not available." : string.Empty;
        if (playback is null || !playback.TryToggleFullscreen(out problem))
        {
            AddLog(
                LogLevel.Warning,
                "Could not toggle the game window fullscreen: " + problem,
                reportBug: false);
            ShowToast(problem);

            // The request belongs to the game window even when the core
            // refused it; fullscreening the shell instead would hide the
            // controls and leave the game window unchanged.
            return true;
        }

        // The core owns the picture and its window, so the keyboard must follow
        // it. The shell stays open behind the game window.
        if (!_core.TryFocusCoreWindow())
        {
            AddLog(
                LogLevel.Info,
                "The game window fullscreen changed; it will take focus when it appears.",
                reportBug: false);
        }

        return true;
    }

    /// <summary>
    /// Enables 4x fast-forward or returns to normal speed. Space and the menu
    /// use the 4x -> 8x -> normal cycle through
    /// <see cref="ToggleFastForward"/>; this entry keeps direct callers on 4x.
    /// </summary>
    /// <param name="enabled">True to run at 4x, false to return to real time.</param>
    public void SetFastForward(bool enabled)
    {
        SetFastForwardMultiplier(enabled ? FastForwardMultiplier : 1);
    }

    /// <summary>
    /// Requests a speed step (1, 4 or 8 in the Space cycle; 1-8 accepted for
    /// control-channel pacing). The status bar shows the active pace so the
    /// state is never silent.
    /// </summary>
    private void SetFastForwardMultiplier(int multiplier)
    {
        if (multiplier < 1 || multiplier > FastForwardMaxMultiplier)
        {
            return;
        }

        bool enabled = multiplier > 1;
        if (enabled && (!IsRunning || IsPaused))
        {
            return;
        }

        bool sameState = enabled
            ? IsFastForward && multiplier == _fastForwardMultiplier
            : !IsFastForward;
        if (sameState)
        {
            // Do not skip a request when the core reports a different pace:
            // the flag may be stale after a toggle in the core window.
            bool coreMatches = !_core.IsRunning || !_core.HasSpeedReadback
                               || Environment.TickCount64 - _fastForwardRequestedAt < 250
                               || _core.SpeedMultiplier == multiplier;
            if (coreMatches)
            {
                return;
            }
        }

        PlaybackController? playback = _playback;
        bool accepted = playback is not null
                        && playback.IsSupported
                        && playback.TrySetSpeed(multiplier, out _);
        if (!accepted)
        {
            // Fall back to the registered speed message when the control
            // channel is unavailable, as it was before the channel existed.
            accepted = _core.TrySetSpeed(multiplier);
        }

        if (!accepted)
        {
            if (enabled)
            {
                const string problem = "Fast forward needs core control access, or the core window must be visible.";
                AddLog(LogLevel.Warning, "Fast forward refused: " + problem);
                ShowToast(problem);
            }

            return;
        }

        _fastForwardMultiplier = enabled ? multiplier : FastForwardMultiplier;
        IsFastForward = enabled;
        _fastForwardRequestedAt = Environment.TickCount64;
        StatusText = IsPaused ? "Paused" : "Running";
        StatusDetail = (CurrentGame?.Title ?? "Xbox dashboard")
            + (IsPaused ? " - paused" : enabled ? $" - {multiplier}x fast-forward" : string.Empty);
        AddLog(LogLevel.Info, enabled ? $"Fast forward {multiplier}x." : "Fast forward off.");
    }

    /// <summary>
    /// Mirrors a speed change made by the core itself, such as the core window
    /// handling Space while a Chihiro picture has focus. Without this the shell
    /// button and status can disagree with the actual pace.
    /// </summary>
    private void SyncFastForwardFromCore()
    {
        if (!IsRunning || IsPaused || !_core.IsRunning || !_core.HasSpeedReadback)
        {
            return;
        }

        // A fallback speed message just posted by SetFastForward may still be
        // queued on the core's window thread. Do not mistake that short gap
        // for an external change.
        if (Environment.TickCount64 - _fastForwardRequestedAt < 250)
        {
            return;
        }

        int multiplier = _core.SpeedMultiplier;
        bool fastForward = multiplier > 1;
        if (fastForward == IsFastForward &&
            (!fastForward || multiplier == _fastForwardMultiplier))
        {
            return;
        }

        _fastForwardMultiplier = fastForward ? multiplier : FastForwardMultiplier;
        IsFastForward = fastForward;
        StatusText = "Running";
        StatusDetail = (CurrentGame?.Title ?? "Xbox dashboard")
            + (fastForward ? $" - {_fastForwardMultiplier}x fast-forward" : string.Empty);
        AddLog(LogLevel.Info, fastForward ? $"Fast forward {_fastForwardMultiplier}x." : "Fast forward off.");
    }

    /// <summary>Public command: runs one frame while paused (F10).</summary>
    [RelayCommand(CanExecute = nameof(CanStepFrame))]
    private void StepFrame()
    {
        PlaybackController? playback = _playback;
        if (playback is null)
        {
            ShowToast("Frame step is not available for this core.");
            return;
        }

        if (!playback.TryStepFrame(out string problem))
        {
            ShowToast(problem);
        }
    }

    private bool CanStepFrame()
    {
        return IsRunning && IsPaused && _playback?.IsSupported == true;
    }

    /// <summary>
    /// Public command: writes the whole shell window to the <c>screenshots</c>
    /// folder as a PNG, whether or not the console is powered on.
    /// </summary>
    [RelayCommand]
    private void SaveScreenshot()
    {
        if (_window is null)
        {
            ShowToast("The window is not ready yet.");
            return;
        }

        // A running core can capture its own picture, including the final
        // filter and colour adjustments.
        if (IsRunning)
        {
            string coreDirectory = ScreenshotNaming.Directory(SettingsStore.ResolveDirectory());
            try
            {
                _ = Directory.CreateDirectory(coreDirectory);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
                AddLog(LogLevel.Warning, "Could not create the screenshots folder: " + exception.Message, category: LogCategory.Media);
                ShowToast("Could not create the screenshots folder.");
                return;
            }

            DateTime requestedAt = DateTime.UtcNow;
            if (_core.TryRequestScreenshot())
            {
                AddLog(LogLevel.Info, "Screenshot requested from the core.", category: LogCategory.Media);
                ShowToast("Saving screenshot...");
                _ = RefreshScreenshotsSoonAsync(coreDirectory, requestedAt);
                return;
            }
        }

        try
        {
            string directory = ScreenshotNaming.Directory(SettingsStore.ResolveDirectory());
            _ = Directory.CreateDirectory(directory);
            string path = ScreenshotNaming.NextPath(directory, DateTimeOffset.Now);

            // Render the window's own visual tree, so the fallback does not
            // depend on the window being unobstructed and matches the display
            // scaling.
            double scaling = _window.RenderScaling > 0 ? _window.RenderScaling : 1.0;
            var windowSize = new PixelSize(
                Math.Max(1, (int)Math.Ceiling(_window.ClientSize.Width * scaling)),
                Math.Max(1, (int)Math.Ceiling(_window.ClientSize.Height * scaling)));

            IntPtr windowHandle = WindowCapture.IsSupported
                ? _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero
                : IntPtr.Zero;

            // The running console captures its own picture above. This fallback
            // captures the shell window when the console is off or the core did
            // not answer the request.
            WriteableBitmap? captured = null;
            try
            {
                if (windowHandle != IntPtr.Zero)
                {
                    captured = WindowCapture.CaptureClient(windowHandle, windowSize);
                }

                if (captured is not null)
                {
                    captured.Save(path, PngBitmapEncoderOptions.Default);
                }
                else
                {
                    using var target = new RenderTargetBitmap(windowSize, new Vector(96 * scaling, 96 * scaling));
                    target.Render(_window);
                    target.Save(path, PngBitmapEncoderOptions.Default);
                }
            }
            finally
            {
                captured?.Dispose();
            }

            AddLog(LogLevel.Info, "Screenshot saved to " + path, category: LogCategory.Media);
            ShowScreenshotNotification(path);
            Screenshots.RefreshScreenshots();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            AddLog(LogLevel.Error, "Could not save the screenshot: " + exception.Message, category: LogCategory.Media);
            ShowToast("Could not save the screenshot.");
        }
    }

    /// <summary>
    /// Waits for the core to write its screenshot, then reports the exact file.
    /// The core captures on its next rendered frame, so the file is not present
    /// when the request returns.
    /// </summary>
    /// <param name="directory">The screenshots folder.</param>
    /// <param name="requestedAt">When the request was sent, in UTC.</param>
    private async Task RefreshScreenshotsSoonAsync(string directory, DateTime requestedAt)
    {
        string? newest = await WaitForNewScreenshotAsync(
                directory,
                requestedAt,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(5))
            .ConfigureAwait(false);
        if (newest is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                AddLog(LogLevel.Info, "Screenshot saved to " + newest, category: LogCategory.Media);
                ShowScreenshotNotification(newest);
                Screenshots.RefreshScreenshots();
            });
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            AddLog(LogLevel.Warning, "The core did not write a screenshot in time.", category: LogCategory.Media);
            ShowToast("The core did not write a screenshot.");
        });
    }

    /// <summary>Gets a value indicating whether the running core can record video.</summary>
    public bool SupportsRecording =>
        IsRecordingAvailable(IsRunning, _core.Recorder is not null, ActiveCoreFeatures);

    /// <summary>Returns whether a live recording service is available for the running core.</summary>
    internal static bool IsRecordingAvailable(
        bool isRunning,
        bool hasRecorder,
        CoreFeatureSet features)
    {
        ArgumentNullException.ThrowIfNull(features);
        return isRunning && hasRecorder && features.SupportsRecording;
    }

    /// <summary>Gets the menu label for the live recording toggle.</summary>
    public string RecordingMenuText => IsRecording ? "Stop Recording" : "Record Video";

    /// <summary>Gets the toolbar label for the live recording toggle.</summary>
    public string RecordingButtonText => IsRecording ? "Stop" : "Record";

    /// <summary>Gets the hint under the recording commands.</summary>
    public string RecordingHint => IsRecording
        ? "Stop and finalize the current core-side video recording (F9)."
        : "Record the console picture to a video file in the recordings folder (F9).";

    /// <summary>Gets the feature view of the active core manifest.</summary>
    private CoreFeatureSet ActiveCoreFeatures => CoreFeatureSet.For(_activeCoreCapabilities);

    /// <summary>Gets a value indicating whether the running core can record input.</summary>
    public bool SupportsInputRecording =>
        IsRunning && _core.InputRecording is not null
        && ActiveCoreFeatures.SupportsInputRecording;

    /// <summary>Gets the menu label for the input recording toggle.</summary>
    public string InputRecordMenuText =>
        IsInputRecording ? "Stop Input Recording" : "Record Input...";

    /// <summary>Gets the menu label for the input replay toggle.</summary>
    public string InputPlaybackMenuText =>
        IsInputPlaying ? "Stop Input Replay" : "Replay Input...";

    /// <summary>Gets the hint under the input recording command.</summary>
    public string InputRecordHint => IsInputRecording
        ? "Stop and finalize the current core-side input recording."
        : "Record the four-pad input stream to a file so it can be replayed over a save state.";

    /// <summary>Gets the hint under the input replay command.</summary>
    public string InputPlaybackHint => IsInputPlaying
        ? "Stop replaying the recorded input and return to the live pads."
        : "Replay a recorded input file. Load the matching save state before starting.";

    /// <summary>Gets a value indicating whether the diagnostics counters are available.</summary>
    public bool HasCoreStats => CoreStatsText.Length != 0;

    /// <summary>Gets a value indicating whether shader/pipeline cache diagnostics are available.</summary>
    public bool HasCoreCache => CoreCacheText.Length != 0;

    /// <summary>Gets a value indicating whether host audio buffer diagnostics are available.</summary>
    public bool HasCoreAudio => CoreAudioText.Length != 0;

    /// <summary>Gets a value indicating whether input delivery latency diagnostics are available.</summary>
    public bool HasCoreInput => CoreInputText.Length != 0;

    /// <summary>Gets a value indicating whether a host-load sample is available.</summary>
    public bool HasHostLoad => HostLoadText.Length != 0;

    /// <summary>Returns the running core's latest snapshot when it belongs to the requested title.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="path">Image path used when the title id is unknown.</param>
    /// <returns>The latest snapshot, or null when another title or no console is running.</returns>
    internal ExtendedCoreStatistics? GetRunningCoreStatisticsForTitle(uint titleId, string path)
    {
        if (!IsRunning || _lastCoreStats is not { } stats)
        {
            return null;
        }

        if (titleId != 0 && stats.TitleId != 0)
        {
            return stats.TitleId == titleId ? stats : null;
        }

        return string.Equals(CurrentGame?.Path, path, StringComparison.OrdinalIgnoreCase)
            ? stats
            : null;
    }

    /// <summary>Public command: starts or stops the core-side live recording.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleRecording))]
    private void ToggleRecording()
    {
        ICoreRecorder? recorder = _core.Recorder;
        if (!IsRunning || recorder is null)
        {
            ShowToast("Video recording needs a core with the control channel.");
            return;
        }

        if (!SupportsRecording)
        {
            ShowToast("Video recording is not supported by this core.");
            return;
        }

        if (recorder.IsRecording)
        {
            string path = _recordingPath;
            recorder.Stop();
            _recordingPath = string.Empty;
            IsRecording = false;
            string message = string.IsNullOrEmpty(path)
                ? "Recording stopped."
                : "Recording saved: " + Path.GetFileName(path);
            AddLog(LogLevel.Info, message);
            ShowToast(message);
            return;
        }

        try
        {
            string directory = RecordingNaming.Directory(SettingsStore.ResolveDirectory());
            _ = Directory.CreateDirectory(directory);
            string path = RecordingNaming.NextRecordingPath(
                directory,
                DateTimeOffset.Now,
                recorder.FileExtension);
            if (!recorder.TryStart(
                    path,
                    Config.Recording.Fps,
                    Config.Recording.Quality,
                    Config.Recording.Encoder,
                    out string problem))
            {
                AddLog(LogLevel.Warning, "Could not start recording: " + problem, category: LogCategory.Media);
                ShowToast("Could not start recording: " + problem);
                return;
            }

            _recordingPath = path;
            IsRecording = true;
            string activeEncoder = recorder.ActiveEncoder;
            AddLog(
                LogLevel.Info,
                $"Recording the core picture to {path} ({Config.Recording.Fps} fps, quality {Config.Recording.Quality}, encoder {activeEncoder}).");
            ShowToast("Recording started.");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            AddLog(LogLevel.Error, "Could not start recording: " + exception.Message, category: LogCategory.Media);
            ShowToast("Could not start recording.");
        }
    }

    private bool CanToggleRecording()
    {
        return SupportsRecording;
    }

    /// <summary>Public command: starts or stops the core's input recording.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleInputRecording))]
    private async Task ToggleInputRecordingAsync()
    {
        ICoreInputRecording? input = _core.InputRecording;
        if (!IsRunning || input is null)
        {
            ShowToast("Input recording needs a core with the control channel.");
            return;
        }

        if (input.IsRecording)
        {
            string path = _inputRecordingPath;
            string snapshot = _inputRecordingSnapshot;
            input.StopRecording();
            _inputRecordingPath = string.Empty;
            _inputRecordingSnapshot = string.Empty;
            IsInputRecording = false;
            if (!string.IsNullOrEmpty(path)
                && !string.IsNullOrEmpty(snapshot)
                && InputRecordingDocument.TryLoad(path, out InputRecordingDocument? document, out _)
                && document is not null)
            {
                document.StateSnapshotName = snapshot;
                if (!document.Markers.Any(static marker => marker.Frame == 0))
                {
                    document.AddMarker(0, "Start state");
                }

                _ = document.TrySave(path, out _);
            }

            string message = string.IsNullOrEmpty(path)
                ? "Input recording stopped."
                : "Input recording saved: " + Path.GetFileName(path);
            AddLog(LogLevel.Info, message);
            ShowToast(message);
            return;
        }

        if (input.IsPlaying)
        {
            ShowToast("Stop the input replay before recording new input.");
            return;
        }

        if (IsPaused)
        {
            if (!TrySetTasPaused(false, out string resumeProblem))
            {
                AddLog(LogLevel.Warning, "Could not resume for input recording: " + resumeProblem, category: LogCategory.Input);
                ShowToast("Could not resume for input recording.");
                return;
            }

            _ = await WaitForCoreRunningAsync().ConfigureAwait(true);
        }

        string stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string snapshotName = "xgrid-input-" + stamp + "-" + Guid.NewGuid().ToString("N")[..4];
        SaveStateResult save = await SaveTasSnapshotAsync(snapshotName).ConfigureAwait(true);
        if (!save.Succeeded)
        {
            AddLog(LogLevel.Warning, "Could not save the input recording start state: " + save.Message, category: LogCategory.Input);
            ShowToast("Could not save the matching start state.");
            return;
        }

        _ = TryRegisterTasSnapshot(snapshotName, "Input recording " + stamp, out _);

        if (!TrySetTasPaused(true, out string pauseProblem))
        {
            AddLog(LogLevel.Warning, "Could not pause for input recording: " + pauseProblem, category: LogCategory.Input);
            ShowToast("Could not pause for input recording: " + pauseProblem);
            return;
        }

        _ = await WaitForCorePausedAsync().ConfigureAwait(true);
        SaveStateResult restore = await LoadTasSnapshotAsync(snapshotName).ConfigureAwait(true);
        if (!restore.Succeeded)
        {
            _ = TrySetTasPaused(false, out _);
            AddLog(LogLevel.Warning, "Could not restore the input recording start state: " + restore.Message, category: LogCategory.Input);
            ShowToast("Could not restore the matching start state.");
            return;
        }

        _ = TrySetTasPaused(true, out _);
        _ = await WaitForCorePausedAsync().ConfigureAwait(true);

        try
        {
            string directory = RecordingNaming.Directory(SettingsStore.ResolveDirectory());
            _ = Directory.CreateDirectory(directory);
            string path = RecordingNaming.NextInputPath(directory, DateTimeOffset.Now);
            if (!input.TryStartRecording(path, out string problem))
            {
                _ = TrySetTasPaused(false, out _);
                AddLog(LogLevel.Warning, "Could not start input recording: " + problem, category: LogCategory.Input);
                ShowToast("Could not start input recording: " + problem);
                return;
            }

            _inputRecordingPath = path;
            _inputRecordingSnapshot = snapshotName;
            _lastInputError = string.Empty;
            _inputFinishedReported = false;
            IsInputRecording = true;
            _ = TrySetTasPaused(false, out _);
            AddLog(
                LogLevel.Info,
                $"Recording the four-pad input stream to {path} from bound state '{snapshotName}'.");
            ShowToast("Input recording started from the bound state.");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or InvalidOperationException)
        {
            _ = TrySetTasPaused(false, out _);
            AddLog(LogLevel.Error, "Could not start input recording: " + exception.Message, category: LogCategory.Input);
            ShowToast("Could not start input recording.");
        }
    }

    /// <summary>Waits until the running core advances a frame after a resume.</summary>
    /// <returns>True when the guest frame counter moved.</returns>
    internal async Task<bool> WaitForCoreRunningAsync()
    {
        if (!_core.TryGetCoreStatistics(out CoreStatistics first))
        {
            await Task.Delay(100).ConfigureAwait(true);
            return true;
        }

        ulong initial = first.FrameCount;
        long deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(45).ConfigureAwait(true);
            if (_core.TryGetCoreStatistics(out CoreStatistics current) && current.FrameCount != initial)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> WaitForCorePausedAsync()
    {
        ulong lastFrame = ulong.MaxValue;
        int stable = 0;
        long deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            if (_core.TryGetCoreStatistics(out CoreStatistics stats))
            {
                if (stats.FrameCount == lastFrame)
                {
                    stable++;
                    if (stable >= 2)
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

    private bool CanToggleInputRecording()
    {
        return SupportsInputRecording;
    }

    /// <summary>Public command: starts or stops replaying a core input file.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleInputPlayback))]
    private async Task ToggleInputPlaybackAsync()
    {
        ICoreInputRecording? input = _core.InputRecording;
        if (!IsRunning || input is null)
        {
            ShowToast("Input replay needs a core with the control channel.");
            return;
        }

        if (input.IsPlaying)
        {
            input.StopPlayback();
            IsInputPlaying = false;
            _inputFinishedReported = false;
            AddLog(LogLevel.Info, "Input replay stopped; the live pads are active again.");
            ShowToast("Input replay stopped.");
            return;
        }

        if (input.IsRecording)
        {
            ShowToast("Stop the input recording before replaying it.");
            return;
        }

        string? path = await Dialogs.PickFileAsync(
            "Choose an input recording",
            FileDialogService.InputRecordingTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!IsRunning)
        {
            ShowToast("The emulator stopped before the replay could start.");
            return;
        }

        if (!InputRecordingFile.TryReadInfo(path, out InputRecordingInfo? info, out string problem))
        {
            AddLog(LogLevel.Warning, "Could not use the input recording: " + problem, category: LogCategory.Input);
            ShowToast("Could not use the input recording: " + problem);
            return;
        }

        if (_core.TryGetCoreStatistics(out CoreStatistics stats)
            && info!.TitleId != 0 && stats.TitleId != 0 && info.TitleId != stats.TitleId)
        {
            AddLog(
                LogLevel.Warning,
                $"The input recording belongs to title {info.TitleIdText}, but the running title is {stats.TitleId:X8}.");
        }

        string boundSnapshot = string.Empty;
        if (InputRecordingDocument.TryLoad(path, out InputRecordingDocument? document, out _)
            && document is not null
            && !string.IsNullOrWhiteSpace(document.StateSnapshotName))
        {
            boundSnapshot = document.StateSnapshotName;
            if (TryGetTasCoreIdentity(out string coreVersion, out string coreCommit)
                && document.DescribeIncompatibility(
                    coreVersion,
                    coreCommit,
                    CurrentTitleId,
                    stateHash: null,
                    requireBoundState: true) is { } mismatch)
            {
                AddLog(LogLevel.Warning, "Not replaying the input recording: " + mismatch + ".", category: LogCategory.Input);
                ShowToast("The input recording does not match this launch: " + mismatch);
                return;
            }
        }

        if (!string.IsNullOrEmpty(boundSnapshot))
        {
            if (!TrySetTasPaused(true, out string pauseProblem))
            {
                AddLog(LogLevel.Warning, "Could not pause before loading the bound state: " + pauseProblem, category: LogCategory.Input);
                ShowToast("Could not pause before loading the bound state.");
                return;
            }

            _ = await WaitForCorePausedAsync().ConfigureAwait(true);
            SaveStateResult load = await LoadTasSnapshotAsync(boundSnapshot).ConfigureAwait(true);
            if (!load.Succeeded)
            {
                _ = TrySetTasPaused(false, out _);
                AddLog(LogLevel.Warning, "Could not load the bound save state: " + load.Message, category: LogCategory.Input);
                ShowToast("Could not load the bound save state: " + load.Message);
                return;
            }

            _ = TrySetTasPaused(true, out _);
            _ = await WaitForCorePausedAsync().ConfigureAwait(true);
        }

        if (!input.TryStartPlayback(path, out problem))
        {
            if (!string.IsNullOrEmpty(boundSnapshot))
            {
                _ = TrySetTasPaused(false, out _);
            }

            AddLog(LogLevel.Warning, "Could not start input replay: " + problem);
            ShowToast("Could not start input replay: " + problem);
            return;
        }

        if (!string.IsNullOrEmpty(boundSnapshot))
        {
            _ = TrySetTasPaused(false, out _);
        }

        _lastInputError = string.Empty;
        _inputFinishedReported = false;
        IsInputPlaying = true;
        AddLog(
            LogLevel.Info,
            $"Replaying {info!.SampleCount:N0} input samples over {info.Duration.TotalSeconds:0.0} seconds from {Path.GetFileName(path)}"
            + (string.IsNullOrEmpty(boundSnapshot)
                ? ". Load the matching save state if you have not already."
                : $" from bound state '{boundSnapshot}'."));
        ShowToast("Input replay started.");
    }

    private bool CanToggleInputPlayback()
    {
        return SupportsInputRecording;
    }

    /// <summary>
    /// Loads user-supplied patch files that target the launched title. The
    /// writes are applied later, once the core reports the matching title and
    /// the guest has presented some frames.
    /// </summary>
    private void BeginTitlePatches(GameEntry? game, EmulatorSettings effective)
    {
        _pendingPatches = [];
        _pendingPatchTitleId = 0;
        _pendingPatchVersion = 0;
        _patchApplyState = 0;
        if (!effective.ApplyPatches || game is null)
        {
            return;
        }

        IReadOnlyList<TitlePatch> patches = _patchManager.LoadAll(out IReadOnlyList<string> errors);
        foreach (string error in errors)
        {
            AddLog(LogLevel.Warning, "Patch file: " + error, reportBug: false, category: LogCategory.Patches);
        }

        if (patches.Count == 0)
        {
            return;
        }

        _pendingPatches = patches;
        _pendingPatchTitleId = game.TitleId;
        _pendingPatchVersion = game.XbeVersion;
        _patchApplyState = 1;
        if (game.TitleId != 0)
        {
            IReadOnlyList<TitlePatch> matches = TitlePatchManager.SelectForTitle(
                patches,
                game.TitleId,
                game.XbeVersion);
            if (matches.Count == 0)
            {
                _pendingPatches = [];
                _patchApplyState = 0;
                AddLog(
                    LogLevel.Info,
                    $"No per-title patch matches title 0x{game.TitleId:X8}.",
                    reportBug: false);
                return;
            }

            _pendingPatches = matches;
            IReadOnlyList<TitlePatch> applicable = _patchManager.Applicable(matches, out _);
            AddLog(
                LogLevel.Info,
                $"{matches.Count} per-title patch(es) loaded for title 0x{game.TitleId:X8}; "
                + $"{applicable.Count} enabled and conflict-free.",
                reportBug: false);
        }
        else
        {
            AddLog(
                LogLevel.Info,
                "Per-title patch files loaded; waiting for the core to report the title id.");
        }
    }

    /// <summary>Applies pending patches once the running title matches.</summary>
    private void PollTitlePatches(CoreStatistics stats)
    {
        if (_patchApplyState != 1 || stats.FrameCount < 60)
        {
            return;
        }

        if (_pendingPatchTitleId == 0)
        {
            if (stats.TitleId == 0)
            {
                return;
            }

            IReadOnlyList<TitlePatch> matches = TitlePatchManager.SelectForTitle(
                _pendingPatches,
                stats.TitleId,
                _pendingPatchVersion);
            if (matches.Count == 0)
            {
                _patchApplyState = 3;
                AddLog(
                    LogLevel.Info,
                    $"No per-title patch matches title 0x{stats.TitleId:X8}.",
                    reportBug: false);
                return;
            }

            _pendingPatches = matches;
            _pendingPatchTitleId = stats.TitleId;
            AddLog(
                LogLevel.Info,
                $"{matches.Count} per-title patch(es) matched title 0x{stats.TitleId:X8}.");
        }

        if (stats.TitleId != _pendingPatchTitleId)
        {
            return;
        }

        ICoreMemory? memory = _core.Memory;
        if (memory is null)
        {
            _patchApplyState = 3;
            AddLog(
                LogLevel.Info,
                "Per-title patches need core guest-memory access; none were applied.",
                reportBug: false);
            return;
        }

        if (Interlocked.CompareExchange(ref _patchApplyState, 2, 1) != 1)
        {
            return;
        }

        IReadOnlyList<TitlePatch> applicable = _patchManager.Applicable(
            _pendingPatches,
            out IReadOnlyList<TitlePatch> skipped);
        foreach (TitlePatch patch in skipped)
        {
            if (patch.HasConflicts)
            {
                AddLog(
                    LogLevel.Warning,
                    $"Per-title patch '{patch.Name}' was skipped: "
                    + string.Join(" ", patch.Conflicts),
                    reportBug: false);
            }
        }

        if (applicable.Count == 0)
        {
            _patchApplyState = 3;
            AddLog(
                LogLevel.Info,
                "No enabled, conflict-free per-title patch remains for this title.",
                reportBug: false);
            return;
        }

        TitlePatch[] patches = [.. applicable];
        _ = Task.Run(() =>
        {
            int applied = 0;
            foreach (TitlePatch patch in patches)
            {
                bool succeeded = patch.Apply(memory, out string problem);
                Dispatcher.UIThread.Post(() =>
                {
                    if (succeeded)
                    {
                        AddLog(
                            LogLevel.Info,
                            $"Applied per-title patch '{patch.Name}' ({patch.WriteCount} write(s)).");
                    }
                    else
                    {
                        AddLog(
                            LogLevel.Error,
                            $"Per-title patch '{patch.Name}' failed: {problem}",
                            reportBug: false);
                    }
                });

                if (!succeeded)
                {
                    break;
                }

                applied++;
            }

            string summary = applied == 1
                ? "Applied 1 per-title patch."
                : $"Applied {applied} per-title patches.";
            if (skipped.Count > 0)
            {
                summary += $" Skipped {skipped.Count} disabled or conflicted patch(es).";
            }

            Dispatcher.UIThread.Post(() =>
            {
                _lastPatchApplySummary = summary;
                OnPropertyChanged(nameof(LastPatchApplySummary));
                if (applied > 0)
                {
                    ShowToast(summary);
                }
            });

            Interlocked.Exchange(ref _patchApplyState, 3);
        });
    }

    /// <summary>
    /// Samples the host once per second so the baseline stays current even while
    /// the Activity page is hidden; only the visible page formats the text. The
    /// sample is a host API read only; no console picture is involved.
    /// </summary>
    private void PollHostLoad()
    {
        _hostLoadTicks++;
        if (_hostLoadTicks < 10)
        {
            return;
        }

        _hostLoadTicks = 0;
        HostLoadSample? sample = _hostLoadSampler.Sample();
        if (!IsLogsPage || sample is not { } load)
        {
            return;
        }

        string text = load.Describe();
        if (!string.Equals(HostLoadText, text, StringComparison.Ordinal))
        {
            HostLoadText = text;
        }
    }

    /// <summary>
    /// Refreshes the Activity header immediately when its page opens. The
    /// periodic statistics and host-load paths skip work while the page is
    /// hidden, so navigation rebuilds the visible text from the latest snapshot.
    /// </summary>
    private void RefreshActivityHeader()
    {
        _hostLoadTicks = 10;
        PollHostLoad();
        if (_lastCoreStats is { } stats)
        {
            UpdateCoreStatisticsText(stats);
        }
    }

    /// <summary>
    /// Retries the statistics subscription until the core has opened its
    /// control channel. The port file appears only after machine startup, so
    /// the subscription sent from StartCore normally loses that race.
    /// </summary>
    private void RetryStatisticsSubscription()
    {
        if (!IsRunning || _statisticsSubscribed)
        {
            return;
        }

        if (++_statisticsSubscribeTicks < 10)
        {
            return;
        }

        _statisticsSubscribeTicks = 0;
        _statisticsSubscribed = _core.TrySubscribeStatistics(100);
    }

    /// <summary>Mirrors the running core's diagnostic counters into the shell.</summary>
    private void PollCoreStatistics()
    {
        if (IsRunning && _core.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats))
        {
            _lastTitleId = stats.TitleId;
            Memory.OnTitleReported(stats.TitleId);
            if (stats.TitleId != 0
                && CurrentGame is { } current
                && current.TitleId == stats.TitleId
                && _runningGame?.TitleId != stats.TitleId)
            {
                // A disc inserted into the running guest can launch a different
                // title. Follow the core-reported title so save-state metadata
                // uses that title's XBE version and disc path.
                _runningGame = current;
            }
            if (!_vulkanReadyRecorded
                && string.Equals(
                    _activeRenderer,
                    GraphicsSettings.RendererVulkan,
                    StringComparison.Ordinal))
            {
                /* The stats tick proves the Vulkan device opened and rendered. */
                _vulkanReadyRecorded = true;
                _rendererState = RendererState.Unknown;
                RendererStateStore.MarkVulkanReady();
            }

            PollTitlePatches(stats.ToCoreStatistics());
            _lastCoreStats = stats;
            if (IsLogsPage)
            {
                UpdateCoreStatisticsText(stats);
            }
        }
        else if (CoreStatsText.Length != 0
                 || CoreCacheText.Length != 0
                 || CoreAudioText.Length != 0
                 || CoreInputText.Length != 0
                 || _lastCoreStats is not null)
        {
            ClearCoreStatistics();
        }
    }

    /// <summary>
    /// Rebuilds the Activity header strings from one core snapshot. Only the
    /// visible Activity page needs these strings; diagnostics export formats
    /// the stored snapshot on demand.
    /// </summary>
    private void UpdateCoreStatisticsText(ExtendedCoreStatistics stats)
    {
        string text = CoreStatisticsText.FormatPrimary(stats);
        string cache = CoreStatisticsText.FormatCache(stats);
        string audio = CoreStatisticsText.FormatAudio(stats);
        string input = CoreStatisticsText.FormatInput(stats);
        if (!string.Equals(CoreStatsText, text, StringComparison.Ordinal))
        {
            CoreStatsText = text;
        }

        if (!string.Equals(CoreCacheText, cache, StringComparison.Ordinal))
        {
            CoreCacheText = cache;
        }

        if (!string.Equals(CoreAudioText, audio, StringComparison.Ordinal))
        {
            CoreAudioText = audio;
        }

        if (!string.Equals(CoreInputText, input, StringComparison.Ordinal))
        {
            CoreInputText = input;
        }
    }

    /// <summary>Drops the mirrored core statistics after a session ends.</summary>
    private void ClearCoreStatistics()
    {
        _lastCoreStats = null;
        CoreStatsText = string.Empty;
        CoreCacheText = string.Empty;
        CoreAudioText = string.Empty;
        CoreInputText = string.Empty;
    }

    /// <summary>Mirrors the core's recording state into the shell.</summary>
    private void PollRecording()
    {
        ICoreRecorder? recorder = _core.Recorder;
        bool recording = recorder?.IsRecording == true;
        if (IsRecording != recording)
        {
            IsRecording = recording;
            if (!recording)
            {
                string error = recorder?.Error ?? string.Empty;
                if (!string.IsNullOrEmpty(_recordingPath) && error.Length > 0)
                {
                    AddLog(LogLevel.Warning, "Recording stopped: " + error, reportBug: false, category: LogCategory.Media);
                }

                _recordingPath = string.Empty;
            }
        }
    }

    /// <summary>Mirrors the core's input recording and replay state into the shell.</summary>
    private void PollInputRecording()
    {
        ICoreInputRecording? input = _core.InputRecording;
        bool recording = input?.IsRecording == true;
        if (IsInputRecording != recording)
        {
            IsInputRecording = recording;
            if (!recording)
            {
                _inputRecordingPath = string.Empty;
            }
        }

        bool playing = input?.IsPlaying == true;
        if (IsInputPlaying != playing)
        {
            IsInputPlaying = playing;
            if (!playing)
            {
                _inputFinishedReported = false;
            }
        }

        if (input is null)
        {
            _lastInputError = string.Empty;
            return;
        }

        if (input.IsFinished && !_inputFinishedReported)
        {
            _inputFinishedReported = true;
            AddLog(
                LogLevel.Info,
                "Input replay reached the last sample and is holding the final input. Stop Input Replay to return to the live pads.");
            ShowToast("Input replay finished.");
        }

        string error = input.Error;
        if (!string.Equals(error, _lastInputError, StringComparison.Ordinal))
        {
            _lastInputError = error;
            if (!string.IsNullOrEmpty(error))
            {
                AddLog(
                    LogLevel.Warning,
                    "Input recording/replay stopped: " + error,
                    reportBug: false);
            }
        }
    }

    /// <summary>Raises the command and label notifications that depend on recording.</summary>
    private void NotifyRecordingState()
    {
        OnPropertyChanged(nameof(SupportsRecording));
        OnPropertyChanged(nameof(RecordingMenuText));
        OnPropertyChanged(nameof(RecordingButtonText));
        OnPropertyChanged(nameof(RecordingHint));
        ToggleRecordingCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsRecordingChanged(bool value)
    {
        _ = value;
        NotifyRecordingState();
    }

    /// <summary>Raises the command and label notifications that depend on input recording.</summary>
    private void NotifyInputRecordingState()
    {
        OnPropertyChanged(nameof(SupportsInputRecording));
        OnPropertyChanged(nameof(InputRecordMenuText));
        OnPropertyChanged(nameof(InputPlaybackMenuText));
        OnPropertyChanged(nameof(InputRecordHint));
        OnPropertyChanged(nameof(InputPlaybackHint));
        ToggleInputRecordingCommand.NotifyCanExecuteChanged();
        ToggleInputPlaybackCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsInputRecordingChanged(bool value)
    {
        _ = value;
        NotifyInputRecordingState();
    }

    partial void OnIsInputPlayingChanged(bool value)
    {
        _ = value;
        NotifyInputRecordingState();
    }

    /// <summary>Public command: opens the folder that holds recordings.</summary>
    [RelayCommand]
    private void OpenRecordingsFolder()
    {
        OpenFolder(RecordingNaming.Directory(SettingsStore.ResolveDirectory()), "recordings");
    }

    /// <summary>Public command: opens the per-title patch manager.</summary>
    [RelayCommand]
    private void OpenPatchManager()
    {
        NavigateTo(PageKind.Patches);
    }

    /// <summary>Public command: opens the save-state manager.</summary>
    [RelayCommand]
    private void OpenSaveStateManager()
    {
        NavigateTo(PageKind.SaveStates);
    }

    /// <summary>Public command: opens the folder that holds the save-state sidecar and previews.</summary>
    [RelayCommand]
    private void OpenSaveStatesFolder()
    {
        string directory = Path.Combine(SettingsStore.ResolveDirectory(), "xemu");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Error, "Could not create the save-state folder: " + exception.Message, category: LogCategory.SaveStates);
            ShowToast("Could not create the save-state folder.");
            return;
        }

        OpenFolder(directory, "save states");
    }

    /// <summary>Public command: opens the folder that holds per-title patch files.</summary>
    [RelayCommand]
    private void OpenPatchesFolder()
    {
        string directory = TitlePatchStore.Directory(SettingsStore.ResolveDirectory());
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Error, "Could not create the patches folder: " + exception.Message, category: LogCategory.Patches);
            ShowToast("Could not create the patches folder.");
            return;
        }

        OpenFolder(directory, "patches");
    }

    /// <summary>Public command: opens the folder that holds user-supplied community mods.</summary>
    [RelayCommand]
    private void OpenModsFolder()
    {
        string directory = Path.Combine(SettingsStore.ResolveDirectory(), "mods");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Error, "Could not create the mods folder: " + exception.Message, category: LogCategory.Patches);
            ShowToast("Could not create the mods folder.");
            return;
        }

        OpenFolder(directory, "community mods");
    }

    /// <summary>Public command: opens the optional signed patch catalog folder.</summary>
    [RelayCommand]
    private void OpenPatchCatalogFolder()
    {
        string directory = _patchCatalogManager.CatalogDirectory;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Error, "Could not create the patch catalog folder: " + exception.Message, category: LogCategory.Patches);
            ShowToast("Could not create the patch catalog folder.");
            return;
        }

        OpenFolder(directory, "patch catalog");
    }

    /// <summary>
    /// Public command: opens the folder that holds the shell's configuration
    /// (<c>settings.json</c> and the generated core configuration).
    /// </summary>
    [RelayCommand]
    private void OpenConfigFolder()
    {
        OpenFolder(SettingsStore.ResolveDirectory(), "configuration");
    }

    /// <summary>Public command: opens the folder that holds the screenshots.</summary>
    [RelayCommand]
    private void OpenScreenshotsFolder()
    {
        OpenFolder(ScreenshotNaming.Directory(SettingsStore.ResolveDirectory()), "screenshots");
    }

    /// <summary>Public command: opens the folder that holds game cover art.</summary>
    [RelayCommand]
    private void OpenCoversFolder()
    {
        string directory = string.IsNullOrWhiteSpace(Config.Covers.Directory)
            ? CoverDefaults.LocalDirectory
            : Config.Covers.Directory;
        OpenFolder(directory, "covers");
    }

    /// <summary>Public command: opens the Chihiro cover folder.</summary>
    [RelayCommand]
    private void OpenChihiroCoversFolder()
    {
        string directory = Config.Covers.ResolveChihiroDirectory();
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = CoverDefaults.LocalDirectory;
        }

        OpenFolder(directory, "Chihiro covers");
    }

    private void OpenFolder(string path, string description)
    {
        try
        {
            FolderLauncher.Open(path);
            AddLog(LogLevel.Info, "Opened the " + description + " folder: " + path);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            AddLog(LogLevel.Error, "Could not open the " + description + " folder: " + exception.Message);
            ShowToast("Could not open the folder.");
        }
    }

    /// <summary>
    /// Public command: closes the donation banner for this run. The banner
    /// returns on the next start unless a donation is confirmed.
    /// </summary>
    [RelayCommand]
    private void DismissDonationBanner()
    {
        if (_donationBannerDismissed || Config.HasDonated)
        {
            return;
        }

        _donationBannerDismissed = true;
        OnPropertyChanged(nameof(ShowDonationBanner));
    }

    /// <summary>Public command: opens the XGrid donation page in the browser.</summary>
    [RelayCommand]
    private async Task OpenDonationPageAsync()
    {
        try
        {
            Uri uri = DonationVerificationClient.CreateDonationPageUri(Config.DonationEmail);
            await Dialogs.OpenUriAsync(uri);
            DonationStatus = string.IsNullOrWhiteSpace(Config.DonationEmail)
                ? "After donating, click 'I already donated' and enter the email you used."
                : "After donating, click 'I already donated' to check your support.";
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception
                                              or FormatException)
        {
            AddLog(LogLevel.Warning, "Could not open the donation page: " + exception.Message);
            ShowToast("Could not open the donation page.");
        }
    }

    /// <summary>
    /// Public command: asks for the donation email and verifies whether the
    /// service has a completed donation for it.
    /// </summary>
    [RelayCommand]
    private async Task VerifyDonationAsync()
    {
        Window? window = _window;
        if (window is null)
        {
            ShowToast("The main window is not ready yet.");
            return;
        }

        string? email;
        try
        {
            email = await DonationEmailWindow
                .ShowAsync(window, Config.DonationEmail)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            AddLog(LogLevel.Warning, "Could not show the donation dialog: " + exception.Message);
            ShowToast("Could not open the donation dialog.");
            return;
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        Config.DonationEmail = email.Trim();
        Config.HasDonated = false;
        SaveDonationSettings();
        await RefreshDonationStatusAsync(showMessages: true).ConfigureAwait(true);
    }

    private async Task RefreshDonationStatusAsync(bool showMessages)
    {
        if (IsDonationCheckInProgress || Config.HasDonated)
        {
            return;
        }

        string email = Config.DonationEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        IsDonationCheckInProgress = true;
        if (showMessages)
        {
            DonationStatus = "Checking donation status...";
        }

        try
        {
            DonationVerificationResult result = await DonationVerificationClient
                .VerifyAsync(email)
                .ConfigureAwait(true);
            switch (result.Status)
            {
                case DonationVerificationStatus.Donated:
                    Config.HasDonated = true;
                    Config.DonationLastCheckedUtc = DateTime.UtcNow;
                    SaveDonationSettings();
                    DonationStatus = "Thank you for supporting XGrid!";
                    OnPropertyChanged(nameof(ShowDonationBanner));
                    AddLog(LogLevel.Info, "Donation confirmed for the saved email.");
                    ShowToast("Thank you for supporting XGrid!");
                    break;

                case DonationVerificationStatus.NotDonated:
                    Config.DonationLastCheckedUtc = DateTime.UtcNow;
                    SaveDonationSettings();
                    if (showMessages)
                    {
                        DonationStatus =
                            "No donation was found for that email yet. If you just donated, try again in a moment.";
                    }

                    break;

                case DonationVerificationStatus.Unavailable:
                    AddLog(
                        LogLevel.Warning,
                        "Donation verification is unavailable: " + result.Reason + ".");
                    if (showMessages)
                    {
                        DonationStatus = DescribeDonationFailure(result.Reason);
                    }

                    break;

                default:
                    if (showMessages)
                    {
                        DonationStatus = "Could not check donation status. Please try again later.";
                    }

                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            AddLog(LogLevel.Warning, "Unexpected donation verification failure: " + exception.Message);
            if (showMessages)
            {
                DonationStatus = "Could not check donation status. Please try again later.";
            }
        }
        finally
        {
            IsDonationCheckInProgress = false;
        }
    }

    /// <summary>Describes an unavailable donation verification result for the settings UI.</summary>
    /// <param name="reason">The service failure reason.</param>
    /// <returns>A user-facing description.</returns>
    internal static string DescribeDonationFailure(DonationVerificationUnavailableReason reason)
    {
        if (reason == DonationVerificationUnavailableReason.ApplicationNotRegistered)
        {
            return "Donation checks are not available for XGrid yet. Every feature stays free; please try again later.";
        }

        if (reason == DonationVerificationUnavailableReason.AuthenticationRejected)
        {
            return "The donation service rejected this copy of XGrid's credentials. Please report this so it can be fixed.";
        }

        if (reason == DonationVerificationUnavailableReason.ConnectionFailed)
        {
            return "Could not reach the donation service. Check your internet connection and try again.";
        }

        if (reason == DonationVerificationUnavailableReason.InvalidResponse)
        {
            return "The donation service returned an unexpected response. Please try again later.";
        }

        return "The donation service is temporarily unavailable. Please try again later.";
    }

    private void SaveDonationSettings()
    {
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the donation status: " + exception.Message);
        }
    }

    /// <summary>
    /// Starts the session the command line asked for: the requested disc, or
    /// the dashboard when only <c>--autostart</c> was given.
    /// </summary>
    public void StartFromCommandLine()
    {
        if (_launchOptions.DiscPath is { Length: > 0 } path)
        {
            GameEntry? entry = CreateGameEntry(path);
            if (entry is null)
            {
                AddLog(LogLevel.Error, "The disc image could not be read: " + path, category: LogCategory.Media);
                ShowToast("The disc image could not be read.");
                return;
            }

            StartGame(entry);
            return;
        }

        TogglePowerCommand.Execute(null);
    }

    /// <summary>Gets a value indicating whether the session has a usable BIOS image.</summary>
    private bool IsBiosReadyForSession => _launchOptions.BiosPath is { Length: > 0 } path
        ? File.Exists(path)
        : Config.IsBiosReady;

    /// <summary>
    /// Public command: hosts or joins a lobby room for the selected title and
    /// launches it with either the System Link Ethernet bridge or the Chihiro
    /// cabinet-link TCP relay attached.
    /// </summary>
    [RelayCommand]
    private async Task OpenNetplayAsync()
    {
        if (IsRunning)
        {
            ShowToast("Stop the game before starting network play.");
            return;
        }

        GameEntry? game = Library.SelectedGame?.Game;
        if (game is null)
        {
            ShowToast("Select a game in the Library first.");
            NavigateTo(PageKind.Library);
            return;
        }

        NetplayKind kind = game.IsChihiro
            ? NetplayKind.ChihiroCabinetLink
            : NetplayKind.XboxSystemLink;

        if (!game.IsLaunchable)
        {
            ShowToast("Loose XBE files must be run from a game folder with default.xbe or wrapped in an ISO, CHD, CCI or ZAR image.");
            return;
        }

        Library.ResolveLibraryIdentity(game);
        CoreFeatureSet features = CoreFeatureSet.Resolve(ResolveEffectiveSettings(game, consumeRestartRenderer: false));
        if (kind == NetplayKind.XboxSystemLink && !features.SupportsSystemLinkTunnel)
        {
            ShowToast("The selected core does not support System Link network play. Select the primary core.");
            return;
        }

        if (!features.IsSecondaryCore && !IsBiosReadyForSession)
        {
            ShowToast("Choose a BIOS image first.");
            NavigateTo(PageKind.Settings);
            return;
        }

        if (_window is null)
        {
            ShowToast("The window is not ready yet.");
            return;
        }

        NetplaySettings settings = Config.Netplay.Clone();
        settings.Normalize();
        bool insigniaConfigured = string.Equals(
            Config.Network.Profile,
            NetworkSettings.ProfileInsignia,
            StringComparison.Ordinal);
        NetplayLaunchSetup? setup;
        try
        {
            setup = await NetplayWindow
                .ShowAsync(_window, game, settings, kind, insigniaConfigured)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            AddLog(LogLevel.Error, "Could not open Network Play: " + exception.Message, category: LogCategory.Network);
            ShowToast("Could not open Network Play: " + exception.Message);
            return;
        }

        if (setup is null)
        {
            return;
        }

        ApplyNetplaySettings(setup);
        if (setup.Kind == NetplayKind.ChihiroCabinetLink)
        {
            ChihiroLinkSession link;
            try
            {
                link = new ChihiroLinkSession(setup.Room, setup.Room.IsHost, LogNetplay);
                link.Start();
            }
            catch (Exception exception) when (exception is InvalidOperationException
                                                  or System.Net.Sockets.SocketException
                                                  or ArgumentException)
            {
                _ = LobbyRoomCloser.CloseHostedRoomAsync(setup.Room);
                AddLog(LogLevel.Error, "The cabinet link could not start: " + exception.Message);
                ShowToast("The cabinet link could not start: " + exception.Message);
                return;
            }

            _chihiroLink = link;
            IsNetplayActive = true;
            NetplayStatusText = link.StatusText;
            AddLog(
                LogLevel.Info,
                (setup.Room.IsHost ? "Hosting" : "Joined") + " cabinet-link room "
                + setup.Room.JoinCode + " for " + game.Title + ".");
            StartGame(game);
            if (!IsRunning)
            {
                EndNetplay();
            }

            return;
        }

        NetplaySession session;
        try
        {
            session = new NetplaySession(setup.Room, setup.Mode, LogNetplay);
            session.Start();
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.Net.Sockets.SocketException
                                              or ArgumentException)
        {
            _ = LobbyRoomCloser.CloseHostedRoomAsync(setup.Room);
            AddLog(LogLevel.Error, "Network play could not start: " + exception.Message, category: LogCategory.Network);
            ShowToast("Network play could not start: " + exception.Message);
            return;
        }

        _netplay = session;
        IsNetplayActive = true;
        NetplayStatusText = session.StatusText;
        AddLog(
            LogLevel.Info,
            (setup.Room.IsHost ? "Hosting" : "Joined") + " network-play room "
            + setup.Room.JoinCode + " for " + game.Title + ".");
        StartGame(game);
        if (!IsRunning)
        {
            EndNetplay();
        }
    }

    /// <summary>Updates the playlist context shown in the game view.</summary>
    /// <param name="playlist">Running playlist, or null for a single disc.</param>
    /// <param name="index">Zero-based current disc index.</param>
    private void SetPlaylistContext(GameEntry? playlist, int index)
    {
        _playlistEntry = playlist is { Format: GameFormat.M3u, DiscCount: > 0 }
            ? playlist
            : null;
        _playlistDiscIndex = _playlistEntry is { } current
            ? Math.Clamp(index, 0, current.DiscCount - 1)
            : 0;
        _playlistPromptedDiscIndex = -1;
        OnPropertyChanged(nameof(IsPlaylistRunning));
        OnPropertyChanged(nameof(PlaylistDiscText));
        NotifyNextDiscState();
    }

    private void NotifyNextDiscState()
    {
        OnPropertyChanged(nameof(CanAdvanceDisc));
        NextDiscCommand.NotifyCanExecuteChanged();
    }

    private static int FindDisc(GameEntry playlist, string path)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        IReadOnlyList<string> discs = playlist.Discs;
        for (int index = 0; index < discs.Count; index++)
        {
            if (string.Equals(discs[index], path, comparison))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Public command: starts a specific disc entry (or the configured disc).</summary>
    [RelayCommand]
    private void StartGame(GameEntry? game)
    {
        StartGame(game, null, 0, continuation: false);
    }

    /// <summary>Starts a game or disc, optionally after a disc-swap core restart.</summary>
    private void StartGame(GameEntry? game, string? discPathOverride, int playlistIndex, bool continuation)
    {
        bool restarting = discPathOverride is not null;
        bool playlistContinuation = restarting && continuation;
        string? launchDiscPath = discPathOverride ?? game?.LaunchPath;
        if (!restarting)
        {
            if (_bootStateArmed)
            {
                _bootStateArmed = false;
                _bootStateFound = false;
                _bootStateAttempts = 0;
            }
            else
            {
                ClearBootState();
            }
        }

        if (!restarting && game is null && _launchOptions.DiscPath is { Length: > 0 } requested)
        {
            game = CreateGameEntry(requested);
            if (game is null)
            {
                AddLog(LogLevel.Error, "The disc image could not be read: " + requested, category: LogCategory.Media);
                ShowToast("The disc image could not be read.");
                return;
            }
            launchDiscPath = game.LaunchPath;
        }

        if (_stopRequested)
        {
            ShowToast("The console is still stopping.");
            return;
        }

        if (game is not null && !game.IsLaunchable)
        {
            ShowToast("Loose XBE files must be run from a game folder with default.xbe or wrapped in an ISO, CHD, CCI or ZAR image.");
            return;
        }

        if (_core.IsRunning)
        {
            if (restarting)
            {
                ShowToast("The console is still stopping.");
                return;
            }

            // Choosing the running title again returns to its picture instead
            // of treating it as a disc swap.
            if (game is not null
                && CurrentGame is not null
                && string.Equals(game.Path, CurrentGame.Path, StringComparison.OrdinalIgnoreCase))
            {
                ShowRunningGameCommand.Execute(null);
                return;
            }

            // Clicking another game in the Library is a disc swap, not a launch.
            if (game is not null)
            {
                string discPath = launchDiscPath ?? game.LaunchPath;
                if (_discs?.IsSupported == true)
                {
                    if (InsertDisc(discPath))
                    {
                        SetPlaylistContext(game, 0);
                    }

                    return;
                }

                _ = RequestRestart(game, discPath, 0, continuation: false);
                return;
            }

            ShowToast("Power off the console before changing discs.");
            return;
        }

        // Validate the firmware and storage before touching the session:
        // a missing required file must not start the core or half-enter the
        // game view.
        EmulatorSettings effective = ResolveEffectiveSettings(game, consumeRestartRenderer: false);
        string workingDirectory = Path.Combine(SettingsStore.ResolveDirectory(), "xemu");
        string? problem = XemuLaunchPlan.DescribeProblem(
            effective,
            launchDiscPath,
            workingDirectory,
            game?.ForceChihiro == true);
        if (problem is not null)
        {
            if (playlistContinuation)
            {
                Library.CompletePlaySession();
                History.CompleteSession(faulted: false);
            }

            AddLog(LogLevel.Warning, "Power-on refused: " + problem, reportBug: false);
            StatusText = "Idle";
            StatusDetail = problem;
            ShowToast(problem);
            NavigateTo(PageKind.Settings);
            return;
        }

        try
        {
            CurrentGame = game;
            _runningGame = game;
            _coreDiagnostics = null;
            _diagnosticsPollTicks = 0;
            _diagnosticsPollAttempts = 0;
            StartCore(game, launchDiscPath);
            SetPlaylistContext(game, playlistContinuation ? playlistIndex : 0);
            if (game is not null && !playlistContinuation)
            {
                RememberRecentGame(game);
                Library.RecordLaunch(game);
                History.BeginSession(game);
            }

            OnPropertyChanged(nameof(CurrentGameTitle));
            OnPropertyChanged(nameof(CurrentGameFormat));
            OnPropertyChanged(nameof(GameDetail));
            IsRunning = true;
            Memory.OnSessionStarted();
            StatusText = "Running";
            StatusDetail = playlistContinuation
                ? (game?.Title ?? "Xbox dashboard") + " - " + PlaylistDiscText
                : game?.Title ?? "Xbox dashboard";
            AddLog(LogLevel.Info, restarting
                ? "Restarted the core with " + Path.GetFileName(launchDiscPath ?? string.Empty) + "."
                : game is null
                    ? "Powering on the console."
                    : "Launching " + game.Title + ".");

            // The core owns its own top-level game window, so the shell keeps
            // the library the user launched from visible.
            _sessionResume = null;
            _sessionDeleteAfterResume = false;
            _sessionDeleteQueue.Clear();
            _sessionSnapshotName = ReadSessionSnapshotName();
            if (!restarting
                && _bootStateName is null
                && SessionPolicy.ShouldResumeAfterStart(
                    Config,
                    hasGame: game is not null,
                    saveStatesSupported: _saveStates?.IsSupported == true))
            {
                _sessionResume = new SessionResumeTracker(
                    MaxSessionLoadAttempts,
                    SessionResumeDelayMs,
                    _sessionSnapshotName);
                _sessionResume.Begin(Environment.TickCount64);
                AddLog(LogLevel.Info, "Will resume the saved session when the core is ready.");
            }
            else if (!restarting && Config.ResumeStateOnStart && game is null && _saveStates?.IsSupported != true)
            {
                AddLog(LogLevel.Info, "Resume needs core save-state controls; starting a fresh dashboard.");
            }

            StartSessionAutoSave();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException
                                              or UnauthorizedAccessException or ArgumentException
                                              or XemuConfigurationException)
        {
            IsRunning = false;
            Memory.OnSessionEnded();
            _playback?.Reset();
            _playback = null;
            IsPaused = false;
            _discs = null;
            OnPropertyChanged(nameof(HasPlayback));
            OnPropertyChanged(nameof(HasDiscChange));
            OnPropertyChanged(nameof(NextDiscHint));
            OnPropertyChanged(nameof(OpenDiscHint));
            OnPropertyChanged(nameof(EjectDiscHint));
            EjectDiscCommand.NotifyCanExecuteChanged();
            if (playlistContinuation)
            {
                Library.CompletePlaySession();
                History.CompleteSession(faulted: false);
            }

            StatusText = "Idle";
            StatusDetail = "Power-on failed";
            bool configuration = exception is XemuConfigurationException;
            AddLog(
                configuration ? LogLevel.Warning : LogLevel.Error,
                "Power-on failed: " + exception.Message,
                reportBug: !configuration);
            ShowToast("Power-on failed: " + exception.Message);
            if (configuration)
            {
                NavigateTo(PageKind.Settings);
            }
        }
    }

    /// <summary>Stops the console and shows the library while it shuts down.</summary>
    public void StopSessionAndShowLibrary()
    {
        if (!IsRunning)
        {
            NavigateTo(PageKind.Library);
            return;
        }

        StopSessionCommand.Execute(null);
        NavigateTo(PageKind.Library);
    }

    /// <summary>Retries a stop that was deferred until the save-state channel was idle.</summary>
    private void ResumeDeferredStop()
    {
        if (!_stopWhenSaveStateIdle || _saveStates is { IsBusy: true })
        {
            return;
        }

        _stopWhenSaveStateIdle = false;
        StopSession();
    }

    /// <summary>Public command: stops the running console.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopSession()
    {
        if (!IsRunning || _stopRequested)
        {
            return;
        }

        SaveStateRunner? busyRunner = _saveStates;
        if (busyRunner is { IsBusy: true }
            && !(busyRunner.IsSession && busyRunner.Operation == XemuSaveStateOperation.Save))
        {
            // A refresh, load or delete owns the one-at-a-time save-state
            // channel. Defer the stop until it finishes instead of silently
            // skipping the session snapshot the user asked for.
            _stopWhenSaveStateIdle = true;
            StatusText = "Waiting";
            StatusDetail = "Waiting for the current save-state operation before power off...";
            OnPropertyChanged(nameof(RunStateLabel));
            AddLog(LogLevel.Info,
                "Waiting for the current save-state operation before power off...",
                reportBug: false);
            return;
        }

        _stopRequested = true;
        Memory.OnSessionEnded();
        _sessionAutoSave?.Stop();
        OnPropertyChanged(nameof(RunStateLabel));
        NotifyNextDiscState();

        if (SessionPolicy.ShouldSaveBeforeStop(
                Config,
                saveStatesSupported: _saveStates?.IsSupported == true,
                isRunning: IsRunning))
        {
            SaveStateRunner? runner = _saveStates;
            string problem = "The save-state service is not available.";
            if (runner is not null
                && runner.IsBusy
                && runner.IsSession
                && runner.Operation == XemuSaveStateOperation.Save)
            {
                // An automatic save is already in flight. Waiting for it keeps
                // the stop from throwing away a snapshot that is about to land.
                _sessionSavePending = true;
                _sessionAutoSavePending = false;
                StatusText = "Saving state";
                StatusDetail = "Waiting for the automatic session save before power off...";
                OnPropertyChanged(nameof(RunStateLabel));
                AddLog(LogLevel.Info, "Waiting for the automatic session save before power off...");
                return;
            }

            if (runner is not null
                && runner.TrySaveSession(NextSessionSnapshotName(runner), out problem))
            {
                _sessionSavePending = true;
                StatusText = "Saving state";
                StatusDetail = "Saving the console state before power off...";
                OnPropertyChanged(nameof(RunStateLabel));
                AddLog(LogLevel.Info, "Saving the session state before power off...");
                return;
            }

            AddLog(
                LogLevel.Warning,
                "Could not save the session state: " + problem,
                reportBug: false);
        }
        else if (Config.SaveStateOnExit && _saveStates?.IsSupported != true)
        {
            AddLog(
                LogLevel.Info,
                "Save-on-exit needs core save-state controls; powering off without a snapshot.");
        }

        FinishInputTools();
        AddLog(LogLevel.Info, "Stopping the console.");
        _core.Stop();
        StatusText = "Stopping";
        OnPropertyChanged(nameof(RunStateLabel));
    }

    /// <summary>
    /// Finalizes an active input recording and drops a replay before the
    /// machine stops, so the recording file is complete even if the shell
    /// stays open.
    /// </summary>
    private void FinishInputTools()
    {
        ICoreInputRecording? input = _core.InputRecording;
        if (input?.IsRecording == true)
        {
            input.StopRecording();
            IsInputRecording = false;
            _inputRecordingPath = string.Empty;
            string error = input.Error;
            if (string.IsNullOrEmpty(error))
            {
                AddLog(LogLevel.Info, "Input recording finalized before power off.");
            }
            else
            {
                AddLog(LogLevel.Warning, "Input recording stopped: " + error, reportBug: false);
            }
        }

        if (input?.IsPlaying == true)
        {
            input.StopPlayback();
            IsInputPlaying = false;
            _inputFinishedReported = false;
        }

        Tas.OnSessionEnded();
    }

    /// <summary>Public command: stays on the home page.</summary>
    [RelayCommand]
    private void OpenSettings()
    {
        NavigateTo(PageKind.Settings);
    }

    /// <summary>Public command: saves the machine to the selected slot (F6).</summary>
    [RelayCommand]
    private void QuickSave()
    {
        SaveStateToSlot(SelectedSaveSlot);
    }

    /// <summary>Public command: restores the selected slot (F7).</summary>
    [RelayCommand]
    private void QuickLoad()
    {
        LoadStateFromSlot(SelectedSaveSlot);
    }

    /// <summary>Saves the machine to one quick slot and selects it for F6/F7.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void SaveStateToSlot(int slot)
    {
        uint titleId = CurrentTitleId;
        BeginSaveState(slot, (runner, number, out problem) =>
            runner.TrySave(number, titleId, out problem));
    }

    /// <summary>Restores one quick slot and selects it for F6/F7.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void LoadStateFromSlot(int slot)
    {
        SaveStateRunner? runner = _saveStates;
        if (runner is not null && SaveStateRunner.IsValidSlot(slot))
        {
            string name = ResolveQuickSlotName(runner, slot);
            if (TryDescribeStateMismatch(name, out string mismatch))
            {
                AddLog(LogLevel.Warning, "Save state not loaded: " + mismatch, reportBug: false, category: LogCategory.SaveStates);
                ShowToast("The save state does not match this launch: " + mismatch);
                return;
            }

            BeginSaveState(slot, (candidate, _, out problem) =>
                candidate.TryLoadNamed(name, out problem));
            return;
        }

        BeginSaveState(slot, (candidate, number, out problem) =>
            candidate.TryLoad(number, CurrentTitleId, out problem));
    }

    /// <summary>Deletes the state in one quick slot.</summary>
    /// <param name="slot">Slot number, 1 to 4.</param>
    public void DeleteStateInSlot(int slot)
    {
        SaveStateRunner? runner = _saveStates;
        if (runner is not null && SaveStateRunner.IsValidSlot(slot))
        {
            string name = ResolveQuickSlotName(runner, slot);
            BeginSaveState(slot, (candidate, _, out problem) =>
                candidate.TryDeleteNamed(name, out problem));
            return;
        }

        BeginSaveState(slot, (candidate, number, out problem) =>
            candidate.TryDelete(number, CurrentTitleId, out problem));
    }

    private string ResolveQuickSlotName(SaveStateRunner runner, int slot)
    {
        uint titleId = CurrentTitleId;
        if (titleId != 0)
        {
            string titleName = SaveStateSlotNames.ForTitle(titleId, slot);
            if (FindSaveStateMetadata(titleName) is not null)
            {
                // The sidecar is written before the refresh lists the new
                // snapshot, so it is the faster and safer per-title signal.
                return titleName;
            }
        }

        return runner.ResolveSlotName(slot, titleId);
    }

    /// <summary>
    /// Queues an explicit managed snapshot load after validating its sidecar.
    /// </summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="problem">Receives the refusal reason.</param>
    /// <returns>True when the core accepted the load.</returns>
    public bool TryLoadSaveState(string snapshotName, out string problem)
    {
        if (!IsRunning)
        {
            problem = "Power on the console before loading a save state.";
            return false;
        }

        // A manual load supersedes the automatic resume that would otherwise
        // arrive after the boot delay and overwrite the user's choice.
        CancelPendingSessionResume();

        SaveStateRunner? runner = _saveStates;
        if (runner is null || !runner.IsSupported)
        {
            problem = "Save states need the core control channel.";
            return false;
        }

        if (TryDescribeStateMismatch(snapshotName, out string mismatch))
        {
            problem = mismatch;
            return false;
        }

        if (runner.IsBusy)
        {
            problem = "The emulator is still working on the previous save state.";
            return false;
        }

        if (!runner.TryLoadNamed(snapshotName, out problem))
        {
            return false;
        }

        AddLog(LogLevel.Info, "Loading save state '" + SaveStateSlotNames.Describe(snapshotName) + "'...", category: LogCategory.SaveStates);
        StatusDetail = "Loading save state...";
        return true;
    }

    /// <summary>Gets the stored metadata for a snapshot, or null for a legacy state.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    public SaveStateEntry? FindSaveStateMetadata(string snapshotName)
    {
        _ = _slotStateStore.TryLoad(out SaveStateCatalog catalog, out _);
        return catalog.Find(snapshotName);
    }

    /// <summary>Gets the managed entries in the save-state sidecar.</summary>
    /// <param name="problem">Receives a sidecar warning, or an empty string.</param>
    public IReadOnlyList<SaveStateEntry> ReadSaveStateEntries(out string problem)
    {
        _ = _slotStateStore.TryLoad(out SaveStateCatalog catalog, out problem);
        return catalog.Items;
    }

    /// <summary>Gets the snapshots and sizes the running core reported, or an empty list.</summary>
    public IReadOnlyList<SaveStateSnapshot> ReadSaveStateSnapshots()
    {
        return _saveStates?.Snapshots ?? [];
    }

    /// <summary>Explains why a managed state cannot be loaded by the current launch.</summary>
    /// <param name="entry">State metadata.</param>
    /// <returns>The mismatch, or null when compatible.</returns>
    public string? DescribeSaveStateMismatch(SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.DescribeIncompatibility(
            _activeCoreVersion,
            _activeCoreBuild,
            CurrentTitleId,
            SaveStateStoreFingerprint.Compute(_activeSnapshotStorePath),
            _activeSnapshotStorePath,
            xbeVersion: CurrentXbeVersion,
            coreId: _activeCoreId);
    }

    /// <summary>Finds the library title a managed save state belongs to.</summary>
    /// <param name="entry">State metadata.</param>
    /// <returns>The matching library title, or null.</returns>
    public GameEntry? FindGameForSaveState(SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Library.FindGameForSaveState(entry);
    }

    /// <summary>Renames the user label of a managed save state.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="label">New label.</param>
    /// <param name="problem">Receives the failure reason.</param>
    public bool RenameSaveState(string snapshotName, string label, out string problem)
    {
        bool saved = _slotStateStore.TryRename(snapshotName, label, out problem);
        if (saved)
        {
            AddLog(LogLevel.Info, "Renamed save state '" + snapshotName + "' to '" + label + "'.", category: LogCategory.SaveStates);
            SaveStates.RefreshSaveStates();
        }

        return saved;
    }

    /// <summary>Deletes a managed state and queues the snapshot removal.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="problem">Receives the refusal reason.</param>
    /// <returns>True when the core accepted the delete.</returns>
    public bool TryDeleteSaveState(string snapshotName, out string problem)
    {
        SaveStateRunner? runner = _saveStates;
        if (runner is null || !runner.IsSupported)
        {
            problem = "Save states need the core control channel.";
            return false;
        }

        if (runner.IsBusy)
        {
            problem = "The emulator is still working on the previous save state.";
            return false;
        }

        if (!ContainsSnapshot(runner.Names, snapshotName))
        {
            // The store no longer has it; drop a stale sidecar record instead
            // of sending a delete that can only fail.
            _slotStateStore.Remove(snapshotName);
            _slotPreviews.Delete(snapshotName);
            AddLog(
                LogLevel.Info,
                "Removed the stale save-state record '" + SaveStateSlotNames.Describe(snapshotName) + "'.",
                reportBug: false);
            if (SaveStates.IsActive)
            {
                SaveStates.RefreshSaveStates();
            }

            problem = string.Empty;
            return true;
        }

        if (!runner.TryDeleteNamed(snapshotName, out problem))
        {
            return false;
        }

        AddLog(LogLevel.Info, "Deleting save state '" + SaveStateSlotNames.Describe(snapshotName) + "'...", category: LogCategory.SaveStates);
        return true;
    }

    /// <summary>
    /// Starts a title and restores one managed save state after the guest's
    /// early boot. The sidecar is validated again once the core reports its
    /// build and store.
    /// </summary>
    /// <param name="game">Title to boot.</param>
    /// <param name="entry">State to restore.</param>
    public void BootWithSaveState(GameEntry game, SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(entry);
        if (IsRunning)
        {
            ShowToast("Power off the console before booting a saved state.");
            return;
        }

        if (SaveStateBootPolicy.DescribeMismatch(game, entry) is { } mismatch)
        {
            ShowToast("That save state cannot boot here: " + mismatch);
            return;
        }

        _bootStateName = entry.SnapshotName;
        _bootStateMetadata = entry;
        _bootStateNotBefore = Environment.TickCount64 + SessionResumeDelayMs;
        _bootStateAttempts = 0;
        _bootStateFound = false;
        _bootStateArmed = true;
        AddLog(
            LogLevel.Info,
            $"Booting {game.Title} with save state '{entry.DisplayLabel}'...");
        StartGame(game);
        if (!IsRunning)
        {
            ClearBootState();
        }
    }

    /// <summary>Navigates to the save-state manager, optionally selecting a title.</summary>
    /// <param name="game">Title to select, or null for the newest group.</param>
    public void ShowSaveStates(GameEntry? game)
    {
        SaveStates.FilterTo(game);
        NavigateTo(PageKind.SaveStates);
    }

    /// <summary>Navigates to the patch manager, optionally selecting a title.</summary>
    /// <param name="game">Title to select, or null for the first group.</param>
    public void ShowPatches(GameEntry? game)
    {
        Patches.FilterTo(game);
        NavigateTo(PageKind.Patches);
    }

    /// <summary>Navigates to the memory workbench, loading a title's cheats when off.</summary>
    /// <param name="game">Title to load, or null for the running title.</param>
    public void ShowMemoryWorkbench(GameEntry? game)
    {
        Memory.FilterTo(game);
        NavigateTo(PageKind.Memory);
    }

    /// <summary>Asks the user to confirm a guest-memory write.</summary>
    /// <param name="headline">Short question.</param>
    /// <param name="message">Consequence text.</param>
    /// <param name="confirmText">Confirm button label.</param>
    /// <returns>True when the user confirmed.</returns>
    internal Task<bool> ConfirmMemoryWriteAsync(
        string headline,
        string message,
        string confirmText)
    {
        Window? owner = Dialogs.Window;
        if (owner is null)
        {
            return Task.FromResult(false);
        }

        return ConfirmWindow.ShowAsync(
            owner,
            headline,
            message,
            confirmText,
            "This writes guest RAM through the core. A wrong address or byte can crash or corrupt the running title.");
    }

    /// <summary>Creates and opens the folder that holds per-title cheat files.</summary>
    /// <returns>A task that launches the platform file manager.</returns>
    internal async Task OpenMemoryCheatsFolderAsync()
    {
        string directory = MemoryCheatStore.Directory(MemoryDataDirectory);
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(
                LogLevel.Error,
                "Could not create the cheats folder: " + exception.Message,
                category: LogCategory.Memory);
            ShowToast("Could not create the cheats folder.");
            return;
        }

        await Dialogs.OpenFolderAsync(directory).ConfigureAwait(true);
    }

    /// <summary>Creates and opens the folder that holds per-title trainer files.</summary>
    /// <returns>A task that launches the platform file manager.</returns>
    internal async Task OpenMemoryTrainersFolderAsync()
    {
        uint titleId = CurrentTitleId;
        var catalog = new TrainerCatalog(MemoryDataDirectory);
        string directory = titleId != 0
            ? catalog.TitleDirectory(titleId)
            : catalog.RootDirectory;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(
                LogLevel.Error,
                "Could not create the trainers folder: " + exception.Message,
                category: LogCategory.Memory);
            ShowToast("Could not create the trainers folder.");
            return;
        }

        await Dialogs.OpenFolderAsync(directory).ConfigureAwait(true);
    }

    /// <summary>Creates and opens the folder that holds a title's texture packs.</summary>
    /// <param name="titleId">XBE certificate title id, or 0 for the root folder.</param>
    /// <returns>A task that launches the platform file manager.</returns>
    internal async Task OpenTexturePacksFolderAsync(uint titleId)
    {
        var catalog = new TexturePackCatalog(MemoryDataDirectory);
        string directory = titleId != 0
            ? catalog.TitleDirectory(titleId)
            : catalog.RootDirectory;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(
                LogLevel.Error,
                "Could not create the texture packs folder: " + exception.Message,
                category: LogCategory.Display);
            ShowToast("Could not create the texture packs folder.");
            return;
        }

        await Dialogs.OpenFolderAsync(directory).ConfigureAwait(true);
    }

    /// <summary>Creates and opens the folder that receives dumped guest textures.</summary>
    /// <param name="titleId">XBE certificate title id, or 0 for the root folder.</param>
    /// <returns>A task that launches the platform file manager.</returns>
    internal async Task OpenTextureDumpsFolderAsync(uint titleId)
    {
        var catalog = new TexturePackCatalog(MemoryDataDirectory);
        string directory = titleId != 0
            ? catalog.DumpDirectory(titleId)
            : Path.Combine(MemoryDataDirectory, "texture-dumps");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(
                LogLevel.Error,
                "Could not create the texture dumps folder: " + exception.Message,
                category: LogCategory.Display);
            ShowToast("Could not create the texture dumps folder.");
            return;
        }

        await Dialogs.OpenFolderAsync(directory).ConfigureAwait(true);
    }

    /// <summary>Applies the enabled, conflict-free patches to the running title.</summary>
    /// <param name="problem">Receives the refusal reason.</param>
    /// <returns>True when every applicable write succeeded.</returns>
    public bool TryApplyPatchesNow(out string problem)
    {
        problem = string.Empty;
        if (!IsRunning)
        {
            problem = "Power on the console before applying patches.";
            return false;
        }

        ICoreMemory? memory = _core.Memory;
        if (memory is null)
        {
            problem = "Per-title patches need core guest-memory access.";
            return false;
        }

        IReadOnlyList<TitlePatch> patches = _patchManager.LoadAll(out IReadOnlyList<string> errors);
        foreach (string error in errors)
        {
            AddLog(LogLevel.Warning, "Patch file: " + error, reportBug: false, category: LogCategory.Patches);
        }

        uint titleId = CurrentTitleId;
        uint version = CurrentXbeVersion;
        IReadOnlyList<TitlePatch> matching = TitlePatchManager.SelectForTitle(patches, titleId, version);
        if (matching.Count == 0)
        {
            problem = titleId == 0
                ? "The running title has not reported its title id yet."
                : $"No patch file matches title 0x{titleId:X8}.";
            return false;
        }

        TitlePatchApplyResult result = _patchManager.Apply(memory, matching);
        _lastPatchApplySummary = DescribePatchApply(result);
        OnPropertyChanged(nameof(LastPatchApplySummary));
        Patches.RefreshPatches();
        AddLog(
            result.Succeeded ? LogLevel.Info : LogLevel.Error,
            _lastPatchApplySummary,
            reportBug: false);
        if (!result.Succeeded)
        {
            problem = result.Problem;
            return false;
        }

        ShowToast(_lastPatchApplySummary);
        return true;
    }

    /// <summary>Gets the summary of the last manual or startup patch apply.</summary>
    public string LastPatchApplySummary => _lastPatchApplySummary;

    /// <summary>Gets the patch manager used by the shell and the patches page.</summary>
    internal TitlePatchManager PatchManager => _patchManager;

    /// <summary>Gets the signed patch catalog manager used by the title page.</summary>
    internal PatchCatalogManager PatchCatalog => _patchCatalogManager;

    /// <summary>
    /// Enables or disables one verified signed-catalog entry for a title,
    /// applying or restoring its recommended per-title settings.
    /// </summary>
    /// <param name="entry">Catalog entry from the verified catalog.</param>
    /// <param name="enabled">True to enable, false to restore and undo.</param>
    /// <param name="problem">Receives the failure reason.</param>
    /// <returns>True when the settings and catalog state were saved.</returns>
    internal bool TrySetPatchCatalogEntry(PatchCatalogEntry entry, bool enabled, out string problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EmulatorSettings current = Config;
        bool ok = enabled
            ? _patchCatalogManager.TryEnable(entry, current, SaveCatalogSettings, out _, out problem)
            : _patchCatalogManager.TryDisable(entry, current, SaveCatalogSettings, out _, out problem);
        if (!ok)
        {
            AddLog(
                LogLevel.Warning,
                "Patch catalog: " + problem,
                reportBug: false,
                category: LogCategory.Patches);
            return false;
        }

        string action = enabled
            ? $"Patch catalog: enabled '{entry.Id}' for title 0x{entry.TitleId:X8}; recommended settings and verified patches are active."
            : $"Patch catalog: disabled '{entry.Id}' for title 0x{entry.TitleId:X8}; previous per-title settings restored.";
        AddLog(LogLevel.Info, action, reportBug: false, category: LogCategory.Patches);
        Patches.RefreshPatches();
        return true;
    }

    private bool SaveCatalogSettings(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        EmulatorSettings previous = Config;
        Config = settings;
        try
        {
            _settingsStore.Save(Config);
            Settings.LoadFrom(Config);
            NotifyConfigChanged();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Config = previous;
            AddLog(
                LogLevel.Error,
                "Could not save patch catalog settings: " + exception.Message,
                reportBug: false,
                category: LogCategory.Patches);
            return false;
        }
    }

    private static string DescribePatchApply(TitlePatchApplyResult result)
    {
        string summary = result.Applied == 1
            ? "Applied 1 per-title patch."
            : $"Applied {result.Applied} per-title patches.";
        if (result.Skipped > 0)
        {
            summary += " Skipped " + result.Skipped.ToString(CultureInfo.InvariantCulture)
                       + " disabled or conflicted patch(es).";
        }

        if (!result.Succeeded)
        {
            summary += $" '{result.Failed}' failed: {result.Problem}";
        }

        return summary;
    }

    /// <summary>Gets the running title id, falling back to the last core report.</summary>
    public uint CurrentTitleId
    {
        get
        {
            // A disc inserted into a running guest must not re-label the save
            // state or patches: _lastTitleId is the title the core reports,
            // and _runningGame is the title started with this session.
            uint running = _lastTitleId != 0
                ? _lastTitleId
                : _runningGame?.TitleId ?? 0;
            return running != 0 ? running : CurrentGame?.TitleId ?? 0;
        }
    }

    /// <summary>Gets the XBE version that belongs to the running guest.</summary>
    internal uint CurrentXbeVersion => _runningGame?.XbeVersion ?? CurrentGame?.XbeVersion ?? 0;

    /// <summary>Gets the running title name, or the dashboard fallback.</summary>
    internal string CurrentTitleName => _runningGame?.Title ?? CurrentGame?.Title ?? "Xbox dashboard";

    /// <summary>Gets the running core's guest-memory service, or null.</summary>
    internal ICoreMemory? ActiveMemory =>
        IsRunning && ActiveCoreFeatures.SupportsGuestMemory ? _core.Memory : null;

    /// <summary>Gets the running core's scripted cheat service, or null.</summary>
    internal ICoreCheats? ActiveCheats =>
        IsRunning && ActiveCoreFeatures.SupportsCheats ? _core.Cheats : null;

    /// <summary>Gets a value indicating whether the workbench may use the session's memory channel.</summary>
    internal bool IsMemoryWorkbenchRunning => IsRunning && _core.IsRunning && !_stopRequested;

    /// <summary>Gets a value indicating whether a save-state operation owns the core channel.</summary>
    internal bool IsMemoryChannelBusy => _saveStates?.IsBusy == true || _memorySaveStateBusy;

    /// <summary>Gets the shell data folder that holds cheat files.</summary>
    internal string MemoryDataDirectory =>
        Path.GetDirectoryName(_settingsStore.FilePath) ?? SettingsStore.ResolveDirectory();

    /// <summary>Gets the running core's input-recording service for the TAS studio.</summary>
    internal ICoreInputRecording? TasInput =>
        IsRunning && ActiveCoreFeatures.SupportsTas
        && ActiveCoreFeatures.SupportsInputRecording
            ? _core.InputRecording
            : null;

    /// <summary>Gets the running core's save-state service for the TAS studio.</summary>
    internal ISaveStateService? TasSaveStates =>
        IsRunning && ActiveCoreFeatures.SupportsSaveStates ? _core.SaveStates : null;

    /// <summary>Gets the running core's guest-memory service for the TAS studio.</summary>
    internal ICoreMemory? TasMemory =>
        IsRunning && ActiveCoreFeatures.SupportsGuestMemory ? _core.Memory : null;

    /// <summary>Gets the running core's frame-hash service for the TAS studio.</summary>
    internal ICoreFrameHash? TasFrameHash =>
        IsRunning && ActiveCoreFeatures.SupportsFrameHash ? _core.FrameHash : null;

    /// <summary>Gets the recordings folder used by the TAS studio.</summary>
    internal string TasRecordingsDirectory => RecordingNaming.Directory(
        Path.GetDirectoryName(_settingsStore.FilePath) ?? SettingsStore.ResolveDirectory());

    /// <summary>Gets the running core's current speed multiplier.</summary>
    internal int TasSpeedMultiplier => _core.SpeedMultiplier;

    /// <summary>Reads the running machine's statistics for TAS timing.</summary>
    /// <param name="stats">Receives the counters.</param>
    /// <returns>True when the core returned them.</returns>
    internal bool TryGetTasStatistics(out CoreStatistics stats)
    {
        if (!IsRunning)
        {
            stats = default;
            return false;
        }

        return _core.TryGetCoreStatistics(out stats);
    }

    /// <summary>Reads the active core build identity for recording checks.</summary>
    /// <param name="coreVersion">Receives the core version.</param>
    /// <param name="coreCommit">Receives the core commit.</param>
    /// <returns>True when an identity was available.</returns>
    internal bool TryGetTasCoreIdentity(out string coreVersion, out string coreCommit)
    {
        if (IsRunning && _core.TryGetDiagnostics(out CoreDiagnostics diagnostics))
        {
            coreVersion = diagnostics.CoreVersion;
            coreCommit = diagnostics.CoreCommit;
            return coreVersion.Length > 0 || coreCommit.Length > 0;
        }

        coreVersion = _activeCoreVersion;
        coreCommit = _activeCoreBuild;
        return coreVersion.Length > 0 || coreCommit.Length > 0;
    }

    /// <summary>Asks the core to pause or resume for the TAS studio.</summary>
    /// <param name="paused">True to pause, false to resume.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    /// <returns>True when the core accepted the request.</returns>
    internal bool TrySetTasPaused(bool paused, out string problem)
    {
        PlaybackController? playback = _playback;
        if (playback is null || !playback.IsSupported)
        {
            problem = "Pause control is not available for this core.";
            return false;
        }

        if (!playback.SetPaused(paused, out problem))
        {
            return false;
        }

        if (IsPaused != paused)
        {
            ApplyPausedState(
                paused,
                paused ? "Emulator paused." : "Emulator resumed.");
        }
        else if (paused && IsFastForward)
        {
            ApplyPausedState(true, "Emulator paused.");
        }

        return true;
    }

    /// <summary>Mirrors a pause the core applied during a bounded TAS replay.</summary>
    /// <param name="paused">True when the core is paused.</param>
    internal void SyncTasPaused(bool paused)
    {
        _playback?.SyncPaused(paused);
        if (IsPaused != paused)
        {
            ApplyPausedState(paused, paused ? "Emulator paused." : "Emulator resumed.");
        }
        else if (paused && IsFastForward)
        {
            ApplyPausedState(true, "Emulator paused.");
        }
    }

    /// <summary>Runs one frame while paused for the TAS studio.</summary>
    /// <param name="problem">Why the step was refused, if it was.</param>
    /// <returns>True when the core accepted the step.</returns>
    internal bool TryStepTasFrame(out string problem)
    {
        PlaybackController? playback = _playback;
        if (playback is null || !playback.IsSupported)
        {
            problem = "Frame step is not available for this core.";
            return false;
        }

        return playback.TryStepFrame(out problem);
    }

    /// <summary>Sets the core speed multiplier for a TAS replay phase.</summary>
    /// <param name="multiplier">Speed multiplier from 1 to 8.</param>
    /// <returns>True when the core accepted the change.</returns>
    internal bool TrySetTasSpeed(int multiplier)
    {
        return _playback?.TrySetSpeed(multiplier, out _) == true;
    }

    /// <summary>Hashes all guest RAM through the running core.</summary>
    /// <param name="hash">Receives the FNV-1a hash.</param>
    /// <param name="problem">Why the hash failed, if it did.</param>
    /// <returns>True when the core hashed guest RAM.</returns>
    internal bool TryHashTasGuestMemory(out uint hash, out string problem)
    {
        hash = 0;
        ICoreMemory? memory = TasMemory;
        if (memory is null)
        {
            problem = "Guest memory hashing needs the core control channel.";
            return false;
        }

        uint size = memory.RamSize;
        if (size == 0)
        {
            problem = "The core did not report its guest RAM size.";
            return false;
        }

        return memory.TryHash(0, size, out hash, out problem);
    }

    /// <summary>Saves an explicit TAS snapshot through the core save-state slot.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <returns>The finished request result.</returns>
    internal async Task<SaveStateResult> SaveTasSnapshotAsync(string name)
    {
        if (!IsRunning)
        {
            return new SaveStateResult(false, "Power on the console before saving a state.");
        }

        var runner = new SaveStateRunner(_core.SaveStates);
        if (!runner.IsSupported)
        {
            return new SaveStateResult(false, "Save states need the core control channel.");
        }

        _memorySaveStateBusy = true;
        try
        {
            long waitDeadline = Environment.TickCount64 + 120_000;
            while (_saveStates?.IsBusy == true && Environment.TickCount64 < waitDeadline)
            {
                await Task.Delay(25);
            }

            if (_saveStates?.IsBusy == true)
            {
                return new SaveStateResult(false, "The emulator is still working on the previous save state.");
            }

            CancelPendingSessionResume();
            if (!runner.TrySaveNamed(name, out string problem))
            {
                return new SaveStateResult(false, problem);
            }

            return await WaitForSaveStateAsync(runner).ConfigureAwait(true);
        }
        finally
        {
            _memorySaveStateBusy = false;
        }
    }

    /// <summary>Loads an explicit TAS snapshot through the core save-state slot.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <returns>The finished request result.</returns>
    internal async Task<SaveStateResult> LoadTasSnapshotAsync(string name)
    {
        if (!IsRunning)
        {
            return new SaveStateResult(false, "Power on the console before loading a state.");
        }

        var runner = new SaveStateRunner(_core.SaveStates);
        if (!runner.IsSupported)
        {
            return new SaveStateResult(false, "Save states need the core control channel.");
        }

        _memorySaveStateBusy = true;
        try
        {
            long waitDeadline = Environment.TickCount64 + 120_000;
            while (_saveStates?.IsBusy == true && Environment.TickCount64 < waitDeadline)
            {
                await Task.Delay(25);
            }

            if (_saveStates?.IsBusy == true)
            {
                return new SaveStateResult(false, "The emulator is still working on the previous save state.");
            }

            CancelPendingSessionResume();
            if (!runner.TryLoadNamed(name, out string problem))
            {
                return new SaveStateResult(false, problem);
            }

            SaveStateResult result = await WaitForSaveStateAsync(runner).ConfigureAwait(true);
            if (result.Succeeded)
            {
                await Memory.ReapplyFreezesAfterSaveStateLoadAsync().ConfigureAwait(true);
            }

            return result;
        }
        finally
        {
            _memorySaveStateBusy = false;
        }
    }

    /// <summary>Records sidecar metadata for a TAS snapshot.</summary>
    /// <param name="snapshotName">Snapshot name.</param>
    /// <param name="label">Display label.</param>
    /// <param name="problem">Why the metadata could not be stored, if it could not.</param>
    /// <returns>True when the sidecar was updated.</returns>
    internal bool TryRegisterTasSnapshot(string snapshotName, string label, out string problem)
    {
        _ = _slotStateStore.TryLoad(out SaveStateCatalog catalog, out _);
        SaveStateEntry? existing = catalog.Find(snapshotName);
        GameEntry? session = _runningGame ?? CurrentGame;
        uint titleId = CurrentTitleId;
        string title = session?.Title
                       ?? (titleId == 0
                           ? "Xbox dashboard"
                           : string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}"));
        var entry = new SaveStateEntry
        {
            SnapshotName = snapshotName,
            TitleId = titleId,
            XbeVersion = session?.XbeVersion ?? 0,
            Title = title,
            Slot = 0,
            Label = label,
            StoreFingerprint = SaveStateStoreFingerprint.Compute(_activeSnapshotStorePath),
            StorePath = _activeSnapshotStorePath,
            CoreVersion = _activeCoreVersion,
            CoreBuild = _activeCoreBuild,
            CoreId = _activeCoreId,
            DiscPath = session?.LaunchPath ?? string.Empty,
            HddPath = _activeHddPath,
            PreviewPath = existing?.PreviewPath ?? string.Empty,
            SavedAtUtc = DateTimeOffset.UtcNow,
            SnapshotBytes = _saveStates?.SnapshotSize(snapshotName) ?? 0,
        };
        if (!_slotStateStore.Upsert(entry))
        {
            problem = "xemu/xgrid-slots.json could not be written";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    private static async Task<SaveStateResult> WaitForSaveStateAsync(SaveStateRunner runner)
    {
        long deadline = Environment.TickCount64 + 120_000;
        while (Environment.TickCount64 < deadline)
        {
            SaveStateResult? result = runner.Poll();
            if (result is not null)
            {
                return result;
            }

            await Task.Delay(30).ConfigureAwait(true);
        }

        return new SaveStateResult(false, "The emulator did not answer the save-state request.");
    }

    private bool TryDescribeStateMismatch(string snapshotName, out string problem)
    {
        problem = string.Empty;
        SaveStateEntry? entry = FindSaveStateMetadata(snapshotName);
        if (entry is null)
        {
            // Snapshots written before the sidecar existed stay loadable.
            return false;
        }

        string? mismatch = entry.DescribeIncompatibility(
            _activeCoreVersion,
            _activeCoreBuild,
            CurrentTitleId,
            SaveStateStoreFingerprint.Compute(_activeSnapshotStorePath),
            _activeSnapshotStorePath,
            xbeVersion: CurrentXbeVersion,
            coreId: _activeCoreId);
        if (mismatch is null)
        {
            return false;
        }

        problem = mismatch;
        return true;
    }

    private void BeginSaveState(
        int slot,
        SlotRequest request)
    {
        CancelPendingSessionResume();
        if (!IsRunning)
        {
            ShowToast("Power on the console before using save states.");
            return;
        }

        SaveStateRunner? runner = _saveStates;
        if (runner is null)
        {
            ShowToast("Save states need the core control channel.");
            return;
        }

        if (!SaveStateRunner.IsValidSlot(slot))
        {
            ShowToast("Save states use slots 1 to " + SaveStateRunner.SlotCount.ToString(CultureInfo.InvariantCulture) + ".");
            return;
        }

        if (!request(runner, slot, out string problem))
        {
            AddLog(LogLevel.Warning, "Save state refused: " + problem, reportBug: false, category: LogCategory.SaveStates);
            ShowToast(problem);
            return;
        }

        SelectedSaveSlot = slot;
        AddLog(LogLevel.Info, runner.Operation switch
        {
            XemuSaveStateOperation.Save => $"Saving state to slot {slot}...",
            XemuSaveStateOperation.Load => $"Loading state from slot {slot}...",
            _ => $"Deleting the state in slot {slot}...",
        });
    }

    private delegate bool SlotRequest(SaveStateRunner runner, int slot, out string problem);

    /// <summary>Public command: picks a disc image and launches it.</summary>
    [RelayCommand]
    private async Task OpenDiscAsync()
    {
        string? path = await Dialogs.PickFileAsync(
            IsRunning ? "Choose a disc image to insert" : "Choose a disc image",
            FileDialogService.DiscTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!GameLibraryService.IsGameCandidate(path))
        {
            ShowToast("Choose an ISO/XISO, CHD, CCI, ZAR, Chihiro .bin or default.xbe file.");
            return;
        }

        if (IsRunning)
        {
            if (_discs?.IsSupported == true)
            {
                InsertDisc(path);
                return;
            }

            GameEntry? restartEntry = CreateGameEntry(path);
            if (restartEntry is null)
            {
                ShowToast("That file could not be read as a disc image.");
                return;
            }

            _ = RequestRestart(restartEntry, restartEntry.LaunchPath, 0, continuation: false);
            return;
        }

        GameEntry? entry = CreateGameEntry(path);
        if (entry is null)
        {
            ShowToast("That file could not be read as a disc image.");
            return;
        }

        StartGame(entry);
    }

    /// <summary>
    /// Public command: picks a Chihiro GD-ROM source (cue, CHD, ZIP, XBOXOG
    /// ISO or FATX netboot .bin) and launches its original path directly in
    /// the core. A GD-ROM asks for its MAME key archive once and remembers the
    /// choice; the core decrypts or builds the DIMM image itself.
    /// </summary>
    [RelayCommand]
    private async Task OpenChihiroDiscAsync()
    {
        if (IsRunning)
        {
            ShowToast("Power off the console before opening a Chihiro GD-ROM.");
            return;
        }

        string? source = await Dialogs.PickFileAsync(
            "Choose a Chihiro GD-ROM source",
            FileDialogService.ChihiroSourceTypes);
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        string sourcePath = Path.GetFullPath(source);
        if (!ChihiroDiscSource.IsSource(sourcePath))
        {
            ShowToast("Choose a Chihiro .cue, .chd, .zip, ISO/XISO or .bin source.");
            return;
        }

        bool requiresKey;
        try
        {
            requiresKey = ChihiroDiscSource.RequiresKey(sourcePath);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or NotSupportedException)
        {
            AddLog(LogLevel.Error, "Could not read the Chihiro archive: " + exception.Message, category: LogCategory.Media);
            ShowToast("The Chihiro archive could not be read: " + exception.Message);
            return;
        }

        if (requiresKey)
        {
            string key;
            if (Config.Chihiro.DiscKeys.TryGetValue(sourcePath, out string? savedKey)
                && !string.IsNullOrWhiteSpace(savedKey)
                && File.Exists(savedKey))
            {
                key = savedKey;
            }
            else
            {
                string? picked = await Dialogs.PickFileAsync(
                    "Choose the game's MAME key archive",
                    FileDialogService.KeyArchiveTypes);
                if (string.IsNullOrWhiteSpace(picked))
                {
                    ShowToast("A Chihiro GD-ROM needs its MAME key archive.");
                    return;
                }

                key = Path.GetFullPath(picked);
            }

            Config.Chihiro.DiscKeys[sourcePath] = key;
            try
            {
                _settingsStore.Save(Config);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                AddLog(
                    LogLevel.Warning,
                    "The Chihiro key path could not be saved: " + exception.Message);
            }
        }

        string title = CoverMatcher.StripAnnotations(
            Path.GetFileNameWithoutExtension(sourcePath));
        GameEntry? entry = GameEntry.FromChihiroSource(sourcePath, titleOverride: title);
        if (entry is null)
        {
            ShowToast("That Chihiro source could not be read.");
            return;
        }

        AddLog(
            LogLevel.Info,
            "Opening Chihiro source " + Path.GetFileName(sourcePath) + " directly in the core.");
        StartGame(entry);
    }

    /// <summary>Public command: ejects the inserted disc while the console runs.</summary>
    [RelayCommand(CanExecute = nameof(CanEjectDisc))]
    private void EjectDisc()
    {
        CancelPendingSessionResume();
        DiscChangeRunner? discs = _discs;
        if (discs is null || !discs.IsSupported)
        {
            ShowToast("Disc control is not available for this core.");
            return;
        }

        if (!discs.TryEject(out string problem))
        {
            AddLog(LogLevel.Warning, "Eject refused: " + problem);
            ShowToast(problem);
            return;
        }

        StatusText = "Ejecting";
        StatusDetail = "Opening the disc tray";
        AddLog(LogLevel.Info, "Ejecting the disc...", category: LogCategory.Media);
    }

    private bool CanEjectDisc()
    {
        return IsRunning && _discs?.IsSupported == true;
    }

    /// <summary>Public command: inserts the next disc of the running playlist.</summary>
    [RelayCommand(CanExecute = nameof(CanAdvanceDisc))]
    private void NextDisc()
    {
        GameEntry? playlist = _playlistEntry;
        if (playlist is null || _stopRequested)
        {
            return;
        }

        int next = _playlistDiscIndex + 1;
        if (next >= playlist.DiscCount)
        {
            return;
        }

        if (HasDiscChange)
        {
            if (!InsertDisc(playlist.Discs[next]))
            {
                return;
            }

            SetPlaylistContext(playlist, next);
            StatusDetail = playlist.Title + " - " + PlaylistDiscText;
            AddLog(LogLevel.Info, "Inserting " + PlaylistDiscText + " of " + playlist.Title + ".", category: LogCategory.Media);
            return;
        }

        _ = RequestRestart(playlist, playlist.Discs[next], next, continuation: true);
    }

    /// <summary>
    /// Stops the running core so its next start can mount another disc when
    /// the core cannot change discs live. Session snapshots are not written or
    /// resumed across the restart.
    /// </summary>
    /// <param name="game">Playlist or game entry to start, or null.</param>
    /// <param name="discPath">Disc image the restarted core should mount.</param>
    /// <param name="playlistIndex">Zero-based playlist disc index, or 0.</param>
    /// <param name="continuation">True when the restart continues the same playlist session.</param>
    /// <returns>True when the stop was requested.</returns>
    private bool RequestRestart(GameEntry? game, string discPath, int playlistIndex, bool continuation)
    {
        if (!IsRunning || _stopRequested)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(discPath))
        {
            return false;
        }

        SaveStateRunner? busyRunner = _saveStates;
        if (busyRunner is { IsBusy: true })
        {
            const string problem = "Wait for the current save-state operation to finish before changing discs.";
            AddLog(LogLevel.Warning, problem, reportBug: false, category: LogCategory.Media);
            ShowToast(problem);
            return false;
        }

        _pendingRestartGame = game;
        _pendingRestartDiscPath = discPath;
        _pendingRestartPlaylistIndex = playlistIndex;
        _pendingRestartContinuation = continuation;
        _stopRequested = true;
        Memory.OnSessionEnded();
        _sessionAutoSave?.Stop();
        _sessionAutoSave = null;
        _sessionResume?.Cancel();
        _sessionResume = null;
        FinishInputTools();
        StatusText = "Changing disc";
        StatusDetail = "Restarting with " + Path.GetFileName(discPath);
        OnPropertyChanged(nameof(RunStateLabel));
        NotifyNextDiscState();
        StopSessionCommand.NotifyCanExecuteChanged();
        AddLog(
            LogLevel.Info,
            "Restarting the core with " + Path.GetFileName(discPath) + "...",
            category: LogCategory.Media);
        _core.Stop();
        return true;
    }

    /// <summary>Inserts a disc into the running console through the control channel.</summary>
    /// <param name="path">ISO/XISO, CHD or ZArchive image.</param>
    /// <returns>True when the core accepted the request.</returns>
    private bool InsertDisc(string path)
    {
        CancelPendingSessionResume();
        DiscChangeRunner? discs = _discs;
        if (discs is null || !discs.IsSupported)
        {
            ShowToast("Disc control is not available for this core.");
            return false;
        }

        if (!discs.TryLoad(path, out string problem))
        {
            AddLog(LogLevel.Warning, "Disc change refused: " + problem, category: LogCategory.Media);
            ShowToast(problem);
            return false;
        }

        StatusText = "Changing disc";
        StatusDetail = "Inserting " + Path.GetFileName(path);
        AddLog(LogLevel.Info, "Changing disc to " + Path.GetFileName(path) + "...", category: LogCategory.Media);
        ShowRunningGameCommand.Execute(null);
        return true;
    }

    /// <summary>
    /// Reports the finished disc request, if one arrived. The core changes the
    /// block backend on its own loop, so the shell only polls the status.
    /// </summary>
    private void PollDiscChange()
    {
        DiscChangeRunner? discs = _discs;
        if (discs is null)
        {
            return;
        }

        DiscChangeResult? result = discs.Poll();
        if (result is null)
        {
            return;
        }

        AddLog(result.Succeeded ? LogLevel.Info : LogLevel.Error, result.Message);
        ShowToast(result.Message);

        string detail = result.Succeeded
            ? result.Operation == DiscChangeOperation.Load
                ? (CurrentGame?.Title ?? "Xbox dashboard") + " - disc changed"
                : "No disc inserted"
            : CurrentGame?.Title ?? "Xbox dashboard";
        if (result.Succeeded && result.Operation == DiscChangeOperation.Load)
        {
            GameEntry? playlist = _playlistEntry;
            int index = playlist is null ? -1 : FindDisc(playlist, result.Path);
            if (playlist is not null && index >= 0)
            {
                SetPlaylistContext(playlist, index);
                CurrentGame = playlist;
                detail = playlist.Title + " - " + PlaylistDiscText;
            }
            else
            {
                SetPlaylistContext(null, 0);
                CurrentGame = IdentifyDisc(result.Path);
                if (CurrentGame is not null)
                {
                    Library.RecordLaunch(CurrentGame);
                }

                detail = (CurrentGame?.Title ?? "Xbox dashboard") + " - disc changed";
            }
        }
        else if (result.Succeeded)
        {
            SetPlaylistContext(null, 0);
            CurrentGame = null;
        }

        StatusText = IsPaused ? "Paused" : "Running";
        StatusDetail = IsPaused ? detail + " - paused" : detail;
    }

    /// <summary>
    /// Builds a game entry for a disc the running core just inserted, using
    /// the core's media probe when it is available so the shell does not open
    /// the container a second time.
    /// </summary>
    private GameEntry? IdentifyDisc(string path)
    {
        GameIdentity? identity = null;
        string? title = null;
        if (_core.Media is { } media
            && media.TryProbe(path, out CoreMediaInfo? probe, out _)
            && probe is not null)
        {
            identity = new GameIdentity(
                probe.TitleId,
                probe.GameRegion,
                probe.CertificateVersion,
                probe.ImageTimestamp,
                probe.ImageSize);
            if (!string.IsNullOrWhiteSpace(probe.TitleName))
            {
                title = probe.TitleName;
            }
        }
        else
        {
            AddLog(
                LogLevel.Debug,
                "Core media probe did not identify " + path + "; using the local reader.");
        }

        return GameEntry.FromFile(path, titleOverride: title, identity: identity);
    }

    private bool CanStop()
    {
        return IsRunning;
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsRunningChanged(bool value)
    {
        if (!value)
        {
            IsFastForward = false;
            _fastForwardMultiplier = FastForwardMultiplier;
            _fastForwardRequestedAt = 0;
            _pendingPatches = [];
            _pendingPatchTitleId = 0;
            _pendingPatchVersion = 0;
            _patchApplyState = 0;
        }
        else
        {
            _overlayLiveWarningShown = false;
        }

        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(ShowExternalDisplayHint));
        OnPropertyChanged(nameof(SupportsMemoryUnits));
        OnPropertyChanged(nameof(SupportsXemuHdd));
        OnPropertyChanged(nameof(IsSecondaryCore));
        OnPropertyChanged(nameof(RunStateLabel));
        OnPropertyChanged(nameof(OpenDiscHint));
        OnPropertyChanged(nameof(NextDiscHint));
        OnPropertyChanged(nameof(NetworkProfileText));
        OnPropertyChanged(nameof(ShowInsigniaSystemLinkWarning));
        NotifyNextDiscState();
        NotifyRecordingState();
        NotifyInputRecordingState();
        StopSessionCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
        StepFrameCommand.NotifyCanExecuteChanged();
        ToggleFastForwardCommand.NotifyCanExecuteChanged();
        EjectDiscCommand.NotifyCanExecuteChanged();
        _tray?.Update(IsRunning, IsPaused);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsPausedChanged(bool value)
    {
        if (value)
        {
            StopGamepadVibration();
        }

        OnPropertyChanged(nameof(RunStateLabel));
        OnPropertyChanged(nameof(PauseButtonText));
        OnPropertyChanged(nameof(PauseHint));
        OnPropertyChanged(nameof(StepFrameHint));
        TogglePauseCommand.NotifyCanExecuteChanged();
        StepFrameCommand.NotifyCanExecuteChanged();
        ToggleFastForwardCommand.NotifyCanExecuteChanged();
        _tray?.Update(IsRunning, IsPaused);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsFastForwardChanged(bool value)
    {
        OnPropertyChanged(nameof(RunStateLabel));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCoreStatsTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCoreStats));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCoreCacheTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCoreCache));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCoreAudioTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCoreAudio));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCoreInputTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCoreInput));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSaveStatePendingTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSaveStatePending));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnHostLoadTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasHostLoad));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsFullscreenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDonationBanner));
        OnPropertyChanged(nameof(PageMargin));
        OnPropertyChanged(nameof(IsLogDockVisible));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnShowLogDockChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLogDockVisible));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedSaveSlotChanged(int value)
    {
        OnPropertyChanged(nameof(QuickSaveHeader));
        OnPropertyChanged(nameof(QuickLoadHeader));
        OnPropertyChanged(nameof(SaveStateHint));
        OnPropertyChanged(nameof(LoadStateHint));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnSelectedNavigationItemChanged(NavigationItem? value)
    {
        foreach (NavigationItem item in NavigationItems)
        {
            bool active = ReferenceEquals(item, value);
            item.IsSelected = active;
            item.Page.IsActive = active;
        }

        OnPropertyChanged(nameof(IsGamePage));
        OnPropertyChanged(nameof(IsLibraryPage));
        OnPropertyChanged(nameof(IsHistoryPage));
        OnPropertyChanged(nameof(IsScreenshotsPage));
        OnPropertyChanged(nameof(IsSaveStatesPage));
        OnPropertyChanged(nameof(IsTasStudioPage));
        OnPropertyChanged(nameof(IsPatchesPage));
        OnPropertyChanged(nameof(IsMemoryPage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(IsMemoryCardsPage));
        OnPropertyChanged(nameof(IsHddPage));
        OnPropertyChanged(nameof(IsLogsPage));
        OnPropertyChanged(nameof(IsAboutPage));
        OnPropertyChanged(nameof(PageMargin));

        if (value?.Kind == PageKind.Settings)
        {
            Settings.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.MemoryCards)
        {
            MemoryCards.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.Hdd)
        {
            Hdd.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.Screenshots)
        {
            Screenshots.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.SaveStates)
        {
            SaveStates.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.TasStudio)
        {
            Tas.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.Patches)
        {
            Patches.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.Memory)
        {
            Memory.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.History)
        {
            History.OnNavigatedTo();
        }
        else if (value?.Kind == PageKind.Logs)
        {
            RefreshActivityHeader();
        }
        else if (value?.Kind == PageKind.About)
        {
            About.Refresh();
        }
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnStatusDetailChanged(string value)
    {
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(StatusDetailLocalized));
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnDonationStatusChanged(string value)
    {
        OnPropertyChanged(nameof(DonationStatusLocalized));
    }

    /// <summary>Refreshes computed text after a locale change.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(CurrentGameTitle));
        OnPropertyChanged(nameof(CurrentGameFormat));
        OnPropertyChanged(nameof(StatusDetailLocalized));
        OnPropertyChanged(nameof(DonationStatusLocalized));
        OnPropertyChanged(nameof(PauseButtonText));
        OnPropertyChanged(nameof(PauseHint));
        OnPropertyChanged(nameof(RunStateLabel));
        Library.RefreshLocalizedText();
        History.RefreshLocalizedText();
        _ = Library.RefreshAsync(useCache: true);
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnCurrentGameChanged(GameEntry? value)
    {
        OnPropertyChanged(nameof(CurrentGameTitle));
        OnPropertyChanged(nameof(CurrentGameFormat));
        OnPropertyChanged(nameof(HasCurrentGame));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(ShowInsigniaSystemLinkWarning));
    }

    private void OnCoreLog(object? sender, string message)
    {
        Dispatcher.UIThread.Post(() => AddLog(LogLevel.Info, message, category: LogCategory.Core));
    }

    private void OnCoreEvent(object? sender, CoreEvent coreEvent)
    {
        if (coreEvent.Code == CoreEventCode.StatsTick)
        {
            // Coalesce on the UI side as well: a busy dispatcher keeps at most
            // one pending statistics poll for the newest core snapshot.
            if (Interlocked.Exchange(ref _statisticsPollPending, 1) == 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref _statisticsPollPending, 0);
                    PollCoreStatistics();
                });
            }
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (coreEvent.Code == CoreEventCode.HostEscape)
            {
                EscapeRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (coreEvent.Code == CoreEventCode.HostFocus)
            {
                SetGameFocused(coreEvent.Value != 0);
                return;
            }

            if (coreEvent.Code == CoreEventCode.HostMinimize)
            {
                SetGameMinimized(coreEvent.Value != 0);
                return;
            }

            if (coreEvent.Code == CoreEventCode.HostShortcut)
            {
                ExecuteHostShortcut(coreEvent.Value);
                return;
            }

            if (coreEvent.Code == CoreEventCode.TitleChanged)
            {
                SyncGuestTitle(unchecked((uint)coreEvent.Value));
            }
            else if (coreEvent.Code == CoreEventCode.DashboardShown)
            {
                SyncGuestDashboard();
            }

            if (coreEvent.Code == CoreEventCode.DiscSwapRequest
                && TryPromptForNextDisc())
            {
                return;
            }

            /*
             * F8 is served by the core when its own game window has focus. The
             * shell never sees that key, so announce the file from the core's
             * notice and refresh the gallery if it is open.
             */
            if (ScreenshotNaming.TryParseSavedNotice(coreEvent.Message, out string screenshotFile))
            {
                string path = Path.Combine(
                    ScreenshotNaming.Directory(SettingsStore.ResolveDirectory()),
                    screenshotFile);
                if (File.Exists(path))
                {
                    bool preview = DateTime.UtcNow - _previewScreenshotRequestedUtc
                                   < TimeSpan.FromSeconds(6);
                    if (preview)
                    {
                        // The save-state manager requested this capture for a
                        // preview; it is not a player F8 and stays quiet.
                        _previewScreenshotRequestedUtc = DateTime.MinValue;
                    }
                    else
                    {
                        ShowScreenshotNotification(path);
                        if (Screenshots.IsActive)
                        {
                            Screenshots.RefreshScreenshots();
                        }
                    }
                }
            }

            if ((coreEvent.Code == CoreEventCode.RendererFallback
                 || coreEvent.Code == CoreEventCode.RendererDeviceLost)
                && string.Equals(
                    _activeRenderer,
                    GraphicsSettings.RendererVulkan,
                    StringComparison.Ordinal))
            {
                /* AUTO must not retry this device on the next launch. */
                _rendererState = new RendererState(true, coreEvent.Message);
                RendererStateStore.MarkVulkanFailed(coreEvent.Message);
                OnPropertyChanged(nameof(RendererLabel));
            }

            LogLevel level = coreEvent.Level switch
            {
                CoreEventLevel.Error => LogLevel.Error,
                CoreEventLevel.Warning => LogLevel.Warning,
                _ => LogLevel.Info,
            };

            /*
             * The session already forwards every core event to Serilog at the
             * matching level, which is the one report for it. Keep the
             * Activity copy without submitting the same event twice.
             */
            AddLog(level, coreEvent.Format(), reportBug: false, category: LogCategory.Core);
            if (coreEvent.IsError || coreEvent.IsWarning)
            {
                ShowToast(coreEvent.Message);
            }
        });
    }

    /// <summary>
    /// Follows a program launched by the guest dashboard or a title's own
    /// relaunch. The shell's session, history and status text switch to the
    /// library title matching the core-reported title id when one exists.
    /// </summary>
    /// <param name="titleId">Running XBE title id reported by the core.</param>
    private void SyncGuestTitle(uint titleId)
    {
        if (!IsRunning || titleId == 0)
        {
            return;
        }

        _lastTitleId = titleId;
        Memory.OnTitleReported(titleId);
        if (CurrentGame is { } current && current.TitleId == titleId)
        {
            if (!History.HasActiveSession)
            {
                RememberRecentGame(current);
                if (!Library.HasActivePlaySession)
                {
                    Library.RecordLaunch(current);
                }

                History.BeginSession(current);
            }

            ApplyGuestTitleSettings(current);
            StatusText = IsPaused ? "Paused" : "Running";
            StatusDetail = current.Title + (IsPaused ? " - paused" : string.Empty);
            OnPropertyChanged(nameof(CurrentTitleId));
            OnPropertyChanged(nameof(CurrentTitleName));
            return;
        }

        GameEntry? match = Library.FindGameByTitleId(titleId);
        if (CurrentGame is not null || _runningGame is not null || History.HasActiveSession)
        {
            Library.CompletePlaySession();
            History.CompleteSession(faulted: false);
        }

        SetPlaylistContext(null, 0);
        CurrentGame = match;
        _runningGame = match;
        if (match is not null)
        {
            RememberRecentGame(match);
            if (!Library.HasActivePlaySession)
            {
                Library.RecordLaunch(match);
            }

            History.BeginSession(match);
            StatusDetail = match.Title + (IsPaused ? " - paused" : string.Empty);
        }
        else
        {
            StatusDetail = string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}")
                           + (IsPaused ? " - paused" : string.Empty);
        }

        ApplyGuestTitleSettings(match);
        StatusText = IsPaused ? "Paused" : "Running";
        OnPropertyChanged(nameof(CurrentGameTitle));
        OnPropertyChanged(nameof(CurrentGameFormat));
        OnPropertyChanged(nameof(HasCurrentGame));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(CurrentTitleId));
        OnPropertyChanged(nameof(CurrentTitleName));
    }

    /// <summary>
    /// Returns the shell session to the Xbox dashboard after the core reports
    /// that a title returned to firmware. The core process stays running.
    /// </summary>
    private void SyncGuestDashboard()
    {
        if (!IsRunning)
        {
            return;
        }

        if (CurrentGame is not null || _runningGame is not null || History.HasActiveSession)
        {
            Library.CompletePlaySession();
            History.CompleteSession(faulted: false);
        }

        SetPlaylistContext(null, 0);
        CurrentGame = null;
        _runningGame = null;
        _lastTitleId = 0;
        ApplyGuestTitleSettings(null);
        StatusText = IsPaused ? "Paused" : "Running";
        StatusDetail = IsPaused ? "Xbox dashboard - paused" : "Xbox dashboard";
        OnPropertyChanged(nameof(CurrentGameTitle));
        OnPropertyChanged(nameof(CurrentGameFormat));
        OnPropertyChanged(nameof(HasCurrentGame));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(CurrentTitleId));
        OnPropertyChanged(nameof(CurrentTitleName));
    }

    /// <summary>
    /// Shows the next-disc prompt when the core reports that the guest is
    /// waiting for the disc to change and the running playlist has another
    /// disc. Returns true when the event was consumed (including a repeat for
    /// the same disc) so it is not also logged as an ordinary core event.
    /// </summary>
    private bool TryPromptForNextDisc()
    {
        if (!IsRunning || _stopRequested || _playlistEntry is not { } playlist)
        {
            return false;
        }

        int next = _playlistDiscIndex + 1;
        if (_playlistDiscIndex < 0 || next >= playlist.DiscCount)
        {
            return false;
        }

        if (_playlistPromptedDiscIndex == _playlistDiscIndex)
        {
            return true;
        }

        _playlistPromptedDiscIndex = _playlistDiscIndex;
        string nextDisc = Path.GetFileName(playlist.Discs[next]);
        string message = "Next disc ready: insert " + nextDisc + " with Next disc.";
        AddLog(LogLevel.Info, message, reportBug: false, category: LogCategory.Media);
        ShowToast(message);
        return true;
    }

    private void ExecuteHostShortcut(int value)
    {
        ShortcutAction? action = value switch
        {
            CoreHostShortcut.QuickSave => ShortcutAction.QuickSave,
            CoreHostShortcut.QuickLoad => ShortcutAction.QuickLoad,
            CoreHostShortcut.ToggleRecording => ShortcutAction.ToggleRecording,
            CoreHostShortcut.PauseToggle => ShortcutAction.PauseToggle,
            CoreHostShortcut.StepFrame => ShortcutAction.StepFrame,
            _ => null,
        };
        if (action is { } resolved)
        {
            ExecuteShortcut(resolved);
        }
    }

    private void ApplyNetplaySettings(NetplayLaunchSetup setup)
    {
        Config.Netplay.LobbyUrl = setup.LobbyUrl;
        Config.Netplay.DisplayName = setup.DisplayName;
        Config.Netplay.Transport = setup.Mode switch
        {
            LobbyTransportMode.Direct => NetplaySettings.TransportDirect,
            LobbyTransportMode.Relay => NetplaySettings.TransportRelay,
            _ => NetplaySettings.TransportAuto,
        };
        Config.Netplay.RoomSize = setup.RoomSize;
        Config.Netplay.LocalPlayers = setup.LocalPlayers;
        try
        {
            _settingsStore.Save(Config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AddLog(LogLevel.Warning, "Could not save the network-play settings: " + exception.Message, category: LogCategory.Network);
        }
    }

    private void LogNetplay(string message)
    {
        Dispatcher.UIThread.Post(() => AddLog(LogLevel.Info, message));
    }

    private void EndNetplay()
    {
        NetplaySession? session = _netplay;
        _netplay = null;
        ChihiroLinkSession? link = _chihiroLink;
        _chihiroLink = null;
        if (session is not null)
        {
            session.Dispose();
            AddLog(LogLevel.Info, "Network play ended.", category: LogCategory.Network);
        }

        if (link is not null)
        {
            link.Dispose();
            AddLog(LogLevel.Info, "Cabinet link ended.", category: LogCategory.Network);
        }

        IsNetplayActive = false;
        NetplayStatusText = string.Empty;
    }

    private void OnCoreStopped(object? sender, XemuCoreStoppedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            bool storageConflict = e.Faulted
                && XemuCoreFaults.IsStorageConflict(e.Message, e.LogTail, _activeHddPath);
            GameEntry? pendingRestartGame = _pendingRestartGame;
            string? pendingRestartDiscPath = _pendingRestartDiscPath;
            int pendingRestartPlaylistIndex = _pendingRestartPlaylistIndex;
            bool pendingRestartContinuation = _pendingRestartContinuation;
            _pendingRestartGame = null;
            _pendingRestartDiscPath = null;
            _pendingRestartPlaylistIndex = 0;
            _pendingRestartContinuation = false;
            bool continuesPlaylist = pendingRestartContinuation
                && pendingRestartDiscPath is not null
                && !e.Faulted
                && !storageConflict;
            if (!continuesPlaylist)
            {
                Library.CompletePlaySession();
                History.CompleteSession(e.Faulted && !storageConflict);
            }

            EndNetplay();
            StopGamepadVibration();
            FinishInputTools();
            IsRunning = false;
            ApplySessionInput(Config.Input);
            ClearCoreStatistics();
            Memory.OnSessionEnded();
            _stopRequested = false;
            _stopWhenSaveStateIdle = false;
            _sessionSavePending = false;
            _sessionAutoSave?.Stop();
            _sessionAutoSave = null;
            _sessionAutoSavePending = false;
            _sessionResume?.Cancel();
            _sessionResume = null;
            _sessionDeleteAfterResume = false;
            _sessionDeleteQueue.Clear();
            _sessionSnapshotName = null;
            _saveStates = null;
            _saveStatesNeedRefresh = false;
            _saveStateRefreshFailures = 0;
            SaveStatePendingText = string.Empty;
            _activeSnapshotStorePath = string.Empty;
            _lastTitleId = 0;
            _runningGame = null;
            _statisticsSubscribed = false;
            _statisticsSubscribeTicks = 0;
            ClearBootState();
            if (SaveStates.IsActive)
            {
                SaveStates.RefreshSaveStates();
            }
            MemoryCards.OnNavigatedTo();
            _inputRecordingPath = string.Empty;
            _inputFinishedReported = false;
            _lastInputError = string.Empty;
            IsInputRecording = false;
            IsInputPlaying = false;
            _playback?.Reset();
            _playback = null;
            IsPaused = false;
            _discs = null;
            _activeNetworkProfile = XemuLaunchSettings.NetworkProfileDefault;
            _gameFocused = false;
            _gameMinimized = false;
            _autoPause.Reset();
            OnPropertyChanged(nameof(ActiveCoreSummary));
            OnPropertyChanged(nameof(NetworkProfileText));
            OnPropertyChanged(nameof(ShowInsigniaSystemLinkWarning));
            SetPlaylistContext(null, 0);
            OnPropertyChanged(nameof(HasSaveStates));
            OnPropertyChanged(nameof(HasPlayback));
            OnPropertyChanged(nameof(SupportsMemoryUnits));
            OnPropertyChanged(nameof(SupportsXemuHdd));
            OnPropertyChanged(nameof(IsSecondaryCore));
            OnPropertyChanged(nameof(HasDiscChange));
            OnPropertyChanged(nameof(NextDiscHint));
            OnPropertyChanged(nameof(ShowExternalDisplayHint));
            OnPropertyChanged(nameof(OpenDiscHint));
            OnPropertyChanged(nameof(EjectDiscHint));
            OnPropertyChanged(nameof(RunStateLabel));
            EjectDiscCommand.NotifyCanExecuteChanged();
            StatusText = e.Faulted && !storageConflict ? "Faulted" : "Powered off";
            StatusDetail = storageConflict ? XemuCoreFaults.StorageOpenProblem : e.Message;
            CoreCrashDetails? crash = e.Faulted && !storageConflict
                ? CrashReports.ReadNewest(
                    SettingsStore.ResolveDirectory(),
                    DateTimeOffset.UtcNow - e.Uptime - TimeSpan.FromSeconds(5))
                : null;
            AddLog(
                storageConflict ? LogLevel.Warning : e.Faulted ? LogLevel.Error : LogLevel.Info,
                storageConflict ? XemuCoreFaults.StorageOpenProblem : e.Message,
                reportBug: !storageConflict,
                nativeSummary: e.Faulted && !storageConflict ? BuildCoreFaultSummary(e, crash) : null,
                nativeStackTrace: e.Faulted && !storageConflict ? crash?.StackTrace : null);
            if (storageConflict)
            {
                _crashGuard.AbortLaunch();
                ShowToast(XemuCoreFaults.StorageOpenProblem);
            }
            else if (e.Faulted)
            {
                if (RendererFallback.ShouldRestartWithOpenGl(
                        _activeRenderer, e.LogTail, e.Uptime))
                {
                    /* Record the failure so AUTO starts OpenGL next time. */
                    _rendererState = new RendererState(true, e.Message);
                    RendererStateStore.MarkVulkanFailed(e.Message);
                    /*
                     * A Vulkan launch has no GL context to fall back to after
                     * the window exists. Clear the launch marker, then start
                     * the same title again with OpenGL. The flag is consumed
                     * by StartCore.
                     */
                    _restartWithOpenGl = true;
                    _crashGuard.AbortLaunch();
                    AddLog(
                        LogLevel.Warning,
                        "Vulkan device initialization failed; restarting the console with OpenGL.",
                        reportBug: false);
                    GameEntry? restartGame = CurrentGame;
                    Dispatcher.UIThread.Post(
                        () => StartGame(restartGame),
                        DispatcherPriority.Background);
                    return;
                }

                _crashGuard.RecordCrash(e.Message);

                // The core wrote its own report before it died.
                if (crash is not null)
                {
                    AddLog(LogLevel.Info, "Core crash report: " + crash.Path, reportBug: false);
                }
            }
            else
            {
                _crashGuard.CompleteCleanStop();
                _safeModeActive = false;
            }

            if (!e.Faulted && !storageConflict && pendingRestartDiscPath is not null)
            {
                GameEntry? nextGame = pendingRestartGame;
                string nextDiscPath = pendingRestartDiscPath;
                int nextPlaylistIndex = pendingRestartPlaylistIndex;
                bool nextContinuation = pendingRestartContinuation;
                Dispatcher.UIThread.Post(
                    () => StartGame(nextGame, nextDiscPath, nextPlaylistIndex, nextContinuation),
                    DispatcherPriority.Background);
                return;
            }

            if (_closeWhenStopped)
            {
                _closeWhenStopped = false;
                // Re-enter Closing with the core fully stopped, so SDL can
                // destroy its window without waiting on this thread.
                _window?.Close();
            }
            else if (SessionPolicy.ShouldCloseAfterStop(Config, e.Faulted && !storageConflict))
            {
                _closeWhenStopped = true;
                _window?.Close();
            }
            else
            {
                // A closed game always returns to the game list, whether the
                // guest powered off or the user pressed Stop.
                NavigateTo(PageKind.Library);
            }
        });
    }

    private void PollCoreDiagnostics()
    {
        if (!IsRunning || _coreDiagnostics is not null || _diagnosticsPollAttempts >= 30)
        {
            return;
        }

        // Give the core time to bind its control channel before the first
        // attempt, so the UI thread does not pay the connect timeout.
        if (_core.Uptime < TimeSpan.FromSeconds(2))
        {
            return;
        }

        if (++_diagnosticsPollTicks < 10)
        {
            return;
        }

        _diagnosticsPollTicks = 0;
        _diagnosticsPollAttempts++;
        if (_core.TryGetDiagnostics(out CoreDiagnostics diagnostics))
        {
            _coreDiagnostics = diagnostics;
        }
    }

    private string BuildCoreFaultSummary(XemuCoreStoppedEventArgs stop, CoreCrashDetails? crash)
    {
        var builder = new StringBuilder();
        _ = builder.Append("Core: ")
            .AppendLine(CoreIdentity.Describe(_activeCoreCapabilities, _activeCoreId));
        _ = builder.Append("Core path: ").AppendLine(_activeCorePath);
        _ = builder.Append("Exit code: ")
            .AppendLine(stop.ExitCode.ToString(CultureInfo.InvariantCulture));
        _ = builder.Append("Uptime: ")
            .Append(stop.Uptime.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture))
            .AppendLine(" s");
        if (crash is not null)
        {
            _ = builder.AppendLine(crash.Summary);
        }

        string tail = stop.LogTail.Trim();
        if (tail.Length > 0)
        {
            _ = builder.AppendLine("=== Core log tail ===");
            _ = builder.AppendLine(tail);
        }

        if (_coreDiagnostics is { } diagnostics)
        {
            // The snapshot is taken at boot; its newest-crash field can name a
            // previous fault, so keep the current fault fields above it.
            _ = builder.AppendLine("=== Boot-time core diagnostics ===");
            _ = builder.AppendLine(diagnostics.ToReportText(includeCrashReport: false));
        }
        else
        {
            _ = builder.AppendLine("Core diagnostics: not available.");
        }

        return builder.ToString();
    }

    /// <summary>
    /// Builds the text written by the Activity page's export action. It carries
    /// host identity, the live core snapshot and the full in-app activity log;
    /// it never reads the console picture.
    /// </summary>
    /// <returns>A shareable diagnostics report.</returns>
    public string BuildDiagnosticsExport()
    {
        string logDirectory;
        try
        {
            logDirectory = AppDiagnostics.LogDirectory;
        }
        catch (InvalidOperationException)
        {
            logDirectory = DiagnosticsOptions.DefaultLogDirectory;
        }

        var builder = new StringBuilder();
        _ = builder.AppendLine("=== XGrid diagnostics export ===");
        _ = builder.Append("Date: ").AppendLine(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        _ = builder.Append("Version: ").AppendLine(AppLabel);
        _ = builder.Append("OS: ").AppendLine(RuntimeInformation.OSDescription);
        _ = builder.Append("Runtime: ").AppendLine(RuntimeInformation.FrameworkDescription);
        _ = builder.Append("Architecture: ").AppendLine(RuntimeInformation.ProcessArchitecture.ToString());
        _ = builder.Append("Processor count: ").AppendLine(Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
        _ = builder.Append("Settings: ").AppendLine(SettingsPath);
        _ = builder.Append("Log directory: ").AppendLine(logDirectory);
        _ = builder.Append("Data directory: ").AppendLine(SettingsStore.ResolveDirectory());
        CoreCapabilities? configured = ConfiguredCoreCapabilities();
        _ = builder.Append("Configured core: ").AppendLine(CoreIdentity.Describe(configured, ConfiguredCoreId));
        _ = builder.Append("Configured core features: ").AppendLine(CoreIdentity.Features(configured));
        _ = builder.Append("Core: ")
            .AppendLine(_activeCorePath.Length > 0
                ? CoreIdentity.Describe(_activeCoreCapabilities, _activeCoreId)
                : "not selected");
        _ = builder.Append("Core path: ").AppendLine(_activeCorePath.Length > 0 ? _activeCorePath : "not resolved");
        _ = builder.Append("Core features: ").AppendLine(CoreIdentity.Features(_activeCoreCapabilities));
        _ = builder.Append("Running: ").AppendLine(IsRunning ? CurrentGameTitle : "no");
        if (HostLoadText.Length > 0)
        {
            _ = builder.Append("Host load: ").AppendLine(HostLoadText);
        }

        if (_lastCoreStats is { } stats)
        {
            _ = builder.AppendLine("=== Core statistics ===");
            _ = builder.AppendLine(CoreStatisticsText.FormatPrimary(stats));
            string cache = CoreStatisticsText.FormatCache(stats);
            if (cache.Length > 0)
            {
                _ = builder.AppendLine(cache);
            }

            string audio = CoreStatisticsText.FormatAudio(stats);
            if (audio.Length > 0)
            {
                _ = builder.AppendLine(audio);
            }

            string input = CoreStatisticsText.FormatInput(stats);
            if (input.Length > 0)
            {
                _ = builder.AppendLine(input);
            }
        }
        else if (CoreStatsText.Length > 0)
        {
            _ = builder.AppendLine("=== Core statistics ===");
            _ = builder.AppendLine(CoreStatsText);
            if (CoreCacheText.Length > 0)
            {
                _ = builder.AppendLine(CoreCacheText);
            }

            if (CoreAudioText.Length > 0)
            {
                _ = builder.AppendLine(CoreAudioText);
            }

            if (CoreInputText.Length > 0)
            {
                _ = builder.AppendLine(CoreInputText);
            }
        }

        if (_coreDiagnostics is { } diagnostics)
        {
            _ = builder.AppendLine("=== Core diagnostics ===");
            _ = builder.AppendLine(diagnostics.ToReportText());
        }

        _ = builder.AppendLine("=== Activity ===");
        _ = builder.Append(LogTextFormatter.Format(LogEntries));
        return builder.ToString();
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        PollHostLoad();
        RetryStatisticsSubscription();
        PollSaveStates();
        ResumeDeferredStop();
        ResumeSessionWhenReady();
        ResumeBootStateWhenReady();
        PollSessionAutoSave();
        PollDiscChange();
        PollRecording();
        PollInputRecording();
        Tas.Poll();
        Memory.Poll();
        PollDiscordPresence();
        _displaySleep.Update(IsRunning && Config.PreventDisplaySleep);
        _gameMode.Update(IsRunning && Config.EnableGameMode);
        EvaluateAutoPause();
        PollCoreDiagnostics();
        SyncFastForwardFromCore();
        string? status = _netplay?.StatusText ?? _chihiroLink?.StatusText;
        if (status is not null
            && !string.Equals(status, NetplayStatusText, StringComparison.Ordinal))
        {
            NetplayStatusText = status;
        }

        // The core owns the picture, its pacing, filtering and overlay; the
        // shell only mirrors liveness so a crash is never silent.
        if (IsRunning && !_core.IsRunning)
        {
            IsRunning = false;
            Memory.OnSessionEnded();
            NavigateTo(PageKind.Library);
        }
    }

    /// <summary>
    /// Restores the session snapshot once the guest has finished the early boot
    /// and the save-state channel is idle. Loading during the first seconds of
    /// the retail boot trips a DSP state assertion in the core.
    /// </summary>
    private void ResumeSessionWhenReady()
    {
        if (_saveStates is not { IsSupported: true } runner
            || runner.IsBusy
            || _sessionResume?.TryTakeLoad(Environment.TickCount64) != true)
        {
            return;
        }

        string name = _sessionResume.FoundName
                      ?? _sessionSnapshotName
                      ?? SessionSnapshotNames.Primary;
        if (runner.TryLoadSession(name, out string problem))
        {
            _sessionSnapshotName = name;
            StatusDetail = "Resuming the saved session...";
            AddLog(LogLevel.Info, "Resuming the saved session...");
        }
        else
        {
            AddLog(LogLevel.Warning, "Could not resume the saved session: " + problem);
        }
    }

    /// <summary>Cancels an automatic resume that has not run yet after a manual machine action.</summary>
    private void CancelPendingSessionResume()
    {
        _sessionResume?.Cancel();
        _sessionResume = null;
    }

    /// <summary>Starts the automatic session snapshot schedule for a new session.</summary>
    private void StartSessionAutoSave()
    {
        _sessionAutoSavePending = false;
        long now = Environment.TickCount64;
        var schedule = new SessionAutoSaveSchedule(Config, now);
        if (!schedule.IsEnabled)
        {
            _sessionAutoSave = null;
            return;
        }

        schedule.Start(now);
        _sessionAutoSave = schedule;
    }

    /// <summary>
    /// Queues one automatic session snapshot when the pause or interval trigger
    /// is due. The core runs one save-state request at a time, so a busy runner
    /// simply leaves the trigger pending for the next UI tick.
    /// </summary>
    private void PollSessionAutoSave()
    {
        bool resumePending = _sessionResume is { IsPending: true } or { IsFound: true };
        if (_sessionAutoSave is null
            || _saveStates is not { IsSupported: true } runner
            || !IsRunning
            || _stopRequested
            || _sessionSavePending
            || _sessionAutoSavePending
            || _sessionDeleteAfterResume
            || runner.IsBusy
            || resumePending)
        {
            return;
        }

        long now = Environment.TickCount64;
        SessionAutoSaveReason reason = _sessionAutoSave.Peek(now, IsPaused);
        if (reason == SessionAutoSaveReason.None
            || !runner.TrySaveSession(NextSessionSnapshotName(runner), out _))
        {
            return;
        }

        _sessionAutoSave.Accepted(now, reason);
        _sessionAutoSavePending = true;
        AddLog(
            LogLevel.Info,
            reason == SessionAutoSaveReason.Pause
                ? "Autosaving the session state after pause..."
                : "Autosaving the session state at the configured interval...",
            reportBug: false);
        FrontendTrace.Write($"session autosave started ({reason})");
    }

    /// <summary>
    /// Mirrors the running save-state request into the status bar and manager
    /// while the core writes or restores a snapshot.
    /// </summary>
    private void UpdateSaveStatePending()
    {
        SaveStateRunner? runner = _saveStates;
        string pending = runner is { IsBusy: true, Operation: not XemuSaveStateOperation.Refresh } busy
            ? busy.PendingProgressText
            : string.Empty;
        if (string.Equals(SaveStatePendingText, pending, StringComparison.Ordinal))
        {
            return;
        }

        SaveStatePendingText = pending;
        SaveStates.RefreshPendingOperation();
    }

    /// <summary>
    /// Reports the finished save-state request, if one arrived. The core runs
    /// the work on its own loop, so the shell only reads the status.
    /// </summary>
    private void PollSaveStates()
    {
        UpdateSaveStatePending();
        SaveStateRunner? runner = _saveStates;
        if (runner is null)
        {
            return;
        }

        // The core sets its main loop up on its own thread a moment after it
        // starts, so the first list request is retried until it is accepted.
        if (_saveStatesNeedRefresh)
        {
            _saveStatesNeedRefresh = !runner.TryRefresh(out _);
        }

        SaveStateResult? result = runner.Poll();
        if (result is not null)
        {
            UpdateSaveStatePending();
        }

        if (result is null)
        {
            if (_sessionDeleteAfterResume && !runner.IsBusy)
            {
                _ = TryQueueNextSessionDelete(runner);
            }

            return;
        }

        XemuSaveStateOperation operation = runner.Operation;
        bool session = runner.IsSession;

        // A power-on refresh can reach the block layer before the HDD or the
        // snapshot store is open. Retry quietly instead of reporting a
        // transient failure that the next tick fixes.
        if (operation == XemuSaveStateOperation.Refresh)
        {
            if (!result.Succeeded
                && _saveStateRefreshFailures < MaxSaveStateRefreshAttempts)
            {
                _saveStateRefreshFailures++;
                _saveStatesNeedRefresh = true;
                FrontendTrace.Write(
                    $"save state refresh retry {_saveStateRefreshFailures}: {result.Message}");
                return;
            }

            _saveStateRefreshFailures = 0;

            if (result.Succeeded)
            {
                SyncSaveStateMetadata(runner);
                HandleBootStateRefresh(runner);
            }
            else
            {
                // No refresh will arrive, so a pending resume can never run.
                _sessionResume?.Cancel();
                _sessionResume = null;
            }

            // Resume detection must run on the refresh result here; the
            // refresh branch returns below, so a later block would never see
            // the completion.
            bool retryingResume = false;
            SessionResumeTracker? resume = _sessionResume;
            if (resume is not null && result.Succeeded)
            {
                (SessionResumeStep step, string? mismatch) =
                    resume.HandleRefresh(runner.Names, DescribeSessionMismatch);
                switch (step)
                {
                    case SessionResumeStep.Retry:
                        _saveStatesNeedRefresh = true;
                        retryingResume = true;
                        break;
                    case SessionResumeStep.Load:
                        AddLog(
                            LogLevel.Info,
                            "Saved session found; it will resume after the console boots.");
                        break;
                    case SessionResumeStep.Incompatible:
                        AddLog(
                            LogLevel.Warning,
                            "Not resuming the saved session: " + mismatch,
                            reportBug: false);
                        ShowToast("The saved session was not resumed.");
                        break;
                    case SessionResumeStep.NotFound:
                        AddLog(LogLevel.Info, "No saved session to resume.");
                        break;
                }
            }

            if (!retryingResume)
            {
                // Bookkeeping, not a player action. A core without a snapshot
                // store is a configuration problem, so keep it out of bug reports.
                AddLog(
                    result.Succeeded ? LogLevel.Info : LogLevel.Warning,
                    result.Message,
                    reportBug: false);
                FrontendTrace.Write(
                    $"save state refresh {(result.Succeeded ? "ok" : "failed")} - {result.Message}");
            }

            return;
        }

        bool autoSave = session
                        && operation == XemuSaveStateOperation.Save
                        && _sessionAutoSavePending;
        if (autoSave)
        {
            _sessionAutoSavePending = false;
            bool committed = false;
            string commitProblem = string.Empty;
            if (result.Succeeded)
            {
                // The sidecar is the commit point for a new generation, so the
                // previous snapshot is never removed by an interrupted save.
                committed = TryCommitSessionSnapshot(runner.Name, out commitProblem);
            }

            if (result.Succeeded && committed)
            {
                AddLog(LogLevel.Info, "Saved the automatic session state.", reportBug: false);
                _ = runner.TryRefresh(out _);
            }
            else if (result.Succeeded)
            {
                AddLog(
                    LogLevel.Warning,
                    "Saved the automatic session state but could not record it: " + commitProblem,
                    reportBug: false);
                _ = runner.TryRefresh(out _);
            }
            else
            {
                AddLog(
                    LogLevel.Warning,
                    "Could not autosave the session state: " + result.Message,
                    reportBug: false);
            }

            FrontendTrace.Write(
                $"session autosave {(result.Succeeded ? "ok" : "failed")}"
                + $"{(committed ? string.Empty : " (not committed)")} - "
                + (result.Succeeded ? commitProblem : result.Message));
            return;
        }

        bool automaticCleanup =
            session && operation == XemuSaveStateOperation.Delete && _sessionDeleteAfterResume;
        if (automaticCleanup)
        {
            if (!result.Succeeded)
            {
                _sessionDeleteQueue.Clear();
                _sessionDeleteAfterResume = false;
                AddLog(
                    LogLevel.Warning,
                    "Could not clear the resumed session snapshots: " + result.Message,
                    reportBug: false);
                _ = runner.TryRefresh(out _);
                return;
            }

            bool more = TryQueueNextSessionDelete(runner);
            FrontendTrace.Write($"resume cleanup delete {runner.Name}: ok");
            if (!more)
            {
                AddLog(LogLevel.Info, "Cleared the resumed session state.", reportBug: false);
                _ = runner.TryRefresh(out _);
            }

            return;
        }

        AddLog(result.Succeeded ? LogLevel.Info : LogLevel.Error, result.Message);
        FrontendTrace.Write(
            $"save state {operation} {(session ? runner.Name : "slot " + runner.Slot.ToString(CultureInfo.InvariantCulture))}: "
            + $"{(result.Succeeded ? "ok" : "failed")} - {result.Message}");
        ShowToast(result.Message);

        if (result.Succeeded && !session && operation == XemuSaveStateOperation.Save)
        {
            if (TryCommitSlotSnapshot(runner.Name, runner.Slot, out string commitProblem))
            {
                _ = CaptureSaveStatePreviewAsync(runner.Name);
                if (SaveStates.IsActive)
                {
                    SaveStates.RefreshSaveStates();
                }
            }
            else
            {
                AddLog(
                    LogLevel.Warning,
                    "Saved the state but could not record its metadata: " + commitProblem,
                    reportBug: false);
            }
        }

        if (result.Succeeded && !session && operation == XemuSaveStateOperation.Delete)
        {
            _slotStateStore.Remove(runner.Name);
            _slotPreviews.Delete(runner.Name);
            if (SaveStates.IsActive)
            {
                SaveStates.RefreshSaveStates();
            }
        }

        if (result.Succeeded && session && operation == XemuSaveStateOperation.Load)
        {
            // The resume state is one-shot: a successful load consumes both
            // generations, so the other one cannot be restored on the next
            // launch after the sidecar is gone.
            _sessionDeleteAfterResume = true;
            _sessionDeleteQueue.Clear();
            foreach (string name in SessionSnapshotNames.ResumeCleanupNames(
                         runner.Name,
                         runner.Names))
            {
                _sessionDeleteQueue.Enqueue(name);
            }

            _ = TryQueueNextSessionDelete(runner);
        }

        if (result.Succeeded && operation == XemuSaveStateOperation.Load)
        {
            // Save-state loads replace guest RAM. Active freeze toggles stay on
            // and are immediately re-written over the restored snapshot.
            _ = Memory.ReapplyFreezesAfterSaveStateLoadAsync();
        }

        if (session
            && operation == XemuSaveStateOperation.Save
            && _sessionSavePending)
        {
            _sessionSavePending = false;
            bool committed = false;
            if (result.Succeeded)
            {
                committed = TryCommitSessionSnapshot(runner.Name, out string commitProblem);
                if (!committed)
                {
                    AddLog(
                        LogLevel.Warning,
                        "Saved the session state but could not record it: " + commitProblem,
                        reportBug: false);
                }
            }

            StatusText = "Stopping";
            StatusDetail = committed
                ? "Session state saved. Powering off..."
                : result.Succeeded
                    ? "Session state saved but not recorded; powering off..."
                    : "Powering off without a new session state.";
            OnPropertyChanged(nameof(RunStateLabel));
            FinishInputTools();
            AddLog(LogLevel.Info, "Stopping the console.");
            _core.Stop();
            return;
        }

        if (result.Succeeded
            && session
            && operation == XemuSaveStateOperation.Delete)
        {
            _sessionStateStore.Delete();
            _sessionSnapshotName = null;
        }

        if (result.Succeeded
            && operation is XemuSaveStateOperation.Save or XemuSaveStateOperation.Delete)
        {
            _ = runner.TryRefresh(out _);
        }
    }

    /// <summary>Gets the newest managed save state that belongs to a library title.</summary>
    /// <param name="game">Library title.</param>
    /// <returns>The newest entry, or null when the title has no managed state.</returns>
    public SaveStateEntry? FindLastSaveState(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.TitleId == 0)
        {
            return null;
        }

        IReadOnlyList<SaveStateEntry> entries = ReadSaveStateEntries(out _);
        SaveStateEntry? newest = null;
        foreach (SaveStateEntry entry in entries)
        {
            if (entry.TitleId == game.TitleId
                && (newest is null || entry.SavedAtUtc > newest.SavedAtUtc))
            {
                newest = entry;
            }
        }

        return newest;
    }

    private bool TryCommitSlotSnapshot(string snapshotName, int slot, out string problem)
    {
        problem = string.Empty;
        uint titleId = CurrentTitleId;
        int parsedSlot = slot;
        if (SaveStateSlotNames.TryParse(snapshotName, out uint parsedTitleId, out int parsed))
        {
            if (parsedSlot == 0)
            {
                parsedSlot = parsed;
            }

            if (parsedTitleId != 0)
            {
                titleId = parsedTitleId;
            }
        }

        _ = _slotStateStore.TryLoad(out SaveStateCatalog catalog, out _);
        SaveStateEntry? existing = catalog.Find(snapshotName);
        GameEntry? session = _runningGame ?? CurrentGame;
        string title = session?.Title
                       ?? (titleId == 0
                           ? "Xbox dashboard"
                           : string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}"));
        var entry = new SaveStateEntry
        {
            SnapshotName = snapshotName,
            TitleId = titleId,
            XbeVersion = session?.XbeVersion ?? 0,
            Title = title,
            Slot = parsedSlot,
            Label = existing?.Label
                    ?? (parsedSlot > 0
                        ? string.Create(CultureInfo.InvariantCulture, $"Slot {parsedSlot}")
                        : string.Empty),
            StoreFingerprint = SaveStateStoreFingerprint.Compute(_activeSnapshotStorePath),
            StorePath = _activeSnapshotStorePath,
            CoreVersion = _activeCoreVersion,
            CoreBuild = _activeCoreBuild,
            CoreId = _activeCoreId,
            DiscPath = session?.LaunchPath ?? string.Empty,
            HddPath = _activeHddPath,
            PreviewPath = existing?.PreviewPath ?? string.Empty,
            SavedAtUtc = DateTimeOffset.UtcNow,
            SnapshotBytes = _saveStates?.SnapshotSize(snapshotName) ?? 0,
        };

        if (!_slotStateStore.Upsert(entry))
        {
            problem = "xemu/xgrid-slots.json could not be written";
            return false;
        }

        return true;
    }

    private void SyncSaveStateMetadata(SaveStateRunner runner)
    {
        if (!_slotStateStore.TryLoad(out SaveStateCatalog catalog, out _))
        {
            return;
        }

        bool changed = false;
        foreach (SaveStateSnapshot snapshot in runner.Snapshots)
        {
            SaveStateEntry? entry = catalog.Find(snapshot.Name);
            if (entry is not null && snapshot.VmStateBytes > 0 && entry.SnapshotBytes != snapshot.VmStateBytes)
            {
                entry.SnapshotBytes = snapshot.VmStateBytes;
                changed = true;
            }
        }

        IReadOnlyList<string> removedPreviews = _slotPreviews.Prune(catalog.Items);
        var removed = new HashSet<string>(removedPreviews, StringComparer.OrdinalIgnoreCase);
        foreach (SaveStateEntry entry in catalog.Items)
        {
            if (!string.IsNullOrWhiteSpace(entry.PreviewPath)
                && (removed.Contains(entry.PreviewPath) || !File.Exists(entry.PreviewPath)))
            {
                entry.PreviewPath = string.Empty;
                changed = true;
            }
        }

        if (changed)
        {
            _ = _slotStateStore.Save(catalog);
        }

        if (SaveStates.IsActive)
        {
            SaveStates.RefreshSaveStates();
        }
    }

    private void HandleBootStateRefresh(SaveStateRunner runner)
    {
        if (_bootStateName is null || !IsRunning)
        {
            return;
        }

        if (!ContainsSnapshot(runner.Names, _bootStateName))
        {
            if (_bootStateAttempts++ < MaxSessionLoadAttempts)
            {
                _saveStatesNeedRefresh = true;
            }
            else
            {
                AddLog(
                    LogLevel.Warning,
                    $"The save state '{SaveStateSlotNames.Describe(_bootStateName)}' was not found in this store.",
                    reportBug: false);
                ShowToast("The selected save state was not found.");
                ClearBootState();
            }

            return;
        }

        _bootStateFound = true;
        if (_bootStateMetadata is not null)
        {
            string? mismatch = _bootStateMetadata.DescribeIncompatibility(
                _activeCoreVersion,
                _activeCoreBuild,
                CurrentTitleId,
                SaveStateStoreFingerprint.Compute(_activeSnapshotStorePath),
                _activeSnapshotStorePath,
                xbeVersion: CurrentXbeVersion,
            coreId: _activeCoreId);
            if (mismatch is not null)
            {
                AddLog(
                    LogLevel.Warning,
                    "Not loading the selected save state: " + mismatch,
                    reportBug: false);
                ShowToast("The selected save state does not match this launch.");
                ClearBootState();
            }
        }
    }

    private void ResumeBootStateWhenReady()
    {
        if (_bootStateName is null
            || !_bootStateFound
            || Environment.TickCount64 < _bootStateNotBefore
            || _saveStates is not { IsSupported: true } runner
            || runner.IsBusy)
        {
            return;
        }

        string name = _bootStateName;
        if (!runner.TryLoadNamed(name, out string problem))
        {
            AddLog(
                LogLevel.Warning,
                "Could not restore the selected save state: " + problem,
                reportBug: false);
            ShowToast("The selected save state was not restored.");
        }
        else
        {
            StatusDetail = "Restoring the selected save state...";
            AddLog(
                LogLevel.Info,
                $"Restoring save state '{SaveStateSlotNames.Describe(name)}'...");
        }

        ClearBootState();
    }

    private void ClearBootState()
    {
        _bootStateName = null;
        _bootStateMetadata = null;
        _bootStateNotBefore = 0;
        _bootStateAttempts = 0;
        _bootStateFound = false;
        _bootStateArmed = false;
    }

    private async Task CaptureSaveStatePreviewAsync(string snapshotName)
    {
        string directory = ScreenshotNaming.Directory(SettingsStore.ResolveDirectory());
        try
        {
            _ = Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Debug(exception, "Could not create the screenshots folder for a save-state preview");
            return;
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, ScreenshotNaming.FilePattern))
            {
                existing.Add(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Debug(exception, "Could not inspect the screenshots folder for a save-state preview");
        }

        DateTime requestedAt = DateTime.UtcNow;
        _previewScreenshotRequestedUtc = requestedAt;
        string? screenshot = null;
        try
        {
            if (!_core.TryRequestScreenshot())
            {
                return;
            }

            screenshot = await WaitForNewScreenshotAsync(
                    directory,
                    requestedAt,
                    existing,
                    TimeSpan.FromSeconds(5))
                .ConfigureAwait(false);
            if (screenshot is null)
            {
                Dispatcher.UIThread.Post(() => AddLog(
                    LogLevel.Info,
                    "The save-state preview was not captured in time.",
                    reportBug: false));
                return;
            }

            if (!_slotPreviews.TryCopy(screenshot, snapshotName, out string previewPath, out string problem))
            {
                Dispatcher.UIThread.Post(() => AddLog(
                    LogLevel.Warning,
                    "Could not store the save-state preview: " + problem,
                    reportBug: false));
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                _ = _slotStateStore.UpdatePreview(snapshotName, previewPath);
                if (SaveStates.IsActive)
                {
                    SaveStates.RefreshSaveStates();
                }
            });
        }
        finally
        {
            if (screenshot is not null)
            {
                try
                {
                    // The capture exists only to become a preview; keep the
                    // Screenshots page for player-requested F8 captures.
                    File.Delete(screenshot);
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or NotSupportedException)
                {
                    Log.Debug(exception, "Could not remove the temporary save-state screenshot");
                }
            }

            _previewScreenshotRequestedUtc = DateTime.MinValue;
        }
    }

    internal static async Task<string?> WaitForNewScreenshotAsync(
        string directory,
        DateTime requestedAt,
        HashSet<string> existing,
        TimeSpan timeout)
    {
        DateTime deadline = requestedAt + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250).ConfigureAwait(false);
            string? newest = null;
            DateTime newestTime = DateTime.MinValue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, ScreenshotNaming.FilePattern))
                {
                    if (existing.Contains(file))
                    {
                        continue;
                    }

                    DateTime written = File.GetLastWriteTimeUtc(file);
                    if (written >= requestedAt.AddSeconds(-1) && written > newestTime)
                    {
                        newest = file;
                        newestTime = written;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Debug(exception, "Could not inspect the screenshots folder");
            }

            if (newest is not null)
            {
                return newest;
            }
        }

        return null;
    }

    private static bool ContainsSnapshot(IReadOnlyList<string> names, string name)
    {
        foreach (string candidate in names)
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string DescribeLaunch(XemuLaunchSettings launch, GameEntry? game)
    {
        string title = game?.Title ?? "Xbox dashboard";
        return $"{title}; core={launch.CoreFlavor}; renderer={launch.Renderer}; audio={launch.AudioBackend}; network={launch.NetworkProfile}";
    }

    private SessionStateMetadata BuildSessionStateMetadata(string snapshotName)
    {
        uint titleId = CurrentTitleId;
        return new SessionStateMetadata
        {
            CoreVersion = _activeCoreVersion,
            CoreBuild = _activeCoreBuild,
            CoreId = _activeCoreId,
            CorePath = _activeCorePath,
            TitleId = titleId,
            Title = CurrentGame?.Title
                    ?? (titleId == 0
                        ? "Xbox dashboard"
                        : string.Create(CultureInfo.InvariantCulture, $"Title {titleId:X8}")),
            DiscPath = CurrentGame?.LaunchPath ?? string.Empty,
            HddPath = _activeHddPath,
            SnapshotName = snapshotName,
            SavedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// Reads the session generation selected by the sidecar. A missing or
    /// unreadable sidecar returns null so the first refresh can resolve the
    /// generation from the snapshot list.
    /// </summary>
    private string? ReadSessionSnapshotName()
    {
        if (!_sessionStateStore.TryLoad(out SessionStateMetadata metadata))
        {
            return null;
        }

        return SessionSnapshotNames.IsSession(metadata.SnapshotName)
            ? metadata.SnapshotName
            : null;
    }

    /// <summary>
    /// Queues the next delete in the one-shot resume cleanup. Both session
    /// generations are removed before the sidecar, because leaving one behind
    /// without a sidecar would make a later launch resume the old state again.
    /// </summary>
    /// <returns>True while cleanup still has work queued or in flight.</returns>
    private bool TryQueueNextSessionDelete(SaveStateRunner runner)
    {
        if (_sessionDeleteQueue.Count == 0)
        {
            _sessionStateStore.Delete();
            _sessionSnapshotName = null;
            _sessionDeleteAfterResume = false;
            return false;
        }

        string name = _sessionDeleteQueue.Peek();
        if (!runner.TryDeleteSession(name, out _))
        {
            return true;
        }

        _sessionDeleteQueue.Dequeue();
        return true;
    }

    /// <summary>
    /// Returns the generation a save should write. The sidecar pointer wins;
    /// otherwise the current snapshot list is used, so a save never targets
    /// the only existing generation.
    /// </summary>
    private string NextSessionSnapshotName(SaveStateRunner runner)
    {
        string current = SessionSnapshotNames.ResolveCurrent(runner.Names, _sessionSnapshotName);
        return SessionSnapshotNames.Next(current);
    }

    /// <summary>
    /// Records a completed session save. The sidecar is written first and only
    /// then becomes the current generation, so a failure leaves the previous
    /// snapshot selected and resumable.
    /// </summary>
    private bool TryCommitSessionSnapshot(string snapshotName, out string problem)
    {
        problem = string.Empty;
        if (!SessionSnapshotNames.IsSession(snapshotName))
        {
            problem = "the completed snapshot name is not recognised";
            return false;
        }

        if (!_sessionStateStore.Save(BuildSessionStateMetadata(snapshotName)))
        {
            problem = "the session sidecar could not be written";
            return false;
        }

        _sessionSnapshotName = snapshotName;
        return true;
    }

    private string? DescribeSessionMismatch()
    {
        if (!_sessionStateStore.Exists)
        {
            // Snapshots written before the sidecar existed stay resumable.
            return null;
        }

        if (!_sessionStateStore.TryLoad(out SessionStateMetadata metadata))
        {
            return "the session sidecar could not be read";
        }

        return metadata.DescribeIncompatibility(
            _activeCoreVersion,
            CurrentGame?.TitleId ?? 0,
            _activeHddPath,
            _activeCoreBuild,
            _activeCoreId);
    }

    private static bool CoverSettingsChanged(CoverSettings previous, CoverSettings current)
    {
        return !string.Equals(previous.Directory, current.Directory, StringComparison.OrdinalIgnoreCase)
               || !string.Equals(
                   previous.ChihiroDirectory,
                   current.ChihiroDirectory,
                   StringComparison.OrdinalIgnoreCase)
               || previous.UseOnline != current.UseOnline
               || previous.AutoDownload != current.AutoDownload
               || !string.Equals(previous.CatalogUrl, current.CatalogUrl, StringComparison.OrdinalIgnoreCase)
               || previous.FuzzyMatching != current.FuzzyMatching
               || previous.StripAnnotations != current.StripAnnotations
               || Math.Abs(previous.FuzzyThreshold - current.FuzzyThreshold) > 0.0001;
    }

    private void NotifyConfigChanged()
    {
        OnPropertyChanged(nameof(IsBiosReady));
        OnPropertyChanged(nameof(NeedsSetup));
        OnPropertyChanged(nameof(SettingsPath));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(RendererLabel));
        OnPropertyChanged(nameof(ShowExternalDisplayHint));
        OnPropertyChanged(nameof(ShowDonationBanner));
        OnPropertyChanged(nameof(ShowFpsOverlay));
        OnPropertyChanged(nameof(ShowDiagnosticOverlay));
        OnPropertyChanged(nameof(ShowStatsOverlay));
        OnPropertyChanged(nameof(ShowInputOverlay));
        OnPropertyChanged(nameof(OverlayPosition));
        OnPropertyChanged(nameof(OverlayScale));
        OnPropertyChanged(nameof(OverlayOpacity));
        OnPropertyChanged(nameof(OverlayDetail));
        OnPropertyChanged(nameof(OverlayUpdateMilliseconds));
        OnPropertyChanged(nameof(OverlayMargin));
        OnPropertyChanged(nameof(ShortcutMap));
        OnPropertyChanged(nameof(UiScalePercent));
        StopSessionCommand.NotifyCanExecuteChanged();
    }

    private void OnToastTick(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        IsToastVisible = false;
    }

    private void OnAppNotificationTick(object? sender, EventArgs e)
    {
        _appNotificationTimer.Stop();
        IsAppNotificationVisible = false;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceQuit && _tray?.IsActive == true
            && TrayPolicy.DecideClose(Config, trayActive: true, forceQuit: false) == TrayCloseDecision.HideToTray)
        {
            e.Cancel = true;
            _window?.Hide();
            return;
        }

        // The core destroys its own GL window on its thread. That thread sends
        // window messages to the shell's UI thread, so blocking here to wait
        // for the core would deadlock until the stop timeout. Let the window
        // close once the core has reported that it stopped.
        if (_core.IsRunning)
        {
            if (!_closeWhenStopped)
            {
                e.Cancel = true;
                _closeWhenStopped = true;
                StopSession();
                return;
            }

            // A second close request while the core is still stopping is the
            // user's escape hatch: Dispose applies its bounded timeout and the
            // window closes regardless.
        }

        Shutdown();
    }
}
