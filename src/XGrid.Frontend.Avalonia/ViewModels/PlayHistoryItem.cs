using System;
using System.Globalization;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One completed session rendered by the Play history page.</summary>
public sealed class PlayHistoryItem
{
    /// <summary>Creates a history row from a persisted entry.</summary>
    /// <param name="entry">Completed session.</param>
    public PlayHistoryItem(PlayHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Entry = entry;
        string started = entry.StartedUtc.ToLocalTime()
            .ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
        string ended = entry.EndedUtc.ToLocalTime()
            .ToString("HH:mm", CultureInfo.CurrentCulture);
        SessionText = started + " - " + ended;
        DurationText = PlayHistoryEntry.FormatDuration(entry.Seconds);
        ResultText = Localizer.Translate(entry.Faulted ? "ui.faulted" : "ui.stopped");
    }

    /// <summary>Gets the persisted entry.</summary>
    private PlayHistoryEntry Entry { get; }

    /// <summary>Gets the duration in seconds for the page summary.</summary>
    internal long EntrySeconds => Entry.Seconds;

    /// <summary>Gets the display title.</summary>
    public string Title => Entry.Title;

    /// <summary>Gets the image path, used as the row tooltip.</summary>
    public string Path => Entry.Path;

    /// <summary>Gets the local start and end time.</summary>
    public string SessionText { get; }

    /// <summary>Gets the formatted duration.</summary>
    public string DurationText { get; }

    /// <summary>Gets the localized result label.</summary>
    public string ResultText { get; }
}
