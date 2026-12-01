using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class ChihiroDiscCacheTests : IDisposable
{
    private readonly string _root;

    public ChihiroDiscCacheTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-chihiro-cache-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Prepare_ConvertsAnXboxogIsoAndReusesTheCache()
    {
        string iso = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(iso, ChihiroNetbootBuilderTests.BuildXiso());
        string cache = Path.Combine(_root, "cache");

        ChihiroDiscImage first = ChihiroDiscCache.Prepare(iso, null, cache);
        ChihiroDiscImage second = ChihiroDiscCache.Prepare(iso, null, cache);

        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Equal(first.ImagePath, second.ImagePath);
        Assert.False(string.Equals(iso, first.ImagePath, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(first.ImagePath));
        Assert.Equal("FATX", ReadMagic(first.ImagePath));
        Assert.Equal("game", first.Title);
    }

    [Fact]
    public void Prepare_ExtractsAnXboxogIsoFromAZip()
    {
        string iso = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(iso, ChihiroNetbootBuilderTests.BuildXiso());
        string zip = Path.Combine(_root, "game.zip");
        using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("nested/game.iso");
            using Stream destination = entry.Open();
            using FileStream source = File.OpenRead(iso);
            source.CopyTo(destination);
        }

        ChihiroDiscImage image = ChihiroDiscCache.Prepare(zip, null, Path.Combine(_root, "cache"));

        Assert.False(image.FromCache);
        Assert.True(File.Exists(image.ImagePath));
        Assert.Equal("FATX", ReadMagic(image.ImagePath));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "cache"), "extract-*"));
    }

    [Fact]
    public void Prepare_RejectsAnImageThatIsNotFatx()
    {
        string bin = Path.Combine(_root, "not-fatx.bin");
        File.WriteAllText(bin, "plain data");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => ChihiroDiscCache.Prepare(bin, null, Path.Combine(_root, "cache")));

        Assert.Contains("FATX", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RequiresKey_RecognizesCueChdBinAndZipContents()
    {
        Assert.True(ChihiroDiscCache.RequiresKey(Path.Combine(_root, "game.cue")));
        Assert.True(ChihiroDiscCache.RequiresKey(Path.Combine(_root, "game.chd")));
        Assert.False(ChihiroDiscCache.RequiresKey(Path.Combine(_root, "game.iso")));
        Assert.False(ChihiroDiscCache.RequiresKey(Path.Combine(_root, "game.bin")));

        string zip = Path.Combine(_root, "redump.zip");
        using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            _ = archive.CreateEntry("game.cue");
        }

        Assert.True(ChihiroDiscCache.RequiresKey(zip));
    }

    [Fact]
    public void IsSource_AcceptsTheSupportedSources()
    {
        Assert.True(ChihiroDiscCache.IsSource("game.cue"));
        Assert.True(ChihiroDiscCache.IsSource("game.chd"));
        Assert.True(ChihiroDiscCache.IsSource("game.zip"));
        Assert.True(ChihiroDiscCache.IsSource("game.iso"));
        Assert.True(ChihiroDiscCache.IsSource("game.bin"));
        Assert.False(ChihiroDiscCache.IsSource("game.rar"));
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    private static string ReadMagic(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] magic = new byte[4];
        stream.ReadExactly(magic);
        return Encoding.ASCII.GetString(magic);
    }
}
