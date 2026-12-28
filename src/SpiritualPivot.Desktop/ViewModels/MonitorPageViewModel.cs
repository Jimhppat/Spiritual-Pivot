using System.ComponentModel;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class MonitorPageViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly IReadOnlyDictionary<Guid, MonitorProductInfo> NoProducts = new Dictionary<Guid, MonitorProductInfo>();

    private MonitorProjectSnapshot? _snapshot;
    private IReadOnlyDictionary<Guid, MonitorProductInfo> _products = NoProducts;
    private MonitorScanResult? _scans;
    private CancellationTokenSource? _scanRefresh;
    private int _scanGeneration;
    private Func<Guid, MonitorProductStatus?>? _readStatus;
    private Func<ChannelRuntime?>? _getRuntime;
    private Func<MonitorScanSource>? _captureScans;

    /// <summary>产品信息或条码已更新。</summary>
    internal event Action? ProductDataChanged;

    public bool HasProject => _snapshot is not null;
    public bool HasCabinets => Cabinets.Count > 0;
    public bool ShowEmptyCabinetState => HasProject && !HasCabinets;

    public IReadOnlyList<MonitorCabinetSnapshot> Cabinets =>
        _snapshot?.Cabinets ?? Array.Empty<MonitorCabinetSnapshot>();

    public IReadOnlyList<string> CabinetNames { get; private set; } = Array.Empty<string>();

    public MonitorCabinetSnapshot? SelectedCabinet =>
        SelectedCabinetIndex >= 0 && SelectedCabinetIndex < Cabinets.Count
            ? Cabinets[SelectedCabinetIndex]
            : null;

    public int SelectedCabinetIndex
    {
        get;
        set
        {
            var clamped = Cabinets.Count == 0
                ? -1
                : Math.Clamp(value, 0, Cabinets.Count - 1);
            if (field == clamped) return;
            field = clamped;
            SelectedProductId = null;
            Notify(nameof(SelectedCabinetIndex), nameof(SelectedCabinet), nameof(SelectedProductId));
        }
    } = -1;

    public Guid? SelectedProductId
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedProductId));
        }
    }

    public void Attach(ITopologyProject? project)
    {
        CancelScanRefresh();
        _scans = null;
        var tree = project?.SnapshotTree();
        var snapshot = tree is null ? null : MonitorProjection.Build(tree);
        _products = snapshot is null ? NoProducts : MonitorProductInfo.BuildAll(project!, tree!, snapshot);
        Load(snapshot);
        ProductDataChanged?.Invoke();
    }

    /// <summary>接入产品状态、运行层与条码的读取方法。</summary>
    internal void ConfigureSources(
        Func<Guid, MonitorProductStatus?> readStatus,
        Func<ChannelRuntime?> getRuntime,
        Func<MonitorScanSource> captureScans) =>
        (_readStatus, _getRuntime, _captureScans) = (readStatus, getRuntime, captureScans);

    /// <summary>产品格显示的文字和颜色，和控制台一致。</summary>
    internal (string Text, ProductTone Tone) StateOf(Guid productId)
    {
        var status = _readStatus?.Invoke(productId);
        return (MonitorProductStatus.TextOf(status), ProductTones.Of(status?.State));
    }

    internal MonitorProductInfo? GetProductInfo(Guid productId) => _products.GetValueOrDefault(productId);

    /// <summary>按当前状态、条码与通道阶段生成详情。</summary>
    internal MonitorProductDetail? DescribeProduct(Guid productId) =>
        GetProductInfo(productId) is { } info
            ? MonitorProductDetail.Create(info, _readStatus?.Invoke(productId), _scans, _getRuntime?.Invoke()) : null;

    /// <summary>选中当前柜体的产品，已选中时保持选中。</summary>
    internal bool TryActivateProduct(Guid productId)
    {
        if (!ContainsProduct(SelectedCabinet, productId)) return false;
        SelectedProductId = productId;
        return true;
    }

    /// <summary>后台读取条码，过期结果直接丢弃。</summary>
    internal async Task RefreshScansAsync()
    {
        CancelScanRefresh();
        if (_captureScans is not { } capture || !HasProject) return;

        var generation = _scanGeneration;
        var refresh = new CancellationTokenSource();
        var token = refresh.Token;
        Interlocked.Exchange(ref _scanRefresh, refresh)?.Cancel();
        MonitorScanResult result;
        try
        {
            var source = capture();
            var expected = _products.Values.Where(static product => product.BarcodeCount > 0)
                .ToDictionary(static product => product.NodeId, static product => product.BarcodeCount);
            result = await Task.Run(() => MonitorScanLookup.Find(source, expected, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            AppLog.For("监控").Error("读取产品条码失败（{Error}）", ex.GetType().Name);
            result = MonitorScanResult.Unavailable;
        }
        finally
        {
            Interlocked.CompareExchange(ref _scanRefresh, null, refresh);
            refresh.Dispose();
        }

        if (generation != _scanGeneration) return;
        _scans = result;
        ProductDataChanged?.Invoke();
    }

    internal void CancelScanRefresh()
    {
        _scanGeneration++;
        Interlocked.Exchange(ref _scanRefresh, null)?.Cancel();
    }

    public void Dispose()
    {
        CancelScanRefresh();
        ProductDataChanged = null;
    }

    private void Load(MonitorProjectSnapshot? snapshot)
    {
        var previousCabinetId = SelectedCabinet?.CabinetId;
        var previousProductId = SelectedProductId;

        _snapshot = snapshot;
        CabinetNames = Cabinets.Count == 0
            ? Array.Empty<string>()
            : Cabinets.Select(static c => c.Name).ToArray();

        SelectedCabinetIndex = FindCabinetIndex(previousCabinetId);
        SelectedProductId = ContainsProduct(SelectedCabinet, previousProductId) ? previousProductId : null;

        Notify(
            nameof(HasProject),
            nameof(HasCabinets),
            nameof(ShowEmptyCabinetState),
            nameof(Cabinets),
            nameof(CabinetNames),
            nameof(SelectedCabinetIndex),
            nameof(SelectedCabinet),
            nameof(SelectedProductId));
    }

    private int FindCabinetIndex(Guid? preferredId)
    {
        if (Cabinets.Count == 0) return -1;
        if (preferredId is not Guid id) return 0;
        for (var i = 0; i < Cabinets.Count; i++)
        {
            if (Cabinets[i].CabinetId == id) return i;
        }

        return 0;
    }

    public void ToggleProductSelection(Guid productId)
    {
        SelectedProductId = SelectedProductId == productId ? null : productId;
    }

    private static bool ContainsProduct(MonitorCabinetSnapshot? cabinet, Guid? productId)
    {
        if (cabinet is null || productId is not Guid id) return false;
        foreach (var layer in cabinet.Layers)
        {
            foreach (var product in layer.Products)
            {
                if (product.NodeId == id) return true;
            }
        }

        return false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
