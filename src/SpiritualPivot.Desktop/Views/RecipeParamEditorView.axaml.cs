using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>测试配方参数与时序编辑页，保存和返回由所在页面处理。</summary>
public partial class RecipeParamEditorView : UserControl
{
    public event EventHandler? SaveRequested;
    public event EventHandler? BackRequested;

    public RecipeParamEditorView() => InitializeComponent();

    private RecipeEditorViewModel? Editor => DataContext as RecipeEditorViewModel;

    private void OnBackClick(object? sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void OnClearOrphansClick(object? sender, RoutedEventArgs e) => Editor?.ClearOrphanParams();
    private void OnParametersTabClick(object? sender, RoutedEventArgs e) => Editor?.SelectTab(RecipeEditorTab.Parameters);
    private void OnScheduleTabClick(object? sender, RoutedEventArgs e) => Editor?.SelectTab(RecipeEditorTab.Schedule);
    private void OnAddPackClick(object? sender, RoutedEventArgs e) => Editor?.AddPack();
    private void OnDuplicatePackClick(object? sender, RoutedEventArgs e) => Editor?.DuplicatePack();
    private void OnDeletePackClick(object? sender, RoutedEventArgs e) => Editor?.DeletePack();
    private void OnAddGroupClick(object? sender, RoutedEventArgs e) => Editor?.AddGroup();
    private void OnDuplicateGroupClick(object? sender, RoutedEventArgs e) => Editor?.DuplicateGroup();
    private void OnMoveGroupUpClick(object? sender, RoutedEventArgs e) => Editor?.MoveGroupUp();
    private void OnMoveGroupDownClick(object? sender, RoutedEventArgs e) => Editor?.MoveGroupDown();
    private void OnDeleteGroupClick(object? sender, RoutedEventArgs e) => Editor?.DeleteGroup();
    private void OnAddStageClick(object? sender, RoutedEventArgs e) => Editor?.AddStage();
    private void OnGroupScheduleClick(object? sender, RoutedEventArgs e) => Editor?.GroupSchedule();
    private void OnUngroupScheduleClick(object? sender, RoutedEventArgs e) => Editor?.UngroupSchedule();
    private void OnDuplicateScheduleClick(object? sender, RoutedEventArgs e) => Editor?.DuplicateSchedule();
    private void OnMoveScheduleUpClick(object? sender, RoutedEventArgs e) => Editor?.MoveScheduleUp();
    private void OnMoveScheduleDownClick(object? sender, RoutedEventArgs e) => Editor?.MoveScheduleDown();
    private void OnDeleteScheduleClick(object? sender, RoutedEventArgs e) => Editor?.DeleteSchedule();

    private void OnPackCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ParameterPackItem pack }) Editor?.SelectPack(pack);
    }

    private void OnGroupCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ScheduleGroupItem group }) Editor?.SelectGroup(group);
    }

    private void OnScheduleCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ScheduleNodeEdit node })
            Editor?.SelectSchedule(node, extend: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }
}
