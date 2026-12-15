using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Steam shortcuts.vdf writer: backup, preservation and refusal rules.</summary>
public sealed class SteamShortcutWriterTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-steam-tests", Guid.NewGuid().ToString("N"));

    private string ShortcutsPath => Path.Combine(_directory, "shortcuts.vdf");

    [Fact]
    public void Write_CreatesFileWithTheShortcutEntry()
    {
        Directory.CreateDirectory(_directory);
        var entry = new SteamShortcutEntry(
            "Halo - Combat Evolved",
            @"C:\Games\XGrid\XGrid.exe",
            @"C:\Games\XGrid",
            "--disc \"E:\\Games\\Halo.iso\" --fullscreen");

        SteamShortcutWriteResult result = SteamShortcutWriter.Write(ShortcutsPath, entry, steamRunning: false);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, SteamShortcutWriter.ReadShortcutCount(ShortcutsPath));
        Assert.False(File.Exists(ShortcutsPath + ".bak"));
        Assert.NotEqual(0u, SteamShortcutWriter.ComputeAppId(entry) & 0x80000000u);
        Assert.Equal(
            SteamShortcutWriter.ComputeAppId(entry),
            SteamShortcutWriter.ComputeAppId(entry));
    }

    [Fact]
    public void Write_BacksUpExistingFileAndPreservesEarlierShortcuts()
    {
        Directory.CreateDirectory(_directory);
        var first = new SteamShortcutEntry("First", @"C:\X\XGrid.exe", @"C:\X", "--disc a.iso");
        var second = new SteamShortcutEntry("Second", @"C:\X\XGrid.exe", @"C:\X", "--disc b.iso");
        Assert.True(SteamShortcutWriter.Write(ShortcutsPath, first, steamRunning: false).Success);
        byte[] original = File.ReadAllBytes(ShortcutsPath);

        SteamShortcutWriteResult result = SteamShortcutWriter.Write(ShortcutsPath, second, steamRunning: false);

        Assert.True(result.Success, result.Message);
        Assert.Equal(2, SteamShortcutWriter.ReadShortcutCount(ShortcutsPath));
        Assert.Equal(ShortcutsPath + ".bak", result.BackupPath);
        Assert.Equal(original, File.ReadAllBytes(ShortcutsPath + ".bak"));
    }

    [Fact]
    public void Write_RefusesWhileSteamIsRunningAndLeavesTheFileUnchanged()
    {
        Directory.CreateDirectory(_directory);
        Assert.True(SteamShortcutWriter.Write(
            ShortcutsPath,
            new SteamShortcutEntry("First", @"C:\X\XGrid.exe", @"C:\X", "--disc a.iso"),
            steamRunning: false).Success);
        byte[] original = File.ReadAllBytes(ShortcutsPath);

        SteamShortcutWriteResult result = SteamShortcutWriter.Write(
            ShortcutsPath,
            new SteamShortcutEntry("Second", @"C:\X\XGrid.exe", @"C:\X", "--disc b.iso"),
            steamRunning: true);

        Assert.False(result.Success);
        Assert.Contains("Steam", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllBytes(ShortcutsPath));
        Assert.False(File.Exists(ShortcutsPath + ".bak"));
    }

    [Fact]
    public void Write_RefusesCorruptVdfWithoutOverwritingIt()
    {
        Directory.CreateDirectory(_directory);
        byte[] corrupt = [0x7F, 0x01, 0x02, 0x03];
        File.WriteAllBytes(ShortcutsPath, corrupt);

        SteamShortcutWriteResult result = SteamShortcutWriter.Write(
            ShortcutsPath,
            new SteamShortcutEntry("Game", @"C:\X\XGrid.exe", @"C:\X", "--disc a.iso"),
            steamRunning: false);

        Assert.False(result.Success);
        Assert.Equal(corrupt, File.ReadAllBytes(ShortcutsPath));
    }

    [Fact]
    public void ManualFallback_QuotesTheExecutableAndGamePath()
    {
        string command = SteamShortcutService.BuildManualLaunchCommand(
            "E:\\Microsoft Xbox\\Halo - Combat Evolved.iso",
            fullscreen: true);

        Assert.Contains("--disc \"E:\\Microsoft Xbox\\Halo - Combat Evolved.iso\" --fullscreen", command, StringComparison.Ordinal);
        Assert.StartsWith("\"", command, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
