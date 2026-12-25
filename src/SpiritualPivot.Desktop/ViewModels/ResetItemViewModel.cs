using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Functions;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>复位小窗中的一个点位。</summary>
public sealed class ResetItemViewModel : INotifyPropertyChanged
{
    private readonly Func<DeviceDefinition, IPointAccess> _access;
    private readonly DeviceDefinition _device;
    private readonly PlcPoint _point;

    /// <param name="access">总线可能重连，每次执行时再取。</param>
    internal ResetItemViewModel(Func<DeviceDefinition, IPointAccess> access, DeviceDefinition device, PlcPoint point, string name)
    {
        (_access, _device, _point) = (access, device, point);
        Name = name;
    }

    public string Name { get; }
    public bool IsIdle { get; private set; } = true;
    public string Result { get; private set; } = "";
    public bool HasFailed { get; private set; }

    /// <summary>立即复位，不再确认。</summary>
    internal async Task RunAsync()
    {
        if (!IsIdle) return;
        Show(isIdle: false, "复位中", hasFailed: false);
        string? error;
        try { error = await Reset.Open(_access(_device), _device, _point).RunAsync(); }
        catch (InvalidOperationException ex) { error = ex.Message; }
        catch (Exception ex)
        {
            AppLog.Failure("复位", $"{Name}复位出错", ex);
            error = $"不确定有没有复位，请核对设备。{ex.Message}";
        }

        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, error is null ? BlackBoxSeverity.Info : BlackBoxSeverity.Warning,
            "Point.Reset", $"{Name} 复位{(error is null ? "信号已发送" : $"失败：{error}")}", _device.Id, _device.Name);
        Show(isIdle: true, error ?? "已发送", hasFailed: error is not null);
    }

    private void Show(bool isIdle, string result, bool hasFailed)
    {
        (IsIdle, Result, HasFailed) = (isIdle, result, hasFailed);
        PropertyChanged?.Invoke(this, new(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
