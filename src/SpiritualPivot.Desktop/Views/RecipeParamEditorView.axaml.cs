using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SpiritualPivot.Desktop.ViewModels.Steps;

namespace SpiritualPivot.Desktop.Views;

/// <summary>测试配方编辑页，管理保存、返回与独立时间轴窗体。</summary>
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
}
