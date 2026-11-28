using System;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the selectable activity-log text used by the shell.</summary>
public sealed class LogTextFormatterTests
{
    [Fact]
    public void Format_UsesAStableClockAndSeverityColumn()
    {
        var timestamp = new DateTimeOffset(2026, 11, 28, 15, 4, 5, TimeSpan.FromHours(-3));
        LogEntry[] entries =
        [
            new(timestamp, LogLevel.Info, "one"),
            new(timestamp, LogLevel.Warning, "two"),
        ];

        string clock = entries[0].TimeText;
        Assert.Equal(
            clock + " INFO  one\n" + clock + " WARN  two\n",
            LogTextFormatter.Format(entries));
    }

    [Fact]
    public void Format_ReturnsEmptyForNoEntries()
    {
        Assert.Equal(string.Empty, LogTextFormatter.Format([]));
    }
}
