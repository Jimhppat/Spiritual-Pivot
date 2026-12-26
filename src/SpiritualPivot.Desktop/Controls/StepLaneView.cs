using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>一行中的竖线：实心头为开始，空心尾为结束。</summary>
public sealed class StepLaneView : Control
{
    private const double BarWidth = 16;
    private const double CapWidth = 26;
    private const double CapHeight = 12;
    private static readonly IPen Edge = new Pen(BrutalTheme.Ink, 2);

    public static readonly StyledProperty<LaneShape> ShapeProperty = AvaloniaProperty.Register<StepLaneView, LaneShape>(nameof(Shape));
    public static readonly StyledProperty<bool> IsLinkedProperty = AvaloniaProperty.Register<StepLaneView, bool>(nameof(IsLinked));
    public static readonly StyledProperty<bool> IsMarkedProperty = AvaloniaProperty.Register<StepLaneView, bool>(nameof(IsMarked));

    static StepLaneView() => AffectsRender<StepLaneView>(ShapeProperty, IsLinkedProperty, IsMarkedProperty);

    public LaneShape Shape
    {
        get => GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    public bool IsLinked
    {
        get => GetValue(IsLinkedProperty);
        set => SetValue(IsLinkedProperty, value);
    }

    /// <summary>所在行已选中，底色已是信号橙。</summary>
    public bool IsMarked
    {
        get => GetValue(IsMarkedProperty);
        set => SetValue(IsMarkedProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Shape == LaneShape.None) return;
        var (middle, center) = (Bounds.Height / 2, Bounds.Width / 2);
        var (top, bottom) = (Shape == LaneShape.Start ? middle : 0, Shape == LaneShape.End ? middle : Bounds.Height);
        var (left, right) = (center - BarWidth / 2, center + BarWidth / 2);
        var fill = !IsLinked ? BrutalTheme.Bone : IsMarked ? BrutalTheme.White : BrutalTheme.Signal;
        context.FillRectangle(fill, new Rect(left, top, BarWidth, bottom - top));
        context.DrawLine(Edge, new Point(left, top), new Point(left, bottom));
        context.DrawLine(Edge, new Point(right, top), new Point(right, bottom));
        if (Shape == LaneShape.Through) return;
        context.DrawRectangle(Shape == LaneShape.Start ? BrutalTheme.Ink : BrutalTheme.White, Edge,
            new Rect(center - CapWidth / 2, middle - CapHeight / 2, CapWidth, CapHeight));
    }
}
