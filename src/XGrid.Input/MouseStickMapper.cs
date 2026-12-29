using System;

namespace XGrid.Input;

/// <summary>
/// Turns relative mouse motion into a virtual stick push. The moves are
/// smoothed into a speed over about 30 ms; full deflection is 2000 pixels per
/// second at 100% sensitivity. The target stick's gate shape and Y inversion
/// then shape the resulting axis pair.
/// </summary>
public sealed class MouseStickMapper
{
    /// <summary>Mouse speed that gives full deflection at 100% sensitivity.</summary>
    public const double FullSpeedPixelsPerSecond = 2000.0;

    private const double SmoothingSeconds = 0.03;
    private const double StopThreshold = 0.01;
    private const double DefaultStepSeconds = 0.016;

    private double _speedX;
    private double _speedY;

    /// <summary>Clears the smoothed speed so the virtual stick returns to center.</summary>
    public void Reset()
    {
        _speedX = 0;
        _speedY = 0;
    }

    /// <summary>Consumes one poll's motion and produces the virtual stick axes.</summary>
    /// <param name="deltaX">Horizontal mouse motion in pixels since the last poll.</param>
    /// <param name="deltaY">Vertical mouse motion in pixels, screen down positive.</param>
    /// <param name="elapsedSeconds">Time since the last poll in seconds.</param>
    /// <param name="options">Mouse and stick mapping options.</param>
    /// <param name="x">Left-to-right stick axis, -32767 to 32767, or 0 when inactive.</param>
    /// <param name="y">Bottom-to-top stick axis, -32767 to 32767, or 0 when inactive.</param>
    /// <returns>True while the motion pushes the stick; false when the mouse is idle or off.</returns>
    public bool TryUpdate(
        int deltaX,
        int deltaY,
        double elapsedSeconds,
        GamepadMappingOptions options,
        out short x,
        out short y)
    {
        ArgumentNullException.ThrowIfNull(options);
        x = 0;
        y = 0;
        if (options.MouseStick == MouseStickTarget.Off)
        {
            Reset();
            return false;
        }

        double dt = double.IsFinite(elapsedSeconds) && elapsedSeconds > 0
            ? Math.Clamp(elapsedSeconds, 0.001, 0.1)
            : DefaultStepSeconds;
        double blend = 1.0 - Math.Exp(-dt / SmoothingSeconds);
        _speedX += ((deltaX / dt) - _speedX) * blend;
        _speedY += ((deltaY / dt) - _speedY) * blend;

        int sensitivity = Math.Clamp(
            options.MouseSensitivityPercent,
            GamepadMappingOptions.MouseSensitivityMinPercent,
            GamepadMappingOptions.MouseSensitivityMaxPercent);
        double fullSpeed = FullSpeedPixelsPerSecond * 100.0 / sensitivity;
        double nx = _speedX / fullSpeed;
        double ny = -_speedY / fullSpeed;
        double radius = Math.Sqrt((nx * nx) + (ny * ny));
        if (radius < StopThreshold)
        {
            return false;
        }

        bool square = options.MouseStick == MouseStickTarget.Left
            ? options.LeftStickSquare
            : options.RightStickSquare;
        bool invertY = options.MouseStick == MouseStickTarget.Left
            ? options.InvertLeftY
            : options.InvertRightY;

        // The gamepad gate keeps a circle (round) or stretches it onto the
        // square. Mouse motion is already a direction and speed, so clamp the
        // speed to the unit circle first and apply the same boundary.
        double ux = nx / radius;
        double uy = ny / radius;
        double length = Math.Min(radius, 1.0);
        double boundary = square ? Math.Max(Math.Abs(ux), Math.Abs(uy)) : 1.0;
        double sx = ux / boundary * length;
        double sy = uy / boundary * length;
        if (invertY)
        {
            sy = -sy;
        }

        x = ToAxis(sx);
        y = ToAxis(sy);
        return true;
    }

    private static short ToAxis(double value)
    {
        return (short)Math.Round(Math.Clamp(value, -1.0, 1.0) * 32767.0, MidpointRounding.AwayFromZero);
    }
}
