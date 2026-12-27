using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>“复位”按钮下方的列表，点一行复位一个。</summary>
public partial class ResetMenu : UserControl
{
    public ResetMenu() => InitializeComponent();

    private async void OnItemClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ResetViewModel reset || sender is not Button { DataContext: ResetItemViewModel item }) return;
        try { await reset.RunAsync(item); }
        catch (Exception ex)
        {
            if (TopLevel.GetTopLevel(this) is MainWindow owner) owner.ProjectError.Show("复位失败", ex);
            else AppLog.Failure("复位", "执行复位失败", ex);
        }
    }
}
