using System.ComponentModel;
using SpiritualPivot.Application.Devices;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>批量映射中一种通道名称的起始位置。</summary>
public sealed class MapColumnChoice : INotifyPropertyChanged
{
    private const string Skip = "不映射";
    private const string Follow = "接在上一个后面";
    private readonly IReadOnlyList<ModuleOption> _modules;
    private readonly int _firstModule;

    /// <param name="isFirst">第一种前面没有可以接的，不提供该选项。</param>
    internal MapColumnChoice(string name, bool isFirst, IReadOnlyList<ModuleOption> modules)
    {
        (Name, _modules, _firstModule) = (name, modules, isFirst ? 1 : 2);
        Starts = [Skip, .. isFirst ? (string[])[] : [Follow], .. modules.Select(module => module.Name)];
        // 默认第一种从有空闲路的模块开始，其余接着排。
        StartIndex = isFirst ? 1 + Math.Max(0, modules.ToList().FindIndex(module => module.FreeLine is not null)) : 1;
    }

    public string Name { get; }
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
