namespace SpiritualPivot.Application.Monitoring;

/// <summary>
/// 单个柜体监控区域的自适应几何布局计算结果，全柜所有层共用一致的产品控件尺寸与列节距。
/// </summary>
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

/// <summary>
/// 基于可用宽高实时演算的工业监控自适应布局求解器。
/// 不使用固定产品数作为硬切换条件，根据可用视口几何尺寸统一平衡可读性、纵横比、整行齐整度与空间利用率。
/// </summary>
public static class MonitorLayoutCalculator
{
    public const double IndexColumnWidth = 90;
    public const double MinCellWidth = 48;
    public const double MinCellHeight = 26;
    private const double BorderOverheadX = 6;
    private const double BorderOverheadY = 6;

    public static MonitorLayoutResult Calculate(
        IReadOnlyList<int> layerProductCounts,
        double availableWidth,
        double availableHeight) => Calculate(layerProductCounts, availableWidth, availableHeight, showLayerNumbers: true);

    public static MonitorLayoutResult Calculate(
        IReadOnlyList<int> layerProductCounts,
        double availableWidth,
        double availableHeight,
        bool showLayerNumbers)
    {
        ArgumentNullException.ThrowIfNull(layerProductCounts);

        var innerW = Math.Max(300, availableWidth) - (showLayerNumbers ? IndexColumnWidth : 0);
        var innerH = Math.Max(200, availableHeight);

        if (layerProductCounts.Count == 0)
        {
            return new MonitorLayoutResult(1, 120, 80, 12, 12, 14, 12, 15, true, false);
        }

        var maxCount = 0;
        for (var i = 0; i < layerProductCounts.Count; i++)
        {
            if (layerProductCounts[i] > maxCount)
            {
                maxCount = layerProductCounts[i];
            }
        }

        if (maxCount <= 0)
        {
            return new MonitorLayoutResult(1, 120, 64, 12, 12, 14, 12, 15, true, false);
        }

        MonitorLayoutResult? bestResult = null;
        var bestScore = double.NegativeInfinity;

        for (var cols = 1; cols <= maxCount; cols++)
        {
            if (EvaluateCandidate(layerProductCounts, maxCount, innerW, innerH, cols, out var candidate, out var score) &&
                score > bestScore)
            {
                bestScore = score;
                bestResult = candidate;
            }
        }

        if (bestResult is not null)
        {
            return bestResult;
        }

        var fallbackCols = Math.Max(1, (int)Math.Floor((innerW - 22) / (MinCellWidth + 4)));
        return new MonitorLayoutResult(
            Columns: fallbackCols,
            CellWidth: MinCellWidth,
            CellHeight: MinCellHeight + 4,
            GapX: 4,
            GapY: 4,
            DeckPaddingX: 7,
            DeckPaddingY: 6,
            LayerGap: 8,
            FitsWithoutScroll: false,
            IsDense: true);
    }

    private static bool EvaluateCandidate(
        IReadOnlyList<int> layerProductCounts,
        int maxCount,
        double innerW,
        double innerH,
        int cols,
        out MonitorLayoutResult result,
        out double score)
    {
        var layerCount = layerProductCounts.Count;
        var totalRowsEst = 0;
        for (var i = 0; i < layerCount; i++)
        {
            var count = layerProductCounts[i];
            totalRowsEst += count <= 0 ? 1 : (count + cols - 1) / cols;
        }

        var approxCellW = (innerW - 28 - BorderOverheadX) / cols;
        var approxRowH = innerH / Math.Max(1, totalRowsEst);
        var tightVertical = approxRowH < 56;

        double gapX, gapY, padX, padY, layerGap;
        if (approxCellW >= 135 && !tightVertical)
        {
            gapX = 12;
            gapY = 12;
            padX = 14;
            padY = 12;
            layerGap = 15;
        }
        else if (approxCellW >= 78 && !tightVertical)
        {
            gapX = 8;
            gapY = 8;
            padX = 12;
            padY = 10;
            layerGap = 13;
        }
        else
        {
            gapX = approxCellW >= 90 ? 6 : 4;
            gapY = 4;
            padX = 9;
            padY = 8;
            layerGap = 11;
        }

        var availGridW = innerW - padX * 2 - BorderOverheadX;
        var cellW = Math.Floor((availGridW - (cols - 1) * gapX) / cols);
        if (cellW < MinCellWidth)
        {
            result = default!;
            score = double.NegativeInfinity;
            return false;
        }

        var totalRows = 0;
        double totalInnerRowGaps = 0;
        for (var i = 0; i < layerCount; i++)
        {
            var count = layerProductCounts[i];
            var rows = count <= 0 ? 1 : (count + cols - 1) / cols;
            totalRows += rows;
            totalInnerRowGaps += Math.Max(0, rows - 1) * gapY;
        }

        var totalChromeH = layerCount * (padY * 2 + BorderOverheadY) +
                           Math.Max(0, layerCount - 1) * layerGap +
                           totalInnerRowGaps;

        var fitCellH = (innerH - totalChromeH) / totalRows;
        var fits = fitCellH >= MinCellHeight;

        var maxComfortH = Math.Min(142.0, Math.Max(50.0, Math.Round(cellW * 0.85)));
        double cellH;
        if (fits)
        {
            cellH = Math.Floor(Math.Min(fitCellH, maxComfortH));
        }
        else
        {
            var idealScrollH = Math.Round(Math.Min(54.0, Math.Max(MinCellHeight + 5.0, cellW * 0.48)));
            cellH = Math.Max(MinCellHeight, idealScrollH);
        }

        var aspect = cellW / cellH;
        var aspectPenalty = Math.Abs(Math.Log(aspect / 1.50));
        var remainder = maxCount % cols;
        var lastRowFill = remainder == 0 ? 1.0 : (double)remainder / cols;
        var neatnessBonus = remainder == 0 ? 1.28 : (0.72 + 0.34 * lastRowFill);
        var singleRowBonus = (cols == maxCount && cellW >= 68) ? 1.24 : 1.0;

        if (fits)
        {
            var areaScore = Math.Sqrt(cellW * cellH);
            score = 1000.0 + areaScore * neatnessBonus * singleRowBonus / (1.0 + aspectPenalty * 0.75);
        }
        else
        {
            var totalContentH = totalChromeH + totalRows * cellH;
            var visibleFraction = Math.Min(1.0, innerH / Math.Max(innerH, totalContentH));
            var legibilityFactor = Math.Min(1.15, Math.Sqrt((cellW / MinCellWidth) * (cellH / MinCellHeight)));
            score = (visibleFraction * 500.0) * legibilityFactor * neatnessBonus / (1.0 + aspectPenalty * 1.4);
        }

        var isDense = cellW <= 68 || cellH <= 46;
        result = new MonitorLayoutResult(
            Columns: cols,
            CellWidth: cellW,
            CellHeight: cellH,
            GapX: gapX,
            GapY: gapY,
            DeckPaddingX: padX,
            DeckPaddingY: padY,
            LayerGap: layerGap,
            FitsWithoutScroll: fits,
            IsDense: isDense);

        return true;
    }
}
