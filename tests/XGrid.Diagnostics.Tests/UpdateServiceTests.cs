using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins the signed-manifest check, skip and download contract.</summary>
public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-update-service", Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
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
            UpdateManifestUrlOverride = new Uri("https://example.test/stable.json", UriKind.Absolute),
            BetaUpdateManifestUrlOverride = new Uri("https://example.test/beta.json", UriKind.Absolute),
        };
        _time.UtcNow = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task Check_FindsAVerifiedNewerReleaseAndSavesTheResultAsync()
    {
        (byte[] json, string signature) = CreateManifest("3.0.0");
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes(signature));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.NotNull(result.Manifest);
        Assert.Equal("3.0.0", result.Manifest.Version);
        Assert.Equal(UpdateCheckResults.Available, service.State.LastResult);
        Assert.Equal("3.0.0", _store.Load().AvailableVersion);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Check_WhenTheIntervalHasNotElapsed_DoesNotRequestTheManifestAsync()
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
        (byte[] json, string signature) = CreateManifest("0.9.0");
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes(signature));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Equal(UpdateCheckResults.UpToDate, _store.Load().LastResult);
    }

    [Fact]
    public async Task Check_AfterSkip_ReportsTheVersionAsSkippedAsync()
    {
        (byte[] json, string signature) = CreateManifest("3.0.0");
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes(signature));
        UpdateService service = CreateService(handler);
        _ = await service.CheckAsync(manual: true);
        service.SkipVersion("3.0.0");

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Skipped, result.Status);
        Assert.Equal("3.0.0", _store.Load().SkippedVersion);
        Assert.Equal("3.0.0", _store.Load().AvailableVersion);
        Assert.NotNull(_store.Load().ReleaseNotesUrl);
        Assert.Equal("3.0.0", result.State.AvailableVersion);
    }

    [Fact]
    public async Task Check_WhenTheSignatureIsInvalid_DoesNotRetryTheSameBytesAsync()
    {
        (byte[] json, _) = CreateManifest("3.0.0");
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes("AAAA"));
        UpdateService service = CreateService(handler);

        UpdateCheckResult first = await service.CheckAsync(manual: true);
        UpdateCheckResult second = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Untrusted, first.Status);
        Assert.Equal(UpdateCheckStatus.Untrusted, second.Status);
        Assert.NotNull(_store.Load().RejectedManifestSha256);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Check_AfterKeyRotation_DoesNotReuseTheRejectedManifestHashAsync()
    {
        using ECDsa rotated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (byte[] json, string signature) = CreateManifest("3.0.0", signingKey: rotated);
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes(signature));

        UpdateService oldService = CreateService(handler);
        UpdateCheckResult rejected = await oldService.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Untrusted, rejected.Status);
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(json)),
            _store.Load().RejectedManifestSha256);

        UpdateService rotatedService = CreateService(
            handler,
            publicKeyPem: rotated.ExportSubjectPublicKeyInfoPem());
        UpdateCheckResult accepted = await rotatedService.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Available, accepted.Status);
        Assert.NotNull(accepted.Manifest);
        Assert.Equal("3.0.0", accepted.Manifest.Version);
    }

    [Fact]
    public async Task Check_WhenTheChannelHasNoManifest_ReportsNoManifestAsync()
    {
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.NoManifest, result.Status);
        Assert.Contains("manifest", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Check_WhenTheManifestIsMissing_ReportsTheNewerGitHubReleaseAsync()
    {
        var handler = new UpdateHandler().Map(
            "https://api.github.com/repos/purelogiccode/XGrid/releases/latest",
            Encoding.UTF8.GetBytes(
                """
                {
                  "tag_name": "v3.0.0",
                  "name": "XGrid 3.0.0",
                  "html_url": "https://github.com/purelogiccode/XGrid/releases/tag/v3.0.0",
                  "draft": false,
                  "prerelease": false,
                  "assets": [
                    {
                      "name": "XGrid-win-x64.zip",
                      "browser_download_url": "https://github.com/purelogiccode/XGrid/releases/download/v3.0.0/XGrid-win-x64.zip",
                      "url": "https://api.github.com/repos/purelogiccode/XGrid/releases/assets/1",
                      "size": 4
                    }
                  ]
                }
                """));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Available, result.Status);
        Assert.True(result.UpdateAvailable);
        Assert.Null(result.Manifest);
        Assert.NotNull(result.GitHubRelease);
        Assert.Equal("v3.0.0", result.GitHubRelease.LatestVersion);
        Assert.Equal("3.0.0", _store.Load().AvailableVersion);
        Assert.Equal(UpdateCheckResults.Available, _store.Load().LastResult);
    }

    [Fact]
    public async Task Check_WhenTheManifestIsMissingAndTheGitHubReleaseIsSkipped_ReportsSkippedAsync()
    {
        _ = _store.Save(new UpdateState { SkippedVersion = "3.0.0" });
        var handler = new UpdateHandler().Map(
            "https://api.github.com/repos/purelogiccode/XGrid/releases/latest",
            Encoding.UTF8.GetBytes(
                """{"tag_name":"v3.0.0","draft":false,"prerelease":false}"""));
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.Skipped, result.Status);
        Assert.NotNull(result.GitHubRelease);
        Assert.Equal(UpdateCheckResults.Skipped, _store.Load().LastResult);
    }

    [Fact]
    public async Task Check_WhenTheBetaManifestIsMissing_DoesNotUseTheStableGitHubFallbackAsync()
    {
        _ = _store.Save(new UpdateState { Channel = UpdateChannels.Beta });
        var handler = new UpdateHandler();
        UpdateService service = CreateService(handler);

        UpdateCheckResult result = await service.CheckAsync(manual: true);

        Assert.Equal(UpdateCheckStatus.NoManifest, result.Status);
        Assert.Null(result.GitHubRelease);
        Assert.DoesNotContain(
            handler.Requests,
            request => request.Contains("api.github.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DownloadGitHubRelease_RecordsTheVerifiedPackageAsStagedAsync()
    {
        const string version = "98.76.54";
        byte[] content = Encoding.UTF8.GetBytes("fallback-update-payload");
        string hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var asset = new GitHubReleaseAsset
        {
            Name = "XGrid-win-x64.zip",
            DownloadUrl = new Uri("https://example.test/XGrid-win-x64.zip", UriKind.Absolute),
            Size = content.Length,
        };
        var checksums = new GitHubReleaseAsset
        {
            Name = "SHA256SUMS-win-x64.txt",
            DownloadUrl = new Uri("https://example.test/SHA256SUMS-win-x64.txt", UriKind.Absolute),
        };
        var update = new GitHubUpdateInfo
        {
            CurrentVersion = "1.0.0",
            LatestVersion = "v" + version,
            ReleaseUrl = new Uri("https://example.test/release", UriKind.Absolute),
            Assets = [asset, checksums],
        };
        var handler = new UpdateHandler()
            .Map(asset.DownloadUrl.ToString(), content)
            .Map(
                checksums.DownloadUrl.ToString(),
                Encoding.UTF8.GetBytes($"{hash}  XGrid-win-x64.zip\n"));
        UpdateService service = CreateService(
            new UpdateHandler(),
            downloadClient: new HttpClient(handler));
        string downloadDirectory = GitHubUpdateDownloader.DefaultDownloadDirectory(version);
        try
        {
            UpdateDownloadResult result = await service.DownloadGitHubReleaseAsync(update, "win-x64");

            Assert.True(result.Succeeded, result.Error);
            UpdateState state = _store.Load();
            Assert.Equal(version, state.StagedVersion);
            Assert.Equal(result.FilePath, state.StagedPath);
            Assert.Equal(hash, state.StagedSha256);
            Assert.Equal(content.Length, state.StagedSize);
            Assert.Equal(UpdatePackageKinds.Archive, state.StagedKind);
            Assert.Equal(version, state.AvailableVersion);
            Assert.Equal(update.ReleaseUrl, state.ReleaseNotesUrl);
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
        var handler = new UpdateHandler().Map("https://example.test/XGrid-win-x64.zip", content);
        using var client = new HttpClient(handler);
        string target = Path.Combine(_directory, "download");

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadVerifiedAsync(
            new Uri("https://example.test/XGrid-win-x64.zip"),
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
    public async Task Download_RecordsTheSignedHashAndSizeInTheStagedStateAsync()
    {
        const string version = "99.99.99";
        (byte[] json, string signature) = CreateManifest(version);
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        var handler = new UpdateHandler()
            .Map("https://example.test/stable.json", json)
            .Map("https://example.test/stable.json.sig", Encoding.UTF8.GetBytes(signature))
            .Map("https://example.test/XGrid-win-x64.zip", content);
        var downloadHandler = new UpdateHandler()
            .Map("https://example.test/XGrid-win-x64.zip", content);
        UpdateService service = CreateService(
            handler,
            downloadClient: new HttpClient(downloadHandler));
        UpdateCheckResult check = await service.CheckAsync(manual: true);
        UpdateManifest manifest = Assert.IsType<UpdateManifest>(check.Manifest);
        string downloadDirectory = GitHubUpdateDownloader.DefaultDownloadDirectory(version);
        try
        {
            UpdateDownloadResult download = await service.DownloadAsync(manifest, "win-x64");

            Assert.True(download.Succeeded, download.Error);
            UpdateState state = _store.Load();
            Assert.Equal(version, state.StagedVersion);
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
    public async Task DownloadVerified_WhenTheHashDiffers_RemovesTheFileAsync()
    {
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        var handler = new UpdateHandler().Map("https://example.test/XGrid-win-x64.zip", content);
        using var client = new HttpClient(handler);
        string target = Path.Combine(_directory, "download");

        UpdateDownloadResult result = await GitHubUpdateDownloader.DownloadVerifiedAsync(
            new Uri("https://example.test/XGrid-win-x64.zip"),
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

    /// <summary>Removes the temporary folder and the generated key.</summary>
    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private UpdateService CreateService(
        UpdateHandler handler,
        bool online = true,
        bool metered = false,
        string? publicKeyPem = null,
        HttpClient? downloadClient = null)
    {
        return new UpdateService(
            _options,
            _store,
            _time,
            new HttpClient(handler),
            publicKeyPem ?? _key.ExportSubjectPublicKeyInfoPem(),
            () => online,
            () => metered,
            downloadClient);
    }

    private (byte[] Json, string Signature) CreateManifest(
        string version,
        string channel = "stable",
        string rid = "win-x64",
        ECDsa? signingKey = null)
    {
        ECDsa signer = signingKey ?? _key;
        const string url = "https://example.test/XGrid-win-x64.zip";
        byte[] content = Encoding.UTF8.GetBytes("xgrid-update-payload");
        var asset = new UpdateManifestAsset
        {
            Rid = rid,
            Url = url,
            Size = content.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
            InstallerKind = UpdatePackageKind.Archive,
        };
        string assetSignature = Convert.ToBase64String(
            signer.SignData(
                Encoding.UTF8.GetBytes(UpdateManifestCodec.CreateAssetSignaturePayload(asset)),
                HashAlgorithmName.SHA256));
        string json = JsonSerializer.Serialize(new
        {
            schema = 1,
            channel,
            version,
            releaseNotesUrl = "https://example.test/notes",
            publishedUtc = "2026-12-13T00:00:00Z",
            assets = new[]
            {
                new
                {
                    rid = asset.Rid,
                    url = asset.Url,
                    size = asset.Size,
                    sha256 = asset.Sha256,
                    installerKind = UpdatePackageKinds.ToKey(asset.InstallerKind),
                    signature = assetSignature,
                },
            },
        });
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        return (bytes, Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256)));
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
