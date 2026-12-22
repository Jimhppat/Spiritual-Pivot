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

/// <summary>
/// 工业新野兽派胶囊式滑块：严格居左紧凑排布，支持点击切换、鼠标按住 1:1 拖动吸附与键盘左右切换。
/// 监控页用来切换柜体，信息栏用紧凑尺寸切换实机与仿真。仅承载选项名称，不附带统计或无关信息。
/// </summary>
public sealed class CabinetCapsuleSlider : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<string>?> ItemsProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, IReadOnlyList<string>?>(nameof(Items));

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, int>(
            nameof(SelectedIndex),
            defaultValue: -1,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<CabinetCapsuleSlider, bool>(nameof(IsCompact));

    private static readonly IBrush TrackBackgroundBrush = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IBrush InkBrush = new SolidColorBrush(Color.Parse("#0D0D0D"));
    private static readonly IBrush SignalOrangeBrush = new SolidColorBrush(Color.Parse("#FF4D00"));
    private static readonly IBrush ActiveTextBrush = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IBrush InactiveTextBrush = new SolidColorBrush(Color.Parse("#0D0D0D"));
    private static readonly IBrush SeparatorBrush = new SolidColorBrush(Color.Parse("#CFCBC0"));
    private static readonly FontFamily DisplayFont = new("Bahnschrift, Microsoft YaHei UI");

    private readonly ScrollViewer _scrollViewer;
    private readonly Border _track;
    private readonly Canvas _thumbCanvas;
    private readonly Border _thumb;
    private readonly StackPanel _itemsPanel;
    private readonly List<SegmentHost> _segments = [];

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

        _thumbTransitions =
        [
            new DoubleTransition
            {
                Property = Canvas.LeftProperty,
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new CubicEaseOut()
            },
            new DoubleTransition
            {
                Property = WidthProperty,
                Duration = TimeSpan.FromMilliseconds(200),
                Easing = new CubicEaseOut()
            }
        ];

        _thumb = new Border
        {
            Background = SignalOrangeBrush,
            BorderBrush = InkBrush,
            IsHitTestVisible = false,
            Transitions = _thumbTransitions,
            IsVisible = false
        };
        Canvas.SetTop(_thumb, 0);

        _thumbCanvas = new Canvas
        {
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        _thumbCanvas.Children.Add(_thumb);

        _itemsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        _itemsPanel.LayoutUpdated += OnItemsLayoutUpdated;

        var trackContent = new Grid();
        trackContent.Children.Add(_thumbCanvas);
        trackContent.Children.Add(_itemsPanel);

        _track = new Border
        {
            Background = TrackBackgroundBrush,
            BorderBrush = InkBrush,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = trackContent
        };

        _track.PointerPressed += OnTrackPointerPressed;
        _track.PointerMoved += OnTrackPointerMoved;
        _track.PointerReleased += OnTrackPointerReleased;
        _track.PointerCaptureLost += OnTrackPointerCaptureLost;

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _track
        };

        Content = _scrollViewer;
        ApplySize();
    }

    // 紧凑尺寸总高 24，放得进 32 DIP 的信息栏。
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

        if (change.Property == ItemsProperty)
        {
            RebuildSegments();
        }
        else if (change.Property == IsCompactProperty)
        {
            ApplySize();
        }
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

        if (e.Key == Key.Right)
        {
            SelectedIndex = (SelectedIndex + 1 + _segments.Count) % _segments.Count;
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            SelectedIndex = (SelectedIndex - 1 + _segments.Count) % _segments.Count;
            e.Handled = true;
        }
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
            var label = new TextBlock
            {
                Text = items[i],
                FontFamily = DisplayFont,
                FontSize = IsCompact ? 12 : 13,
                FontWeight = FontWeight.ExtraBold,
                LetterSpacing = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = InactiveTextBrush
            };

            Border? divider = null;
            if (i > 0)
            {
                divider = new Border
                {
                    Width = 1.5,
                    Height = 14,
                    Background = SeparatorBrush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
            }

            var cellGrid = new Grid();
            if (divider is not null) cellGrid.Children.Add(divider);
            cellGrid.Children.Add(label);

            var container = new Border
            {
                Height = _thumb.Height,
                Padding = new Thickness(IsCompact ? 14 : 20, 0),
                Background = Brushes.Transparent,
                Child = cellGrid
            };

            _itemsPanel.Children.Add(container);
            _segments.Add(new SegmentHost(container, label, divider));
        }

        SyncVisualState(animate: false);
    }

    private void OnItemsLayoutUpdated(object? sender, EventArgs e)
    {
        if (_isDragging || _segments.Count == 0) return;

        var active = SelectedIndex;
        if (active < 0 || active >= _segments.Count)
        {
            _thumb.IsVisible = false;
            return;
        }

        var bounds = _segments[active].Container.Bounds;
        if (bounds.Width <= 0) return;

        if (!_thumb.IsVisible || Math.Abs(_currentThumbWidth - bounds.Width) > 0.5 ||
            Math.Abs(_currentThumbLeft - bounds.X) > 0.5)
        {
            PositionThumb(bounds.X, bounds.Width, animate: false);
        }
    }

    private void OnTrackPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_segments.Count == 0 || !e.GetCurrentPoint(_track).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        var pointInPanel = e.GetPosition(_itemsPanel);
        var hitIndex = HitTestSegment(pointInPanel.X);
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

        if (!_isDragging && Math.Abs(dx) >= 4)
        {
            _isDragging = true;
            _thumb.Transitions = null;
        }

        if (!_isDragging) return;

        var minLeft = _segments[0].Container.Bounds.X;
        var maxLeft = _segments[^1].Container.Bounds.X;

        var rawLeft = _grabbedActive
            ? _dragStartThumbLeft + dx
            : pointInPanel.X - _currentThumbWidth / 2.0;
        var clampedLeft = Math.Clamp(rawLeft, minLeft, maxLeft);

        var interpWidth = InterpolateSegmentWidth(clampedLeft);
        PositionThumb(clampedLeft, interpWidth, animate: false);

        var center = clampedLeft + interpWidth / 2.0;
        var nearest = FindNearestSegment(center);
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

        var wasDragging = _isDragging;
        var targetIndex = wasDragging ? _dragNearestIndex : _pressedIndex;
        FinishDrag(e.Pointer, commitIndex: targetIndex);
        e.Handled = true;
    }

    private void OnTrackPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isPointerDown) return;
        FinishDrag(pointer: null, commitIndex: SelectedIndex);
    }

    private void FinishDrag(IPointer? pointer, int commitIndex)
    {
        _isPointerDown = false;
        _isDragging = false;
        if (pointer is not null && Equals(pointer.Captured, _track))
        {
            pointer.Capture(null);
        }

        _thumb.Transitions = _thumbTransitions;

        if (commitIndex >= 0 && commitIndex < _segments.Count && commitIndex != SelectedIndex)
        {
            SelectedIndex = commitIndex;
        }
        else
        {
            SyncVisualState(animate: true);
        }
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
        if (bounds.Width > 0)
        {
            PositionThumb(bounds.X, bounds.Width, animate);
        }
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
            var isActive = i == activeIndex;
            _segments[i].Label.Foreground = isActive ? ActiveTextBrush : InactiveTextBrush;

            if (_segments[i].Divider is { } divider)
            {
                divider.IsVisible = i != activeIndex && i - 1 != activeIndex;
            }
        }
    }

    private int HitTestSegment(double x)
    {
        for (var i = 0; i < _segments.Count; i++)
        {
            var bounds = _segments[i].Container.Bounds;
            if (x >= bounds.X && x <= bounds.Right)
            {
                return i;
            }
        }

        return FindNearestSegment(x);
    }

    private int FindNearestSegment(double centerX)
    {
        var nearest = 0;
        var minDist = double.PositiveInfinity;
        for (var i = 0; i < _segments.Count; i++)
        {
            var bounds = _segments[i].Container.Bounds;
            var dist = Math.Abs(centerX - (bounds.X + bounds.Width / 2.0));
            if (dist < minDist)
            {
                minDist = dist;
                nearest = i;
            }
        }

        return nearest;
    }

    private double InterpolateSegmentWidth(double left)
    {
        if (_segments.Count == 1) return _segments[0].Container.Bounds.Width;

        for (var i = 0; i < _segments.Count - 1; i++)
        {
            var a = _segments[i].Container.Bounds;
            var b = _segments[i + 1].Container.Bounds;
            if (left >= a.X && left <= b.X)
            {
                var span = Math.Max(1.0, b.X - a.X);
                var t = (left - a.X) / span;
                return a.Width + (b.Width - a.Width) * t;
            }
        }

        return _segments[^1].Container.Bounds.Width;
    }

    private void EnsureSelectedVisible()
    {
        var active = SelectedIndex;
        if (active < 0 || active >= _segments.Count) return;
        _segments[active].Container.BringIntoView();
    }

    private sealed record SegmentHost(Border Container, TextBlock Label, Border? Divider);
}
