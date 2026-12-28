using System.Diagnostics;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Products;

/// <summary>一个项目全部产品位的状态，由调用方串行调用。</summary>
public sealed class ProductSlotBoard
{
    private readonly Guid _projectId;
    private readonly Dictionary<Guid, int> _barcodeCounts;
    private readonly Dictionary<Guid, (Guid NodeId, ChannelFunction Function)> _channels;
    private readonly Dictionary<Guid, ProductSlot> _slots;

    public ProductSlotBoard(TopologyTree tree, IReadOnlyList<ChannelTwin> channels)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(channels);
        ChannelTwin.Validate(tree, channels);

        _projectId = tree.Root.Id;
        _barcodeCounts = tree.Nodes.Where(static node => node.Type == NodeType.ProductPosition)
            .ToDictionary(static node => node.Id, static node => node.BarcodeCount);
        _channels = channels.Where(channel => _barcodeCounts.ContainsKey(channel.NodeId))
            .ToDictionary(static channel => channel.Id, static channel => (channel.NodeId, channel.Function));
        _slots = _barcodeCounts.Keys.ToDictionary(static id => id, ProductSlot.Empty);
    }

    public ProductSlot GetSlot(Guid nodeId) => _slots.TryGetValue(nodeId, out var slot)
        ? slot : throw new ArgumentException($"产品位不存在：{nodeId:D}。", nameof(nodeId));

    /// <summary>复制当前全部产品位，之后的变更不影响它。</summary>
    public IReadOnlyDictionary<Guid, ProductSlot> Snapshot() => new Dictionary<Guid, ProductSlot>(_slots).AsReadOnly();

    /// <summary>按已落盘的扫码更新未开始测试的产品位。</summary>
    public ProductSlot SyncScan(ScanSession session, Guid nodeId, DateTimeOffset at)
    {
        var slot = GetSlot(nodeId);
        var (hasNode, isComplete, barcodes) = ReadScanTarget(session, _projectId, nodeId, _barcodeCounts[nodeId]);
        var next = ApplyScanSnapshot(slot, hasNode, isComplete, barcodes, at);
        return ReferenceEquals(slot, next) ? slot : Apply(slot, next);
    }

    internal static (bool HasNode, bool IsComplete, string[] Barcodes) ReadScanTarget(
        ScanSession session, Guid projectId, Guid nodeId, int expectedBarcodes)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.ProjectId != projectId) throw new ArgumentException("扫描会话不属于当前项目。", nameof(session));

        var node = session.Nodes.FirstOrDefault(item => item.NodeId == nodeId);
        if (node is null && expectedBarcodes == 0) return (false, false, []);
        if (node is null) throw new ArgumentException($"扫描会话不包含产品位 {nodeId:D}。", nameof(session));
        if (node.Type != NodeType.ProductPosition || node.ExpectedCount != expectedBarcodes)
            throw new ArgumentException($"扫描会话中 {node.Path} 的配置与当前项目不一致。", nameof(session));
        return (true, IsComplete(node), Values(node));
    }

    internal static ProductSlot ApplyScanSnapshot(
        ProductSlot slot, bool hasNode, bool isComplete, string[] barcodes, DateTimeOffset at)
    {
        if (!hasNode) return slot;
        return slot.State switch
        {
            ProductPositionState.Idle when isComplete => slot.Load(barcodes, at),
            ProductPositionState.Standby when !isComplete => slot.Unload(),
            ProductPositionState.Standby when !slot.Product!.Barcodes.SequenceEqual(barcodes, StringComparer.Ordinal) =>
                slot.Unload().Load(barcodes, at),
            _ => slot
        };
    }

    /// <summary>用所属控制组的就绪配方开始测试。</summary>
    public ProductSlot StartTest(Guid nodeId, GroupRecipePlan plan, DateTimeOffset at, FailDebouncePolicy? debouncePolicy = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var slot = GetSlot(nodeId);
        EnsureNodeInPlan(nodeId, plan);
        if (!plan.IsReady) throw new InvalidOperationException(plan.BlockingReason);
        return Apply(slot, slot.StartTest(plan.Recipe.Name, at, debouncePolicy));
    }

    internal static void EnsureNodeInPlan(Guid nodeId, GroupRecipePlan plan)
    {
        if (!plan.ControlPlan.Nodes.Any(node => node.NodeId == nodeId))
            throw new ArgumentException($"产品位 {nodeId:D} 不属于控制组“{plan.ControlPlan.Path}”。", nameof(nodeId));
    }

    /// <summary>把采样判给通道直属的产品位。</summary>
    public ProductSlot ApplySample(ChannelSample sample, TestLimitSet limits, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(limits);
        if (!_channels.TryGetValue(sample.ChannelId, out var channel))
            throw new ArgumentException($"通道 {sample.ChannelId:D} 不直属于任何产品位。", nameof(sample));
        if (channel.Function != limits.Function)
            throw new ArgumentException(
                $"通道功能“{ChannelFunctions.TextOf(channel.Function)}”不能使用“{ChannelFunctions.TextOf(limits.Function)}”的上下限。",
                nameof(limits));

        var slot = _slots[channel.NodeId];
        return Apply(slot, slot.EvaluateSample(sample, limits, stageName));
    }

    public ProductSlot CompleteTest(Guid nodeId, DateTimeOffset at) => Change(nodeId, slot => slot.CompleteTest(at));

    public ProductSlot AbortTest(Guid nodeId, string reason, DateTimeOffset at) => Change(nodeId, slot => slot.AbortTest(reason, at));

    public ProductSlot Unload(Guid nodeId) => Change(nodeId, static slot => slot.Unload());

    /// <summary>登记已确认的故障，瞬时失联由调用方过滤。</summary>
    public ProductSlot ReportFault(Guid nodeId, string reason, DateTimeOffset at) => Change(nodeId, slot => slot.ReportFault(reason, at));

    public ProductSlot ClearFault(Guid nodeId, DateTimeOffset at) => Change(nodeId, slot => slot.ClearFault(at));

    private static bool IsComplete(NodeScanContext node) => node.Status == NodeScanStatus.Complete;

    private static string[] Values(NodeScanContext node) => [.. node.Barcodes.OfType<string>()];

    private ProductSlot Change(Guid nodeId, Func<ProductSlot, ProductSlot> transition)
    {
        var slot = GetSlot(nodeId);
        return Apply(slot, transition(slot));
    }

    // 转换成功后才替换，抛错时保留原状态。
    private ProductSlot Apply(ProductSlot previous, ProductSlot next)
    {
        _slots[next.NodeId] = next;
        LogTransition(previous, next);
        return next;
    }

    internal static void LogTransition(ProductSlot previous, ProductSlot next)
    {
        if (previous.State != next.State || previous.Product?.State != next.Product?.State ||
            previous.Product?.LoadedAt != next.Product?.LoadedAt || BarcodesChanged(previous, next))
            Report(previous, next);
    }

    internal static bool BarcodesChanged(ProductSlot previous, ProductSlot next) =>
        previous.Product is not null && next.Product is not null &&
        !previous.Product.Barcodes.SequenceEqual(next.Product.Barcodes, StringComparer.Ordinal);

    // 日志只写状态和原因，不写条码。
    private static void Report(ProductSlot previous, ProductSlot next)
    {
        var text = $"[SpiritualPivot] 产品位 {next.NodeId:D}：{Describe(previous)} → {Describe(next)}";
        if (next.State == ProductPositionState.Fault)
            Trace.TraceWarning("{0}，故障：{1}", text, next.FaultReason);
        else if (next.Product is { State: ProductState.Fail, EndedAt: null, Violation: { } violation })
            Trace.TraceWarning("{0}，{1} 实测 {2}，下限 {3}，上限 {4}，通道 {5:D}，阶段 {6}", text, violation.Quantity,
                violation.MeasuredValue, violation.MinLimit?.ToString() ?? "无", violation.MaxLimit?.ToString() ?? "无",
                violation.ChannelId, violation.StageName ?? "未注明");
        else if (next.Product?.EndReason is { } reason && previous.IsTestActive)
            Trace.TraceWarning("{0}，原因：{1}", text, reason);
        else
            Trace.TraceInformation("{0}", text);
    }

    private static string Describe(ProductSlot slot) => slot.Product is { } product ? $"{slot.State}/{product.State}" : $"{slot.State}";
}
