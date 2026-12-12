using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins play-history persistence: one completed session per launch, newest
/// first, capped on disk, and a corrupt or newer file never breaks startup.
/// </summary>
public sealed class PlayHistoryTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-play-history-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void BeginThenComplete_RecordsTheSession()
    {
        var store = new PlayHistoryStore(_directory);

        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        PlayHistoryEntry? entry = store.Complete(Start.AddMinutes(92), faulted: false);

        PlayHistoryEntry recorded = Assert.Single(store.Entries);
        Assert.Same(recorded, entry);
        Assert.Equal("Halo", recorded.Title);
        Assert.Equal(@"C:\Games\Halo.iso", recorded.Path);
        Assert.Equal(Start, recorded.StartedUtc);
        Assert.Equal(Start.AddMinutes(92), recorded.EndedUtc);
        Assert.Equal(5520, recorded.Seconds);
        Assert.False(recorded.Faulted);
    }

    [Fact]
    public void Complete_WithoutBegin_ReturnsNull()
    {
        var store = new PlayHistoryStore(_directory);

        Assert.Null(store.Complete(Start, faulted: false));
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void Complete_ClampsAnEndBeforeTheStart()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);

        PlayHistoryEntry entry = Assert.IsType<PlayHistoryEntry>(
            store.Complete(Start.AddMinutes(-5), faulted: false));

        Assert.Equal(Start, entry.EndedUtc);
        Assert.Equal(0, entry.Seconds);
    }

    [Fact]
    public void Entries_AreNewestFirst()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        store.Complete(Start.AddMinutes(10), faulted: false);
        store.Begin(@"C:\Games\Fable.iso", "Fable", Start.AddHours(1));
        store.Complete(Start.AddHours(1).AddMinutes(10), faulted: false);

        Assert.Equal(["Fable", "Halo"], [store.Entries[0].Title, store.Entries[1].Title]);
    }

    [Fact]
    public void Begin_WhileASessionIsActive_CompletesThePreviousSession()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);

        store.Begin(@"C:\Games\Fable.iso", "Fable", Start.AddMinutes(5));

        Assert.Equal(["Halo"], [store.Entries[0].Title]);
        Assert.True(store.HasActiveSession);
        Assert.Equal("Fable", store.ActiveTitle);
    }

    [Fact]
    public void SaveThenReload_RoundTripsTheHistory()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        store.Complete(Start.AddMinutes(3), faulted: true);

        var reloaded = new PlayHistoryStore(_directory);

        PlayHistoryEntry entry = Assert.Single(reloaded.Entries);
        Assert.Equal("Halo", entry.Title);
        Assert.Equal(180, entry.Seconds);
        Assert.True(entry.Faulted);
        Assert.False(File.Exists(reloaded.FilePath + ".tmp"));
    }

    [Fact]
    public void Load_CorruptFile_BacksUpAndStartsEmpty()
    {
        var store = new PlayHistoryStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(store.FilePath, "{ not json");

        var reloaded = new PlayHistoryStore(_directory);

        Assert.Empty(reloaded.Entries);
        Assert.True(File.Exists(reloaded.FilePath + ".bak"));
        Assert.NotNull(reloaded.LastLoadProblem);
    }

    [Fact]
    public void Load_NewerSchema_BacksUpAndStartsEmpty()
    {
        var store = new PlayHistoryStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(store.FilePath, """{"SchemaVersion":99,"Entries":[]}""");

        var reloaded = new PlayHistoryStore(_directory);

        Assert.Empty(reloaded.Entries);
        Assert.True(File.Exists(reloaded.FilePath + ".newer"));
        Assert.NotNull(reloaded.LastLoadProblem);
    }

    [Fact]
    public void Entries_AreCappedAtTheMaximum()
    {
        var store = new PlayHistoryStore(_directory);
        for (int index = 0; index < PlayHistoryStore.MaxEntries + 5; index++)
        {
            store.Begin(
                @"C:\Games\Game" + index + ".iso",
                "Game " + index,
                Start.AddSeconds(index));
            store.Complete(Start.AddSeconds(index + 1), faulted: false);
        }

        Assert.Equal(PlayHistoryStore.MaxEntries, store.Entries.Count);
        Assert.Equal("Game 504", store.Entries[0].Title);
    }

    [Fact]
    public void Reload_ReReadsTheFileAndKeepsTheActiveSession()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        store.Complete(Start.AddMinutes(1), faulted: false);
        store.Begin(@"C:\Games\Fable.iso", "Fable", Start.AddHours(1));
        File.WriteAllText(store.FilePath, """{"SchemaVersion":1,"Entries":[]}""");

        store.Reload();

        Assert.Empty(store.Entries);
        Assert.True(store.HasActiveSession);
        Assert.Equal("Fable", store.ActiveTitle);
    }

    [Fact]
    public void Clear_RemovesCompletedSessions()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        store.Complete(Start.AddMinutes(1), faulted: false);

        store.Clear();

        Assert.Empty(store.Entries);
        Assert.Empty(new PlayHistoryStore(_directory).Entries);
    }

    [Fact]
    public void Save_WhenTheTemporaryPathIsBlocked_KeepsTheSessionInMemory()
    {
        var store = new PlayHistoryStore(_directory);
        Directory.CreateDirectory(store.FilePath + ".tmp");
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);

        PlayHistoryEntry entry = Assert.IsType<PlayHistoryEntry>(
            store.Complete(Start.AddMinutes(1), faulted: false));

        Assert.Single(store.Entries);
        Assert.Equal("Halo", entry.Title);
        Assert.NotNull(store.LastSaveProblem);
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(42, "42s")]
    [InlineData(72, "1m 12s")]
    [InlineData(3725, "1h 02m")]
    public void FormatDuration_ProducesCompactLabels(long seconds, string expected)
    {
        Assert.Equal(expected, PlayHistoryEntry.FormatDuration(seconds));
    }

    [Fact]
    public void Load_WhenTheFileCannotBeRead_IsReadOnlyAndDoesNotOverwriteIt()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "play-history.json");
        File.WriteAllText(
            path,
            """{"SchemaVersion":1,"Entries":[{"Path":"C:\\Games\\Halo.iso","Title":"Halo","StartedUtc":"2026-12-01T12:00:00Z","EndedUtc":"2026-12-01T12:10:00Z","Seconds":600,"Faulted":false}]}""");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new PlayHistoryStore(_directory);

            Assert.True(store.IsReadOnly);
            Assert.Empty(store.Entries);
            store.Begin(@"C:\Games\Fable.iso", "Fable", Start);
            store.Complete(Start.AddMinutes(1), faulted: false);
            Assert.False(string.IsNullOrWhiteSpace(store.LastSaveProblem));
        }

        var reloaded = new PlayHistoryStore(_directory);
        Assert.False(reloaded.IsReadOnly);
        PlayHistoryEntry entry = Assert.Single(reloaded.Entries);
        Assert.Equal("Halo", entry.Title);
    }

    [Fact]
    public void Clear_WhenTheSaveFails_RestoresTheInMemoryHistory()
    {
        var store = new PlayHistoryStore(_directory);
        store.Begin(@"C:\Games\Halo.iso", "Halo", Start);
        store.Complete(Start.AddMinutes(5), faulted: false);
        Directory.CreateDirectory(store.FilePath + ".tmp");

        store.Clear();

        Assert.Single(store.Entries);
        Assert.Equal("Halo", store.Entries[0].Title);
        Assert.False(string.IsNullOrWhiteSpace(store.LastSaveProblem));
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
