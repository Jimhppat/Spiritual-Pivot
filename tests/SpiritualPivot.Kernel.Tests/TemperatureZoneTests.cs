using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Scanning;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>温区与控制组共用分组规则，这里只测两者的独立性。</summary>
public sealed class TemperatureZoneTests : IDisposable
{
    private const NodeGroupKind Zone = NodeGroupKind.TemperatureZone;
    private const NodeGroupKind Control = NodeGroupKind.Control;

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "SpiritualPivot.TemperatureZoneTests", Guid.NewGuid().ToString("N"));

    public TemperatureZoneTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void SameNode_CanBelongToControlGroupAndZone()
    {
        var (_, editor, cabinets) = CreateProject("互不影响");
        var layer = editor.GetChildren(cabinets[0].Id)[0];
        var group = editor.CreateGroup(Control);
        var zone = editor.CreateGroup(Zone);
        Assert.Equal("温区01", zone.Name);
        editor.AddToGroup(Control, group.Id, [cabinets[0].Id]);

        // 控制组按柜体打包，温区仍可以只取其中一层。
        Assert.Equal(1, editor.AddToGroup(Zone, zone.Id, [layer.Id]));
        Assert.Equal(group.Id, editor.FindGroup(Control, layer.Id)?.Id);
        Assert.Equal(zone.Id, editor.FindGroup(Zone, layer.Id)?.Id);
        Assert.Null(editor.FindGroup(Zone, cabinets[0].Id));

        editor.DeleteGroup(Control, group.Id);
        Assert.Equal(layer.Id, Assert.Single(Assert.Single(editor.GetGroups(Zone)).MemberIds));
    }

    [Fact]
    public void Node_BelongsToAtMostOneZone()
    {
        var (_, editor, cabinets) = CreateProject("温区互斥");
        var first = editor.CreateGroup(Zone);
        var second = editor.CreateGroup(Zone);
        editor.AddToGroup(Zone, first.Id, [cabinets[0].Id]);
        var layer = editor.GetChildren(cabinets[0].Id)[0];

        var error = Assert.Throws<InvalidOperationException>(() => editor.AddToGroup(Zone, second.Id, [layer.Id]));
        Assert.Contains("温区01", error.Message);

        editor.AddToGroup(Zone, second.Id, [cabinets[0].Id]);
        Assert.Equal(second.Id, editor.FindGroup(Zone, layer.Id)?.Id);
        Assert.Throws<InvalidOperationException>(() => editor.RenameGroup(Zone, second.Id, "温区01"));
    }

    [Fact]
    public void Zones_SaveAndReopen_SurviveOtherWrites()
    {
        var (project, editor, cabinets) = CreateProject("温区保存");
        var zone = editor.CreateGroup(Zone, "高温区");
        editor.AddToGroup(Zone, zone.Id, [cabinets[0].Id, cabinets[1].Id]);
        var expected = editor.GetGroups(Zone);
        editor.Save();
        Assert.Equal(expected, Reopen(project).GetTemperatureZones());
        Assert.Empty(Reopen(project).GetControlGroups());

        // 不带温区的保存会重写节点表，温区成员不能随之丢失。
        project.Save(project.SnapshotTree());
        Assert.Equal(expected, Reopen(project).GetTemperatureZones());
        project.Save(project.SnapshotTree(), project.GetBarcodeDefaults(), [], []);
        Assert.Equal(expected, Reopen(project).GetTemperatureZones());
    }

    [Fact]
    public void RemovingNodes_PrunesZoneMembersButKeepsZone()
    {
        var (project, editor, cabinets) = CreateProject("温区删节点");
        var zone = editor.CreateGroup(Zone);
        editor.AddToGroup(Zone, zone.Id, [cabinets[0].Id, cabinets[1].Id]);
        editor.Save();

        var next = new TopologyEditor(project);
        next.SetChildCount(next.Root.Id, 1);
        Assert.Equal(cabinets[0].Id, Assert.Single(Assert.Single(next.GetGroups(Zone)).MemberIds));
        next.Save();

        project.RemoveNode(cabinets[0].Id);
        Assert.Empty(Assert.Single(project.GetTemperatureZones()).MemberIds);
        Assert.Empty(Assert.Single(Reopen(project).GetTemperatureZones()).MemberIds);
    }

    [Fact]
    public void OldProjectWithoutZoneTables_KeepsControlGroups_AndSaveCreatesTables()
    {
        var (project, editor, cabinets) = CreateProject("旧项目");
        var group = editor.CreateGroup(Control);
        editor.AddToGroup(Control, group.Id, [cabinets[0].Id]);
        editor.Save();
        Execute(project, "DROP TABLE TemperatureZoneMembers; DROP TABLE TemperatureZones;");

        var reopened = Reopen(project);
        Assert.Empty(reopened.GetTemperatureZones());
        var next = new TopologyEditor(reopened);
        var zone = next.CreateGroup(Zone);
        next.AddToGroup(Zone, zone.Id, [cabinets[0].Id]);
        next.Save();

        var saved = Reopen(project);
        Assert.Equal(next.GetGroups(Zone), saved.GetTemperatureZones());
        Assert.Equal(next.GetGroups(Control), saved.GetControlGroups());
        Assert.Equal(cabinets[0].Id, Assert.Single(Assert.Single(saved.GetControlGroups()).MemberIds));
    }

    [Fact]
    public void Write_WhenZonesChangedExternally_IsRejectedAsStale()
    {
        var (project, editor, cabinets) = CreateProject("外部修改");
        editor.CreateGroup(Zone);
        editor.Save();
        Execute(project, "UPDATE TemperatureZones SET Name = '外部温区';");

        var error = Assert.Throws<InvalidOperationException>(() => project.RenameNode(cabinets[0].Id, "柜体A"));
        Assert.Contains("温区", error.Message);
    }

    [Fact]
    public void Zone_IsRejectedWhereControlGroupIsExpected()
    {
        var (project, _, cabinets) = CreateProject("用途不同");
        var zone = new NodeGroup(Zone, Guid.CreateVersion7(), "温区01", [cabinets[0].Id]);

        Assert.Throws<InvalidOperationException>(() => ScanSession.CreateForControlGroup(project.SnapshotTree(), zone));
        Assert.Throws<InvalidOperationException>(() =>
            project.Save(project.SnapshotTree(), project.GetBarcodeDefaults(), [zone]));
    }

    private static TopologyProject Reopen(TopologyProject project) => TopologyProject.Open(project.DatabaseFilePath);

    private static void Execute(TopologyProject project, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={project.DatabaseFilePath};Pooling=False");
        connection.Open();
        connection.Execute(sql);
    }

    // 两个柜体，每个柜体两层。
    private (TopologyProject Project, TopologyEditor Editor, IReadOnlyList<TopologyNode> Cabinets) CreateProject(string name)
    {
        var project = TopologyProject.Create(_tempRoot, name);
        var setup = new TopologyEditor(project);
        setup.SetChildCount(setup.Root.Id, 2);
        foreach (var cabinet in setup.GetChildren(setup.Root.Id)) setup.SetChildCount(cabinet.Id, 2);
        setup.Save();

        var editor = new TopologyEditor(project);
        return (project, editor, editor.GetChildren(editor.Root.Id));
    }
}
