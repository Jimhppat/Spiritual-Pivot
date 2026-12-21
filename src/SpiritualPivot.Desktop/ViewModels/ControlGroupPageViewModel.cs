using System.ComponentModel;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制分组页骨架。当前只区分是否已打开项目，分组编辑待实现。
/// 已定规则：一个节点只能属于一个分组，同一分组可以混合不同类型的节点。
/// </summary>
public sealed class ControlGroupPageViewModel : INotifyPropertyChanged
{
    public bool HasProject { get; private set; }

    public void Attach(ITopologyProject? project)
    {
        if (HasProject == project is not null) return;
        HasProject = project is not null;
        PropertyChanged?.Invoke(this, new(nameof(HasProject)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
