using Avalonia;
using Avalonia.Input;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>流程编辑器拖拽载荷基类。</summary>
internal abstract record FlowDragPayload;

/// <summary>从积木栏拖出的内核功能块。</summary>
internal sealed record LibraryDragPayload(FlowFunction Function, bool IsEnd) : FlowDragPayload;

/// <summary>从流程画布拖出的现有步骤或循环。</summary>
internal sealed record MoveDragPayload(StepEditorViewModel Editor, IReadOnlyList<ItemEdit> Items) : FlowDragPayload;

/// <summary>Avalonia 12 原生拖拽载荷传递与生命周期管理。</summary>
internal static class FlowDragData
{
    public const double DragThreshold = 6;
    private static readonly DataFormat<string> Format = DataFormat.CreateStringApplicationFormat("spiritualpivot.flow-drag");
    private static readonly Dictionary<string, FlowDragPayload> Active = [];

    public static bool ExceededThreshold(Point start, Point current) =>
        Math.Abs(current.X - start.X) >= DragThreshold || Math.Abs(current.Y - start.Y) >= DragThreshold;

    /// <summary>启动进程内原生拖拽，结束时自动释放载荷。</summary>
    public static async Task<DragDropEffects> BeginAsync(PointerPressedEventArgs trigger, FlowDragPayload payload, DragDropEffects effects)
    {
        var token = Guid.NewGuid().ToString("N");
        Active[token] = payload;
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(Format, token));
        try
        {
            return await DragDrop.DoDragDropAsync(trigger, transfer, effects);
        }
        finally
        {
            Active.Remove(token);
        }
    }

    public static FlowDragPayload? Read(DragEventArgs e) =>
        e.DataTransfer.TryGetValue(Format) is { } token && Active.TryGetValue(token, out var payload) ? payload : null;
}

/// <summary>按位移阈值触发拖拽，避免干扰单击和输入。</summary>
internal sealed class DragTrigger
{
    private PointerPressedEventArgs? _pressed;
    private Point _start;
    private object? _context;
    private bool _dragging;

    public void Arm(PointerPressedEventArgs e, Visual relativeTo, object context)
    {
        if (_dragging) return;
        _pressed = e;
        _start = e.GetPosition(relativeTo);
        _context = context;
    }

    public void Cancel() => (_pressed, _context) = (null, null);

    public bool TryConsume(PointerEventArgs e, Visual relativeTo, out PointerPressedEventArgs trigger, out object context)
    {
        trigger = null!;
        context = null!;
        if (_dragging || _pressed is null || _context is null) return false;
        if (!e.GetCurrentPoint(relativeTo).Properties.IsLeftButtonPressed)
        {
            Cancel();
            return false;
        }
        if (!FlowDragData.ExceededThreshold(_start, e.GetPosition(relativeTo))) return false;
        (trigger, context, _dragging) = (_pressed, _context, true);
        Cancel();
        return true;
    }

    public void Finish() => _dragging = false;
}
