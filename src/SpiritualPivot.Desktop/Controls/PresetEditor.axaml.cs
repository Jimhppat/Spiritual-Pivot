using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>点表中正在编辑的一行，保存时才校验。</summary>
public sealed class PresetRow
{
    public string? Value { get; set; }
    public string? Name { get; set; }
}

/// <summary>编辑一个点位的点表，左边是参数，右边是名称。</summary>
public partial class PresetEditor : UserControl
{
    private readonly ObservableCollection<PresetRow> _rows = [];

    public PresetEditor()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => Changed?.Invoke();
    }

    /// <summary>行或名称变化后触发。</summary>
    internal event Action? Changed;

    /// <summary>已填写的名称，供收起时查看。</summary>
    internal string Names => string.Join("、", _rows.Select(row => row.Name?.Trim()).Where(name => !string.IsNullOrEmpty(name)));

    internal void Load(string presets)
    {
        _rows.Clear();
        foreach (var (value, name) in PointPresets.ToRows(presets)) _rows.Add(new() { Value = value, Name = name });
    }

    /// <summary>没有内容时先放一行，展开就能填写。</summary>
    internal void EnsureRow()
    {
        if (_rows.Count == 0) AddRow(0);
    }

    /// <exception cref="ArgumentException">没有填完整、重复或超出范围。</exception>
    internal string GetPresets(PointType type)
    {
        var text = PointPresets.FromRows(_rows.Select(row => (row.Value, row.Name)));
        return PointPresets.TryParse(text, type, out var presets) is { } error ? throw new ArgumentException(error) : PointPresets.Format(presets);
    }

    private void OnAddClick(object? sender, RoutedEventArgs e) => AddRow(_rows.Count);

    private void OnInsertClick(object? sender, RoutedEventArgs e)
    {
        if (List.SelectedIndex >= 0) AddRow(List.SelectedIndex);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        var index = List.SelectedIndex;
        if (index < 0) return;
        _rows.RemoveAt(index);
        List.SelectedIndex = Math.Min(index, _rows.Count - 1);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        InsertButton.IsEnabled = DeleteButton.IsEnabled = List.SelectedIndex >= 0;

    private void OnNameChanged(object? sender, TextChangedEventArgs e) => Changed?.Invoke();

    // 点进哪一行就选中哪一行，插入和删除以它为准。
    private void OnCellGotFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: PresetRow row }) List.SelectedItem = row;
    }

    // 参数先填成最大值加一，光标放在名称上。
    private void AddRow(int index)
    {
        var used = _rows.Select(row => int.TryParse(row.Value, out var value) ? value : -1).DefaultIfEmpty(-1).Max();
        var added = new PresetRow { Value = (used + 1).ToString() };
        _rows.Insert(index, added);
        List.SelectedItem = added;
        // 刚展开时还没有排版，等排完再放光标。
        Dispatcher.UIThread.Post(() =>
        {
            List.ScrollIntoView(added);
            List.UpdateLayout();
            List.ContainerFromItem(added)?.GetVisualDescendants().OfType<TextBox>().LastOrDefault()?.Focus();
        }, DispatcherPriority.Background);
    }
}
