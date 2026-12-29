using Xunit;

namespace XGrid.Input.Tests;

/// <summary>
/// Pins the mouse-to-stick speed model: smoothing, sensitivity, axis direction,
/// square gate shaping and return to center when the mouse stops.
/// </summary>
public sealed class MouseStickMapperTests
{
    private const double Step = 1.0 / 60.0;

    [Fact]
    public void Off_ReturnsFalseAndLeavesTheStickAlone()
    {
        var mapper = new MouseStickMapper();
        var options = new GamepadMappingOptions();

        bool active = mapper.TryUpdate(100, 100, Step, options, out short x, out short y);

        Assert.False(active);
        Assert.Equal(0, x);
        Assert.Equal(0, y);
    }

    [Fact]
    public void HorizontalMotion_ReachesProportionalDeflection()
    {
        var mapper = new MouseStickMapper();
        var options = new GamepadMappingOptions
        {
            MouseStick = MouseStickTarget.Right,
            MouseSensitivityPercent = 100,
        };

        short x = 0;
        short y = 0;
        for (int frame = 0; frame < 180; frame++)
        {
            Assert.True(mapper.TryUpdate(20, 0, Step, options, out x, out y));
        }

        // 20 px per 1/60 s is 1200 px/s, 60% of the 2000 px/s full speed.
        Assert.InRange(x, 19600, 19720);
        Assert.Equal(0, y);
    }

    [Fact]
    public void Sensitivity_ScalesDeflectionAndClampsAtFull()
    {
        short low = SteadyX(20, sensitivity: 50, square: false);
        short normal = SteadyX(20, sensitivity: 100, square: false);
        short high = SteadyX(20, sensitivity: 200, square: false);

        Assert.InRange(low, 9800, 9860);
        Assert.InRange(normal, 19600, 19720);
        Assert.Equal(32767, high);
    }

    [Fact]
    public void ScreenDown_MovesTheStickDownUnlessInverted()
    {
        var options = new GamepadMappingOptions { MouseStick = MouseStickTarget.Left };
        var invertedOptions = new GamepadMappingOptions
        {
            MouseStick = MouseStickTarget.Left,
            InvertLeftY = true,
        };
        short normal = SteadyY(20, options);
        short inverted = SteadyY(20, invertedOptions);

        Assert.InRange(normal, -19720, -19600);
        Assert.InRange(inverted, 19600, 19720);
    }

    [Fact]
    public void SquareGate_StretchesTheDiagonalOntoBothAxes()
    {
        var round = new GamepadMappingOptions
        {
            MouseStick = MouseStickTarget.Right,
            RightStickSquare = false,
        };
        var square = new GamepadMappingOptions
        {
            MouseStick = MouseStickTarget.Right,
            RightStickSquare = true,
        };

        (short roundX, short roundY) = Steady(20, -20, round);
        (short squareX, short squareY) = Steady(20, -20, square);
        (short fullSquareX, short fullSquareY) = Steady(40, -40, square);

        Assert.InRange(roundX, 19600, 19720);
        Assert.InRange(roundY, 19600, 19720);
        Assert.InRange(squareX, 27750, 27860);
        Assert.InRange(squareY, 27750, 27860);
        Assert.Equal(32767, fullSquareX);
        Assert.Equal(32767, fullSquareY);
    }

    [Fact]
    public void IdleMouse_DecaysBackToCenter()
    {
        var mapper = new MouseStickMapper();
        var options = new GamepadMappingOptions { MouseStick = MouseStickTarget.Left };
        for (int frame = 0; frame < 180; frame++)
        {
            _ = mapper.TryUpdate(20, 0, Step, options, out _, out _);
        }

        bool active = true;
        short x = 1;
        for (int frame = 0; frame < 600; frame++)
        {
            active = mapper.TryUpdate(0, 0, Step, options, out x, out _);
            if (!active)
            {
                break;
            }
        }

        Assert.False(active);
        Assert.Equal(0, x);
    }

    [Fact]
    public void MouseButtonNames_ParseAndFormat()
    {
        Assert.True(MouseButtons.TryParse("left", out MouseButton left));
        Assert.Equal(MouseButton.Left, left);
        Assert.Equal("Left button", MouseButtons.DisplayName(left));
        Assert.True(MouseButtons.TryParse("X1", out MouseButton x1));
        Assert.Equal(MouseButtonMask.X1, MouseButtons.Mask(x1));
        Assert.False(MouseButtons.TryParse("", out _));
        Assert.False(MouseButtons.TryParse("scroll", out _));
    }

    private static short SteadyX(int deltaX, int sensitivity, bool square)
    {
        return Steady(deltaX, 0, new GamepadMappingOptions
        {
            MouseStick = MouseStickTarget.Right,
            MouseSensitivityPercent = sensitivity,
            RightStickSquare = square,
        }).X;
    }

    private static short SteadyY(int deltaY, GamepadMappingOptions options)
    {
        return Steady(0, deltaY, options).Y;
    }

    private static (short X, short Y) Steady(int deltaX, int deltaY, GamepadMappingOptions options)
    {
        var mapper = new MouseStickMapper();
        short x = 0;
        short y = 0;
        for (int frame = 0; frame < 180; frame++)
        {
            Assert.True(mapper.TryUpdate(deltaX, deltaY, Step, options, out x, out y));
        }

        return (x, y);
    }
}
