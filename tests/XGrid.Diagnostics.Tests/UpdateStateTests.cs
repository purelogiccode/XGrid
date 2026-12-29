using System;
using System.IO;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins the persisted update preferences and check scheduling.</summary>
public sealed class UpdateStateTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-update-state", Guid.NewGuid().ToString("N"));

    [Fact]
    public void State_RoundTripsAndNormalizesTheValues()
    {
        string path = Path.Combine(_directory, "update-state.json");
        var store = new UpdateStateStore(path);
        var state = new UpdateState
        {
            Channel = "BETA",
            CheckIntervalHours = 0,
            SkippedVersion = " 1.4.0 ",
            StagedVersion = "1.4.0",
            StagedPath = null,
            StagedKind = "archive",
        };

        Assert.True(store.Save(state));
        UpdateState loaded = store.Load();

        Assert.Equal(UpdateChannels.Beta, loaded.Channel);
        Assert.Equal(UpdateState.MinCheckIntervalHours, loaded.CheckIntervalHours);
        Assert.Equal("1.4.0", loaded.SkippedVersion);
        Assert.Null(loaded.StagedVersion);
        Assert.Null(loaded.StagedPath);
        Assert.Null(loaded.StagedKind);
        Assert.Null(loaded.StagedSha256);
        Assert.Null(loaded.StagedSize);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void State_WhenTheStagedHashIsMissing_ClearsTheWholeStagedRecord()
    {
        UpdateState normalized = new UpdateState
        {
            StagedVersion = "1.4.0",
            StagedPath = "C:/updates/1.4.0/XGrid-win-x64.zip",
            StagedKind = UpdatePackageKinds.Archive,
            StagedSize = 42,
            InstallOnExit = true,
        }.Normalize();

        Assert.Null(normalized.StagedVersion);
        Assert.Null(normalized.StagedPath);
        Assert.Null(normalized.StagedKind);
        Assert.Null(normalized.StagedSha256);
        Assert.Null(normalized.StagedSize);
        Assert.False(normalized.InstallOnExit);
    }

    [Fact]
    public void State_WhenTheFileIsCorrupt_BacksItUpAndReturnsDefaults()
    {
        string path = Path.Combine(_directory, "update-state.json");
        _ = Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{ not json");
        var store = new UpdateStateStore(path);

        UpdateState state = store.Load();

        Assert.True(state.CheckOnStartup);
        Assert.Equal(UpdateChannels.Stable, state.Channel);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void Load_WhenTheFileCannotBeRead_IsReadOnlyAndDoesNotOverwriteIt()
    {
        string path = Path.Combine(_directory, "update-state.json");
        _ = Directory.CreateDirectory(_directory);
        File.WriteAllText(
            path,
            """{"SchemaVersion":1,"Channel":"beta","SkippedVersion":"1.4.0"}""");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new UpdateStateStore(path);

            UpdateState loaded = store.Load();
            Assert.True(store.IsReadOnly);
            Assert.Equal(UpdateChannels.Stable, loaded.Channel);
            Assert.False(store.Save(new UpdateState { Channel = "stable" }));
        }

        var reloaded = new UpdateStateStore(path);
        UpdateState restored = reloaded.Load();
        Assert.False(reloaded.IsReadOnly);
        Assert.Equal(UpdateChannels.Beta, restored.Channel);
        Assert.Equal("1.4.0", restored.SkippedVersion);
    }

    [Fact]
    public void State_IsDueOnlyWhenTheIntervalElapsed()
    {
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var state = new UpdateState
        {
            CheckOnStartup = true,
            CheckIntervalHours = 24,
            LastCheckUtc = now.AddHours(-23),
        };

        Assert.False(state.IsCheckDue(now));
        Assert.True((state with { LastCheckUtc = now.AddHours(-24) }).IsCheckDue(now));
        Assert.True((state with { LastCheckUtc = null }).IsCheckDue(now));
        Assert.True((state with { LastResult = "no-manifest" }).IsCheckDue(now));
        Assert.True((state with { LastResult = "untrusted" }).IsCheckDue(now));
        Assert.True((state with { LastResult = UpdateCheckResults.Failed }).IsCheckDue(now));
        Assert.False((state with { LastResult = UpdateCheckResults.UpToDate }).IsCheckDue(now));
        Assert.False((state with { CheckOnStartup = false }).IsCheckDue(now));
    }

    /// <summary>Removes the temporary state folder.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
