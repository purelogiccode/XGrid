using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.TexturePacks;
using XGrid.Frontend.Avalonia.Services.Trainers;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Maps shell settings to a core launch. This is the only place that knows both
/// vocabularies (the shell's settings model and the core's launch settings), so
/// it stays pure and testable: no process, no window, no file writes.
/// </summary>
public static class XemuLaunchPlan
{
    private const uint MagicBattlegroundsTitleId = 0x4947800Eu;

    /// <summary>
    /// Builds the launch settings for a title. Firmware the user did not
    /// configure falls back to the firmware directory beside the core (the
    /// development layout ships the MCPX ROM, flash ROM, EEPROM and HDD there).
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    /// <param name="discPath">Disc to insert, or null to use the configured disc.</param>
    /// <param name="width">Display width in physical pixels.</param>
    /// <param name="height">Display height in physical pixels.</param>
    /// <param name="workingDirectory">Directory for the generated config and the core log.</param>
    /// <param name="netplay">Network-play tunnel, or null for the core's normal NAT.</param>
    /// <param name="chihiroLinkOverride">
    /// Transient cabinet-link settings for an online room, or null for the
    /// saved direct-link settings.
    /// </param>
    /// <param name="gameRegion">
    /// XBE certificate game-region mask used when the EEPROM region is
    /// <c>auto</c>, or 0 when no disc certificate is available.
    /// </param>
    /// <param name="gameTitleId">
    /// XBE certificate title id used to namespace the shader cache, or 0 when
    /// the disc name should be used instead.
    /// </param>
    /// <param name="gameXbeTimestamp">
    /// XBE header timestamp used with the image size to invalidate a title's
    /// shader cache when the executable changes, or 0 when unknown.
    /// </param>
    /// <param name="gameXbeImageSize">
    /// XBE header image size used with the timestamp to invalidate a title's
    /// shader cache when the executable changes, or 0 when unknown.
    /// </param>
    /// <param name="forceChihiro">
    /// True when the source was opened explicitly as a Chihiro GD-ROM, so it
    /// boots the Chihiro machine even when <see cref="ChihiroSettings.Enabled"/>
    /// is off.
    /// </param>
    public static XemuLaunchSettings Create(
        EmulatorSettings settings,
        string? discPath,
        int width,
        int height,
        string workingDirectory,
        XemuNetplayTunnel? netplay = null,
        ChihiroLinkSettings? chihiroLinkOverride = null,
        uint gameRegion = 0,
        uint gameTitleId = 0,
        uint gameXbeTimestamp = 0,
        uint gameXbeImageSize = 0,
        bool forceChihiro = false)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? core = XemuPaths.ResolveCore(settings.XemuCorePath, settings.CoreSelection);
        CoreCapabilities? capabilities = CoreCapabilities.Read(core);
        bool xbased = capabilities?.IsXBased == true;
        bool core2AudioDevice = xbased && capabilities?.HasFeature(CoreFeature.AudioDevice) == true;
        bool core2AudioWav = xbased && capabilities?.HasFeature(CoreFeature.AudioWav) == true;
        bool core2VoiceWorkers = xbased && capabilities?.HasFeature(CoreFeature.AudioVoiceWorkers) == true;
        bool core2VulkanDevice = xbased && capabilities?.HasFeature(CoreFeature.VulkanDevice) == true;
        bool core2ControllerKinds = xbased && capabilities?.HasFeature(CoreFeature.ControllerKinds) == true;
        bool core2ShaderRuntime = xbased && capabilities?.HasFeature(CoreFeature.ShaderRuntime) == true;
        bool core2PortForward = xbased && capabilities?.HasFeature(CoreFeature.NetworkPortForward) == true;
        bool core2ExclusiveFullscreen = xbased && capabilities?.HasFeature(CoreFeature.ExclusiveFullscreen) == true;
        bool core2SystemLinkTunnel = xbased && capabilities?.HasFeature(CoreFeature.SystemLinkTunnel) == true;
        bool core2PresentModes = xbased && capabilities?.HasFeature(CoreFeature.PresentModeAdvanced) == true;
        bool core2MemoryUnits = xbased && capabilities?.HasFeature(CoreFeature.MemoryUnits) == true;
        bool core2CpuClock = xbased && capabilities?.HasFeature(CoreFeature.CpuClock) == true;
        bool core2MediaReadahead = xbased && capabilities?.HasFeature(CoreFeature.MediaReadahead) == true;
        bool core2Dashboard = xbased && capabilities?.HasFeature(CoreFeature.Dashboard) == true;
        bool trainersSupported = !xbased || capabilities?.HasFeature(CoreFeature.Trainers) == true;
        bool texturePacksSupported = !xbased || capabilities?.HasFeature(CoreFeature.TexturePacks) == true;
        string shaderRuntimePath = xbased
            ? core2ShaderRuntime ? settings.Graphics.ShaderRuntimePath : string.Empty
            : settings.Graphics.ShaderRuntimePath;
        string preferredVulkanDevice = xbased
            ? core2VulkanDevice ? settings.Graphics.PreferredVulkanDevice : string.Empty
            : settings.Graphics.PreferredVulkanDevice;
        string audioBackend = settings.Audio.Backend;
        if (xbased
            && (audioBackend is not (AudioBackends.Auto or AudioBackends.None or AudioBackends.Sdl or AudioBackends.Wav)
                || (string.Equals(audioBackend, AudioBackends.Wav, StringComparison.Ordinal) && !core2AudioWav)))
        {
            audioBackend = AudioBackends.Auto;
        }

        string audioDevice = xbased
            ? core2AudioDevice
              && (string.Equals(settings.Audio.Backend, AudioBackends.Auto, StringComparison.Ordinal)
                  || string.Equals(settings.Audio.Backend, AudioBackends.Sdl, StringComparison.Ordinal))
                ? settings.Audio.Device
                : string.Empty
            : settings.Audio.Device;
        int voiceWorkers = xbased
            ? core2VoiceWorkers ? settings.Audio.VoiceWorkers : 0
            : settings.Audio.VoiceWorkers;
        bool controllerKindsSupported = !xbased || core2ControllerKinds;
        bool core2Hdr = xbased && capabilities?.HasFeature(CoreFeature.Hdr) == true;
        bool hdr = settings.Graphics.Hdr && (!xbased || core2Hdr);
        string? firmwareDirectory = XemuPaths.FindFirmwareDirectory(core);

        string dvd = discPath ?? settings.DvdPath;
        string shellDataDirectory = ResolveShellDataDirectory(workingDirectory);
        TexturePackLaunchSelection texturePacks = texturePacksSupported && gameTitleId != 0
            ? TexturePackCatalog.LoadSelectionsForLaunch(shellDataDirectory, gameTitleId)
            : TexturePackLaunchSelection.Empty;
        bool chihiro = forceChihiro || settings.Chihiro.Enabled || IsChihiroImage(dvd);
        string chihiroDirectory = settings.Chihiro.ResolveDirectory(settings.BiosPath);
        if (string.IsNullOrWhiteSpace(chihiroDirectory) && firmwareDirectory is not null)
        {
            chihiroDirectory = firmwareDirectory;
        }

        ChihiroLinkSettings link = NullSafe.Value(chihiroLinkOverride, settings.Chihiro.Link);
        CommunicatorSettings communicator =
            NullSafe.Value(settings.Communicator, new CommunicatorSettings()).Clone();
        communicator.Normalize();

        // The core owns the picture. The shell only selects the filter and the
        // overlay; it never receives or presents frames. Shell pads travel
        // through the portable input sink on Windows, Linux and macOS; a
        // Chihiro launch keeps the core's own SDL input.
        bool hostInput = XemuInputSink.IsSupported;

        bool netplayEnabled = netplay is not null && !chihiro;
        bool lan = !chihiro
                   && !netplayEnabled
                   && string.Equals(
                       settings.Network.Profile,
                       NetworkSettings.ProfileLan,
                       StringComparison.Ordinal);
        bool insignia = !chihiro
                        && !netplayEnabled
                        && !lan
                        && string.Equals(
                            settings.Network.Profile,
                            NetworkSettings.ProfileInsignia,
                            StringComparison.Ordinal);
        string networkProfile = netplayEnabled
            ? XemuLaunchSettings.NetworkProfileSystemLink
            : lan
                ? XemuLaunchSettings.NetworkProfileLan
                : insignia
                    ? XemuLaunchSettings.NetworkProfileInsignia
                    : XemuLaunchSettings.NetworkProfileDefault;
        string networkDns = insignia ? settings.Network.InsigniaPrimaryDns : string.Empty;
        string pcapInterface = lan && !xbased ? settings.Network.PcapInterface : string.Empty;
        var natForwardPorts = new List<XemuPortForward>();
        if (!chihiro && !netplayEnabled && !lan && (!xbased || core2PortForward))
        {
            foreach ((int hostPort, int guestPort, string protocol) in
                     NetworkSettings.ParsePortForwards(settings.Network.NatForwardPorts))
            {
                natForwardPorts.Add(new XemuPortForward(hostPort, guestPort, protocol));
            }
        }

        // The disc's XBE certificate carries a region mask. Auto resolves it
        // here, before launch, because the core writes the EEPROM before the
        // guest or its block devices exist.
        string eepromRegion = ResolveEepromRegion(settings.Eeprom.Region, gameRegion);
        string eepromLanguage = ResolveEepromLanguage(settings.Eeprom.Language, settings.Language);
        string eepromVideoStandard = ResolveEepromVideoStandard(
            settings.Eeprom.VideoStandard,
            eepromRegion);
        string eepromVideo480p = ResolveEepromVideo480p(settings, gameTitleId);
        int hdrPaperWhiteNits = HdrPaperWhite.Resolve(
            settings.Graphics.HdrPaperWhiteNits,
            hdr
                && settings.Graphics.HdrPaperWhiteNits == GraphicsSettings.HdrPaperWhiteAuto
                ? DisplayHdrProbe.ProbeInfo().SdrWhiteLevelNits
                : null);
        int hdrPeakNits = HdrPaperWhite.ResolvePeak(
            settings.Graphics.HdrPeakNits,
            hdrPaperWhiteNits);

        return new XemuLaunchSettings
        {
            CorePath = core ?? string.Empty,
            CoreFlavor = xbased ? XemuLaunchSettings.CoreFlavorXBased : XemuLaunchSettings.CoreFlavorXGrid,
            Machine = chihiro ? XemuLaunchSettings.MachineChihiro : XemuLaunchSettings.MachineXbox,
            BootRomPath = ResolveBootRomPath(settings),
            FlashRomPath = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.BiosFileName, firmwareDirectory)
                : ResolveBiosPath(settings),
            EepromPath = ResolveEepromPath(settings),
            EepromRegion = eepromRegion,
            EepromRegionChoice = settings.Eeprom.Region,
            EepromLanguage = eepromLanguage,
            EepromVideoStandard = eepromVideoStandard,
            EepromVideoStandardChoice = settings.Eeprom.VideoStandard,
            EepromVideoAspect = settings.Eeprom.VideoAspect,
            EepromVideo480p = eepromVideo480p,
            EepromVideo720p = settings.Eeprom.Video720p,
            EepromVideo1080i = settings.Eeprom.Video1080i,
            EepromVideoPal60 = settings.Eeprom.VideoPal60,
            EepromAudioMode = settings.Eeprom.AudioMode,
            EepromAudioAc3 = settings.Eeprom.AudioAc3,
            EepromAudioDts = settings.Eeprom.AudioDts,
            EepromDvdRegion = settings.Eeprom.DvdRegion,
            HddPath = chihiro
                ? string.Empty
                : ResolveHddPath(settings),
            HddFormat = chihiro
                ? "auto"
                : HddFormatFor(ResolveHddPath(settings)),
            SnapshotStorePath = chihiro
                ? string.Empty
                : Path.Combine(workingDirectory, "xbox_snapshots.qcow2"),
            DvdPath = dvd,
            ModsDirectory = Path.Combine(shellDataDirectory, "mods"),
            TrainerSelections = trainersSupported && gameTitleId != 0
                ? TrainerCatalog.LoadSelectionsForLaunch(shellDataDirectory, gameTitleId)
                : [],
            TrainersSupported = trainersSupported,
            TexturePackDirectories = texturePacks.PackDirectories,
            TextureDumpDirectory = texturePacks.DumpDirectory,
            TexturePacksSupported = texturePacksSupported,
            ChihiroBiosPath = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.BiosFileName, firmwareDirectory)
                : string.Empty,
            ChihiroMediaboardPath = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.MediaboardFileName, firmwareDirectory)
                : string.Empty,
            ChihiroIc10Path = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.Ic10FileName, firmwareDirectory)
                : string.Empty,
            ChihiroIc11Path = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.Ic11FileName, firmwareDirectory)
                : string.Empty,
            ChihiroPc20Path = chihiro
                ? ResolveChihiro(chihiroDirectory, ChihiroSettings.Pc20FileName, firmwareDirectory)
                : string.Empty,
            ChihiroNetFirmwarePath = chihiro
                ? ResolveChihiroOptional(chihiroDirectory, ChihiroSettings.NetFirmwareFileName, firmwareDirectory)
                : string.Empty,
            ChihiroDiscKeyPath = chihiro
                ? ResolveChihiroDiscKey(settings, dvd)
                : string.Empty,
            ChihiroSnapshotStorePath = chihiro
                ? Path.Combine(workingDirectory, "chihiro_snapshots.qcow2")
                : string.Empty,
            ChihiroFreePlay = settings.Chihiro.FreePlay,
            ChihiroRegion = settings.Chihiro.Region,
            ChihiroDimmSize = settings.Chihiro.DimmSize,
            ChihiroBoardType = settings.Chihiro.BoardType,
            ChihiroForceFeedback = settings.Chihiro.ForceFeedback,
            ChihiroFfbStrength = settings.Chihiro.FfbStrength,
            ChihiroFfbInvert = settings.Chihiro.FfbInvert,
            ChihiroWheelWeight = settings.Chihiro.WheelWeight,
            ChihiroWheelAutocenter = settings.Chihiro.WheelAutocenter,
            ChihiroWheelAutocenterStrength = settings.Chihiro.WheelAutocenterStrength,
            ChihiroPointerDevices = settings.Chihiro.PointerDevices,
            ChihiroPointerP1 = settings.Chihiro.PointerP1,
            ChihiroPointerP2 = settings.Chihiro.PointerP2,
            ChihiroJvs = NullSafe.Value(settings.Chihiro.Jvs, new ChihiroJvsSettings()).Clone(),
            ChihiroJvsP2 = NullSafe.Value(settings.Chihiro.JvsP2, new ChihiroJvsP2Settings()).Clone(),
            ChihiroGamepad = NullSafe.Value(settings.Chihiro.Gamepad, new ChihiroGamepadSettings()).Clone(),
            ChihiroCardReader = NullSafe.Value(settings.Chihiro.CardReader, new ChihiroCardReaderSettings()).Clone(),
            ChihiroLinkEnabled = chihiro && link.Enabled,
            ChihiroLinkCabinets = link.Cabinets,
            ChihiroLinkCabinet = link.Cabinet,
            ChihiroLinkHost = link.Host,
            ChihiroLinkPort = link.Port,
            NetplayEnabled = netplayEnabled,
            NetplayBindPort = netplay?.CorePort ?? 0,
            NetplayBridgePort = netplay?.BridgePort ?? 0,
            SystemLinkTunnelSupported = !xbased || core2SystemLinkTunnel,
            NetworkProfile = networkProfile,
            NetworkDns = networkDns,
            PcapInterface = pcapInterface,
            NatForwardPorts = natForwardPorts,
            RamMb = chihiro ? 128 : xbased ? settings.RamMb == 64 ? 64 : 128 : settings.RamMb,
            GdbEnabled = !xbased && settings.Developer.GdbEnabled,
            GdbPort = settings.Developer.GdbPort,
            GdbStartPaused = !xbased && settings.Developer.GdbStartPaused,
            GdbAllowRemote = !xbased && settings.Developer.GdbAllowRemote,
            // The display control publishes 1x1 before its first layout pass.
            WindowWidth = Math.Max(64, width),
            WindowHeight = Math.Max(64, height),
            Renderer = ResolveRenderer(settings.Graphics.Renderer, capabilities),
            // Both renderers run the game in their own top-level window, like
            // RPCS3: the shell manages the launch, the core owns the picture.
            SurfaceScale = settings.Graphics.SurfaceScale,
            Brightness = settings.Graphics.Brightness,
            Contrast = settings.Graphics.Contrast,
            Saturation = settings.Graphics.Saturation,
            Gamma = settings.Graphics.Gamma,
            IntegerScale = settings.Graphics.IntegerScale,
            Overscan = settings.Graphics.Overscan,
            CropLeft = settings.Graphics.CropLeft,
            CropRight = settings.Graphics.CropRight,
            CropTop = settings.Graphics.CropTop,
            CropBottom = settings.Graphics.CropBottom,
            Anisotropy = settings.Graphics.Anisotropy,
            Fxaa = settings.Graphics.Fxaa,
            Downsample = settings.Graphics.Downsample,
            ShaderPreset = settings.Graphics.ShaderPreset,
            ShaderPresetParams = settings.Graphics.ShaderPresetParams,
            ShaderRuntimePath = shaderRuntimePath,
            PreferredVulkanDevice = preferredVulkanDevice,
            Filtering = settings.Graphics.Filtering,
            StartupSize = settings.Graphics.StartupSize,
            VSync = settings.Graphics.VSync,
            PresentMode = xbased
                ? core2PresentModes ? settings.Graphics.PresentMode : GraphicsSettings.PresentModeAuto
                : settings.Graphics.PresentMode,
            Hdr = hdr,
            HdrSupported = !xbased || core2Hdr,
            HdrFormat = settings.Graphics.HdrFormat,
            HdrPaperWhiteNits = hdrPaperWhiteNits,
            HdrPeakNits = hdrPeakNits,
            HdrToneMap = settings.Graphics.HdrToneMap,
            FullscreenOnStartup = settings.Graphics.FullscreenOnStartup,
            FullscreenExclusive = xbased
                ? core2ExclusiveFullscreen && settings.Graphics.FullscreenExclusive
                : settings.Graphics.FullscreenExclusive,
            AspectRatio = settings.Graphics.AspectRatio,
            Fit = settings.Graphics.Fit,
            AvPack = settings.Graphics.AvPack,
            SkipBootAnimation = settings.SkipBootAnimation,
            HardFpu = xbased || settings.HardFpu,
            CacheShaders = settings.CacheShaders,
            CpuClock = xbased
                ? core2CpuClock ? settings.CpuClock : XemuCpuClock.Off
                : settings.CpuClock,
            CpuClockSupported = !xbased || core2CpuClock,
            MediaReadahead = xbased
                ? core2MediaReadahead ? settings.MediaReadahead : 2
                : settings.MediaReadahead,
            MediaReadaheadSupported = !xbased || core2MediaReadahead,
            DashboardSupported = !xbased || core2Dashboard,
            ShowMenuBar = false,
            AudioDsp = xbased || settings.Audio.UseDsp,
            AudioDspJit = settings.Audio.UseDspJit,
            Hrtf = settings.Audio.Hrtf,
            AudioSurround = settings.Audio.Surround,
            VolumeLimit = settings.Audio.VolumeLimit,
            VoiceWorkers = voiceWorkers,
            AudioBackend = audioBackend,
            AudioDevice = audioDevice,
            AudioLatencyMilliseconds = settings.Audio.LatencyMs,
            AudioWavPath = string.Equals(audioBackend, AudioSettings.BackendWav, StringComparison.Ordinal)
                ? Path.Combine(workingDirectory, "audio.wav")
                : string.Empty,
            DisplaySinkName = string.Empty,
            // A Chihiro reads its cabinet inputs from SDL directly; a shell
            // Xbox pad would claim a USB port on the arcade USB bus.
            InputSinkName = chihiro
                ? string.Empty
                : hostInput ? XemuInputSink.CreateName() : string.Empty,
            MouseCaptureRequested = !chihiro
                && hostInput
                && InputMapping.WantsMouseCapture(settings.Input),
            // A Chihiro cabinet reads its controls through the JVS/drive
            // board. Letting the core auto-bind an Xbox pad puts it on the same
            // USB bus as the cabinet devices and can make the core abort.
            InputAutoBind = !chihiro,
            ControllerKinds = chihiro || (xbased && !core2ControllerKinds)
                ? XemuControllerKinds.Defaults()
                : XemuControllerKinds.NormalizePorts(settings.Input.ControllerKinds),
            ControllerKindsSupported = controllerKindsSupported,
            MemoryCards = chihiro || (xbased && !core2MemoryUnits) ? [] : [.. settings.MemoryCards],
            MemoryUnitsSupported = !xbased || core2MemoryUnits,
            CommunicatorSlot = chihiro
                ? CommunicatorSettings.DetachedSlot
                : xbased && communicator.Slot != 0
                    ? CommunicatorSettings.DetachedSlot
                    : communicator.Slot,
            CommunicatorMicrophoneEnabled = communicator.MicrophoneEnabled,
            CommunicatorMicrophoneGain = communicator.MicrophoneGainPercent / 100.0,
            CommunicatorEarpieceEnabled = communicator.EarpieceEnabled,
            CommunicatorEarpieceGain = communicator.EarpieceVolumePercent / 100.0,
            PresentationFilter = XemuPresentationFilter.Normalize(settings.Filter),
            FpsOverlay = settings.ShowFpsOverlay,
            DiagnosticOverlay = settings.ShowDiagnosticOverlay,
            StatsOverlay = settings.ShowStatsOverlay,
            InputOverlay = settings.ShowInputOverlay,
            OverlayPosition = settings.OverlayPosition,
            OverlayScale = settings.OverlayScale,
            OverlayOpacity = settings.OverlayOpacity,
            OverlayDetail = settings.OverlayDetail,
            OverlayUpdateMilliseconds = settings.OverlayUpdateMilliseconds,
            OverlayMargin = settings.OverlayMargin,
            HighPriorityCore = settings.HighPriorityCore,
            FrameRateLimit = settings.Graphics.FrameRateLimit,
            FrameSkip = settings.Graphics.FrameSkip,
            WorkingDirectory = workingDirectory,
            // The core writes its own captures; the shell only lists them.
            ScreenshotDirectory = Path.Combine(
                Path.GetDirectoryName(workingDirectory) ?? workingDirectory,
                ScreenshotNaming.FolderName),
            ShaderCacheDirectory = Path.Combine(
                workingDirectory,
                "shader-cache",
                CacheNamespace(gameTitleId, dvd, gameXbeTimestamp, gameXbeImageSize)),
        };
    }

    private static string ResolveShellDataDirectory(string workingDirectory)
    {
        string full = Path.GetFullPath(workingDirectory);
        string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetDirectoryName(trimmed) ?? trimmed;
    }

    /// <summary>
    /// Returns a human-readable reason when the core cannot be launched for
    /// these settings, or null when the launch is expected to work.
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    /// <param name="discPath">Disc to insert, or null.</param>
    /// <param name="workingDirectory">Core working directory.</param>
    /// <param name="forceChihiro">
    /// True when the source was opened explicitly as a Chihiro GD-ROM.
    /// </param>
    public static string? DescribeProblem(
        EmulatorSettings settings,
        string? discPath,
        string workingDirectory,
        bool forceChihiro = false)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? core = XemuPaths.ResolveCore(settings.XemuCorePath, settings.CoreSelection);
        if (core is null)
        {
            return string.Equals(
                settings.CoreSelection,
                EmulatorSettings.CoreSelectionSecondary,
                StringComparison.Ordinal)
                ? "The " + EmulatorSettings.HleCoreLabel
                  + " binary (XGridCore2) was not found. Build it or select another core in Settings."
                : string.Equals(
                    settings.CoreSelection,
                    EmulatorSettings.CoreSelectionExplicit,
                    StringComparison.Ordinal)
                    ? "The configured core binary was not found. Choose an existing path in Settings."
                    : "The emulator binary was not found. Set its path in Settings.";
        }

        bool xbased = CoreCapabilities.Read(core)?.IsXBased == true;
        bool chihiro = forceChihiro
                       || settings.Chihiro.Enabled
                       || IsChihiroImage(discPath ?? settings.DvdPath);
        if (xbased && chihiro)
        {
            return EmulatorSettings.HleCoreLabel + " does not support Sega Chihiro yet.";
        }

        if (!xbased && !chihiro && !settings.IsBiosReady)
        {
            return "Choose a BIOS image first.";
        }

        XemuLaunchSettings launch = Create(
            settings,
            discPath,
            640,
            480,
            workingDirectory,
            forceChihiro: forceChihiro);
        IReadOnlyList<string> errors = launch.Validate();
        if (errors.Count > 0)
        {
            return errors[0];
        }

        if (!launch.IsChihiro && !launch.IsXBased)
        {
            string? storageProblem = StorageFileProbe.DescribeProblem(launch.HddPath);
            if (storageProblem is not null)
            {
                return storageProblem;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the renderer the core will actually start. A build that reports
    /// no Vulkan cannot start one, so a configured Vulkan renderer becomes
    /// OpenGL here rather than in the core's log after the window is up.
    /// </summary>
    /// <param name="renderer">Configured renderer key.</param>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <returns>The renderer key to write into the core configuration.</returns>
    public static string ResolveRenderer(string renderer, CoreCapabilities? capabilities)
    {
        return ResolveRenderer(renderer, capabilities, RendererStateStore.Load());
    }

    /// <summary>
    /// Returns the renderer the core will actually start, using a supplied
    /// last-launch state instead of reading it from disk.
    /// </summary>
    /// <param name="renderer">Configured renderer key.</param>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <param name="state">Last Vulkan launch state, or null when unknown.</param>
    /// <returns>The renderer key to write into the core configuration.</returns>
    public static string ResolveRenderer(string renderer, CoreCapabilities? capabilities,
                                         RendererState? state)
    {
        if (capabilities?.IsXBased == true)
        {
            // Core2 is a Vulkan-only xbased host; its manifest reports the
            // renderers it can actually start.
            return capabilities.SupportsVulkan
                ? CoreCapabilities.RendererVulkan
                : CoreCapabilities.RendererOpenGl;
        }

        if (string.Equals(renderer, GraphicsSettings.RendererAuto,
                          StringComparison.OrdinalIgnoreCase))
        {
            // The manifest is the positive signal that this build has Vulkan;
            // the last device launch is the negative signal. A failed device
            // launch is also caught by the renderer fallback restart.
            return capabilities?.SupportsVulkan == true
                   && state?.VulkanFailed != true
                ? GraphicsSettings.RendererVulkan
                : GraphicsSettings.RendererOpenGl;
        }

        if (capabilities is null || capabilities.Has(renderer))
        {
            return renderer;
        }

        // A renderer the core did not compile cannot start. Any stale or
        // removed key falls back to OpenGL rather than to the null device;
        // NULL is kept because it needs no device.
        if (string.Equals(renderer, GraphicsSettings.RendererNull, StringComparison.OrdinalIgnoreCase))
        {
            return renderer;
        }

        return GraphicsSettings.RendererOpenGl;
    }

    /*
     * Magic: The Gathering - Battlegrounds requests progressive 640x480
     * whenever an HDTV/component AV pack is reported; with 480p off D3D
     * device creation fails and the title dereferences the null device.
     * Report 480p for it on an HDTV pack, matching Core2's kernel quirk.
     */
    private static string ResolveEepromVideo480p(EmulatorSettings settings, uint gameTitleId)
    {
        if (gameTitleId == MagicBattlegroundsTitleId
            && string.Equals(settings.Graphics.AvPack, "hdtv", StringComparison.Ordinal)
            && string.Equals(settings.Eeprom.Video480p, EepromSettings.FlagAuto, StringComparison.Ordinal))
        {
            return EepromSettings.FlagOn;
        }

        return settings.Eeprom.Video480p;
    }

    /// <summary>
    /// Resolves the EEPROM region. <c>auto</c> follows the disc's XBE region
    /// mask, preferring North America, then Europe, then Japan. A disc with no
    /// readable certificate leaves the EEPROM's existing region alone.
    /// </summary>
    /// <param name="region">Configured region key.</param>
    /// <param name="gameRegion">XBE certificate region mask, or 0 when unknown.</param>
    /// <returns>A concrete EEPROM region key, or <c>auto</c> when unknown.</returns>
    public static string ResolveEepromRegion(string region, uint gameRegion)
    {
        if (!string.Equals(region, EepromSettings.RegionAuto, StringComparison.Ordinal))
        {
            return region;
        }

        const uint northAmerica = 0x00000001u;
        const uint japan = 0x00000002u;
        const uint europe = 0x00000004u;

        if ((gameRegion & northAmerica) != 0)
        {
            return EepromSettings.RegionNorthAmerica;
        }

        if ((gameRegion & europe) != 0)
        {
            return EepromSettings.RegionEurope;
        }

        if ((gameRegion & japan) != 0)
        {
            return EepromSettings.RegionJapan;
        }

        return EepromSettings.RegionAuto;
    }

    /// <summary>
    /// Resolves the EEPROM language. <c>auto</c> follows the shell/UI locale;
    /// an unsupported locale uses English.
    /// </summary>
    /// <param name="language">Configured language key.</param>
    /// <param name="shellLanguage">Shell locale key, including <c>system</c>.</param>
    /// <returns>A concrete EEPROM language key.</returns>
    public static string ResolveEepromLanguage(string language, string shellLanguage)
    {
        if (!string.Equals(language, EepromSettings.LanguageAuto, StringComparison.Ordinal))
        {
            return language;
        }

        string locale = string.Equals(shellLanguage, Localizer.SystemLocale, StringComparison.Ordinal)
            ? Localizer.ResolveSystemLocale()
            : shellLanguage;
        return locale switch
        {
            "ja" => EepromSettings.LanguageJapanese,
            "de" => EepromSettings.LanguageGerman,
            "fr" => EepromSettings.LanguageFrench,
            "es" => EepromSettings.LanguageSpanish,
            "it" => EepromSettings.LanguageItalian,
            "ko" => EepromSettings.LanguageKorean,
            "zh" => EepromSettings.LanguageChinese,
            "pt-br" => EepromSettings.LanguagePortuguese,
            _ => EepromSettings.LanguageEnglish,
        };
    }

    /// <summary>
    /// Resolves the EEPROM video standard. <c>auto</c> follows the resolved
    /// region: NTSC-M for North America, NTSC-J for Japan and PAL-I for Europe.
    /// With no resolved region it also stays <c>auto</c>, preserving the EEPROM.
    /// </summary>
    /// <param name="videoStandard">Configured video-standard key.</param>
    /// <param name="region">Resolved EEPROM region key.</param>
    /// <returns>A concrete EEPROM video-standard key, or <c>auto</c>.</returns>
    public static string ResolveEepromVideoStandard(string videoStandard, string region)
    {
        if (!string.Equals(videoStandard, EepromSettings.VideoAuto, StringComparison.Ordinal))
        {
            return videoStandard;
        }

        return region switch
        {
            EepromSettings.RegionJapan => EepromSettings.VideoNtscJ,
            EepromSettings.RegionEurope => EepromSettings.VideoPalI,
            EepromSettings.RegionNorthAmerica => EepromSettings.VideoNtscM,
            _ => EepromSettings.VideoAuto,
        };
    }

    /// <summary>
    /// Resolves the BIOS image path the same way the launch plan does.
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    public static string ResolveBiosPath(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.BiosPath;
    }

    /// <summary>
    /// Resolves the MCPX 1.0 boot ROM path, falling back to the firmware file
    /// beside the core when the setting is blank.
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    public static string ResolveBootRomPath(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Resolve(settings.McpxRomPath, FindFirmwareDirectory(settings), "mcpx_1.0.bin");
    }

    /// <summary>
    /// Resolves the EEPROM image path, falling back to <c>eeprom.bin</c> beside
    /// the core when the setting is blank.
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    public static string ResolveEepromPath(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Resolve(settings.EepromPath, FindFirmwareDirectory(settings), "eeprom.bin");
    }

    /// <summary>
    /// Resolves the hard-disk image path, falling back to
    /// <c>xbox_hdd.qcow2</c> beside the core when the setting is blank.
    /// </summary>
    /// <param name="settings">Shell settings.</param>
    public static string ResolveHddPath(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Resolve(settings.HddPath, FindFirmwareDirectory(settings), "xbox_hdd.qcow2");
    }

    /// <summary>
    /// Returns true when a path is a Chihiro netboot image. These are raw FATX
    /// images, not Xbox XISOs, and the extension is the only cheap signal.
    /// </summary>
    /// <param name="path">Image path, or null.</param>
    /// <returns>True for a <c>.bin</c> image.</returns>
    public static bool IsChihiroImage(string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
               && Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindFirmwareDirectory(EmulatorSettings settings)
    {
        string? core = XemuPaths.ResolveCore(settings.XemuCorePath, settings.CoreSelection);
        return XemuPaths.FindFirmwareDirectory(core);
    }

    private static string ResolveChihiro(string directory, string fileName, string? firmwareDirectory)
    {
        string resolved = string.IsNullOrWhiteSpace(directory) ? firmwareDirectory ?? string.Empty : directory;
        return string.IsNullOrWhiteSpace(resolved) ? string.Empty : Path.Combine(resolved, fileName);
    }

    private static string ResolveChihiroOptional(string directory, string fileName, string? firmwareDirectory)
    {
        string path = ResolveChihiro(directory, fileName, firmwareDirectory);
        return File.Exists(path) ? path : string.Empty;
    }

    private static string ResolveChihiroDiscKey(EmulatorSettings settings, string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)
            || settings.Chihiro.DiscKeys is not { } keys
            || !keys.TryGetValue(imagePath, out string? key)
            || string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        return key;
    }

    /// <summary>
    /// Builds the folder that isolates one title's shader and pipeline caches.
    /// The title id is preferred; a disc path falls back to a sanitized name
    /// plus a stable hash, and the dashboard uses a fixed folder. The XBE
    /// timestamp and image size extend the key so a changed executable starts
    /// with a fresh cache instead of reusing stale shaders.
    /// </summary>
    /// <param name="titleId">XBE certificate title id, or 0 when unknown.</param>
    /// <param name="discPath">Disc image path, or null for the dashboard.</param>
    /// <param name="xbeTimestamp">XBE header timestamp, or 0 when unknown.</param>
    /// <param name="xbeImageSize">XBE header image size, or 0 when unknown.</param>
    /// <returns>A filesystem-safe cache folder name.</returns>
    internal static string CacheNamespace(
        uint titleId,
        string? discPath,
        uint xbeTimestamp = 0,
        uint xbeImageSize = 0)
    {
        if (titleId != 0)
        {
            string titleFolder =
                "title-" + titleId.ToString("X8", CultureInfo.InvariantCulture);
            if (xbeTimestamp == 0 && xbeImageSize == 0)
            {
                return titleFolder;
            }

            return titleFolder
                   + "-" + xbeTimestamp.ToString("x8", CultureInfo.InvariantCulture)
                   + "-" + xbeImageSize.ToString("x8", CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(discPath))
        {
            return "dashboard";
        }

        string name = Directory.Exists(discPath)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(discPath))
            : Path.GetFileNameWithoutExtension(discPath);
        var builder = new StringBuilder(name.Length);
        foreach (char character in name)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        string sanitized = builder.ToString().Trim('-');
        if (sanitized.Length == 0)
        {
            sanitized = "disc";
        }
        else if (sanitized.Length > 48)
        {
            sanitized = sanitized[..48].TrimEnd('-');
        }

        ulong pathHash = 14695981039346656037UL;
        foreach (char character in discPath)
        {
            pathHash ^= char.ToLowerInvariant(character);
            pathHash *= 1099511628211UL;
        }

        string folder = sanitized + "-" + pathHash.ToString("x16", CultureInfo.InvariantCulture);
        if (xbeTimestamp == 0 && xbeImageSize == 0)
        {
            return folder;
        }

        return folder
               + "-" + xbeTimestamp.ToString("x8", CultureInfo.InvariantCulture)
               + "-" + xbeImageSize.ToString("x8", CultureInfo.InvariantCulture);
    }

    private static string HddFormatFor(string path)
    {
        if (path.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
        {
            return "qcow2";
        }

        if (path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".img", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            return "raw";
        }

        return "auto";
    }

    private static string Resolve(string configured, string? firmwareDirectory, string fileName)
    {
        // An empty setting means "use what ships beside the core"; a setting the
        // user typed is authoritative, so a missing file is reported rather than
        // silently replaced by a different image.
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        if (firmwareDirectory is null)
        {
            return configured;
        }

        string candidate = Path.Combine(firmwareDirectory, fileName);
        return File.Exists(candidate) ? candidate : configured;
    }
}
