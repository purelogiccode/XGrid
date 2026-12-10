using System;
using System.Globalization;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>One completed console session recorded by the shell.</summary>
public sealed class PlayHistoryEntry
{
    /// <summary>Gets or sets the path of the launched image.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the display title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC time the session started.</summary>
    public DateTime StartedUtc { get; set; }

    /// <summary>Gets or sets the UTC time the session ended.</summary>
    public DateTime EndedUtc { get; set; }

    /// <summary>Gets or sets the elapsed session time in seconds.</summary>
    public long Seconds { get; set; }

    /// <summary>Gets or sets a value indicating whether the core faulted.</summary>
    public bool Faulted { get; set; }

    /// <summary>Formats a session duration for the history views.</summary>
    /// <param name="seconds">Elapsed seconds.</param>
    /// <returns>A compact label such as <c>1h 05m</c>, <c>12m 08s</c> or <c>42s</c>.</returns>
    public static string FormatDuration(long seconds)
    {
        seconds = Math.Max(0, seconds);
        if (seconds >= 3600)
        {
            return (seconds / 3600).ToString(CultureInfo.InvariantCulture)
                   + "h " + (seconds % 3600 / 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        if (seconds >= 60)
        {
            return (seconds / 60).ToString(CultureInfo.InvariantCulture)
                   + "m " + (seconds % 60).ToString("00", CultureInfo.InvariantCulture) + "s";
        }

        return seconds.ToString(CultureInfo.InvariantCulture) + "s";
    }
}
