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
        string newer = Path.Combine(reports, "xgrid-crash-newer.dmp");
        File.WriteAllText(older, "old");
        File.WriteAllText(newer, "new");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);

        Assert.Equal(newer, CrashReports.Newest(_directory));
    }

    [Fact]
    public void Newest_PrefersTheReadableSummaryOverTheDump()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string json = Path.Combine(reports, "xgrid-crash-summary.json");
        string dump = Path.Combine(reports, "xgrid-crash-summary.dmp");
        File.WriteAllText(json, "{}");
        File.WriteAllText(dump, "dump");
        File.SetLastWriteTimeUtc(json, DateTime.UtcNow.AddSeconds(-1));
        File.SetLastWriteTimeUtc(dump, DateTime.UtcNow);

        Assert.Equal(json, CrashReports.Newest(_directory));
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

    [Fact]
    public void ReadNewest_ParsesTheJsonAndCompanionBacktrace()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string json = Path.Combine(reports, "xgrid-crash-json.json");
        string text = Path.Combine(reports, "xgrid-crash-json.txt");
        File.WriteAllText(
            json,
            """{"message":"unexpected exit","exception":"0xc0000005","address":"0x1234","dump":"C:/dumps/xgrid.dmp"}""");
        File.WriteAllText(text, "frame one\nframe two");
        File.SetLastWriteTimeUtc(text, DateTime.UtcNow.AddSeconds(-1));
        File.SetLastWriteTimeUtc(json, DateTime.UtcNow);

        CoreCrashDetails? details = CrashReports.ReadNewest(_directory);

        Assert.NotNull(details);
        Assert.Equal(json, details.Path);
        Assert.Contains("0xc0000005", details.Summary, StringComparison.Ordinal);
        Assert.Contains("0x1234", details.Summary, StringComparison.Ordinal);
        Assert.Contains("local only", details.Summary, StringComparison.Ordinal);
        Assert.Contains("frame one", details.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadNewest_ParsesThePosixSignalAndPid()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string json = Path.Combine(reports, "xgrid-crash-posix.json");
        string text = Path.Combine(reports, "xgrid-crash-posix.txt");
        File.WriteAllText(
            json,
            """{"message":"unexpected exit","signal":11,"pid":42,"report":"C:/dumps/xgrid-crash-posix.txt"}""");
        File.WriteAllText(text, "signal 11\n#0 frame");

        CoreCrashDetails? details = CrashReports.ReadNewest(_directory);

        Assert.NotNull(details);
        Assert.Equal(json, details.Path);
        Assert.Contains("signal 11", details.Summary, StringComparison.Ordinal);
        Assert.Contains("pid 42", details.Summary, StringComparison.Ordinal);
        Assert.Contains("#0 frame", details.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadNewest_UsesABacktraceFileDirectly()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string text = Path.Combine(reports, "xgrid-crash-backtrace.txt");
        File.WriteAllText(text, "signal 11\n#0 frame");

        CoreCrashDetails? details = CrashReports.ReadNewest(_directory);

        Assert.NotNull(details);
        Assert.Equal(text, details.Path);
        Assert.Contains("signal 11", details.Summary, StringComparison.Ordinal);
        Assert.Contains("#0 frame", details.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadNewest_WithOnlyADump_DoesNotReadTheBinary()
    {
        string reports = CrashReports.Directory(_directory);
        Directory.CreateDirectory(reports);
        string dump = Path.Combine(reports, "xgrid-crash-only.dmp");
        File.WriteAllBytes(dump, [0x4D, 0x44, 0x4D, 0x50, 0x00, 0xFF, 0x10, 0x42]);

        CoreCrashDetails? details = CrashReports.ReadNewest(_directory);

        Assert.NotNull(details);
        Assert.Equal(dump, details.Path);
        Assert.Contains("stay on this machine", details.StackTrace, StringComparison.Ordinal);
        Assert.DoesNotContain("MDMP", details.StackTrace, StringComparison.Ordinal);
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
