using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the static hover-preview policy: no decode is scheduled by a binding
/// read or for visible cards, and a preview request is one-shot per result.
/// </summary>
public sealed class LibraryHoverPreviewTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-hover-preview-" + Guid.NewGuid().ToString("N"));

    public LibraryHoverPreviewTests()
    {
        _ = Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void ReadingRenderPreview_DoesNotStartADecode()
    {
        using var covers = new CoverArtCache();
        GameListItem item = CreateItem(covers);
        item.SetRenderTest(null, hoverPreviews: true);
        item.SetCustomCoverPath(Path.Combine(_directory, "missing-cover.png"));

        Assert.Null(item.RenderPreview);
        Assert.False(item.HoverPreviewRequested);
        Assert.False(item.ShowRenderPreview);
    }

    [Fact]
    public void EnsureHoverPreviewLoaded_StartsOnceOnlyOnTheHoverPath()
    {
        using var covers = new CoverArtCache();
        GameListItem item = CreateItem(covers);
        item.SetRenderTest(null, hoverPreviews: true);
        item.SetCustomCoverPath(Path.Combine(_directory, "missing-cover.png"));

        item.EnsureHoverPreviewLoaded();
        item.EnsureHoverPreviewLoaded();

        Assert.True(item.HoverPreviewRequested);
        Assert.Null(item.RenderPreview);
        Assert.False(item.ShowRenderPreview);
    }

    [Fact]
    public void HoverPreviewsOff_IgnoresTheRequestAndNewResultsResetIt()
    {
        using var covers = new CoverArtCache();
        GameListItem item = CreateItem(covers);
        item.SetRenderTest(null, hoverPreviews: false);
        item.SetCustomCoverPath(Path.Combine(_directory, "missing-cover.png"));

        item.EnsureHoverPreviewLoaded();
        Assert.False(item.HoverPreviewRequested);

        item.SetRenderTest(null, hoverPreviews: true);
        item.EnsureHoverPreviewLoaded();
        Assert.True(item.HoverPreviewRequested);

        item.SetRenderTest(new RenderTestResult
        {
            Status = "rendered",
            Rendered = true,
        }, hoverPreviews: true);
        Assert.False(item.HoverPreviewRequested);
    }

    [Fact]
    public void ReplacingTheCustomCoverInvalidatesThePreviewRequest()
    {
        using var covers = new CoverArtCache();
        GameListItem item = CreateItem(covers);
        item.SetRenderTest(null, hoverPreviews: true);
        item.SetCustomCoverPath(Path.Combine(_directory, "missing-cover.png"));
        item.EnsureHoverPreviewLoaded();
        Assert.True(item.HoverPreviewRequested);

        item.SetCustomCoverPath(Path.Combine(_directory, "another-missing-cover.png"));

        Assert.False(item.HoverPreviewRequested);
        Assert.Null(item.RenderPreview);
    }

    private GameListItem CreateItem(CoverArtCache covers)
    {
        string path = Path.Combine(_directory, "game.iso");
        File.WriteAllBytes(path, [0]);
        GameEntry entry = Assert.IsType<GameEntry>(GameEntry.FromFile(path));
        return new GameListItem(entry, static _ => { }, static _ => { }, covers);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
