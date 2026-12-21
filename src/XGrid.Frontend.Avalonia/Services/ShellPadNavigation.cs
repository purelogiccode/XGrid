using System;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>One edge-triggered navigation intent derived from player 1's host pad.</summary>
[Flags]
public enum ShellPadCommand
{
    /// <summary>No shell navigation input.</summary>
    None = 0,

    /// <summary>Focus moved up, or the previous row.</summary>
    DirectionUp = 1 << 0,

    /// <summary>Focus moved down, or the next row.</summary>
    DirectionDown = 1 << 1,

    /// <summary>Focus moved left, or the previous option.</summary>
    DirectionLeft = 1 << 2,

    /// <summary>Focus moved right, or the next option.</summary>
    DirectionRight = 1 << 3,

    /// <summary>Accept/activate control (A).</summary>
    Accept = 1 << 4,

    /// <summary>Back/cancel control (B or Back).</summary>
    Back = 1 << 5,

    /// <summary>Previous section or tab (left shoulder / Black by default).</summary>
    PreviousSection = 1 << 6,

    /// <summary>Next section or tab (right shoulder / White by default).</summary>
    NextSection = 1 << 7,

    /// <summary>Open or focus the short action menu (Y).</summary>
    ActionMenu = 1 << 8,

    /// <summary>Pause or resume the console from the shell (Start).</summary>
    TogglePause = 1 << 9,

    /// <summary>
    /// Back+Start held together while the core game window has focus. Used as
    /// the shell back action without consuming either button during play.
    /// </summary>
    ShellChord = 1 << 10,
}

/// <summary>
/// Turns the assigned player-1 pad into edge-triggered shell focus commands.
/// D-pad and left-stick movement repeats while held; face and shoulder
/// actions fire once per press. Back+Start is a separate chord so ordinary
/// gameplay buttons pass through untouched while the game window has focus.
/// </summary>
public sealed class ShellPadNavigation
{
    /// <summary>Left-stick deflection, in HostPad units, needed to start moving.</summary>
    public const short StickPressThreshold = 18000;

    /// <summary>Left-stick deflection that releases a held direction.</summary>
    public const short StickReleaseThreshold = 11000;

    /// <summary>Delay before a held direction begins to repeat.</summary>
    public const int DirectionRepeatDelayMilliseconds = 400;

    /// <summary>Interval between repeated movement steps.</summary>
    public const int DirectionRepeatIntervalMilliseconds = 110;

    private const int DirectionUp = 0;
    private const int DirectionDown = 1;
    private const int DirectionLeft = 2;
    private const int DirectionRight = 3;
    private const int StickNone = -1;

    private const byte AnalogPressThreshold = 128;
    private const ushort DpadUpMask = 0x0001;
    private const ushort DpadDownMask = 0x0002;
    private const ushort DpadLeftMask = 0x0004;
    private const ushort DpadRightMask = 0x0008;
    private const ushort StartMask = 0x0010;
    private const ushort BackMask = 0x0020;
    private const ushort ShellDpadBits = DpadUpMask | DpadDownMask | DpadLeftMask | DpadRightMask;

    private readonly bool[] _directionHeld = new bool[4];
    private readonly long[] _nextRepeat = new long[4];
    private bool _acceptHeld;
    private bool _faceBackHeld;
    private bool _backHeld;
    private bool _startHeld;
    private bool _actionHeld;
    private bool _previousHeld;
    private bool _nextHeld;
    private bool _chordActive;
    private bool _chordArmed = true;
    private int _stickDirection = StickNone;

    /// <summary>
    /// Gets a value indicating whether the Back+Start chord is currently held.
    /// Shells use this to consume the chord from the report sent to the core.
    /// </summary>
    public bool IsChordHeld => _chordActive;

    /// <summary>
    /// Lists the shell navigation commands that were just pressed or repeated.
    /// </summary>
    /// <param name="pad">Player-1 host pad report.</param>
    /// <param name="nowMilliseconds">Monotonic milliseconds used for repeat timing.</param>
    /// <returns>The commands emitted on this tick.</returns>
    public ShellPadCommand Update(HostPad pad, long nowMilliseconds)
    {
        ShellPadCommand commands = ShellPadCommand.None;
        ushort buttons = pad.Buttons;
        int leftX = pad.Sticks[0];
        int leftY = pad.Sticks[1];

        UpdateStickDirection(leftX, leftY);
        UpdateDirection(
            DirectionUp,
            (buttons & DpadUpMask) != 0 || _stickDirection == DirectionUp,
            nowMilliseconds,
            ShellPadCommand.DirectionUp,
            ref commands);
        UpdateDirection(
            DirectionDown,
            (buttons & DpadDownMask) != 0 || _stickDirection == DirectionDown,
            nowMilliseconds,
            ShellPadCommand.DirectionDown,
            ref commands);
        UpdateDirection(
            DirectionLeft,
            (buttons & DpadLeftMask) != 0 || _stickDirection == DirectionLeft,
            nowMilliseconds,
            ShellPadCommand.DirectionLeft,
            ref commands);
        UpdateDirection(
            DirectionRight,
            (buttons & DpadRightMask) != 0 || _stickDirection == DirectionRight,
            nowMilliseconds,
            ShellPadCommand.DirectionRight,
            ref commands);

        bool accept = IsPressed(pad.Analog, PadAction.A);
        bool faceBack = IsPressed(pad.Analog, PadAction.B);
        bool backButton = (buttons & BackMask) != 0;
        bool start = (buttons & StartMask) != 0;
        bool action = IsPressed(pad.Analog, PadAction.Y);
        bool previous = IsPressed(pad.Analog, PadAction.Black);
        bool next = IsPressed(pad.Analog, PadAction.White);

        if (accept && !_acceptHeld)
        {
            commands |= ShellPadCommand.Accept;
        }

        _acceptHeld = accept;

        if (faceBack && !_faceBackHeld)
        {
            commands |= ShellPadCommand.Back;
        }

        _faceBackHeld = faceBack;

        bool chordNow = backButton && start;
        if (chordNow)
        {
            if (_chordArmed)
            {
                commands |= ShellPadCommand.ShellChord;
                _chordArmed = false;
            }

            _chordActive = true;
            _backHeld = backButton;
            _startHeld = start;
        }
        else if (_chordActive)
        {
            // Keep consuming the chord until both Back and Start are released so
            // the remaining held button cannot leak into the game.
            if (!backButton && !start)
            {
                _chordActive = false;
                _chordArmed = true;
            }

            _backHeld = backButton;
            _startHeld = start;
        }
        else
        {
            if (!backButton && !start)
            {
                _chordArmed = true;
            }

            if (backButton && !_backHeld)
            {
                commands |= ShellPadCommand.Back;
            }

            if (start && !_startHeld)
            {
                commands |= ShellPadCommand.TogglePause;
            }

            _backHeld = backButton;
            _startHeld = start;
        }

        if (action && !_actionHeld)
        {
            commands |= ShellPadCommand.ActionMenu;
        }

        if (previous && !_previousHeld)
        {
            commands |= ShellPadCommand.PreviousSection;
        }

        if (next && !_nextHeld)
        {
            commands |= ShellPadCommand.NextSection;
        }

        _actionHeld = action;
        _previousHeld = previous;
        _nextHeld = next;
        return commands;
    }

    /// <summary>Clears held state so the next tick starts from a neutral pad.</summary>
    public void Reset()
    {
        Array.Clear(_directionHeld);
        Array.Clear(_nextRepeat);
        _acceptHeld = false;
        _faceBackHeld = false;
        _backHeld = false;
        _startHeld = false;
        _actionHeld = false;
        _previousHeld = false;
        _nextHeld = false;
        _chordActive = false;
        _chordArmed = true;
        _stickDirection = StickNone;
    }

    /// <summary>
    /// Removes the controls the shell owns from a pad report while shell focus
    /// navigation is active. The input report is not mutated.
    /// </summary>
    /// <param name="pad">Pad report read from the host.</param>
    /// <returns>
    /// The original report when no shell control is pressed, otherwise a report
    /// with the D-pad, face A/B/Y, shoulders, Back, Start and left stick clear.
    /// </returns>
    public static HostPad MaskShellControls(HostPad pad)
    {
        if (!HasShellControl(pad))
        {
            return pad;
        }

        var analog = (byte[])pad.Analog.Clone();
        ClearAnalog(analog, PadAction.A);
        ClearAnalog(analog, PadAction.B);
        ClearAnalog(analog, PadAction.Y);
        ClearAnalog(analog, PadAction.Black);
        ClearAnalog(analog, PadAction.White);

        var sticks = (short[])pad.Sticks.Clone();
        sticks[0] = 0;
        sticks[1] = 0;

        ushort buttons = (ushort)(pad.Buttons & ~(ShellDpadBits | StartMask | BackMask));
        return new HostPad(buttons, analog, sticks);
    }

    /// <summary>
    /// Removes only the Back and Start buttons from a report while the
    /// shell chord is being consumed from the core game window.
    /// </summary>
    /// <param name="pad">Pad report read from the host.</param>
    /// <returns>The report with the Back and Start bits cleared.</returns>
    public static HostPad MaskChord(HostPad pad)
    {
        if ((pad.Buttons & (StartMask | BackMask)) == 0)
        {
            return pad;
        }

        return new HostPad((ushort)(pad.Buttons & ~(StartMask | BackMask)), pad.Analog, pad.Sticks);
    }

    /// <summary>Returns whether a report carries any control the shell navigation uses.</summary>
    /// <param name="pad">Pad report read from the host.</param>
    /// <returns>True when a shell navigation control is active.</returns>
    public static bool HasShellControl(HostPad pad)
    {
        if ((pad.Buttons & (ShellDpadBits | StartMask | BackMask)) != 0)
        {
            return true;
        }

        return IsPressed(pad.Analog, PadAction.A)
               || IsPressed(pad.Analog, PadAction.B)
               || IsPressed(pad.Analog, PadAction.Y)
               || IsPressed(pad.Analog, PadAction.Black)
               || IsPressed(pad.Analog, PadAction.White)
               || Math.Abs(pad.Sticks[0]) >= StickReleaseThreshold
               || Math.Abs(pad.Sticks[1]) >= StickReleaseThreshold;
    }

    private void UpdateStickDirection(int leftX, int leftY)
    {
        int next = StickNone;
        if (_stickDirection != StickNone && StickStillHeld(_stickDirection, leftX, leftY))
        {
            next = _stickDirection;
        }

        int absX = Math.Abs(leftX);
        int absY = Math.Abs(leftY);
        if (next == StickNone
            && Math.Max(absX, absY) >= StickPressThreshold)
        {
            next = absX >= absY
                ? (leftX < 0 ? DirectionLeft : DirectionRight)
                : (leftY > 0 ? DirectionUp : DirectionDown);
        }

        _stickDirection = next;
    }

    private static bool StickStillHeld(int direction, int leftX, int leftY)
    {
        return direction switch
        {
            DirectionUp => leftY >= StickReleaseThreshold,
            DirectionDown => leftY <= -StickReleaseThreshold,
            DirectionLeft => leftX <= -StickReleaseThreshold,
            DirectionRight => leftX >= StickReleaseThreshold,
            _ => false,
        };
    }

    private void UpdateDirection(
        int index,
        bool pressed,
        long nowMilliseconds,
        ShellPadCommand command,
        ref ShellPadCommand commands)
    {
        if (!pressed)
        {
            _directionHeld[index] = false;
            return;
        }

        if (!_directionHeld[index])
        {
            _directionHeld[index] = true;
            _nextRepeat[index] = nowMilliseconds + DirectionRepeatDelayMilliseconds;
            commands |= command;
            return;
        }

        if (nowMilliseconds >= _nextRepeat[index])
        {
            _nextRepeat[index] = nowMilliseconds + DirectionRepeatIntervalMilliseconds;
            commands |= command;
        }
    }

    private static bool IsPressed(byte[] analog, PadAction action)
    {
        int index = PadActions.AnalogIndex(action);
        return index >= 0 && analog[index] >= AnalogPressThreshold;
    }

    private static void ClearAnalog(byte[] analog, PadAction action)
    {
        int index = PadActions.AnalogIndex(action);
        if (index >= 0)
        {
            analog[index] = 0;
        }
    }
}
