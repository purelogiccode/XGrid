using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia;
using XGrid.Frontend.Avalonia.Models;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell's own command-line switches: autostart, the fullscreen
/// spellings, the per-session settings overrides and the headless limits. An
/// unknown argument still passes through to Avalonia; a recognized switch with
/// a bad value must fail instead of silently booting something else.
/// </summary>
public sealed class LaunchArgumentsTests
{
    [Theory]
    [InlineData("-fullscreen")]
    [InlineData("--fullscreen")]
    [InlineData("-f")]
    [InlineData("-F")]
    public void Parse_RecognizesTheFullscreenSpellings(string argument)
    {
        LaunchArguments options = LaunchArguments.Parse([argument]);

        Assert.True(options.Fullscreen);
        Assert.False(options.Autostart);
        Assert.Empty(options.Remaining);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_CombinesAutostartAndFullscreen()
    {
        LaunchArguments options = LaunchArguments.Parse(["-f", "--autostart"]);

        Assert.True(options.Autostart);
        Assert.True(options.Fullscreen);
        Assert.Empty(options.Remaining);
    }

    [Fact]
    public void Parse_PassesUnknownArgumentsThrough()
    {
        LaunchArguments options = LaunchArguments.Parse(["one", "--theme", "dark", "-f"]);

        Assert.True(options.Fullscreen);
        Assert.Equal(["one", "--theme", "dark"], options.Remaining);
    }

    [Fact]
    public void Parse_IsCaseInsensitive()
    {
        LaunchArguments options = LaunchArguments.Parse(["--AUTOSTART", "--FullScreen"]);

        Assert.True(options.Autostart);
        Assert.True(options.Fullscreen);
    }

    [Fact]
    public void Parse_TreatsADiscPathAsTheLaunchRequest()
    {
        string path = Path.Combine("media", "game.iso");

        LaunchArguments options = LaunchArguments.Parse([path]);

        Assert.Equal(Path.GetFullPath(path), options.DiscPath);
        Assert.True(options.Autostart);
        Assert.Empty(options.Remaining);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_JoinsAnUnquotedDiscPathAcrossArguments()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid launch " + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "007 - Agent Under Fire (USA).chd");
            File.WriteAllBytes(path, []);
            string[] parts = path.Split(' ');
            Assert.True(parts.Length > 3);

            LaunchArguments options = LaunchArguments.Parse(["--disc", .. parts]);

            Assert.False(options.HasErrors);
            Assert.Equal(path, options.DiscPath);
            Assert.True(options.Autostart);
            Assert.Empty(options.Remaining);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parse_JoinsAnUnquotedPositionalDiscPathAcrossArguments()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid positional " + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "4x4 Evo 2 (USA).iso");
            File.WriteAllBytes(path, []);
            string[] parts = path.Split(' ');
            Assert.True(parts.Length > 3);

            LaunchArguments options = LaunchArguments.Parse(parts);

            Assert.False(options.HasErrors);
            Assert.Equal(path, options.DiscPath);
            Assert.True(options.Autostart);
            Assert.Empty(options.Remaining);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parse_JoinsAnUnquotedExistingPathAcrossArguments()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid hdd " + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "My HDD.qcow2");
            File.WriteAllBytes(path, []);
            string[] parts = path.Split(' ');

            LaunchArguments options = LaunchArguments.Parse(["--hdd", .. parts]);

            Assert.False(options.HasErrors);
            Assert.Equal(path, options.HddPath);
            Assert.Empty(options.Remaining);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parse_DoesNotJoinAcrossTheNextSwitch()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--disc", "missing", "--fullscreen"]);

        Assert.True(options.HasErrors);
        Assert.True(options.Fullscreen);
    }

    [Fact]
    public void Parse_ReadsTheLocaleOverride()
    {
        LaunchArguments options = LaunchArguments.Parse(["--locale", "pt-br"]);

        Assert.Equal("pt-br", options.Locale);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_RejectsAnUnknownLocale()
    {
        LaunchArguments options = LaunchArguments.Parse(["--locale=zz-ZZ", "--fullscreen"]);

        Assert.True(options.HasErrors);
        Assert.True(options.Fullscreen);
        Assert.Contains("Unknown locale 'zz-ZZ'", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReadsAndAppliesTheCpuClockOverride()
    {
        LaunchArguments options = LaunchArguments.Parse(["--cpu-clock=boost"]);
        Assert.False(options.HasErrors);
        Assert.Equal(XemuCpuClock.Boost, options.CpuClock);
        Assert.True(options.HasOverrides);

        var settings = new EmulatorSettings();
        options.ApplyTo(settings);
        Assert.Equal(XemuCpuClock.Boost, settings.CpuClock);
    }

    [Fact]
    public void Parse_RejectsAnUnknownCpuClock()
    {
        LaunchArguments options = LaunchArguments.Parse(["--cpu-clock", "turbo"]);
        Assert.True(options.HasErrors);
        Assert.Null(options.CpuClock);
        Assert.Contains("--cpu-clock", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReadsTheSessionOverrides()
    {
        LaunchArguments options = LaunchArguments.Parse(
        [
            "--renderer", "vulkan",
            "--scale=3",
            "--filtering", "NEAREST",
            "--filter", "scanline",
            "--aspect", "16:9",
            "--fit", "stretch",
            "--ram", "128",
            "--audio", "none",
            "--core", "core/xgrid.exe",
            "--bios", "fw/Complex_4627.bin",
            "--mcpx", "fw/mcpx_1.0.bin",
            "--eeprom", "fw/eeprom.bin",
            "--hdd", "fw/hdd.qcow2",
        ]);

        Assert.False(options.HasErrors);
        Assert.Equal(GraphicsSettings.RendererVulkan, options.Renderer);
        Assert.Equal(3, options.SurfaceScale);
        Assert.Equal(GraphicsSettings.FilterNearest, options.Filtering);
        Assert.Equal(XemuPresentationFilter.Scanline, options.PresentationFilter);
        Assert.Equal("16x9", options.AspectRatio);
        Assert.Equal("stretch", options.Fit);
        Assert.Equal(128, options.RamMb);
        Assert.Equal(AudioSettings.BackendNone, options.AudioBackend);
        Assert.Equal(Path.GetFullPath("core/xgrid.exe"), options.CorePath);
        Assert.Equal(Path.GetFullPath("fw/Complex_4627.bin"), options.BiosPath);
        Assert.Equal(Path.GetFullPath("fw/mcpx_1.0.bin"), options.McpxRomPath);
        Assert.Equal(Path.GetFullPath("fw/eeprom.bin"), options.EepromPath);
        Assert.Equal(Path.GetFullPath("fw/hdd.qcow2"), options.HddPath);
        Assert.True(options.HasOverrides);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("AUTO")]
    public void Parse_AcceptsTheAutoRenderer(string value)
    {
        LaunchArguments options = LaunchArguments.Parse(["--renderer", value]);

        Assert.False(options.HasErrors);
        Assert.Equal(GraphicsSettings.RendererAuto, options.Renderer);
    }

    [Theory]
    [InlineData("d3d11")]
    [InlineData("direct3d11")]
    [InlineData("directx")]
    public void Parse_RejectsTheRemovedDirect3D11Aliases(string value)
    {
        LaunchArguments options = LaunchArguments.Parse(["--renderer", value]);

        Assert.True(options.HasErrors);
        Assert.Contains("Unknown renderer", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReadsTheHeadlessLimits()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--seconds", "45", "--frames=1200", "--guest-frames=900",
             "--screenshot", "frame.png", "--summary", "run.json"]);

        Assert.True(options.Headless);
        Assert.Equal(45, options.Seconds);
        Assert.Equal(1200, options.Frames);
        Assert.Equal(900, options.GuestFrames);
        Assert.Equal(Path.GetFullPath("frame.png"), options.ScreenshotPath);
        Assert.Equal(Path.GetFullPath("run.json"), options.SummaryPath);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsThePressAtTime()
    {
        LaunchArguments options = LaunchArguments.Parse(["--headless", "--press-at", "15"]);

        Assert.True(options.Headless);
        Assert.Equal(15, options.PressAtSeconds);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsTimedPressesInOrder()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press", "20.5:start", "--press", "10:a"]);

        Assert.True(options.Headless);
        Assert.Equal(2, options.Presses.Count);
        Assert.Equal(10.0, options.Presses[0].Seconds);
        Assert.Equal(1u, options.Presses[0].Buttons);
        Assert.Equal(20.5, options.Presses[1].Seconds);
        Assert.Equal(1u << 9, options.Presses[1].Buttons);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_RejectsBadPressSpecs()
    {
        Assert.True(LaunchArguments.Parse(["--press", "12"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press", "12:nope"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press", "86401:a"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press", "12:a:0"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press", "12:a:60001"]).HasErrors);
    }

    [Fact]
    public void Parse_ReadsThePerPressHold()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--press", "12:a:250", "--press-frame", "1200:b:3000"]);

        Assert.True(options.Headless);
        Assert.Equal(250, Assert.Single(options.Presses).HoldMilliseconds);
        Assert.Equal(3000, Assert.Single(options.FramePresses).HoldMilliseconds);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsTriggerPresses()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--press-frame", "1200:lt", "--press-frame", "1300:rt"]);

        Assert.False(options.HasErrors);
        Assert.Equal(1u << 30, options.FramePresses[0].Buttons);
        Assert.Equal(1u << 31, options.FramePresses[1].Buttons);
    }

    [Fact]
    public void Parse_ReadsFramePressesInOrder()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press-frame", "1200:start", "--press-frame", "900:a"]);

        Assert.True(options.Headless);
        Assert.Equal(2, options.FramePresses.Count);
        Assert.Equal(900, options.FramePresses[0].Frame);
        Assert.Equal(1u, options.FramePresses[0].Buttons);
        Assert.Equal(1200, options.FramePresses[1].Frame);
        Assert.Equal(1u << 9, options.FramePresses[1].Buttons);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsCommaSeparatedPressesInOrder()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press", "20.5:start,10:a:250"]);

        Assert.True(options.Headless);
        Assert.Equal(2, options.Presses.Count);
        Assert.Equal(10.0, options.Presses[0].Seconds);
        Assert.Equal(1u, options.Presses[0].Buttons);
        Assert.Equal(250, options.Presses[0].HoldMilliseconds);
        Assert.Equal(20.5, options.Presses[1].Seconds);
        Assert.Equal(1u << 9, options.Presses[1].Buttons);
        Assert.Equal(0, options.Presses[1].HoldMilliseconds);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsCommaSeparatedFramePressesInOrder()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press-frame", "1200:start,900:a:300,14000:lt"]);

        Assert.True(options.Headless);
        Assert.Equal(3, options.FramePresses.Count);
        Assert.Equal(900, options.FramePresses[0].Frame);
        Assert.Equal(1u, options.FramePresses[0].Buttons);
        Assert.Equal(300, options.FramePresses[0].HoldMilliseconds);
        Assert.Equal(1200, options.FramePresses[1].Frame);
        Assert.Equal(1u << 9, options.FramePresses[1].Buttons);
        Assert.Equal(0, options.FramePresses[1].HoldMilliseconds);
        Assert.Equal(14000, options.FramePresses[2].Frame);
        Assert.Equal(1u << 30, options.FramePresses[2].Buttons);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_ReadsMultipleFramePressesOnOneFrame()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press-frame", "14000:start,14000:a"]);

        Assert.False(options.HasErrors);
        Assert.Equal(2, options.FramePresses.Count);
        Assert.Equal(14000, options.FramePresses[0].Frame);
        Assert.Equal(1u << 9, options.FramePresses[0].Buttons);
        Assert.Equal(14000, options.FramePresses[1].Frame);
        Assert.Equal(1u, options.FramePresses[1].Buttons);
    }

    [Fact]
    public void Parse_RejectsBadCommaSeparatedPressSpecs()
    {
        Assert.True(LaunchArguments.Parse(["--press", ","]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press", "12:a,10:nope"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-frame", ","]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-frame", "900:a,1200:nope"]).HasErrors);
        Assert.False(LaunchArguments.Parse(["--press-frame", "900:a,,1200:b"]).HasErrors);
    }

    [Fact]
    public void Parse_RejectsBadFramePressSpecs()
    {
        Assert.True(LaunchArguments.Parse(["--press-frame", "1200"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-frame", "0:a"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-frame", "1200:nope"]).HasErrors);
    }

    [Fact]
    public void Parse_ReadsThePressHold()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press-frame", "1200:a", "--press-hold-ms", "80"]);

        Assert.True(options.Headless);
        Assert.Equal(80, options.PressHoldMilliseconds);
        Assert.False(options.HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-hold-ms", "0"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-hold-ms", "2001"]).HasErrors);
    }

    [Fact]
    public void Parse_ReadsThePressPad()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--press-frame", "1200:a", "--press-pad", "1"]);

        Assert.True(options.Headless);
        Assert.Equal(1, options.PressPad);
        Assert.False(options.HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-pad", "4"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--press-pad", "-1"]).HasErrors);
    }

    [Fact]
    public void Parse_ReadsTheGdbOptions()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--gdb", "--gdb-port", "2345", "--gdb-wait", "--gdb-remote"]);

        Assert.True(options.Headless);
        Assert.True(options.GdbEnabled);
        Assert.Equal(2345, options.GdbPort);
        Assert.True(options.GdbWait);
        Assert.True(options.GdbRemote);
        Assert.False(options.HasErrors);

        LaunchArguments implied = LaunchArguments.Parse(["--gdb-port", "2347"]);
        Assert.True(implied.Headless);
        Assert.True(implied.GdbEnabled);
        Assert.Equal(2347, implied.GdbPort);
    }

    [Fact]
    public void Parse_BenchmarkImpliesHeadlessAndDefaultsToAFixedFrameCount()
    {
        LaunchArguments options = LaunchArguments.Parse(["--benchmark"]);

        Assert.True(options.Benchmark);
        Assert.True(options.Headless);
        Assert.Equal(LaunchArguments.DefaultBenchmarkFrames, options.Frames);
        Assert.Null(options.Seconds);
    }

    [Fact]
    public void Parse_BenchmarkHonorsAnExplicitLimit()
    {
        LaunchArguments seconds = LaunchArguments.Parse(["--benchmark", "--seconds", "30"]);
        LaunchArguments frames = LaunchArguments.Parse(["--benchmark", "--frames", "120"]);
        LaunchArguments guestFrames = LaunchArguments.Parse(["--benchmark", "--guest-frames", "900"]);

        Assert.Equal(30, seconds.Seconds);
        Assert.Null(seconds.Frames);
        Assert.Equal(120, frames.Frames);
        Assert.Null(frames.Seconds);
        Assert.Equal(900, guestFrames.GuestFrames);
        Assert.Null(guestFrames.Frames);
    }

    [Fact]
    public void Usage_DocumentsTheBenchmarkSwitch()
    {
        Assert.Contains("--benchmark", LaunchArguments.Usage, StringComparison.Ordinal);
        Assert.Contains("--press-at", LaunchArguments.Usage, StringComparison.Ordinal);
        Assert.Contains("--press", LaunchArguments.Usage, StringComparison.Ordinal);
        Assert.Contains("--press-frame", LaunchArguments.Usage, StringComparison.Ordinal);
        Assert.Contains("--gdb", LaunchArguments.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_StopsAtTheEndOfOptionsMarker()
    {
        LaunchArguments options = LaunchArguments.Parse(["--headless", "--", "--not-a-disc.iso", "-f"]);

        Assert.True(options.Headless);
        Assert.Null(options.DiscPath);
        Assert.False(options.Fullscreen);
        Assert.Equal(["--not-a-disc.iso", "-f"], options.Remaining);
    }

    [Theory]
    [InlineData("--renderer", "metal")]
    [InlineData("--scale", "0")]
    [InlineData("--scale", "9")]
    [InlineData("--filtering", "anisotropic")]
    [InlineData("--filter", "sharpen")]
    [InlineData("--aspect", "21x9")]
    [InlineData("--fit", "crop")]
    [InlineData("--ram", "512")]
    [InlineData("--audio", "pulse")]
    [InlineData("--seconds", "0")]
    [InlineData("--frames", "0")]
    [InlineData("--guest-frames", "0")]
    [InlineData("--press-at", "0")]
    [InlineData("--gdb-port", "0")]
    [InlineData("--gdb-port", "65536")]
    public void Parse_RejectsABadValue(string name, string value)
    {
        LaunchArguments options = LaunchArguments.Parse([name, value]);

        Assert.True(options.HasErrors);
        Assert.NotEmpty(options.Errors);
    }

    [Fact]
    public void Parse_RejectsAMissingValue()
    {
        LaunchArguments options = LaunchArguments.Parse(["--renderer"]);

        Assert.True(options.HasErrors);
        Assert.Contains("--renderer", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_DoesNotConsumeTheNextSwitchAsAMissingValue()
    {
        LaunchArguments options = LaunchArguments.Parse(["--renderer", "--autostart"]);

        Assert.True(options.HasErrors);
        Assert.Contains("--renderer", options.Errors[0], StringComparison.Ordinal);
        Assert.True(options.Autostart);
    }

    [Fact]
    public void Parse_ReadsTheAudioDevice()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--audio-device", "{c847f520-6c79-4ae1-ab1e-b9cc32469df8}"]);

        Assert.False(options.HasErrors);
        Assert.Equal("{c847f520-6c79-4ae1-ab1e-b9cc32469df8}", options.AudioDevice);
        Assert.True(options.HasOverrides);
    }

    [Fact]
    public void Parse_RejectsAnAudioDeviceWithAComma()
    {
        LaunchArguments options = LaunchArguments.Parse(["--audio-device", "sink,other"]);

        Assert.True(options.HasErrors);
        Assert.Contains("comma", options.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_AcceptsInlineValues()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--renderer=null", "--scale=2", "--filter=crt", "--ram=128", "--audio=wav"]);

        Assert.False(options.HasErrors);
        Assert.Equal(GraphicsSettings.RendererNull, options.Renderer);
        Assert.Equal(2, options.SurfaceScale);
        Assert.Equal(XemuPresentationFilter.Crt, options.PresentationFilter);
        Assert.Equal(128, options.RamMb);
        Assert.Equal(AudioSettings.BackendWav, options.AudioBackend);
    }

    [Fact]
    public void Parse_AcceptsTheExperimental256MbValue()
    {
        LaunchArguments options = LaunchArguments.Parse(["--ram", "256"]);

        Assert.False(options.HasErrors);
        Assert.Equal(256, options.RamMb);
    }

    [Theory]
    [InlineData(XemuPresentationFilter.SharpBilinear)]
    [InlineData(XemuPresentationFilter.CrtCurved)]
    [InlineData(XemuPresentationFilter.Bicubic)]
    [InlineData(XemuPresentationFilter.Lanczos)]
    [InlineData(XemuPresentationFilter.Scale2x)]
    [InlineData(XemuPresentationFilter.CrtSlot)]
    [InlineData(XemuPresentationFilter.CrtShadow)]
    [InlineData(XemuPresentationFilter.Cas)]
    [InlineData(XemuPresentationFilter.Fsr)]
    public void Parse_AcceptsTheGpuOnlyPresentationFilters(string key)
    {
        LaunchArguments options = LaunchArguments.Parse(["--filter=" + key]);

        Assert.False(options.HasErrors);
        Assert.Equal(key, options.PresentationFilter);
    }

    [Fact]
    public void Parse_RejectsAnEmptyInlineValue()
    {
        LaunchArguments options = LaunchArguments.Parse(["--renderer="]);

        Assert.True(options.HasErrors);
        Assert.Contains("--renderer", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RejectsOutOfRangeLimits()
    {
        Assert.True(LaunchArguments.Parse(["--seconds", "86401"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--frames", "100000001"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--guest-frames", "100000001"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--headless", "--press-at", "86401"]).HasErrors);
    }

    [Fact]
    public void Parse_ReadsTheDataDirectory()
    {
        LaunchArguments options = LaunchArguments.Parse(["--data-dir", "portable-data"]);

        Assert.Equal(Path.GetFullPath("portable-data"), options.DataDirectory);
        Assert.False(options.HasErrors);
    }

    [Fact]
    public void Parse_RejectsTwoDiscs()
    {
        LaunchArguments options = LaunchArguments.Parse(["one.iso", "--disc", "two.chd"]);

        Assert.True(options.HasErrors);
        Assert.Contains("Only one disc", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RejectsAnUnsupportedDiscExtension()
    {
        LaunchArguments options = LaunchArguments.Parse(["game.txt"]);

        Assert.False(options.HasErrors);
        Assert.Null(options.DiscPath);
        Assert.Equal(["game.txt"], options.Remaining);

        LaunchArguments switched = LaunchArguments.Parse(["--disc", "game.txt"]);

        Assert.True(switched.HasErrors);
    }

    [Fact]
    public void Parse_AcceptsAChihiroNetbootImage()
    {
        LaunchArguments options = LaunchArguments.Parse(["game.bin"]);

        Assert.False(options.HasErrors);
        Assert.NotNull(options.DiscPath);
        Assert.EndsWith("game.bin", options.DiscPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(options.Autostart);
    }

    [Fact]
    public void Parse_RejectsALooseXbe()
    {
        LaunchArguments options = LaunchArguments.Parse(["--disc", "default.xbe"]);

        Assert.True(options.HasErrors);
        Assert.Contains("not bootable", options.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_AcceptsAnExtractedGameFolderAndItsDefaultXbe()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "xgrid folder launch " + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "Halo Folder");
        Directory.CreateDirectory(folder);
        try
        {
            string xbe = Path.Combine(folder, "default.xbe");
            File.WriteAllBytes(xbe, [0]);
            string other = Path.Combine(folder, "other.xbe");
            File.WriteAllBytes(other, [0]);

            LaunchArguments folderOption = LaunchArguments.Parse(["--disc", folder]);
            Assert.False(folderOption.HasErrors);
            Assert.Equal(folder, folderOption.DiscPath);
            Assert.True(folderOption.Autostart);

            LaunchArguments xbeOption = LaunchArguments.Parse(["--disc", xbe]);
            Assert.False(xbeOption.HasErrors);
            Assert.Equal(folder, xbeOption.DiscPath);

            LaunchArguments positional = LaunchArguments.Parse([folder]);
            Assert.False(positional.HasErrors);
            Assert.Equal(folder, positional.DiscPath);
            Assert.True(positional.Autostart);

            LaunchArguments loose = LaunchArguments.Parse(["--disc", other]);
            Assert.True(loose.HasErrors);
            Assert.Contains("not bootable", loose.Errors[0], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ApplyTo_WritesOnlyTheGivenOverrides()
    {
        var settings = new EmulatorSettings
        {
            BiosPath = "old-bios.bin",
            RamMb = 64,
            Filter = XemuPresentationFilter.Nearest,
        };
        settings.Graphics.Renderer = GraphicsSettings.RendererOpenGl;
        settings.Graphics.SurfaceScale = 1;

        LaunchArguments options = LaunchArguments.Parse(
            ["--renderer", "null", "--scale", "4", "--ram", "128", "--filter", "crt"]);
        options.ApplyTo(settings);

        Assert.Equal(GraphicsSettings.RendererNull, settings.Graphics.Renderer);
        Assert.Equal(4, settings.Graphics.SurfaceScale);
        Assert.Equal(128, settings.RamMb);
        Assert.Equal(XemuPresentationFilter.Crt, settings.Filter);
        Assert.Equal("old-bios.bin", settings.BiosPath);
    }

    [Fact]
    public void ApplyTo_MapsTheCoreSwitchToTheExplicitSelection()
    {
        var settings = new EmulatorSettings
        {
            CoreSelection = EmulatorSettings.CoreSelectionPrimary,
        };

        LaunchArguments.Parse(["--core", "core/custom/XGridCore2.exe"]).ApplyTo(settings);

        Assert.Equal(Path.GetFullPath("core/custom/XGridCore2.exe"), settings.XemuCorePath);
        Assert.Equal(EmulatorSettings.CoreSelectionExplicit, settings.CoreSelection);
    }

    [Fact]
    public void ApplyTo_MapsTheFullscreenSwitchToTheCoreWindow()
    {
        var settings = new EmulatorSettings();
        settings.Graphics.FullscreenOnStartup = false;

        LaunchArguments.Parse(["-f", "--autostart"]).ApplyTo(settings);

        Assert.True(settings.Graphics.FullscreenOnStartup);
    }

    [Fact]
    public void ApplyTo_LeavesTheCoreWindowModeAloneWithoutTheSwitch()
    {
        var settings = new EmulatorSettings();
        settings.Graphics.FullscreenOnStartup = false;

        LaunchArguments.Parse(["--autostart"]).ApplyTo(settings);

        Assert.False(settings.Graphics.FullscreenOnStartup);
    }

    [Fact]
    public void Parse_HeadlessControlsSelectHeadlessMode()
    {
        Assert.True(LaunchArguments.Parse(["--seconds", "10"]).Headless);
        Assert.True(LaunchArguments.Parse(["--frames", "1"]).Headless);
        Assert.True(LaunchArguments.Parse(["--guest-frames", "1"]).Headless);
        Assert.True(LaunchArguments.Parse(["--screenshot", "frame.png"]).Headless);
        Assert.True(LaunchArguments.Parse(["--screenshot", "frame.png", "--screenshot-at", "1200"]).Headless);
        Assert.True(LaunchArguments.Parse(["--screenshot", "frame.png", "--screenshot-frame", "1200"]).Headless);
        Assert.True(LaunchArguments.Parse(["--summary", "run.json"]).Headless);
    }

    [Fact]
    public void Parse_SortsAndDeduplicatesScreenshotFrames()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-at", "1800,1200,1800"]);

        Assert.False(options.HasErrors);
        Assert.Equal(2, options.ScreenshotAtSeconds.Count);
        Assert.Equal(1200, options.ScreenshotAtSeconds[0]);
        Assert.Equal(1800, options.ScreenshotAtSeconds[1]);
    }

    [Fact]
    public void Parse_SortsAndDeduplicatesScreenshotGuestFrames()
    {
        LaunchArguments options = LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-frame", "1800,1200,1800"]);

        Assert.False(options.HasErrors);
        Assert.Equal(2, options.ScreenshotAtFrames.Count);
        Assert.Equal(1200, options.ScreenshotAtFrames[0]);
        Assert.Equal(1800, options.ScreenshotAtFrames[1]);
    }

    [Fact]
    public void Parse_ScreenshotFramesNeedABasePath()
    {
        Assert.True(LaunchArguments.Parse(["--screenshot-at", "1200"]).HasErrors);
        Assert.True(LaunchArguments.Parse(["--screenshot-frame", "1200"]).HasErrors);
    }

    [Fact]
    public void Parse_RejectsInvalidScreenshotFrames()
    {
        Assert.True(LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-at", "0"]).HasErrors);
        Assert.True(LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-at", "1200,nope"]).HasErrors);
        Assert.True(LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-frame", "0"]).HasErrors);
        Assert.True(LaunchArguments.Parse(
            ["--screenshot", "frame.png", "--screenshot-frame", "1200,nope"]).HasErrors);
    }

    [Fact]
    public void Parse_RecognizesHelpAndVersion()
    {
        Assert.True(LaunchArguments.Parse(["--help"]).Help);
        Assert.True(LaunchArguments.Parse(["-h"]).Help);
        Assert.True(LaunchArguments.Parse(["-?"]).Help);
        Assert.True(LaunchArguments.Parse(["--version"]).Version);
        Assert.Contains("--headless", LaunchArguments.Usage, StringComparison.Ordinal);
    }
}
