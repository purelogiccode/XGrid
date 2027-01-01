using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.Services.TexturePacks;
using XGrid.Frontend.Avalonia.Services.Trainers;
using XGrid.Input;
using Xunit;
using XGridMouseButton = XGrid.Input.MouseButton;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell-to-core launch mapping (decision A): the shell's settings and
/// firmware layout become one core configuration, and a launch that cannot
/// work says why before a process is started.
/// </summary>
public sealed class XemuLaunchPlanTests : IDisposable
{
    private readonly string _root;

    public XemuLaunchPlanTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-xemu-plan-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);
        _ = Directory.CreateDirectory(Path.Combine(_root, "firmware"));
        _ = Directory.CreateDirectory(Path.Combine(_root, "media"));
        _ = Directory.CreateDirectory(Path.Combine(_root, "work"));
        Touch(Path.Combine(_root, "firmware", "XGridCore.exe"));
        Touch(Path.Combine(_root, "firmware", "mcpx_1.0.bin"));
        Touch(Path.Combine(_root, "firmware", "Complex_4627.bin"));
        Touch(Path.Combine(_root, "firmware", "eeprom.bin"));
        Touch(Path.Combine(_root, "firmware", "xbox_hdd.qcow2"));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.BiosFileName));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.MediaboardFileName));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.Ic10FileName));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.Ic11FileName));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.Pc20FileName));
        Touch(Path.Combine(_root, "firmware", ChihiroSettings.NetFirmwareFileName));
        Touch(Path.Combine(_root, "media", "game.iso"));
        Touch(Path.Combine(_root, "media", "other.iso"));
        Touch(Path.Combine(_root, "media", "game.bin"));
    }

    [Fact]
    public void Create_CopiesTheConfiguredFirmwareAndRam()
    {
        EmulatorSettings settings = Settings();
        settings.HighPriorityCore = true;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.HighPriorityCore);
        Assert.Equal(Path.Combine(_root, "firmware", "XGridCore.exe"), launch.CorePath);
        Assert.Equal(Path.Combine(_root, "firmware", "Complex_4627.bin"), launch.FlashRomPath);
        Assert.Equal(Path.Combine(_root, "media", "game.iso"), launch.DvdPath);
        Assert.Equal(Path.Combine(_root, "mods"), launch.ModsDirectory);
        Assert.Equal(128, launch.RamMb);
        Assert.Equal(640, launch.WindowWidth);
        Assert.Equal(480, launch.WindowHeight);
        Assert.Equal(Path.Combine(_root, "screenshots"), launch.ScreenshotDirectory);
        Assert.Equal(
            Path.Combine(
                _root,
                "work",
                "shader-cache",
                XemuLaunchPlan.CacheNamespace(0, Path.Combine(_root, "media", "game.iso"))),
            launch.ShaderCacheDirectory);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_CopiesTheDeveloperGdbOptions()
    {
        EmulatorSettings settings = Settings();
        settings.Developer = new DeveloperSettings
        {
            GdbEnabled = true,
            GdbPort = 2345,
            GdbStartPaused = true,
            GdbAllowRemote = true,
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.GdbEnabled);
        Assert.Equal(2345, launch.GdbPort);
        Assert.True(launch.GdbStartPaused);
        Assert.True(launch.GdbAllowRemote);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_NamespacesTheShaderCacheByTitleId()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4D530004);

        Assert.Equal(
            Path.Combine(_root, "work", "shader-cache", "title-4D530004"),
            launch.ShaderCacheDirectory);
    }

    [Fact]
    public void Create_NamespacesTheShaderCacheByXbeStamp()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4D530004,
            gameXbeTimestamp: 0x11223344,
            gameXbeImageSize: 0x00200000);

        Assert.Equal(
            Path.Combine(_root, "work", "shader-cache", "title-4D530004-11223344-00200000"),
            launch.ShaderCacheDirectory);
    }

    [Fact]
    public void Create_UsesTheDashboardCacheWithoutADisc()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(), string.Empty, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(
            Path.Combine(_root, "work", "shader-cache", "dashboard"),
            launch.ShaderCacheDirectory);
    }

    [Fact]
    public void CacheNamespace_IsStableAndDiscSpecific()
    {
        string game = Path.Combine(_root, "media", "game.iso");
        string other = Path.Combine(_root, "media", "other.iso");

        Assert.StartsWith("game-", XemuLaunchPlan.CacheNamespace(0, game), StringComparison.Ordinal);
        Assert.NotEqual(
            XemuLaunchPlan.CacheNamespace(0, game),
            XemuLaunchPlan.CacheNamespace(0, other),
            StringComparer.Ordinal);
        Assert.Equal(
            XemuLaunchPlan.CacheNamespace(0, game),
            XemuLaunchPlan.CacheNamespace(0, game),
            StringComparer.Ordinal);
        Assert.Equal("title-4D530004", XemuLaunchPlan.CacheNamespace(0x4D530004, game));
    }

    [Fact]
    public void CacheNamespace_ChangesWhenTheXbeStampChanges()
    {
        string game = Path.Combine(_root, "media", "game.iso");

        Assert.NotEqual(
            XemuLaunchPlan.CacheNamespace(0x4D530004, game, 0x11223344, 0x00200000),
            XemuLaunchPlan.CacheNamespace(0x4D530004, game, 0x11223345, 0x00200000),
            StringComparer.Ordinal);
        Assert.NotEqual(
            XemuLaunchPlan.CacheNamespace(0, game, 0x11223344, 0x00200000),
            XemuLaunchPlan.CacheNamespace(0, game, 0x11223344, 0x00200001),
            StringComparer.Ordinal);
        Assert.StartsWith(
            XemuLaunchPlan.CacheNamespace(0, game) + "-",
            XemuLaunchPlan.CacheNamespace(0, game, 0x11223344, 0x00200000),
            StringComparison.Ordinal);
        Assert.Equal(
            "title-4D530004-11223344-00200000",
            XemuLaunchPlan.CacheNamespace(0x4D530004, game, 0x11223344, 0x00200000));
    }

    [Fact]
    public void Create_AttachesTheNetplayTunnelForXbox()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));

        Assert.True(launch.NetplayEnabled);
        Assert.Equal(9368, launch.NetplayBindPort);
        Assert.Equal(9369, launch.NetplayBridgePort);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_UsesTheOnlineCabinetLinkOverride()
    {
        var link = new ChihiroLinkSettings
        {
            Enabled = true,
            Cabinets = 2,
            Cabinet = 2,
            Host = "127.0.0.1",
            Port = 9100,
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"),
            netplay: null,
            chihiroLinkOverride: link);

        Assert.True(launch.ChihiroLinkEnabled);
        Assert.Equal(2, launch.ChihiroLinkCabinets);
        Assert.Equal(2, launch.ChihiroLinkCabinet);
        Assert.Equal("127.0.0.1", launch.ChihiroLinkHost);
        Assert.Equal(9100, launch.ChihiroLinkPort);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_DisablesXboxPadAutoBindForAChihiro()
    {
        XemuLaunchSettings chihiro = XemuLaunchPlan.Create(
            Settings(),
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"));

        XemuLaunchSettings xbox = XemuLaunchPlan.Create(
            Settings(),
            null,
            640,
            480,
            Path.Combine(_root, "work"));

        Assert.False(chihiro.InputAutoBind);
        Assert.True(xbox.InputAutoBind);
    }

    [Fact]
    public void Create_CopiesTheChihiroGamepadMap()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.Gamepad = new ChihiroGamepadSettings
        {
            Player1 = 2,
            Player2 = 3,
            DeadZonePercent = 12,
            AimDeadZonePercent = 9,
            TriggerThresholdPercent = 35,
            Start = ChihiroGamepadSettings.BindingB,
            Trigger = ChihiroGamepadSettings.BindingLeftTrigger,
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"));

        Assert.Equal(2, launch.ChihiroGamepad.Player1);
        Assert.Equal(3, launch.ChihiroGamepad.Player2);
        Assert.Equal(12, launch.ChihiroGamepad.DeadZonePercent);
        Assert.Equal(9, launch.ChihiroGamepad.AimDeadZonePercent);
        Assert.Equal(35, launch.ChihiroGamepad.TriggerThresholdPercent);
        Assert.Equal(ChihiroGamepadSettings.BindingB, launch.ChihiroGamepad.Start);
        Assert.Equal(ChihiroGamepadSettings.BindingLeftTrigger, launch.ChihiroGamepad.Trigger);
        Assert.NotSame(settings.Chihiro.Gamepad, launch.ChihiroGamepad);
    }

    [Fact]
    public void Create_DoesNotAttachTheNetplayTunnelToAChihiro()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));

        Assert.False(launch.NetplayEnabled);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_DetectsARawHdd()
    {
        string raw = Path.Combine(_root, "firmware", "xbox_hdd.raw");
        File.WriteAllBytes(raw, []);
        EmulatorSettings settings = Settings(raw);

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(raw, launch.HddPath);
        Assert.Equal("raw", launch.HddFormat);
        Assert.Equal(Path.Combine(_root, "work", "xbox_snapshots.qcow2"), launch.SnapshotStorePath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_PrefersTheDiscPassedForThisLaunch()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            Path.Combine(_root, "media", "other.iso"),
            1280,
            720,
            Path.Combine(_root, "work"));

        Assert.Equal(Path.Combine(_root, "media", "other.iso"), launch.DvdPath);
        Assert.Equal(1280, launch.WindowWidth);
    }

    [Fact]
    public void Create_AcceptsAnExtractedGameFolder()
    {
        string folder = Path.Combine(_root, "media", "Extracted Game");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "default.xbe"), [0]);

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(),
            folder,
            640,
            480,
            Path.Combine(_root, "work"));

        Assert.Equal(folder, launch.DvdPath);
        Assert.Empty(launch.Validate());
        Assert.Equal(
            Path.Combine(
                _root,
                "work",
                "shader-cache",
                XemuLaunchPlan.CacheNamespace(0, folder)),
            launch.ShaderCacheDirectory);

        string empty = Path.Combine(_root, "media", "Not A Game");
        Directory.CreateDirectory(empty);
        XemuLaunchSettings rejected = launch with { DvdPath = empty };
        Assert.Contains(
            rejected.Validate(),
            error => error.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_KeepsTheExperimental256MbChoice()
    {
        EmulatorSettings settings = Settings();
        settings.RamMb = 256;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(256, launch.RamMb);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_MapsTheConfiguredMemoryCards()
    {
        EmulatorSettings settings = Settings();
        string cards = Path.Combine(_root, "cards");
        Directory.CreateDirectory(cards);
        string card = Path.Combine(cards, "player1-a.img");
        File.WriteAllBytes(card, [1]);
        settings.MemoryCards[0] = card;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(card, launch.MemoryCards[0]);
    }

    [Fact]
    public void Create_MapsTheCommunicatorSettings()
    {
        EmulatorSettings settings = Settings();
        settings.Communicator = new CommunicatorSettings
        {
            Slot = 4,
            MicrophoneEnabled = false,
            MicrophoneGainPercent = 150,
            EarpieceEnabled = true,
            EarpieceVolumePercent = 25,
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(4, launch.CommunicatorSlot);
        Assert.False(launch.CommunicatorMicrophoneEnabled);
        Assert.Equal(1.5, launch.CommunicatorMicrophoneGain);
        Assert.True(launch.CommunicatorEarpieceEnabled);
        Assert.Equal(0.25, launch.CommunicatorEarpieceGain);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_DropsTheCommunicatorForAChihiroLaunch()
    {
        EmulatorSettings settings = Settings();
        settings.Communicator.Slot = 0;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, Path.Combine(_root, "media", "game.bin"), 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(XemuLaunchSettings.MachineChihiro, launch.Machine);
        Assert.Equal(CommunicatorSettings.DetachedSlot, launch.CommunicatorSlot);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Validate_RejectsACommunicatorSharingAMemoryCardSlot()
    {
        EmulatorSettings settings = Settings();
        string card = Path.Combine(_root, "cards", "player1-a.img");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(card)!);
        File.WriteAllBytes(card, [1]);
        settings.MemoryCards[0] = card;
        settings.Communicator.Slot = 0;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Contains(
            launch.Validate(),
            error => error.Contains("cannot share", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_DropsMemoryCardsForAChihiroLaunch()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.Enabled = true;
        settings.MemoryCards[0] = Path.Combine(_root, "cards", "player1-a.img");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(XemuLaunchSettings.MachineChihiro, launch.Machine);
        Assert.Empty(launch.MemoryCards);
    }

    [Fact]
    public void Create_UsesTheChihiroForANetbootImage()
    {
        EmulatorSettings settings = Settings();
        string image = Path.Combine(_root, "media", "game.bin");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(XemuLaunchSettings.MachineChihiro, launch.Machine);
        Assert.True(launch.IsChihiro);
        Assert.Equal(128, launch.RamMb);
        Assert.Equal(string.Empty, launch.HddPath);
        Assert.Equal("auto", launch.HddFormat);
        Assert.Equal(string.Empty, launch.SnapshotStorePath);
        Assert.Equal(string.Empty, launch.InputSinkName);
        Assert.Equal(image, launch.DvdPath);
        Assert.Equal(Path.Combine(_root, "firmware", ChihiroSettings.BiosFileName), launch.ChihiroBiosPath);
        Assert.Equal(
            Path.Combine(_root, "firmware", ChihiroSettings.MediaboardFileName),
            launch.ChihiroMediaboardPath);
        Assert.Equal(
            Path.Combine(_root, "firmware", ChihiroSettings.NetFirmwareFileName),
            launch.ChihiroNetFirmwarePath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_ForcesChihiroForADirectSourceOpenedExplicitly()
    {
        EmulatorSettings settings = Settings();
        string source = Path.Combine(_root, "media", "game.iso");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            source,
            640,
            480,
            Path.Combine(_root, "work"),
            forceChihiro: true);

        Assert.Equal(XemuLaunchSettings.MachineChihiro, launch.Machine);
        Assert.True(launch.IsChihiro);
        Assert.Equal(source, launch.DvdPath);
        Assert.Equal(string.Empty, launch.ChihiroDiscKeyPath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_ResolvesTheSavedChihiroDiscKey()
    {
        EmulatorSettings settings = Settings();
        string source = Path.Combine(_root, "media", "game.cue");
        string key = Path.Combine(_root, "media", "game-key.zip");
        File.WriteAllBytes(source, []);
        File.WriteAllBytes(key, []);
        settings.Chihiro.DiscKeys[source] = key;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            source,
            640,
            480,
            Path.Combine(_root, "work"),
            forceChihiro: true);

        Assert.Equal(key, launch.ChihiroDiscKeyPath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_ReportsAMissingSavedChihiroDiscKey()
    {
        EmulatorSettings settings = Settings();
        string source = Path.Combine(_root, "media", "game.cue");
        File.WriteAllBytes(source, []);
        settings.Chihiro.DiscKeys[source] = Path.Combine(_root, "media", "missing-key.zip");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            source,
            640,
            480,
            Path.Combine(_root, "work"),
            forceChihiro: true);

        Assert.Contains(
            launch.Validate(),
            error => error.Contains("key archive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DescribeProblem_RejectsCore2ForAForcedChihiroSource()
    {
        string coreDirectory = Path.Combine(_root, "xbased-chihiro");
        _ = Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10"}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Normalize();

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings,
            Path.Combine(_root, "media", "game.iso"),
            Path.Combine(_root, "work"),
            forceChihiro: true);

        Assert.NotNull(problem);
        Assert.Contains("Sega Chihiro", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_LeavesTheNetworkFirmwareEmptyWhenItIsNotPresent()
    {
        EmulatorSettings settings = Settings();
        string image = Path.Combine(_root, "media", "game.bin");
        File.Delete(Path.Combine(_root, "firmware", ChihiroSettings.NetFirmwareFileName));

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.IsChihiro);
        Assert.Equal(string.Empty, launch.ChihiroNetFirmwarePath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_CopiesTheCabinetLinkSettings()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.Link = new ChihiroLinkSettings
        {
            Enabled = true,
            Cabinets = 3,
            Cabinet = 2,
            Host = "10.0.0.1",
            Port = 9200,
        };
        string image = Path.Combine(_root, "media", "game.bin");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.IsChihiro);
        Assert.True(launch.ChihiroLinkEnabled);
        Assert.Equal(3, launch.ChihiroLinkCabinets);
        Assert.Equal(2, launch.ChihiroLinkCabinet);
        Assert.Equal("10.0.0.1", launch.ChihiroLinkHost);
        Assert.Equal(9200, launch.ChihiroLinkPort);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_CopiesTheCabinetKeys()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.Jvs.Coin = 35;
        settings.Chihiro.Jvs.GsTrigger = 1003;
        settings.Chihiro.Jvs.GundamPedal = 46;
        settings.Chihiro.Jvs.Profile = "wmmt2";
        settings.Chihiro.JvsP2.Start = 89;
        settings.Chihiro.JvsP2.CardIn = 20;
        settings.Chihiro.JvsP2.AimSpeed = 125;
        settings.Chihiro.JvsP2.GsReload = 44;
        string image = Path.Combine(_root, "media", "game.bin");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(35, launch.ChihiroJvs.Coin);
        Assert.Equal(1003, launch.ChihiroJvs.GsTrigger);
        Assert.Equal(46, launch.ChihiroJvs.GundamPedal);
        Assert.Equal("wmmt2", launch.ChihiroJvs.Profile);
        Assert.Equal(89, launch.ChihiroJvsP2.Start);
        Assert.Equal(20, launch.ChihiroJvsP2.CardIn);
        Assert.Equal(125, launch.ChihiroJvsP2.AimSpeed);
        Assert.Equal(44, launch.ChihiroJvsP2.GsReload);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_CopiesTheCabinetSettings()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.FreePlay = true;
        settings.Chihiro.Region = "jp";
        settings.Chihiro.DimmSize = "512";
        settings.Chihiro.BoardType = "type3";
        settings.Chihiro.ForceFeedback = true;
        settings.Chihiro.FfbStrength = 150;
        settings.Chihiro.FfbInvert = true;
        settings.Chihiro.WheelWeight = 70;
        settings.Chihiro.WheelAutocenter = false;
        settings.Chihiro.WheelAutocenterStrength = 80;
        settings.Chihiro.PointerDevices = true;
        settings.Chihiro.PointerP1 = "XGrid Test Light Gun 1";
        settings.Chihiro.PointerP2 = "XGrid Test Light Gun 2";
        string image = Path.Combine(_root, "media", "game.bin");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.ChihiroFreePlay);
        Assert.Equal("jp", launch.ChihiroRegion);
        Assert.Equal("512", launch.ChihiroDimmSize);
        Assert.Equal("type3", launch.ChihiroBoardType);
        Assert.True(launch.ChihiroForceFeedback);
        Assert.Equal(150, launch.ChihiroFfbStrength);
        Assert.True(launch.ChihiroFfbInvert);
        Assert.Equal(70, launch.ChihiroWheelWeight);
        Assert.False(launch.ChihiroWheelAutocenter);
        Assert.Equal(80, launch.ChihiroWheelAutocenterStrength);
        Assert.True(launch.ChihiroPointerDevices);
        Assert.Equal("XGrid Test Light Gun 1", launch.ChihiroPointerP1);
        Assert.Equal("XGrid Test Light Gun 2", launch.ChihiroPointerP2);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_CopiesTheCardReaderSettings()
    {
        EmulatorSettings settings = Settings();
        settings.Chihiro.CardReader.Enabled = false;
        settings.Chihiro.CardReader.Hw210Slot1 = "C:\\cards\\p1.bin";
        settings.Chihiro.CardReader.Hw210Slot2 = "C:\\cards\\p2.bin";
        settings.Chihiro.CardReader.Hw210Gundam = "C:\\cards\\gundam.bin";
        settings.Chihiro.CardReader.Crp1231Mt1 = "C:\\cards\\mt1.bin";
        settings.Chihiro.CardReader.Crp1231Mt2 = "C:\\cards\\mt2.bin";
        string image = Path.Combine(_root, "media", "game.bin");

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, image, 640, 480, Path.Combine(_root, "work"));

        Assert.False(launch.ChihiroCardReader.Enabled);
        Assert.Equal("C:\\cards\\p1.bin", launch.ChihiroCardReader.Hw210Slot1);
        Assert.Equal("C:\\cards\\p2.bin", launch.ChihiroCardReader.Hw210Slot2);
        Assert.Equal("C:\\cards\\gundam.bin", launch.ChihiroCardReader.Hw210Gundam);
        Assert.Equal("C:\\cards\\mt1.bin", launch.ChihiroCardReader.Crp1231Mt1);
        Assert.Equal("C:\\cards\\mt2.bin", launch.ChihiroCardReader.Crp1231Mt2);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void DescribeProblem_ReportsMissingChihiroFirmware()
    {
        string directory = Path.Combine(_root, "empty-chihiro");
        _ = Directory.CreateDirectory(directory);
        EmulatorSettings settings = Settings();
        settings.Chihiro.Enabled = true;
        settings.Chihiro.FirmwareDirectory = directory;

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, Path.Combine(_root, "media", "game.bin"), Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("Chihiro BIOS", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_CopiesGraphicsAndAudioSettings()
    {
        EmulatorSettings settings = Settings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;
        settings.Graphics.SurfaceScale = 3;
        settings.Graphics.Brightness = 25;
        settings.Graphics.Contrast = -10;
        settings.Graphics.Saturation = 40;
        settings.Graphics.Gamma = 120;
        settings.Graphics.IntegerScale = true;
        settings.Graphics.Overscan = 5;
        settings.Graphics.CropLeft = 8;
        settings.Graphics.CropRight = 12;
        settings.Graphics.CropTop = 4;
        settings.Graphics.CropBottom = 6;
        settings.Graphics.Fxaa = true;
        settings.Graphics.Anisotropy = 8;
        settings.Graphics.Downsample = 2;
        settings.Graphics.ShaderPreset = "crt/crt-geom.slangp";
        settings.Graphics.ShaderPresetParams = "CRTgamma=2.4";
        settings.Graphics.Filtering = GraphicsSettings.FilterNearest;
        settings.Graphics.StartupSize = "1920x1080";
        settings.Graphics.VSync = true;
        settings.Graphics.FullscreenOnStartup = true;
        settings.Graphics.AspectRatio = "16x9";
        settings.Graphics.Fit = "stretch";
        settings.Graphics.AvPack = "composite";
        settings.Audio.UseDsp = true;
        settings.Audio.UseDspJit = true;
        settings.Audio.Hrtf = false;
        settings.Audio.Surround = true;
        settings.Audio.VolumeLimit = 0.75;
        settings.Audio.VoiceWorkers = 4;
        settings.Audio.Backend = AudioSettings.BackendWav;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal("VULKAN", launch.Renderer);
        Assert.Equal(3, launch.SurfaceScale);
        Assert.Equal(25, launch.Brightness);
        Assert.Equal(-10, launch.Contrast);
        Assert.Equal(40, launch.Saturation);
        Assert.Equal(120, launch.Gamma);
        Assert.True(launch.IntegerScale);
        Assert.Equal(5, launch.Overscan);
        Assert.Equal(8, launch.CropLeft);
        Assert.Equal(12, launch.CropRight);
        Assert.Equal(4, launch.CropTop);
        Assert.Equal(6, launch.CropBottom);
        Assert.True(launch.Fxaa);
        Assert.Equal(8, launch.Anisotropy);
        Assert.Equal(2, launch.Downsample);
        Assert.Equal("crt/crt-geom.slangp", launch.ShaderPreset);
        Assert.Equal("CRTgamma=2.4", launch.ShaderPresetParams);
        Assert.Equal("nearest", launch.Filtering);
        Assert.Equal("1920x1080", launch.StartupSize);
        Assert.True(launch.VSync);
        Assert.True(launch.FullscreenOnStartup);
        Assert.Equal("16x9", launch.AspectRatio);
        Assert.Equal("stretch", launch.Fit);
        Assert.Equal("composite", launch.AvPack);
        Assert.True(launch.AudioDspJit);
        Assert.False(launch.Hrtf);
        Assert.True(launch.AudioSurround);
        Assert.Equal(0.75, launch.VolumeLimit);
        Assert.Equal(4, launch.VoiceWorkers);
        Assert.Equal(Path.Combine(_root, "work", "audio.wav"), launch.AudioWavPath);
    }

    [Fact]
    public void Create_FillsUnsetFirmwareFromTheCoreDirectory()
    {
        var settings = new EmulatorSettings
        {
            BiosPath = Path.Combine(_root, "firmware", "Complex_4627.bin"),
            XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe"),
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        // The development layout keeps every image beside the core, so an
        // empty shell setting still produces a complete launch.
        Assert.Equal(Path.Combine(_root, "firmware", "mcpx_1.0.bin"), launch.BootRomPath);
        Assert.Equal(Path.Combine(_root, "firmware", "eeprom.bin"), launch.EepromPath);
        Assert.Equal(Path.Combine(_root, "firmware", "xbox_hdd.qcow2"), launch.HddPath);
        Assert.Equal("qcow2", launch.HddFormat);
        Assert.Equal(Path.Combine(_root, "work", "xbox_snapshots.qcow2"), launch.SnapshotStorePath);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_ResolvesTheAutoEepromProfileFromTheDiscAndLanguage()
    {
        EmulatorSettings settings = Settings();
        settings.Language = "de";
        settings.Eeprom.Region = EepromSettings.RegionAuto;
        settings.Eeprom.Language = EepromSettings.LanguageAuto;
        settings.Eeprom.VideoStandard = EepromSettings.VideoAuto;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameRegion: 0x00000004u);

        Assert.Equal(EepromSettings.RegionEurope, launch.EepromRegion);
        Assert.Equal(EepromSettings.RegionAuto, launch.EepromRegionChoice);
        Assert.Equal(EepromSettings.LanguageGerman, launch.EepromLanguage);
        Assert.Equal(EepromSettings.VideoPalI, launch.EepromVideoStandard);
        Assert.Equal(EepromSettings.VideoAuto, launch.EepromVideoStandardChoice);
    }

    [Fact]
    public void Create_AppliesTheMagic480pCompatibilityDefaultOnHdtv()
    {
        EmulatorSettings settings = Settings();
        settings.Eeprom.Video480p = EepromSettings.FlagAuto;
        settings.Graphics.AvPack = "hdtv";

        XemuLaunchSettings magic = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4947800Eu);
        XemuLaunchSettings other = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4D539999u);

        Assert.Equal(EepromSettings.FlagOn, magic.EepromVideo480p);
        Assert.Equal(EepromSettings.FlagAuto, other.EepromVideo480p);

        settings.Graphics.AvPack = "composite";
        XemuLaunchSettings composite = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4947800Eu);
        Assert.Equal(EepromSettings.FlagAuto, composite.EepromVideo480p);

        settings.Graphics.AvPack = "hdtv";
        settings.Eeprom.Video480p = EepromSettings.FlagOff;
        XemuLaunchSettings explicitOff = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4947800Eu);
        Assert.Equal(EepromSettings.FlagOff, explicitOff.EepromVideo480p);

        settings.Eeprom.Video480p = EepromSettings.FlagOn;
        XemuLaunchSettings explicitOn = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameTitleId: 0x4947800Eu);
        Assert.Equal(EepromSettings.FlagOn, explicitOn.EepromVideo480p);
    }

    [Fact]
    public void Create_KeepsAnExplicitEepromProfile()
    {
        EmulatorSettings settings = Settings();
        settings.Eeprom.Region = EepromSettings.RegionJapan;
        settings.Eeprom.Language = EepromSettings.LanguageFrench;
        settings.Eeprom.VideoStandard = EepromSettings.VideoPalM;
        settings.Eeprom.VideoAspect = EepromSettings.VideoAspectWidescreen;
        settings.Eeprom.Video480p = EepromSettings.FlagOn;
        settings.Eeprom.Video720p = EepromSettings.FlagOff;
        settings.Eeprom.Video1080i = EepromSettings.FlagOn;
        settings.Eeprom.VideoPal60 = EepromSettings.FlagOff;
        settings.Eeprom.AudioMode = EepromSettings.AudioModeSurround;
        settings.Eeprom.AudioAc3 = EepromSettings.FlagOn;
        settings.Eeprom.AudioDts = EepromSettings.FlagOff;
        settings.Eeprom.DvdRegion = EepromSettings.DvdRegion2;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            gameRegion: 0x00000001u);

        Assert.Equal(EepromSettings.RegionJapan, launch.EepromRegion);
        Assert.Equal(EepromSettings.RegionJapan, launch.EepromRegionChoice);
        Assert.Equal(EepromSettings.LanguageFrench, launch.EepromLanguage);
        Assert.Equal(EepromSettings.VideoPalM, launch.EepromVideoStandard);
        Assert.Equal(EepromSettings.VideoPalM, launch.EepromVideoStandardChoice);
        Assert.Equal(EepromSettings.VideoAspectWidescreen, launch.EepromVideoAspect);
        Assert.Equal(EepromSettings.FlagOn, launch.EepromVideo480p);
        Assert.Equal(EepromSettings.FlagOff, launch.EepromVideo720p);
        Assert.Equal(EepromSettings.FlagOn, launch.EepromVideo1080i);
        Assert.Equal(EepromSettings.FlagOff, launch.EepromVideoPal60);
        Assert.Equal(EepromSettings.AudioModeSurround, launch.EepromAudioMode);
        Assert.Equal(EepromSettings.FlagOn, launch.EepromAudioAc3);
        Assert.Equal(EepromSettings.FlagOff, launch.EepromAudioDts);
        Assert.Equal(EepromSettings.DvdRegion2, launch.EepromDvdRegion);
    }

    [Fact]
    public void Create_AppliesPerTitleVideoFlagsToTheEepromProfile()
    {
        EmulatorSettings settings = Settings();
        settings.Eeprom.VideoAspect = EepromSettings.VideoAspectNormal;
        settings.Eeprom.Video480p = EepromSettings.FlagOff;
        settings.Eeprom.Video720p = EepromSettings.FlagOn;
        settings.Eeprom.AudioMode = EepromSettings.AudioModeStereo;
        string image = Path.Combine(_root, "media", "game.iso");
        settings.TitleOverrides[image] = new TitleOverride
        {
            VideoFlags = new TitleVideoFlagsOverride
            {
                Aspect = EepromSettings.VideoAspectWidescreen,
                Hdtv480p = true,
                Hdtv720p = false,
                Hdtv1080i = true,
                Pal60 = false,
            },
        };

        EmulatorSettings effective = settings.WithTitleOverride(image);
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            effective,
            image,
            640,
            480,
            Path.Combine(_root, "work"));

        Assert.Equal(EepromSettings.VideoAspectWidescreen, launch.EepromVideoAspect);
        Assert.Equal(EepromSettings.FlagOn, launch.EepromVideo480p);
        Assert.Equal(EepromSettings.FlagOff, launch.EepromVideo720p);
        Assert.Equal(EepromSettings.FlagOn, launch.EepromVideo1080i);
        Assert.Equal(EepromSettings.FlagOff, launch.EepromVideoPal60);
        // Flags the title does not set keep the global profile.
        Assert.Equal(EepromSettings.AudioModeStereo, launch.EepromAudioMode);
        // The saved global profile is untouched.
        Assert.Equal(EepromSettings.VideoAspectNormal, settings.Eeprom.VideoAspect);
        Assert.Equal(EepromSettings.FlagOff, settings.Eeprom.Video480p);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_StartsOpenGlWhenTheCoreWasBuiltWithoutVulkan()
    {
        // The build writes its renderer list beside the core; the shell must not
        // hand a Vulkan renderer to a binary that cannot start one.
        File.WriteAllText(
            Path.Combine(_root, "firmware", CoreCapabilities.FileName),
            """{"version":"0.8.139","renderers":["OPENGL","NULL"]}""");
        EmulatorSettings settings = Settings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.RendererOpenGl, launch.Renderer);
    }

    [Fact]
    public void Create_KeepsVulkanWhenTheCoreReportsIt()
    {
        File.WriteAllText(
            Path.Combine(_root, "firmware", CoreCapabilities.FileName),
            """{"version":"0.8.139","renderers":["OPENGL","VULKAN","NULL"]}""");
        EmulatorSettings settings = Settings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.RendererVulkan, launch.Renderer);
    }

    [Fact]
    public void Create_StartsOpenGlWhenTheCoreHasNoVulkan()
    {
        File.WriteAllText(
            Path.Combine(_root, "firmware", CoreCapabilities.FileName),
            """{"version":"0.8.139","renderers":["OPENGL","NULL"]}""");
        EmulatorSettings settings = Settings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.RendererOpenGl, launch.Renderer);
    }

    [Fact]
    public void Create_CoercesARemovedRendererToOpenGl()
    {
        File.WriteAllText(
            Path.Combine(_root, "firmware", CoreCapabilities.FileName),
            """{"version":"0.8.139","renderers":["OPENGL","NULL"]}""");
        EmulatorSettings settings = Settings();
        settings.Graphics.Renderer = "D3D11";

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.RendererOpenGl, launch.Renderer);
    }

    [Fact]
    public void ResolveRenderer_LeavesTheOtherRenderersAlone()
    {
        File.WriteAllText(
            Path.Combine(_root, "firmware", CoreCapabilities.FileName),
            """{"renderers":["OPENGL","NULL"]}""");
        CoreCapabilities capabilities = CoreCapabilities.ReadFromDirectory(Path.Combine(_root, "firmware"))!;

        Assert.Equal(
            GraphicsSettings.RendererNull,
            XemuLaunchPlan.ResolveRenderer(GraphicsSettings.RendererNull, capabilities));
        Assert.Equal(
            GraphicsSettings.RendererOpenGl,
            XemuLaunchPlan.ResolveRenderer(GraphicsSettings.RendererOpenGl, capabilities));
        Assert.Equal(
            GraphicsSettings.RendererVulkan,
            XemuLaunchPlan.ResolveRenderer(GraphicsSettings.RendererVulkan, null));
    }

    [Fact]
    public void Create_UsesNativePresentationByDefaultAndKeepsThePadSink()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(), null, 640, 480, Path.Combine(_root, "work"));

        // The shell never requests a frame section: the core owns the picture.
        Assert.Empty(launch.DisplaySinkName);

        // The shell publishes pads through the portable input sink whenever
        // the host supports it; a Chihiro launch keeps the core's own input.
        bool shellHost = XemuInputSink.IsSupported;
        Assert.Equal(shellHost, !string.IsNullOrEmpty(launch.InputSinkName));
    }

    [Fact]
    public void Create_RequestsMouseCaptureOnlyForShellXboxLaunchesWithMouseInput()
    {
        EmulatorSettings settings = Settings();
        XemuLaunchSettings plain = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(plain.MouseCaptureRequested);

        settings.Input.MouseStick = "right";
        XemuLaunchSettings stick = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(stick.MouseCaptureRequested);

        settings.Input.MouseStick = MouseStickTargets.Key(MouseStickTarget.Off);
        settings.Input.MouseButtons[nameof(PadAction.A)] = nameof(XGridMouseButton.Left);
        XemuLaunchSettings button = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(button.MouseCaptureRequested);

        // A Chihiro launch has no shell input sink, so it never asks the core
        // window to capture the mouse for shell-side mapping.
        XemuLaunchSettings chihiro = XemuLaunchPlan.Create(
            Settings(),
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"));
        Assert.False(chihiro.MouseCaptureRequested);
    }

    [Fact]
    public void Create_CopiesAutoFrameRateLimitAndValidatesIt()
    {
        EmulatorSettings settings = Settings();
        settings.Graphics.FrameRateLimit = GraphicsSettings.FrameRateLimitAuto;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.FrameRateLimitAuto, launch.FrameRateLimit);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Validate_RejectsAFrameRateLimitBelowAuto()
    {
        var launch = new XemuLaunchSettings
        {
            CorePath = Path.Combine(_root, "firmware", "XGridCore.exe"),
            BootRomPath = Path.Combine(_root, "firmware", "mcpx_1.0.bin"),
            FlashRomPath = Path.Combine(_root, "firmware", "bios.bin"),
            EepromPath = Path.Combine(_root, "firmware", "eeprom.bin"),
            HddPath = Path.Combine(_root, "firmware", "xbox_hdd.qcow2"),
            FrameRateLimit = -2,
            WorkingDirectory = Path.Combine(_root, "work"),
        };

        Assert.Contains(
            launch.Validate(),
            message => message.Contains("frame-rate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Create_CopiesThePresentationPacingAndOverlay()
    {
        EmulatorSettings settings = Settings();
        settings.ShowFpsOverlay = true;
        settings.ShowDiagnosticOverlay = true;
        settings.ShowStatsOverlay = true;
        settings.ShowInputOverlay = true;
        settings.OverlayPosition = 3;
        settings.OverlayScale = 2;
        settings.OverlayOpacity = 80;
        settings.OverlayDetail = 2;
        settings.OverlayUpdateMilliseconds = 500;
        settings.OverlayMargin = 24;
        settings.Graphics.FrameRateLimit = 60;
        settings.Graphics.FrameSkip = true;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.FpsOverlay);
        Assert.True(launch.DiagnosticOverlay);
        Assert.True(launch.StatsOverlay);
        Assert.True(launch.InputOverlay);
        Assert.Equal(3, launch.OverlayPosition);
        Assert.Equal(2, launch.OverlayScale);
        Assert.Equal(80, launch.OverlayOpacity);
        Assert.Equal(2, launch.OverlayDetail);
        Assert.Equal(500, launch.OverlayUpdateMilliseconds);
        Assert.Equal(24, launch.OverlayMargin);
        Assert.Equal(60, launch.FrameRateLimit);
        Assert.True(launch.FrameSkip);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Validate_RejectsAnOutOfRangeFrameRateLimit()
    {
        EmulatorSettings settings = Settings();
        settings.Graphics.FrameRateLimit = 1001;

        // The launch-plan layer normalizes unknown persisted values, so create
        // the settings directly to pin the core contract itself.
        var launch = new XemuLaunchSettings
        {
            CorePath = settings.XemuCorePath,
            BootRomPath = settings.McpxRomPath,
            FlashRomPath = settings.BiosPath,
            EepromPath = settings.EepromPath,
            HddPath = settings.HddPath,
            FrameRateLimit = 1001,
            WorkingDirectory = Path.Combine(_root, "work"),
        };

        Assert.Contains(launch.Validate(), message => message.Contains("frame-rate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_RejectsAnOutOfRangeOverlayStyle()
    {
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            Settings(), null, 640, 480, Path.Combine(_root, "work")) with
        {
            OverlayPosition = 4,
            OverlayOpacity = 10,
            OverlayDetail = 3,
            OverlayUpdateMilliseconds = 50,
            OverlayMargin = 100,
        };

        IReadOnlyList<string> errors = launch.Validate();

        Assert.Contains(errors, message =>
            message.Contains("overlay corner", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, message =>
            message.Contains("overlay opacity", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, message =>
            message.Contains("overlay detail", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, message =>
            message.Contains("overlay update interval", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, message =>
            message.Contains("overlay margin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DescribeProblem_ReportsTheFirstBlockingReason()
    {
        string work = Path.Combine(_root, "work");

        // With a core present, a configuration without a BIOS is refused for that
        // reason; the fixture core keeps this independent of the build layout.
        var noBios = new EmulatorSettings
        {
            XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe"),
            BiosPath = string.Empty,
        };
        Assert.Contains(
            "BIOS",
            XemuLaunchPlan.DescribeProblem(noBios, null, work),
            StringComparison.OrdinalIgnoreCase);

        Assert.Null(XemuLaunchPlan.DescribeProblem(Settings(), null, work));
    }

    [Fact]
    public void DescribeProblem_ReportsAMissingStorageImage()
    {
        EmulatorSettings settings = Settings(Path.Combine(_root, "media", "absent.qcow2"));

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("hard-disk", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_ReportsAStorageImageHeldByAnotherProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string hdd = Path.Combine(_root, "firmware", "xbox_hdd.qcow2");
        using (var holder = new FileStream(hdd, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.True(holder.CanWrite);
            string? problem = XemuLaunchPlan.DescribeProblem(
                Settings(), null, Path.Combine(_root, "work"));

            Assert.NotNull(problem);
            Assert.Contains("hard-disk", problem, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Null(XemuLaunchPlan.DescribeProblem(Settings(), null, Path.Combine(_root, "work")));
    }

    [Fact]
    public void DescribeProblem_ReportsAMissingMcpxBootRom()
    {
        EmulatorSettings settings = Settings();
        settings.McpxRomPath = Path.Combine(_root, "firmware", "absent-mcpx.bin");

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("MCPX boot ROM", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_ReportsAMissingEepromImage()
    {
        EmulatorSettings settings = Settings();
        settings.EepromPath = Path.Combine(_root, "firmware", "absent-eeprom.bin");

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("EEPROM", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_WantsADiscFileThatExists()
    {
        EmulatorSettings settings = Settings();
        string missing = Path.Combine(_root, "media", "absent.iso");

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, missing, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("does not exist", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_AcceptsAFileTreeZar()
    {
        // The core synthesizes an XDVDFS volume for a file-tree archive, so the
        // shell must not pre-reject it as it did before the synthesizer landed.
        string archive = Path.Combine(_root, "media", "tree.zar");
        WriteFileTreeArchive(archive);

        string? problem = XemuLaunchPlan.DescribeProblem(
            Settings(), archive, Path.Combine(_root, "work"));

        Assert.Null(problem);
    }

    [Fact]
    public void ResolveRenderer_AutoUsesVulkanWhenTheBuildListsIt()
    {
        string withDir = Path.Combine(_root, "manifest-with");
        string withoutDir = Path.Combine(_root, "manifest-without");
        _ = Directory.CreateDirectory(withDir);
        _ = Directory.CreateDirectory(withoutDir);
        File.WriteAllText(
            Path.Combine(withDir, CoreCapabilities.FileName),
            """{"renderers":["OPENGL","VULKAN","NULL"]}""");
        File.WriteAllText(
            Path.Combine(withoutDir, CoreCapabilities.FileName),
            """{"renderers":["OPENGL","NULL"]}""");

        CoreCapabilities with = CoreCapabilities.ReadFromDirectory(withDir)
            ?? throw new InvalidOperationException("manifest did not parse");
        CoreCapabilities without = CoreCapabilities.ReadFromDirectory(withoutDir)
            ?? throw new InvalidOperationException("manifest did not parse");

        Assert.Equal(
            GraphicsSettings.RendererVulkan,
            XemuLaunchPlan.ResolveRenderer(
                GraphicsSettings.RendererAuto, with, RendererState.Unknown));
        Assert.Equal(
            GraphicsSettings.RendererOpenGl,
            XemuLaunchPlan.ResolveRenderer(
                GraphicsSettings.RendererAuto, without, RendererState.Unknown));
        Assert.Equal(
            GraphicsSettings.RendererOpenGl,
            XemuLaunchPlan.ResolveRenderer(
                GraphicsSettings.RendererAuto, null, RendererState.Unknown));
        Assert.Equal(
            GraphicsSettings.RendererOpenGl,
            XemuLaunchPlan.ResolveRenderer(
                GraphicsSettings.RendererAuto,
                with,
                new RendererState(true, "device initialization failed")));
        Assert.Equal(
            GraphicsSettings.RendererVulkan,
            XemuLaunchPlan.ResolveRenderer(
                GraphicsSettings.RendererAuto,
                with,
                new RendererState(false, string.Empty)));
    }

    [Fact]
    public void Create_UsesTheInsigniaNatProfileAndDnsOverride()
    {
        EmulatorSettings settings = Settings();
        settings.Network.Profile = NetworkSettings.ProfileInsignia;
        settings.Network.InsigniaPrimaryDns = "46.101.64.175";

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(XemuLaunchSettings.NetworkProfileInsignia, launch.NetworkProfile);
        Assert.Equal("46.101.64.175", launch.NetworkDns);
        Assert.False(launch.NetplayEnabled);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_SystemLinkOverridesInsigniaForTheLaunch()
    {
        EmulatorSettings settings = Settings();
        settings.Network.Profile = NetworkSettings.ProfileInsignia;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));

        Assert.Equal(XemuLaunchSettings.NetworkProfileSystemLink, launch.NetworkProfile);
        Assert.Equal(string.Empty, launch.NetworkDns);
        Assert.True(launch.NetplayEnabled);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_IgnoresInsigniaForAChihiroLaunch()
    {
        EmulatorSettings settings = Settings();
        settings.Network.Profile = NetworkSettings.ProfileInsignia;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings,
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"));

        Assert.Equal(XemuLaunchSettings.NetworkProfileDefault, launch.NetworkProfile);
        Assert.Equal(string.Empty, launch.NetworkDns);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Validate_RejectsInvalidNetworkDnsAndInsigniaSystemLinkConflict()
    {
        EmulatorSettings settings = Settings();
        XemuLaunchSettings invalidDns = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work")) with
        {
            NetworkProfile = XemuLaunchSettings.NetworkProfileInsignia,
            NetworkDns = "not-an-ip",
        };
        Assert.Contains(
            invalidDns.Validate(),
            error => error.Contains("IPv4", StringComparison.Ordinal));

        XemuLaunchSettings conflict = XemuLaunchPlan.Create(
            Settings(), null, 640, 480, Path.Combine(_root, "work")) with
        {
            NetplayEnabled = true,
            NetplayBindPort = 9368,
            NetplayBridgePort = 9369,
            NetworkProfile = XemuLaunchSettings.NetworkProfileInsignia,
        };
        Assert.Contains(
            conflict.Validate(),
            error => error.Contains("mutually exclusive", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_CopiesEmulatorCapabilitiesAndNatOptions()
    {
        EmulatorSettings settings = Settings();
        settings.SkipBootAnimation = true;
        settings.HardFpu = false;
        settings.CacheShaders = false;
        settings.MediaReadahead = 0;
        settings.Graphics.PreferredVulkanDevice = "AMD Radeon RX 7900 XTX";
        settings.Graphics.ShaderRuntimePath = @"C:\shaders\librashader.dll";
        settings.Recording.Encoder = "hardware";
        settings.Network.NatForwardPorts = "3074:3074:udp; 80:8080:tcp; bad";
        settings.Normalize();

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.SkipBootAnimation);
        Assert.False(launch.HardFpu);
        Assert.False(launch.CacheShaders);
        Assert.Equal(0, launch.MediaReadahead);
        Assert.Equal("AMD Radeon RX 7900 XTX", launch.PreferredVulkanDevice);
        Assert.Equal(@"C:\shaders\librashader.dll", launch.ShaderRuntimePath);
        Assert.Equal("hardware", settings.Recording.Encoder);
        Assert.Equal(
            [new XemuPortForward(3074, 3074, "udp"), new XemuPortForward(80, 8080, "tcp")],
            launch.NatForwardPorts);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_MapsTheLanProfileAndYieldsToSystemLinkAndChihiro()
    {
        EmulatorSettings settings = Settings();
        settings.Network.Profile = NetworkSettings.ProfileLan;
        settings.Network.PcapInterface = @"\Device\NPF_{1234}";
        settings.Network.NatForwardPorts = "3074:3074:udp";
        settings.Normalize();

        XemuLaunchSettings lan = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(XemuLaunchSettings.NetworkProfileLan, lan.NetworkProfile);
        Assert.Equal(@"\Device\NPF_{1234}", lan.PcapInterface);
        Assert.Empty(lan.NatForwardPorts);
        Assert.Empty(lan.Validate());

        string coreDirectory = Path.Combine(_root, "lan-xbased-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","features":["playback","network-nat","network-lan-udp"]}""");
        EmulatorSettings core2Settings = Settings();
        core2Settings.XemuCorePath = core;
        core2Settings.Network.Profile = NetworkSettings.ProfileLan;
        core2Settings.Network.PcapInterface = @"\Device\NPF_{1234}";
        XemuLaunchSettings core2Lan = XemuLaunchPlan.Create(
            core2Settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(core2Lan.IsXBased);
        Assert.Equal(XemuLaunchSettings.NetworkProfileLan, core2Lan.NetworkProfile);
        Assert.Empty(core2Lan.PcapInterface);
        Assert.Empty(core2Lan.Validate());
        Assert.Contains(
            XemuCoreProcess.BuildCore2Arguments(core2Lan),
            argument => string.Equals(argument, "net=lan", StringComparison.Ordinal));

        XemuLaunchSettings netplay = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));
        Assert.Equal(XemuLaunchSettings.NetworkProfileSystemLink, netplay.NetworkProfile);
        Assert.Empty(netplay.PcapInterface);

        XemuLaunchSettings chihiro = XemuLaunchPlan.Create(
            settings,
            Path.Combine(_root, "media", "game.bin"),
            640,
            480,
            Path.Combine(_root, "work"));
        Assert.Equal(XemuLaunchSettings.NetworkProfileDefault, chihiro.NetworkProfile);
        Assert.Empty(chihiro.PcapInterface);
        Assert.Empty(chihiro.NatForwardPorts);
    }

    [Fact]
    public void Create_MapsCore2PresentModeToLaunchArguments()
    {
        string coreDirectory = Path.Combine(_root, "xbased-present-mode");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","present-mode-advanced"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Graphics.PresentMode = GraphicsSettings.PresentModeImmediate;
        settings.Normalize();

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(GraphicsSettings.PresentModeImmediate, launch.PresentMode);
        Assert.Empty(launch.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(launch);
        Assert.Contains(arguments, value => string.Equals(value, "immediate", StringComparison.Ordinal));

        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(GraphicsSettings.PresentModeAuto, withoutFeature.PresentMode);
        Assert.Empty(withoutFeature.Validate());
        IReadOnlyList<string> defaultArguments = XemuCoreProcess.BuildCore2Arguments(withoutFeature);
        Assert.DoesNotContain(
            defaultArguments,
            value => string.Equals(value, "--present-mode", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_MapsCore2SystemLinkTunnelAndGatesByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-system-link");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","network-nat","network-system-link"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Normalize();

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));
        Assert.True(enabled.IsXBased);
        Assert.True(enabled.NetplayEnabled);
        Assert.Equal(XemuLaunchSettings.NetworkProfileSystemLink, enabled.NetworkProfile);
        Assert.True(enabled.SystemLinkTunnelSupported);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "net=udp", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "udpbind=127.0.0.1:9368", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "udpremote=127.0.0.1:9369", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","network-nat"]}""");
        XemuLaunchSettings disabled = XemuLaunchPlan.Create(
            settings,
            null,
            640,
            480,
            Path.Combine(_root, "work"),
            new XemuNetplayTunnel(9368, 9369));
        Assert.False(disabled.SystemLinkTunnelSupported);
        Assert.Contains(
            disabled.Validate(),
            error => error.Contains("System Link tunnel", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_GatesCore2ExclusiveFullscreenByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-exclusive-fullscreen");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","exclusive-fullscreen"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Graphics.FullscreenOnStartup = true;
        settings.Graphics.FullscreenExclusive = true;
        settings.Normalize();

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(enabled.FullscreenExclusive);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "--fullscreen", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "--fullscreen-exclusive", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input"]}""");
        XemuLaunchSettings disabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(disabled.FullscreenExclusive);
        Assert.Empty(disabled.Validate());
        IReadOnlyList<string> disabledArguments = XemuCoreProcess.BuildCore2Arguments(disabled);
        Assert.DoesNotContain(
            disabledArguments,
            value => string.Equals(value, "--fullscreen-exclusive", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_GatesCore2NatPortForwardsByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-port-forward");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","network-nat","network-port-forward"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Network.Profile = NetworkSettings.ProfileInsignia;
        settings.Network.NatForwardPorts = "3074:3074:udp; 8080:80:tcp";
        settings.Normalize();

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(
            [new XemuPortForward(3074, 3074, "udp"), new XemuPortForward(8080, 80, "tcp")],
            enabled.NatForwardPorts);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "hostfwd=3074:3074:udp", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "hostfwd=8080:80:tcp", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","features":["playback","present","input","network-nat"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Empty(withoutFeature.NatForwardPorts);
        Assert.Empty(withoutFeature.Validate());
    }

    [Fact]
    public void Create_DetectsTheXBasedCoreAndSkipsXemuFirmwareValidation()
    {
        string coreDirectory = Path.Combine(_root, "xbased-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        var settings = new EmulatorSettings
        {
            XemuCorePath = core,
            DvdPath = Path.Combine(_root, "media", "game.iso"),
        };

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Null(problem);
        Assert.True(launch.IsXBased);
        Assert.Equal(XemuLaunchSettings.CoreFlavorXBased, launch.CoreFlavor);
        Assert.Equal(CoreCapabilities.RendererVulkan, launch.Renderer);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_UsesAnExplicitCoreSelectionForTheXBasedBinary()
    {
        string coreDirectory = Path.Combine(_root, "xbased-explicit-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        var settings = new EmulatorSettings
        {
            CoreSelection = EmulatorSettings.CoreSelectionExplicit,
            XemuCorePath = core,
            DvdPath = Path.Combine(_root, "media", "game.iso"),
        };

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Equal(Path.GetFullPath(core), launch.CorePath);
        Assert.True(launch.IsXBased);
        Assert.Equal(XemuLaunchSettings.CoreFlavorXBased, launch.CoreFlavor);
        Assert.Empty(launch.Validate());
    }

    [Fact]
    public void Create_GatesTheCore2SdlAudioDeviceByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-audio-device");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","audio-device"]}""");
        var settings = Settings();
        settings.XemuCorePath = core;
        settings.Audio.Backend = AudioBackends.Sdl;
        settings.Audio.Device = "Speakers (USB Audio)";

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal("Speakers (USB Audio)", enabled.AudioDevice);
        Assert.Empty(enabled.Validate());

        settings.Audio.Backend = AudioBackends.Wav;
        XemuLaunchSettings wav = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Empty(wav.AudioDevice);

        settings.Audio.Backend = AudioBackends.Sdl;
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Empty(withoutFeature.AudioDevice);
    }

    [Fact]
    public void Create_GatesTheCore2ShaderRuntimeByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-shader-runtime");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","shader-runtime"]}""");
        var settings = Settings();
        settings.XemuCorePath = core;
        settings.Graphics.ShaderRuntimePath = @"C:\shaders\librashader.dll";

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(@"C:\shaders\librashader.dll", enabled.ShaderRuntimePath);
        Assert.Empty(enabled.Validate());

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Empty(withoutFeature.ShaderRuntimePath);
        Assert.Empty(withoutFeature.Validate());
    }

    [Fact]
    public void Create_GatesCore2HdrByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-hdr");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","hdr"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Graphics.Hdr = true;
        settings.Graphics.HdrFormat = GraphicsSettings.HdrFormatScRgb;
        settings.Graphics.HdrPaperWhiteNits = 300;
        settings.Graphics.HdrPeakNits = 1500;
        settings.Graphics.HdrToneMap = GraphicsSettings.ToneMapSoft;

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(enabled.Hdr);
        Assert.True(enabled.HdrSupported);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "--hdr-mode", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "scrg", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "300", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "1500", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "soft", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(withoutFeature.Hdr);
        Assert.False(withoutFeature.HdrSupported);
        Assert.Empty(withoutFeature.Validate());
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(withoutFeature),
            value => string.Equals(value, "--hdr-mode", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_GatesTheCore2CpuClockCapByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-cpu-clock");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","cpu-clock"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.CpuClock = XemuCpuClock.Stock;

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(enabled.CpuClockSupported);
        Assert.Equal(XemuCpuClock.Stock, enabled.CpuClock);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "--cpu-clock", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "stock", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(withoutFeature.CpuClockSupported);
        Assert.Equal(XemuCpuClock.Off, withoutFeature.CpuClock);
        Assert.Empty(withoutFeature.Validate());
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(withoutFeature),
            value => string.Equals(value, "--cpu-clock", StringComparison.Ordinal));

        settings.CpuClock = XemuCpuClock.Boost;
        settings.XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe");
        XemuLaunchSettings primary = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(XemuCpuClock.Boost, primary.CpuClock);
        Assert.True(primary.CpuClockSupported);
        Assert.Contains("cpu_clock = 'boost'", XemuTomlWriter.Build(primary), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_PassesArmedTrainersToBothCoresAndGatesCore2ByManifestFeature()
    {
        const uint titleId = 0x4D530004u;
        var catalog = new TrainerCatalog(_root);
        string trainerPath = TrainerTestData.WriteEtm(
            catalog.TitleDirectory(titleId),
            "test.etm");
        Assert.True(
            catalog.SaveSelections(
                titleId,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["test.etm"] = "10" },
                out string saved),
            saved);

        EmulatorSettings settings = Settings();
        string working = Path.Combine(_root, "work-trainers");
        XemuLaunchSettings primary = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.True(primary.TrainersSupported);
        XemuTrainerSelection selection = Assert.Single(primary.TrainerSelections);
        Assert.Equal(trainerPath, selection.Path);
        Assert.Equal("10", selection.States);
        _ = XemuCoreProcess.WriteConfiguration(primary);
        string trainerFile = Path.Combine(working, "xgrid-trainers.txt");
        Assert.True(File.Exists(trainerFile));
        Assert.Equal(
            trainerPath + "|10" + Environment.NewLine,
            File.ReadAllText(trainerFile));

        XemuLaunchSettings otherTitle = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: 0x4D539999u);
        Assert.Empty(otherTitle.TrainerSelections);
        _ = XemuCoreProcess.WriteConfiguration(otherTitle);
        Assert.False(File.Exists(trainerFile));

        string coreDirectory = Path.Combine(_root, "xbased-trainers");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","trainers"]}""");
        settings.XemuCorePath = core;
        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.True(enabled.TrainersSupported);
        Assert.Single(enabled.TrainerSelections);
        Assert.Contains(
            XemuCoreProcess.BuildCore2Arguments(enabled),
            value => string.Equals(value, "xcheat=" + trainerPath + "|10", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings disabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.False(disabled.TrainersSupported);
        Assert.Empty(disabled.TrainerSelections);
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(disabled),
            value => value.StartsWith("xcheat=", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_PassesEnabledTexturePacksAndDumpFolderToBothCores()
    {
        const uint titleId = 0x4D530004u;
        var catalog = new TexturePackCatalog(_root);
        string pack = Path.Combine(catalog.TitleDirectory(titleId), "hd");
        Directory.CreateDirectory(pack);
        File.WriteAllBytes(Path.Combine(pack, "0123456789abcdef.png"), []);
        Assert.True(
            catalog.SaveSelections(titleId, ["hd"], dumpTextures: true, out string saved),
            saved);

        EmulatorSettings settings = Settings();
        string working = Path.Combine(_root, "work-texture-packs");
        XemuLaunchSettings primary = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.True(primary.TexturePacksSupported);
        Assert.Equal([pack], primary.TexturePackDirectories);
        Assert.Equal(catalog.DumpDirectory(titleId), primary.TextureDumpDirectory);
        _ = XemuCoreProcess.WriteConfiguration(primary);
        string packFile = Path.Combine(working, "xgrid-texture-packs.txt");
        Assert.True(File.Exists(packFile));
        Assert.Equal(pack + Environment.NewLine, File.ReadAllText(packFile));
        var environment = new System.Diagnostics.ProcessStartInfo();
        XemuCoreProcess.ApplyOptionalEnvironment(environment, primary);
        Assert.Equal(packFile, environment.Environment["XGRID_TEXTURE_PACKS_FILE"]);
        Assert.Equal(catalog.DumpDirectory(titleId), environment.Environment["XGRID_TEXTURE_DUMP_DIR"]);

        XemuLaunchSettings otherTitle = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: 0x4D539999u);
        Assert.Empty(otherTitle.TexturePackDirectories);
        Assert.Equal(string.Empty, otherTitle.TextureDumpDirectory);
        _ = XemuCoreProcess.WriteConfiguration(otherTitle);
        Assert.False(File.Exists(packFile));

        string coreDirectory = Path.Combine(_root, "xbased-texture-packs");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","texture-packs"]}""");
        settings.XemuCorePath = core;
        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.True(enabled.TexturePacksSupported);
        Assert.Equal([pack], enabled.TexturePackDirectories);
        Assert.Equal(catalog.DumpDirectory(titleId), enabled.TextureDumpDirectory);

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings disabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, working, gameTitleId: titleId);
        Assert.False(disabled.TexturePacksSupported);
        Assert.Empty(disabled.TexturePackDirectories);
        Assert.Equal(string.Empty, disabled.TextureDumpDirectory);
        var stale = new System.Diagnostics.ProcessStartInfo();
        stale.Environment["XGRID_TEXTURE_PACKS_FILE"] = "stale";
        stale.Environment["XGRID_TEXTURE_DUMP_DIR"] = "stale";
        XemuCoreProcess.ApplyOptionalEnvironment(stale, disabled);
        Assert.False(stale.Environment.ContainsKey("XGRID_TEXTURE_PACKS_FILE"));
        Assert.False(stale.Environment.ContainsKey("XGRID_TEXTURE_DUMP_DIR"));
    }

    [Fact]
    public void Create_GatesTheCore2MediaReadaheadByManifestFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-media-readahead");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","media-readahead"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.MediaReadahead = 4;

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.True(enabled.MediaReadaheadSupported);
        Assert.Equal(4, enabled.MediaReadahead);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(arguments, value => string.Equals(value, "--media-readahead", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "4", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings withoutFeature = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(withoutFeature.MediaReadaheadSupported);
        Assert.Equal(2, withoutFeature.MediaReadahead);
        Assert.Empty(withoutFeature.Validate());
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(withoutFeature),
            value => string.Equals(value, "--media-readahead", StringComparison.Ordinal));

        settings.XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe");
        XemuLaunchSettings primary = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(4, primary.MediaReadahead);
        Assert.True(primary.MediaReadaheadSupported);
        Assert.DoesNotContain(primary.Validate(), error => error.Contains("read-ahead", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_SanitizesPrimaryOnlySettingsForCore2()
    {
        string coreDirectory = Path.Combine(_root, "xbased-sanitized");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        string card = Path.Combine(_root, "cards", "player1-a.img");
        Directory.CreateDirectory(Path.GetDirectoryName(card)!);
        File.WriteAllBytes(card, [1]);
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.RamMb = 256;
        settings.HardFpu = false;
        settings.Audio.UseDsp = false;
        settings.Audio.Backend = AudioBackends.Wasapi;
        settings.Audio.Device = "Speakers";
        settings.Audio.VoiceWorkers = 4;
        settings.Graphics.Hdr = true;
        settings.Graphics.PreferredVulkanDevice = "AMD Radeon RX 7900 XTX";
        settings.Developer.GdbEnabled = true;
        settings.Developer.GdbStartPaused = true;
        settings.Developer.GdbAllowRemote = true;
        settings.MemoryCards[0] = card;
        settings.Communicator.Slot = 3;
        settings.Input.ControllerKinds =
            [XemuControllerKinds.SteelBattalion, XemuControllerKinds.Gamepad, XemuControllerKinds.Gamepad, XemuControllerKinds.Gamepad];

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.IsXBased);
        Assert.Empty(launch.Validate());
        Assert.Equal(128, launch.RamMb);
        Assert.True(launch.HardFpu);
        Assert.True(launch.AudioDsp);
        Assert.Equal(AudioBackends.Auto, launch.AudioBackend);
        Assert.Equal(string.Empty, launch.AudioDevice);
        Assert.Equal(string.Empty, launch.AudioWavPath);
        Assert.Equal(0, launch.VoiceWorkers);
        Assert.False(launch.Hdr);
        Assert.Equal(string.Empty, launch.PreferredVulkanDevice);
        Assert.False(launch.GdbEnabled);
        Assert.False(launch.GdbStartPaused);
        Assert.False(launch.GdbAllowRemote);
        Assert.Empty(launch.MemoryCards);
        Assert.False(launch.MemoryUnitsSupported);
        Assert.Equal(CommunicatorSettings.DetachedSlot, launch.CommunicatorSlot);
        Assert.False(launch.ControllerKindsSupported);
        Assert.Equal(XemuControllerKinds.Gamepad, launch.ControllerKinds[0]);
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(launch);
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--vulkan-device", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--audio-wav", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--audio-device", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--voice-workers", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--controller-kinds", StringComparison.Ordinal));

        EmulatorSettings primarySettings = settings.Clone();
        primarySettings.XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe");
        XemuLaunchSettings primary = XemuLaunchPlan.Create(
            primarySettings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(primary.IsXBased);
        Assert.Equal(256, primary.RamMb);
        Assert.Equal(card, primary.MemoryCards[0]);
        Assert.Equal(3, primary.CommunicatorSlot);
        Assert.True(primary.Hdr);
        Assert.True(primary.GdbEnabled);
        Assert.Equal(AudioBackends.Wasapi, primary.AudioBackend);
        Assert.Equal(4, primary.VoiceWorkers);
        Assert.Equal("AMD Radeon RX 7900 XTX", primary.PreferredVulkanDevice);
        Assert.True(primary.ControllerKindsSupported);
        Assert.Equal(XemuControllerKinds.SteelBattalion, primary.ControllerKinds[0]);
    }

    [Fact]
    public void Create_MapsCore2MemoryUnitsWhenTheManifestListsThem()
    {
        string coreDirectory = Path.Combine(_root, "xbased-memory-units");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","memory-units"]}""");
        string first = Path.Combine(_root, "cards", "player1-a.img");
        string second = Path.Combine(_root, "cards", "player4-b.img");
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        File.WriteAllBytes(first, [1]);
        File.WriteAllBytes(second, [1]);
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.MemoryCards[0] = first;
        settings.MemoryCards[7] = second;

        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.True(launch.MemoryUnitsSupported);
        Assert.Equal(first, launch.MemoryCards[0]);
        Assert.Equal(second, launch.MemoryCards[7]);
        Assert.Empty(launch.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(launch);
        Assert.Contains(arguments, argument => string.Equals(argument, "--mu", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "0:0:" + first, StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "3:1:" + second, StringComparison.Ordinal));

        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings dropped = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.False(dropped.MemoryUnitsSupported);
        Assert.Empty(dropped.MemoryCards);
        Assert.Empty(dropped.Validate());
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(dropped),
            argument => string.Equals(argument, "--mu", StringComparison.Ordinal));
    }

    [Fact]
    public void Create_GatesCore2AudioVoiceVulkanAndControllerFeaturesByManifest()
    {
        string coreDirectory = Path.Combine(_root, "xbased-gated-launch");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        string manifest = Path.Combine(coreDirectory, CoreCapabilities.FileName);
        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","audio-wav","audio-voice-workers","vulkan-device","controller-kinds"]}""");
        EmulatorSettings settings = Settings();
        settings.XemuCorePath = core;
        settings.Audio.Backend = AudioBackends.Wav;
        settings.Audio.VoiceWorkers = 4;
        settings.Graphics.PreferredVulkanDevice = "AMD Radeon RX 7900 XTX";
        settings.Communicator.Slot = 0;
        settings.Input.ControllerKinds =
            [XemuControllerKinds.SteelBattalion, XemuControllerKinds.Gamepad, XemuControllerKinds.Gamepad, XemuControllerKinds.Gamepad];

        XemuLaunchSettings enabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(AudioBackends.Wav, enabled.AudioBackend);
        Assert.Equal(Path.Combine(_root, "work", "audio.wav"), enabled.AudioWavPath);
        Assert.Equal(4, enabled.VoiceWorkers);
        Assert.Equal("AMD Radeon RX 7900 XTX", enabled.PreferredVulkanDevice);
        Assert.True(enabled.ControllerKindsSupported);
        Assert.Equal(XemuControllerKinds.SteelBattalion, enabled.ControllerKinds[0]);
        Assert.Equal(0, enabled.CommunicatorSlot);
        Assert.Empty(enabled.Validate());
        IReadOnlyList<string> enabledArguments = XemuCoreProcess.BuildCore2Arguments(enabled);
        Assert.Contains(enabledArguments, argument => string.Equals(argument, "--audio-wav", StringComparison.Ordinal));
        Assert.Contains(enabledArguments, argument => string.Equals(argument, "--voice-workers", StringComparison.Ordinal));
        Assert.Contains(enabledArguments, argument => string.Equals(argument, "--vulkan-device", StringComparison.Ordinal));
        Assert.Contains(enabledArguments, argument => string.Equals(argument, "--controller-kinds", StringComparison.Ordinal));

        File.WriteAllText(
            manifest,
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        XemuLaunchSettings disabled = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));
        Assert.Equal(AudioBackends.Auto, disabled.AudioBackend);
        Assert.Equal(string.Empty, disabled.AudioWavPath);
        Assert.Equal(0, disabled.VoiceWorkers);
        Assert.Equal(string.Empty, disabled.PreferredVulkanDevice);
        Assert.False(disabled.ControllerKindsSupported);
        Assert.Equal(XemuControllerKinds.Gamepad, disabled.ControllerKinds[0]);
        Assert.Equal(0, disabled.CommunicatorSlot);
        Assert.Empty(disabled.Validate());
        IReadOnlyList<string> disabledArguments = XemuCoreProcess.BuildCore2Arguments(disabled);
        Assert.DoesNotContain(disabledArguments, argument => string.Equals(argument, "--audio-wav", StringComparison.Ordinal));
        Assert.DoesNotContain(disabledArguments, argument => string.Equals(argument, "--voice-workers", StringComparison.Ordinal));
        Assert.DoesNotContain(disabledArguments, argument => string.Equals(argument, "--vulkan-device", StringComparison.Ordinal));
        Assert.DoesNotContain(disabledArguments, argument => string.Equals(argument, "--controller-kinds", StringComparison.Ordinal));
    }

    [Fact]
    public void DescribeProblem_ReportsAMissingExplicitCore()
    {
        var settings = Settings();
        settings.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        settings.XemuCorePath = Path.Combine(_root, "missing", "XGridCore.exe");

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.Equal(
            "The configured core binary was not found. Choose an existing path in Settings.",
            problem);
    }

    [Fact]
    public void DescribeProblem_RejectsChihiroForTheXBasedCore()
    {
        string coreDirectory = Path.Combine(_root, "xbased-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","renderers":["VULKAN"]}""");
        var settings = new EmulatorSettings
        {
            XemuCorePath = core,
            DvdPath = Path.Combine(_root, "media", "game.bin"),
            Chihiro = { Enabled = true },
        };

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("Chihiro", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_RequiresADiscForTheXBasedCore()
    {
        string coreDirectory = Path.Combine(_root, "xbased-core");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","renderers":["VULKAN"]}""");
        var settings = new EmulatorSettings
        {
            XemuCorePath = core,
            DvdPath = string.Empty,
        };

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));

        Assert.NotNull(problem);
        Assert.Contains("disc", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeProblem_AllowsDashboardBootForCore2WithDashboardFeature()
    {
        string coreDirectory = Path.Combine(_root, "xbased-dashboard");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","renderers":["VULKAN"],"features":["playback","present","input","dashboard"]}""");
        var settings = new EmulatorSettings
        {
            XemuCorePath = core,
            DvdPath = string.Empty,
        };

        string? problem = XemuLaunchPlan.DescribeProblem(
            settings, null, Path.Combine(_root, "work"));
        XemuLaunchSettings launch = XemuLaunchPlan.Create(
            settings, null, 640, 480, Path.Combine(_root, "work"));

        Assert.Null(problem);
        Assert.True(launch.IsXBased);
        Assert.True(launch.DashboardSupported);
        Assert.Equal(string.Empty, launch.DvdPath);
        Assert.Empty(launch.Validate());
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(launch);
        Assert.Contains(arguments, value => string.Equals(value, "--dashboard", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "none", StringComparison.Ordinal));
        Assert.Equal(
            Path.Combine(_root, "work", "shader-cache", "dashboard"),
            launch.ShaderCacheDirectory);
    }

    [Fact]
    public void ResolvePaths_UseConfiguredFilesAndFirmwareFallbacks()
    {
        EmulatorSettings settings = Settings();
        Assert.Equal(settings.BiosPath, XemuLaunchPlan.ResolveBiosPath(settings));
        Assert.Equal(settings.McpxRomPath, XemuLaunchPlan.ResolveBootRomPath(settings));
        Assert.Equal(settings.EepromPath, XemuLaunchPlan.ResolveEepromPath(settings));
        Assert.Equal(settings.HddPath, XemuLaunchPlan.ResolveHddPath(settings));

        EmulatorSettings blank = Settings();
        blank.BiosPath = string.Empty;
        blank.McpxRomPath = string.Empty;
        blank.EepromPath = string.Empty;
        blank.HddPath = string.Empty;
        string firmware = Path.Combine(_root, "firmware");
        Assert.Equal(string.Empty, XemuLaunchPlan.ResolveBiosPath(blank));
        Assert.Equal(Path.Combine(firmware, "mcpx_1.0.bin"), XemuLaunchPlan.ResolveBootRomPath(blank));
        Assert.Equal(Path.Combine(firmware, "eeprom.bin"), XemuLaunchPlan.ResolveEepromPath(blank));
        Assert.Equal(Path.Combine(firmware, "xbox_hdd.qcow2"), XemuLaunchPlan.ResolveHddPath(blank));
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    private EmulatorSettings Settings(string? hddPath = null)
    {
        return new EmulatorSettings
        {
            BiosPath = Path.Combine(_root, "firmware", "Complex_4627.bin"),
            McpxRomPath = Path.Combine(_root, "firmware", "mcpx_1.0.bin"),
            EepromPath = Path.Combine(_root, "firmware", "eeprom.bin"),
            HddPath = hddPath ?? Path.Combine(_root, "firmware", "xbox_hdd.qcow2"),
            DvdPath = Path.Combine(_root, "media", "game.iso"),
            RamMb = 128,
            XemuCorePath = Path.Combine(_root, "firmware", "XGridCore.exe"),
        };
    }

    private static void Touch(string path)
    {
        File.WriteAllBytes(path, []);
    }

    /// <summary>
    /// Writes a minimal file-tree ZArchive: a root directory and no files. The
    /// shell only needs a valid directory to classify the shape; the core builds
    /// the XDVDFS volume at open time.
    /// </summary>
    private static void WriteFileTreeArchive(string path)
    {
        const uint magic = 0x169F52D6;
        const uint version = 0x61BF3A01;
        const int footerSize = 144;
        const int treeEntrySize = 16;
        const int namesOffset = 32;
        const int treeOffset = 64;

        byte[] names = [0];
        var tree = new byte[treeEntrySize];
        BinaryPrimitives.WriteUInt32BigEndian(tree, 0x7FFF_FFFFu);
        int footerOffset = treeOffset + tree.Length;
        int total = footerOffset + footerSize;

        var file = new byte[total];
        names.CopyTo(file, namesOffset);
        tree.CopyTo(file, treeOffset);

        Span<byte> footer = file.AsSpan(footerOffset, footerSize);
        BinaryPrimitives.WriteUInt64BigEndian(footer[32..], namesOffset);
        BinaryPrimitives.WriteUInt64BigEndian(footer[40..], (ulong)names.Length);
        BinaryPrimitives.WriteUInt64BigEndian(footer[48..], treeOffset);
        BinaryPrimitives.WriteUInt64BigEndian(footer[56..], (ulong)tree.Length);
        BinaryPrimitives.WriteUInt64BigEndian(footer[128..], (ulong)total);
        BinaryPrimitives.WriteUInt32BigEndian(footer[136..], version);
        BinaryPrimitives.WriteUInt32BigEndian(footer[140..], magic);

        File.WriteAllBytes(path, file);
    }
}
