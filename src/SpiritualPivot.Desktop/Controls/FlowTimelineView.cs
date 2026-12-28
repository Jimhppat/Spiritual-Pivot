using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>配方多阶段运行时间轴控件，支持硬框渲染与交互选中。</summary>
public sealed class FlowTimelineView : Control
{
    public static readonly StyledProperty<RecipeTimeline?> TimelineProperty =
        AvaloniaProperty.Register<FlowTimelineView, RecipeTimeline?>(nameof(Timeline));

    public static readonly StyledProperty<int> SelectedStageIndexProperty =
        AvaloniaProperty.Register<FlowTimelineView, int>(nameof(SelectedStageIndex), defaultValue: -1);

    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<FlowTimelineView, bool>(nameof(IsInteractive));

    private static readonly Pen InkBorder = new(BrutalTheme.Ink, 2);
    private static readonly Pen ThinInk = new(BrutalTheme.Ink, 1.5);
    private static readonly Pen GridPen = new(BrutalTheme.Separator, 1);
    private static readonly Pen SelectPen = new(BrutalTheme.Signal, 2.5);
    private static readonly Typeface LabelFace = new(BrutalTheme.DisplayFont, FontStyle.Normal, FontWeight.ExtraBold);
    private static readonly Typeface MonoFace = new(BrutalTheme.MonoFont, FontStyle.Normal, FontWeight.Bold);
    private readonly Dictionary<(string Text, double Size, bool Mono, IBrush Brush), FormattedText> _textCache = [];

    static FlowTimelineView()
    {
        AffectsMeasure<FlowTimelineView>(TimelineProperty);
        AffectsRender<FlowTimelineView>(TimelineProperty, SelectedStageIndexProperty, IsInteractiveProperty);
    }

    public event Action<int>? StageClicked;

    public RecipeTimeline? Timeline
    {
        get => GetValue(TimelineProperty);
        set => SetValue(TimelineProperty, value);
    }

    public int SelectedStageIndex
    {
        get => GetValue(SelectedStageIndexProperty);
        set => SetValue(SelectedStageIndexProperty, value);
    }

    public bool IsInteractive
    {
        get => GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsInteractiveProperty) Cursor = IsInteractive ? BrutalTheme.HandCursor : Cursor.Default;
        else if (change.Property == TimelineProperty) _textCache.Clear();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive || Timeline is not { HasContent: true } timeline) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var index = TimelineLayout.HitTestStageIndex(timeline, e.GetPosition(this), Bounds.Width, Bounds.Height);
        if (index < 0) return;
        StageClicked?.Invoke(index);
        e.Handled = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Timeline is not { HasContent: true } timeline) return default;
        var width = !double.IsFinite(availableSize.Width) || availableSize.Width <= 0 ? 640 : availableSize.Width;
        return new Size(width, TimelineLayout.MeasureHeight(timeline));
    }

    public override void Render(DrawingContext context)
    {
        if (Timeline is not { HasContent: true } timeline) return;
        var (totalWidth, totalHeight) = (Bounds.Width, Bounds.Height);
        if (!double.IsFinite(totalWidth) || !double.IsFinite(totalHeight)
            || totalWidth <= TimelineLayout.LabelWidth + TimelineLayout.OuterPad * 2 + 8 || totalHeight <= TimelineLayout.RulerHeight + 4)
            return;

        context.DrawRectangle(BrutalTheme.White, InkBorder, new Rect(1, 1, totalWidth - 2, totalHeight - 2));
        context.DrawLine(InkBorder, new Point(TimelineLayout.LabelWidth, 1), new Point(TimelineLayout.LabelWidth, totalHeight - 1));

        var plotLeft = TimelineLayout.LabelWidth + TimelineLayout.OuterPad;
        var plotRight = totalWidth - TimelineLayout.OuterPad;
        var plotWidth = plotRight - plotLeft;
        if (!double.IsFinite(plotWidth) || plotWidth <= 4) return;

        var span = timeline.ExpandedDurationSeconds;
        DrawRuler(context, plotLeft, plotRight, totalHeight, span);

        var y = TimelineLayout.OuterPad + TimelineLayout.RulerHeight;
        if (timeline.Groups.Count > 0)
        {
            DrawGroupsRow(context, timeline.Groups, y, plotLeft, plotWidth, span);
            y += TimelineLayout.GroupRowHeight + TimelineLayout.RowGap;
        }
        var stagesTop = y;
        DrawStagesRow(context, timeline.Stages, y, plotLeft, plotWidth, span);
        y += TimelineLayout.StageRowHeight + TimelineLayout.RowGap;

        foreach (var rail in timeline.Rails)
        {
            DrawRailRow(context, rail, timeline.Stages, y, plotLeft, plotWidth, span);
            y += TimelineLayout.RailRowHeight + TimelineLayout.RowGap;
        }

        DrawSelectionHighlight(context, timeline, stagesTop, y - TimelineLayout.RowGap, plotLeft, plotWidth, span);
    }

    private void DrawRuler(DrawingContext context, double plotLeft, double plotRight, double totalHeight, double span)
    {
        var plotWidth = plotRight - plotLeft;
        var headerBottom = TimelineLayout.OuterPad + TimelineLayout.RulerHeight - 2;
        context.DrawLine(ThinInk, new Point(1, headerBottom), new Point(plotRight + TimelineLayout.OuterPad - 1, headerBottom));

        var title = GetText("轨道", 12, mono: false, BrutalTheme.Ink);
        context.DrawText(title, new Point(10, TimelineLayout.OuterPad + (TimelineLayout.RulerHeight - title.Height) * 0.5 - 2));

        if (!(span > 0) || !double.IsFinite(span))
        {
            var zero = GetText("0s", 11, mono: true, BrutalTheme.Ink);
            context.DrawText(zero, new Point(plotLeft, TimelineLayout.OuterPad + (TimelineLayout.RulerHeight - zero.Height) * 0.5 - 2));
            return;
        }

        for (var i = 0; i <= 4; i++)
        {
            var ratio = i * 0.25;
            var x = plotLeft + plotWidth * ratio;
            context.DrawLine(GridPen, new Point(x, headerBottom), new Point(x, totalHeight - 2));
            var tick = GetText(TimelineLayout.FormatTick(span * ratio), 11, mono: true, BrutalTheme.Ink);
            var tx = Math.Clamp(x - tick.Width * 0.5, plotLeft, Math.Max(plotLeft, plotRight - tick.Width));
            context.DrawText(tick, new Point(tx, TimelineLayout.OuterPad + (TimelineLayout.RulerHeight - tick.Height) * 0.5 - 2));
        }
    }

    private void DrawGroupsRow(DrawingContext context, IReadOnlyList<RecipeTimelineGroup> groups, double y, double plotLeft, double plotWidth, double span)
    {
        DrawRowLabel(context, "时序组", y, TimelineLayout.GroupRowHeight, plotLeft + plotWidth + TimelineLayout.OuterPad - 1);
        var (top, height) = (y + 3, TimelineLayout.GroupRowHeight - 6);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var x1 = TimelineLayout.MapX(group.StartSeconds, span, plotLeft, plotWidth);
            var x2 = TimelineLayout.MapX(group.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && group.DurationSeconds > 0 && width >= 2)
            {
                var (fill, fg) = i % 2 == 0 ? (BrutalTheme.Ink, BrutalTheme.Acid) : (BrutalTheme.Deck, BrutalTheme.Ink);
                context.DrawRectangle(fill, InkBorder, new Rect(x1, top, width, height));
                if (group.IsClipped)
                    context.DrawRectangle(fg, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                if (width >= 32)
                    DrawCenteredFit(context, x1, top, width, height, fg,
                        $"#{group.Index} {group.GroupName} · {StepParameters.FormatDuration(group.DurationSeconds)}",
                        $"#{group.Index} {group.GroupName}", $"#{group.Index}");
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 3), top, 3, height));
            }
        }
    }

    private void DrawStagesRow(DrawingContext context, IReadOnlyList<RecipeTimelineStage> stages, double y, double plotLeft, double plotWidth, double span)
    {
        DrawRowLabel(context, "时序", y, TimelineLayout.StageRowHeight, plotLeft + plotWidth + TimelineLayout.OuterPad - 1);
        var (top, height) = (y + 3, TimelineLayout.StageRowHeight - 6);
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var x1 = TimelineLayout.MapX(stage.StartSeconds, span, plotLeft, plotWidth);
            var x2 = TimelineLayout.MapX(stage.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && stage.DurationSeconds > 0 && width >= 2)
            {
                var fill = i % 2 == 0 ? BrutalTheme.Bone : BrutalTheme.Deck;
                context.DrawRectangle(fill, ThinInk, new Rect(x1, top, width, height));
                if (stage.IsClipped)
                    context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                if (width >= 32)
                    DrawCenteredFit(context, x1, top, width, height, BrutalTheme.Ink,
                        $"#{stage.Index} {stage.PackName} · {StepParameters.FormatDuration(stage.DurationSeconds)}",
                        $"#{stage.Index} {stage.PackName}", $"#{stage.Index}");
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 2), top, 2, height));
            }
        }
    }

    private void DrawRailRow(DrawingContext context, RecipeTimelineRail rail, IReadOnlyList<RecipeTimelineStage> stages, double y, double plotLeft, double plotWidth, double span)
    {
        DrawRowLabel(context, rail.Category, y, TimelineLayout.RailRowHeight, plotLeft + plotWidth + TimelineLayout.OuterPad - 1);
        var fill = TrackFill(rail.FunctionCode);
        var (top, height) = (y + 3, TimelineLayout.RailRowHeight - 6);
        foreach (var stage in stages)
        {
            var x1 = TimelineLayout.MapX(stage.StartSeconds, span, plotLeft, plotWidth);
            var x2 = TimelineLayout.MapX(stage.EndSeconds, span, plotLeft, plotWidth);
            var width = x2 - x1;
            if (span > 0 && stage.DurationSeconds > 0 && width >= 2)
            {
                context.DrawRectangle(fill, InkBorder, new Rect(x1, top, width, height));
                if (stage.IsClipped)
                    context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Max(x1, x2 - 3), top, 3, height));
                if (stage.RailSummaries.TryGetValue(rail.FunctionCode, out var summary) && width >= 48)
                    DrawCenteredFit(context, x1, top, width, height, BrutalTheme.Ink, summary);
            }
            else
            {
                context.DrawRectangle(BrutalTheme.Ink, null, new Rect(Math.Min(x1, plotLeft + plotWidth - 3), top, 3, height));
            }
        }
    }

    private void DrawSelectionHighlight(DrawingContext context, RecipeTimeline timeline, double stagesTop, double bottom, double plotLeft, double plotWidth, double span)
    {
        if (SelectedStageIndex < 0 || SelectedStageIndex >= timeline.Stages.Count) return;
        var stage = timeline.Stages[SelectedStageIndex];
        var x1 = TimelineLayout.MapX(stage.StartSeconds, span, plotLeft, plotWidth);
        var x2 = TimelineLayout.MapX(stage.EndSeconds, span, plotLeft, plotWidth);
        var width = Math.Max(4, x2 - x1);
        var clampedX = Math.Min(x1, plotLeft + plotWidth - width);
        var markerY = TimelineLayout.OuterPad + TimelineLayout.RulerHeight - 5;
        context.DrawRectangle(BrutalTheme.Signal, null, new Rect(clampedX, markerY, width, 4));
        context.DrawRectangle(null, SelectPen, new Rect(clampedX, stagesTop + 1, width, Math.Max(4, bottom - stagesTop - 2)));
    }

    private bool DrawCenteredFit(DrawingContext context, double x, double top, double width, double height, IBrush foreground, string candidate)
    {
        var text = GetText(candidate, 10, mono: true, foreground);
        if (text.Width + 8 > width) return false;
        context.DrawText(text, new Point(x + (width - text.Width) * 0.5, top + (height - text.Height) * 0.5));
        return true;
    }

    private void DrawCenteredFit(DrawingContext context, double x, double top, double width, double height, IBrush foreground, string first, string second, string third)
    {
        if (DrawCenteredFit(context, x, top, width, height, foreground, first)) return;
        if (DrawCenteredFit(context, x, top, width, height, foreground, second)) return;
        DrawCenteredFit(context, x, top, width, height, foreground, third);
    }

    private void DrawRowLabel(DrawingContext context, string text, double y, double height, double rightEdge)
    {
        var label = GetText(text, 12, mono: false, BrutalTheme.Ink);
        context.DrawText(label, new Point(10, y + (height - label.Height) * 0.5));
        context.DrawLine(GridPen, new Point(1, y + height + TimelineLayout.RowGap * 0.5), new Point(rightEdge, y + height + TimelineLayout.RowGap * 0.5));
    }

    private FormattedText GetText(string text, double size, bool mono, IBrush brush)
    {
        var key = (text, size, mono, brush);
        if (_textCache.TryGetValue(key, out var cached)) return cached;
        if (_textCache.Count > 1024) _textCache.Clear();
        var created = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, mono ? MonoFace : LabelFace, size, brush);
        _textCache[key] = created;
        return created;
    }

    private static IBrush TrackFill(string functionCode) =>
        functionCode == FlowFunctions.Power.Code ? BrutalTheme.Acid
        : functionCode == FlowFunctions.Load.Code ? BrutalTheme.Signal
        : functionCode == FlowFunctions.Plc.Code || functionCode.StartsWith($"{FlowFunctions.Plc.Code}:", StringComparison.Ordinal) ? BrutalTheme.Separator
        : BrutalTheme.Bone;
}
