using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>新建配方：填写名称、产品、绑定测试流程和文件名。</summary>
public partial class RecipeDialog : Window
{
    private readonly IReadOnlyList<TestFlow> _flows = [];
    private readonly Action<string, string, string, Guid?>? _create;
    private bool _fileNameCustomized;
    private bool _syncingFileName;

    public RecipeDialog() => InitializeComponent();

    internal RecipeDialog(IReadOnlyList<TestFlow> availableFlows, Action<string, string, string, Guid?> create) : this()
    {
        _flows = availableFlows;
        _create = create;
        FlowBox.ItemsSource = new[] { "暂不绑定" }.Concat(availableFlows.Select(flow => flow.Name)).ToArray();
        FlowBox.SelectedIndex = availableFlows.Count > 0 ? 1 : 0;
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
            var index = FlowBox.SelectedIndex;
            Guid? flowId = index > 0 && index <= _flows.Count ? _flows[index - 1].Id : null;
            _create?.Invoke(FileNameBox.Text ?? "", name, productName, flowId);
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
