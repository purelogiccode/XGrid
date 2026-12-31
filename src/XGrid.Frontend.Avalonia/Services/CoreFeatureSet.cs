using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Feature keys used by the shell and the core manifest. The primary core
/// predates the manifest feature list, so an xgrid build without features is
/// treated as supporting every shell feature. Core2 is gated strictly by the
/// features its manifest lists.
/// </summary>
public static class CoreFeature
{
    /// <summary>Core playback and speed controls.</summary>
    public const string Playback = "playback";

    /// <summary>Core-side presentation requested at launch.</summary>
    public const string Present = "present";

    /// <summary>XGDI shared input.</summary>
    public const string Input = "input";

    /// <summary>Statistics snapshots.</summary>
    public const string Stats = "stats";

    /// <summary>Basic frame statistics.</summary>
    public const string StatsBasic = "stats-basic";

    /// <summary>Asynchronous core events.</summary>
    public const string Events = "events";

    /// <summary>Core diagnostics snapshots.</summary>
    public const string Diagnostics = "diagnostics";

    /// <summary>Machine-less media probe and browse service.</summary>
    public const string Media = "media";

    /// <summary>Core-written PNG screenshots.</summary>
    public const string Screenshots = "screenshots";

    /// <summary>Controller-kind mapping.</summary>
    public const string ControllerKinds = "controller-kinds";

    /// <summary>Core NAT networking.</summary>
    public const string NetworkNat = "network-nat";

    /// <summary>Xbox Live (Insignia) DNS profile over the core NAT.</summary>
    public const string NetworkInsignia = "network-insignia";

    /// <summary>Save states and automatic session snapshots.</summary>
    public const string SaveStates = "save-states";

    /// <summary>Live disc swap.</summary>
    public const string DiscSwap = "disc-swap";

    /// <summary>Dashboard boot without a disc.</summary>
    public const string Dashboard = "dashboard";

    /// <summary>Guest memory reads and writes.</summary>
    public const string GuestMemory = "guest-memory";

    /// <summary>Memory units and controller peripherals.</summary>
    public const string MemoryUnits = "memory-units";

    /// <summary>Cheat runtime.</summary>
    public const string Cheats = "cheats";

    /// <summary>Disc mods applied by the core.</summary>
    public const string Mods = "mods";

    /// <summary>Xbox console trainer files (.etm and .xbtf).</summary>
    public const string Trainers = "trainers";

    /// <summary>Per-title PNG/DDS replacement texture packs.</summary>
    public const string TexturePacks = "texture-packs";

    /// <summary>Core-side video recording.</summary>
    public const string Recording = "recording";

    /// <summary>Input recording and replay.</summary>
    public const string InputRecording = "input-recording";

    /// <summary>TAS studio services.</summary>
    public const string Tas = "tas";

    /// <summary>Frame-hash verification.</summary>
    public const string FrameHash = "frame-hash";

    /// <summary>Xemu BIOS, MCPX and EEPROM files.</summary>
    public const string XemuFirmware = "xemu-firmware";

    /// <summary>Xemu hard-disk image.</summary>
    public const string XemuHdd = "xemu-hdd";

    /// <summary>Sega Chihiro machine.</summary>
    public const string Chihiro = "chihiro";

    /// <summary>HDR presentation.</summary>
    public const string Hdr = "hdr";

    /// <summary>Presentation modes beyond Auto and VSync.</summary>
    public const string PresentModeAdvanced = "present-mode-advanced";

    /// <summary>Live aspect-ratio and fit-mode changes (Core2).</summary>
    public const string PresentAspectFit = "present-aspect-fit";

    /// <summary>Exclusive fullscreen presentation.</summary>
    public const string ExclusiveFullscreen = "exclusive-fullscreen";

    /// <summary>Live exclusive fullscreen preference updates (Core2).</summary>
    public const string ExclusiveFullscreenLive = "exclusive-fullscreen-live";

    /// <summary>Frame-rate limit.</summary>
    public const string FrameRateLimit = "frame-rate-limit";

    /// <summary>Frame skipping.</summary>
    public const string FrameSkip = "frame-skip";

    /// <summary>Diagnostics overlay drawn by the core.</summary>
    public const string OverlayDiagnostics = "overlay-diagnostics";

    /// <summary>Statistics overlay drawn by the core.</summary>
    public const string OverlayStats = "overlay-stats";

    /// <summary>Input overlay drawn by the core.</summary>
    public const string OverlayInput = "overlay-input";

    /// <summary>Overlay style controls.</summary>
    public const string OverlayStyle = "overlay-style";

    /// <summary>Explicit Vulkan device selection.</summary>
    public const string VulkanDevice = "vulkan-device";

    /// <summary>Custom librashader runtime path.</summary>
    public const string ShaderRuntime = "shader-runtime";

    /// <summary>Audio DSP switches.</summary>
    public const string AudioDspOptions = "audio-dsp-options";

    /// <summary>Voice worker controls.</summary>
    public const string AudioVoiceWorkers = "audio-voice-workers";

    /// <summary>WAV audio capture.</summary>
    public const string AudioWav = "audio-wav";

    /// <summary>Optional SDL playback device selection by name (Core2).</summary>
    public const string AudioDevice = "audio-device";

    /// <summary>Live rebuild of the running audio output stream on a new device (Core2).</summary>
    public const string AudioReopen = "audio-reopen";

    /// <summary>Live output volume changes on the running core (Core2).</summary>
    public const string AudioVolume = "audio-volume";

    /// <summary>Software FPU option.</summary>
    public const string SoftFpu = "soft-fpu";

    /// <summary>Optional CPU clock cap (off, 733 MHz stock or 1.4 GHz modded).</summary>
    public const string CpuClock = "cpu-clock";

    /// <summary>LAN adapter (pcap) network profile.</summary>
    public const string NetworkLan = "network-lan";

    /// <summary>LAN profile over xbased's UDP broadcast backend (Core2).</summary>
    public const string NetworkLanUdp = "network-lan-udp";

    /// <summary>NAT port forwarding.</summary>
    public const string NetworkPortForward = "network-port-forward";

    /// <summary>System Link network-play tunnel to the shell's bridge.</summary>
    public const string SystemLinkTunnel = "network-system-link";

    /// <summary>QEMU gdbstub.</summary>
    public const string Gdbstub = "gdbstub";

    /// <summary>Console profile mapping (region, language, video/audio and DVD).</summary>
    public const string ConsoleProfile = "console-profile";

    /// <summary>Headless, benchmark and scripted runs through the display sink.</summary>
    public const string Headless = "headless";

    /// <summary>Disc read-ahead prefetch.</summary>
    public const string MediaReadahead = "media-readahead";

    /// <summary>256 MB guest memory option.</summary>
    public const string Ram256 = "ram-256";
}

/// <summary>
/// Resolved feature view for one core manifest. Missing manifests and primary
/// xgrid builds keep the shell's full feature set; Core2 and other manifests
/// with an explicit feature list are gated strictly by that list.
/// </summary>
public sealed class CoreFeatureSet
{
    private readonly CoreCapabilities? _capabilities;

    private CoreFeatureSet(CoreCapabilities? capabilities)
    {
        _capabilities = capabilities;
    }

    /// <summary>Gets a feature set for an unknown core, where existing behavior is kept.</summary>
    public static CoreFeatureSet Unknown { get; } = new(null);

    /// <summary>Gets the underlying manifest capabilities, or null when unknown.</summary>
    public CoreCapabilities? Capabilities => _capabilities;

    /// <summary>Gets a value indicating whether the manifest describes Core2.</summary>
    public bool IsSecondaryCore => _capabilities?.IsXBased == true;

    /// <summary>Gets a value indicating whether the manifest is known.</summary>
    public bool IsKnown => _capabilities is not null;

    /// <summary>Gets a value indicating whether the core is the primary xemu lineage.</summary>
    public bool IsPrimaryCore => !IsSecondaryCore;

    /// <summary>Creates a feature view for a core manifest.</summary>
    /// <param name="capabilities">Manifest capabilities, or null when unknown.</param>
    /// <returns>The feature view.</returns>
    public static CoreFeatureSet For(CoreCapabilities? capabilities)
    {
        return capabilities is null ? Unknown : new CoreFeatureSet(capabilities);
    }

    /// <summary>Resolves the core a title would launch with and reads its manifest.</summary>
    /// <param name="settings">Saved global settings.</param>
    /// <param name="perTitleCore">Per-title Core id, or null/empty to inherit.</param>
    /// <returns>The feature view for the resolved core.</returns>
    public static CoreFeatureSet Resolve(EmulatorSettings settings, string? perTitleCore = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string selection = ResolveSelection(settings, perTitleCore);
        return For(CoreCapabilities.Read(XemuPaths.ResolveCore(settings.XemuCorePath, selection)));
    }

    /// <summary>Resolves the CoreSelection key that applies to a title.</summary>
    /// <param name="settings">Saved global settings.</param>
    /// <param name="perTitleCore">Per-title Core id, or null/empty to inherit.</param>
    /// <returns>A CoreSelection key.</returns>
    public static string ResolveSelection(EmulatorSettings settings, string? perTitleCore)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return NullSafe.Text(perTitleCore).Trim().ToLowerInvariant() switch
        {
            CoreCapabilities.CoreXBased => EmulatorSettings.CoreSelectionSecondary,
            CoreCapabilities.CoreXGrid => EmulatorSettings.CoreSelectionPrimary,
            _ => settings.CoreSelection,
        };
    }

    /// <summary>Returns whether the core supports one feature key.</summary>
    /// <param name="feature">Manifest or shell feature key.</param>
    /// <returns>True when the feature is available.</returns>
    public bool Has(string feature)
    {
        if (_capabilities is null)
        {
            return true;
        }

        if (!_capabilities.IsXBased)
        {
            // The primary xemu build predates the manifest feature list.
            return true;
        }

        if (string.Equals(feature, CoreFeature.NetworkInsignia, StringComparison.OrdinalIgnoreCase))
        {
            return _capabilities.HasFeature(CoreFeature.NetworkInsignia)
                   || _capabilities.HasFeature(CoreFeature.NetworkNat);
        }

        return _capabilities.HasFeature(feature);
    }

    /// <summary>Gets a value indicating whether the core uses xemu firmware files.</summary>
    public bool SupportsXemuFirmware => Has(CoreFeature.XemuFirmware);

    /// <summary>Gets a value indicating whether the core uses a xemu HDD image.</summary>
    public bool SupportsXemuHdd => Has(CoreFeature.XemuHdd);

    /// <summary>Gets a value indicating whether the core maps the console profile.</summary>
    public bool SupportsConsoleProfile => Has(CoreFeature.ConsoleProfile);

    /// <summary>Gets a value indicating whether headless and scripted runs can use the core.</summary>
    public bool SupportsHeadless => Has(CoreFeature.Headless);

    /// <summary>Gets a value indicating whether the core supports Sega Chihiro.</summary>
    public bool SupportsChihiro => Has(CoreFeature.Chihiro);

    /// <summary>Gets a value indicating whether the core supports pause/step/speed playback controls.</summary>
    public bool SupportsPlayback => Has(CoreFeature.Playback);

    /// <summary>Gets a value indicating whether the core supports save states.</summary>
    public bool SupportsSaveStates => Has(CoreFeature.SaveStates);

    /// <summary>Gets a value indicating whether the core supports live disc swap.</summary>
    public bool SupportsDiscSwap => Has(CoreFeature.DiscSwap);

    /// <summary>Gets a value indicating whether the core can boot the dashboard without a disc.</summary>
    public bool SupportsDashboard => Has(CoreFeature.Dashboard);

    /// <summary>Gets a value indicating whether the core supports guest memory access.</summary>
    public bool SupportsGuestMemory => Has(CoreFeature.GuestMemory);

    /// <summary>Gets a value indicating whether the core supports memory units.</summary>
    public bool SupportsMemoryUnits => Has(CoreFeature.MemoryUnits);

    /// <summary>Gets a value indicating whether the core supports cheats.</summary>
    public bool SupportsCheats => Has(CoreFeature.Cheats);

    /// <summary>Gets a value indicating whether the core supports mods.</summary>
    public bool SupportsMods => Has(CoreFeature.Mods);

    /// <summary>Gets a value indicating whether the core supports Xbox console trainer files.</summary>
    public bool SupportsTrainers => Has(CoreFeature.Trainers);

    /// <summary>Gets a value indicating whether the core supports PNG/DDS replacement texture packs.</summary>
    public bool SupportsTexturePacks => Has(CoreFeature.TexturePacks);

    /// <summary>Gets a value indicating whether the core supports video recording.</summary>
    public bool SupportsRecording => Has(CoreFeature.Recording);

    /// <summary>Gets a value indicating whether the core supports input recording.</summary>
    public bool SupportsInputRecording => Has(CoreFeature.InputRecording);

    /// <summary>Gets a value indicating whether the core supports the TAS studio.</summary>
    public bool SupportsTas => Has(CoreFeature.Tas);

    /// <summary>Gets a value indicating whether the core supports frame hashes.</summary>
    public bool SupportsFrameHash => Has(CoreFeature.FrameHash);

    /// <summary>Gets a value indicating whether the core supports HDR output.</summary>
    public bool SupportsHdr => Has(CoreFeature.Hdr);

    /// <summary>Gets a value indicating whether the core supports advanced presentation modes.</summary>
    public bool SupportsAdvancedPresentModes => Has(CoreFeature.PresentModeAdvanced);

    /// <summary>Gets a value indicating whether the core applies aspect and fit changes live.</summary>
    public bool SupportsPresentAspectFit => Has(CoreFeature.PresentAspectFit);

    /// <summary>Gets a value indicating whether the core supports exclusive fullscreen.</summary>
    public bool SupportsExclusiveFullscreen => Has(CoreFeature.ExclusiveFullscreen);

    /// <summary>Gets a value indicating whether the core applies exclusive fullscreen changes live.</summary>
    public bool SupportsExclusiveFullscreenLive => Has(CoreFeature.ExclusiveFullscreenLive);

    /// <summary>Gets a value indicating whether the core supports a frame-rate limit.</summary>
    public bool SupportsFrameRateLimit => Has(CoreFeature.FrameRateLimit);

    /// <summary>Gets a value indicating whether the core supports frame skipping.</summary>
    public bool SupportsFrameSkip => Has(CoreFeature.FrameSkip);

    /// <summary>Gets a value indicating whether the core supports the diagnostics overlay.</summary>
    public bool SupportsOverlayDiagnostics => Has(CoreFeature.OverlayDiagnostics);

    /// <summary>Gets a value indicating whether the core supports the statistics overlay.</summary>
    public bool SupportsOverlayStats => Has(CoreFeature.OverlayStats);

    /// <summary>Gets a value indicating whether the core supports the input overlay.</summary>
    public bool SupportsOverlayInput => Has(CoreFeature.OverlayInput);

    /// <summary>Gets a value indicating whether the core supports overlay styling.</summary>
    public bool SupportsOverlayStyle => Has(CoreFeature.OverlayStyle);

    /// <summary>Gets a value indicating whether the core supports explicit Vulkan device selection.</summary>
    public bool SupportsVulkanDevice => Has(CoreFeature.VulkanDevice);

    /// <summary>Gets a value indicating whether the core supports a custom shader runtime path.</summary>
    public bool SupportsShaderRuntime => Has(CoreFeature.ShaderRuntime);

    /// <summary>Gets a value indicating whether the core supports audio DSP switches.</summary>
    public bool SupportsAudioDspOptions => Has(CoreFeature.AudioDspOptions);

    /// <summary>Gets a value indicating whether the core supports voice worker selection.</summary>
    public bool SupportsAudioVoiceWorkers => Has(CoreFeature.AudioVoiceWorkers);

    /// <summary>Gets a value indicating whether the core supports WAV audio capture.</summary>
    public bool SupportsAudioWav => Has(CoreFeature.AudioWav);

    /// <summary>Gets a value indicating whether the core supports SDL playback device selection.</summary>
    public bool SupportsAudioDevice => Has(CoreFeature.AudioDevice);

    /// <summary>Gets a value indicating whether the running core reopens its audio output stream.</summary>
    public bool SupportsAudioReopen => Has(CoreFeature.AudioReopen);

    /// <summary>Gets a value indicating whether the running core applies output volume changes.</summary>
    public bool SupportsAudioVolume => Has(CoreFeature.AudioVolume);

    /// <summary>Gets a value indicating whether the core supports the software FPU option.</summary>
    public bool SupportsSoftFpu => Has(CoreFeature.SoftFpu);

    /// <summary>Gets a value indicating whether the core supports the CPU clock cap.</summary>
    public bool SupportsCpuClock => Has(CoreFeature.CpuClock);

    /// <summary>Gets a value indicating whether the core supports the LAN adapter profile.</summary>
    public bool SupportsNetworkLan => Has(CoreFeature.NetworkLan);

    /// <summary>Gets a value indicating whether the core supports the UDP LAN profile.</summary>
    public bool SupportsNetworkLanUdp => Has(CoreFeature.NetworkLanUdp);

    /// <summary>Gets a value indicating whether the core supports the Insignia DNS profile.</summary>
    public bool SupportsNetworkInsignia => Has(CoreFeature.NetworkInsignia);

    /// <summary>Gets a value indicating whether the core supports NAT port forwarding.</summary>
    public bool SupportsNetworkPortForward => Has(CoreFeature.NetworkPortForward);

    /// <summary>Gets a value indicating whether the core supports the System Link tunnel.</summary>
    public bool SupportsSystemLinkTunnel => Has(CoreFeature.SystemLinkTunnel);

    /// <summary>Gets a value indicating whether the core supports the QEMU gdbstub.</summary>
    public bool SupportsGdbstub => Has(CoreFeature.Gdbstub);

    /// <summary>Gets a value indicating whether the core serves the machine-less media probe and browse commands.</summary>
    public bool SupportsMediaService => Has(CoreFeature.Media);

    /// <summary>Gets a value indicating whether the core supports disc read-ahead.</summary>
    public bool SupportsMediaReadahead => Has(CoreFeature.MediaReadahead);

    /// <summary>Gets a value indicating whether the core supports 256 MB guest memory.</summary>
    public bool SupportsRam256 => Has(CoreFeature.Ram256);

    /// <summary>Returns the presentation filter keys this core can launch with.</summary>
    /// <returns>The filter keys in display order.</returns>
    public IReadOnlyList<string> SupportedPresentationFilters()
    {
        if (!IsSecondaryCore)
        {
            var all = new List<string>(XemuPresentationFilter.All.Count);
            foreach ((string key, _) in XemuPresentationFilter.All)
            {
                all.Add(key);
            }

            return all;
        }

        return XemuPresentationFilter.Core2Supported;
    }
}
