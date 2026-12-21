using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.Views;

public partial class BarcodeSettingsDialog : Window
{
    private readonly TopologyPageViewModel _topology = null!;
    private readonly BarcodeSettingsViewModel _viewModel = null!;

    public BarcodeSettingsDialog() => InitializeComponent();

    internal BarcodeSettingsDialog(TopologyPageViewModel topology)
        : this()
    {
        _topology = topology;
        DataContext = _viewModel = new BarcodeSettingsViewModel(topology);
    }

    private async void OnSaveDefaultsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.TryBuildDefaults() is not { } defaults) return;
        try
        {
            SaveDefaults.IsEnabled = false;
            await _topology.ApplyBarcodeDefaultsAsync(defaults);
            Close();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "保存条码默认值失败", ex);
        }
        finally
        {
            SaveDefaults.IsEnabled = _viewModel.CanSaveDefaults;
        }
    }

    private async void OnApplyBatchClick(object? sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanApplyBatch || _viewModel.BatchCount is not int count) return;
        var message = _viewModel.BatchSummary + "。已有扫描会话不受影响。";
        if (!await ProjectDialog.ConfirmAsync(this, "确认批量设置条码", message, "应用设置")) return;

        try
        {
            ApplyBatch.IsEnabled = false;
            await _topology.ApplyBarcodeBatchAsync(
                _viewModel.SelectedScope.NodeId,
                _viewModel.SelectedType.Type,
                count);
            Close();
        }
        catch (Exception ex)
        {
            await ProjectDialog.ShowErrorAsync(this, "批量设置条码失败", ex);
        }
        finally
        {
            ApplyBatch.IsEnabled = _viewModel.CanApplyBatch;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
