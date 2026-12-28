using System.ComponentModel;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台的一项，启停点位或控制组。</summary>
public abstract class ConsoleItemViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyList<Guid>? _cabinetIds;

    /// <param name="cabinetIds">所在柜体，为空时每个柜体都显示。</param>
    private protected ConsoleItemViewModel(string name, string status, IReadOnlyList<Guid>? cabinetIds) =>
        (Name, Status, _cabinetIds) = (name, status, cabinetIds);

    public string Name { get; }

    /// <summary>控制组才能选配方。</summary>
    public virtual bool HasRecipe => false;
    public virtual string RecipeText => "";

    /// <summary>选好配方后要显示的产品。</summary>
    public virtual IReadOnlyList<ConsoleProductViewModel> Products => [];
    public virtual int BarcodeTotal => 0;
    public virtual string BlockingError => "";
    public bool HasBlockingError => BlockingError.Length > 0;
    public bool CanScan => BarcodeTotal > 0 && CanChange;

    /// <summary>没有运行时才能换配方和扫码。</summary>
    public bool CanChange { get; private set; } = true;

    /// <summary>停止前要确认的内容，不用确认时为空。</summary>
    public virtual string? StopConfirmation => null;
    public string Status { get; private set; }
    public bool CanStart { get; private set; }
    public bool CanStop { get; private set; }

    internal bool IsIn(Guid cabinetId) => _cabinetIds?.Contains(cabinetId) ?? true;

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

    private protected void Show(string status, bool canStart, bool canStop, bool canChange = true)
    {
        if ((Status, CanStart, CanStop, CanChange) == (status, canStart, canStop, canChange)) return;
        (Status, CanStart, CanStop, CanChange) = (status, canStart, canStop, canChange);
        Notify(nameof(Status), nameof(CanStart), nameof(CanStop), nameof(CanChange), nameof(CanScan));
    }

    private protected void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
