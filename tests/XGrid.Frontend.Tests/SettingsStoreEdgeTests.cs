using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Localization;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the settings path, directory creation and language repair.</summary>
public sealed class SettingsStoreEdgeTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-settings-edge-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void FilePath_IsInsideTheStoreDirectory()
    {
        var store = new SettingsStore(_directory);

        Assert.Equal(Path.Combine(_directory, "settings.json"), store.FilePath);
    }

    [Fact]
    public void Save_CreatesAMissingDirectory()
    {
        var store = new SettingsStore(_directory);

        store.Save(new EmulatorSettings());

        Assert.True(Directory.Exists(_directory));
        Assert.True(File.Exists(store.FilePath));
    }

    [Fact]
    public void Load_RepairsAnUnknownLanguage()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            """{"Language":"zz-ZZ"}""");

        EmulatorSettings settings = new SettingsStore(_directory).Load();

        Assert.Equal(Localizer.SystemLocale, settings.Language);
    }

    [Fact]
    public void Load_RepairsAnOutOfRangeLibraryIconSize()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            """{"LibraryIconSize":9999}""");

        EmulatorSettings settings = new SettingsStore(_directory).Load();

        Assert.Equal(384, settings.LibraryIconSize);
    }

    [Fact]
    public void Load_WhenTheFileIsLocked_UsesDefaultsAndLeavesTheFile()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, """{"RamMb":128}""");

        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var store = new SettingsStore(_directory);
            EmulatorSettings settings = store.Load();

            Assert.Equal(64, settings.RamMb);
            Assert.Contains("could not be read", store.LastLoadProblem, StringComparison.Ordinal);
        }

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Load_IgnoresAStaleTemporaryFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), """{"RamMb":128}""");
        // A crash between the temp write and the replace leaves this behind.
        File.WriteAllText(Path.Combine(_directory, "settings.json.tmp"), """{"RamMb":256}""");

        EmulatorSettings settings = new SettingsStore(_directory).Load();

        Assert.Equal(128, settings.RamMb);
    }

    [Fact]
    public void Save_WhenTheTemporaryPathIsBlocked_LeavesThePreviousFileIntact()
    {
        var store = new SettingsStore(_directory);
        store.Save(new EmulatorSettings { RamMb = 64 });
        string before = File.ReadAllText(store.FilePath);

        // A directory where the temp file belongs makes the write fail before
        // the live file is touched. It stands in for a full disk.
        string temporaryPath = store.FilePath + ".tmp";
        Directory.CreateDirectory(temporaryPath);

        Assert.ThrowsAny<Exception>(() => store.Save(new EmulatorSettings { RamMb = 128 }));

        Assert.Equal(before, File.ReadAllText(store.FilePath));
        Directory.Delete(temporaryPath);
    }

    [Fact]
    public void Save_ReplacesAStaleTemporaryFile()
    {
        var store = new SettingsStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(store.FilePath + ".tmp", "{ truncated");

        store.Save(new EmulatorSettings { RamMb = 128 });

        Assert.False(File.Exists(store.FilePath + ".tmp"));
        Assert.Equal(128, store.Load().RamMb);
    }

    [Fact]
    public void Save_WhenTheTargetIsReadOnly_LeavesThePreviousFileIntact()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Unix rename replaces a read-only file when the directory is
            // writable, so this failure only exists on Windows.
            return;
        }

        var store = new SettingsStore(_directory);
        store.Save(new EmulatorSettings { RamMb = 64 });
        string before = File.ReadAllText(store.FilePath);
        File.SetAttributes(store.FilePath, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsAny<Exception>(() => store.Save(new EmulatorSettings { RamMb = 128 }));

            Assert.Equal(before, File.ReadAllText(store.FilePath));
        }
        finally
        {
            File.SetAttributes(store.FilePath, FileAttributes.Normal);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
