using System.Text.Json;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Topology;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class TopologyEditorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "SpiritualPivot.ApplicationTests",
        Guid.NewGuid().ToString("N"));

    public TopologyEditorTests()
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

    #region 空项目一键拓扑

    [Fact]
    public void GenerateRegularTopology_PreviewMatchesAllLevels_AndSavePersistsOriginalRootAndPositions()
    {
        var project = TopologyProject.Create(_tempRoot, "规则柜");
        var editor = new TopologyEditor(project);
        var plan = new RegularTopologyPlan(2, 3, 4, 2, 3);
        Assert.Equal([2L, 6L, 24L, 48L, 144L], plan.Totals);
        Assert.Equal(224, plan.NodeCount);
        Assert.True(editor.CanGenerateRegularTopology);

        editor.GenerateRegularTopology(plan);
        Assert.True(editor.HasChanges);
        Assert.False(editor.CanGenerateRegularTopology);
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(plan));
        Assert.Equal(1, TopologyProject.Open(project.DatabaseFilePath).NodeCount);
        var ids = editor.GetChildren(editor.Root.Id).Select(n => n.Id).ToArray();
        editor.Save();

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(editor.Root.Id, reopened.Root.Id);
        Assert.Equal(ids, reopened.GetChildren(reopened.Root.Id).Select(n => n.Id));
        Assert.Equal(plan.NodeCount + 1, reopened.NodeCount);
        Assert.Equal(plan.NodeCount, reopened.Positions.Count);
        TopologyNode[] parents = [reopened.Root];
        for (var level = 0; level < plan.Counts.Count; level++)
        {
            foreach (var parent in parents)
            {
                var children = reopened.GetChildren(parent.Id);
                Assert.Equal(plan.Counts[level], children.Count);
                Assert.Equal(Enumerable.Range(1, children.Count), children.Select(c => reopened.GetPosition(c.Id)));
                Assert.All(children, child =>
                {
                    Assert.True(TopologyTree.IsValidNodeId(child.Id));
                    Assert.Equal(TopologyTree.GetAllowedChildType(parent.Type), child.Type);
                });
            }
            parents = parents.SelectMany(n => reopened.GetChildren(n.Id)).ToArray();
            Assert.Equal(plan.Totals[level], parents.Length);
        }
        Assert.All(parents, n => Assert.Empty(reopened.GetChildren(n.Id)));
    }

    [Fact]
    public void GenerateRegularTopology_NonEmptyOrUnsavedReduction_RejectsWithoutReplacingData()
    {
        var tree = TopologyTree.CreateProject("非空项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "原柜");
        var editor = new TopologyEditor(new SpyTopologyProject(tree));
        var plan = new RegularTopologyPlan(2, 1, 1, 1, 1);
        Assert.False(editor.CanGenerateRegularTopology);
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(plan));
        Assert.Equal(cabinet.Id, Assert.Single(editor.GetChildren(editor.Root.Id)).Id);
        Assert.False(editor.HasChanges);

        editor.SetChildCount(editor.Root.Id, 0);
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(plan));
        Assert.Empty(editor.GetChildren(editor.Root.Id));
        Assert.True(editor.HasChanges);
    }

    [Fact]
    public void GenerateRegularTopology_Cancelled_PreservesPendingGroupsAndBarcodeDefaults()
    {
        var profile = new TopologyProfile(false, true, false);
        var project = new SpyTopologyProject(TopologyTree.CreateProject("取消生成", profile));
        var editor = new TopologyEditor(project);
        var group = editor.CreateGroup(NodeGroupKind.Control, "待保存");
        var defaults = new BarcodeDefaultProfile(0, 0, 3, 0, 1);
        editor.SetBarcodeDefaults(defaults);
        var plan = new RegularTopologyPlan(profile, [1, 2, 3]);

        Assert.Throws<OperationCanceledException>(() =>
            editor.GenerateRegularTopology(plan, new CancellationToken(canceled: true)));

        Assert.True(editor.HasChanges);
        Assert.True(editor.CanGenerateRegularTopology);
        Assert.Empty(editor.GetChildren(editor.Root.Id));
        editor.Save();
        Assert.Equal(1, project.SaveCallCount);
        Assert.Equal(group, Assert.Single(project.ControlGroups));
        Assert.Equal(defaults, project.BarcodeDefaults);
    }

    [Fact]
    public void GenerateRegularTopology_InvalidOrCancelledPlan_LeavesEmptySessionReusable()
    {
        var spy = new SpyTopologyProject(TopologyTree.CreateProject("空项目"));
        var editor = new TopologyEditor(spy);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegularTopologyPlan(0, 1, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegularTopologyPlan(1, -1, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegularTopologyPlan(1, 1, 1, 1, 129));
        var huge = new RegularTopologyPlan(128, 128, 128, 128, 128);
        Assert.Equal(34_630_287_488L, huge.NodeCount);
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(huge));

        var plan = new RegularTopologyPlan(2, 1, 128, 1, 1);
        Assert.Throws<OperationCanceledException>(() =>
            editor.GenerateRegularTopology(plan, new CancellationToken(canceled: true)));
        Assert.True(editor.CanGenerateRegularTopology);
        Assert.Empty(editor.GetChildren(editor.Root.Id));
        Assert.False(editor.HasChanges);

        editor.GenerateRegularTopology(plan);
        var cabinets = editor.GetChildren(editor.Root.Id);
        Assert.Equal(["柜体01", "柜体02"], cabinets.Select(n => n.Name));
        editor.SetChildCount(cabinets[0].Id, 3);
        Assert.Equal(3, editor.GetChildren(cabinets[0].Id).Count);
        var layer = Assert.Single(editor.GetChildren(cabinets[1].Id));
        Assert.Equal(128, editor.GetChildren(layer.Id).Count);
        Assert.Equal(0, spy.SaveCallCount);
        editor.Save();
        Assert.Equal(1, spy.SnapshotCallCount);
        Assert.Equal(1, spy.SaveCallCount);
        Assert.Same(spy.LastCheckedOutSnapshot, spy.LastSavedSnapshot);
        Assert.Throws<InvalidOperationException>(() => editor.GenerateRegularTopology(plan));
    }

    #endregion

    #region 节点增加

    [Fact]
    public void SetChildCount_IncreaseFrom0To8_Then8To12_PreservesExistingIdsPositionsNamesAndDescendants()
    {
        var tree = TopologyTree.CreateProject("测试项目");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var spy = new SpyTopologyProject(tree);

        var editor1 = new TopologyEditor(spy);
        var removedOnFirstAdd = editor1.SetChildCount(layer.Id, 8);
        Assert.Empty(removedOnFirstAdd);
        Assert.Equal(8, editor1.GetChildren(layer.Id).Count);
        editor1.Save();

        // 在已有槽位上建立自定义名称与下级治具/产品位后代，验证扩容时完全保留
        var savedTree = spy.CurrentTree;
        var initialSlots = savedTree.GetChildren(layer.Id);
        var slot1 = initialSlots[0];
        var slot2 = initialSlots[1];
        savedTree.RenameNode(slot2.Id, "自定义槽位");
        var fixture = savedTree.AddNode(slot1.Id, NodeType.Fixture, "治具01");
        var productPosition = savedTree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位01");

        var originalSnapshot = initialSlots.Select(s => (s.Id, s.Name, Pos: savedTree.GetPosition(s.Id))).ToList();

        var editor2 = new TopologyEditor(spy);
        var removedOnSecondAdd = editor2.SetChildCount(layer.Id, 12);
        Assert.Empty(removedOnSecondAdd);
        editor2.Save();

        var finalTree = spy.CurrentTree;
        Assert.Equal(12, finalTree.GetChildren(layer.Id).Count);

        foreach (var (id, name, pos) in originalSnapshot)
        {
            var preserved = finalTree.GetNode(id);
            Assert.Equal(name, preserved.Name);
            Assert.Equal(pos, finalTree.GetPosition(id));
        }

        Assert.True(finalTree.TryGetNode(fixture.Id, out _));
        Assert.True(finalTree.TryGetNode(productPosition.Id, out _));
    }

    [Fact]
    public void SetChildCount_IncreaseTo128_Succeeds_AndExceeding128_RejectedWithoutPartialMutation()
    {
        var tree = TopologyTree.CreateProject("上限测试");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var spy = new SpyTopologyProject(tree);

        var editor = new TopologyEditor(spy);
        var removed = editor.SetChildCount(layer.Id, TopologyTree.MaxChildrenPerNode);
        Assert.Empty(removed);
        Assert.Equal(TopologyTree.MaxChildrenPerNode, editor.GetChildren(layer.Id).Count);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            editor.SetChildCount(layer.Id, TopologyTree.MaxChildrenPerNode + 1));

        // 非法预检异常不影响此前合法的 128 个子节点
        Assert.Equal(TopologyTree.MaxChildrenPerNode, editor.GetChildren(layer.Id).Count);
        editor.Save();
        Assert.Equal(TopologyTree.MaxChildrenPerNode, spy.CurrentTree.GetChildren(layer.Id).Count);
    }

    #endregion

    #region 节点减少

    [Fact]
    public void SetChildCount_DecreaseFrom12To8_ThenTo0_RemovesByDescendingPhysicalPosition()
    {
        var tree = TopologyTree.CreateProject("缩减测试");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var spy = new SpyTopologyProject(tree);

        var editor1 = new TopologyEditor(spy);
        editor1.SetChildCount(layer.Id, 12);
        editor1.Save();

        var beforeReduce = spy.CurrentTree;
        var posById = beforeReduce.GetChildren(layer.Id).ToDictionary(n => n.Id, n => beforeReduce.GetPosition(n.Id));

        var editor2 = new TopologyEditor(spy);
        var removed4 = editor2.SetChildCount(layer.Id, 8);
        Assert.Equal(4, removed4.Count);
        Assert.Equal([12, 11, 10, 9], removed4.Select(n => posById[n.Id]).ToArray());

        var removed8 = editor2.SetChildCount(layer.Id, 0);
        Assert.Equal(8, removed8.Count);
        Assert.Equal([8, 7, 6, 5, 4, 3, 2, 1], removed8.Select(n => posById[n.Id]).ToArray());
        Assert.Empty(editor2.GetChildren(layer.Id));

        editor2.Save();
        Assert.Empty(spy.CurrentTree.GetChildren(layer.Id));
    }

    [Fact]
    public void SetChildCount_DecreaseWithPositionGaps_RemovesHighestPositions_AndKeepsRemainingPositionsUnchanged()
    {
        // 构造物理编号存在空缺的父节点：保留编号 1、2、4、5、8（并打乱名称顺序避免巧合通过）
        var tree = TopologyTree.CreateProject("空缺缩减");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");

        var slot1 = tree.AddNode(layer.Id, NodeType.Slot, "Z_位置1");
        var slot2 = tree.AddNode(layer.Id, NodeType.Slot, "Y_位置2");
        var slot3 = tree.AddNode(layer.Id, NodeType.Slot, "位置3待删");
        var slot4 = tree.AddNode(layer.Id, NodeType.Slot, "X_位置4");
        var slot5 = tree.AddNode(layer.Id, NodeType.Slot, "B_位置5");
        var slot6 = tree.AddNode(layer.Id, NodeType.Slot, "位置6待删");
        var slot7 = tree.AddNode(layer.Id, NodeType.Slot, "位置7待删");
        var slot8 = tree.AddNode(layer.Id, NodeType.Slot, "A_位置8");

        tree.RemoveNode(slot3.Id);
        tree.RemoveNode(slot6.Id);
        tree.RemoveNode(slot7.Id);

        var spy = new SpyTopologyProject(tree);
        var editor = new TopologyEditor(spy);

        var preview = editor.PreviewReduction(layer.Id, 3);
        Assert.Equal([slot8.Id, slot5.Id], preview.Targets.Select(n => n.Id).ToArray());
        Assert.Equal(0, preview.DescendantCount);
        Assert.False(editor.HasChanges);
        var removed = editor.SetChildCount(layer.Id, 3);
        Assert.Equal(2, removed.Count);
        Assert.Equal([slot8.Id, slot5.Id], removed.Select(static n => n.Id).ToArray());

        editor.Save();
        var saved = spy.CurrentTree;
        Assert.Equal(3, saved.GetChildren(layer.Id).Count);
        Assert.Equal(1, saved.GetPosition(slot1.Id));
        Assert.Equal(2, saved.GetPosition(slot2.Id));
        Assert.Equal(4, saved.GetPosition(slot4.Id));
        Assert.False(saved.TryGetNode(slot5.Id, out _));
        Assert.False(saved.TryGetNode(slot8.Id, out _));
    }

    [Fact]
    public void PreviewReduction_RejectsInvalidCountsAndCommittedSession_WithoutChangingTheSnapshot()
    {
        var tree = TopologyTree.CreateProject("缩减预览");
        tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var editor = new TopologyEditor(new SpyTopologyProject(tree));

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.PreviewReduction(tree.Root.Id, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.PreviewReduction(tree.Root.Id, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.PreviewReduction(tree.Root.Id, 2));
        Assert.False(editor.HasChanges);
        Assert.Single(editor.GetChildren(tree.Root.Id));
        editor.Save();
        Assert.Throws<InvalidOperationException>(() => editor.PreviewReduction(tree.Root.Id, 0));
    }

    [Fact]
    public void SetChildCount_Decrease_CascadesDescendants_AndReturnsAllRemovedNodes()
    {
        var tree = TopologyTree.CreateProject("级联缩减");
        var cabinet1 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var cabinet2 = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体02");
        var c1Layer = tree.AddNode(cabinet1.Id, NodeType.Layer, "层01");

        var c2Layer = tree.AddNode(cabinet2.Id, NodeType.Layer, "层01");
        var c2Slot = tree.AddNode(c2Layer.Id, NodeType.Slot, "槽位01");
        var c2Fixture = tree.AddNode(c2Slot.Id, NodeType.Fixture, "治具01");
        var c2ProductPos = tree.AddNode(c2Fixture.Id, NodeType.ProductPosition, "产品位01");

        var spy = new SpyTopologyProject(tree);
        var editor = new TopologyEditor(spy);

        var preview = editor.PreviewReduction(editor.Root.Id, 1);
        Assert.Equal(cabinet2.Id, Assert.Single(preview.Targets).Id);
        Assert.Equal(4, preview.DescendantCount);
        Assert.Equal(2, editor.GetChildren(editor.Root.Id).Count);
        Assert.False(editor.HasChanges);
        var removed = editor.SetChildCount(editor.Root.Id, 1);
        Assert.True(editor.HasChanges);
        Assert.Equal(5, removed.Count);
        var removedIds = removed.Select(static n => n.Id).ToHashSet();
        Assert.Contains(cabinet2.Id, removedIds);
        Assert.Contains(c2Layer.Id, removedIds);
        Assert.Contains(c2Slot.Id, removedIds);
        Assert.Contains(c2Fixture.Id, removedIds);
        Assert.Contains(c2ProductPos.Id, removedIds);

        // 保留分支完整不受影响
        Assert.Equal(cabinet1.Id, Assert.Single(editor.GetChildren(editor.Root.Id)).Id);
        Assert.Equal(c1Layer.Id, Assert.Single(editor.GetChildren(cabinet1.Id)).Id);
        editor.Save();
        Assert.False(editor.HasChanges);
    }

    #endregion

    #region 自动命名

    [Fact]
    public void SetChildCount_DefaultNaming_GeneratesExpectedPrefixesForAllFivePhysicalNodeTypes()
    {
        var tree = TopologyTree.CreateProject("默认命名全层级");
        var spy = new SpyTopologyProject(tree);
        var editor = new TopologyEditor(spy);

        editor.SetChildCount(editor.Root.Id, 2);
        var cabinets = editor.GetChildren(editor.Root.Id);
        Assert.Equal(["柜体01", "柜体02"], cabinets.Select(static n => n.Name).ToArray());

        editor.SetChildCount(cabinets[0].Id, 2);
        var layers = editor.GetChildren(cabinets[0].Id);
        Assert.Equal(["层01", "层02"], layers.Select(static n => n.Name).ToArray());

        editor.SetChildCount(layers[0].Id, 2);
        var slots = editor.GetChildren(layers[0].Id);
        Assert.Equal(["槽位01", "槽位02"], slots.Select(static n => n.Name).ToArray());

        editor.SetChildCount(slots[0].Id, 2);
        var fixtures = editor.GetChildren(slots[0].Id);
        Assert.Equal(["治具01", "治具02"], fixtures.Select(static n => n.Name).ToArray());

        editor.SetChildCount(fixtures[0].Id, 2);
        var productPositions = editor.GetChildren(fixtures[0].Id);
        Assert.Equal(["产品位01", "产品位02"], productPositions.Select(static n => n.Name).ToArray());
    }

    [Fact]
    public void SetChildCount_DefaultNaming_SkipsExisting_PreservesCustom_FillsGaps_AndHandles100To128()
    {
        var tree = TopologyTree.CreateProject("命名空缺与大序号");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer1 = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var layer2 = tree.AddNode(cabinet.Id, NodeType.Layer, "层02");

        // 需求文档示例：已有 槽位01、槽位03、高温测试槽 -> 新增 2 个应生成 槽位02、槽位04
        tree.AddNode(layer1.Id, NodeType.Slot, "槽位01");
        tree.AddNode(layer1.Id, NodeType.Slot, "槽位03");
        tree.AddNode(layer1.Id, NodeType.Slot, "高温测试槽");

        var spy = new SpyTopologyProject(tree);
        var editor = new TopologyEditor(spy);

        editor.SetChildCount(layer1.Id, 5);
        var layer1Names = editor.GetChildren(layer1.Id).Select(static n => n.Name).ToList();
        Assert.Equal(["槽位01", "槽位03", "高温测试槽", "槽位02", "槽位04"], layer1Names);

        // 验证第 100 至第 128 个节点使用 D2 格式（01..99, 100..128）
        editor.SetChildCount(layer2.Id, 128);
        var layer2Names = editor.GetChildren(layer2.Id).Select(static n => n.Name).ToList();
        Assert.Equal("槽位01", layer2Names[0]);
        Assert.Equal("槽位09", layer2Names[8]);
        Assert.Equal("槽位10", layer2Names[9]);
        Assert.Equal("槽位99", layer2Names[98]);
        Assert.Equal("槽位100", layer2Names[99]);
        Assert.Equal("槽位128", layer2Names[127]);
    }

    #endregion

    #region 边界条件与独立性

    [Fact]
    public void SetChildCount_InvalidInputs_RejectedBeforeMutation()
    {
        var tree = TopologyTree.CreateProject("边界校验");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var slot = tree.AddNode(layer.Id, NodeType.Slot, "槽位01");
        var fixture = tree.AddNode(slot.Id, NodeType.Fixture, "治具01");
        var productPosition = tree.AddNode(fixture.Id, NodeType.ProductPosition, "产品位01");

        var spy = new SpyTopologyProject(tree);
        var editor = new TopologyEditor(spy);

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.SetChildCount(cabinet.Id, -1));
        Assert.Throws<KeyNotFoundException>(() => editor.SetChildCount(Guid.CreateVersion7(), 1));
        Assert.Throws<InvalidOperationException>(() => editor.SetChildCount(productPosition.Id, 1));
        Assert.Throws<InvalidOperationException>(() => editor.SetChildCount(productPosition.Id, 0));

        // 上述非法调用未触发任何修改，Save() 不应调用底层持久化
        editor.Save();
        Assert.Equal(0, spy.SaveCallCount);
    }

    [Fact]
    public void SetChildCount_SameCount_DoesNotDirtyCleanSession_AndPreservesEarlierPendingChanges()
    {
        var tree = TopologyTree.CreateProject("相等数量测试");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var spy = new SpyTopologyProject(tree);

        // 干净会话中设置相等数量 -> 不触发持久化
        var cleanEditor = new TopologyEditor(spy);
        Assert.Empty(cleanEditor.SetChildCount(cleanEditor.Root.Id, 1));
        cleanEditor.Save();
        Assert.Equal(0, spy.SaveCallCount);

        // 已有修改后再对另一节点设置相等数量 -> 保留先前修改并正常持久化一次
        var dirtyEditor = new TopologyEditor(spy);
        dirtyEditor.SetChildCount(cabinet.Id, 3);
        Assert.Empty(dirtyEditor.SetChildCount(dirtyEditor.Root.Id, 1));
        dirtyEditor.Save();

        Assert.Equal(1, spy.SaveCallCount);
        Assert.Equal(3, spy.CurrentTree.GetChildren(cabinet.Id).Count);
    }

    [Fact]
    public void SetChildCount_DifferentParentsAreIndependent_AndAllowDifferentCounts()
    {
        var tree = TopologyTree.CreateProject("父节点独立性");
        var cabinet = tree.AddNode(tree.Root.Id, NodeType.Cabinet, "柜体01");
        var layer1 = tree.AddNode(cabinet.Id, NodeType.Layer, "层01");
        var layer2 = tree.AddNode(cabinet.Id, NodeType.Layer, "层02");
        var layer3 = tree.AddNode(cabinet.Id, NodeType.Layer, "层03");

        var spy = new SpyTopologyProject(tree);
        var editor1 = new TopologyEditor(spy);
        editor1.SetChildCount(layer1.Id, 16);
        editor1.SetChildCount(layer2.Id, 32);
        editor1.SetChildCount(layer3.Id, 64);
        editor1.Save();

        var layer2OriginalIds = spy.CurrentTree.GetChildren(layer2.Id).Select(static n => n.Id).ToArray();
        var layer3OriginalIds = spy.CurrentTree.GetChildren(layer3.Id).Select(static n => n.Id).ToArray();

        var editor2 = new TopologyEditor(spy);
        editor2.SetChildCount(layer1.Id, 24);
        editor2.Save();

        Assert.Equal(24, spy.CurrentTree.GetChildren(layer1.Id).Count);
        Assert.Equal(layer2OriginalIds, spy.CurrentTree.GetChildren(layer2.Id).Select(static n => n.Id).ToArray());
        Assert.Equal(layer3OriginalIds, spy.CurrentTree.GetChildren(layer3.Id).Select(static n => n.Id).ToArray());
    }

    #endregion

    #region 编辑生命周期

    [Fact]
    public void Lifecycle_ChecksNull_SnapshotsOnce_SavesExactSnapshotOnce_AndBlocksPostCommitOperations()
    {
        Assert.Throws<ArgumentNullException>(() => new TopologyEditor(null!));

        var spy = new SpyTopologyProject(TopologyTree.CreateProject("生命周期测试"));
        var editor = new TopologyEditor(spy);

        Assert.Equal(1, spy.SnapshotCallCount);
        Assert.Equal(0, spy.SaveCallCount);

        editor.SetChildCount(editor.Root.Id, 2);
        var cabinets = editor.GetChildren(editor.Root.Id);
        editor.SetChildCount(cabinets[0].Id, 3);
        editor.SetChildCount(cabinets[1].Id, 4);

        // 编辑过程中未触发重复快照或持久化
        Assert.Equal(1, spy.SnapshotCallCount);
        Assert.Equal(0, spy.SaveCallCount);
        Assert.Equal(1, spy.CurrentTree.NodeCount);

        editor.Save();

        Assert.Equal(1, spy.SnapshotCallCount);
        Assert.Equal(1, spy.SaveCallCount);
        Assert.Same(spy.LastCheckedOutSnapshot, spy.LastSavedSnapshot);

        // 已提交会话禁止继续修改或重复提交
        Assert.Throws<InvalidOperationException>(() => editor.SetChildCount(editor.Root.Id, 3));
        Assert.Throws<InvalidOperationException>(() => editor.Save());
        Assert.Equal(1, spy.SaveCallCount);
    }

    [Fact]
    public void Lifecycle_SaveExceptionPropagates_AndDoesNotSilentlySwallow()
    {
        var spy = new SpyTopologyProject(TopologyTree.CreateProject("保存异常传播"))
        {
            SaveException = new IOException("模拟持久化失败")
        };

        var editor = new TopologyEditor(spy);
        editor.SetChildCount(editor.Root.Id, 2);

        var ex = Assert.Throws<IOException>(() => editor.Save());
        Assert.Equal("模拟持久化失败", ex.Message);
        Assert.True(editor.HasChanges);
        Assert.Equal(1, spy.SaveCallCount);
    }

    [Fact]
    public void Lifecycle_DiscardedEditorLeavesPersistedProjectUnchanged_AndStaleEditorCannotOverwrite()
    {
        var project = TopologyProject.Create(_tempRoot, "丢弃与过期测试");

        // 1. 丢弃未保存的编辑器不影响持久化数据
        var discardedEditor = new TopologyEditor(project);
        discardedEditor.SetChildCount(discardedEditor.Root.Id, 3);
        Assert.Equal(1, project.NodeCount);
        Assert.Equal(1, TopologyProject.Open(project.DatabaseFilePath).NodeCount);

        // 2. 两个同时签出的编辑器，先提交者成功，后提交的过期快照必须被拒绝且不得覆盖新数据
        var editor1 = new TopologyEditor(project);
        var editor2 = new TopologyEditor(project);

        editor1.SetChildCount(editor1.Root.Id, 2);
        editor1.Save();

        editor2.SetChildCount(editor2.Root.Id, 5);
        Assert.Throws<InvalidOperationException>(() => editor2.Save());

        var reopened = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(3, reopened.NodeCount);
        Assert.Equal(["柜体01", "柜体02"], reopened.GetChildren(reopened.Root.Id).Select(static n => n.Name).ToArray());
    }

    #endregion

    #region 持久化集成测试（含 T002 终止边界验收场景）

    [Fact]
    public void Integration_EndToEndBatchIncreaseSaveReload_ThenCascadeDecreaseSaveReload()
    {
        // 1–4. 创建项目，使用 TopologyEditor 按验收场景批量构建结构并保存
        var project = TopologyProject.Create(_tempRoot, "老化测试项目");
        var editor = new TopologyEditor(project);

        editor.SetChildCount(editor.Root.Id, 2);
        var cabinets = editor.GetChildren(editor.Root.Id);
        editor.SetChildCount(cabinets[0].Id, 6);
        editor.SetChildCount(cabinets[1].Id, 8);
        editor.Save();

        // 5–6. 重新打开项目，验证完整拓扑结构及物理编号
        var reopened1 = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal("老化测试项目", reopened1.Root.Name);
        Assert.Equal(1 + 2 + 6 + 8, reopened1.NodeCount);

        var reloadedCabinets = reopened1.GetChildren(reopened1.Root.Id);
        Assert.Equal(["柜体01", "柜体02"], reloadedCabinets.Select(static c => c.Name).ToArray());
        Assert.Equal(1, reopened1.GetPosition(reloadedCabinets[0].Id));
        Assert.Equal(2, reopened1.GetPosition(reloadedCabinets[1].Id));

        var c1Layers = reopened1.GetChildren(reloadedCabinets[0].Id);
        var c2Layers = reopened1.GetChildren(reloadedCabinets[1].Id);
        Assert.Equal(["层01", "层02", "层03", "层04", "层05", "层06"], c1Layers.Select(static l => l.Name).ToArray());
        Assert.Equal(["层01", "层02", "层03", "层04", "层05", "层06", "层07", "层08"], c2Layers.Select(static l => l.Name).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6], c1Layers.Select(l => reopened1.GetPosition(l.Id)).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], c2Layers.Select(l => reopened1.GetPosition(l.Id)).ToArray());

        // 为 柜体02/层08 补充槽位后保存，以便验证后续批量缩减触发级联删除与 JSON 清理
        var layer8Id = c2Layers[7].Id;
        var editorAddSlots = new TopologyEditor(reopened1);
        editorAddSlots.SetChildCount(layer8Id, 3);
        editorAddSlots.Save();

        // 7–8. 批量减少 柜体02 的层数（8 -> 5），应移除 层08（含 3 个槽位）、层07、层06 共 6 个节点
        var editorReduce = new TopologyEditor(reopened1);
        var removed = editorReduce.SetChildCount(reloadedCabinets[1].Id, 5);
        Assert.Equal(6, removed.Count);
        Assert.Contains(removed, n => n.Id == layer8Id);
        editorReduce.Save();

        // 9–10. 再次重新打开项目，验证级联删除结果与磁盘 JSON 物理编号映射完全同步
        var reopened2 = TopologyProject.Open(project.DatabaseFilePath);
        Assert.Equal(1 + 2 + 6 + 5, reopened2.NodeCount);
        Assert.Equal(6, reopened2.GetChildren(reloadedCabinets[0].Id).Count);

        var remainingC2Layers = reopened2.GetChildren(reloadedCabinets[1].Id);
        Assert.Equal(["层01", "层02", "层03", "层04", "层05"], remainingC2Layers.Select(static l => l.Name).ToArray());
        Assert.Equal([1, 2, 3, 4, 5], remainingC2Layers.Select(l => reopened2.GetPosition(l.Id)).ToArray());

        foreach (var removedNode in removed)
        {
            Assert.False(reopened2.TryGetNode(removedNode.Id, out _));
            Assert.False(reopened2.TryGetPosition(removedNode.Id, out _));
        }

        using var jsonDoc = JsonDocument.Parse(File.ReadAllText(project.PositionsFilePath));
        var positionsJson = jsonDoc.RootElement.GetProperty("positions");
        foreach (var removedNode in removed)
        {
            Assert.False(positionsJson.TryGetProperty(removedNode.Id.ToString("D"), out _));
        }
    }

    #endregion

    private sealed class SpyTopologyProject : ITopologyProject
    {
        public SpyTopologyProject(TopologyTree initialTree)
        {
            CurrentTree = initialTree;
        }

        public TopologyTree CurrentTree { get; private set; }

        public BarcodeDefaultProfile BarcodeDefaults { get; private set; } = BarcodeDefaultProfile.Empty;

        public int SnapshotCallCount { get; private set; }

        public int SaveCallCount { get; private set; }

        public TopologyTree? LastCheckedOutSnapshot { get; private set; }

        public TopologyTree? LastSavedSnapshot { get; private set; }

        public Exception? SaveException { get; init; }

        public TopologyTree SnapshotTree()
        {
            SnapshotCallCount++;
            LastCheckedOutSnapshot = CurrentTree.Clone();
            return LastCheckedOutSnapshot;
        }

        public IReadOnlyList<NodeGroup> ControlGroups { get; private set; } = [];

        public BarcodeDefaultProfile GetBarcodeDefaults() => BarcodeDefaults;

        public IReadOnlyList<NodeGroup> GetControlGroups() => ControlGroups;

        private IReadOnlyList<NodeGroup> _temperatureZones = [];
        public IReadOnlyList<NodeGroup> GetTemperatureZones() => _temperatureZones;

        public IReadOnlyList<ChannelTwin> GetChannels() => Channels;

        private IReadOnlyList<BusDefinition> _buses = [];
        public IReadOnlyList<BusDefinition> GetBuses() => _buses;

        private IReadOnlyList<DeviceDefinition> _devices = [];
        public IReadOnlyList<DeviceDefinition> GetDevices() => _devices;

        private IReadOnlyList<PlcPoint> _points = [];
        public IReadOnlyList<PlcPoint> GetPoints() => _points;

        private IReadOnlyList<ChannelBinding> _bindings = [];
        public IReadOnlyList<ChannelBinding> GetChannelBindings() => _bindings;

        public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
            IReadOnlyList<NodeGroup> controlGroups, IReadOnlyList<NodeGroup> temperatureZones,
            IReadOnlyList<ChannelTwin> channels, IReadOnlyList<BusDefinition> buses,
            IReadOnlyList<DeviceDefinition> devices, IReadOnlyList<PlcPoint> points, IReadOnlyList<ChannelBinding> bindings)
        {
            Save(tree, barcodeDefaults, controlGroups, channels);
            _temperatureZones = temperatureZones;
            _buses = buses;
            _devices = devices;
            _points = points;
            _bindings = bindings;
        }

        private IReadOnlyList<ChannelTwin> Channels { get; set; } = [];

        public void Save(TopologyTree tree) => Save(tree, BarcodeDefaults, ControlGroups);

        public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults, IReadOnlyList<NodeGroup> controlGroups) =>
            Save(tree, barcodeDefaults, controlGroups, Channels);

        public void Save(TopologyTree tree, BarcodeDefaultProfile barcodeDefaults,
            IReadOnlyList<NodeGroup> controlGroups, IReadOnlyList<ChannelTwin> channels)
        {
            SaveCallCount++;
            LastSavedSnapshot = tree;

            if (SaveException is not null)
            {
                throw SaveException;
            }

            CurrentTree = tree.Clone();
            BarcodeDefaults = barcodeDefaults;
            ControlGroups = controlGroups;
            Channels = channels;
        }
    }
}
