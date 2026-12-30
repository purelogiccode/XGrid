using System;
using System.IO;
using System.Linq;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Settings core selector, its availability diagnostics and the
/// Library context-menu core override against a real shell construction.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class CoreSelectionShellTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-core-selection-shell-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public CoreSelectionShellTests(AvaloniaHeadlessFixture headless)
    {
        _headless = headless;
        AppDiagnostics.Initialize(new DiagnosticsOptions
        {
            LogDirectory = Path.Combine(Path.GetTempPath(), "xgrid-frontend-tests-logs"),
            BugReportsEnabled = false,
            StatisticsEnabled = false,
            UpdateChecksEnabled = false,
        });
        _previousDataDirectory = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        Directory.CreateDirectory(_directory);
        new SettingsStore(_directory).Save(new EmulatorSettings { LibraryHoverPreviews = false });
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void ExplicitXBasedCore_RestrictsRenderersAndReportsManifestDetails()
    {
        string coreDirectory = Path.Combine(_directory, "cores");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.Renderer = GraphicsSettings.RendererAuto;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.Equal(EmulatorSettings.CoreSelectionExplicit, settings.SelectedCoreSelection?.Key);
            Assert.True(settings.IsExplicitCoreSelection);
            Assert.Contains(
                "Secondary core (xbased) 1.4.10 (abc123)",
                settings.CoreAvailabilityText,
                StringComparison.Ordinal);
            Assert.Contains(
                Path.GetFullPath(core),
                settings.CoreAvailabilityText,
                StringComparison.Ordinal);
            Assert.Equal(
                [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan],
                settings.RendererOptions.Select(option => option.Key).ToArray());
            return true;
        });
    }

    [Fact]
    public void MissingExplicitCore_ReportsTheMissingPath()
    {
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = Path.Combine(_directory, "missing", "XGridCore.exe");
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();

            Assert.Equal(
                "The explicit core binary was not found. Choose an existing path in Settings.",
                shell.Settings.CoreAvailabilityText);
            Assert.True(shell.Settings.IsExplicitCoreSelection);
            return true;
        });
    }

    [Fact]
    public void SettingsSave_PersistsTheSelectedCore()
    {
        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;
            settings.SelectedCoreSelection = settings.CoreSelectionOptions.Single(option =>
                string.Equals(
                    option.Key,
                    EmulatorSettings.CoreSelectionSecondary,
                    StringComparison.Ordinal));
            settings.SaveCommand.Execute(null);

            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(EmulatorSettings.CoreSelectionSecondary, reloaded.CoreSelection);
            return true;
        });
    }

    [Fact]
    public void ContextMenuCoreOverride_SavesImmediatelyAndPreservesOtherSettings()
    {
        string image = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(image, [0]);
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(
            image,
            resolveTitleId: true,
            identity: new GameIdentity(0x4D530002u, 1, 0, 0, 0)));
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.TitleOverrides["title:4D530002"] = new TitleOverride { RamMb = 128 };
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            using var covers = new CoverArtCache();
            var item = new GameListItem(game, _ => { }, _ => { }, covers);
            shell.Library.SelectedGame = item;

            Assert.Null(shell.Library.GetSelectedCoreOverride());
            shell.Library.SetGameCoreOverrideCommand.Execute(CoreCapabilities.CoreXBased);

            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            TitleOverride row = reloaded.TitleOverrides["title:4D530002"];
            Assert.Equal(CoreCapabilities.CoreXBased, row.Core);
            Assert.Equal(128, row.RamMb);
            Assert.Equal(CoreCapabilities.CoreXBased, shell.Library.GetSelectedCoreOverride());

            shell.Library.SetGameCoreOverrideCommand.Execute(string.Empty);
            reloaded = new SettingsStore(_directory).Load();
            row = reloaded.TitleOverrides["title:4D530002"];
            Assert.Null(row.Core);
            Assert.Equal(128, row.RamMb);
            Assert.Null(shell.Library.GetSelectedCoreOverride());

            shell.Library.SetGameCoreOverrideCommand.Execute(CoreCapabilities.CoreXGrid);
            reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(CoreCapabilities.CoreXGrid, reloaded.TitleOverrides["title:4D530002"].Core);
            return true;
        });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _previousDataDirectory);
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
