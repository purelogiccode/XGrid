using System;
using System.Collections.Generic;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the two-generation session snapshot layout: a save always targets the
/// inactive name, and the sidecar-selected name resolves the current one.
/// </summary>
public sealed class SessionSnapshotNamesTests
{
    [Fact]
    public void Next_AlternatesBetweenTheTwoGenerations()
    {
        Assert.Equal(SessionSnapshotNames.Backup, SessionSnapshotNames.Next(SessionSnapshotNames.Primary));
        Assert.Equal(SessionSnapshotNames.Primary, SessionSnapshotNames.Next(SessionSnapshotNames.Backup));
    }

    [Fact]
    public void Next_TreatsAnUnknownCurrentNameAsThePrimaryGeneration()
    {
        Assert.Equal(SessionSnapshotNames.Backup, SessionSnapshotNames.Next(null));
        Assert.Equal(SessionSnapshotNames.Backup, SessionSnapshotNames.Next("xgrid-slot-1"));
    }

    [Fact]
    public void Next_NeverTargetsTheCurrentGeneration()
    {
        foreach (string current in new[]
                 {
                     SessionSnapshotNames.Primary,
                     SessionSnapshotNames.Backup,
                 })
        {
            Assert.NotEqual(current, SessionSnapshotNames.Next(current), StringComparer.Ordinal);
        }
    }

    [Fact]
    public void IsSession_AcceptsOnlyTheTwoGenerations()
    {
        Assert.True(SessionSnapshotNames.IsSession(SessionSnapshotNames.Primary));
        Assert.True(SessionSnapshotNames.IsSession(SessionSnapshotNames.Backup));
        Assert.False(SessionSnapshotNames.IsSession(null));
        Assert.False(SessionSnapshotNames.IsSession(string.Empty));
        Assert.False(SessionSnapshotNames.IsSession("xgrid-slot-1"));
        Assert.False(SessionSnapshotNames.IsSession("xgrid-session-old"));
    }

    [Fact]
    public void ResolveCurrent_PrefersTheSidecarNameWhileItExists()
    {
        string current = SessionSnapshotNames.ResolveCurrent(
            [SessionSnapshotNames.Primary, SessionSnapshotNames.Backup],
            SessionSnapshotNames.Backup);

        Assert.Equal(SessionSnapshotNames.Backup, current);
        Assert.Equal(
            SessionSnapshotNames.Primary,
            SessionSnapshotNames.Next(current));
    }

    [Fact]
    public void ResolveCurrent_FallsBackWhenTheRecordedGenerationWasRemoved()
    {
        string current = SessionSnapshotNames.ResolveCurrent(
            [SessionSnapshotNames.Primary],
            SessionSnapshotNames.Backup);

        Assert.Equal(SessionSnapshotNames.Primary, current);
        Assert.Equal(
            SessionSnapshotNames.Backup,
            SessionSnapshotNames.Next(current));
    }

    [Fact]
    public void ResolveCurrent_UsesTheSnapshotListWhenTheSidecarIsMissing()
    {
        Assert.Equal(
            SessionSnapshotNames.Primary,
            SessionSnapshotNames.ResolveCurrent([SessionSnapshotNames.Primary], null));
        Assert.Equal(
            SessionSnapshotNames.Backup,
            SessionSnapshotNames.ResolveCurrent([SessionSnapshotNames.Backup], null));
        Assert.Equal(
            SessionSnapshotNames.Primary,
            SessionSnapshotNames.ResolveCurrent(
                [SessionSnapshotNames.Primary, SessionSnapshotNames.Backup],
                null));
    }

    [Fact]
    public void ResolveCurrent_KeepsARecordedNameWhenNoSnapshotIsListed()
    {
        Assert.Equal(
            SessionSnapshotNames.Backup,
            SessionSnapshotNames.ResolveCurrent([], SessionSnapshotNames.Backup));
    }

    [Fact]
    public void ResolveCurrent_PrefersThePrimaryWhenNoGenerationExists()
    {
        Assert.Equal(
            SessionSnapshotNames.Primary,
            SessionSnapshotNames.ResolveCurrent([], null));
        Assert.Equal(
            SessionSnapshotNames.Primary,
            SessionSnapshotNames.ResolveCurrent([], "xgrid-slot-2"));
    }

    [Theory]
    [InlineData(SessionSnapshotNames.Primary, SessionSnapshotNames.Backup)]
    [InlineData(SessionSnapshotNames.Backup, SessionSnapshotNames.Primary)]
    public void ResumeCleanupNames_ConsumesBothGenerations(string loaded, string other)
    {
        IReadOnlyList<string> names = SessionSnapshotNames.ResumeCleanupNames(
            loaded,
            [SessionSnapshotNames.Primary, SessionSnapshotNames.Backup]);

        Assert.Equal([loaded, other], names);
    }

    [Fact]
    public void ResumeCleanupNames_ConsumesTheOnlyGeneration()
    {
        IReadOnlyList<string> names = SessionSnapshotNames.ResumeCleanupNames(
            SessionSnapshotNames.Backup,
            [SessionSnapshotNames.Backup]);

        Assert.Equal([SessionSnapshotNames.Backup], names);
    }

    [Fact]
    public void ResumeCleanupNames_RejectsANonSessionName()
    {
        Assert.Empty(SessionSnapshotNames.ResumeCleanupNames(
            "xgrid-slot-1",
            [SessionSnapshotNames.Primary]));
    }

    [Fact]
    public void ResumeCleanupNames_RejectsANullNameList()
    {
        Assert.Throws<ArgumentNullException>(
            () => SessionSnapshotNames.ResumeCleanupNames(SessionSnapshotNames.Primary, null!));
    }

    [Fact]
    public void ResolveCurrent_RejectsANullNameList()
    {
        Assert.Throws<ArgumentNullException>(
            () => SessionSnapshotNames.ResolveCurrent(null!, null));
    }

    [Fact]
    public void SessionGenerations_DoNotAliasTheFourManualSlots()
    {
        for (int slot = 1; slot <= SaveStateRunner.SlotCount; slot++)
        {
            string name = SaveStateRunner.SlotName(slot);
            Assert.NotEqual(SessionSnapshotNames.Primary, name, StringComparer.Ordinal);
            Assert.NotEqual(SessionSnapshotNames.Backup, name, StringComparer.Ordinal);
            Assert.False(SessionSnapshotNames.IsSession(name));
        }
    }
}
