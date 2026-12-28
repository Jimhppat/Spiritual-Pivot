using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>给一个控制组选择或清除测试配方。</summary>
public partial class ConsoleRecipeDialog : Window
{
    private readonly Action<string?>? _choose;

    public ConsoleRecipeDialog() => InitializeComponent();

    /// <param name="choose">收到配方路径，清除时为空。</param>
    internal ConsoleRecipeDialog(
        string groupName, IReadOnlyList<ConsoleRecipeOption> recipes, string? currentPath, Action<string?> choose) : this()
    {
        _choose = choose;
        Title = $"{groupName} 选择配方";
        ClearButton.IsVisible = currentPath is not null;
        Header.IsVisible = RecipeList.IsVisible = recipes.Count > 0;
        Empty.IsVisible = recipes.Count == 0;
        RecipeList.ItemsSource = recipes;
        RecipeList.SelectedItem = recipes.FirstOrDefault(recipe => recipe.FilePath == currentPath);
        Opened += (_, _) => RecipeList.Focus();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ApplyButton.IsEnabled = RecipeList.SelectedItem is not null;
        Error.IsVisible = false;
    }

    private void OnRecipeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null &&
            SelectedPath is { } filePath) Choose(filePath);
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Choose(SelectedPath);

    private void OnClearClick(object? sender, RoutedEventArgs e) => Choose(null);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private string? SelectedPath => (RecipeList.SelectedItem as ConsoleRecipeOption)?.FilePath;

    private void Choose(string? filePath)
    {
        try
        {
            _choose?.Invoke(filePath);
            Close();
        }
        catch (InvalidOperationException ex)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }
}
