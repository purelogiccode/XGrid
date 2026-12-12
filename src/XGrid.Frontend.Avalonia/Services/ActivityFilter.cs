using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Pure matching rule shared by the Activity page filters.</summary>
internal static class ActivityFilter
{
    /// <summary>Returns true when an entry passes the selected level and category.</summary>
    /// <param name="entry">Entry to test.</param>
    /// <param name="level">Level to keep, or null for every level.</param>
    /// <param name="category">Category to keep, or null for every category.</param>
    internal static bool Matches(LogEntry entry, LogLevel? level, LogCategory? category)
    {
        return (level is null || entry.Level == level)
               && (category is null || entry.Category == category);
    }
}
