using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>一个可以复位的点位。</summary>
public sealed class ResetItemViewModel : INotifyPropertyChanged
{
    internal const string NoOff = "点表没有 OFF，请在点位表中把点表改成“开关量”。";

    private readonly Func<DeviceDefinition, IPointAccess> _access;
    private readonly DeviceDefinition _device;
    private readonly PlcPoint _point;
    private bool _isRunning;

    /// <param name="access">总线可能重连，每次执行时再取。</param>
    internal ResetItemViewModel(Func<DeviceDefinition, IPointAccess> access, DeviceDefinition device, PlcPoint point, string name)
    {
        (_access, _device, _point) = (access, device, point);
        Name = name;
        HasOff = PointFunctions.ReleaseOf(point) is not null;
        (Status, Error) = HasOff ? ("", null) : ("没有 OFF", NoOff);
    }

    public string Name { get; }
    public bool HasOff { get; }
    public bool CanRun => HasOff && !_isRunning;

    /// <summary>最近一次的结果，附完成时间。</summary>
    public string Status { get; private set; }
    public string? Error { get; private set; }

    /// <summary>同一个点位没有改动，可以继续使用。</summary>
    internal bool IsFor(DeviceDefinition device, PlcPoint point, string name) => (_device, _point, Name) == (device, point, name);

    /// <summary>立即复位，不再确认，不会抛出异常。</summary>
    /// <returns>没有成功的原因，成功时为空。</returns>
    internal async Task<string?> RunAsync()
    {
        Show(isRunning: true, "复位中", null);
        string? error;
        try
        {
            await using var reset = Reset.Open(_access(_device), _device, _point);
            var result = await reset.RunAsync();
            error = result.IsConfirmed ? null : result.Message;
        }
        catch (InvalidOperationException ex) { error = ex.Message; }
        catch (Exception ex)
        {
            AppLog.Failure("复位", $"“{Name}”执行出错", ex);
            error = $"不确定有没有复位，请核对设备。{ex.Message}";
        }

        if (error is null) AppLog.For("复位").Information("“{Name}”已执行", Name);
        else AppLog.For("复位").Warning("“{Name}”没有成功：{Reason}", Name, error);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, error is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning,
            "Point.Reset", $"复位“{Name}”{(error is null ? "" : $"没有成功：{error}")}", _device.Id, _device.Name);
        Show(isRunning: false, $"{(error is null ? "已复位" : "失败")} {DateTime.Now:HH:mm:ss}", error);
        return error;
    }

    private void Show(bool isRunning, string status, string? error)
    {
        (_isRunning, Status, Error) = (isRunning, status, error);
        PropertyChanged?.Invoke(this, new(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
