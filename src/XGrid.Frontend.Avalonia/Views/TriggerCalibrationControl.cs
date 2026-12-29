using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Draws one trigger's travel with a marker at the release threshold for
/// calibration. It renders host input state only and never touches the
/// emulated picture.
/// </summary>
public sealed class TriggerCalibrationControl : Control
{
    /// <summary>Identifies the trigger travel percentage property, 0 to 100.</summary>
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<TriggerCalibrationControl, double>(nameof(Value));

    /// <summary>Identifies the trigger threshold percentage property, 0 to 100.</summary>
    public static readonly StyledProperty<double> ThresholdPercentProperty =
        AvaloniaProperty.Register<TriggerCalibrationControl, double>(nameof(ThresholdPercent));

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(40, 142, 150, 161));
    private static readonly IBrush FillBrush = new SolidColorBrush(Color.FromRgb(61, 174, 233));
    private static readonly IBrush ThresholdBrush = new SolidColorBrush(Color.FromRgb(232, 190, 104));
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromArgb(160, 142, 150, 161)));
    private static readonly IPen ThresholdPen = new Pen(ThresholdBrush, 2);

    static TriggerCalibrationControl()
    {
        AffectsRender<TriggerCalibrationControl>(ValueProperty, ThresholdPercentProperty);
    }

    /// <summary>Gets or sets the trigger travel, 0 to 100.</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Gets or sets the trigger release threshold, 0 to 100.</summary>
    public double ThresholdPercent
    {
        get => GetValue(ThresholdPercentProperty);
        set => SetValue(ThresholdPercentProperty, value);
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

        double trackHeight = Math.Min(height, 14);
        double top = (height - trackHeight) / 2.0;
        var track = new Rect(0.5, top, Math.Max(0, width - 1), Math.Max(1, trackHeight));
        context.FillRectangle(TrackBrush, track);
        context.DrawRectangle(null, BorderPen, track);

        double value = Math.Clamp(Value, 0, 100) / 100.0;
        if (value > 0)
        {
            context.FillRectangle(FillBrush, new Rect(0.5, top, Math.Max(0, (width - 1) * value), trackHeight));
        }

        double threshold = Math.Clamp(ThresholdPercent, 0, 100) / 100.0;
        double thresholdX = 0.5 + ((width - 1) * threshold);
        context.DrawLine(
            ThresholdPen,
            new Point(thresholdX, top - 2),
            new Point(thresholdX, top + trackHeight + 2));
    }
}
