using System;
using System.IO;
using System.Linq;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell-side capability view over xgrid-core.json. Unknown and
/// primary builds keep full compatibility; Core2 advertises only its manifest
/// features and the shell hides every primary-only control.
/// </summary>
public sealed class CoreFeatureSetTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "xgrid-core-features-" + Guid.NewGuid().ToString("N"));

    public CoreFeatureSetTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void UnknownAndPrimaryManifestsKeepTheFullFeatureSet()
    {
        CoreFeatureSet unknown = CoreFeatureSet.Unknown;
        CoreFeatureSet primary = CoreFeatureSet.For(Read("""{"core":"xgrid","version":"0.8.139"}"""));

        foreach (CoreFeatureSet features in new[] { unknown, primary })
        {
            Assert.False(features.IsSecondaryCore);
            Assert.True(features.SupportsXemuFirmware);
            Assert.True(features.SupportsXemuHdd);
            Assert.True(features.SupportsSaveStates);
            Assert.True(features.SupportsRecording);
            Assert.True(features.SupportsGuestMemory);
            Assert.True(features.SupportsMods);
            Assert.True(features.SupportsTrainers);
            Assert.True(features.SupportsTexturePacks);
            Assert.True(features.SupportsHdr);
            Assert.True(features.SupportsExclusiveFullscreen);
            Assert.True(features.SupportsFrameRateLimit);
            Assert.True(features.SupportsOverlayDiagnostics);
            Assert.True(features.SupportsShaderRuntime);
            Assert.True(features.SupportsAudioReopen);
            Assert.True(features.SupportsAudioVolume);
            Assert.True(features.SupportsPresentAspectFit);
            Assert.True(features.SupportsExclusiveFullscreenLive);
            Assert.True(features.SupportsNetworkLan);
            Assert.True(features.SupportsNetworkLanUdp);
            Assert.True(features.SupportsSystemLinkTunnel);
            Assert.True(features.SupportsSoftFpu);
            Assert.True(features.SupportsCpuClock);
            Assert.True(features.SupportsMediaReadahead);
            Assert.True(features.SupportsRam256);
            Assert.True(features.SupportsDiscSwap);
            Assert.True(features.SupportsDashboard);
            Assert.True(features.SupportsMemoryUnits);
            Assert.True(features.SupportsConsoleProfile);
            Assert.True(features.SupportsHeadless);
            Assert.Equal(
                XemuPresentationFilter.All.Select(item => item.Key).ToArray(),
                features.SupportedPresentationFilters().ToArray());
        }
    }

    [Fact]
    public void Core2ManifestOnlyAdvertisesListedFeatures()
    {
        CoreCapabilities capabilities = Read(
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","stats","diagnostics","screenshots","network-nat"]}""");
        CoreFeatureSet features = CoreFeatureSet.For(capabilities);

        Assert.True(features.IsSecondaryCore);
        Assert.True(features.Has(CoreFeature.Playback));
        Assert.True(features.SupportsPlayback);
        Assert.True(features.Has(CoreFeature.Input));
        Assert.True(features.Has(CoreFeature.Diagnostics));
        Assert.True(features.Has(CoreFeature.Screenshots));
        Assert.False(features.SupportsMediaService);
        Assert.False(features.Has(CoreFeature.SaveStates));
        Assert.False(features.SupportsXemuFirmware);
        Assert.False(features.SupportsXemuHdd);
        Assert.False(features.SupportsChihiro);
        Assert.False(features.SupportsSaveStates);
        Assert.False(features.SupportsGuestMemory);
        Assert.False(features.SupportsMods);
        Assert.False(features.SupportsTrainers);
        Assert.False(features.SupportsTexturePacks);
        Assert.False(features.SupportsRecording);
        Assert.False(features.SupportsInputRecording);
        Assert.False(features.SupportsTas);
        Assert.False(features.SupportsFrameHash);
        Assert.False(features.SupportsHdr);
        Assert.False(features.SupportsExclusiveFullscreen);
        Assert.False(features.SupportsExclusiveFullscreenLive);
        Assert.False(features.SupportsFrameRateLimit);
        Assert.False(features.SupportsFrameSkip);
        Assert.False(features.SupportsOverlayDiagnostics);
        Assert.False(features.SupportsOverlayStats);
        Assert.False(features.SupportsOverlayInput);
        Assert.False(features.SupportsOverlayStyle);
        Assert.False(features.SupportsAdvancedPresentModes);
        Assert.False(features.SupportsPresentAspectFit);
        Assert.False(features.SupportsShaderRuntime);
        Assert.False(features.SupportsVulkanDevice);
        Assert.False(features.SupportsAudioWav);
        Assert.False(features.SupportsAudioReopen);
        Assert.False(features.SupportsAudioVolume);
        Assert.False(features.SupportsSoftFpu);
        Assert.False(features.SupportsCpuClock);
        Assert.False(features.SupportsNetworkLan);
        Assert.False(features.SupportsNetworkLanUdp);
        Assert.False(features.SupportsNetworkPortForward);
        Assert.False(features.SupportsSystemLinkTunnel);
        Assert.True(features.SupportsNetworkInsignia);
        Assert.False(features.SupportsMediaReadahead);
        Assert.False(features.SupportsRam256);
        Assert.False(features.SupportsDiscSwap);
        Assert.False(features.SupportsDashboard);
        Assert.False(features.SupportsMemoryUnits);
        Assert.False(features.SupportsConsoleProfile);
        Assert.False(features.SupportsHeadless);
        Assert.Equal(
            XemuPresentationFilter.Core2Supported,
            features.SupportedPresentationFilters());
    }

    [Fact]
    public void Core2ManifestWithAddedFeaturesUnlocksThem()
    {
        CoreCapabilities capabilities = Read(
            """{"core":"xbased","version":"1.4.10","features":["save-states","disc-swap","dashboard","memory-units","guest-memory","cheats","mods","trainers","texture-packs","recording","input-recording","tas","frame-hash","hdr","exclusive-fullscreen","exclusive-fullscreen-live","present-mode-advanced","present-aspect-fit","frame-rate-limit","frame-skip","network-lan","network-lan-udp","network-port-forward","network-system-link","audio-wav","audio-voice-workers","audio-device","audio-reopen","audio-volume","ram-256","cpu-clock","media-readahead","shader-runtime","vulkan-device","media","overlay-diagnostics","overlay-stats","overlay-input","overlay-style","console-profile","headless"]}""");
        CoreFeatureSet features = CoreFeatureSet.For(capabilities);

        Assert.True(features.SupportsRecording);
        Assert.True(features.SupportsInputRecording);
        Assert.True(features.SupportsTas);
        Assert.True(features.SupportsFrameHash);
        Assert.True(features.SupportsMediaService);
        Assert.True(features.SupportsOverlayDiagnostics);
        Assert.True(features.SupportsOverlayStats);
        Assert.True(features.SupportsOverlayInput);
        Assert.True(features.SupportsOverlayStyle);
        Assert.True(features.SupportsSaveStates);
        Assert.True(features.SupportsGuestMemory);
        Assert.True(features.SupportsCheats);
        Assert.True(features.SupportsMods);
        Assert.True(features.SupportsTrainers);
        Assert.True(features.SupportsTexturePacks);
        Assert.True(features.SupportsHdr);
        Assert.True(features.SupportsExclusiveFullscreen);
        Assert.True(features.SupportsExclusiveFullscreenLive);
        Assert.True(features.SupportsAdvancedPresentModes);
        Assert.True(features.SupportsPresentAspectFit);
        Assert.True(features.SupportsFrameRateLimit);
        Assert.True(features.SupportsFrameSkip);
        Assert.True(features.SupportsNetworkLan);
        Assert.True(features.SupportsNetworkLanUdp);
        Assert.True(features.SupportsNetworkPortForward);
        Assert.True(features.SupportsSystemLinkTunnel);
        Assert.True(features.SupportsAudioWav);
        Assert.True(features.SupportsAudioVoiceWorkers);
        Assert.True(features.SupportsAudioDevice);
        Assert.True(features.SupportsAudioReopen);
        Assert.True(features.SupportsAudioVolume);
        Assert.True(features.SupportsRam256);
        Assert.True(features.SupportsCpuClock);
        Assert.True(features.SupportsMediaReadahead);
        Assert.True(features.SupportsShaderRuntime);
        Assert.True(features.SupportsVulkanDevice);
        Assert.True(features.SupportsDiscSwap);
        Assert.True(features.SupportsDashboard);
        Assert.True(features.SupportsMemoryUnits);
        Assert.True(features.SupportsConsoleProfile);
        Assert.True(features.SupportsHeadless);
    }

    [Fact]
    public void RecordingAvailabilityRequiresTheRunningManifestFeature()
    {
        CoreFeatureSet withoutRecording = CoreFeatureSet.For(Read(
            """{"core":"xbased","version":"1.4.10","features":["playback"]}"""));
        CoreFeatureSet withRecording = CoreFeatureSet.For(Read(
            """{"core":"xbased","version":"1.4.10","features":["recording"]}"""));
        CoreFeatureSet primary = CoreFeatureSet.For(Read(
            """{"core":"xgrid","version":"0.8.139"}"""));

        Assert.True(withoutRecording.SupportsPlayback);
        Assert.False(withoutRecording.SupportsRecording);
        Assert.False(MainWindowViewModel.IsRecordingAvailable(true, true, withoutRecording));

        Assert.False(withRecording.SupportsPlayback);
        Assert.True(withRecording.SupportsRecording);
        Assert.True(MainWindowViewModel.IsRecordingAvailable(true, true, withRecording));
        Assert.False(MainWindowViewModel.IsRecordingAvailable(false, true, withRecording));
        Assert.False(MainWindowViewModel.IsRecordingAvailable(true, false, withRecording));

        Assert.True(primary.SupportsPlayback);
        Assert.True(primary.SupportsRecording);
        Assert.True(MainWindowViewModel.IsRecordingAvailable(true, true, primary));
    }

    [Fact]
    public void ResolveReadsTheConfiguredCoreManifest()
    {
        CoreCapabilities xbased = Read(
            """{"core":"xbased","version":"1.4.10","build":"abc123","features":["playback"]}""");
        string core = Path.Combine(_directory, "XGridCore2.exe");
        File.WriteAllBytes(core, []);
        var settings = new EmulatorSettings
        {
            CoreSelection = EmulatorSettings.CoreSelectionExplicit,
            XemuCorePath = core,
        };

        CoreFeatureSet resolved = CoreFeatureSet.Resolve(settings);

        Assert.True(resolved.IsSecondaryCore);
        Assert.Equal(xbased.Core, resolved.Capabilities?.Core);
        Assert.True(resolved.Has(CoreFeature.Playback));
        Assert.False(resolved.SupportsSaveStates);
    }

    [Fact]
    public void CoreIdentityFormatsTheManifestAndFeatureList()
    {
        CoreCapabilities xbased = Read(
            """{"core":"xbased","version":"1.4.10","build":"abc123","features":["playback","present"]}""");
        CoreCapabilities xgrid = Read(
            """{"core":"xgrid","version":"0.8.139","build":"deadbeef","features":["playback"]}""");

        Assert.Equal("HLE (High Level Emulation Core) 1.4.10 (abc123)", CoreIdentity.Describe(xbased));
        Assert.Equal("LLE (Low Level Emulation Core) 0.8.139 (deadbeef)", CoreIdentity.Describe(xgrid));
        Assert.Equal("HLE (High Level Emulation Core)", CoreIdentity.Label(null, CoreCapabilities.CoreXBased));
        Assert.Equal("LLE (Low Level Emulation Core)", CoreIdentity.Label(null, CoreCapabilities.CoreXGrid));
        Assert.Equal("Core (manifest not found)", CoreIdentity.Describe(null));
        Assert.Equal("playback, present", CoreIdentity.Features(xbased));
        Assert.Equal(
            "LLE (Low Level Emulation Core) defaults",
            CoreIdentity.Features(Read("""{"core":"xgrid"}""")));
    }

    [Fact]
    public void SaveStateMetadataRejectsACrossCoreState()
    {
        var entry = new SaveStateEntry
        {
            SnapshotName = "xgrid-slot-4D530002-1",
            CoreVersion = "0.8.139",
            CoreBuild = "abc",
            CoreId = CoreCapabilities.CoreXGrid,
        };

        string? mismatch = entry.DescribeIncompatibility(
            "0.8.139",
            "abc",
            titleId: 0x4D530002,
            storeFingerprint: string.Empty,
            coreId: CoreCapabilities.CoreXBased);

        Assert.NotNull(mismatch);
        Assert.Contains("LLE (Low Level Emulation Core)", mismatch, StringComparison.Ordinal);
        Assert.Contains("HLE (High Level Emulation Core)", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionStateMetadataRejectsACrossCoreSnapshot()
    {
        var metadata = new SessionStateMetadata
        {
            CoreVersion = "0.8.139",
            CoreBuild = "abc",
            CoreId = CoreCapabilities.CoreXGrid,
        };

        string? mismatch = metadata.DescribeIncompatibility(
            "0.8.139",
            titleId: 0,
            hddPath: string.Empty,
            coreBuild: "abc",
            coreId: CoreCapabilities.CoreXBased);

        Assert.NotNull(mismatch);
        Assert.Contains("LLE (Low Level Emulation Core)", mismatch, StringComparison.Ordinal);
        Assert.Contains("HLE (High Level Emulation Core)", mismatch, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private CoreCapabilities Read(string json)
    {
        File.WriteAllText(Path.Combine(_directory, CoreCapabilities.FileName), json);
        return CoreCapabilities.ReadFromDirectory(_directory)
               ?? throw new InvalidOperationException("The manifest did not parse.");
    }
}
