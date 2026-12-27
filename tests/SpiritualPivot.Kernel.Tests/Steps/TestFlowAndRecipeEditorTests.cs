using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>独立测试流程（含固定延时）、参数包编辑器、串行时序组编辑器与跨包孤立清理测试。</summary>
public sealed class TestFlowAndRecipeEditorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.FlowRecipe.").FullName;
    private readonly TestFlowStore _flowStore = new();
    private readonly BurnInRecipeStore _recipeStore = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TestFlowStoreAndPage_SupportCrudCorruptedIsolation_AndBlockDeleteWhenReferenced()
    {
        await using var blackBox = new BlackBoxEngine(new NullSink(), flushInterval: TimeSpan.FromMilliseconds(20));
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        var recipesVm = new RecipePageViewModel(_recipeStore, _flowStore, recipeDir, flowDir, blackBox);
        var flowsVm = new FlowsPageViewModel(_flowStore, flowDir, recipesVm.RecipesReferencingFlow, blackBox);

        var created = flowsVm.Create("std-aging", "标准老化流程");
        Assert.Single(flowsVm.Items);
        flowsVm.Edit(flowsVm.Items[0]);
        flowsVm.Editor!.Add(FlowFunctions.Power, isEnd: false);
        flowsVm.Editor.Add(FlowFunctions.Load, isEnd: false);
        flowsVm.Editor.Add(FlowFunctions.Load, isEnd: true);
        flowsVm.Editor.Add(FlowFunctions.Power, isEnd: true);
        Assert.True(flowsVm.Editor.Save());
        flowsVm.CloseEditor();

        File.WriteAllText(Path.Combine(flowDir, "broken.flow"), "{ bad json");
        flowsVm.Reload();
        Assert.Single(flowsVm.Items);
        Assert.Equal("4 步 · 2 项参数", flowsVm.Items[0].Summary);
        Assert.Single(flowsVm.Errors);

        var recipeDoc = recipesVm.Create("r-12v", "12V机型", "SP-12", created.Flow.Id);
        Assert.Equal("标准老化流程", recipesVm.Items[0].FlowName);
        var ex = Assert.Throws<InvalidOperationException>(() => flowsVm.Delete(flowsVm.Items[0]));
        Assert.Contains("12V机型", ex.Message);

        recipesVm.Delete(recipesVm.Items[0]);
        flowsVm.Delete(flowsVm.Items[0]);
        Assert.Empty(flowsVm.Items);
        Assert.False(File.Exists(created.FilePath));
        _ = recipeDoc;
    }

    [Fact]
    public void ParameterPacksAndScheduleGroups_ShowFlowDelayReadOnly_AndProtectPackDeletionAcrossGroups()
    {
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        PlanStep powerOn = new("power"), loadOn = new("load"),
            delay = new("wait", delay: new(StepParamValue.FromNumber(500), "ms")),
            hold = new("hold");
        var flow = new TestFlow(Guid.CreateVersion7(), "通用上下电拉载", new StepPlan([
            powerOn, loadOn, delay, hold, new PlanStep("load", true), new PlanStep("power", true)
        ]));
        _flowStore.Create(flowDir, "common", flow);

        var recipesVm = new RecipePageViewModel(_recipeStore, _flowStore, recipeDir, flowDir);
        var doc = recipesVm.Create("p-main", "多组串行老化", "PSU-A", flow.Id);
        recipesVm.Edit(recipesVm.Items.Single());
        var editor = recipesVm.Editor!;

        // 参数编辑器：仅展示模块步骤（不含延时与保持运行），流程中的延时与保持运行只读展示在预览栏中。
        var pack1 = editor.AddPack();
        Assert.Equal("参数1", pack1.Name);
        Assert.Equal(["#1 上电", "#2 拉载"], editor.StepParamCards.Select(c => c.StepBadge));
        Assert.Contains(editor.PreviewRows, row => row.Summary.Contains("延时 · 500ms"));
        Assert.Contains(editor.PreviewRows, row => row.Summary.Contains("保持运行 · 按时序计时"));

        var powerCard = editor.StepParamCards[0];
        powerCard.Setpoints[0].ValueText = "12";
        powerCard.Setpoints[1].ValueText = "5";
        powerCard.VoltageMin!.ValueText = "11";
        powerCard.VoltageMax!.ValueText = "13";
        powerCard.CurrentMin!.ValueText = "0";
        powerCard.CurrentMax!.ValueText = "6";

        var loadCard = editor.StepParamCards[1];
        loadCard.Setpoints[1].ValueText = "2.5";
        loadCard.Setpoints[0].ChoiceIndex = 2; // CP
        Assert.Equal(("CP", "W"), (loadCard.Setpoints[0].ChoiceCode, loadCard.Setpoints[1].Unit));

        var pack2 = editor.DuplicatePack()!;
        pack2.Name = "参数1";
        Assert.True(pack2.HasError);
        Assert.False(editor.Save());
        pack2.Name = "参数2";
        editor.StepParamCards[0].Setpoints[0].ValueText = "24";

        // 时序编辑器：建立 2 个串行时序组（组1：参数1 10m；组2：参数2 20m，开启组总时长 50m）。
        editor.SelectTab(RecipeEditorTab.Schedule);
        var g1 = editor.AddGroup();
        Assert.Equal("时序组 1", g1.Name);
        var s1 = editor.AddStage();
        s1.SelectedPackIndex = 0;
        s1.DurationText = "10";

        var g2 = editor.AddGroup();
        Assert.Equal("时序组 2", g2.Name);
        g2.Name = "高压老化组";
        var s2 = editor.AddStage();
        s2.SelectedPackIndex = 1;
        s2.DurationText = "20";
        g2.TotalDurationText = "50";

        // 组间顺序移动与复制校验。
        Assert.True(editor.CanMoveGroupUp);
        editor.MoveGroupUp();
        Assert.Equal([g2, g1], editor.ScheduleGroups);
        editor.MoveGroupDown();
        Assert.Equal([g1, g2], editor.ScheduleGroups);

        // 跨时序组删除保护：pack1 被组1引用、pack2 被组2引用，均不可删除。
        editor.SelectPack(pack1);
        Assert.False(editor.DeletePack());
        Assert.Contains("时序组 1", editor.Message);
        editor.SelectPack(pack2);
        Assert.False(editor.DeletePack());
        Assert.Contains("高压老化组", editor.Message);

        // 时间轴汇总 2 个串行时序组（10m + 50m = 1h）与流程固定延时（500ms），不把指令延时混入阶段时长。
        Assert.Equal((3600d, 0.5d, 2), (editor.Timeline!.TotalDurationSeconds, editor.Timeline.FlowStepDurationSeconds, editor.Timeline.Groups.Count));
        Assert.Contains("2 组", editor.TimelineSummary);
        Assert.Contains("单次流程延时 500ms", editor.TimelineSummary);
        Assert.Equal(("10m", "50m"), (g1.DurationBadge, g2.DurationBadge));

        Assert.True(editor.Save());
        var reloaded = _recipeStore.Load(doc.FilePath).Recipe;
        Assert.Equal(["时序组 1", "高压老化组"], reloaded.ScheduleGroups.Select(g => g.Name));
        Assert.Equal(50d, reloaded.ScheduleGroups[1].TotalDuration!.Duration.Number);
    }

    [Fact]
    public void GroupLoops_GroupTotalDuration_AndOuterTotalDuration_ValidateAndRoundTrip()
    {
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        var flow = new TestFlow(Guid.CreateVersion7(), "基础流程", new StepPlan([new PlanStep("power"), new PlanStep("power", true)]));
        _flowStore.Create(flowDir, "base", flow);

        var recipesVm = new RecipePageViewModel(_recipeStore, _flowStore, recipeDir, flowDir);
        recipesVm.Create("loop-recipe", "组循环总时长", "PSU-L", flow.Id);
        recipesVm.Edit(recipesVm.Items.Single());
        var editor = recipesVm.Editor!;

        // 空时序组设置外层总时长拦截保存。
        editor.TotalDurationText = "60";
        Assert.True(editor.HasTotalDurationError);
        Assert.False(editor.Save());

        var pack1 = editor.AddPack();
        var pack2 = editor.AddPack();
        editor.SelectTab(RecipeEditorTab.Schedule);

        // 无组时直接添加阶段自动创建“时序组 1”。
        var s1 = editor.AddStage();
        var g1 = Assert.Single(editor.ScheduleGroups);
        s1.SelectedPackIndex = 0;
        s1.DurationText = "10";
        s1.RepeatText = "5";

        var s2 = editor.AddStage();
        s2.SelectedPackIndex = 1;
        s2.DurationText = "20";

        // Shift 连选两项打包为循环，验证嵌套循环内参数包删除保护。
        editor.SelectSchedule(s1);
        editor.SelectSchedule(s2, extend: true);
        var loop = editor.GroupSchedule()!;
        Assert.Equal(2, loop.Count);
        Assert.Equal(8400d, editor.Timeline!.CycleDurationSeconds);

        editor.SelectPack(pack2);
        Assert.False(editor.DeletePack());

        // 空组拦截保存，删除空组后恢复可保存。
        var emptyGroup = editor.AddGroup();
        Assert.True(emptyGroup.HasError);
        Assert.False(editor.Save());
        editor.DeleteGroup();

        editor.TotalDurationText = "200";
        Assert.False(editor.HasTotalDurationError);
        Assert.Equal(12000d, editor.Timeline.TotalDurationSeconds);
        Assert.True(editor.Save());

        recipesVm.CloseEditor();
        recipesVm.Edit(recipesVm.Items.Single());
        var reopened = recipesVm.Editor!;
        Assert.Equal("200", reopened.TotalDurationText);
        Assert.Equal(g1.Name, Assert.Single(reopened.ScheduleGroups).Name);
        Assert.Equal(2, Assert.IsType<TimingLoopEdit>(reopened.ScheduleRows[0]).Count);
        Assert.Equal("5", Assert.IsType<TimingStageEdit>(reopened.ScheduleRows[1]).RepeatText);

        // 删除循环内全部阶段自动清理空父循环。
        reopened.SelectSchedule(reopened.ScheduleRows[1]);
        reopened.SelectSchedule(reopened.ScheduleRows[2], extend: true);
        reopened.DeleteSchedule();
        Assert.Empty(reopened.ScheduleRows);
        Assert.True(reopened.HasTotalDurationError);
        _ = pack1;
    }

    [Fact]
    public void MissingFlowAndCrossPackOrphans_RejectFlowWaitInPacks_AndCleanAcrossAllPacks()
    {
        PlanStep powerOn = new("power"), removedLoad = new("load"),
            activeWait = new("wait", delay: new(StepParamValue.FromNumber(15), "s"));
        var flowId = Guid.CreateVersion7();
        var updatedFlow = new TestFlow(flowId, "精简流程", new StepPlan([powerOn, activeWait, new PlanStep("power", true)]));
        var otherFlow = new TestFlow(Guid.CreateVersion7(), "替代流程", new StepPlan([new PlanStep("power"), new PlanStep("power", true)]));
        var p1 = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [powerOn.StepId] = new Dictionary<string, StepParamValue> { ["voltage"] = StepParamValue.FromNumber(12) },
            [removedLoad.StepId] = new Dictionary<string, StepParamValue> { ["mode"] = StepParamValue.FromText("CC"), ["value"] = StepParamValue.FromNumber(2) }
        });
        var p2 = new RecipeParameterPack(Guid.CreateVersion7(), "参数2", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [activeWait.StepId] = new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(5), ["unit"] = StepParamValue.FromText("s") }
        });
        var recipe = new BurnInRecipe("旧配方", "SP-Old")
        {
            FlowId = flowId,
            ParameterPacks = [p1, p2],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min")])]
        };

        // 边界严格拦截：参数包禁止存放 wait 步骤。
        var analysis = RecipeParameterAnalysis.Run(recipe, updatedFlow);
        Assert.Contains(analysis.Problems, p => p.PackId == p2.Id && p.StepId == activeWait.StepId && p.Message.Contains("测试流程定义"));
        Assert.Contains(removedLoad.StepId, analysis.OrphanStepIds);
        Assert.Contains(activeWait.StepId, analysis.OrphanStepIds);

        // 流程缺失时拦截保存，重选流程并清理失效参数后保存成功。
        var doc1 = _recipeStore.Create(_root, "missing", recipe);
        var missingEditor = new RecipeEditorViewModel(doc1, [otherFlow], next => _recipeStore.Save(doc1.FilePath, next));
        Assert.True(missingEditor.IsFlowMissing);
        Assert.False(missingEditor.Save());
        missingEditor.SelectFlow(otherFlow.Id);
        Assert.True(missingEditor.HasOrphanParams);
        missingEditor.ClearOrphanParams();
        Assert.False(missingEditor.HasOrphanParams);
        Assert.True(missingEditor.Save());

        // 清理后保留有效电源参数，移除失效负载与错位 wait 键。
        var doc2 = _recipeStore.Create(_root, "orphan", recipe);
        var orphanEditor = new RecipeEditorViewModel(doc2, [updatedFlow], next => _recipeStore.Save(doc2.FilePath, next));
        Assert.False(orphanEditor.Save());
        orphanEditor.ClearOrphanParams();
        Assert.True(orphanEditor.Save());

        var reloaded = _recipeStore.Load(doc2.FilePath).Recipe;
        Assert.Equal(12d, reloaded.ParameterPacks[0].StepParams[powerOn.StepId]["voltage"].Number);
        Assert.False(reloaded.ParameterPacks[0].StepParams.ContainsKey(removedLoad.StepId));
        Assert.Empty(reloaded.ParameterPacks[1].StepParams);
    }

    [Fact]
    public void RecipeEditor_OverlongOrControlNameAndDuplicatePackId_NeverThrowDuringValidateOrLoad()
    {
        var powerOn = new PlanStep(FlowFunctions.Power.Code, false);
        var flow = new TestFlow(Guid.CreateVersion7(), "标准流程", new StepPlan([powerOn, new PlanStep(FlowFunctions.Power.Code, true)]));
        var dupId = Guid.CreateVersion7();
        var recipe = new BurnInRecipe("测试配方", "产品A")
        {
            FlowId = flow.Id,
            ParameterPacks =
            [
                new RecipeParameterPack(dupId, "包1"),
                new RecipeParameterPack(dupId, "包2")
            ],
            ScheduleGroups = [new RecipeScheduleGroup(Guid.CreateVersion7(), "组1", [new RecipeStage(dupId, StepParamValue.FromNumber(5), "min")])]
        };
        var doc = new RecipeDocument(Path.Combine(_root, "dup.burnin"), recipe, DateTimeOffset.UtcNow);

        // 构造含重复参数包 ID 的配方时不得因 ToDictionary 抛异常，且保存前校验应拦截。
        var editor = new RecipeEditorViewModel(doc, [flow], next => doc with { Recipe = next });
        Assert.False(editor.Save());

        // 实时编辑超长或含控制字符的配方名/产品名时，Validate 不得抛出 ArgumentException。
        editor.Name = new string('A', BurnInRecipe.MaxNameLength + 5);
        editor.ProductName = "产品\n含换行";
        editor.AddStage();
        Assert.False(editor.Save());
    }

    [Fact]
    public void InvalidChoiceParam_IsPreservedAcrossSiblingEdits_UntilValidChoiceIsPicked()
    {
        var loadOn = new PlanStep(FlowFunctions.Load.Code, false);
        var flow = new TestFlow(Guid.CreateVersion7(), "拉载流程", new StepPlan([loadOn, new PlanStep(FlowFunctions.Load.Code, true)]));
        var pack = new RecipeParameterPack(Guid.CreateVersion7(), "参数1", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
        {
            [loadOn.StepId] = new Dictionary<string, StepParamValue>
            {
                [StepParameters.LoadModeKey] = StepParamValue.FromText("BAD_MODE"),
                [StepParameters.LoadValueKey] = StepParamValue.FromNumber(2)
            }
        });
        var recipe = new BurnInRecipe("坏模式配方", "SP-X")
        {
            FlowId = flow.Id,
            ParameterPacks = [pack],
            ScheduleGroups = [new(Guid.CreateVersion7(), "组1", [new RecipeStage(pack.Id, StepParamValue.FromNumber(5), "min")])]
        };
        var doc = new RecipeDocument(Path.Combine(_root, "badmode.burnin"), recipe, DateTimeOffset.UtcNow);
        var editor = new RecipeEditorViewModel(doc, [flow], next => doc with { Recipe = next });

        var loadCard = Assert.Single(editor.StepParamCards);
        var modeEdit = loadCard.Setpoints[0];
        var valueEdit = loadCard.Setpoints[1];
        Assert.Equal(-1, modeEdit.ChoiceIndex);
        Assert.True(modeEdit.HasError);

        // 修改同卡片数值参数不得静默清空非法模式，仍应继续拦截保存。
        valueEdit.ValueText = "3.5";
        Assert.Equal("BAD_MODE", modeEdit.ToValue()?.Text);
        Assert.True(modeEdit.HasError);
        Assert.False(editor.Save());

        // 显式选择合法模式后清除非法值并允许保存。
        modeEdit.ChoiceIndex = 0;
        Assert.Equal("CC", modeEdit.ToValue()?.Text);
        Assert.False(modeEdit.HasError);
        Assert.True(editor.Save());
    }

    private sealed class NullSink : IBlackBoxSink
    {
        public ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default) => default;
        public ValueTask DisposeAsync() => default;
    }
}
