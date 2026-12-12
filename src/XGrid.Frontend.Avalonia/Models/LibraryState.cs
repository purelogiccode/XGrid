using System;
using System.Collections.Generic;
using System.Globalization;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// The versioned curation state kept in <c>library-state.json</c>: user
/// collections, per-game notes, flags, custom titles, custom covers and the
/// saved library filters. Play statistics and favorites stay in
/// <c>settings.json</c> because they predate this file.
/// </summary>
public sealed class LibraryState
{
    /// <summary>The current on-disk schema version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The longest accepted collection name.</summary>
    public const int MaxCollectionNameLength = 64;

    /// <summary>Gets or sets the schema version written to disk.</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Gets or sets the per-game curation state keyed by library key.</summary>
    public Dictionary<string, LibraryGameState> Games { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the user collections in display order.</summary>
    public List<GameSet> Collections { get; set; } = [];

    /// <summary>Gets or sets the saved filter choices.</summary>
    public LibraryViewState View { get; set; } = new();

    /// <summary>Returns the state for a key, creating an entry on first sight.</summary>
    /// <param name="key">Stable library key (title id or normalized path).</param>
    /// <param name="addedUtc">Timestamp used when the game has no date added yet.</param>
    /// <returns>The existing or new state.</returns>
    public LibraryGameState EnsureGame(string key, DateTime addedUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        string normalized = key.Trim();
        if (!Games.TryGetValue(normalized, out LibraryGameState? state))
        {
            state = new LibraryGameState { DateAddedUtc = addedUtc };
            Games[normalized] = state;
            return state;
        }

        state.DateAddedUtc ??= addedUtc;
        return state;
    }

    /// <summary>Finds the state for a key, or null when the game has no state yet.</summary>
    /// <param name="key">Stable library key.</param>
    /// <returns>The state, or null.</returns>
    public LibraryGameState? FindGame(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Games.TryGetValue(key.Trim(), out LibraryGameState? state) ? state : null;
    }

    /// <summary>Finds a collection by id.</summary>
    /// <param name="id">Collection id.</param>
    /// <returns>The collection, or null.</returns>
    public GameSet? FindCollection(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        string value = id.Trim();
        foreach (GameSet collection in Collections)
        {
            if (string.Equals(collection.Id, value, StringComparison.OrdinalIgnoreCase))
            {
                return collection;
            }
        }

        return null;
    }

    /// <summary>Creates a collection with a unique name.</summary>
    /// <param name="name">Proposed display name.</param>
    /// <returns>The new collection, or null when the name is blank or already used.</returns>
    public GameSet? CreateCollection(string? name)
    {
        string trimmed = NormalizeName(name);
        if (trimmed.Length == 0 || HasCollectionName(trimmed, exceptId: null))
        {
            return null;
        }

        var collection = new GameSet
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = trimmed,
            Order = NextCollectionOrder(),
        };
        Collections.Add(collection);
        return collection;
    }

    /// <summary>Renames a collection.</summary>
    /// <param name="id">Collection id.</param>
    /// <param name="name">New display name.</param>
    /// <returns>True when the collection was found and the name is valid.</returns>
    public bool RenameCollection(string? id, string? name)
    {
        GameSet? collection = FindCollection(id);
        string trimmed = NormalizeName(name);
        if (collection is null || trimmed.Length == 0 || HasCollectionName(trimmed, collection.Id))
        {
            return false;
        }

        collection.Name = trimmed;
        return true;
    }

    /// <summary>Deletes a collection. Game state and play time are not removed.</summary>
    /// <param name="id">Collection id.</param>
    /// <returns>True when a collection was removed.</returns>
    public bool DeleteCollection(string? id)
    {
        GameSet? collection = FindCollection(id);
        if (collection is null)
        {
            return false;
        }

        Collections.Remove(collection);
        NormalizeCollectionOrder();
        return true;
    }

    /// <summary>Moves a collection one position earlier or later.</summary>
    /// <param name="id">Collection id.</param>
    /// <param name="delta">Negative for earlier, positive for later.</param>
    /// <returns>True when the order changed.</returns>
    public bool MoveCollection(string? id, int delta)
    {
        GameSet? collection = FindCollection(id);
        if (collection is null || delta == 0)
        {
            return false;
        }

        int index = Collections.IndexOf(collection);
        int target = Math.Clamp(index + Math.Sign(delta), 0, Collections.Count - 1);
        if (target == index)
        {
            return false;
        }

        Collections.RemoveAt(index);
        Collections.Insert(target, collection);
        NormalizeCollectionOrder();
        return true;
    }

    /// <summary>Returns the collections that contain a game, in display order.</summary>
    /// <param name="key">Stable library key.</param>
    /// <returns>A new list of matching collections.</returns>
    public List<GameSet> CollectionsFor(string key)
    {
        var result = new List<GameSet>();
        foreach (GameSet collection in Collections)
        {
            if (collection.Contains(key))
            {
                result.Add(collection);
            }
        }

        return result;
    }

    /// <summary>Adds a game to a collection.</summary>
    /// <param name="collectionId">Collection id.</param>
    /// <param name="key">Stable library key.</param>
    /// <returns>True when the membership changed.</returns>
    public bool AddToCollection(string? collectionId, string key)
    {
        GameSet? collection = FindCollection(collectionId);
        if (collection is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        return collection.Add(key.Trim());
    }

    /// <summary>Removes a game from a collection.</summary>
    /// <param name="collectionId">Collection id.</param>
    /// <param name="key">Stable library key.</param>
    /// <returns>True when the membership changed.</returns>
    public bool RemoveFromCollection(string? collectionId, string key)
    {
        GameSet? collection = FindCollection(collectionId);
        if (collection is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        return collection.Remove(key.Trim());
    }

    /// <summary>
    /// Moves curation state to a new key after the title id is resolved, and
    /// keeps collection memberships consistent.
    /// </summary>
    /// <param name="fromKey">Old key.</param>
    /// <param name="toKey">New key.</param>
    public void MigrateGameKey(string fromKey, string toKey)
    {
        if (string.IsNullOrWhiteSpace(fromKey)
            || string.IsNullOrWhiteSpace(toKey)
            || string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Games.TryGetValue(fromKey, out LibraryGameState? state))
        {
            if (Games.TryGetValue(toKey, out LibraryGameState? target))
            {
                target.MergeFrom(state);
                Games.Remove(fromKey);
            }
            else
            {
                Games.Remove(fromKey);
                Games[toKey] = state;
            }
        }

        foreach (GameSet collection in Collections)
        {
            if (collection.Remove(fromKey))
            {
                collection.Add(toKey);
            }
        }
    }

    /// <summary>Repairs values loaded from disk and stamps the current schema version.</summary>
    public void Normalize()
    {
        if (SchemaVersion <= 0)
        {
            // A file without a version is the first schema; normalization below
            // adds every field that did not exist yet.
            SchemaVersion = 1;
        }

        if (SchemaVersion > CurrentSchemaVersion)
        {
            SchemaVersion = CurrentSchemaVersion;
        }

        var games = new Dictionary<string, LibraryGameState>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, LibraryGameState> pair in NullSafeGames(Games))
        {
            string key = NullSafe.Text(pair.Key).Trim();
            if (key.Length == 0 || pair.Value is null)
            {
                continue;
            }

            pair.Value.Normalize();
            if (games.TryGetValue(key, out LibraryGameState? existing))
            {
                existing.MergeFrom(pair.Value);
            }
            else
            {
                games[key] = pair.Value;
            }
        }

        Games = games;

        var collections = new List<GameSet>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GameSet? collection in NullSafeCollections(Collections))
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract -- JSON may contain null rows.
            if (collection is null)
            {
                continue;
            }

            collection.Normalize();
            if (collection.Name.Length == 0)
            {
                continue;
            }

            if (collection.Id.Length == 0 || !ids.Add(collection.Id))
            {
                collection.Id = Guid.NewGuid().ToString("N");
                _ = ids.Add(collection.Id);
            }

            if (!names.Add(collection.Name))
            {
                collection.Name = MakeUniqueName(collection.Name, names);
            }

            collections.Add(collection);
        }

        Collections = collections;
        NormalizeCollectionOrder();
        View = NullSafe.Value(View, new LibraryViewState());
        View.Normalize();
    }

    private static Dictionary<string, LibraryGameState> NullSafeGames(
        Dictionary<string, LibraryGameState>? games)
    {
        return games ?? new Dictionary<string, LibraryGameState>(StringComparer.OrdinalIgnoreCase);
    }

    private static List<GameSet> NullSafeCollections(List<GameSet>? collections)
    {
        return collections ?? [];
    }

    private void NormalizeCollectionOrder()
    {
        for (int index = 0; index < Collections.Count; index++)
        {
            Collections[index].Order = index;
        }
    }

    private int NextCollectionOrder()
    {
        int order = 0;
        foreach (GameSet collection in Collections)
        {
            order = Math.Max(order, collection.Order + 1);
        }

        return order;
    }

    private bool HasCollectionName(string name, string? exceptId)
    {
        foreach (GameSet collection in Collections)
        {
            if ((exceptId is null || !string.Equals(collection.Id, exceptId, StringComparison.OrdinalIgnoreCase))
                && string.Equals(collection.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string MakeUniqueName(string name, HashSet<string> names)
    {
        for (int suffix = 2; suffix < 10_000; suffix++)
        {
            string candidate = name + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
            if (names.Add(candidate))
            {
                return candidate;
            }
        }

        string fallback = name + " (" + Guid.NewGuid().ToString("N")[..6] + ")";
        _ = names.Add(fallback);
        return fallback;
    }

    private static string NormalizeName(string? name)
    {
        string trimmed = NullSafe.Text(name).Trim();
        return trimmed.Length <= MaxCollectionNameLength
            ? trimmed
            : trimmed[..MaxCollectionNameLength].Trim();
    }
}

/// <summary>Per-game curation state stored in <c>library-state.json</c>.</summary>
public sealed class LibraryGameState
{
    /// <summary>Gets or sets the user's display title, or empty to use the scanned title.</summary>
    public string CustomTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the free-form user notes.</summary>
    public string Notes { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the game is hidden from normal filters.</summary>
    public bool Hidden { get; set; }

    /// <summary>Gets or sets a value indicating whether the user marked the game completed.</summary>
    public bool Completed { get; set; }

    /// <summary>Gets or sets a value indicating whether the user marked the game broken.</summary>
    public bool Broken { get; set; }

    /// <summary>Gets or sets the imported custom cover path, or empty for the scanned cover.</summary>
    public string CustomCoverPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC timestamp when the game first appeared in the library.</summary>
    public DateTime? DateAddedUtc { get; set; }

    /// <summary>Copies missing values from a duplicate entry.</summary>
    /// <param name="other">Entry to merge into this one.</param>
    internal void MergeFrom(LibraryGameState other)
    {
        if (CustomTitle.Length == 0)
        {
            CustomTitle = other.CustomTitle;
        }

        if (Notes.Length == 0)
        {
            Notes = other.Notes;
        }

        Hidden |= other.Hidden;
        Completed |= other.Completed;
        Broken |= other.Broken;
        if (CustomCoverPath.Length == 0)
        {
            CustomCoverPath = other.CustomCoverPath;
        }

        DateAddedUtc ??= other.DateAddedUtc;
    }

    /// <summary>Trims text and repairs paths after a load.</summary>
    internal void Normalize()
    {
        CustomTitle = NullSafe.Text(CustomTitle).Trim();
        Notes = NullSafe.Text(Notes).Trim();
        CustomCoverPath = NullSafe.Text(CustomCoverPath).Trim();
        if (DateAddedUtc is { } added && added.Kind == DateTimeKind.Local)
        {
            DateAddedUtc = added.ToUniversalTime();
        }
    }
}

/// <summary>One user-created library collection.</summary>
public sealed class GameSet
{
    private List<string> _games = [];

    /// <summary>Gets or sets the stable collection id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the display order.</summary>
    public int Order { get; set; }

    /// <summary>Gets or sets the library keys in the collection.</summary>
    public List<string> Games
    {
        get => _games;
        // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract -- JSON may contain null.
        set => _games = value ?? [];
    }

    /// <summary>Gets a value indicating whether the collection contains a game.</summary>
    /// <param name="key">Stable library key.</param>
    /// <returns>True when the key is a member.</returns>
    public bool Contains(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (string candidate in _games)
        {
            if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds a key when it is not already present.</summary>
    /// <param name="key">Stable library key.</param>
    /// <returns>True when the collection changed.</returns>
    public bool Add(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0 || Contains(key))
        {
            return false;
        }

        _games.Add(key);
        return true;
    }

    /// <summary>Removes a key.</summary>
    /// <param name="key">Stable library key.</param>
    /// <returns>True when a member was removed.</returns>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _games.RemoveAll(candidate =>
            string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>Trims the id, name and game keys.</summary>
    internal void Normalize()
    {
        Id = NullSafe.Text(Id).Trim();
        Name = NullSafe.Text(Name).Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var games = new List<string>(_games.Count);
        foreach (string key in _games)
        {
            string trimmed = NullSafe.Text(key).Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                games.Add(trimmed);
            }
        }

        _games = games;
    }
}

/// <summary>Saved library filters in <c>library-state.json</c>.</summary>
public sealed class LibraryViewState
{
    /// <summary>Gets or sets a value indicating whether hidden games are shown.</summary>
    public bool ShowHidden { get; set; }

    /// <summary>Gets or sets the selected collection id, or empty for all games.</summary>
    public string CollectionId { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected format filter, or empty for all formats.</summary>
    public string Format { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected region filter, or empty for all regions.</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>Gets or sets the saved collection filter index.</summary>
    public int FilterIndex { get; set; }

    /// <summary>Gets or sets the saved sort index.</summary>
    public int SortIndex { get; set; }

    /// <summary>Trims values and clears an invalid collection id.</summary>
    internal void Normalize()
    {
        CollectionId = NullSafe.Text(CollectionId).Trim();
        Format = NullSafe.Text(Format).Trim();
        Region = NullSafe.Text(Region).Trim();
        FilterIndex = Math.Max(0, FilterIndex);
        SortIndex = Math.Max(0, SortIndex);
    }
}
