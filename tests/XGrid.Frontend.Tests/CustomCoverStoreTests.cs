using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the custom-cover namespace and the rule that game images are untouched.</summary>
public sealed class CustomCoverStoreTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-custom-covers-" + Guid.NewGuid().ToString("N"));

    private string Covers => Path.Combine(_root, "covers");

    [Fact]
    public void Import_UsesTheTitleIdNameAndLeavesTheSourceAlone()
    {
        _ = Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "chosen.PNG");
        File.WriteAllBytes(source, [1, 2, 3, 4]);

        string target = CustomCoverStore.Import(source, Covers, 0x4D530002u, "title:4D530002");

        Assert.Equal(Path.Combine(Covers, "xgrid-custom", "4D530002.png"), target);
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(target));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void Import_WithNoTitleIdUsesAStableHash()
    {
        _ = Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "cover.jpg");
        File.WriteAllBytes(source, [9, 8, 7]);

        string first = CustomCoverStore.Import(source, Covers, 0, "D:\\Games\\Homebrew.iso");
        string second = CustomCoverStore.Import(source, Covers, 0, "d:\\games\\homebrew.iso");

        Assert.Equal(first, second);
        Assert.StartsWith("xgrid-", Path.GetFileName(first), StringComparison.Ordinal);
        Assert.EndsWith(".jpg", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_DeletesOnlyManagedCovers()
    {
        _ = Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "cover.png");
        File.WriteAllBytes(source, [1]);
        string target = CustomCoverStore.Import(source, Covers, 0x4D530002u, "title:4D530002");

        Assert.True(CustomCoverStore.Remove(target, Covers));
        Assert.False(File.Exists(target));

        string userFile = Path.Combine(Covers, "Halo.png");
        _ = Directory.CreateDirectory(Covers);
        File.WriteAllBytes(userFile, [2]);
        Assert.False(CustomCoverStore.Remove(userFile, Covers));
        Assert.True(File.Exists(userFile));

        string outside = Path.Combine(_root, "outside", "4D530002.png");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllBytes(outside, [3]);
        Assert.False(CustomCoverStore.Remove(outside, Covers));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Import_DoesNotModifyTheGameImage()
    {
        _ = Directory.CreateDirectory(_root);
        string game = Path.Combine(_root, "Halo.iso");
        File.WriteAllBytes(game, [0xAA, 0xBB]);
        string source = Path.Combine(_root, "cover.png");
        File.WriteAllBytes(source, [1]);

        _ = CustomCoverStore.Import(source, Covers, 0x4D530002u, "title:4D530002");
        _ = CustomCoverStore.Remove(
            Path.Combine(Covers, "xgrid-custom", "4D530002.png"),
            Covers);

        Assert.Equal([0xAA, 0xBB], File.ReadAllBytes(game));
    }

    [Fact]
    public void Import_RejectsUnsupportedFiles()
    {
        _ = Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "cover.txt");
        File.WriteAllText(source, "not an image");

        Assert.Throws<ArgumentException>(() =>
            CustomCoverStore.Import(source, Covers, 1, "title:00000001"));
    }

    [Fact]
    public void IsManagedFileName_RecognizesTheNamespace()
    {
        Assert.True(CustomCoverStore.IsManagedFileName("4D530002.png"));
        Assert.True(CustomCoverStore.IsManagedFileName("xgrid-0123456789abcdef.jpg"));
        Assert.False(CustomCoverStore.IsManagedFileName("Halo.png"));
        Assert.False(CustomCoverStore.IsManagedFileName("4D530002.txt"));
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
