using System;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class TestSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xgrid-setup-" + Guid.NewGuid().ToString("N"));

    public TestSetupTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    [Fact]
    public void StoredSettings_LoadsFirmwarePathsAndEepromProfile()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), """
            {
              "SchemaVersion": 1,
              "BiosPath": "bios.bin",
              "McpxRomPath": "mcpx.bin",
              "EepromPath": "eeprom.bin",
              "HddPath": "hdd.qcow2",
              "XemuCorePath": "core.exe",
              "RamMb": 128,
              "Eeprom": { "Region": "europe", "Language": "german", "VideoStandard": "pal_i" },
              "UnknownField": { "ignored": true }
            }
            """);

        TestStoredSettings stored = TestStoredSettings.Load(data);

        Assert.Equal("bios.bin", stored.BiosPath);
        Assert.Equal("mcpx.bin", stored.McpxRomPath);
        Assert.Equal("eeprom.bin", stored.EepromPath);
        Assert.Equal("hdd.qcow2", stored.HddPath);
        Assert.Equal("core.exe", stored.XemuCorePath);
        Assert.Equal(128, stored.RamMb);
        Assert.Equal("europe", stored.Eeprom.Region);
        Assert.Equal("german", stored.Eeprom.Language);
        Assert.Equal("pal_i", stored.Eeprom.VideoStandard);
    }

    [Fact]
    public void StoredSettings_MissingOrInvalidFileUsesDefaults()
    {
        string data = Path.Combine(_root, "empty-data");
        Directory.CreateDirectory(data);
        Assert.Equal(64, TestStoredSettings.Load(data).RamMb);

        File.WriteAllText(Path.Combine(data, "settings.json"), "{ not json");
        TestStoredSettings stored = TestStoredSettings.Load(data);
        Assert.Equal(64, stored.RamMb);
        Assert.Equal("auto", stored.Eeprom.Region);
    }

    [Fact]
    public void FirmwareResolve_RequiresExistingFiles()
    {
        var request = new TestRunRequest
        {
            CorePath = Path.Combine(_root, "missing-core.exe"),
        };

        Assert.Throws<TestConfigurationException>(
            () => TestFirmwareFiles.Resolve(request, new TestStoredSettings()));

        TestFirmwareFiles files = CreateFirmware();
        request = new TestRunRequest
        {
            CorePath = files.CorePath,
            BiosPath = files.BiosPath,
            McpxPath = files.McpxPath,
            EepromPath = files.EepromPath,
            HddPath = files.HddPath,
        };
        TestFirmwareFiles resolved = TestFirmwareFiles.Resolve(request, new TestStoredSettings());

        Assert.Equal(Path.GetFullPath(files.CorePath), resolved.CorePath);
        Assert.Equal(Path.GetFullPath(files.HddPath), resolved.HddPath);
    }

    [Fact]
    public void FirmwareResolve_RejectsTheXBasedCoreForScriptedRuns()
    {
        string coreDirectory = Path.Combine(_root, "core2");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, []);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["media"]}""");

        TestConfigurationException exception = Assert.Throws<TestConfigurationException>(
            () => TestFirmwareFiles.Resolve(
                new TestRunRequest { CorePath = core },
                new TestStoredSettings()));

        Assert.Contains("secondary xbased core", exception.Message, StringComparison.Ordinal);
        Assert.Contains("headless", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FirmwareResolve_AllowsAXBasedCoreThatAdvertisesHeadless()
    {
        TestFirmwareFiles files = CreateFirmware();
        File.WriteAllText(
            Path.Combine(Path.GetDirectoryName(files.CorePath)!, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["headless"]}""");

        TestFirmwareFiles resolved = TestFirmwareFiles.Resolve(
            new TestRunRequest { CorePath = files.CorePath },
            new TestStoredSettings());

        Assert.Equal(files.CorePath, resolved.CorePath);
    }

    [Fact]
    public void Scratch_CopiesWritableImagesAndCleansUp()
    {
        TestFirmwareFiles files = CreateFirmware();
        string scratchRoot = Path.Combine(_root, "scratch");
        string directory;
        using (TestScratch scratch = TestScratch.Create(scratchRoot, "My Game-1", files.EepromPath, files.HddPath, keep: false))
        {
            directory = scratch.Directory;
            Assert.True(File.Exists(scratch.EepromPath));
            Assert.True(File.Exists(scratch.HddPath));
            Assert.Equal([42, 43], File.ReadAllBytes(scratch.EepromPath));
            Assert.False(string.Equals(
                Path.GetFullPath(files.EepromPath),
                Path.GetFullPath(scratch.EepromPath),
                StringComparison.OrdinalIgnoreCase));
        }

        Assert.False(Directory.Exists(directory));

        using (TestScratch scratch = TestScratch.Create(scratchRoot, "kept", files.EepromPath, files.HddPath, keep: true))
        {
            directory = scratch.Directory;
        }

        Assert.True(Directory.Exists(directory));
    }

    [Fact]
    public void Scratch_LongSharedPrefixLabelsGetDistinctFolders()
    {
        TestFirmwareFiles files = CreateFirmware();
        string scratchRoot = Path.Combine(_root, "scratch-long");
        string prefix = new('a', 48);
        using TestScratch first = TestScratch.Create(
            scratchRoot,
            prefix + "-attempt-1",
            files.EepromPath,
            files.HddPath,
            keep: true);
        using TestScratch second = TestScratch.Create(
            scratchRoot,
            prefix + "-attempt-2",
            files.EepromPath,
            files.HddPath,
            keep: true);

        Assert.NotEqual(first.Directory, second.Directory, StringComparer.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(first.Directory));
        Assert.True(Directory.Exists(second.Directory));
    }

    [Fact]
    public void LaunchPlanner_MapsScenarioAndFirmwareIntoCoreSettings()
    {
        TestFirmwareFiles files = CreateFirmware();
        TestScenario scenario = TestScenario.RenderSmoke with
        {
            Renderer = "AUTO",
            SurfaceScale = 2,
            Filtering = "linear",
            PresentationFilter = "fsr",
            Audio = "wav",
        };
        using TestScratch scratch = TestScratch.Create(
            Path.Combine(_root, "scratch"),
            "halo",
            files.EepromPath,
            files.HddPath,
            keep: false);
        var media = new CoreMediaInfo { Ok = true, GameRegion = 0x00000004 };

        XemuLaunchSettings launch = TestLaunchPlanner.Build(
            new TestRunRequest(),
            new TestStoredSettings { RamMb = 128 },
            files,
            scratch,
            scenario,
            discPath: null,
            media,
            Path.Combine(_root, "shader-cache"));

        Assert.Equal(files.CorePath, launch.CorePath);
        Assert.Equal(XemuLaunchSettings.CoreFlavorXGrid, launch.CoreFlavor);
        Assert.Equal(files.McpxPath, launch.BootRomPath);
        Assert.Equal(files.BiosPath, launch.FlashRomPath);
        Assert.Equal(scratch.EepromPath, launch.EepromPath);
        Assert.Equal(scratch.HddPath, launch.HddPath);
        Assert.Equal("europe", launch.EepromRegion);
        Assert.Equal("pal_i", launch.EepromVideoStandard);
        Assert.Equal("OPENGL", launch.Renderer);
        Assert.Equal(2, launch.SurfaceScale);
        Assert.Equal("linear", launch.Filtering);
        Assert.Equal("fsr", launch.PresentationFilter);
        Assert.Equal("wav", launch.AudioBackend);
        Assert.Equal(Path.Combine(scratch.WorkDirectory, "audio.wav"), launch.AudioWavPath);
        Assert.Equal(128, launch.RamMb);
        Assert.True(launch.DisplaySinkCountersOnly);
        Assert.NotEmpty(launch.DisplaySinkName);
        Assert.Empty(launch.InputSinkName);
        Assert.False(launch.FpsOverlay);
        Assert.False(launch.DiagnosticOverlay);
        Assert.False(launch.StatsOverlay);
        Assert.Equal(scratch.WorkDirectory, launch.WorkingDirectory);
        Assert.Equal(scratch.ScreenshotDirectory, launch.ScreenshotDirectory);
        Assert.True(launch.SkipBootAnimation);
    }

    [Fact]
    public void LaunchPlanner_UsesTheXBasedFlavorForCore2ScriptedRuns()
    {
        TestFirmwareFiles files = CreateFirmware();
        File.WriteAllText(
            Path.Combine(Path.GetDirectoryName(files.CorePath)!, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["headless"]}""");
        TestScenario scenario = TestScenario.RenderSmoke with { Renderer = "AUTO" };
        using TestScratch scratch = TestScratch.Create(
            Path.Combine(_root, "scratch-core2"),
            "halo",
            files.EepromPath,
            files.HddPath,
            keep: false);

        XemuLaunchSettings launch = TestLaunchPlanner.Build(
            new TestRunRequest(),
            new TestStoredSettings(),
            files,
            scratch,
            scenario,
            discPath: null,
            media: null,
            Path.Combine(_root, "shader-cache"));

        Assert.Equal(XemuLaunchSettings.CoreFlavorXBased, launch.CoreFlavor);
        Assert.True(launch.IsXBased);
        Assert.Equal(CoreCapabilities.RendererVulkan, launch.Renderer);
        Assert.Empty(launch.Validate());
        Assert.Contains(
            XemuCoreProcess.BuildCore2Arguments(launch),
            argument => string.Equals(argument, "--data-dir", StringComparison.Ordinal));
        Assert.DoesNotContain(
            XemuCoreProcess.BuildExtraArguments(launch),
            argument => string.Equals(argument, "-config_path", StringComparison.Ordinal));
    }

    [Fact]
    public void LaunchPlanner_CreatesInputSinkWhenScenarioPressesExist()
    {
        TestFirmwareFiles files = CreateFirmware();
        TestScenario scenario = TestScenario.RenderSmoke with
        {
            Presses = [new TestPress { Button = "start", Buttons = 1u << 9, AtSeconds = 5 }],
        };
        using TestScratch scratch = TestScratch.Create(
            Path.Combine(_root, "scratch-press"),
            "halo",
            files.EepromPath,
            files.HddPath,
            keep: false);

        XemuLaunchSettings launch = TestLaunchPlanner.Build(
            new TestRunRequest(),
            new TestStoredSettings(),
            files,
            scratch,
            scenario,
            discPath: null,
            media: null,
            Path.Combine(_root, "shader-cache"));

        if (XemuInputSink.IsSupported)
        {
            Assert.NotEmpty(launch.InputSinkName);
        }
    }

    [Theory]
    [InlineData("AUTO", null, "OPENGL")]
    [InlineData("auto", null, "OPENGL")]
    [InlineData("NULL", null, "NULL")]
    [InlineData("VULKAN", null, "VULKAN")]
    [InlineData("OPENGL", null, "OPENGL")]
    public void LaunchPlanner_ResolvesRenderer(string requested, CoreCapabilities? capabilities, string expected)
    {
        Assert.Equal(expected, TestLaunchPlanner.ResolveRenderer(requested, capabilities));
    }

    [Theory]
    [InlineData("auto", 0x00000001u, "north_america", "ntsc_m")]
    [InlineData("auto", 0x00000004u, "europe", "pal_i")]
    [InlineData("auto", 0x00000002u, "japan", "ntsc_j")]
    [InlineData("auto", 0u, "auto", "auto")]
    [InlineData("japan", 0x00000001u, "japan", "ntsc_j")]
    [InlineData("bogus", 0u, "auto", "auto")]
    public void LaunchPlanner_ResolvesEepromRegionAndVideo(
        string region,
        uint mask,
        string expectedRegion,
        string expectedVideo)
    {
        string resolved = TestLaunchPlanner.ResolveRegion(region, mask);
        Assert.Equal(expectedRegion, resolved);
        Assert.Equal(expectedVideo, TestLaunchPlanner.ResolveVideoStandard("auto", resolved));
    }

    private TestFirmwareFiles CreateFirmware()
    {
        string folder = Path.Combine(_root, "fw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string core = Path.Combine(folder, "XGridCore.exe");
        string bios = Path.Combine(folder, "Complex_4627.bin");
        string mcpx = Path.Combine(folder, "mcpx_1.0.bin");
        string eeprom = Path.Combine(folder, "eeprom.bin");
        string hdd = Path.Combine(folder, "xbox_hdd.qcow2");
        File.WriteAllBytes(core, [0]);
        File.WriteAllBytes(bios, [1]);
        File.WriteAllBytes(mcpx, [2]);
        File.WriteAllBytes(eeprom, [42, 43]);
        File.WriteAllBytes(hdd, [3]);
        return new TestFirmwareFiles
        {
            CorePath = core,
            BiosPath = bios,
            McpxPath = mcpx,
            EepromPath = eeprom,
            HddPath = hdd,
        };
    }
}
