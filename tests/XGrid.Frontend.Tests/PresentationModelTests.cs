using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Avalonia.Media;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins small presentation models that do not need a window.</summary>
public sealed class PresentationModelTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-models", Guid.NewGuid().ToString("N"));

    [Fact]
    public void LogEntry_FormatsTheClockAndSeverity()
    {
        var timestamp = new DateTimeOffset(2026, 11, 24, 15, 4, 5, TimeSpan.FromHours(-3));

        Assert.Equal("INFO", new LogEntry(timestamp, LogLevel.Info, "a").LevelText);
        Assert.Equal("WARN", new LogEntry(timestamp, LogLevel.Warning, "a").LevelText);
        Assert.Equal("ERROR", new LogEntry(timestamp, LogLevel.Error, "a").LevelText);
        Assert.Equal("DEBUG", new LogEntry(timestamp, LogLevel.Debug, "a").LevelText);
        Assert.Equal(
            timestamp.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            new LogEntry(timestamp, LogLevel.Info, "a").TimeText);
        Assert.Equal("message", new LogEntry(timestamp, LogLevel.Info, "message").Message);
    }

    [Fact]
    public void UpdatePrompt_BuildsTheVersionLinesAndFallbackText()
    {
        var update = new GitHubUpdateInfo
        {
            CurrentVersion = "v1.2.3",
            LatestVersion = "v1.4.0",
        };

        var model = new UpdatePromptViewModel(update);

        Assert.Equal("You are running v1.2.3.", model.CurrentVersion);
        Assert.Equal("The latest release is v1.4.0.", model.LatestVersion);
        Assert.Equal("Open the project releases page to download the new build.", model.ReleaseName);
        Assert.Contains("new version", model.Heading, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdatePrompt_UsesTheReleaseNameWhenPresent()
    {
        var model = new UpdatePromptViewModel(new GitHubUpdateInfo
        {
            CurrentVersion = "1.0.0",
            LatestVersion = "1.1.0",
            ReleaseName = "Faster rendering",
        });

        Assert.Equal("Faster rendering", model.ReleaseName);
    }

    [Fact]
    public void UpdatePrompt_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new UpdatePromptViewModel(null!));
    }

    [Fact]
    public void UpdatePrompt_SelectsTheNativePackageForThisPlatform()
    {
        var model = new UpdatePromptViewModel(
            new GitHubUpdateInfo
            {
                CurrentVersion = "1.2.3",
                LatestVersion = "v1.4.0",
                Assets =
                [
                    Asset("XGrid-Setup-win-x64.exe", 8_388_608),
                    Asset("XGrid-linux-x64.AppImage", 0),
                ],
            },
            DiagnosticsOptions.CreateDefault("1.2.3"),
            "win-x64");

        Assert.True(model.HasPackage);
        Assert.True(model.CanDownload);
        Assert.Contains("XGrid-Setup-win-x64.exe", model.Package, StringComparison.Ordinal);
        Assert.Contains("8.0 MB", model.Package, StringComparison.Ordinal);
        Assert.Equal("Later", model.DismissLabel);
    }

    [Fact]
    public void UpdatePrompt_WithoutAPackage_OffersOnlyTheReleasePage()
    {
        var model = new UpdatePromptViewModel(
            new GitHubUpdateInfo
            {
                CurrentVersion = "1.2.3",
                LatestVersion = "v1.4.0",
            },
            DiagnosticsOptions.CreateDefault("1.2.3"),
            "linux-arm64");

        Assert.False(model.HasPackage);
        Assert.False(model.CanDownload);
        Assert.Contains("Open GitHub", model.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdatePrompt_AfterAVerifiedDownload_OffersToRunTheInstaller()
    {
        var model = new UpdatePromptViewModel(
            new GitHubUpdateInfo
            {
                CurrentVersion = "1.2.3",
                LatestVersion = "v1.4.0",
            },
            DiagnosticsOptions.CreateDefault("1.2.3"),
            "win-x64")
        {
            DownloadedPath = Path.Combine(Path.GetTempPath(), "XGrid-Setup-win-x64.exe"),
        };

        Assert.True(model.HasDownload);
        Assert.True(model.CanOpenDownload);
        Assert.False(model.CanDownload);
        Assert.Equal("Run installer", model.OpenLabel);
        Assert.Equal("Close", model.DismissLabel);
        Assert.False(model.DownloadIsArchive);
    }

    [Fact]
    public void UpdatePrompt_AfterAnArchiveDownload_OffersTheFolder()
    {
        var model = new UpdatePromptViewModel(
            new GitHubUpdateInfo
            {
                CurrentVersion = "1.2.3",
                LatestVersion = "v1.4.0",
            },
            DiagnosticsOptions.CreateDefault("1.2.3"),
            "linux-x64")
        {
            DownloadedPath = Path.Combine(Path.GetTempPath(), "XGrid-linux-x64.tar.gz"),
        };

        Assert.Equal("Show download folder", model.OpenLabel);
        Assert.True(model.DownloadIsArchive);
    }

    [Fact]
    public void UpdatePrompt_WithAStagedVerifiedPackage_InstallsOrQueuesIt()
    {
        Directory.CreateDirectory(_directory);
        string package = Path.Combine(_directory, "XGrid-Setup-win-x64.exe");
        byte[] payload = [0x4d, 0x5a, 0x01, 0x02];
        File.WriteAllBytes(package, payload);
        string hash = new('a', 64);
        var store = new UpdateStateStore(Path.Combine(_directory, "updates", "update-state.json"));
        Assert.True(store.Save(new UpdateState
        {
            StagedVersion = "1.4.0",
            StagedPath = package,
            StagedKind = UpdatePackageKinds.Installer,
            StagedSha256 = hash,
            StagedSize = payload.Length,
        }));
        var options = new DiagnosticsOptions { Version = "1.2.3" };
        var service = new UpdateService(options, store);
        var manifest = new UpdateManifest
        {
            Channel = UpdateChannel.Stable,
            Version = "1.4.0",
            PublishedUtc = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero),
            Assets =
            [
                new UpdateManifestAsset
                {
                    Rid = "win-x64",
                    Url = "https://github.com/purelogiccode/XGrid/releases/download/v1.4.0/XGrid-Setup-win-x64.exe",
                    Size = payload.Length,
                    Sha256 = hash,
                    InstallerKind = UpdatePackageKind.Installer,
                    Signature = "c2ln",
                },
            ],
        };
        var result = new UpdateCheckResult
        {
            Status = UpdateCheckStatus.Available,
            Manifest = manifest,
            State = store.Load(),
            Message = "XGrid 1.4.0 is available.",
        };
        int installCalls = 0;
        int queueCalls = 0;
        var model = new UpdatePromptViewModel(
            result,
            options,
            service,
            "win-x64",
            () =>
            {
                installCalls++;
                return new UpdateApplyResult
                {
                    Status = UpdateApplyStatus.Applied,
                    Message = "XGrid 1.4.0 was installed.",
                };
            },
            () =>
            {
                queueCalls++;
                return new UpdateApplyResult
                {
                    Status = UpdateApplyStatus.Scheduled,
                    Message = "XGrid 1.4.0 will install when XGrid exits.",
                };
            });

        Assert.True(model.HasDownload);
        Assert.True(model.CanInstallNow);
        Assert.True(model.CanQueueInstall);
        Assert.False(model.CanDownload);

        model.InstallNowCommand.Execute(null);
        Assert.Equal(1, installCalls);
        Assert.True(model.InstallStarted);
        Assert.Equal("XGrid 1.4.0 was installed.", model.Status);
        Assert.False(model.HasError);

        model.QueueInstallCommand.Execute(null);
        Assert.Equal(1, queueCalls);
        Assert.True(model.InstallOnExit);
        Assert.False(model.CanQueueInstall);
        Assert.Equal("XGrid 1.4.0 will install when XGrid exits.", model.Status);
    }

    [Fact]
    public void UpdatePrompt_FromGitHubFallbackOffersInstallForStagedPackage()
    {
        Directory.CreateDirectory(_directory);
        string package = Path.Combine(_directory, "XGrid-win-x64.zip");
        byte[] payload = [0x50, 0x4b, 0x03, 0x04];
        File.WriteAllBytes(package, payload);
        string hash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var store = new UpdateStateStore(Path.Combine(_directory, "updates", "update-state.json"));
        Assert.True(store.Save(new UpdateState
        {
            StagedVersion = "1.4.0",
            StagedPath = package,
            StagedKind = UpdatePackageKinds.Archive,
            StagedSha256 = hash,
            StagedSize = payload.Length,
        }));
        var options = new DiagnosticsOptions { Version = "1.2.3" };
        var service = new UpdateService(options, store);
        var update = new GitHubUpdateInfo
        {
            CurrentVersion = options.Version,
            LatestVersion = "v1.4.0",
            ReleaseUrl = new Uri("https://example.test/releases/v1.4.0", UriKind.Absolute),
            Assets = [Asset("XGrid-win-x64.zip", payload.Length)],
        };
        var result = new UpdateCheckResult
        {
            Status = UpdateCheckStatus.Available,
            GitHubRelease = update,
            State = store.Load(),
            Message = "XGrid 1.4.0 is available.",
        };
        int installCalls = 0;
        int queueCalls = 0;
        var model = new UpdatePromptViewModel(
            result,
            options,
            service,
            "win-x64",
            () =>
            {
                installCalls++;
                return new UpdateApplyResult
                {
                    Status = UpdateApplyStatus.Applied,
                    Message = "XGrid 1.4.0 was installed.",
                };
            },
            () =>
            {
                queueCalls++;
                return new UpdateApplyResult
                {
                    Status = UpdateApplyStatus.Scheduled,
                    Message = "XGrid 1.4.0 will install when XGrid exits.",
                };
            });

        Assert.True(model.HasDownload);
        Assert.True(model.CanInstallNow);
        Assert.True(model.CanQueueInstall);
        model.InstallNowCommand.Execute(null);
        Assert.Equal(1, installCalls);
        Assert.True(model.InstallStarted);
        model.QueueInstallCommand.Execute(null);
        Assert.Equal(1, queueCalls);
        Assert.True(model.InstallOnExit);
    }

    [Fact]
    public void UpdatePrompt_WhenStagedInstallFails_ShowsTheFailure()
    {
        Directory.CreateDirectory(_directory);
        string package = Path.Combine(_directory, "XGrid-linux-x64.AppImage");
        File.WriteAllBytes(package, [0x7f, (byte)'E', (byte)'L', (byte)'F']);
        var store = new UpdateStateStore(Path.Combine(_directory, "updates", "update-state.json"));
        Assert.True(store.Save(new UpdateState
        {
            StagedVersion = "1.4.0",
            StagedPath = package,
            StagedKind = UpdatePackageKinds.AppImage,
            StagedSha256 = new string('b', 64),
            StagedSize = 4,
        }));
        var options = new DiagnosticsOptions { Version = "1.2.3" };
        var service = new UpdateService(options, store);
        var manifest = new UpdateManifest
        {
            Channel = UpdateChannel.Stable,
            Version = "1.4.0",
            PublishedUtc = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero),
            Assets =
            [
                new UpdateManifestAsset
                {
                    Rid = "linux-x64",
                    Url = "https://github.com/purelogiccode/XGrid/releases/download/v1.4.0/XGrid-linux-x64.AppImage",
                    Size = 4,
                    Sha256 = new string('b', 64),
                    InstallerKind = UpdatePackageKind.AppImage,
                    Signature = "c2ln",
                },
            ],
        };
        var result = new UpdateCheckResult
        {
            Status = UpdateCheckStatus.Available,
            Manifest = manifest,
            State = store.Load(),
            Message = "XGrid 1.4.0 is available.",
        };
        var model = new UpdatePromptViewModel(
            result,
            options,
            service,
            "linux-x64",
            () => new UpdateApplyResult
            {
                Status = UpdateApplyStatus.Refused,
                Message = "A game is running. Stop it before applying an update.",
            },
            () => new UpdateApplyResult
            {
                Status = UpdateApplyStatus.Failed,
                Message = "The update state could not be saved.",
            });

        model.InstallNowCommand.Execute(null);
        Assert.True(model.HasError);
        Assert.False(model.InstallStarted);
        Assert.Contains("game is running", model.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("The update could not be installed.", model.Status);

        model.QueueInstallCommand.Execute(null);
        Assert.True(model.HasError);
        Assert.Contains("could not be saved", model.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.InstallOnExit);
    }

    private static GitHubReleaseAsset Asset(string name, long size)
    {
        return new GitHubReleaseAsset
        {
            Name = name,
            DownloadUrl = new Uri("https://github.com/purelogiccode/XGrid/releases/download/v1.4.0/" + name, UriKind.Absolute),
            Size = size,
        };
    }

    [Fact]
    public void GameListItem_ExposesTheEntryAndLaunchesThroughTheCommand()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "my_game.iso");
        File.WriteAllBytes(path, [0]);
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(path));
        GameEntry? launched = null;
        using var covers = new CoverArtCache();
        var item = new GameListItem(game, entry => launched = entry, _ => { }, covers);

        Assert.Equal("my game", item.Title);
        Assert.Equal("ISO", item.FormatText);
        Assert.True(item.IsLaunchable);
        Assert.False(item.IsExecutable);
        Assert.False(item.HasCover);

        item.LaunchCommand.Execute(null);

        Assert.Same(game, launched);
    }

    [Fact]
    public void GameListItem_RejectsMissingArguments()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "game.iso");
        File.WriteAllBytes(path, [0]);
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(path));

        using var covers = new CoverArtCache();
        Assert.Throws<ArgumentNullException>(() => new GameListItem(null!, _ => { }, _ => { }, covers));
        Assert.Throws<ArgumentNullException>(() => new GameListItem(game, null!, _ => { }, covers));
        Assert.Throws<ArgumentNullException>(() => new GameListItem(game, _ => { }, null!, covers));
        Assert.Throws<ArgumentNullException>(() => new GameListItem(game, _ => { }, _ => { }, null!));
    }

    [Fact]
    public void AccentPalette_FindsByKeyCaseInsensitivelyAndFallsBackToBlue()
    {
        Assert.Equal("Emerald", AccentPalette.Find("emerald").Label);
        Assert.Equal("Blue", AccentPalette.Find(null).Label);
        Assert.Equal("Blue", AccentPalette.Find("chartreuse").Label);
        Assert.Same(AccentPalette.All[0], AccentPalette.Find("unknown"));
    }

    [Fact]
    public void AccentPalette_ExposesUniqueKeysAndDerivedShades()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AccentPalette palette in AccentPalette.All)
        {
            Assert.True(keys.Add(palette.Key), "duplicate palette key: " + palette.Key);
            Assert.False(string.IsNullOrWhiteSpace(palette.Label));
            Assert.True(palette.Hover.R > palette.Color.R || palette.Hover.G > palette.Color.G);
            Assert.Equal(38, palette.Soft.A);
            Assert.IsType<SolidColorBrush>(palette.Brush);
        }
    }

    [Fact]
    public void DiagnosticsOptions_ExposeTheProductUrls()
    {
        var options = new DiagnosticsOptions
        {
            RepositoryOwner = "owner",
            RepositoryName = "repo",
        };

        Assert.Equal("https://github.com/owner/repo", options.RepositoryUrl.ToString());
        Assert.Equal(
            "https://api.github.com/repos/owner/repo/releases/latest",
            options.UpdateApiUrl.ToString());
        Assert.Equal(
            "https://api.github.com/repos/owner/repo/tags",
            options.TagsApiUrl.ToString());
        Assert.False(string.IsNullOrWhiteSpace(DiagnosticsOptions.DefaultLogDirectory));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
