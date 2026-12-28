using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class MonitorPage : ContentPage
{
    private readonly DispatcherTimer _stateTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private MonitorPageViewModel? _observed;
    private bool _isAttached;
    private bool _isDetailOpen;

    public event EventHandler? NavigateToTopologyRequested;

    /// <summary>打开控制台，参数为当前柜体标识。</summary>
    public event EventHandler<Guid>? ConsoleRequested;

    public MonitorPage()
    {
        InitializeComponent();
        MonitorBoard.CreateProductTip = BuildTip;
        MonitorBoard.ReadProductState = id => ViewModel?.StateOf(id) ?? ("", ProductTone.Plain);
        _stateTimer.Tick += (_, _) => MonitorBoard.RefreshStates();
    }

    private MonitorPageViewModel? ViewModel => DataContext as MonitorPageViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        SyncObserved();
        MonitorBoard.RefreshStates();
        _stateTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _stateTimer.Stop();
        if (_observed is not null)
        {
            _observed.ProductDataChanged -= OnProductDataChanged;
            _observed.CancelScanRefresh();
            _observed = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        SyncObserved();
    }

    private void SyncObserved()
    {
        var target = _isAttached ? ViewModel : null;
        if (ReferenceEquals(_observed, target)) return;
        if (_observed is not null) _observed.ProductDataChanged -= OnProductDataChanged;
        _observed = target;
        if (_observed is not null) _observed.ProductDataChanged += OnProductDataChanged;
    }

    private void OnProductDataChanged() => MonitorBoard.RefreshTip();

    private void OnProductClicked(object? sender, Guid productId) =>
        ViewModel?.ToggleProductSelection(productId);

    private async void OnProductActivated(object? sender, Guid productId)
    {
        if (_isDetailOpen || ViewModel is not { } vm || TopLevel.GetTopLevel(this) is not Window owner ||
            !vm.TryActivateProduct(productId) || vm.DescribeProduct(productId) is null) return;

        _isDetailOpen = true;
        try { await new ProductDetailWindow(vm, productId).ShowDialog(owner); }
        catch (Exception ex)
        {
            try { await ProjectDialog.ShowErrorAsync(owner, "无法打开产品详情", ex); }
            catch (Exception dialogEx) { AppLog.Failure("产品监控", "显示产品详情错误弹窗失败", dialogEx); }
        }
        finally { _isDetailOpen = false; }
    }

    private Control? BuildTip(Guid productId)
    {
        if (ViewModel?.DescribeProduct(productId) is not { } detail) return null;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, RowSpacing = 6 };
        foreach (var (row, field) in detail.Preview.Index())
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = field.Label, FontWeight = FontWeight.ExtraBold };
            var value = new TextBlock { Text = field.Value, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }

        return grid;
    }

    private void OnConsoleClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedCabinet is { } cabinet) ConsoleRequested?.Invoke(this, cabinet.CabinetId);
    }

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
}
