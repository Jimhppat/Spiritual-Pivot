using Avalonia.Controls;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.ViewModels;

namespace SpiritualPivot.Desktop.Views;

/// <summary>参数设定页，胶囊切换各类参数。</summary>
public partial class ParameterPage : ContentPage
{
    public event EventHandler? NavigateToTopologyRequested;

    public ParameterPage() => InitializeComponent();

    internal ParameterPage(TopologyPageViewModel topology, ZoneParameterViewModel zones) : this()
    {
        DataContext = topology;
        ZoneSection.DataContext = zones;

        (string Label, Control View)[] sections = [("温区参数", ZoneSection)];
        SectionSlider.Items = [.. sections.Select(section => section.Label)];
        SectionSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != CabinetCapsuleSlider.SelectedIndexProperty) return;
            for (var i = 0; i < sections.Length; i++) sections[i].View.IsVisible = i == SectionSlider.SelectedIndex;
        };
        SectionSlider.SelectedIndex = 0;
    }

    private void OnNavigateTopologyClick(object? sender, RoutedEventArgs e) =>
        NavigateToTopologyRequested?.Invoke(this, EventArgs.Empty);
}
