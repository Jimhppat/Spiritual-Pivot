using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>测试配方时序编辑器子页，管理时序组与阶段排程。</summary>
public partial class RecipeScheduleTabView : UserControl
{
    public RecipeScheduleTabView() => InitializeComponent();

    private RecipeEditorViewModel? Editor => DataContext as RecipeEditorViewModel;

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
