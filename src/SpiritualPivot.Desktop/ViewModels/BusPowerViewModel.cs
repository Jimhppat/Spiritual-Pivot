using System.ComponentModel;
using Avalonia.Threading;
using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>顶栏开机与关机，统一开关全部总线。</summary>
public sealed class BusPowerViewModel : INotifyPropertyChanged
{
    private IBusCommunicationService? _service;
    private CommunicationSnapshot? _snapshot;

    public bool CanPowerOn => _snapshot is { CanConnect: true };
    public bool CanPowerOff => _snapshot is { CanDisconnect: true };
    public string PowerOnText => _snapshot?.State == CommunicationState.Connecting ? "开机中" : "开机";
    public string PowerOffText => _snapshot?.State == CommunicationState.Disconnecting ? "关机中" : "关机";
    public string? Status => _snapshot is not { } snapshot ? null : snapshot.State switch
    {
        CommunicationState.NoBuses => "未配置总线",
        CommunicationState.Connecting => $"连接中 {snapshot.ConnectedCount}/{snapshot.TotalCount}",
        CommunicationState.Connected => $"已连接 {snapshot.ConnectedCount}/{snapshot.TotalCount}",
        CommunicationState.PartiallyConnected => $"部分已连接 {snapshot.ConnectedCount}/{snapshot.TotalCount}",
        CommunicationState.Disconnecting => "断开中",
        CommunicationState.Faulted => "连接故障",
        _ => "未连接"
    };

    /// <summary>改接当前项目的服务，仿真时传 null。</summary>
    internal void Attach(IBusCommunicationService? service)
    {
        if (_service is not null) _service.StateChanged -= OnStateChanged;
        _service = service;
        if (service is not null) service.StateChanged += OnStateChanged;
        Refresh();
    }

    /// <summary>打开全部总线，返回失败原因。</summary>
    internal Task<string?> PowerOnAsync() => RunAsync(service => service.ConnectAllAsync());

    /// <summary>关闭全部总线，返回失败原因。</summary>
    internal Task<string?> PowerOffAsync() => RunAsync(service => service.DisconnectAllAsync());

    private async Task<string?> RunAsync(Func<IBusCommunicationService, Task<CommunicationBatchResult>> action)
    {
        if (_service is not { } service) return null;
        var result = await action(service);
        // 主动取消不算失败，已换项目的结果不再提示。
        var failed = result.Outcomes.Where(item => item is { Succeeded: false, Canceled: false }).ToArray();
        return failed.Length == 0 || service != _service ? null
            : string.Join('\n', failed.Select(item => $"{item.BusName}：{item.ErrorMessage}"));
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
