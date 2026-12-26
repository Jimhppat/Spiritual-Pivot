using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>可视化垂直测试流程画布，支持拖拽落点与成对竖线。</summary>
public sealed class StepTable : UserControl
{
    private readonly Border _header = new() { Background = BrutalTheme.Ink };
    private readonly Border _startTerminal, _startDropLine, _endTerminal, _endDropLine;
    private readonly TextBlock _emptyLabel = new()
    {
        Text = "暂无步骤", FontSize = 16, FontWeight = FontWeight.ExtraBold,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 20)
    };
    private readonly ListBox _list = new()
    {
        Background = Brushes.Transparent, Padding = default,
        ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
        ItemTemplate = new FuncDataTemplate<StepRow>((row, _) => row is null ? null : StepFlowRowFactory.CreateRow(row))
    };
    private readonly DragTrigger _drag = new();
    private StepEditorViewModel? _editor;
    private Border? _activeDropLine;

    public StepTable()
    {
        (_startTerminal, _startDropLine) = StepFlowRowFactory.CreateTerminal(isStart: true);
        (_endTerminal, _endDropLine) = StepFlowRowFactory.CreateTerminal(isStart: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        var flowSurface = new StackPanel { Background = Brushes.Transparent, Children = { _startTerminal, _emptyLabel, _list, _endTerminal } };
        DragDrop.SetAllowDrop(flowSurface, true);
        flowSurface.AddHandler(DragDrop.DragOverEvent, OnFlowDragOver);
        flowSurface.AddHandler(DragDrop.DragLeaveEvent, OnFlowDragLeave);
        flowSurface.AddHandler(DragDrop.DropEvent, OnFlowDrop);

        var vertical = new ScrollViewer { Content = flowSurface, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new Grid { RowDefinitions = new("Auto,*") };
        Grid.SetIsSharedSizeScope(body, true);
        Grid.SetRow(vertical, 1);
        body.Children.AddRange([_header, vertical]);

        var horizontal = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        horizontal.SizeChanged += (_, e) => body.MinWidth = e.NewSize.Width;
        Content = horizontal;

        _list.SelectionChanged += (_, _) => { if (_editor is not null) _editor.SelectedRow = _list.SelectedItem as StepRow; };
        _list.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, (_, _) => _drag.Cancel(), RoutingStrategies.Tunnel);
        _list.AddHandler(PointerCaptureLostEvent, (_, _) => _drag.Cancel(), RoutingStrategies.Tunnel);
        _list.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_editor is not null) _editor.PropertyChanged -= OnEditorChanged;
        _editor = DataContext as StepEditorViewModel;
        if (_editor is null) return;
        _editor.PropertyChanged += OnEditorChanged;
        ShowRows();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StepEditorViewModel.Rows)) ShowRows();
        else if (e.PropertyName == nameof(StepEditorViewModel.SelectedRow)) ShowSelection();
    }

    private void ShowRows()
    {
        ClearDropIndicator();
        _header.Child = StepFlowRowFactory.CreateHeader(_editor!.Lanes);
        _list.ItemsSource = _editor.Rows;
        _emptyLabel.IsVisible = !_editor.HasRows;
        ShowSelection();
    }

    private void ShowSelection()
    {
        if (ReferenceEquals(_list.ItemsSource, _editor!.Rows)) _list.SelectedItem = _editor.SelectedRow;
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: StepRow row } item) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _editor?.Select(row.Item, extend: true);
            item.Focus();
            e.Handled = true;
            return;
        }
        _drag.Arm(e, _list, row);
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_editor is null || !_drag.TryConsume(e, _list, out var trigger, out var context)) return;
        var row = (StepRow)context;
        if (!_editor.Marked.Contains(row.Item)) _editor.Select(row.Item);
        _ = BeginMoveDragAsync(trigger, _editor, [.. _editor.Marked]);
    }

    private async Task BeginMoveDragAsync(PointerPressedEventArgs trigger, StepEditorViewModel editor, IReadOnlyList<ItemEdit> items)
    {
        try
        {
            await FlowDragData.BeginAsync(trigger, new MoveDragPayload(editor, items), DragDropEffects.Move);
        }
        finally
        {
            _drag.Finish();
            ClearDropIndicator();
        }
    }

    private void OnFlowDragOver(object? sender, DragEventArgs e)
    {
        if (_editor is null || FlowDragData.Read(e) is not { } payload || ResolveDrop(e) is not { } drop)
        {
            RejectDrag(e);
            return;
        }
        var effect = AllowedEffect(payload, drop.Target.Slot);
        if (effect == DragDropEffects.None)
        {
            RejectDrag(e);
            return;
        }
        e.DragEffects = effect;
        e.Handled = true;
        SetDropIndicator(drop.Indicator);
    }

    private void OnFlowDragLeave(object? sender, DragEventArgs e) => ClearDropIndicator();

    private void OnFlowDrop(object? sender, DragEventArgs e)
    {
        ClearDropIndicator();
        if (_editor is null || FlowDragData.Read(e) is not { } payload || ResolveDrop(e) is not { } drop) return;
        if (payload is LibraryDragPayload lib && _editor.CanInsertAt(lib.Function, lib.IsEnd, drop.Target.Slot))
        {
            _editor.InsertAt(lib.Function, lib.IsEnd, drop.Target.Slot);
            FocusSelected();
        }
        else if (payload is MoveDragPayload move && ReferenceEquals(move.Editor, _editor) && _editor.MoveTo(move.Items, drop.Target.Slot))
        {
            FocusSelected();
        }
        e.Handled = true;
    }

    private DragDropEffects AllowedEffect(FlowDragPayload payload, FlowSlot slot) => payload switch
    {
        LibraryDragPayload lib => _editor!.CanInsertAt(lib.Function, lib.IsEnd, slot) ? DragDropEffects.Copy : DragDropEffects.None,
        MoveDragPayload move when ReferenceEquals(move.Editor, _editor) => _editor!.CanMoveTo(move.Items, slot) ? DragDropEffects.Move : DragDropEffects.None,
        _ => DragDropEffects.None
    };

    private (FlowDropTarget Target, Border Indicator)? ResolveDrop(DragEventArgs e)
    {
        var visual = e.Source as Visual;
        if (visual?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: StepRow row } item)
            return ResolveRowIndicator(e, item, row, visual);
        if (visual is not null && (ReferenceEquals(visual, _startTerminal) || _startTerminal.IsVisualAncestorOf(visual)))
            return (new(new(_editor!.Plan, 0), null, DropZone.Before), _startDropLine);
        return (new(new(_editor!.Plan, _editor.Plan.Items.Count), null, DropZone.After), _endDropLine);
    }

    private static (FlowDropTarget Target, Border Indicator)? ResolveRowIndicator(DragEventArgs e, ListBoxItem item, StepRow row, Visual source)
    {
        var handles = item.GetVisualDescendants().OfType<Border>().Select(b => b.Tag as FlowRowHandles).FirstOrDefault(h => h is not null);
        if (handles is null) return null;

        var closing = source.GetVisualAncestors().Prepend(source).OfType<Border>()
            .FirstOrDefault(b => b.Classes.Contains("loopClose") && b.Tag is LoopEdit);
        if (closing?.Tag is LoopEdit loop && handles.ClosingLines.TryGetValue(loop, out var closeLine))
            return (FlowPlanOps.ResolveRowDrop(row, 1.0, loop), closeLine);

        var ratio = item.Bounds.Height > 0 ? Math.Clamp(e.GetPosition(item).Y / item.Bounds.Height, 0, 1) : 0.5;
        var target = FlowPlanOps.ResolveRowDrop(row, ratio);
        var indicator = target.Zone switch
        {
            DropZone.Before => handles.TopLine,
            DropZone.Inside => handles.InsideLine,
            _ => handles.BottomLine
        };
        return (target, indicator);
    }

    private void RejectDrag(DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        e.Handled = true;
        ClearDropIndicator();
    }

    private void SetDropIndicator(Border line)
    {
        if (ReferenceEquals(_activeDropLine, line)) return;
        ClearDropIndicator();
        _activeDropLine = line;
        _activeDropLine.IsVisible = true;
    }

    private void ClearDropIndicator()
    {
        if (_activeDropLine is null) return;
        _activeDropLine.IsVisible = false;
        _activeDropLine = null;
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor is null || (e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        var offset = e.Key switch { Key.Up => -1, Key.Down => 1, _ => 0 };
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None) _editor.Delete();
        else if (offset != 0 && e.KeyModifiers == KeyModifiers.Alt) _editor.Move(offset);
        else if (offset != 0 && e.KeyModifiers == KeyModifiers.Shift) Extend(offset);
        else return;
        e.Handled = true;
        FocusSelected();
    }

    /// <summary>连选到同一处的前一项或后一项，跳过循环里的行。</summary>
    private void Extend(int offset)
    {
        if (_editor!.SelectedRow is not { Item: { } current }) return;
        var siblings = current.Parent.Items;
        var index = siblings.IndexOf(current) + offset;
        if (index >= 0 && index < siblings.Count) _editor.Select(siblings[index], extend: true);
    }

    private void FocusSelected()
    {
        if (_editor!.SelectedRow is not { } row) return;
        _list.UpdateLayout();
        _list.ContainerFromItem(row)?.Focus();
    }
}
