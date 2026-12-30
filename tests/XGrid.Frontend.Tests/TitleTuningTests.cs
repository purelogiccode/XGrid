using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Input;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the expanded per-title delta: legacy migration, field inheritance,
/// validation, input profiles and the live input display.
/// </summary>
public sealed class TitleTuningTests
{
    private const string HaloKey = "title:4D530002";

    [Fact]
    public void OldFourFieldJson_MigratesIntoTheGraphicsDelta()
    {
        const string json = """
            {
              "TitleOverrides": {
                "title:4D530002": {
                  "RamMb": 128,
                  "Renderer": "VULKAN",
                  "Filtering": "nearest",
                  "Filter": "crt"
                }
              }
            }
            """;

        EmulatorSettings? settings = JsonSerializer.Deserialize<EmulatorSettings>(json);

        Assert.NotNull(settings);
        settings.Normalize();
        TitleOverride row = settings.TitleOverrides[HaloKey];
        Assert.Equal(128, row.RamMb);
        Assert.Equal("crt", row.Filter);
        Assert.NotNull(row.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, row.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, row.Graphics.Filtering);
        Assert.Null(row.Renderer);
        Assert.Null(row.Filtering);
    }

    [Fact]
    public void ExpandedJsonRoundTripsThroughTheSettingsStore()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-tuning-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(directory);
            var settings = new EmulatorSettings();
            settings.TitleOverrides[HaloKey] = new TitleOverride
            {
                RamMb = 128,
                Filter = "crt",
                Graphics = new TitleGraphicsOverride
                {
                    Renderer = GraphicsSettings.RendererVulkan,
                    SurfaceScale = 4,
                    VSync = true,
                },
                Input = new InputSettings { LeftDeadZonePercent = 42, SwapSticks = true },
            };

            store.Save(settings);
            EmulatorSettings loaded = store.Load();

            TitleOverride row = loaded.TitleOverrides[HaloKey];
            Assert.Equal(128, row.RamMb);
            Assert.Equal("crt", row.Filter);
            Assert.NotNull(row.Graphics);
            Assert.Equal(GraphicsSettings.RendererVulkan, row.Graphics.Renderer);
            Assert.Equal(4, row.Graphics.SurfaceScale);
            Assert.True(row.Graphics.VSync);
            Assert.NotNull(row.Input);
            Assert.Equal(42, row.Input.LeftDeadZonePercent);
            Assert.True(row.Input.SwapSticks);
            Assert.Null(row.Renderer);
            Assert.Null(row.Filtering);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void CpuClockOverride_RoundTripsThroughTheEditorAndDescription()
    {
        var global = new EmulatorSettings { CpuClock = XemuCpuClock.Off };
        var title = new TitleOverride { CpuClock = XemuCpuClock.Boost };
        var editor = new TitleGraphicsEditor(title, global, ["OPENGL", "VULKAN", "NULL"]);

        TitleFieldRow clock = Assert.IsType<TitleFieldRow>(editor.Find("cpu-clock"));
        Assert.True(clock.IsVisible);
        Assert.Equal(XemuCpuClock.Boost, clock.SelectedOption.Key);
        Assert.True(clock.IsOverridden);

        clock.SelectedOption = clock.Options.First(option => string.Equals(option.Key, XemuCpuClock.Stock, StringComparison.Ordinal));
        Assert.Equal(XemuCpuClock.Stock, title.CpuClock);
        Assert.Contains("CPU clock: Stock Xbox (733 MHz) (title)",
            TitleOverrideDescription.DescribeEffective(title, global), StringComparison.Ordinal);
        Assert.Contains("CPU clock: Stock Xbox (733 MHz) (global Off (uncapped))",
            TitleOverrideDescription.DescribeChanges(title, global), StringComparison.Ordinal);
        Assert.Contains("CPU clock: Stock Xbox (733 MHz)",
            TitleOverrideDescription.DescribeDelta(title), StringComparison.Ordinal);

        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "cpu-clock.iso");
        global.TitleOverrides[image] = title;
        Assert.Equal(XemuCpuClock.Stock, global.WithTitleOverride(image).CpuClock);
        Assert.Equal(XemuCpuClock.Off, global.CpuClock);

        var invalid = new TitleOverride { CpuClock = "turbo" };
        invalid.Normalize();
        Assert.Null(invalid.CpuClock);
        Assert.True(invalid.IsEmpty || invalid.CpuClock is null);
    }

    [Fact]
    public void ExpandedGraphicsWinOverTheLegacyShortcuts()
    {
        const string json = """
            {
              "TitleOverrides": {
                "title:4D530002": {
                  "Renderer": "OPENGL",
                  "Filtering": "linear",
                  "Graphics": {
                    "Renderer": "VULKAN",
                    "Filtering": "nearest"
                  }
                }
              }
            }
            """;

        EmulatorSettings? settings = JsonSerializer.Deserialize<EmulatorSettings>(json);

        Assert.NotNull(settings);
        settings.Normalize();
        TitleOverride row = settings.TitleOverrides[HaloKey];
        Assert.NotNull(row.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, row.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, row.Graphics.Filtering);
    }

    [Fact]
    public void CloneCopiesTheExpandedGraphicsAndInputIndependently()
    {
        var row = new TitleOverride
        {
            CpuClock = XemuCpuClock.Stock,
            Graphics = new TitleGraphicsOverride { SurfaceScale = 4, VSync = true },
            Input = new InputSettings { LeftDeadZonePercent = 40, SwapSticks = true },
        };

        TitleOverride clone = row.Clone();
        clone.CpuClock = XemuCpuClock.Boost;
        clone.Graphics!.SurfaceScale = 8;
        clone.Graphics.VSync = false;
        clone.Input!.LeftDeadZonePercent = 10;
        clone.Input.SwapSticks = false;

        Assert.Equal(XemuCpuClock.Stock, row.CpuClock);
        Assert.Equal(4, row.Graphics.SurfaceScale);
        Assert.True(row.Graphics.VSync);
        Assert.Equal(40, row.Input.LeftDeadZonePercent);
        Assert.True(row.Input.SwapSticks);
    }

    [Fact]
    public void ExpandedGraphicsAndInputApplyOnlyToTheEffectiveCopy()
    {
        var settings = new EmulatorSettings();
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "tuned.iso");
        settings.TitleOverrides[image] = new TitleOverride
        {
            RamMb = 128,
            Graphics = new TitleGraphicsOverride
            {
                Renderer = GraphicsSettings.RendererVulkan,
                Filtering = GraphicsSettings.FilterNearest,
                SurfaceScale = 4,
                Brightness = 15,
                VSync = true,
                Hdr = true,
                AspectRatio = "4x3",
                StartupSize = "1920x1080",
                AvPack = "vga",
            },
            Input = new InputSettings
            {
                LeftDeadZonePercent = 40,
                TriggerThresholdPercent = 30,
                InvertLeftY = true,
                PlayerGamepads = [3, -1, 0, 1],
            },
        };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(128, effective.RamMb);
        Assert.Equal(GraphicsSettings.RendererVulkan, effective.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, effective.Graphics.Filtering);
        Assert.Equal(4, effective.Graphics.SurfaceScale);
        Assert.Equal(15, effective.Graphics.Brightness);
        Assert.True(effective.Graphics.VSync);
        Assert.True(effective.Graphics.Hdr);
        Assert.Equal("4x3", effective.Graphics.AspectRatio);
        Assert.Equal("1920x1080", effective.Graphics.StartupSize);
        Assert.Equal("vga", effective.Graphics.AvPack);
        Assert.Equal(40, effective.Input.LeftDeadZonePercent);
        Assert.Equal(30, effective.Input.TriggerThresholdPercent);
        Assert.True(effective.Input.InvertLeftY);
        Assert.Equal([3, -1, 0, 1], effective.Input.PlayerGamepads);

        // The persisted global settings and the stored row are untouched.
        Assert.Equal(GraphicsSettings.RendererOpenGl, settings.Graphics.Renderer);
        Assert.Equal(1, settings.Graphics.SurfaceScale);
        Assert.False(settings.Graphics.VSync);
        Assert.Equal(GamepadMappingOptions.DefaultLeftDeadZonePercent, settings.Input.LeftDeadZonePercent);
        InputSettings storedInput = Assert.IsType<InputSettings>(settings.TitleOverrides[image].Input);
        Assert.Equal(40, storedInput.LeftDeadZonePercent);
        effective.Input.LeftDeadZonePercent = 60;
        Assert.Equal(40, storedInput.LeftDeadZonePercent);
    }

    [Fact]
    public void InvalidExpandedValuesFallBackOrClamp()
    {
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                Renderer = "D3D12",
                Filtering = "trilinear",
                HdrFormat = "dolby",
                HdrToneMap = "hable",
                SurfaceScale = 99,
                Brightness = -500,
                Contrast = 500,
                Saturation = -101,
                Gamma = 10,
                Overscan = -99,
                CropLeft = 100,
                CropBottom = -1,
                Anisotropy = 3,
                Downsample = 3,
                StartupSize = "800x600",
                FrameRateLimit = 33,
                AspectRatio = "21x9",
                Fit = "zoom",
                AvPack = "component",
                PresentMode = "bogus",
            },
        };

        title.Normalize();

        Assert.NotNull(title.Graphics);
        Assert.Null(title.Graphics.Renderer);
        Assert.Null(title.Graphics.Filtering);
        Assert.Null(title.Graphics.HdrFormat);
        Assert.Null(title.Graphics.HdrToneMap);
        Assert.Null(title.Graphics.StartupSize);
        Assert.Null(title.Graphics.FrameRateLimit);
        Assert.Null(title.Graphics.AspectRatio);
        Assert.Null(title.Graphics.Fit);
        Assert.Null(title.Graphics.AvPack);
        Assert.Null(title.Graphics.PresentMode);
        Assert.Equal(8, title.Graphics.SurfaceScale);
        Assert.Equal(-100, title.Graphics.Brightness);
        Assert.Equal(100, title.Graphics.Contrast);
        Assert.Equal(-100, title.Graphics.Saturation);
        Assert.Equal(GraphicsSettings.GammaMin, title.Graphics.Gamma);
        Assert.Equal(GraphicsSettings.OverscanMin, title.Graphics.Overscan);
        Assert.Equal(GraphicsSettings.CropHorizontalMax, title.Graphics.CropLeft);
        Assert.Equal(0, title.Graphics.CropBottom);
        Assert.Null(title.Graphics.Anisotropy);
        Assert.Null(title.Graphics.Downsample);
    }

    [Fact]
    public void TitleOverride_AcceptsTheAutoFrameRateLimit()
    {
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                FrameRateLimit = GraphicsSettings.FrameRateLimitAuto,
            },
        };

        title.Normalize();

        Assert.NotNull(title.Graphics);
        Assert.Equal(GraphicsSettings.FrameRateLimitAuto, title.Graphics.FrameRateLimit);

        var settings = new EmulatorSettings();
        settings.Graphics.FrameRateLimit = 0;
        Assert.Contains(
            "Frame-rate limit: Auto (display refresh)",
            TitleOverrideDescription.DescribeChanges(title, settings),
            StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyShortcutsStillDescribeThemselvesBeforeMigration()
    {
        var title = new TitleOverride
        {
            Renderer = GraphicsSettings.RendererVulkan,
            Filtering = GraphicsSettings.FilterNearest,
        };

        Assert.False(title.IsEmpty);
        Assert.Equal("Vulkan, nearest texture filtering", title.Describe());

        title.Normalize();

        Assert.Null(title.Renderer);
        Assert.Null(title.Filtering);
        Assert.NotNull(title.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, title.Graphics.Renderer);
    }

    [Fact]
    public void DescriptionExplainsChangesAndEffectiveValues()
    {
        var global = new EmulatorSettings();
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                Renderer = GraphicsSettings.RendererVulkan,
                SurfaceScale = 4,
            },
        };

        string changes = TitleOverrideDescription.DescribeChanges(title, global);
        Assert.Contains("Renderer: Vulkan (global OpenGL)", changes, StringComparison.Ordinal);
        Assert.Contains("Surface scale: 4x (global 1x)", changes, StringComparison.Ordinal);

        string effective = TitleOverrideDescription.DescribeEffective(title, global);
        Assert.Contains("Renderer: Vulkan (title)", effective, StringComparison.Ordinal);
        Assert.Contains("Surface scale: 4x (title)", effective, StringComparison.Ordinal);
        Assert.Contains("Texture filtering: Linear", effective, StringComparison.Ordinal);
        Assert.Contains("Input profile: Global profile", effective, StringComparison.Ordinal);

        string inherited = TitleOverrideDescription.DescribeChanges(new TitleOverride(), global);
        Assert.Equal(
            "This title inherits every tunable setting from the global configuration.",
            inherited);
    }

    [Fact]
    public void GraphicsEditorInheritsOverridesAndResets()
    {
        var title = new TitleOverride();
        var global = new EmulatorSettings();
        var editor = new TitleGraphicsEditor(title, global, ["OPENGL", "VULKAN", "NULL"]);

        TitleFieldRow renderer = Assert.IsType<TitleFieldRow>(editor.Find("renderer"));
        Assert.Equal(string.Empty, renderer.SelectedOption.Key);
        Assert.False(renderer.IsOverridden);

        renderer.SelectedOption = renderer.Options.Single(option => string.Equals(option.Key, GraphicsSettings.RendererVulkan, StringComparison.Ordinal));
        Assert.NotNull(title.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, title.Graphics.Renderer);
        Assert.True(renderer.IsOverridden);

        renderer.Reset();
        Assert.Null(title.Graphics);
        Assert.False(renderer.IsOverridden);

        TitleFieldRow scale = Assert.IsType<TitleFieldRow>(editor.Find("surface-scale"));
        scale.Text = "4";
        Assert.Equal(4, title.Graphics!.SurfaceScale);
        scale.Text = string.Empty;
        Assert.Null(title.Graphics);

        TitleFieldRow ram = Assert.IsType<TitleFieldRow>(editor.Find("ram"));
        ram.SelectedOption = ram.Options.Single(option => string.Equals(option.Key, "128", StringComparison.Ordinal));
        Assert.Equal(128, title.RamMb);
        editor.ResetAll();
        Assert.True(title.IsEmpty);
    }

    [Fact]
    public void PerTitleShaderPresetCanDisableGlobalPresetAndClearParameters()
    {
        var global = new EmulatorSettings();
        global.Graphics.ShaderPreset = "crt/crt-lottes.slangp";
        global.Graphics.ShaderPresetParams = "hardScan=-8";
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "preset-off.iso");
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                ShaderPreset = "   ",
                ShaderPresetParams = "  ",
            },
        };

        title.Normalize();

        Assert.NotNull(title.Graphics);
        Assert.Equal(string.Empty, title.Graphics.ShaderPreset);
        Assert.Equal(string.Empty, title.Graphics.ShaderPresetParams);
        Assert.False(title.Graphics.IsEmpty);
        global.TitleOverrides[image] = title;
        EmulatorSettings effective = global.WithTitleOverride(image);
        Assert.Equal(string.Empty, effective.Graphics.ShaderPreset);
        Assert.Equal(string.Empty, effective.Graphics.ShaderPresetParams);

        string changes = TitleOverrideDescription.DescribeChanges(title, global);
        Assert.Contains("Shader preset: Off (global crt/crt-lottes.slangp)", changes, StringComparison.Ordinal);
        Assert.Contains(
            "Shader preset parameters: Preset defaults (global hardScan=-8)",
            changes,
            StringComparison.Ordinal);
        string effectiveText = TitleOverrideDescription.DescribeEffective(title, global);
        Assert.Contains("Shader preset: Off (title)", effectiveText, StringComparison.Ordinal);
        Assert.Contains("Shader preset parameters: Preset defaults (title)", effectiveText, StringComparison.Ordinal);
        string delta = TitleOverrideDescription.DescribeDelta(title);
        Assert.Contains("Shader preset: Off", delta, StringComparison.Ordinal);
        Assert.Contains("Shader preset parameters: Preset defaults", delta, StringComparison.Ordinal);

        var inherited = new TitleGraphicsOverride();
        inherited.Normalize();
        Assert.Null(inherited.ShaderPreset);
        Assert.Null(inherited.ShaderPresetParams);
        var target = new GraphicsSettings
        {
            ShaderPreset = "crt/crt-geom.slangp",
            ShaderPresetParams = "CRTgamma=2.4",
        };
        inherited.ApplyTo(target);
        Assert.Equal("crt/crt-geom.slangp", target.ShaderPreset);
        Assert.Equal("CRTgamma=2.4", target.ShaderPresetParams);
    }

    [Fact]
    public void ShaderPresetOnlyOverrideCountsAsCustomGraphics()
    {
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                ShaderPreset = "crt/crt-lottes.slangp",
            },
        };
        var parametersOnly = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                ShaderPresetParams = string.Empty,
            },
        };

        title.Normalize();
        parametersOnly.Normalize();

        Assert.Equal("custom graphics", title.Describe());
        Assert.Equal("custom graphics", parametersOnly.Describe());
    }

    [Fact]
    public void ShaderPresetRowsExposeExplicitOffAndDefaultsOverrides()
    {
        var title = new TitleOverride();
        var global = new EmulatorSettings();
        global.Graphics.ShaderPreset = "crt/crt-lottes.slangp";
        global.Graphics.ShaderPresetParams = "hardScan=-8";
        var editor = new TitleGraphicsEditor(title, global, ["VULKAN"]);

        TitleFieldRow preset = Assert.IsType<TitleFieldRow>(editor.Find("shader-preset"));
        Assert.True(preset.SupportsExplicitOff);
        Assert.Equal("Off", preset.OffLabel);
        Assert.Equal("Inherit (crt/crt-lottes.slangp)", preset.InheritLabel);
        Assert.False(preset.IsOff);
        Assert.False(preset.IsOverridden);

        preset.IsOff = true;
        Assert.True(preset.IsOff);
        Assert.True(preset.IsOverridden);
        Assert.Equal("Off", preset.TextPlaceholder);
        Assert.Equal(string.Empty, title.Graphics!.ShaderPreset);

        preset.Text = "crt/crt-geom.slangp";
        Assert.False(preset.IsOff);
        Assert.Equal("crt/crt-geom.slangp", title.Graphics.ShaderPreset);
        Assert.Equal("Inherit (crt/crt-lottes.slangp)", preset.TextPlaceholder);

        preset.IsOff = true;
        preset.Reset();
        Assert.False(preset.IsOff);
        Assert.False(preset.IsOverridden);
        Assert.Null(title.Graphics?.ShaderPreset);

        TitleFieldRow parameters = Assert.IsType<TitleFieldRow>(editor.Find("shader-preset-params"));
        Assert.True(parameters.SupportsExplicitOff);
        Assert.Equal("Defaults", parameters.OffLabel);
        parameters.IsOff = true;
        Assert.True(parameters.IsOff);
        Assert.Equal("Defaults", parameters.TextPlaceholder);
        Assert.Equal(string.Empty, title.Graphics!.ShaderPresetParams);
        parameters.IsOff = false;
        Assert.False(parameters.IsOff);
        Assert.Null(title.Graphics?.ShaderPresetParams);
    }

    [Fact]
    public void InputProfileSwitchAppliesAndClearsTheTitleProfile()
    {
        var title = new TitleOverride();
        var global = new InputSettings { LeftDeadZonePercent = 10 };
        var editor = new TitleInputEditorViewModel(title, global);

        Assert.False(editor.UseProfile);
        editor.ApplyTo(title);
        Assert.Null(title.Input);

        editor.UseProfile = true;
        editor.LeftDeadZone = 44;
        editor.TriggerThreshold = 33;
        editor.InvertRightY = true;
        editor.SwapFaceButtons = true;
        editor.LeftStickSquare = true;
        editor.SelectedMouseStick = editor.MouseStickOptions.Single(option =>
            string.Equals(option.Key, "right", StringComparison.Ordinal));
        editor.MouseSensitivity = 175;
        editor.GamepadBindings[0].SelectedMouseSource = editor.MouseButtonOptions.Single(option =>
            string.Equals(option.Key, "Left", StringComparison.Ordinal));
        editor.ApplyTo(title);

        Assert.NotNull(title.Input);
        Assert.Equal(44, title.Input.LeftDeadZonePercent);
        Assert.Equal(33, title.Input.TriggerThresholdPercent);
        Assert.True(title.Input.InvertRightY);
        Assert.True(title.Input.SwapFaceButtons);
        Assert.True(title.Input.LeftStickSquare);
        Assert.Equal("right", title.Input.MouseStick);
        Assert.Equal(175, title.Input.MouseSensitivityPercent);
        Assert.Equal("Left", title.Input.MouseButtons[nameof(PadAction.A)]);

        editor.UseProfile = false;
        editor.ApplyTo(title);
        Assert.Null(title.Input);
    }

    [Fact]
    public void InputProfileCopyAndResetUseTheGlobalOrDefaultMap()
    {
        var title = new TitleOverride();
        var global = new InputSettings();
        global.Keyboard[nameof(PadAction.A)] = "Q";
        var editor = new TitleInputEditorViewModel(title, global);

        editor.CopyGlobalCommand.Execute(null);

        Assert.True(editor.UseProfile);
        Assert.Equal("Q", editor.BuildInputSettings().Keyboard[nameof(PadAction.A)]);

        editor.ResetDefaultsCommand.Execute(null);

        Assert.Equal("A", editor.BuildInputSettings().Keyboard[nameof(PadAction.A)]);
    }

    [Fact]
    public void InputTestSnapshotMapsButtonsSticksAndTriggers()
    {
        var pad = new HostPad(
            (ushort)(PadActions.DigitalMask(PadAction.DpadUp) | PadActions.DigitalMask(PadAction.Start)),
            [255, 0, 0, 0, 0, 0, 255, 0],
            [32767, -32767, 0, 16384]);

        var snapshot = new InputTestSnapshot(pad, triggerThresholdPercent: 10);

        Assert.True(snapshot.A);
        Assert.False(snapshot.B);
        Assert.True(snapshot.DpadUp);
        Assert.True(snapshot.Start);
        Assert.True(snapshot.LeftTrigger);
        Assert.False(snapshot.RightTrigger);
        Assert.Equal(1, snapshot.LeftStickX, 3);
        Assert.Equal(-1, snapshot.LeftStickY, 3);
        Assert.Equal(0, snapshot.RightStickX, 3);
        Assert.InRange(snapshot.RightStickY, 0.49, 0.51);
        Assert.Equal(100, snapshot.LeftTriggerPercent, 3);
        Assert.Equal(16, snapshot.Buttons.Count);
        Assert.Contains(snapshot.Buttons, button => button is { Label: "A", Pressed: true });
    }

    [Fact]
    public void InputTestViewModelShowsBackendSlotRumbleAndPulse()
    {
        int pulsed = 0;
        HostPad pad = new(0, [255, 0, 0, 0, 0, 0, 0, 0], new short[4]);
        var viewModel = new InputTestViewModel(
            _ => new InputPreview(pad, connected: true, available: true, "XInput", "Pad", 2, 32768, 0),
            _ =>
            {
                pulsed++;
                return true;
            });

        viewModel.Refresh(triggerThresholdPercent: 10);

        Assert.True(viewModel.Available);
        Assert.True(viewModel.Connected);
        Assert.True(viewModel.Snapshot.A);
        Assert.Contains("XInput", viewModel.BackendText, StringComparison.Ordinal);
        Assert.Contains("slot 3", viewModel.BackendText, StringComparison.Ordinal);
        Assert.Equal(50, viewModel.RumbleLeftPercent, 1);
        Assert.True(viewModel.CanPulse);

        viewModel.PulseRumbleCommand.Execute(null);

        Assert.Equal(1, pulsed);
    }

    [Fact]
    public void InputTestSnapshotUsesTheConfiguredTriggerThreshold()
    {
        byte[] analog = [0, 0, 0, 0, 0, 0, 31, 0];
        var pad = new HostPad(0, analog, new short[4]);

        Assert.True(new InputTestSnapshot(pad, triggerThresholdPercent: 10).LeftTrigger);
        Assert.False(new InputTestSnapshot(pad, triggerThresholdPercent: 20).LeftTrigger);
    }

    [Fact]
    public void TuningBuildNormalizesEditedRowsAndResetsEverything()
    {
        var title = new TitleOverride
        {
            Input = new InputSettings(),
        };
        var global = new EmulatorSettings();
        var tuning = new TitleTuningViewModel(
            "Halo",
            HaloKey,
            title,
            global,
            ["OPENGL", "VULKAN"],
            preview: null,
            pulse: null);

        TitleFieldRow renderer = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("renderer"));
        renderer.SelectedOption = renderer.Options.Single(option => string.Equals(option.Key, GraphicsSettings.RendererVulkan, StringComparison.Ordinal));
        TitleFieldRow scale = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("surface-scale"));
        scale.Text = "99";

        TitleOverride built = tuning.Build();
        Assert.NotNull(built.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, built.Graphics.Renderer);
        Assert.Equal(8, built.Graphics.SurfaceScale);
        Assert.NotNull(built.Input);

        tuning.ResetAllCommand.Execute(null);
        TitleOverride reset = tuning.Build();
        Assert.True(reset.IsEmpty);
        Assert.Null(reset.Graphics);
        Assert.Null(reset.Input);
    }

    [Fact]
    public void TuningBuildKeepsExplicitOffShaderPresetOverride()
    {
        var title = new TitleOverride();
        var global = new EmulatorSettings();
        global.Graphics.ShaderPreset = "crt/crt-lottes.slangp";
        var tuning = new TitleTuningViewModel(
            "Halo",
            HaloKey,
            title,
            global,
            ["VULKAN"],
            preview: null,
            pulse: null);

        TitleFieldRow preset = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("shader-preset"));
        preset.IsOff = true;

        TitleOverride built = tuning.Build();
        Assert.NotNull(built.Graphics);
        Assert.Equal(string.Empty, built.Graphics.ShaderPreset);

        tuning.ResetAllCommand.Execute(null);
        Assert.Null(tuning.Build().Graphics);
    }

    [Fact]
    public void VideoFlagsRoundTripAndApplyOnlyToTheEffectiveProfile()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-tuning-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(directory);
            var settings = new EmulatorSettings();
            settings.Eeprom.VideoAspect = EepromSettings.VideoAspectNormal;
            settings.Eeprom.Video480p = EepromSettings.FlagOff;
            settings.Eeprom.AudioMode = EepromSettings.AudioModeStereo;
            string image = Path.Combine(directory, "tuned.iso");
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

            store.Save(settings);
            EmulatorSettings loaded = store.Load();
            TitleOverride stored = loaded.TitleOverrides[image];
            Assert.NotNull(stored.VideoFlags);
            Assert.Equal(EepromSettings.VideoAspectWidescreen, stored.VideoFlags.Aspect);
            Assert.True(stored.VideoFlags.Hdtv480p);
            Assert.False(stored.VideoFlags.Hdtv720p);
            Assert.True(stored.VideoFlags.Hdtv1080i);
            Assert.False(stored.VideoFlags.Pal60);

            EmulatorSettings effective = loaded.WithTitleOverride(image);
            Assert.Equal(EepromSettings.VideoAspectWidescreen, effective.Eeprom.VideoAspect);
            Assert.Equal(EepromSettings.FlagOn, effective.Eeprom.Video480p);
            Assert.Equal(EepromSettings.FlagOff, effective.Eeprom.Video720p);
            Assert.Equal(EepromSettings.FlagOn, effective.Eeprom.Video1080i);
            Assert.Equal(EepromSettings.FlagOff, effective.Eeprom.VideoPal60);
            Assert.Equal(EepromSettings.AudioModeStereo, effective.Eeprom.AudioMode);

            Assert.Equal(EepromSettings.VideoAspectNormal, loaded.Eeprom.VideoAspect);
            Assert.Equal(EepromSettings.FlagOff, loaded.Eeprom.Video480p);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void VideoFlagsNormalizeDescriptionAndEmptyState()
    {
        var title = new TitleOverride
        {
            VideoFlags = new TitleVideoFlagsOverride
            {
                Aspect = "WIDESCREEN",
                Hdtv480p = true,
                Hdtv720p = false,
                Hdtv1080i = true,
                Pal60 = false,
            },
        };
        var global = new EmulatorSettings();
        global.Eeprom.VideoAspect = EepromSettings.VideoAspectNormal;
        global.Eeprom.AudioMode = EepromSettings.AudioModeSurround;

        title.Normalize();

        Assert.Equal(EepromSettings.VideoAspectWidescreen, title.VideoFlags!.Aspect);
        Assert.Contains("console video flags", title.Describe(), StringComparison.Ordinal);
        string changes = TitleOverrideDescription.DescribeChanges(title, global);
        Assert.Contains("Video aspect: Widescreen (global Normal)", changes, StringComparison.Ordinal);
        Assert.Contains("480p: On (global Auto (EEPROM))", changes, StringComparison.Ordinal);
        Assert.Contains("720p: Off (global Auto (EEPROM))", changes, StringComparison.Ordinal);
        Assert.Contains("1080i: On (global Auto (EEPROM))", changes, StringComparison.Ordinal);
        Assert.Contains("PAL-60: Off (global Auto (EEPROM))", changes, StringComparison.Ordinal);
        string effective = TitleOverrideDescription.DescribeEffective(title, global);
        Assert.Contains("Video aspect: Widescreen (title)", effective, StringComparison.Ordinal);
        Assert.Contains("480p: On (title)", effective, StringComparison.Ordinal);
        string delta = TitleOverrideDescription.DescribeDelta(title);
        Assert.Contains("Video aspect: Widescreen", delta, StringComparison.Ordinal);
        Assert.Contains("480p: On", delta, StringComparison.Ordinal);
        Assert.Contains("1080i: On", delta, StringComparison.Ordinal);

        var invalid = new TitleOverride
        {
            VideoFlags = new TitleVideoFlagsOverride { Aspect = "panorama" },
        };
        invalid.Normalize();
        Assert.Null(invalid.VideoFlags);
        Assert.True(invalid.IsEmpty);

        var target = new EepromSettings();
        new TitleVideoFlagsOverride
        {
            Aspect = EepromSettings.VideoAspectLetterbox,
            Hdtv480p = true,
            Hdtv720p = false,
            Pal60 = true,
        }.ApplyTo(target);
        Assert.Equal(EepromSettings.VideoAspectLetterbox, target.VideoAspect);
        Assert.Equal(EepromSettings.FlagOn, target.Video480p);
        Assert.Equal(EepromSettings.FlagOff, target.Video720p);
        Assert.Equal(EepromSettings.FlagAuto, target.Video1080i);
        Assert.Equal(EepromSettings.FlagOn, target.VideoPal60);
    }

    [Fact]
    public void VideoFlagsEditorInheritsOverridesAndResets()
    {
        var title = new TitleOverride();
        var global = new EmulatorSettings();
        global.Eeprom.VideoAspect = EepromSettings.VideoAspectNormal;
        var editor = new TitleGraphicsEditor(title, global, ["OPENGL", "VULKAN"]);

        TitleFieldRow aspect = Assert.IsType<TitleFieldRow>(editor.Find("video-aspect"));
        Assert.Equal(string.Empty, aspect.SelectedOption.Key);
        Assert.Contains("Inherit (Normal)", aspect.SelectedOption.Label, StringComparison.Ordinal);
        Assert.False(aspect.IsOverridden);

        aspect.SelectedOption = aspect.Options.Single(
            option => string.Equals(option.Key, EepromSettings.VideoAspectWidescreen, StringComparison.Ordinal));
        Assert.Equal(EepromSettings.VideoAspectWidescreen, title.VideoFlags!.Aspect);
        Assert.True(aspect.IsOverridden);

        TitleFieldRow hdtv480p = Assert.IsType<TitleFieldRow>(editor.Find("video-480p"));
        Assert.Equal(string.Empty, hdtv480p.SelectedOption.Key);
        hdtv480p.SelectedOption = hdtv480p.Options.Single(
            option => string.Equals(option.Label, "On", StringComparison.Ordinal));
        Assert.True(title.VideoFlags!.Hdtv480p);

        TitleFieldRow pal60 = Assert.IsType<TitleFieldRow>(editor.Find("video-pal60"));
        pal60.SelectedOption = pal60.Options.Single(
            option => string.Equals(option.Label, "Off", StringComparison.Ordinal));
        Assert.False(title.VideoFlags.Pal60);

        TitleFieldRow hdtv1080i = Assert.IsType<TitleFieldRow>(editor.Find("video-1080i"));
        hdtv1080i.SelectedOption = hdtv1080i.Options.Single(
            option => string.Equals(option.Label, "On", StringComparison.Ordinal));
        Assert.True(title.VideoFlags.Hdtv1080i);

        TitleFieldRow hdtv720p = Assert.IsType<TitleFieldRow>(editor.Find("video-720p"));
        hdtv720p.SelectedOption = hdtv720p.Options.Single(
            option => string.Equals(option.Label, "Off", StringComparison.Ordinal));
        Assert.False(title.VideoFlags.Hdtv720p);

        aspect.Reset();
        hdtv480p.Reset();
        pal60.Reset();
        hdtv1080i.Reset();
        hdtv720p.Reset();
        Assert.Null(title.VideoFlags);
        Assert.True(title.IsEmpty);

        TitleFieldRow resetAll = Assert.IsType<TitleFieldRow>(editor.Find("video-480p"));
        resetAll.SelectedOption = resetAll.Options.Single(
            option => string.Equals(option.Label, "On", StringComparison.Ordinal));
        Assert.NotNull(title.VideoFlags);
        editor.ResetAll();
        Assert.Null(title.VideoFlags);
    }
}
