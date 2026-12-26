using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.Views;

public partial class ChannelMapPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;
    public event EventHandler? SaveRequested;

    public ChannelMapPage() => InitializeComponent();

    private ChannelMapPageViewModel? ViewModel => DataContext as ChannelMapPageViewModel;
    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnChannelListSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ChannelList.Classes.Set("compact", e.NewSize.Width < 540);

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnCreateClick(object? sender, RoutedEventArgs e) =>
        Run("新增通道失败", vm => vm.CreateChannel());

    private async void OnCreateMissingClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node, CanCreateMissing: true } vm || Owner is not { } owner) return;
        if (await new BatchCreateDialog(node.Path, vm.CountMissing).ShowDialog<int?>(owner) is { } count)
            Run("批量新增通道失败", model => model.CreateMissingChannels(count));
    }

    private async void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedChannel: { } channel, SelectedNode: { } node } || Owner is not { } owner) return;
        var name = await ProjectDialog.RenameChannelAsync(owner, node.Path, channel.Name);
        if (name is not null) Run("通道改名失败", vm => vm.RenameChannel(channel.Channel, name));
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedChannel: { } channel, SelectedNode: { } node } || Owner is not { } owner) return;
        if (await ProjectDialog.ConfirmAsync(owner, "删除通道", $"{node.Path}\n\n确认删除通道“{channel.Name}”？{(channel.Binding is null ? "" : "它的映射会一起删除。")}", "删除"))
            Run("删除通道失败", vm => vm.DeleteChannel(channel.Channel));
    }

    private async void OnFunctionClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node, HasScopeChannels: true } vm || Owner is not { } owner) return;
        var dialog = new ChannelFunctionDialog(node.Path, vm.GetScopeChannels(), vm.CountReleased);
        if (await dialog.ShowDialog<IReadOnlyDictionary<Guid, ChannelFunction>?>(owner) is { } functions)
            Run("选择功能失败", model => model.SetFunctions(functions));
    }

    private async void OnMapClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedChannel: { } channel } vm || Owner is not { } owner) return;
        var function = channel.Channel.Function;
        if (function == ChannelFunction.None)
        {
            owner.ProjectError.Show("还没有选择功能", $"请先为通道“{channel.Name}”选择功能，再映射模块。");
            return;
        }

        var modules = vm.GetModules().Where(module => module.Module.Model.Supports(function)).ToArray();
        if (modules.Length == 0)
        {
            owner.ProjectError.Show("没有可以映射的模块", $"请先在“连接管理”中新增能做“{channel.Function}”的模块。");
            return;
        }
        await new ChannelMapDialog(channel, modules, binding => vm.Map([binding])).ShowDialog(owner);
    }

    private void OnUnmapClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedChannel is { } channel) Run("解除映射失败", vm => vm.Unmap(channel.Channel));
    }

    private async void OnMapAllClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node } vm || Owner is not { } owner) return;
        var (channels, modules) = (vm.GetScopeChannels(), vm.GetModules());
        var columns = MapColumnChoice.Create(channels, modules);
        if (!columns.Any(column => column.CanMap))
        {
            var reason = channels.All(channel => channel.Function == ChannelFunction.None)
                ? "请先为通道选择功能，再映射模块。" : "请先在“连接管理”中新增能做所选功能的模块。";
            owner.ProjectError.Show("没有可以映射的通道", reason);
            return;
        }
        await new BatchMapDialog(node.Path, channels, modules, columns, vm.Preview, vm.Map).ShowDialog(owner);
    }

    private void Run(string title, Action<ChannelMapPageViewModel> action)
    {
        if (ViewModel is not { IsBusy: false } vm) return;
        try
        {
            action(vm);
        }
        catch (Exception ex)
        {
            Owner?.ProjectError.Show(title, ex);
        }
    }
}
