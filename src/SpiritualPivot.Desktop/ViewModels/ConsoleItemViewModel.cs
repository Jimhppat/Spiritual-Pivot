using System.ComponentModel;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台下拉菜单的一项，启停点位或控制组。</summary>
public abstract class ConsoleItemViewModel : INotifyPropertyChanged
{
    private protected ConsoleItemViewModel(object key, string name, string status) => (Key, Name, Status) = (key, name, status);

    /// <summary>刷新列表后用来找回原来的选择。</summary>
    internal object Key { get; }
    public string Name { get; }

    /// <summary>控制组才有节点和条码。</summary>
    public virtual bool HasNodes => false;
    public virtual int NodeCount => 0;
    public virtual int BarcodeTotal => 0;
    public virtual string Preview => "";
    public virtual string BlockingError => "";
    public bool HasBlockingError => BlockingError.Length > 0;
    public bool CanScan => BarcodeTotal > 0;
    public string Status { get; private set; }
    public bool CanStart { get; private set; }
    public bool CanStop { get; private set; }

    /// <summary>定时重算状态。</summary>
    internal abstract void Refresh();

    /// <returns>给用户看的失败原因，成功时为空。</returns>
    internal abstract Task<string?> StartAsync();

    /// <returns>给用户看的失败原因，成功时为空。</returns>
    internal abstract Task<string?> StopAsync();

    /// <summary>正在显示时才读取设备。</summary>
    internal virtual void Watch(bool visible) { }

    /// <summary>不再使用，不会停止设备。</summary>
    internal virtual void Close() { }

    private protected void Show(string status, bool canStart, bool canStop)
    {
        if ((Status, CanStart, CanStop) == (status, canStart, canStop)) return;
        (Status, CanStart, CanStop) = (status, canStart, canStop);
        Notify(nameof(Status), nameof(CanStart), nameof(CanStop));
    }

    private protected void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
