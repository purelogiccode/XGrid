using System;
using System.IO;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxTitleKeyCatalogTests : IDisposable
{
    private readonly string _directory;

    public XboxTitleKeyCatalogTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-title-key-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder must not fail a test run.
        }
    }

    [Fact]
    public void AddFromFile_DoesNotRecurseForeverOnACyclicPlaylist()
    {
        File.WriteAllText(Path.Combine(_directory, "a.m3u"), "b.m3u\n");
        File.WriteAllText(Path.Combine(_directory, "b.m3u"), "a.m3u\n");
        var catalog = new XboxTitleKeyCatalog();

        bool added = catalog.AddFromFile(Path.Combine(_directory, "a.m3u"));

        Assert.False(added);
        Assert.Equal(0, catalog.Count);
    }
}
