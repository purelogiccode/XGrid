using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>
/// Pins staged apply, rollback, startup handshake, busy guards and platform
/// policy for the automatic update pipeline.
/// </summary>
public sealed class UpdateApplyTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-update-apply", Guid.NewGuid().ToString("N"));
    private readonly UpdateStateStore _store;

    public UpdateApplyTests()
    {
        _store = new UpdateStateStore(Path.Combine(_directory, "updates", "update-state.json"));
    }

    [Fact]
    public void ApplyStaged_PortableZipReplacesAppAndKeepsUserData()
    {
        string install = Path.Combine(_directory, "install");
        string data = Path.Combine(install, "data");
        CreateBundle(install, "1.0.0", "old-app", platformValue: UpdateHostPlatform.Linux);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{\"theme\":\"dark\"}");
        Directory.CreateDirectory(Path.Combine(data, "saves"));
        File.WriteAllText(Path.Combine(data, "saves", "slot1.state"), "save-state-bytes");

        string package = CreateZipPackage("1.1.0", "new-app", UpdateHostPlatform.Linux);
        SaveStaged("1.1.0", package, UpdatePackageKind.Archive);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            dataDirectory: data,
            portableConsent: true);
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(UpdateApplyStatus.Applied, result.Status);
        Assert.Equal("new-app", File.ReadAllText(Path.Combine(install, "XGrid")));
        Assert.Equal("1.1.0", File.ReadAllText(Path.Combine(install, "VERSION")));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(data, "settings.json")));
        Assert.Equal("save-state-bytes", File.ReadAllText(Path.Combine(data, "saves", "slot1.state")));
        Assert.True(Directory.Exists(Path.Combine(data, "saves")));
        UpdateState state = _store.Load();
        Assert.Equal("1.1.0", state.PendingVersion);
        Assert.Equal("1.0.0", state.PendingPreviousVersion);
        Assert.Equal("archive", state.PendingKind);
        Assert.Null(state.StagedVersion);
        Assert.True(Directory.Exists(state.PendingRollbackPath));
        Assert.Equal("old-app", File.ReadAllText(Path.Combine(state.PendingRollbackPath, "XGrid")));
    }

    [Fact]
    public void ApplyStaged_PortableTarGzReplacesApp()
    {
        string install = Path.Combine(_directory, "install-tar");
        CreateBundle(install, "1.0.0", "old-app", platformValue: UpdateHostPlatform.Linux);
        string package = CreateTarGzPackage("1.1.0", "tar-app", UpdateHostPlatform.Linux);
        SaveStaged("1.1.0", package, UpdatePackageKind.Archive);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("tar-app", File.ReadAllText(Path.Combine(install, "XGrid")));
        Assert.Equal("1.1.0", File.ReadAllText(Path.Combine(install, "VERSION")));
    }

    [Theory]
    [InlineData(true, false, false, false, "game")]
    [InlineData(false, true, false, false, "video")]
    [InlineData(false, false, true, false, "input")]
    [InlineData(false, false, false, true, "save-state")]
    public void ApplyStaged_RefusesWhileGameOrRecordingOrSaveIsInFlight(
        bool game,
        bool recording,
        bool inputRecording,
        bool saveState,
        string expected)
    {
        string install = CreatePortableUpdate(out string package);
        _ = package;
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var service = CreateService(environment);
        var activity = new UpdateActivity
        {
            GameRunning = game,
            Recording = recording,
            InputRecording = inputRecording,
            SaveStateWrite = saveState,
        };

        UpdateApplyResult result = service.ApplyStaged(activity, portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains(expected, result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
    }

    [Fact]
    public void ApplyStaged_RefusesADowngrade()
    {
        string install = Path.Combine(_directory, "install-downgrade");
        CreateBundle(install, "2.0.0", "running", UpdateHostPlatform.Linux);
        string package = CreateZipPackage("1.9.0", "older", UpdateHostPlatform.Linux);
        SaveStaged("1.9.0", package, UpdatePackageKind.Archive);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true) with
        { RunningVersion = "2.0.0" };
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains("downgrade", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("running", File.ReadAllText(Path.Combine(install, "XGrid")));
    }

    [Fact]
    public void ApplyStaged_RefusesATamperedPackageHash()
    {
        string install = Path.Combine(_directory, "install-hash");
        CreateBundle(install, "1.0.0", "old", UpdateHostPlatform.Linux);
        string package = CreateZipPackage("1.1.0", "new", UpdateHostPlatform.Linux);
        SaveStaged("1.1.0", package, UpdatePackageKind.Archive);
        byte[] tampered = File.ReadAllBytes(package);
        tampered[^1] ^= 0x5a;
        File.WriteAllBytes(package, tampered);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Failed, result.Status);
        Assert.Contains("SHA-256", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("old", File.ReadAllText(Path.Combine(install, "XGrid")));
        Assert.Equal(UpdateResultKeys.Failed, _store.Load().LastUpdateResult);
    }

    [Fact]
    public void ApplyStaged_RefusesAReadOnlyInstall()
    {
        string install = CreatePortableUpdate(out _);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true) with
        { IsWritable = false };
        var service = CreateService(environment);

        UpdateApplyResult refused = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Refused, refused.Status);
        Assert.Contains("not writable", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
    }

    [Fact]
    public void ApplyStaged_RefusesAGitCheckout()
    {
        string install = CreatePortableUpdate(out _);
        Directory.CreateDirectory(Path.Combine(_directory, ".git"));
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true) with
        { DevelopmentCheckout = true };
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains("checkout", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplyStaged_RefusesPortableArchiveWithoutConsent()
    {
        string install = CreatePortableUpdate(out _);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: false);
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: false);

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains("consent", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
    }

    [Fact]
    public void ApplyStaged_WhenBackupCannotBeCreated_LeavesPreviousVersionIntact()
    {
        string install = CreatePortableUpdate(out _);
        Directory.CreateDirectory(Path.GetDirectoryName(_store.UpdatesDirectory)!);
        File.WriteAllText(Path.Combine(_store.UpdatesDirectory, "rollback"), "blocks the backup folder");
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity(), portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Failed, result.Status);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
        Assert.Equal("old-app", File.ReadAllText(Path.Combine(install, "XGrid")));
        Assert.Null(_store.Load().PendingVersion);
    }

    [Fact]
    public void ApplyStaged_AppImageReplacesTheFileAndRollbackRestoresIt()
    {
        string directory = Path.Combine(_directory, "appimage");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "XGrid-linux-x64.AppImage");
        byte[] oldBytes = Encoding.UTF8.GetBytes("\u007fELFold-appimage");
        File.WriteAllBytes(target, oldBytes);
        string package = Path.Combine(directory, "XGrid-linux-x64-1.1.0.AppImage");
        byte[] newBytes = Encoding.UTF8.GetBytes("\u007fELFnew-appimage");
        File.WriteAllBytes(package, newBytes);
        SaveStaged("1.1.0", package, UpdatePackageKind.AppImage);
        UpdateApplyEnvironment environment = Environment(
            platformValue: UpdateHostPlatform.Linux,
            installDirectory: directory) with
        {
            InstallFile = target,
            FrontendExecutablePath = target,
        };
        var service = CreateService(environment);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity());

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(newBytes, File.ReadAllBytes(target));
        string rollbackPath = _store.Load().PendingRollbackPath
                              ?? throw new InvalidOperationException("The rollback backup path is missing.");
        Assert.Equal(oldBytes, File.ReadAllBytes(rollbackPath));
        Assert.Equal(target, result.RestartPath);

        UpdateApplyResult rollback = service.RollbackPending();

        Assert.True(rollback.Succeeded, rollback.Message);
        Assert.Equal(oldBytes, File.ReadAllBytes(target));
        Assert.Null(_store.Load().PendingVersion);
        Assert.Equal(UpdateResultKeys.RolledBack, _store.Load().LastUpdateResult);
    }

    [Fact]
    public void ApplyStaged_InstallerRunsSilentlyAndRollsBackOnFailure()
    {
        string install = Path.Combine(_directory, "win-install");
        CreateBundle(install, "1.0.0", "old-install", platformValue: UpdateHostPlatform.Windows);
        string package = Path.Combine(_directory, "XGrid-Setup-win-x64.exe");
        File.WriteAllBytes(package, [0x4d, 0x5a, 0x01, 0x02]);
        SaveStaged("1.1.0", package, UpdatePackageKind.Installer);
        UpdateApplyEnvironment environment = Environment(
            platformValue: UpdateHostPlatform.Windows,
            installDirectory: install) with
        {
            Rid = "win-x64",
        };

        string? observedArguments = null;
        var successRunner = new FakeProcessRunner((fileName, arguments, _, _) =>
        {
            if (!string.Equals(fileName, package, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateProcessResult(1, string.Empty, "unexpected process", false);
            }

            observedArguments = string.Join(' ', arguments);
            WriteBundle(install, "1.1.0", "new-install", UpdateHostPlatform.Windows);
            return new UpdateProcessResult(0, string.Empty, string.Empty, false);
        });
        var service = CreateService(environment, successRunner);

        UpdateApplyResult applied = service.ApplyStaged(new UpdateActivity());

        Assert.True(applied.Succeeded, applied.Message);
        Assert.NotNull(observedArguments);
        Assert.Contains("/VERYSILENT", observedArguments, StringComparison.Ordinal);
        Assert.Contains("/SUPPRESSMSGBOXES", observedArguments, StringComparison.Ordinal);
        Assert.Contains("/NORESTART", observedArguments, StringComparison.Ordinal);
        Assert.Contains("/CLOSEAPPLICATIONS", observedArguments, StringComparison.Ordinal);
        Assert.Contains("/DIR=" + install, observedArguments, StringComparison.Ordinal);
        Assert.Equal("new-install", File.ReadAllText(Path.Combine(install, "XGrid.exe")));
        Assert.Equal("1.1.0", File.ReadAllText(Path.Combine(install, "VERSION")));
        Assert.True(Directory.Exists(_store.Load().PendingRollbackPath));

        // A failed installer leaves the previous version and data intact.
        SaveStaged("1.1.0", package, UpdatePackageKind.Installer);
        WriteBundle(install, "1.0.0", "old-install", UpdateHostPlatform.Windows);
        var failureRunner = new FakeProcessRunner((_, _, _, _) =>
        {
            WriteBundle(install, "1.1.0", "partial", UpdateHostPlatform.Windows);
            return new UpdateProcessResult(5, string.Empty, "installer failed", false);
        });
        var failureService = CreateService(environment, failureRunner);

        UpdateApplyResult failed = failureService.ApplyStaged(new UpdateActivity());

        Assert.Equal(UpdateApplyStatus.Failed, failed.Status);
        Assert.Contains("installer", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
        Assert.Equal("old-install", File.ReadAllText(Path.Combine(install, "XGrid.exe")));
        Assert.Null(_store.Load().PendingVersion);
    }

    [Fact]
    public void ApplyStaged_InstallerRefusesAnUnsignedBuild()
    {
        string install = Path.Combine(_directory, "win-unsigned");
        CreateBundle(install, "1.0.0", "old", platformValue: UpdateHostPlatform.Windows);
        string package = Path.Combine(_directory, "XGrid-Setup-win-x64.exe");
        File.WriteAllBytes(package, [0x4d, 0x5a, 0x01, 0x02]);
        SaveStaged("1.1.0", package, UpdatePackageKind.Installer);
        UpdateApplyEnvironment environment = Environment(
            platformValue: UpdateHostPlatform.Windows,
            installDirectory: install);
        var runner = new FakeProcessRunner((_, _, _, _) =>
        {
            throw new InvalidOperationException("An unsigned installer must never run.");
        });
        var service = CreateService(
            environment,
            runner,
            installerVerifier: _ => "The Windows installer is not Authenticode-signed.");

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity());

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains("Authenticode", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("old", File.ReadAllText(Path.Combine(install, "XGrid.exe")));
    }

    [Fact]
    public void ApplyStaged_DiskImageRefusesAdHocBuildAndPreservesTheAppBundle()
    {
        string applications = Path.Combine(_directory, "Applications");
        string targetApp = Path.Combine(applications, "XGrid.app");
        CreateMacApp(targetApp, "1.0.0", "old-mac");
        string package = Path.Combine(_directory, "XGrid-osx-arm64.dmg");
        File.WriteAllBytes(package, [1, 2, 3, 4]);
        SaveStaged("1.1.0", package, UpdatePackageKind.DiskImage);
        UpdateApplyEnvironment environment = Environment(
            platformValue: UpdateHostPlatform.MacOs,
            installDirectory: applications) with
        {
            MacApplicationPath = targetApp,
            FrontendExecutablePath = Path.Combine(targetApp, "Contents", "MacOS", "XGrid"),
        };
        var runner = new FakeDmgProcessRunner(package);
        var service = CreateService(
            environment,
            runner,
            macVerifier: (_, _, _) => "This macOS build is ad-hoc signed or not notarized.");

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity());

        Assert.Equal(UpdateApplyStatus.Refused, result.Status);
        Assert.Contains("ad-hoc", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("old-mac", File.ReadAllText(Path.Combine(targetApp, "Contents", "MacOS", "XGrid")));
        Assert.Contains(runner.Commands, command => command.Contains("detach", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyStaged_DiskImageReplacesTheAppBundleAfterVerification()
    {
        string applications = Path.Combine(_directory, "Applications-ok");
        string targetApp = Path.Combine(applications, "XGrid.app");
        CreateMacApp(targetApp, "1.0.0", "old-mac");
        string package = Path.Combine(_directory, "XGrid-osx-arm64.dmg");
        File.WriteAllBytes(package, [1, 2, 3, 4]);
        SaveStaged("1.1.0", package, UpdatePackageKind.DiskImage);
        UpdateApplyEnvironment environment = Environment(
            platformValue: UpdateHostPlatform.MacOs,
            installDirectory: applications) with
        {
            MacApplicationPath = targetApp,
            FrontendExecutablePath = Path.Combine(targetApp, "Contents", "MacOS", "XGrid"),
        };
        var runner = new FakeDmgProcessRunner(package);
        var service = CreateService(environment, runner);

        UpdateApplyResult result = service.ApplyStaged(new UpdateActivity());

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("new-mac", File.ReadAllText(Path.Combine(targetApp, "Contents", "MacOS", "XGrid")));
        Assert.Equal("1.1.0", File.ReadAllText(Path.Combine(targetApp, "Contents", "Resources", "VERSION")));
        string rollbackPath = _store.Load().PendingRollbackPath
                              ?? throw new InvalidOperationException("The rollback backup path is missing.");
        Assert.Equal("old-mac", File.ReadAllText(Path.Combine(rollbackPath, "Contents", "MacOS", "XGrid")));
    }

    [Fact]
    public void StartupHandshake_ConfirmsFirstStartAndKeepsOnePreviousVersion()
    {
        string install = CreatePortableUpdate(out _);
        UpdateApplyEnvironment oldEnvironment = Environment(
            installDirectory: install,
            portableConsent: true);
        var oldService = CreateService(oldEnvironment);
        Assert.True(
            oldService.ApplyStaged(new UpdateActivity(), portableConsent: true).Succeeded);
        string backupPath = _store.Load().PendingRollbackPath
                            ?? throw new InvalidOperationException("The rollback backup path is missing.");

        UpdateApplyEnvironment newEnvironment = oldEnvironment with { RunningVersion = "1.1.0" };
        var newService = CreateService(newEnvironment);

        UpdateStartupHandshakeResult begin = newService.BeginStartup();
        Assert.Equal(UpdateStartupHandshakeStatus.Pending, begin.Status);
        Assert.True(_store.Load().PendingStartInProgress);

        UpdateStartupHandshakeResult confirmed = newService.ConfirmStartup();
        Assert.Equal(UpdateStartupHandshakeStatus.Confirmed, confirmed.Status);
        Assert.Null(_store.Load().PendingVersion);
        Assert.False(_store.Load().PendingStartInProgress);
        Assert.Equal(UpdateResultKeys.Confirmed, _store.Load().LastUpdateResult);
        Assert.Equal("1.0.0", _store.Load().PreviousVersion);
        Assert.Equal(backupPath, _store.Load().PreviousBackupPath);
        Assert.True(Directory.Exists(backupPath));

        Assert.Equal(UpdateStartupHandshakeStatus.NoPending, newService.BeginStartup().Status);
        Assert.Equal(UpdateStartupHandshakeStatus.NoPending, newService.ConfirmStartup().Status);
        Assert.Equal("1.1.0", File.ReadAllText(Path.Combine(install, "VERSION")));
    }

    [Fact]
    public void StartupHandshake_RollsBackAfterTwoFailedStartsAndPreservesUserData()
    {
        string install = Path.Combine(_directory, "install-rollback");
        string data = Path.Combine(install, "data");
        CreateBundle(install, "1.0.0", "old-app", platformValue: UpdateHostPlatform.Linux);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{\"theme\":\"dark\"}");
        string package = CreateZipPackage("1.1.0", "new-app", UpdateHostPlatform.Linux);
        SaveStaged("1.1.0", package, UpdatePackageKind.Archive);
        UpdateApplyEnvironment oldEnvironment = Environment(
            installDirectory: install,
            dataDirectory: data,
            portableConsent: true);
        var oldService = CreateService(oldEnvironment);
        Assert.True(
            oldService.ApplyStaged(new UpdateActivity(), portableConsent: true).Succeeded);

        // The new version writes user data before it crashes.
        File.WriteAllText(Path.Combine(data, "new-save.txt"), "kept across rollback");

        UpdateApplyEnvironment newEnvironment = oldEnvironment with { RunningVersion = "1.1.0" };
        var newService = CreateService(newEnvironment);
        Assert.Equal(UpdateStartupHandshakeStatus.Pending, newService.BeginStartup().Status);
        Assert.Equal(1, _store.Load().PendingFailedStarts + (_store.Load().PendingStartInProgress ? 1 : 0));
        // This process crashes before ConfirmStartup.

        newService = CreateService(newEnvironment);
        Assert.Equal(UpdateStartupHandshakeStatus.Pending, newService.BeginStartup().Status);
        Assert.Equal(1, _store.Load().PendingFailedStarts);
        // This process crashes before ConfirmStartup too.

        newService = CreateService(newEnvironment);
        UpdateStartupHandshakeResult required = newService.BeginStartup();
        Assert.Equal(UpdateStartupHandshakeStatus.RollbackRequired, required.Status);

        UpdateApplyResult rollback = newService.RollbackPending();

        Assert.True(rollback.Succeeded, rollback.Message);
        Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(install, "VERSION")));
        Assert.Equal("old-app", File.ReadAllText(Path.Combine(install, "XGrid")));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(data, "settings.json")));
        Assert.Equal("kept across rollback", File.ReadAllText(Path.Combine(data, "new-save.txt")));
        Assert.Null(_store.Load().PendingVersion);
        Assert.Equal(UpdateResultKeys.RolledBack, _store.Load().LastUpdateResult);
        Assert.False(Directory.Exists(Path.Combine(_store.UpdatesDirectory, "rollback")));
    }

    [Fact]
    public void LaunchApplyAfterExit_CopiesTheCliHelperAndPassesTheInstallContext()
    {
        string install = CreatePortableUpdate(out _);
        string helperSource = Path.Combine(_directory, "tools", "XGrid.Cli");
        Directory.CreateDirectory(Path.GetDirectoryName(helperSource)!);
        File.WriteAllText(helperSource, "cli-helper");
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true,
            dataDirectory: Path.Combine(_directory, "data")) with
        {
            HelperExecutablePath = helperSource,
        };
        var runner = new FakeProcessRunner(
            (_, _, _, _) => new UpdateProcessResult(1, string.Empty, "unexpected run", false),
            detached: (_, _, _, _) => true);
        var service = CreateService(environment, runner);

        UpdateApplyResult result = service.LaunchApplyAfterExit(
            restart: true,
            currentProcessId: 1234,
            portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Scheduled, result.Status);
        string helperPath = runner.DetachedFileName
                            ?? throw new InvalidOperationException("The helper was not launched.");
        Assert.EndsWith("XGrid.Cli", helperPath, StringComparison.Ordinal);
        Assert.True(File.Exists(helperPath));
        string arguments = string.Join(
            ' ',
            runner.DetachedArguments
            ?? throw new InvalidOperationException("The helper arguments were not recorded."));
        Assert.Contains("update apply --wait-pid 1234 --restart", arguments, StringComparison.Ordinal);
        Assert.Contains("--portable-consent", arguments, StringComparison.Ordinal);
        Assert.Contains("--install-dir " + install, arguments, StringComparison.Ordinal);
        Assert.Contains("--data-dir " + Path.Combine(_directory, "data"), arguments, StringComparison.Ordinal);
        Assert.False(_store.Load().InstallOnExit);
        Assert.Equal(UpdateResultKeys.Scheduled, _store.Load().LastUpdateResult);
    }

    [Fact]
    public void LaunchRollbackAfterExit_PassesTheRollbackCommandToTheHelper()
    {
        string install = CreatePortableUpdate(out _);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var applyRunner = new FakeProcessRunner((_, _, _, _) =>
            new UpdateProcessResult(1, string.Empty, "unexpected", false));
        var service = CreateService(environment, applyRunner);
        Assert.True(service.ApplyStaged(new UpdateActivity(), portableConsent: true).Succeeded);

        string helperSource = Path.Combine(_directory, "tools", "XGrid.Cli");
        Directory.CreateDirectory(Path.GetDirectoryName(helperSource)!);
        File.WriteAllText(helperSource, "cli-helper");
        environment = environment with { HelperExecutablePath = helperSource };
        var runner = new FakeProcessRunner(
            (_, _, _, _) => new UpdateProcessResult(1, string.Empty, "unexpected", false),
            detached: (_, _, _, _) => true);
        var rollbackService = CreateService(
            environment with { RunningVersion = "1.1.0" },
            runner);

        UpdateApplyResult result = rollbackService.LaunchRollbackAfterExit(987);

        Assert.Equal(UpdateApplyStatus.Scheduled, result.Status);
        string arguments = string.Join(
            ' ',
            runner.DetachedArguments
            ?? throw new InvalidOperationException("The helper arguments were not recorded."));
        Assert.Contains("update rollback --wait-pid 987 --restart", arguments, StringComparison.Ordinal);
        Assert.Equal("1.0.0", result.Version);
    }

    [Fact]
    public void QueueInstallOnExit_PersistsAndCanBeCancelled()
    {
        string install = CreatePortableUpdate(out _);
        UpdateApplyEnvironment environment = Environment(
            installDirectory: install,
            portableConsent: true);
        var service = CreateService(environment);

        UpdateApplyResult scheduled = service.QueueInstallOnExit(portableConsent: true);

        Assert.Equal(UpdateApplyStatus.Scheduled, scheduled.Status);
        Assert.True(_store.Load().InstallOnExit);
        Assert.Equal(UpdateResultKeys.Scheduled, _store.Load().LastUpdateResult);

        UpdateApplyResult cancelled = service.CancelInstallOnExit();

        Assert.Equal(UpdateApplyStatus.Cancelled, cancelled.Status);
        Assert.False(_store.Load().InstallOnExit);
    }

    [Fact]
    public void MacCodeSignature_PrefersProductionIdentityAndRejectsAdHoc()
    {
        MacCodeSignatureInfo adHoc = MacCodeSignatureInfo.Parse(
            "Signature=adhoc\nTeamIdentifier=not set\n");
        Assert.False(adHoc.IsProductionSigned);

        MacCodeSignatureInfo production = MacCodeSignatureInfo.Parse(
            "Signature=Developer ID Application: XGrid (ABCDE12345)\nTeamIdentifier=ABCDE12345\n");
        Assert.True(production.IsProductionSigned);
    }

    [Fact]
    public void MacUpdateVerifier_RequiresSignatureIdentityAndGatekeeper()
    {
        var adHocRunner = new FakeProcessRunner((_, arguments, _, _) =>
        {
            string first = arguments.Count > 0 ? arguments[0] : string.Empty;
            if (string.Equals(first, "--verify", StringComparison.Ordinal))
            {
                return new UpdateProcessResult(0, "verified", string.Empty, false);
            }

            if (string.Equals(first, "-dv", StringComparison.Ordinal))
            {
                return new UpdateProcessResult(0, "Signature=adhoc\nTeamIdentifier=not set\n", string.Empty, false);
            }

            return new UpdateProcessResult(0, "accepted", string.Empty, false);
        });
        string? adHocError = MacUpdateVerifier.Verify("/Applications/XGrid.app", adHocRunner, CancellationToken.None);
        Assert.NotNull(adHocError);
        Assert.Contains("ad-hoc", adHocError, StringComparison.OrdinalIgnoreCase);

        var rejectedRunner = new FakeProcessRunner((_, arguments, _, _) =>
        {
            string first = arguments.Count > 0 ? arguments[0] : string.Empty;
            if (string.Equals(first, "--verify", StringComparison.Ordinal))
            {
                return new UpdateProcessResult(0, "verified", string.Empty, false);
            }

            if (string.Equals(first, "-dv", StringComparison.Ordinal))
            {
                return new UpdateProcessResult(
                    0,
                    "Signature=Developer ID Application: XGrid (ABCDE12345)\nTeamIdentifier=ABCDE12345\n",
                    string.Empty,
                    false);
            }

            return new UpdateProcessResult(3, "rejected", string.Empty, false);
        });
        string? gatekeeperError = MacUpdateVerifier.Verify("/Applications/XGrid.app", rejectedRunner, CancellationToken.None);
        Assert.NotNull(gatekeeperError);
        Assert.Contains("Gatekeeper", gatekeeperError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateState_RoundTripsPendingAndRollbackFields()
    {
        var state = new UpdateState
        {
            StagedVersion = "1.1.0",
            StagedPath = "pkg",
            StagedKind = "archive",
            StagedSha256 = new string('A', 64),
            StagedSize = 42,
            InstallOnExit = true,
            PendingVersion = "1.1.0",
            PendingPreviousVersion = "1.0.0",
            PendingKind = "archive",
            PendingInstallPath = "app",
            PendingRollbackPath = "backup",
            PendingFailedStarts = 1,
            PendingStartInProgress = true,
            PreviousVersion = "1.0.0",
            PreviousKind = "archive",
            PreviousInstallPath = "app",
            PreviousBackupPath = "backup",
            LastUpdateResult = UpdateResultKeys.Installed,
            LastUpdateMessage = "installed",
        };

        Assert.True(_store.Save(state));
        UpdateState loaded = _store.Load();

        Assert.Equal(new string('a', 64), loaded.StagedSha256);
        Assert.Equal(42, loaded.StagedSize);
        Assert.True(loaded.InstallOnExit);
        Assert.Equal("1.1.0", loaded.PendingVersion);
        Assert.Equal(1, loaded.PendingFailedStarts);
        Assert.True(loaded.PendingStartInProgress);
        Assert.Equal("backup", loaded.PreviousBackupPath);
    }

    /// <summary>Removes the temporary folder created by a test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string CreatePortableUpdate(out string package)
    {
        string install = Path.Combine(_directory, "install-" + Guid.NewGuid().ToString("N"));
        CreateBundle(install, "1.0.0", "old-app", UpdateHostPlatform.Linux);
        package = CreateZipPackage("1.1.0", "new-app", UpdateHostPlatform.Linux);
        SaveStaged("1.1.0", package, UpdatePackageKind.Archive);
        return install;
    }

    private string CreateZipPackage(string version, string marker, UpdateHostPlatform platform)
    {
        string path = Path.Combine(_directory, "package-" + Guid.NewGuid().ToString("N") + ".zip");
        string source = Path.Combine(_directory, "source-" + Guid.NewGuid().ToString("N"));
        CreateBundle(source, version, marker, platform);
        ZipFile.CreateFromDirectory(source, path);
        return path;
    }

    private string CreateTarGzPackage(string version, string marker, UpdateHostPlatform platform)
    {
        string path = Path.Combine(_directory, "package-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        string source = Path.Combine(_directory, "source-" + Guid.NewGuid().ToString("N"));
        CreateBundle(source, version, marker, platform);
        using FileStream file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);
        foreach (string item in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, item).Replace('\\', '/');
            var entry = new PaxTarEntry(TarEntryType.RegularFile, relative)
            {
                DataStream = new MemoryStream(File.ReadAllBytes(item)),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            };
            writer.WriteEntry(entry);
        }

        return path;
    }

    private static void CreateBundle(
        string directory,
        string version,
        string marker,
        UpdateHostPlatform platformValue)
    {
        WriteBundle(directory, version, marker, platformValue);
    }

    private static void WriteBundle(
        string directory,
        string version,
        string marker,
        UpdateHostPlatform platform)
    {
        _ = Directory.CreateDirectory(Path.Combine(directory, "core", "xgrid"));
        File.WriteAllText(
            Path.Combine(directory, UpdateFileSystem.FrontendName(platform)),
            marker);
        File.WriteAllText(
            Path.Combine(directory, UpdateFileSystem.CliName(platform)),
            "cli-" + marker);
        File.WriteAllText(
            Path.Combine(directory, UpdateFileSystem.CoreRelativePath(platform)),
            "core-" + marker);
        File.WriteAllText(Path.Combine(directory, "VERSION"), version);
    }

    private static void CreateMacApp(string appPath, string version, string marker)
    {
        _ = Directory.CreateDirectory(Path.Combine(appPath, "Contents", "MacOS"));
        _ = Directory.CreateDirectory(Path.Combine(appPath, "Contents", "Resources"));
        File.WriteAllText(Path.Combine(appPath, "Contents", "MacOS", "XGrid"), marker);
        File.WriteAllText(Path.Combine(appPath, "Contents", "MacOS", "XGrid.Cli"), "cli-" + marker);
        _ = Directory.CreateDirectory(Path.Combine(appPath, "Contents", "MacOS", "core", "xgrid"));
        File.WriteAllText(
            Path.Combine(appPath, "Contents", "MacOS", "core", "xgrid", "XGridCore"),
            "core-" + marker);
        File.WriteAllText(Path.Combine(appPath, "Contents", "Resources", "VERSION"), version);
    }

    private void SaveStaged(string version, string package, UpdatePackageKind kind)
    {
        var state = new UpdateState
        {
            StagedVersion = version,
            StagedPath = package,
            StagedKind = UpdatePackageKinds.ToKey(kind),
            StagedSha256 = Hash(package),
            StagedSize = new FileInfo(package).Length,
        };
        Assert.True(_store.Save(state));
    }

    private static UpdateApplyEnvironment Environment(
        string? installDirectory = null,
        string? dataDirectory = null,
        UpdateHostPlatform platformValue = UpdateHostPlatform.Linux,
        bool portableConsent = true)
    {
        return new UpdateApplyEnvironment
        {
            RunningVersion = "1.0.0",
            Platform = platformValue,
            Rid = platformValue == UpdateHostPlatform.Windows
                ? "win-x64"
                : platformValue == UpdateHostPlatform.MacOs
                    ? "osx-arm64"
                    : "linux-x64",
            InstallDirectory = installDirectory,
            DataDirectory = dataDirectory,
            FrontendExecutablePath = installDirectory is null
                ? null
                : Path.Combine(
                    installDirectory,
                    UpdateFileSystem.FrontendName(platformValue)),
            DevelopmentCheckout = false,
            IsWritable = true,
            PortableConsent = portableConsent,
        };
    }

    private UpdateApplyService CreateService(
        UpdateApplyEnvironment environment,
        IUpdateProcessRunner? runner = null,
        Func<string, string?>? installerVerifier = null,
        Func<string, IUpdateProcessRunner, CancellationToken, string?>? macVerifier = null)
    {
        return new UpdateApplyService(
            _store,
            environment,
            TimeProvider.System,
            runner ?? new FakeProcessRunner((_, _, _, _) =>
                new UpdateProcessResult(1, string.Empty, "unexpected process", false)),
            installerVerifier ?? (_ => null),
            macVerifier ?? ((_, _, _) => null));
    }

    private static string Hash(string path)
    {
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private sealed class FakeProcessRunner : IUpdateProcessRunner
    {
        private readonly Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, UpdateProcessResult> _run;
        private readonly Func<string, IReadOnlyList<string>, string, string?, bool>? _detached;

        public FakeProcessRunner(
            Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, UpdateProcessResult> run,
            Func<string, IReadOnlyList<string>, string, string?, bool>? detached = null)
        {
            _run = run;
            _detached = detached;
        }

        public string? DetachedFileName { get; private set; }

        public IReadOnlyList<string>? DetachedArguments { get; private set; }

        public UpdateProcessResult Run(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            return _run(fileName, arguments, timeout, cancellationToken);
        }

        public bool TryStartDetached(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            out string? error)
        {
            DetachedFileName = fileName;
            DetachedArguments = arguments.ToArray();
            if (_detached is not null)
            {
                error = null;
                return _detached(fileName, arguments, workingDirectory, null);
            }

            error = "detached launch is not expected in this test";
            return false;
        }
    }

    private sealed class FakeDmgProcessRunner : IUpdateProcessRunner
    {
        private readonly string _package;

        public FakeDmgProcessRunner(string package)
        {
            _package = package;
        }

        public List<string> Commands { get; } = [];

        public UpdateProcessResult Run(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            string command = fileName + " " + string.Join(' ', arguments);
            Commands.Add(command);
            if (fileName.EndsWith("hdiutil", StringComparison.OrdinalIgnoreCase)
                && arguments.Count > 0
                && string.Equals(arguments[0], "attach", StringComparison.Ordinal))
            {
                int index = arguments.ToList().IndexOf("-mountpoint");
                if (index >= 0 && index + 1 < arguments.Count)
                {
                    string mount = arguments[index + 1];
                    string app = Path.Combine(mount, "XGrid.app");
                    CreateMacApp(app, "1.1.0", "new-mac");
                }

                return new UpdateProcessResult(0, "attached", string.Empty, false);
            }

            if (fileName.EndsWith("hdiutil", StringComparison.OrdinalIgnoreCase)
                && arguments.Count > 0
                && string.Equals(arguments[0], "detach", StringComparison.Ordinal))
            {
                return new UpdateProcessResult(0, "detached", string.Empty, false);
            }

            _ = _package;
            return new UpdateProcessResult(1, string.Empty, "unexpected command", false);
        }

        public bool TryStartDetached(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            out string? error)
        {
            error = "detached launch is not expected in this test";
            return false;
        }
    }
}
