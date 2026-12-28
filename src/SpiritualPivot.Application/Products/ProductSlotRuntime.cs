using System.Collections.Frozen;
using System.Diagnostics;
using System.Threading.Channels;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Products;

/// <summary>产品位出现可观测变更时推送的前后不可变快照。</summary>
public sealed record ProductSlotChange(ProductSlot Previous, ProductSlot Current);

/// <summary>并发分片的产品位运行时，适合实时多总线事件驱动执行。</summary>
public sealed class ProductSlotRuntime : IAsyncDisposable
{
    private readonly record struct SlotMessage(
        int SlotIndex,
        ChannelSample? Sample,
        TestLimitSet? Limits,
        string? StageName,
        Func<ProductSlot, DateTimeOffset, ProductSlot>? Command,
        TaskCompletionSource<ProductSlot>? Completion);

    private readonly Guid _projectId;
    private readonly Action<ProductSlotChange>? _onChanged;
    private readonly Func<DateTimeOffset> _clock;
    private readonly FrozenDictionary<Guid, int> _slotIndexByNode;
    private readonly FrozenDictionary<Guid, (int SlotIndex, ChannelFunction Function)> _channelMap;
    private readonly int[] _barcodeCounts;
    private readonly ProductSlot[] _slots;
    private readonly Channel<SlotMessage>[] _shards;
    private readonly Task[] _consumers;
    private readonly Lock _disposeGate = new();
    private Task? _disposeTask;

    /// <param name="tree">项目物理拓扑快照。</param>
    /// <param name="channels">项目全部逻辑通道。</param>
    /// <param name="onChanged">状态变更回调，可跨分片并发执行且不得阻塞。</param>
    /// <param name="clock">可选时钟，须线程安全；默认使用 SteadyClock。</param>
    public ProductSlotRuntime(
        TopologyTree tree,
        IReadOnlyList<ChannelTwin> channels,
        Action<ProductSlotChange>? onChanged = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(channels);
        ChannelTwin.Validate(tree, channels);

        _projectId = tree.Root.Id;
        _onChanged = onChanged;
        _clock = clock ?? (() => SteadyClock.UtcNow);

        var positions = tree.EnumerateDepthFirst(tree.Root.Id)
            .Where(static n => n.Type == NodeType.ProductPosition)
            .ToArray();
        _slotIndexByNode = positions.Index().ToFrozenDictionary(static p => p.Item.Id, static p => p.Index);
        _barcodeCounts = [.. positions.Select(static n => n.BarcodeCount)];
        _slots = [.. positions.Select(static n => ProductSlot.Empty(n.Id))];

        var chMap = new Dictionary<Guid, (int SlotIndex, ChannelFunction Function)>();
        foreach (var ch in channels)
        {
            if (_slotIndexByNode.TryGetValue(ch.NodeId, out var slotIdx))
                chMap.Add(ch.Id, (slotIdx, ch.Function));
        }
        _channelMap = chMap.ToFrozenDictionary();

        var shardCount = positions.Length == 0 ? 0 : Math.Clamp(positions.Length, 1, Environment.ProcessorCount);
        var options = new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        };
        _shards = [.. Enumerable.Range(0, shardCount).Select(_ => Channel.CreateUnbounded<SlotMessage>(options))];
        _consumers = [.. Enumerable.Range(0, shardCount).Select(i => Task.Run(() => ConsumeShardAsync(_shards[i])))];
    }

    /// <summary>无锁 O(1) 读取指定产品位的当前不可变快照。</summary>
    public ProductSlot GetSlot(Guid nodeId) => Volatile.Read(ref _slots[SlotIndexOf(nodeId)]);

    /// <summary>无锁 O(1) 查询直属产品位通道的功能，供采样桥选限值。</summary>
    public bool TryGetChannelFunction(Guid channelId, out ChannelFunction function)
    {
        if (_channelMap.TryGetValue(channelId, out var entry))
        {
            function = entry.Function;
            return true;
        }
        function = ChannelFunction.None;
        return false;
    }

    /// <summary>将直属产品位采样投递到对应分片，非直属返回 false。</summary>
    public bool TryEnqueueSample(ChannelSample sample, TestLimitSet limits, string? stageName = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(limits);
        if (!_channelMap.TryGetValue(sample.ChannelId, out var entry)) return false;
        if (entry.Function != limits.Function)
            throw new ArgumentException(
                $"通道功能“{ChannelFunctions.TextOf(entry.Function)}”不能使用“{ChannelFunctions.TextOf(limits.Function)}”的上下限。",
                nameof(limits));

        return _shards[entry.SlotIndex % _shards.Length].Writer.TryWrite(
            new(entry.SlotIndex, sample, limits, stageName, null, null));
    }

    /// <summary>同步截取扫码快照后投递到分片并由分片盖时间戳。</summary>
    public Task<ProductSlot> SyncScanAsync(ScanSession session, Guid nodeId)
    {
        var idx = SlotIndexOf(nodeId);
        var (hasNode, isComplete, barcodes) = ProductSlotBoard.ReadScanTarget(session, _projectId, nodeId, _barcodeCounts[idx]);
        return EnqueueCommand(idx, (slot, at) => ProductSlotBoard.ApplyScanSnapshot(slot, hasNode, isComplete, barcodes, at));
    }

    /// <summary>使用就绪配方在对应分片上开始测试。</summary>
    public Task<ProductSlot> StartTestAsync(Guid nodeId, GroupRecipePlan plan, FailDebouncePolicy? debouncePolicy = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var idx = SlotIndexOf(nodeId);
        ProductSlotBoard.EnsureNodeInPlan(nodeId, plan);
        if (!plan.IsReady) throw new InvalidOperationException(plan.BlockingReason);
        return EnqueueCommand(idx, (slot, at) => slot.StartTest(plan.Recipe.Name, at, debouncePolicy));
    }

    public Task<ProductSlot> CompleteTestAsync(Guid nodeId) =>
        EnqueueCommand(SlotIndexOf(nodeId), static (slot, at) => slot.CompleteTest(at));

    public Task<ProductSlot> AbortTestAsync(Guid nodeId, string reason) =>
        EnqueueCommand(SlotIndexOf(nodeId), (slot, at) => slot.AbortTest(reason, at));

    public Task<ProductSlot> UnloadAsync(Guid nodeId) =>
        EnqueueCommand(SlotIndexOf(nodeId), static (slot, _) => slot.Unload());

    /// <summary>登记已确认故障，由分片执行时盖时间戳防乱序拒收。</summary>
    public Task<ProductSlot> ReportFaultAsync(Guid nodeId, string reason) =>
        EnqueueCommand(SlotIndexOf(nodeId), (slot, at) => slot.ReportFault(reason, at));

    public Task<ProductSlot> ClearFaultAsync(Guid nodeId) =>
        EnqueueCommand(SlotIndexOf(nodeId), static (slot, at) => slot.ClearFault(at));

    /// <summary>幂等排空全部分片待处理消息并释放后台消费者。</summary>
    public ValueTask DisposeAsync()
    {
        Task task;
        lock (_disposeGate) task = _disposeTask ??= DisposeCoreAsync();
        return new ValueTask(task);
    }

    private int SlotIndexOf(Guid nodeId) => _slotIndexByNode.TryGetValue(nodeId, out var idx)
        ? idx : throw new ArgumentException($"产品位不存在：{nodeId:D}。", nameof(nodeId));

    private Task<ProductSlot> EnqueueCommand(int slotIndex, Func<ProductSlot, DateTimeOffset, ProductSlot> command)
    {
        var completion = new TaskCompletionSource<ProductSlot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_shards[slotIndex % _shards.Length].Writer.TryWrite(new(slotIndex, null, null, null, command, completion)))
            return Task.FromException<ProductSlot>(new ObjectDisposedException(nameof(ProductSlotRuntime)));
        return completion.Task;
    }

    private async Task ConsumeShardAsync(Channel<SlotMessage> shard)
    {
        await foreach (var msg in shard.Reader.ReadAllAsync().ConfigureAwait(false))
            ProcessMessage(msg);
    }

    private void ProcessMessage(SlotMessage msg)
    {
        try
        {
            var previous = _slots[msg.SlotIndex];
            var next = msg.Command is not null
                ? msg.Command(previous, _clock())
                : previous.EvaluateSample(msg.Sample!, msg.Limits!, msg.StageName);

            if (!ReferenceEquals(previous, next))
            {
                Volatile.Write(ref _slots[msg.SlotIndex], next);
                LogTransitionSafe(previous, next);
                if (_onChanged is not null && HasObservableChange(previous, next))
                    NotifyChangedSafe(previous, next);
            }
            msg.Completion?.TrySetResult(next);
        }
        catch (Exception ex)
        {
            if (msg.Completion is { } tcs) tcs.TrySetException(ex);
            else TraceWarningSafe("[SpiritualPivot] 产品位采样判定异常：{0}", ex.Message);
        }
    }

    private static void LogTransitionSafe(ProductSlot previous, ProductSlot next)
    {
        try { ProductSlotBoard.LogTransition(previous, next); }
        catch (Exception ex) { TraceWarningSafe("[SpiritualPivot] 产品位日志异常：{0}", ex.Message); }
    }

    private static void TraceWarningSafe(string format, string detail)
    {
        try { Trace.TraceWarning(format, detail); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    private void NotifyChangedSafe(ProductSlot previous, ProductSlot next)
    {
        try { _onChanged!(new ProductSlotChange(previous, next)); }
        catch (Exception ex) { TraceWarningSafe("[SpiritualPivot] 产品位变更回调异常：{0}", ex.Message); }
    }

    private static bool HasObservableChange(ProductSlot previous, ProductSlot next) =>
        previous.State != next.State
        || previous.FaultAt != next.FaultAt
        || previous.Product?.RunId != next.Product?.RunId
        || previous.Product?.LoadedAt != next.Product?.LoadedAt
        || previous.Product?.State != next.Product?.State
        || previous.Product?.HasEvaluatedMeasurement != next.Product?.HasEvaluatedMeasurement
        || previous.Product?.CompletedFailCount != next.Product?.CompletedFailCount
        || previous.Product?.EndedAt != next.Product?.EndedAt
        || ProductSlotBoard.BarcodesChanged(previous, next);

    private async Task DisposeCoreAsync()
    {
        foreach (var shard in _shards) shard.Writer.TryComplete();
        await Task.WhenAll(_consumers).ConfigureAwait(false);
    }
}
