using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>胶囊式分段滑块，支持点击、拖动与方向键切换。</summary>
public sealed class CabinetCapsuleSlider : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<string>?> ItemsProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, IReadOnlyList<string>?>(nameof(Items));

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, int>(
            nameof(SelectedIndex), defaultValue: -1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, bool>(nameof(IsCompact));

    private readonly ScrollViewer _scrollViewer;
    private readonly Border _track;
    private readonly Canvas _thumbCanvas;
    private readonly Border _thumb;
    private readonly StackPanel _itemsPanel;
    private readonly List<CapsuleSegmentHost> _segments = [];
    private readonly Transitions _thumbTransitions;

    private bool _isPointerDown;
    private bool _isDragging;
    private bool _grabbedActive;
    private double _dragStartX;
    private double _dragStartThumbLeft;
    private int _pressedIndex = -1;
    private int _dragNearestIndex = -1;
    private double _currentThumbLeft;
    private double _currentThumbWidth;

    public CabinetCapsuleSlider()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        Focusable = true;

        _thumbTransitions = CreateThumbTransitions();
        _thumb = new Border
        {
            Background = BrutalTheme.Signal,
            BorderBrush = BrutalTheme.Ink,
            IsHitTestVisible = false,
            Transitions = _thumbTransitions,
            IsVisible = false
        };
        Canvas.SetTop(_thumb, 0);

        _thumbCanvas = new Canvas { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        _thumbCanvas.Children.Add(_thumb);

        _itemsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _itemsPanel.LayoutUpdated += OnItemsLayoutUpdated;

        _track = BuildTrack(_thumbCanvas, _itemsPanel);
        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _track
        };

        Content = _scrollViewer;
        ApplySize();
    }

    public IReadOnlyList<string>? Items
    {
        get => GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsProperty) RebuildSegments();
        else if (change.Property == IsCompactProperty) ApplySize();
        else if (change.Property == SelectedIndexProperty)
        {
            SyncVisualState(animate: !_isDragging);
            EnsureSelectedVisible();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_segments.Count == 0) return;

        if (e.Key is Key.Right or Key.Left)
        {
            var step = e.Key == Key.Right ? 1 : -1;
            SelectedIndex = (SelectedIndex + step + _segments.Count) % _segments.Count;
            e.Handled = true;
        }
    }

    private static Transitions CreateThumbTransitions() =>
    [
        new DoubleTransition { Property = Canvas.LeftProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() },
        new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() }
    ];

    private Border BuildTrack(Canvas thumbCanvas, StackPanel itemsPanel)
    {
        var trackContent = new Grid();
        trackContent.Children.Add(thumbCanvas);
        trackContent.Children.Add(itemsPanel);

        var track = new Border
        {
            Background = BrutalTheme.White,
            BorderBrush = BrutalTheme.Ink,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = trackContent
        };
        track.PointerPressed += OnTrackPointerPressed;
        track.PointerMoved += OnTrackPointerMoved;
        track.PointerReleased += OnTrackPointerReleased;
        track.PointerCaptureLost += OnTrackPointerCaptureLost;
        return track;
    }

    private void ApplySize()
    {
        var thumbHeight = IsCompact ? 20d : 32;
        _thumb.Height = _thumbCanvas.Height = thumbHeight;
        _thumb.CornerRadius = new CornerRadius(thumbHeight / 2);
        _thumb.BorderThickness = new Thickness(IsCompact ? 1.5 : 2);

        var trackHeight = IsCompact ? 24d : 42;
        _track.Height = trackHeight;
        _track.CornerRadius = new CornerRadius(trackHeight / 2);
        _track.Padding = new Thickness(IsCompact ? 2 : 3);
        _track.BorderThickness = new Thickness(IsCompact ? 0 : 2.5);
        _track.BoxShadow = IsCompact ? default : BoxShadows.Parse("4 4 0 0 #0D0D0D");
        _scrollViewer.Padding = IsCompact ? default : new Thickness(0, 0, 6, 6);
        RebuildSegments();
    }

    private void RebuildSegments()
    {
        _itemsPanel.Children.Clear();
        _segments.Clear();

        var items = Items;
        if (items is null || items.Count == 0)
        {
            _thumb.IsVisible = false;
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var host = CapsuleSliderGeometry.BuildSegment(items[i], IsCompact, _thumb.Height, showDivider: i > 0);
            _itemsPanel.Children.Add(host.Container);
            _segments.Add(host);
        }

        SyncVisualState(animate: false);
    }

    private void OnItemsLayoutUpdated(object? sender, EventArgs e)
    {
        if (_isDragging || _segments.Count == 0) return;

        var active = SelectedIndex;
        if (active < 0 || active >= _segments.Count) { _thumb.IsVisible = false; return; }

        var bounds = _segments[active].Container.Bounds;
        if (bounds.Width <= 0) return;

        if (!_thumb.IsVisible || Math.Abs(_currentThumbWidth - bounds.Width) > 0.5 ||
            Math.Abs(_currentThumbLeft - bounds.X) > 0.5)
            PositionThumb(bounds.X, bounds.Width, animate: false);
    }

    private void OnTrackPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_segments.Count == 0 || !e.GetCurrentPoint(_track).Properties.IsLeftButtonPressed) return;

        Focus();
        var pointInPanel = e.GetPosition(_itemsPanel);
        var hitIndex = CapsuleSliderGeometry.HitTestSegment(_segments, pointInPanel.X);
        if (hitIndex < 0) return;

        _isPointerDown = true;
        _isDragging = false;
        _pressedIndex = hitIndex;
        _dragNearestIndex = SelectedIndex >= 0 ? SelectedIndex : hitIndex;
        _grabbedActive = hitIndex == SelectedIndex;
        _dragStartX = pointInPanel.X;
        _dragStartThumbLeft = _currentThumbLeft;

        e.Pointer.Capture(_track);
        e.Handled = true;
    }

    private void OnTrackPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerDown || _segments.Count == 0) return;

        var pointInPanel = e.GetPosition(_itemsPanel);
        var dx = pointInPanel.X - _dragStartX;
        if (!_isDragging && Math.Abs(dx) >= 4) { _isDragging = true; _thumb.Transitions = null; }
        if (!_isDragging) return;

        var rawLeft = _grabbedActive ? _dragStartThumbLeft + dx : pointInPanel.X - _currentThumbWidth / 2.0;
        var clampedLeft = Math.Clamp(rawLeft, _segments[0].Container.Bounds.X, _segments[^1].Container.Bounds.X);
        var width = CapsuleSliderGeometry.InterpolateSegmentWidth(_segments, clampedLeft);
        PositionThumb(clampedLeft, width, animate: false);

        var nearest = CapsuleSliderGeometry.FindNearestSegment(_segments, clampedLeft + width / 2.0);
        if (nearest != _dragNearestIndex)
        {
            _dragNearestIndex = nearest;
            UpdateSegmentHighlights(nearest);
        }

        e.Handled = true;
    }

    private void OnTrackPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPointerDown) return;
        FinishDrag(e.Pointer, commitIndex: _isDragging ? _dragNearestIndex : _pressedIndex);
        e.Handled = true;
    }

    private void OnTrackPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isPointerDown) FinishDrag(pointer: null, commitIndex: SelectedIndex);
    }

    private void FinishDrag(IPointer? pointer, int commitIndex)
    {
        _isPointerDown = false;
        _isDragging = false;
        if (pointer is not null && Equals(pointer.Captured, _track)) pointer.Capture(null);

        _thumb.Transitions = _thumbTransitions;
        if (commitIndex >= 0 && commitIndex < _segments.Count && commitIndex != SelectedIndex)
            SelectedIndex = commitIndex;
        else
            SyncVisualState(animate: true);
    }

    private void SyncVisualState(bool animate)
    {
        var active = SelectedIndex;
        if (active < 0 || active >= _segments.Count)
        {
            _thumb.IsVisible = false;
            UpdateSegmentHighlights(-1);
            return;
        }

        UpdateSegmentHighlights(active);
        var bounds = _segments[active].Container.Bounds;
        if (bounds.Width > 0) PositionThumb(bounds.X, bounds.Width, animate);
    }

    private void PositionThumb(double left, double width, bool animate)
    {
        _currentThumbLeft = left;
        _currentThumbWidth = width;
        _thumb.IsVisible = true;
        if (!animate)
        {
            var prev = _thumb.Transitions;
            _thumb.Transitions = null;
            _thumb.Width = width;
            Canvas.SetLeft(_thumb, left);
            _thumb.Transitions = prev;
            return;
        }

        _thumb.Width = width;
        Canvas.SetLeft(_thumb, left);
    }

    private void UpdateSegmentHighlights(int activeIndex)
    {
        for (var i = 0; i < _segments.Count; i++)
        {
            _segments[i].Label.Foreground = i == activeIndex ? BrutalTheme.White : BrutalTheme.Ink;
            if (_segments[i].Divider is { } divider)
                divider.IsVisible = i != activeIndex && i - 1 != activeIndex;
        }
    }

    private void EnsureSelectedVisible()
    {
        var active = SelectedIndex;
        if (active >= 0 && active < _segments.Count) _segments[active].Container.BringIntoView();
    }
}
