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
                "HLE (High Level Emulation Core) 1.4.10 (abc123)",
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
    public void ExplicitCore2Manifest_GatesSettingsAndSanitizesUnsupportedDrafts()
    {
        string coreDirectory = Path.Combine(_directory, "gated-core2");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","diagnostics","screenshots","network-nat"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.RamMb = 256;
        saved.HardFpu = false;
        saved.CpuClock = XemuCpuClock.Stock;
        saved.MediaReadahead = 4;
        saved.Audio.UseDsp = false;
        saved.Audio.Backend = AudioBackends.Wasapi;
        saved.Communicator.Slot = 3;
        saved.Developer.GdbEnabled = true;
        saved.Developer.GdbStartPaused = true;
        saved.Developer.GdbAllowRemote = true;
        saved.Graphics.Renderer = GraphicsSettings.RendererOpenGl;
        saved.Filter = "vhs";
        saved.Audio.Device = "Old primary device";
        saved.Graphics.Hdr = true;
        saved.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
        saved.Graphics.FullscreenExclusive = true;
        saved.Graphics.ShaderRuntimePath = @"C:\shaders\librashader.dll";
        saved.Graphics.PreferredVulkanDevice = "GPU";
        saved.Network.Profile = NetworkSettings.ProfileLan;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.HasCoreRestrictions);
            Assert.Contains(
                "HLE (High Level Emulation Core)",
                settings.CoreSupportNoticeText,
                StringComparison.Ordinal);
            Assert.False(settings.ShowXemuFirmware);
            Assert.False(settings.ShowXemuHdd);
            Assert.False(settings.ShowConsoleProfile);
            Assert.DoesNotContain(
                "HLE (High Level Emulation Core) applies this profile",
                settings.ConsoleProfileHint,
                StringComparison.Ordinal);
            Assert.False(settings.ShowChihiroSettings);
            Assert.False(settings.ShowSaveStateSettings);
            Assert.False(settings.ShowRecordingSettings);
            Assert.False(settings.ShowGuestMemorySettings);
            Assert.False(settings.ShowModSettings);
            Assert.False(settings.ShowAudioDspSettings);
            Assert.False(settings.ShowVoiceWorkerSettings);
            Assert.False(settings.ShowHdrSettings);
            Assert.False(settings.ShowFrameRateLimitSettings);
            Assert.False(settings.ShowFrameSkipSettings);
            Assert.False(settings.ShowExclusiveFullscreenSettings);
            Assert.False(settings.ShowDiagnosticsOverlaySettings);
            Assert.False(settings.ShowStatsOverlaySettings);
            Assert.False(settings.ShowOverlayStyleSettings);
            Assert.False(settings.ShowVulkanDeviceSettings);
            Assert.False(settings.ShowShaderRuntimeSettings);
            Assert.False(settings.ShowSoftFpuSettings);
            Assert.False(settings.ShowCpuClockSettings);
            Assert.Equal(XemuCpuClock.Off, settings.SelectedCpuClock?.Key);
            Assert.False(settings.ShowNetworkLanSettings);
            Assert.False(settings.ShowNatForwardSettings);
            Assert.False(settings.ShowDeveloperSettings);
            Assert.False(settings.ShowMediaReadaheadSettings);
            Assert.Equal(EmulatorSettings.DefaultMediaReadahead, settings.MediaReadahead);

            Assert.Equal([64, 128], settings.RamOptions.ToArray());
            Assert.Equal(128, settings.RamMb);
            Assert.True(settings.HardFpu);
            Assert.True(settings.UseDsp);
            Assert.False(settings.GdbEnabled);
            Assert.False(settings.GdbStartPaused);
            Assert.False(settings.GdbAllowRemote);
            Assert.Equal(
                [CommunicatorSettings.DetachedSlot.ToString(System.Globalization.CultureInfo.InvariantCulture), "0"],
                settings.CommunicatorSlotOptions.Select(option => option.Key).ToArray());
            Assert.Equal(
                CommunicatorSettings.DetachedSlot.ToString(System.Globalization.CultureInfo.InvariantCulture),
                settings.SelectedCommunicatorSlot?.Key);
            Assert.False(settings.GraphicsHdr);
            Assert.False(settings.FullscreenExclusive);
            Assert.Equal(GraphicsSettings.PresentModeAuto, settings.SelectedPresentMode?.Key);
            Assert.Equal(XemuPresentationFilter.Nearest, settings.SelectedFilter?.Key);
            Assert.Equal(NetworkSettings.ProfileDefault, settings.SelectedNetworkProfile?.Key);
            Assert.Equal(string.Empty, settings.ShaderRuntimePath);
            Assert.Equal(string.Empty, settings.PreferredVulkanDevice);
            Assert.Equal(AudioBackends.Auto, settings.SelectedAudioBackend?.Key);
            Assert.DoesNotContain(
                settings.AudioBackendOptions,
                option => string.Equals(option.Key, AudioBackends.Wav, StringComparison.Ordinal));
            Assert.Equal(
                XemuPresentationFilter.Core2Supported,
                settings.FilterOptions.Select(option => option.Key).ToArray());
            Assert.Equal(
                [GraphicsSettings.PresentModeAuto, GraphicsSettings.PresentModeVsync],
                settings.PresentModeOptions.Select(option => option.Key).ToArray());
            Assert.Equal(
                [NetworkSettings.ProfileDefault, NetworkSettings.ProfileInsignia],
                settings.NetworkProfileOptions.Select(option => option.Key).ToArray());

            Assert.Contains(
                "HLE (High Level Emulation Core) 1.4.10 (abc123)",
                shell.ConfiguredCoreSummary,
                StringComparison.Ordinal);
            Assert.Equal(Path.GetFullPath(core), shell.ConfiguredCorePathText);
            Assert.Contains("playback", shell.ConfiguredCoreFeatures, StringComparison.Ordinal);
            Assert.Equal("No active core session.", shell.ActiveCoreSummary);
            Assert.Equal(shell.ConfiguredCoreSummary, shell.About.ConfiguredCoreLine);
            Assert.Contains(
                "Configured core: HLE (High Level Emulation Core) 1.4.10 (abc123)",
                shell.BuildDiagnosticsExport(),
                StringComparison.Ordinal);
            Assert.Contains(
                "Configured core features: playback, present, input",
                shell.BuildDiagnosticsExport(),
                StringComparison.Ordinal);
            Assert.False(shell.SupportsMemoryUnits);
            Assert.Null(shell.CoreMemoryCards);
            Assert.True(shell.MemoryCards.IsUnsupported);
            shell.MemoryCards.OnNavigatedTo();
            Assert.False(shell.MemoryCards.CanAttach);
            Assert.False(shell.MemoryCards.CanEject);
            Assert.False(shell.MemoryCards.CanEdit);
            Assert.Equal(
                "Memory units are not supported by the selected core.",
                shell.MemoryCards.BrowserStatus);

            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(128, reloaded.RamMb);
            Assert.True(reloaded.HardFpu);
            Assert.Equal(XemuCpuClock.Off, reloaded.CpuClock);
            Assert.Equal(EmulatorSettings.DefaultMediaReadahead, reloaded.MediaReadahead);
            Assert.True(reloaded.Audio.UseDsp);
            Assert.Equal(GraphicsSettings.PresentModeAuto, reloaded.Graphics.PresentMode);
            Assert.Equal(XemuPresentationFilter.Nearest, reloaded.Filter);
            Assert.Equal(NetworkSettings.ProfileDefault, reloaded.Network.Profile);
            Assert.Equal(string.Empty, reloaded.Graphics.ShaderRuntimePath);
            Assert.Equal(string.Empty, reloaded.Graphics.PreferredVulkanDevice);
            Assert.Equal(string.Empty, reloaded.Audio.Device);
            Assert.Equal(CommunicatorSettings.DetachedSlot, reloaded.Communicator.Slot);
            Assert.False(reloaded.Developer.GdbEnabled);
            Assert.False(reloaded.Developer.GdbStartPaused);
            Assert.False(reloaded.Developer.GdbAllowRemote);
            Assert.False(reloaded.Graphics.Hdr);
            Assert.False(reloaded.Graphics.FullscreenExclusive);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithCpuClock_KeepsTheClockCap()
    {
        string coreDirectory = Path.Combine(_directory, "core2-cpu-clock");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","cpu-clock"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.CpuClock = XemuCpuClock.Boost;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowCpuClockSettings);
            Assert.Equal(XemuCpuClock.Boost, settings.SelectedCpuClock?.Key);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(XemuCpuClock.Boost, reloaded.CpuClock);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithMediaReadahead_KeepsTheSetting()
    {
        string coreDirectory = Path.Combine(_directory, "core2-media-readahead");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","media-readahead"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.MediaReadahead = 4;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowMediaReadaheadSettings);
            Assert.Equal(4, settings.MediaReadahead);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(4, reloaded.MediaReadahead);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithVulkanDevice_KeepsThePreferredDevice()
    {
        string coreDirectory = Path.Combine(_directory, "core2-vulkan-device");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","vulkan-device","console-profile"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.PreferredVulkanDevice = "AMD Radeon RX 7900 XTX";
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowVulkanDeviceSettings);
            Assert.True(settings.ShowConsoleProfile);
            Assert.Contains(
                "HLE (High Level Emulation Core) applies this profile",
                settings.ConsoleProfileHint,
                StringComparison.Ordinal);
            Assert.False(settings.ShowShaderRuntimeSettings);
            Assert.Equal("AMD Radeon RX 7900 XTX", settings.PreferredVulkanDevice);

            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal("AMD Radeon RX 7900 XTX", reloaded.Graphics.PreferredVulkanDevice);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithShaderRuntime_KeepsTheShaderRuntimePath()
    {
        string coreDirectory = Path.Combine(_directory, "core2-shader-runtime");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","shader-runtime"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.ShaderRuntimePath = @"C:\shaders\librashader.dll";
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowShaderRuntimeSettings);
            Assert.Equal(@"C:\shaders\librashader.dll", settings.ShaderRuntimePath);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(@"C:\shaders\librashader.dll", reloaded.Graphics.ShaderRuntimePath);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithAudioWav_OffersWavCapture()
    {
        string coreDirectory = Path.Combine(_directory, "core2-audio-wav");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","audio-wav","audio-voice-workers"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Audio.Backend = AudioBackends.Wav;
        saved.Audio.VoiceWorkers = 4;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.Contains(
                settings.AudioBackendOptions,
                option => string.Equals(option.Key, AudioBackends.Wav, StringComparison.Ordinal));
            Assert.Equal(AudioBackends.Wav, settings.SelectedAudioBackend?.Key);
            Assert.True(settings.ShowVoiceWorkerSettings);
            Assert.Equal(4, settings.VoiceWorkers);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(AudioBackends.Wav, reloaded.Audio.Backend);
            Assert.Equal(4, reloaded.Audio.VoiceWorkers);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithAudioDevice_OffersSdlDeviceText()
    {
        string coreDirectory = Path.Combine(_directory, "core2-audio-device");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","audio-device"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Audio.Backend = AudioBackends.Sdl;
        saved.Audio.Device = "Speakers (USB Audio)";
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowAudioDeviceText);
            Assert.False(settings.ShowAudioDeviceHint);
            Assert.Contains("SDL", settings.AudioDeviceHint, StringComparison.Ordinal);
            Assert.Equal("Speakers (USB Audio)", settings.AudioDevice);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(AudioBackends.Sdl, reloaded.Audio.Backend);
            Assert.Equal("Speakers (USB Audio)", reloaded.Audio.Device);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithUdpLan_OffersLanProfileWithoutPcapField()
    {
        string coreDirectory = Path.Combine(_directory, "core2-lan-udp");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","network-nat","network-lan-udp"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Network.Profile = NetworkSettings.ProfileLan;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.Contains(
                settings.NetworkProfileOptions,
                option => string.Equals(option.Key, NetworkSettings.ProfileLan, StringComparison.Ordinal)
                          && option.Label.Contains("UDP", StringComparison.Ordinal));
            Assert.Equal(NetworkSettings.ProfileLan, settings.SelectedNetworkProfile?.Key);
            Assert.False(settings.ShowNetworkLanSettings);

            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(NetworkSettings.ProfileLan, reloaded.Network.Profile);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithAdvancedPresentModes_KeepsPresentMode()
    {
        string coreDirectory = Path.Combine(_directory, "core2-present-modes");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","present-mode-advanced"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.PresentMode = GraphicsSettings.PresentModeMailbox;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.Equal(
                [
                    GraphicsSettings.PresentModeAuto,
                    GraphicsSettings.PresentModeVsync,
                    GraphicsSettings.PresentModeMailbox,
                    GraphicsSettings.PresentModeImmediate,
                    GraphicsSettings.PresentModeVrr,
                ],
                settings.PresentModeOptions.Select(option => option.Key).ToArray());
            Assert.Equal(GraphicsSettings.PresentModeMailbox, settings.SelectedPresentMode?.Key);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal(GraphicsSettings.PresentModeMailbox, reloaded.Graphics.PresentMode);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithHdr_KeepsHdrSettings()
    {
        string coreDirectory = Path.Combine(_directory, "core2-hdr");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","hdr"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.Hdr = true;
        saved.Graphics.HdrFormat = GraphicsSettings.HdrFormatScRgb;
        saved.Graphics.HdrPaperWhiteNits = 300;
        saved.Graphics.HdrPeakNits = 1500;
        saved.Graphics.HdrToneMap = GraphicsSettings.ToneMapSoft;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowHdrSettings);
            Assert.True(settings.GraphicsHdr);
            Assert.Equal(GraphicsSettings.HdrFormatScRgb, settings.SelectedHdrFormat?.Key);
            Assert.Equal("300", settings.SelectedHdrPaperWhite?.Key);
            Assert.Equal("1500", settings.SelectedHdrPeak?.Key);
            Assert.Equal(GraphicsSettings.ToneMapSoft, settings.SelectedHdrToneMap?.Key);

            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.True(reloaded.Graphics.Hdr);
            Assert.Equal(GraphicsSettings.HdrFormatScRgb, reloaded.Graphics.HdrFormat);
            Assert.Equal(300, reloaded.Graphics.HdrPaperWhiteNits);
            Assert.Equal(1500, reloaded.Graphics.HdrPeakNits);
            Assert.Equal(GraphicsSettings.ToneMapSoft, reloaded.Graphics.HdrToneMap);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithExclusiveFullscreen_KeepsExclusiveFullscreen()
    {
        string coreDirectory = Path.Combine(_directory, "core2-exclusive-fullscreen");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","exclusive-fullscreen"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Graphics.FullscreenOnStartup = true;
        saved.Graphics.FullscreenExclusive = true;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowExclusiveFullscreenSettings);
            Assert.True(settings.FullscreenExclusive);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.True(reloaded.Graphics.FullscreenOnStartup);
            Assert.True(reloaded.Graphics.FullscreenExclusive);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2ManifestWithPortForward_ShowsNatForwardSettings()
    {
        string coreDirectory = Path.Combine(_directory, "core2-port-forward");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","network-nat","network-port-forward"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Network.NatForwardPorts = "3074:3074:udp; 80:8080:tcp";
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowNatForwardSettings);
            Assert.Equal("3074:3074:udp; 80:8080:tcp", settings.NatForwardPorts);
            settings.SaveCommand.Execute(null);
            EmulatorSettings reloaded = new SettingsStore(_directory).Load();
            Assert.Equal("3074:3074:udp; 80:8080:tcp", reloaded.Network.NatForwardPorts);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2Manifest_UsesTheFolderBackedHardDrivePage()
    {
        string coreDirectory = Path.Combine(_directory, "core2-hdd");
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
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();

            Assert.True(shell.IsSecondaryCore);
            Assert.False(shell.SupportsXemuHdd);
            Assert.True(shell.Hdd.IsSecondaryCoreFolder);
            Assert.False(shell.Hdd.IsImageMode);
            Assert.False(shell.Hdd.CanChooseImage);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(_directory, "xemu", "hdd")),
                Path.GetFullPath(shell.Hdd.Core2FolderPath));

            shell.Hdd.OnNavigatedTo();
            Assert.False(shell.Hdd.CanChooseImage);
            Assert.False(shell.Hdd.HasImage);
            Assert.Equal(shell.Hdd.Core2FolderPath, shell.Hdd.ImagePath);
            Assert.Equal("E:\\", shell.Hdd.CurrentPath);
            Assert.Equal("This folder is empty.", shell.Hdd.BrowserStatus);
            Assert.Equal(2, shell.Hdd.Core2Roots.Count);
            Assert.NotEmpty(shell.Hdd.Core2PageDescription);
            Assert.NotEmpty(shell.Hdd.Core2FolderSummary);
            return true;
        });
    }

    [Fact]
    public void SettingsClearCache_IncludesCore2HleCacheFiles()
    {
        string cacheFile = Path.Combine(_directory, "xemu", "hle", "hle_spirv", "4d530002.pack");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        File.WriteAllBytes(cacheFile, new byte[512]);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.Contains("1 files", settings.ShaderCacheText, StringComparison.Ordinal);
            settings.ClearShaderCacheCommand.Execute(null);
            Assert.False(File.Exists(cacheFile));
            Assert.Equal("No shader cache.", settings.ShaderCacheText);
            return true;
        });
    }

    [Fact]
    public void ExplicitCore2RecordingManifest_OffersMjpegRecordingSettings()
    {
        string coreDirectory = Path.Combine(_directory, "core2-recording");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","recording"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.Recording.Encoder = RecordingEncoders.Nvenc;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.True(settings.ShowRecordingSettings);
            KeyedOption encoder = Assert.Single(settings.RecordingEncoderOptions);
            Assert.Equal(RecordingEncoders.Auto, encoder.Key);
            Assert.Equal("MJPEG AVI (HLE)", encoder.Label);
            Assert.Equal(RecordingEncoders.Auto, settings.SelectedRecordingEncoder?.Key);
            Assert.Equal("Video encoder", settings.RecordingEncoderHeading);
            Assert.Contains("MJPEG AVI", settings.RecordingEncoderHint, StringComparison.Ordinal);
            Assert.Contains("MJPEG AVI", settings.RecordingFormatHint, StringComparison.Ordinal);
            return true;
        });
    }

    [Fact]
    public void ExplicitPrimaryManifest_KeepsPrimarySettingsAvailable()
    {
        string coreDirectory = Path.Combine(_directory, "primary-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xgrid","version":"0.8.139","renderers":["OPENGL","VULKAN","NULL"],"audioDrivers":["dsound","wasapi","none","wav"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        store.Save(saved);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;

            Assert.False(settings.HasCoreRestrictions);
            Assert.Equal(string.Empty, settings.CoreSupportNoticeText);
            Assert.True(settings.ShowXemuFirmware);
            Assert.True(settings.ShowXemuHdd);
            Assert.True(settings.ShowConsoleProfile);
            Assert.Contains("updates the profile in place", settings.ConsoleProfileHint, StringComparison.Ordinal);
            Assert.True(settings.ShowChihiroSettings);
            Assert.True(settings.ShowSaveStateSettings);
            Assert.True(settings.ShowRecordingSettings);
            Assert.Equal("Hardware encoder", settings.RecordingEncoderHeading);
            Assert.Equal(
                RecordingEncoders.All.Count,
                settings.RecordingEncoderOptions.Count);
            Assert.True(settings.ShowGuestMemorySettings);
            Assert.True(settings.ShowHdrSettings);
            Assert.True(settings.ShowNetworkLanSettings);
            Assert.True(settings.ShowDeveloperSettings);
            Assert.True(shell.SupportsMemoryUnits);
            Assert.False(shell.MemoryCards.IsUnsupported);
            Assert.True(shell.MemoryCards.CanAttach);
            Assert.False(shell.MemoryCards.CanEject);
            Assert.False(shell.MemoryCards.CanEdit);
            Assert.False(shell.IsSecondaryCore);
            Assert.True(shell.SupportsXemuHdd);
            Assert.True(shell.Hdd.IsImageMode);
            Assert.False(shell.Hdd.IsSecondaryCoreFolder);
            Assert.Equal([64, 128, 256], settings.RamOptions.ToArray());
            Assert.Contains(
                settings.NetworkProfileOptions,
                option => string.Equals(option.Key, NetworkSettings.ProfileLan, StringComparison.Ordinal));
            Assert.Contains(
                settings.FilterOptions,
                option => string.Equals(option.Key, XemuPresentationFilter.Cas, StringComparison.Ordinal));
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
