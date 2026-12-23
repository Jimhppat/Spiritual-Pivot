using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BarcodeCountTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.BarcodeTests",
        Guid.NewGuid().ToString("N"));

    public BarcodeCountTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    public void SetBarcodeCount_InRange_IsApplied(int count)
    {
        var tree = TopologyTree.CreateProject("项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");

        tree.SetBarcodeCount(cabinet.Id, count);

        Assert.Equal(count, tree.GetNode(cabinet.Id).BarcodeCount);
        tree.Validate();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65)]
    public void SetBarcodeCount_OutOfRange_Throws(int count)
    {
        var tree = TopologyTree.CreateProject("项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");

        Assert.Throws<ArgumentOutOfRangeException>(() => tree.SetBarcodeCount(cabinet.Id, count));
        Assert.Equal(0, tree.GetNode(cabinet.Id).BarcodeCount);
    }

    [Fact]
    public void SetBarcodeCount_OnProject_Throws()
    {
        var tree = TopologyTree.CreateProject("项目");

        Assert.Throws<ArgumentException>(() => tree.SetBarcodeCount(tree.Root.Id, 1));
        Assert.Throws<ArgumentException>(() =>
            new TopologyNode(Guid.CreateVersion7(), "根", NodeType.Project, null, barcodeCount: 1));
    }

    [Fact]
    public void BarcodeCount_IsPerNode_AndSurvivesClone()
    {
        var tree = TopologyTree.CreateProject("项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var a = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var b = tree.AddNode(cabinet.Id, NodeType.Layer, "层02");

        tree.SetBarcodeCount(a.Id, 3);
        tree.SetBarcodeCount(b.Id, 64);
        var clone = tree.Clone();

        Assert.Equal(3, clone.GetNode(a.Id).BarcodeCount);
        Assert.Equal(64, clone.GetNode(b.Id).BarcodeCount);
        Assert.Equal(0, clone.GetNode(cabinet.Id).BarcodeCount);
    }

    [Fact]
    public void Editor_SetBarcodeCount_SavesAndReopens()
    {
        var project = TopologyProject.Create(_tempRoot, "条码项目");
        var editor = new TopologyEditor(project);
        editor.SetChildCount(project.Root.Id, 2);
        var cabinets = editor.GetChildren(project.Root.Id);
        editor.SetBarcodeCount(cabinets[0].Id, 5);
        editor.SetBarcodeCount(cabinets[1].Id, 64);
        Assert.True(editor.HasChanges);
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(5, reopened.GetNode(cabinets[0].Id).BarcodeCount);
        Assert.Equal(64, reopened.GetNode(cabinets[1].Id).BarcodeCount);
    }

    [Fact]
    public void Editor_SetSameBarcodeCount_DoesNotMarkChanges()
    {
        var project = TopologyProject.Create(_tempRoot, "条码项目");
        project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");
        var editor = new TopologyEditor(project);

        editor.SetBarcodeCount(editor.GetChildren(project.Root.Id)[0].Id, 0);

        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void Editor_BatchBarcodeCount_SetsAllTargetsAndPersistsTogether()
    {
        var project = TopologyProject.Create(_tempRoot, "批量条码项目");
        var editor = new TopologyEditor(project);
        editor.SetChildCount(editor.Root.Id, 3);
        var cabinets = editor.GetChildren(editor.Root.Id);

        var changed = editor.SetBarcodeCount(cabinets.Select(static node => node.Id), 4);

        Assert.Equal(3, changed);
        Assert.All(cabinets, node => Assert.Equal(4, editor.GetNode(node.Id).BarcodeCount));
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.All(cabinets, node => Assert.Equal(4, reopened.GetNode(node.Id).BarcodeCount));
    }

    [Fact]
    public void Editor_BatchBarcodeCount_ValidatesAllTargetsBeforeMutating()
    {
        var project = TopologyProject.Create(_tempRoot, "批量条码校验");
        var editor = new TopologyEditor(project);
        editor.SetChildCount(editor.Root.Id, 2);
        editor.Save();
        editor = new TopologyEditor(project);
        var cabinets = editor.GetChildren(editor.Root.Id);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            editor.SetBarcodeCount(cabinets.Select(static node => node.Id), 65));
        Assert.All(cabinets, node => Assert.Equal(0, editor.GetNode(node.Id).BarcodeCount));
        Assert.False(editor.HasChanges);

        Assert.Throws<ArgumentException>(() =>
            editor.SetBarcodeCount([editor.Root.Id, cabinets[0].Id], 2));
        Assert.Equal(0, editor.GetNode(cabinets[0].Id).BarcodeCount);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public void BarcodeDefaults_Persist_AndApplyToNewNodesWithoutOverwritingExistingNodes()
    {
        var project = TopologyProject.Create(_tempRoot, "条码默认项目");
        var editor = new TopologyEditor(project);
        var defaults = new BarcodeDefaultProfile(1, 2, 3, 4, 5);
        editor.SetBarcodeDefaults(defaults);
        editor.SetChildCount(editor.Root.Id, 2);
        var cabinets = editor.GetChildren(editor.Root.Id);
        editor.SetBarcodeCount(cabinets[0].Id, 9);
        editor.SetChildCount(cabinets[0].Id, 1);
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(defaults, reopened.GetBarcodeDefaults());
        Assert.Equal(9, reopened.GetNode(cabinets[0].Id).BarcodeCount);
        Assert.Equal(1, reopened.GetNode(cabinets[1].Id).BarcodeCount);
        Assert.Equal(2, Assert.Single(reopened.GetChildren(cabinets[0].Id)).BarcodeCount);
    }

    [Fact]
    public void BarcodeDefaults_MissingSettingsTableUsesZero_AndIsRecreatedOnSave()
    {
        var project = TopologyProject.Create(_tempRoot, "旧条码项目");
        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            connection.Execute("DROP TABLE ProjectSettings;");
        }

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(BarcodeDefaultProfile.Empty, reopened.GetBarcodeDefaults());

        var editor = new TopologyEditor(reopened);
        editor.SetBarcodeDefaults(new BarcodeDefaultProfile(1, 0, 0, 0, 0));
        editor.Save();

        Assert.Equal(1, TopologyProject.Open(project.DatabaseFilePath).GetBarcodeDefaults().CabinetCount);
    }

    [Fact]
    public void Save_WhenBarcodeCountChangedExternally_IsRejectedAsStale()
    {
        var project = TopologyProject.Create(_tempRoot, "条码项目");
        var cabinet = project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");

        using (var connection = OpenRawConnection(project.DatabaseFilePath))
        {
            connection.Execute(
                "UPDATE TopologyNodes SET BarcodeCount = 7 WHERE Id = @Id;",
                new { Id = cabinet.Id.ToString("D") });
        }

        Assert.Throws<InvalidOperationException>(() => project.RenameNode(cabinet.Id, "柜体A"));
    }

    [Theory]
    [InlineData("UPDATE TopologyNodes SET BarcodeCount = 65 WHERE Type = 2;")]
    [InlineData("UPDATE TopologyNodes SET BarcodeCount = 1 WHERE Type = 1;")]
    public void Database_CheckConstraints_RejectIllegalBarcodeCount(string sql)
    {
        var project = TopologyProject.Create(_tempRoot, "条码项目");
        project.AddNode(project.Root.Id, NodeType.Cabinet, "柜体01");

        using var connection = OpenRawConnection(project.DatabaseFilePath);
        Assert.Throws<SqliteException>(() => connection.Execute(sql));
    }

    private static SqliteConnection OpenRawConnection(string databaseFilePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        return connection;
    }
}
