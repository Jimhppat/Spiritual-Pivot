using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>可以在点位列表中直接修改的内容。</summary>
public enum PointField { Address, Name, Scale }

/// <summary>在列表中直接修改点位，边填边生效。</summary>
/// <param name="report">给用户看的提示，为空时清除。</param>
internal sealed class PointCellEditor(TopologyPageViewModel topology, Action<string?> report)
{
    private PlcPoint? _original;

    public void Begin(PointItem item) => _original = item.Point;

    /// <summary>内容不对或重复时提示，不改动点位。</summary>
    public bool Apply(PointDeviceItem device, PointItem item, PointField field, string? text)
    {
        var error = TryChange(device, item, field, text ?? "");
        report(error);
        return error is null;
    }

    /// <summary>填写结束，内容不对时恢复成修改前的样子。</summary>
    public void Finish(PointDeviceItem device, PointItem item, PointField field, string? text)
    {
        if (TryChange(device, item, field, text ?? "") is { } error)
        {
            if (_original is { } original) Replace(device, item, original);
            report($"{error}已恢复为“{item.TextOf(field)}”。");
        }
        item.RefreshFields();
    }

    /// <summary>放弃修改。</summary>
    public void Cancel(PointDeviceItem device, PointItem item)
    {
        if (_original is { } original) Replace(device, item, original);
        report(null);
        item.RefreshFields();
    }

    private string? TryChange(PointDeviceItem device, PointItem item, PointField field, string text)
    {
        if (text.Trim() == item.TextOf(field)) return null;
        var row = PointTable.RowOf(item.Point);
        row = field switch
        {
            PointField.Address => row with { Address = text },
            PointField.Name => row with { Name = text },
            _ => row with { Scale = text }
        };
        try
        {
            Replace(device, item, PointTable.ParseOne(device.Device.Id, row, device.Areas) with { ZoneId = item.Point.ZoneId });
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ex.Message; }
    }

    private void Replace(PointDeviceItem device, PointItem item, PlcPoint next)
    {
        if (item.Point == next || topology.Editor is not { } editor) return;
        editor.UpdatePoint(item.Point, next);
        // 换了编号后，原来读到的值不再属于它。
        if (item.Address != next.Address) item.Value = null;
        item.Point = next;
        device.Points = editor.GetPoints(device.Device.Id);
        topology.NotifyEdited();
    }
}
