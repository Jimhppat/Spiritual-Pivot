using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

public partial class RegularTopologyDialog : Window
{
    private readonly TopologyPageViewModel? _topology;
    private CancellationTokenSource? _generation;

    public RegularTopologyDialog() => InitializeComponent();

    internal RegularTopologyDialog(TopologyPageViewModel topology) : this()
    {
        _topology = topology;
        DataContext = new RegularTopologyViewModel(topology.ProjectName, topology.Profile);
        Opened += (_, _) => LevelInputs.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }

    private void OnQuantityFocus(object? sender, RoutedEventArgs e) => (sender as TextBox)?.SelectAll();

    private async void OnGenerateClick(object? sender, RoutedEventArgs e)
    {
        if (_topology is null || _generation is not null ||
            DataContext is not RegularTopologyViewModel { Plan: { } plan }) return;

        using var cancellation = new CancellationTokenSource();
        _generation = cancellation;
        LevelInputs.IsEnabled = false;
        Generate.IsVisible = false;
        Progress.IsVisible = true;
        try
        {
            await _topology.GenerateTopologyAsync(plan, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 编辑器已撤回本次生成的节点，按用户的取消请求关闭窗口。
            Progress.Text = "已取消生成";
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "生成拓扑失败", ex);
            return;
        }
        finally
        {
            _generation = null;
            LevelInputs.IsEnabled = true;
            Generate.IsVisible = true;
            Progress.IsVisible = false;
        }
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_generation is null) return;

        e.Cancel = true;
        Progress.Text = "正在取消…";
        _generation.Cancel();
    }
}
