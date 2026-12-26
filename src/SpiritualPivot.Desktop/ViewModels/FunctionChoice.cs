using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>范围内同名的通道，一起选择功能。</summary>
public sealed class FunctionChoice
{
    private readonly IReadOnlyList<ChannelTwin> _channels;

    private FunctionChoice(IReadOnlyList<ChannelTwin> channels)
    {
        _channels = channels;
        var functions = channels.Select(channel => channel.Function).Distinct().ToArray();
        Placeholder = SummaryOf(functions);
        SelectedIndex = functions is [var only] ? ChannelFunctions.All.ToList().IndexOf(only) : -1;
    }

    public string Name => _channels[0].Name;

    /// <summary>没有选中项时显示，如“不一致”。</summary>
    public string Placeholder { get; }

    public IReadOnlyList<string> Options { get; } = [.. ChannelFunctions.All.Select(ChannelFunctions.TextOf)];

    public int SelectedIndex
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed?.Invoke();
        }
    }

    internal event Action? Changed;

    internal static FunctionChoice[] Create(IEnumerable<ChannelTwin> channels) =>
        [.. channels.GroupBy(channel => channel.Name, TopologyTree.NameComparer).Select(group => new FunctionChoice([.. group]))];

    /// <summary>功能有变化的通道，没有选择时不改。</summary>
    internal static IReadOnlyDictionary<Guid, ChannelFunction> ChangesOf(IEnumerable<FunctionChoice> choices) => choices
        .Where(choice => choice.SelectedIndex >= 0)
        .SelectMany(choice => choice._channels, (choice, channel) => (channel, Next: ChannelFunctions.All[choice.SelectedIndex]))
        .Where(item => item.channel.Function != item.Next).ToDictionary(item => item.channel.Id, item => item.Next);

    /// <summary>同名通道的功能写法。</summary>
    internal static string SummaryOf(IReadOnlyCollection<ChannelFunction> functions) =>
        functions.Count == 1 ? ChannelFunctions.TextOf(functions.First()) : "不一致";
}
