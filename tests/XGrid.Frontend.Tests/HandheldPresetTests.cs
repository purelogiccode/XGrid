using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Input;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the handheld preset, its controller map and couch-layout persistence.</summary>
public sealed class HandheldPresetTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-handheld-preset-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Apply_SelectsFullscreenScaleMappingAndCouchLayout()
    {
        var settings = new EmulatorSettings
        {
            BiosPath = @"C:\firmware\complex.bin",
            CouchLayout = false,
            Graphics = new GraphicsSettings
            {
                SurfaceScale = 5,
                FullscreenOnStartup = false,
                FullscreenExclusive = true,
                StartupSize = "1920x1080",
            },
            Input = new InputSettings
            {
                Gamepad = new System.Collections.Generic.Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase)
                {
                    [nameof(PadAction.A)] = nameof(GamepadSource.B),
                },
                LeftDeadZonePercent = 40,
                RightDeadZonePercent = 45,
                TriggerThresholdPercent = 60,
                InvertLeftY = true,
                InvertRightY = true,
                SwapSticks = true,
            },
        };
        settings.Input.Keyboard[nameof(PadAction.A)] = "Q";
        settings.Audio.VolumeLimit = 0.5;
        settings.LibraryGridView = false;
        settings.LibraryIconSize = 320;

        HandheldPreset.Apply(settings);

        Assert.True(settings.Graphics.FullscreenOnStartup);
        Assert.False(settings.Graphics.FullscreenExclusive);
        Assert.Equal(HandheldPreset.SurfaceScale, settings.Graphics.SurfaceScale);
        Assert.Equal(HandheldPreset.StartupSize, settings.Graphics.StartupSize);
        Assert.True(settings.CouchLayout);
        Assert.Equal(GamepadDefault(nameof(PadAction.A)), settings.Input.Gamepad[nameof(PadAction.A)]);
        Assert.Equal(GamepadDefault(nameof(PadAction.White)), settings.Input.Gamepad[nameof(PadAction.White)]);
        Assert.Equal([0, 1, 2, 3], settings.Input.PlayerGamepads);
        Assert.Equal(XemuControllerKinds.Defaults(), settings.Input.ControllerKinds);
        Assert.Equal(GamepadMappingOptions.DefaultLeftDeadZonePercent, settings.Input.LeftDeadZonePercent);
        Assert.Equal(GamepadMappingOptions.DefaultRightDeadZonePercent, settings.Input.RightDeadZonePercent);
        Assert.Equal(GamepadMappingOptions.DefaultTriggerThresholdPercent, settings.Input.TriggerThresholdPercent);
        Assert.False(settings.Input.InvertLeftY);
        Assert.False(settings.Input.InvertRightY);
        Assert.False(settings.Input.SwapSticks);
        Assert.Equal("Q", settings.Input.Keyboard[nameof(PadAction.A)]);
        Assert.Equal(@"C:\firmware\complex.bin", settings.BiosPath);
        Assert.Equal(0.5, settings.Audio.VolumeLimit);
        Assert.False(settings.LibraryGridView);
        Assert.Equal(320d, settings.LibraryIconSize);
    }

    [Fact]
    public void ApplyInput_KeepsKeyboardBindings()
    {
        var input = new InputSettings
        {
            Gamepad = new System.Collections.Generic.Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase)
            {
                [nameof(PadAction.DpadUp)] = nameof(GamepadSource.DpadDown),
            },
        };
        input.Keyboard[nameof(PadAction.Start)] = "F12";

        HandheldPreset.ApplyInput(input);

        Assert.Equal(GamepadDefault(nameof(PadAction.DpadUp)), input.Gamepad[nameof(PadAction.DpadUp)]);
        Assert.Equal("F12", input.Keyboard[nameof(PadAction.Start)]);
    }

    [Fact]
    public void CouchLayout_RoundTripsAndClones()
    {
        var settings = new EmulatorSettings { CouchLayout = true };

        EmulatorSettings copy = settings.Clone();

        Assert.True(copy.CouchLayout);
        Assert.NotSame(settings, copy);
        var store = new SettingsStore(_directory);
        store.Save(settings);
        EmulatorSettings loaded = store.Load();
        Assert.True(loaded.CouchLayout);
    }

    [Fact]
    public void MissingFile_DefaultsToStandardLibraryLayout()
    {
        var store = new SettingsStore(_directory);

        EmulatorSettings loaded = store.Load();

        Assert.False(loaded.CouchLayout);
    }

    [Fact]
    public void Apply_RejectsNullSettings()
    {
        Assert.Throws<ArgumentNullException>(() => HandheldPreset.Apply(null!));
        Assert.Throws<ArgumentNullException>(() => HandheldPreset.ApplyInput(null!));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A temporary test folder may still be releasing on Windows.
        }
    }

    private static string GamepadDefault(string action)
    {
        return InputDefaults.Gamepad()[action];
    }
}
