using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SpiritualPivot.Application.Monitoring;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>工业新野兽派自适应产品监控看板。</summary>
public sealed class AdaptiveMonitorBoard : UserControl
{
    public static readonly StyledProperty<MonitorCabinetSnapshot?> CabinetProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, MonitorCabinetSnapshot?>(nameof(Cabinet));

    public static readonly StyledProperty<Guid?> SelectedProductIdProperty =
        AvaloniaProperty.Register<AdaptiveMonitorBoard, Guid?>(nameof(SelectedProductId));

    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _layersStack;
    private readonly List<MonitorLayerVisual> _layerVisuals = [];
    private readonly Dictionary<Guid, (Border Border, Guid LayerId)> _cellsById = [];
    private int[] _layerCounts = [];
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
        if (_layerVisuals.Count > 0) ApplyAdaptiveLayout(force: false);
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
            _layerCounts = [];
            return;
        }

        _layerCounts = cabinet.Layers.Select(static l => l.Products.Count).ToArray();
        var selectedId = SelectedProductId;
        var showNumbers = cabinet.ShowLayerNumbers;

        foreach (var layer in cabinet.Layers)
        {
            var layerCells = new Dictionary<Guid, Border>(layer.Products.Count);
            var visual = MonitorLayerVisual.Build(layer, showNumbers, selectedId,
                id => ProductClicked?.Invoke(this, id), layerCells);
            foreach (var pair in layerCells) _cellsById[pair.Key] = (pair.Value, layer.LayerId);
            _layerVisuals.Add(visual);
            _layersStack.Children.Add(visual.OuterBorder);
        }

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
        var layerShadow = layout.IsDense ? BoxShadows.Parse("2.5 2.5 0 0 #0D0D0D") : BoxShadows.Parse("4 4 0 0 #0D0D0D");
        var deckPadding = new Thickness(layout.DeckPaddingX, layout.DeckPaddingY);

        foreach (var layer in _layerVisuals)
        {
            layer.OuterBorder.BorderThickness = layerBorder;
            layer.OuterBorder.BoxShadow = layerShadow;
            layer.IndexMonolith.BorderThickness = new Thickness(0, 0, layout.IsDense ? 2 : 2.5, 0);
            layer.DeckBorder.Padding = deckPadding;
            layer.CellPanel.UpdateLayoutMetrics(layout.Columns, layout.CellWidth, layout.CellHeight, layout.GapX, layout.GapY);

            var rows = layer.ProductCount <= 0 ? 1 : (layer.ProductCount + layout.Columns - 1) / layout.Columns;
            var estHeight = rows * layout.CellHeight + Math.Max(0, rows - 1) * layout.GapY + layout.DeckPaddingY * 2;
            layer.NumberText.FontSize = estHeight >= 120 ? 36 : estHeight >= 84 ? 30 : 24;
        }

        foreach (var cell in _cellsById.Values) cell.Border.Classes.Set("dense", layout.IsDense);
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
