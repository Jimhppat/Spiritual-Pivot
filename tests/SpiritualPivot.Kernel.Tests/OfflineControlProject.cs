using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>六路独立电源，只有临时项目和虚拟通道。</summary>
internal sealed class OfflineControlProject : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SpiritualPivot.Control.");
    public TopologyProject Project { get; }
    public Guid Plc { get; }
    public Guid Cabinet { get; }
    public Guid[] Layers { get; }
    public Guid[] Channels { get; }
    public Guid Group { get; }
    public string Workbook => Path.Combine(_root.FullName, "表格.xlsx");

    public OfflineControlProject(bool power = true)
    {
        Project = TopologyProject.Create(_root.FullName, "离线分配");
        var editor = new TopologyEditor(Project);
        editor.SetChildCount(editor.Root.Id, 1);
        Cabinet = editor.GetChildren(editor.Root.Id).Single().Id;
        editor.SetChildCount(Cabinet, 6);
        Layers = [.. editor.GetChildren(Cabinet).Select(layer => layer.Id)];
        Channels = [.. Layers.Select(id => editor.CreateChannel(id).Id)];
        var bus = editor.CreateBus("测试", new TcpClientEndpoint("127.0.0.1", 502));
        Plc = editor.CreateDevices(bus.Id, TestDevices.Smart, "PLC", 1)[0].Id;
        Group = editor.CreateGroup(NodeGroupKind.Control, "A").Id;
        editor.AddToGroup(NodeGroupKind.Control, Group, Layers[..3]);
        if (power)
            editor.ReplacePoints(Plc, [.. Layers.Select((id, index) =>
                Switch(102 + index * 2).Bind(new(PointOwnerKind.Physical, id), PointRole.TestPower))]);
        editor.Save();
    }

    public PlcPoint Switch(int number) => new(Plc, "VW", number, $"开关{number}", PointType.Int16, true, "",
        Presets: "OFF:2=关闭;ON:7=开启", Step: 2, Function: PointFunction.StartStop);

    public TopologyProject Reopen() => TopologyProject.Open(Project.DatabaseFilePath);

    public SqliteConnection Connect()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Project.DatabaseFilePath, Pooling = false }.ConnectionString);
        db.Open();
        return db;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _root.Delete(recursive: true);
    }
}
