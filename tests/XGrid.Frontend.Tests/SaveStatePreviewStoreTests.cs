using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the bounded save-state preview folder. Previews are copies of core
/// screenshots; cleanup must never keep an unbounded number of files.
/// </summary>
public sealed class SaveStatePreviewStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-state-previews-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void TryCopy_CopiesTheScreenshotAndOverwritesTheSameState()
    {
        string screenshot = WriteFile("shot.png", [1, 2, 3]);
        var store = new SaveStatePreviewStore(_directory);

        Assert.True(store.TryCopy(screenshot, "xgrid-slot-1", out string first, out string problem));
        Assert.Empty(problem);
        Assert.True(File.Exists(first));
        Assert.Equal(Path.Combine(_directory, "xemu", "save-state-previews"), Path.GetDirectoryName(first));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(first));

        File.WriteAllBytes(screenshot, [4, 5]);
        Assert.True(store.TryCopy(screenshot, "xgrid-slot-1", out string second, out _));
        Assert.Equal(first, second);
        Assert.Equal([4, 5], File.ReadAllBytes(second));
    }

    [Fact]
    public void PreviewPath_SanitizesTheSnapshotName()
    {
        var store = new SaveStatePreviewStore(_directory);

        string path = store.PreviewPath("xgrid/slot:1");

        Assert.Equal(Path.GetDirectoryName(path), store.DirectoryPath);
        Assert.DoesNotContain('/', Path.GetFileName(path));
        Assert.DoesNotContain(':', Path.GetFileName(path));
        Assert.EndsWith(".png", path, StringComparison.Ordinal);
    }

    [Fact]
    public void TryCopy_WhenTheScreenshotIsMissing_ReturnsFalse()
    {
        var store = new SaveStatePreviewStore(_directory);

        Assert.False(store.TryCopy(
            Path.Combine(_directory, "missing.png"),
            "xgrid-slot-1",
            out _,
            out string problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void Delete_RemovesOnlyTheNamedPreview()
    {
        var store = new SaveStatePreviewStore(_directory);
        string screenshot = WriteFile("shot.png", [1]);
        Assert.True(store.TryCopy(screenshot, "one", out string one, out _));
        Assert.True(store.TryCopy(screenshot, "two", out string two, out _));

        store.Delete("one");

        Assert.False(File.Exists(one));
        Assert.True(File.Exists(two));
    }

    [Fact]
    public void Prune_RemovesUnreferencedPreviews()
    {
        var store = new SaveStatePreviewStore(_directory);
        string screenshot = WriteFile("shot.png", [1]);
        Assert.True(store.TryCopy(screenshot, "referenced", out string kept, out _));
        Assert.True(store.TryCopy(screenshot, "orphaned", out string orphaned, out _));

        IReadOnlyList<string> removed = store.Prune(
        [
            new SaveStateEntry
            {
                SnapshotName = "referenced",
                SavedAtUtc = DateTimeOffset.UtcNow,
            },
        ]);

        Assert.Contains(orphaned, removed, StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(orphaned));
    }

    [Fact]
    public void Prune_EnforcesThePreviewCountOldestFirst()
    {
        var store = new SaveStatePreviewStore(_directory);
        string screenshot = WriteFile("shot.png", [1]);
        var entries = new List<SaveStateEntry>();
        var paths = new List<string>();
        for (int index = 0; index < SaveStatePreviewStore.MaxPreviews + 2; index++)
        {
            string name = "state-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(store.TryCopy(screenshot, name, out string path, out _));
            paths.Add(path);
            entries.Add(new SaveStateEntry
            {
                SnapshotName = name,
                SavedAtUtc = DateTimeOffset.UtcNow.AddMinutes(index),
            });
        }

        IReadOnlyList<string> removed = store.Prune(entries);

        Assert.Equal(2, removed.Count);
        Assert.Contains(paths[0], removed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(paths[1], removed, StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(paths[^1]));
    }

    private string WriteFile(string name, byte[] bytes)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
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
