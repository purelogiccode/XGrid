using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>
/// Pins the separate-process hosting seam: the process services and the shared
/// extra arguments.
/// </summary>
public sealed class XemuCoreHostingTests : IDisposable
{
    private readonly string _root;

    public XemuCoreHostingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-core-hosting-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void SeparateProcess_ExposesTheControlChannelServices()
    {
        using var core = new XemuCoreProcess(new XemuLaunchSettings { WorkingDirectory = _root });

        Assert.NotNull(core.SaveStates);
        Assert.NotNull(core.Playback);
        Assert.NotNull(core.Discs);
        Assert.NotNull(core.MemoryCards);
        Assert.NotNull(core.Memory);
        Assert.NotNull(core.Recorder);
        Assert.NotNull(core.InputRecording);
    }

    [Fact]
    public void ProcessId_IsZeroBeforeStart()
    {
        using var core = new XemuCoreProcess(new XemuLaunchSettings { WorkingDirectory = _root });

        Assert.Equal(0, core.ProcessId);
    }

    [Fact]
    public void RequestClose_BeforeStart_DoesNotThrow()
    {
        using var core = new XemuCoreProcess(new XemuLaunchSettings { WorkingDirectory = _root });

        core.RequestClose();
    }

    [Fact]
    public void BuildExtraArguments_MapsTheAudioBackend()
    {
        Assert.Equal(
            ["-audio", "none"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings { AudioBackend = "none" }));

        Assert.Equal(
            ["-audio", "dsound"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings { AudioBackend = "dsound" }));

        Assert.Equal(
            ["-audio", "wasapi"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings { AudioBackend = "wasapi" }));

        Assert.Equal(
            ["-audio", "wasapi,latency=10000,timer-period=5000"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                AudioBackend = "wasapi",
                AudioLatencyMilliseconds = 10,
            }));

        Assert.Equal(
            ["-audio", "wasapi,device={c847f520-6c79-4ae1-ab1e-b9cc32469df8},latency=20000"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                AudioBackend = "wasapi",
                AudioDevice = "{c847f520-6c79-4ae1-ab1e-b9cc32469df8}",
                AudioLatencyMilliseconds = 20,
            }));

        Assert.Equal(
            ["-audio", "wav,path=C:\\capture.wav"],
            XemuCoreProcess.BuildExtraArguments(
                new XemuLaunchSettings { AudioBackend = "wav", AudioWavPath = "C:\\capture.wav" }));

        Assert.Equal(
            ["-audio", "dsound,device={c847f520-6c79-4ae1-ab1e-b9cc32469df8}"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                AudioBackend = "dsound",
                AudioDevice = "{c847f520-6c79-4ae1-ab1e-b9cc32469df8}",
            }));

        Assert.Equal(
            ["-audio", "pa,out.name=alsa_output.usb"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                AudioBackend = "pa",
                AudioDevice = "alsa_output.usb",
            }));

        // The null sink never takes a device, even if an old setting kept one.
        Assert.Equal(
            ["-audio", "none"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                AudioBackend = "none",
                AudioDevice = "{c847f520-6c79-4ae1-ab1e-b9cc32469df8}",
            }));
    }

    [Fact]
    public void BuildExtraArguments_LeavesAutoToTheCore()
    {
        Assert.Empty(XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings()));
    }

    [Fact]
    public void ApplyOptionalEnvironment_MapsReadAheadShaderRuntimeAndTrainers()
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo();
        XemuCoreProcess.ApplyOptionalEnvironment(
            startInfo,
            new XemuLaunchSettings
            {
                WorkingDirectory = @"C:\work",
                MediaReadahead = 4,
                ShaderRuntimePath = @"C:\shaders\librashader.dll",
                TrainerSelections =
                [
                    new XemuTrainerSelection
                    {
                        Path = @"C:\work\trainers\43610001\noop.etm",
                        States = "1",
                    },
                ],
            });

        Assert.Equal("4", startInfo.Environment["XGRID_MEDIA_READAHEAD"]);
        Assert.Equal(@"C:\shaders\librashader.dll", startInfo.Environment["XGRID_LIBRASHADER"]);
        Assert.Equal(
            Path.Combine(@"C:\work", "xgrid-trainers.txt"),
            startInfo.Environment["XGRID_TRAINERS_FILE"]);

        var secondary = new System.Diagnostics.ProcessStartInfo();
        secondary.Environment["XGRID_TRAINERS_FILE"] = "stale";
        XemuCoreProcess.ApplyOptionalEnvironment(
            secondary,
            new XemuLaunchSettings
            {
                CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
                TrainerSelections =
                [
                    new XemuTrainerSelection
                    {
                        Path = @"C:\work\trainers\43610001\noop.etm",
                        States = "1",
                    },
                ],
            });
        Assert.False(secondary.Environment.ContainsKey("XGRID_TRAINERS_FILE"));
    }

    [Fact]
    public void ApplyOptionalEnvironment_MapsTexturePacksAndDumpFolder()
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo();
        XemuCoreProcess.ApplyOptionalEnvironment(
            startInfo,
            new XemuLaunchSettings
            {
                WorkingDirectory = @"C:\work",
                TexturePackDirectories = [@"C:\packs\a", @"C:\packs\b"],
                TextureDumpDirectory = @"C:\dumps\43610001",
            });

        Assert.Equal(
            Path.Combine(@"C:\work", "xgrid-texture-packs.txt"),
            startInfo.Environment["XGRID_TEXTURE_PACKS_FILE"]);
        Assert.Equal(@"C:\dumps\43610001", startInfo.Environment["XGRID_TEXTURE_DUMP_DIR"]);

        var disabled = new System.Diagnostics.ProcessStartInfo();
        disabled.Environment["XGRID_TEXTURE_PACKS_FILE"] = "stale";
        disabled.Environment["XGRID_TEXTURE_DUMP_DIR"] = "stale";
        XemuCoreProcess.ApplyOptionalEnvironment(
            disabled,
            new XemuLaunchSettings
            {
                TexturePacksSupported = false,
                TexturePackDirectories = [@"C:\packs\a"],
                TextureDumpDirectory = @"C:\dumps\43610001",
            });
        Assert.False(disabled.Environment.ContainsKey("XGRID_TEXTURE_PACKS_FILE"));
        Assert.False(disabled.Environment.ContainsKey("XGRID_TEXTURE_DUMP_DIR"));
    }

    [Fact]
    public void WriteTexturePackSelections_WritesValidPathsAndRemovesStaleFile()
    {
        string working = Path.Combine(
            Path.GetTempPath(),
            "xgrid-texture-packs-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(working);
        try
        {
            string path = Path.Combine(working, "xgrid-texture-packs.txt");
            var settings = new XemuLaunchSettings
            {
                WorkingDirectory = working,
                TexturePackDirectories = [" C:\\packs\\a ", "bad\nline", "C:\\packs\\b"],
            };
            XemuCoreProcess.WriteTexturePackSelections(settings);
            Assert.True(File.Exists(path));
            Assert.Equal(
                ["C:\\packs\\a", "C:\\packs\\b"],
                File.ReadAllLines(path));

            XemuCoreProcess.WriteTexturePackSelections(
                settings with { TexturePackDirectories = [] });
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(working, recursive: true);
        }
    }

    [Fact]
    public void ApplyOptionalEnvironment_LeavesTheShaderRuntimeUnsetWhenEmpty()
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo();
        startInfo.Environment.Remove("XGRID_LIBRASHADER");
        startInfo.Environment.Remove("XGRID_TRAINERS_FILE");
        XemuCoreProcess.ApplyOptionalEnvironment(
            startInfo,
            new XemuLaunchSettings { MediaReadahead = 0 });

        Assert.Equal("0", startInfo.Environment["XGRID_MEDIA_READAHEAD"]);
        Assert.False(startInfo.Environment.ContainsKey("XGRID_LIBRASHADER"));
        Assert.False(startInfo.Environment.ContainsKey("XGRID_TRAINERS_FILE"));
    }

    [Fact]
    public void BuildExtraArguments_OpensTheGdbStubOnLoopback()
    {
        Assert.Equal(
            ["-gdb", "tcp:127.0.0.1:2345"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                GdbEnabled = true,
                GdbPort = 2345,
            }));
    }

    [Fact]
    public void BuildExtraArguments_StartsPausedAndCanExposeTheGdbStub()
    {
        Assert.Equal(
            ["-gdb", "tcp:0.0.0.0:2346", "-S"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                GdbEnabled = true,
                GdbPort = 2346,
                GdbStartPaused = true,
                GdbAllowRemote = true,
            }));
    }

    [Fact]
    public void BuildExtraArguments_LeavesTheGdbStubOffByDefault()
    {
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings());

        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "-gdb", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "-S", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsAnInvalidGdbPort()
    {
        var settings = new XemuLaunchSettings
        {
            GdbEnabled = true,
            GdbPort = 0,
        };

        Assert.Contains(
            settings.Validate(),
            error => error.Contains("gdbstub", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildExtraArguments_SelectsTheCountersOnlySink()
    {
        Assert.Equal(
            ["-xgrid-config", "present.sink-mode=1"],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                DisplaySinkCountersOnly = true,
            }));
    }

    [Fact]
    public void ApplyOptionalEnvironment_MapsThePresentModeThroughTheEnvironment()
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo();
        XemuCoreProcess.ApplyOptionalEnvironment(
            startInfo,
            new XemuLaunchSettings { PresentMode = "mailbox" });
        Assert.Equal("mailbox", startInfo.Environment["XGRID_PRESENT_MODE"]);

        var auto = new System.Diagnostics.ProcessStartInfo();
        auto.Environment["XGRID_PRESENT_MODE"] = "stale";
        XemuCoreProcess.ApplyOptionalEnvironment(
            auto,
            new XemuLaunchSettings { PresentMode = "bogus" });
        Assert.Equal("auto", auto.Environment["XGRID_PRESENT_MODE"]);

        Assert.Empty(XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
        {
            PresentMode = "mailbox",
        }));
    }

    [Fact]
    public void BuildExtraArguments_AddsHdrOnlyForVulkan()
    {
        Assert.Equal(
            [
                "-xgrid-config", "present.hdr-mode=1",
                "-xgrid-config", "present.paper-white=200",
                "-xgrid-config", "present.peak-white=1000",
            ],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                Renderer = "VULKAN",
                Hdr = true,
            }));

        Assert.Equal(
            [
                "-xgrid-config", "present.hdr-mode=2",
                "-xgrid-config", "present.paper-white=300",
                "-xgrid-config", "present.peak-white=1500",
                "-xgrid-config", "present.tone-map=soft",
            ],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                Renderer = "VULKAN",
                Hdr = true,
                HdrFormat = "scrg",
                HdrPaperWhiteNits = 300,
                HdrPeakNits = 1500,
                HdrToneMap = "soft",
            }));

        Assert.Empty(XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
        {
            Renderer = "OPENGL",
            Hdr = true,
        }));
    }

    [Fact]
    public void BuildExtraArguments_BridgesTheHostCabinetLink()
    {
        Assert.Equal(
            [
                "-netdev", "socket,id=chihiro-link2,listen=:9102",
                "-netdev", "hubport,id=chihiro-hub2,hubid=0,netdev=chihiro-link2",
                "-netdev", "socket,id=chihiro-link3,listen=:9103",
                "-netdev", "hubport,id=chihiro-hub3,hubid=0,netdev=chihiro-link3",
            ],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                ChihiroLinkEnabled = true,
                ChihiroLinkCabinets = 3,
                ChihiroLinkCabinet = 1,
                ChihiroLinkPort = 9100,
            }));
    }

    [Fact]
    public void BuildExtraArguments_ConnectsALinkedCabinet()
    {
        Assert.Equal(
            [
                "-netdev", "socket,id=chihiro-link,connect=10.0.0.1:9102",
                "-netdev", "hubport,id=chihiro-hub,hubid=0,netdev=chihiro-link",
            ],
            XemuCoreProcess.BuildExtraArguments(new XemuLaunchSettings
            {
                ChihiroLinkEnabled = true,
                ChihiroLinkCabinets = 2,
                ChihiroLinkCabinet = 2,
                ChihiroLinkHost = "10.0.0.1",
                ChihiroLinkPort = 9100,
            }));
    }

    [Fact]
    public void HostSharedSections_CoverTheDesktopHosts()
    {
        // The display sink still needs Windows named sections, but the input
        // sink also has a shared-memory file on Linux and macOS.
        Assert.Equal(OperatingSystem.IsWindows(), XemuDisplaySink.IsSupported);
        Assert.True(XemuInputSink.IsSupported);
    }

    [Fact]
    public void HostWindowFocus_RejectsAnEmptyHandle()
    {
        Assert.False(XemuHostWindow.TryFocus(IntPtr.Zero));
    }

    [Fact]
    public void HostWindowKeepAbove_RejectsAnEmptyOrSameHandle()
    {
        Assert.False(XemuHostWindow.TryKeepAbove(IntPtr.Zero, new IntPtr(1)));
        Assert.False(XemuHostWindow.TryKeepAbove(new IntPtr(1), IntPtr.Zero));
        Assert.False(XemuHostWindow.TryKeepAbove(new IntPtr(1), new IntPtr(1)));
    }

    [Fact]
    public void CoreWindowTitle_IsConsoleForPrimaryAndConsole2ForCore2()
    {
        Assert.Equal("Console", XemuWindowLocator.CoreTitle);
        Assert.Equal("Console2", XemuWindowLocator.SecondaryCoreTitle);
        Assert.Equal("Console", XemuWindowLocator.TitleFor(false));
        Assert.Equal("Console2", XemuWindowLocator.TitleFor(true));
    }

    [Fact]
    public void BuildCore2Arguments_MapsTheLaunchContract()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            WindowWidth = 1280,
            WindowHeight = 720,
            FullscreenOnStartup = true,
            SurfaceScale = 2,
            AspectRatio = "16x9",
            Fit = "scale",
            PresentationFilter = "fsr",
            Filtering = "linear",
            Fxaa = true,
            Downsample = 2,
            DvdPath = @"C:\games\game.iso",
            RamMb = 128,
            AudioSurround = true,
            Hrtf = false,
            AvPack = "composite",
            EepromLanguage = "japanese",
            EepromVideoPal60 = "off",
        };

        Assert.Equal(
            [
                "--data-dir", @"C:\xgrid\work",
                "--state-dir", @"C:\xgrid\work\savestates",
                "--width", "1280",
                "--height", "720",
                "--fullscreen",
                "--scale", "2",
                "--aspect", "16:9",
                "--upscale", "fsr",
                "--filter", "12",
                "--fxaa", "1",
                "--downsample", "2",
                "--vsync", "0",
                "--controller-kinds", "gamepad,gamepad,gamepad,gamepad",
                @"C:\games\game.iso",
                "ram=128",
                "audio=5.1",
                "hrtf=0",
                "avpack=standard",
                "lang=2",
                "region=auto",
                "videostd=auto",
                "pal60=0",
                "consoleaudio=auto",
                "ac3=auto",
                "dts=auto",
                "dvdregion=auto",
                "prebuild=1",
                "net=nat",
            ],
            XemuCoreProcess.BuildCore2Arguments(settings));
    }

    [Fact]
    public void BuildCore2Arguments_MapsPresentationVideoNetworkAndPeripherals()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            ScreenshotDirectory = @"C:\xgrid\screenshots",
            WindowWidth = 960,
            WindowHeight = 540,
            PresentationFilter = "crt-slot",
            Filtering = "nearest",
            IntegerScale = true,
            Brightness = 20,
            Contrast = -10,
            Saturation = 30,
            Gamma = 140,
            CropLeft = 4,
            CropRight = 5,
            CropTop = 6,
            CropBottom = 7,
            Overscan = 8,
            Anisotropy = 8,
            ShaderPreset = "crt/crt-geom.slangp",
            ShaderPresetParams = "CRTgamma=2.4",
            PreferredVulkanDevice = "AMD Radeon RX 7900 XTX",
            ControllerKinds = ["gamepad", "steering_wheel", "light_gun", "steel_battalion"],
            VolumeLimit = 0.5,
            DvdPath = @"C:\games\game.iso",
            EepromVideoAspect = "widescreen",
            EepromVideo480p = "on",
            EepromVideo720p = "on",
            EepromVideo1080i = "off",
            EepromAudioMode = "surround",
            NetworkProfile = XemuLaunchSettings.NetworkProfileInsignia,
            NetworkDns = "46.101.64.175",
            CommunicatorSlot = 0,
            CommunicatorMicrophoneEnabled = false,
            CommunicatorMicrophoneGain = 1.5,
            CommunicatorEarpieceEnabled = true,
            CommunicatorEarpieceGain = 0.25,
            CacheShaders = false,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        static void Has(IReadOnlyList<string> values, string expected) =>
            Assert.Contains(values, value => string.Equals(value, expected, StringComparison.Ordinal));

        Has(arguments, "--screenshot-dir");
        Has(arguments, @"C:\xgrid\screenshots");
        Has(arguments, "--filter");
        Has(arguments, "9");
        Has(arguments, "--color");
        Has(arguments, "140");
        Has(arguments, "--crop");
        Has(arguments, "--overscan");
        Has(arguments, "8");
        Has(arguments, "--anisotropy");
        Has(arguments, "--preset");
        Has(arguments, "crt/crt-geom.slangp");
        Has(arguments, "--preset-params");
        Has(arguments, "--vulkan-device");
        Has(arguments, "AMD Radeon RX 7900 XTX");
        Has(arguments, "gamepad,steering_wheel,light_gun,steel_battalion");
        Has(arguments, "--volume");
        Has(arguments, "0.5");
        Has(arguments, "audio=5.1");
        Has(arguments, "videoaspect=widescreen");
        Has(arguments, "p480=1");
        Has(arguments, "p720=1");
        Has(arguments, "i1080=0");
        Has(arguments, "consoleaudio=surround");
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("video=", StringComparison.Ordinal));
        Has(arguments, "prebuild=0");
        Has(arguments, "net=nat");
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--cpu-clock", StringComparison.Ordinal));
        Has(arguments, "dns=46.101.64.175");
        Has(arguments, "voice=1");
        Has(arguments, "voicemic=0");
        Has(arguments, "voicemicgain=1.5");
        Has(arguments, "voiceear=1");
        Has(arguments, "voiceeargain=0.25");
    }

    [Fact]
    public void BuildCore2Arguments_MapsAndGatesTheCpuClockCap()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            CpuClock = XemuCpuClock.Stock,
            CpuClockSupported = true,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Contains(arguments, argument => string.Equals(argument, "--cpu-clock", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "stock", StringComparison.Ordinal));

        IReadOnlyList<string> gated = XemuCoreProcess.BuildCore2Arguments(settings with
        {
            CpuClockSupported = false,
        });
        Assert.DoesNotContain(gated, argument => string.Equals(argument, "--cpu-clock", StringComparison.Ordinal));
        Assert.DoesNotContain(gated, argument => string.Equals(argument, "stock", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsAndGatesMediaReadahead()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            MediaReadahead = 4,
            MediaReadaheadSupported = true,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        int index = arguments.ToList().IndexOf("--media-readahead");
        Assert.True(index >= 0);
        Assert.Equal("4", arguments[index + 1]);

        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings with { MediaReadaheadSupported = false }),
            argument => string.Equals(argument, "--media-readahead", StringComparison.Ordinal));
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings with { MediaReadahead = 2 }),
            argument => string.Equals(argument, "--media-readahead", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsTrainerSelections()
    {
        var settings = new XemuLaunchSettings
        {
            TrainersSupported = true,
            TrainerSelections =
            [
                new XemuTrainerSelection { Path = @"C:\data\trainers\A\test.etm", States = "10" },
                new XemuTrainerSelection { Path = @"C:\data\trainers\A\skip.etm", States = "0x" },
                new XemuTrainerSelection { Path = "", States = "1" },
            ],
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);

        Assert.Equal(
            @"xcheat=C:\data\trainers\A\test.etm|10",
            Assert.Single(arguments, value => value.StartsWith("xcheat=", StringComparison.Ordinal)));
        Assert.DoesNotContain(arguments, value => value.Contains("skip.etm", StringComparison.Ordinal));

        IReadOnlyList<string> gated = XemuCoreProcess.BuildCore2Arguments(
            settings with { TrainersSupported = false });
        Assert.DoesNotContain(gated, value => value.StartsWith("xcheat=", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsMemoryUnitImages()
    {
        string first = Path.Combine(_root, "cards", "player1-a.img");
        string second = Path.Combine(_root, "cards", "player3-b.img");
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = _root,
            DvdPath = Path.Combine(_root, "game.iso"),
            MemoryCards = [first, string.Empty, string.Empty, string.Empty,
                string.Empty, second, string.Empty, string.Empty],
            MemoryUnitsSupported = true,
        };
        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Equal(2, arguments.Count(argument => string.Equals(argument, "--mu", StringComparison.Ordinal)));
        Assert.Contains(arguments, argument => string.Equals(argument, "0:0:" + first, StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "2:1:" + second, StringComparison.Ordinal));

        settings = settings with
        {
            MemoryCards = [first, string.Empty, string.Empty, string.Empty,
                string.Empty, second, string.Empty, string.Empty],
            MemoryUnitsSupported = false,
        };
        arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--mu", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsUnsupportedCore2LaunchCombinations()
    {
        string disc = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(disc, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = Path.Combine(_root, "XGridCore2.exe"),
            WorkingDirectory = _root,
            DvdPath = disc,
        };
        File.WriteAllBytes(settings.CorePath, [0]);

        Assert.Empty((settings with
        {
            DisplaySinkName = "sink",
            DisplaySinkCountersOnly = true,
        }).Validate());
        Assert.Contains((settings with { GdbEnabled = true }).Validate(),
            error => error.Contains("gdbstub", StringComparison.Ordinal));
        Assert.Contains((settings with { PresentationFilter = "vhs" }).Validate(),
            error => error.Contains("presentation filter", StringComparison.Ordinal));
        Assert.Contains((settings with { AudioBackend = AudioBackends.Wasapi }).Validate(),
            error => error.Contains("SDL audio", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { AudioDevice = "Speakers" }).Validate(),
            error => error.Contains("audio device", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain((settings with { NetworkProfile = XemuLaunchSettings.NetworkProfileLan }).Validate(),
            error => error.Contains("LAN adapter", StringComparison.Ordinal));
        Assert.Contains((settings with { PcapInterface = @"\Device\NPF_{1234}" }).Validate(),
            error => error.Contains("pcap adapter", StringComparison.Ordinal));
        Assert.Contains((settings with { Hdr = true, HdrSupported = false }).Validate(),
            error => error.Contains("HDR", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { Hdr = true }).Validate(),
            error => error.Contains("HDR", StringComparison.Ordinal));
        Assert.Contains((settings with { CpuClock = XemuCpuClock.Boost, CpuClockSupported = false }).Validate(),
            error => error.Contains("CPU clock", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { CpuClock = XemuCpuClock.Boost }).Validate(),
            error => error.Contains("CPU clock", StringComparison.Ordinal));
        Assert.Contains((settings with { CpuClock = "turbo" }).Validate(),
            error => error.Contains("CPU clock", StringComparison.Ordinal));
        Assert.Contains((settings with { MediaReadahead = 4, MediaReadaheadSupported = false }).Validate(),
            error => error.Contains("read-ahead", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { MediaReadahead = 2, MediaReadaheadSupported = false }).Validate(),
            error => error.Contains("read-ahead", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { MediaReadahead = 4 }).Validate(),
            error => error.Contains("read-ahead", StringComparison.Ordinal));
        Assert.DoesNotContain((settings with { FullscreenExclusive = true }).Validate(),
            error => error.Contains("exclusive fullscreen", StringComparison.Ordinal));
        string missingCard = Path.Combine(_root, "card.bin");
        Assert.Contains((settings with
        {
            MemoryCards = [missingCard, string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty],
        }).Validate(), error => error.Contains("memory card", StringComparison.OrdinalIgnoreCase));
        Assert.Contains((settings with
        {
            MemoryCards = [missingCard, string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty],
            MemoryUnitsSupported = false,
        }).Validate(), error => error.Contains("memory-card", StringComparison.Ordinal));
        string existingCard = Path.Combine(_root, "existing-card.img");
        File.WriteAllBytes(existingCard, [1]);
        Assert.DoesNotContain((settings with
        {
            MemoryCards = [existingCard, string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty],
        }).Validate(), error => error.Contains("memory card", StringComparison.OrdinalIgnoreCase));
        Assert.Contains((settings with
        {
            MemoryCards = [existingCard, existingCard, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty],
        }).Validate(), error => error.Contains("same memory card", StringComparison.OrdinalIgnoreCase));
        Assert.Contains((settings with { CommunicatorSlot = 1 }).Validate(),
            error => error.Contains("Communicator", StringComparison.Ordinal));
        Assert.Contains((settings with { EepromRegion = "mars" }).Validate(),
            error => error.Contains("EEPROM region", StringComparison.Ordinal));
        Assert.Contains((settings with { EepromDvdRegion = "region_9" }).Validate(),
            error => error.Contains("EEPROM DVD region", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsTheConsoleProfile()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            EepromRegion = "japan",
            EepromRegionChoice = "japan",
            EepromLanguage = "portuguese",
            EepromVideoStandard = "pal_m",
            EepromVideoStandardChoice = "pal_m",
            EepromVideoAspect = "letterbox",
            EepromVideo480p = "off",
            EepromVideo720p = "on",
            EepromVideo1080i = "off",
            EepromVideoPal60 = "on",
            EepromAudioMode = "mono",
            EepromAudioAc3 = "on",
            EepromAudioDts = "off",
            EepromDvdRegion = "region_5",
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        static void Has(IReadOnlyList<string> values, string expected) =>
            Assert.Contains(values, value => string.Equals(value, expected, StringComparison.Ordinal));

        Has(arguments, "lang=9");
        Has(arguments, "region=japan");
        Has(arguments, "videostd=pal_m");
        Has(arguments, "videoaspect=letterbox");
        Has(arguments, "p480=0");
        Has(arguments, "p720=1");
        Has(arguments, "i1080=0");
        Has(arguments, "pal60=1");
        Has(arguments, "audio=stereo");
        Has(arguments, "consoleaudio=mono");
        Has(arguments, "ac3=on");
        Has(arguments, "dts=off");
        Has(arguments, "dvdregion=region_5");
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("video=", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_KeepsAutoProfileChoicesForXBased()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            EepromRegion = "europe",
            EepromRegionChoice = "auto",
            EepromVideoStandard = "pal_i",
            EepromVideoStandardChoice = "auto",
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);

        Assert.Contains(arguments, value => string.Equals(value, "region=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "videostd=auto", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, value => string.Equals(value, "region=europe", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, value => string.Equals(value, "videostd=pal_i", StringComparison.Ordinal));

        // Direct launch settings without a raw choice still carry the resolved value.
        IReadOnlyList<string> resolved = XemuCoreProcess.BuildCore2Arguments(settings with
        {
            EepromRegionChoice = string.Empty,
            EepromVideoStandardChoice = string.Empty,
        });
        Assert.Contains(resolved, value => string.Equals(value, "region=europe", StringComparison.Ordinal));
        Assert.Contains(resolved, value => string.Equals(value, "videostd=pal_i", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AcceptsEveryFilterTheCore2HostReportsAsSupported()
    {
        string disc = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(disc, [0]);
        string core = Path.Combine(_root, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = core,
            WorkingDirectory = _root,
            DvdPath = disc,
        };

        foreach (string filter in XemuPresentationFilter.Core2Supported)
        {
            Assert.DoesNotContain(
                (settings with { PresentationFilter = filter }).Validate(),
                error => error.Contains("presentation filter", StringComparison.Ordinal));
        }

        Assert.DoesNotContain(
            (settings with { PreferredVulkanDevice = "AMD Radeon RX 7900 XTX" }).Validate(),
            error => error.Contains("Vulkan device", StringComparison.Ordinal));
        Assert.True(XemuPresentationFilter.IsCore2Supported("CRT-SLOT"));
        Assert.True(XemuPresentationFilter.IsCore2Supported(XemuPresentationFilter.Cas));
        Assert.Equal(XemuPresentationFilter.All.Count, XemuPresentationFilter.Core2Supported.Count);
    }

    [Fact]
    public void BuildCore2Arguments_MapsVSyncAndPresentationMode()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
        };

        static string ArgumentAfter(XemuLaunchSettings value, string option)
        {
            IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(value);
            int index = -1;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (string.Equals(arguments[i], option, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            Assert.True(index >= 0);
            return arguments[index + 1];
        }

        Assert.Equal("0", ArgumentAfter(settings, "--vsync"));
        Assert.Equal("1", ArgumentAfter(settings with { VSync = true }, "--vsync"));
        Assert.Equal("1", ArgumentAfter(settings with { PresentMode = "vsync" }, "--vsync"));
        Assert.Equal("0", ArgumentAfter(settings with { VSync = false, PresentMode = "auto" }, "--vsync"));
        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings),
            argument => string.Equals(argument, "--present-mode", StringComparison.Ordinal));
        Assert.Equal("vsync", ArgumentAfter(settings with { PresentMode = "vsync" }, "--present-mode"));
        Assert.Equal("mailbox", ArgumentAfter(settings with { PresentMode = "mailbox" }, "--present-mode"));
        Assert.Equal("immediate", ArgumentAfter(settings with { PresentMode = "immediate" }, "--present-mode"));
        Assert.Equal("vrr", ArgumentAfter(settings with { PresentMode = "vrr" }, "--present-mode"));
        Assert.DoesNotContain(
            (settings with { PresentMode = "mailbox" }).Validate(),
            error => error.Contains("presentation mode", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            (settings with { PresentMode = "bogus" }).Validate(),
            error => error.Contains("presentation mode", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildCore2Arguments_MapsExclusiveFullscreen()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            FullscreenExclusive = true,
        };

        IReadOnlyList<string> windowed = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Contains(windowed, argument => string.Equals(argument, "--fullscreen-exclusive", StringComparison.Ordinal));
        Assert.DoesNotContain(windowed, argument => string.Equals(argument, "--fullscreen", StringComparison.Ordinal));

        IReadOnlyList<string> fullscreen = XemuCoreProcess.BuildCore2Arguments(
            settings with { FullscreenOnStartup = true });
        Assert.Contains(fullscreen, argument => string.Equals(argument, "--fullscreen", StringComparison.Ordinal));
        Assert.Contains(fullscreen, argument => string.Equals(argument, "--fullscreen-exclusive", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsHdr()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            Hdr = true,
            HdrPaperWhiteNits = 200,
            HdrPeakNits = 1000,
        };

        IReadOnlyList<string> hdr10 = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Contains(hdr10, value => string.Equals(value, "--hdr-mode", StringComparison.Ordinal));
        Assert.Contains(hdr10, value => string.Equals(value, "hdr10", StringComparison.Ordinal));
        Assert.Contains(hdr10, value => string.Equals(value, "--paper-white", StringComparison.Ordinal));
        Assert.Contains(hdr10, value => string.Equals(value, "200", StringComparison.Ordinal));
        Assert.Contains(hdr10, value => string.Equals(value, "--peak-white", StringComparison.Ordinal));
        Assert.Contains(hdr10, value => string.Equals(value, "1000", StringComparison.Ordinal));
        Assert.DoesNotContain(hdr10, value => string.Equals(value, "--tone-map", StringComparison.Ordinal));

        IReadOnlyList<string> scrg = XemuCoreProcess.BuildCore2Arguments(
            settings with
            {
                HdrFormat = "scrg",
                HdrPaperWhiteNits = 300,
                HdrPeakNits = 1500,
                HdrToneMap = "soft",
            });
        Assert.Contains(scrg, value => string.Equals(value, "scrg", StringComparison.Ordinal));
        Assert.Contains(scrg, value => string.Equals(value, "300", StringComparison.Ordinal));
        Assert.Contains(scrg, value => string.Equals(value, "1500", StringComparison.Ordinal));
        Assert.Contains(scrg, value => string.Equals(value, "--tone-map", StringComparison.Ordinal));
        Assert.Contains(scrg, value => string.Equals(value, "soft", StringComparison.Ordinal));

        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings with { Hdr = false }),
            value => string.Equals(value, "--hdr-mode", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsNatPortForwards()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            NetworkProfile = XemuLaunchSettings.NetworkProfileInsignia,
            NatForwardPorts =
            [
                new XemuPortForward(3074, 3074, "udp"),
                new XemuPortForward(8080, 80, "tcp"),
            ],
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);

        Assert.Contains(arguments, value => string.Equals(value, "net=nat", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "hostfwd=3074:3074:udp", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "hostfwd=8080:80:tcp", StringComparison.Ordinal));
        Assert.DoesNotContain(
            settings.Validate(),
            error => error.Contains("NAT port-forward", StringComparison.Ordinal));

        IReadOnlyList<string> lan = XemuCoreProcess.BuildCore2Arguments(
            settings with { NetworkProfile = XemuLaunchSettings.NetworkProfileLan });
        Assert.Contains(lan, value => string.Equals(value, "net=lan", StringComparison.Ordinal));
        Assert.DoesNotContain(lan, argument => argument.StartsWith("hostfwd=", StringComparison.Ordinal));

        XemuLaunchSettings tooMany = settings with
        {
            NatForwardPorts = Enumerable.Range(1, XemuLaunchSettings.Core2MaxNatForwardPorts + 1)
                .Select(index => new XemuPortForward(30000 + index, 30000 + index, "tcp"))
                .ToArray(),
        };
        Assert.Contains(
            tooMany.Validate(),
            error => error.Contains("at most 32 NAT port-forward", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsSystemLinkUdpTunnel()
    {
        string disc = Path.Combine(_root, "game.iso");
        string core = Path.Combine(_root, "XGridCore2.exe");
        File.WriteAllBytes(disc, [0]);
        File.WriteAllBytes(core, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = core,
            WorkingDirectory = _root,
            DvdPath = disc,
            NetworkProfile = XemuLaunchSettings.NetworkProfileSystemLink,
            NetplayEnabled = true,
            NetplayBindPort = 9368,
            NetplayBridgePort = 9369,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);

        Assert.Contains(arguments, value => string.Equals(value, "net=udp", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "udpbind=127.0.0.1:9368", StringComparison.Ordinal));
        Assert.Contains(arguments, value => string.Equals(value, "udpremote=127.0.0.1:9369", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, value => string.Equals(value, "net=lan", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, value => string.Equals(value, "net=nat", StringComparison.Ordinal));
        Assert.Empty(settings.Validate());
        Assert.Contains(
            (settings with { SystemLinkTunnelSupported = false }).Validate(),
            error => error.Contains("System Link tunnel", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsWavAudioCapture()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            AudioBackend = AudioBackends.Wav,
            AudioWavPath = @"C:\xgrid\work\audio.wav",
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Contains(arguments, argument => string.Equals(argument, "--audio-wav", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, @"C:\xgrid\work\audio.wav", StringComparison.Ordinal));
        Assert.DoesNotContain(
            settings.Validate(),
            error => error.Contains("audio", StringComparison.OrdinalIgnoreCase));

        var missingPath = settings with { AudioWavPath = string.Empty };
        Assert.Contains(
            missingPath.Validate(),
            error => error.Contains("WAV", StringComparison.OrdinalIgnoreCase) || error.Contains("output path", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildCore2Arguments_MapsTheSdlAudioDevice()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            AudioBackend = AudioBackends.Sdl,
            AudioDevice = "Speakers (USB Audio)",
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        int index = -1;
        for (int i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], "--audio-device", StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        Assert.True(index >= 0 && index + 1 < arguments.Count);
        Assert.Equal("Speakers (USB Audio)", arguments[index + 1]);
        Assert.DoesNotContain(
            settings.Validate(),
            error => error.Contains("audio device", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(
            (settings with { AudioBackend = AudioBackends.Wav, AudioWavPath = @"C:\xgrid\work\audio.wav" })
                .Validate(),
            error => error.Contains("output device", StringComparison.Ordinal));
        Assert.Contains(
            (settings with { AudioDevice = new string('x', 256) }).Validate(),
            error => error.Contains("audio device", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildCore2Arguments_MapsVoiceWorkers()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            VoiceWorkers = 4,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        int index = -1;
        for (int i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], "--voice-workers", StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        Assert.True(index >= 0 && index + 1 < arguments.Count);
        Assert.Equal("4", arguments[index + 1]);
        Assert.DoesNotContain(
            settings.Validate(),
            error => error.Contains("Audio worker count", StringComparison.Ordinal));

        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings with { VoiceWorkers = 0 }),
            argument => string.Equals(argument, "--voice-workers", StringComparison.Ordinal));
        Assert.Contains(
            (settings with { VoiceWorkers = 17 }).Validate(),
            error => error.Contains("Audio worker count", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsTheLanProfileWithoutAnAdapterName()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = @"C:\games\game.iso",
            NetworkProfile = XemuLaunchSettings.NetworkProfileLan,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        Assert.Contains(arguments, argument => string.Equals(argument, "net=lan", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("dns=", StringComparison.Ordinal));
        Assert.DoesNotContain(
            settings.Validate(),
            error => error.Contains("LAN adapter", StringComparison.Ordinal)
                     || error.Contains("pcap", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsAspectRatioAndFitMode()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            AspectRatio = "native",
            Fit = "center",
            DvdPath = @"C:\games\game.iso",
        };

        static string ValueAfter(XemuLaunchSettings value, string option)
        {
            IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(value);
            int index = -1;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (string.Equals(arguments[i], option, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            Assert.True(index >= 0, $"{option} missing");
            return arguments[index + 1];
        }

        Assert.Equal("native", ValueAfter(settings, "--aspect"));
        Assert.Equal("center", ValueAfter(settings, "--fit"));

        XemuLaunchSettings stretch = settings with { AspectRatio = "4x3", Fit = "stretch" };
        Assert.Equal("4:3", ValueAfter(stretch, "--aspect"));
        Assert.Equal("stretch", ValueAfter(stretch, "--fit"));

        Assert.DoesNotContain(
            XemuCoreProcess.BuildCore2Arguments(settings with { Fit = "scale" }),
            argument => string.Equals(argument, "--fit", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_MapsDashboardBootAndGatesByFeature()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            DvdPath = string.Empty,
            DashboardSupported = true,
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);
        int option = arguments.ToList().IndexOf("--dashboard");
        Assert.True(option >= 0);
        Assert.Equal("none", arguments[option + 1]);

        IReadOnlyList<string> gated = XemuCoreProcess.BuildCore2Arguments(
            settings with { DashboardSupported = false });
        Assert.DoesNotContain(gated, argument => string.Equals(argument, "--dashboard", StringComparison.Ordinal));
        Assert.Contains(gated, argument => string.Equals(argument, "none", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AllowsDashboardBootOnlyWhenTheCoreSupportsIt()
    {
        string core = Path.Combine(_root, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = core,
            WorkingDirectory = _root,
            DvdPath = string.Empty,
            DashboardSupported = true,
        };

        Assert.Empty(settings.Validate());
        Assert.Contains((settings with { DashboardSupported = false }).Validate(),
            error => error.Contains("disc", StringComparison.Ordinal));
        Assert.Contains((settings with { DvdPath = Path.Combine(_root, "missing.iso") }).Validate(),
            error => error.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCore2Arguments_DefaultsToStereoBilinearAndNoFullscreen()
    {
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            WorkingDirectory = @"C:\xgrid\work",
            WindowWidth = 640,
            WindowHeight = 480,
            PresentationFilter = "bilinear",
            DvdPath = @"C:\games\game.iso",
        };

        IReadOnlyList<string> arguments = XemuCoreProcess.BuildCore2Arguments(settings);

        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--fullscreen", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--fullscreen-exclusive", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => string.Equals(argument, "--vulkan-device", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "--aspect", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "bilinear", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("voice", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("voicemic", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "ram=64", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "audio=stereo", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "hrtf=1", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "region=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "videostd=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "pal60=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "consoleaudio=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "ac3=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "dts=auto", StringComparison.Ordinal));
        Assert.Contains(arguments, argument => string.Equals(argument, "dvdregion=auto", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("videoaspect=", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("p480=", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("p720=", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.StartsWith("i1080=", StringComparison.Ordinal));
        int aspectIndex = -1;
        for (int index = 0; index < arguments.Count; index++)
        {
            if (string.Equals(arguments[index], "--aspect", StringComparison.Ordinal))
            {
                aspectIndex = index;
                break;
            }
        }

        Assert.True(aspectIndex >= 0);
        Assert.Equal("auto", arguments[aspectIndex + 1]);
    }

    [Fact]
    public void Validate_XBasedDoesNotNeedXemuFirmwareOrHdd()
    {
        string disc = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(disc, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = Path.Combine(_root, "XGridCore2.exe"),
            WorkingDirectory = _root,
            DvdPath = disc,
        };
        File.WriteAllBytes(settings.CorePath, [0]);

        Assert.Empty(settings.Validate());

        XemuLaunchSettings tooMuchRam = settings with { RamMb = 256 };
        Assert.Contains(
            tooMuchRam.Validate(),
            error => error.Contains("secondary xbased core", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_XBasedRejectsChihiro()
    {
        string disc = Path.Combine(_root, "game.iso");
        File.WriteAllBytes(disc, [0]);
        var settings = new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = Path.Combine(_root, "XGridCore2.exe"),
            Machine = XemuLaunchSettings.MachineChihiro,
            WorkingDirectory = _root,
            DvdPath = disc,
        };
        File.WriteAllBytes(settings.CorePath, [0]);

        Assert.Contains(settings.Validate(), error => error.Contains("Chihiro", StringComparison.Ordinal));
    }

    [Fact]
    public void ShellPadSection_PublishesFourPlayerPorts()
    {
        // The core binds one shell controller per Xbox port, so port 3 must be
        // a valid record even when no gamepad is assigned to it.
        Assert.Equal(4, XemuInputSink.PadCount);

        using var sink = new XemuInputSink(XemuInputSink.CreateName());
        sink.Write(3, 0, 0, 0, 0, 0, 0, 0);
    }

    [Fact]
    public void InputSection_CarriesTheCoreSpeedForTheShell()
    {
        string name = XemuInputSink.CreateName();
        using var sink = new XemuInputSink(name);
        sink.WriteNeutral();

        using MemoryMappedFile mapping = OpenSink(name);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, 16);
        view.Write(12, 4u);
        Assert.Equal(4, sink.ReadSpeed());

        // A section from an older core has zero in this field; the shell must
        // treat that as real time, not as a zero-speed machine.
        view.Write(12, 0u);
        Assert.Equal(1, sink.ReadSpeed());
    }

    [Fact]
    public void InputSection_CarriesRumbleOutputForTheShell()
    {
        string name = XemuInputSink.CreateName();
        using var sink = new XemuInputSink(name);
        sink.WriteNeutral();

        using MemoryMappedFile mapping = OpenSink(name);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, 272);
        const uint pad = 2;
        const uint output = 16 + (pad * 56) + 40;
        view.Write(output, (ushort)0x1234);
        view.Write(output + 2, (ushort)0xABCD);
        view.Write(output + 4, 8u);

        XemuInputSink.RumbleReport report = sink.ReadRumble((int)pad);
        Assert.Equal(0x1234, report.Left);
        Assert.Equal(0xABCD, report.Right);
        Assert.Equal(8u, report.Sequence);

        // An odd sequence means the core is mid-write; the shell must retry and
        // report no new sample rather than a torn pair of strengths.
        view.Write(output + 4, 9u);
        Assert.Equal(default, sink.ReadRumble((int)pad));
        view.Write(output + 4, 8u);

        // Publishing the input half must leave the core's output untouched.
        sink.Write((int)pad, 1, 2, 3, 4, 5, 6, 7);
        Assert.Equal(report, sink.ReadRumble((int)pad));

        // A shell and core with different layout versions must not misinterpret
        // the tail as rumble data.
        view.Write(4, 2u);
        Assert.Equal(default, sink.ReadRumble((int)pad));
    }

    [Fact]
    public void InputSection_CarriesMouseStateAndCaptureRequest()
    {
        string name = XemuInputSink.CreateName();
        using var sink = new XemuInputSink(name);
        sink.WriteNeutral();
        sink.SetMouseCaptureRequested(true);

        using MemoryMappedFile mapping = OpenSink(name);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, 272);
        Assert.Equal(1u, view.ReadUInt32(256));

        const uint mouseOffset = 240;
        view.Write(mouseOffset, 10);
        view.Write(mouseOffset + 4, -4);
        view.Write(mouseOffset + 8, 3u);
        view.Write(mouseOffset + 12, 2u);
        XemuInputSink.MouseReport first = sink.ReadMouse();
        Assert.Equal(10, first.DeltaX);
        Assert.Equal(-4, first.DeltaY);
        Assert.Equal(3u, first.Buttons);

        view.Write(mouseOffset, 16);
        view.Write(mouseOffset + 12, 4u);
        XemuInputSink.MouseReport second = sink.ReadMouse();
        Assert.Equal(6, second.DeltaX);
        Assert.Equal(0, second.DeltaY);
        Assert.Equal(3u, second.Buttons);

        // An odd sequence means the core is mid-write; report no motion until
        // the record is stable and do not consume the accumulated delta.
        view.Write(mouseOffset + 12, 5u);
        Assert.Equal(default, sink.ReadMouse());
        view.Write(mouseOffset + 12, 6u);
        XemuInputSink.MouseReport retried = sink.ReadMouse();
        Assert.Equal(0, retried.DeltaX);
        Assert.Equal(0, retried.DeltaY);
        Assert.Equal(3u, retried.Buttons);

        sink.SetMouseCaptureRequested(false);
        Assert.Equal(0u, view.ReadUInt32(256));
    }

    [Fact]
    public void InputSection_PublishesHostTimeInsideThePadSeqlock()
    {
        string name = XemuInputSink.CreateName();
        using var sink = new XemuInputSink(name);
        sink.Write(1, 0x0001, 10, 20, 30, 40, 50, 60);

        using MemoryMappedFile mapping = OpenSink(name);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor(0, 272);
        Assert.Equal(0x49444758u, view.ReadUInt32(0));
        Assert.Equal(5u, view.ReadUInt32(4));
        Assert.Equal(4u, view.ReadUInt32(8));

        const uint offset = 16 + 56;
        uint firstSequence = view.ReadUInt32(offset + 28);
        ulong firstPublish = view.ReadUInt64(offset + 32);
        Assert.True((firstSequence & 1u) == 0);
        Assert.True(firstPublish > 0);

        sink.Write(1, 0x0002, 0, 0, 0, 0, 0, 0);
        uint secondSequence = view.ReadUInt32(offset + 28);
        ulong secondPublish = view.ReadUInt64(offset + 32);
        Assert.True(secondSequence > firstSequence);
        Assert.True(secondPublish >= firstPublish);
    }

    [Fact]
    public void CoreStatistics_MatchesTheAbiSnapshot()
    {
        Assert.Equal(56, Marshal.SizeOf<CoreStatistics>());

        var empty = new CoreStatistics();
        Assert.Equal("--------", empty.TitleIdText);
        Assert.Equal(0u, empty.VramMegabytes);
        Assert.Equal(string.Empty, empty.AudioModeText);

        var stats = new CoreStatistics
        {
            TitleId = 0x4D530004,
            VramBytes = 64u * 1024u * 1024u,
            AudioMode = 1,
            AudioBufferFrames = 480,
            AudioFrequency = 48000,
            AudioPaddingFrames = 96,
            AudioUnderruns = 2,
        };
        Assert.Equal("4D530004", stats.TitleIdText);
        Assert.Equal(64u, stats.VramMegabytes);
        Assert.Equal("shared", stats.AudioModeText);
        Assert.Equal(480u, stats.AudioBufferFrames);
        Assert.Equal(48000u, stats.AudioFrequency);
        Assert.Equal(96u, stats.AudioPaddingFrames);
        Assert.Equal(2ul, stats.AudioUnderruns);
    }

    private static MemoryMappedFile OpenSink(string name)
    {
        return OperatingSystem.IsWindows()
            ? MemoryMappedFile.OpenExisting(name)
            : MemoryMappedFile.CreateFromFile(
                name,
                FileMode.Open,
                mapName: null,
                capacity: 272,
                MemoryMappedFileAccess.ReadWrite);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }
}
