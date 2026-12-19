using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins incremental library publication, progress metadata and cancellation.
/// </summary>
public sealed class LibraryScanTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-library-scan-" + Guid.NewGuid().ToString("N"));

    public LibraryScanTests()
    {
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Scan_PublishesPartialSnapshotsBeforeCompletion()
    {
        string games = Path.Combine(_root, "games");
        _ = Directory.CreateDirectory(games);
        for (int index = 0; index < 70; index++)
        {
            File.WriteAllBytes(Path.Combine(games, $"game-{index:000}.iso"), [0]);
        }

        var progress = new InlineProgress<LibraryScanUpdate>();
        List<GameEntry> result = GameLibraryService.Scan(
            [games],
            resolveTitleIds: false,
            progress: progress);

        Assert.Equal(70, result.Count);
        Assert.True(progress.Updates.Count >= 2);
        LibraryScanUpdate final = progress.Updates[^1];
        Assert.True(final.Completed);
        Assert.Equal(70, final.Games.Count);
        Assert.Equal(final.Games.Count, result.Count);
        Assert.Contains(progress.Updates, update => !update.Completed && update.Games.Count > 0);
        Assert.Contains(progress.Updates, update => !update.Completed && update.Games.Count < 70);
        Assert.All(
            progress.Updates,
            update => Assert.All(
                update.Games,
                game => Assert.True(GameLibraryService.IsGameCandidate(game.Path))));
    }

    [Fact]
    public void Scan_ReportsFileAndFolderProgressAcrossRoots()
    {
        string first = Path.Combine(_root, "first");
        string second = Path.Combine(_root, "second");
        _ = Directory.CreateDirectory(first);
        _ = Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "notes.txt"), "ignored");
        File.WriteAllBytes(Path.Combine(first, "one.iso"), [0]);
        File.WriteAllBytes(Path.Combine(second, "two.chd"), [0]);

        var progress = new InlineProgress<LibraryScanUpdate>();
        List<GameEntry> result = GameLibraryService.Scan(
            [first, second],
            resolveTitleIds: false,
            progress: progress);

        Assert.Equal(2, result.Count);
        Assert.NotEmpty(progress.Updates);
        Assert.All(progress.Updates, update => Assert.Equal(2, update.FolderCount));
        Assert.Contains(progress.Updates, update => !update.Completed && update.FoldersCompleted == 1);
        LibraryScanUpdate final = progress.Updates[^1];
        Assert.True(final.Completed);
        Assert.Equal(2, final.FoldersCompleted);
        Assert.Equal(3, final.FilesScanned);
        Assert.Equal(["one", "two"], final.Games.Select(entry => entry.Title).ToArray());
    }

    [Fact]
    public void Scan_CancellationStopsMidScanAndPublishesNoCompletion()
    {
        string games = Path.Combine(_root, "games");
        _ = Directory.CreateDirectory(games);
        for (int index = 0; index < 140; index++)
        {
            File.WriteAllBytes(Path.Combine(games, $"game-{index:000}.iso"), [0]);
        }

        using var progress = new CancellingProgress();
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = GameLibraryService.Scan(
                [games],
                resolveTitleIds: false,
                progress: progress,
                cancellationToken: progress.Token);
        });
        Assert.NotEmpty(progress.Updates);
        Assert.DoesNotContain(progress.Updates, update => update.Completed);
        Assert.All(progress.Updates, update => Assert.True(update.Games.Count < 140));
    }

    [Fact]
    public void Scan_RejectsAnAlreadyCancelledTokenBeforeEnumeration()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var progress = new InlineProgress<LibraryScanUpdate>();

        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = GameLibraryService.Scan(
                [_root],
                resolveTitleIds: false,
                progress: progress,
                cancellationToken: cancellation.Token);
        });
        Assert.Empty(progress.Updates);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    private sealed class InlineProgress<T>(Action<T>? callback = null) : IProgress<T>
    {
        internal List<T> Updates { get; } = [];

        public void Report(T value)
        {
            Updates.Add(value);
            callback?.Invoke(value);
        }
    }

    private sealed class CancellingProgress : IProgress<LibraryScanUpdate>, IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();

        internal List<LibraryScanUpdate> Updates { get; } = [];

        internal CancellationToken Token => _cancellation.Token;

        public void Report(LibraryScanUpdate value)
        {
            Updates.Add(value);
            if (!value.Completed && value.Games.Count > 0)
            {
                _cancellation.Cancel();
            }
        }

        public void Dispose()
        {
            _cancellation.Dispose();
        }
    }
}
