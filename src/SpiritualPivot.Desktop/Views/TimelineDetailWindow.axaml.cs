using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>独立运行时间轴详情窗体：展示完整时间轴、同步节点参数与绑定流程动作。</summary>
public partial class TimelineDetailWindow : Window
{
    private readonly TimelineDetailViewModel _vm;

    public TimelineDetailWindow() : this(new TimelineDetailViewModel()) { }

    public TimelineDetailWindow(TimelineDetailViewModel viewModel)
    {
        _vm = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        TimelineCanvas.StageClicked += OnStageClicked;
        TimelineScroll.SizeChanged += OnTimelineScrollSizeChanged;
        _vm.PropertyChanged += OnViewModelChanged;
        Closed += OnWindowClosed;
        ApplyZoomWidth();
    }

    private void OnStageClicked(int index) => _vm.SelectNode(index);
    private void OnPrevClick(object? sender, RoutedEventArgs e) => _vm.SelectPrevious();
    private void OnNextClick(object? sender, RoutedEventArgs e) => _vm.SelectNext();
    private void OnZoom1xClick(object? sender, RoutedEventArgs e) => _vm.SetZoom(1.0);
    private void OnZoom2xClick(object? sender, RoutedEventArgs e) => _vm.SetZoom(2.0);
    private void OnZoom4xClick(object? sender, RoutedEventArgs e) => _vm.SetZoom(4.0);

    private void OnNodeCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TimelineNodeDetail node })
            _vm.SelectNode(node);
    }

    private void OnTimelineScrollSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyZoomWidth();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TimelineDetailViewModel.ZoomScale))
            ApplyZoomWidth();
    }

    private void ApplyZoomWidth()
    {
        if (_vm.ZoomScale <= 1.01)
        {
            TimelineScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            TimelineCanvas.Width = double.NaN;
            return;
        }
        TimelineScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        var viewport = TimelineScroll.Bounds.Width;
        TimelineCanvas.Width = viewport > 100 ? Math.Ceiling(viewport * _vm.ZoomScale) : double.NaN;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        TimelineCanvas.StageClicked -= OnStageClicked;
        TimelineScroll.SizeChanged -= OnTimelineScrollSizeChanged;
        _vm.PropertyChanged -= OnViewModelChanged;
        Closed -= OnWindowClosed;
    }
}
