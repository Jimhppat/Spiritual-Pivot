using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>
/// T001 第二轮代码审查回归测试：JSON 并发修改窗口（P1-01）、真实跨进程同步（P1-02）与 AddNode 锁外查询竞态（P1-03）。
/// </summary>
public sealed class T001Round2ConcurrencyTests : IClassFixture<CrossProcessWorkerFixture>, IDisposable
{
    private readonly CrossProcessWorkerFixture _worker;
    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.Round2Tests",
        Guid.NewGuid().ToString("N"));

    public T001Round2ConcurrencyTests(CrossProcessWorkerFixture worker, ITestOutputHelper output)
    {
        _worker = worker;
        _output = output;
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    #region P1-01 JSON 校验后外部修改窗口保护

    [Fact]
    public async Task P1_01_ExternalJsonModificationAfterTempFileCreated_During8258NodeSave_IsDetectedAndPreserved()
    {
        var projectDir = Path.Combine(_tempRoot, "Repro8258_Modify");
        var project = TopologyProject.Create(projectDir, "大拓扑外部修改");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        Assert.Equal(1, project.GetPosition(cabinet.Id));

        // 构造包含 8258 个节点的合法批量快照：Root(1) + Cabinet(1) + 64 Layers + 64*128 Slots = 8258
        var snapshot = BuildLargeSnapshot(project, cabinet.Id);
        Assert.Equal(8258, snapshot.NodeCount);

        var externalJson = $"{{\"projectId\":\"{project.Root.Id:D}\",\"positions\":{{\"{cabinet.Id:D}\":42}}}}";
        var externalWriteConfirmed = false;

        var saveTask = Task.Run(() => project.Save(snapshot));
        var tamperTask = Task.Run(() =>
        {
            WaitUntilTempJsonAppears(projectDir, saveTask);
            if (!saveTask.IsCompleted)
            {
                File.WriteAllText(project.PositionsFilePath, externalJson);
                var readBack = File.ReadAllText(project.PositionsFilePath);
                externalWriteConfirmed = string.Equals(readBack, externalJson, StringComparison.Ordinal);
            }
        });

        await tamperTask;
        Assert.True(externalWriteConfirmed, "外部修改未能在 Save() 完成前落盘，测试未命中并发窗口。");

        await Assert.ThrowsAsync<InvalidDataException>(() => saveTask);

        // 1. 外部修改的物理编号 42 必须被完整保留，绝不得静默覆盖为 1
        using (var doc = JsonDocument.Parse(File.ReadAllText(project.PositionsFilePath)))
        {
            Assert.Equal(42, doc.RootElement.GetProperty("positions").GetProperty(cabinet.Id.ToString("D")).GetInt32());
        }

        // 2. SQLite 事务必须完整回滚，仅保留原本 2 条记录
        using (var conn = OpenRawConnection(project.DatabaseFilePath))
        {
            Assert.Equal(2, conn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
        }

        // 3. 内存状态必须保持未提交前的 2 个节点与编号 1，且无句柄泄漏
        Assert.Equal(2, project.NodeCount);
        Assert.Equal(1, project.GetPosition(cabinet.Id));
        Assert.Empty(Directory.GetFiles(projectDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(projectDir, "*.bak"));
        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }
    }

    [Fact]
    public async Task P1_01_ExternalJsonDeletionAfterTempFileCreated_During8258NodeSave_RollsBackSqliteAndMemory()
    {
        var projectDir = Path.Combine(_tempRoot, "Repro8258_Delete");
        var project = TopologyProject.Create(projectDir, "大拓扑外部删除");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var snapshot = BuildLargeSnapshot(project, cabinet.Id);

        var deletedBeforeFinish = false;
        var saveTask = Task.Run(() => project.Save(snapshot));
        var tamperTask = Task.Run(() =>
        {
            WaitUntilTempJsonAppears(projectDir, saveTask);
            if (!saveTask.IsCompleted)
            {
                File.Delete(project.PositionsFilePath);
                deletedBeforeFinish = !File.Exists(project.PositionsFilePath);
            }
        });

        await tamperTask;
        Assert.True(deletedBeforeFinish, "外部删除未能在 Save() 完成前执行。");

        await Assert.ThrowsAsync<FileNotFoundException>(() => saveTask);

        Assert.False(File.Exists(project.PositionsFilePath));
        Assert.Equal(2, project.NodeCount);
        using var conn = OpenRawConnection(project.DatabaseFilePath);
        Assert.Equal(2, conn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
        Assert.Empty(Directory.GetFiles(projectDir, "*.tmp"));
    }

    [Fact]
    public async Task P1_01_ExternalJsonCorruptionOrReplacementAfterTempFileCreated_RollsBackAndPreservesExternalFile()
    {
        // 子场景 A：保存期间外部写坏 JSON
        var corruptDir = Path.Combine(_tempRoot, "Repro8258_Corrupt");
        var projectA = TopologyProject.Create(corruptDir, "大拓扑外部损坏");
        var cabinetA = projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体01");
        var snapshotA = BuildLargeSnapshot(projectA, cabinetA.Id);
        const string corruptedContent = "{ external corrupted json";

        var corruptedInWindow = false;
        var saveTaskA = Task.Run(() => projectA.Save(snapshotA));
        var tamperTaskA = Task.Run(() =>
        {
            WaitUntilTempJsonAppears(corruptDir, saveTaskA);
            if (!saveTaskA.IsCompleted)
            {
                File.WriteAllText(projectA.PositionsFilePath, corruptedContent);
                corruptedInWindow = true;
            }
        });

        await tamperTaskA;
        Assert.True(corruptedInWindow);
        await Assert.ThrowsAsync<InvalidDataException>(() => saveTaskA);
        Assert.Equal(corruptedContent, File.ReadAllText(projectA.PositionsFilePath));
        Assert.Equal(2, projectA.NodeCount);
        using (var conn = OpenRawConnection(projectA.DatabaseFilePath))
        {
            Assert.Equal(2, conn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
        }

        // 子场景 B：保存期间外部替换为其他项目 JSON
        var otherProject = TopologyProject.Create(Path.Combine(_tempRoot, "OtherProject"), "外部他项");
        var otherJson = File.ReadAllText(otherProject.PositionsFilePath);

        var replaceDir = Path.Combine(_tempRoot, "Repro8258_OtherProject");
        var projectB = TopologyProject.Create(replaceDir, "大拓扑外部替换");
        var cabinetB = projectB.AddNode(projectB.Root.Id, NodeType.Cabinet, "柜体01");
        var snapshotB = BuildLargeSnapshot(projectB, cabinetB.Id);

        var replacedInWindow = false;
        var saveTaskB = Task.Run(() => projectB.Save(snapshotB));
        var tamperTaskB = Task.Run(() =>
        {
            WaitUntilTempJsonAppears(replaceDir, saveTaskB);
            if (!saveTaskB.IsCompleted)
            {
                File.WriteAllText(projectB.PositionsFilePath, otherJson);
                replacedInWindow = true;
            }
        });

        await tamperTaskB;
        Assert.True(replacedInWindow);
        await Assert.ThrowsAsync<InvalidDataException>(() => saveTaskB);
        Assert.Equal(otherJson, File.ReadAllText(projectB.PositionsFilePath));
        Assert.Equal(2, projectB.NodeCount);
    }

    [Fact]
    public void P1_01_Normal8258NodeSave_SucceedsAndMatchesReload()
    {
        var projectDir = Path.Combine(_tempRoot, "Normal8258");
        var project = TopologyProject.Create(projectDir, "正常大拓扑保存");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var snapshot = BuildLargeSnapshot(project, cabinet.Id);

        project.Save(snapshot);

        Assert.Equal(8258, project.NodeCount);
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(8258, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet.Id));
        Assert.Empty(Directory.GetFiles(projectDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(projectDir, "*.bak"));
    }

    [Fact]
    public void P1_01_RestoreBackupIfTargetUnchanged_RefusesToOverwriteNewerExternalEdit_AndPreservesBackup()
    {
        var dir = Path.Combine(_tempRoot, "SafeRestoreGuard");
        Directory.CreateDirectory(dir);
        var backupPath = Path.Combine(dir, "project.positions.json.bak");
        var targetPath = Path.Combine(dir, "project.positions.json");

        var backupContent = "{\"version\":\"original-pre-replace\"}";
        var writtenBytes = "{\"version\":\"our-replaced-json\"}"u8.ToArray();
        var newerExternalContent = "{\"version\":\"newer-external-edit-after-replace\"}";

        File.WriteAllText(backupPath, backupContent);
        File.WriteAllText(targetPath, newerExternalContent);

        Assert.Throws<InvalidDataException>(() =>
            PhysicalPositionFile.RestoreBackupIfTargetUnchanged(backupPath, targetPath, writtenBytes));

        // 较新的外部修改不得被覆盖，且原备份文件必须保留在磁盘上
        Assert.Equal(newerExternalContent, File.ReadAllText(targetPath));
        Assert.True(File.Exists(backupPath));
        Assert.Equal(backupContent, File.ReadAllText(backupPath));
    }

    #endregion

    #region P1-02 真实跨进程并发与异常恢复验证

    [Fact]
    public void P1_02_PathCanonicalization_RelativeSlashAndCaseVariants_ProduceSameMutexName()
    {
        var dbPath = Path.Combine(_tempRoot, "SubDir", "Demo.db");
        var forwardSlashPath = dbPath.Replace('\\', '/');
        var dotSegmentPath = Path.Combine(_tempRoot, "SubDir", ".", "..", "SubDir", "Demo.db");

        var canonical = ProjectAccessLock.GetMutexName(dbPath);
        Assert.Equal(canonical, ProjectAccessLock.GetMutexName(forwardSlashPath));
        Assert.Equal(canonical, ProjectAccessLock.GetMutexName(dotSegmentPath));

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(canonical, ProjectAccessLock.GetMutexName(dbPath.ToLowerInvariant()));
            Assert.Equal(canonical, ProjectAccessLock.GetMutexName(dbPath.ToUpperInvariant()));
        }

        var otherDbPath = Path.Combine(_tempRoot, "SubDir", "Other.db");
        Assert.NotEqual(canonical, ProjectAccessLock.GetMutexName(otherDbPath));
    }

    [Fact]
    public void P1_02_CrossProcess_WriterAndReaders_ObserveZeroTransientCorruptionOrJsonLockErrors()
    {
        var projectDir = Path.Combine(_tempRoot, "CrossProc_RW");
        var project = TopologyProject.Create(projectDir, "跨进程读写压测");
        var stopFile = Path.Combine(_tempRoot, "stop_rw.flag");

        using var writerProc = _worker.StartWorker("write-loop", project.DatabaseFilePath, "60", stopFile);
        using var reloadReaderProc = _worker.StartWorker("read-loop", project.DatabaseFilePath, "reload", stopFile);
        using var openReaderProc = _worker.StartWorker("read-loop", project.DatabaseFilePath, "open", stopFile);

        Assert.True(writerProc.WaitForExit(30_000), "写入子进程超时未结束。");
        File.WriteAllText(stopFile, "stop");

        Assert.True(reloadReaderProc.WaitForExit(15_000), "Reload 读取子进程超时未结束。");
        Assert.True(openReaderProc.WaitForExit(15_000), "Open 读取子进程超时未结束。");

        var writerResult = ParseKeyValues(writerProc.ReadStdOutAndErr());
        var reloadResult = ParseKeyValues(reloadReaderProc.ReadStdOutAndErr());
        var openResult = ParseKeyValues(openReaderProc.ReadStdOutAndErr());

        _output.WriteLine(
            $"CrossProcess RW => Writer OK={writerResult["OK"]} FAIL={writerResult["FAIL"]}; " +
            $"ReloadReader OK={reloadResult["OK"]} FAIL={reloadResult["FAIL"]}; " +
            $"OpenReader OK={openResult["OK"]} FAIL={openResult["FAIL"]}");

        Assert.Equal(0, writerProc.ExitCode);
        Assert.Equal(0, reloadReaderProc.ExitCode);
        Assert.Equal(0, openReaderProc.ExitCode);

        // 60 轮 AddNode + RemoveNode = 120 次持久化写入，0 失败；两个独立读取进程 0 失败
        Assert.Equal(120, int.Parse(writerResult["OK"]));
        Assert.Equal(0, int.Parse(writerResult["FAIL"]));
        Assert.True(int.Parse(reloadResult["OK"]) > 0, "Reload 读取子进程未执行有效读取。");
        Assert.Equal(0, int.Parse(reloadResult["FAIL"]));
        Assert.True(int.Parse(openResult["OK"]) > 0, "Open 读取子进程未执行有效读取。");
        Assert.Equal(0, int.Parse(openResult["FAIL"]));

        var finalProject = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1, finalProject.NodeCount);
    }

    [Fact]
    public void P1_02_CrossProcess_TwoSimultaneousWriters_SerializedAndStaleProcessRejected()
    {
        var projectDir = Path.Combine(_tempRoot, "CrossProc_WW");
        var project = TopologyProject.Create(projectDir, "跨进程双写");
        var readyA = Path.Combine(_tempRoot, "ready_a.flag");
        var readyB = Path.Combine(_tempRoot, "ready_b.flag");
        var goFile = Path.Combine(_tempRoot, "go_ww.flag");

        using var procA = _worker.StartWorker("write-once", project.DatabaseFilePath, "进程A柜体", readyA, goFile);
        using var procB = _worker.StartWorker("write-once", project.DatabaseFilePath, "进程B柜体", readyB, goFile);

        WaitForFile(readyA, 10_000);
        WaitForFile(readyB, 10_000);
        File.WriteAllText(goFile, "go");

        Assert.True(procA.WaitForExit(15_000));
        Assert.True(procB.WaitForExit(15_000));

        var outA = procA.ReadStdOutAndErr().Trim();
        var outB = procB.ReadStdOutAndErr().Trim();

        var okCount = (outA.StartsWith("OK", StringComparison.Ordinal) ? 1 : 0) +
                      (outB.StartsWith("OK", StringComparison.Ordinal) ? 1 : 0);
        var staleErrCount = (outA.StartsWith("ERR:InvalidOperationException", StringComparison.Ordinal) ? 1 : 0) +
                            (outB.StartsWith("ERR:InvalidOperationException", StringComparison.Ordinal) ? 1 : 0);

        Assert.Equal(1, okCount);
        Assert.Equal(1, staleErrCount);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Single(reopened.Positions);
    }

    [Fact]
    public void P1_02_CrossProcess_DifferentProjects_DoNotBlockEachOther()
    {
        var projectA = TopologyProject.Create(Path.Combine(_tempRoot, "CrossProc_IndepA"), "独立跨进程A");
        var projectB = TopologyProject.Create(Path.Combine(_tempRoot, "CrossProc_IndepB"), "独立跨进程B");

        var readyA = Path.Combine(_tempRoot, "hold_a.ready");
        var releaseA = Path.Combine(_tempRoot, "hold_a.release");
        var mutexNameA = ProjectAccessLock.GetMutexName(projectA.DatabaseFilePath);

        // 进程 A 持续持有项目 A 的跨进程锁，进程 B 应当毫无阻塞地完成对项目 B 的 10 次读写
        using var holderProc = _worker.StartWorker("hold-mutex", mutexNameA, readyA, releaseA);
        WaitForFile(readyA, 10_000);

        try
        {
            var stopB = Path.Combine(_tempRoot, "stop_b.flag");
            var sw = Stopwatch.StartNew();
            using var writerB = _worker.StartWorker("write-loop", projectB.DatabaseFilePath, "10", stopB);
            Assert.True(writerB.WaitForExit(10_000));
            sw.Stop();

            var resultB = ParseKeyValues(writerB.ReadStdOutAndErr());
            Assert.Equal(20, int.Parse(resultB["OK"]));
            Assert.Equal(0, int.Parse(resultB["FAIL"]));
            Assert.True(sw.Elapsed < ProjectAccessLock.DefaultTimeout, $"项目 B 疑似受到项目 A 锁阻塞，耗时 {sw.Elapsed}。");
        }
        finally
        {
            File.WriteAllText(releaseA, "release");
            holderProc.WaitForExit(5_000);
        }

        Assert.Equal(1, TopologyProject.Open(projectA.DatabaseFilePath).NodeCount);
        Assert.Equal(1, TopologyProject.Open(projectB.DatabaseFilePath).NodeCount);
    }

    [Fact]
    public void P1_02_CrossProcess_HeldLockCausesBoundedTimeout_AndRecoversAfterRelease()
    {
        var project = TopologyProject.Create(Path.Combine(_tempRoot, "CrossProc_Timeout"), "跨进程超时验证");
        var readyFile = Path.Combine(_tempRoot, "timeout.ready");
        var releaseFile = Path.Combine(_tempRoot, "timeout.release");
        var mutexName = ProjectAccessLock.GetMutexName(project.DatabaseFilePath);

        // 模拟另一进程正处于写入或异常恢复阶段并持有项目锁
        using var holderProc = _worker.StartWorker("hold-mutex", mutexName, readyFile, releaseFile);
        WaitForFile(readyFile, 10_000);

        try
        {
            var sw = Stopwatch.StartNew();
            var timeoutEx = Assert.Throws<TimeoutException>(() => TopologyProject.Open(project.DatabaseFilePath));
            sw.Stop();

            Assert.Contains(project.DatabaseFilePath, timeoutEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(sw.Elapsed >= TimeSpan.FromSeconds(4), $"超时等待过短：{sw.Elapsed}");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"超时等待未受限：{sw.Elapsed}");
        }
        finally
        {
            File.WriteAllText(releaseFile, "release");
            Assert.True(holderProc.WaitForExit(5_000));
        }

        // 锁释放后立即可正常打开并写入
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        var cabinet = reopened.AddNode(reopened.Root.Id, NodeType.Cabinet, "恢复后柜体");
        Assert.Equal(1, reopened.GetPosition(cabinet.Id));
    }

    [Fact]
    public async Task P1_02_CrossProcess_LockHolderKilledAbnormally_DoesNotBlockAndValidatesIntegrity()
    {
        // 子场景 A：已有等待方持有同一命名 Mutex 句柄时持锁进程被强杀 -> 触发真实 OS AbandonedMutexException，
        // 等待方立即接管锁、记录诊断警告、校验完整性并成功打开与写入。
        var healthyProject = TopologyProject.Create(Path.Combine(_tempRoot, "CrossProc_CrashHealthy"), "崩溃恢复正常");
        var readyHealthy = Path.Combine(_tempRoot, "crash_healthy.ready");
        var neverRelease = Path.Combine(_tempRoot, "never_release.flag");

        var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            using var crashProc = _worker.StartWorker(
                "hold-mutex",
                ProjectAccessLock.GetMutexName(healthyProject.DatabaseFilePath),
                readyHealthy,
                neverRelease);

            WaitForFile(readyHealthy, 10_000);

            var openTask = Task.Run(() => TopologyProject.Open(healthyProject.DatabaseFilePath));
            // 等待 openTask 进入 WaitOne 阻塞并持有同一 OS 命名 Mutex 句柄
            await Task.Delay(250);
            Assert.False(openTask.IsCompleted, "持锁期间 Open 应当处于等待状态。");

            crashProc.Kill();
            Assert.True(crashProc.WaitForExit(5_000));

            var reopened = await openTask;
            var added = reopened.AddNode(reopened.Root.Id, NodeType.Cabinet, "接管后新增");
            Assert.Equal(1, reopened.GetPosition(added.Id));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Contains(listener.Messages, msg => msg.Contains("异常退出", StringComparison.Ordinal));

        // 子场景 B：持锁进程异常退出并遗留不一致 JSON -> 接管废弃锁后必须识别数据不完整，禁止静默重建
        var brokenProject = TopologyProject.Create(Path.Combine(_tempRoot, "CrossProc_CrashBroken"), "崩溃遗留残缺");
        var cabinet = brokenProject.AddNode(brokenProject.Root.Id, NodeType.Cabinet, "柜体01");
        var readyBroken = Path.Combine(_tempRoot, "crash_broken.ready");
        var incompleteJson = $"{{\"projectId\":\"{brokenProject.Root.Id:D}\",\"positions\":{{}}}}";

        using (var crashProc = _worker.StartWorker(
            "hold-mutex-and-write-file",
            ProjectAccessLock.GetMutexName(brokenProject.DatabaseFilePath),
            brokenProject.PositionsFilePath,
            incompleteJson,
            readyBroken))
        {
            WaitForFile(readyBroken, 10_000);
            var openBrokenTask = Task.Run(() => TopologyProject.Open(brokenProject.DatabaseFilePath));
            await Task.Delay(250);
            Assert.False(openBrokenTask.IsCompleted);

            crashProc.Kill();
            Assert.True(crashProc.WaitForExit(5_000));

            await Assert.ThrowsAsync<InvalidDataException>(() => openBrokenTask);
        }

        // 严禁静默重新分配并覆盖残缺 JSON
        Assert.Equal(incompleteJson, File.ReadAllText(brokenProject.PositionsFilePath));
        Assert.True(brokenProject.TryGetNode(cabinet.Id, out _));
    }

    #endregion

    #region P1-03 AddNode 返回语义与并发删除保护

    [Fact]
    public async Task P1_03_AddNode_ConcurrentParentCascadeDelete_NeverThrowsPostCommitKeyNotFound()
    {
        var project = TopologyProject.Create(Path.Combine(_tempRoot, "P1_03_Race"), "AddNode并发父删");

        for (var round = 1; round <= 20; round++)
        {
            var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, $"柜体{round:D2}");
            var layerName = $"层{round:D2}";

            using var barrier = new ManualResetEventSlim(false);
            var addTask = Task.Run(() =>
            {
                barrier.Wait();
                try
                {
                    return (Added: project.AddNode(cabinet.Id, NodeType.Layer, layerName), ParentAlreadyDeleted: false);
                }
                catch (KeyNotFoundException)
                {
                    return (Added: (TopologyNode?)null, ParentAlreadyDeleted: true);
                }
            });

            var deleteTask = Task.Run(() =>
            {
                barrier.Wait();
                return project.RemoveNode(cabinet.Id);
            });

            barrier.Set();
            var addResult = await addTask;
            var removedNodes = await deleteTask;

            if (addResult.ParentAlreadyDeleted)
            {
                // 删除先执行：removedNodes 集合总长度必须严格为 1，且唯一元素就是目标柜体
                var removed = Assert.Single(removedNodes);
                Assert.Equal(cabinet.Id, removed.Id);
            }
            else
            {
                // 新增先执行：即便紧接着被并发删除，AddNode 仍稳定返回已提交创建的层节点，不抛 KeyNotFoundException
                Assert.NotNull(addResult.Added);
                Assert.Equal(layerName, addResult.Added.Name);
                Assert.Equal(NodeType.Layer, addResult.Added.Type);
                Assert.Equal(cabinet.Id, addResult.Added.ParentId);
                Assert.Equal(2, removedNodes.Count);
                Assert.Contains(removedNodes, n => n.Id == addResult.Added.Id);
            }
        }

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1, reopened.NodeCount);
        Assert.Empty(reopened.Positions);
    }

    #endregion

    #region Round-3 P1-01 SQLite Commit 等待期间 JSON 保护句柄验证

    [Theory]
    [InlineData("AddNode", "WriteAllBytes")]
    [InlineData("AddNode", "FileReplace")]
    [InlineData("AddNode", "Delete")]
    [InlineData("RemoveNode", "WriteAllBytes")]
    [InlineData("Save", "WriteAllBytes")]
    public async Task Round3_P1_01_ExternalJsonMutationDuringSqliteCommitWait_IsBlocked_AndProjectRemainsConsistent(
        string operation,
        string externalAction)
    {
        var projectDir = Path.Combine(_tempRoot, $"R3_CommitWait_{operation}_{externalAction}");
        var project = TopologyProject.Create(projectDir, "提交等待JSON保护");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJsonBytes = File.ReadAllBytes(project.PositionsFilePath);

        TopologyTree? snapshot = null;
        if (operation == "Save")
        {
            snapshot = project.SnapshotTree();
            snapshot.AddNode(snapshot.Root.Id, NodeType.Cabinet, "柜体02");
        }

        // 使用独立 SQLite 读事务持有 SHARED 读锁，使写操作真实停在 transaction.Commit() 等待阶段
        using var readerConn = OpenRawConnection(project.DatabaseFilePath);
        readerConn.Execute("BEGIN DEFERRED;");
        Assert.Equal(2, readerConn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));

        var readLockReleased = false;
        Exception? externalException = null;
        byte[]? sharedReadBytes = null;

        try
        {
            var writeTask = Task.Run(() =>
            {
                switch (operation)
                {
                    case "AddNode":
                        project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02");
                        break;
                    case "RemoveNode":
                        project.RemoveNode(cabinet1.Id);
                        break;
                    case "Save":
                        project.Save(snapshot!);
                        break;
                }
            });

            // 确定性等待：.bak 出现代表 File.Replace 已完成，短暂停顿后写任务必然停留在 Commit() 等待阶段
            WaitUntilBackupJsonAppears(projectDir, writeTask);
            await Task.Delay(150);
            Assert.False(writeTask.IsCompleted, "写操作未进入 SQLite Commit 等待窗口。");

            // 1. 合法只读共享应当允许通过（FileShare.Read）
            using (var sharedReader = new FileStream(
                project.PositionsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            using (var ms = new MemoryStream())
            {
                sharedReader.CopyTo(ms);
                sharedReadBytes = ms.ToArray();
            }

            // 2. 外部写入、原子替换、删除均必须在 Commit 等待期间被保护句柄阻止
            try
            {
                switch (externalAction)
                {
                    case "WriteAllBytes":
                        File.WriteAllBytes(project.PositionsFilePath, originalJsonBytes);
                        break;
                    case "FileReplace":
                        var spoofTemp = Path.Combine(projectDir, $"spoof.{Guid.NewGuid():N}.spoof");
                        var spoofBak = Path.Combine(projectDir, $"spoof.{Guid.NewGuid():N}.spoofbak");
                        File.WriteAllBytes(spoofTemp, originalJsonBytes);
                        try
                        {
                            File.Replace(spoofTemp, project.PositionsFilePath, spoofBak, ignoreMetadataErrors: true);
                        }
                        finally
                        {
                            if (File.Exists(spoofTemp))
                            {
                                File.Delete(spoofTemp);
                            }

                            if (File.Exists(spoofBak))
                            {
                                File.Delete(spoofBak);
                            }
                        }

                        break;
                    case "Delete":
                        File.Delete(project.PositionsFilePath);
                        break;
                }
            }
            catch (Exception ex)
            {
                externalException = ex;
            }
            finally
            {
                readerConn.Execute("ROLLBACK;");
                readLockReleased = true;
            }

            await writeTask;
        }
        finally
        {
            if (!readLockReleased)
            {
                readerConn.Execute("ROLLBACK;");
            }
        }

        // 外部破坏操作必须因保护句柄被 IOException 拦截
        Assert.NotNull(sharedReadBytes);
        Assert.NotEmpty(sharedReadBytes);
        Assert.IsType<IOException>(externalException);

        var expectedCount = operation == "RemoveNode" ? 1 : 3;
        Assert.Equal(expectedCount, project.NodeCount);

        // 确认提交后保护句柄已完全释放（文件可独占打开，无句柄泄漏）
        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        // 重新打开项目，SQLite、JSON 与内存完全一致
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(expectedCount, reopened.NodeCount);
        Assert.Empty(Directory.GetFiles(projectDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(projectDir, "*.bak"));
    }

    [Fact]
    public async Task Round3_P1_01_RenameNodeDuringSqliteCommitWait_BlocksExternalJsonOverwrite_AndReleasesHandle()
    {
        var projectDir = Path.Combine(_tempRoot, "R3_CommitWait_RenameNode");
        var project = TopologyProject.Create(projectDir, "重命名提交等待保护");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var tamperedJson = $"{{\"projectId\":\"{project.Root.Id:D}\",\"positions\":{{\"{cabinet1.Id:D}\":42}}}}";

        using var readerConn = OpenRawConnection(project.DatabaseFilePath);
        readerConn.Execute("BEGIN DEFERRED;");
        Assert.Equal(2, readerConn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));

        var readLockReleased = false;
        Exception? externalException = null;

        try
        {
            var renameTask = Task.Run(() => project.RenameNode(cabinet1.Id, "柜体01-已改名"));

            // 通过零超时 Mutex 探测确认 RenameNode 已进入 ExecuteWrite，再等待短暂停顿确保停留在 Commit() 等待阶段
            WaitUntilProjectLockHeld(project.DatabaseFilePath, renameTask);
            await Task.Delay(200);
            Assert.False(renameTask.IsCompleted, "RenameNode 未进入 SQLite Commit 等待窗口。");

            try
            {
                File.WriteAllText(project.PositionsFilePath, tamperedJson);
            }
            catch (Exception ex)
            {
                externalException = ex;
            }
            finally
            {
                readerConn.Execute("ROLLBACK;");
                readLockReleased = true;
            }

            await renameTask;
        }
        finally
        {
            if (!readLockReleased)
            {
                readerConn.Execute("ROLLBACK;");
            }
        }

        Assert.IsType<IOException>(externalException);
        Assert.Equal("柜体01-已改名", project.GetNode(cabinet1.Id).Name);

        // 确认提交后保护句柄已释放
        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal("柜体01-已改名", reopened.GetNode(cabinet1.Id).Name);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
    }

    [Fact]
    public async Task Round3_P1_01_SqliteCommitTimeout_ReleasesGuardHandleBeforeRestore_AndRecoversOriginalJson()
    {
        var projectDir = Path.Combine(_tempRoot, "R3_CommitTimeout_Restore");
        var project = TopologyProject.Create(projectDir, "提交超时恢复原JSON");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJson = File.ReadAllText(project.PositionsFilePath);

        // 持续持有 SQLite SHARED 读锁超过 3 秒 DefaultTimeout，真实触发 transaction.Commit() 失败
        using (var readerConn = OpenRawConnection(project.DatabaseFilePath))
        {
            readerConn.Execute("BEGIN DEFERRED;");
            Assert.Equal(2, readerConn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
            try
            {
                var addTask = Task.Run(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02"));
                WaitUntilBackupJsonAppears(projectDir, addTask);

                // 提交失败时不得因为自身保护句柄未释放而抛 AggregateException 阻断恢复
                await Assert.ThrowsAsync<SqliteException>(() => addTask);
            }
            finally
            {
                readerConn.Execute("ROLLBACK;");
            }
        }

        // JSON 必须被完整恢复为原内容，内存与 SQLite 保持原状，且无句柄泄漏与残余临时/备份文件
        Assert.Equal(2, project.NodeCount);
        Assert.Equal(originalJson, File.ReadAllText(project.PositionsFilePath));
        Assert.Empty(Directory.GetFiles(projectDir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(projectDir, "*.bak"));

        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
    }

    #endregion

    private static TopologyTree BuildLargeSnapshot(TopologyProject project, Guid cabinetId)
    {
        var snapshot = project.SnapshotTree();
        for (var layerIndex = 1; layerIndex <= 64; layerIndex++)
        {
            var layer = snapshot.AddNode(cabinetId, NodeType.Layer, $"L{layerIndex:D2}");
            for (var slotIndex = 1; slotIndex <= 128; slotIndex++)
            {
                snapshot.AddNode(layer.Id, NodeType.Slot, $"S{slotIndex:D3}");
            }
        }

        return snapshot;
    }

    private static void WaitUntilTempJsonAppears(string directory, Task saveTask)
    {
        var sw = Stopwatch.StartNew();
        var spin = new SpinWait();
        while (!saveTask.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (Directory.EnumerateFiles(directory, "*.positions.json.*.tmp").Any())
            {
                return;
            }

            spin.SpinOnce();
        }
    }

    private static void WaitUntilBackupJsonAppears(string directory, Task writeTask)
    {
        var sw = Stopwatch.StartNew();
        var spin = new SpinWait();
        while (!writeTask.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (Directory.EnumerateFiles(directory, "*.positions.json.*.bak").Any())
            {
                return;
            }

            spin.SpinOnce();
        }
    }

    private static void WaitUntilProjectLockHeld(string databaseFilePath, Task writeTask)
    {
        var mutexName = ProjectAccessLock.GetMutexName(databaseFilePath);
        var sw = Stopwatch.StartNew();
        while (!writeTask.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            using var probe = new Mutex(initiallyOwned: false, name: mutexName);
            var acquired = false;
            try
            {
                acquired = probe.WaitOne(0);
                if (!acquired)
                {
                    // 零超时未能获取锁，说明目标写任务已持有项目级锁并进入持久化流程。
                    return;
                }
            }
            finally
            {
                if (acquired)
                {
                    probe.ReleaseMutex();
                }
            }

            Thread.Sleep(5);
        }
    }

    private static void WaitForFile(string filePath, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!File.Exists(filePath))
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException($"等待同步标志文件超时：{filePath}");
            }

            Thread.Sleep(15);
        }
    }

    private static Dictionary<string, string> ParseKeyValues(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = rawLine.IndexOf('=');
            if (idx > 0)
            {
                map[rawLine[..idx].Trim()] = rawLine[(idx + 1)..].Trim();
            }
        }

        return map;
    }

    private static SqliteConnection OpenRawConnection(string databaseFilePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        return connection;
    }

    private sealed class CapturingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (message is not null)
            {
                Messages.Add(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Messages.Add(message);
            }
        }
    }
}

/// <summary>
/// 在系统临时目录中按需编译最小独立测试子进程程序，用于执行真实跨进程并发与崩溃验证（不污染仓库项目结构）。
/// </summary>
public sealed class CrossProcessWorkerFixture : IDisposable
{
    private readonly string _workerDir;
    private readonly string _workerDllPath;

    public CrossProcessWorkerFixture()
    {
        _workerDir = Path.Combine(
            Path.GetTempPath(),
            "SpiritualPivot.CrossProcessWorker",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workerDir);

        var persistenceCsproj = LocatePersistenceProjectPath();
        var csprojPath = Path.Combine(_workerDir, "Worker.csproj");
        var programPath = Path.Combine(_workerDir, "Program.cs");

        File.WriteAllText(csprojPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>14.0</LangVersion>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{persistenceCsproj}" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(programPath, WorkerSourceCode);

        var psi = new ProcessStartInfo("dotnet", $"build \"{csprojPath}\" -c Release --nologo -v quiet --disable-build-servers -nodeReuse:false")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var buildProc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 dotnet build 编译跨进程验证程序。");
        var stdoutTask = buildProc.StandardOutput.ReadToEndAsync();
        var stderrTask = buildProc.StandardError.ReadToEndAsync();
        buildProc.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();

        if (buildProc.ExitCode != 0)
        {
            throw new InvalidOperationException($"编译跨进程验证程序失败：\n{stdout}\n{stderr}");
        }

        _workerDllPath = Path.Combine(_workerDir, "bin", "Release", "net10.0", "Worker.dll");
    }

    public WorkerProcessHandle StartWorker(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        psi.ArgumentList.Add(_workerDllPath);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动跨进程测试子进程。");
        return new WorkerProcessHandle(proc);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workerDir))
        {
            try
            {
                Directory.Delete(_workerDir, recursive: true);
            }
            catch (IOException ex)
            {
                Trace.TraceWarning($"[SpiritualPivot.Tests] 清理临时跨进程编译目录失败（不影响结果）：{_workerDir}。{ex.Message}");
            }
        }
    }

    private static string LocatePersistenceProjectPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SpiritualPivot.Persistence", "SpiritualPivot.Persistence.csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("未能从测试输出目录向上定位 SpiritualPivot.Persistence.csproj。");
    }

    private const string WorkerSourceCode = """
        using SpiritualPivot.Kernel.Topology;
        using SpiritualPivot.Persistence;

        var mode = args[0];
        switch (mode)
        {
            case "write-loop":
            {
                var dbPath = args[1];
                var iterations = int.Parse(args[2]);
                var project = TopologyProject.Open(dbPath);
                var ok = 0;
                var fail = 0;
                string? firstErr = null;

                for (var i = 1; i <= iterations; i++)
                {
                    try
                    {
                        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, $"W_{i:D3}");
                        ok++;
                        project.RemoveNode(cabinet.Id);
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        firstErr ??= $"{ex.GetType().Name}:{ex.Message}";
                    }
                }

                Console.WriteLine($"OK={ok}");
                Console.WriteLine($"FAIL={fail}");
                if (firstErr is not null) Console.WriteLine($"FIRST_ERR={firstErr}");
                return fail == 0 ? 0 : 1;
            }
            case "read-loop":
            {
                var dbPath = args[1];
                var readMode = args[2];
                var stopFile = args[3];
                var ok = 0;
                var fail = 0;
                string? firstErr = null;
                TopologyProject? project = readMode == "reload" ? TopologyProject.Open(dbPath) : null;

                while (!File.Exists(stopFile))
                {
                    try
                    {
                        if (readMode == "reload")
                        {
                            project!.Reload();
                            project.Validate();
                        }
                        else
                        {
                            var opened = TopologyProject.Open(dbPath);
                            opened.Validate();
                        }

                        ok++;
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        firstErr ??= $"{ex.GetType().Name}:{ex.Message}";
                    }
                }

                Console.WriteLine($"OK={ok}");
                Console.WriteLine($"FAIL={fail}");
                if (firstErr is not null) Console.WriteLine($"FIRST_ERR={firstErr}");
                return fail == 0 ? 0 : 1;
            }
            case "write-once":
            {
                var dbPath = args[1];
                var cabinetName = args[2];
                var readyFile = args[3];
                var goFile = args[4];
                var project = TopologyProject.Open(dbPath);
                File.WriteAllText(readyFile, "ready");

                while (!File.Exists(goFile))
                {
                    Thread.Sleep(5);
                }

                try
                {
                    project.AddNode(project.Root.Id, NodeType.Cabinet, cabinetName);
                    Console.WriteLine("OK");
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ERR:{ex.GetType().Name}:{ex.Message}");
                    return 0;
                }
            }
            case "hold-mutex":
            {
                var mutexName = args[1];
                var readyFile = args[2];
                var releaseFile = args[3];
                using var mutex = new Mutex(false, mutexName);
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    return 2;
                }

                try
                {
                    File.WriteAllText(readyFile, "held");
                    while (!File.Exists(releaseFile))
                    {
                        Thread.Sleep(20);
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }

                return 0;
            }
            case "hold-mutex-and-write-file":
            {
                var mutexName = args[1];
                var targetFile = args[2];
                var content = args[3];
                var readyFile = args[4];
                using var mutex = new Mutex(false, mutexName);
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    return 2;
                }

                File.WriteAllText(targetFile, content);
                File.WriteAllText(readyFile, "written");
                Thread.Sleep(Timeout.Infinite);
                return 0;
            }
            default:
                Console.Error.WriteLine($"Unknown mode: {mode}");
                return 3;
        }
        """;
}

public sealed class WorkerProcessHandle : IDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stdoutTask;
    private readonly Task<string> _stderrTask;

    public WorkerProcessHandle(Process process)
    {
        _process = process;
        _stdoutTask = process.StandardOutput.ReadToEndAsync();
        _stderrTask = process.StandardError.ReadToEndAsync();
    }

    public int ExitCode => _process.ExitCode;

    public bool WaitForExit(int timeoutMs) => _process.WaitForExit(timeoutMs);

    public void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }
    }

    public string ReadStdOutAndErr()
    {
        var sb = new StringBuilder();
        sb.AppendLine(_stdoutTask.GetAwaiter().GetResult());
        var err = _stderrTask.GetAwaiter().GetResult();
        if (!string.IsNullOrWhiteSpace(err))
        {
            sb.AppendLine("STDERR=" + err);
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(3_000);
        }

        _process.Dispose();
    }
}
