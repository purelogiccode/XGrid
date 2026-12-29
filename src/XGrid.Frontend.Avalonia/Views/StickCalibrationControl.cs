using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Draws one stick's live position against its gate shape and dead zone for
/// calibration. It renders host input state only and never touches the
/// emulated picture.
/// </summary>
public sealed class StickCalibrationControl : Control
{
    /// <summary>Identifies the horizontal stick axis property, -1 to 1.</summary>
    public static readonly StyledProperty<double> XProperty =
        AvaloniaProperty.Register<StickCalibrationControl, double>(nameof(X));

    /// <summary>Identifies the vertical stick axis property, -1 to 1, positive up.</summary>
    public static readonly StyledProperty<double> YProperty =
        AvaloniaProperty.Register<StickCalibrationControl, double>(nameof(Y));

    /// <summary>Identifies the radial dead zone percentage property.</summary>
    public static readonly StyledProperty<double> DeadZonePercentProperty =
        AvaloniaProperty.Register<StickCalibrationControl, double>(nameof(DeadZonePercent));

    /// <summary>Identifies the square gate property.</summary>
    public static readonly StyledProperty<bool> SquareGateProperty =
        AvaloniaProperty.Register<StickCalibrationControl, bool>(nameof(SquareGate));

    private static readonly IBrush GateBrush = new SolidColorBrush(Color.FromRgb(142, 150, 161));
    private static readonly IBrush AxisBrush = new SolidColorBrush(Color.FromArgb(120, 142, 150, 161));
    private static readonly IBrush DeadZoneFill = new SolidColorBrush(Color.FromArgb(42, 232, 190, 104));
    private static readonly IBrush DeadZoneBrush = new SolidColorBrush(Color.FromArgb(210, 232, 190, 104));
    private static readonly IBrush TraceBrush = new SolidColorBrush(Color.FromArgb(150, 61, 174, 233));
    private static readonly IBrush DotBrush = new SolidColorBrush(Color.FromRgb(61, 174, 233));
    private static readonly IBrush DotEdgeBrush = new SolidColorBrush(Color.FromRgb(255, 255, 255));
    private static readonly IPen GatePen = new Pen(GateBrush, 1.5);
    private static readonly IPen AxisPen = new Pen(AxisBrush);
    private static readonly IPen DeadZonePen = new Pen(DeadZoneBrush, 1.2);
    private static readonly IPen TracePen = new Pen(TraceBrush, 1.4);
    private static readonly IPen DotPen = new Pen(DotEdgeBrush, 1.2);

    static StickCalibrationControl()
    {
        AffectsRender<StickCalibrationControl>(
            XProperty,
            YProperty,
            DeadZonePercentProperty,
            SquareGateProperty);
    }

    /// <summary>Gets or sets the horizontal stick axis, -1 to 1.</summary>
    public double X
    {
        get => GetValue(XProperty);
        set => SetValue(XProperty, value);
    }

    /// <summary>Gets or sets the vertical stick axis, -1 to 1, positive up.</summary>
    public double Y
    {
        get => GetValue(YProperty);
        set => SetValue(YProperty, value);
    }

    /// <summary>Gets or sets the radial dead zone percentage, 0 to 100.</summary>
    public double DeadZonePercent
    {
        get => GetValue(DeadZonePercentProperty);
        set => SetValue(DeadZonePercentProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether the stick uses a square gate.</summary>
    public bool SquareGate
    {
        get => GetValue(SquareGateProperty);
        set => SetValue(SquareGateProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        double radius = Math.Min(width, height) / 2.0 - 10.0;
        if (radius <= 1)
        {
            return;
        }

        var center = new Point(width / 2.0, height / 2.0);
        if (SquareGate)
        {
            context.DrawRectangle(
                null,
                GatePen,
                new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));
        }
        else
        {
            context.DrawEllipse(null, GatePen, center, radius, radius);
        }

        double deadZone = Math.Clamp(DeadZonePercent, 0, 100) / 100.0 * radius;
        if (deadZone > 0.5)
        {
            context.DrawEllipse(DeadZoneFill, DeadZonePen, center, deadZone, deadZone);
        }

        context.DrawLine(
            AxisPen,
            new Point(center.X - radius, center.Y),
            new Point(center.X + radius, center.Y));
        context.DrawLine(
            AxisPen,
            new Point(center.X, center.Y - radius),
            new Point(center.X, center.Y + radius));

        double x = Math.Clamp(X, -1.0, 1.0);
        double y = Math.Clamp(Y, -1.0, 1.0);
        var dot = new Point(center.X + (x * radius), center.Y - (y * radius));
        context.DrawLine(TracePen, center, dot);
        context.DrawEllipse(DotBrush, DotPen, dot, 5, 5);
    }
}
