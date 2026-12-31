using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>
/// Pins the generated core configuration. Every key and value type here was
/// verified against the xemu 0.8.139 binary, which rejects an integer for
/// <c>sys.mem_limit</c> (it is the string enum '64'/'128'/'256'); the core maps
/// the value explicitly to the guest RAM size.
/// </summary>
public sealed class XemuTomlWriterTests
{
    [Fact]
    public void Build_WritesTheFirmwareAndMediaPathsAsLiteralStrings()
    {
        XemuLaunchSettings settings = CreateSettings();

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[sys.files]", toml, StringComparison.Ordinal);
        Assert.Contains("bootrom_path = 'C:\\firmware\\mcpx_1.0.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("flashrom_path = 'C:\\firmware\\Complex_4627.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("eeprom_path = 'C:\\firmware\\eeprom.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("hdd_path = 'C:\\media\\xbox_hdd.qcow2'", toml, StringComparison.Ordinal);
        Assert.Contains("hdd_format = 'qcow2'", toml, StringComparison.Ordinal);
        Assert.Contains("dvd_path = 'C:\\media\\game.iso'", toml, StringComparison.Ordinal);
        Assert.Contains(
            "snapshot_store_path = 'C:\\shell\\xemu\\xbox_snapshots.qcow2'",
            toml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheChihiroMachineAndFirmware()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroBiosPath = "C:\\firmware\\chihiro_xbox_bios.bin",
            ChihiroMediaboardPath = "C:\\firmware\\fpr21042_m29w160et.bin",
            ChihiroIc10Path = "C:\\firmware\\ic10_g24lc64.bin",
            ChihiroIc11Path = "C:\\firmware\\ic11_24lc024.bin",
            ChihiroPc20Path = "C:\\firmware\\pc20_g24lc64.bin",
            ChihiroNetFirmwarePath = "C:\\firmware\\ver1305.bin",
            ChihiroDiscKeyPath = "C:\\firmware\\game-key.zip",
            ChihiroSnapshotStorePath = "C:\\data\\xemu\\chihiro_snapshots.qcow2",
            SnapshotStorePath = string.Empty,
            HddFormat = "auto",
            ChihiroFreePlay = true,
            ChihiroRegion = "jp",
            ChihiroDimmSize = "512",
            ChihiroBoardType = "type3",
            ChihiroForceFeedback = true,
            ChihiroFfbStrength = 150,
            ChihiroFfbInvert = true,
            ChihiroWheelWeight = 70,
            ChihiroWheelAutocenter = false,
            ChihiroWheelAutocenterStrength = 80,
            ChihiroPointerDevices = true,
            ChihiroPointerP1 = "XGrid Test Light Gun 1",
            ChihiroPointerP2 = "XGrid Test Light Gun 2",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("default_machine = 'chihiro'", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.roms]", toml, StringComparison.Ordinal);
        Assert.Contains("bios_path = 'C:\\firmware\\chihiro_xbox_bios.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("mediaboard_path = 'C:\\firmware\\fpr21042_m29w160et.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("ic10_path = 'C:\\firmware\\ic10_g24lc64.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("ic11_path = 'C:\\firmware\\ic11_24lc024.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("pc20_path = 'C:\\firmware\\pc20_g24lc64.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("net_firmware_path = 'C:\\firmware\\ver1305.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("disc_key_path = 'C:\\firmware\\game-key.zip'", toml, StringComparison.Ordinal);
        Assert.Contains(
            "snapshot_store_path = 'C:\\data\\xemu\\chihiro_snapshots.qcow2'",
            toml,
            StringComparison.Ordinal);
        Assert.Contains("[chihiro.settings]", toml, StringComparison.Ordinal);
        Assert.Contains("freeplay = true", toml, StringComparison.Ordinal);
        Assert.Contains("region = 'jp'", toml, StringComparison.Ordinal);
        Assert.Contains("dimm_size = '512'", toml, StringComparison.Ordinal);
        Assert.Contains("board_type = 'type3'", toml, StringComparison.Ordinal);
        Assert.Contains("force_feedback = true", toml, StringComparison.Ordinal);
        Assert.Contains("ffb_strength = 150", toml, StringComparison.Ordinal);
        Assert.Contains("ffb_invert = true", toml, StringComparison.Ordinal);
        Assert.Contains("wheel_weight = 70", toml, StringComparison.Ordinal);
        Assert.Contains("wheel_autocenter = false", toml, StringComparison.Ordinal);
        Assert.Contains("wheel_autocenter_strength = 80", toml, StringComparison.Ordinal);
        Assert.Contains("pointer_devices = true", toml, StringComparison.Ordinal);
        Assert.Contains("pointer_p1 = 'XGrid Test Light Gun 1'", toml, StringComparison.Ordinal);
        Assert.Contains("pointer_p2 = 'XGrid Test Light Gun 2'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsTheChihiroNetworkFirmwareWhenUnset()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.DoesNotContain("net_firmware_path", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("disc_key_path", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ReportsAMissingChihiroKeyArchive()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroBiosPath = files.Settings.FlashRomPath,
            ChihiroMediaboardPath = files.Settings.FlashRomPath,
            ChihiroIc10Path = files.Settings.FlashRomPath,
            ChihiroIc11Path = files.Settings.FlashRomPath,
            ChihiroPc20Path = files.Settings.FlashRomPath,
            ChihiroDiscKeyPath = Path.Combine(
                Path.GetTempPath(),
                "xgrid-missing-key-" + Guid.NewGuid().ToString("N") + ".zip"),
        };

        Assert.Contains(
            settings.Validate(),
            error => error.Contains("key archive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Build_WritesTheChihiroJvsBindings()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroJvs = new ChihiroJvsSettings
            {
                Profile = "gs",
                Coin = 35,
                Hotd3Trigger = 1003,
                GsChange = 15,
                GundamLUp = 20,
                GundamRTrigger = 230,
                GundamPedal = 46,
            },
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[chihiro.jvs]", toml, StringComparison.Ordinal);
        Assert.Contains("profile = 'gs'", toml, StringComparison.Ordinal);
        Assert.Contains("coin = 35", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.jvs.hotd3]", toml, StringComparison.Ordinal);
        Assert.Contains("trigger = 1003", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.jvs.gs]", toml, StringComparison.Ordinal);
        Assert.Contains("change = 15", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.jvs.gundam]", toml, StringComparison.Ordinal);
        Assert.Contains("l_up = 20", toml, StringComparison.Ordinal);
        Assert.Contains("r_trigger = 230", toml, StringComparison.Ordinal);
        Assert.Contains("pedal = 46", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheChihiroPlayer2Bindings()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroJvsP2 = new ChihiroJvsP2Settings
            {
                Start = 89,
                Coin = 91,
                CardIn = 20,
                AimSpeed = 125,
                GsTrigger = 1003,
                GsReload = 44,
            },
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[chihiro.jvs_p2]", toml, StringComparison.Ordinal);
        Assert.Contains("start = 89", toml, StringComparison.Ordinal);
        Assert.Contains("coin = 91", toml, StringComparison.Ordinal);
        Assert.Contains("card_in = 20", toml, StringComparison.Ordinal);
        Assert.Contains("aim_speed = 125", toml, StringComparison.Ordinal);
        Assert.Contains("gs_trigger = 1003", toml, StringComparison.Ordinal);
        Assert.Contains("gs_reload = 44", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheChihiroCardReaders()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroCardReader = new ChihiroCardReaderSettings
            {
                Enabled = false,
                Hw210Slot1 = "C:\\cards\\p1.bin",
                Hw210Slot2 = "C:\\cards\\p2.bin",
                Hw210Gundam = "C:\\cards\\gundam.bin",
                Crp1231Mt1 = "C:\\cards\\mt1.bin",
                Crp1231Mt2 = "C:\\cards\\mt2.bin",
            },
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[chihiro.card_reader]", toml, StringComparison.Ordinal);
        Assert.Contains("enable = false", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.card_reader.hw210]", toml, StringComparison.Ordinal);
        Assert.Contains("slot1 = 'C:\\cards\\p1.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("slot2 = 'C:\\cards\\p2.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("gundam = 'C:\\cards\\gundam.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("[chihiro.card_reader.crp1231]", toml, StringComparison.Ordinal);
        Assert.Contains("mt1 = 'C:\\cards\\mt1.bin'", toml, StringComparison.Ordinal);
        Assert.Contains("mt2 = 'C:\\cards\\mt2.bin'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheChihiroCabinetLink()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroLinkEnabled = true,
            ChihiroLinkCabinets = 3,
            ChihiroLinkCabinet = 2,
            ChihiroLinkHost = "10.0.0.1",
            ChihiroLinkPort = 9200,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[chihiro.link]", toml, StringComparison.Ordinal);
        Assert.Contains("enable = true", toml, StringComparison.Ordinal);
        Assert.Contains("cabinets = 3", toml, StringComparison.Ordinal);
        Assert.Contains("cabinet = 2", toml, StringComparison.Ordinal);
        Assert.Contains("host = '10.0.0.1'", toml, StringComparison.Ordinal);
        Assert.Contains("port = 9200", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheInsigniaNatDnsOverride()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            NetworkProfile = XemuLaunchSettings.NetworkProfileInsignia,
            NetworkDns = "46.101.64.175",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[net]", toml, StringComparison.Ordinal);
        Assert.Contains("enable = true", toml, StringComparison.Ordinal);
        Assert.Contains("backend = 'nat'", toml, StringComparison.Ordinal);
        Assert.Contains("[net.nat]", toml, StringComparison.Ordinal);
        Assert.Contains("dns = '46.101.64.175'", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("[net.udp]", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsNetworkForTheDefaultProfile()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.DoesNotContain("[net]", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheNetworkPlayTunnel()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            NetplayEnabled = true,
            NetplayBindPort = 9368,
            NetplayBridgePort = 9369,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[net]", toml, StringComparison.Ordinal);
        Assert.Contains("enable = true", toml, StringComparison.Ordinal);
        Assert.Contains("backend = 'udp'", toml, StringComparison.Ordinal);
        Assert.Contains("[net.udp]", toml, StringComparison.Ordinal);
        Assert.Contains("bind_addr = '127.0.0.1:9368'", toml, StringComparison.Ordinal);
        Assert.Contains("remote_addr = '127.0.0.1:9369'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsTheNetworkPlayTunnelWhenDisabled()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.DoesNotContain("[net]", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("[net.udp]", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesEmulatorPerformanceAndBootOptions()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            SkipBootAnimation = true,
            HardFpu = false,
            CacheShaders = false,
            CpuClock = XemuCpuClock.Stock,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("skip_boot_anim = true", toml, StringComparison.Ordinal);
        Assert.Contains("[perf]", toml, StringComparison.Ordinal);
        Assert.Contains("hard_fpu = false", toml, StringComparison.Ordinal);
        Assert.Contains("cache_shaders = false", toml, StringComparison.Ordinal);
        Assert.Contains("cpu_clock = 'stock'", toml, StringComparison.Ordinal);
        Assert.Contains(
            "cpu_clock = 'off'",
            XemuTomlWriter.Build(CreateSettings()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesThePreferredVulkanDeviceOnlyWhenSet()
    {
        string empty = XemuTomlWriter.Build(CreateSettings());
        Assert.DoesNotContain("[display.vulkan]", empty, StringComparison.Ordinal);

        XemuLaunchSettings settings = CreateSettings() with
        {
            PreferredVulkanDevice = "AMD Radeon RX 7900 XTX",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[display.vulkan]", toml, StringComparison.Ordinal);
        Assert.Contains(
            "preferred_physical_device = 'AMD Radeon RX 7900 XTX'",
            toml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheLanPcapBackend()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            NetworkProfile = XemuLaunchSettings.NetworkProfileLan,
            PcapInterface = @"\Device\NPF_{1234}",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[net]", toml, StringComparison.Ordinal);
        Assert.Contains("enable = true", toml, StringComparison.Ordinal);
        Assert.Contains("backend = 'pcap'", toml, StringComparison.Ordinal);
        Assert.Contains("[net.pcap]", toml, StringComparison.Ordinal);
        Assert.Contains(@"netif = '\Device\NPF_{1234}'", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("backend = 'nat'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesNatPortForwardsWithTheDefaultProfile()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            NatForwardPorts =
            [
                new XemuPortForward(3074, 3074, "udp"),
                new XemuPortForward(80, 8080, "tcp"),
            ],
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[net]", toml, StringComparison.Ordinal);
        Assert.Contains("backend = 'nat'", toml, StringComparison.Ordinal);
        Assert.Contains("[[net.nat.forward_ports]]", toml, StringComparison.Ordinal);
        Assert.Contains("host = 3074", toml, StringComparison.Ordinal);
        Assert.Contains("guest = 3074", toml, StringComparison.Ordinal);
        Assert.Contains("protocol = 'udp'", toml, StringComparison.Ordinal);
        Assert.Contains("host = 80", toml, StringComparison.Ordinal);
        Assert.Contains("guest = 8080", toml, StringComparison.Ordinal);
        Assert.Contains("protocol = 'tcp'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RejectsBadReadAheadAndLanSettings()
    {
        XemuLaunchSettings badReadAhead = CreateSettings() with { MediaReadahead = 5 };
        Assert.Contains(
            badReadAhead.Validate(),
            error => error.Contains("read-ahead", StringComparison.OrdinalIgnoreCase));

        XemuLaunchSettings missingAdapter = CreateSettings() with
        {
            NetworkProfile = XemuLaunchSettings.NetworkProfileLan,
            PcapInterface = string.Empty,
        };
        Assert.Contains(
            missingAdapter.Validate(),
            error => error.Contains("adapter", StringComparison.OrdinalIgnoreCase));

        XemuLaunchSettings invalidPort = CreateSettings() with
        {
            NatForwardPorts = [new XemuPortForward(70000, 3074, "tcp")],
        };
        Assert.Contains(
            invalidPort.Validate(),
            error => error.Contains("1 to 65535", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_WritesTheChihiroGamepadMap()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroGamepad = new ChihiroGamepadSettings
            {
                Player1 = 2,
                Player2 = 3,
                DeadZonePercent = 12,
                AimDeadZonePercent = 9,
                TriggerThresholdPercent = 35,
                Start = ChihiroGamepadSettings.BindingB,
                Trigger = ChihiroGamepadSettings.BindingLeftTrigger,
                Body = ChihiroGamepadSettings.BindingDpadRight,
            },
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[chihiro.gamepad]", toml, StringComparison.Ordinal);
        Assert.Contains("p1 = 2", toml, StringComparison.Ordinal);
        Assert.Contains("p2 = 3", toml, StringComparison.Ordinal);
        Assert.Contains("deadzone = 12", toml, StringComparison.Ordinal);
        Assert.Contains("aim_deadzone = 9", toml, StringComparison.Ordinal);
        Assert.Contains("trigger_threshold = 35", toml, StringComparison.Ordinal);
        Assert.Contains("start = 2", toml, StringComparison.Ordinal);
        Assert.Contains("trigger = 101", toml, StringComparison.Ordinal);
        Assert.Contains("body = 15", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_DisablesXboxPadAutoBindForAChihiro()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            InputAutoBind = false,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[input]", toml, StringComparison.Ordinal);
        Assert.Contains("auto_bind = false", toml, StringComparison.Ordinal);
        Assert.Contains("[input.bindings]", toml, StringComparison.Ordinal);
        Assert.Contains("port1 = ''", toml, StringComparison.Ordinal);
        Assert.Contains("port1_driver = ''", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsTheChihiroCabinetLinkWhenDisabled()
    {
        XemuLaunchSettings settings = CreateSettings(128) with
        {
            Machine = XemuLaunchSettings.MachineChihiro,
            ChihiroLinkEnabled = false,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.DoesNotContain("[chihiro.link]", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheScreenshotDirectoryWhenSet()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            ScreenshotDirectory = "C:\\data\\screenshots",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("screenshot_dir = 'C:\\data\\screenshots'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsTheScreenshotDirectoryWhenUnset()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.DoesNotContain("screenshot_dir", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheShaderCacheDirectoryWhenSet()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            ShaderCacheDirectory = "C:\\data\\xemu\\shader-cache",
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains(
            "shader_cache_dir = 'C:\\data\\xemu\\shader-cache'",
            toml,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(64, "64")]
    [InlineData(128, "128")]
    [InlineData(256, "256")]
    public void Build_UsesTheStringEnumForTheRamLimit(int ramMb, string expected)
    {
        XemuLaunchSettings settings = CreateSettings(ramMb);

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains($"mem_limit = '{expected}'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesGraphicsAndAudioSettings()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            Renderer = "VULKAN",
            SurfaceScale = 3,
            Brightness = 25,
            Contrast = -10,
            Saturation = 40,
            Gamma = 120,
            IntegerScale = true,
            Overscan = -5,
            CropLeft = 8,
            CropRight = 12,
            CropTop = 4,
            CropBottom = 6,
            Fxaa = true,
            Anisotropy = 8,
            Downsample = 2,
            ShaderPreset = "crt/crt-lottes.slangp",
            ShaderPresetParams = "hardScan=-8;maskDark=0.5",
            Filtering = "nearest",
            StartupSize = "1920x1080",
            VSync = true,
            FullscreenOnStartup = true,
            FullscreenExclusive = true,
            AspectRatio = "16x9",
            Fit = "stretch",
            AvPack = "composite",
            EepromRegion = "japan",
            EepromLanguage = "japanese",
            EepromVideoStandard = "ntsc_j",
            EepromVideoAspect = "widescreen",
            EepromVideo480p = "on",
            EepromVideo720p = "off",
            EepromVideo1080i = "on",
            EepromVideoPal60 = "off",
            EepromAudioMode = "surround",
            EepromAudioAc3 = "on",
            EepromAudioDts = "off",
            EepromDvdRegion = "region_2",
            AudioDsp = true,
            AudioDspJit = true,
            Hrtf = false,
            AudioSurround = true,
            VolumeLimit = 0.75,
            VoiceWorkers = 4,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("renderer = 'VULKAN'", toml, StringComparison.Ordinal);
        Assert.Contains("surface_scale = 3", toml, StringComparison.Ordinal);
        Assert.Contains("fxaa = true", toml, StringComparison.Ordinal);
        Assert.Contains("downsample = 2", toml, StringComparison.Ordinal);
        Assert.Contains("aniso = 8", toml, StringComparison.Ordinal);
        Assert.Contains("shader_preset = 'crt/crt-lottes.slangp'", toml, StringComparison.Ordinal);
        Assert.Contains("shader_preset_params = 'hardScan=-8;maskDark=0.5'", toml, StringComparison.Ordinal);
        Assert.Contains("[display.color]", toml, StringComparison.Ordinal);
        Assert.Contains("brightness = 25", toml, StringComparison.Ordinal);
        Assert.Contains("contrast = -10", toml, StringComparison.Ordinal);
        Assert.Contains("saturation = 40", toml, StringComparison.Ordinal);
        Assert.Contains("gamma = 120", toml, StringComparison.Ordinal);
        Assert.Contains("[display.geometry]", toml, StringComparison.Ordinal);
        Assert.Contains("integer_scale = true", toml, StringComparison.Ordinal);
        Assert.Contains("overscan = -5", toml, StringComparison.Ordinal);
        Assert.Contains("cropl = 8", toml, StringComparison.Ordinal);
        Assert.Contains("cropr = 12", toml, StringComparison.Ordinal);
        Assert.Contains("cropt = 4", toml, StringComparison.Ordinal);
        Assert.Contains("cropb = 6", toml, StringComparison.Ordinal);
        Assert.Contains("filtering = 'nearest'", toml, StringComparison.Ordinal);
        Assert.Contains("startup_size = '1920x1080'", toml, StringComparison.Ordinal);
        Assert.Contains("fullscreen_on_startup = true", toml, StringComparison.Ordinal);
        Assert.Contains("fullscreen_exclusive = true", toml, StringComparison.Ordinal);
        Assert.Contains("aspect_ratio = '16x9'", toml, StringComparison.Ordinal);
        Assert.Contains("fit = 'stretch'", toml, StringComparison.Ordinal);
        Assert.Contains("avpack = 'composite'", toml, StringComparison.Ordinal);
        Assert.Contains("[sys.eeprom]", toml, StringComparison.Ordinal);
        Assert.Contains("region = 'japan'", toml, StringComparison.Ordinal);
        Assert.Contains("language = 'japanese'", toml, StringComparison.Ordinal);
        Assert.Contains("video_standard = 'ntsc_j'", toml, StringComparison.Ordinal);
        Assert.Contains("video_aspect = 'widescreen'", toml, StringComparison.Ordinal);
        Assert.Contains("video_480p = 'on'", toml, StringComparison.Ordinal);
        Assert.Contains("video_720p = 'off'", toml, StringComparison.Ordinal);
        Assert.Contains("video_1080i = 'on'", toml, StringComparison.Ordinal);
        Assert.Contains("video_pal60 = 'off'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_mode = 'surround'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_ac3 = 'on'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_dts = 'off'", toml, StringComparison.Ordinal);
        Assert.Contains("dvd_region = 'region_2'", toml, StringComparison.Ordinal);
        Assert.Contains("use_dsp_jit = true", toml, StringComparison.Ordinal);
        Assert.Contains("hrtf = false", toml, StringComparison.Ordinal);
        Assert.Contains("surround = true", toml, StringComparison.Ordinal);
        Assert.Contains("volume_limit = 0.75", toml, StringComparison.Ordinal);
        Assert.Contains("num_workers = 4", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesNeutralPictureAdjustmentsByDefault()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.Contains("[display.color]", toml, StringComparison.Ordinal);
        Assert.Contains("brightness = 0", toml, StringComparison.Ordinal);
        Assert.Contains("contrast = 0", toml, StringComparison.Ordinal);
        Assert.Contains("saturation = 0", toml, StringComparison.Ordinal);
        Assert.Contains("gamma = 100", toml, StringComparison.Ordinal);
        Assert.Contains("[display.geometry]", toml, StringComparison.Ordinal);
        Assert.Contains("integer_scale = false", toml, StringComparison.Ordinal);
        Assert.Contains("overscan = 0", toml, StringComparison.Ordinal);
        Assert.Contains("cropl = 0", toml, StringComparison.Ordinal);
        Assert.Contains("cropr = 0", toml, StringComparison.Ordinal);
        Assert.Contains("cropt = 0", toml, StringComparison.Ordinal);
        Assert.Contains("cropb = 0", toml, StringComparison.Ordinal);
        Assert.Contains("fxaa = false", toml, StringComparison.Ordinal);
        Assert.Contains("downsample = 0", toml, StringComparison.Ordinal);
        Assert.Contains("aniso = 0", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RejectsInvalidGraphicsAndAudioValues()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            Renderer = "DIRECTX",
            SurfaceScale = 12,
            Brightness = 150,
            Contrast = -150,
            Saturation = 101,
            Gamma = 400,
            Overscan = 50,
            CropLeft = 100,
            CropBottom = -1,
            Anisotropy = 3,
            Downsample = 3,
            ShaderPreset = new string('a', 512),
            ShaderPresetParams = new string('b', 4096),
            Filtering = "anisotropic",
            StartupSize = "800x600",
            AspectRatio = "21x9",
            Fit = "zoom",
            VolumeLimit = 2.0,
            VoiceWorkers = 99,
            AudioBackend = "asio",
            PresentationFilter = "vhs",
        };

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Contains(errors, error => error.Contains("renderer", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Surface scale", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Brightness", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Contrast", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Saturation", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Gamma", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Overscan", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Horizontal crop", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Vertical crop", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("anisotropic", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("Downsampling", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("shader preset", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("filtering", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("startup size", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("aspect ratio", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("fit mode", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("volume", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("worker", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("audio backend", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains("presentation filter", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_RejectsAnAudioDeviceWithAComma()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            AudioBackend = "pa",
            AudioDevice = "sink,other",
        };

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Contains(errors, error => error.Contains("audio device", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Build_DisablesTheWelcomeOverlayUpdateCheckAndMenuBar()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        // The welcome overlay clears the core's autostart flag, and the shell
        // (never the core) owns configuration and messages.
        Assert.Contains("show_welcome = false", toml, StringComparison.Ordinal);
        Assert.Contains("[general.updates]", toml, StringComparison.Ordinal);
        Assert.Contains("check = false", toml, StringComparison.Ordinal);
        Assert.Contains("show_menubar = false", toml, StringComparison.Ordinal);
        Assert.Contains("show_notifications = false", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsAnEmptyDiscInsteadOfWritingAnEmptyPath()
    {
        XemuLaunchSettings settings = CreateSettings() with { DvdPath = string.Empty };

        string toml = XemuTomlWriter.Build(settings);

        Assert.DoesNotContain("dvd_path", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_BindsTheKeyboardControllerToPortOneWhenTheShellSuppliesThePad()
    {
        XemuLaunchSettings settings = CreateSettings() with { InputSinkName = "xgrid-input-test" };

        string toml = XemuTomlWriter.Build(settings);

        // The core binds a controller only when the port's device id matches, so
        // the binding is `port1`; portN_driver selects each port's USB XID device
        // and defaults to the Duke gamepad.
        Assert.Contains("[input.bindings]", toml, StringComparison.Ordinal);
        Assert.Contains("port1 = 'keyboard'", toml, StringComparison.Ordinal);
        Assert.Contains("port1_driver = 'usb-xbox-gamepad'", toml, StringComparison.Ordinal);
        Assert.Contains("port2_driver = 'usb-xbox-gamepad'", toml, StringComparison.Ordinal);
        Assert.Contains("port3_driver = 'usb-xbox-gamepad'", toml, StringComparison.Ordinal);
        Assert.Contains("port4_driver = 'usb-xbox-gamepad'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesEachPortsControllerType()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            InputSinkName = "xgrid-input-test",
            ControllerKinds =
            [
                XemuControllerKinds.LightGun,
                XemuControllerKinds.SteelBattalion,
                XemuControllerKinds.SteeringWheel,
                XemuControllerKinds.ControllerS,
            ],
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("port1_driver = 'usb-xbox-lightgun'", toml, StringComparison.Ordinal);
        Assert.Contains("port2_driver = 'usb-xbox-steel-battalion'", toml, StringComparison.Ordinal);
        Assert.Contains("port3_driver = 'usb-xbox-wheel'", toml, StringComparison.Ordinal);
        Assert.Contains("port4_driver = 'usb-xbox-gamepad-s'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsTheInputBindingWithoutAnInputSink()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.DoesNotContain("[input.bindings]", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesApostrophesAndNewlinesAsBasicStrings()
    {
        XemuLaunchSettings settings = CreateSettings() with
        {
            HddPath = "C:\\it's a \\ disk\"\nnew.qcow2",
        };

        string toml = XemuTomlWriter.Build(settings);

        // A literal string cannot carry an apostrophe, so the value switches to
        // the basic form and escapes the backslashes and the quote.
        Assert.Contains("hdd_path = \"C:\\\\it's a \\\\ disk\\\"\\nnew.qcow2\"", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("hdd_path = '", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void String_PrefersTheLiteralFormForOrdinaryWindowsPaths()
    {
        Assert.Equal("'C:\\firmware\\mcpx_1.0.bin'", XemuTomlWriter.String("C:\\firmware\\mcpx_1.0.bin"));
    }

    [Fact]
    public void Validate_RejectsUnknownEepromProfileKeys()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            EepromRegion = "mars",
            EepromLanguage = "klingon",
            EepromVideoStandard = "secam",
        };

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, error => error.Contains("EEPROM region", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM language", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM video standard", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_WritesAutomaticEepromConsoleSettingsByDefault()
    {
        string toml = XemuTomlWriter.Build(CreateSettings());

        Assert.Contains("video_aspect = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("video_480p = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("video_720p = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("video_1080i = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("video_pal60 = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_mode = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_ac3 = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("audio_dts = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("dvd_region = 'auto'", toml, StringComparison.Ordinal);
        Assert.Contains("surround = false", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RejectsUnknownEepromConsoleKeys()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            EepromVideoAspect = "panorama",
            EepromVideo480p = "maybe",
            EepromVideo720p = "yes",
            EepromVideo1080i = "no",
            EepromVideoPal60 = "sometimes",
            EepromAudioMode = "quad",
            EepromAudioAc3 = "enabled",
            EepromAudioDts = "disabled",
            EepromDvdRegion = "region_9",
        };

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Equal(9, errors.Count);
        Assert.Contains(errors, error => error.Contains("EEPROM video aspect", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM 480p", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM 720p", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM 1080i", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM PAL-60", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM audio mode", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM AC-3", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM DTS", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM DVD region", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ReportsEveryMissingInputAtOnce()
    {
        var settings = new XemuLaunchSettings();

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Equal(6, errors.Count);
        Assert.Contains(errors, error => error.Contains("core executable", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("MCPX boot ROM", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("flash ROM", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("EEPROM", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("hard-disk image", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("working directory", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AcceptsACompleteConfiguration()
    {
        using var files = new TemporaryFiles();

        Assert.Empty(files.Settings.Validate());
        files.Settings.EnsureValid();
    }

    [Fact]
    public void Validate_AcceptsTheExperimental256MbSize()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with { RamMb = 256 };

        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Build_WritesMemoryCardPeripheralsForOccupiedSlots()
    {
        using var files = new TemporaryFiles();
        string first = Path.Combine(files.Settings.WorkingDirectory, "card-a.img");
        string second = Path.Combine(files.Settings.WorkingDirectory, "card-b.img");
        File.WriteAllBytes(first, [1]);
        File.WriteAllBytes(second, [2]);
        XemuLaunchSettings settings = files.Settings with
        {
            MemoryCards = [first, string.Empty, string.Empty, string.Empty, second, string.Empty, string.Empty, string.Empty],
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[input.peripherals.port1]", toml, StringComparison.Ordinal);
        Assert.Contains("peripheral_type_0 = 1", toml, StringComparison.Ordinal);
        Assert.Contains($"peripheral_param_0 = '{first}'", toml, StringComparison.Ordinal);
        Assert.Contains("peripheral_type_1 = 0", toml, StringComparison.Ordinal);
        Assert.Contains("[input.peripherals.port3]", toml, StringComparison.Ordinal);
        Assert.Contains($"peripheral_param_0 = '{second}'", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_OmitsMemoryCardPeripheralsWhenNoSlotIsUsed()
    {
        using var files = new TemporaryFiles();

        string toml = XemuTomlWriter.Build(files.Settings);

        Assert.DoesNotContain("[input.peripherals.", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesTheCommunicatorPeripheralAndAudioSettings()
    {
        using var files = new TemporaryFiles();
        string card = Path.Combine(files.Settings.WorkingDirectory, "card.img");
        File.WriteAllBytes(card, [1]);
        XemuLaunchSettings settings = files.Settings with
        {
            MemoryCards = [card, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
            CommunicatorSlot = 1,
            CommunicatorMicrophoneEnabled = true,
            CommunicatorMicrophoneGain = 0.6,
            CommunicatorEarpieceEnabled = false,
            CommunicatorEarpieceGain = 1.25,
        };

        string toml = XemuTomlWriter.Build(settings);

        Assert.Contains("[input.peripherals.port1]", toml, StringComparison.Ordinal);
        Assert.Contains("peripheral_type_0 = 1", toml, StringComparison.Ordinal);
        Assert.Contains($"peripheral_param_0 = '{card}'", toml, StringComparison.Ordinal);
        Assert.Contains("peripheral_type_1 = 2", toml, StringComparison.Ordinal);
        Assert.Contains("peripheral_param_1 = ''", toml, StringComparison.Ordinal);
        Assert.Contains("[audio.xblc]", toml, StringComparison.Ordinal);
        Assert.Contains("microphone = true", toml, StringComparison.Ordinal);
        Assert.Contains("microphone_gain = 0.6", toml, StringComparison.Ordinal);
        Assert.Contains("earpiece = false", toml, StringComparison.Ordinal);
        Assert.Contains("earpiece_gain = 1.25", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_WritesADetachedHeadsetAudioSectionWithoutPeripheralSlots()
    {
        using var files = new TemporaryFiles();

        string toml = XemuTomlWriter.Build(files.Settings);

        Assert.Contains("[audio.xblc]", toml, StringComparison.Ordinal);
        Assert.Contains("microphone = true", toml, StringComparison.Ordinal);
        Assert.Contains("microphone_gain = 1", toml, StringComparison.Ordinal);
        Assert.Contains("earpiece = true", toml, StringComparison.Ordinal);
        Assert.Contains("earpiece_gain = 1", toml, StringComparison.Ordinal);
        Assert.DoesNotContain("[input.peripherals.", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RejectsACommunicatorConflictAndOutOfRangeGain()
    {
        using var files = new TemporaryFiles();
        string card = Path.Combine(files.Settings.WorkingDirectory, "card.img");
        File.WriteAllBytes(card, [1]);
        XemuLaunchSettings conflict = files.Settings with
        {
            MemoryCards = [card, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
            CommunicatorSlot = 0,
        };
        XemuLaunchSettings invalid = files.Settings with
        {
            CommunicatorSlot = 8,
            CommunicatorMicrophoneGain = 2.5,
            CommunicatorEarpieceGain = -0.1,
        };

        Assert.Contains(
            conflict.Validate(),
            error => error.Contains("cannot share", StringComparison.Ordinal));
        IReadOnlyList<string> errors = invalid.Validate();
        Assert.Contains(errors, error => error.Contains("Communicator slot", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("microphone gain", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("earpiece gain", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsAMissingMemoryCardAndADuplicate()
    {
        using var files = new TemporaryFiles();
        string card = Path.Combine(files.Settings.WorkingDirectory, "card.img");
        File.WriteAllBytes(card, [1]);
        XemuLaunchSettings settings = files.Settings with
        {
            MemoryCards = [card, card, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
        };
        XemuLaunchSettings missing = files.Settings with
        {
            MemoryCards = [Path.Combine(files.Settings.WorkingDirectory, "missing.img"), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
        };

        Assert.Contains(
            settings.Validate(),
            error => error.Contains("more than one slot", StringComparison.Ordinal));
        Assert.Contains(
            missing.Validate(),
            error => error.Contains("memory card", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_RejectsAnUnsupportedRamSizeAvPackAndWindow()
    {
        using var files = new TemporaryFiles();
        XemuLaunchSettings settings = files.Settings with
        {
            RamMb = 96,
            AvPack = "magnavox",
            WindowWidth = 32,
            WindowHeight = 32,
        };

        IReadOnlyList<string> errors = settings.Validate();

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, error => error.Contains("64, 128 or 256", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("AV pack", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("64x64", StringComparison.Ordinal));
    }

    [Fact]
    public void EnsureValid_ThrowsOneExceptionCarryingEveryProblem()
    {
        var settings = new XemuLaunchSettings();

        XemuConfigurationException error = Assert.Throws<XemuConfigurationException>(settings.EnsureValid);

        Assert.Equal(settings.Validate().Count, error.Errors.Count);
    }

    private static XemuLaunchSettings CreateSettings(int ramMb = 64)
    {
        return new XemuLaunchSettings
        {
            CorePath = "C:\\core\\XGridCore.exe",
            BootRomPath = "C:\\firmware\\mcpx_1.0.bin",
            FlashRomPath = "C:\\firmware\\Complex_4627.bin",
            EepromPath = "C:\\firmware\\eeprom.bin",
            HddPath = "C:\\media\\xbox_hdd.qcow2",
            HddFormat = "qcow2",
            SnapshotStorePath = "C:\\shell\\xemu\\xbox_snapshots.qcow2",
            DvdPath = "C:\\media\\game.iso",
            RamMb = ramMb,
            WorkingDirectory = "C:\\shell\\xemu",
        };
    }

    /// <summary>Creates the files a valid configuration points at and removes them afterwards.</summary>
    private sealed class TemporaryFiles : IDisposable
    {
        private readonly string _directory;

        internal TemporaryFiles()
        {
            _directory = Path.Combine(Path.GetTempPath(), "xgrid-xemu-tests-" + Guid.NewGuid().ToString("N"));
            _ = Directory.CreateDirectory(_directory);
            Settings = new XemuLaunchSettings
            {
                CorePath = Touch("XGridCore.exe"),
                BootRomPath = Touch("mcpx_1.0.bin"),
                FlashRomPath = Touch("Complex_4627.bin"),
                EepromPath = Touch("eeprom.bin"),
                HddPath = Touch("xbox_hdd.qcow2"),
                DvdPath = Touch("game.iso"),
                WorkingDirectory = _directory,
            };
        }

        internal XemuLaunchSettings Settings { get; }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }

        private string Touch(string name)
        {
            string path = Path.Combine(_directory, name);
            File.WriteAllBytes(path, []);
            return path;
        }
    }
}
