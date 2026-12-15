using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Why the shell asked the running console to pause automatically.</summary>
public enum AutoPauseReason
{
    /// <summary>No automatic pause is due.</summary>
    None,

    /// <summary>The shell or the game window was minimized.</summary>
    Minimized,

    /// <summary>Neither the shell nor the game window has focus.</summary>
    Unfocused,
}

/// <summary>The focus and minimized state of the shell and core windows.</summary>
/// <param name="ShellFocused">True when the shell window has focus.</param>
/// <param name="ShellMinimized">True when the shell window is minimized.</param>
/// <param name="GameFocused">True when the core game window has focus.</param>
/// <param name="GameMinimized">True when the core game window is minimized.</param>
public readonly record struct FocusSnapshot(
    bool ShellFocused,
    bool ShellMinimized,
    bool GameFocused,
    bool GameMinimized);

/// <summary>
/// Turns focus and minimize transitions into a single automatic pause request.
/// The condition must hold for a short grace period so the hand-off between the
/// shell and its separate game window does not look like an unfocused app. One
/// episode triggers once; the latch re-arms only after the condition clears.
/// </summary>
public sealed class AutoPauseController
{
    /// <summary>How long the pause condition must hold before the request fires.</summary>
    public const long GraceMilliseconds = 750;

    private long _conditionSince = -1;
    private bool _triggered;

    /// <summary>Forgets the current episode, for a new session or a settings change.</summary>
    public void Reset()
    {
        _conditionSince = -1;
        _triggered = false;
    }

    /// <summary>Evaluates the current window state and returns a pause request when due.</summary>
    /// <param name="snapshot">Shell and game-window focus/minimize state.</param>
    /// <param name="settings">The current settings with the two pause options.</param>
    /// <param name="running">True while a console session is active.</param>
    /// <param name="paused">True when the console is already paused.</param>
    /// <param name="nowMilliseconds">Monotonic timestamp used for the grace period.</param>
    /// <returns>The pause reason, or <see cref="AutoPauseReason.None"/>.</returns>
    public AutoPauseReason Observe(
        FocusSnapshot snapshot,
        EmulatorSettings settings,
        bool running,
        bool paused,
        long nowMilliseconds)
    {
        AutoPauseReason condition = Describe(snapshot, settings);
        if (condition == AutoPauseReason.None)
        {
            _conditionSince = -1;
            _triggered = false;
            return AutoPauseReason.None;
        }

        if (!running)
        {
            _conditionSince = -1;
            _triggered = false;
            return AutoPauseReason.None;
        }

        if (paused || _triggered)
        {
            return AutoPauseReason.None;
        }

        if (_conditionSince < 0)
        {
            _conditionSince = nowMilliseconds;
            return AutoPauseReason.None;
        }

        if (nowMilliseconds - _conditionSince < GraceMilliseconds)
        {
            return AutoPauseReason.None;
        }

        _conditionSince = -1;
        _triggered = true;
        return condition;
    }

    /// <summary>Returns the pause condition for the current snapshot without the grace latch.</summary>
    /// <param name="snapshot">Shell and game-window focus/minimize state.</param>
    /// <param name="settings">The current settings with the two pause options.</param>
    /// <returns>The active condition, or none.</returns>
    public static AutoPauseReason Describe(FocusSnapshot snapshot, EmulatorSettings settings)
    {
        if (settings.PauseWhenMinimized && (snapshot.ShellMinimized || snapshot.GameMinimized))
        {
            return AutoPauseReason.Minimized;
        }

        if (settings.PauseWhenUnfocused && !snapshot.ShellFocused && !snapshot.GameFocused)
        {
            return AutoPauseReason.Unfocused;
        }

        return AutoPauseReason.None;
    }
}
