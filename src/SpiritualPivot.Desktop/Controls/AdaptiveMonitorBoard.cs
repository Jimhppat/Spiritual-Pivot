using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SpiritualPivot.Application.Monitoring;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>
/// 工业新野兽派自适应产品监控看板：根据视口实际可用宽高动态演算列数与单格尺寸，
/// 全柜各层产品尺寸统一，短层自然留白，产品控件严格仅显示“空闲”二字。
/// </summary>
public sealed class AdaptiveMonitorBoard : UserControl
{
    public static readonly StyledProperty<MonitorCabinetSnapshot?> CabinetProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, MonitorCabinetSnapshot?>(nameof(Cabinet));

    public static readonly StyledProperty<Guid?> SelectedProductIdProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, Guid?>(nameof(SelectedProductId));

    private static readonly IBrush InkBrush = new SolidColorBrush(Color.Parse("#0D0D0D"));
    private static readonly IBrush DeckBrush = new SolidColorBrush(Color.Parse("#F7F5EE"));
    private static readonly IBrush AcidYellowBrush = new SolidColorBrush(Color.Parse("#D9FF00"));
    private static readonly IBrush WhiteBrush = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IBrush SignalOrangeBrush = new SolidColorBrush(Color.Parse("#FF4D00"));
    private static readonly FontFamily NumberFont = new("Bahnschrift, Microsoft YaHei UI");

    private static readonly IBrush IdleHazardBrush = CreateHazardStripeBrush(Color.Parse("#D9FF00"), Color.Parse("#0D0D0D"));
    private static readonly IBrush ActiveHazardBrush = CreateHazardStripeBrush(Color.Parse("#FF4D00"), Color.Parse("#0D0D0D"));

    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _layersStack;
    private readonly List<LayerVisual> _layerVisuals = [];
    private readonly Dictionary<Guid, CellVisual> _cellsById = [];
    private int[] _layerCounts = Array.Empty<int>();
    private MonitorLayoutResult? _lastLayout;

    public event EventHandler<Guid>? ProductClicked;

    public AdaptiveMonitorBoard()
    {
        _layersStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(0, 0, 6, 6)
        };

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsScrollInertiaEnabled = true,
            Content = _layersStack
        };
        _scrollViewer.SizeChanged += OnViewportSizeChanged;

        Content = _scrollViewer;
    }

    public MonitorCabinetSnapshot? Cabinet
    {
        get => GetValue(CabinetProperty);
        set => SetValue(CabinetProperty, value);
    }

    public Guid? SelectedProductId
    {
        get => GetValue(SelectedProductIdProperty);
        set => SetValue(SelectedProductIdProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == CabinetProperty)
        {
            _scrollViewer.Offset = Vector.Zero;
            RebuildCabinet();
        }
        else if (change.Property == SelectedProductIdProperty)
        {
            UpdateSelectionVisuals(change.GetOldValue<Guid?>(), change.GetNewValue<Guid?>());
        }
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_layerVisuals.Count == 0) return;
        ApplyAdaptiveLayout(force: false);
    }

    private void RebuildCabinet()
    {
        _layersStack.Children.Clear();
        _layerVisuals.Clear();
        _cellsById.Clear();
        _lastLayout = null;

        var cabinet = Cabinet;
        if (cabinet is null || cabinet.Layers.Count == 0)
        {
            _layerCounts = Array.Empty<int>();
            return;
        }

        _layerCounts = new int[cabinet.Layers.Count];
        for (var i = 0; i < cabinet.Layers.Count; i++)
        {
            _layerCounts[i] = cabinet.Layers[i].Products.Count;
        }

        var selectedId = SelectedProductId;

        for (var l = 0; l < cabinet.Layers.Count; l++)
        {
            var layer = cabinet.Layers[l];
            var layerVisual = BuildLayerVisual(layer, selectedId);
            _layerVisuals.Add(layerVisual);
            _layersStack.Children.Add(layerVisual.OuterBorder);
        }

        ApplyAdaptiveLayout(force: true);
    }

    private LayerVisual BuildLayerVisual(MonitorLayerSnapshot layer, Guid? selectedId)
    {
        var hazardBar = new Border
        {
            Width = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = IdleHazardBrush,
            IsHitTestVisible = false
        };

        var numText = new TextBlock
        {
            Text = layer.Position.ToString("D2"),
            FontFamily = NumberFont,
            FontSize = 32,
            FontWeight = FontWeight.ExtraBold,
            Foreground = AcidYellowBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var indexGrid = new Grid();
        indexGrid.Children.Add(hazardBar);
        indexGrid.Children.Add(numText);

        var indexMonolith = new Border
        {
            IsVisible = Cabinet?.ShowLayerNumbers == true,
            Width = MonitorLayoutCalculator.IndexColumnWidth,
            Background = InkBrush,
            BorderBrush = InkBrush,
            BorderThickness = new Thickness(0, 0, 2.5, 0),
            Child = indexGrid
        };

        var cellPanel = new UniformCellGridPanel();
        var layerHasSelected = false;

        foreach (var product in layer.Products)
        {
            var isSelected = selectedId == product.NodeId;
            if (isSelected) layerHasSelected = true;

            var dot = new Border
            {
                Classes = { "brutal-cell-dot" },
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };

            var label = new TextBlock
            {
                Text = "空闲",
                Classes = { "brutal-cell-label" },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            var innerGrid = new Grid();
            innerGrid.Children.Add(dot);
            innerGrid.Children.Add(label);

            var cellBorder = new Border
            {
                Classes = { "brutal-cell" },
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = innerGrid
            };
            cellBorder.Classes.Set("selected", isSelected);

            var productId = product.NodeId;
            cellBorder.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(cellBorder).Properties.IsLeftButtonPressed) return;
                ProductClicked?.Invoke(this, productId);
                e.Handled = true;
            };

            cellPanel.Children.Add(cellBorder);
            _cellsById[productId] = new CellVisual(cellBorder, layer.LayerId);
        }

        var deckBorder = new Border
        {
            Background = DeckBrush,
            Child = cellPanel
        };
        Grid.SetColumn(deckBorder, 1);

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };
        rowGrid.Children.Add(indexMonolith);
        rowGrid.Children.Add(deckBorder);

        var outerBorder = new Border
        {
            Classes = { "brutal-layer" },
            Background = DeckBrush,
            BorderBrush = InkBrush,
            BorderThickness = new Thickness(2.5),
            BoxShadow = BoxShadows.Parse("4 4 0 0 #0D0D0D"),
            Child = rowGrid
        };

        var visual = new LayerVisual(
            layer.LayerId,
            layer.Products.Count,
            outerBorder,
            indexMonolith,
            hazardBar,
            numText,
            deckBorder,
            cellPanel)
        {
            HasSelected = layerHasSelected
        };

        outerBorder.PointerEntered += (_, _) =>
        {
            visual.IsHovered = true;
            RefreshLayerAccent(visual);
        };
        outerBorder.PointerExited += (_, _) =>
        {
            visual.IsHovered = false;
            RefreshLayerAccent(visual);
        };

        RefreshLayerAccent(visual);
        return visual;
    }

    private void ApplyAdaptiveLayout(bool force)
    {
        if (_layerVisuals.Count == 0) return;

        var availW = _scrollViewer.Bounds.Width > 0 ? _scrollViewer.Bounds.Width - 14 : 1860;
        var availH = _scrollViewer.Bounds.Height > 0 ? _scrollViewer.Bounds.Height - 10 : 840;

        var layout = MonitorLayoutCalculator.Calculate(_layerCounts, availW, availH, Cabinet?.ShowLayerNumbers == true);
        if (!force && layout == _lastLayout) return;
        _lastLayout = layout;

        _layersStack.Spacing = layout.LayerGap;

        var layerBorder = layout.IsDense ? new Thickness(2) : new Thickness(2.5);
        var layerShadow = layout.IsDense
            ? BoxShadows.Parse("2.5 2.5 0 0 #0D0D0D")
            : BoxShadows.Parse("4 4 0 0 #0D0D0D");
        var deckPadding = new Thickness(layout.DeckPaddingX, layout.DeckPaddingY);

        foreach (var layer in _layerVisuals)
        {
            layer.OuterBorder.BorderThickness = layerBorder;
            layer.OuterBorder.BoxShadow = layerShadow;
            layer.IndexMonolith.BorderThickness = new Thickness(0, 0, layout.IsDense ? 2 : 2.5, 0);
            layer.DeckBorder.Padding = deckPadding;

            layer.CellPanel.UpdateLayoutMetrics(
                layout.Columns,
                layout.CellWidth,
                layout.CellHeight,
                layout.GapX,
                layout.GapY);

            var rows = layer.ProductCount <= 0 ? 1 : (layer.ProductCount + layout.Columns - 1) / layout.Columns;
            var estHeight = rows * layout.CellHeight + Math.Max(0, rows - 1) * layout.GapY + layout.DeckPaddingY * 2;
            layer.NumberText.FontSize = estHeight >= 120 ? 36 : (estHeight >= 84 ? 30 : 24);
        }

        foreach (var cell in _cellsById.Values)
        {
            cell.Border.Classes.Set("dense", layout.IsDense);
        }
    }

    private void UpdateSelectionVisuals(Guid? oldId, Guid? newId)
    {
        Guid? oldLayerId = null;
        Guid? newLayerId = null;

        if (oldId is Guid prev && _cellsById.TryGetValue(prev, out var prevCell))
        {
            prevCell.Border.Classes.Set("selected", false);
            oldLayerId = prevCell.LayerId;
        }

        if (newId is Guid next && _cellsById.TryGetValue(next, out var nextCell))
        {
            nextCell.Border.Classes.Set("selected", true);
            newLayerId = nextCell.LayerId;
        }

        if (oldLayerId == newLayerId) return;

        foreach (var layer in _layerVisuals)
        {
            if (layer.LayerId == oldLayerId)
            {
                layer.HasSelected = false;
                RefreshLayerAccent(layer);
            }
            else if (layer.LayerId == newLayerId)
            {
                layer.HasSelected = true;
                RefreshLayerAccent(layer);
            }
        }
    }

    private static void RefreshLayerAccent(LayerVisual layer)
    {
        var highlight = layer.IsHovered || layer.HasSelected;
        layer.HazardBar.Background = highlight ? ActiveHazardBrush : IdleHazardBrush;
        layer.NumberText.Foreground = highlight ? WhiteBrush : AcidYellowBrush;
    }

    private static DrawingBrush CreateHazardStripeBrush(Color accent, Color ink)
    {
        var stripeBrush = new SolidColorBrush(accent);
        var inkBrush = new SolidColorBrush(ink);
        var group = new DrawingGroup();

        group.Children.Add(new GeometryDrawing
        {
            Brush = inkBrush,
            Geometry = new RectangleGeometry(new Rect(0, 0, 12, 12))
        });

        var stripeGeometry = new StreamGeometry();
        using (var ctx = stripeGeometry.Open())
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

        group.Children.Add(new GeometryDrawing
        {
            Brush = stripeBrush,
            Geometry = stripeGeometry
        });

        return new DrawingBrush
        {
            Drawing = group,
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            SourceRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute)
        };
    }

    private sealed class LayerVisual(
        Guid layerId,
        int productCount,
        Border outerBorder,
        Border indexMonolith,
        Border hazardBar,
        TextBlock numberText,
        Border deckBorder,
        UniformCellGridPanel cellPanel)
    {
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
    }

    private sealed record CellVisual(Border Border, Guid LayerId);

    /// <summary>
    /// 轻量级统一格尺寸网格面板：单层所有产品严格按物理顺序排列，短层右侧自然留白，零额外容器开销。
    /// </summary>
    private sealed class UniformCellGridPanel : Panel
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
            for (var i = 0; i < count; i++)
            {
                Children[i].Measure(cellSize);
            }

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
                var col = i % _columns;
                var row = i / _columns;
                var x = col * (_cellWidth + _gapX);
                var y = row * (_cellHeight + _gapY);
                Children[i].Arrange(new Rect(x, y, _cellWidth, _cellHeight));
            }

            return finalSize;
        }
    }
}
