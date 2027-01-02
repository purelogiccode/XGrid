using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>User-facing emulator configuration, persisted as JSON.</summary>
/// <remarks>
/// The shell drives the XGrid core; settings that only ever applied to the
/// managed validation oracle (CPU/JIT switches, NV2A renderer, network backend
/// and the audio sink) are not part of this model. The oracle keeps its own
/// command line in <c>XGrid.Cli</c>.
/// </remarks>
public sealed class EmulatorSettings
{
    /// <summary>The settings schema written by this build.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Gets or sets the settings schema version. A file from a newer schema is
    /// backed up and not loaded, so unknown fields are never silently dropped.
    /// </summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Gets or sets the MCPX BIOS image path (required to power on).</summary>
    public string BiosPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional 512-byte MCPX boot ROM path.</summary>
    public string McpxRomPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional 256-byte EEPROM image path.</summary>
    public string EepromPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional hard-disk image path.</summary>
    public string HddPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the disc image or extracted game folder inserted at power-on.</summary>
    public string DvdPath { get; init; } = string.Empty;

    /// <summary>Gets or sets the guest RAM size in megabytes (64 retail, 128 debug kit, 256 experimental).</summary>
    public int RamMb { get; set; } = 64;

    /// <summary>Gets or sets a value indicating whether the Xbox boot animation is skipped.</summary>
    public bool SkipBootAnimation { get; set; }

    /// <summary>Gets or sets a value indicating whether the core uses hardware-accelerated FPU emulation.</summary>
    public bool HardFpu { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the core writes compiled shaders to disk.</summary>
    public bool CacheShaders { get; set; } = true;

    /// <summary>
    /// Gets or sets the optional CPU clock cap: <c>off</c> (uncapped host
    /// speed), <c>stock</c> (733 MHz) or <c>boost</c> (1.4 GHz). Applies on the
    /// next launch; guest timers and the reported CPU frequency are unchanged.
    /// </summary>
    public string CpuClock { get; set; } = XemuCpuClock.Off;

    /// <summary>Gets or sets how many decoded disc blocks the core prefetches after a sequential read.</summary>
    public int MediaReadahead { get; set; } = DefaultMediaReadahead;

    /// <summary>Default number of decoded disc blocks prefetched by the core.</summary>
    public const int DefaultMediaReadahead = 2;

    /// <summary>Largest disc read-ahead block count the core accepts.</summary>
    public const int MaxMediaReadahead = 4;

    /// <summary>
    /// Gets or sets the presentation filter. The core applies it in its final
    /// blit; the shell never processes picture pixels.
    /// </summary>
    public string Filter { get; set; } = XemuPresentationFilter.Nearest;

    /// <summary>
    /// Gets or sets a value indicating whether user-supplied per-title patch
    /// files in the shell's <c>patches</c> folder are applied after a matching
    /// title starts.
    /// </summary>
    public bool ApplyPatches { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the frame-rate
    /// overlay over the console picture.
    /// </summary>
    public bool ShowFpsOverlay { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the diagnostics
    /// overlay over the console picture.
    /// </summary>
    public bool ShowDiagnosticOverlay { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the 5DO-style
    /// statistics overlay over the console picture.
    /// </summary>
    public bool ShowStatsOverlay { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the core draws the pad input
    /// display overlay over the console picture.
    /// </summary>
    public bool ShowInputOverlay { get; set; }

    /// <summary>The overlay corner: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.</summary>
    public int OverlayPosition { get; set; }

    /// <summary>The overlay glyph scale: 0 automatic, 1 to 4 fixed.</summary>
    public int OverlayScale { get; set; }

    /// <summary>The overlay panel background opacity, 20 to 100 percent.</summary>
    public int OverlayOpacity { get; set; } = 75;

    /// <summary>The overlay detail level: 0 compact, 1 standard graphs, 2 every graph.</summary>
    public int OverlayDetail { get; set; } = 1;

    /// <summary>The minimum overlay update interval in milliseconds, 100 to 2000.</summary>
    public int OverlayUpdateMilliseconds { get; set; } = 250;

    /// <summary>The overlay distance from the picture edge in pixels, 0 to 96.</summary>
    public int OverlayMargin { get; set; } = 12;

    /// <summary>
    /// Gets or sets a value indicating whether the core process runs at high
    /// priority. The shell applies this on Windows; an unsupported or denied
    /// request leaves the normal priority in place.
    /// </summary>
    public bool HighPriorityCore { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the console powers on when the
    /// shell opens. A command-line autostart still wins.
    /// </summary>
    public bool PowerOnAtStartup { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the shell stays open after the
    /// console powers off. False closes the window after a normal shutdown.
    /// </summary>
    public bool StayOpenAfterPowerOff { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether powering off or closing the shell
    /// saves a session snapshot before the core stops.
    /// </summary>
    public bool SaveStateOnExit { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether powering on from the Power On /
    /// Off command restores the session snapshot written by
    /// <see cref="SaveStateOnExit"/>.
    /// </summary>
    public bool ResumeStateOnStart { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the shell writes the automatic
    /// session snapshot when the console pauses. The snapshot is the same
    /// rotating session state used by save-on-exit and resume-on-start.
    /// </summary>
    public bool AutoSaveStateOnPause { get; set; }

    /// <summary>
    /// Gets or sets how often the shell writes the automatic session snapshot
    /// while the console runs. Zero disables the interval; the maximum is
    /// <see cref="MaxAutoSaveIntervalMinutes"/>.
    /// </summary>
    public int AutoSaveStateIntervalMinutes { get; set; }

    /// <summary>The largest automatic session autosave interval in minutes.</summary>
    public const int MaxAutoSaveIntervalMinutes = 120;

    /// <summary>Gets the number of memory-unit slots (four players, A and B).</summary>
    public const int MemoryCardSlotCount = 8;

    /// <summary>
    /// Gets or sets the memory-unit image paths, player-major: index 0 is
    /// player 1 slot A, index 1 is player 1 slot B, and so on. An empty entry
    /// leaves that slot unused.
    /// </summary>
    public string[] MemoryCards { get; set; } = new string[MemoryCardSlotCount];

    /// <summary>Gets or sets the Xbox Live Communicator headset configuration.</summary>
    public CommunicatorSettings Communicator { get; set; } = new();

    /// <summary>Gets the player-1 keyboard and gamepad configuration.</summary>
    public InputSettings Input { get; set; } = new();

    /// <summary>Gets or sets the graphics configuration.</summary>
    public GraphicsSettings Graphics { get; set; } = new();

    /// <summary>Gets or sets the core-side recording options.</summary>
    public RecordingSettings Recording { get; set; } = new();

    /// <summary>Gets or sets the EEPROM region, language and video-standard profile.</summary>
    public EepromSettings Eeprom { get; set; } = new();

    /// <summary>Gets or sets the audio configuration.</summary>
    public AudioSettings Audio { get; set; } = new();

    /// <summary>Gets or sets the Sega Chihiro configuration.</summary>
    public ChihiroSettings Chihiro { get; set; } = new();

    /// <summary>Gets or sets the Xbox System Link network-play options.</summary>
    public NetplaySettings Netplay { get; set; } = new();

    /// <summary>Gets or sets the per-launch network profile and Insignia resolvers.</summary>
    public NetworkSettings Network { get; set; } = new();

    /// <summary>Gets or sets the developer-only debugger options.</summary>
    public DeveloperSettings Developer { get; set; } = new();

    /// <summary>Gets or sets the configurable shell shortcut map.</summary>
    public ShortcutSettings Shortcuts { get; set; } = new();

    /// <summary>Theme key for the dark palette.</summary>
    public const string ThemeDark = "dark";

    /// <summary>Theme key for the light palette.</summary>
    public const string ThemeLight = "light";

    /// <summary>Theme key that follows the host theme.</summary>
    public const string ThemeSystem = "system";

    /// <summary>The smallest supported shell UI scale percentage.</summary>
    public const int MinUiScalePercent = 75;

    /// <summary>The largest supported shell UI scale percentage.</summary>
    public const int MaxUiScalePercent = 150;

    /// <summary>Gets or sets the shell theme key (<c>dark</c>, <c>light</c> or <c>system</c>).</summary>
    public string Theme { get; set; } = ThemeDark;

    /// <summary>Gets or sets the shell UI scale percentage (75 to 150; 100 is default).</summary>
    public int UiScalePercent { get; set; } = 100;

    /// <summary>
    /// Gets or sets a value indicating whether a minimized shell or game window
    /// automatically pauses a running console.
    /// </summary>
    public bool PauseWhenMinimized { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a running console pauses when
    /// neither the shell nor the game window has focus.
    /// </summary>
    public bool PauseWhenUnfocused { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the shell keeps the host display
    /// and system awake while a console session runs. On by default.
    /// </summary>
    public bool PreventDisplaySleep { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the shell keeps a tray icon.</summary>
    public bool EnableTrayIcon { get; set; }

    /// <summary>Gets or sets a value indicating whether minimizing hides the shell to the tray.</summary>
    public bool MinimizeToTray { get; set; }

    /// <summary>Gets or sets a value indicating whether closing the shell hides it to the tray.</summary>
    public bool CloseToTray { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether XGrid publishes its running title
    /// to local Discord Rich Presence. Off by default; no paths are sent.
    /// </summary>
    public bool DiscordRichPresence { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a running console requests the
    /// Linux Feral GameMode performance profile. Off by default; Linux only.
    /// </summary>
    public bool EnableGameMode { get; set; }

    /// <summary>Gets or sets the accent palette key.</summary>
    public string Accent { get; set; } = "Blue";

    /// <summary>
    /// Gets or sets the UI locale code, or <c>system</c> to follow the host
    /// locale. Locale selection never changes emulation settings.
    /// </summary>
    public string Language { get; set; } = Localizer.SystemLocale;

    /// <summary>User-facing label for the primary low-level emulation core.</summary>
    public const string LleCoreLabel = "LLE (Low Level Emulation Core)";

    /// <summary>User-facing label for the secondary high-level emulation core.</summary>
    public const string HleCoreLabel = "HLE (High Level Emulation Core)";

    /// <summary>Legacy selection: explicit path when set, otherwise primary.</summary>
    public const string CoreSelectionAuto = "auto";

    /// <summary>Use the primary low-level emulation core (LLE).</summary>
    public const string CoreSelectionPrimary = "primary";

    /// <summary>Use the secondary high-level emulation core (HLE).</summary>
    public const string CoreSelectionSecondary = "secondary";

    /// <summary>Use the binary in <see cref="XemuCorePath"/>.</summary>
    public const string CoreSelectionExplicit = "explicit";

    /// <summary>
    /// Gets or sets which core launches by default: <c>primary</c>,
    /// <c>secondary</c>, <c>explicit</c>, or legacy <c>auto</c>.
    /// </summary>
    public string CoreSelection { get; set; } = CoreSelectionAuto;

    /// <summary>
    /// Gets or sets an explicit core executable path. Used when
    /// <see cref="CoreSelection"/> is <c>explicit</c> (or legacy <c>auto</c>
    /// with a path set). Empty falls back to the packaged or development core.
    /// </summary>
    public string XemuCorePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the folders scanned by the game library.</summary>
    public List<string> LibraryFolders { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the library shows thumbnail
    /// tiles (the default) or the detailed row list.
    /// </summary>
    public bool LibraryGridView { get; set; } = true;

    /// <summary>Gets or sets the tile width used by the library grid.</summary>
    public double LibraryIconSize { get; set; } = 176;

    /// <summary>
    /// Gets or sets a value indicating whether the library uses the
    /// big-picture couch layout with large cover cards and a short action menu.
    /// </summary>
    public bool CouchLayout { get; set; }

    /// <summary>Gets or sets the saved platform filter: 0 all, 1 Xbox, 2 Chihiro.</summary>
    public int LibraryPlatformFilter { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether hovering a library card may show
    /// a lazy render-test screenshot or custom cover preview.
    /// </summary>
    public bool LibraryHoverPreviews { get; set; } = true;

    /// <summary>Gets or sets local and online cover-art options.</summary>
    public CoverSettings Covers { get; set; } = new();

    /// <summary>Gets or sets favorite library keys (title id or image path).</summary>
    public List<string> LibraryFavorites { get; set; } = [];

    /// <summary>Gets or sets accumulated play state keyed by title id or image path.</summary>
    public Dictionary<string, LibraryPlayRecord> LibraryPlayState { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets the XBE title id last resolved for each image path. The
    /// library scan is metadata-only, so this cache lets favorites and play
    /// time follow the title id without opening every disc again.
    /// </summary>
    public Dictionary<string, uint> LibraryTitleIds { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets the most recently launched games, newest first. Entries are
    /// informational; a missing file is ignored by the Library page.
    /// </summary>
    public List<RecentGame> RecentGames { get; set; } = [];

    /// <summary>
    /// Gets or sets the email address the user donated with. It is stored only
    /// on this computer and is sent only when checking donation status.
    /// </summary>
    public string DonationEmail { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether a donation was confirmed for
    /// <see cref="DonationEmail"/>. The donation banner is hidden while true.
    /// </summary>
    public bool HasDonated { get; set; }

    /// <summary>Gets or sets the UTC time of the last donation status check.</summary>
    public DateTime? DonationLastCheckedUtc { get; set; }

    /// <summary>
    /// Gets or sets per-game overrides. A key is either a launched image path
    /// (V1) or a title id written as <c>title:4D530002</c> (V2), which follows
    /// the title across paths and containers.
    /// </summary>
    public Dictionary<string, TitleOverride> TitleOverrides { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prefix that marks an override key as an XBE title id.</summary>
    public const string TitleIdKeyPrefix = "title:";

    /// <summary>Builds the override dictionary key for an XBE title id.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    public static string TitleIdKey(uint titleId)
    {
        return TitleIdKeyPrefix + titleId.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <summary>Returns true when an override key names a title id (not a path).</summary>
    /// <param name="key">Override dictionary key.</param>
    public static bool IsTitleIdKey(string key)
    {
        return key.StartsWith(TitleIdKeyPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses an override key written by <see cref="TitleIdKey"/>.</summary>
    /// <param name="key">Override dictionary key.</param>
    /// <param name="titleId">Parsed title id.</param>
    public static bool TryParseTitleIdKey(string key, out uint titleId)
    {
        titleId = 0;
        return IsTitleIdKey(key)
            && uint.TryParse(
            key.AsSpan(TitleIdKeyPrefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out titleId);
    }

    /// <summary>
    /// Returns the override for an image, preferring a title-id key (V2) and
    /// falling back to the image path (V1). A null title id means the caller
    /// could not read one (e.g. a CHD image), so only the path can match.
    /// </summary>
    /// <param name="gamePath">Launched ISO/CHD/XBE path.</param>
    /// <param name="titleId">XBE title id of the launched disc, when known.</param>
    public TitleOverride? FindTitleOverride(string? gamePath, uint? titleId = null)
    {
        Dictionary<string, TitleOverride> overrides = NullSafe.Value(
            TitleOverrides,
            new Dictionary<string, TitleOverride>(StringComparer.OrdinalIgnoreCase));
        if (overrides.Count == 0)
        {
            return null;
        }

        if (titleId is { } id && overrides.TryGetValue(TitleIdKey(id), out TitleOverride? byTitle))
        {
            return byTitle;
        }

        return string.IsNullOrWhiteSpace(gamePath)
            ? null
            : overrides.TryGetValue(NormalizeTitleKey(gamePath), out TitleOverride? value) ? value : null;
    }

    /// <summary>
    /// Canonicalizes an override key: title-id keys are rebuilt from their
    /// parsed value, path keys are made absolute.
    /// </summary>
    /// <param name="key">Raw override key.</param>
    public static string CanonicalTitleKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return TryParseTitleIdKey(key, out uint id) ? TitleIdKey(id) : NormalizeTitleKey(key);
    }

    /// <summary>Normalizes an image path into the override dictionary key.</summary>
    /// <param name="gamePath">Launched ISO/CHD/XBE path.</param>
    public static string NormalizeTitleKey(string gamePath)
    {
        ArgumentNullException.ThrowIfNull(gamePath);
        string trimmed = gamePath.Trim();
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log.Debug(exception, "The configured path is not valid: {Path}", trimmed);
            return trimmed;
        }
    }

    /// <summary>
    /// Returns an independent copy with the per-title override for
    /// <paramref name="gamePath"/> (or its title id, when known) applied, or a
    /// plain copy when there is none.
    /// </summary>
    /// <param name="gamePath">Launched ISO/CHD/XBE path (null for the dashboard).</param>
    /// <param name="titleId">XBE title id of the launched disc, when known.</param>
    public EmulatorSettings WithTitleOverride(string? gamePath, uint? titleId = null)
    {
        EmulatorSettings effective = Clone();
        TitleOverride? stored = FindTitleOverride(gamePath, titleId);
        if (stored is null)
        {
            return effective;
        }

        // The override came from disk or the settings page, so repair a copy
        // first: invalid values fall back to the global ones instead of
        // failing the launch, and the persisted row is never mutated.
        TitleOverride title = stored.Clone();
        title.Normalize();
        title.ApplyTo(effective);
        effective.Normalize();
        return effective;
    }

    /// <summary>Returns a human-readable label for a core selection key.</summary>
    /// <param name="selection">Selection key: primary, secondary, explicit or auto.</param>
    /// <param name="explicitPath">Explicit core path used by the explicit/auto rows.</param>
    /// <returns>A short label for settings and per-title fields.</returns>
    public static string CoreSelectionLabel(string? selection, string? explicitPath = null)
    {
        string normalized = NullSafe.Text(selection).Trim().ToLowerInvariant();
        if (string.Equals(normalized, CoreSelectionSecondary, StringComparison.Ordinal))
        {
            return HleCoreLabel;
        }

        if (string.Equals(normalized, CoreSelectionExplicit, StringComparison.Ordinal)
            || (!string.Equals(normalized, CoreSelectionPrimary, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(explicitPath)))
        {
            return string.IsNullOrWhiteSpace(explicitPath)
                ? "Explicit core (not set)"
                : "Explicit (" + explicitPath + ")";
        }

        return LleCoreLabel;
    }

    /// <summary>Creates an independent copy of these settings.</summary>
    public EmulatorSettings Clone()
    {
        var result = new EmulatorSettings
        {
            SchemaVersion = SchemaVersion,
            BiosPath = BiosPath,
            McpxRomPath = McpxRomPath,
            EepromPath = EepromPath,
            HddPath = HddPath,
            DvdPath = DvdPath,
            RamMb = RamMb,
            SkipBootAnimation = SkipBootAnimation,
            HardFpu = HardFpu,
            CacheShaders = CacheShaders,
            CpuClock = CpuClock,
            MediaReadahead = MediaReadahead,
            Accent = Accent,
            Language = Language,
            CoreSelection = CoreSelection,
            XemuCorePath = XemuCorePath,
            ShowFpsOverlay = ShowFpsOverlay,
            ShowDiagnosticOverlay = ShowDiagnosticOverlay,
            ShowStatsOverlay = ShowStatsOverlay,
            ShowInputOverlay = ShowInputOverlay,
            OverlayPosition = OverlayPosition,
            OverlayScale = OverlayScale,
            OverlayOpacity = OverlayOpacity,
            OverlayDetail = OverlayDetail,
            OverlayUpdateMilliseconds = OverlayUpdateMilliseconds,
            OverlayMargin = OverlayMargin,
            HighPriorityCore = HighPriorityCore,
            PowerOnAtStartup = PowerOnAtStartup,
            StayOpenAfterPowerOff = StayOpenAfterPowerOff,
            SaveStateOnExit = SaveStateOnExit,
            ResumeStateOnStart = ResumeStateOnStart,
            AutoSaveStateOnPause = AutoSaveStateOnPause,
            AutoSaveStateIntervalMinutes = AutoSaveStateIntervalMinutes,
            Filter = Filter,
            ApplyPatches = ApplyPatches,
            Theme = Theme,
            UiScalePercent = UiScalePercent,
            PauseWhenMinimized = PauseWhenMinimized,
            PauseWhenUnfocused = PauseWhenUnfocused,
            PreventDisplaySleep = PreventDisplaySleep,
            EnableGameMode = EnableGameMode,
            EnableTrayIcon = EnableTrayIcon,
            MinimizeToTray = MinimizeToTray,
            CloseToTray = CloseToTray,
            DiscordRichPresence = DiscordRichPresence,
            Shortcuts = NullSafe.Value(Shortcuts, new ShortcutSettings()).Clone(),
            MemoryCards = NormalizeMemoryCards(MemoryCards),
            Communicator = NullSafe.Value(Communicator, new CommunicatorSettings()).Clone(),
            Input = NullSafe.Value(Input, new InputSettings()).Clone(),
            Graphics = NullSafe.Value(Graphics, new GraphicsSettings()).Clone(),
            Recording = NullSafe.Value(Recording, new RecordingSettings()).Clone(),
            Eeprom = NullSafe.Value(Eeprom, new EepromSettings()).Clone(),
            Audio = NullSafe.Value(Audio, new AudioSettings()).Clone(),
            Chihiro = NullSafe.Value(Chihiro, new ChihiroSettings()).Clone(),
            Netplay = NullSafe.Value(Netplay, new NetplaySettings()).Clone(),
            Network = NullSafe.Value(Network, new NetworkSettings()).Clone(),
            Developer = NullSafe.Value(Developer, new DeveloperSettings()).Clone(),
            LibraryFolders = [.. NullSafe.Value(LibraryFolders, new List<string>())],
            LibraryGridView = LibraryGridView,
            LibraryIconSize = LibraryIconSize,
            CouchLayout = CouchLayout,
            LibraryPlatformFilter = LibraryPlatformFilter,
            LibraryHoverPreviews = LibraryHoverPreviews,
            Covers = NullSafe.Value(Covers, new CoverSettings()).Clone(),
            LibraryFavorites = [.. NullSafe.Value(LibraryFavorites, new List<string>())],
            RecentGames = CloneRecentGames(),
            DonationEmail = NullSafe.Text(DonationEmail),
            HasDonated = HasDonated,
            DonationLastCheckedUtc = DonationLastCheckedUtc,
        };
        foreach (KeyValuePair<string, LibraryPlayRecord> pair in NullSafe.Value(
                     LibraryPlayState,
                     new Dictionary<string, LibraryPlayRecord>(StringComparer.OrdinalIgnoreCase)))
        {
            if (pair.Value is not null)
            {
                result.LibraryPlayState[pair.Key] = pair.Value.Clone();
            }
        }

        foreach (KeyValuePair<string, uint> pair in NullSafe.Value(
                     LibraryTitleIds,
                     new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)))
        {
            if (pair.Value != 0)
            {
                result.LibraryTitleIds[pair.Key] = pair.Value;
            }
        }
        foreach (KeyValuePair<string, TitleOverride> pair in NullSafe.Value(
                     TitleOverrides,
                     new Dictionary<string, TitleOverride>(StringComparer.OrdinalIgnoreCase)))
        {
            if (pair.Value is not null)
            {
                result.TitleOverrides[pair.Key] = pair.Value.Clone();
            }
        }

        return result;
    }

    private List<RecentGame> CloneRecentGames()
    {
        var result = new List<RecentGame>();
        foreach (RecentGame? entry in NullSafe.Value(RecentGames, new List<RecentGame>()))
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract -- settings JSON may contain null rows.
            if (entry is not null)
            {
                result.Add(entry.Clone());
            }
        }

        return result;
    }

    /// <summary>Clamps and repairs values loaded from disk.</summary>
    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        CoreSelection = NullSafe.Text(CoreSelection).Trim().ToLowerInvariant() switch
        {
            CoreSelectionPrimary => CoreSelectionPrimary,
            CoreSelectionSecondary => CoreSelectionSecondary,
            CoreSelectionExplicit => CoreSelectionExplicit,
            _ => CoreSelectionAuto,
        };
        RamMb = RamMb is 128 or 256 ? RamMb : 64;
        CpuClock = XemuCpuClock.Normalize(CpuClock);
        MediaReadahead = Math.Clamp(MediaReadahead, 0, MaxMediaReadahead);
        AutoSaveStateIntervalMinutes = Math.Clamp(
            AutoSaveStateIntervalMinutes,
            0,
            MaxAutoSaveIntervalMinutes);
        Filter = XemuPresentationFilter.Normalize(Filter);
        OverlayPosition = Math.Clamp(OverlayPosition, 0, 3);
        OverlayScale = Math.Clamp(OverlayScale, 0, 4);
        OverlayOpacity = Math.Clamp(OverlayOpacity, 20, 100);
        OverlayDetail = Math.Clamp(OverlayDetail, 0, 2);
        OverlayUpdateMilliseconds = Math.Clamp(OverlayUpdateMilliseconds, 100, 2000);
        OverlayMargin = Math.Clamp(OverlayMargin, 0, 96);
        MemoryCards = NormalizeMemoryCards(MemoryCards);
        Communicator = NullSafe.Value(Communicator, new CommunicatorSettings());
        Communicator.Normalize();
        Input = NullSafe.Value(Input, new InputSettings());
        Graphics = NullSafe.Value(Graphics, new GraphicsSettings());
        Recording = NullSafe.Value(Recording, new RecordingSettings());
        Eeprom = NullSafe.Value(Eeprom, new EepromSettings());
        Audio = NullSafe.Value(Audio, new AudioSettings());
        Input.Normalize();
        Graphics.Normalize();
        Recording.Normalize();
        Eeprom.Normalize();
        Audio.Normalize();
        Chihiro = NullSafe.Value(Chihiro, new ChihiroSettings());
        Chihiro.Normalize();
        Netplay = NullSafe.Value(Netplay, new NetplaySettings());
        Netplay.Normalize();
        Network = NullSafe.Value(Network, new NetworkSettings());
        Network.Normalize();
        Developer = NullSafe.Value(Developer, new DeveloperSettings());
        Developer.Normalize();
        Shortcuts = NullSafe.Value(Shortcuts, new ShortcutSettings());
        Shortcuts.Normalize();
        Theme = NormalizeTheme(Theme);
        UiScalePercent = Math.Clamp(UiScalePercent, MinUiScalePercent, MaxUiScalePercent);
        if (string.IsNullOrWhiteSpace(Accent))
        {
            Accent = "Blue";
        }

        Language = NullSafe.Text(Language).Trim();
        if (Language.Length == 0 || !Localizer.IsSupported(Language))
        {
            Language = Localizer.SystemLocale;
        }

        LibraryFolders = NullSafe.Value(LibraryFolders, []);
        LibraryFolders.RemoveAll(string.IsNullOrWhiteSpace);
        LibraryIconSize = double.IsFinite(LibraryIconSize) && LibraryIconSize > 0
            ? Math.Clamp(LibraryIconSize, 128, 384)
            : 176;
        LibraryPlatformFilter = Math.Clamp(LibraryPlatformFilter, 0, 2);
        Covers = NullSafe.Value(Covers, new CoverSettings());
        Covers.Normalize();

        var favorites = new List<string>();
        var favoriteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string favorite in NullSafe.Value(LibraryFavorites, new List<string>()))
        {
            if (string.IsNullOrWhiteSpace(favorite))
            {
                continue;
            }

            string key = CanonicalTitleKey(favorite);
            if (key.Length > 0 && favoriteKeys.Add(key))
            {
                favorites.Add(key);
            }
        }

        LibraryFavorites = favorites;

        var playState = new Dictionary<string, LibraryPlayRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, LibraryPlayRecord> pair in NullSafe.Value(
                     LibraryPlayState,
                     new Dictionary<string, LibraryPlayRecord>(StringComparer.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                continue;
            }

            string key = CanonicalTitleKey(pair.Key);
            if (key.Length > 0)
            {
                playState[key] = pair.Value;
            }
        }

        LibraryPlayState = playState;

        var titleIds = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, uint> pair in NullSafe.Value(
                     LibraryTitleIds,
                     new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)))
        {
            if (pair.Value == 0 || string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            string key = NormalizeTitleKey(pair.Key);
            if (key.Length > 0)
            {
                titleIds[key] = pair.Value;
            }
        }

        LibraryTitleIds = titleIds;
        DonationEmail = NullSafe.Text(DonationEmail).Trim();

        var recent = new List<RecentGame>(NullSafe.Value(RecentGames, []).Count);
        foreach (RecentGame? entry in NullSafe.Value(RecentGames, []))
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract -- settings JSON may contain null rows.
            if (entry is null || string.IsNullOrWhiteSpace(entry.Path))
            {
                continue;
            }

            entry.Path = entry.Path.Trim();
            entry.Title = string.IsNullOrWhiteSpace(entry.Title)
                ? Path.GetFileNameWithoutExtension(entry.Path)
                : entry.Title.Trim();
            recent.Add(entry);
        }

        recent.Sort(static (left, right) => right.LastPlayedUtc.CompareTo(left.LastPlayedUtc));
        var recentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trimmedRecent = new List<RecentGame>(Math.Min(recent.Count, RecentGame.MaxEntries));
        foreach (RecentGame entry in recent)
        {
            if (!recentPaths.Add(entry.Path))
            {
                continue;
            }

            trimmedRecent.Add(entry);
            if (trimmedRecent.Count >= RecentGame.MaxEntries)
            {
                break;
            }
        }

        RecentGames = trimmedRecent;

        var overrides = new Dictionary<string, TitleOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, TitleOverride> pair in NullSafe.Value(
                     TitleOverrides,
                     new Dictionary<string, TitleOverride>(StringComparer.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                continue;
            }

            TitleOverride value = pair.Value;
            value.Normalize();
            if (value.IsEmpty)
            {
                continue;
            }

            // A title key that does not parse can never match a launch;
            // dropping it is better than expanding it into a bogus path.
            if (IsTitleIdKey(pair.Key) && !TryParseTitleIdKey(pair.Key, out _))
            {
                continue;
            }

            overrides[CanonicalTitleKey(pair.Key)] = value;
        }

        TitleOverrides = overrides;
    }

    /// <summary>Returns the player-major index of one memory-unit slot.</summary>
    /// <param name="player">Controller port, 0 to 3.</param>
    /// <param name="slot">Expansion slot, 0 or 1.</param>
    public static int MemoryCardIndex(int player, int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(player, 3);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 1);
        return (player * 2) + slot;
    }

    /// <summary>Returns true when the required firmware image is present on disk.</summary>
    [JsonIgnore]
    public bool IsBiosReady => !string.IsNullOrWhiteSpace(BiosPath) && File.Exists(BiosPath);

    private static string NormalizeTheme(string? theme)
    {
        string value = NullSafe.Text(theme).Trim().ToLowerInvariant();
        return value is ThemeLight or ThemeSystem ? value : ThemeDark;
    }

    private static string[] NormalizeMemoryCards(string[]? cards)
    {
        var result = new string[MemoryCardSlotCount];
        if (cards is null)
        {
            return result;
        }

        for (int i = 0; i < result.Length; i++)
        {
            result[i] = i < cards.Length ? NullSafe.Text(cards[i]).Trim() : string.Empty;
        }

        return result;
    }

}
