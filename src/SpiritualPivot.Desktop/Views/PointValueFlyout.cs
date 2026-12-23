using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Views;

/// <summary>输入实际值后下发，内容不对时不关闭。</summary>
internal sealed class PointValueFlyout : Flyout
{
    private readonly PlcPoint _point;
    private readonly Action<PointPreset> _send;
    private readonly TextBox _value;
    private readonly TextBlock _error = new() { IsVisible = false, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, MaxWidth = 230 };

    public PointValueFlyout(PlcPoint point, Action<PointPreset> send)
    {
        (_point, _send) = (point, send);
        Placement = PlacementMode.BottomEdgeAlignedLeft;
        _value = new TextBox { Width = 170, PlaceholderText = PointControl.RangeText(point) };
        AutomationProperties.SetName(_value, $"{point.Name}的实际值");
        _value.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Apply();
        };
        var button = new Button { Content = "下发", Classes = { "projectAction", "accent" } };
        button.Click += (_, _) => Apply();
        Content = new StackPanel
        {
            Margin = new(10), Spacing = 8,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _value, button } },
                _error
            }
        };
        Opened += (_, _) => _value.Focus();
    }

    private void Apply()
    {
        try
        {
            var command = PointControl.FromNumber(_point, _value.Text);
            Hide();
            _send(command);
        }
        catch (ArgumentException ex)
        {
            _error.Text = ex.Message;
            _error.IsVisible = true;
        }
    }
}
