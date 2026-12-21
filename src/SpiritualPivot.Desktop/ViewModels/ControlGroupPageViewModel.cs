using System.ComponentModel;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制分组页骨架。当前只区分是否已打开项目，分组编辑界面待实现；分组规则见 ControlGroup 与 TopologyEditor。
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
