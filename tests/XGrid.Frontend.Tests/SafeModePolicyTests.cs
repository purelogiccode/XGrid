using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins when the shell offers safe mode and the launch overrides it applies.
/// </summary>
public sealed class SafeModePolicyTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-safe-mode-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void ShouldOffer_RequiresTwoConsecutiveCrashes(
        int crashes,
        bool expected)
    {
        Assert.Equal(expected, SafeModePolicy.ShouldOffer(crashes));
    }

    [Fact]
    public void Apply_SetsOpenGlAndNullAudioWithoutChangingOtherSettings()
    {
        var settings = new EmulatorSettings
        {
            Filter = GraphicsSettings.FilterLinear,
        };
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;
        settings.Audio.Backend = AudioBackends.Wasapi;

        SafeModePolicy.Apply(settings);

        Assert.Equal(GraphicsSettings.RendererOpenGl, settings.Graphics.Renderer);
        Assert.Equal(AudioBackends.None, settings.Audio.Backend);
        Assert.Equal(GraphicsSettings.FilterLinear, settings.Filter);
    }

    [Fact]
    public void TwoCrashes_OfferSafeModeAndOverrideTheNextLaunch()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("first");
        guard.RecordCrash("first failed");
        guard.BeginLaunch("second");
        guard.RecordCrash("second failed");

        var next = new CrashGuard(_directory);
        int crashes = next.LoadStartupState();
        Assert.True(SafeModePolicy.ShouldOffer(crashes));

        var settings = new EmulatorSettings();
        settings.Graphics.Renderer = GraphicsSettings.RendererVulkan;
        settings.Audio.Backend = AudioBackends.Wasapi;
        SafeModePolicy.Apply(settings);

        Assert.Equal(GraphicsSettings.RendererOpenGl, settings.Graphics.Renderer);
        Assert.Equal(AudioBackends.None, settings.Audio.Backend);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
