using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins focus/minimize transitions and the one-shot grace latch for automatic pause.</summary>
public sealed class AutoPauseControllerTests
{
    private static readonly FocusSnapshot ShellFocused =
        new(ShellFocused: true, ShellMinimized: false, GameFocused: false, GameMinimized: false);

    private static readonly FocusSnapshot GameFocused =
        new(ShellFocused: false, ShellMinimized: false, GameFocused: true, GameMinimized: false);

    private static readonly FocusSnapshot NeitherFocused =
        new(ShellFocused: false, ShellMinimized: false, GameFocused: false, GameMinimized: false);

    private static readonly FocusSnapshot ShellMinimized =
        new(ShellFocused: false, ShellMinimized: true, GameFocused: true, GameMinimized: false);

    private static readonly FocusSnapshot GameMinimized =
        new(ShellFocused: true, ShellMinimized: false, GameFocused: true, GameMinimized: true);

    [Fact]
    public void BothWindowsFocused_ToAnyFocusedWindowDoesNotPause()
    {
        var settings = new EmulatorSettings
        {
            PauseWhenUnfocused = true,
            PauseWhenMinimized = true,
        };
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(ShellFocused, settings, running: true, paused: false, 0));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameFocused, settings, running: true, paused: false, 100));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameFocused, settings, running: true, paused: false, 5000));
    }

    [Fact]
    public void LosingBothWindows_PausesOnceAfterTheGracePeriodAndRearmsOnFocus()
    {
        var settings = new EmulatorSettings { PauseWhenUnfocused = true };
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameFocused, settings, true, false, 0));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 100));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 849));
        Assert.Equal(
            AutoPauseReason.Unfocused,
            controller.Observe(NeitherFocused, settings, true, false, 850));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, true, 900));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameFocused, settings, true, true, 1000));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 2000));
        Assert.Equal(
            AutoPauseReason.Unfocused,
            controller.Observe(NeitherFocused, settings, true, false, 2750));
    }

    [Fact]
    public void LostFocusForLessThanTheGracePeriod_DoesNotPause()
    {
        var settings = new EmulatorSettings { PauseWhenUnfocused = true };
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 0));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameFocused, settings, true, false, 300));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 500));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 1000));
        Assert.Equal(
            AutoPauseReason.Unfocused,
            controller.Observe(NeitherFocused, settings, true, false, 1250));
    }

    [Fact]
    public void DisabledOptions_DoNotPause()
    {
        var settings = new EmulatorSettings();
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 0));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, true, false, 5000));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(ShellMinimized, settings, true, false, 6000));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(GameMinimized, settings, true, false, 7000));
    }

    [Fact]
    public void MinimizedWindow_PausesWhenMinimizePauseIsEnabled()
    {
        var settings = new EmulatorSettings { PauseWhenMinimized = true };
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(ShellMinimized, settings, true, false, 0));
        Assert.Equal(
            AutoPauseReason.Minimized,
            controller.Observe(ShellMinimized, settings, true, false, 750));
    }

    [Fact]
    public void NotRunningOrPaused_DoesNotRequestAPause()
    {
        var settings = new EmulatorSettings
        {
            PauseWhenUnfocused = true,
            PauseWhenMinimized = true,
        };
        var controller = new AutoPauseController();

        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, running: false, paused: false, 0));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, running: false, paused: false, 2000));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, running: true, paused: true, 2500));
        Assert.Equal(
            AutoPauseReason.None,
            controller.Observe(NeitherFocused, settings, running: true, paused: true, 5000));
    }

    [Fact]
    public void Reset_ForgetsTheTriggeredEpisode()
    {
        var settings = new EmulatorSettings { PauseWhenUnfocused = true };
        var controller = new AutoPauseController();
        _ = controller.Observe(NeitherFocused, settings, true, false, 0);
        Assert.Equal(AutoPauseReason.Unfocused, controller.Observe(NeitherFocused, settings, true, false, 750));
        controller.Reset();
        _ = controller.Observe(NeitherFocused, settings, true, false, 2000);
        Assert.Equal(AutoPauseReason.Unfocused, controller.Observe(NeitherFocused, settings, true, false, 2750));
    }
}
