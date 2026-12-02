using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins crash-report discovery: the shell points at the newest dump or backtrace
/// the core wrote for the failed launch and ignores older ones.
/// </summary>
public sealed class CrashReportsTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-crash-reports-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Directory_IsUnderTheDataFolder()
    {
        string expected = Path.Combine(_directory, "xemu", "dumps");
        Assert.Equal(expected, CrashReports.Directory(_directory));
    }

    [Fact]
    public void Newest_WhenNothingWasWritten_ReturnsNull()
    {
        Assert.Null(CrashReports.Newest(_directory));
    }

    [Fact]
    public void Newest_PicksTheYoungestReport()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string older = Path.Combine(reports, "xgrid-crash-older.dmp");
        string newer = Path.Combine(reports, "xgrid-crash-newer.txt");
        File.WriteAllText(older, "old");
        File.WriteAllText(newer, "new");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);

        Assert.Equal(newer, CrashReports.Newest(_directory));
    }

    [Fact]
    public void Newest_IncludesTheCrashEventJson()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string eventFile = Path.Combine(reports, "xgrid-crash-event.json");
        File.WriteAllText(eventFile, "{}");

        Assert.Equal(eventFile, CrashReports.Newest(_directory));
    }

    [Fact]
    public void Newest_IgnoresReportsFromBeforeTheFailedLaunch()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string stale = Path.Combine(reports, "xgrid-crash-stale.dmp");
        File.WriteAllText(stale, "stale");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));

        Assert.Null(CrashReports.Newest(_directory, DateTimeOffset.UtcNow.AddMinutes(-5)));
    }

    [Fact]
    public void Newest_IgnoresFilesThatAreNotReports()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        File.WriteAllText(Path.Combine(reports, "notes.log"), "not a report");

        Assert.Null(CrashReports.Newest(_directory));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
