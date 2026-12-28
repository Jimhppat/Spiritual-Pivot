using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>产品格的按下与悬停回调。</summary>
internal sealed record MonitorCellHandlers(Action<Guid, int> Pressed, Func<Guid, Control?> OpenTip, Action<Guid> CloseTip);

/// <summary>一个产品格的外框、状态文字和所在层。</summary>
internal sealed record MonitorCell(Border Border, TextBlock Label, Guid LayerId)
{
    public void Show(string text, ProductTone tone)
    {
        Label.Text = text;
        Border.Classes.Set("running", tone == ProductTone.Running);
        Border.Classes.Set("passed", tone == ProductTone.Passed);
        Border.Classes.Set("failed", tone == ProductTone.Failed);
    }
}

/// <summary>单层监控卡片与产品格视觉构建器。</summary>
internal sealed class MonitorLayerVisual(
    Guid layerId,
    int productCount,
    Border outerBorder,
    Border indexMonolith,
    Border hazardBar,
    TextBlock numberText,
    Border deckBorder,
    UniformCellGridPanel cellPanel)
{
    private static readonly BoxShadows NormalLayerShadow = BoxShadows.Parse("4 4 0 0 #0D0D0D");

    public Guid LayerId { get; } = layerId;
    public int ProductCount { get; } = productCount;
    public Border OuterBorder { get; } = outerBorder;
    public Border IndexMonolith { get; } = indexMonolith;
    public Border HazardBar { get; } = hazardBar;
    public TextBlock NumberText { get; } = numberText;
    public Border DeckBorder { get; } = deckBorder;
    public UniformCellGridPanel CellPanel { get; } = cellPanel;
    public bool IsHovered { get; set; }
    public bool HasSelected { get; set; }

    public void RefreshAccent()
    {
        var highlight = IsHovered || HasSelected;
        HazardBar.Background = highlight ? BrutalTheme.ActiveHazard : BrutalTheme.IdleHazard;
        NumberText.Foreground = highlight ? BrutalTheme.White : BrutalTheme.Acid;
    }

    public static MonitorLayerVisual Build(
        MonitorLayerSnapshot layer,
        bool showLayerNumbers,
        Guid? selectedId,
        MonitorCellHandlers handlers,
        IDictionary<Guid, MonitorCell> cellsById)
    {
        var (indexMonolith, hazardBar, numText) = BuildIndexColumn(layer.Position, showLayerNumbers);
        var (cellPanel, hasSelected) = BuildProductCells(layer, selectedId, handlers, cellsById);

        var deckBorder = new Border { Background = BrutalTheme.Deck, Child = cellPanel };
        Grid.SetColumn(deckBorder, 1);

        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        rowGrid.Children.Add(indexMonolith);
        rowGrid.Children.Add(deckBorder);

        var outerBorder = new Border
        {
            Classes = { "brutal-layer" },
            Background = BrutalTheme.Deck,
            BorderBrush = BrutalTheme.Ink,
            BorderThickness = new Thickness(2.5),
            BoxShadow = NormalLayerShadow,
            Child = rowGrid
        };

        var visual = new MonitorLayerVisual(
            layer.LayerId, layer.Products.Count, outerBorder, indexMonolith, hazardBar, numText, deckBorder, cellPanel)
        {
            HasSelected = hasSelected
        };

        outerBorder.PointerEntered += (_, _) => { visual.IsHovered = true; visual.RefreshAccent(); };
        outerBorder.PointerExited += (_, _) => { visual.IsHovered = false; visual.RefreshAccent(); };
        visual.RefreshAccent();
        return visual;
    }

    private static (Border Monolith, Border HazardBar, TextBlock NumberText) BuildIndexColumn(
        int position, bool showLayerNumbers)
    {
        var hazardBar = new Border
        {
            Width = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = BrutalTheme.IdleHazard,
            IsHitTestVisible = false
        };

        var numText = new TextBlock
        {
            Text = position.ToString("D2"),
            FontFamily = BrutalTheme.DisplayFont,
            FontSize = 32,
            FontWeight = FontWeight.ExtraBold,
            Foreground = BrutalTheme.Acid,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var indexGrid = new Grid();
        indexGrid.Children.Add(hazardBar);
        indexGrid.Children.Add(numText);

        var monolith = new Border
        {
            IsVisible = showLayerNumbers,
            Width = MonitorLayoutCalculator.IndexColumnWidth,
            Background = BrutalTheme.Ink,
            BorderBrush = BrutalTheme.Ink,
            BorderThickness = new Thickness(0, 0, 2.5, 0),
            Child = indexGrid
        };

        return (monolith, hazardBar, numText);
    }

    private static (UniformCellGridPanel Panel, bool HasSelected) BuildProductCells(
        MonitorLayerSnapshot layer,
        Guid? selectedId,
        MonitorCellHandlers handlers,
        IDictionary<Guid, MonitorCell> cellsById)
    {
        var panel = new UniformCellGridPanel();
        var hasSelected = false;

        foreach (var product in layer.Products)
        {
            var isSelected = selectedId == product.NodeId;
            if (isSelected) hasSelected = true;

            var (border, label) = BuildCell(product.NodeId, isSelected, handlers);
            panel.Children.Add(border);
            cellsById[product.NodeId] = new(border, label, layer.LayerId);
        }

        return (panel, hasSelected);
    }

    private static (Border Border, TextBlock Label) BuildCell(Guid productId, bool isSelected, MonitorCellHandlers handlers)
    {
        var innerGrid = new Grid();
        innerGrid.Children.Add(new Border
        {
            Classes = { "brutal-cell-dot" },
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        });
        var label = new TextBlock
        {
            Classes = { "brutal-cell-label" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        innerGrid.Children.Add(label);

        var cellBorder = new Border
        {
            Classes = { "brutal-cell" },
            Cursor = BrutalTheme.HandCursor,
            Child = innerGrid
        };
        cellBorder.Classes.Set("selected", isSelected);
        cellBorder.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(cellBorder).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            handlers.Pressed(productId, e.ClickCount);
            e.Handled = true;
        };

        // 提示为空时不会触发打开事件，先放空壳。
        var tip = new ToolTip { Classes = { "lampTip" } };
        ToolTip.SetTip(cellBorder, tip);
        ToolTip.AddToolTipOpeningHandler(cellBorder, (_, e) =>
        {
            if (handlers.OpenTip(productId) is { } content) tip.Content = content;
            else e.Cancel = true;
        });
        ToolTip.AddToolTipClosingHandler(cellBorder, (_, _) =>
        {
            tip.Content = null;
            handlers.CloseTip(productId);
        });

        return (cellBorder, label);
    }
}
