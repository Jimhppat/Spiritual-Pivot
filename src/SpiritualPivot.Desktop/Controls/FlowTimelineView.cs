using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>配方多阶段运行时间轴控件，工业新野兽派硬框渲染。</summary>
public sealed class FlowTimelineView : Control
{
    public static readonly StyledProperty<RecipeTimeline?> TimelineProperty =
        AvaloniaProperty.Register<FlowTimelineView, RecipeTimeline?>(nameof(Timeline));

    private const double LabelWidth = 84;
    private const double RulerHeight = 24;
    private const double GroupRowHeight = 26;
    private const double StageRowHeight = 28;
    private const double RailRowHeight = 26;
    private const double RowGap = 4;
    private const double OuterPad = 8;

    private static readonly Pen InkBorder = new(BrutalTheme.Ink, 2);
    private static readonly Pen ThinInk = new(BrutalTheme.Ink, 1.5);
    private static readonly Pen GridPen = new(BrutalTheme.Separator, 1);
    private static readonly Typeface LabelFace = new(BrutalTheme.DisplayFont, FontStyle.Normal, FontWeight.ExtraBold);
    private static readonly Typeface MonoFace = new("Consolas", FontStyle.Normal, FontWeight.Bold);

    static FlowTimelineView()
    {
        AffectsMeasure<FlowTimelineView>(TimelineProperty);
        AffectsRender<FlowTimelineView>(TimelineProperty);
    }

    public RecipeTimeline? Timeline
    {
        get => GetValue(TimelineProperty);
        set => SetValue(TimelineProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Timeline is not { HasContent: true } timeline) return default;
        var groupsHeight = timeline.Groups.Count > 0 ? GroupRowHeight + RowGap : 0;
        var rowsHeight = groupsHeight + (StageRowHeight + RowGap) + timeline.Rails.Count * (RailRowHeight + RowGap);
        var height = OuterPad * 2 + RulerHeight + rowsHeight;
        var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        return new Size(width, height);
    }

    public override void Render(DrawingContext context)
    {
        if (Timeline is not { HasContent: true } timeline) return;
        var totalWidth = Bounds.Width;
        var totalHeight = Bounds.Height;
        if (totalWidth <= LabelWidth + OuterPad * 2 + 8 || totalHeight <= RulerHeight + 4) return;

        context.DrawRectangle(BrutalTheme.White, InkBorder, new Rect(1, 1, totalWidth - 2, totalHeight - 2));
        context.DrawLine(InkBorder, new Point(LabelWidth, 1), new Point(LabelWidth, totalHeight - 1));

        var plotLeft = LabelWidth + OuterPad;
        var plotRight = totalWidth - OuterPad;
        var plotWidth = plotRight - plotLeft;
        if (plotWidth <= 4) return;

        var span = timeline.ExpandedDurationSeconds;
        DrawRuler(context, plotLeft, plotRight, totalHeight, span);

        var y = OuterPad + RulerHeight;
        if (timeline.Groups.Count > 0)
        {
            DrawGroupsRow(context, timeline.Groups, y, plotLeft, plotWidth, span);
            y += GroupRowHeight + RowGap;
        }
        DrawStagesRow(context, timeline.Stages, y, plotLeft, plotWidth, span);
        y += StageRowHeight + RowGap;

        foreach (var rail in timeline.Rails)
        {
            DrawRailRow(context, rail, timeline.Stages, y, plotLeft, plotWidth, span);
            y += RailRowHeight + RowGap;
        }
    }

    private static void DrawRuler(DrawingContext context, double plotLeft, double plotRight, double totalHeight, double span)
    {
        var plotWidth = plotRight - plotLeft;
        var headerBottom = OuterPad + RulerHeight - 2;
        context.DrawLine(ThinInk, new Point(1, headerBottom), new Point(plotRight + OuterPad - 1, headerBottom));

        var title = MakeText("轨道", LabelFace, 12, BrutalTheme.Ink);
        context.DrawText(title, new Point(10, OuterPad + (RulerHeight - title.Height) * 0.5 - 2));

        if (span <= 0)
        {
            var zero = MakeText("0s", MonoFace, 11, BrutalTheme.Ink);
            context.DrawText(zero, new Point(plotLeft, OuterPad + (RulerHeight - zero.Height) * 0.5 - 2));
            return;
        }

        for (var i = 0; i <= 4; i++)
        {
            var ratio = i * 0.25;
            var x = plotLeft + plotWidth * ratio;
            context.DrawLine(GridPen, new Point(x, headerBottom), new Point(x, totalHeight - 2));
            var tick = MakeText(FormatTick(span * ratio), MonoFace, 11, BrutalTheme.Ink);
            var tx = Math.Clamp(x - tick.Width * 0.5, plotLeft, Math.Max(plotLeft, plotRight - tick.Width));
            context.DrawText(tick, new Point(tx, OuterPad + (RulerHeight - tick.Height) * 0.5 - 2));
        }
    }

    private static void DrawGroupsRow(
        DrawingContext context,
        IReadOnlyList<RecipeTimelineGroup> groups,
        double y,
        double plotLeft,
        double plotWidth,
        double span)
    {
        DrawRowLabel(context, "时序组", y, GroupRowHeight, plotLeft + plotWidth + OuterPad - 1);
        var top = y + 3;
        var height = GroupRowHeight - 6;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var x1 = MapX(group.StartSeconds, span, plotLeft, plotWidth);
            var x2 = MapX(group.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && group.DurationSeconds > 0 && width >= 2)
            {
                var dark = i % 2 == 0;
                var fill = dark ? BrutalTheme.Ink : BrutalTheme.Deck;
                var fg = dark ? BrutalTheme.Acid : BrutalTheme.Ink;
                context.DrawRectangle(fill, InkBorder, new Rect(x1, top, width, height));
                if (group.IsClipped)
                    context.DrawRectangle(fg, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                DrawCenteredFit(context, x1, top, width, height, fg,
                    $"#{group.Index} {group.GroupName} · {StepParameters.FormatDuration(group.DurationSeconds)}",
                    $"#{group.Index} {group.GroupName}",
                    $"#{group.Index}");
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 3), top, 3, height));
            }
        }
    }

    private static void DrawStagesRow(
        DrawingContext context,
        IReadOnlyList<RecipeTimelineStage> stages,
        double y,
        double plotLeft,
        double plotWidth,
        double span)
    {
        DrawRowLabel(context, "时序", y, StageRowHeight, plotLeft + plotWidth + OuterPad - 1);
        var top = y + 3;
        var height = StageRowHeight - 6;
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var x1 = MapX(stage.StartSeconds, span, plotLeft, plotWidth);
            var x2 = MapX(stage.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && stage.DurationSeconds > 0 && width >= 2)
            {
                var fill = i % 2 == 0 ? BrutalTheme.Bone : BrutalTheme.Deck;
                context.DrawRectangle(fill, ThinInk, new Rect(x1, top, width, height));
                if (stage.IsClipped)
                    context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                DrawCenteredFit(context, x1, top, width, height, BrutalTheme.Ink,
                    $"#{stage.Index} {stage.PackName} · {StepParameters.FormatDuration(stage.DurationSeconds)}",
                    $"#{stage.Index} {stage.PackName}",
                    $"#{stage.Index}");
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 2), top, 2, height));
            }
        }
    }

    private static void DrawRailRow(
        DrawingContext context,
        RecipeTimelineRail rail,
        IReadOnlyList<RecipeTimelineStage> stages,
        double y,
        double plotLeft,
        double plotWidth,
        double span)
    {
        DrawRowLabel(context, rail.Category, y, RailRowHeight, plotLeft + plotWidth + OuterPad - 1);
        var fill = TrackFill(rail.FunctionCode);
        var top = y + 3;
        var height = RailRowHeight - 6;
        foreach (var stage in stages)
        {
            var x1 = MapX(stage.StartSeconds, span, plotLeft, plotWidth);
            var x2 = MapX(stage.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && stage.DurationSeconds > 0 && width >= 2)
            {
                context.DrawRectangle(fill, InkBorder, new Rect(x1, top, width, height));
                if (stage.IsClipped)
                    context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                if (stage.RailSummaries.TryGetValue(rail.FunctionCode, out var summary) && width >= 36)
                    DrawCenteredFit(context, x1, top, width, height, BrutalTheme.Ink, summary);
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 3), top, 3, height));
            }
        }
    }

    private static void DrawCenteredFit(
        DrawingContext context,
        double x,
        double top,
        double width,
        double height,
        IBrush foreground,
        params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            var text = MakeText(candidate, MonoFace, 10, foreground);
            if (text.Width + 8 > width) continue;
            context.DrawText(text, new Point(x + (width - text.Width) * 0.5, top + (height - text.Height) * 0.5));
            return;
        }
    }

    private static void DrawRowLabel(DrawingContext context, string text, double y, double height, double rightEdge)
    {
        var label = MakeText(text, LabelFace, 12, BrutalTheme.Ink);
        context.DrawText(label, new Point(10, y + (height - label.Height) * 0.5));
        context.DrawLine(GridPen, new Point(1, y + height + RowGap * 0.5), new Point(rightEdge, y + height + RowGap * 0.5));
    }

    private static IBrush TrackFill(string functionCode) =>
        functionCode == FlowFunctions.Power.Code ? BrutalTheme.Acid
        : functionCode == FlowFunctions.Load.Code ? BrutalTheme.Signal
        : BrutalTheme.Ink;

    private static double MapX(double seconds, double span, double plotLeft, double plotWidth) =>
        span <= 0 || !double.IsFinite(seconds) ? plotLeft : plotLeft + Math.Clamp(seconds / span, 0, 1) * plotWidth;

    private static string FormatTick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "0s";
        if (seconds < 60) return $"{Math.Round(seconds, 1).ToString("G", CultureInfo.InvariantCulture)}s";
        if (seconds < 3600) return $"{Math.Round(seconds / 60, 1).ToString("G", CultureInfo.InvariantCulture)}m";
        return $"{Math.Round(seconds / 3600, 1).ToString("G", CultureInfo.InvariantCulture)}h";
    }

    private static FormattedText MakeText(string text, Typeface typeface, double size, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush);
}
