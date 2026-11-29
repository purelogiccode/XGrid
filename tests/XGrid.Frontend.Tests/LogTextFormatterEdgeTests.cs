using System;
using System.Linq;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins severity labels, line endings and null handling.</summary>
public sealed class LogTextFormatterEdgeTests
{
    private static readonly DateTimeOffset Timestamp =
        new(2026, 11, 28, 15, 4, 5, TimeSpan.FromHours(-3));

    [Fact]
    public void Format_UsesTheErrorAndDebugLabels()
    {
        string clock = new LogEntry(Timestamp, LogLevel.Info, "x").TimeText;
        LogEntry[] entries =
        [
            new(Timestamp, LogLevel.Error, "failed"),
            new(Timestamp, LogLevel.Debug, "detail"),
        ];

        Assert.Equal(
            clock + " ERROR failed\n" + clock + " DEBUG detail\n",
            LogTextFormatter.Format(entries));
    }

    [Fact]
    public void Format_KeepsMultiLineMessagesIntact()
    {
        string clock = new LogEntry(Timestamp, LogLevel.Info, "x").TimeText;
        var entry = new LogEntry(Timestamp, LogLevel.Info, "line one\nline two");

        Assert.Equal(clock + " INFO  line one\nline two\n", LogTextFormatter.Format([entry]));
    }

    [Fact]
    public void Format_WritesOneTrailingNewlinePerEntry()
    {
        string text = LogTextFormatter.Format(
        [
            new LogEntry(Timestamp, LogLevel.Info, "one"),
            new LogEntry(Timestamp, LogLevel.Info, "two"),
        ]);

        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Count(character => character == '\n'));
    }

    [Fact]
    public void Format_RejectsANullCollection()
    {
        Assert.Throws<ArgumentNullException>(() => LogTextFormatter.Format(null!));
    }

    [Fact]
    public void TimeText_IsInvariantLocalTime()
    {
        var entry = new LogEntry(Timestamp, LogLevel.Info, "x");

        Assert.Matches("^[0-9]{2}:[0-9]{2}:[0-9]{2}$", entry.TimeText);
    }
}
