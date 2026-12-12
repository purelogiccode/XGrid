using System;
using System.Collections.Generic;
using System.Globalization;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Library collection filters shown in the toolbar.</summary>
public enum LibraryFilter
{
    /// <summary>Show every game.</summary>
    All,

    /// <summary>Show only favorites.</summary>
    Favorites,

    /// <summary>Show games that have been played.</summary>
    Played,

    /// <summary>Show games that have never been played.</summary>
    Unplayed,

    /// <summary>Show games marked completed.</summary>
    Completed,

    /// <summary>Show games marked broken.</summary>
    Broken,

    /// <summary>Show hidden games only.</summary>
    Hidden,
}

/// <summary>Machine platform filter shown above the game list.</summary>
public enum LibraryPlatform
{
    /// <summary>Show Xbox and Chihiro entries.</summary>
    All,

    /// <summary>Show only Xbox disc images.</summary>
    Xbox,

    /// <summary>Show only Sega Chihiro netboot images.</summary>
    Chihiro,
}

/// <summary>Library sort orders shown in the toolbar.</summary>
public enum LibrarySort
{
    /// <summary>Sort by title, then path.</summary>
    Title,

    /// <summary>Sort by the most recent launch.</summary>
    RecentlyPlayed,

    /// <summary>Sort by accumulated play time.</summary>
    MostPlayed,

    /// <summary>Sort by release year, newest first.</summary>
    ReleaseYear,

    /// <summary>Sort by publisher, then title.</summary>
    Publisher,

    /// <summary>Sort by container format, then title.</summary>
    Format,

    /// <summary>Sort by region annotation, then title.</summary>
    Region,

    /// <summary>Sort by the date the game first appeared in the library.</summary>
    DateAdded,

    /// <summary>Sort by image size, largest first.</summary>
    Size,
}

/// <summary>Optional curation filters applied after search and collection.</summary>
public sealed class LibraryQueryOptions
{
    /// <summary>Gets or sets a value indicating whether hidden games are shown.</summary>
    public bool ShowHidden { get; init; }

    /// <summary>Gets or sets the collection id to show, or null/empty for all.</summary>
    public string? CollectionId { get; init; }

    /// <summary>Gets or sets a value indicating whether only uncategorized games are shown.</summary>
    public bool UncategorizedOnly { get; init; }

    /// <summary>Gets or sets the required container format, or null for all formats.</summary>
    public GameFormat? Format { get; init; }

    /// <summary>Gets or sets the required region label, or empty for all regions.</summary>
    public string Region { get; init; } = string.Empty;
}

/// <summary>Search, filter and sort rules shared by the library page and tests.</summary>
public static class LibraryQuery
{
    /// <summary>Returns whether an item matches the search text and collection filter.</summary>
    /// <param name="item">Library item.</param>
    /// <param name="query">Search text; empty matches everything.</param>
    /// <param name="filter">Collection filter.</param>
    /// <param name="platform">Machine platform filter.</param>
    /// <returns><see langword="true"/> when the item should be visible.</returns>
    public static bool Matches(
        GameListItem item,
        string? query,
        LibraryFilter filter,
        LibraryPlatform platform = LibraryPlatform.All)
    {
        return Matches(item, query, filter, platform, options: null);
    }

    /// <summary>Returns whether an item matches every active library filter.</summary>
    /// <param name="item">Library item.</param>
    /// <param name="query">Search text; empty matches everything.</param>
    /// <param name="filter">Collection filter.</param>
    /// <param name="platform">Machine platform filter.</param>
    /// <param name="options">Curation filters, or null for the defaults.</param>
    /// <returns><see langword="true"/> when the item should be visible.</returns>
    public static bool Matches(
        GameListItem item,
        string? query,
        LibraryFilter filter,
        LibraryPlatform platform,
        LibraryQueryOptions? options)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!MatchesFilter(item, filter, options)
            || !MatchesPlatform(item, platform)
            || !MatchesCollection(item, options)
            || !MatchesFormat(item, options)
            || !MatchesRegion(item, options))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string text = query.Trim();
        return Contains(item.Title, text)
               || Contains(item.BaseTitle, text)
               || Contains(item.Path, text)
               || Contains(item.Folder, text)
               || Contains(item.FormatText, text)
               || Contains(item.TitleIdText, text)
               || Contains(item.MetadataText, text)
               || Contains(item.Publisher, text)
               || Contains(item.Developer, text)
               || Contains(item.Genre, text)
               || Contains(item.Regions, text)
               || Contains(item.Year, text)
               || Contains(item.Description, text)
               || Contains(item.Notes, text);
    }

    /// <summary>Compares two items for the requested sort order.</summary>
    /// <param name="left">Left item.</param>
    /// <param name="right">Right item.</param>
    /// <param name="sort">Sort order.</param>
    /// <returns>A negative, zero, or positive value.</returns>
    public static int Compare(GameListItem left, GameListItem right, LibrarySort sort)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return sort switch
        {
            LibrarySort.RecentlyPlayed => CompareRecentlyPlayed(left, right) is var dateOrder and not 0
                ? dateOrder
                : CompareTitles(left, right),
            LibrarySort.MostPlayed => right.PlaytimeSeconds.CompareTo(left.PlaytimeSeconds) is var timeOrder and not 0
                ? timeOrder
                : CompareTitles(left, right),
            LibrarySort.ReleaseYear => CompareYears(right.Year, left.Year) is var yearOrder and not 0
                ? yearOrder
                : CompareTitles(left, right),
            LibrarySort.Publisher => CompareText(left.Publisher, right.Publisher) is var publisherOrder and not 0
                ? publisherOrder
                : CompareTitles(left, right),
            LibrarySort.Format => CompareText(left.FormatText, right.FormatText) is var formatOrder and not 0
                ? formatOrder
                : CompareTitles(left, right),
            LibrarySort.Region => CompareText(left.Regions, right.Regions) is var regionOrder and not 0
                ? regionOrder
                : CompareTitles(left, right),
            LibrarySort.DateAdded => CompareDateAdded(left, right) is var addedOrder and not 0
                ? addedOrder
                : CompareTitles(left, right),
            LibrarySort.Size => right.SizeBytes.CompareTo(left.SizeBytes) is var sizeOrder and not 0
                ? sizeOrder
                : CompareTitles(left, right),
            _ => CompareTitles(left, right),
        };
    }

    /// <summary>Filters and sorts a sequence of items.</summary>
    /// <param name="items">Items to process.</param>
    /// <param name="query">Search text; empty matches everything.</param>
    /// <param name="filter">Collection filter.</param>
    /// <param name="sort">Sort order.</param>
    /// <param name="platform">Machine platform filter.</param>
    /// <param name="options">Curation filters, or null for the defaults.</param>
    /// <returns>A new, sorted list.</returns>
    public static List<GameListItem> Apply(
        IEnumerable<GameListItem> items,
        string? query,
        LibraryFilter filter,
        LibrarySort sort,
        LibraryPlatform platform = LibraryPlatform.All,
        LibraryQueryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = new List<GameListItem>();
        foreach (GameListItem item in items)
        {
            if (Matches(item, query, filter, platform, options))
            {
                result.Add(item);
            }
        }

        result.Sort((left, right) => Compare(left, right, sort));
        return result;
    }

    private static bool MatchesFilter(
        GameListItem item,
        LibraryFilter filter,
        LibraryQueryOptions? options)
    {
        if (filter == LibraryFilter.Hidden)
        {
            return item.IsHidden;
        }

        if (item.IsHidden && options?.ShowHidden != true)
        {
            return false;
        }

        return filter switch
        {
            LibraryFilter.Favorites => item.IsFavorite,
            LibraryFilter.Played => item.PlaytimeSeconds > 0 || item.LastPlayedUtc is not null,
            LibraryFilter.Unplayed => item.PlaytimeSeconds <= 0 && item.LastPlayedUtc is null,
            LibraryFilter.Completed => item.IsCompleted,
            LibraryFilter.Broken => item.IsBroken,
            _ => true,
        };
    }

    private static bool MatchesCollection(GameListItem item, LibraryQueryOptions? options)
    {
        if (options is null)
        {
            return true;
        }

        if (options.UncategorizedOnly)
        {
            return item.IsUncategorized;
        }

        return string.IsNullOrWhiteSpace(options.CollectionId)
               || item.IsInCollection(options.CollectionId);
    }

    private static bool MatchesFormat(GameListItem item, LibraryQueryOptions? options)
    {
        return options?.Format is not { } format || item.Game.Format == format;
    }

    private static bool MatchesRegion(GameListItem item, LibraryQueryOptions? options)
    {
        string region = options?.Region.Trim() ?? string.Empty;
        if (region.Length == 0)
        {
            return true;
        }

        string regions = item.Regions + " " + item.CertificateRegionText;
        if (string.Equals(region, "Other", StringComparison.OrdinalIgnoreCase))
        {
            return item.Regions.Length > 0
                   && !ContainsToken(regions, "USA")
                   && !ContainsToken(regions, "US")
                   && !ContainsToken(regions, "NTSC-U")
                   && !ContainsToken(regions, "North America")
                   && !ContainsToken(regions, "Europe")
                   && !ContainsToken(regions, "EU")
                   && !ContainsToken(regions, "UK")
                   && !ContainsToken(regions, "PAL")
                   && !ContainsToken(regions, "Japan")
                   && !ContainsToken(regions, "JP")
                   && !ContainsToken(regions, "NTSC-J");
        }

        return region switch
        {
            "USA" => ContainsToken(regions, "USA") || ContainsToken(regions, "US")
                     || ContainsToken(regions, "NTSC-U")
                     || ContainsToken(regions, "North America"),
            "Europe" => ContainsToken(regions, "Europe") || ContainsToken(regions, "EU")
                        || ContainsToken(regions, "UK") || ContainsToken(regions, "PAL"),
            "Japan" => ContainsToken(regions, "Japan") || ContainsToken(regions, "JP")
                       || ContainsToken(regions, "NTSC-J"),
            _ => Contains(regions, region),
        };
    }

    private static bool MatchesPlatform(GameListItem item, LibraryPlatform platform)
    {
        return platform switch
        {
            LibraryPlatform.Xbox => !item.IsChihiro,
            LibraryPlatform.Chihiro => item.IsChihiro,
            _ => true,
        };
    }

    private static bool Contains(string value, string query)
    {
        return value.Length > 0 && value.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Matches a region alias as a whole token, not inside another word.</summary>
    private static bool ContainsToken(string value, string token)
    {
        int index = 0;
        while (index < value.Length)
        {
            int found = value.IndexOf(token, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return false;
            }

            bool starts = found == 0 || !char.IsLetterOrDigit(value[found - 1]);
            int end = found + token.Length;
            bool ends = end >= value.Length || !char.IsLetterOrDigit(value[end]);
            if (starts && ends)
            {
                return true;
            }

            index = end;
        }

        return false;
    }

    private static int CompareTitles(GameListItem left, GameListItem right)
    {
        int title = CompareText(left.Title, right.Title);
        return title != 0 ? title : CompareText(left.Path, right.Path);
    }

    private static int CompareText(string left, string right)
    {
        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareRecentlyPlayed(GameListItem left, GameListItem right)
    {
        return CompareDatesDescending(left.LastPlayedUtc, right.LastPlayedUtc);
    }

    private static int CompareDateAdded(GameListItem left, GameListItem right)
    {
        return CompareDatesDescending(left.DateAddedUtc, right.DateAddedUtc);
    }

    private static int CompareDatesDescending(DateTime? left, DateTime? right)
    {
        if (left is null && right is null)
        {
            return 0;
        }

        if (left is null)
        {
            return 1;
        }

        return right is null ? -1 : right.Value.CompareTo(left.Value);
    }

    private static int CompareYears(string left, string right)
    {
        bool hasLeft = int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out int leftYear);
        bool hasRight = int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rightYear);
        if (hasLeft && hasRight)
        {
            return leftYear.CompareTo(rightYear);
        }

        if (hasLeft)
        {
            return -1;
        }

        return hasRight ? 1 : 0;
    }
}
