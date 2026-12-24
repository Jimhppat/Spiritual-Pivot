using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.Views;

public partial class PointBindingDialog : Window
{
    private readonly Action<Guid?, PlcPoint, string, string> _apply = (_, _, _, _) => { };

    public PointBindingDialog() => InitializeComponent();

    /// <param name="current">正在编辑的绑定，新增时为空。</param>
    /// <param name="apply">通道（没有时为空）、点位，以及开始和停止时写的内容。</param>
    internal PointBindingDialog(string title, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<BindablePlc> plcs,
        PointBinding? current, Action<Guid?, PlcPoint, string, string> apply) : this()
    {
        (Title, _apply) = (title, apply);
        ChannelRow.IsVisible = channels.Count > 1;
        Channel.ItemsSource = channels;
        Channel.SelectedItem = channels.FirstOrDefault(channel => channel.Id == current?.ChannelId) ?? channels.FirstOrDefault();
        Plc.SelectionChanged += (_, _) => ShowPoints();
        Point.SelectionChanged += (_, _) => ShowValues();
        Plc.ItemsSource = plcs;
        Plc.SelectedItem = plcs.FirstOrDefault(plc => plc.Device.Id == current?.DeviceId) ?? plcs.FirstOrDefault();
        if (current is null) return;
        Point.SelectedItem = ((BindablePlc)Plc.SelectedItem!).Points.First(item => current.Uses(item.Point));
        Fill(StartOption, StartValue, current.OnStart);
        Fill(StopOption, StopValue, current.OnStop);
    }

    private PlcPoint? SelectedPoint => (Point.SelectedItem as BindablePoint)?.Point;

    private void ShowPoints()
    {
        Point.ItemsSource = (Plc.SelectedItem as BindablePlc)?.Points;
        Point.SelectedIndex = 0;
    }

    // 开关量默认开始写 1、停止写 0，其余由用户填写。
    private void ShowValues()
    {
        if (SelectedPoint is not { } point) return;
        var options = PointControl.OptionsOf(point);
        Show(StartOption, StartValue, 1);
        Show(StopOption, StopValue, 0);

        void Show(ComboBox option, TextBox value, int preferred)
        {
            option.IsVisible = options.Count > 0;
            value.IsVisible = options.Count == 0;
            option.ItemsSource = new[] { PointBindingItem.Nothing }.Concat(options.Select(item => item.Name)).ToArray();
            value.PlaceholderText = options.Count == 0 ? $"{PointBindingItem.Nothing}，或 {PointControl.RangeText(point)}" : null;
            Fill(option, value, point.Type == PointType.Bit ? options.FirstOrDefault(item => item.Value == preferred)?.Name ?? "" : "");
        }
    }

    private static void Fill(ComboBox option, TextBox value, string text)
    {
        value.Text = text;
        option.SelectedItem = text.Length == 0 ? PointBindingItem.Nothing : text;
    }

    private static string Read(ComboBox option, TextBox value) => value.IsVisible ? value.Text ?? ""
        : option.SelectedIndex > 0 ? (string)option.SelectedItem! : "";

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _apply((Channel.SelectedItem as ChannelTwin)?.Id, SelectedPoint ?? throw new ArgumentException("请选择点位。"),
                Read(StartOption, StartValue), Read(StopOption, StopValue));
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Error.Text = ex.Message;
            Error.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
