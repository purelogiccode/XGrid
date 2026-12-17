using System;
using System.IO;
using System.Linq;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class TestMediaDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xgrid-discovery-" + Guid.NewGuid().ToString("N"));

    public TestMediaDiscoveryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    [Fact]
    public void FolderDiscovery_FindsSupportedImagesRecursivelyAndSkipsOthers()
    {
        string nested = Path.Combine(_root, "sub");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(_root, "b.chd"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "a.iso"), [1]);
        File.WriteAllBytes(Path.Combine(nested, "c.ZAR"), [1]);
        File.WriteAllBytes(Path.Combine(nested, "d.cci"), [1]);
        File.WriteAllBytes(Path.Combine(nested, "e.xiso"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "ignored.xbe"), [1]);
        File.WriteAllBytes(Path.Combine(nested, "chihiro.bin"), [1]);
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "x");

        var request = new TestRunRequest();
        request.Folders.Add(_root);

        var found = TestMediaDiscovery.Discover(request);

        Assert.Equal(
            ["a.iso", "b.chd", "c.ZAR", "d.cci", "e.xiso"],
            found.Select(static file => file.FileName),
            StringComparer.Ordinal);
        Assert.Equal(found.Count, found.Select(static file => file.Slug).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void DuplicateBaseNames_GetUniqueSlugs()
    {
        string first = Path.Combine(_root, "one");
        string second = Path.Combine(_root, "two");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllBytes(Path.Combine(first, "My Game!.iso"), [1]);
        File.WriteAllBytes(Path.Combine(second, "My Game!.chd"), [1]);

        var request = new TestRunRequest();
        request.Folders.Add(_root);
        var found = TestMediaDiscovery.Discover(request);

        Assert.Equal(
            ["My Game!.iso", "My Game!.chd"],
            found.Select(static file => file.FileName),
            StringComparer.Ordinal);
        Assert.Equal("my-game", found[0].Slug);
        Assert.Equal("my-game-2", found[1].Slug);
    }

    [Fact]
    public void ExplicitDiscAndList_DeduplicateAndResolveRelativePaths()
    {
        string disc = Path.Combine(_root, "Halo.iso");
        File.WriteAllBytes(disc, [1]);
        string list = Path.Combine(_root, "games.txt");
        File.WriteAllText(list, """
            # comment
            Halo.iso
            Halo.iso
            """);

        var request = new TestRunRequest();
        request.Discs.Add(disc);
        request.Lists.Add(list);

        var found = TestMediaDiscovery.Discover(request);

        Assert.Single(found);
        Assert.Equal("halo", found[0].Slug);
    }

    [Fact]
    public void UnsupportedExplicitImage_IsRejected()
    {
        string bin = Path.Combine(_root, "game.bin");
        File.WriteAllBytes(bin, [1]);
        var request = new TestRunRequest();
        request.Discs.Add(bin);

        TestConfigurationException exception = Assert.Throws<TestConfigurationException>(
            () => TestMediaDiscovery.Discover(request));
        Assert.Contains("Unsupported", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingOrEmptyInputs_AreRejected()
    {
        var none = new TestRunRequest();
        Assert.Throws<TestConfigurationException>(() => TestMediaDiscovery.Discover(none));

        var missingList = new TestRunRequest();
        missingList.Lists.Add(Path.Combine(_root, "nope.txt"));
        Assert.Throws<TestConfigurationException>(() => TestMediaDiscovery.Discover(missingList));

        var missingEntry = new TestRunRequest();
        string list = Path.Combine(_root, "bad-list.txt");
        File.WriteAllText(list, "missing.iso");
        missingEntry.Lists.Add(list);
        Assert.Throws<TestConfigurationException>(() => TestMediaDiscovery.Discover(missingEntry));
    }

    [Fact]
    public void SlugFor_IsFilesystemSafeAndBounded()
    {
        Assert.Equal("game-name", TestMediaDiscovery.SlugFor("Game Name!"));
        Assert.Equal("disc", TestMediaDiscovery.SlugFor("***"));
        Assert.True(TestMediaDiscovery.SlugFor(new string('a', 120)).Length <= 48);
    }
}
