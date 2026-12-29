using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>
/// Pins the download and checksum-verification contract of the update flow.
/// </summary>
public sealed class UpdateDownloadTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-update", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task UpdateCheck_ParsesTheReleaseAssetsAsync()
    {
        const string json = """
            {
              "tag_name": "v1.3.0",
              "name": "XGrid 1.3",
              "assets": [
                {
                  "name": "XGrid-Setup-win-x64.exe",
                  "browser_download_url": "https://github.com/x/1.3/XGrid-Setup-win-x64.exe",
                  "url": "https://api.github.com/repos/x/assets/1",
                  "size": 1234
                },
                { "name": "no-url" }
              ]
            }
            """;
        using var http = new HttpClient(new StaticHandler(json));

        GitHubUpdateInfo? update = await GitHubUpdateChecker.CheckAsync(
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.NotNull(update);
        GitHubReleaseAsset asset = Assert.Single(update.Assets);
        Assert.Equal("XGrid-Setup-win-x64.exe", asset.Name);
        Assert.Equal(1234, asset.Size);
        Assert.Equal("https://api.github.com/repos/x/assets/1", asset.ApiUrl?.ToString());
    }

    [Theory]
    [InlineData("win-x64", "XGrid-win-x64.zip")]
    [InlineData("win-arm64", "XGrid-win-arm64.zip")]
    [InlineData("linux-x64", "XGrid-linux-x64.AppImage")]
    [InlineData("linux-arm64", "XGrid-linux-arm64.AppImage")]
    [InlineData("osx-arm64", "XGrid-osx-arm64.dmg")]
    public void SelectAsset_PrefersTheUpdatablePackage(string rid, string expected)
    {
        GitHubUpdateInfo update = CreateUpdate(
            Asset("XGrid-win-x64.zip"),
            Asset("XGrid-win-arm64.zip"),
            Asset("XGrid-Setup-win-x64.exe"),
            Asset("XGrid-Setup-win-arm64.exe"),
            Asset("XGrid-linux-x64.tar.gz"),
            Asset("XGrid-osx-arm64.tar.gz"),
            Asset(expected));

        Assert.Equal(expected, GitHubUpdateDownloader.SelectAsset(update, rid)?.Name);
    }

    [Fact]
    public void SelectAsset_FallsBackToTheArchiveAsync()
    {
        GitHubUpdateInfo update = CreateUpdate(
            Asset("XGrid-win-x64.zip"),
            Asset("XGrid-linux-x64.tar.gz"));

        Assert.Equal(
            "XGrid-win-x64.zip",
            GitHubUpdateDownloader.SelectAsset(update, "win-x64")?.Name);
        Assert.Equal(
            "XGrid-linux-x64.tar.gz",
            GitHubUpdateDownloader.SelectAsset(update, "linux-x64")?.Name);
    }

    [Theory]
    [InlineData("XGrid-Setup-win-x64.exe", UpdatePackageKind.Installer)]
    [InlineData("XGrid-osx-arm64.dmg", UpdatePackageKind.DiskImage)]
    [InlineData("XGrid-linux-x64.AppImage", UpdatePackageKind.AppImage)]
    [InlineData("XGrid-linux-x64.tar.gz", UpdatePackageKind.Archive)]
    public void GetPackageKind_ClassifiesTheReleaseFiles(string name, UpdatePackageKind expected)
    {
        Assert.Equal(expected, GitHubUpdateDownloader.GetPackageKind(name));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("...")]
    public void DefaultDownloadDirectory_RejectsTraversalVersionNames(string version)
    {
        string path = GitHubUpdateDownloader.DefaultDownloadDirectory(version);

        Assert.Equal(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XGrid",
                "updates",
                "update"),
            path);
    }

    [Fact]
    public void SelectTargetRid_MapsTheSupportedHosts()
    {
        Assert.Equal("win-x64", GitHubUpdateDownloader.SelectTargetRid(OSPlatform.Windows, Architecture.X64));
        Assert.Equal("win-arm64", GitHubUpdateDownloader.SelectTargetRid(OSPlatform.Windows, Architecture.Arm64));
        Assert.Equal("linux-x64", GitHubUpdateDownloader.SelectTargetRid(OSPlatform.Linux, Architecture.X64));
        Assert.Equal("linux-arm64", GitHubUpdateDownloader.SelectTargetRid(OSPlatform.Linux, Architecture.Arm64));
        Assert.Equal("osx-arm64", GitHubUpdateDownloader.SelectTargetRid(OSPlatform.OSX, Architecture.Arm64));
        Assert.Null(GitHubUpdateDownloader.SelectTargetRid(OSPlatform.OSX, Architecture.X64));
    }

    [Theory]
    [InlineData("a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3  XGrid-Setup-win-x64.exe")]
    [InlineData("A0B1C2D3A0B1C2D3A0B1C2D3A0B1C2D3A0B1C2D3A0B1C2D3A0B1C2D3A0B1C2D3 *XGrid-Setup-win-x64.exe")]
    public void FindChecksum_AcceptsThePublishedFormats(string line)
    {
        string? checksum = GitHubUpdateDownloader.FindChecksum(
            "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff  other.zip\n" + line + "\n",
            "XGrid-Setup-win-x64.exe");

        Assert.Equal("a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3a0b1c2d3", checksum);
    }

    [Fact]
    public void FindChecksum_IgnoresCommentsAndShortHashes()
    {
        Assert.Null(GitHubUpdateDownloader.FindChecksum(
            "# generated\nabc  XGrid-Setup-win-x64.exe\n",
            "XGrid-Setup-win-x64.exe"));
    }

    [Fact]
    public async Task Download_WritesTheFileAndVerifiesItsChecksumAsync()
    {
        byte[] payload = Encoding.UTF8.GetBytes("verified installer bytes");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        GitHubReleaseAsset installer = Asset(
            "XGrid-Setup-win-x64.exe",
            "https://github.com/purelogiccode/XGrid/releases/download/v1.3.0/XGrid-Setup-win-x64.exe",
            payload.Length);
        GitHubUpdateInfo update = CreateUpdate(
            installer,
            Asset(
                "SHA256SUMS-win-x64.txt",
                "https://github.com/purelogiccode/XGrid/releases/download/v1.3.0/SHA256SUMS-win-x64.txt"));
        var handler = new AssetHandler();
        handler.Map(installer.DownloadUrl.ToString(), payload);
        handler.Map(update.Assets[1].DownloadUrl.ToString(), Encoding.UTF8.GetBytes(
            $"{sha}  XGrid-Setup-win-x64.exe\n"));
        using var http = new HttpClient(handler);
        var progress = new RecordingProgress();

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            update,
            "win-x64",
            _directory,
            CreateOptions(),
            http,
            progress,
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Equal(sha, result.Sha256);
        Assert.Equal(payload, await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal(Path.Combine(_directory, "XGrid-Setup-win-x64.exe"), result.FilePath);
        Assert.Equal(payload.Length, Assert.Single(progress.Values).TotalBytes);
    }

    [Fact]
    public async Task Download_RejectsAMismatchedChecksumAsync()
    {
        byte[] payload = Encoding.UTF8.GetBytes("tampered");
        GitHubReleaseAsset installer = Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", payload.Length);
        GitHubReleaseAsset sums = Asset("SHA256SUMS.txt", "https://github.com/x/sums.txt");
        var handler = new AssetHandler();
        handler.Map(installer.DownloadUrl.ToString(), payload);
        handler.Map(sums.DownloadUrl.ToString(), Encoding.UTF8.GetBytes(
            $"{new string('0', 64)}  XGrid-Setup-win-x64.exe\n"));
        using var http = new HttpClient(handler);

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(installer, sums),
            "win-x64",
            _directory,
            CreateOptions(),
            http,
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("did not match", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Download_RejectsAnAssetMissingFromTheChecksumFileAsync()
    {
        byte[] payload = Encoding.UTF8.GetBytes("bytes");
        GitHubReleaseAsset installer = Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", payload.Length);
        GitHubReleaseAsset sums = Asset("SHA256SUMS.txt", "https://github.com/x/sums.txt");
        var handler = new AssetHandler();
        handler.Map(installer.DownloadUrl.ToString(), payload);
        handler.Map(sums.DownloadUrl.ToString(), Encoding.UTF8.GetBytes(
            $"{new string('a', 64)}  XGrid-win-arm64.zip\n"));
        using var http = new HttpClient(handler);

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(installer, sums),
            "win-x64",
            _directory,
            CreateOptions(),
            http,
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("no entry", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Download_RejectsASizeThatDiffersFromTheReleaseAsync()
    {
        byte[] payload = Encoding.UTF8.GetBytes("short");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        GitHubReleaseAsset installer = Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", payload.Length + 10);
        GitHubReleaseAsset sums = Asset("SHA256SUMS.txt", "https://github.com/x/sums.txt");
        var handler = new AssetHandler();
        handler.Map(installer.DownloadUrl.ToString(), payload);
        handler.Map(sums.DownloadUrl.ToString(), Encoding.UTF8.GetBytes(
            $"{sha}  XGrid-Setup-win-x64.exe\n"));
        using var http = new HttpClient(handler);

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(installer, sums),
            "win-x64",
            _directory,
            CreateOptions(),
            http,
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("the release publishes", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Download_WhenTheReleaseHasNoChecksumFile_FailsBeforeTransferAsync()
    {
        GitHubReleaseAsset installer = Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", 1);
        var handler = new AssetHandler();
        handler.Map(installer.DownloadUrl.ToString(), [1]);
        using var http = new HttpClient(handler);

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(installer),
            "win-x64",
            _directory,
            CreateOptions(),
            http,
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("no SHA-256 file", result.Error, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Download_WhenThePlatformIsUnsupported_FailsAsync()
    {
        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", 1)),
            "osx-x64",
            _directory,
            CreateOptions(),
            new HttpClient(new AssetHandler()),
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("no package", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_WithAToken_UsesTheApiAssetUrlAsync()
    {
        byte[] payload = Encoding.UTF8.GetBytes("bytes");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));
        var installer = Asset("XGrid-Setup-win-x64.exe", "https://github.com/x/a.exe", payload.Length) with
        {
            ApiUrl = new Uri("https://api.github.com/repos/x/assets/1"),
        };
        var sums = Asset("SHA256SUMS.txt", "https://github.com/x/sums.txt") with
        {
            ApiUrl = new Uri("https://api.github.com/repos/x/assets/2"),
        };
        var handler = new AssetHandler();
        handler.Map(installer.ApiUrl!.ToString(), payload);
        handler.Map(sums.ApiUrl!.ToString(), Encoding.UTF8.GetBytes(
            $"{sha}  XGrid-Setup-win-x64.exe\n"));
        using var http = new HttpClient(handler);

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            CreateUpdate(installer, sums),
            "win-x64",
            _directory,
            CreateOptions() with { GitHubToken = "token" },
            http,
            progress: null,
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        foreach (RecordedRequest request in handler.Requests)
        {
            Assert.StartsWith("https://api.github.com/", request.Uri, StringComparison.Ordinal);
            Assert.Equal("Bearer token", request.Authorization);
        }
    }

    [Fact]
    public async Task Download_RejectsANonHttpsAssetAsync()
    {
        GitHubReleaseAsset installer = Asset(
            "XGrid-Setup-win-x64.exe",
            "http://example.test/a.exe",
            1);
        GitHubUpdateInfo update = CreateUpdate(installer, Asset("SHA256SUMS.txt", "https://example.test/sums.txt"));

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            update,
            "win-x64",
            _directory,
            CreateOptions(),
            new HttpClient(new AssetHandler()),
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("HTTPS", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_WhenTheTransportFails_ReportsTheErrorAsync()
    {
        GitHubReleaseAsset installer = Asset("XGrid-Setup-win-x64.exe", "https://example.test/a.exe", 1);
        GitHubUpdateInfo update = CreateUpdate(installer, Asset("SHA256SUMS.txt", "https://example.test/sums.txt"));

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadAsync(
            update,
            "win-x64",
            _directory,
            CreateOptions(),
            new HttpClient(new ThrowingHandler()),
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("did not complete", result.Error, StringComparison.Ordinal);
    }

    /// <summary>Removes the download folder created by a test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static DiagnosticsOptions CreateOptions()
    {
        return new DiagnosticsOptions
        {
            ApplicationId = "xgrid",
            ApplicationName = "XGrid",
            Version = "1.2.3",
        };
    }

    private static GitHubUpdateInfo CreateUpdate(params GitHubReleaseAsset[] assets)
    {
        return new GitHubUpdateInfo
        {
            CurrentVersion = "1.2.3",
            LatestVersion = "v1.3.0",
            Assets = assets,
        };
    }

    private static GitHubReleaseAsset Asset(string name, string? url = null, long size = 0)
    {
        return new GitHubReleaseAsset
        {
            Name = name,
            DownloadUrl = new Uri(url ?? "https://github.com/purelogiccode/XGrid/releases/download/v1.3.0/" + name),
            Size = size,
        };
    }

    private sealed record RecordedRequest(string Uri, string? Authorization);

    private sealed class RecordingProgress : IProgress<UpdateDownloadProgress>
    {
        public List<UpdateDownloadProgress> Values { get; } = [];

        public void Report(UpdateDownloadProgress value)
        {
            Values.Add(value);
        }
    }

    private sealed class AssetHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);

        public List<RecordedRequest> Requests { get; } = [];

        public void Map(string url, byte[] body)
        {
            _responses[url] = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.RequestUri?.ToString() ?? string.Empty,
                request.Headers.Authorization?.ToString()));
            string url = request.RequestUri?.ToString() ?? string.Empty;
            return Task.FromResult(_responses.TryGetValue(url, out byte[]? body)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(body),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class StaticHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            throw new HttpRequestException("network down");
        }
    }
}
