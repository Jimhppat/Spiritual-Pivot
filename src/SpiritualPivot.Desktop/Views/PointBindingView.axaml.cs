using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>点位绑定视图，显示节点控制的 PLC 点位。</summary>
public partial class PointBindingView : UserControl
{
    public PointBindingView() => InitializeComponent();

    private PointBindingViewModel? ViewModel => DataContext as PointBindingViewModel;
    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private async void OnBindClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanBind: true, Node: { } node } vm || Owner is not { } owner) return;
        await new PointBindingDialog($"绑定点位  {node.Name}", vm.Channels, vm.BindablePlcs(null), null,
            (channel, point, start, stop) => vm.Save(null, channel, point, start, stop)).ShowDialog(owner);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e) => await EditAsync();

    private async void OnBindingDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: PointBindingItem }) await EditAsync();
    }

    private async Task EditAsync()
    {
        if (ViewModel is not { SelectedBinding.Binding: { } binding, Node: { } node } vm || Owner is not { } owner) return;
        await new PointBindingDialog($"编辑绑定  {node.Name}", vm.Channels, vm.BindablePlcs(binding), binding,
            (channel, point, start, stop) => vm.Save(binding, channel, point, start, stop)).ShowDialog(owner);
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => Move(up: true);
    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => Move(up: false);

    private void Move(bool up)
    {
        if (ViewModel?.SelectedBinding is { } item) Run("调整顺序失败", vm => vm.Move(item.Binding, up));
    }

    private async void OnUnbindClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedBinding: { } item, Node: { } node } || Owner is not { } owner) return;
        if (await ProjectDialog.ConfirmAsync(owner, "解除绑定", $"{node.Path}\n\n确认解除点位 {item.Address}“{item.Name}”的绑定？", "解除"))
            Run("解除绑定失败", vm => vm.Delete(item.Binding));
    }

    // 宽度固定下来，表头和各行的列才能对齐。
    private void OnBindingTableSizeChanged(object? sender, SizeChangedEventArgs e) =>
        BindingTable.Width = Math.Max(520, e.NewSize.Width);

    private void Run(string title, Action<PointBindingViewModel> action)
    {
        if (ViewModel is not { } vm) return;
        try { action(vm); }
        catch (Exception ex) { Owner?.ProjectError.Show(title, ex); }
    }
}
