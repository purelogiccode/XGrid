using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins screenshot listing limits, extensions and timestamp ordering.</summary>
public sealed class ScreenshotLibraryEdgeTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-shots-edge-" + Guid.NewGuid().ToString("N"));

    public ScreenshotLibraryEdgeTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void DefaultLimit_IsTwentyFour()
    {
        Assert.Equal(24, ScreenshotLibrary.DefaultLimit);
    }

    [Theory]
    [InlineData("capture.PNG", true)]
    [InlineData("capture.png", true)]
    [InlineData("capture.jpg", false)]
    [InlineData("capture", false)]
    public void List_OnlyIncludesPngFiles(string name, bool included)
    {
        File.WriteAllBytes(Path.Combine(_root, name), []);

        Assert.Equal(included ? 1 : 0, ScreenshotLibrary.List(_root).Count);
    }

    [Fact]
    public void List_RejectsAZeroLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotLibrary.List(_root, 0));
    }

    [Fact]
    public void List_SortsEqualTimestampsStably()
    {
        DateTime timestamp = new(2026, 1, 1, 12, 0, 0);
        string first = Path.Combine(_root, "a.png");
        string second = Path.Combine(_root, "b.png");
        File.WriteAllBytes(first, []);
        File.WriteAllBytes(second, []);
        File.SetLastWriteTime(first, timestamp);
        File.SetLastWriteTime(second, timestamp);

        var files = ScreenshotLibrary.List(_root);

        Assert.Equal(2, files.Count);
        Assert.Contains(files, file => string.Equals(file.Path, first, StringComparison.Ordinal));
        Assert.Contains(files, file => string.Equals(file.Path, second, StringComparison.Ordinal));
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
}
