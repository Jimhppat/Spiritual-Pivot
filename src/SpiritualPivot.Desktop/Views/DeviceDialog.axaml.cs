using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Views;

public partial class DeviceDialog : Window
{
    private readonly Action<DeviceModel, string, int, int> _apply = null!;

    public DeviceDialog() => InitializeComponent();

    /// <param name="device">要编辑的模块，为 null 时新增。</param>
    /// <param name="station">预填的从站号。</param>
    /// <param name="apply">型号、名称、从站号和数量，校验不通过时抛出异常。</param>
    internal DeviceDialog(DeviceDefinition? device, int station, Action<DeviceModel, string, int, int> apply) : this()
    {
        _apply = apply;
        Model.ItemsSource = DeviceModel.All.Select(model => model.Name).ToArray();
        Model.SelectedIndex = device is null ? 0 : DeviceModel.All.ToList().FindIndex(model => model.Id == device.Model);
        DeviceName.Text = device?.Name;
        Station.Text = station.ToString();
        if (device is not null)
        {
            Title = "编辑模块";
            StationLabel.Text = "从站号";
            CountField.IsVisible = false;
        }
        Model.SelectionChanged += (_, _) => ShowFields();
        ShowFields();
        Opened += (_, _) => DeviceName.Focus();
    }

    private bool HasStation => DeviceModel.All[Model.SelectedIndex].MaxStation is not null;

    private void ShowFields()
    {
        StationFields.IsVisible = HasStation;
        Error.IsVisible = false;
    }

    private static int Number(TextBox box, string label) => int.TryParse(box.Text, out var value) && value > 0
        ? value : throw new ArgumentException($"{label}必须为正整数。");

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var (station, count) = HasStation ? (Number(Station, "从站号"), Number(Count, "数量")) : (1, 1);
            _apply(DeviceModel.All[Model.SelectedIndex], DeviceName.Text ?? "", station, count);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
