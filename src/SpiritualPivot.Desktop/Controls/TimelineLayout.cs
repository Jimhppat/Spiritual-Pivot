using System.Globalization;
using Avalonia;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>运行时间轴几何布局、刻度格式化与点击命中测试。</summary>
internal static class TimelineLayout
{
    public const double LabelWidth = 104;
    public const double RulerHeight = 24;
    public const double GroupRowHeight = 26;
    public const double StageRowHeight = 28;
    public const double RailRowHeight = 26;
    public const double RowGap = 4;
    public const double OuterPad = 8;

    public static double MeasureHeight(RecipeTimeline timeline)
    {
        var groupsHeight = timeline.Groups.Count > 0 ? GroupRowHeight + RowGap : 0;
        var rowsHeight = groupsHeight + (StageRowHeight + RowGap) + timeline.Rails.Count * (RailRowHeight + RowGap);
        return OuterPad * 2 + RulerHeight + rowsHeight;
    }

    public static double StagesRowTop(RecipeTimeline timeline) =>
        OuterPad + RulerHeight + (timeline.Groups.Count > 0 ? GroupRowHeight + RowGap : 0);

    public static double MapX(double seconds, double span, double plotLeft, double plotWidth) =>
        !(span > 0) || !double.IsFinite(span) || !double.IsFinite(seconds)
            ? plotLeft
            : plotLeft + Math.Clamp(seconds / span, 0, 1) * plotWidth;

    public static string FormatTick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "0s";
        if (seconds < 1) return $"{Math.Round(seconds * 1000, 1).ToString("G", CultureInfo.InvariantCulture)}ms";
        if (seconds < 60) return $"{Math.Round(seconds, 1).ToString("G", CultureInfo.InvariantCulture)}s";
        if (seconds < 3600) return $"{Math.Round(seconds / 60, 1).ToString("G", CultureInfo.InvariantCulture)}m";
        return $"{Math.Round(seconds / 3600, 1).ToString("G", CultureInfo.InvariantCulture)}h";
    }

    public static int HitTestStageIndex(RecipeTimeline timeline, Point point, double totalWidth, double totalHeight)
    {
        if (timeline.Stages.Count == 0 || !double.IsFinite(point.X) || !double.IsFinite(point.Y)
            || !double.IsFinite(totalWidth) || !double.IsFinite(totalHeight)) return -1;
        var plotLeft = LabelWidth + OuterPad;
        var plotRight = totalWidth - OuterPad;
        var plotWidth = plotRight - plotLeft;
        var bodyTop = OuterPad + RulerHeight;
        if (!(plotWidth > 4) || point.X < plotLeft || point.X > plotRight || point.Y < bodyTop || point.Y > totalHeight)
            return -1;

        var span = timeline.ExpandedDurationSeconds;
        var stagesTop = StagesRowTop(timeline);
        if (timeline.Groups.Count > 0 && point.Y < stagesTop)
            return HitTestGroupFirstStage(timeline, point.X, plotLeft, plotWidth, span);
        return FindStageAtX(timeline.Stages, point.X, plotLeft, plotWidth, span);
    }

    private static int HitTestGroupFirstStage(
        RecipeTimeline timeline,
        double x,
        double plotLeft,
        double plotWidth,
        double span)
    {
        var groupIdx = FindGroupAtX(timeline.Groups, x, plotLeft, plotWidth, span);
        if (groupIdx < 0) return -1;
        var group = timeline.Groups[groupIdx];
        for (var i = 0; i < timeline.Stages.Count; i++)
        {
            var stage = timeline.Stages[i];
            var inWindow = group.DurationSeconds <= 0
                ? stage.StartSeconds <= group.EndSeconds + 1e-6
                : stage.StartSeconds < group.EndSeconds - 1e-9;
            if (stage.GroupIndex == group.Index && stage.StartSeconds >= group.StartSeconds - 1e-6 && inWindow)
                return i;
        }
        for (var i = 0; i < timeline.Stages.Count; i++)
            if (timeline.Stages[i].GroupIndex == group.Index) return i;
        return -1;
    }

    private static int FindGroupAtX(
        IReadOnlyList<RecipeTimelineGroup> groups,
        double x,
        double plotLeft,
        double plotWidth,
        double span)
    {
        var best = -1;
        var bestDist = double.PositiveInfinity;
        for (var i = 0; i < groups.Count; i++)
        {
            var x1 = MapX(groups[i].StartSeconds, span, plotLeft, plotWidth);
            var x2 = MapX(groups[i].EndSeconds, span, plotLeft, plotWidth);
            if (x >= x1 && x <= x2) return i;
            var dist = Math.Abs(x - (x1 + x2) * 0.5);
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        return best;
    }

    private static int FindStageAtX(
        IReadOnlyList<RecipeTimelineStage> stages,
        double x,
        double plotLeft,
        double plotWidth,
        double span)
    {
        var best = 0;
        var bestDist = double.PositiveInfinity;
        for (var i = 0; i < stages.Count; i++)
        {
            var x1 = MapX(stages[i].StartSeconds, span, plotLeft, plotWidth);
            var x2 = MapX(stages[i].EndSeconds, span, plotLeft, plotWidth);
            if (x >= x1 && x <= x2) return i;
            var dist = Math.Abs(x - (x1 + x2) * 0.5);
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        return best;
    }
}
