using Avalonia.Controls;
using Avalonia.Media;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Views;

/// <summary>按点位选择名称或输入实际值后下发。</summary>
internal static class PointSendFlyout
{
    public static void Show(Control anchor, PlcPoint point, Action<PointPreset> send)
    {
        var options = PointControl.OptionsOf(point);
        if (options.Count == 0)
        {
            new PointValueFlyout(point, send).ShowAt(anchor);
            return;
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var command in options)
        {
            var option = new MenuItem { Header = new TextBlock { Text = command.Name, FontWeight = FontWeight.Bold } };
            option.Click += (_, _) => send(command);
            menu.Items.Add(option);
        }

        menu.ShowAt(anchor);
    }
}
