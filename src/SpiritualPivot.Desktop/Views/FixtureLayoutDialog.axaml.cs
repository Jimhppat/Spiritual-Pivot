using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>设置选中范围的治具，返回生成方案，取消时为空。</summary>
public partial class FixtureLayoutDialog : Window
{
    public FixtureLayoutDialog() => InitializeComponent();

    internal static async Task<RegularTopologyPlan?> ShowAsync(Window owner, FixtureLayoutViewModel viewModel)
    {
        var dialog = new FixtureLayoutDialog { DataContext = viewModel };
        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
            dialog.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 80;
        dialog.Opened += (_, _) => dialog.FixtureLevels.Focus();
        return await dialog.ShowDialog<RegularTopologyPlan?>(owner);
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close((DataContext as FixtureLayoutViewModel)?.Plan);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
