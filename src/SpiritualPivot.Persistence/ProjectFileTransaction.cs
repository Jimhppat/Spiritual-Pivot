using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Persistence;

/// <summary>项目 SQLite 与 JSON 两阶段原子写入协调器。</summary>
internal static class ProjectFileTransaction
{
    private const string DatabaseExtension = ".db";
    private const string JsonMismatchBeforeCommit =
        "检测到物理编号 JSON 文件在数据库提交前被外部修改或删除，已中止提交并回滚数据库事务。";

    private static readonly HashSet<string> WindowsReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    internal sealed record WriteOverrides(
        BarcodeDefaultProfile? Defaults = null,
        IReadOnlyList<NodeGroup>? ControlGroups = null,
        IReadOnlyList<NodeGroup>? TemperatureZones = null,
        IReadOnlyList<ChannelTwin>? Channels = null,
        IReadOnlyList<BusDefinition>? Buses = null,
        IReadOnlyList<DeviceDefinition>? Devices = null,
        IReadOnlyList<PlcPoint>? Points = null,
        IReadOnlyList<ChannelBinding>? Bindings = null);

    public static void ValidateProjectDirectory(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
            throw new ArgumentException("项目存放目录不能为空或纯空白。", nameof(projectDirectory));
    }

    public static (string DatabaseFilePath, string PositionsFilePath) CreateProjectFiles(
        string projectDirectory, TopologyTree tree)
    {
        ValidateProjectDirectory(projectDirectory);
        ValidateFileNameSegment(tree.Root.Name);

        var fullDirectory = Path.GetFullPath(projectDirectory);
        var databaseFilePath = Path.Combine(fullDirectory, $"{tree.Root.Name}{DatabaseExtension}");
        var positionsFilePath = PhysicalPositionFile.GetCompanionPath(databaseFilePath);
        Directory.CreateDirectory(fullDirectory);

        using var accessLock = ProjectAccessLock.Acquire(databaseFilePath);
        if (File.Exists(databaseFilePath) || File.Exists(positionsFilePath))
            throw new IOException($"目标项目文件已存在，禁止覆盖：{databaseFilePath} 或 {positionsFilePath}。");

        PublishNewProjectFiles(databaseFilePath, positionsFilePath, tree);
        return (databaseFilePath, positionsFilePath);
    }

    public static TResult ExecuteWrite<TResult>(
        string databaseFilePath,
        string positionsFilePath,
        Func<ProjectState> readState,
        Action<ProjectState> commitState,
        bool updateJson,
        Action<ProjectState>? preCheck,
        Func<TopologyTree, BarcodeDefaultProfile,
            (TopologyTree Candidate, TResult Result, Action<SqliteConnection, SqliteTransaction> ApplyDbChanges)> prepareChange,
        WriteOverrides? overrides = null)
    {
        using var accessLock = ProjectAccessLock.Acquire(databaseFilePath);
        var current = readState();
        preCheck?.Invoke(current);

        var (candidateDefaults, candidateBuses, candidateDevices, candidatePoints) = ResolveHardwareInputs(current, overrides);
        var ctx = new WriteContext(positionsFilePath, updateJson);
        TResult result;
        try
        {
            ctx.Connection = SqliteDatabase.OpenConnection(databaseFilePath, SqliteOpenMode.ReadWrite);
            ctx.Transaction = SqliteDatabase.BeginImmediateTransaction(ctx.Connection);
            var baselineJson = ProjectSnapshotValidator.VerifyPersistedBaseState(
                ctx.Connection, ctx.Transaction, databaseFilePath, positionsFilePath, current);

            var (candidate, changeResult, applyDb) = prepareChange(current.Tree, candidateDefaults);
            result = changeResult;

            var next = BuildNextState(ctx.Connection, ctx.Transaction, current, candidate,
                candidateDefaults, candidateBuses, candidateDevices, candidatePoints, overrides);
            ApplyDatabaseAndJsonChanges(ctx, current, next, applyDb, baselineJson);

            ctx.Transaction.Commit();
            ctx.DbCommitted = true;
            commitState(next);
        }
        catch (Exception primaryEx) when (!ctx.DbCommitted)
        {
            RollbackFailedWrite(ctx, primaryEx);
            throw;
        }
        finally
        {
            if (ctx.DbCommitted) CleanupAfterCommit(ctx);
        }

        return result;
    }

    private static (
        BarcodeDefaultProfile Defaults,
        IReadOnlyList<BusDefinition> Buses,
        IReadOnlyList<DeviceDefinition> Devices,
        IReadOnlyList<PlcPoint> Points) ResolveHardwareInputs(ProjectState current, WriteOverrides? overrides)
    {
        var defaults = overrides?.Defaults ?? current.BarcodeDefaults;
        var buses = overrides?.Buses ?? current.Buses;
        BusDefinition.Validate(buses);
        var devices = overrides?.Devices ?? current.Devices;
        DeviceDefinition.Validate(devices, buses);
        var points = overrides?.Points ?? current.Points;
        PlcPoint.Validate(points, devices);
        return (defaults, buses, devices, points);
    }

    private static ProjectState BuildNextState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectState current,
        TopologyTree candidate,
        BarcodeDefaultProfile defaults,
        IReadOnlyList<BusDefinition> buses,
        IReadOnlyList<DeviceDefinition> devices,
        IReadOnlyList<PlcPoint> points,
        WriteOverrides? overrides)
    {
        var controls = ResolveGroups(NodeGroupKind.Control, current.ControlGroups, overrides?.ControlGroups, candidate);
        if (overrides?.Points is null)
        {
            var retained = controls.Select(group => group.Id).ToHashSet();
            points = Array.AsReadOnly(points.Select(point =>
                point.NodeId is Guid node && !candidate.TryGetNode(node, out _) ||
                point.ControlGroupId is Guid group && !retained.Contains(group) ? point.Bind(null) : point).ToArray());
        }

        points = SqlitePointStore.UpgradeIdentities(connection, transaction, points);
        var channels = ResolveChannels(current.Channels, overrides?.Channels, candidate);
        var next = new ProjectState(candidate, defaults, controls,
            ResolveGroups(NodeGroupKind.TemperatureZone, current.TemperatureZones, overrides?.TemperatureZones, candidate),
            channels, buses, devices, points,
            ResolveBindings(current.Bindings, overrides?.Bindings, channels, devices), current.Version + 1);
        PointBindings.ValidateOwners(next.Points, candidate, controls, next.TemperatureZones);
        return next;
    }

    private static void PublishNewProjectFiles(string databaseFilePath, string positionsFilePath, TopologyTree tree)
    {
        string? tempDbPath = $"{databaseFilePath}.{Guid.NewGuid():N}.tmp";
        string? tempJsonPath = null;
        var dbPublished = false;
        var jsonPublished = false;
        SqliteConnection? connection = null;
        SqliteTransaction? transaction = null;

        try
        {
            connection = SqliteDatabase.OpenConnection(tempDbPath, SqliteOpenMode.ReadWriteCreate);
            transaction = SqliteDatabase.BeginImmediateTransaction(connection);
            SqliteTopologyStore.InitializeDatabase(connection, transaction, tree, BarcodeDefaultProfile.Empty);
            transaction.Commit();
            transaction.Dispose(); transaction = null;
            connection.Dispose(); connection = null;

            (tempJsonPath, _) = PhysicalPositionFile.WriteToTempFile(positionsFilePath, tree.Root.Id, tree.Positions);
            File.Move(tempDbPath, databaseFilePath, overwrite: false);
            tempDbPath = null;
            dbPublished = true;
            File.Move(tempJsonPath, positionsFilePath, overwrite: false);
            tempJsonPath = null;
            jsonPublished = true;
        }
        catch (Exception primaryEx)
        {
            List<Exception>? errors = null;
            DisposeCollectingError(ref transaction, ref errors);
            DisposeCollectingError(ref connection, ref errors);
            DeleteFileIfExists(tempDbPath, ref errors);
            DeleteFileIfExists(tempJsonPath, ref errors);
            if (dbPublished && !jsonPublished) DeleteFileIfExists(databaseFilePath, ref errors);
            if (errors is not null)
            {
                errors.Insert(0, primaryEx);
                throw new AggregateException("创建项目失败且清理未完成文件时也发生异常。", errors);
            }

            throw;
        }
    }

    private static IReadOnlyList<NodeGroup> ResolveGroups(
        NodeGroupKind kind, IReadOnlyList<NodeGroup> current, IReadOnlyList<NodeGroup>? replacement, TopologyTree candidate)
    {
        var groups = replacement ?? NodeGroup.RemoveMissingMembers(current, candidate);
        NodeGroup.Validate(candidate, kind, groups);
        return groups;
    }

    private static IReadOnlyList<ChannelTwin> ResolveChannels(
        IReadOnlyList<ChannelTwin> current, IReadOnlyList<ChannelTwin>? replacement, TopologyTree candidate)
    {
        var channels = replacement ?? current;
        if (replacement is null && channels.Any(c => !candidate.TryGetNode(c.NodeId, out _)))
            channels = Array.AsReadOnly(channels.Where(c => candidate.TryGetNode(c.NodeId, out _)).ToArray());
        ChannelTwin.Validate(candidate, channels);
        return channels;
    }

    private static IReadOnlyList<ChannelBinding> ResolveBindings(IReadOnlyList<ChannelBinding> current,
        IReadOnlyList<ChannelBinding>? replacement, IReadOnlyList<ChannelTwin> channels, IReadOnlyList<DeviceDefinition> devices)
    {
        var bindings = replacement is null ? ChannelBinding.Retain(current, channels, devices) : ChannelBinding.Sort(replacement);
        ChannelBinding.Validate(bindings, channels, devices);
        return bindings;
    }

    private static void ApplyDatabaseAndJsonChanges(
        WriteContext ctx, ProjectState current, ProjectState next,
        Action<SqliteConnection, SqliteTransaction> applyDb, byte[] baselineJson)
    {
        if (ctx.UpdateJson)
        {
            (ctx.TempJsonPath, ctx.WrittenJsonBytes) = PhysicalPositionFile.WriteToTempFile(
                ctx.PositionsFilePath, next.Tree.Root.Id, next.Tree.Positions);
            ctx.BackupJsonPath = $"{ctx.PositionsFilePath}.{Guid.NewGuid():N}.bak";
        }

        applyDb(ctx.Connection!, ctx.Transaction!);
        SqliteGroupChannelStore.SyncGroups(ctx.Connection!, ctx.Transaction!, NodeGroupKind.Control, next.ControlGroups);
        SqliteGroupChannelStore.SyncGroups(ctx.Connection!, ctx.Transaction!, NodeGroupKind.TemperatureZone, next.TemperatureZones);
        if (!next.Channels.SequenceEqual(current.Channels))
            SqliteGroupChannelStore.ReplaceChannels(ctx.Connection!, ctx.Transaction!, next.Channels);
        if (!next.Buses.SequenceEqual(current.Buses))
            SqliteBusDeviceStore.ReplaceBuses(ctx.Connection!, ctx.Transaction!, next.Buses);
        if (!next.Devices.SequenceEqual(current.Devices))
            SqliteBusDeviceStore.ReplaceDevices(ctx.Connection!, ctx.Transaction!, next.Devices);
        if (!next.Points.SequenceEqual(current.Points) || LegacyPointBindings.Exists(ctx.Connection!, ctx.Transaction!))
            SqlitePointStore.Replace(ctx.Connection!, ctx.Transaction!, next.Points);
        if (!next.Bindings.SequenceEqual(current.Bindings))
            SqliteChannelBindingStore.Replace(ctx.Connection!, ctx.Transaction!, next.Bindings);

        if (!ctx.UpdateJson)
        {
            ctx.JsonCommitGuard = OpenAndVerifyCurrentJson(ctx.PositionsFilePath, baselineJson, JsonMismatchBeforeCommit);
            return;
        }

        PhysicalPositionFile.ReplaceAtomically(ctx.TempJsonPath!, ctx.PositionsFilePath, ctx.BackupJsonPath!);
        ctx.TempJsonPath = null;
        ctx.JsonReplaced = true;

        if (!File.ReadAllBytes(ctx.BackupJsonPath!).AsSpan().SequenceEqual(baselineJson))
            throw new InvalidDataException("检测到物理编号 JSON 文件在持久化期间被外部修改，已中止提交并回滚数据库事务，保留外部修改内容。");

        ctx.JsonCommitGuard = OpenAndVerifyCurrentJson(ctx.PositionsFilePath, ctx.WrittenJsonBytes!, JsonMismatchBeforeCommit);
    }

    private static void RollbackFailedWrite(WriteContext ctx, Exception primaryEx)
    {
        List<Exception>? errors = null;
        DisposeCollectingError(ref ctx.JsonCommitGuard, ref errors);
        DisposeCollectingError(ref ctx.Transaction, ref errors);
        DisposeCollectingError(ref ctx.Connection, ref errors);

        if (ctx.JsonReplaced && ctx.BackupJsonPath is not null && ctx.WrittenJsonBytes is not null)
        {
            try
            {
                PhysicalPositionFile.RestoreBackupIfTargetUnchanged(
                    ctx.BackupJsonPath, ctx.PositionsFilePath, ctx.WrittenJsonBytes);
            }
            catch (Exception restoreEx) { (errors ??= []).Add(restoreEx); }
        }

        DeleteFileIfExists(ctx.TempJsonPath, ref errors);
        if (errors is not null)
        {
            errors.Insert(0, primaryEx);
            throw new AggregateException("持久化失败且回滚或资源清理阶段也发生异常。", errors);
        }
    }

    private static void CleanupAfterCommit(WriteContext ctx)
    {
        DisposeAfterCommit(ref ctx.JsonCommitGuard, "JSON 只读保护句柄");
        DisposeAfterCommit(ref ctx.Transaction, "SQLite 事务对象");
        DisposeAfterCommit(ref ctx.Connection, "SQLite 数据库连接");
        if (ctx.BackupJsonPath is not null) PhysicalPositionFile.CleanupBackupAfterCommit(ctx.BackupJsonPath);
    }

    private static FileStream OpenAndVerifyCurrentJson(
        string positionsFilePath, ReadOnlySpan<byte> expectedBytes, string mismatchMessage)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(positionsFilePath, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 4096, FileOptions.SequentialScan);
        }
        catch (FileNotFoundException ex)
        {
            throw new FileNotFoundException($"物理编号 JSON 文件在提交前被删除：{positionsFilePath}。", positionsFilePath, ex);
        }

        try
        {
            using var buffer = new MemoryStream(expectedBytes.Length);
            stream.CopyTo(buffer);
            if (!buffer.GetBuffer().AsSpan(0, (int)buffer.Length).SequenceEqual(expectedBytes))
                throw new InvalidDataException(mismatchMessage);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private static void ValidateFileNameSegment(string normalizedProjectName)
    {
        if (normalizedProjectName is "." or ".." || normalizedProjectName.EndsWith('.'))
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 不能作为合法文件名使用。", nameof(normalizedProjectName));

        var invalidChars = Path.GetInvalidFileNameChars();
        if (normalizedProjectName.IndexOfAny(invalidChars) >= 0 || normalizedProjectName.Contains('/') ||
            normalizedProjectName.Contains('\\') || normalizedProjectName.Contains(':'))
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 包含非法文件名字符。", nameof(normalizedProjectName));

        var dotIndex = normalizedProjectName.IndexOf('.');
        var baseName = dotIndex >= 0 ? normalizedProjectName[..dotIndex] : normalizedProjectName;
        if (WindowsReservedFileNames.Contains(baseName))
            throw new ArgumentException($"项目名称 \"{normalizedProjectName}\" 为系统保留文件名，禁止使用。", nameof(normalizedProjectName));
    }

    private static void DisposeCollectingError<T>(ref T? disposable, ref List<Exception>? errors)
        where T : class, IDisposable
    {
        if (disposable is null) return;
        try { disposable.Dispose(); }
        catch (Exception ex) { (errors ??= []).Add(ex); }
        finally { disposable = null; }
    }

    private static void DisposeAfterCommit<T>(ref T? disposable, string resourceDescription)
        where T : class, IDisposable
    {
        if (disposable is null) return;
        try { disposable.Dispose(); }
        catch (Exception ex) { Trace.TraceWarning($"[SpiritualPivot] 事务已成功提交，但释放{resourceDescription}失败。原因：{ex}"); }
        finally { disposable = null; }
    }

    private static void DeleteFileIfExists(string? filePath, ref List<Exception>? errors)
    {
        if (filePath is null || !File.Exists(filePath)) return;
        try { File.Delete(filePath); }
        catch (Exception ex) { (errors ??= []).Add(ex); }
    }

    private sealed class WriteContext(string positionsFilePath, bool updateJson)
    {
        public string PositionsFilePath { get; } = positionsFilePath;
        public bool UpdateJson { get; } = updateJson;
        public SqliteConnection? Connection;
        public SqliteTransaction? Transaction;
        public FileStream? JsonCommitGuard;
        public string? TempJsonPath;
        public string? BackupJsonPath;
        public byte[]? WrittenJsonBytes;
        public bool JsonReplaced;
        public bool DbCommitted;
    }
}
