using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>产品位的静态信息，取自已保存的项目。</summary>
internal sealed record MonitorProductInfo(
    Guid NodeId,
    string Name,
    string PhysicalPath,
    int PhysicalIndex,
    int BarcodeCount,
    Guid? ControlGroupId,
    string? ControlGroupPath,
    string? TemperatureZonePath,
    IReadOnlyList<ChannelItem> Channels)
{
    public static IReadOnlyDictionary<Guid, MonitorProductInfo> BuildAll(
        ITopologyProject project, TopologyTree tree, MonitorProjectSnapshot snapshot)
    {
        var controls = new GroupIndex(tree, NodeGroupKind.Control, project.GetControlGroups());
        var zones = new GroupIndex(tree, NodeGroupKind.TemperatureZone, project.GetTemperatureZones());
        var channels = IndexChannels(project);

        var products = new Dictionary<Guid, MonitorProductInfo>();
        foreach (var item in snapshot.Cabinets.SelectMany(static cabinet => cabinet.Layers).SelectMany(static layer => layer.Products))
        {
            var node = tree.GetNode(item.NodeId);
            var ancestry = AncestryOf(tree, node);
            var control = controls.OwnerOf(ancestry);
            products.Add(node.Id, new(
                node.Id, node.Name, string.Join(" / ", ancestry.Select(static level => level.Name).Reverse()),
                item.PhysicalIndex, node.BarcodeCount,
                control?.Id, control?.Path, zones.OwnerOf(ancestry)?.Path, [.. channels[node.Id]]));
        }

        return products;
    }

    // 从产品位向上到柜体。
    private static List<TopologyNode> AncestryOf(TopologyTree tree, TopologyNode node)
    {
        var levels = new List<TopologyNode>();
        for (var current = node; current.ParentId is Guid parent; current = tree.GetNode(parent)) levels.Add(current);
        return levels;
    }

    private static ILookup<Guid, ChannelItem> IndexChannels(ITopologyProject project)
    {
        var buses = project.GetBuses().ToDictionary(bus => bus.Id, bus => bus.Name);
        var devices = project.GetDevices().ToDictionary(device => device.Id, device => $"{buses[device.BusId]} / {device.Name}");
        var bindings = project.GetChannelBindings().ToDictionary(binding => binding.ChannelId);
        return project.GetChannels().ToLookup(channel => channel.NodeId, channel =>
            bindings.TryGetValue(channel.Id, out var binding)
                ? new ChannelItem(channel, binding, $"{devices[binding.DeviceId]} / 第 {binding.Line} 路")
                : new ChannelItem(channel, null, "未映射"));
    }

    private sealed class GroupIndex(TopologyTree tree, NodeGroupKind kind, IReadOnlyList<NodeGroup> groups)
    {
        private readonly LogicalTree _logical = new(tree, kind, groups);
        private readonly Dictionary<Guid, Guid> _groupByMember = groups
            .SelectMany(group => group.MemberIds, (group, member) => (group.Id, member))
            .ToDictionary(pair => pair.member, pair => pair.Id);

        public (Guid Id, string Path)? OwnerOf(IEnumerable<TopologyNode> ancestry)
        {
            foreach (var level in ancestry)
            {
                if (_groupByMember.TryGetValue(level.Id, out var id)) return (id, _logical.PathOf(id));
            }

            return null;
        }
    }
}

/// <summary>字段名与值。</summary>
internal sealed record MonitorField(string Label, string Value);

/// <summary>详情中的一个通道及当前阶段。</summary>
internal sealed record MonitorChannelRow(string Name, string Function, string Target, string Phase);

/// <summary>产品的预览与详情，按打开时的数据生成。</summary>
internal sealed record MonitorProductDetail(
    string Title,
    IReadOnlyList<MonitorField> Preview,
    IReadOnlyList<MonitorField> Identity,
    IReadOnlyList<MonitorField> Barcodes,
    IReadOnlyList<MonitorField> Partitions,
    IReadOnlyList<MonitorField> Recipe,
    IReadOnlyList<MonitorChannelRow> Channels)
{
    private const string NoRuntime = "无运行数据";

    public bool HasChannels => Channels.Count > 0;

    /// <param name="info">产品静态信息。</param>
    /// <param name="plan">所属控制组当前的配方。</param>
    /// <param name="scans">条码查询结果，查询中为 null。</param>
    /// <param name="runtime">当前运行层，未接入时为 null。</param>
    public static MonitorProductDetail Create(
        MonitorProductInfo info, GroupRecipePlan? plan, MonitorScanResult? scans, ChannelRuntime? runtime)
    {
        var channels = info.Channels.Select(item => new MonitorChannelRow(item.Name, item.Function, item.Target,
            runtime is null ? NoRuntime : TextOf(runtime.GetPhase(item.Channel.Id)))).ToArray();
        var group = info.ControlGroupPath ?? "未分配";
        var barcodes = scans?.Products.GetValueOrDefault(info.NodeId);
        return new(
            info.PhysicalPath,
            [
                new("产品", $"{info.Name}　第 {info.PhysicalIndex} 位"),
                new("SN", DescribeBarcodes(info, scans, barcodes)),
                new("控制组", group),
                new("配方", plan is null ? MissingRecipe(info) : $"{plan.Recipe.Name}　{ReadinessOf(plan)}"),
                new("状态", Summarize(channels, runtime))
            ],
            [
                new("产品位", info.Name),
                new("物理路径", info.PhysicalPath),
                new("物理序号", $"{info.PhysicalIndex}"),
                new("节点标识", $"{info.NodeId:D}")
            ],
            ListBarcodes(info, scans, barcodes),
            [new("控制组", group), new("温区", info.TemperatureZonePath ?? "未分配")],
            ListRecipe(info, plan),
            channels);
    }

    private static string DescribeBarcodes(MonitorProductInfo info, MonitorScanResult? scans, MonitorBarcodes? barcodes)
    {
        if (barcodes is null) return MissingBarcodes(info, scans);
        var first = barcodes.Slots.FirstOrDefault(static slot => slot is not null) ?? "未扫码";
        return $"{first}　{barcodes.ScannedCount} / {barcodes.ExpectedCount}";
    }

    private static string MissingBarcodes(MonitorProductInfo info, MonitorScanResult? scans) =>
        info.BarcodeCount == 0 ? "未配置条码"
        : scans is null ? "读取中"
        : scans.IsComplete ? "未扫码" : "无法读取";

    private static IReadOnlyList<MonitorField> ListBarcodes(MonitorProductInfo info, MonitorScanResult? scans, MonitorBarcodes? barcodes) =>
        barcodes is null
            ? [new("SN", MissingBarcodes(info, scans)), new("应扫", $"{info.BarcodeCount}")]
            :
            [
                .. barcodes.Slots.Select(static (slot, index) => new MonitorField($"SN {index + 1}", slot ?? "未扫码")),
                new("已扫", $"{barcodes.ScannedCount} / {barcodes.ExpectedCount}"),
                new("扫码会话", $"{barcodes.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}　{barcodes.SessionId:D}")
            ];

    private static string MissingRecipe(MonitorProductInfo info) => info.ControlGroupId is null ? "未分配控制组" : "未选择配方";

    private static string ReadinessOf(GroupRecipePlan plan) => plan.IsReady ? "就绪" : "未就绪";

    private static IReadOnlyList<MonitorField> ListRecipe(MonitorProductInfo info, GroupRecipePlan? plan)
    {
        if (plan is null) return [new("配方", MissingRecipe(info))];
        var duration = plan.IsDurationOverflow ? "时长溢出"
            : plan.TotalDurationSeconds > 0 ? StepParameters.FormatDuration(plan.TotalDurationSeconds) : "未设时长";
        List<MonitorField> fields =
        [
            new("配方", plan.Recipe.Name),
            new("适用产品", plan.Recipe.ProductName),
            new("测试流程", plan.Flow?.Name ?? "流程缺失"),
            new("总时长", duration),
            new("配方状态", ReadinessOf(plan))
        ];
        if (!plan.IsReady) fields.Add(new("未就绪原因", string.Join(Environment.NewLine, plan.Issues)));
        return fields;
    }

    private static string Summarize(IReadOnlyList<MonitorChannelRow> channels, ChannelRuntime? runtime) =>
        channels.Count == 0 ? "无通道"
        : runtime is null ? NoRuntime
        : string.Join("　", channels.CountBy(static channel => channel.Phase).Select(static pair => $"{pair.Key} {pair.Value}"));

    private static string TextOf(ChannelPhase phase) => phase switch
    {
        ChannelPhase.Unknown => "无数据",
        ChannelPhase.Idle => "已停止",
        ChannelPhase.Pending => "等待生效",
        ChannelPhase.Running => "运行中",
        ChannelPhase.Mismatch => "不一致",
        ChannelPhase.Rejected => "被拒绝",
        ChannelPhase.Lost => "失联",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "未知的通道阶段。")
    };
}
