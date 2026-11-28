using System;
using System.Collections.Generic;
using System.Text;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Formats activity entries as one selectable, newline-separated log.</summary>
public static class LogTextFormatter
{
    /// <summary>Formats entries in display order with a stable severity column.</summary>
    /// <param name="entries">Entries to format.</param>
    /// <returns>One line per entry, ending with a newline when non-empty.</returns>
    public static string Format(IEnumerable<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var builder = new StringBuilder();
        foreach (LogEntry entry in entries)
        {
            builder.Append(entry.TimeText)
                .Append(' ')
                .Append(entry.LevelText.PadRight(5))
                .Append(' ')
                .Append(entry.Message)
                .Append('\n');
        }

        return builder.ToString();
    }
}
