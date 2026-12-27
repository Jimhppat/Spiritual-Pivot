using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台中一个功能为“启停”的点位。</summary>
public sealed class ConsolePointItemViewModel : ConsoleItemViewModel
{
    private readonly DeviceDefinition _device;
    private readonly StartStop? _control;
    private CancellationTokenSource? _stop;
    private Task _watch = Task.CompletedTask;
    private bool? _starting;

    /// <param name="control">仿真时为空，不能操作真实设备。</param>
    internal ConsolePointItemViewModel(DeviceDefinition device, PlcPoint point, string name, StartStop? control)
        : base(point.PointId is Guid id ? (device.Id, id) : (device.Id, point.Area, point.Number), name, "未接入设备")
    {
        (_device, _control) = (device, control);
        Refresh();
    }

    internal override void Refresh()
    {
        if (_control is null) return;
        if (_starting is { } starting) Show(starting ? "启动中" : "停止中", canStart: false, canStop: false);
        else if (_control.IsStarted is { } started) Show(started ? "已启动" : "已停止", canStart: !started, canStop: true);
        else Show("无数据", canStart: false, canStop: true);
    }

    internal override Task<string?> StartAsync() => RunAsync(starting: true);

    internal override Task<string?> StopAsync() => RunAsync(starting: false);

    internal override void Watch(bool visible)
    {
        if (_control is null || visible == (_stop is not null)) return;
        if (visible)
        {
            _stop = new CancellationTokenSource();
            _watch = WatchAsync(_control, _watch, _stop);
        }
        else
        {
            _stop!.Cancel();
            _stop = null;
        }
    }

    internal override void Close()
    {
        Watch(visible: false);
        // 启停只写一次，没有要等待的后台写入。
        _ = _control?.DisposeAsync().AsTask();
    }

    // 上一次读取结束后再开始，避免互相覆盖状态。
    private static async Task WatchAsync(StartStop control, Task previous, CancellationTokenSource stop)
    {
        using (stop)
        {
            await previous;
            try { await control.WatchAsync(stop.Token); }
            catch (Exception ex) { AppLog.Failure("控制台", "读取启停状态失败", ex); }
        }
    }

    private async Task<string?> RunAsync(bool starting)
    {
        if (_control is null || _starting is not null) return null;
        _starting = starting;
        Refresh();
        string? error;
        try
        {
            var result = await (starting ? _control.StartAsync() : _control.StopAsync());
            error = result.IsConfirmed ? null : result.Message;
        }
        catch (InvalidOperationException ex) { error = ex is ObjectDisposedException ? "没有下发，总线已断开。" : ex.Message; }
        finally
        {
            _starting = null;
            Refresh();
        }

        var action = starting ? "开始" : "停止";
        if (error is null) AppLog.For("控制台").Information("{Name} {Action}", Name, action);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, error is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning,
            starting ? "Point.Start" : "Point.Stop", $"{Name} {action}{(error is null ? "" : $"失败：{error}")}", _device.Id, _device.Name);
        return error;
    }
}
