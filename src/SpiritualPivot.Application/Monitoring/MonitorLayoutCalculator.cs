namespace SpiritualPivot.Application.Monitoring;

/// <summary>单柜监控区域自适应布局结果。</summary>
public sealed record MonitorLayoutResult(
    int Columns,
    double CellWidth,
    double CellHeight,
    double GapX,
    double GapY,
    double DeckPaddingX,
    double DeckPaddingY,
    double LayerGap,
    bool FitsWithoutScroll,
    bool IsDense);

/// <summary>监控看板自适应几何布局求解器。</summary>
public static class MonitorLayoutCalculator
{
    public const double IndexColumnWidth = 90;
    public const double MinCellWidth = 48;
    public const double MinCellHeight = 26;
    private const double BorderOverheadX = 6;
    private const double BorderOverheadY = 6;

    private readonly record struct Spacing(double GapX, double GapY, double PadX, double PadY, double LayerGap);

    public static MonitorLayoutResult Calculate(
        IReadOnlyList<int> layerProductCounts, double availableWidth, double availableHeight) =>
        Calculate(layerProductCounts, availableWidth, availableHeight, showLayerNumbers: true);

    public static MonitorLayoutResult Calculate(
        IReadOnlyList<int> layerProductCounts, double availableWidth, double availableHeight, bool showLayerNumbers)
    {
        ArgumentNullException.ThrowIfNull(layerProductCounts);

        var innerW = Math.Max(300, availableWidth) - (showLayerNumbers ? IndexColumnWidth : 0);
        var innerH = Math.Max(200, availableHeight);
        if (layerProductCounts.Count == 0)
            return new MonitorLayoutResult(1, 120, 80, 12, 12, 14, 12, 15, true, false);

        var maxCount = layerProductCounts.Max();
        if (maxCount <= 0)
            return new MonitorLayoutResult(1, 120, 64, 12, 12, 14, 12, 15, true, false);

        MonitorLayoutResult? best = null;
        var bestScore = double.NegativeInfinity;
        for (var cols = 1; cols <= maxCount; cols++)
        {
            if (EvaluateCandidate(layerProductCounts, maxCount, innerW, innerH, cols, out var candidate, out var score) &&
                score > bestScore)
            {
                (bestScore, best) = (score, candidate);
            }
        }

        if (best is not null) return best;

        var fallbackCols = Math.Max(1, (int)Math.Floor((innerW - 22) / (MinCellWidth + 4)));
        return new MonitorLayoutResult(fallbackCols, MinCellWidth, MinCellHeight + 4, 4, 4, 7, 6, 8, false, true);
    }

    private static bool EvaluateCandidate(
        IReadOnlyList<int> layerCounts, int maxCount, double innerW, double innerH, int cols,
        out MonitorLayoutResult result, out double score)
    {
        var totalRowsEst = CountTotalRows(layerCounts, cols);
        var spacing = ChooseSpacing((innerW - 28 - BorderOverheadX) / cols, innerH / Math.Max(1, totalRowsEst));
        var availGridW = innerW - spacing.PadX * 2 - BorderOverheadX;
        var cellW = Math.Floor((availGridW - (cols - 1) * spacing.GapX) / cols);
        if (cellW < MinCellWidth)
        {
            (result, score) = (default!, double.NegativeInfinity);
            return false;
        }

        var (totalRows, totalChromeH) = MeasureVerticalChrome(layerCounts, cols, spacing);
        var fitCellH = (innerH - totalChromeH) / totalRows;
        var fits = fitCellH >= MinCellHeight;
        var cellH = ComputeCellHeight(cellW, fitCellH, fits);
        score = ComputeScore(maxCount, cols, cellW, cellH, innerH, totalChromeH, totalRows, fits);

        result = new MonitorLayoutResult(
            cols, cellW, cellH, spacing.GapX, spacing.GapY,
            spacing.PadX, spacing.PadY, spacing.LayerGap, fits, cellW <= 68 || cellH <= 46);
        return true;
    }

    private static int CountTotalRows(IReadOnlyList<int> layerCounts, int cols)
    {
        var total = 0;
        for (var i = 0; i < layerCounts.Count; i++)
            total += layerCounts[i] <= 0 ? 1 : (layerCounts[i] + cols - 1) / cols;
        return total;
    }

    private static Spacing ChooseSpacing(double approxCellW, double approxRowH)
    {
        var tightVertical = approxRowH < 56;
        if (approxCellW >= 135 && !tightVertical) return new(12, 12, 14, 12, 15);
        if (approxCellW >= 78 && !tightVertical) return new(8, 8, 12, 10, 13);
        return new(approxCellW >= 90 ? 6 : 4, 4, 9, 8, 11);
    }

    private static (int TotalRows, double TotalChromeH) MeasureVerticalChrome(
        IReadOnlyList<int> layerCounts, int cols, Spacing spacing)
    {
        var totalRows = 0;
        var innerRowGaps = 0.0;
        for (var i = 0; i < layerCounts.Count; i++)
        {
            var rows = layerCounts[i] <= 0 ? 1 : (layerCounts[i] + cols - 1) / cols;
            totalRows += rows;
            innerRowGaps += Math.Max(0, rows - 1) * spacing.GapY;
        }

        var chromeH = layerCounts.Count * (spacing.PadY * 2 + BorderOverheadY) +
                      Math.Max(0, layerCounts.Count - 1) * spacing.LayerGap + innerRowGaps;
        return (totalRows, chromeH);
    }

    private static double ComputeCellHeight(double cellW, double fitCellH, bool fits)
    {
        if (fits) return Math.Floor(Math.Min(fitCellH, Math.Min(142.0, Math.Max(50.0, Math.Round(cellW * 0.85)))));
        return Math.Max(MinCellHeight, Math.Round(Math.Min(54.0, Math.Max(MinCellHeight + 5.0, cellW * 0.48))));
    }

    private static double ComputeScore(
        int maxCount, int cols, double cellW, double cellH,
        double innerH, double totalChromeH, int totalRows, bool fits)
    {
        var aspectPenalty = Math.Abs(Math.Log(cellW / cellH / 1.50));
        var remainder = maxCount % cols;
        var neatnessBonus = remainder == 0 ? 1.28 : 0.72 + 0.34 * ((double)remainder / cols);
        var singleRowBonus = cols == maxCount && cellW >= 68 ? 1.24 : 1.0;

        if (fits)
            return 1000.0 + Math.Sqrt(cellW * cellH) * neatnessBonus * singleRowBonus / (1.0 + aspectPenalty * 0.75);

        var totalContentH = totalChromeH + totalRows * cellH;
        var visibleFraction = Math.Min(1.0, innerH / Math.Max(innerH, totalContentH));
        var legibilityFactor = Math.Min(1.15, Math.Sqrt(cellW / MinCellWidth * (cellH / MinCellHeight)));
        return visibleFraction * 500.0 * legibilityFactor * neatnessBonus / (1.0 + aspectPenalty * 1.4);
    }
}
