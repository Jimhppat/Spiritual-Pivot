using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>通道列表中的一项，Target 为映射结果。</summary>
public sealed record ChannelItem(ChannelTwin Channel, ChannelBinding? Binding, string Target)
{
    public string Name => Channel.Name;
    public string Function => ChannelFunctions.TextOf(Channel.Function);
    public string Id => $"{Channel.Id:D}";
}

/// <summary>映射时可选的模块，Occupied 为已用的路和通道。</summary>
internal sealed record ModuleOption(LineModule Module, string Name, IReadOnlyDictionary<int, string> Occupied)
{
    public Guid DeviceId => Module.Device.Id;

    /// <summary>模块做该功能时的模式，用顿号隔开。</summary>
    public string ModesOf(ChannelFunction function) => string.Join("、", Module.Model.Modes
        .Where(mode => ChannelFunctions.FunctionOf(mode) == function).Select(ChannelFunctions.TextOf));

    /// <summary>第一个空闲的路，全部占用时为空。</summary>
    public int? FreeLine => Enumerable.Range(1, Module.LineCount).Where(line => !Occupied.ContainsKey(line)).Cast<int?>().FirstOrDefault();
}

/// <summary>批量映射预览的一行，Previous 为改动前的映射。</summary>
public sealed record MapPreviewRow(string Channel, string Target, string Previous);

/// <summary>批量映射预览，Problem 不为空时不能应用。</summary>
internal sealed record MapPreview(IReadOnlyList<MapPreviewRow> Rows, IReadOnlyList<ChannelBinding> Bindings, string? Problem);

internal static class MappingText
{
    /// <summary>删除模块前提示会解除几个通道的映射。</summary>
    public static string OnDelete(IReadOnlyList<ChannelBinding> bindings, IEnumerable<Guid> devices)
    {
        var ids = devices.ToHashSet();
        var count = bindings.Count(item => ids.Contains(item.DeviceId));
        return count == 0 ? "" : $"\n\n{count} 个通道的映射会解除，通道保留。";
    }
}
