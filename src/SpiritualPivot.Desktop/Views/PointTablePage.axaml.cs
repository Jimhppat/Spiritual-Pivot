using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class PointTablePage : ContentPage
{
    private static readonly FilePickerFileType Excel = new("Excel 表格") { Patterns = ["*.xlsx"] };

    public event EventHandler? SaveRequested;
    public event EventHandler? NavigateRequested;

    public PointTablePage()
    {
        InitializeComponent();
        // 离开页面后不再占用总线。
        Unloaded += (_, _) => ViewModel.StopReading();
    }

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

    // 宽度固定下来，表头和各行的列才能对齐。
    private void OnTableSizeChanged(object? sender, SizeChangedEventArgs e) => Table.Width = Math.Max(840, e.NewSize.Width);

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ViewModel.Select([.. PointList.SelectedItems!.OfType<PointItem>()]);

    // 点开选项再选一次才下发，滚轮和方向键不会误触发。
    private void OnSendClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PointItem { CanSend: true } item } button) return;
        ViewModel.SelectedItem = item;
        var options = PointControl.OptionsOf(item.Point);
        if (options.Count == 0)
        {
            new PointValueFlyout(item.Point, command => Send(item, command)).ShowAt(button);
            return;
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var command in options)
        {
            var option = new MenuItem { Header = new TextBlock { Text = command.Name, FontWeight = FontWeight.Bold } };
            option.Click += (_, _) => Send(item, command);
            menu.Items.Add(option);
        }

        menu.ShowAt(button);
    }

    private async void Send(PointItem item, PointPreset command) => await RunAsync("下发失败", async owner =>
    {
        if (await ViewModel.SendAsync(item, command) is { } reason) owner.ProjectError.ShowLogged("下发没有成功", reason);
    });

    // 填倍数时同时选中该行，避免“编辑”“插入”作用到别的行。
    private void OnScaleGotFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: PointItem item } box) return;
        ViewModel.SelectedItem = item;
        box.SelectAll();
    }

    private void OnScaleTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { IsFocused: true, DataContext: PointItem item } box) ViewModel.SetScale(item, box.Text);
    }

    private void OnScaleLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: PointItem item } box) return;
        ViewModel.FinishScale(item, box.Text);
        box.SetCurrentValue(TextBox.TextProperty, item.Scale);
    }

    // 回车跳到下一个倍数，方便连续填写。
    private void OnScaleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox { DataContext: PointItem item }) return;
        e.Handled = true;
        if (ViewModel.Items.SkipWhile(other => other != item).Skip(1).FirstOrDefault(other => other.CanScale) is not { } next)
        {
            PointList.Focus();
            return;
        }

        PointList.ScrollIntoView(next);
        PointList.UpdateLayout();
        PointList.ContainerFromItem(next)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }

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
        // 双击滚动条、空白处或倍数输入框不打开编辑。
        if (e.Source is Control { DataContext: PointItem } source && source.FindAncestorOfType<TextBox>(includeSelf: true) is null)
            await EditAsync();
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
        if (await ProjectDialog.ConfirmAsync(owner, "删除点位", message + ProjectDialog.LostBindings(vm.LostBindings()), "删除")) vm.DeleteSelected();
    });

    private async void OnReadClick(object? sender, RoutedEventArgs e) =>
        await RunAsync("读取点位失败", _ => ViewModel.ToggleReadingAsync());

    private async void OnImportClick(object? sender, RoutedEventArgs e) => await RunAsync("导入点位表失败", async owner =>
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"导入到 {ViewModel.SelectedDevice?.Name}", FileTypeFilter = [Excel]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        await ViewModel.ImportAsync(LocalPath(file), (current, next, lost) => ProjectDialog.ConfirmAsync(
            owner, "替换点位表", (next == 0 ? $"表格中没有点位，确认清空现有的 {current} 个点位？"
                : $"确认用“{file.Name}”替换现有点位？\n\n现有 {current} 个，替换后 {next} 个。") + ProjectDialog.LostBindings(lost), next == 0 ? "清空" : "替换"));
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
