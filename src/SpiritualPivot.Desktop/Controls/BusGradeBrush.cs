using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>把总线分级换成 App.axaml 中的颜色。</summary>
public static class BusGradeBrush
{
    public static FuncValueConverter<BusGrade, IBrush?> Converter { get; } = new(grade =>
        Avalonia.Application.Current?.FindResource(grade switch
        {
            BusGrade.Good => "LinkGoodBrush",
            BusGrade.Fair => "LinkFairBrush",
            BusGrade.Slow => "LinkSlowBrush",
            BusGrade.Bad => "LinkBadBrush",
            BusGrade.Idle => "SecondaryTextBrush",
            _ => "InkBrush"
        }) as IBrush);
}
