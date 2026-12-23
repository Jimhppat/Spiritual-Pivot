using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>胶囊滑块的单个分段宿主机与几何定位工具。</summary>
internal sealed record CapsuleSegmentHost(Border Container, TextBlock Label, Border? Divider);

internal static class CapsuleSliderGeometry
{
    public static CapsuleSegmentHost BuildSegment(string text, bool isCompact, double thumbHeight, bool showDivider)
    {
        var label = new TextBlock
        {
            Text = text,
            FontFamily = BrutalTheme.DisplayFont,
            FontSize = isCompact ? 12 : 13,
            FontWeight = FontWeight.ExtraBold,
            LetterSpacing = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = BrutalTheme.Ink
        };

        Border? divider = showDivider
            ? new Border
            {
                Width = 1.5,
                Height = 14,
                Background = BrutalTheme.Separator,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            }
            : null;

        var cellGrid = new Grid();
        if (divider is not null) cellGrid.Children.Add(divider);
        cellGrid.Children.Add(label);

        var container = new Border
        {
            Height = thumbHeight,
            Padding = new Thickness(isCompact ? 14 : 20, 0),
            Background = Brushes.Transparent,
            Child = cellGrid
        };

        return new CapsuleSegmentHost(container, label, divider);
    }

    public static int HitTestSegment(IReadOnlyList<CapsuleSegmentHost> segments, double x)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            var bounds = segments[i].Container.Bounds;
            if (x >= bounds.X && x <= bounds.Right) return i;
        }

        return FindNearestSegment(segments, x);
    }

    public static int FindNearestSegment(IReadOnlyList<CapsuleSegmentHost> segments, double centerX)
    {
        var nearest = 0;
        var minDist = double.PositiveInfinity;
        for (var i = 0; i < segments.Count; i++)
        {
            var bounds = segments[i].Container.Bounds;
            var dist = Math.Abs(centerX - (bounds.X + bounds.Width / 2.0));
            if (dist < minDist) (minDist, nearest) = (dist, i);
        }

        return nearest;
    }

    public static double InterpolateSegmentWidth(IReadOnlyList<CapsuleSegmentHost> segments, double left)
    {
        if (segments.Count == 1) return segments[0].Container.Bounds.Width;

        for (var i = 0; i < segments.Count - 1; i++)
        {
            var a = segments[i].Container.Bounds;
            var b = segments[i + 1].Container.Bounds;
            if (left >= a.X && left <= b.X)
                return a.Width + (b.Width - a.Width) * ((left - a.X) / Math.Max(1.0, b.X - a.X));
        }

        return segments[^1].Container.Bounds.Width;
    }
}
