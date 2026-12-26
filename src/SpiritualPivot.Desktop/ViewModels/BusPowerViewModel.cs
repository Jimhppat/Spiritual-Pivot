using System.ComponentModel;
using Avalonia.Threading;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>顶栏开关机与总线连接状态。</summary>
public sealed class BusPowerViewModel : INotifyPropertyChanged
{
    private IBusCommunicationService? _service;
    private CommunicationSnapshot? _snapshot;
    private bool _isOn;
    private Task<CommunicationBatchResult>? _opening;

    // 开机只看是否按下，与总线是否打开无关。
    public bool CanPowerOn => _snapshot is { State: not CommunicationState.Disconnecting } && !_isOn;
    public bool CanPowerOff => _snapshot is { State: not CommunicationState.Disconnecting } snapshot && (_isOn || snapshot.CanDisconnect);
    public bool IsOn => _isOn;
    public string PowerStatus => _isOn ? "已开机" : "已关机";

    // 两者都为假时灯熄灭：没有开机，或第一轮结果还没出来。
    public bool IsBusUp => _isOn && HasLink(BusLink.Online);
    public bool IsBusDown => _isOn && _opening is null && !HasLink(BusLink.Online, BusLink.Connecting, BusLink.Measuring);

    public bool IsAvailable => _snapshot is not null;
    public string Summary => $"总线 {_snapshot?.ConnectedCount ?? 0}/{_snapshot?.TotalCount ?? 0}";
    public IReadOnlyList<BusLine> Buses => _snapshot switch
    {
        null => [],
        { TotalCount: 0 } => [new("未配置总线", "", BusGrade.Neutral)],
        _ => [.. _snapshot.Buses.Select(BusLine.From)]
    };

    /// <summary>改接当前项目的服务，仿真时传 null。</summary>
    internal void Attach(IBusCommunicationService? service)
    {
        if (_service is not null) _service.StateChanged -= OnStateChanged;
        _service = service;
        _isOn = false;
        _opening = null;
        if (service is not null) service.StateChanged += OnStateChanged;
        Refresh();
    }

    /// <summary>开机并打开总线，没打开的只记入日志。</summary>
    internal async Task PowerOnAsync(IReadOnlyDictionary<Guid, string> unsaved)
    {
        if (_service is not { } service || !CanPowerOn) return;
        _isOn = true;
        var opening = _opening = service.ConnectAllAsync(unsaved.Keys.ToHashSet());
        Refresh();
        CommunicationBatchResult result;
        try { result = await opening; }
        catch
        {
            if (service == _service) _isOn = false;
            throw;
        }
        finally
        {
            if (_opening == opening) _opening = null;
            Refresh();
        }

        if (service != _service || !_isOn) return;

        var closed = result.Outcomes.Where(item => !item.Succeeded)
            .Select(item => $"{item.BusName}（{item.ErrorMessage?.TrimEnd('。')}）")
            .Concat(unsaved.Values.Select(name => $"{name}（配置未保存）")).ToArray();
        var log = AppLog.For("运行");
        if (closed.Length > 0)
        {
            log.Warning("已开机，{Count} 条总线没有打开：{Buses}", closed.Length, string.Join("；", closed));
            AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Warning, "Power.On",
                $"已开机，{closed.Length} 条总线未打开：{string.Join("；", closed)}");
        }
        else
        {
            log.Information("已开机，打开总线 {Count} 条", result.SucceededCount);
            AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On",
                $"已开机，打开总线 {result.SucceededCount} 条");
        }
    }

    /// <summary>关机并关闭全部总线，返回失败原因。</summary>
    internal async Task<string?> PowerOffAsync()
    {
        if (_service is not { } service || !CanPowerOff) return null;
        _isOn = false;
        Refresh();
        var result = await service.DisconnectAllAsync();
        if (service != _service) return null;
        if (result.AllSucceeded)
        {
            AppLog.For("运行").Information("已关机，总线全部关闭");
            AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.Off", "已关机，总线全部关闭");
            return null;
        }

        var error = string.Join('\n', result.Outcomes.Where(item => !item.Succeeded).Select(item => $"{item.BusName}：{item.ErrorMessage}"));
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Fault, "Power.Off", $"关机释放异常：{error}");
        return error;
    }

    private bool HasLink(params ReadOnlySpan<BusLink> links)
    {
        foreach (var bus in _snapshot?.Buses ?? [])
            if (links.Contains(bus.Link)) return true;
        return false;
    }

    private void OnStateChanged(CommunicationSnapshot _) => Dispatcher.UIThread.Post(Refresh);

    // 直接读最新快照，避免通知乱序显示旧状态。
    private void Refresh()
    {
        _snapshot = _service?.GetSnapshot();
        PropertyChanged?.Invoke(this, new(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
