using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>批量映射中一种通道名称的起始位置。</summary>
public sealed class MapColumnChoice : INotifyPropertyChanged
{
    private const string Skip = "不映射";
    private const string Follow = "接在上一个后面";
    private readonly IReadOnlyList<ModuleOption> _modules;
    private readonly int _firstModule;

    /// <param name="previous">前面最近一种能映射的通道，没有时不能接。</param>
    private MapColumnChoice(string name, IReadOnlyCollection<ChannelFunction> functions, MapColumnChoice? previous, IReadOnlyList<ModuleOption> modules)
    {
        (Name, Function) = (name, FunctionChoice.SummaryOf(functions));
        _modules = [.. modules.Where(module => functions.All(module.Module.Model.Supports))];
        _firstModule = previous is null ? 1 : 2;
        if (!CanMap)
        {
            Starts = [Skip];
            return;
        }

        Starts = [Skip, .. previous is null ? (string[])[] : [Follow], .. _modules.Select(module => module.Name)];
        // 可选模块与上一种相同时接着排，否则从有空闲路的模块开始。
        StartIndex = previous is not null && previous._modules.SequenceEqual(_modules) ? 1
            : _firstModule + Math.Max(0, _modules.ToList().FindIndex(module => module.FreeLine is not null));
    }

    /// <summary>同名通道一列，只列出能做该功能的模块。</summary>
    internal static MapColumnChoice[] Create(IEnumerable<ChannelTwin> channels, IReadOnlyList<ModuleOption> modules)
    {
        var columns = new List<MapColumnChoice>();
        foreach (var group in channels.GroupBy(channel => channel.Name, TopologyTree.NameComparer))
            columns.Add(new(group.Key, group.Select(channel => channel.Function).ToHashSet(), columns.LastOrDefault(column => column.CanMap), modules));
        return [.. columns];
    }

    public string Name { get; }
    public string Function { get; }

    /// <summary>已选功能，并且有模块能做。</summary>
    public bool CanMap => _modules.Count > 0;
    public IReadOnlyList<string> Starts { get; }
    public IReadOnlyList<string> Lines { get; private set; } = [];
    public bool HasLines => Lines.Count > 0;

    public int StartIndex
    {
        get;
        set
        {
            if (value < 0 || field == value) return;
            field = value;
            var module = Module;
            Lines = module is null ? [] : [.. Enumerable.Range(1, module.Module.LineCount).Select(line => $"第 {line} 路")];
            Notify(nameof(StartIndex), nameof(Lines), nameof(HasLines));
            LineIndex = (module?.FreeLine ?? 1) - 1;
        }
    }

    /// <summary>换模块时下拉框会短暂写入 -1，由随后的赋值恢复。</summary>
    public int LineIndex
    {
        get;
        set
        {
            field = value;
            Notify(nameof(LineIndex));
            Changed?.Invoke();
        }
    }

    internal event Action? Changed;

    private ModuleOption? Module => StartIndex >= _firstModule ? _modules[StartIndex - _firstModule] : null;

    /// <summary>不映射时为空。</summary>
    internal ChannelColumn? ToColumn() => StartIndex == 0 ? null : new(Name, Module?.DeviceId, Math.Max(0, LineIndex) + 1);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}
