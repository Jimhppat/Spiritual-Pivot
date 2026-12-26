using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>测试配方参数与时序编辑页，保存、返回和独立时间轴窗体由本页管理。</summary>
public partial class RecipeParamEditorView : UserControl
{
    private TimelineDetailWindow? _detailWindow;
    private TimelineDetailViewModel? _detailVm;
    private RecipeEditorViewModel? _observedEditor;

    public event EventHandler? SaveRequested;
    public event EventHandler? BackRequested;

    public RecipeParamEditorView() => InitializeComponent();

    private RecipeEditorViewModel? Editor => DataContext as RecipeEditorViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (!ReferenceEquals(_observedEditor, Editor)) CloseDetailWindow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CloseDetailWindow();
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        CloseDetailWindow();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void OnClearOrphansClick(object? sender, RoutedEventArgs e) => Editor?.ClearOrphanParams();
    private void OnParametersTabClick(object? sender, RoutedEventArgs e) => Editor?.SelectTab(RecipeEditorTab.Parameters);
    private void OnScheduleTabClick(object? sender, RoutedEventArgs e) => Editor?.SelectTab(RecipeEditorTab.Schedule);
    private void OnAddPackClick(object? sender, RoutedEventArgs e) => Editor?.AddPack();
    private void OnDuplicatePackClick(object? sender, RoutedEventArgs e) => Editor?.DuplicatePack();
    private void OnDeletePackClick(object? sender, RoutedEventArgs e) => Editor?.DeletePack();
    private void OnAddGroupClick(object? sender, RoutedEventArgs e) => Editor?.AddGroup();
    private void OnDuplicateGroupClick(object? sender, RoutedEventArgs e) => Editor?.DuplicateGroup();
    private void OnMoveGroupUpClick(object? sender, RoutedEventArgs e) => Editor?.MoveGroupUp();
    private void OnMoveGroupDownClick(object? sender, RoutedEventArgs e) => Editor?.MoveGroupDown();
    private void OnDeleteGroupClick(object? sender, RoutedEventArgs e) => Editor?.DeleteGroup();
    private void OnAddStageClick(object? sender, RoutedEventArgs e) => Editor?.AddStage();
    private void OnGroupScheduleClick(object? sender, RoutedEventArgs e) => Editor?.GroupSchedule();
    private void OnUngroupScheduleClick(object? sender, RoutedEventArgs e) => Editor?.UngroupSchedule();
    private void OnDuplicateScheduleClick(object? sender, RoutedEventArgs e) => Editor?.DuplicateSchedule();
    private void OnMoveScheduleUpClick(object? sender, RoutedEventArgs e) => Editor?.MoveScheduleUp();
    private void OnMoveScheduleDownClick(object? sender, RoutedEventArgs e) => Editor?.MoveScheduleDown();
    private void OnDeleteScheduleClick(object? sender, RoutedEventArgs e) => Editor?.DeleteSchedule();

    private void OnTimelinePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Editor is not { HasTimeline: true } editor) return;
        if (_detailWindow is not null && _detailVm is not null)
        {
            _detailVm.RefreshFrom(editor);
            _detailWindow.Activate();
            return;
        }

        _detailVm = new TimelineDetailViewModel();
        _detailVm.RefreshFrom(editor);
        _observedEditor = editor;
        _observedEditor.PropertyChanged += OnObservedEditorChanged;

        _detailWindow = new TimelineDetailWindow(_detailVm);
        _detailWindow.Closed += OnDetailWindowClosed;
        if (TopLevel.GetTopLevel(this) is Window owner) _detailWindow.Show(owner);
        else _detailWindow.Show();
    }

    private void OnObservedEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_detailVm is null || _observedEditor is null) return;
        if (e.PropertyName is nameof(RecipeEditorViewModel.Timeline)
            or nameof(RecipeEditorViewModel.TimelineSummary)
            or nameof(RecipeEditorViewModel.Name)
            or nameof(RecipeEditorViewModel.ProductName)
            or nameof(RecipeEditorViewModel.SelectedFlow)
            or nameof(RecipeEditorViewModel.ParameterPacks))
        {
            _detailVm.RefreshFrom(_observedEditor);
        }
    }

    private void OnDetailWindowClosed(object? sender, EventArgs e)
    {
        if (_observedEditor is not null) _observedEditor.PropertyChanged -= OnObservedEditorChanged;
        if (_detailWindow is not null) _detailWindow.Closed -= OnDetailWindowClosed;
        (_observedEditor, _detailWindow, _detailVm) = (null, null, null);
    }

    private void CloseDetailWindow()
    {
        var window = _detailWindow;
        OnDetailWindowClosed(this, EventArgs.Empty);
        window?.Close();
    }

    private void OnPackCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ParameterPackItem pack }) Editor?.SelectPack(pack);
    }

    private void OnGroupCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ScheduleGroupItem group }) Editor?.SelectGroup(group);
    }

    private void OnScheduleCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ScheduleNodeEdit node })
            Editor?.SelectSchedule(node, extend: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }
}
