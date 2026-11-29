using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins local-cover indexing boundaries and tie-breaking.</summary>
public sealed class LocalCoverIndexEdgeTests : IDisposable
{
    private readonly string _root;
    private readonly string _covers;

    public LocalCoverIndexEdgeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-local-covers-edge-" + Guid.NewGuid().ToString("N"));
        _covers = Path.Combine(_root, "covers");
        _ = Directory.CreateDirectory(_covers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankOrMissingDirectoryReturnsEmpty(string? directory)
    {
        LocalCoverIndex index = LocalCoverIndex.Create(directory);

        Assert.Same(LocalCoverIndex.Empty, index);
        Assert.Equal(0, index.Count);
    }

    [Theory]
    [InlineData("cover.png", true)]
    [InlineData("cover.PNG", true)]
    [InlineData("cover.jpg", true)]
    [InlineData("cover.JPEG", true)]
    [InlineData("cover.webp", true)]
    [InlineData("cover.bmp", true)]
    [InlineData("cover.gif", false)]
    [InlineData("cover", false)]
    public void IsImage_RecognizesTheSupportedExtensions(string path, bool expected)
    {
        Assert.Equal(expected, LocalCoverIndex.IsImage(path));
    }

    [Fact]
    public void Find_TitleIdWinsOverAnExactFileName()
    {
        string byId = Touch("4D530002.png");
        _ = Touch("Halo.png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        CoverMatch? match = index.Find("Halo", "Halo", 0x4D530002u);

        Assert.NotNull(match);
        Assert.Equal(byId, match.Path);
        Assert.Equal("local-title-id", match.Source);
    }

    [Fact]
    public void Find_ExactFileNameIsCaseInsensitive()
    {
        string cover = Touch("Halo 2.png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        CoverMatch? match = index.Find("Different title", "halo 2", 0);

        Assert.NotNull(match);
        Assert.Equal(cover, match.Path);
        Assert.Equal("local-exact", match.Source);
    }

    [Fact]
    public void Find_WithoutFuzzyDoesNotAcceptATypo()
    {
        _ = Touch("Panzer Dragoon Orta.png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        Assert.Null(index.Find(
            "Panzer Dragoon Ort",
            null,
            0,
            new CoverMatchOptions { Fuzzy = false }));
    }

    [Fact]
    public void Find_UsesTheYearTieBreak()
    {
        _ = Touch("Halo 2 (2004).png");
        string wanted = Touch("Halo 2 (2007).png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        CoverMatch? match = index.Find(
            "Halo 2",
            null,
            0,
            new CoverMatchOptions { Year = "2007" });

        Assert.NotNull(match);
        Assert.Equal(wanted, match.Path);
        Assert.Equal("2007", match.Year);
    }

    [Fact]
    public void Find_RejectsACoverBelowTheThreshold()
    {
        _ = Touch("Completely Different.png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        Assert.Null(index.Find(
            "Halo",
            null,
            0,
            new CoverMatchOptions { Threshold = 0.95 }));
    }

    [Fact]
    public void Create_IgnoresDirectoriesEvenWithAnImageExtension()
    {
        _ = Directory.CreateDirectory(Path.Combine(_covers, "not-a-file.png"));
        _ = Touch("Halo.png");

        Assert.Equal(1, LocalCoverIndex.Create(_covers).Count);
    }

    [Fact]
    public void Find_ReturnsNullForBlankQueryWithoutACover()
    {
        _ = Touch("Halo.png");
        LocalCoverIndex index = LocalCoverIndex.Create(_covers);

        Assert.Null(index.Find(" ", null, 0));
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

    private string Touch(string name)
    {
        string path = Path.Combine(_covers, name);
        File.WriteAllBytes(path, []);
        return path;
    }
}
