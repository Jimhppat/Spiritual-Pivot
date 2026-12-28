using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制栏的复位，列出功能为“复位信号”的点位。</summary>
public sealed class ResetViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan DoneTime = TimeSpan.FromSeconds(2);

    private readonly RunModeSwitch _run;
    private readonly ConnectionPageViewModel _connections;
    private readonly List<Task> _running = [];
    private bool _showDone;
    private int _finished;

    internal ResetViewModel(RunModeSwitch run, ConnectionPageViewModel connections) => (_run, _connections) = (run, connections);

    public IReadOnlyList<ResetItemViewModel> Items { get; private set; } = [];

    /// <summary>仿真时或没有复位点位时不能用。</summary>
    public bool CanOpen { get; private set; }
    public string Text => _running.Count > 0 ? "复位中" : _showDone ? "已复位" : "复位";

    /// <summary>只有一个点位时没有列表，原因放在按钮上。</summary>
    public string? Error => Items is [var only] ? only.Error : null;

    /// <summary>没有成功，依次是标题和原因。</summary>
    internal event Action<string, string>? Failed;

    /// <summary>换项目、保存或切换模式后重新列出。</summary>
    internal void Attach(TopologyProject? project)
    {
        _showDone = false;
        _finished++;
        // 没有改动的点位沿用原来的，保留状态和结果。
        Items = project is null ? [] : [.. FunctionPoints.Of(project, PointFunction.Reset).Select(point =>
            Items.FirstOrDefault(item => item.IsFor(point.Device, point.Point, point.Name))
                ?? new ResetItemViewModel(_connections.PointsFor, point.Device, point.Point, point.Name))];
        CanOpen = !_run.IsSimulating && Items.Count > 0;
        Notify();
    }

    internal async Task RunAsync(ResetItemViewModel item)
    {
        if (!item.HasOff) Failed?.Invoke($"“{item.Name}”不能执行", ResetItemViewModel.NoOff);
        if (!item.CanRun) return;
        var run = item.RunAsync();
        _running.Add(run);
        Notify();
        string? error;
        try { error = await run; }
        finally
        {
            _running.Remove(run);
            Notify();
        }
        var finished = ++_finished;
        _showDone = error is null;
        Notify();
        if (error is not null) Failed?.Invoke($"“{item.Name}”没有成功", error);
        await Task.Delay(DoneTime);
        // 期间又有别的点位完成时，以最后一次为准。
        if (finished != _finished) return;
        _showDone = false;
        Notify();
    }

    /// <summary>等正在进行的复位写完 OFF，断开总线前调用。</summary>
    internal async Task WhenIdleAsync()
    {
        while (_running.FindAll(run => !run.IsCompleted) is { Count: > 0 } active) await Task.WhenAll(active);
    }

    private void Notify() => PropertyChanged?.Invoke(this, new(null));

    public event PropertyChangedEventHandler? PropertyChanged;
}
