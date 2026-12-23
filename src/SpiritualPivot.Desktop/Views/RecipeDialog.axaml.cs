using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class RecipeDialog : Window
{
    private readonly Action<string, string, string>? _create;
    private readonly Action<string, string>? _update;
    private bool _fileNameCustomized;
    private bool _syncingFileName;

    public RecipeDialog() => InitializeComponent();

    internal RecipeDialog(Action<string, string, string> create) : this()
    {
        _create = create;
        FileNameBox.TextChanged += (_, _) =>
        {
            if (!_syncingFileName) _fileNameCustomized = true;
        };
        Opened += (_, _) => RecipeNameBox.Focus();
    }

    internal RecipeDialog(RecipeRow current, Action<string, string> update) : this()
    {
        _update = update;
        Title = "编辑配方";
        CreateFileRow.IsVisible = false;
        EditFileRow.IsVisible = true;
        ReadOnlyFileText.Text = current.FileName;
        ToolTip.SetTip(ReadOnlyFileText, current.FilePath);
        RecipeNameBox.Text = current.Name;
        ProductNameBox.Text = current.ProductName;
        Opened += (_, _) =>
        {
            RecipeNameBox.Focus();
            RecipeNameBox.SelectAll();
        };
    }

    private void OnRecipeNameChanged(object? sender, TextChangedEventArgs e)
    {
        Error.IsVisible = false;
        if (_create is null || _fileNameCustomized) return;
        _syncingFileName = true;
        try
        {
            FileNameBox.Text = SuggestFileStem(RecipeNameBox.Text);
        }
        finally
        {
            _syncingFileName = false;
        }
    }

    private void OnFileNameKeyDown(object? sender, KeyEventArgs e) => _fileNameCustomized = true;

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var name = RecipeNameBox.Text ?? "";
            var productName = ProductNameBox.Text ?? "";
            if (_create is not null) _create(FileNameBox.Text ?? "", name, productName);
            else _update?.Invoke(name, productName);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    internal static string SuggestFileStem(string? recipeName)
    {
        if (string.IsNullOrWhiteSpace(recipeName)) return "";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(recipeName.Length);
        var lastWasDash = false;
        foreach (var ch in recipeName.Trim())
        {
            if (char.IsControl(ch) || ch is '/' or '\\' or ':' || invalid.Contains(ch))
            {
                if (!lastWasDash && builder.Length > 0)
                {
                    builder.Append('-');
                    lastWasDash = true;
                }
                continue;
            }

            builder.Append(ch);
            lastWasDash = ch == '-';
        }

        return builder.ToString().Trim('.', ' ', '-');
    }
}
