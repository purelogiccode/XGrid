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
