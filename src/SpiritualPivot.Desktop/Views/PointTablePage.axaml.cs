using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class PointTablePage : ContentPage
{
    private static readonly FilePickerFileType Excel = new("Excel 表格") { Patterns = ["*.xlsx"] };

    public event EventHandler? SaveRequested;
    public event EventHandler? NavigateRequested;

    public PointTablePage() => InitializeComponent();

    private PointTablePageViewModel ViewModel => (PointTablePageViewModel)DataContext!;
    private MainWindow Owner => (MainWindow)TopLevel.GetTopLevel(this)!;

    private void OnNavigateClick(object? sender, RoutedEventArgs e) => NavigateRequested?.Invoke(this, EventArgs.Empty);
    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    // 窗口较窄时上下排列，保证两栏都放得下。
    private void OnPanesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 860;
        if (stacked == (PaneSplitter.ResizeDirection == GridResizeDirection.Rows)) return;
        Panes.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "3*,5,8*");
        Panes.RowDefinitions = new RowDefinitions(stacked ? "*,5,2*" : "*");
        PaneSplitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        Grid.SetColumn(PaneSplitter, stacked ? 0 : 1);
        Grid.SetRow(PaneSplitter, stacked ? 1 : 0);
        Grid.SetColumn(PointPane, stacked ? 0 : 2);
        Grid.SetRow(PointPane, stacked ? 2 : 0);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ViewModel.Selection = [.. PointList.SelectedItems!.OfType<PointItem>().Select(item => item.Point)];

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanFill: true, IsBusy: false, SelectedDevice: { } device } vm) return;
        await new PointDialog("新增点位", vm.NewRow(), device.Areas, row => vm.Save(null, row)).ShowDialog(Owner);
    }

    private async void OnInsertClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanEdit: true, IsBusy: false, SelectedDevice: { } device } vm) return;
        var before = vm.Selection[0];
        await new PointDialog($"插入到 {before.Address} 前面", vm.NewRow(before), device.Areas,
            row => vm.Save(null, row, before)).ShowDialog(Owner);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e) => await EditAsync();

    private async void OnPointDoubleTapped(object? sender, TappedEventArgs e)
    {
        // 双击滚动条或空白处不打开编辑。
        if (e.Source is Control { DataContext: PointItem }) await EditAsync();
    }

    private async Task EditAsync()
    {
        if (ViewModel is not { CanEdit: true, IsBusy: false, SelectedDevice: { } device } vm) return;
        var point = vm.Selection[0];
        await new PointDialog("编辑点位", PointTable.RowOf(point), device.Areas, row => vm.Save(point, row)).ShowDialog(Owner);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e) => await RunAsync("删除点位失败", async owner =>
    {
        if (ViewModel is not { CanDelete: true, IsBusy: false } vm) return;
        var message = vm.Selection.Count == 1 ? $"确认删除点位 {vm.Selection[0].Address}“{vm.Selection[0].Name}”？"
            : $"确认删除选中的 {vm.Selection.Count} 个点位？";
        if (await ProjectDialog.ConfirmAsync(owner, "删除点位", message, "删除")) vm.DeleteSelected();
    });

    private async void OnImportClick(object? sender, RoutedEventArgs e) => await RunAsync("导入点位表失败", async owner =>
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"导入到 {ViewModel.SelectedDevice?.Name}", FileTypeFilter = [Excel]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        await ViewModel.ImportAsync(LocalPath(file), (current, next) => ProjectDialog.ConfirmAsync(
            owner, "替换点位表", next == 0 ? $"表格中没有点位，确认清空现有的 {current} 个点位？"
                : $"确认用“{file.Name}”替换现有点位？\n\n现有 {current} 个，替换后 {next} 个。", next == 0 ? "清空" : "替换"));
    });

    private async void OnExportClick(object? sender, RoutedEventArgs e) => await RunAsync("导出点位表失败", async owner =>
    {
        using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ViewModel.ExportText, SuggestedFileName = ViewModel.SuggestedFileName,
            DefaultExtension = "xlsx", FileTypeChoices = [Excel]
        });
        if (file is not null) await ViewModel.ExportAsync(LocalPath(file));
    });

    private async Task RunAsync(string title, Func<MainWindow, Task> action)
    {
        var owner = Owner;
        try { await action(owner); }
        catch (Exception ex) { owner.ProjectError.Show(title, ex); }
    }

    private static string LocalPath(IStorageFile file) => file.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
}
