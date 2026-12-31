using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace XGrid.Core.Xemu;

/// <summary>
/// Everything the xemu core needs to boot one console: the firmware images,
/// the storage media, the RAM size and the display surface geometry.
/// </summary>
/// <remarks>
/// The launcher writes these values into a generated <c>xemu.toml</c> so the
/// core never reads a user-edited configuration file, and so two launches can
/// never inherit each other's state. Paths must be absolute: the core resolves
/// relative paths against its own working directory, which the launcher owns.
/// </remarks>
public sealed record XemuLaunchSettings
{
    /// <summary>Gets the path to the xemu executable that provides the core.</summary>
    public string CorePath { get; init; } = string.Empty;

    /// <summary>Gets the MCPX boot ROM image (512 bytes, <c>mcpx_1.0.bin</c>).</summary>
    public string BootRomPath { get; init; } = string.Empty;

    /// <summary>Gets the flash ROM image (256 KB, <c>Complex_4627.bin</c>).</summary>
    public string FlashRomPath { get; init; } = string.Empty;

    /// <summary>Gets the persistent EEPROM image (256 bytes).</summary>
    public string EepromPath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the EEPROM region key: <c>auto</c>, <c>north_america</c>,
    /// <c>japan</c> or <c>europe</c>.
    /// </summary>
    public string EepromRegion { get; init; } = "auto";

    /// <summary>
    /// Gets the configured EEPROM region choice before auto resolution, or
    /// empty when <see cref="EepromRegion"/> is already the configured choice.
    /// </summary>
    public string EepromRegionChoice { get; init; } = string.Empty;

    /// <summary>
    /// Gets the EEPROM language key: <c>auto</c>, <c>english</c>,
    /// <c>japanese</c>, <c>german</c>, <c>french</c>, <c>spanish</c>,
    /// <c>italian</c>, <c>korean</c>, <c>chinese</c> or <c>portuguese</c>.
    /// </summary>
    public string EepromLanguage { get; init; } = "auto";

    /// <summary>
    /// Gets the EEPROM video-standard key: <c>auto</c>, <c>ntsc_m</c>,
    /// <c>ntsc_j</c>, <c>pal_i</c> or <c>pal_m</c>.
    /// </summary>
    public string EepromVideoStandard { get; init; } = "auto";

    /// <summary>
    /// Gets the configured EEPROM video-standard choice before auto
    /// resolution, or empty when <see cref="EepromVideoStandard"/> is already
    /// the configured choice.
    /// </summary>
    public string EepromVideoStandardChoice { get; init; } = string.Empty;

    /// <summary>
    /// Gets the EEPROM video-aspect key: <c>auto</c>, <c>normal</c>,
    /// <c>widescreen</c> or <c>letterbox</c>.
    /// </summary>
    public string EepromVideoAspect { get; init; } = "auto";

    /// <summary>Gets the 480p EEPROM video-flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromVideo480p { get; init; } = "auto";

    /// <summary>Gets the 720p EEPROM video-flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromVideo720p { get; init; } = "auto";

    /// <summary>Gets the 1080i EEPROM video-flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromVideo1080i { get; init; } = "auto";

    /// <summary>Gets the PAL-60 EEPROM video-flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromVideoPal60 { get; init; } = "auto";

    /// <summary>
    /// Gets the EEPROM audio-mode key: <c>auto</c>, <c>stereo</c>, <c>mono</c>
    /// or <c>surround</c>.
    /// </summary>
    public string EepromAudioMode { get; init; } = "auto";

    /// <summary>Gets the Dolby Digital (AC-3) flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromAudioAc3 { get; init; } = "auto";

    /// <summary>Gets the DTS flag key: <c>auto</c>, <c>on</c> or <c>off</c>.</summary>
    public string EepromAudioDts { get; init; } = "auto";

    /// <summary>
    /// Gets the EEPROM DVD-region key: <c>auto</c>, <c>free</c> or
    /// <c>region_1</c> through <c>region_8</c>.
    /// </summary>
    public string EepromDvdRegion { get; init; } = "auto";

    /// <summary>Gets the hard-disk image (raw or qcow2).</summary>
    public string HddPath { get; init; } = string.Empty;

    /// <summary>Gets the hard-disk block format: <c>auto</c>, <c>raw</c> or <c>qcow2</c>.</summary>
    public string HddFormat { get; init; } = "auto";

    /// <summary>
    /// Gets the qcow2 store used for Xbox snapshots when the hard-disk image
    /// cannot hold them (a raw or read-only image).
    /// </summary>
    public string SnapshotStorePath { get; init; } = string.Empty;

    /// <summary>Gets the disc image or extracted game folder inserted at power-on.</summary>
    public string DvdPath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the user-supplied community mods folder (<c>mods/</c> under the
    /// shell data folder), or an empty string when none is configured.
    /// </summary>
    public string ModsDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the selected Xbox console trainer files (<c>.etm</c>/<c>.xbtf</c>)
    /// armed for this launch. Trainers are injected before the title's entry
    /// point (primary core) or passed to xbased's <c>xcheat=</c> option (Core2).
    /// </summary>
    public IReadOnlyList<XemuTrainerSelection> TrainerSelections { get; init; } =
        Array.Empty<XemuTrainerSelection>();

    /// <summary>Gets a value indicating whether the selected core accepts trainer files.</summary>
    public bool TrainersSupported { get; init; } = true;

    /// <summary>
    /// Gets the enabled PNG/DDS texture pack folders for this launch, in
    /// priority order. The shell writes them to <c>xgrid-texture-packs.txt</c>
    /// and both cores load replacements through the shared texture pack module.
    /// </summary>
    public IReadOnlyList<string> TexturePackDirectories { get; init; } =
        Array.Empty<string>();

    /// <summary>
    /// Gets the folder the core writes canonical texture PNG dumps into when
    /// texture dumping is enabled for this title, or an empty string.
    /// </summary>
    public string TextureDumpDirectory { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the selected core accepts texture packs.</summary>
    public bool TexturePacksSupported { get; init; } = true;

    /// <summary>Gets the core flavor: <c>xgrid</c> (xemu lineage) or <c>xbased</c> (Core2).</summary>
    public string CoreFlavor { get; init; } = CoreFlavorXGrid;

    /// <summary>The xemu-lineage primary core key.</summary>
    public const string CoreFlavorXGrid = "xgrid";

    /// <summary>The xbased secondary core key.</summary>
    public const string CoreFlavorXBased = "xbased";

    /// <summary>The folder name Core2 uses for its save-state files under the working directory.</summary>
    public const string Core2StateDirectoryName = "savestates";

    /// <summary>Gets a value indicating whether this launch uses the xbased secondary core.</summary>
    public bool IsXBased => string.Equals(CoreFlavor, CoreFlavorXBased, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the folder where Core2 keeps its save-state files.</summary>
    public string Core2StateDirectory => Path.Combine(WorkingDirectory, Core2StateDirectoryName);

    /// <summary>Gets the machine: <c>xbox</c> or <c>chihiro</c>.</summary>
    public string Machine { get; init; } = MachineXbox;

    /// <summary>The Xbox machine key.</summary>
    public const string MachineXbox = "xbox";

    /// <summary>The Sega Chihiro machine key.</summary>
    public const string MachineChihiro = "chihiro";

    /// <summary>The default QEMU gdbstub TCP port.</summary>
    public const int DefaultGdbPort = 1234;

    /// <summary>Gets a value indicating whether this launch boots a Chihiro.</summary>
    public bool IsChihiro => string.Equals(Machine, MachineChihiro, StringComparison.Ordinal);

    /// <summary>Gets the Chihiro flash ROM image (<c>chihiro_xbox_bios.bin</c>).</summary>
    public string ChihiroBiosPath { get; init; } = string.Empty;

    /// <summary>Gets the Chihiro media-board flash image.</summary>
    public string ChihiroMediaboardPath { get; init; } = string.Empty;

    /// <summary>Gets the Chihiro QC EEPROM (<c>ic10_g24lc64.bin</c>).</summary>
    public string ChihiroIc10Path { get; init; } = string.Empty;

    /// <summary>Gets the Chihiro baseboard EEPROM (<c>ic11_24lc024.bin</c>).</summary>
    public string ChihiroIc11Path { get; init; } = string.Empty;

    /// <summary>Gets the Chihiro SC EEPROM (<c>pc20_g24lc64.bin</c>).</summary>
    public string ChihiroPc20Path { get; init; } = string.Empty;

    /// <summary>
    /// Gets the optional Chihiro network-board firmware (<c>ver1305.bin</c>).
    /// Network titles such as MJ2 and MJ3 check its version.
    /// </summary>
    public string ChihiroNetFirmwarePath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the MAME key ZIP that unlocks a direct Chihiro GD-ROM source
    /// (cue/bin, CHD or ZIP) mounted by the core, or an empty string when no
    /// key applies (XBOXOG ISO or FATX <c>.bin</c> netboot image).
    /// </summary>
    public string ChihiroDiscKeyPath { get; init; } = string.Empty;

    /// <summary>Gets the qcow2 file that holds the Chihiro snapshots.</summary>
    public string ChihiroSnapshotStorePath { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the cabinet is on free play.</summary>
    public bool ChihiroFreePlay { get; init; }

    /// <summary>Gets the cabinet region (<c>auto</c>, <c>jp</c>, <c>us</c>, <c>ex</c>).</summary>
    public string ChihiroRegion { get; init; } = "ex";

    /// <summary>Gets the DIMM size (<c>auto</c>, <c>128</c>, <c>256</c>, <c>512</c>, <c>1024</c>).</summary>
    public string ChihiroDimmSize { get; init; } = "auto";

    /// <summary>Gets the media-board type (<c>auto</c>, <c>type1</c>, <c>type3</c>).</summary>
    public string ChihiroBoardType { get; init; } = "auto";

    /// <summary>Gets a value indicating whether drive-board force feedback is sent to a gamepad.</summary>
    public bool ChihiroForceFeedback { get; init; }

    /// <summary>Gets the force-feedback strength, 0 to 200 percent.</summary>
    public int ChihiroFfbStrength { get; init; } = 100;

    /// <summary>Gets a value indicating whether the wheel's force direction is inverted.</summary>
    public bool ChihiroFfbInvert { get; init; }

    /// <summary>Gets the wheel's damping share, 0 to 100 percent.</summary>
    public int ChihiroWheelWeight { get; init; } = 40;

    /// <summary>Gets a value indicating whether the wheel centers itself.</summary>
    public bool ChihiroWheelAutocenter { get; init; } = true;

    /// <summary>Gets the self-centering strength, 0 to 100 percent.</summary>
    public int ChihiroWheelAutocenterStrength { get; init; } = 50;

    /// <summary>Gets a value indicating whether pointer devices aim separately.</summary>
    public bool ChihiroPointerDevices { get; init; }

    /// <summary>Gets the device name pinned to player 1, or empty for automatic.</summary>
    public string ChihiroPointerP1 { get; init; } = string.Empty;

    /// <summary>Gets the device name pinned to player 2, or empty for automatic.</summary>
    public string ChihiroPointerP2 { get; init; } = string.Empty;

    /// <summary>Gets the Chihiro cabinet key and mouse bindings.</summary>
    public ChihiroJvsSettings ChihiroJvs { get; init; } = new();

    /// <summary>Gets the player-2 cabinet key, mouse and aim bindings.</summary>
    public ChihiroJvsP2Settings ChihiroJvsP2 { get; init; } = new();

    /// <summary>Gets the cabinet gamepad selection and button map.</summary>
    public ChihiroGamepadSettings ChihiroGamepad { get; init; } = new();

    /// <summary>Gets the card-reader files and the reader enable switch.</summary>
    public ChihiroCardReaderSettings ChihiroCardReader { get; init; } = new();

    /// <summary>Gets a value indicating whether the linked-cabinet relay runs.</summary>
    public bool ChihiroLinkEnabled { get; init; }

    /// <summary>Gets the number of linked cabinets (2 to 4).</summary>
    public int ChihiroLinkCabinets { get; init; } = 2;

    /// <summary>Gets this cabinet's number (1 to <see cref="ChihiroLinkCabinets"/>).</summary>
    public int ChihiroLinkCabinet { get; init; } = 1;

    /// <summary>Gets the host cabinet's address; empty on cabinet 1.</summary>
    public string ChihiroLinkHost { get; init; } = string.Empty;

    /// <summary>Gets the relay's base TCP port.</summary>
    public int ChihiroLinkPort { get; init; } = 9100;

    /// <summary>
    /// Gets a value indicating whether the guest Ethernet is bridged to the
    /// shell's network-play tunnel instead of the core's NAT backend.
    /// </summary>
    public bool NetplayEnabled { get; init; }

    /// <summary>Gets the loopback UDP port the core receives Ethernet frames on.</summary>
    public int NetplayBindPort { get; init; }

    /// <summary>Gets the loopback UDP port the shell's netplay bridge listens on.</summary>
    public int NetplayBridgePort { get; init; }

    /// <summary>
    /// Gets a value indicating whether the selected core manifest supports the
    /// shell's System Link Ethernet tunnel.
    /// </summary>
    public bool SystemLinkTunnelSupported { get; init; } = true;

    /// <summary>The ordinary direct/core-NAT network profile.</summary>
    public const string NetworkProfileDefault = "default";

    /// <summary>The System Link lobby-bridge network profile.</summary>
    public const string NetworkProfileSystemLink = "systemLink";

    /// <summary>The Xbox Live through Insignia network profile.</summary>
    public const string NetworkProfileInsignia = "insignia";

    /// <summary>The LAN adapter profile backed by the core pcap network backend.</summary>
    public const string NetworkProfileLan = "lan";

    /// <summary>Maximum NAT port-forward rules supported by the secondary core.</summary>
    public const int Core2MaxNatForwardPorts = 32;

    /// <summary>
    /// Gets the network profile selected for this launch: <c>default</c>,
    /// <c>systemLink</c>, <c>insignia</c> or <c>lan</c>.
    /// </summary>
    public string NetworkProfile { get; init; } = NetworkProfileDefault;

    /// <summary>
    /// Gets the guest-visible DNS resolver for the core NAT when the Insignia
    /// profile is active, or an empty string for the core default.
    /// </summary>
    public string NetworkDns { get; init; } = string.Empty;

    /// <summary>
    /// Gets the libpcap/Npcap adapter name used when the LAN adapter profile is
    /// active, or an empty string.
    /// </summary>
    public string PcapInterface { get; init; } = string.Empty;

    /// <summary>
    /// Gets the host port forwards applied by the core's user-mode NAT. The
    /// list is empty when no forwarding rules are configured or when a System
    /// Link or pcap profile replaces the NAT.
    /// </summary>
    public IReadOnlyList<XemuPortForward> NatForwardPorts { get; init; } =
        Array.Empty<XemuPortForward>();

    /// <summary>
    /// Gets the guest RAM size in megabytes (64 retail, 128 debug kit, 256
    /// experimental).
    /// </summary>
    public int RamMb { get; init; } = 64;

    /// <summary>Gets the initial window width in physical pixels.</summary>
    public int WindowWidth { get; init; } = 640;

    /// <summary>Gets the initial window height in physical pixels.</summary>
    public int WindowHeight { get; init; } = 480;

    /// <summary>
    /// Gets a value indicating whether the core opens the QEMU gdbstub for
    /// this launch. Off by default.
    /// </summary>
    public bool GdbEnabled { get; init; }

    /// <summary>Gets the TCP port the gdbstub listens on.</summary>
    public int GdbPort { get; init; } = DefaultGdbPort;

    /// <summary>
    /// Gets a value indicating whether the guest starts paused and waits for
    /// a debugger to continue it.
    /// </summary>
    public bool GdbStartPaused { get; init; }

    /// <summary>
    /// Gets a value indicating whether the gdbstub may listen on non-loopback
    /// interfaces. Off by default.
    /// </summary>
    public bool GdbAllowRemote { get; init; }

    /// <summary>
    /// Gets a value indicating whether the core waits for vertical sync.
    /// Disabled by default: the shell owns presentation pacing and a blocked
    /// swap is lost guest time.
    /// </summary>
    public bool VSync { get; init; }

    /// <summary>Gets the core renderer: <c>OPENGL</c>, <c>VULKAN</c> or <c>NULL</c>.</summary>
    public string Renderer { get; init; } = "OPENGL";

    /// <summary>
    /// Gets the Vulkan presentation mode: <c>auto</c>, <c>vsync</c>,
    /// <c>mailbox</c>, <c>immediate</c> or <c>vrr</c>.
    /// </summary>
    public string PresentMode { get; init; } = "auto";

    /// <summary>
    /// Gets the exact Vulkan physical device name to prefer, or an empty
    /// string to use the first compatible device.
    /// </summary>
    public string PreferredVulkanDevice { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether Vulkan HDR output is requested.</summary>
    public bool Hdr { get; init; }

    /// <summary>
    /// Gets a value indicating whether the core accepts the HDR launch
    /// options. Secondary-core manifests gate <c>hdr</c>.
    /// </summary>
    public bool HdrSupported { get; init; } = true;

    /// <summary>Gets the HDR output format (<c>hdr10</c> or <c>scrg</c>).</summary>
    public string HdrFormat { get; init; } = "hdr10";

    /// <summary>Gets the HDR paper-white level in nits.</summary>
    public int HdrPaperWhiteNits { get; init; } = 200;

    /// <summary>Gets the HDR peak-white level in nits.</summary>
    public int HdrPeakNits { get; init; } = 1000;

    /// <summary>Gets the HDR tone-map (<c>clip</c> or <c>soft</c>).</summary>
    public string HdrToneMap { get; init; } = "clip";

    /// <summary>Gets the internal surface scale (1-8).</summary>
    public int SurfaceScale { get; init; } = 1;

    /// <summary>Gets the final-blit brightness percentage (-100 to 100).</summary>
    public int Brightness { get; init; }

    /// <summary>Gets the final-blit contrast percentage (-100 to 100).</summary>
    public int Contrast { get; init; }

    /// <summary>Gets the final-blit saturation percentage (-100 to 100).</summary>
    public int Saturation { get; init; }

    /// <summary>Gets the display gamma percentage (50 to 300; 100 is neutral).</summary>
    public int Gamma { get; init; } = 100;

    /// <summary>Gets a value indicating whether the core uses integer picture scaling.</summary>
    public bool IntegerScale { get; init; }

    /// <summary>Gets the signed overscan percentage (-20 to 20).</summary>
    public int Overscan { get; init; }

    /// <summary>Gets the left crop in console pixels (0 to 96).</summary>
    public int CropLeft { get; init; }

    /// <summary>Gets the right crop in console pixels (0 to 96).</summary>
    public int CropRight { get; init; }

    /// <summary>Gets the top crop in console pixels (0 to 72).</summary>
    public int CropTop { get; init; }

    /// <summary>Gets the bottom crop in console pixels (0 to 72).</summary>
    public int CropBottom { get; init; }

    /// <summary>Gets host-forced anisotropic filtering (0, 2, 4, 8 or 16).</summary>
    public int Anisotropy { get; init; }

    /// <summary>Gets a value indicating whether presentation FXAA is enabled.</summary>
    public bool Fxaa { get; init; }

    /// <summary>Gets the downsampling target (0 off, 1, 2 or 4).</summary>
    public int Downsample { get; init; }

    /// <summary>Gets the Vulkan shader preset path (.slangp), or empty.</summary>
    public string ShaderPreset { get; init; } = string.Empty;

    /// <summary>Gets the Vulkan shader preset parameter list, or empty.</summary>
    public string ShaderPresetParams { get; init; } = string.Empty;

    /// <summary>
    /// Gets an explicit librashader runtime library path, or an empty string to
    /// search beside the core and on the platform library path.
    /// </summary>
    public string ShaderRuntimePath { get; init; } = string.Empty;

    /// <summary>Gets the core texture filtering: <c>linear</c> or <c>nearest</c>.</summary>
    public string Filtering { get; init; } = "linear";

    /// <summary>Gets the core window startup-size key.</summary>
    public string StartupSize { get; init; } = "640x480";

    /// <summary>Gets a value indicating whether the core starts fullscreen.</summary>
    public bool FullscreenOnStartup { get; init; }

    /// <summary>Gets a value indicating whether fullscreen is exclusive.</summary>
    public bool FullscreenExclusive { get; init; }

    /// <summary>Gets the aspect-ratio mode: <c>native</c>, <c>auto</c>, <c>4x3</c> or <c>16x9</c>.</summary>
    public string AspectRatio { get; init; } = "auto";

    /// <summary>Gets the fit mode: <c>center</c>, <c>scale</c> or <c>stretch</c>.</summary>
    public string Fit { get; init; } = "scale";

    /// <summary>Gets a value indicating whether the APU DSP (guest audio microcode) runs.</summary>
    public bool AudioDsp { get; init; } = true;

    /// <summary>Gets a value indicating whether the DSP JIT is used.</summary>
    public bool AudioDspJit { get; init; }

    /// <summary>Gets a value indicating whether HRTF filtering is applied.</summary>
    public bool Hrtf { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the APU's six speaker channels are
    /// sent to a 5.1 host device instead of a stereo fold.
    /// </summary>
    public bool AudioSurround { get; init; }

    /// <summary>Gets the output volume limit (0-1).</summary>
    public double VolumeLimit { get; init; } = 1.0;

    /// <summary>Gets the voice-processor worker count (0 = auto).</summary>
    public int VoiceWorkers { get; init; }

    /// <summary>Gets the host audio backend key the core registered.</summary>
    public string AudioBackend { get; init; } = AudioBackends.Auto;

    /// <summary>
    /// Gets the backend-specific output device. DirectSound uses a device GUID;
    /// PulseAudio, PipeWire, ALSA, OSS, sndio and JACK use their own device or
    /// server name. Empty follows the system default.
    /// </summary>
    public string AudioDevice { get; init; } = string.Empty;

    /// <summary>
    /// Gets the WASAPI shared-mode latency in milliseconds. Ten and twenty use
    /// the Windows low-latency engine when the endpoint supports it; fifty
    /// keeps the stable default buffer.
    /// </summary>
    public int AudioLatencyMilliseconds { get; init; } = 50;

    /// <summary>Gets the WAV capture path when <see cref="AudioBackend"/> is <c>wav</c>.</summary>
    public string AudioWavPath { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the boot animation is skipped.</summary>
    public bool SkipBootAnimation { get; init; }

    /// <summary>Gets a value indicating whether the core uses hardware FPU emulation.</summary>
    public bool HardFpu { get; init; } = true;

    /// <summary>Gets a value indicating whether the core caches compiled shaders to disk.</summary>
    public bool CacheShaders { get; init; } = true;

    /// <summary>
    /// Gets the CPU clock cap: <c>off</c> (uncapped), <c>stock</c> (733 MHz)
    /// or <c>boost</c> (1.4 GHz).
    /// </summary>
    public string CpuClock { get; init; } = XemuCpuClock.Off;

    /// <summary>
    /// Gets a value indicating whether the core accepts the CPU clock cap.
    /// Secondary-core manifests gate <c>cpu-clock</c>.
    /// </summary>
    public bool CpuClockSupported { get; init; } = true;

    /// <summary>
    /// Gets the number of decoded disc blocks prefetched for CHD, CCI and
    /// ZArchive images; zero disables read-ahead.
    /// </summary>
    public int MediaReadahead { get; init; } = 2;

    /// <summary>
    /// Gets a value indicating whether the core accepts the disc read-ahead
    /// setting. Secondary-core manifests gate <c>media-readahead</c>.
    /// </summary>
    public bool MediaReadaheadSupported { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the core can boot the Xbox dashboard
    /// from its hard disk without a disc. Secondary-core manifests gate
    /// <c>dashboard</c>.
    /// </summary>
    public bool DashboardSupported { get; init; } = true;

    /// <summary>
    /// Gets the AV pack the core reports: <c>hdtv</c>, <c>scart</c>, <c>vga</c>,
    /// <c>rfu</c>, <c>svideo</c>, <c>composite</c> or <c>none</c>.
    /// </summary>
    public string AvPack { get; init; } = "hdtv";

    /// <summary>
    /// Gets a value indicating whether the core's own menu bar is visible.
    /// Hidden by default: the shell is the menu, and the core should not draw
    /// chrome inside its game window.
    /// </summary>
    public bool ShowMenuBar { get; init; }

    /// <summary>
    /// Gets the shared-section name the core should publish frames into, or an
    /// empty string to let the core show its own window.
    /// </summary>
    public string DisplaySinkName { get; init; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the display sink should publish only
    /// its 32-byte header and frame counter. Headless benchmarks select this
    /// so the core does not read back or copy a picture nobody consumes.
    /// </summary>
    public bool DisplaySinkCountersOnly { get; init; }

    /// <summary>
    /// Gets the shared-section name (Windows) or file path (POSIX) the core
    /// should read its pads from, or an empty string to use SDL input.
    /// </summary>
    public string InputSinkName { get; init; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the shell wants mouse motion and buttons
    /// from the core game window for its mouse stick or mouse button bindings.
    /// </summary>
    public bool MouseCaptureRequested { get; init; }

    /// <summary>
    /// Gets a value indicating whether the core may auto-bind SDL gamepads to
    /// the Xbox USB controller ports. Chihiro cabinets disable this because
    /// their own USB devices occupy the same bus.
    /// </summary>
    public bool InputAutoBind { get; init; } = true;

    /// <summary>
    /// Gets the emulated controller kind for each Xbox port, in port order:
    /// <c>gamepad</c>, <c>controller_s</c>, <c>steering_wheel</c>,
    /// <c>light_gun</c> or <c>steel_battalion</c>.
    /// </summary>
    public string[] ControllerKinds { get; init; } = XemuControllerKinds.Defaults();

    /// <summary>
    /// Gets a value indicating whether the core accepts the controller-kind
    /// launch option. Secondary-core manifests gate `controller-kinds`.
    /// </summary>
    public bool ControllerKindsSupported { get; init; } = true;

    /// <summary>Gets the number of memory-unit slots (four players, A and B).</summary>
    public const int MemoryCardSlotCount = 8;

    /// <summary>
    /// Gets the memory-unit image paths, player-major: index 0 is player 1
    /// slot A, index 1 is player 1 slot B, and so on.
    /// </summary>
    public string[] MemoryCards { get; init; } = new string[MemoryCardSlotCount];

    /// <summary>
    /// Gets a value indicating whether the core accepts memory-unit image
    /// paths. Secondary-core manifests gate `memory-units`.
    /// </summary>
    public bool MemoryUnitsSupported { get; init; } = true;

    /// <summary>
    /// Gets the player-major controller expansion slot that holds an Xbox Live
    /// Communicator, or -1 when no headset is attached.
    /// </summary>
    public int CommunicatorSlot { get; init; } = -1;

    /// <summary>Gets a value indicating whether the headset microphone is captured.</summary>
    public bool CommunicatorMicrophoneEnabled { get; init; } = true;

    /// <summary>Gets the headset microphone gain (0 to 2).</summary>
    public double CommunicatorMicrophoneGain { get; init; } = 1.0;

    /// <summary>Gets a value indicating whether the headset earpiece plays voice output.</summary>
    public bool CommunicatorEarpieceEnabled { get; init; } = true;

    /// <summary>Gets the headset earpiece gain (0 to 2).</summary>
    public double CommunicatorEarpieceGain { get; init; } = 1.0;


    /// <summary>Gets the directory that holds the generated config and the core log.</summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the directory the core writes its own screenshots to. Empty
    /// leaves the core's own default (its working directory).
    /// </summary>
    public string ScreenshotDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the directory the core keeps renderer shader caches in (OpenGL and
    /// Vulkan pipeline/shader caches). Empty leaves the core's own default.
    /// </summary>
    public string ShaderCacheDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the presentation filter the core applies in its final blit. The
    /// shell selects it; it never processes picture pixels.
    /// </summary>
    public string PresentationFilter { get; init; } = XemuPresentationFilter.Nearest;

    /// <summary>Gets a value indicating whether the core draws the frame-rate overlay.</summary>
    public bool FpsOverlay { get; init; }

    /// <summary>Gets a value indicating whether the core draws the diagnostics overlay.</summary>
    public bool DiagnosticOverlay { get; init; }

    /// <summary>Gets a value indicating whether the core draws the stats overlay.</summary>
    public bool StatsOverlay { get; init; }

    /// <summary>Gets a value indicating whether the core draws the input display overlay.</summary>
    public bool InputOverlay { get; init; }

    /// <summary>Gets the overlay corner: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.</summary>
    public int OverlayPosition { get; init; }

    /// <summary>Gets the overlay glyph scale: 0 automatic, 1 to 4 fixed.</summary>
    public int OverlayScale { get; init; }

    /// <summary>Gets the overlay background opacity, 20 to 100 percent.</summary>
    public int OverlayOpacity { get; init; } = 75;

    /// <summary>Gets the overlay detail level: 0 compact, 1 standard, 2 full.</summary>
    public int OverlayDetail { get; init; } = 1;

    /// <summary>Gets the minimum overlay update interval in milliseconds.</summary>
    public int OverlayUpdateMilliseconds { get; init; } = 250;

    /// <summary>Gets the overlay margin from the picture edge in pixels.</summary>
    public int OverlayMargin { get; init; } = 12;

    /// <summary>
    /// Gets a value indicating whether the core process should run at high
    /// priority. The shell applies this on Windows and leaves the default
    /// priority when the host rejects the request.
    /// </summary>
    public bool HighPriorityCore { get; init; }

    /// <summary>
    /// Gets the presented frame-rate limit. -1 is Auto (follow the active
    /// display refresh); 0 is unlimited (the historical behavior); 1..1000 caps
    /// how often the core presents the latest frame.
    /// </summary>
    public int FrameRateLimit { get; init; }

    /// <summary>
    /// Gets a value indicating whether the core drops missed presentation
    /// deadlines instead of presenting them in a burst. Applies with a limit.
    /// </summary>
    public bool FrameSkip { get; init; } = true;

    private static bool MediaPathExists(string path)
    {
        if (File.Exists(path))
        {
            return true;
        }

        if (!Directory.Exists(path))
        {
            return false;
        }

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (string candidate in Directory.EnumerateFiles(path, "*", options))
            {
                if (string.Equals(
                        Path.GetFileName(candidate),
                        "default.xbe",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            return false;
        }

        return false;
    }

    private static readonly HashSet<string> StartupSizes = new(StringComparer.Ordinal)
    {
        "last_used",
        "640x480",
        "720x480",
        "1280x720",
        "1280x800",
        "1280x960",
        "1920x1080",
        "2560x1440",
        "2560x1600",
        "2560x1920",
        "3840x2160",
    };

    /// <summary>
    /// Returns the configuration problems that would stop the core from
    /// booting, as human-readable messages. Empty means valid.
    /// </summary>
    /// <returns>Validation messages, one per problem.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        RequireFile(errors, "core executable", CorePath);
        if (ControllerKinds.Length != XemuControllerKinds.PortCount)
        {
            errors.Add($"Controller kinds must list {XemuControllerKinds.PortCount} ports.");
        }
        else
        {
            for (int port = 0; port < ControllerKinds.Length; port++)
            {
                if (!XemuControllerKinds.IsValid(ControllerKinds[port]))
                {
                    errors.Add($"Unknown controller type '{ControllerKinds[port]}' for port {port + 1}.");
                }
            }
        }

        if (IsXBased)
        {
            if (IsChihiro)
            {
                errors.Add("The secondary xbased core does not support Sega Chihiro yet.");
            }

            if (RamMb is not (64 or 128))
            {
                errors.Add($"The secondary xbased core supports 64 or 128 MB guest RAM, not {RamMb}.");
            }

            if (string.IsNullOrWhiteSpace(DvdPath))
            {
                if (!DashboardSupported)
                {
                    errors.Add("The secondary xbased core needs a disc image or game folder.");
                }
            }
            else if (!MediaPathExists(DvdPath))
            {
                errors.Add($"The disc image or game folder does not exist: {DvdPath}");
            }

            if (GdbEnabled)
            {
                errors.Add("The secondary xbased core does not support the gdbstub yet.");
            }

            if (Hdr && !HdrSupported)
            {
                errors.Add("The secondary xbased core does not support HDR output yet.");
            }

            if (!CpuClockSupported && !string.Equals(CpuClock, XemuCpuClock.Off, StringComparison.Ordinal))
            {
                errors.Add("The secondary xbased core does not support the CPU clock cap yet.");
            }

            if (!MediaReadaheadSupported && MediaReadahead != 2)
            {
                errors.Add("The secondary xbased core does not support disc read-ahead.");
            }

            if (AudioBackend is not (AudioBackends.Auto or AudioBackends.None or AudioBackends.Sdl or AudioBackends.Wav))
            {
                errors.Add($"The secondary xbased core uses SDL audio and cannot use the {AudioBackend} backend.");
            }

            if (!string.IsNullOrWhiteSpace(AudioDevice)
                && (AudioBackend is AudioBackends.None or AudioBackends.Wav))
            {
                errors.Add("The secondary xbased core uses no output device with the Null or WAV audio backend.");
            }

            if (AudioDevice.Length > 255)
            {
                errors.Add("The secondary xbased core audio device name cannot exceed 255 characters.");
            }

            if (!HardFpu)
            {
                errors.Add("The secondary xbased core requires hardware FPU emulation.");
            }

            if (!AudioDsp)
            {
                errors.Add("The secondary xbased core always runs the audio DSP.");
            }

            if (!IsCore2PresentationFilter(PresentationFilter))
            {
                errors.Add($"The secondary xbased core does not implement the '{PresentationFilter}' presentation filter.");
            }

            if (!MemoryUnitsSupported)
            {
                for (int index = 0; index < MemoryCards.Length; index++)
                {
                    if (!string.IsNullOrWhiteSpace(MemoryCards[index]))
                    {
                        errors.Add("The secondary xbased core does not support memory-card image paths yet.");
                        break;
                    }
                }
            }

            if (CommunicatorSlot is not (-1 or 0))
            {
                errors.Add("The secondary xbased core supports the Communicator only in player 1 slot A.");
            }

            if (!SystemLinkTunnelSupported
                && (NetplayEnabled || string.Equals(NetworkProfile, NetworkProfileSystemLink, StringComparison.Ordinal)))
            {
                errors.Add("The secondary xbased core does not support the shell's System Link tunnel yet.");
            }

            if (NatForwardPorts.Count > Core2MaxNatForwardPorts)
            {
                errors.Add(
                    $"The secondary xbased core supports at most {Core2MaxNatForwardPorts} NAT port-forward rules.");
            }

            if (!string.IsNullOrWhiteSpace(PcapInterface))
            {
                errors.Add("The secondary xbased core does not support a pcap adapter yet.");
            }

            ValidateEepromProfile(errors);
        }
        else if (IsChihiro)
        {
            RequireFile(errors, "Chihiro BIOS", ChihiroBiosPath);
            RequireFile(errors, "media-board flash", ChihiroMediaboardPath);
            RequireFile(errors, "QC EEPROM (ic10)", ChihiroIc10Path);
            RequireFile(errors, "baseboard EEPROM (ic11)", ChihiroIc11Path);
            RequireFile(errors, "SC EEPROM (pc20)", ChihiroPc20Path);
            if (string.IsNullOrWhiteSpace(DvdPath))
            {
                errors.Add("The Chihiro game image is not set.");
            }
            else if (!File.Exists(DvdPath))
            {
                errors.Add($"The Chihiro game image does not exist: {DvdPath}");
            }

            if (!string.IsNullOrWhiteSpace(ChihiroDiscKeyPath)
                && !File.Exists(ChihiroDiscKeyPath))
            {
                errors.Add($"The Chihiro key archive was not found: {ChihiroDiscKeyPath}");
            }

            if (ChihiroLinkEnabled)
            {
                if (ChihiroLinkCabinets is < 2 or > 4)
                {
                    errors.Add($"The cabinet link needs 2 to 4 cabinets, not {ChihiroLinkCabinets}.");
                }

                if (ChihiroLinkCabinet < 1 || ChihiroLinkCabinet > ChihiroLinkCabinets)
                {
                    errors.Add($"Cabinet {ChihiroLinkCabinet} is outside 1..{ChihiroLinkCabinets}.");
                }

                if (ChihiroLinkPort is < 1 or > 65531)
                {
                    errors.Add($"The cabinet link port must be 1 to 65531, not {ChihiroLinkPort}.");
                }

                if (ChihiroLinkCabinet > 1 && string.IsNullOrWhiteSpace(ChihiroLinkHost))
                {
                    errors.Add("The cabinet link needs the host cabinet's address.");
                }
            }

            if (ChihiroRegion is not ("auto" or "jp" or "us" or "ex"))
            {
                errors.Add($"Unknown Chihiro region '{ChihiroRegion}'.");
            }

            if (ChihiroDimmSize is not ("auto" or "128" or "256" or "512" or "1024"))
            {
                errors.Add($"Unknown Chihiro DIMM size '{ChihiroDimmSize}'.");
            }

            if (ChihiroBoardType is not ("auto" or "type1" or "type3"))
            {
                errors.Add($"Unknown Chihiro media-board type '{ChihiroBoardType}'.");
            }

            if (ChihiroFfbStrength is < 0 or > 200)
            {
                errors.Add($"Chihiro force feedback must be 0 to 200%, not {ChihiroFfbStrength}%.");
            }

            if (ChihiroWheelWeight is < 0 or > 100)
            {
                errors.Add($"Chihiro wheel weight must be 0 to 100%, not {ChihiroWheelWeight}%.");
            }

            if (ChihiroWheelAutocenterStrength is < 0 or > 100)
            {
                errors.Add($"Chihiro wheel autocenter must be 0 to 100%, not {ChihiroWheelAutocenterStrength}%.");
            }

            if (ChihiroJvsP2.AimSpeed is < 0 or > 400)
            {
                errors.Add($"Player 2's aim speed must be 0 to 400%, not {ChihiroJvsP2.AimSpeed}%.");
            }

            if (ChihiroJvs.Profile is not ("hotd3" or "vc3" or "gs" or "ctx" or "or2"
                                           or "ok" or "wmmt2" or "gundam"))
            {
                errors.Add($"Unknown Chihiro cabinet profile '{ChihiroJvs.Profile}'.");
            }
        }
        else
        {
            RequireFile(errors, "MCPX boot ROM", BootRomPath);
            RequireFile(errors, "flash ROM", FlashRomPath);
            RequireFile(errors, "EEPROM image", EepromPath);
            RequireFile(errors, "hard-disk image", HddPath);
            if (HddFormat is not ("auto" or "raw" or "qcow2"))
            {
                errors.Add($"Unknown hard-disk format '{HddFormat}'.");
            }

            if (!string.IsNullOrWhiteSpace(DvdPath) && !MediaPathExists(DvdPath))
            {
                errors.Add($"The disc image or game folder does not exist: {DvdPath}");
            }

            ValidateEepromProfile(errors);
        }

        if (RamMb is not (64 or 128 or 256))
        {
            errors.Add($"Guest RAM must be 64, 128 or 256 MB, not {RamMb}.");
        }

        if (MediaReadahead is < 0 or > 4)
        {
            errors.Add($"Disc read-ahead must be 0 to 4 blocks, not {MediaReadahead}.");
        }

        if (!XemuCpuClock.IsKnown(CpuClock))
        {
            errors.Add($"Unknown CPU clock '{CpuClock}'.");
        }

        if (WindowWidth < 64 || WindowHeight < 64)
        {
            errors.Add($"The window must be at least 64x64 pixels (got {WindowWidth}x{WindowHeight}).");
        }

        if (GdbEnabled && (GdbPort is < 1 or > 65535))
        {
            errors.Add($"The gdbstub port must be 1 to 65535, not {GdbPort}.");
        }

        if (NetworkProfile is not (NetworkProfileDefault or NetworkProfileSystemLink or NetworkProfileInsignia or NetworkProfileLan))
        {
            errors.Add($"Unknown network profile '{NetworkProfile}'.");
        }

        if (!string.IsNullOrWhiteSpace(NetworkDns)
            && (!IPAddress.TryParse(NetworkDns.Trim(), out IPAddress? dnsAddress)
                || dnsAddress.AddressFamily != AddressFamily.InterNetwork))
        {
            errors.Add($"The network DNS resolver must be an IPv4 address, not '{NetworkDns}'.");
        }

        if (string.Equals(NetworkProfile, NetworkProfileInsignia, StringComparison.Ordinal))
        {
            if (IsChihiro)
            {
                errors.Add("The Insignia network profile is only available for Xbox titles.");
            }

            if (NetplayEnabled)
            {
                errors.Add("System Link and Insignia are mutually exclusive for one launch.");
            }
        }

        if (string.Equals(NetworkProfile, NetworkProfileLan, StringComparison.Ordinal))
        {
            if (IsChihiro)
            {
                errors.Add("The LAN adapter network profile is only available for Xbox titles.");
            }

            if (NetplayEnabled)
            {
                errors.Add("System Link and LAN adapter are mutually exclusive for one launch.");
            }

            if (!IsXBased && string.IsNullOrWhiteSpace(PcapInterface))
            {
                errors.Add("The LAN adapter network profile needs an adapter name.");
            }
        }

        foreach (XemuPortForward forward in NatForwardPorts)
        {
            if (forward.HostPort is < 1 or > 65535 || forward.GuestPort is < 1 or > 65535)
            {
                errors.Add(
                    $"NAT port forwards need host and guest ports from 1 to 65535 (got {forward.HostPort} -> {forward.GuestPort}).");
            }

            if (forward.Protocol is not ("tcp" or "udp"))
            {
                errors.Add($"Unknown NAT port-forward protocol '{forward.Protocol}'.");
            }
        }

        if (NetplayEnabled)
        {
            if (IsChihiro)
            {
                errors.Add("Network play is available for Xbox System Link titles, not Chihiro.");
            }

            if (NetplayBindPort is < 1 or > 65535
                || NetplayBridgePort is < 1 or > 65535
                || NetplayBindPort == NetplayBridgePort)
            {
                errors.Add(
                    $"The network-play ports must be two different UDP ports (got {NetplayBindPort} and {NetplayBridgePort}).");
            }
        }

        if (!string.Equals(Renderer, "OPENGL", StringComparison.Ordinal)
            && !string.Equals(Renderer, "VULKAN", StringComparison.Ordinal)
            && !string.Equals(Renderer, "NULL", StringComparison.Ordinal))
        {
            errors.Add($"Unknown renderer '{Renderer}'.");
        }

        if (!string.Equals(CoreFlavor, CoreFlavorXGrid, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(CoreFlavor, CoreFlavorXBased, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Unknown core flavor '{CoreFlavor}'.");
        }

        if (PresentMode is not ("auto" or "vsync" or "mailbox" or "immediate" or "vrr"))
        {
            errors.Add($"Unknown presentation mode '{PresentMode}'.");
        }

        if (HdrPaperWhiteNits is < 100 or > 1000)
        {
            errors.Add($"HDR paper white must be 100 to 1000 nits, not {HdrPaperWhiteNits}.");
        }

        if (HdrFormat is not ("hdr10" or "scrg"))
        {
            errors.Add($"Unknown HDR format '{HdrFormat}'.");
        }

        if (HdrPeakNits is < 400 or > 4000)
        {
            errors.Add($"HDR peak white must be 400 to 4000 nits, not {HdrPeakNits}.");
        }

        if (HdrToneMap is not ("clip" or "soft"))
        {
            errors.Add($"Unknown HDR tone-map '{HdrToneMap}'.");
        }

        if (SurfaceScale is < 1 or > 8)
        {
            errors.Add($"Surface scale must be between 1 and 8, not {SurfaceScale}.");
        }

        if (Brightness is < -100 or > 100)
        {
            errors.Add($"Brightness must be between -100 and 100, not {Brightness}.");
        }

        if (Contrast is < -100 or > 100)
        {
            errors.Add($"Contrast must be between -100 and 100, not {Contrast}.");
        }

        if (Saturation is < -100 or > 100)
        {
            errors.Add($"Saturation must be between -100 and 100, not {Saturation}.");
        }

        if (Gamma is < 50 or > 300)
        {
            errors.Add($"Gamma must be between 50 and 300 percent, not {Gamma}.");
        }

        if (Overscan is < -20 or > 20)
        {
            errors.Add($"Overscan must be between -20 and 20 percent, not {Overscan}.");
        }

        if (CropLeft is < 0 or > 96 || CropRight is < 0 or > 96)
        {
            errors.Add(
                $"Horizontal crop must be between 0 and 96 pixels, not left {CropLeft} / right {CropRight}.");
        }

        if (CropTop is < 0 or > 72 || CropBottom is < 0 or > 72)
        {
            errors.Add(
                $"Vertical crop must be between 0 and 72 pixels, not top {CropTop} / bottom {CropBottom}.");
        }

        if (Anisotropy is not (0 or 2 or 4 or 8 or 16))
        {
            errors.Add($"Unknown anisotropic filtering '{Anisotropy}x'.");
        }

        if (Downsample is not (0 or 1 or 2 or 4))
        {
            errors.Add($"Downsampling must be off, 1x, 2x or 4x, not {Downsample}.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(ShaderPreset) > 511)
        {
            errors.Add("The shader preset path must be at most 511 bytes.");
        }

        if (ShaderPreset.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            errors.Add("The shader preset path cannot contain NUL or line breaks.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(ShaderPresetParams) > 4095)
        {
            errors.Add("The shader preset parameters must be at most 4095 bytes.");
        }

        if (ShaderPresetParams.Contains('\0'))
        {
            errors.Add("The shader preset parameters cannot contain NUL.");
        }

        if (PreferredVulkanDevice.AsSpan().IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            errors.Add("The preferred Vulkan device cannot contain NUL or line breaks.");
        }

        if (ShaderRuntimePath.AsSpan().IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            errors.Add("The shader runtime path cannot contain NUL or line breaks.");
        }

        if (!string.Equals(Filtering, "linear", StringComparison.Ordinal)
            && !string.Equals(Filtering, "nearest", StringComparison.Ordinal))
        {
            errors.Add($"Unknown texture filtering '{Filtering}'.");
        }

        if (!StartupSizes.Contains(StartupSize))
        {
            errors.Add($"Unknown startup size '{StartupSize}'.");
        }

        if (!string.Equals(AspectRatio, "native", StringComparison.Ordinal)
            && !string.Equals(AspectRatio, "auto", StringComparison.Ordinal)
            && !string.Equals(AspectRatio, "4x3", StringComparison.Ordinal)
            && !string.Equals(AspectRatio, "16x9", StringComparison.Ordinal))
        {
            errors.Add($"Unknown aspect ratio '{AspectRatio}'.");
        }

        if (!string.Equals(Fit, "center", StringComparison.Ordinal)
            && !string.Equals(Fit, "scale", StringComparison.Ordinal)
            && !string.Equals(Fit, "stretch", StringComparison.Ordinal))
        {
            errors.Add($"Unknown fit mode '{Fit}'.");
        }

        if (VolumeLimit is < 0.0 or > 1.0)
        {
            errors.Add($"Audio volume must be between 0 and 1, not {VolumeLimit}.");
        }

        if (VoiceWorkers is < 0 or > 16)
        {
            errors.Add($"Audio worker count must be between 0 and 16, not {VoiceWorkers}.");
        }

        if (!AudioBackends.IsKnown(AudioBackend))
        {
            errors.Add($"Unknown audio backend '{AudioBackend}'.");
        }
        else if (!AudioBackends.IsAvailableOnThisHost(AudioBackend))
        {
            errors.Add($"The {AudioBackend} audio backend is not available on this platform.");
        }

        if (!string.IsNullOrEmpty(AudioDevice)
            && AudioDevice.AsSpan().IndexOfAny(",\r\n") >= 0)
        {
            errors.Add("The audio device name cannot contain a comma or a line break.");
        }

        if (AudioLatencyMilliseconds is not (10 or 20 or 50))
        {
            errors.Add($"WASAPI latency must be 10, 20 or 50 ms, not {AudioLatencyMilliseconds}.");
        }

        if (XemuPresentationFilter.ToCoreValue(PresentationFilter) < 0)
        {
            errors.Add($"Unknown presentation filter '{PresentationFilter}'.");
        }

        if (FrameRateLimit is < -1 or > 1000)
        {
            errors.Add(
                $"The frame-rate limit must be -1 (auto), 0 (unlimited) or 1 to 1000, not {FrameRateLimit}.");
        }

        if (OverlayPosition is < 0 or > 3)
        {
            errors.Add($"The overlay corner must be 0 to 3, not {OverlayPosition}.");
        }

        if (OverlayScale is < 0 or > 4)
        {
            errors.Add($"The overlay scale must be 0 (automatic) or 1 to 4, not {OverlayScale}.");
        }

        if (OverlayOpacity is < 20 or > 100)
        {
            errors.Add($"The overlay opacity must be 20 to 100 percent, not {OverlayOpacity}.");
        }

        if (OverlayDetail is < 0 or > 2)
        {
            errors.Add($"The overlay detail must be 0, 1 or 2, not {OverlayDetail}.");
        }

        if (OverlayUpdateMilliseconds is < 100 or > 2000)
        {
            errors.Add($"The overlay update interval must be 100 to 2000 ms, not {OverlayUpdateMilliseconds}.");
        }

        if (OverlayMargin is < 0 or > 96)
        {
            errors.Add($"The overlay margin must be 0 to 96 pixels, not {OverlayMargin}.");
        }

        if (string.Equals(AudioBackend, AudioBackends.Wav, StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(AudioWavPath))
        {
            errors.Add("The WAV audio backend needs a capture path.");
        }

        if (!string.Equals(AvPack, "hdtv", StringComparison.Ordinal)
            && !string.Equals(AvPack, "scart", StringComparison.Ordinal)
            && !string.Equals(AvPack, "vga", StringComparison.Ordinal)
            && !string.Equals(AvPack, "rfu", StringComparison.Ordinal)
            && !string.Equals(AvPack, "svideo", StringComparison.Ordinal)
            && !string.Equals(AvPack, "composite", StringComparison.Ordinal)
            && !string.Equals(AvPack, "none", StringComparison.Ordinal))
        {
            errors.Add($"Unknown AV pack '{AvPack}'.");
        }

        if (string.IsNullOrWhiteSpace(WorkingDirectory))
        {
            errors.Add("The core working directory is not set.");
        }

        if (CommunicatorSlot < -1 || CommunicatorSlot >= MemoryCardSlotCount)
        {
            errors.Add(
                $"The Xbox Live Communicator slot must be -1 (detached) or 0 to {MemoryCardSlotCount - 1}, not {CommunicatorSlot}.");
        }
        else if (CommunicatorSlot >= 0)
        {
            if (CommunicatorSlot < MemoryCards.Length
                && !string.IsNullOrWhiteSpace(MemoryCards[CommunicatorSlot]))
            {
                int player = (CommunicatorSlot / 2) + 1;
                char slot = (char)('A' + (CommunicatorSlot % 2));
                errors.Add(
                    $"The Xbox Live Communicator and a memory card cannot share player {player} slot {slot}.");
            }
        }

        if (!double.IsFinite(CommunicatorMicrophoneGain)
            || CommunicatorMicrophoneGain is < 0.0 or > 2.0)
        {
            errors.Add(
                $"Communicator microphone gain must be between 0 and 2, not {CommunicatorMicrophoneGain}.");
        }

        if (!double.IsFinite(CommunicatorEarpieceGain)
            || CommunicatorEarpieceGain is < 0.0 or > 2.0)
        {
            errors.Add(
                $"Communicator earpiece gain must be between 0 and 2, not {CommunicatorEarpieceGain}.");
        }

        if (!IsXBased || MemoryUnitsSupported)
        {
            var cards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < MemoryCards.Length; i++)
            {
                string path = MemoryCards[i];
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (!File.Exists(path))
                {
                    errors.Add(
                        $"The memory card for player {(i / 2) + 1} slot {(char)('A' + (i % 2))} was not found: {path}");
                }
                else if (!cards.Add(path))
                {
                    errors.Add($"The same memory card is used by more than one slot: {path}");
                }
            }
        }

        return errors;
    }

    /// <summary>Validates these settings and throws when the core could not boot.</summary>
    /// <exception cref="XemuConfigurationException">One or more settings are unusable.</exception>
    public void EnsureValid()
    {
        IReadOnlyList<string> errors = Validate();
        if (errors.Count > 0)
        {
            throw new XemuConfigurationException(errors);
        }
    }

    private static void RequireFile(List<string> errors, string name, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            errors.Add($"The {name} path is not set.");
        }
        else if (!File.Exists(path))
        {
            errors.Add($"The {name} was not found: {path}");
        }
    }

    /// <summary>Validates the console profile values mapped by both cores.</summary>
    /// <param name="errors">Validation messages to append to.</param>
    private void ValidateEepromProfile(List<string> errors)
    {
        string regionChoice = string.IsNullOrWhiteSpace(EepromRegionChoice)
            ? EepromRegion
            : EepromRegionChoice;
        if (regionChoice is not ("auto" or "north_america" or "japan" or "europe"))
        {
            errors.Add($"Unknown EEPROM region '{regionChoice}'.");
        }

        if (EepromLanguage is not ("auto" or "english" or "japanese" or "german"
                                   or "french" or "spanish" or "italian" or "korean"
                                   or "chinese" or "portuguese"))
        {
            errors.Add($"Unknown EEPROM language '{EepromLanguage}'.");
        }

        string videoStandardChoice = string.IsNullOrWhiteSpace(EepromVideoStandardChoice)
            ? EepromVideoStandard
            : EepromVideoStandardChoice;
        if (videoStandardChoice is not ("auto" or "ntsc_m" or "ntsc_j" or "pal_i" or "pal_m"))
        {
            errors.Add($"Unknown EEPROM video standard '{videoStandardChoice}'.");
        }

        if (EepromVideoAspect is not ("auto" or "normal" or "widescreen" or "letterbox"))
        {
            errors.Add($"Unknown EEPROM video aspect '{EepromVideoAspect}'.");
        }

        RequireEepromFlag(errors, "480p", EepromVideo480p);
        RequireEepromFlag(errors, "720p", EepromVideo720p);
        RequireEepromFlag(errors, "1080i", EepromVideo1080i);
        RequireEepromFlag(errors, "PAL-60", EepromVideoPal60);

        if (EepromAudioMode is not ("auto" or "stereo" or "mono" or "surround"))
        {
            errors.Add($"Unknown EEPROM audio mode '{EepromAudioMode}'.");
        }

        RequireEepromFlag(errors, "AC-3", EepromAudioAc3);
        RequireEepromFlag(errors, "DTS", EepromAudioDts);

        if (EepromDvdRegion is not ("auto" or "free" or "region_1" or "region_2"
                                    or "region_3" or "region_4" or "region_5"
                                    or "region_6" or "region_7" or "region_8"))
        {
            errors.Add($"Unknown EEPROM DVD region '{EepromDvdRegion}'.");
        }
    }

    private static void RequireEepromFlag(List<string> errors, string name, string value)
    {
        if (value is not ("auto" or "on" or "off"))
        {
            errors.Add($"Unknown EEPROM {name} setting '{value}'.");
        }
    }

    private static bool IsCore2PresentationFilter(string filter)
    {
        return XemuPresentationFilter.IsCore2Supported(filter);
    }
}
