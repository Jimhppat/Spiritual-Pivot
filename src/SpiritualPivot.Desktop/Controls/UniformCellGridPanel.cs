using Avalonia;
using Avalonia.Controls;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>统一格尺寸的轻量产品网格面板。</summary>
internal sealed class UniformCellGridPanel : Panel
{
    private int _columns = 1;
    private double _cellWidth = 100;
    private double _cellHeight = 64;
    private double _gapX = 8;
    private double _gapY = 8;

    public void UpdateLayoutMetrics(int columns, double cellWidth, double cellHeight, double gapX, double gapY)
    {
        _columns = Math.Max(1, columns);
        _cellWidth = cellWidth;
        _cellHeight = cellHeight;
        _gapX = gapX;
        _gapY = gapY;
        InvalidateMeasure();
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Children.Count;
        if (count == 0) return new Size(0, _cellHeight);

        var cellSize = new Size(_cellWidth, _cellHeight);
        for (var i = 0; i < count; i++) Children[i].Measure(cellSize);

        var actualCols = Math.Min(_columns, count);
        var rows = (count + _columns - 1) / _columns;
        var width = actualCols * _cellWidth + Math.Max(0, actualCols - 1) * _gapX;
        var height = rows * _cellHeight + Math.Max(0, rows - 1) * _gapY;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = Children.Count;
        for (var i = 0; i < count; i++)
        {
            var x = i % _columns * (_cellWidth + _gapX);
            var y = i / _columns * (_cellHeight + _gapY);
            Children[i].Arrange(new Rect(x, y, _cellWidth, _cellHeight));
        }

        return finalSize;
    }
}
