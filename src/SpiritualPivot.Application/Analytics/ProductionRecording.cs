using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Analytics;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Analytics;

/// <summary>执行层记录产能的入口，开始时取信息，结束后写入。</summary>
public static class ProductionRecording
{
    /// <summary>开始测试成功后立即调用，取定归属信息。</summary>
    public static ProductionRunContext Capture(
        ProductSlot started, TopologyTree tree, ScanSession session, GroupRecipePlan plan, bool isSimulated)
    {
        ArgumentNullException.ThrowIfNull(started);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(plan);
        if (!started.IsTestActive || started.Product?.RunId is not { } runId)
            throw new InvalidOperationException("产品位没有进行中的测试，不能记录产能。");
        if (session.ProjectId != tree.Root.Id)
            throw new ArgumentException("扫描会话不属于当前项目。", nameof(session));
        if (!tree.TryGetNode(started.NodeId, out var node) || node.Type != NodeType.ProductPosition)
            throw new ArgumentException("产品位不在当前项目中。", nameof(started));
        if (started.Product.RecipeName != plan.Recipe.Name)
            throw new ArgumentException("配方与正在进行的测试不一致。", nameof(plan));
        if (!plan.ControlPlan.Nodes.Any(member => member.NodeId == started.NodeId))
            throw new ArgumentException("产品位不属于当前控制组。", nameof(plan));
        if (session.Nodes.FirstOrDefault(member => member.NodeId == started.NodeId) is not { } scannedNode)
            throw new ArgumentException("产品位不在当前扫描会话中。", nameof(session));

        return new(
            runId, tree.Root.Id, tree.Root.Name, isSimulated, started.NodeId, scannedNode.Path,
            plan.Recipe.Name, plan.Recipe.ProductName, plan.ControlPlan.GroupId, plan.ControlPlan.Path);
    }

    /// <summary>测试结束后、取下产品前调用，失败可原样重试。</summary>
    public static Task AppendCompletedAsync(
        ProductionRunContext context, ProductSlot ended, IProductionRecordStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(ended);
        ArgumentNullException.ThrowIfNull(store);
        if (ended.NodeId != context.NodeId || ended.Product is not { } run || run.RunId != context.RecordId)
            throw new ArgumentException("产品位上的测试与开始时记录的不是同一次。", nameof(ended));
        if (run is not { StartedAt: { } startedAt, EndedAt: { } endedAt })
            throw new InvalidOperationException("测试还没有结束，不能记录产能。");

        return store.AppendAsync(
            new(context, run.Barcodes, run.State, startedAt, endedAt, run.Violation, run.EndReason), cancellationToken);
    }
}
