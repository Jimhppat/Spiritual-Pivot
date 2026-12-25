using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>参数设定页，胶囊切换各类参数。</summary>
public partial class ParameterPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    /// <summary>当前这一类还没有内容，要去配置。</summary>
    public event EventHandler? ConfigureRequested;

    public ParameterPage()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => ViewModel?.SetVisible(true);
        DetachedFromVisualTree += (_, _) => ViewModel?.SetVisible(false);
    }

    private ParameterPageViewModel? ViewModel => DataContext as ParameterPageViewModel;

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnConfigureClick(object? sender, RoutedEventArgs e) => ConfigureRequested?.Invoke(this, EventArgs.Empty);

    private void OnValueClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PointItem { CanSend: true } item } button && ViewModel?.Current is { } section)
            PointSendFlyout.Show(button, item.Point, command => Send(section, item, command));
    }

    private async void Send(ParameterSectionViewModel section, PointItem item, PointPreset command)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow owner) return;
        try
        {
            if (await section.SendAsync(item, command) is { } reason) owner.ProjectError.ShowLogged("下发没有成功", reason);
        }
        catch (Exception ex) { owner.ProjectError.Show("下发失败", ex); }
    }
}
