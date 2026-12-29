using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins the GitHub release check, skip and verified download contract.</summary>
public sealed class UpdateServiceTests : IDisposable
{
    private const string ReleasesLatestUrl =
        "https://api.github.com/repos/purelogiccode/XGrid/releases/latest";

    private const string BetaReleasesUrl =
        "https://api.github.com/repos/purelogiccode/XGrid/releases?per_page=30";

    private const string WinZipUrl =
        "https://github.com/purelogiccode/XGrid/releases/download/v3.0.0/XGrid-win-x64.zip";

    private const string WinChecksumUrl =
        "https://github.com/purelogiccode/XGrid/releases/download/v3.0.0/SHA256SUMS-win-x64.txt";

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-update-service", Guid.NewGuid().ToString("N"));

    private readonly UpdateStateStore _store;
    private readonly DiagnosticsOptions _options;
    private readonly MutableTimeProvider _time = new();

    public UpdateServiceTests()
    {
        string statePath = Path.Combine(_directory, "update-state.json");
        _store = new UpdateStateStore(statePath);
        _options = new DiagnosticsOptions
        {
            Version = "1.0.0",
        };
        _time.UtcNow = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task Check_FindsANewerReleaseAndSavesTheResultAsync()
    {
        var handler = new UpdateHandler().Map(
            ReleasesLatestUrl,
            Encoding.UTF8.GetBytes(CreateReleaseJson("v3.0.0")));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.True(result.UpdateAvailable);
        Assert.NotNull(result.GitHubRelease);
        Assert.Equal("v3.0.0", result.GitHubRelease.LatestVersion);
        Assert.Equal(UpdateCheckResults.Available, service.State.LastResult);
        Assert.Equal("3.0.0", _store.Load().AvailableVersion);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Check_WhenTheIntervalHasNotElapsed_DoesNotRequestGitHubAsync()
    {
        _ = _store.Save(new UpdateState { LastCheckUtc = _time.UtcNow.AddHours(-1) });
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: false);

        Assert.Equal(UpdateCheckStatus.NotDue, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Check_WhenTheHostIsOffline_ReturnsOfflineWithoutARequestAsync()
    {
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler, online: false);

        UpdateCheckResult result = await service.CheckAsync(manual: false);

        Assert.Equal(UpdateCheckStatus.Offline, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Check_WhenTheConnectionIsMetered_SkipsTheAutomaticCheckAsync()
    {
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler, metered: true);

        UpdateCheckResult result = await service.CheckAsync(manual: false);

        Assert.Equal(UpdateCheckStatus.Metered, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Check_WhenTheVersionIsNotNewer_ReportsUpToDateAsync()
    {
        var handler = new UpdateHandler().Map(
            ReleasesLatestUrl,
            Encoding.UTF8.GetBytes(CreateReleaseJson("v0.9.0")));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.False(result.UpdateAvailable);
        Assert.Equal(UpdateCheckResults.UpToDate, _store.Load().LastResult);
        Assert.Null(_store.Load().AvailableVersion);
    }

    [Fact]
    public async Task Check_AfterSkip_ReportsTheVersionAsSkippedAsync()
    {
        var handler = new UpdateHandler().Map(
            ReleasesLatestUrl,
            Encoding.UTF8.GetBytes(CreateReleaseJson("v3.0.0")));
        UpdateService service = CreateService(handler);
        _ = await service.CheckAsync(manual: true);
        service.SkipVersion("3.0.0");

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Skipped, result.Status);
        Assert.False(result.UpdateAvailable);
        Assert.Equal("3.0.0", _store.Load().SkippedVersion);
        Assert.Equal("3.0.0", _store.Load().AvailableVersion);
        Assert.Equal(UpdateCheckResults.Skipped, _store.Load().LastResult);
    }

    [Fact]
    public async Task Check_WhenTheBetaChannelIsSelected_ReadsTheLatestPrereleaseAsync()
    {
        _ = _store.Save(new UpdateState { Channel = UpdateChannels.Beta });
        var handler = new UpdateHandler().Map(
            BetaReleasesUrl,
            Encoding.UTF8.GetBytes(
                "[" + CreateReleaseJson("v2.5.0-beta.2", prerelease: true) + "," +
                CreateReleaseJson("v2.4.0", prerelease: false) + "," +
                CreateReleaseJson("v2.6.0-beta.1", prerelease: true) + "]"));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.NotNull(result.GitHubRelease);
        Assert.Equal("v2.6.0-beta.1", result.GitHubRelease.LatestVersion);
    }

    [Fact]
    public async Task Check_WhenGitHubFails_ReportsFailedAsync()
    {
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.False(result.UpdateAvailable);
        Assert.Equal(UpdateCheckResults.Failed, _store.Load().LastResult);
    }

    [Fact]
    public async Task Download_RecordsThePublishedHashAndSizeInTheStagedStateAsync()
    {
        const string version = "99.99.99";
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        string checksum = Convert.ToHexStringLower(SHA256.HashData(content));
        var update = CreateUpdate(
            version,
            new GitHubReleaseAsset
            {
                Name = "XGrid-win-x64.zip",
                DownloadUrl = new Uri(WinZipUrl, UriKind.Absolute),
                Size = content.Length,
            },
            new GitHubReleaseAsset
            {
                Name = "SHA256SUMS-win-x64.txt",
                DownloadUrl = new Uri(WinChecksumUrl, UriKind.Absolute),
            });
        var handler = new UpdateHandler()
            .Map(WinZipUrl, content)
            .Map(WinChecksumUrl, Encoding.UTF8.GetBytes($"{checksum}  XGrid-win-x64.zip\n"));
        UpdateService service = CreateService(new UpdateHandler(), downloadClient: new HttpClient(handler));
        string downloadDirectory = GitHubUpdateDownloader.DefaultDownloadDirectory(version);
        try
        {
            UpdateDownloadResult download = await service.DownloadAsync(update, "win-x64");

            Assert.True(download.Succeeded, download.Error);
            UpdateState state = _store.Load();
            Assert.Equal(version, state.StagedVersion);
            Assert.Equal(download.FilePath, state.StagedPath);
            Assert.Equal(download.Sha256, state.StagedSha256);
            Assert.Equal(content.Length, state.StagedSize);
            Assert.Equal(UpdatePackageKinds.Archive, state.StagedKind);
        }
        finally
        {
            if (Directory.Exists(downloadDirectory))
            {
                Directory.Delete(downloadDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DownloadVerified_WritesTheExactVerifiedBytesAsync()
    {
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        string hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var handler = new UpdateHandler().Map(WinZipUrl, content);
        using var client = new HttpClient(handler);
        string target = Path.Combine(_directory, "download");

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadVerifiedAsync(
            new Uri(WinZipUrl),
            "XGrid-win-x64.zip",
            content.Length,
            hash,
            target,
            _options,
            client,
            progress: null,
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal(hash, result.Sha256);
    }

    [Fact]
    public async Task DownloadVerified_WhenTheHashDiffers_RemovesTheFileAsync()
    {
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        var handler = new UpdateHandler().Map(WinZipUrl, content);
        using var client = new HttpClient(handler);
        string target = Path.Combine(_directory, "download");

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadVerifiedAsync(
            new Uri(WinZipUrl),
            "XGrid-win-x64.zip",
            content.Length,
            new string('a', 64),
            target,
            _options,
            client,
            progress: null,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(Path.Combine(target, "XGrid-win-x64.zip")));
        Assert.False(File.Exists(Path.Combine(target, "XGrid-win-x64.zip.part")));
    }

    /// <summary>Removes the temporary folder created by a test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private UpdateService CreateService(
        UpdateHandler handler,
        bool online = true,
        bool metered = false,
        HttpClient? downloadClient = null)
    {
        return new UpdateService(
            _options,
            _store,
            _time,
            new HttpClient(handler),
            () => online,
            () => metered,
            downloadClient);
    }

    private static GitHubUpdateInfo CreateUpdate(string version, params GitHubReleaseAsset[] assets)
    {
        return new GitHubUpdateInfo
        {
            CurrentVersion = "1.0.0",
            LatestVersion = "v" + version,
            ReleaseUrl = new Uri("https://example.test/release", UriKind.Absolute),
            Assets = assets,
        };
    }

    private static string CreateReleaseJson(string tag, bool prerelease = false)
    {
        return $$"""
            {
              "tag_name": "{{tag}}",
              "name": "XGrid {{tag}}",
              "html_url": "https://github.com/purelogiccode/XGrid/releases/tag/{{tag}}",
              "draft": false,
              "prerelease": {{(prerelease ? "true" : "false")}},
              "assets": []
            }
            """;
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            return UtcNow;
        }
    }

    private sealed class UpdateHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public UpdateHandler Map(string url, byte[] body)
        {
            _responses[url] = body;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            Requests.Add(url);
            return Task.FromResult(_responses.TryGetValue(url, out byte[]? body)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(body),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
