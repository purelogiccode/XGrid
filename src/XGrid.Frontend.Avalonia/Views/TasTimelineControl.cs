using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Draws the TAS timeline: frame ruler, four pad lanes, markers, selection and
/// scrub playhead. It renders recorded input metadata only; it never touches
/// or displays the emulated picture.
/// </summary>
public sealed class TasTimelineControl : Control
{
    /// <summary>Identifies the recording document property.</summary>
    public static readonly StyledProperty<InputRecordingDocument?> DocumentProperty =
        AvaloniaProperty.Register<TasTimelineControl, InputRecordingDocument?>(nameof(Document));

    /// <summary>Identifies the two-way scrub cursor property.</summary>
    public static readonly StyledProperty<int> CursorFrameProperty =
        AvaloniaProperty.Register<TasTimelineControl, int>(
            nameof(CursorFrame),
            defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Identifies the selection start property.</summary>
    public static readonly StyledProperty<int> SelectionStartFrameProperty =
        AvaloniaProperty.Register<TasTimelineControl, int>(nameof(SelectionStartFrame));

    /// <summary>Identifies the selection end property.</summary>
    public static readonly StyledProperty<int> SelectionEndFrameProperty =
        AvaloniaProperty.Register<TasTimelineControl, int>(nameof(SelectionEndFrame));

    /// <summary>Identifies the revision property used to force a redraw.</summary>
    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<TasTimelineControl, int>(nameof(Revision));

    private const double LabelWidth = 44;
    private const double RightPadding = 10;
    private const double RulerHeight = 22;
    private const double LaneHeight = 36;
    private const double LaneGap = 4;

    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.FromRgb(20, 21, 24));
    private static readonly IBrush InsetBrush = new SolidColorBrush(Color.FromRgb(20, 22, 26));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(231, 233, 236));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.FromRgb(142, 150, 161));
    private static readonly IBrush CursorBrush = new SolidColorBrush(Color.FromRgb(255, 255, 255));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.FromRgb(61, 174, 233));
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.FromArgb(42, 61, 174, 233));
    private static readonly IBrush MarkerBrush = new SolidColorBrush(Color.FromRgb(232, 190, 104));
    private static readonly IBrush[] PadBrushes =
    [
        new SolidColorBrush(Color.FromRgb(61, 174, 233)),
        new SolidColorBrush(Color.FromRgb(107, 217, 140)),
        new SolidColorBrush(Color.FromRgb(232, 190, 104)),
        new SolidColorBrush(Color.FromRgb(214, 129, 214)),
    ];
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromRgb(50, 53, 59)));
    private static readonly IPen CursorPen = new Pen(CursorBrush, 1.5);
    private static readonly IPen MarkerPen = new Pen(MarkerBrush, 1.5);

    static TasTimelineControl()
    {
        AffectsRender<TasTimelineControl>(
            DocumentProperty,
            CursorFrameProperty,
            SelectionStartFrameProperty,
            SelectionEndFrameProperty,
            RevisionProperty);
    }

    /// <summary>Gets or sets the document to draw.</summary>
    public InputRecordingDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>Gets or sets the scrub cursor frame.</summary>
    public int CursorFrame
    {
        get => GetValue(CursorFrameProperty);
        set => SetValue(CursorFrameProperty, value);
    }

    /// <summary>Gets or sets the first selected frame.</summary>
    public int SelectionStartFrame
    {
        get => GetValue(SelectionStartFrameProperty);
        set => SetValue(SelectionStartFrameProperty, value);
    }

    /// <summary>Gets or sets the last selected frame.</summary>
    public int SelectionEndFrame
    {
        get => GetValue(SelectionEndFrameProperty);
        set => SetValue(SelectionEndFrameProperty, value);
    }

    /// <summary>Gets or sets a counter that forces a redraw after edits.</summary>
    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Document is null)
        {
            return;
        }

        e.Pointer.Capture(this);
        UpdateCursor(e.GetPosition(this));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer.Captured, this) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            UpdateCursor(e.GetPosition(this));
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ReferenceEquals(e.Pointer.Captured, this))
        {
            e.Pointer.Capture(null);
        }
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        Rect bounds = new(Bounds.Size);
        context.FillRectangle(BackgroundBrush, bounds);
        if (Document is not { } document)
        {
            return;
        }

        double timelineLeft = LabelWidth;
        double timelineWidth = Math.Max(1, bounds.Width - LabelWidth - RightPadding);
        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        double MapX(double frame)
        {
            double ratio = frameCount <= 1 ? 0 : Math.Clamp(frame / (frameCount - 1), 0, 1);
            return timelineLeft + (ratio * timelineWidth);
        }

        DrawRuler(context, frameCount, timelineLeft, timelineWidth);
        double lanesTop = RulerHeight + 4;

        if (SelectionEndFrame > SelectionStartFrame)
        {
            double left = MapX(SelectionStartFrame);
            double right = MapX(SelectionEndFrame);
            double height = (4 * LaneHeight) + (3 * LaneGap);
            context.FillRectangle(
                SelectionBrush,
                new Rect(left, lanesTop, Math.Max(1, right - left), height));
        }

        for (int pad = 0; pad < InputRecordingFile.PadCount; pad++)
        {
            double laneTop = lanesTop + (pad * (LaneHeight + LaneGap));
            Rect lane = new(timelineLeft, laneTop, timelineWidth, LaneHeight);
            context.FillRectangle(InsetBrush, lane);
            context.DrawRectangle(null, GridPen, lane);
            DrawText(context, "P" + (pad + 1).ToString(CultureInfo.InvariantCulture), 8, laneTop + 11, 11, MutedBrush);
            DrawPadLane(context, document, pad, frameCount, timelineLeft, timelineWidth, laneTop, MapX);
        }

        double lanesBottom = lanesTop + (4 * LaneHeight) + (3 * LaneGap);
        foreach (InputRecordingMarker marker in document.Markers)
        {
            double x = MapX(Math.Min(marker.Frame, (ulong)Math.Max(0, frameCount - 1)));
            context.DrawLine(MarkerPen, new Point(x, RulerHeight - 4), new Point(x, lanesBottom));
            context.FillRectangle(MarkerBrush, new Rect(x - 3, RulerHeight - 8, 6, 6));
            if (!string.IsNullOrWhiteSpace(marker.Label))
            {
                DrawText(context, marker.Label, x + 5, RulerHeight - 14, 10, MarkerBrush);
            }
        }

        int cursor = Math.Clamp(CursorFrame, 0, Math.Max(0, frameCount - 1));
        double cursorX = MapX(cursor);
        context.DrawLine(CursorPen, new Point(cursorX, RulerHeight - 4), new Point(cursorX, lanesBottom + 4));
        context.FillRectangle(AccentBrush, new Rect(cursorX - 4, 1, 8, 7));
        DrawText(
            context,
            cursor.ToString(CultureInfo.InvariantCulture),
            Math.Min(cursorX + 6, Math.Max(timelineLeft, bounds.Width - 58)),
            3,
            10,
            TextBrush);
    }

    private static void DrawRuler(
        DrawingContext context,
        int frameCount,
        double left,
        double width)
    {
        context.FillRectangle(InsetBrush, new Rect(left, 0, width, RulerHeight - 4));
        int step = Math.Max(1, frameCount / 10);
        int magnitude = 1;
        while (magnitude < step)
        {
            magnitude *= 10;
        }

        step = magnitude;
        if (frameCount > 0 && step > frameCount)
        {
            step = Math.Max(1, frameCount / 4);
        }

        for (int frame = 0; frame <= frameCount - 1; frame += step)
        {
            double ratio = frameCount <= 1 ? 0 : (double)frame / (frameCount - 1);
            double x = left + (ratio * width);
            context.DrawLine(GridPen, new Point(x, RulerHeight - 10), new Point(x, RulerHeight - 4));
            DrawText(context, frame.ToString(CultureInfo.InvariantCulture), x + 3, 2, 10, MutedBrush);
        }

        DrawText(
            context,
            frameCount.ToString(CultureInfo.InvariantCulture) + "f",
            Math.Max(left, left + width - 42),
            2,
            10,
            MutedBrush);
    }

    private static void DrawPadLane(
        DrawingContext context,
        InputRecordingDocument document,
        int pad,
        int frameCount,
        double left,
        double width,
        double laneTop,
        Func<double, double> mapX)
    {
        IBrush padBrush = PadBrushes[pad % PadBrushes.Length];
        InputPadState[] pads = document.StateAtFrame(0);
        InputPadState current = pads[pad];
        int segmentStart = 0;
        bool any = false;

        foreach (InputRecordingSample sample in document.Samples)
        {
            ulong relative = sample.Frame >= document.StartFrame ? sample.Frame - document.StartFrame : 0;
            int frame = (int)Math.Clamp(relative, 0UL, (ulong)Math.Max(0, frameCount - 1));
            if (frame <= segmentStart && current == sample.GetPad(pad))
            {
                continue;
            }

            if (current.IsActive && frame > segmentStart)
            {
                DrawBlock(context, left, width, laneTop, segmentStart, frame, frameCount, padBrush);
                any = true;
            }

            current = sample.GetPad(pad);
            segmentStart = frame;
        }

        if (current.IsActive && frameCount > 1 && segmentStart < frameCount - 1)
        {
            DrawBlock(context, left, width, laneTop, segmentStart, frameCount - 1, frameCount, padBrush);
            any = true;
        }

        if (!any)
        {
            return;
        }

        double step = width / Math.Max(1, frameCount - 1);
        _ = mapX;
        _ = step;
    }

    private static void DrawBlock(
        DrawingContext context,
        double left,
        double width,
        double laneTop,
        int startFrame,
        int endFrame,
        int frameCount,
        IBrush brush)
    {
        double startRatio = frameCount <= 1 ? 0 : Math.Clamp((double)startFrame / (frameCount - 1), 0, 1);
        double endRatio = frameCount <= 1 ? 1 : Math.Clamp((double)endFrame / (frameCount - 1), 0, 1);
        double x = left + (startRatio * width);
        double w = Math.Max(2, (endRatio - startRatio) * width);
        context.FillRectangle(brush, new Rect(x, laneTop + 8, w, LaneHeight - 16));
    }

    private static void DrawText(
        DrawingContext context,
        string text,
        double x,
        double y,
        double size,
        IBrush brush)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            size,
            brush);
        context.DrawText(formatted, new Point(x, y));
    }

    private void UpdateCursor(Point position)
    {
        if (Document is not { } document)
        {
            return;
        }

        int frameCount = (int)Math.Clamp(document.FrameCount, 1UL, int.MaxValue);
        double timelineLeft = LabelWidth;
        double timelineWidth = Math.Max(1, Bounds.Width - LabelWidth - RightPadding);
        double ratio = Math.Clamp((position.X - timelineLeft) / timelineWidth, 0, 1);
        int frame = frameCount <= 1 ? 0 : (int)Math.Round(ratio * (frameCount - 1));
        CursorFrame = frame;
    }
}
