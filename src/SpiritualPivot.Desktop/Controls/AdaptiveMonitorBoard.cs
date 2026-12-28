using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>工业新野兽派自适应产品监控看板。</summary>
public sealed class AdaptiveMonitorBoard : UserControl
{
    public static readonly StyledProperty<MonitorCabinetSnapshot?> CabinetProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, MonitorCabinetSnapshot?>(nameof(Cabinet));

    public static readonly StyledProperty<Guid?> SelectedProductIdProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, Guid?>(nameof(SelectedProductId));

    private const double NormalFontSize = 12;
    private static readonly BoxShadows DenseLayerShadow = BoxShadows.Parse("2.5 2.5 0 0 #0D0D0D");
    private static readonly BoxShadows NormalLayerShadow = BoxShadows.Parse("4 4 0 0 #0D0D0D");

    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _layersStack;
    private readonly List<MonitorLayerVisual> _layerVisuals = [];
    private readonly Dictionary<Guid, MonitorCell> _cellsById = [];
    private int[] _layerCounts = [];
    private MonitorLayoutResult? _lastLayout;
    private bool? _lastDense;
    private (Guid ProductId, int Count)? _press;
    private Guid? _tipProductId;

    public event EventHandler<Guid>? ProductClicked;

    /// <summary>同一产品被双击。</summary>
    public event EventHandler<Guid>? ProductActivated;

    /// <summary>读取产品格要显示的文字和颜色。</summary>
    internal Func<Guid, (string Text, ProductTone Tone)>? ReadProductState { get; set; }

    /// <summary>生成悬浮窗内容，返回空则不显示。</summary>
    internal Func<Guid, Control?>? CreateProductTip { get; set; }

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
        _scrollViewer.ScrollChanged += (_, _) => CloseTip();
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

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseTip();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>更新正在显示的全部产品状态。</summary>
    internal void RefreshStates()
    {
        if (ReadProductState is not { } read) return;
        foreach (var (productId, cell) in _cellsById)
        {
            var (text, tone) = read(productId);
            cell.Show(text, tone);
        }
    }

    /// <summary>用最新数据重建正在显示的悬浮窗。</summary>
    internal void RefreshTip()
    {
        if (OpenTipCell() is not { } cell || ToolTip.GetTip(cell) is not ToolTip tip) return;
        if (CreateProductTip?.Invoke(_tipProductId!.Value) is { } content) tip.Content = content;
        else CloseTip();
    }

    internal void CloseTip()
    {
        if (OpenTipCell() is { } cell)
        {
            ToolTip.SetIsOpen(cell, false);
            if (ToolTip.GetTip(cell) is ToolTip tip) tip.Content = null;
        }
        _tipProductId = null;
    }

    private Border? OpenTipCell() =>
        _tipProductId is Guid id && _cellsById.TryGetValue(id, out var cell) && ToolTip.GetIsOpen(cell.Border) ? cell.Border : null;

    private Control? OpenTip(Guid productId)
    {
        var content = CreateProductTip?.Invoke(productId);
        _tipProductId = content is not null ? productId : null;
        return content;
    }

    private void OnTipClosing(Guid productId)
    {
        if (_tipProductId == productId) _tipProductId = null;
    }

    // 系统连击不区分产品格，换格后重新计数。
    private void OnCellPressed(Guid productId, int clickCount)
    {
        var count = clickCount > 1 && _press is { } last && last.ProductId == productId ? last.Count + 1 : 1;
        _press = (productId, count);
        if (count == 1) ProductClicked?.Invoke(this, productId);
        else if (count == 2)
        {
            CloseTip();
            ProductActivated?.Invoke(this, productId);
        }
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_layerVisuals.Count > 0) ApplyAdaptiveLayout(force: false);
    }

    private void RebuildCabinet()
    {
        CloseTip();
        _press = null;
        _layersStack.Children.Clear();
        _layerVisuals.Clear();
        _cellsById.Clear();
        _lastLayout = null;
        _lastDense = null;

        var cabinet = Cabinet;
        if (cabinet is null || cabinet.Layers.Count == 0)
        {
            _layerCounts = [];
            return;
        }

        _layerCounts = cabinet.Layers.Select(static l => l.Products.Count).ToArray();
        var selectedId = SelectedProductId;
        var showNumbers = cabinet.ShowLayerNumbers;
        var handlers = new MonitorCellHandlers(OnCellPressed, OpenTip, OnTipClosing);

        foreach (var layer in cabinet.Layers)
        {
            var visual = MonitorLayerVisual.Build(layer, showNumbers, selectedId, handlers, _cellsById);
            _layerVisuals.Add(visual);
            _layersStack.Children.Add(visual.OuterBorder);
        }

        RefreshStates();
        ApplyAdaptiveLayout(force: true);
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
        var layerShadow = layout.IsDense ? DenseLayerShadow : NormalLayerShadow;
        var indexBorder = new Thickness(0, 0, layout.IsDense ? 2 : 2.5, 0);
        var deckPadding = new Thickness(layout.DeckPaddingX, layout.DeckPaddingY);

        foreach (var layer in _layerVisuals)
        {
            layer.OuterBorder.BorderThickness = layerBorder;
            layer.OuterBorder.BoxShadow = layerShadow;
            layer.IndexMonolith.BorderThickness = indexBorder;
            layer.DeckBorder.Padding = deckPadding;
            layer.CellPanel.UpdateLayoutMetrics(layout.Columns, layout.CellWidth, layout.CellHeight, layout.GapX, layout.GapY);

            var rows = layer.ProductCount <= 0 ? 1 : (layer.ProductCount + layout.Columns - 1) / layout.Columns;
            var estHeight = rows * layout.CellHeight + Math.Max(0, rows - 1) * layout.GapY + layout.DeckPaddingY * 2;
            layer.NumberText.FontSize = estHeight >= 120 ? 36 : estHeight >= 84 ? 30 : 24;
        }

        if (force || _lastDense != layout.IsDense)
        {
            _lastDense = layout.IsDense;
            foreach (var cell in _cellsById.Values) cell.Border.Classes.Set("dense", layout.IsDense);
        }

        // 格子窄时缩小字号，保证四个字放得下。
        var fitting = (layout.CellWidth - 10) / 4;
        foreach (var cell in _cellsById.Values)
        {
            if (fitting < NormalFontSize) cell.Label.FontSize = fitting;
            else cell.Label.ClearValue(TextBlock.FontSizeProperty);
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
            if (layer.LayerId != oldLayerId && layer.LayerId != newLayerId) continue;
            layer.HasSelected = layer.LayerId == newLayerId;
            layer.RefreshAccent();
        }
    }
}
