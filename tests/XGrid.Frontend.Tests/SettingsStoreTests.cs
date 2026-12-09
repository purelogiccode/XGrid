using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins settings persistence, repair and corrupt-file recovery.</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-settings-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Load_WhenTheFileIsMissing_ReturnsDefaultsAndMarksFirstRun()
    {
        var store = new SettingsStore(_directory);

        EmulatorSettings settings = store.Load();

        Assert.False(store.ExistedAtLoad);
        Assert.Equal(64, settings.RamMb);
        Assert.Empty(settings.DonationEmail);
        Assert.False(settings.HasDonated);
    }

    [Fact]
    public void Save_LeavesNoTemporaryFileBehind()
    {
        var store = new SettingsStore(_directory);

        store.Save(new EmulatorSettings());

        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPathsAndDonationState()
    {
        var store = new SettingsStore(_directory);
        var settings = new EmulatorSettings
        {
            BiosPath = Path.Combine(_directory, "bios.bin"),
            HddPath = Path.Combine(_directory, "hdd.qcow2"),
            LibraryFolders = { Path.Combine(_directory, "games") },
            DonationEmail = " donor@example.com ",
            HasDonated = true,
            DonationLastCheckedUtc = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc),
            PowerOnAtStartup = true,
            StayOpenAfterPowerOff = false,
            SaveStateOnExit = true,
            ResumeStateOnStart = true,
            AutoSaveStateOnPause = true,
            AutoSaveStateIntervalMinutes = 20,
            Developer = new DeveloperSettings
            {
                GdbEnabled = true,
                GdbPort = 2345,
                GdbStartPaused = true,
                GdbAllowRemote = true,
                SymbolXbePath = Path.Combine(_directory, "app.xbe"),
                SymbolFilePath = Path.Combine(_directory, "app.elf"),
            },
            Audio = new AudioSettings
            {
                Backend = AudioBackends.Wav,
                Device = "test-device",
            },
        };

        store.Save(settings);
        EmulatorSettings loaded = store.Load();

        Assert.True(store.ExistedAtLoad);
        Assert.Equal(settings.BiosPath, loaded.BiosPath);
        Assert.Equal(settings.HddPath, loaded.HddPath);
        Assert.Equal(settings.LibraryFolders, loaded.LibraryFolders);
        Assert.Equal("donor@example.com", loaded.DonationEmail);
        Assert.True(loaded.HasDonated);
        Assert.Equal(settings.DonationLastCheckedUtc, loaded.DonationLastCheckedUtc);
        Assert.True(loaded.PowerOnAtStartup);
        Assert.False(loaded.StayOpenAfterPowerOff);
        Assert.True(loaded.SaveStateOnExit);
        Assert.True(loaded.ResumeStateOnStart);
        Assert.True(loaded.AutoSaveStateOnPause);
        Assert.Equal(20, loaded.AutoSaveStateIntervalMinutes);
        Assert.True(loaded.Developer.GdbEnabled);
        Assert.Equal(2345, loaded.Developer.GdbPort);
        Assert.True(loaded.Developer.GdbStartPaused);
        Assert.True(loaded.Developer.GdbAllowRemote);
        Assert.Equal(Path.Combine(_directory, "app.xbe"), loaded.Developer.SymbolXbePath);
        Assert.Equal(Path.Combine(_directory, "app.elf"), loaded.Developer.SymbolFilePath);
        Assert.Equal(AudioBackends.Wav, loaded.Audio.Backend);
        Assert.Equal("test-device", loaded.Audio.Device);
    }

    [Fact]
    public void Save_ClampsInvalidValuesBeforeWriting()
    {
        var store = new SettingsStore(_directory);
        var settings = new EmulatorSettings
        {
            RamMb = 512,
            Filter = "vhs",
            AutoSaveStateIntervalMinutes = 999,
        };

        store.Save(settings);
        EmulatorSettings loaded = store.Load();

        Assert.Equal(64, loaded.RamMb);
        Assert.Equal("nearest", loaded.Filter);
        Assert.Equal(EmulatorSettings.MaxAutoSaveIntervalMinutes, loaded.AutoSaveStateIntervalMinutes);
    }

    [Fact]
    public void Save_RoundTripsTheMemoryCardSlots()
    {
        var store = new SettingsStore(_directory);
        var settings = new EmulatorSettings();
        settings.MemoryCards[0] = @"C:\cards\player1.img";
        settings.MemoryCards[5] = @"C:\cards\player3.img";

        store.Save(settings);
        EmulatorSettings loaded = store.Load();

        Assert.Equal(@"C:\cards\player1.img", loaded.MemoryCards[0]);
        Assert.Equal(@"C:\cards\player3.img", loaded.MemoryCards[5]);
        Assert.Empty(loaded.MemoryCards[1]);
    }

    [Fact]
    public void Save_KeepsTheExperimental256MbChoice()
    {
        var store = new SettingsStore(_directory);
        var settings = new EmulatorSettings { RamMb = 256 };

        store.Save(settings);
        EmulatorSettings loaded = store.Load();

        Assert.Equal(256, loaded.RamMb);
    }

    [Fact]
    public void Load_WhenJsonIsInvalid_BacksUpTheFileAndReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, "{ this is not json");

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.True(store.ExistedAtLoad);
        Assert.Equal(64, settings.RamMb);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".bak"));
        Assert.NotNull(store.LastLoadProblem);
        Assert.Contains("not valid JSON", store.LastLoadProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesTheCurrentSchemaVersion()
    {
        var store = new SettingsStore(_directory);

        store.Save(new EmulatorSettings());

        string json = File.ReadAllText(store.FilePath);
        Assert.Contains(
            $"\"SchemaVersion\": {EmulatorSettings.CurrentSchemaVersion}",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Load_WhenTheSchemaIsNewer_BacksUpTheFileAndReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(
            path,
            $$"""{"SchemaVersion": {{EmulatorSettings.CurrentSchemaVersion + 1}}, "RamMb": 256}""");

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.Equal(64, settings.RamMb);
        Assert.Equal(EmulatorSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".newer"));
        Assert.Contains("newer schema", store.LastLoadProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_WhenTheSchemaIsMissing_StampsTheCurrentVersion()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            """{"RamMb": 128}""");

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.Equal(128, settings.RamMb);
        Assert.Equal(EmulatorSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Null(store.LastLoadProblem);
    }

    [Fact]
    public void Load_WhenJsonIsNull_ReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "null");

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.Equal(64, settings.RamMb);
        Assert.False(settings.HasDonated);
    }

    [Fact]
    public void Load_NormalizesNullSectionsAndBlankPaths()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            """
            {
              "Input": null,
              "Graphics": null,
              "Audio": null,
              "LibraryFolders": [ "", "  ", "games" ],
              "DonationEmail": "   "
            }
            """);

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.NotNull(settings.Input);
        Assert.NotNull(settings.Graphics);
        Assert.NotNull(settings.Audio);
        Assert.Equal(["games"], settings.LibraryFolders);
        Assert.Empty(settings.DonationEmail);
    }

    [Fact]
    public void Load_WhenCollectionsAreNull_RepairsThem()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            """
            {
              "LibraryFolders": null,
              "TitleOverrides": null
            }
            """);

        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();

        Assert.NotNull(settings.LibraryFolders);
        Assert.Empty(settings.LibraryFolders);
        Assert.NotNull(settings.TitleOverrides);
        Assert.Empty(settings.TitleOverrides);
    }

    [Fact]
    public void Constructor_RejectsABlankDirectory()
    {
        Assert.Throws<ArgumentException>(() => new SettingsStore("   "));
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
