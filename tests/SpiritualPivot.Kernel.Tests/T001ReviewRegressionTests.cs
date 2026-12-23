using System.Diagnostics;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>
/// T001 第一轮代码审查五项问题的回归验证测试（P0-01、P0-02、P1-01、P1-02、P1-03）。
/// </summary>
public sealed class T001ReviewRegressionTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.ReviewTests",
        Guid.NewGuid().ToString("N"));

    public T001ReviewRegressionTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            foreach (var file in Directory.GetFiles(_tempRoot, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }

            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    #region P0-01 多实例与并发写入一致性

    [Fact]
    public void P0_01_MultiInstanceSequentialWrite_RejectsStaleInstance_AndPreservesConsistency()
    {
        var projectA = TopologyProject.Create(_tempRoot, "多实例顺序修改");
        var projectB = TopologyProject.Open(projectA.DatabaseFilePath);

        var cabinet1 = projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体01");

        // 实例 B 持有过期内存状态，必须拒绝写入而不得覆盖 JSON 造成数据损坏
        Assert.Throws<InvalidOperationException>(() =>
            projectB.AddNode(projectB.Root.Id, NodeType.Cabinet, "柜体02"));

        // 重新打开后 SQLite 与 JSON 必须完全一致，仅包含实例 A 提交的柜体01
        var reopened = TopologyProject.Open(projectA.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.True(reopened.TryGetNode(cabinet1.Id, out _));
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));

        // 实例 B 重新加载后可正常继续写入
        projectB.Reload();
        var cabinet2 = projectB.AddNode(projectB.Root.Id, NodeType.Cabinet, "柜体02");
        Assert.Equal(2, projectB.GetPosition(cabinet2.Id));

        var verified = TopologyProject.Open(projectA.DatabaseFilePath);
        Assert.Equal(3, verified.NodeCount);
        Assert.Equal(1, verified.GetPosition(cabinet1.Id));
        Assert.Equal(2, verified.GetPosition(cabinet2.Id));
    }

    [Fact]
    public async Task P0_01_MultiInstanceConcurrentWrite_OnlyOneSucceeds_AndDiskRemainsConsistent()
    {
        var projectA = TopologyProject.Create(_tempRoot, "多实例并发修改");
        var projectB = TopologyProject.Open(projectA.DatabaseFilePath);

        using var startSignal = new ManualResetEventSlim(false);
        var taskA = Task.Run(() =>
        {
            startSignal.Wait();
            projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体A");
        });
        var taskB = Task.Run(() =>
        {
            startSignal.Wait();
            projectB.AddNode(projectB.Root.Id, NodeType.Cabinet, "柜体B");
        });

        startSignal.Set();

        Exception? exA = null;
        Exception? exB = null;
        try { await taskA; } catch (Exception ex) { exA = ex; }
        try { await taskB; } catch (Exception ex) { exB = ex; }

        // 不允许两个过期实例均报告成功并破坏 JSON，必须恰好一个成功、一个被拒绝
        Assert.True((exA is null) ^ (exB is null), $"期望恰好一个成功一个失败，实际 exA={exA}, exB={exB}");
        Assert.IsType<InvalidOperationException>(exA ?? exB);

        var reopened = TopologyProject.Open(projectA.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Single(reopened.Positions);
    }

    [Fact]
    public async Task P0_01_SameInstanceConcurrentAddNodes_ProducesUniquePositionsAndNoLostUpdates()
    {
        var project = TopologyProject.Create(_tempRoot, "同实例并发添加");
        const int workerCount = 16;

        using var startSignal = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(1, workerCount)
            .Select(i => Task.Run(() =>
            {
                startSignal.Wait();
                return project.AddNode(project.Root.Id, NodeType.Cabinet, $"柜体{i:D2}");
            }))
            .ToArray();

        startSignal.Set();
        var addedNodes = await Task.WhenAll(tasks);

        Assert.Equal(1 + workerCount, project.NodeCount);
        Assert.Equal(workerCount, addedNodes.Select(static n => n.Id).Distinct().Count());

        var positions = addedNodes.Select(n => project.GetPosition(n.Id)).OrderBy(static p => p).ToArray();
        Assert.Equal(Enumerable.Range(1, workerCount).ToArray(), positions);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1 + workerCount, reopened.NodeCount);
        Assert.Equal(workerCount, reopened.Positions.Count);
    }

    [Fact]
    public async Task P0_01_SameInstanceConcurrentRenameAndDelete_MaintainsConsistency()
    {
        var project = TopologyProject.Create(_tempRoot, "同实例并发改删");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02");
        var layer1 = project.AddNode(cabinet1.Id, NodeType.Layer, "第一层");

        using var startSignal = new ManualResetEventSlim(false);
        var deleteTask = Task.Run(() =>
        {
            startSignal.Wait();
            project.RemoveNode(cabinet1.Id);
        });
        var renameTargetTask = Task.Run(() =>
        {
            startSignal.Wait();
            try
            {
                project.RenameNode(layer1.Id, "第一层-新");
            }
            catch (KeyNotFoundException)
            {
                // 若删除先执行，目标节点不存在属于合法并发串行结果
            }
        });
        var renameOtherTask = Task.Run(() =>
        {
            startSignal.Wait();
            project.RenameNode(cabinet2.Id, "柜体02-新");
        });

        startSignal.Set();
        await Task.WhenAll(deleteTask, renameTargetTask, renameOtherTask);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.False(reopened.TryGetNode(cabinet1.Id, out _));
        Assert.False(reopened.TryGetNode(layer1.Id, out _));
        Assert.Equal("柜体02-新", reopened.GetNode(cabinet2.Id).Name);
        Assert.Equal(2, reopened.GetPosition(cabinet2.Id));
    }

    [Fact]
    public async Task P0_01_DifferentProjects_OperateIndependently()
    {
        var projectA = TopologyProject.Create(_tempRoot, "独立项目A");
        var projectB = TopologyProject.Create(_tempRoot, "独立项目B");

        await Task.WhenAll(
            Task.Run(() =>
            {
                for (var i = 1; i <= 5; i++)
                {
                    projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, $"A柜体{i}");
                }
            }),
            Task.Run(() =>
            {
                for (var i = 1; i <= 5; i++)
                {
                    projectB.AddNode(projectB.Root.Id, NodeType.Cabinet, $"B柜体{i}");
                }
            }));

        Assert.Equal(6, TopologyProject.Open(projectA.DatabaseFilePath).NodeCount);
        Assert.Equal(6, TopologyProject.Open(projectB.DatabaseFilePath).NodeCount);
    }

    [Fact]
    public void P0_01_AfterWriteFailure_LockAndResourcesAreReleased_AndProjectRemainsUsable()
    {
        var project = TopologyProject.Create(_tempRoot, "失败后锁释放");

        // 触发领域校验异常（重复名称或非法层级）与文件锁异常后，项目仍可继续正常写入和重新打开
        Assert.Throws<InvalidOperationException>(() =>
            project.AddNode(project.Root.Id, NodeType.Layer, "跨层节点"));

        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "被锁柜体"));
        }

        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "恢复后柜体");
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet.Id));
    }

    #endregion

    #region P0-02 过期快照与非法整树保存防护

    [Fact]
    public void P0_02_StaleSnapshotAfterAddNode_IsRejected_AndNewCabinetIsPreserved()
    {
        var project = TopologyProject.Create(_tempRoot, "过期快照-新增");
        var snapshot = project.SnapshotTree();

        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        snapshot.RenameNode(snapshot.Root.Id, "项目B");

        Assert.Throws<InvalidOperationException>(() => project.Save(snapshot));

        Assert.Equal("过期快照-新增", project.Root.Name);
        Assert.True(project.TryGetNode(cabinet.Id, out _));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal("过期快照-新增", reopened.Root.Name);
        Assert.Equal("柜体01", reopened.GetNode(cabinet.Id).Name);
    }

    [Fact]
    public void P0_02_StaleSnapshotAfterRenameOrRemove_IsRejected()
    {
        var project = TopologyProject.Create(_tempRoot, "过期快照-改删");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");

        // 重命名后旧快照失效
        var snapshotBeforeRename = project.SnapshotTree();
        project.RenameNode(cabinet.Id, "柜体01-已改名");
        Assert.Throws<InvalidOperationException>(() => project.Save(snapshotBeforeRename));
        Assert.Equal("柜体01-已改名", TopologyProject.Open(project.DatabaseFilePath).GetNode(cabinet.Id).Name);

        // 删除后旧快照失效，不得静默恢复已删除节点
        var snapshotBeforeDelete = project.SnapshotTree();
        project.RemoveNode(cabinet.Id);
        Assert.Throws<InvalidOperationException>(() => project.Save(snapshotBeforeDelete));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1, reopened.NodeCount);
        Assert.False(reopened.TryGetNode(cabinet.Id, out _));
    }

    [Fact]
    public void P0_02_RestoredTreeTamperingPositionOrParentOrType_IsRejected()
    {
        var project = TopologyProject.Create(_tempRoot, "禁止篡改已有节点属性");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02");
        var layer1 = project.AddNode(cabinet1.Id, NodeType.Layer, "第一层");

        // 1. 通过 Restore() 构造相同项目与节点 UUID，试图将柜体01 物理编号从 1 改为 42
        var tamperedPositionTree = TopologyTree.Restore(
            [
                new TopologyNode(project.Root.Id, project.Root.Name, NodeType.Project, null),
                new TopologyNode(cabinet1.Id, cabinet1.Name, NodeType.Cabinet, project.Root.Id),
                new TopologyNode(cabinet2.Id, cabinet2.Name, NodeType.Cabinet, project.Root.Id),
                new TopologyNode(layer1.Id, layer1.Name, NodeType.Layer, cabinet1.Id)
            ],
            new Dictionary<Guid, int>
            {
                [cabinet1.Id] = 42,
                [cabinet2.Id] = 2,
                [layer1.Id] = 1
            });

        Assert.Throws<InvalidOperationException>(() => project.Save(tamperedPositionTree));
        Assert.Equal(1, project.GetPosition(cabinet1.Id));
        Assert.Equal(1, TopologyProject.Open(project.DatabaseFilePath).GetPosition(cabinet1.Id));

        // 2. 通过 Restore() 试图将第一层从柜体01 移动到柜体02
        var movedNodeTree = TopologyTree.Restore(
            [
                new TopologyNode(project.Root.Id, project.Root.Name, NodeType.Project, null),
                new TopologyNode(cabinet1.Id, cabinet1.Name, NodeType.Cabinet, project.Root.Id),
                new TopologyNode(cabinet2.Id, cabinet2.Name, NodeType.Cabinet, project.Root.Id),
                new TopologyNode(layer1.Id, layer1.Name, NodeType.Layer, cabinet2.Id)
            ],
            new Dictionary<Guid, int>
            {
                [cabinet1.Id] = 1,
                [cabinet2.Id] = 2,
                [layer1.Id] = 1
            });

        Assert.Throws<InvalidOperationException>(() => project.Save(movedNodeTree));
        Assert.Equal(cabinet1.Id, TopologyProject.Open(project.DatabaseFilePath).GetNode(layer1.Id).ParentId);

        // 3. 通过 Restore() 试图将已有节点类型从 Layer 篡改为 Cabinet
        var changedTypeTree = TopologyTree.Restore(
            [
                new TopologyNode(project.Root.Id, project.Root.Name, NodeType.Project, null),
                new TopologyNode(cabinet1.Id, cabinet1.Name, NodeType.Cabinet, project.Root.Id),
                new TopologyNode(layer1.Id, layer1.Name, NodeType.Cabinet, project.Root.Id)
            ],
            new Dictionary<Guid, int>
            {
                [cabinet1.Id] = 1,
                [layer1.Id] = 2
            });

        Assert.Throws<InvalidOperationException>(() => project.Save(changedTypeTree));
        Assert.Equal(NodeType.Layer, TopologyProject.Open(project.DatabaseFilePath).GetNode(layer1.Id).Type);

        // 4. 通过 snapshot.Clone() 派生的非签出副本同样被拒绝
        var validSnapshot = project.SnapshotTree();
        var clonedCopy = validSnapshot.Clone();
        Assert.Throws<InvalidOperationException>(() => project.Save(clonedCopy));
    }

    [Fact]
    public void P0_02_ValidNonStaleSnapshot_SupportsLegalAddRenameRemove_AndInvalidatesSelfAfterSave()
    {
        var project = TopologyProject.Create(_tempRoot, "合法快照保存");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02");

        var snapshot = project.SnapshotTree();
        snapshot.RenameNode(cabinet1.Id, "柜体01-批量改名");
        snapshot.RemoveNode(cabinet2.Id);
        var layer = snapshot.AddNode(cabinet1.Id, NodeType.Layer, "第一层");

        project.Save(snapshot);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(3, reopened.NodeCount);
        Assert.Equal("柜体01-批量改名", reopened.GetNode(cabinet1.Id).Name);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
        Assert.False(reopened.TryGetNode(cabinet2.Id, out _));
        Assert.Equal(1, reopened.GetPosition(layer.Id));

        // 已保存过的旧快照实例再次保存必须被拒绝
        snapshot.AddNode(layer.Id, NodeType.Slot, "槽位01");
        Assert.Throws<InvalidOperationException>(() => project.Save(snapshot));
    }

    #endregion

    #region P1-01 运行期间 JSON 一致性保护

    [Theory]
    [InlineData("AddNode")]
    [InlineData("RenameNode")]
    [InlineData("RemoveNode")]
    [InlineData("Save")]
    public void P1_01_RuntimeJsonTampering_RejectedForAllWriteOperations_WithoutOverwritingCorruptJson(string operation)
    {
        var projectB = TopologyProject.Create(_tempRoot, $"他项B_{operation}");
        var projectBJson = File.ReadAllText(projectB.PositionsFilePath);

        string[] tamperCases = ["deleted", "empty", "corrupt", "otherProject", "modifiedPosition", "missingNode", "extraNode"];

        foreach (var tamperCase in tamperCases)
        {
            var projectA = TopologyProject.Create(_tempRoot, $"运行期JSON_{operation}_{tamperCase}");
            var cabinet = projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体01");
            var snapshot = projectA.SnapshotTree();
            snapshot.RenameNode(cabinet.Id, "柜体01-快照改名");

            string? expectedTamperedContent = null;
            switch (tamperCase)
            {
                case "deleted":
                    File.Delete(projectA.PositionsFilePath);
                    break;
                case "empty":
                    expectedTamperedContent = "";
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
                case "corrupt":
                    expectedTamperedContent = "{ invalid json";
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
                case "otherProject":
                    expectedTamperedContent = projectBJson;
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
                case "modifiedPosition":
                    expectedTamperedContent =
                        $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinet.Id:D}\":5}}}}";
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
                case "missingNode":
                    expectedTamperedContent =
                        $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{}}}}";
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
                case "extraNode":
                    expectedTamperedContent =
                        $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinet.Id:D}\":1,\"{Guid.CreateVersion7():D}\":2}}}}";
                    File.WriteAllText(projectA.PositionsFilePath, expectedTamperedContent);
                    break;
            }

            Action invoke = operation switch
            {
                "AddNode" => () => projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体02"),
                "RenameNode" => () => projectA.RenameNode(cabinet.Id, "柜体01-改名"),
                "RemoveNode" => () => projectA.RemoveNode(cabinet.Id),
                "Save" => () => projectA.Save(snapshot),
                _ => throw new InvalidOperationException()
            };

            if (tamperCase == "deleted")
            {
                Assert.Throws<FileNotFoundException>(invoke);
                Assert.False(File.Exists(projectA.PositionsFilePath));
            }
            else
            {
                Assert.Throws<InvalidDataException>(invoke);
                // 严禁静默覆盖异常 JSON 文件
                Assert.Equal(expectedTamperedContent, File.ReadAllText(projectA.PositionsFilePath));
            }

            // 内存与 SQLite 均保持修改前状态
            Assert.Equal(2, projectA.NodeCount);
            Assert.Equal("柜体01", projectA.GetNode(cabinet.Id).Name);
            using var conn = OpenRawConnection(projectA.DatabaseFilePath);
            Assert.Equal(2, conn.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
            Assert.Equal("柜体01", conn.ExecuteScalar<string>(
                "SELECT Name FROM TopologyNodes WHERE Id = @Id;",
                new { Id = cabinet.Id.ToString("D") }));
        }
    }

    #endregion

    #region P1-02 UUID v7 完整约束

    [Fact]
    public void P1_02_UuidV7Constraint_RejectsUuidV4_Empty_WrongVariant_AndInvalidParentId()
    {
        var validRootId = Guid.CreateVersion7();
        var validChildId = Guid.CreateVersion7();

        // 合法 UUID v7（含 RFC 9562 variant 8/9/a/b）应当通过
        var v7Variant8 = Guid.ParseExact("0195a3b0-0000-7000-8000-000000000001", "D");
        var v7VariantB = Guid.ParseExact("0195a3b0-0000-7000-bfff-000000000002", "D");
        _ = new TopologyNode(v7Variant8, "根8", NodeType.Project, null);
        _ = new TopologyNode(v7VariantB, "柜B", NodeType.Cabinet, v7Variant8);

        // UUID v4 必须拒绝
        var uuidV4 = Guid.NewGuid();
        Assert.Equal(4, uuidV4.Version);
        Assert.Throws<ArgumentException>(() => new TopologyNode(uuidV4, "v4根", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(uuidV4, "v4柜", NodeType.Cabinet, validRootId));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validChildId, "v4父", NodeType.Cabinet, uuidV4));

        // 错误 variant（NCS=0, Microsoft COM=c, Reserved=e）必须拒绝，即使 version 字节为 7
        var wrongVariantNcs = Guid.ParseExact("0195a3b0-0000-7000-0000-000000000001", "D");
        var wrongVariantMs = Guid.ParseExact("0195a3b0-0000-7000-c000-000000000001", "D");
        var wrongVariantReserved = Guid.ParseExact("0195a3b0-0000-7000-e000-000000000001", "D");

        Assert.Throws<ArgumentException>(() => new TopologyNode(wrongVariantNcs, "错变体0", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(wrongVariantMs, "错变体c", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(wrongVariantReserved, "错变体e", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validChildId, "错变体父", NodeType.Cabinet, wrongVariantMs));

        // Guid.Empty 必须拒绝
        Assert.Throws<ArgumentException>(() => new TopologyNode(Guid.Empty, "空根", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validChildId, "空父", NodeType.Cabinet, Guid.Empty));
    }

    [Fact]
    public void P1_02_OpenDatabaseWithUuidV4Records_ThrowsInvalidDataException()
    {
        var project = TopologyProject.Create(_tempRoot, "数据库UUIDv4检测");
        var v4CabinetId = Guid.NewGuid();

        using (var conn = OpenRawConnection(project.DatabaseFilePath))
        {
            conn.Execute("PRAGMA foreign_keys = ON;");
            conn.Execute(
                "INSERT INTO TopologyNodes (Id, ParentId, Type, Name) VALUES (@Id, @ParentId, 2, '非法v4柜体');",
                new { Id = v4CabinetId.ToString("D"), ParentId = project.Root.Id.ToString("D") });
        }

        File.WriteAllText(
            project.PositionsFilePath,
            $"{{\"projectId\":\"{project.Root.Id:D}\",\"positions\":{{\"{v4CabinetId:D}\":1}}}}");

        var ex = Assert.Throws<InvalidDataException>(() => TopologyProject.Open(project.DatabaseFilePath));
        Assert.NotNull(ex.InnerException);

        // JSON 中的 UUID v4 同样被拒绝
        var project2 = TopologyProject.Create(_tempRoot, "JSON_UUIDv4检测");
        File.WriteAllText(
            project2.PositionsFilePath,
            $"{{\"projectId\":\"{Guid.NewGuid():D}\",\"positions\":{{}}}}");
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(project2.DatabaseFilePath));
    }

    #endregion

    #region P1-03 JSON 只读替换失败回滚验证

    [Fact]
    public void P1_03_JsonReplaceFailureOnReadOnlyTarget_RollsBackSqliteInsertAndMemory()
    {
        var project = TopologyProject.Create(_tempRoot, "只读JSON替换失败");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJson = File.ReadAllText(project.PositionsFilePath);

        // 将目标 JSON 设为只读：提交前校验可正常读取，SQLite INSERT 会真实执行，但 File.Replace 会失败并触发回滚
        File.SetAttributes(project.PositionsFilePath, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02"));
        }
        finally
        {
            File.SetAttributes(project.PositionsFilePath, FileAttributes.Normal);
        }

        Assert.Equal(2, project.NodeCount);
        Assert.Equal(originalJson, File.ReadAllText(project.PositionsFilePath));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bak"));
    }

    [Fact]
    public void P1_03_PostCommitBackupCleanupFailure_DoesNotThrow_PreservesBackup_AndEmitsDiagnosticTrace()
    {
        var backupPath = Path.Combine(_tempRoot, $"locked.{Guid.NewGuid():N}.bak");
        const string sentinelContent = "{\"projectId\":\"preserved\"}";
        File.WriteAllText(backupPath, sentinelContent);

        var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            using (new FileStream(backupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var cleaned = PhysicalPositionFile.CleanupBackupAfterCommit(backupPath);
                Assert.False(cleaned);
            }
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        // 未能删除的备份文件应保持完整，并输出包含路径与异常原因的诊断警告
        Assert.True(File.Exists(backupPath));
        Assert.Equal(sentinelContent, File.ReadAllText(backupPath));
        Assert.Contains(listener.Messages, msg => msg.Contains(backupPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void P1_03_RollbackBackupRestoreFailure_PropagatesExplicitError_WithoutSwallowing()
    {
        var missingBackupPath = Path.Combine(_tempRoot, $"missing.{Guid.NewGuid():N}.bak");
        var targetJsonPath = Path.Combine(_tempRoot, "target.positions.json");
        var targetBytes = "{}"u8.ToArray();
        File.WriteAllBytes(targetJsonPath, targetBytes);

        Assert.Throws<FileNotFoundException>(() =>
            PhysicalPositionFile.RestoreBackupIfTargetUnchanged(missingBackupPath, targetJsonPath, targetBytes));
    }

    #endregion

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

    private static SqliteConnection OpenRawConnection(string databaseFilePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        return connection;
    }
}
