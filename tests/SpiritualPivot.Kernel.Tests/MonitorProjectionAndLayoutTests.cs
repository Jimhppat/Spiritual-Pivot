using SpiritualPivot.Application.Monitoring;
using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class MonitorProjectionAndLayoutTests
{
    [Fact]
    public void Build_FlattensSlotsAndFixturesInAscendingPhysicalOrder()
    {
        var tree = TopologyTree.CreateProject("测试项目");
        var cab1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "01号柜");
        var cab2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "02号柜");

        // 删除后重新添加以制造插入顺序与物理编号顺序不一致的场景
        tree.RemoveNode(cab1.Id);
        var cab1Readded = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "01号柜");
        Assert.Equal(1, tree.GetPosition(cab1Readded.Id));
        Assert.Equal(2, tree.GetPosition(cab2.Id));

        var layer1 = tree.AddNode(cab1Readded.Id, NodeType.Layer, "层01");
        var layer2 = tree.AddNode(cab1Readded.Id, NodeType.Layer, "层02");

        var slot1 = tree.AddNode(layer1.Id, NodeType.Slot, "槽位01");
        var slot2 = tree.AddNode(layer1.Id, NodeType.Slot, "槽位02");
        tree.RemoveNode(slot1.Id);
        var slot1Readded = tree.AddNode(layer1.Id, NodeType.Slot, "槽位01");

        var fixA = tree.AddNode(slot1Readded.Id, NodeType.Fixture, "治具A");
        var pA1 = tree.AddNode(fixA.Id, NodeType.ProductPosition, "产品位01");
        var pA2 = tree.AddNode(fixA.Id, NodeType.ProductPosition, "产品位02");

        var fixB = tree.AddNode(slot2.Id, NodeType.Fixture, "治具B");
        var pB1 = tree.AddNode(fixB.Id, NodeType.ProductPosition, "产品位01");

        var projection = MonitorProjection.Build(tree);

        Assert.Equal("测试项目", projection.ProjectName);
        Assert.Equal(2, projection.Cabinets.Count);
        Assert.Equal(cab1Readded.Id, projection.Cabinets[0].CabinetId);
        Assert.Equal(cab2.Id, projection.Cabinets[1].CabinetId);

        var projCab1 = projection.Cabinets[0];
        Assert.Equal(2, projCab1.Layers.Count);
        Assert.Equal(layer1.Id, projCab1.Layers[0].LayerId);
        Assert.Equal(1, projCab1.Layers[0].Position);
        Assert.Equal(3, projCab1.Layers[0].Products.Count);
        Assert.Equal([pA1.Id, pA2.Id, pB1.Id], projCab1.Layers[0].Products.Select(static p => p.NodeId).ToArray());

        // 空层应保留层本身，且产品列表为空，不生成占位项
        Assert.Equal(layer2.Id, projCab1.Layers[1].LayerId);
        Assert.Empty(projCab1.Layers[1].Products);
    }

    [Fact]
    public void Calculate_At1920x1080_AdaptsAllFourCabinetDensitiesWithoutScroll()
    {
        const double availW = 1860;
        const double availH = 850;

        var cab1 = MonitorLayoutCalculator.Calculate([8, 8, 8], availW, availH);
        Assert.Equal(8, cab1.Columns);
        Assert.True(cab1.FitsWithoutScroll);
        Assert.False(cab1.IsDense);

        var cab2 = MonitorLayoutCalculator.Calculate([6, 10, 8, 4, 12], availW, availH);
        Assert.Equal(12, cab2.Columns);
        Assert.True(cab2.FitsWithoutScroll);
        Assert.False(cab2.IsDense);

        var cab3 = MonitorLayoutCalculator.Calculate([16, 16, 16, 16, 16, 16], availW, availH);
        Assert.Equal(16, cab3.Columns);
        Assert.True(cab3.FitsWithoutScroll);
        Assert.False(cab3.IsDense);

        var cab4 = MonitorLayoutCalculator.Calculate([64, 64, 64, 64, 64, 64], availW, availH);
        Assert.Equal(32, cab4.Columns);
        Assert.True(cab4.FitsWithoutScroll);
        Assert.True(cab4.IsDense);
        Assert.True(cab4.CellWidth >= MonitorLayoutCalculator.MinCellWidth);
        Assert.True(cab4.CellHeight >= MonitorLayoutCalculator.MinCellHeight);
    }

    [Fact]
    public void Calculate_At1280x720_PreservesLegibleMinimumAndScrollsHighDensity()
    {
        const double availW = 1220;
        const double availH = 490;

        var cab4 = MonitorLayoutCalculator.Calculate([64, 64, 64, 64, 64, 64], availW, availH);
        Assert.False(cab4.FitsWithoutScroll);
        Assert.True(cab4.IsDense);
        Assert.Equal(16, cab4.Columns);
        Assert.True(cab4.CellWidth >= MonitorLayoutCalculator.MinCellWidth);
        Assert.True(cab4.CellHeight >= MonitorLayoutCalculator.MinCellHeight);
    }

    [Fact]
    public void Calculate_HandlesEmptyLayersAndZeroProductsGracefully()
    {
        var empty = MonitorLayoutCalculator.Calculate(Array.Empty<int>(), 1200, 700);
        Assert.True(empty.Columns >= 1);
        Assert.True(empty.CellWidth >= MonitorLayoutCalculator.MinCellWidth);

        var zeroProducts = MonitorLayoutCalculator.Calculate([0, 0, 0], 1200, 700);
        Assert.True(zeroProducts.Columns >= 1);
        Assert.True(zeroProducts.CellHeight >= MonitorLayoutCalculator.MinCellHeight);
    }
}
