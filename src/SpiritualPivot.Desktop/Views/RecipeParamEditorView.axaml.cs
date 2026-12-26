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
    private void OnAddStageClick(object? sender, RoutedEventArgs e) => Editor?.AddStage();
    private void OnDuplicateStageClick(object? sender, RoutedEventArgs e) => Editor?.DuplicateStage();
    private void OnMoveStageUpClick(object? sender, RoutedEventArgs e) => Editor?.MoveStageUp();
    private void OnMoveStageDownClick(object? sender, RoutedEventArgs e) => Editor?.MoveStageDown();
    private void OnDeleteStageClick(object? sender, RoutedEventArgs e) => Editor?.DeleteStage();

    private void OnPackCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ParameterPackItem pack }) Editor?.SelectPack(pack);
    }

    private void OnStageCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TimingStageEdit stage }) Editor?.SelectStage(stage);
    }
}
