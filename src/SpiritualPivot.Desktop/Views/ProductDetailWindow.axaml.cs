using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>单个产品的只读详情窗体。</summary>
public partial class ProductDetailWindow : Window
{
    private readonly MonitorPageViewModel? _monitor;
    private readonly Guid _productId;

    public ProductDetailWindow() => InitializeComponent();

    internal ProductDetailWindow(MonitorPageViewModel monitor, Guid productId) : this()
    {
        (_monitor, _productId) = (monitor, productId);
        DataContext = monitor.DescribeProduct(productId);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_monitor is null) return;
        _monitor.ProductDataChanged += OnProductDataChanged;
        OnProductDataChanged();
    }

    // 切换项目后产品已不存在，直接关闭。
    private void OnProductDataChanged()
    {
        if (_monitor?.DescribeProduct(_productId) is { } detail) DataContext = detail;
        else Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_monitor is not null) _monitor.ProductDataChanged -= OnProductDataChanged;
        base.OnClosed(e);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
