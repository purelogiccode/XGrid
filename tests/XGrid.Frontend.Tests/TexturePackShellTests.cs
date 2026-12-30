using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.TexturePacks;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Game information texture pack section against a real shell:
/// toggles persist in selected.json and unsupported cores refuse changes.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class TexturePackShellTests : IDisposable
{
    private const uint TitleId = 0x4D530004u;
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "xgrid-texture-pack-shell-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public TexturePackShellTests(AvaloniaHeadlessFixture headless)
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
    public void TitleSection_TogglesPackAndDumpStateAndPersistsThem()
    {
        var catalog = new TexturePackCatalog(_directory);
        string pack = Path.Combine(catalog.TitleDirectory(TitleId), "hd-pack");
        Directory.CreateDirectory(pack);
        File.WriteAllBytes(Path.Combine(pack, "0123456789abcdef.png"), []);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            GameEntry game = GameEntry.FromCache(
                "game.iso",
                "Cached Title",
                GameFormat.Iso,
                1024,
                null,
                TitleId);
            var vm = new TitleTexturePacksViewModel(shell, game, "Cached Title");

            Assert.True(vm.SupportsCore);
            TitleTexturePackItem item = Assert.Single(vm.Packs);
            Assert.Equal("hd-pack", item.FolderName);
            Assert.Equal(1, item.TextureCount);
            Assert.False(item.Enabled);
            Assert.False(vm.DumpTextures);
            Assert.Contains("0 enabled", vm.StatusText, StringComparison.Ordinal);

            item.Enabled = true;
            Assert.True(item.Enabled);
            TexturePackScanResult enabled = catalog.ScanTitle(TitleId);
            Assert.Contains("hd-pack", enabled.EnabledFolders);
            Assert.False(enabled.DumpTextures);
            Assert.Contains("1 enabled", vm.StatusText, StringComparison.Ordinal);

            vm.DumpTextures = true;
            Assert.True(vm.DumpTextures);
            TexturePackScanResult dumped = catalog.ScanTitle(TitleId);
            Assert.True(dumped.DumpTextures);
            Assert.Contains(catalog.DumpDirectory(TitleId), vm.DumpStatusText, StringComparison.Ordinal);
            Assert.Contains("Texture dumping is on", vm.DumpStatusText, StringComparison.Ordinal);

            var reopened = new TitleTexturePacksViewModel(shell, game, "Cached Title");
            Assert.True(Assert.Single(reopened.Packs).Enabled);
            Assert.True(reopened.DumpTextures);
            return true;
        });
    }

    [Fact]
    public void TitleSection_RefusesChangesWhenTheCoreLacksTexturePacks()
    {
        var catalog = new TexturePackCatalog(_directory);
        string pack = Path.Combine(catalog.TitleDirectory(TitleId), "hd-pack");
        Directory.CreateDirectory(pack);
        File.WriteAllBytes(Path.Combine(pack, "0123456789abcdef.png"), []);

        string coreDirectory = Path.Combine(_directory, "cores");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        EmulatorSettings settings = new SettingsStore(_directory).Load();
        settings.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        settings.XemuCorePath = core;
        new SettingsStore(_directory).Save(settings);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            GameEntry game = GameEntry.FromCache(
                "game.iso",
                "Cached Title",
                GameFormat.Iso,
                1024,
                null,
                TitleId);
            var vm = new TitleTexturePacksViewModel(shell, game, "Cached Title");

            Assert.False(vm.SupportsCore);
            TitleTexturePackItem item = Assert.Single(vm.Packs);
            Assert.False(item.CanToggle);
            Assert.Contains("does not list texture-packs", vm.StatusText, StringComparison.Ordinal);
            item.Enabled = true;
            Assert.False(item.Enabled);
            vm.DumpTextures = true;
            Assert.False(vm.DumpTextures);
            Assert.Empty(catalog.ScanTitle(TitleId).EnabledFolders);
            Assert.False(catalog.ScanTitle(TitleId).DumpTextures);
            return true;
        });
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _previousDataDirectory);
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
