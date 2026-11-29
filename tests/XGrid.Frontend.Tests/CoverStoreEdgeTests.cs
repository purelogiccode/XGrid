using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the cover cache's validation, recovery and size boundaries.</summary>
public sealed class CoverStoreEdgeTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-cover-store-edge-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void GetImagePath_RejectsABlankId()
    {
        var store = new CoverStore(_root);

        Assert.Throws<ArgumentException>(() => store.GetImagePath(" "));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task SaveImageAsync_RejectsMalformedIdsAsync(string id)
    {
        var store = new CoverStore(_root);
        using var stream = new MemoryStream([1, 2, 3]);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => store.SaveImageAsync(id, stream, CancellationToken.None));
    }

    [Fact]
    public async Task SaveImageAsync_DoesNotReadAnAlreadyCachedImageAsync()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("already cached");
        string id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var store = new CoverStore(_root);
        Directory.CreateDirectory(store.ImagesDirectory);
        await File.WriteAllBytesAsync(store.GetImagePath(id), bytes);
        using var unreadable = new ThrowingStream();

        string path = await store.SaveImageAsync(id, unreadable, CancellationToken.None);

        Assert.Equal(store.GetImagePath(id), path);
        Assert.Equal(0, unreadable.Reads);
    }

    [Fact]
    public async Task SaveImageAsync_RejectsAnOversizedImageAsync()
    {
        var store = new CoverStore(_root);
        using var stream = new MemoryStream(new byte[CoverDefaults.MaxImageBytes + 1]);
        string id = new('a', 64);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => store.SaveImageAsync(id, stream, CancellationToken.None));
        Assert.False(store.HasImage(id));
    }

    [Fact]
    public async Task SaveImageAsync_CancellationLeavesNoImageBehindAsync()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("cancel me");
        string id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var store = new CoverStore(_root);
        using var stream = new MemoryStream(bytes);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.SaveImageAsync(id, stream, cancellation.Token));
        Assert.False(store.HasImage(id));
    }

    [Fact]
    public void TryLoadCatalog_WhenMissing_ReturnsFalse()
    {
        var store = new CoverStore(_root);

        Assert.False(store.TryLoadCatalog(out string json, out CoverCatalogCacheMetadata metadata));
        Assert.Empty(json);
        Assert.Empty(metadata.SourceUrl);
    }

    [Fact]
    public async Task TryLoadCatalog_WhenMetadataIsCorrupt_StillLoadsTheCatalogAsync()
    {
        var store = new CoverStore(_root);
        const string catalog = "{\"schemaVersion\":1,\"covers\":[]}";
        await store.SaveCatalogAsync(
            catalog,
            new Uri("https://example.test/catalog.json"),
            "\"etag\"",
            CancellationToken.None);
        await File.WriteAllTextAsync(store.CatalogMetadataPath, "{ not json");

        Assert.True(store.TryLoadCatalog(out string json, out CoverCatalogCacheMetadata metadata));
        Assert.Equal(catalog, json);
        Assert.Empty(metadata.SourceUrl);
    }

    [Fact]
    public async Task TryLoadCatalog_RejectsAnOversizedCatalogAsync()
    {
        var store = new CoverStore(_root);
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(
            store.CatalogPath,
            new string('x', (int)CoverDefaults.MaxCatalogBytes + 1));

        Assert.False(store.TryLoadCatalog(out _, out _));
    }

    [Fact]
    public async Task SaveCatalogAsync_RejectsBlankCatalogJsonAsync()
    {
        var store = new CoverStore(_root);

        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveCatalogAsync(
            " ",
            new Uri("https://example.test/catalog.json"),
            null,
            CancellationToken.None));
    }

    [Fact]
    public void GetStats_CountsOnlyNonEmptyWebpFiles()
    {
        var store = new CoverStore(_root);
        Directory.CreateDirectory(store.ImagesDirectory);
        File.WriteAllBytes(Path.Combine(store.ImagesDirectory, "one.webp"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(store.ImagesDirectory, "two.webp"), []);
        File.WriteAllBytes(Path.Combine(store.ImagesDirectory, "three.png"), [4, 5]);

        CoverCacheStats stats = store.GetStats();

        Assert.Equal(1, stats.ImageCount);
        Assert.Equal(3, stats.Bytes);
        Assert.False(stats.CatalogPresent);
    }

    [Fact]
    public void Clear_WhenTheCacheDoesNotExist_IsANoOp()
    {
        var store = new CoverStore(_root);

        store.Clear();

        Assert.False(Directory.Exists(_root));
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

    private sealed class ThrowingStream : MemoryStream
    {
        public int Reads { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            throw new InvalidOperationException("The stream must not be read.");
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            throw new InvalidOperationException("The stream must not be read.");
        }
    }
}
