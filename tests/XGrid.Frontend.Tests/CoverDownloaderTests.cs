using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.Services.Covers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins catalog/file downloads, conditional requests and image validation.</summary>
public sealed class CoverDownloaderTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-cover-download-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task GetCatalogAsync_ReadsAFileAndStripsTheBomAsync()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "catalog.json");
        await File.WriteAllTextAsync(path, "\uFEFF{\"schemaVersion\":1}", Encoding.UTF8);
        using var downloader = new CoverDownloader();

        CoverCatalogHttpResult result = await downloader.GetCatalogAsync(
            new Uri(path),
            null,
            CancellationToken.None);

        Assert.False(result.NotModified);
        Assert.Equal("{\"schemaVersion\":1}", result.Json);
        Assert.Empty(result.ETag);
    }

    [Fact]
    public async Task GetCatalogAsync_RejectsAMissingFileAsync()
    {
        using var downloader = new CoverDownloader();

        await Assert.ThrowsAsync<CoverHttpException>(() => downloader.GetCatalogAsync(
            new Uri(Path.Combine(_root, "missing.json")),
            null,
            CancellationToken.None));
    }

    [Fact]
    public async Task GetCatalogAsync_SendsTheCachedEtagAsync()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);

        CoverCatalogHttpResult result = await downloader.GetCatalogAsync(
            new Uri("https://example.test/catalog.json"),
            "\"abc\"",
            CancellationToken.None);

        Assert.True(result.NotModified);
        Assert.Equal("\"abc\"", result.ETag);
        Assert.Equal("\"abc\"", handler.Requests[0].Headers.IfNoneMatch.ToString());
    }

    [Fact]
    public async Task GetCatalogAsync_ReturnsTheBodyAndEtagAsync()
    {
        var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"schemaVersion\":1}", Encoding.UTF8, "application/json"),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        });
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);

        CoverCatalogHttpResult result = await downloader.GetCatalogAsync(
            new Uri("https://example.test/catalog.json"),
            null,
            CancellationToken.None);

        Assert.Equal("{\"schemaVersion\":1}", result.Json);
        Assert.Equal("\"v1\"", result.ETag);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task GetCatalogAsync_RejectsANonTransientFailureAsync(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(status));
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);

        await Assert.ThrowsAsync<CoverHttpException>(() => downloader.GetCatalogAsync(
            new Uri("https://example.test/catalog.json"),
            null,
            CancellationToken.None));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DownloadImageAsync_WritesAValidatedImageAsync()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("webp");
        string id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        });
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);
        var store = new CoverStore(_root);

        string path = await downloader.DownloadImageAsync(
            new Uri("https://example.test/" + id + ".webp"),
            id,
            store,
            null,
            CancellationToken.None);

        Assert.Equal(store.GetImagePath(id), path);
        Assert.True(store.HasImage(id));
    }

    [Fact]
    public async Task DownloadImageAsync_RejectsABadHashAsync()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("webp");
        string wrong = new('a', 64);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        });
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);
        var store = new CoverStore(_root);

        await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadImageAsync(
            new Uri("https://example.test/wrong.webp"),
            wrong,
            store,
            null,
            CancellationToken.None));
    }

    [Fact]
    public async Task DownloadImageAsync_ReusesACachedImageAsync()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("cached");
        string id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var store = new CoverStore(_root);
        Directory.CreateDirectory(store.ImagesDirectory);
        await File.WriteAllBytesAsync(store.GetImagePath(id), bytes);
        var handler = new StubHandler(_ => throw new InvalidOperationException("must not send"));
        using var http = new HttpClient(handler);
        using var downloader = new CoverDownloader(http);

        string path = await downloader.DownloadImageAsync(
            new Uri("https://example.test/" + id + ".webp"),
            id,
            store,
            null,
            CancellationToken.None);

        Assert.Equal(store.GetImagePath(id), path);
        Assert.Empty(handler.Requests);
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

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
