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

/// <summary>
/// 项目拓扑与持久化协调入口，统一维护内存拓扑树、SQLite 数据库与物理编号 JSON 文件三者的一致性。
/// </summary>
public sealed class TopologyProject : ITopologyProject
{
    private const string DatabaseExtension = ".db";

    private static readonly HashSet<string> WindowsReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    // 使用不可变状态对象保证多线程读取到的树与版本号始终一致；仅在项目门控锁内通过 Volatile.Write 切换。
    private ProjectState _state;

    // 仅追踪由当前实例签出的快照及其基线版本号，采用弱引用键避免快照丢弃后发生内存泄漏。
    private readonly ConditionalWeakTable<TopologyTree, SnapshotOrigin> _checkedOutSnapshots = new();

    private TopologyProject(
        string databaseFilePath,
        string positionsFilePath,
        TopologyTree tree,
        BarcodeDefaultProfile? barcodeDefaults = null,
        IReadOnlyList<ControlGroup>? controlGroups = null,
        IReadOnlyList<ChannelTwin>? channels = null,
        IReadOnlyList<BusDefinition>? buses = null,
        IReadOnlyList<DeviceDefinition>? devices = null)
    {
        DatabaseFilePath = databaseFilePath;
        PositionsFilePath = positionsFilePath;
        _state = new ProjectState(tree, barcodeDefaults ?? BarcodeDefaultProfile.Empty, controlGroups ?? [],
            channels ?? [], buses ?? [], devices ?? [], Version: 1);
    }

    public string DatabaseFilePath { get; }

    public string PositionsFilePath { get; }

    public TopologyNode Root => CurrentTree.Root;

    public TopologyProfile Profile => CurrentTree.Profile;

    public int NodeCount => CurrentTree.NodeCount;

    public IReadOnlyCollection<TopologyNode> Nodes => CurrentTree.Nodes;

    public IReadOnlyDictionary<Guid, int> Positions => CurrentTree.Positions;

    private TopologyTree CurrentTree => Volatile.Read(ref _state).Tree;

    /// <summary>
    /// 获取与项目 SQLite 数据库文件对应的物理编号 JSON 文件路径。
    /// </summary>
    public static string GetPositionsFilePath(string databaseFilePath) =>
        PhysicalPositionFile.GetCompanionPath(databaseFilePath);

    /// <summary>
    /// 创建新项目：校验名称、生成 UUID v7 根节点、初始化独立 SQLite 数据库与对应物理编号 JSON 文件。
    /// 禁止覆盖已有项目文件；任一步骤失败时自动清理本次创建的未完成文件。
    /// </summary>
    public static TopologyProject Create(string projectDirectory, string projectName) =>
        CreateEmpty(projectDirectory, projectName, TopologyProfile.Full);

    /// <summary>只创建根节点并保存层级选择，后续手动编辑和一键拓扑沿用该配置。</summary>
    public static TopologyProject CreateEmpty(string projectDirectory, string projectName, TopologyProfile profile)
    {
        ValidateProjectDirectory(projectDirectory);
        return CreateCore(projectDirectory, TopologyTree.CreateProject(projectName, profile));
    }

    /// <summary>
    /// 创建并立即持久化项目选定的拓扑。项目文件发布前会在内存中完成整棵树的构建，
    /// 因此创建成功后 SQLite、物理编号 JSON 与返回的项目状态天然一致。
    /// </summary>
    public static TopologyProject Create(
        string projectDirectory,
        string projectName,
        RegularTopologyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ValidateProjectDirectory(projectDirectory);

        var tree = TopologyTree.CreateProject(projectName, plan.Profile);
        plan.PopulateEmptyTree(tree, BarcodeDefaultProfile.Empty);
        return CreateCore(projectDirectory, tree);
    }

    private static TopologyProject CreateCore(string projectDirectory, TopologyTree tree)
    {
        ValidateProjectDirectory(projectDirectory);

        ValidateFileNameSegment(tree.Root.Name);

        var fullDirectory = Path.GetFullPath(projectDirectory);
        var databaseFilePath = Path.Combine(fullDirectory, $"{tree.Root.Name}{DatabaseExtension}");
        var positionsFilePath = PhysicalPositionFile.GetCompanionPath(databaseFilePath);

        Directory.CreateDirectory(fullDirectory);

        using var accessLock = ProjectAccessLock.Acquire(databaseFilePath);

        if (File.Exists(databaseFilePath) || File.Exists(positionsFilePath))
        {
            throw new IOException(
                $"目标项目文件已存在，禁止覆盖：{databaseFilePath} 或 {positionsFilePath}。");
        }

        string? tempDbPath = $"{databaseFilePath}.{Guid.NewGuid():N}.tmp";
        string? tempJsonPath = null;
        var dbPublished = false;
        var jsonPublished = false;
        SqliteConnection? connection = null;
        SqliteTransaction? transaction = null;

        try
        {
            connection = SqliteTopologyStore.OpenConnection(tempDbPath, SqliteOpenMode.ReadWriteCreate);
            transaction = SqliteTopologyStore.BeginImmediateTransaction(connection);
            SqliteTopologyStore.InitializeDatabase(connection, transaction, tree, BarcodeDefaultProfile.Empty);
            transaction.Commit();

            transaction.Dispose();
            transaction = null;
            connection.Dispose();
            connection = null;

            (tempJsonPath, _) = PhysicalPositionFile.WriteToTempFile(
                positionsFilePath,
                tree.Root.Id,
                tree.Positions);

            // 使用 overwrite: false 确保文件发布阶段也不会覆盖并发创建的既有项目文件。
            File.Move(tempDbPath, databaseFilePath, overwrite: false);
            tempDbPath = null;
            dbPublished = true;

            File.Move(tempJsonPath, positionsFilePath, overwrite: false);
            tempJsonPath = null;
            jsonPublished = true;

            return new TopologyProject(databaseFilePath, positionsFilePath, tree, BarcodeDefaultProfile.Empty);
        }
        catch (Exception primaryEx)
        {
            List<Exception>? cleanupErrors = null;

            DisposeCollectingError(ref transaction, ref cleanupErrors);
            DisposeCollectingError(ref connection, ref cleanupErrors);
            DeleteFileIfExists(tempDbPath, ref cleanupErrors);
            DeleteFileIfExists(tempJsonPath, ref cleanupErrors);

            if (dbPublished && !jsonPublished)
            {
                DeleteFileIfExists(databaseFilePath, ref cleanupErrors);
            }

            if (cleanupErrors is not null)
            {
                cleanupErrors.Insert(0, primaryEx);
                throw new AggregateException("创建项目失败且清理未完成文件时也发生异常。", cleanupErrors);
            }

            throw;
        }
    }

    private static void ValidateProjectDirectory(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            throw new ArgumentException("项目存放目录不能为空或纯空白。", nameof(projectDirectory));
        }
    }

    /// <summary>
    /// 打开已有项目，校验 SQLite 结构、物理编号 JSON 文件及两者的一致性后恢复拓扑树。
    /// </summary>
    public static TopologyProject Open(string databaseFilePath) =>
        OpenCore(databaseFilePath, out var error) ?? throw error!.ToException();

    /// <summary>
    /// 打开用户选择的项目。结构不兼容时直接返回原因，避免把正常的版本校验失败抛到后台任务。
    /// </summary>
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
            // 调用方只得到原因文字，完整异常在此留作诊断。
            Trace.TraceWarning($"[SpiritualPivot] 打开项目失败：{databaseFilePath}。原因：{ex}");
            project = null;
            error = ex.Message;
            return false;
        }
    }

    private static TopologyProject? OpenCore(string databaseFilePath, out SqliteTopologyStore.SchemaError? error)
    {
        if (string.IsNullOrWhiteSpace(databaseFilePath))
        {
            throw new ArgumentException("项目数据库文件路径不能为空或纯空白。", nameof(databaseFilePath));
        }

        var fullDbPath = Path.GetFullPath(databaseFilePath);
        if (!File.Exists(fullDbPath))
        {
            throw new FileNotFoundException($"未找到项目数据库文件：{fullDbPath}。", fullDbPath);
        }

        var positionsFilePath = PhysicalPositionFile.GetCompanionPath(fullDbPath);

        using var accessLock = ProjectAccessLock.Acquire(fullDbPath);
        var tree = TryLoadTree(fullDbPath, positionsFilePath, out error);
        if (tree is null) return null;
        var (defaults, controlGroups, channels, buses, devices) = LoadSettings(fullDbPath, tree);
        return new TopologyProject(fullDbPath, positionsFilePath, tree, defaults, controlGroups, channels, buses, devices);
    }

    public TopologyNode GetNode(Guid nodeId) => CurrentTree.GetNode(nodeId);

    public BarcodeDefaultProfile GetBarcodeDefaults() => Volatile.Read(ref _state).BarcodeDefaults;

    public IReadOnlyList<ControlGroup> GetControlGroups() => Volatile.Read(ref _state).ControlGroups;

    public IReadOnlyList<ChannelTwin> GetChannels() => Volatile.Read(ref _state).Channels;

    public IReadOnlyList<BusDefinition> GetBuses() => Volatile.Read(ref _state).Buses;

    public IReadOnlyList<DeviceDefinition> GetDevices() => Volatile.Read(ref _state).Devices;

    public bool TryGetNode(Guid nodeId, [NotNullWhen(true)] out TopologyNode? node) =>
        CurrentTree.TryGetNode(nodeId, out node);

    public IReadOnlyList<TopologyNode> GetChildren(Guid parentId) => CurrentTree.GetChildren(parentId);

    public int GetPosition(Guid nodeId) => CurrentTree.GetPosition(nodeId);

    public bool TryGetPosition(Guid nodeId, out int position) => CurrentTree.TryGetPosition(nodeId, out position);

    /// <summary>
    /// 返回当前拓扑树的受追踪深拷贝；仅基于当前未过期版本签出的快照允许通过 <see cref="Save"/> 保存。
    /// </summary>
    public TopologyTree SnapshotTree()
    {
        var state = Volatile.Read(ref _state);
        var snapshot = state.Tree.Clone();
        _checkedOutSnapshots.Add(snapshot, new SnapshotOrigin(state.Version));
        return snapshot;
    }

    public void Validate() => CurrentTree.Validate();

    /// <summary>
    /// 添加新节点并同步持久化至 SQLite 与物理编号 JSON 文件；直接返回本次提交创建的节点，避免锁外二次查询竞态。
    /// </summary>
    public TopologyNode AddNode(Guid parentId, NodeType type, string name) =>
        ExecuteWrite<TopologyNode>(
            updateJson: true,
            preCheck: null,
            prepareChange: (currentTree, defaults) =>
            {
                var candidate = currentTree.Clone();
                var added = candidate.AddNode(parentId, type, name, defaults.Get(type));
                return (
                    candidate,
                    added,
                    (connection, transaction) => SqliteTopologyStore.InsertNode(connection, transaction, added));
            });

    /// <summary>
    /// 修改节点名称并持久化至 SQLite，保持节点 UUID 与物理编号不变。
    /// </summary>
    public void RenameNode(Guid nodeId, string newName)
    {
        ExecuteWrite<bool>(
            updateJson: false,
            preCheck: null,
            prepareChange: (currentTree, _) =>
            {
                var candidate = currentTree.Clone();
                candidate.RenameNode(nodeId, newName);
                var updatedNode = candidate.GetNode(nodeId);
                return (
                    candidate,
                    true,
                    (connection, transaction) => SqliteTopologyStore.UpdateNodeName(
                        connection,
                        transaction,
                        updatedNode.Id,
                        updatedNode.Name));
            });
    }

    /// <summary>
    /// 级联删除目标节点及其后代，并同步删除 SQLite 记录与清理 JSON 物理编号映射；被删节点同时移出控制组。
    /// </summary>
    public IReadOnlyList<TopologyNode> RemoveNode(Guid nodeId) =>
        ExecuteWrite<IReadOnlyList<TopologyNode>>(
            updateJson: true,
            preCheck: null,
            prepareChange: (currentTree, _) =>
            {
                var candidate = currentTree.Clone();
                var removed = candidate.RemoveNode(nodeId);
                return (
                    candidate,
                    removed,
                    (connection, transaction) => SqliteTopologyStore.DeleteNode(connection, transaction, nodeId));
            });

    /// <summary>
    /// 校验快照来源、版本有效性与已有节点不可变属性后，将完整拓扑树同步保存至 SQLite 与 JSON 文件。
    /// 条码默认值与控制组保持不变，快照中已删除的节点移出控制组。
    /// </summary>
    public void Save(TopologyTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var state = Volatile.Read(ref _state);
        Save(tree, state.BarcodeDefaults, ControlGroup.RemoveMissingMembers(state.ControlGroups, tree));
    }

    /// <summary>
    /// 保留仍有归属节点的通道，兼容只编辑拓扑、条码和控制组的调用方。
    /// </summary>
    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults, IReadOnlyList<ControlGroup> controlGroups)
        => SaveCore(tree, barcodeDefaults, controlGroups, null);

    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        SaveCore(tree, barcodeDefaults, controlGroups, Array.AsReadOnly(channels.ToArray()));
    }

    public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<BusDefinition> buses,
        IReadOnlyList<DeviceDefinition> devices)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(buses);
        ArgumentNullException.ThrowIfNull(devices);
        SaveCore(tree, barcodeDefaults, controlGroups, Array.AsReadOnly(channels.ToArray()), Array.AsReadOnly(buses.ToArray()),
            Array.AsReadOnly(devices.ToArray()));
    }

    private void SaveCore(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
        IReadOnlyList<ControlGroup> controlGroups, IReadOnlyList<ChannelTwin>? channels, IReadOnlyList<BusDefinition>? buses = null,
        IReadOnlyList<DeviceDefinition>? devices = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(barcodeDefaults);
        ArgumentNullException.ThrowIfNull(controlGroups);
        barcodeDefaults.Validate();
        var groups = Array.AsReadOnly(controlGroups.ToArray());

        ExecuteWrite<bool>(
            updateJson: true,
            preCheck: currentState => ValidateSnapshotOriginAndVersion(currentState, tree),
            prepareChange: (currentTree, _) =>
            {
                var candidate = tree.Clone();
                ValidateSnapshotImmutableAttributes(currentTree, candidate);
                ControlGroup.Validate(candidate, groups);
                return (
                    candidate,
                    true,
                    (connection, transaction) =>
                    {
                        SqliteTopologyStore.ReplaceAllNodes(connection, transaction, candidate);
                        SqliteTopologyStore.UpsertBarcodeDefaults(
                            connection, transaction, candidate.Root.Id, barcodeDefaults);
                        SqliteTopologyStore.ReplaceControlGroups(connection, transaction, groups);
                    });
            },
            replacementDefaults: barcodeDefaults,
            replacementGroups: groups,
            replacementChannels: channels,
            replacementBuses: buses,
            replacementDevices: devices);
    }

    /// <summary>
    /// 从磁盘重新加载并校验 SQLite 与物理编号 JSON，刷新内存中的拓扑树并使旧快照失效。
    /// </summary>
    public void Reload()
    {
        using var accessLock = ProjectAccessLock.Acquire(DatabaseFilePath);
        var currentState = Volatile.Read(ref _state);
        var reloaded = TryLoadTree(DatabaseFilePath, PositionsFilePath, out var error) ?? throw error!.ToException();
        var (defaults, controlGroups, channels, buses, devices) = LoadSettings(DatabaseFilePath, reloaded);
        Volatile.Write(ref _state, new ProjectState(reloaded, defaults, controlGroups, channels, buses, devices, currentState.Version + 1));
    }

    /// <summary>
    /// 统一的跨进程串行化持久化执行管道，全程在项目级跨进程锁内完成校验、写入、CAS 核对、提交、回滚恢复与清理。
    /// </summary>
    private TResult ExecuteWrite<TResult>(
        bool updateJson,
        Action<ProjectState>? preCheck,
        Func<TopologyTree, BarcodeDefaultProfile,
            (TopologyTree Candidate, TResult Result, Action<SqliteConnection, SqliteTransaction> ApplyDbChanges)> prepareChange,
        BarcodeDefaultProfile? replacementDefaults = null,
        IReadOnlyList<ControlGroup>? replacementGroups = null,
        IReadOnlyList<ChannelTwin>? replacementChannels = null,
        IReadOnlyList<BusDefinition>? replacementBuses = null,
        IReadOnlyList<DeviceDefinition>? replacementDevices = null)
    {
        using var accessLock = ProjectAccessLock.Acquire(DatabaseFilePath);

        var currentState = Volatile.Read(ref _state);
        preCheck?.Invoke(currentState);
        var candidateDefaults = replacementDefaults ?? currentState.BarcodeDefaults;
        var candidateBuses = replacementBuses ?? currentState.Buses;
        BusDefinition.Validate(candidateBuses);
        var candidateDevices = replacementDevices ?? currentState.Devices;
        DeviceDefinition.Validate(candidateDevices, candidateBuses);

        SqliteConnection? connection = null;
        SqliteTransaction? transaction = null;
        FileStream? jsonCommitGuard = null;
        string? tempJsonPath = null;
        string? backupJsonPath = null;
        byte[]? writtenJsonBytes = null;
        var jsonReplaced = false;
        var dbCommitted = false;
        TResult result;

        try
        {
            // 阶段 1：开启 SQLite IMMEDIATE 事务，核对 SQLite 与 JSON 基础状态并保留原始 JSON 字节快照。
            connection = SqliteTopologyStore.OpenConnection(DatabaseFilePath, SqliteOpenMode.ReadWrite);
            transaction = SqliteTopologyStore.BeginImmediateTransaction(connection);

            var baselineJsonBytes = VerifyPersistedBaseState(connection, transaction, currentState);

            var (candidate, changeResult, applyDbChanges) = prepareChange(currentState.Tree, candidateDefaults);
            result = changeResult;

            // 未整体替换控制组的写入（如删除节点）只需去掉已删除的成员，数据库中的成员记录由外键级联删除。
            var candidateGroups = replacementGroups ??
                ControlGroup.RemoveMissingMembers(currentState.ControlGroups, candidate);
            var candidateChannels = replacementChannels ?? currentState.Channels;
            if (replacementChannels is null && candidateChannels.Any(c => !candidate.TryGetNode(c.NodeId, out _)))
                candidateChannels = Array.AsReadOnly(candidateChannels.Where(c => candidate.TryGetNode(c.NodeId, out _)).ToArray());
            ChannelTwin.Validate(candidate, candidateChannels);

            if (updateJson)
            {
                (tempJsonPath, writtenJsonBytes) = PhysicalPositionFile.WriteToTempFile(
                    PositionsFilePath,
                    candidate.Root.Id,
                    candidate.Positions);
                backupJsonPath = $"{PositionsFilePath}.{Guid.NewGuid():N}.bak";
            }

            // 阶段 2：在 SQLite 事务中执行业务写入。
            applyDbChanges(connection, transaction);
            if (!candidateChannels.SequenceEqual(currentState.Channels))
                SqliteTopologyStore.ReplaceChannels(connection, transaction, candidateChannels);
            if (!candidateBuses.SequenceEqual(currentState.Buses))
                SqliteTopologyStore.ReplaceBuses(connection, transaction, candidateBuses);
            if (!candidateDevices.SequenceEqual(currentState.Devices))
                SqliteTopologyStore.ReplaceDevices(connection, transaction, candidateDevices);

            // 阶段 3：原子替换 JSON 后核对被替换的备份内容仍等于已确认基线字节，防止静默覆盖外部修改。
            if (updateJson)
            {
                PhysicalPositionFile.ReplaceAtomically(tempJsonPath!, PositionsFilePath, backupJsonPath!);
                tempJsonPath = null;
                jsonReplaced = true;

                var replacedOriginalBytes = File.ReadAllBytes(backupJsonPath!);
                if (!replacedOriginalBytes.AsSpan().SequenceEqual(baselineJsonBytes))
                {
                    throw new InvalidDataException(
                        "检测到物理编号 JSON 文件在持久化期间被外部修改，已中止提交并回滚数据库事务，保留外部修改内容。");
                }

                jsonCommitGuard = OpenAndVerifyCurrentJson(
                    writtenJsonBytes!,
                    "检测到物理编号 JSON 文件在数据库提交前被外部修改或删除，已中止提交并回滚数据库事务。");
            }
            else
            {
                // RenameNode 等不重写 JSON 的操作同样以只读保护句柄完成最终校验并持续保护至 Commit 完成。
                jsonCommitGuard = OpenAndVerifyCurrentJson(
                    baselineJsonBytes,
                    "检测到物理编号 JSON 文件在数据库提交前被外部修改或删除，已中止提交并回滚数据库事务。");
            }

            // 阶段 4：在 jsonCommitGuard 只读共享句柄持续保护下提交 SQLite 事务（此行成功后，业务提交不可再视为失败）。
            transaction.Commit();
            dbCommitted = true;

            // 阶段 5：原子提交内存状态并递增版本号，使既有快照自动失效。
            Volatile.Write(ref _state, new ProjectState(candidate, candidateDefaults, candidateGroups, candidateChannels,
                candidateBuses, candidateDevices, currentState.Version + 1));
        }
        catch (Exception primaryEx) when (!dbCommitted)
        {
            List<Exception>? rollbackErrors = null;

            // 必须先释放自身持有的 JSON 只读保护句柄，避免阻塞后续的 JSON 备份恢复。
            DisposeCollectingError(ref jsonCommitGuard, ref rollbackErrors);
            DisposeCollectingError(ref transaction, ref rollbackErrors);
            DisposeCollectingError(ref connection, ref rollbackErrors);

            if (jsonReplaced && backupJsonPath is not null && writtenJsonBytes is not null)
            {
                try
                {
                    PhysicalPositionFile.RestoreBackupIfTargetUnchanged(
                        backupJsonPath,
                        PositionsFilePath,
                        writtenJsonBytes);
                }
                catch (Exception restoreEx)
                {
                    rollbackErrors ??= [];
                    rollbackErrors.Add(restoreEx);
                }
            }

            DeleteFileIfExists(tempJsonPath, ref rollbackErrors);

            if (rollbackErrors is not null)
            {
                rollbackErrors.Insert(0, primaryEx);
                throw new AggregateException("持久化失败且回滚或资源清理阶段也发生异常。", rollbackErrors);
            }

            throw;
        }

        // 阶段 6：提交后资源清理（仍在跨进程锁保护内执行；清理失败仅记录诊断警告并保留备份文件，不得误报业务失败）。
        DisposeAfterCommit(ref jsonCommitGuard, "JSON 只读保护句柄");
        DisposeAfterCommit(ref transaction, "SQLite 事务对象");
        DisposeAfterCommit(ref connection, "SQLite 数据库连接");

        if (backupJsonPath is not null)
        {
            PhysicalPositionFile.CleanupBackupAfterCommit(backupJsonPath);
        }

        return result;
    }

    /// <summary>
    /// 打开 JSON 只读共享保护句柄（FileShare.Read）并通过同一句柄完成完整字节校验；
    /// 校验通过后由调用方持续持有至 SQLite 事务提交完成，校验失败立即释放句柄。
    /// </summary>
    private FileStream OpenAndVerifyCurrentJson(ReadOnlySpan<byte> expectedBytes, string mismatchMessage)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(
                PositionsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.SequentialScan);
        }
        catch (FileNotFoundException ex)
        {
            throw new FileNotFoundException(
                $"物理编号 JSON 文件在提交前被删除：{PositionsFilePath}。",
                PositionsFilePath,
                ex);
        }

        try
        {
            using var buffer = new MemoryStream(expectedBytes.Length);
            stream.CopyTo(buffer);

            var actualBytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            if (!actualBytes.SequenceEqual(expectedBytes))
            {
                throw new InvalidDataException(mismatchMessage);
            }

            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private byte[] VerifyPersistedBaseState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectState expectedState)
    {
        var (persistedTree, baselineJsonBytes) = LoadTreeWithJsonBytes(
            connection,
            transaction,
            DatabaseFilePath,
            PositionsFilePath);

        if (!HaveSameNodes(expectedState.Tree, persistedTree))
        {
            throw new InvalidOperationException(
                "当前项目实例状态已过期（磁盘上的拓扑数据已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。");
        }

        if (!HaveSamePositions(expectedState.Tree, persistedTree))
        {
            throw new InvalidDataException(
                "物理编号 JSON 文件中的物理编号与当前已加载状态不一致，可能已被外部修改，拒绝继续写入。");
        }

        var persistedDefaults = SqliteTopologyStore.LoadBarcodeDefaults(
            connection, transaction, expectedState.Tree.Root.Id);
        if (persistedDefaults != expectedState.BarcodeDefaults)
        {
            throw new InvalidOperationException(
                "当前项目实例状态已过期（磁盘上的条码默认值已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。"
            );
        }

        var persistedGroups = SqliteTopologyStore.LoadControlGroups(connection, transaction);
        if (!persistedGroups.SequenceEqual(expectedState.ControlGroups))
        {
            throw new InvalidOperationException(
                "当前项目实例状态已过期（磁盘上的控制组已被其他实例或进程修改），请先调用 Reload() 重新加载后再执行写入。");
        }

        if (!SqliteTopologyStore.LoadChannels(connection, transaction).SequenceEqual(expectedState.Channels))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的通道已发生修改，请重新加载项目后再保存。");

        if (!SqliteTopologyStore.LoadBuses(connection, transaction).SequenceEqual(expectedState.Buses))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的总线已发生修改，请重新加载项目后再保存。");

        if (!SqliteTopologyStore.LoadDevices(connection, transaction).SequenceEqual(expectedState.Devices))
            throw new InvalidOperationException("当前项目实例状态已过期，磁盘上的总线模块已发生修改，请重新加载项目后再保存。");

        return baselineJsonBytes;
    }

    private void ValidateSnapshotOriginAndVersion(ProjectState currentState, TopologyTree tree)
    {
        tree.Validate();

        if (tree.Root.Id != currentState.Tree.Root.Id)
        {
            throw new InvalidOperationException(
                $"禁止将其他项目的拓扑树保存到当前项目：当前项目 UUID 为 {currentState.Tree.Root.Id:D}，传入项目 UUID 为 {tree.Root.Id:D}。");
        }

        if (!_checkedOutSnapshots.TryGetValue(tree, out var origin))
        {
            throw new InvalidOperationException(
                "禁止保存非当前项目实例签出的拓扑树，请先调用 SnapshotTree() 获取有效快照后再执行保存。");
        }

        if (origin.BaseVersion != currentState.Version)
        {
            throw new InvalidOperationException(
                "传入的拓扑快照已过期，当前项目状态已发生变更，禁止使用过期快照覆盖已保存数据。");
        }
    }

    private static void ValidateSnapshotImmutableAttributes(TopologyTree baseline, TopologyTree candidate)
    {
        if (candidate.Profile != baseline.Profile)
            throw new InvalidOperationException("禁止更改已创建项目的拓扑层级配置。");

        foreach (var existingNode in baseline.Nodes)
        {
            if (!candidate.TryGetNode(existingNode.Id, out var candidateNode))
            {
                continue;
            }

            if (candidateNode.Type != existingNode.Type)
            {
                throw new InvalidOperationException(
                    $"禁止修改已有节点 {existingNode.Id:D} 的节点类型：原类型 {existingNode.Type}，新类型 {candidateNode.Type}。");
            }

            if (candidateNode.ParentId != existingNode.ParentId)
            {
                throw new InvalidOperationException(
                    $"当前阶段禁止移动已有节点 {existingNode.Id:D}：原父节点 {existingNode.ParentId?.ToString("D") ?? "null"}，新父节点 {candidateNode.ParentId?.ToString("D") ?? "null"}。");
            }

            if (existingNode.Type != NodeType.Project &&
                baseline.GetPosition(existingNode.Id) != candidate.GetPosition(existingNode.Id))
            {
                throw new InvalidOperationException(
                    $"禁止修改已有节点 {existingNode.Id:D} 的物理编号：原编号 {baseline.GetPosition(existingNode.Id)}，新编号 {candidate.GetPosition(existingNode.Id)}。");
            }
        }
    }

    private static bool HaveSameNodes(TopologyTree expected, TopologyTree actual)
    {
        if (expected.Profile != actual.Profile ||
            expected.Root.Id != actual.Root.Id || expected.NodeCount != actual.NodeCount)
        {
            return false;
        }

        foreach (var expectedNode in expected.Nodes)
        {
            if (!actual.TryGetNode(expectedNode.Id, out var actualNode))
            {
                return false;
            }

            if (actualNode.ParentId != expectedNode.ParentId ||
                actualNode.Type != expectedNode.Type ||
                actualNode.BarcodeCount != expectedNode.BarcodeCount ||
                !TopologyTree.NameComparer.Equals(actualNode.Name, expectedNode.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HaveSamePositions(TopologyTree expected, TopologyTree actual)
    {
        if (expected.Positions.Count != actual.Positions.Count)
        {
            return false;
        }

        foreach (var pair in expected.Positions)
        {
            if (!actual.TryGetPosition(pair.Key, out var actualPosition) || actualPosition != pair.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static TopologyTree? TryLoadTree(
        string databaseFilePath, string positionsFilePath, out SqliteTopologyStore.SchemaError? error)
    {
        var data = SqliteTopologyStore.TryLoadNodes(databaseFilePath, out error);
        if (data is null) return null;
        var (tree, _) = AssembleAndValidateTree(data, positionsFilePath);
        return tree;
    }

    private static (TopologyTree Tree, byte[] RawJsonBytes) LoadTreeWithJsonBytes(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string databaseFilePath,
        string positionsFilePath)
    {
        var data = SqliteTopologyStore.LoadNodes(connection, transaction, databaseFilePath);
        return AssembleAndValidateTree(data, positionsFilePath);
    }

    private static (TopologyTree Tree, byte[] RawJsonBytes) AssembleAndValidateTree(
        SqliteTopologyStore.TopologyData data,
        string positionsFilePath)
    {
        var (nodes, profile) = data;
        var (jsonProjectId, positions, rawJsonBytes) = PhysicalPositionFile.ReadAndValidateWithBytes(positionsFilePath);

        var roots = nodes.Where(static n => n.Type == NodeType.Project).ToList();
        if (roots.Count != 1)
        {
            throw new InvalidDataException($"项目数据库必须且只能包含一个 Project 根节点，当前数量：{roots.Count}。");
        }

        if (roots[0].Id != jsonProjectId)
        {
            throw new InvalidDataException(
                $"项目数据库与物理编号 JSON 文件不匹配：数据库项目 UUID 为 {roots[0].Id:D}，JSON 中 projectId 为 {jsonProjectId:D}。");
        }

        try
        {
            return (TopologyTree.Restore(nodes, positions, profile), rawJsonBytes);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException($"项目拓扑数据与物理编号映射校验失败：{ex.Message}", ex);
        }
    }

    private static void ValidateFileNameSegment(string normalizedProjectName)
    {
        if (normalizedProjectName is "." or ".." || normalizedProjectName.EndsWith('.'))
        {
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 不能作为合法文件名使用。", nameof(normalizedProjectName));
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        if (normalizedProjectName.IndexOfAny(invalidChars) >= 0 ||
            normalizedProjectName.Contains('/') ||
            normalizedProjectName.Contains('\\') ||
            normalizedProjectName.Contains(':'))
        {
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 包含非法文件名字符。", nameof(normalizedProjectName));
        }

        var dotIndex = normalizedProjectName.IndexOf('.');
        var baseName = dotIndex >= 0 ? normalizedProjectName[..dotIndex] : normalizedProjectName;
        if (WindowsReservedFileNames.Contains(baseName))
        {
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 为系统保留文件名，禁止使用。", nameof(normalizedProjectName));
        }
    }

    private static void DisposeCollectingError<T>(ref T? disposable, ref List<Exception>? errors)
        where T : class, IDisposable
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            errors ??= [];
            errors.Add(ex);
        }
        finally
        {
            disposable = null;
        }
    }

    private static void DisposeAfterCommit<T>(ref T? disposable, string resourceDescription)
        where T : class, IDisposable
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(
                $"[SpiritualPivot] 事务已成功提交，但释放{resourceDescription}失败。原因：{ex}");
        }
        finally
        {
            disposable = null;
        }
    }

    private static void DeleteFileIfExists(string? filePath, ref List<Exception>? errors)
    {
        if (filePath is null || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            File.Delete(filePath);
        }
        catch (Exception ex)
        {
            errors ??= [];
            errors.Add(ex);
        }
    }

    private static (BarcodeDefaultProfile Defaults, IReadOnlyList<ControlGroup> ControlGroups,
        IReadOnlyList<ChannelTwin> Channels, IReadOnlyList<BusDefinition> Buses, IReadOnlyList<DeviceDefinition> Devices) LoadSettings(
        string databaseFilePath,
        TopologyTree tree)
    {
        using var connection = SqliteTopologyStore.OpenConnection(databaseFilePath, SqliteOpenMode.ReadOnly);
        var defaults = SqliteTopologyStore.LoadBarcodeDefaults(connection, transaction: null, tree.Root.Id);
        var controlGroups = SqliteTopologyStore.LoadControlGroups(connection, transaction: null);
        var channels = SqliteTopologyStore.LoadChannels(connection, transaction: null);
        var buses = SqliteTopologyStore.LoadBuses(connection, transaction: null);
        var devices = SqliteTopologyStore.LoadDevices(connection, transaction: null);
        try
        {
            ControlGroup.Validate(tree, controlGroups);
            ChannelTwin.Validate(tree, channels);
            DeviceDefinition.Validate(devices, buses);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException($"项目配置非法：{ex.Message}", ex);
        }

        return (defaults, controlGroups, channels, buses, devices);
    }

    private sealed record ProjectState(
        TopologyTree Tree,
        BarcodeDefaultProfile BarcodeDefaults,
        IReadOnlyList<ControlGroup> ControlGroups,
        IReadOnlyList<ChannelTwin> Channels,
        IReadOnlyList<BusDefinition> Buses,
        IReadOnlyList<DeviceDefinition> Devices,
        long Version);

    private sealed record SnapshotOrigin(long BaseVersion);
}
