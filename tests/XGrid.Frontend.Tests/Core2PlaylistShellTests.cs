using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia.Threading;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell's fallback for cores without live disc control: Next disc
/// stops the running Core2 process and starts it again with the next playlist
/// image instead of leaving the playlist stuck on disc one.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class Core2PlaylistShellTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-core2-playlist-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public Core2PlaylistShellTests(AvaloniaHeadlessFixture headless)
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
        string coreDirectory = Path.Combine(_directory, "cores");
        CopyFakeCore(coreDirectory);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","dashboard"]}""");

        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = Path.Combine(
            coreDirectory,
            OperatingSystem.IsWindows() ? "XGrid.FakeCore.exe" : "XGrid.FakeCore");
        saved.LibraryHoverPreviews = false;
        saved.ResumeStateOnStart = true;
        saved.SaveStateOnExit = true;
        store.Save(saved);
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void NextDisc_RestartsWithTheNextPlaylistImage_WithoutLiveDiscControl()
    {
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));
        Assert.Equal(2, playlist.DiscCount);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                shell.StartGameCommand.Execute(playlist);
                WaitForDisc(
                    portPath,
                    logPath,
                    discOne,
                    "The fake Core2 did not accept the first playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.True(shell.History.HasActiveSession);
                Assert.Equal("Disc 1 of 2", shell.PlaylistDiscText);
                Assert.True(shell.IsPlaylistRunning);
                Assert.False(shell.HasDiscChange);
                Assert.True(shell.CanAdvanceDisc);
                Assert.Equal(
                    "Restart the core with the next disc from the running playlist",
                    shell.NextDiscHint);

                shell.NextDiscCommand.Execute(null);
                WaitForDisc(
                    portPath,
                    logPath,
                    discTwo,
                    "The shell did not restart Core2 with the second playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.Equal("Disc 2 of 2", shell.PlaylistDiscText);
                Assert.False(shell.HasDiscChange);
                Assert.False(shell.CanAdvanceDisc);
                string log = ReadTextOrDefault(logPath);
                Assert.Contains("fake-core-args:", log, StringComparison.Ordinal);
                Assert.Contains(discTwo, log, StringComparison.Ordinal);
                Assert.DoesNotContain(discOne, log, StringComparison.Ordinal);
                Assert.Equal("Running", shell.StatusText);
                Assert.Contains("Disc 2 of 2", shell.StatusDetail, StringComparison.Ordinal);
                Assert.True(shell.History.HasActiveSession);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                Assert.False(shell.History.HasActiveSession);
                Assert.Single(shell.History.Sessions);
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void NextDisc_InsertsLiveDiscChange_WhenTheManifestListsDiscSwap()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","disc-swap"]}""");
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                shell.StartGameCommand.Execute(playlist);
                WaitForDisc(
                    portPath,
                    logPath,
                    discOne,
                    "The fake Core2 did not accept the first playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.True(shell.HasDiscChange);
                Assert.Equal("Insert the next disc from the running playlist", shell.NextDiscHint);
                Assert.True(shell.CanAdvanceDisc);

                shell.NextDiscCommand.Execute(null);
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-disc-load: " + discTwo,
                    "The shell did not insert the second playlist disc live.");

                Assert.True(shell.IsRunning);
                Assert.Equal("Disc 2 of 2", shell.PlaylistDiscText);
                Assert.Contains("Disc 2 of 2", shell.StatusDetail, StringComparison.Ordinal);
                Assert.False(shell.CanAdvanceDisc);
                string log = ReadTextOrDefault(logPath);
                Assert.Equal(1, CountOccurrences(log, "fake-core-args:"));
                Assert.Contains("fake-core-disc-load: " + discTwo, log, StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-disc-load: " + discOne, log, StringComparison.Ordinal);
                Assert.True(shell.History.HasActiveSession);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void AutomaticNextDiscPrompt_FollowsTheCoreDiscRequest()
    {
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));

        string? previousEvent = Environment.GetEnvironmentVariable("XGRID_FAKE_EVENT_CODE");
        Environment.SetEnvironmentVariable("XGRID_FAKE_EVENT_CODE", "18");
        try
        {
            _headless.Run(() =>
            {
                var shell = new MainWindowViewModel();
                try
                {
                    string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                    string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                    shell.StartGameCommand.Execute(playlist);
                    WaitForDisc(
                        portPath,
                        logPath,
                        discOne,
                        "The fake Core2 did not accept the first playlist disc.");

                    WaitForPrompt(
                        shell,
                        "trilogy (Disc 2).iso",
                        "The shell did not show the next-disc prompt after the core disc request.");
                    Assert.Contains("Next disc", shell.ToastMessage, StringComparison.Ordinal);
                    Assert.True(shell.CanAdvanceDisc);
                    Assert.Equal("Disc 1 of 2", shell.PlaylistDiscText);

                    shell.StopSessionCommand.Execute(null);
                    WaitForStop(shell, "The fake Core2 did not stop.");
                    return true;
                }
                finally
                {
                    shell.Dispose();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("XGRID_FAKE_EVENT_CODE", previousEvent);
        }
    }

    [Fact]
    public void GuestTitleChange_FollowsADashboardLaunchedGame()
    {
        const uint titleId = 0x4D530004u;
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        store.Save(settings);

        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_EVENT_CODE", "19"),
            ("XGRID_FAKE_EVENT_VALUE", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)),
            ("XGRID_FAKE_EVENT_SUBSYSTEM", "core"),
            ("XGRID_FAKE_EVENT_MESSAGE", "Program running: Halo"),
            ("XGRID_FAKE_TITLE_ID", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");

                shell.StartGameCommand.Execute(null);
                WaitForLog(
                    portPath,
                    logPath,
                    "--dashboard none",
                    "The fake Core2 did not receive the dashboard launch arguments.");
                WaitFor(
                    shell,
                    static value => value.IsRunning
                        && value.CurrentGame?.TitleId == titleId
                        && value.History.HasActiveSession,
                    "The shell did not follow the guest title change.");

                Assert.Equal("Halo", shell.CurrentGameTitle);
                Assert.Equal("Halo", shell.StatusDetail);
                Assert.Equal(titleId, shell.CurrentTitleId);
                Assert.Equal("Halo", shell.History.ActiveSessionTitle);
                Assert.True(shell.Library.HasActivePlaySession);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                Assert.False(shell.History.HasActiveSession);
                PlayHistoryItem entry = Assert.Single(shell.History.Sessions);
                Assert.Equal("Halo", entry.Title);
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void DashboardShown_ReturnsTheShellSessionToTheDashboardInPlace()
    {
        const uint titleId = 0x4D530004u;
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        store.Save(settings);

        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_EVENT_CODE", "20"),
            ("XGRID_FAKE_EVENT_VALUE", "0xFFFE0001"),
            ("XGRID_FAKE_EVENT_SUBSYSTEM", "core"),
            ("XGRID_FAKE_EVENT_MESSAGE", "The Xbox dashboard is running"),
            ("XGRID_FAKE_TITLE_ID", "0"));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");
                GameEntry game = shell.Library.Games
                    .Single(item => item.Game.TitleId == titleId)
                    .Game;

                shell.StartGameCommand.Execute(game);
                WaitForLog(
                    portPath,
                    logPath,
                    disc,
                    "The fake Core2 did not receive the game disc.");
                WaitFor(
                    shell,
                    static value => value.IsRunning
                        && !value.HasCurrentGame
                        && !value.History.HasActiveSession
                        && value.History.Sessions.Count == 1
                        && string.Equals(value.StatusDetail, "Xbox dashboard", StringComparison.Ordinal),
                    "The shell did not return its session to the dashboard.");

                Assert.True(shell.IsRunning);
                Assert.False(shell.HasCurrentGame);
                Assert.Equal("Xbox dashboard", shell.StatusDetail);
                Assert.Equal(0u, shell.CurrentTitleId);
                Assert.False(shell.Library.HasActivePlaySession);
                PlayHistoryItem entry = Assert.Single(shell.History.Sessions);
                Assert.Equal("Halo", entry.Title);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                Assert.Single(shell.History.Sessions);
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void GuestTitleChange_AppliesPerTitleRuntimeSettings()
    {
        const uint titleId = 0x4D530004u;
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","dashboard","present-mode-advanced","present-aspect-fit","exclusive-fullscreen","exclusive-fullscreen-live","hdr"]}""");
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        settings.Filter = XemuPresentationFilter.Nearest;
        settings.Input.MouseStick = "off";
        settings.Input.SwapSticks = false;
        settings.TitleOverrides[EmulatorSettings.TitleIdKey(titleId)] = new TitleOverride
        {
            Filter = XemuPresentationFilter.Crt,
            Graphics = new TitleGraphicsOverride
            {
                Brightness = 25,
                Contrast = -10,
                Saturation = 15,
                Gamma = 120,
                IntegerScale = true,
                Overscan = 5,
                CropLeft = 8,
                Anisotropy = 4,
                Fxaa = true,
                Downsample = 2,
                FrameRateLimit = 30,
                FrameSkip = false,
                ShaderPreset = "crt/crt-lottes.slangp",
                ShaderPresetParams = "scanlines=0.5",
                PresentMode = GraphicsSettings.PresentModeImmediate,
                AspectRatio = "16x9",
                Fit = "center",
                FullscreenExclusive = true,
                Hdr = true,
                HdrFormat = GraphicsSettings.HdrFormatScRgb,
                HdrPaperWhiteNits = 300,
                HdrPeakNits = 900,
                HdrToneMap = GraphicsSettings.ToneMapSoft,
            },
            Input = new InputSettings
            {
                MouseStick = "left",
                SwapSticks = true,
            },
        };
        store.Save(settings);

        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_EVENT_CODE", "19"),
            ("XGRID_FAKE_EVENT_VALUE", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)),
            ("XGRID_FAKE_EVENT_SUBSYSTEM", "core"),
            ("XGRID_FAKE_EVENT_MESSAGE", "Program running: Halo"),
            ("XGRID_FAKE_TITLE_ID", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");

                shell.StartGameCommand.Execute(null);
                WaitForLog(
                    portPath,
                    logPath,
                    "--dashboard none",
                    "The fake Core2 did not receive the dashboard launch arguments.");
                WaitFor(
                    shell,
                    static value => value.IsRunning && value.CurrentGame?.TitleId == titleId,
                    "The shell did not follow the guest title change.");
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.hdr=1",
                    "The shell did not apply the title's live picture settings.");

                string log = ReadTextOrDefault(logPath);
                Assert.Contains(
                    "fake-core-display: DISPLAY FILTER "
                    + XemuPresentationFilter.ToCoreValue(XemuPresentationFilter.Crt),
                    log,
                    StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FPS 30", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FRAMESKIP 0", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY COLOR 25 -10 15 120", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY GEOMETRY 1 5", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY CROP 8 0 0 0", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY ASPECT 16x9 center", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-window: WINDOW EXCLUSIVE 1", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY ANISOTROPY 4", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FXAA 1", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY DOWNSAMPLE 2", log, StringComparison.Ordinal);
                Assert.Contains(
                    "fake-core-display: DISPLAY PRESET "
                    + Convert.ToBase64String(Encoding.UTF8.GetBytes("crt/crt-lottes.slangp")),
                    log,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "fake-core-display: DISPLAY PRESET-PARAMS "
                    + Convert.ToBase64String(Encoding.UTF8.GetBytes("scanlines=0.5")),
                    log,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "fake-core-config: CONFIG SET present.mode=immediate",
                    log,
                    StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.hdr-mode=scrg", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.paper-white=300", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.peak-white=900", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.tone-map=soft", log, StringComparison.Ordinal);
                Assert.Equal("left", shell.ActiveSessionInput.MouseStick);
                Assert.True(shell.ActiveSessionInput.SwapSticks);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void DashboardShown_RestoresGlobalRuntimeSettings()
    {
        const uint titleId = 0x4D530004u;
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","dashboard","present-mode-advanced","present-aspect-fit","exclusive-fullscreen","exclusive-fullscreen-live","hdr"]}""");
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        settings.Filter = XemuPresentationFilter.Bilinear;
        settings.Graphics.Brightness = 12;
        settings.Graphics.Contrast = 5;
        settings.Graphics.FrameRateLimit = 60;
        settings.Graphics.FrameSkip = true;
        settings.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
        settings.Graphics.Hdr = false;
        settings.Graphics.AspectRatio = "16x9";
        settings.Graphics.Fit = "center";
        settings.Graphics.FullscreenExclusive = true;
        settings.Input.MouseStick = "off";
        settings.Input.SwapSticks = false;
        settings.TitleOverrides[EmulatorSettings.TitleIdKey(titleId)] = new TitleOverride
        {
            Filter = XemuPresentationFilter.Crt,
            Graphics = new TitleGraphicsOverride
            {
                Brightness = 25,
                FrameRateLimit = 30,
                PresentMode = GraphicsSettings.PresentModeImmediate,
                Hdr = true,
            },
            Input = new InputSettings
            {
                MouseStick = "left",
                SwapSticks = true,
            },
        };
        store.Save(settings);

        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_EVENT_CODE", "20"),
            ("XGRID_FAKE_EVENT_VALUE", "0xFFFE0001"),
            ("XGRID_FAKE_EVENT_SUBSYSTEM", "core"),
            ("XGRID_FAKE_EVENT_MESSAGE", "The Xbox dashboard is running"),
            ("XGRID_FAKE_TITLE_ID", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");
                GameEntry game = shell.Library.Games
                    .Single(item => item.Game.TitleId == titleId)
                    .Game;

                shell.StartGameCommand.Execute(game);
                WaitForLog(
                    portPath,
                    logPath,
                    disc,
                    "The fake Core2 did not receive the game disc.");
                WaitFor(
                    shell,
                    static value => value.IsRunning
                        && !value.HasCurrentGame
                        && string.Equals(value.StatusDetail, "Xbox dashboard", StringComparison.Ordinal),
                    "The shell did not return its session to the dashboard.");
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.tone-map=clip",
                    "The shell did not restore the global picture settings.");

                string log = ReadTextOrDefault(logPath);
                Assert.Contains(
                    "fake-core-display: DISPLAY FILTER "
                    + XemuPresentationFilter.ToCoreValue(XemuPresentationFilter.Bilinear),
                    log,
                    StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FPS 60", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FRAMESKIP 1", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY COLOR 12 5 0 100", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY ASPECT 16x9 center", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-window: WINDOW EXCLUSIVE 1", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.mode=mailbox", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.hdr=0", log, StringComparison.Ordinal);
                Assert.Equal("off", shell.ActiveSessionInput.MouseStick);
                Assert.False(shell.ActiveSessionInput.SwapSticks);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void SavingPerTitleOverride_AppliesLiveAndSurvivesGlobalSaves()
    {
        const uint titleId = 0x4D530004u;
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","present-mode-advanced","present-aspect-fit","hdr"]}""");
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        store.Save(settings);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");
                GameEntry game = shell.Library.Games
                    .Single(item => item.Game.TitleId == titleId)
                    .Game;
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings withOverride = shell.Config.Clone();
                withOverride.TitleOverrides[EmulatorSettings.TitleIdKey(titleId)] = new TitleOverride
                {
                    Filter = XemuPresentationFilter.Crt,
                    Graphics = new TitleGraphicsOverride
                    {
                        Brightness = 25,
                        FrameRateLimit = 30,
                        PresentMode = GraphicsSettings.PresentModeImmediate,
                        AspectRatio = "4x3",
                        Fit = "center",
                    },
                };
                Assert.True(shell.SaveSettings(withOverride));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.mode=immediate",
                    "Saving the per-title override did not apply its live settings.");
                string appliedLog = ReadTextOrDefault(logPath);
                Assert.Contains(
                    "fake-core-display: DISPLAY FILTER "
                    + XemuPresentationFilter.ToCoreValue(XemuPresentationFilter.Crt),
                    appliedLog,
                    StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY FPS 30", appliedLog, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY COLOR 25 0 0 100", appliedLog, StringComparison.Ordinal);
                Assert.Contains("fake-core-display: DISPLAY ASPECT 4x3 center", appliedLog, StringComparison.Ordinal);

                EmulatorSettings globalOnly = shell.Config.Clone();
                globalOnly.Filter = XemuPresentationFilter.Bilinear;
                globalOnly.Graphics.Brightness = 5;
                globalOnly.Graphics.FrameRateLimit = 60;
                globalOnly.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
                globalOnly.Graphics.ShaderPreset = "crt/crt-lottes.slangp";
                globalOnly.Graphics.AspectRatio = "16x9";
                globalOnly.Graphics.Fit = "stretch";
                Assert.True(shell.SaveSettings(globalOnly));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-display: DISPLAY PRESET ",
                    "The global shader preset change was not applied live.");
                string globalLog = ReadTextOrDefault(logPath);
                Assert.DoesNotContain(
                    "fake-core-display: DISPLAY FILTER "
                    + XemuPresentationFilter.ToCoreValue(XemuPresentationFilter.Bilinear),
                    globalLog,
                    StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-display: DISPLAY FPS 60", globalLog, StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-display: DISPLAY COLOR 5 0 0 100", globalLog, StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-display: DISPLAY ASPECT 16x9 stretch", globalLog, StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-config: CONFIG SET present.mode=mailbox", globalLog, StringComparison.Ordinal);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void GuestTitleChange_AppliesPerTitlePatches()
    {
        const uint titleId = 0x4D530004u;
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","guest-memory","dashboard"]}""");
        string patches = Path.Combine(_directory, "patches");
        Directory.CreateDirectory(patches);
        File.WriteAllText(
            Path.Combine(patches, "runtime.json"),
            """
            {
              "titleId": "4D530004",
              "name": "Runtime patch",
              "writes": [
                { "address": "0x00100000", "bytes": "90 90" }
              ]
            }
            """);
        string gamesDirectory = Path.Combine(_directory, "games");
        Directory.CreateDirectory(gamesDirectory);
        string disc = Path.Combine(gamesDirectory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);
        var store = new SettingsStore(_directory);
        EmulatorSettings settings = store.Load();
        settings.LibraryFolders = [gamesDirectory];
        settings.LibraryTitleIds[EmulatorSettings.NormalizeTitleKey(disc)] = titleId;
        settings.ResumeStateOnStart = false;
        settings.SaveStateOnExit = false;
        settings.ApplyPatches = true;
        store.Save(settings);

        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_EVENT_CODE", "19"),
            ("XGRID_FAKE_EVENT_VALUE", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)),
            ("XGRID_FAKE_EVENT_SUBSYSTEM", "core"),
            ("XGRID_FAKE_EVENT_MESSAGE", "Program running: Halo"),
            ("XGRID_FAKE_TITLE_ID", "0x" + titleId.ToString("X8", CultureInfo.InvariantCulture)),
            ("XGRID_FAKE_STATS_TICK", "1"));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                _ = shell.Library.RefreshAsync();
                WaitFor(
                    shell,
                    static value => value.Library.Games.Any(item => item.Game.TitleId == titleId),
                    "The library scan did not load the test title.");

                shell.StartGameCommand.Execute(null);
                WaitForLog(
                    portPath,
                    logPath,
                    "--dashboard none",
                    "The fake Core2 did not receive the dashboard launch arguments.");
                WaitFor(
                    shell,
                    static value => value.IsRunning && value.CurrentGame?.TitleId == titleId,
                    "The shell did not follow the guest title change.");
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-memory: MEMORY WRITE 1048576 kJA=",
                    "The shell did not apply the per-title patch.");
                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains(
                            "Applied per-title patch 'Runtime patch' (1 write(s)).",
                            StringComparison.Ordinal)),
                    "The shell did not report the applied per-title patch.");

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void LivePresentModeAndHdrChange_UsesConfigSet_OnCore2()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","present-mode-advanced","hdr"]}""");
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
                next.Graphics.Hdr = true;
                next.Graphics.HdrFormat = GraphicsSettings.HdrFormatScRgb;
                next.Graphics.HdrPaperWhiteNits = 350;
                next.Graphics.HdrPeakNits = 1200;
                next.Graphics.HdrToneMap = GraphicsSettings.ToneMapSoft;
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.hdr=1",
                    "The shell did not apply the live HDR settings.");
                string log = ReadTextOrDefault(logPath);
                Assert.Contains("fake-core-config: CONFIG SET present.mode=mailbox", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.hdr-mode=scrg", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.paper-white=350", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.peak-white=1200", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-config: CONFIG SET present.tone-map=soft", log, StringComparison.Ordinal);
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains("applies on the next launch", StringComparison.Ordinal));

                EmulatorSettings off = shell.Config.Clone();
                off.Graphics.PresentMode = GraphicsSettings.PresentModeAuto;
                off.Graphics.Hdr = false;
                Assert.True(shell.SaveSettings(off));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.hdr=0",
                    "The shell did not disable live HDR output.");
                string offLog = ReadTextOrDefault(logPath);
                Assert.Contains("fake-core-config: CONFIG SET present.mode=immediate", offLog, StringComparison.Ordinal);
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains("applies on the next launch", StringComparison.Ordinal));

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void LiveVsyncChange_AppliesThroughPresentModeOnCore2()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","present-mode-advanced"]}""");
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings on = shell.Config.Clone();
                on.Graphics.PresentMode = GraphicsSettings.PresentModeAuto;
                on.Graphics.VSync = true;
                Assert.True(shell.SaveSettings(on));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.mode=vsync",
                    "Enabling VSync in auto mode did not update the running core.");

                EmulatorSettings off = shell.Config.Clone();
                off.Graphics.VSync = false;
                Assert.True(shell.SaveSettings(off));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.mode=immediate",
                    "Disabling VSync in auto mode did not update the running core.");
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains("applies on the next launch", StringComparison.Ordinal));

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void LiveFullscreenExclusiveChange_AppliesOnCore2_WhenManifestListsExclusiveFullscreenLive()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","exclusive-fullscreen","exclusive-fullscreen-live"]}""");
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.FullscreenExclusive = true;
                Assert.True(shell.SaveSettings(next));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-window: WINDOW EXCLUSIVE 1",
                    "The shell did not apply the exclusive-fullscreen preference live.");

                EmulatorSettings off = shell.Config.Clone();
                off.Graphics.FullscreenExclusive = false;
                Assert.True(shell.SaveSettings(off));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-window: WINDOW EXCLUSIVE 0",
                    "The shell did not clear the exclusive-fullscreen preference live.");
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains(
                        "Exclusive fullscreen applies on the next launch",
                        StringComparison.Ordinal));

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void FullscreenExclusiveChange_SkipsLiveApply_WithoutLiveFeature()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","exclusive-fullscreen"]}""");
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.FullscreenExclusive = true;
                Assert.True(shell.SaveSettings(next));

                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains(
                            "Exclusive fullscreen applies on the next launch",
                            StringComparison.Ordinal)),
                    "The shell did not report the next-launch exclusive fullscreen change.");
                Assert.DoesNotContain("WINDOW EXCLUSIVE", ReadTextOrDefault(logPath), StringComparison.Ordinal);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void LiveAspectFitChange_AppliesOnCore2_WhenManifestListsPresentAspectFit()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","present-aspect-fit"]}""");
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.AspectRatio = "4x3";
                next.Graphics.Fit = "center";
                Assert.True(shell.SaveSettings(next));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-display: DISPLAY ASPECT 4x3 center",
                    "The shell did not apply the aspect ratio and fit mode live.");

                EmulatorSettings stretched = shell.Config.Clone();
                stretched.Graphics.AspectRatio = "auto";
                stretched.Graphics.Fit = "stretch";
                Assert.True(shell.SaveSettings(stretched));
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-display: DISPLAY ASPECT auto stretch",
                    "The shell did not apply the stretched fit live.");
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains(
                        "aspect ratio and fit mode apply on the next launch",
                        StringComparison.Ordinal));

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void AspectFitChange_SkipsLiveApply_WithoutThePresentAspectFitFeature()
    {
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.AspectRatio = "16x9";
                next.Graphics.Fit = "center";
                Assert.True(shell.SaveSettings(next));

                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains(
                            "aspect ratio and fit mode apply on the next launch",
                            StringComparison.Ordinal)),
                    "The shell did not report the next-launch aspect and fit change.");
                Assert.DoesNotContain("DISPLAY ASPECT", ReadTextOrDefault(logPath), StringComparison.Ordinal);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void PresentModeAndHdrChange_DoesNotSendUnsupportedLiveConfig()
    {
        string disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(disc, [1, 2, 3]);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(disc, resolveTitleId: false));
                shell.StartGameCommand.Execute(game);
                WaitForLog(portPath, logPath, disc, "The fake Core2 did not receive the game disc.");
                WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");

                EmulatorSettings next = shell.Config.Clone();
                next.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
                next.Graphics.Hdr = true;
                Assert.True(shell.SaveSettings(next));

                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains(
                            "HDR output applies on the next launch",
                            StringComparison.Ordinal)),
                    "The shell did not report that HDR needs the next launch.");
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-config: CONFIG SET present.mode=immediate",
                    "The shell did not clamp unsupported live present mode to the VSync-auto mode.");
                string log = ReadTextOrDefault(logPath);
                Assert.DoesNotContain("CONFIG SET present.mode=mailbox", log, StringComparison.Ordinal);
                Assert.DoesNotContain("CONFIG SET present.hdr=1", log, StringComparison.Ordinal);
                Assert.DoesNotContain("CONFIG SET present.hdr-mode", log, StringComparison.Ordinal);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    private static void WaitFor(
        MainWindowViewModel shell,
        Func<MainWindowViewModel, bool> condition,
        string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition(shell))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
    }

    private static void WaitForLog(
        string portPath,
        string logPath,
        string expected,
        string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(ReadTextOrDefault(portPath))
                && ReadTextOrDefault(logPath).Contains(expected, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message + " Log: " + ReadTextOrDefault(logPath));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static void WaitForPrompt(MainWindowViewModel shell, string expected, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (shell.ToastMessage?.Contains(expected, StringComparison.Ordinal) == true)
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message + " Toast: " + (shell.ToastMessage ?? "<none>"));
    }

    private static string ReadTextOrDefault(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static void WaitForDisc(string portPath, string logPath, string disc, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(ReadTextOrDefault(portPath))
                && ReadTextOrDefault(logPath).Contains(disc, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
    }

    private static void WaitForStop(MainWindowViewModel shell, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!shell.IsRunning)
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
    }

    private static void CopyFakeCore(string destination)
    {
        Directory.CreateDirectory(destination);
        string source = Path.GetDirectoryName(FakeCorePath())
            ?? throw new InvalidOperationException("Missing fake core folder.");
        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(destination, name), overwrite: true);
        }
    }

    private static string FakeCorePath()
    {
        string baseDirectory = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var targetFramework = new DirectoryInfo(baseDirectory);
        DirectoryInfo configuration = targetFramework.Parent
            ?? throw new InvalidOperationException("Missing test configuration folder.");
        DirectoryInfo bin = configuration.Parent
            ?? throw new InvalidOperationException("Missing test bin folder.");
        DirectoryInfo project = bin.Parent
            ?? throw new InvalidOperationException("Missing test project folder.");
        DirectoryInfo tests = project.Parent
            ?? throw new InvalidOperationException("Missing tests folder.");
        DirectoryInfo repository = tests.Parent
            ?? throw new InvalidOperationException("Missing repository folder.");
        string fileName = OperatingSystem.IsWindows() ? "XGrid.FakeCore.exe" : "XGrid.FakeCore";
        string path = Path.Combine(
            repository.FullName,
            "tests",
            "XGrid.FakeCore",
            "bin",
            configuration.Name,
            targetFramework.Name,
            fileName);
        Assert.True(File.Exists(path), "The fake core was not built: " + path);
        return path;
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly List<(string Name, string? Value)> _previous = [];

        public EnvironmentScope(params (string Name, string? Value)[] variables)
        {
            foreach ((string name, string? value) in variables)
            {
                _previous.Add((name, Environment.GetEnvironmentVariable(name)));
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in _previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A failed test can leave a killed process briefly holding the folder.
        }
    }
}
