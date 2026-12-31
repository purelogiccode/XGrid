using System;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class ChihiroDiscSourceTests : IDisposable
{
    private readonly string _root;

    public ChihiroDiscSourceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-chihiro-source-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void RequiresKey_RecognizesCueChdBinAndZipContents()
    {
        Assert.True(ChihiroDiscSource.RequiresKey(Path.Combine(_root, "game.cue")));
        Assert.True(ChihiroDiscSource.RequiresKey(Path.Combine(_root, "game.chd")));
        Assert.False(ChihiroDiscSource.RequiresKey(Path.Combine(_root, "game.iso")));
        Assert.False(ChihiroDiscSource.RequiresKey(Path.Combine(_root, "game.bin")));

        string redump = Path.Combine(_root, "redump.zip");
        using (ZipArchive archive = ZipFile.Open(redump, ZipArchiveMode.Create))
        {
            _ = archive.CreateEntry("game.cue");
        }

        Assert.True(ChihiroDiscSource.RequiresKey(redump));

        string xiso = Path.Combine(_root, "xiso.zip");
        using (ZipArchive archive = ZipFile.Open(xiso, ZipArchiveMode.Create))
        {
            _ = archive.CreateEntry("nested/game.iso");
        }

        Assert.False(ChihiroDiscSource.RequiresKey(xiso));
    }

    [Fact]
    public void IsSource_AcceptsTheSupportedSources()
    {
        Assert.True(ChihiroDiscSource.IsSource("game.cue"));
        Assert.True(ChihiroDiscSource.IsSource("game.chd"));
        Assert.True(ChihiroDiscSource.IsSource("game.zip"));
        Assert.True(ChihiroDiscSource.IsSource("game.iso"));
        Assert.True(ChihiroDiscSource.IsSource("game.xiso"));
        Assert.True(ChihiroDiscSource.IsSource("game.bin"));
        Assert.False(ChihiroDiscSource.IsSource("game.rar"));
        Assert.False(ChihiroDiscSource.IsSource(string.Empty));
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }
}
