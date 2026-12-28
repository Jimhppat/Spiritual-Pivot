using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class TopologyTreeTests
{
    [Fact]
    public void GetCabinet_ReturnsTopAncestorBelowRoot_AndRejectsRoot()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var first = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var second = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");
        var layer = tree.AddNode(second.Id, NodeType.Layer, "层01");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");

        Assert.Equal(first.Id, tree.GetCabinet(first.Id).Id);
        Assert.Equal(second.Id, tree.GetCabinet(layer.Id).Id);
        Assert.Equal(second.Id, tree.GetCabinet(slot.Id).Id);
        Assert.Throws<InvalidOperationException>(() => tree.GetCabinet(tree.Root.Id));
        Assert.Throws<KeyNotFoundException>(() => tree.GetCabinet(Guid.CreateVersion7()));
    }

    [Fact]
    public void CreateProject_TrimsName_GeneratesUuidV7_AndContainsOnlyRoot()
    {
        var tree = TopologyTree.CreateProject("  老化测试项目A  ");

        Assert.Equal(1, tree.NodeCount);
        Assert.Equal("老化测试项目A", tree.Root.Name);
        Assert.Equal(NodeType.Project, tree.Root.Type);
        Assert.Null(tree.Root.ParentId);
        Assert.NotEqual(Guid.Empty, tree.Root.Id);
        Assert.Equal(7, tree.Root.Id.Version);
        Assert.Empty(tree.Positions);
        Assert.Empty(tree.GetChildren(tree.Root.Id));
        Assert.False(tree.TryGetPosition(tree.Root.Id, out _));
        Assert.Throws<InvalidOperationException>(() => tree.GetPosition(tree.Root.Id));
        tree.Validate();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void CreateProject_RejectsEmptyOrWhitespaceName(string? invalidName)
    {
        Assert.Throws<ArgumentException>(() => TopologyTree.CreateProject(invalidName!));
    }

    [Fact]
    public void AddNode_CreatesCompleteSixLevelHierarchy()
    {
        var tree = TopologyTree.CreateProject("项目A");

        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, " 柜体01 ");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "第一层");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具01");
        var productPosition = tree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位01");

        Assert.Equal(6, tree.NodeCount);
        Assert.Equal(5, tree.Positions.Count);
        Assert.Equal("柜体01", cabinet.Name);
        Assert.All(tree.Nodes, node => Assert.Equal(7, node.Id.Version));

        Assert.Equal(tree.Root.Id, cabinet.ParentId);
        Assert.Equal(cabinet.Id, layer.ParentId);
        Assert.Equal(layer.Id, slot.ParentId);
        Assert.Equal(slot.Id, fixture.ParentId);
        Assert.Equal(fixture.Id, productPosition.ParentId);

        Assert.Same(productPosition, tree.GetNode(productPosition.Id));
        Assert.True(tree.TryGetNode(fixture.Id, out var foundFixture));
        Assert.Same(fixture, foundFixture);
        Assert.Single(tree.GetChildren(fixture.Id), productPosition);
        Assert.Empty(tree.GetChildren(productPosition.Id));
        tree.Validate();
    }

    [Fact]
    public void AddNode_RejectsSecondProjectRoot()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");

        Assert.Throws<InvalidOperationException>(() => tree.AddNode(tree.Root.Id, NodeType.Project, "项目B"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(cabinet.Id, NodeType.Project, "项目B"));
    }

    [Theory]
    [InlineData(NodeType.Layer)]
    [InlineData(NodeType.Slot)]
    [InlineData(NodeType.Fixture)]
    [InlineData(NodeType.ProductPosition)]
    public void AddNode_UnderProject_RejectsCrossLevelTypes(NodeType disallowedType)
    {
        var tree = TopologyTree.CreateProject("项目A");

        Assert.Throws<InvalidOperationException>(() => tree.AddNode(tree.Root.Id, disallowedType, "非法子节点"));
    }

    [Fact]
    public void AddNode_RejectsSameLevelAndCrossLevelRelationships()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "第一层");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具01");

        Assert.Throws<InvalidOperationException>(() => tree.AddNode(cabinet.Id, NodeType.Cabinet, "同层柜体"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(cabinet.Id, NodeType.Slot, "跨层槽位"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(layer.Id, NodeType.Layer, "同层"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(layer.Id, NodeType.Fixture, "跨层治具"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(slot.Id, NodeType.ProductPosition, "跨层产品位"));
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(fixture.Id, NodeType.Slot, "逆向挂载"));
    }

    [Theory]
    [InlineData(NodeType.Project)]
    [InlineData(NodeType.Cabinet)]
    [InlineData(NodeType.Layer)]
    [InlineData(NodeType.Slot)]
    [InlineData(NodeType.Fixture)]
    [InlineData(NodeType.ProductPosition)]
    public void AddNode_UnderProductPosition_AlwaysRejected(NodeType childType)
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "第一层");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具01");
        var productPosition = tree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位01");

        Assert.Throws<InvalidOperationException>(() => tree.AddNode(productPosition.Id, childType, "非法节点"));
    }

    [Fact]
    public void AddNode_RejectsNonExistentParent()
    {
        var tree = TopologyTree.CreateProject("项目A");

        Assert.Throws<KeyNotFoundException>(() => tree.AddNode(Guid.CreateVersion7(), NodeType.Cabinet, "柜体01"));
        Assert.Throws<KeyNotFoundException>(() => tree.AddNode(Guid.Empty, NodeType.Cabinet, "柜体01"));
    }

    [Theory]
    [InlineData((NodeType)0)]
    [InlineData((NodeType)11)]
    [InlineData((NodeType)(-1))]
    public void AddNode_RejectsUndefinedNodeType(NodeType invalidType)
    {
        var tree = TopologyTree.CreateProject("项目A");

        Assert.Throws<ArgumentOutOfRangeException>(() => tree.AddNode(tree.Root.Id, invalidType, "非法类型"));
    }

    [Fact]
    public void TopologyNode_RejectsInvalidInvariants()
    {
        var validId = Guid.CreateVersion7();
        var parentId = Guid.CreateVersion7();

        Assert.Throws<ArgumentException>(() => new TopologyNode(Guid.Empty, "根", NodeType.Project, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TopologyNode(validId, "非法", (NodeType)99, parentId));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validId, "   ", NodeType.Project, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validId, "根", NodeType.Project, parentId));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validId, "柜体", NodeType.Cabinet, null));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validId, "柜体", NodeType.Cabinet, Guid.Empty));
        Assert.Throws<ArgumentException>(() => new TopologyNode(validId, "自引用", NodeType.Cabinet, validId));
    }

    [Fact]
    public void Restore_RejectsDuplicateIds_MultipleRoots_MissingRoot_OrphanParent_AndInvalidPositions()
    {
        var rootId = Guid.CreateVersion7();
        var cabinetId = Guid.CreateVersion7();
        var root = new TopologyNode(rootId, "项目A", NodeType.Project, null);
        var cabinet = new TopologyNode(cabinetId, "柜体01", NodeType.Cabinet, rootId);

        // 重复节点 Id
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet, new TopologyNode(cabinetId, "柜体02", NodeType.Cabinet, rootId)],
                new Dictionary<Guid, int> { [cabinetId] = 1 }));

        // 多个根节点
        var root2 = new TopologyNode(Guid.CreateVersion7(), "项目B", NodeType.Project, null);
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore([root, root2], new Dictionary<Guid, int>()));

        // 缺少根节点
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore([cabinet], new Dictionary<Guid, int> { [cabinetId] = 1 }));

        // 不存在的父节点（孤立节点）
        var orphan = new TopologyNode(Guid.CreateVersion7(), "孤立层", NodeType.Layer, Guid.CreateVersion7());
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore([root, orphan], new Dictionary<Guid, int> { [orphan.Id] = 1 }));

        // 根节点配置物理编号
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet],
                new Dictionary<Guid, int> { [rootId] = 1, [cabinetId] = 1 }));

        // 缺失物理编号
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore([root, cabinet], new Dictionary<Guid, int>()));

        // 多余的物理编号映射
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet],
                new Dictionary<Guid, int> { [cabinetId] = 1, [Guid.CreateVersion7()] = 2 }));

        // 同父级重复物理编号
        var cabinet2 = new TopologyNode(Guid.CreateVersion7(), "柜体02", NodeType.Cabinet, rootId);
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet, cabinet2],
                new Dictionary<Guid, int> { [cabinetId] = 1, [cabinet2.Id] = 1 }));

        // 越界物理编号
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet],
                new Dictionary<Guid, int> { [cabinetId] = 0 }));
        Assert.Throws<InvalidOperationException>(() =>
            TopologyTree.Restore(
                [root, cabinet],
                new Dictionary<Guid, int> { [cabinetId] = TopologyTree.MaxPosition + 1 }));
    }

    [Fact]
    public void AddNode_AllowsDifferentChildCountsUnderDifferentParents_AndPartialBranches()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");
        var emptyCabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "空柜体03");

        var c1Layer1 = tree.AddNode(cabinet1.Id, NodeType.Layer, "第一层");
        var c1Layer2 = tree.AddNode(cabinet1.Id, NodeType.Layer, "第二层");
        var c1Layer3 = tree.AddNode(cabinet1.Id, NodeType.Layer, "第三层");
        var c2Layer1 = tree.AddNode(cabinet2.Id, NodeType.Layer, "第一层");
        var c2Layer2 = tree.AddNode(cabinet2.Id, NodeType.Layer, "第二层");

        AddSlots(tree, c1Layer1.Id, 128);
        AddSlots(tree, c1Layer2.Id, 64);
        AddSlots(tree, c1Layer3.Id, 32);
        AddSlots(tree, c2Layer1.Id, 16);
        AddSlots(tree, c2Layer2.Id, 8);

        Assert.Equal(128, tree.GetChildren(c1Layer1.Id).Count);
        Assert.Equal(64, tree.GetChildren(c1Layer2.Id).Count);
        Assert.Equal(32, tree.GetChildren(c1Layer3.Id).Count);
        Assert.Equal(16, tree.GetChildren(c2Layer1.Id).Count);
        Assert.Equal(8, tree.GetChildren(c2Layer2.Id).Count);
        Assert.Empty(tree.GetChildren(emptyCabinet.Id));
        Assert.Equal(1 + 3 + 5 + 128 + 64 + 32 + 16 + 8, tree.NodeCount);
        tree.Validate();
    }

    [Fact]
    public void AddNode_ChildCountBoundary_1st_127th_128thSucceed_129thFails_AndIndependentPerParent()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");

        var first = tree.AddNode(cabinet1.Id, NodeType.Layer, "层001");
        Assert.Equal(1, tree.GetPosition(first.Id));

        TopologyNode? layer127 = null;
        for (var i = 2; i <= 127; i++)
        {
            layer127 = tree.AddNode(cabinet1.Id, NodeType.Layer, $"层{i:D3}");
        }

        Assert.NotNull(layer127);
        Assert.Equal(127, tree.GetPosition(layer127.Id));

        var layer128 = tree.AddNode(cabinet1.Id, NodeType.Layer, "层128");
        Assert.Equal(128, tree.GetPosition(layer128.Id));
        Assert.Equal(TopologyTree.MaxChildrenPerNode, tree.GetChildren(cabinet1.Id).Count);

        // 第 129 个子节点必须拒绝
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(cabinet1.Id, NodeType.Layer, "层129"));
        Assert.Equal(TopologyTree.MaxChildrenPerNode, tree.GetChildren(cabinet1.Id).Count);

        // 其他父节点不受影响
        var otherParentChild = tree.AddNode(cabinet2.Id, NodeType.Layer, "层001");
        Assert.Equal(1, tree.GetPosition(otherParentChild.Id));

        // 删除一个子节点后可继续添加并复用编号
        tree.RemoveNode(layer127.Id);
        var replacement = tree.AddNode(cabinet1.Id, NodeType.Layer, "层127补位");
        Assert.Equal(127, tree.GetPosition(replacement.Id));
        Assert.Equal(TopologyTree.MaxChildrenPerNode, tree.GetChildren(cabinet1.Id).Count);
        tree.Validate();
    }

    [Fact]
    public void NamingRules_UniqueUnderSameParent_AllowedAcrossParents_CaseSensitiveOrdinal_AndRenamePreservesIdentity()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");

        var c1Layer1 = tree.AddNode(cabinet1.Id, NodeType.Layer, "第一层");
        var c1Layer2 = tree.AddNode(cabinet1.Id, NodeType.Layer, "第二层");
        var c2Layer1 = tree.AddNode(cabinet2.Id, NodeType.Layer, "第一层");

        // 同父级禁止重名（含首尾空白规范化后）
        Assert.Throws<InvalidOperationException>(() => tree.AddNode(cabinet1.Id, NodeType.Layer, "  第一层  "));

        // 区分大小写的 Ordinal 比较
        var upper = tree.AddNode(cabinet1.Id, NodeType.Layer, "LayerA");
        var lower = tree.AddNode(cabinet1.Id, NodeType.Layer, "layera");
        Assert.NotEqual(upper.Id, lower.Id);

        // 重命名保持 UUID 与物理编号不变
        var originalId = c1Layer2.Id;
        var originalPosition = tree.GetPosition(c1Layer2.Id);

        tree.RenameNode(c1Layer2.Id, "  第二层-新  ");
        Assert.Equal("第二层-新", c1Layer2.Name);
        Assert.Equal(originalId, c1Layer2.Id);
        Assert.Equal(originalPosition, tree.GetPosition(c1Layer2.Id));

        // 重命名为自身原名允许通过
        tree.RenameNode(c1Layer2.Id, "第二层-新");
        Assert.Equal("第二层-新", c1Layer2.Name);

        // 重命名为同父级兄弟已有名称拒绝
        Assert.Throws<InvalidOperationException>(() => tree.RenameNode(c1Layer2.Id, "第一层"));

        // 非法名称拒绝
        Assert.Throws<ArgumentException>(() => tree.RenameNode(c1Layer2.Id, ""));
        Assert.Throws<ArgumentException>(() => tree.RenameNode(c1Layer2.Id, "   "));

        // 项目根节点重命名不改变 Id
        var rootId = tree.Root.Id;
        tree.RenameNode(rootId, "  项目A-重命名  ");
        Assert.Equal(rootId, tree.Root.Id);
        Assert.Equal("项目A-重命名", tree.Root.Name);

        Assert.Equal("第一层", c1Layer1.Name);
        Assert.Equal("第一层", c2Layer1.Name);
        tree.Validate();
    }

    [Fact]
    public void RemoveNode_CascadesCorrectly_ProtectsOtherBranches_AndRejectsDeletingRoot()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");

        var c1Layer = tree.AddNode(cabinet1.Id, NodeType.Layer, "第一层");
        var c1Slot = tree.AddNode(c1Layer.Id, NodeType.Slot, "槽位01");
        var c1Fixture1 = tree.AddNode(c1Slot.Id, NodeType.Fixture, "治具01");
        var c1Fixture2 = tree.AddNode(c1Slot.Id, NodeType.Fixture, "治具02");
        var pp1 = tree.AddNode(c1Fixture1.Id, NodeType.ProductPosition, "产品位01");
        var pp2 = tree.AddNode(c1Fixture1.Id, NodeType.ProductPosition, "产品位02");
        var pp3 = tree.AddNode(c1Fixture2.Id, NodeType.ProductPosition, "产品位03");
        var pp4 = tree.AddNode(c1Fixture2.Id, NodeType.ProductPosition, "产品位04");

        var c2Layer = tree.AddNode(cabinet2.Id, NodeType.Layer, "第一层");

        // 1. 删除单个叶子节点（产品位）
        var removedLeaf = tree.RemoveNode(pp1.Id);
        Assert.Single(removedLeaf, pp1);
        Assert.False(tree.TryGetNode(pp1.Id, out _));
        Assert.False(tree.TryGetPosition(pp1.Id, out _));
        Assert.True(tree.TryGetNode(pp2.Id, out _));

        // 2. 删除包含多个产品位的治具
        var removedFixture = tree.RemoveNode(c1Fixture2.Id);
        Assert.Equal(3, removedFixture.Count);
        Assert.False(tree.TryGetNode(c1Fixture2.Id, out _));
        Assert.False(tree.TryGetNode(pp3.Id, out _));
        Assert.False(tree.TryGetNode(pp4.Id, out _));
        Assert.False(tree.TryGetPosition(c1Fixture2.Id, out _));
        Assert.False(tree.TryGetPosition(pp3.Id, out _));
        Assert.False(tree.TryGetPosition(pp4.Id, out _));

        // 3. 删除包含多级后代的柜体
        var removedCabinet = tree.RemoveNode(cabinet1.Id);
        Assert.Equal(5, removedCabinet.Count);
        Assert.False(tree.TryGetNode(cabinet1.Id, out _));
        Assert.False(tree.TryGetNode(c1Layer.Id, out _));
        Assert.False(tree.TryGetNode(c1Slot.Id, out _));
        Assert.False(tree.TryGetNode(c1Fixture1.Id, out _));
        Assert.False(tree.TryGetNode(pp2.Id, out _));

        // 其他分支完全不受影响
        Assert.True(tree.TryGetNode(cabinet2.Id, out _));
        Assert.True(tree.TryGetNode(c2Layer.Id, out _));
        Assert.Equal(3, tree.NodeCount);
        Assert.Equal(2, tree.Positions.Count);

        // 禁止删除根节点
        Assert.Throws<InvalidOperationException>(() => tree.RemoveNode(tree.Root.Id));
        tree.Validate();
    }

    [Fact]
    public void PhysicalPosition_PreservesExistingPositionsOnDelete_AndReusesSmallestGapOnAdd()
    {
        var tree = TopologyTree.CreateProject("项目A");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "第一层");

        var slotA = tree.AddNode(layer.Id, NodeType.Slot, "槽位A");
        var slotB = tree.AddNode(layer.Id, NodeType.Slot, "槽位B");
        var slotC = tree.AddNode(layer.Id, NodeType.Slot, "槽位C");

        Assert.Equal(1, tree.GetPosition(slotA.Id));
        Assert.Equal(2, tree.GetPosition(slotB.Id));
        Assert.Equal(3, tree.GetPosition(slotC.Id));

        // 删除中间节点后，其他已有节点编号不得重排
        tree.RemoveNode(slotB.Id);
        Assert.Equal(1, tree.GetPosition(slotA.Id));
        Assert.Equal(3, tree.GetPosition(slotC.Id));
        Assert.False(tree.TryGetPosition(slotB.Id, out _));

        // 新增节点复用最小空闲编号 2
        var slotD = tree.AddNode(layer.Id, NodeType.Slot, "槽位D");
        Assert.Equal(1, tree.GetPosition(slotA.Id));
        Assert.Equal(2, tree.GetPosition(slotD.Id));
        Assert.Equal(3, tree.GetPosition(slotC.Id));

        // 再新增则分配下一个最小空闲编号 4
        var slotE = tree.AddNode(layer.Id, NodeType.Slot, "槽位E");
        Assert.Equal(4, tree.GetPosition(slotE.Id));
        tree.Validate();
    }

    private static void AddSlots(TopologyTree tree, Guid layerId, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            tree.AddNode(layerId, NodeType.Slot, $"槽位{i:D3}");
        }
    }
}
