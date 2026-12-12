using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins render-catalog parsing and title matching.</summary>
public sealed class RenderTestCatalogTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-render-catalog-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Load_MatchesTitleIdPathAndName()
    {
        string path = WriteCatalog();
        RenderTestCatalog catalog = RenderTestCatalog.Load(path);

        RenderTestResult byId = Assert.IsType<RenderTestResult>(catalog.Find(0x4D530002, null, null));
        Assert.True(byId.Passed);
        Assert.Equal("Render OK", byId.Label);
        Assert.Contains("not playability", byId.Detail, StringComparison.Ordinal);

        RenderTestResult byPath = Assert.IsType<RenderTestResult>(
            catalog.Find(0, "E:\\Games\\Halo - Combat Evolved (USA).iso", "Unknown"));
        Assert.Same(byId, byPath);

        RenderTestResult byUnixPath = Assert.IsType<RenderTestResult>(
            catalog.Find(0, "/mnt/games/Halo - Combat Evolved (USA).iso", "Unknown"));
        Assert.Same(byId, byUnixPath);

        RenderTestResult byName = Assert.IsType<RenderTestResult>(
            catalog.Find(0, "E:\\Games\\other.iso", "Halo - Combat Evolved"));
        Assert.Same(byId, byName);

        RenderTestResult black = Assert.IsType<RenderTestResult>(
            catalog.Find(0x4D530003, null, null));
        Assert.True(black.Failed);
        Assert.Equal("Black screen", black.Label);
    }

    [Fact]
    public void Load_ResolvesTheScreenshotAgainstTheCatalogFolder()
    {
        string path = WriteCatalog();
        RenderTestCatalog catalog = RenderTestCatalog.Load(path);

        RenderTestResult result = catalog.Find(0x4D530002, null, null)!;

        Assert.Equal(
            Path.Combine(_directory, "assets", "compatibility", "halo-20s.jpg"),
            result.ScreenshotPath);
        Assert.Equal(2, catalog.Count);
    }

    [Fact]
    public void Find_ReturnsNullForAnUnscannedTitle()
    {
        RenderTestCatalog catalog = RenderTestCatalog.Load(WriteCatalog());

        Assert.Null(catalog.Find(0x00000001, "missing.iso", "Missing"));
    }

    [Fact]
    public void Load_WithInvalidJson_ReturnsEmpty()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "compatibility.json");
        File.WriteAllText(path, "{ broken");

        RenderTestCatalog catalog = RenderTestCatalog.Load(path);

        Assert.Equal(0, catalog.Count);
        Assert.Null(catalog.SourcePath);
    }

    private string WriteCatalog()
    {
        _ = Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "compatibility.json");
        File.WriteAllText(
            path,
            """
            {
              "generatedAt": "2026-12-08T23:57:06Z",
              "games": [
                {
                  "name": "Halo - Combat Evolved",
                  "relativePath": "E:\\Games\\Halo - Combat Evolved (USA).iso",
                  "titleId": "0x4D530002",
                  "status": "rendered",
                  "render": true,
                  "phase": "game at 20s",
                  "screenshot": "assets/compatibility/halo-20s.jpg"
                },
                {
                  "name": "Broken Title",
                  "relativePath": "Broken Title.iso",
                  "titleId": "0x4D530003",
                  "status": "black",
                  "render": false,
                  "phase": "black",
                  "screenshot": "assets/compatibility/broken-20s.jpg"
                }
              ]
            }
            """);
        return path;
    }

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
