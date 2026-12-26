using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.Controls;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>独立测试流程编排页，保存和返回由所在页面处理。</summary>
public partial class StepEditorView : UserControl
{
    private readonly DragTrigger _drag = new();

    public event EventHandler? SaveRequested;
    public event EventHandler? BackRequested;

    public StepEditorView()
    {
        InitializeComponent();
        BlockPalette.AddHandler(PointerPressedEvent, OnPalettePointerPressed, RoutingStrategies.Tunnel);
        BlockPalette.AddHandler(PointerMovedEvent, OnPalettePointerMoved, RoutingStrategies.Tunnel);
        BlockPalette.AddHandler(PointerReleasedEvent, (_, _) => _drag.Cancel(), RoutingStrategies.Tunnel);
        BlockPalette.AddHandler(PointerCaptureLostEvent, (_, _) => _drag.Cancel(), RoutingStrategies.Tunnel);
    }

    private FlowEditorViewModel? Editor => DataContext as FlowEditorViewModel;

    private void OnBackClick(object? sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void OnGroupClick(object? sender, RoutedEventArgs e) => Editor?.Group();
    private void OnUngroupClick(object? sender, RoutedEventArgs e) => Editor?.Ungroup();
    private void OnCopyClick(object? sender, RoutedEventArgs e) => Editor?.Copy();
    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => Editor?.Move(-1);
    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => Editor?.Move(1);
    private void OnDeleteClick(object? sender, RoutedEventArgs e) => Editor?.Delete();
    private void OnFillPairsClick(object? sender, RoutedEventArgs e) => Editor?.FillPairs();
    private void OnAddFirstClick(object? sender, RoutedEventArgs e) => Editor?.Add(FunctionOf(sender), isEnd: false);
    private void OnAddSecondClick(object? sender, RoutedEventArgs e) => Editor?.Add(FunctionOf(sender), isEnd: true);

    private void OnPalettePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(BlockPalette).Properties.IsLeftButtonPressed) return;
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (button is not { IsEnabled: true, DataContext: FlowBlockOption option } || !button.Classes.Contains("half")) return;
        _drag.Arm(e, BlockPalette, new LibraryDragPayload(option.Function, button.Classes.Contains("second")));
    }

    private void OnPalettePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_drag.TryConsume(e, BlockPalette, out var trigger, out var context)) return;
        _ = BeginPaletteDragAsync(trigger, (LibraryDragPayload)context);
    }

    private async Task BeginPaletteDragAsync(PointerPressedEventArgs trigger, LibraryDragPayload payload)
    {
        try
        {
            await FlowDragData.BeginAsync(trigger, payload, DragDropEffects.Copy);
        }
        finally
        {
            _drag.Finish();
        }
    }

    private static FlowFunction FunctionOf(object? sender) => ((FlowBlockOption)((Control)sender!).DataContext!).Function;
}
