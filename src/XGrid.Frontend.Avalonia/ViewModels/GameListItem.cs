using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// One library card or row. Holds the scanned entry, lazily decoded cover art,
/// favorite/play state, curation flags and optional online-cover metadata.
/// </summary>
public sealed class GameListItem : ObservableObject
{
    private readonly CoverArtCache _covers;

    private Bitmap? _cover;
    private string? _scannedCoverPath;
    private string? _customCoverPath;
    private bool _coverRequested;
    private bool _shown;
    private bool _isFavorite;
    private long _playtimeSeconds;
    private DateTime? _lastPlayedUtc;
    private DateTime? _dateAddedUtc;
    private int _launchCount;
    private string _regions;
    private string _year;
    private string _publisher = string.Empty;
    private string _developer = string.Empty;
    private string _genre = string.Empty;
    private string _description = string.Empty;
    private string _coverSource = string.Empty;
    private string _matchedCoverName = string.Empty;
    private double _coverScore;
    private int _players;
    private string _customTitle = string.Empty;
    private string _notes = string.Empty;
    private bool _hidden;
    private bool _completed;
    private bool _broken;
    private readonly HashSet<string> _collections = new(StringComparer.OrdinalIgnoreCase);
    private RenderTestResult? _renderTest;
    private Bitmap? _renderPreview;
    private string? _renderPreviewPath;
    private bool _renderPreviewRequested;
    private bool _hoverPreviews;

    /// <summary>Creates an item for a scanned game.</summary>
    /// <param name="game">Scanned entry.</param>
    /// <param name="launch">Launch callback.</param>
    /// <param name="toggleFavorite">Favorite callback.</param>
    /// <param name="covers">Shared cover decoder.</param>
    public GameListItem(
        GameEntry game,
        Action<GameEntry> launch,
        Action<GameListItem> toggleFavorite,
        CoverArtCache covers)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(toggleFavorite);
        ArgumentNullException.ThrowIfNull(covers);
        Game = game;
        _covers = covers;
        LaunchCommand = new RelayCommand(() => launch(Game));
        ToggleFavoriteCommand = new RelayCommand(() => toggleFavorite(this));

        CoverAnnotations annotations = CoverMatcher.ParseAnnotations(
            GameEntry.BaseName(game.Path, game.Format));
        _regions = string.Join(", ", annotations.Regions);
        _year = annotations.Year;
        _scannedCoverPath = game.CoverPath;
    }

    /// <summary>Gets the scanned entry.</summary>
    public GameEntry Game { get; }

    /// <summary>Gets the launch command.</summary>
    public IRelayCommand LaunchCommand { get; }

    /// <summary>Gets the favorite toggle command.</summary>
    public IRelayCommand ToggleFavoriteCommand { get; }

    /// <summary>Gets the full image path.</summary>
    public string Path => Game.Path;

    /// <summary>Gets the scanned title with region/language annotations removed.</summary>
    public string BaseTitle => CoverMatcher.StripAnnotations(Game.Title);

    /// <summary>Gets the display title: the user title when set, otherwise the scanned title.</summary>
    public string Title => _customTitle.Length > 0 ? _customTitle : BaseTitle;

    /// <summary>Gets the custom display title, or an empty string.</summary>
    public string CustomTitle => _customTitle;

    /// <summary>Gets a value indicating whether a custom display title is set.</summary>
    public bool HasCustomTitle => _customTitle.Length > 0;

    /// <summary>Gets the user notes, or an empty string.</summary>
    public string Notes => _notes;

    /// <summary>Gets a value indicating whether the game has notes.</summary>
    public bool HasNotes => _notes.Length > 0;

    /// <summary>Gets a value indicating whether the game is hidden from normal filters.</summary>
    public bool IsHidden => _hidden;

    /// <summary>Gets a value indicating whether the user marked the game completed.</summary>
    public bool IsCompleted => _completed;

    /// <summary>Gets a value indicating whether the user marked the game broken.</summary>
    public bool IsBroken => _broken;

    /// <summary>Gets a value indicating whether the game belongs to any collection.</summary>
    public bool IsUncategorized => _collections.Count == 0;

    /// <summary>Gets the number of collections that contain the game.</summary>
    public int CollectionCount => _collections.Count;

    /// <summary>Gets the container format label.</summary>
    public string FormatText => Game.FormatText;

    /// <summary>Gets the formatted image size.</summary>
    public string SizeText => Game.SizeText;

    /// <summary>Gets the image size in bytes.</summary>
    public long SizeBytes => Game.SizeBytesValue;

    /// <summary>Gets the certificate title id label, or an empty string.</summary>
    public string TitleIdText => Game.TitleIdText;

    /// <summary>Gets the short eight-character title id, or an empty string.</summary>
    public string ShortTitleIdText => Game.HasDistinctTitleId
        ? Game.TitleId.ToString("X8", CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>Gets a value indicating whether the game has a distinct title id.</summary>
    public bool HasDistinctTitleId => Game.HasDistinctTitleId;

    /// <summary>Gets a value indicating whether the title has a known Xbox Live mode.</summary>
    public bool IsInsigniaSupported => InsigniaCatalog.IsSupported(Game.TitleId, Game.Title);

    /// <summary>Gets the short badge text for a Live-enabled title.</summary>
    public string InsigniaBadgeText { get; } = "Live";

    /// <summary>Gets the explanatory tooltip for the Live badge.</summary>
    public string InsigniaDetail
    {
        get
        {
            InsigniaTitle? title = InsigniaCatalog.Find(Game.TitleId, Game.Title);
            return title is null
                ? string.Empty
                : "Xbox Live (Insignia) supported title: " + title.Name
                  + Environment.NewLine
                  + "Select Xbox Live (Insignia) under Settings > Network for a normal launch. System Link rooms use the local LAN bridge and do not apply the Insignia profile.";
        }
    }

    /// <summary>Gets the curated core suggestion for this title, or null.</summary>
    public CoreRecommendation? CoreRecommendation => CoreRecommendationCatalog.Find(Game.TitleId);

    /// <summary>Gets a value indicating whether the curated catalog suggests a core.</summary>
    public bool HasCoreRecommendation => CoreRecommendation is not null;

    /// <summary>Gets the heading of the curated core suggestion.</summary>
    public string CoreRecommendationHeading => CoreRecommendation is { } recommendation
        ? "Recommended core: " + recommendation.CoreLabel
        : string.Empty;

    /// <summary>Gets the reason recorded for the curated core suggestion.</summary>
    public string CoreRecommendationReason => CoreRecommendation?.Reason ?? string.Empty;

    /// <summary>Gets the reminder that the suggestion never applies itself.</summary>
    public string CoreRecommendationNote => HasCoreRecommendation
        ? "Suggestion only. An explicit Core choice for this title, or the global Settings selection when set to Inherit, still decides what launches."
        : string.Empty;

    /// <summary>Gets the XBE certificate region mask as a readable label, or an empty string.</summary>
    public string CertificateRegionText
    {
        get
        {
            uint mask = Game.GameRegion & 0x7FFFFFFFu;
            if (mask == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>(4);
            if ((mask & 1) != 0)
            {
                parts.Add("NTSC-U");
            }

            if ((mask & 2) != 0)
            {
                parts.Add("NTSC-J");
            }

            if ((mask & 4) != 0)
            {
                parts.Add("PAL");
            }

            if ((Game.GameRegion & 0x80000000u) != 0)
            {
                parts.Add("Manufacturing");
            }

            return string.Join(", ", parts);
        }
    }

    /// <summary>Gets the XBE certificate version as text, or an empty string.</summary>
    public string XbeVersionText => Game.XbeVersion == 0
        ? string.Empty
        : Game.XbeVersion.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the number of discs in a playlist, or 1 for a single image.</summary>
    public int DiscCount => Game.Format == GameFormat.M3u ? Game.DiscCount : 1;

    /// <summary>Gets the disc count label, or an empty string for a single image.</summary>
    public string DiscCountText => Game.Format == GameFormat.M3u
        ? Game.DiscCount.ToString(CultureInfo.InvariantCulture) + " discs"
        : string.Empty;

    /// <summary>Gets the containing folder.</summary>
    public string Folder => Game.Folder;

    /// <summary>Gets a value indicating whether the image can be inserted as a disc.</summary>
    public bool IsLaunchable => Game.IsLaunchable;

    /// <summary>Gets a value indicating whether this is a Sega Chihiro netboot image.</summary>
    public bool IsChihiro => Game.IsChihiro;

    /// <summary>Gets a value indicating whether the entry is a loose XBE.</summary>
    public bool IsExecutable => Game.Format == GameFormat.Xbe;

    /// <summary>Gets the stable library-state key.</summary>
    public string LibraryKey => Game.LibraryKey;

    /// <summary>Gets the decoded cover, or null while it is loading or absent.</summary>
    public Bitmap? Cover => _cover;

    /// <summary>Gets a value indicating whether a cover bitmap is ready.</summary>
    public bool HasCover => _cover is not null;

    /// <summary>Gets the current cover path, preferring an imported custom cover.</summary>
    public string? CoverPath => _customCoverPath ?? _scannedCoverPath;

    /// <summary>Gets the imported custom cover path, or null.</summary>
    public string? CustomCoverPath => _customCoverPath;

    /// <summary>Gets a value indicating whether the user supplied a custom cover.</summary>
    public bool HasCustomCover => _customCoverPath is not null;

    /// <summary>Gets a value indicating whether the title is a favorite.</summary>
    public bool IsFavorite => _isFavorite;

    /// <summary>Gets the favorite glyph shown on the card.</summary>
    public string FavoriteGlyph => _isFavorite ? "★" : "☆";

    /// <summary>Gets the accumulated play time in seconds.</summary>
    public long PlaytimeSeconds => _playtimeSeconds;

    /// <summary>Gets the compact play-time label, or an empty string.</summary>
    public string PlaytimeText => FormatPlaytime(_playtimeSeconds);

    /// <summary>Gets the last-played timestamp label, or an empty string.</summary>
    public string LastPlayedText => _lastPlayedUtc is null
        ? string.Empty
        : _lastPlayedUtc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Gets the last-played UTC timestamp, or null.</summary>
    public DateTime? LastPlayedUtc => _lastPlayedUtc;

    /// <summary>Gets the date-added UTC timestamp, or null.</summary>
    public DateTime? DateAddedUtc => _dateAddedUtc;

    /// <summary>Gets the date-added label, or an empty string.</summary>
    public string DateAddedText => _dateAddedUtc is null
        ? string.Empty
        : _dateAddedUtc.Value.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    /// <summary>Gets the launch count.</summary>
    public int LaunchCount => _launchCount;

    /// <summary>Gets the region codes from the game name or cover catalog.</summary>
    public string Regions => _regions;

    /// <summary>Gets the release year from the game name or cover catalog.</summary>
    public string Year => _year;

    /// <summary>Gets the publisher metadata, or an empty string.</summary>
    public string Publisher => _publisher;

    /// <summary>Gets the developer metadata, or an empty string.</summary>
    public string Developer => _developer;

    /// <summary>Gets the genre metadata, or an empty string.</summary>
    public string Genre => _genre;

    /// <summary>Gets the description metadata, or an empty string.</summary>
    public string Description => _description;

    /// <summary>Gets the player-count metadata, or zero when unknown.</summary>
    public int Players => _players;

    /// <summary>Gets the player-count label, or an em dash when unknown.</summary>
    public string PlayersText => _players > 0
        ? _players.ToString(CultureInfo.InvariantCulture)
        : "—";

    /// <summary>Gets the cover provenance label, or an empty string.</summary>
    public string CoverProvenance
    {
        get
        {
            if (HasCustomCover)
            {
                return "custom cover";
            }

            if (_coverSource.Length == 0 || string.Equals(_coverSource, "none", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            return _matchedCoverName.Length > 0
                ? _coverSource + " (" + _matchedCoverName + ", "
                  + _coverScore.ToString("P0", CultureInfo.CurrentCulture) + ")"
                : _coverSource;
        }
    }

    /// <summary>Gets the render smoke-test result, or null when the title was not scanned.</summary>
    public RenderTestResult? RenderTest => _renderTest;

    /// <summary>Gets a value indicating whether a render-test result is available.</summary>
    public bool HasRenderTest => _renderTest is not null;

    /// <summary>Gets the render-test badge label, or an empty string.</summary>
    public string RenderTestBadgeText => _renderTest?.Label ?? string.Empty;

    /// <summary>Gets the render-test tooltip, or an empty string.</summary>
    public string RenderTestDetail => _renderTest?.Detail ?? string.Empty;

    /// <summary>Gets a value indicating whether the render scan saw a frame.</summary>
    public bool RenderTestPassed => _renderTest?.Passed == true;

    /// <summary>Gets a value indicating whether the render scan recorded no frame.</summary>
    public bool RenderTestFailed => _renderTest?.Failed == true;

    /// <summary>Gets the lazy hover preview bitmap, or null while loading or absent.</summary>
    public Bitmap? RenderPreview => _renderPreview;

    /// <summary>Gets a value indicating whether the hover-preview decode was requested.</summary>
    internal bool HoverPreviewRequested => _renderPreviewRequested;

    /// <summary>Gets a value indicating whether a hover preview bitmap is ready.</summary>
    public bool HasRenderPreview => _renderPreview is not null;

    /// <summary>Gets a value indicating whether hover previews are enabled.</summary>
    public bool HoverPreviewsEnabled => _hoverPreviews;

    /// <summary>Gets a value indicating whether the hover preview overlay should be visible.</summary>
    public bool ShowRenderPreview => _hoverPreviews && _renderPreview is not null;

    /// <summary>Gets the menu label for the completed toggle.</summary>
    public string CompletedActionText => _completed ? "Mark not completed" : "Mark completed";

    /// <summary>Gets the menu label for the broken toggle.</summary>
    public string BrokenActionText => _broken ? "Mark not broken" : "Mark broken";

    /// <summary>Gets the menu label for the hidden toggle.</summary>
    public string HiddenActionText => _hidden ? "Show in library" : "Hide from library";

    /// <summary>Gets the compact metadata line.</summary>
    public string MetadataText
    {
        get
        {
            var parts = new List<string>(6);
            if (Game.Format == GameFormat.M3u)
            {
                Add(parts, Game.DiscCount + (Game.DiscCount == 1 ? " disc" : " discs"));
            }
            Add(parts, _year);
            Add(parts, _publisher);
            Add(parts, _developer);
            Add(parts, _genre);
            Add(parts, _regions);
            if (_hidden)
            {
                Add(parts, "hidden");
            }

            if (_completed)
            {
                Add(parts, "completed");
            }

            if (_broken)
            {
                Add(parts, "broken");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Gets the detailed metadata line used by tooltips and the info panel.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>(7);
            Add(parts, MetadataText);
            if (_players > 0)
            {
                Add(parts, _players.ToString(CultureInfo.InvariantCulture) + " players");
            }

            Add(parts, PlaytimeText.Length == 0 ? string.Empty : "Played " + PlaytimeText);
            Add(parts, _launchCount > 0 ? "Launched " + _launchCount + " times" : string.Empty);
            Add(parts, _description);
            Add(parts, _notes);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Gets the hover tooltip with path, image details, flags and cover provenance.</summary>
    public string Tip
    {
        get
        {
            string tip = Path + Environment.NewLine
                         + FormatText + " · " + SizeText;
            if (HasDistinctTitleId)
            {
                tip += Environment.NewLine + TitleIdText;
            }

            if (HasCustomTitle)
            {
                tip += Environment.NewLine + "Custom title (scanned: " + BaseTitle + ")";
            }

            if (MetadataText.Length > 0)
            {
                tip += Environment.NewLine + MetadataText;
            }

            if (HasCoreRecommendation)
            {
                tip += Environment.NewLine + CoreRecommendationHeading + ": " + CoreRecommendationReason;
            }

            if (HasRenderTest)
            {
                tip += Environment.NewLine + RenderTestDetail;
            }

            if (IsInsigniaSupported)
            {
                tip += Environment.NewLine + InsigniaDetail;
            }

            if (PlaytimeText.Length > 0)
            {
                tip += Environment.NewLine + "Played " + PlaytimeText;
            }

            if (LastPlayedText.Length > 0)
            {
                tip += Environment.NewLine + "Last played " + LastPlayedText;
            }

            if (DateAddedText.Length > 0)
            {
                tip += Environment.NewLine + "Added " + DateAddedText;
            }

            if (_notes.Length > 0)
            {
                tip += Environment.NewLine + "Notes: " + _notes;
            }

            if (CoverProvenance.Length > 0)
            {
                tip += Environment.NewLine + "Cover: " + CoverProvenance;
            }

            return tip;
        }
    }

    /// <summary>Returns whether the game belongs to a collection.</summary>
    /// <param name="collectionId">Collection id.</param>
    /// <returns>True when the id is a member.</returns>
    public bool IsInCollection(string? collectionId)
    {
        return !string.IsNullOrWhiteSpace(collectionId) && _collections.Contains(collectionId);
    }

    /// <summary>Applies persisted curation state to the item.</summary>
    /// <param name="state">Game state from <c>library-state.json</c>.</param>
    public void ApplyLibraryState(LibraryGameState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _customTitle = state.CustomTitle;
        _notes = state.Notes;
        _hidden = state.Hidden;
        _completed = state.Completed;
        _broken = state.Broken;
        _dateAddedUtc = state.DateAddedUtc;
        string? previousCover = _customCoverPath;
        ApplyCustomCover(state.CustomCoverPath);
        if (!string.Equals(previousCover, _customCoverPath, StringComparison.OrdinalIgnoreCase))
        {
            ReloadCover();
        }

        NotifyCurationChanged();
        NotifyPlayOrIdentityChanged();
    }

    /// <summary>Sets the custom display title.</summary>
    /// <param name="title">New title, or blank to restore the scanned title.</param>
    public void SetCustomTitle(string? title)
    {
        string value = title?.Trim() ?? string.Empty;
        if (string.Equals(_customTitle, value, StringComparison.Ordinal))
        {
            return;
        }

        _customTitle = value;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CustomTitle));
        OnPropertyChanged(nameof(HasCustomTitle));
        OnPropertyChanged(nameof(CompletedActionText));
        OnPropertyChanged(nameof(BrokenActionText));
        OnPropertyChanged(nameof(HiddenActionText));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(DetailText));
    }

    /// <summary>Sets the user notes.</summary>
    /// <param name="notes">Notes, or blank to clear.</param>
    public void SetNotes(string? notes)
    {
        string value = notes?.Trim() ?? string.Empty;
        if (string.Equals(_notes, value, StringComparison.Ordinal))
        {
            return;
        }

        _notes = value;
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(Tip));
    }

    /// <summary>Sets the hidden flag.</summary>
    /// <param name="hidden">True to hide from normal filters.</param>
    public void SetHidden(bool hidden)
    {
        if (_hidden == hidden)
        {
            return;
        }

        _hidden = hidden;
        NotifyCurationChanged();
    }

    /// <summary>Sets the completed flag.</summary>
    /// <param name="completed">True to mark completed.</param>
    public void SetCompleted(bool completed)
    {
        if (_completed == completed)
        {
            return;
        }

        _completed = completed;
        NotifyCurationChanged();
    }

    /// <summary>Sets the broken flag.</summary>
    /// <param name="broken">True to mark broken.</param>
    public void SetBroken(bool broken)
    {
        if (_broken == broken)
        {
            return;
        }

        _broken = broken;
        NotifyCurationChanged();
    }

    /// <summary>Replaces the set of collection ids that contain the game.</summary>
    /// <param name="collectionIds">Collection ids.</param>
    public void SetCollections(IEnumerable<string> collectionIds)
    {
        ArgumentNullException.ThrowIfNull(collectionIds);
        _collections.Clear();
        foreach (string id in collectionIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                _ = _collections.Add(id);
            }
        }

        OnPropertyChanged(nameof(IsUncategorized));
        OnPropertyChanged(nameof(CollectionCount));
    }

    /// <summary>Sets the render-test result and hover-preview availability.</summary>
    /// <param name="result">Result from the published catalog, or null.</param>
    /// <param name="hoverPreviews">True when hover previews are enabled.</param>
    public void SetRenderTest(RenderTestResult? result, bool hoverPreviews)
    {
        _renderTest = result;
        _hoverPreviews = hoverPreviews;
        _renderPreview = null;
        _renderPreviewPath = null;
        _renderPreviewRequested = false;
        OnPropertyChanged(nameof(RenderTest));
        OnPropertyChanged(nameof(HasRenderTest));
        OnPropertyChanged(nameof(RenderTestBadgeText));
        OnPropertyChanged(nameof(RenderTestDetail));
        OnPropertyChanged(nameof(RenderTestPassed));
        OnPropertyChanged(nameof(RenderTestFailed));
        OnPropertyChanged(nameof(HoverPreviewsEnabled));
        OnPropertyChanged(nameof(RenderPreview));
        OnPropertyChanged(nameof(HasRenderPreview));
        OnPropertyChanged(nameof(ShowRenderPreview));
        OnPropertyChanged(nameof(Tip));
    }

    /// <summary>Enables or disables lazy hover previews.</summary>
    /// <param name="enabled">True to allow previews.</param>
    public void SetHoverPreviews(bool enabled)
    {
        if (_hoverPreviews == enabled)
        {
            return;
        }

        _hoverPreviews = enabled;
        OnPropertyChanged(nameof(HoverPreviewsEnabled));
        OnPropertyChanged(nameof(RenderPreview));
        OnPropertyChanged(nameof(ShowRenderPreview));
    }

    /// <summary>
    /// Starts the lazy hover-preview decode on pointer hover, or when the
    /// game information panel opens. Visible cards never decode a preview
    /// until one of those actions happens.
    /// </summary>
    public void EnsureHoverPreviewLoaded()
    {
        _shown = true;
        if (_hoverPreviews && !_renderPreviewRequested)
        {
            string? path = ResolveHoverPreviewPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _renderPreviewRequested = true;
                _renderPreviewPath = path;
                _ = LoadHoverPreviewAsync(path);
            }
        }
    }

    /// <summary>Replaces the scanned cover path and starts a background decode.</summary>
    /// <param name="path">Local cover path, or null to clear it.</param>
    public void SetCoverPath(string? path)
    {
        _scannedCoverPath = path;
        if (_customCoverPath is null)
        {
            ReloadCover();
        }
    }

    /// <summary>Sets the imported custom cover path.</summary>
    /// <param name="path">Managed cover path, or null to restore the scanned cover.</param>
    public void SetCustomCoverPath(string? path)
    {
        string? value = string.IsNullOrWhiteSpace(path) ? null : path;
        _customCoverPath = value;
        ReloadCover();
        _renderPreviewPath = null;
        _renderPreviewRequested = false;
        _renderPreview = null;
        OnPropertyChanged(nameof(CustomCoverPath));
        OnPropertyChanged(nameof(HasCustomCover));
        OnPropertyChanged(nameof(CoverPath));
        OnPropertyChanged(nameof(CoverProvenance));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(RenderPreview));
        OnPropertyChanged(nameof(HasRenderPreview));
        OnPropertyChanged(nameof(ShowRenderPreview));
    }

    /// <summary>
    /// Starts the cover decode for a card that is about to be shown. The
    /// library creates every item on a scan but only calls this for the page
    /// in view, so a large collection does not decode hundreds of covers at
    /// startup.
    /// </summary>
    public void EnsureCoverLoaded()
    {
        _shown = true;
        StartCoverLoad();
    }

    /// <summary>Updates favorite state and notifies the card.</summary>
    /// <param name="favorite">True when the title is a favorite.</param>
    public void SetFavorite(bool favorite)
    {
        if (_isFavorite == favorite)
        {
            return;
        }

        _isFavorite = favorite;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteGlyph));
        OnPropertyChanged(nameof(Tip));
    }

    /// <summary>Updates accumulated play state and notifies the card.</summary>
    /// <param name="record">Play record, or null for a new title.</param>
    public void SetPlayState(LibraryPlayRecord? record)
    {
        _playtimeSeconds = record?.Seconds ?? 0;
        _lastPlayedUtc = record?.LastPlayedUtc;
        _launchCount = record?.LaunchCount ?? 0;
        OnPropertyChanged(nameof(PlaytimeSeconds));
        OnPropertyChanged(nameof(PlaytimeText));
        OnPropertyChanged(nameof(LastPlayedText));
        OnPropertyChanged(nameof(LaunchCount));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(Tip));
    }

    /// <summary>Applies a cover resolution and its optional metadata.</summary>
    /// <param name="resolution">Resolved cover.</param>
    public void ApplyCoverResolution(CoverResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        _coverSource = resolution.CoverSource;
        _matchedCoverName = resolution.MatchedName;
        _coverScore = resolution.Score;
        if (!string.IsNullOrWhiteSpace(resolution.Regions))
        {
            _regions = resolution.Regions;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Year))
        {
            _year = resolution.Year;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Publisher))
        {
            _publisher = resolution.Publisher;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Developer))
        {
            _developer = resolution.Developer;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Genre))
        {
            _genre = resolution.Genre;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Description))
        {
            _description = resolution.Description;
        }

        if (resolution.Players > 0)
        {
            _players = resolution.Players;
        }

        if (!resolution.NeedsDownload && !HasCustomCover)
        {
            SetCoverPath(resolution.CoverPath);
        }

        OnPropertyChanged(nameof(MetadataText));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(CoverProvenance));
        OnPropertyChanged(nameof(Players));
        OnPropertyChanged(nameof(PlayersText));
        OnPropertyChanged(nameof(Regions));
        OnPropertyChanged(nameof(Year));
        OnPropertyChanged(nameof(Publisher));
        OnPropertyChanged(nameof(Developer));
        OnPropertyChanged(nameof(Genre));
        OnPropertyChanged(nameof(Description));
    }

    /// <summary>Notifies bindings after the underlying title id was resolved.</summary>
    public void NotifyIdentityResolved()
    {
        OnPropertyChanged(nameof(TitleIdText));
        OnPropertyChanged(nameof(ShortTitleIdText));
        OnPropertyChanged(nameof(HasDistinctTitleId));
        OnPropertyChanged(nameof(CertificateRegionText));
        OnPropertyChanged(nameof(XbeVersionText));
        OnPropertyChanged(nameof(LibraryKey));
        OnPropertyChanged(nameof(IsInsigniaSupported));
        OnPropertyChanged(nameof(InsigniaDetail));
        OnPropertyChanged(nameof(CoreRecommendation));
        OnPropertyChanged(nameof(HasCoreRecommendation));
        OnPropertyChanged(nameof(CoreRecommendationHeading));
        OnPropertyChanged(nameof(CoreRecommendationReason));
        OnPropertyChanged(nameof(CoreRecommendationNote));
        OnPropertyChanged(nameof(Tip));
    }

    private void ApplyCustomCover(string? path)
    {
        string value = path?.Trim() ?? string.Empty;
        _customCoverPath = value.Length > 0 && File.Exists(value) ? value : null;
    }

    private void ReloadCover()
    {
        _cover = null;
        _coverRequested = false;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasCover));
        _covers.Invalidate(CoverPath);
        if (_shown && !string.IsNullOrWhiteSpace(CoverPath))
        {
            StartCoverLoad();
        }
    }

    private void NotifyCurationChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CustomTitle));
        OnPropertyChanged(nameof(HasCustomTitle));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsBroken));
        OnPropertyChanged(nameof(IsUncategorized));
        OnPropertyChanged(nameof(CollectionCount));
        OnPropertyChanged(nameof(CustomCoverPath));
        OnPropertyChanged(nameof(HasCustomCover));
        OnPropertyChanged(nameof(CoverPath));
        OnPropertyChanged(nameof(MetadataText));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(CompletedActionText));
        OnPropertyChanged(nameof(BrokenActionText));
        OnPropertyChanged(nameof(HiddenActionText));
    }

    private void NotifyPlayOrIdentityChanged()
    {
        OnPropertyChanged(nameof(DateAddedUtc));
        OnPropertyChanged(nameof(DateAddedText));
        OnPropertyChanged(nameof(CoverProvenance));
        OnPropertyChanged(nameof(Tip));
    }

    private void StartCoverLoad()
    {
        string? path = CoverPath;
        if (_coverRequested || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _coverRequested = true;
        _ = LoadCoverAsync(path);
    }

    private async Task LoadCoverAsync(string path)
    {
        Bitmap? cover = await _covers.LoadAsync(path).ConfigureAwait(true);
        if (!string.Equals(CoverPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _cover = cover;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasCover));
    }

    private string? ResolveHoverPreviewPath()
    {
        if (!_hoverPreviews)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_renderTest?.ScreenshotPath)
            && File.Exists(_renderTest.ScreenshotPath))
        {
            return _renderTest.ScreenshotPath;
        }

        return HasCustomCover ? _customCoverPath : null;
    }

    private async Task LoadHoverPreviewAsync(string path)
    {
        Bitmap? preview = await _covers.LoadAsync(path).ConfigureAwait(true);
        if (!_hoverPreviews || !string.Equals(_renderPreviewPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _renderPreview = preview;
        OnPropertyChanged(nameof(RenderPreview));
        OnPropertyChanged(nameof(HasRenderPreview));
        OnPropertyChanged(nameof(ShowRenderPreview));
    }

    private static string FormatPlaytime(long seconds)
    {
        if (seconds <= 0)
        {
            return string.Empty;
        }

        if (seconds >= 3600)
        {
            return (seconds / 3600).ToString(CultureInfo.InvariantCulture)
                   + "h " + (seconds % 3600 / 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        return seconds >= 60
            ? (seconds / 60).ToString(CultureInfo.InvariantCulture) + "m"
            : seconds.ToString(CultureInfo.InvariantCulture) + "s";
    }

    private static void Add(List<string> parts, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add(value.Trim());
        }
    }
}
