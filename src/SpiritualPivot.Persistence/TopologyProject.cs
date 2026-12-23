using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>项目拓扑与持久化门面。</summary>
public sealed class TopologyProject : ITopologyProject
{
    private ProjectState _state;
    private readonly ConditionalWeakTable<TopologyTree, SnapshotOrigin> _checkedOutSnapshots = new();

    private TopologyProject(
        string databaseFilePath,
        string positionsFilePath,
        TopologyTree tree,
        BarcodeDefaultProfile? barcodeDefaults = null,
        IReadOnlyList<ControlGroup>? controlGroups = null,
        IReadOnlyList<ChannelTwin>? channels = null,
        IReadOnlyList<BusDefinition>? buses = null,
        IReadOnlyList<DeviceDefinition>? devices = null,
        IReadOnlyList<PlcPoint>? points = null)
    {
        DatabaseFilePath = databaseFilePath;
        PositionsFilePath = positionsFilePath;
        _state = new ProjectState(tree, barcodeDefaults ?? BarcodeDefaultProfile.Empty, controlGroups ?? [],
            channels ?? [], buses ?? [], devices ?? [], points ?? [], Version: 1);
    }

    public string DatabaseFilePath { get; }
    public string PositionsFilePath { get; }
    public TopologyNode Root => CurrentTree.Root;
    public TopologyProfile Profile => CurrentTree.Profile;
    public int NodeCount => CurrentTree.NodeCount;
    public IReadOnlyCollection<TopologyNode> Nodes => CurrentTree.Nodes;
    public IReadOnlyDictionary<Guid, int> Positions => CurrentTree.Positions;
    private TopologyTree CurrentTree => Volatile.Read(ref _state).Tree;

    public static string GetPositionsFilePath(string databaseFilePath) =>
        PhysicalPositionFile.GetCompanionPath(databaseFilePath);

    public static TopologyProject Create(string projectDirectory, string projectName) =>
        CreateEmpty(projectDirectory, projectName, TopologyProfile.Full);

    public static TopologyProject CreateEmpty(string projectDirectory, string projectName, TopologyProfile profile)
    {
        ProjectFileTransaction.ValidateProjectDirectory(projectDirectory);
        var tree = TopologyTree.CreateProject(projectName, profile);
        var (dbPath, posPath) = ProjectFileTransaction.CreateProjectFiles(projectDirectory, tree);
        return new TopologyProject(dbPath, posPath, tree, BarcodeDefaultProfile.Empty);
    }

    public static TopologyProject Create(string projectDirectory, string projectName, RegularTopologyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ProjectFileTransaction.ValidateProjectDirectory(projectDirectory);

        var tree = TopologyTree.CreateProject(projectName, plan.Profile);
        plan.PopulateEmptyTree(tree, BarcodeDefaultProfile.Empty);
        var (dbPath, posPath) = ProjectFileTransaction.CreateProjectFiles(projectDirectory, tree);
        return new TopologyProject(dbPath, posPath, tree, BarcodeDefaultProfile.Empty);
    }

    public static TopologyProject Open(string databaseFilePath) =>
        OpenCore(databaseFilePath, out var error) ?? throw error!.ToException();

    public static bool TryOpen(
        string databaseFilePath,
        [NotNullWhen(true)] out TopologyProject? project,
        [NotNullWhen(false)] out string? error)
    {
        try
        {
            project = OpenCore(databaseFilePath, out var schemaError);
            error = schemaError?.Message;
            return project is not null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                   or TimeoutException or SqliteException or System.Data.DataException or ArgumentException)
        {
            Trace.TraceWarning($"[SpiritualPivot] 打开项目失败：{databaseFilePath}。原因：{ex}");
            project = null;
            error = ex.Message;
            return false;
        }
    }

    public TopologyNode GetNode(Guid nodeId) => CurrentTree.GetNode(nodeId);
    public BarcodeDefaultProfile GetBarcodeDefaults() => Volatile.Read(ref _state).BarcodeDefaults;
    public IReadOnlyList<ControlGroup> GetControlGroups() => Volatile.Read(ref _state).ControlGroups;
    public IReadOnlyList<ChannelTwin> GetChannels() => Volatile.Read(ref _state).Channels;
    public IReadOnlyList<BusDefinition> GetBuses() => Volatile.Read(ref _state).Buses;
    public IReadOnlyList<DeviceDefinition> GetDevices() => Volatile.Read(ref _state).Devices;
    public IReadOnlyList<PlcPoint> GetPoints() => Volatile.Read(ref _state).Points;
    public bool TryGetNode(Guid nodeId, [NotNullWhen(true)] out TopologyNode? node) => CurrentTree.TryGetNode(nodeId, out node);
    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId) => CurrentTree.GetChildren(parentId);
    public int GetPosition(Guid nodeId) => CurrentTree.GetPosition(nodeId);
    public bool TryGetPosition(Guid nodeId, out int position) => CurrentTree.TryGetPosition(nodeId, out position);
    public void Validate() => CurrentTree.Validate();

    /// <summary>签出受版本追踪的拓扑树深拷贝。</summary>
    public TopologyTree SnapshotTree()
    {
        var state = Volatile.Read(ref _state);
        var snapshot = state.Tree.Clone();
        _checkedOutSnapshots.Add(snapshot, new SnapshotOrigin(state.Version));
        return snapshot;
    }

    public TopologyNode AddNode(Guid parentId, NodeType type, string name) =>
        ProjectFileTransaction.ExecuteWrite<TopologyNode>(
            DatabaseFilePath, PositionsFilePath, () => Volatile.Read(ref _state),
            next => Volatile.Write(ref _state, next), updateJson: true, preCheck: null,
            (currentTree, defaults) =>
            {
                var candidate = currentTree.Clone();
                var added = candidate.AddNode(parentId, type, name, defaults.Get(type));
                return (candidate, added, (conn, tx) => SqliteTopologyStore.InsertNode(conn, tx, added));
            });

    public void RenameNode(Guid nodeId, string newName) =>
        ProjectFileTransaction.ExecuteWrite<bool>(
            DatabaseFilePath, PositionsFilePath, () => Volatile.Read(ref _state),
            next => Volatile.Write(ref _state, next), updateJson: false, preCheck: null,
            (currentTree, _) =>
            {
                var candidate = currentTree.Clone();
                candidate.RenameNode(nodeId, newName);
                var updated = candidate.GetNode(nodeId);
                return (candidate, true, (conn, tx) => SqliteTopologyStore.UpdateNodeName(conn, tx, updated.Id, updated.Name));
            });

    public IReadOnlyList<TopologyNode> RemoveNode(Guid nodeId) =>
        ProjectFileTransaction.ExecuteWrite<IReadOnlyList<TopologyNode>>(
            DatabaseFilePath, PositionsFilePath, () => Volatile.Read(ref _state),
            next => Volatile.Write(ref _state, next), updateJson: true, preCheck: null,
            (currentTree, _) =>
            {
                var candidate = currentTree.Clone();
                var removed = candidate.RemoveNode(nodeId);
                return (candidate, removed, (conn, tx) => SqliteTopologyStore.DeleteNode(conn, tx, nodeId));
            });

    public void Save(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var state = Volatile.Read(ref _state);
        Save(tree, state.BarcodeDefaults, ControlGroup.RemoveMissingMembers(state.ControlGroups, tree));
    }

    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults, IReadOnlyList<ControlGroup> controlGroups) =>
        SaveCore(tree, barcodeDefaults, controlGroups, null);

    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        SaveCore(tree, barcodeDefaults, controlGroups, Array.AsReadOnly(channels.ToArray()));
    }

    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels,
        IReadOnlyList<BusDefinition> buses, IReadOnlyList<DeviceDefinition> devices, IReadOnlyList<PlcPoint> points)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(buses);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(points);
        SaveCore(tree, barcodeDefaults, controlGroups, Array.AsReadOnly(channels.ToArray()),
            Array.AsReadOnly(buses.ToArray()), Array.AsReadOnly(devices.ToArray()), Array.AsReadOnly(points.ToArray()));
    }

    /// <summary>从磁盘重载项目并使旧快照失效。</summary>
    public void Reload()
    {
        using var accessLock = ProjectAccessLock.Acquire(DatabaseFilePath);
        var currentState = Volatile.Read(ref _state);
        var reloaded = ProjectSnapshotValidator.TryLoadTree(DatabaseFilePath, PositionsFilePath, out var error)
            ?? throw error!.ToException();
        var (defaults, groups, channels, buses, devices, points) = ProjectSnapshotValidator.LoadSettings(DatabaseFilePath, reloaded);
        Volatile.Write(ref _state, new ProjectState(
            reloaded, defaults, groups, channels, buses, devices, points, currentState.Version + 1));
    }

    private static TopologyProject? OpenCore(string databaseFilePath, out SchemaError? error)
    {
        if (string.IsNullOrWhiteSpace(databaseFilePath))
            throw new ArgumentException("项目数据库文件路径不能为空或纯空白。", nameof(databaseFilePath));

        var fullDbPath = Path.GetFullPath(databaseFilePath);
        if (!File.Exists(fullDbPath))
            throw new FileNotFoundException($"未找到项目数据库文件：{fullDbPath}。", fullDbPath);

        var positionsFilePath = PhysicalPositionFile.GetCompanionPath(fullDbPath);
        using var accessLock = ProjectAccessLock.Acquire(fullDbPath);
        var tree = ProjectSnapshotValidator.TryLoadTree(fullDbPath, positionsFilePath, out error);
        if (tree is null) return null;

        var (defaults, groups, channels, buses, devices, points) = ProjectSnapshotValidator.LoadSettings(fullDbPath, tree);
        return new TopologyProject(fullDbPath, positionsFilePath, tree, defaults, groups, channels, buses, devices, points);
    }

    private void SaveCore(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin>? channels,
        IReadOnlyList<BusDefinition>? buses = null, IReadOnlyList<DeviceDefinition>? devices = null,
        IReadOnlyList<PlcPoint>? points = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(barcodeDefaults);
        ArgumentNullException.ThrowIfNull(controlGroups);
        barcodeDefaults.Validate();
        var groups = Array.AsReadOnly(controlGroups.ToArray());

        ProjectFileTransaction.ExecuteWrite<bool>(
            DatabaseFilePath, PositionsFilePath, () => Volatile.Read(ref _state),
            next => Volatile.Write(ref _state, next), updateJson: true,
            preCheck: currentState => ValidateSnapshotOriginAndVersion(currentState, tree),
            prepareChange: (currentTree, _) =>
            {
                var candidate = tree.Clone();
                ProjectSnapshotValidator.ValidateImmutableAttributes(currentTree, candidate);
                ControlGroup.Validate(candidate, groups);
                return (candidate, true, (conn, tx) =>
                {
                    SqliteTopologyStore.ReplaceAllNodes(conn, tx, candidate);
                    SqliteTopologyStore.UpsertBarcodeDefaults(conn, tx, candidate.Root.Id, barcodeDefaults);
                    SqliteGroupChannelStore.ReplaceControlGroups(conn, tx, groups);
                });
            },
            new ProjectFileTransaction.WriteOverrides(barcodeDefaults, groups, channels, buses, devices, points));
    }

    private void ValidateSnapshotOriginAndVersion(ProjectState currentState, TopologyTree tree)
    {
        tree.Validate();
        if (tree.Root.Id != currentState.Tree.Root.Id)
            throw new InvalidOperationException(
                $"禁止将其他项目的拓扑树保存到当前项目：当前项目 UUID 为 {currentState.Tree.Root.Id:D}，传入项目 UUID 为 {tree.Root.Id:D}。");
        if (!_checkedOutSnapshots.TryGetValue(tree, out var origin))
            throw new InvalidOperationException(
                "禁止保存非当前项目实例签出的拓扑树，请先调用 SnapshotTree() 获取有效快照后再执行保存。");
        if (origin.BaseVersion != currentState.Version)
            throw new InvalidOperationException(
                "传入的拓扑快照已过期，当前项目状态已发生变更，禁止使用过期快照覆盖已保存数据。");
    }

    private sealed record SnapshotOrigin(long BaseVersion);
}
