using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class TopologyProjectPersistenceTests : IDisposable
{
    private static readonly string[] NodeColumns = ["Id", "ParentId", "Type", "Name", "BarcodeCount"];

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.Tests",
        Guid.NewGuid().ToString("N"));

    public TopologyProjectPersistenceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Create_WithRegularTopology_PersistsCompleteTreeImmediately()
    {
        var plan = new RegularTopologyPlan(2, 2, 3, 2, 2);
        var project = TopologyProject.Create(_tempRoot, "创建即生成", plan);

        Assert.Equal(plan.NodeCount + 1, project.NodeCount);
        Assert.Equal(plan.NodeCount, project.Positions.Count);
        Assert.Equal(2, project.GetChildren(project.Root.Id).Count);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(project.NodeCount, reopened.NodeCount);
        Assert.Equal(project.Root.Id, reopened.Root.Id);
        Assert.Equal(plan.NodeCount, reopened.Positions.Count);
        Assert.Equal(2, reopened.GetChildren(reopened.Root.Id).Count);
        Assert.All(reopened.GetChildren(reopened.Root.Id), cabinet =>
            Assert.Equal(2, reopened.GetChildren(cabinet.Id).Count));
    }

    [Fact]
    public void Create_ValidName_CreatesOnlyRoot_InitializesSqliteAndJson()
    {
        var project = TopologyProject.Create(_tempRoot, "  老化测试项目01  ");

        Assert.Equal(1, project.NodeCount);
        Assert.Equal("老化测试项目01", project.Root.Name);
        Assert.Equal(NodeType.Project, project.Root.Type);
        Assert.Null(project.Root.ParentId);
        Assert.Equal(7, project.Root.Id.Version);
        Assert.Empty(project.Positions);

        Assert.True(File.Exists(project.DatabaseFilePath));
        Assert.True(File.Exists(project.PositionsFilePath));
        Assert.Equal(
            TopologyProject.GetPositionsFilePath(project.DatabaseFilePath),
            project.PositionsFilePath);

        // 核对 JSON 文件结构与真实 UUID
        using var jsonDoc = JsonDocument.Parse(File.ReadAllText(project.PositionsFilePath));
        Assert.Equal(project.Root.Id.ToString("D"), jsonDoc.RootElement.GetProperty("projectId").GetString());
        Assert.Empty(jsonDoc.RootElement.GetProperty("positions").EnumerateObject());

        // 核对 SQLite 表列与根节点存储格式（不包含物理编号字段）
        using var connection = OpenRawConnection(project.DatabaseFilePath);
        var columns = connection.Query<string>("SELECT name FROM pragma_table_info('TopologyNodes');").ToList();
        Assert.Equal(NodeColumns, columns);

        var storedRow = connection.QuerySingle<(string Id, string? ParentId, long Type, string Name)>(
            "SELECT Id, ParentId, Type, Name FROM TopologyNodes;");
        Assert.Equal(project.Root.Id.ToString("D"), storedRow.Id);
        Assert.Null(storedRow.ParentId);
        Assert.Equal((long)NodeType.Project, storedRow.Type);
        Assert.Equal("老化测试项目01", storedRow.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("非法/名称")]
    [InlineData("非法:名称")]
    [InlineData("CON")]
    public void Create_InvalidName_FailsAndCreatesNoFiles(string? invalidName)
    {
        var subDir = Path.Combine(_tempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(subDir);

        Assert.Throws<ArgumentException>(() => TopologyProject.Create(subDir, invalidName!));
        Assert.Empty(Directory.GetFiles(subDir));
    }

    [Fact]
    public void Create_ExistingDbOrExistingJson_RefusesOverwriteAndPreservesExistingFiles()
    {
        // 1. 已存在完整项目时禁止覆盖
        var existing = TopologyProject.Create(_tempRoot, "已有项目");
        var originalDbBytes = File.ReadAllBytes(existing.DatabaseFilePath);
        var originalJsonBytes = File.ReadAllBytes(existing.PositionsFilePath);

        Assert.Throws<IOException>(() => TopologyProject.Create(_tempRoot, "已有项目"));
        Assert.Equal(originalDbBytes, File.ReadAllBytes(existing.DatabaseFilePath));
        Assert.Equal(originalJsonBytes, File.ReadAllBytes(existing.PositionsFilePath));

        // 2. 仅存在同名 JSON 文件时同样禁止覆盖，且不得残留新建的 .db 或 .tmp 文件
        var orphanJsonDir = Path.Combine(_tempRoot, "OnlyJson");
        Directory.CreateDirectory(orphanJsonDir);
        var preExistingJsonPath = Path.Combine(orphanJsonDir, "预存项目.positions.json");
        var sentinel = "{\"keep\":true}";
        File.WriteAllText(preExistingJsonPath, sentinel);

        Assert.Throws<IOException>(() => TopologyProject.Create(orphanJsonDir, "预存项目"));
        Assert.Equal(sentinel, File.ReadAllText(preExistingJsonPath));
        Assert.Single(Directory.GetFiles(orphanJsonDir), preExistingJsonPath);
    }

    [Fact]
    public void Persist_FullSixLevelTopology_RenameAndCascadeDelete_SyncsSqliteAndJsonAcrossReload()
    {
        var project = TopologyProject.Create(_tempRoot, "产线拓扑");

        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02");
        var layer1 = project.AddNode(cabinet1.Id, NodeType.Layer, "第一层");
        var slotA = project.AddNode(layer1.Id, NodeType.Slot, "槽位A");
        var slotB = project.AddNode(layer1.Id, NodeType.Slot, "槽位B");
        var slotC = project.AddNode(layer1.Id, NodeType.Slot, "槽位C");
        var fixtureB = project.AddNode(slotB.Id, NodeType.Fixture, "治具B");
        var ppB1 = project.AddNode(fixtureB.Id, NodeType.ProductPosition, "产品位B1");
        var ppB2 = project.AddNode(fixtureB.Id, NodeType.ProductPosition, "产品位B2");

        // 重命名保持 UUID 与物理编号不变
        project.RenameNode(slotC.Id, "槽位C-改名");
        Assert.Equal(3, project.GetPosition(slotC.Id));

        // 级联删除中间槽位（连带治具与产品位），并验证编号保持及空闲编号复用
        var removed = project.RemoveNode(slotB.Id);
        Assert.Equal(4, removed.Count);
        Assert.Equal(1, project.GetPosition(slotA.Id));
        Assert.Equal(3, project.GetPosition(slotC.Id));

        var slotD = project.AddNode(layer1.Id, NodeType.Slot, "槽位D");
        Assert.Equal(2, project.GetPosition(slotD.Id));

        // 直接核对磁盘 SQLite 与 JSON 内容
        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            var dbCount = connection.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;");
            Assert.Equal(project.NodeCount, dbCount);
            var deletedCount = connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM TopologyNodes WHERE Id IN (@Id1, @Id2, @Id3, @Id4);",
                new
                {
                    Id1 = slotB.Id.ToString("D"),
                    Id2 = fixtureB.Id.ToString("D"),
                    Id3 = ppB1.Id.ToString("D"),
                    Id4 = ppB2.Id.ToString("D")
                });
            Assert.Equal(0, deletedCount);
        }

        using (var jsonDoc = JsonDocument.Parse(File.ReadAllText(project.PositionsFilePath)))
        {
            var positionsJson = jsonDoc.RootElement.GetProperty("positions");
            Assert.False(positionsJson.TryGetProperty(slotB.Id.ToString("D"), out _));
            Assert.False(positionsJson.TryGetProperty(fixtureB.Id.ToString("D"), out _));
            Assert.False(positionsJson.TryGetProperty(ppB1.Id.ToString("D"), out _));
            Assert.False(positionsJson.TryGetProperty(ppB2.Id.ToString("D"), out _));
            Assert.Equal(1, positionsJson.GetProperty(slotA.Id.ToString("D")).GetInt32());
            Assert.Equal(2, positionsJson.GetProperty(slotD.Id.ToString("D")).GetInt32());
            Assert.Equal(3, positionsJson.GetProperty(slotC.Id.ToString("D")).GetInt32());
        }

        // 重新打开项目，验证全部节点 UUID、名称、父子关系与物理编号完全一致
        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(project.Root.Id, reopened.Root.Id);
        Assert.Equal(project.NodeCount, reopened.NodeCount);
        Assert.Equal("槽位C-改名", reopened.GetNode(slotC.Id).Name);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
        Assert.Equal(2, reopened.GetPosition(cabinet2.Id));
        Assert.Equal(1, reopened.GetPosition(slotA.Id));
        Assert.Equal(2, reopened.GetPosition(slotD.Id));
        Assert.Equal(3, reopened.GetPosition(slotC.Id));
        Assert.False(reopened.TryGetNode(slotB.Id, out _));
    }

    [Fact]
    public void Save_DetachedTreeSnapshot_PersistsAllChanges_AndRejectsDifferentProjectTree()
    {
        var project = TopologyProject.Create(_tempRoot, "整树保存项目");
        var snapshot = project.SnapshotTree();

        var cabinet = snapshot.AddNode(snapshot.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = snapshot.AddNode(cabinet.Id, NodeType.Layer, "第一层");
        var slot = snapshot.AddNode(layer.Id, NodeType.Slot, "槽位01");

        // 离线编辑不影响当前项目状态
        Assert.Equal(1, project.NodeCount);

        project.Save(snapshot);
        Assert.Equal(4, project.NodeCount);

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(4, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(slot.Id));

        // 拒绝将其他项目的拓扑树保存到当前项目
        var otherTree = TopologyTree.CreateProject("其他项目");
        Assert.Throws<InvalidOperationException>(() => project.Save(otherTree));
    }

    [Fact]
    public void SqliteConstraints_ForeignKey_OnDeleteCascade_SingleRoot_AndUniqueSiblingName_AreEnforced()
    {
        var project = TopologyProject.Create(_tempRoot, "数据库约束验证");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = project.AddNode(cabinet.Id, NodeType.Layer, "第一层");

        using var connection = OpenRawConnection(project.DatabaseFilePath);
        connection.Execute("PRAGMA foreign_keys = ON;");

        // 1. 外键约束：禁止引用不存在的 ParentId
        Assert.Throws<SqliteException>(() => connection.Execute(
            "INSERT INTO TopologyNodes (Id, ParentId, Type, Name) VALUES (@Id, @ParentId, 2, '非法柜体');",
            new { Id = Guid.CreateVersion7().ToString("D"), ParentId = Guid.CreateVersion7().ToString("D") }));

        // 2. 单根节点唯一索引：禁止插入第二个根节点
        Assert.Throws<SqliteException>(() => connection.Execute(
            "INSERT INTO TopologyNodes (Id, ParentId, Type, Name) VALUES (@Id, NULL, 1, '第二个根');",
            new { Id = Guid.CreateVersion7().ToString("D") }));

        // 3. 同父级名称唯一索引：禁止插入同名兄弟节点
        Assert.Throws<SqliteException>(() => connection.Execute(
            "INSERT INTO TopologyNodes (Id, ParentId, Type, Name) VALUES (@Id, @ParentId, 2, '柜体01');",
            new { Id = Guid.CreateVersion7().ToString("D"), ParentId = project.Root.Id.ToString("D") }));

        // 4. ON DELETE CASCADE：删除柜体后自动级联删除其下级层
        Assert.Equal(3, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
        var deletedDirectRows = connection.Execute(
            "DELETE FROM TopologyNodes WHERE Id = @Id;",
            new { Id = cabinet.Id.ToString("D") });
        Assert.Equal(1, deletedDirectRows);

        var layerRemaining = connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM TopologyNodes WHERE Id = @Id;",
            new { Id = layer.Id.ToString("D") });
        Assert.Equal(0, layerRemaining);
        Assert.Equal(1, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM TopologyNodes;"));
    }

    [Fact]
    public void TryOpen_InvalidFiles_ReturnsReasonAndAllowsOpeningValidProjectAfterwards()
    {
        var missing = Path.Combine(_tempRoot, "不存在.db");
        Assert.False(TopologyProject.TryOpen(missing, out var project, out var reason));
        Assert.Null(project);
        Assert.Contains("未找到项目数据库", reason);
        Assert.False(File.Exists(missing));

        var invalid = Path.Combine(_tempRoot, "无效.db");
        File.WriteAllText(invalid, "not SQLite");
        Assert.False(TopologyProject.TryOpen(invalid, out project, out reason));
        Assert.Null(project);
        Assert.Contains("SQLite", reason);

        var valid = TopologyProject.Create(_tempRoot, "正常项目");
        var json = File.ReadAllBytes(valid.PositionsFilePath);
        File.WriteAllText(valid.PositionsFilePath, "{");
        Assert.False(TopologyProject.TryOpen(valid.DatabaseFilePath, out project, out reason));
        Assert.Null(project);
        Assert.Contains("物理编号 JSON", reason);
        Assert.Equal("{", File.ReadAllText(valid.PositionsFilePath));

        File.WriteAllBytes(valid.PositionsFilePath, json);
        Assert.True(TopologyProject.TryOpen(valid.DatabaseFilePath, out project, out reason));
        Assert.Null(reason);
        Assert.Equal(valid.Root.Id, project.Root.Id);
    }

    [Fact]
    public void Open_InvalidDatabaseFileOrSchema_IsRejected()
    {
        // 1. 数据库文件不存在
        Assert.Throws<FileNotFoundException>(() =>
            TopologyProject.Open(Path.Combine(_tempRoot, "不存在.db")));

        // 2. 非法（非 SQLite）文件内容
        var bogusDb = Path.Combine(_tempRoot, "损坏文件.db");
        File.WriteAllText(bogusDb, "this is not a sqlite database");
        File.WriteAllText(TopologyProject.GetPositionsFilePath(bogusDb), "{}");
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(bogusDb));

        // 3. 缺少 TopologyNodes 表
        var missingTableDb = Path.Combine(_tempRoot, "缺表.db");
        using (var conn = OpenRawConnection(missingTableDb))
        {
            conn.Execute("CREATE TABLE OtherTable (Id TEXT PRIMARY KEY);");
        }
        File.WriteAllText(TopologyProject.GetPositionsFilePath(missingTableDb), "{}");
        Assert.False(TopologyProject.TryOpen(missingTableDb, out _, out var reason));
        Assert.Contains("缺少必需的数据表 TopologyNodes", reason);
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(missingTableDb));
    }

    [Theory]
    [InlineData("", "缺少必需列 BarcodeCount")]
    [InlineData(", Position INTEGER", "缺少必需列 BarcodeCount")]
    [InlineData(", BarcodeCount INTEGER NOT NULL, Position INTEGER", "多余列 Position")]
    [InlineData(", BarcodeCount TEXT NOT NULL", "列 BarcodeCount 类型非法")]
    [InlineData(", BarcodeCount INTEGER", "列 BarcodeCount 的 NOT NULL 约束")]
    [InlineData(", BarcodeCount INTEGER NOT NULL", "列 Id 的主键约束", "Name")]
    [InlineData(", BarcodeCount INTEGER NOT NULL", "缺少指向自身的 ParentId -> Id ON DELETE CASCADE 外键")]
    public void Open_InvalidTopologySchema_ReportsSpecificMismatch(
        string trailingColumns, string expectedError, string primaryKey = "Id")
    {
        var path = Path.Combine(_tempRoot, "表结构校验.db");
        int actualCount;
        using (var conn = OpenRawConnection(path))
        {
            conn.Execute($"""
                CREATE TABLE TopologyNodes (
                    Id TEXT NOT NULL,
                    ParentId TEXT NULL,
                    Type INTEGER NOT NULL,
                    Name TEXT NOT NULL{trailingColumns},
                    PRIMARY KEY ({primaryKey})
                );
                """);
            actualCount = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM pragma_table_info('TopologyNodes');");
        }

        Assert.False(TopologyProject.TryOpen(path, out var project, out var reason));
        Assert.Null(project);
        Assert.Contains(expectedError, reason);
        Assert.False(File.Exists(TopologyProject.GetPositionsFilePath(path)));

        var error = Assert.Throws<InvalidDataException>(() => TopologyProject.Open(path));
        Assert.Contains(expectedError, error.Message);
        if (actualCount != NodeColumns.Length)
        {
            Assert.Contains($"期望 {NodeColumns.Length} 列（{string.Join(", ", NodeColumns)}）", error.Message);
            Assert.Contains($"实际 {actualCount} 列", error.Message);
        }
    }

    [Fact]
    public void Open_MissingOrCorruptedOrMismatchedJson_IsRejectedWithoutSilentReallocation()
    {
        var projectA = TopologyProject.Create(_tempRoot, "项目A");
        var cabinetA = projectA.AddNode(projectA.Root.Id, NodeType.Cabinet, "柜体01");
        var validJson = File.ReadAllText(projectA.PositionsFilePath);

        // 1. JSON 文件缺失 -> 抛错且不得静默重新生成
        File.Delete(projectA.PositionsFilePath);
        Assert.Throws<FileNotFoundException>(() => TopologyProject.Open(projectA.DatabaseFilePath));
        Assert.False(File.Exists(projectA.PositionsFilePath));

        // 2. JSON 文件损坏（语法错误 / 空文件 / 重复键 / 越界编号 / 非整数编号）
        string[] corruptedPayloads =
        [
            "",
            "{ broken json",
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinetA.Id:D}\":1,\"{cabinetA.Id:D}\":2}}}}",
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinetA.Id:D}\":0}}}}",
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinetA.Id:D}\":129}}}}",
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinetA.Id:D}\":1.5}}}}"
        ];

        foreach (var payload in corruptedPayloads)
        {
            File.WriteAllText(projectA.PositionsFilePath, payload);
            Assert.Throws<InvalidDataException>(() => TopologyProject.Open(projectA.DatabaseFilePath));
        }

        // 3. 项目 UUID 不匹配（张冠李戴另一个项目的 JSON）
        var projectB = TopologyProject.Create(_tempRoot, "项目B");
        File.Copy(projectB.PositionsFilePath, projectA.PositionsFilePath, overwrite: true);
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(projectA.DatabaseFilePath));

        // 4. 跨文件操作中断模拟：SQLite 有节点但 JSON 缺少映射
        File.WriteAllText(
            projectA.PositionsFilePath,
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{}}}}");
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(projectA.DatabaseFilePath));

        // 5. 跨文件操作中断模拟：JSON 含多余未知节点映射
        var phantomId = Guid.CreateVersion7();
        File.WriteAllText(
            projectA.PositionsFilePath,
            $"{{\"projectId\":\"{projectA.Root.Id:D}\",\"positions\":{{\"{cabinetA.Id:D}\":1,\"{phantomId:D}\":2}}}}");
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(projectA.DatabaseFilePath));

        // 恢复合法 JSON 后可正常加载
        File.WriteAllText(projectA.PositionsFilePath, validJson);
        var restored = TopologyProject.Open(projectA.DatabaseFilePath);
        Assert.Equal(2, restored.NodeCount);
        Assert.Equal(1, restored.GetPosition(cabinetA.Id));
    }

    [Fact]
    public void Consistency_WhenJsonFileIsLocked_MutationsFailAndRollbackSqliteAndMemory()
    {
        var project = TopologyProject.Create(_tempRoot, "JSON占用一致性");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJson = File.ReadAllText(project.PositionsFilePath);

        using (new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02"));
            Assert.Throws<IOException>(() => project.RemoveNode(cabinet1.Id));

            var snapshot = project.SnapshotTree();
            snapshot.AddNode(snapshot.Root.Id, NodeType.Cabinet, "柜体03");
            Assert.Throws<IOException>(() => project.Save(snapshot));
        }

        // 内存、JSON、SQLite 三者必须全部保持原状，且无遗留临时文件
        Assert.Equal(2, project.NodeCount);
        Assert.True(project.TryGetNode(cabinet1.Id, out _));
        Assert.Equal(originalJson, File.ReadAllText(project.PositionsFilePath));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bak"));
    }

    [Fact]
    public void Consistency_WhenSqliteIsLocked_MutationsFailAndKeepJsonAndMemoryUnchanged()
    {
        var project = TopologyProject.Create(_tempRoot, "SQLite占用一致性");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJson = File.ReadAllText(project.PositionsFilePath);

        using (var locker = OpenRawConnection(project.DatabaseFilePath))
        {
            locker.Execute("BEGIN EXCLUSIVE;");
            try
            {
                Assert.Throws<SqliteException>(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02"));
                Assert.Throws<SqliteException>(() => project.RenameNode(cabinet1.Id, "柜体01-改名"));
                Assert.Throws<SqliteException>(() => project.RemoveNode(cabinet1.Id));
            }
            finally
            {
                locker.Execute("ROLLBACK;");
            }
        }

        Assert.Equal(2, project.NodeCount);
        Assert.Equal("柜体01", project.GetNode(cabinet1.Id).Name);
        Assert.Equal(originalJson, File.ReadAllText(project.PositionsFilePath));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal("柜体01", reopened.GetNode(cabinet1.Id).Name);
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bak"));
    }

    [Fact]
    public void Consistency_WhenSqliteCommitFailsAfterJsonReplace_BackupJsonIsRestoredAndMemoryUnchanged()
    {
        var project = TopologyProject.Create(_tempRoot, "事务提交失败恢复");
        var cabinet1 = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var originalJson = File.ReadAllText(project.PositionsFilePath);

        // 通过 SQLite 原生 DEFERRABLE INITIALLY DEFERRED 外键，真实触发“JSON 已替换但 SQLite Commit 失败”路径。
        using (var setupConn = OpenRawConnection(project.DatabaseFilePath))
        {
            setupConn.Execute("""
                CREATE TABLE _TestParent (Id INTEGER PRIMARY KEY);
                CREATE TABLE _TestChild (
                    ParentId INTEGER NOT NULL,
                    FOREIGN KEY (ParentId) REFERENCES _TestParent(Id) DEFERRABLE INITIALLY DEFERRED
                );
                CREATE TRIGGER _TestFailOnCommit
                AFTER INSERT ON TopologyNodes
                BEGIN
                    INSERT INTO _TestChild (ParentId) VALUES (999999);
                END;
                """);
        }

        try
        {
            Assert.Throws<SqliteException>(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体02"));
        }
        finally
        {
            using var cleanupConn = OpenRawConnection(project.DatabaseFilePath);
            cleanupConn.Execute("""
                DROP TRIGGER IF EXISTS _TestFailOnCommit;
                DROP TABLE IF EXISTS _TestChild;
                DROP TABLE IF EXISTS _TestParent;
                """);
        }

        // JSON 必须由备份自动恢复为原始一致状态，SQLite 与内存均保持原状
        Assert.Equal(2, project.NodeCount);
        Assert.Equal(originalJson, File.ReadAllText(project.PositionsFilePath));

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(2, reopened.NodeCount);
        Assert.Equal(1, reopened.GetPosition(cabinet1.Id));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.bak"));
    }

    [Fact]
    public void LegacyProject_OpeningAndSavingKeepsOriginalFormatAndFullHierarchy()
    {
        var original = TopologyProject.Create(_tempRoot, "旧项目", new RegularTopologyPlan(1, 1, 1, 1, 2));
        using (var setup = OpenRawConnection(original.DatabaseFilePath))
            setup.Execute("DROP TABLE ProjectTopology; PRAGMA user_version = 0;");
        var originalJson = File.ReadAllBytes(original.PositionsFilePath);
        var originalDatabase = File.ReadAllBytes(original.DatabaseFilePath);
        var project = TopologyProject.Open(original.DatabaseFilePath);
        Assert.Equal(originalDatabase, File.ReadAllBytes(project.DatabaseFilePath));
        Assert.Equal(originalJson, File.ReadAllBytes(project.PositionsFilePath));
        Assert.Equal(TopologyProfile.Full, project.Profile);
        var editor = new TopologyEditor(project);
        var cabinet = Assert.Single(editor.GetChildren(editor.Root.Id));
        editor.SetChildCount(cabinet.Id, 2);
        editor.Save();
        project.Reload();
        Assert.All(project.GetChildren(cabinet.Id), n => Assert.Equal(NodeType.Layer, n.Type));
        Assert.All(original.Positions, entry => Assert.Equal(entry.Value, project.GetPosition(entry.Key)));
        using var check = OpenRawConnection(project.DatabaseFilePath);
        Assert.Equal(0, check.ExecuteScalar<int>("PRAGMA user_version;"));
        Assert.Equal(0, check.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name='ProjectTopology';"));
    }

    [Theory]
    [InlineData("DROP TABLE ProjectTopology;")]
    [InlineData("DELETE FROM ProjectTopology;")]
    [InlineData("PRAGMA foreign_keys=OFF; INSERT INTO ProjectTopology VALUES ('invalid',1,1,1);")]
    [InlineData("PRAGMA ignore_check_constraints=ON; UPDATE ProjectTopology SET EnableFixture=2;")]
    [InlineData("PRAGMA foreign_keys=OFF; UPDATE ProjectTopology SET ProjectId='invalid';")]
    [InlineData("ALTER TABLE ProjectTopology RENAME COLUMN EnableLayer TO UnknownColumn;")]
    [InlineData("PRAGMA user_version=0;")]
    [InlineData("PRAGMA user_version=999;")]
    public void NewFormat_InvalidProfileIsRejectedEvenWhenTreeIsEmpty(string change)
    {
        var project = TopologyProject.Create(_tempRoot, "配置损坏");
        using (var setup = OpenRawConnection(project.DatabaseFilePath))
            setup.Execute(change);
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(project.DatabaseFilePath));
        Assert.False(TopologyProject.TryOpen(project.DatabaseFilePath, out var opened, out var reason));
        Assert.Null(opened);
        Assert.Contains("拓扑", reason);
        Assert.Throws<InvalidDataException>(project.Reload);
        Assert.Equal(TopologyProfile.Full, project.Profile);
    }

    [Fact]
    public void EmptyProject_ManualEditsUsePersistedProfileAndConflictingStructureIsRejected()
    {
        var profile = new TopologyProfile(false, false, false);
        var empty = TopologyProject.CreateEmpty(_tempRoot, "空项目", profile);
        var project = TopologyProject.Open(empty.DatabaseFilePath);
        Assert.Equal(profile, project.Profile);
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体");
        Assert.Throws<InvalidOperationException>(() => project.AddNode(cabinet.Id, NodeType.Layer, "层"));
        project.AddNode(cabinet.Id, NodeType.ProductPosition, "产品位");
        using (var connection = OpenRawConnection(project.DatabaseFilePath))
            connection.Execute("UPDATE ProjectTopology SET EnableLayer=1;");
        Assert.Throws<InvalidDataException>(() => TopologyProject.Open(project.DatabaseFilePath));
        Assert.Throws<InvalidDataException>(project.Reload);
        Assert.Equal(profile, project.Profile);
        Assert.Equal(3, project.NodeCount);
    }

    [Fact]
    public void ExternalProfileChange_RejectsStaleWritesAndInvalidatesOldSnapshotsAfterReload()
    {
        var project = TopologyProject.Create(_tempRoot, "配置冲突");
        var snapshot = project.SnapshotTree();
        var originalJson = File.ReadAllBytes(project.PositionsFilePath);
        using (var connection = OpenRawConnection(project.DatabaseFilePath))
            connection.Execute("UPDATE ProjectTopology SET EnableLayer=0, EnableFixture=0;");

        Assert.Throws<InvalidOperationException>(() => project.AddNode(project.Root.Id, NodeType.Cabinet, "柜"));
        Assert.Throws<InvalidOperationException>(() => project.Save(snapshot));
        Assert.Equal(originalJson, File.ReadAllBytes(project.PositionsFilePath));
        project.Reload();
        Assert.Equal(new TopologyProfile(false, true, false), project.Profile);
        Assert.Throws<InvalidOperationException>(() => project.Save(snapshot));
    }

    [Fact]
    public void ProjectFileTransaction_WhenCommitStateThrows_StillReleasesJsonCommitGuard()
    {
        var project = TopologyProject.Create(_tempRoot, "提交后回调异常清理");
        var state = new ProjectState(project.SnapshotTree(), project.GetBarcodeDefaults(),
            project.GetControlGroups(), project.GetTemperatureZones(), project.GetChannels(),
            project.GetBuses(), project.GetDevices(), project.GetPoints(), project.GetChannelBindings(), 1);

        Assert.Throws<InvalidOperationException>(() => ProjectFileTransaction.ExecuteWrite<int>(
            project.DatabaseFilePath,
            project.PositionsFilePath,
            () => state,
            _ => throw new InvalidOperationException("模拟内存提交失败"),
            updateJson: false,
            preCheck: null,
            prepareChange: (tree, _) => (tree.Clone(), 0, (_, _) => { })));

        // JsonCommitGuard 必须已在 finally 中释放，立即可独占写 positions 文件。
        using var check = new FileStream(project.PositionsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(check.CanWrite);
    }

    private static SqliteConnection OpenRawConnection(string databaseFilePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        return connection;
    }
}
