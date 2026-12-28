using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SpiritualPivot.Desktop.Views;

/// <summary>新建测试流程：填写名称和文件名。</summary>
public partial class FlowDialog : Window
{
    private readonly Action<string, string>? _create;
    private bool _fileNameCustomized;
    private bool _syncingFileName;

    public FlowDialog() => InitializeComponent();

    internal FlowDialog(Action<string, string> create) : this()
    {
        _create = create;
        FileNameBox.TextChanged += (_, _) =>
        {
            if (!_syncingFileName) _fileNameCustomized = true;
        };
        Opened += (_, _) => FlowNameBox.Focus();
    }

    private void OnFlowNameChanged(object? sender, TextChangedEventArgs e)
    {
        Error.IsVisible = false;
        if (_fileNameCustomized) return;
        _syncingFileName = true;
        try
        {
            FileNameBox.Text = RecipeDialog.SuggestFileStem(FlowNameBox.Text);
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
            _create?.Invoke(FileNameBox.Text ?? "", FlowNameBox.Text ?? "");
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
