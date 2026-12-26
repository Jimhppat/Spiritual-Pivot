using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

/// <summary>新建配方：填写名称和文件名。</summary>
public partial class RecipeDialog : Window
{
    private readonly Action<string, string, string>? _create;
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

    private void OnRecipeNameChanged(object? sender, TextChangedEventArgs e)
    {
        Error.IsVisible = false;
        if (_fileNameCustomized) return;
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
            _create?.Invoke(FileNameBox.Text ?? "", name, productName);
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
