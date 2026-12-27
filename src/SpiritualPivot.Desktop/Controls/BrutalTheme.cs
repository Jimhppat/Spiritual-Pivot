using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>代码构建控件共用的工业新野兽派画刷与字体。</summary>
internal static class BrutalTheme
{
    public static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#0D0D0D"));
    public static readonly IBrush Bone = new SolidColorBrush(Color.Parse("#EFECE3"));
    public static readonly IBrush Deck = new SolidColorBrush(Color.Parse("#F7F5EE"));
    public static readonly IBrush Acid = new SolidColorBrush(Color.Parse("#D9FF00"));
    public static readonly IBrush White = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static readonly IBrush Signal = new SolidColorBrush(Color.Parse("#FF4D00"));
    public static readonly IBrush Separator = new SolidColorBrush(Color.Parse("#CFCBC0"));
    public static readonly IBrush DangerSurface = new SolidColorBrush(Color.Parse("#F3D9D6"));
    public static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#C81E1E"));
    public static readonly FontFamily DisplayFont = new("Bahnschrift, Microsoft YaHei UI");
    public static FontFamily MonoFont { get; } = new("Consolas");
    public static Cursor HandCursor { get; } = new(StandardCursorType.Hand);

    public static readonly IBrush IdleHazard = CreateHazardStripeBrush(Color.Parse("#D9FF00"), Color.Parse("#0D0D0D"));
    public static readonly IBrush ActiveHazard = CreateHazardStripeBrush(Color.Parse("#FF4D00"), Color.Parse("#0D0D0D"));

    private static DrawingBrush CreateHazardStripeBrush(Color accent, Color ink)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(ink),
            Geometry = new RectangleGeometry(new Rect(0, 0, 12, 12))
        });

        var stripe = new StreamGeometry();
        using (var ctx = stripe.Open())
        {
            ctx.BeginFigure(new Point(0, 6), isFilled: true);
            ctx.LineTo(new Point(6, 0));
            ctx.LineTo(new Point(12, 0));
            ctx.LineTo(new Point(0, 12));
            ctx.EndFigure(isClosed: true);

            ctx.BeginFigure(new Point(6, 12), isFilled: true);
            ctx.LineTo(new Point(12, 6));
            ctx.LineTo(new Point(12, 12));
            ctx.EndFigure(isClosed: true);
        }

        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(accent), Geometry = stripe });
        return new DrawingBrush
        {
            Drawing = group,
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            SourceRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute)
        };
    }
}
