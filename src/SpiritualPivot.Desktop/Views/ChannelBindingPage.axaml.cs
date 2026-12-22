using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class ChannelBindingPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;
    public event EventHandler? SaveRequested;

    public ChannelBindingPage() => InitializeComponent();

    private ChannelBindingPageViewModel? ViewModel => DataContext as ChannelBindingPageViewModel;
    private MainWindow? Owner => TopLevel.GetTopLevel(this) as MainWindow;

    private void OnChannelListSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ChannelList.Classes.Set("compact", e.NewSize.Width < 540);

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);

    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnCreateClick(object? sender, RoutedEventArgs e) =>
        Run("新增通道失败", vm => vm.CreateChannel());

    private async void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedChannel: { } channel, SelectedNode: { } node } || Owner is not { } owner) return;
        var name = await ProjectDialog.RenameChannelAsync(owner, node.Path, channel.Name);
        if (name is not null) Run("通道改名失败", vm => vm.RenameChannel(channel, name));
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedChannel: { } channel, SelectedNode: { } node } || Owner is not { } owner) return;
        if (await ProjectDialog.ConfirmAsync(owner, "删除通道", $"{node.Path}\n\n确认删除通道“{channel.Name}”？", "删除"))
            Run("删除通道失败", vm => vm.DeleteChannel(channel));
    }

    private void Run(string title, Action<ChannelBindingPageViewModel> action)
    {
        if (ViewModel is not { IsBusy: false } vm) return;
        try
        {
            action(vm);
        }
        catch (Exception ex)
        {
            Owner?.ProjectError.Show(title, ex.Message);
        }
    }
}
