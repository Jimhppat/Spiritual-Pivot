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
