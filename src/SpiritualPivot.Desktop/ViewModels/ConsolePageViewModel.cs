using System.ComponentModel;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>
/// 控制台页骨架。当前只区分是否已打开项目，主体内容待定。
/// </summary>
public sealed class ConsolePageViewModel : INotifyPropertyChanged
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
