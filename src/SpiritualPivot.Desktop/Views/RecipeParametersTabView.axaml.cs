using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>测试配方参数编辑器子页，管理参数包与步骤卡片。</summary>
public partial class RecipeParametersTabView : UserControl
{
    public RecipeParametersTabView() => InitializeComponent();

    private RecipeEditorViewModel? Editor => DataContext as RecipeEditorViewModel;

    private void OnAddPackClick(object? sender, RoutedEventArgs e) => Editor?.AddPack();
    private void OnDuplicatePackClick(object? sender, RoutedEventArgs e) => Editor?.DuplicatePack();
    private void OnDeletePackClick(object? sender, RoutedEventArgs e) => Editor?.DeletePack();

    private void OnPackCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ParameterPackItem pack }) Editor?.SelectPack(pack);
    }
}
