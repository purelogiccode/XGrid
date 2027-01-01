using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Covers;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Localization;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell settings model: the xemu launch inputs and the per-title
/// override merge (a null member inherits, a set member replaces).
/// </summary>
public sealed class EmulatorSettingsTests
{
    [Fact]
    public void DefaultsAreRetailHardwareAndNoOverrides()
    {
        var settings = new EmulatorSettings();

        Assert.Equal(64, settings.RamMb);
        Assert.Equal("nearest", settings.Filter);
        Assert.Empty(settings.TitleOverrides);
        Assert.False(settings.IsBiosReady);
        Assert.False(settings.PowerOnAtStartup);
        Assert.False(settings.SaveStateOnExit);
        Assert.False(settings.ResumeStateOnStart);
        Assert.False(settings.AutoSaveStateOnPause);
        Assert.Equal(0, settings.AutoSaveStateIntervalMinutes);
        Assert.True(settings.StayOpenAfterPowerOff);
        Assert.False(settings.Developer.GdbEnabled);
        Assert.Equal(DeveloperSettings.DefaultGdbPort, settings.Developer.GdbPort);
        Assert.False(settings.Developer.GdbStartPaused);
        Assert.False(settings.Developer.GdbAllowRemote);
        Assert.Empty(settings.Developer.SymbolXbePath);
        Assert.Empty(settings.Developer.SymbolFilePath);
        Assert.Equal(0, settings.OverlayPosition);
        Assert.Equal(0, settings.OverlayScale);
        Assert.Equal(75, settings.OverlayOpacity);
        Assert.Equal(1, settings.OverlayDetail);
        Assert.Equal(250, settings.OverlayUpdateMilliseconds);
        Assert.Equal(12, settings.OverlayMargin);
        Assert.False(settings.SkipBootAnimation);
        Assert.True(settings.HardFpu);
        Assert.True(settings.CacheShaders);
        Assert.Equal(XemuCpuClock.Off, settings.CpuClock);
        Assert.Equal(EmulatorSettings.DefaultMediaReadahead, settings.MediaReadahead);
        Assert.Empty(settings.Graphics.PreferredVulkanDevice);
        Assert.Empty(settings.Graphics.ShaderRuntimePath);
        Assert.Equal(NetworkSettings.ProfileDefault, settings.Network.Profile);
        Assert.Empty(settings.Network.PcapInterface);
        Assert.Empty(settings.Network.NatForwardPorts);
    }

    [Fact]
    public void NormalizeClampsDiscReadAheadAndCopiesItInClone()
    {
        var settings = new EmulatorSettings
        {
            SkipBootAnimation = true,
            HardFpu = false,
            CacheShaders = false,
            MediaReadahead = 99,
            Graphics = new GraphicsSettings
            {
                PreferredVulkanDevice = "  AMD Radeon  ",
                ShaderRuntimePath = "  C:\\shaders\\librashader.dll  ",
            },
            Network = new NetworkSettings
            {
                Profile = NetworkSettings.ProfileLan,
                PcapInterface = @"\Device\NPF_{1234}",
                NatForwardPorts = "3074:3074:udp; 80:8080:tcp; bad; 53:53:sctp; 3074:3074:udp",
            },
        };

        settings.Normalize();
        EmulatorSettings copy = settings.Clone();

        Assert.Equal(EmulatorSettings.MaxMediaReadahead, settings.MediaReadahead);
        Assert.True(copy.SkipBootAnimation);
        Assert.False(copy.HardFpu);
        Assert.False(copy.CacheShaders);
        Assert.Equal("AMD Radeon", copy.Graphics.PreferredVulkanDevice);
        Assert.Equal(@"C:\shaders\librashader.dll", copy.Graphics.ShaderRuntimePath);
        Assert.Equal(NetworkSettings.ProfileLan, copy.Network.Profile);
        Assert.Equal(@"\Device\NPF_{1234}", copy.Network.PcapInterface);
        Assert.Equal("3074:3074:udp; 80:8080:tcp", copy.Network.NatForwardPorts);
    }

    [Fact]
    public void CpuClockNormalizesAndCopies()
    {
        var invalid = new EmulatorSettings { CpuClock = "turbo" };
        invalid.Normalize();
        Assert.Equal(XemuCpuClock.Off, invalid.CpuClock);

        var settings = new EmulatorSettings { CpuClock = XemuCpuClock.Stock };
        EmulatorSettings copy = settings.Clone();
        copy.CpuClock = XemuCpuClock.Boost;
        Assert.Equal(XemuCpuClock.Stock, settings.CpuClock);
        Assert.Equal(XemuCpuClock.Boost, copy.CpuClock);
        Assert.Equal(733, XemuCpuClock.Mhz(settings.CpuClock));
        Assert.Equal(1400, XemuCpuClock.Mhz(copy.CpuClock));
        Assert.Equal(0, XemuCpuClock.Mhz(XemuCpuClock.Off));
    }

    [Fact]
    public void NetworkNormalizeRepairsUnknownProfileAndUnsafeText()
    {
        var network = new NetworkSettings
        {
            Profile = "bogus",
            PcapInterface = "eth0\nother",
            NatForwardPorts = "70000:80:tcp; 80:80:UDP",
        };

        network.Normalize();

        Assert.Equal(NetworkSettings.ProfileDefault, network.Profile);
        Assert.Empty(network.PcapInterface);
        Assert.Equal("80:80:udp", network.NatForwardPorts);
    }

    [Fact]
    public void NormalizeClampsTheOverlayStyle()
    {
        var settings = new EmulatorSettings
        {
            OverlayPosition = 9,
            OverlayScale = -1,
            OverlayOpacity = 1,
            OverlayDetail = 7,
            OverlayUpdateMilliseconds = 10,
            OverlayMargin = 500,
        };

        settings.Normalize();

        Assert.Equal(3, settings.OverlayPosition);
        Assert.Equal(0, settings.OverlayScale);
        Assert.Equal(20, settings.OverlayOpacity);
        Assert.Equal(2, settings.OverlayDetail);
        Assert.Equal(100, settings.OverlayUpdateMilliseconds);
        Assert.Equal(96, settings.OverlayMargin);
    }

    [Fact]
    public void CloneCopiesTheOverlayStyle()
    {
        var settings = new EmulatorSettings
        {
            OverlayPosition = 2,
            OverlayScale = 3,
            OverlayOpacity = 60,
            OverlayDetail = 2,
            OverlayUpdateMilliseconds = 1000,
            OverlayMargin = 48,
        };

        EmulatorSettings copy = settings.Clone();

        Assert.Equal(2, copy.OverlayPosition);
        Assert.Equal(3, copy.OverlayScale);
        Assert.Equal(60, copy.OverlayOpacity);
        Assert.Equal(2, copy.OverlayDetail);
        Assert.Equal(1000, copy.OverlayUpdateMilliseconds);
        Assert.Equal(48, copy.OverlayMargin);
    }

    [Fact]
    public void CloneCopiesTheDeveloperOptions()
    {
        var settings = new EmulatorSettings
        {
            Developer = new DeveloperSettings
            {
                GdbEnabled = true,
                GdbPort = 2345,
                GdbStartPaused = true,
                GdbAllowRemote = true,
                SymbolXbePath = @"C:\build\default.xbe",
                SymbolFilePath = @"C:\build\app.elf",
            },
        };

        EmulatorSettings copy = settings.Clone();

        Assert.True(copy.Developer.GdbEnabled);
        Assert.Equal(2345, copy.Developer.GdbPort);
        Assert.True(copy.Developer.GdbStartPaused);
        Assert.True(copy.Developer.GdbAllowRemote);
        Assert.Equal(@"C:\build\default.xbe", copy.Developer.SymbolXbePath);
        Assert.Equal(@"C:\build\app.elf", copy.Developer.SymbolFilePath);
        Assert.NotSame(settings.Developer, copy.Developer);
    }

    [Fact]
    public void NormalizeRepairsAnInvalidGdbPort()
    {
        var settings = new EmulatorSettings
        {
            Developer = new DeveloperSettings { GdbPort = 0 },
        };

        settings.Normalize();

        Assert.Equal(DeveloperSettings.DefaultGdbPort, settings.Developer.GdbPort);
    }

    [Fact]
    public void CloneCopiesTheSessionSettings()
    {
        var settings = new EmulatorSettings
        {
            PowerOnAtStartup = true,
            StayOpenAfterPowerOff = false,
            SaveStateOnExit = true,
            ResumeStateOnStart = true,
            AutoSaveStateOnPause = true,
            AutoSaveStateIntervalMinutes = 15,
            HighPriorityCore = true,
        };

        EmulatorSettings copy = settings.Clone();

        Assert.True(copy.PowerOnAtStartup);
        Assert.False(copy.StayOpenAfterPowerOff);
        Assert.True(copy.SaveStateOnExit);
        Assert.True(copy.ResumeStateOnStart);
        Assert.True(copy.AutoSaveStateOnPause);
        Assert.Equal(15, copy.AutoSaveStateIntervalMinutes);
        Assert.True(copy.HighPriorityCore);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(121, EmulatorSettings.MaxAutoSaveIntervalMinutes)]
    [InlineData(30, 30)]
    public void NormalizeClampsTheAutoSaveInterval(int value, int expected)
    {
        var settings = new EmulatorSettings { AutoSaveStateIntervalMinutes = value };

        settings.Normalize();

        Assert.Equal(expected, settings.AutoSaveStateIntervalMinutes);
    }

    [Fact]
    public void CloneCopiesDisplaySleepAndGameModeGuards()
    {
        var settings = new EmulatorSettings
        {
            PreventDisplaySleep = false,
            EnableGameMode = true,
        };

        EmulatorSettings copy = settings.Clone();

        Assert.False(copy.PreventDisplaySleep);
        Assert.True(copy.EnableGameMode);
    }

    [Fact]
    public void CloneCopiesTheAudioDevice()
    {
        var settings = new EmulatorSettings();
        settings.Audio.Backend = AudioBackends.DirectSound;
        settings.Audio.Device = "{c847f520-6c79-4ae1-ab1e-b9cc32469df8}";

        EmulatorSettings copy = settings.Clone();

        Assert.Equal(AudioBackends.DirectSound, copy.Audio.Backend);
        Assert.Equal(settings.Audio.Device, copy.Audio.Device);
    }

    [Fact]
    public void AudioNormalizeDropsAnUnsafeDeviceAndUnavailableBackend()
    {
        string unavailable = OperatingSystem.IsWindows()
            ? AudioBackends.PulseAudio
            : AudioBackends.DirectSound;
        var audio = new AudioSettings
        {
            Backend = unavailable,
            Device = "sink,other",
        };

        audio.Normalize();

        Assert.Equal(AudioBackends.Auto, audio.Backend);
        Assert.Empty(audio.Device);
    }

    [Fact]
    public void NormalizeRepairsUnknownValues()
    {
        var settings = new EmulatorSettings
        {
            Filter = "vhs",
            RamMb = 32,
        };
        settings.TitleOverrides[@"relative\path.iso"] = new TitleOverride
        {
            RamMb = 32,
        };
        settings.TitleOverrides[string.Empty] = new TitleOverride { RamMb = 64 };
        settings.TitleOverrides["ignored.iso"] = new TitleOverride();

        settings.Normalize();

        Assert.Equal("nearest", settings.Filter);
        Assert.Equal(64, settings.RamMb);

        // The empty key, the empty override and the row whose only value was
        // invalid are all dropped.
        Assert.Empty(settings.TitleOverrides);
    }

    [Fact]
    public void NormalizePadsAndTrimsTheMemoryCardSlots()
    {
        var settings = new EmulatorSettings
        {
            MemoryCards = ["  card-a.img  ", "card-b.img"],
        };

        settings.Normalize();

        Assert.Equal(EmulatorSettings.MemoryCardSlotCount, settings.MemoryCards.Length);
        Assert.Equal("card-a.img", settings.MemoryCards[0]);
        Assert.Equal("card-b.img", settings.MemoryCards[1]);
        Assert.All(settings.MemoryCards[2..], path => Assert.Empty(path));
    }

    [Fact]
    public void CloneDoesNotShareTheMemoryCardArray()
    {
        var settings = new EmulatorSettings
        {
            MemoryCards = ["card.img", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
        };

        EmulatorSettings copy = settings.Clone();
        copy.MemoryCards[0] = "changed.img";

        Assert.Equal("card.img", settings.MemoryCards[0]);
    }

    [Fact]
    public void NormalizeRepairsCommunicatorSettings()
    {
        var settings = new EmulatorSettings
        {
            Communicator = new CommunicatorSettings
            {
                Slot = 9,
                MicrophoneGainPercent = 300,
                EarpieceVolumePercent = -5,
            },
        };

        settings.Normalize();

        Assert.Equal(CommunicatorSettings.DetachedSlot, settings.Communicator.Slot);
        Assert.Equal(CommunicatorSettings.MaxGainPercent, settings.Communicator.MicrophoneGainPercent);
        Assert.Equal(0, settings.Communicator.EarpieceVolumePercent);
    }

    [Fact]
    public void CloneCopiesCommunicatorSettingsIndependently()
    {
        var settings = new EmulatorSettings
        {
            Communicator = new CommunicatorSettings
            {
                Slot = 3,
                MicrophoneEnabled = false,
                MicrophoneGainPercent = 125,
                EarpieceEnabled = false,
                EarpieceVolumePercent = 50,
            },
        };

        EmulatorSettings copy = settings.Clone();
        copy.Communicator.Slot = 5;

        Assert.Equal(3, settings.Communicator.Slot);
        Assert.Equal(5, copy.Communicator.Slot);
        Assert.False(copy.Communicator.MicrophoneEnabled);
        Assert.Equal(125, copy.Communicator.MicrophoneGainPercent);
        Assert.False(copy.Communicator.EarpieceEnabled);
        Assert.Equal(50, copy.Communicator.EarpieceVolumePercent);
        Assert.NotSame(settings.Communicator, copy.Communicator);
    }

    [Fact]
    public void MemoryCardIndexMapsPlayersAndSlots()
    {
        Assert.Equal(0, EmulatorSettings.MemoryCardIndex(0, 0));
        Assert.Equal(1, EmulatorSettings.MemoryCardIndex(0, 1));
        Assert.Equal(7, EmulatorSettings.MemoryCardIndex(3, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EmulatorSettings.MemoryCardIndex(4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EmulatorSettings.MemoryCardIndex(0, 2));
    }

    [Fact]
    public void NormalizeKeepsTheExperimental256MbChoice()
    {
        var settings = new EmulatorSettings { RamMb = 256 };

        settings.Normalize();

        Assert.Equal(256, settings.RamMb);
    }

    [Fact]
    public void GraphicsNormalizeKeepsSupportedFrameRateLimits()
    {
        var graphics = new GraphicsSettings
        {
            FrameRateLimit = 60,
            FrameSkip = true,
        };

        graphics.Normalize();

        Assert.Equal(60, graphics.FrameRateLimit);
        Assert.True(graphics.FrameSkip);

        var defaults = new GraphicsSettings();
        Assert.True(defaults.FrameSkip);
        Assert.Equal(GraphicsSettings.FrameRateLimitAuto, defaults.FrameRateLimit);

        var unlimited = new GraphicsSettings
        {
            FrameRateLimit = 0,
        };

        unlimited.Normalize();

        Assert.Equal(0, unlimited.FrameRateLimit);
    }

    [Fact]
    public void GraphicsNormalizeKeepsTheAutoFrameRateLimit()
    {
        var graphics = new GraphicsSettings
        {
            FrameRateLimit = GraphicsSettings.FrameRateLimitAuto,
        };

        graphics.Normalize();

        Assert.Equal(GraphicsSettings.FrameRateLimitAuto, graphics.FrameRateLimit);
        Assert.Contains(GraphicsSettings.FrameRateLimitAuto, GraphicsSettings.FrameRateLimits);
    }

    [Fact]
    public void GraphicsNormalizeRepairsAnUnsupportedFrameRateLimit()
    {
        var graphics = new GraphicsSettings { FrameRateLimit = 75 };

        graphics.Normalize();

        Assert.Equal(GraphicsSettings.FrameRateLimitAuto, graphics.FrameRateLimit);
    }

    [Fact]
    public void GraphicsNormalizeClampsPictureAdjustments()
    {
        var graphics = new GraphicsSettings
        {
            Brightness = 150,
            Contrast = -150,
            Saturation = 101,
            Gamma = 400,
            Overscan = -50,
            CropLeft = 200,
            CropRight = -1,
            CropTop = 100,
            CropBottom = -2,
            Anisotropy = 3,
            Downsample = 3,
            ShaderPreset = new string('a', 600),
            ShaderPresetParams = new string('b', 5000),
        };

        graphics.Normalize();

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(graphics.ShaderPreset)
            <= GraphicsSettings.ShaderPresetMaxBytes);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(graphics.ShaderPresetParams)
            <= GraphicsSettings.ShaderPresetParamsMaxBytes);
        Assert.Equal(GraphicsSettings.ColorAdjustMax, graphics.Brightness);
        Assert.Equal(GraphicsSettings.ColorAdjustMin, graphics.Contrast);
        Assert.Equal(GraphicsSettings.ColorAdjustMax, graphics.Saturation);
        Assert.Equal(GraphicsSettings.GammaMax, graphics.Gamma);
        Assert.Equal(GraphicsSettings.OverscanMin, graphics.Overscan);
        Assert.Equal(GraphicsSettings.CropHorizontalMax, graphics.CropLeft);
        Assert.Equal(0, graphics.CropRight);
        Assert.Equal(GraphicsSettings.CropVerticalMax, graphics.CropTop);
        Assert.Equal(0, graphics.CropBottom);
        Assert.Equal(0, graphics.Anisotropy);
        Assert.Equal(0, graphics.Downsample);
    }

    [Fact]
    public void GraphicsCloneCopiesPictureAdjustments()
    {
        var graphics = new GraphicsSettings
        {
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
            ShaderPresetParams = "hardScan=-8",
            Hdr = true,
            HdrFormat = GraphicsSettings.HdrFormatScRgb,
            HdrPaperWhiteNits = 300,
            HdrPeakNits = 1500,
            HdrToneMap = GraphicsSettings.ToneMapSoft,
        };

        GraphicsSettings copy = graphics.Clone();

        Assert.Equal(25, copy.Brightness);
        Assert.Equal(-10, copy.Contrast);
        Assert.Equal(40, copy.Saturation);
        Assert.Equal(120, copy.Gamma);
        Assert.True(copy.IntegerScale);
        Assert.Equal(-5, copy.Overscan);
        Assert.Equal(8, copy.CropLeft);
        Assert.Equal(12, copy.CropRight);
        Assert.Equal(4, copy.CropTop);
        Assert.Equal(6, copy.CropBottom);
        Assert.True(copy.Fxaa);
        Assert.Equal(8, copy.Anisotropy);
        Assert.Equal(2, copy.Downsample);
        Assert.Equal("crt/crt-lottes.slangp", copy.ShaderPreset);
        Assert.Equal("hardScan=-8", copy.ShaderPresetParams);
        Assert.True(copy.Hdr);
        Assert.Equal(GraphicsSettings.HdrFormatScRgb, copy.HdrFormat);
        Assert.Equal(300, copy.HdrPaperWhiteNits);
        Assert.Equal(1500, copy.HdrPeakNits);
        Assert.Equal(GraphicsSettings.ToneMapSoft, copy.HdrToneMap);
    }

    [Fact]
    public void GraphicsCloneCopiesThePresentationPacing()
    {
        var graphics = new GraphicsSettings
        {
            FrameRateLimit = 120,
            FrameSkip = true,
        };

        GraphicsSettings copy = graphics.Clone();

        Assert.Equal(120, copy.FrameRateLimit);
        Assert.True(copy.FrameSkip);

        graphics.FrameRateLimit = 30;
        graphics.FrameSkip = false;
        Assert.Equal(120, copy.FrameRateLimit);
        Assert.True(copy.FrameSkip);
    }

    [Fact]
    public void WithTitleOverrideInheritsEverythingWhenThereIsNoRow()
    {
        var settings = new EmulatorSettings { RamMb = 128 };

        EmulatorSettings effective = settings.WithTitleOverride(@"C:\games\no-override.iso");

        Assert.Equal(128, effective.RamMb);
        Assert.NotSame(settings, effective);
    }

    [Fact]
    public void WithTitleOverrideAppliesOnlyTheMembersTheRowSets()
    {
        var settings = new EmulatorSettings { RamMb = 64 };

        // A path key must be rooted on the running host: the lookup normalizes it
        // with Path.GetFullPath, and a Windows literal is a relative path on Linux.
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "spheremap.iso");
        settings.TitleOverrides[image] = new TitleOverride { RamMb = 128 };

        // The override dictionary is case-insensitive, so the launched path's
        // casing does not have to match the stored key.
        EmulatorSettings effective = settings.WithTitleOverride(image.ToUpperInvariant());

        Assert.Equal(128, effective.RamMb);
        Assert.Equal(GraphicsSettings.RendererOpenGl, effective.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterLinear, effective.Graphics.Filtering);
        Assert.Equal("nearest", effective.Filter);
    }

    [Fact]
    public void WithTitleOverrideAppliesTheExperimental256MbChoice()
    {
        var settings = new EmulatorSettings { RamMb = 64 };
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "big-memory.iso");
        settings.TitleOverrides[image] = new TitleOverride { RamMb = 256 };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(256, effective.RamMb);
    }

    [Fact]
    public void WithTitleOverrideAppliesTheGraphicsMembers()
    {
        var settings = new EmulatorSettings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;
        settings.Graphics.Filtering = GraphicsSettings.FilterLinear;
        settings.Filter = "bilinear";

        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "panzer.iso");
        settings.TitleOverrides[image] = new TitleOverride
        {
            Renderer = GraphicsSettings.RendererOpenGl,
            Filtering = GraphicsSettings.FilterNearest,
            Filter = "crt",
        };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(GraphicsSettings.RendererOpenGl, effective.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, effective.Graphics.Filtering);
        Assert.Equal("crt", effective.Filter);

        // The source settings keep their global values.
        Assert.Equal(GraphicsSettings.RendererVulkan, settings.Graphics.Renderer);
        Assert.Equal("bilinear", settings.Filter);
    }

    [Fact]
    public void WithTitleOverrideIgnoresUnknownGraphicsValues()
    {
        var settings = new EmulatorSettings();
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "broken.iso");
        settings.TitleOverrides[image] = new TitleOverride
        {
            Renderer = "D3D12",
            Filtering = "trilinear",
            Filter = "vhs",
        };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(GraphicsSettings.RendererOpenGl, effective.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterLinear, effective.Graphics.Filtering);
        Assert.Equal("nearest", effective.Filter);
    }

    [Fact]
    public void NormalizeDropsUnknownOverrideGraphics()
    {
        var settings = new EmulatorSettings();
        settings.TitleOverrides[@"C:\games\a.iso"] = new TitleOverride
        {
            Renderer = "d3d12",
            Filtering = "trilinear",
            Filter = "vhs",
        };
        settings.TitleOverrides[@"C:\games\b.iso"] = new TitleOverride
        {
            Renderer = GraphicsSettings.RendererVulkan,
            Filtering = GraphicsSettings.FilterNearest,
            Filter = "crt",
        };

        settings.Normalize();

        TitleOverride row = Assert.Single(settings.TitleOverrides).Value;
        Assert.Null(row.Renderer);
        Assert.Null(row.Filtering);
        Assert.NotNull(row.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, row.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, row.Graphics.Filtering);
        Assert.Equal("crt", row.Filter);
    }

    [Fact]
    public void WithTitleOverrideIgnoresANullPath()
    {
        var settings = new EmulatorSettings { RamMb = 128 };
        settings.TitleOverrides[@"C:\games\a.iso"] = new TitleOverride { RamMb = 64 };

        EmulatorSettings effective = settings.WithTitleOverride(null);

        Assert.Equal(128, effective.RamMb);
    }

    [Fact]
    public void WithTitleOverrideToleratesANullOverrideMap()
    {
        var settings = new EmulatorSettings { RamMb = 128, TitleOverrides = null! };

        EmulatorSettings effective = settings.WithTitleOverride(@"C:\games\a.iso");

        Assert.Equal(128, effective.RamMb);
        Assert.Empty(effective.TitleOverrides);
    }

    [Fact]
    public void CloneCopiesTheOverrideRowsIndependently()
    {
        var settings = new EmulatorSettings();
        settings.TitleOverrides[@"C:\games\a.iso"] = new TitleOverride { RamMb = 128 };

        EmulatorSettings copy = settings.Clone();
        copy.TitleOverrides[@"C:\games\a.iso"].RamMb = 64;

        Assert.Equal(128, settings.TitleOverrides[@"C:\games\a.iso"].RamMb);
    }

    [Fact]
    public void TitleOverrideNormalizeKeepsTheExperimental256MbChoice()
    {
        var title = new TitleOverride { RamMb = 256 };

        title.Normalize();

        Assert.Equal(256, title.RamMb);
    }

    [Fact]
    public void TitleOverrideDescribesItself()
    {
        Assert.Equal("inherit everything", new TitleOverride().Describe());
        Assert.Equal("128 MB", new TitleOverride { RamMb = 128 }.Describe());
        Assert.Equal(
            "128 MB, OpenGL, nearest texture filtering, CRT mask",
            new TitleOverride
            {
                RamMb = 128,
                Renderer = GraphicsSettings.RendererOpenGl,
                Filtering = GraphicsSettings.FilterNearest,
                Filter = "crt",
            }.Describe());
    }

    [Fact]
    public void NormalizeTitleKeyProducesOneKeyPerImage()
    {
        string a = EmulatorSettings.NormalizeTitleKey(@"C:\games\a.iso");
        string b = EmulatorSettings.NormalizeTitleKey(@"c:\GAMES\A.ISO");

        Assert.Equal(Path.GetFullPath(@"C:\games\a.iso"), a);

        // Windows path comparison is case-insensitive at the dictionary level.
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [a] = 1 };
        Assert.True(map.ContainsKey(b));
    }

    [Fact]
    public void DonationStateDefaultsToNotDonatedAndNoEmail()
    {
        var settings = new EmulatorSettings();

        Assert.Empty(settings.DonationEmail);
        Assert.False(settings.HasDonated);
        Assert.Null(settings.DonationLastCheckedUtc);
    }

    [Fact]
    public void NormalizeTrimsTheDonationEmailAndKeepsTheConfirmedFlag()
    {
        var settings = new EmulatorSettings
        {
            DonationEmail = "  donor@example.com  ",
            HasDonated = true,
            DonationLastCheckedUtc = new DateTime(2026, 11, 24, 8, 30, 0, DateTimeKind.Utc),
        };

        settings.Normalize();

        Assert.Equal("donor@example.com", settings.DonationEmail);
        Assert.True(settings.HasDonated);
        Assert.Equal(new DateTime(2026, 11, 24, 8, 30, 0, DateTimeKind.Utc), settings.DonationLastCheckedUtc);
    }

    [Fact]
    public void CloneCopiesDonationState()
    {
        var settings = new EmulatorSettings
        {
            DonationEmail = "donor@example.com",
            HasDonated = true,
            DonationLastCheckedUtc = new DateTime(2026, 11, 24, 8, 30, 0, DateTimeKind.Utc),
        };

        EmulatorSettings copy = settings.Clone();

        Assert.Equal("donor@example.com", copy.DonationEmail);
        Assert.True(copy.HasDonated);
        Assert.Equal(settings.DonationLastCheckedUtc, copy.DonationLastCheckedUtc);
    }

    [Fact]
    public void SettingsPageCopy_PreservesDonationState()
    {
        var live = new EmulatorSettings
        {
            DonationEmail = "donor@example.com",
            HasDonated = true,
            DonationLastCheckedUtc = new DateTime(2026, 11, 24, 8, 30, 0, DateTimeKind.Utc),
        };
        var next = new EmulatorSettings { RamMb = 128 };

        SettingsViewModel.CopyDonationState(next, live);

        Assert.Equal("donor@example.com", next.DonationEmail);
        Assert.True(next.HasDonated);
        Assert.Equal(live.DonationLastCheckedUtc, next.DonationLastCheckedUtc);
        Assert.Equal(128, next.RamMb);
    }

    [Fact]
    public void SettingsPageCopy_RejectsMissingSettings()
    {
        var settings = new EmulatorSettings();

        Assert.Throws<ArgumentNullException>(
            () => SettingsViewModel.CopyDonationState(null!, settings));
        Assert.Throws<ArgumentNullException>(
            () => SettingsViewModel.CopyDonationState(settings, null!));
    }

    [Fact]
    public void CloneCopiesLibraryStateAndCoverOptions()
    {
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "halo.iso");
        var settings = new EmulatorSettings
        {
            LibraryIconSize = 240,
            Language = "pt-br",
            Covers = new CoverSettings
            {
                Directory = @"D:\covers",
                ChihiroDirectory = @"D:\chihiro-covers",
                UseOnline = false,
                AutoDownload = false,
                CatalogUrl = "https://example.test/catalog.json",
                FuzzyMatching = false,
                StripAnnotations = false,
                FuzzyThreshold = 0.91,
            },
            LibraryFavorites = [image],
            LibraryPlayState =
            {
                [image] = new LibraryPlayRecord { Seconds = 120, LaunchCount = 2 },
            },
            LibraryTitleIds =
            {
                [image] = 0x4D530002u,
            },
        };

        EmulatorSettings copy = settings.Clone();

        Assert.Equal(240, copy.LibraryIconSize);
        Assert.Equal("pt-br", copy.Language);
        Assert.Equal(@"D:\covers", copy.Covers.Directory);
        Assert.Equal(@"D:\chihiro-covers", copy.Covers.ChihiroDirectory);
        Assert.False(copy.Covers.UseOnline);
        Assert.Equal(0.91, copy.Covers.FuzzyThreshold);
        Assert.Contains(image, copy.LibraryFavorites, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(120, copy.LibraryPlayState[image].Seconds);
        Assert.Equal(0x4D530002u, copy.LibraryTitleIds[image]);

        copy.LibraryFavorites.Clear();
        copy.Covers.UseOnline = true;
        Assert.Single(settings.LibraryFavorites);
        Assert.False(settings.Covers.UseOnline);
    }

    [Fact]
    public void NormalizeClampsCoverSettingsAndLibraryState()
    {
        var settings = new EmulatorSettings
        {
            LibraryIconSize = 1000,
            Language = "zz-ZZ",
            Covers = new CoverSettings
            {
                CatalogUrl = "https://example.test/base",
                FuzzyThreshold = 2.0,
            },
            LibraryFavorites = ["", "  ", "relative.iso", "relative.iso"],
            LibraryPlayState =
            {
                ["relative.iso"] = new LibraryPlayRecord { Seconds = 10 },
            },
            LibraryTitleIds =
            {
                ["relative.iso"] = 0x4D530002u,
                ["zero.iso"] = 0,
            },
        };

        settings.Normalize();

        Assert.Equal(384, settings.LibraryIconSize);
        Assert.Equal(Localizer.SystemLocale, settings.Language);
        Assert.EndsWith("/catalog.json", settings.Covers.CatalogUrl, StringComparison.Ordinal);
        Assert.Equal(CoverDefaults.MaxFuzzyThreshold, settings.Covers.FuzzyThreshold);
        Assert.Single(settings.LibraryFavorites);
        Assert.Single(settings.LibraryPlayState);
        Assert.Single(settings.LibraryTitleIds);
    }
}
