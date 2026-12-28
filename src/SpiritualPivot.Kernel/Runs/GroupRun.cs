using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Products;

namespace SpiritualPivot.Kernel.Runs;

/// <summary>控制组一轮运行的不可变状态，变更返回新实例。</summary>
public sealed record GroupRun
{
    /// <summary>一个产品的自检进度与老化记录。</summary>
    private sealed record Progress(RunProduct Product, ProductSlot Slot)
    {
        public DateTimeOffset? GoodSince { get; init; }

        /// <summary>自检结论，没有结论时为空。</summary>
        public bool? SelfTest { get; init; }
    }

    private GroupRun(Guid groupId, IReadOnlyList<Guid> channels) => (GroupId, Channels) = (groupId, channels);

    public Guid GroupId { get; }

    /// <summary>控制组范围内的全部通道。</summary>
    public IReadOnlyList<Guid> Channels { get; }

    public GroupRunState State { get; private init; }
    public GroupRunPlan? Plan { get; private init; }

    /// <summary>已老化时长，不含暂停。</summary>
    public TimeSpan Elapsed { get; private init; }

    /// <summary>上一次异常断电的原因，重新开始后清除。</summary>
    public string? Message { get; private init; }

    /// <summary>应输出的参数，为空时全部关闭。</summary>
    public RunPack? Output { get; private init; }

    /// <summary>正在占用产品和通道，不能换配方或扫码。</summary>
    public bool IsActive => State is GroupRunState.SelfTesting or GroupRunState.WaitingAging or GroupRunState.Aging or GroupRunState.Paused;

    public bool CanStart => State is GroupRunState.WaitingSelfTest or GroupRunState.WaitingAging or GroupRunState.Paused;

    public TimeSpan Remaining => Plan is null ? TimeSpan.Zero : Plan.Duration - Elapsed;

    private IReadOnlyList<Progress> Products { get; init; } = [];
    private DateTimeOffset StateAt { get; init; }
    private DateTimeOffset OutputAt { get; init; }
    private DateTimeOffset LastAt { get; init; }
    private DateTimeOffset? AbnormalSince { get; init; }

    /// <summary>选好配方后开始新的一轮。</summary>
    public static GroupRun Initialize(Guid groupId, IReadOnlyList<Guid> channels) => new(groupId, channels);

    public GroupRun StartSelfTest(GroupRunPlan plan, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Require(State == GroupRunState.WaitingSelfTest, "开始自检");
        var products = plan.Products.Select(product => new Progress(product, product.IsParticipant
            ? ProductSlot.Empty(product.NodeId).Load(product.Barcodes, at) : ProductSlot.Empty(product.NodeId))).ToArray();
        return Enter(GroupRunState.SelfTesting, at) with
        {
            Plan = plan, Products = products, Elapsed = TimeSpan.Zero, Message = null, Output = plan.Stages[0].Pack
        };
    }

    /// <summary>开始老化，或从暂停处继续。</summary>
    public GroupRun StartAging(DateTimeOffset at, FailDebouncePolicy? policy = null)
    {
        Require(State is GroupRunState.WaitingAging or GroupRunState.Paused, "开始老化");
        var next = Enter(GroupRunState.Aging, at) with { Message = null, Output = Plan!.PackAt(Elapsed) };
        return State == GroupRunState.Paused ? next : next with
        {
            Products = Update(item => item with { Slot = item.Slot.StartTest(Plan.RecipeName, at, policy) })
        };
    }

    /// <summary>自检退回等待，老化先暂停，再停一次才结束。</summary>
    public GroupRun Stop(DateTimeOffset at)
    {
        switch (State)
        {
            case GroupRunState.SelfTesting or GroupRunState.WaitingAging:
                return Enter(GroupRunState.WaitingSelfTest, at) with { Products = [] };
            case GroupRunState.Aging:
                return Enter(GroupRunState.Paused, at);
            case GroupRunState.Paused:
                return Enter(GroupRunState.Completed, at) with
                {
                    Message = null, Products = Update(item => item with { Slot = item.Slot.AbortTest("人工结束。", at) })
                };
            default:
                throw NotAllowed("停止");
        }
    }

    /// <summary>出故障时断电，自检退回等待，老化暂停。</summary>
    public GroupRun Fault(string reason, DateTimeOffset at) => State switch
    {
        GroupRunState.SelfTesting or GroupRunState.WaitingAging =>
            Enter(GroupRunState.WaitingSelfTest, at) with { Products = [], Message = reason },
        GroupRunState.Aging => Enter(GroupRunState.Paused, at) with { Message = reason },
        _ => this with { Message = reason }
    };

    /// <summary>重新扫码后，上一轮结果作废。</summary>
    public GroupRun ResetAfterScan(DateTimeOffset at) => State is GroupRunState.Completed or GroupRunState.WaitingSelfTest
        ? Enter(GroupRunState.WaitingSelfTest, at) with { Products = [], Message = null, Elapsed = TimeSpan.Zero, Plan = null }
        : this;

    /// <summary>按最新读数推进一步，时刻不早于读数。</summary>
    public GroupRun Observe(Func<Guid, RunReading> read, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (State == GroupRunState.Initializing)
            return Channels.All(id => read(id).Phase == ChannelPhase.Idle) ? Enter(GroupRunState.WaitingSelfTest, at) : this;
        // 断电期间也要喂读数，清掉没跑满的不良计时。
        if (State == GroupRunState.Paused) return this with { Products = JudgeAging(read) };
        if (State is not (GroupRunState.SelfTesting or GroupRunState.Aging)) return this;

        var fault = FindFault(read);
        var since = fault is null ? (DateTimeOffset?)null : AbnormalSince ?? at;
        if (fault is not null && at - since >= Plan!.Timing.FaultAfter) return Fault(fault, at);
        var next = this with { AbnormalSince = since };
        return State == GroupRunState.SelfTesting ? next.JudgeSelfTest(read, at) : next.Age(read, at);
    }

    public RunProductState StateOf(Guid nodeId)
    {
        if (State == GroupRunState.Initializing) return RunProductState.Initializing;
        // 清掉上一轮结果后，产品列表为空。
        if (Products.Count == 0 || Plan?.IndexOf(nodeId) is not { } index) return RunProductState.Waiting;
        var progress = Products[index];
        if (!progress.Product.IsParticipant)
            return progress.Product.Barcodes.Count == 0 ? RunProductState.NotScanned : RunProductState.NoChannel;
        return State switch
        {
            GroupRunState.Aging or GroupRunState.Paused or GroupRunState.Completed => AgingStateOf(progress.Slot.Product!),
            _ when progress.SelfTest is { } passed => passed ? RunProductState.SelfTestPassed : RunProductState.SelfTestFailed,
            GroupRunState.SelfTesting => RunProductState.SelfTesting,
            _ => RunProductState.Waiting
        };
    }

    // 全部合格才进入等待老化，到时限还没通过的算不良。
    private GroupRun JudgeSelfTest(Func<Guid, RunReading> read, DateTimeOffset at)
    {
        var next = this with { Products = Update(item => item.SelfTest is null ? JudgeProduct(item, read, at) : item) };
        if (next.Products.All(static item => item.SelfTest == true || !item.Product.IsParticipant))
            return next.Enter(GroupRunState.WaitingAging, at);
        return at - StateAt < Plan!.Timing.FailAfter ? next : next.Enter(GroupRunState.WaitingSelfTest, at) with
        {
            Products = next.Update(static item => item with { SelfTest = item.SelfTest ?? false })
        };
    }

    private Progress JudgeProduct(Progress item, Func<Guid, RunReading> read, DateTimeOffset at)
    {
        if (!item.Product.Channels.All(channel => IsGood(read(channel.ChannelId), Output!.LimitsOf(channel.Function))))
            return item with { GoodSince = null };
        var since = item.GoodSince ?? at;
        return item with { GoodSince = since, SelfTest = at - since >= Plan!.Timing.PassAfter ? true : null };
    }

    // 没填上下限时，只看输出是否正常打开。
    private static bool IsGood(RunReading reading, TestLimitSet? limits) =>
        reading is { Phase: ChannelPhase.Running, Sample: { } sample } &&
        (limits is null || limits.Evaluate(sample) is { Evaluated: true, Violation: null });

    private GroupRun Age(Func<Guid, RunReading> read, DateTimeOffset at)
    {
        var next = this with { Products = JudgeAging(read), Elapsed = Elapsed + (at - LastAt), LastAt = at };
        if (next.Elapsed >= Plan!.Duration)
            return next.Enter(GroupRunState.Completed, at) with
            {
                Elapsed = Plan.Duration, Products = next.Update(item => item with { Slot = item.Slot.CompleteTest(at) })
            };

        var pack = Plan.PackAt(next.Elapsed);
        return ReferenceEquals(pack, Output) ? next : next with { Output = pack, OutputAt = at };
    }

    private IReadOnlyList<Progress> JudgeAging(Func<Guid, RunReading> read)
    {
        var pack = Output ?? Plan!.PackAt(Elapsed);
        var settledAt = OutputAt + Plan!.Timing.SettleFor;
        return Update(item =>
        {
            var slot = item.Slot;
            foreach (var channel in item.Product.Channels)
            {
                if (pack.LimitsOf(channel.Function) is not { } limits || read(channel.ChannelId) is not { Sample: { } sample } reading) continue;
                if (sample.OutputOn == false || Output is not null && reading.Phase == ChannelPhase.Running && sample.At >= settledAt)
                    slot = slot.EvaluateSample(sample, limits, pack.Name);
            }
            return ReferenceEquals(slot, item.Slot) ? item : item with { Slot = slot };
        });
    }

    private string? FindFault(Func<Guid, RunReading> read)
    {
        foreach (var channel in Plan!.PoweredChannels)
        {
            if (read(channel.ChannelId) is not { IsAbnormal: true } reading) continue;
            var owner = Plan.Products.FirstOrDefault(product => product.Channels.Contains(channel))?.Path ?? "公共通道";
            var phase = reading.Phase switch
            {
                ChannelPhase.Lost => "失联",
                ChannelPhase.Rejected => "拒绝执行",
                _ => "实际输出与要求不一致"
            };
            return $"{owner} 的通道{phase}，已断电。{reading.Reason}";
        }
        return null;
    }

    // 进入新状态默认关闭输出，需要上电的再指定。
    private GroupRun Enter(GroupRunState state, DateTimeOffset at) => this with
    {
        State = state, StateAt = at, LastAt = at, OutputAt = at, Output = null, AbnormalSince = null
    };

    private IReadOnlyList<Progress> Update(Func<Progress, Progress> change) =>
        [.. Products.Select(item => item.Product.IsParticipant ? change(item) : item)];

    private void Require(bool allowed, string action)
    {
        if (!allowed) throw NotAllowed(action);
    }

    private static InvalidOperationException NotAllowed(string action) => new($"控制组状态已变化，不能{action}，请查看当前状态。");

    private RunProductState AgingStateOf(ProductRun run) => run.State switch
    {
        ProductState.Fail => RunProductState.Fail,
        ProductState.Pass => RunProductState.Pass,
        ProductState.Aborted => run.EndReason == ProductSlot.NoMeasurementReason ? RunProductState.Unjudged : RunProductState.Aborted,
        _ => State == GroupRunState.Paused ? RunProductState.Paused : RunProductState.Aging
    };
}
