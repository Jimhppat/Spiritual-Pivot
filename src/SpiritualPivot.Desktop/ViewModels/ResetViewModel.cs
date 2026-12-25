using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制栏的复位入口，列出功能为“复位信号”的点位。</summary>
public sealed class ResetViewModel : INotifyPropertyChanged
{
    private readonly RunModeSwitch _run;
    private readonly ConnectionPageViewModel _connections;
    private TopologyProject? _project;

    internal ResetViewModel(RunModeSwitch run, ConnectionPageViewModel connections) => (_run, _connections) = (run, connections);

    /// <summary>仿真时或没有复位点位时不能打开。</summary>
    public bool CanOpen { get; private set; }

    /// <summary>换项目、保存或切换模式后重新判断。</summary>
    internal void Attach(TopologyProject? project)
    {
        _project = project;
        CanOpen = !_run.IsSimulating && project?.GetPoints().Any(point => point.Function == PointFunction.Reset) == true;
        PropertyChanged?.Invoke(this, new(nameof(CanOpen)));
    }

    /// <summary>每次打开小窗都重新列出，不留上次的结果。</summary>
    internal IReadOnlyList<ResetItemViewModel> CreateItems() => _project is not { } project ? [] :
        [.. FunctionPoints.Of(project, PointFunction.Reset)
            .Select(item => new ResetItemViewModel(_connections.PointsFor, item.Device, item.Point, item.Name))];

    public event PropertyChangedEventHandler? PropertyChanged;
}
