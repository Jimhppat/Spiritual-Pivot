using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

/// <summary>独立测试流程、参数包编辑器、时序编辑器与跨包孤立清理测试。</summary>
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
    public void ParameterPacksAndTimingStages_DecoupleParametersFromSchedule_WithValidationAndLiveTimeline()
    {
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        PlanStep powerOn = new("power"), loadOn = new("load"), hold = new("wait");
        var flow = new TestFlow(Guid.CreateVersion7(), "通用上下电拉载", new StepPlan([
            powerOn, loadOn, hold, new PlanStep("load", true), new PlanStep("power", true)
        ]));
        _flowStore.Create(flowDir, "common", flow);

        var recipesVm = new RecipePageViewModel(_recipeStore, _flowStore, recipeDir, flowDir);
        var doc = recipesVm.Create("p-main", "多阶段老化", "PSU-A", flow.Id);
        recipesVm.Edit(recipesVm.Items.Single());
        var editor = recipesVm.Editor!;

        // 参数编辑器：仅展示模块步骤（电源/电子负载），不包含任何时间步骤。
        var pack1 = editor.AddPack();
        Assert.Equal("参数1", pack1.Name);
        Assert.Equal(["#1 上电", "#2 拉载"], editor.StepParamCards.Select(c => c.StepBadge));

        var powerCard = editor.StepParamCards[0];
        powerCard.Setpoints[0].ValueText = "0";
        Assert.True(powerCard.Setpoints[0].HasError);
        Assert.False(editor.Save());

        powerCard.Setpoints[0].ValueText = "12";
        powerCard.Setpoints[1].ValueText = "5";
        powerCard.VoltageMin!.ValueText = "15";
        powerCard.VoltageMax!.ValueText = "12";
        Assert.True(powerCard.VoltageMin.HasError);
        Assert.False(editor.Save());

        powerCard.VoltageMin.ValueText = "11";
        powerCard.VoltageMax.ValueText = "13";
        powerCard.CurrentMin!.ValueText = "0";
        powerCard.CurrentMax!.ValueText = "6";

        var loadCard = editor.StepParamCards[1];
        loadCard.Setpoints[1].ValueText = "2.5";
        Assert.Equal(("CC", "A"), (loadCard.Setpoints[0].ChoiceCode, loadCard.Setpoints[1].Unit));
        loadCard.Setpoints[0].ChoiceIndex = 2;
        Assert.Equal(("CP", "W"), (loadCard.Setpoints[0].ChoiceCode, loadCard.Setpoints[1].Unit));

        // 时序编辑器：流程步骤时长独立于参数包，切换/增删参数包均不受影响。
        var waitCard = Assert.Single(editor.StepTimingCards);
        Assert.Equal("#3 保持 / 延时", waitCard.StepBadge);
        Assert.False(waitCard.HasLimits);
        waitCard.Setpoints[0].ValueText = "30";
        Assert.Equal(("s", "s"), (waitCard.Setpoints[1].ChoiceCode, waitCard.Setpoints[0].Unit));

        // 复制参数1 -> 改名为参数2，校验重名与空白拦截；同时验证 waitCard 值不受参数包切换影响。
        var pack2 = editor.DuplicatePack()!;
        pack2.Name = "参数1";
        Assert.True(pack2.HasError);
        Assert.False(editor.Save());
        pack2.Name = "   ";
        Assert.True(pack2.HasError);
        pack2.Name = "参数2";
        Assert.False(pack2.HasError);
        editor.StepParamCards[0].Setpoints[0].ValueText = "24";
        Assert.Equal("30", editor.StepTimingCards[0].Setpoints[0].ValueText);

        // 时序编辑器：阶段1 跑参数1 10分钟；阶段2 跑参数2 20分钟；阶段3 复用参数1 15分钟。
        editor.SelectTab(RecipeEditorTab.Schedule);
        Assert.True(editor.IsScheduleTab);
        var s1 = editor.AddStage();
        s1.SelectedPackIndex = 0;
        s1.DurationText = "10";
        var s2 = editor.AddStage();
        s2.SelectedPackIndex = 1;
        s2.DurationText = "20";
        var s3 = Assert.IsType<TimingStageEdit>(Assert.Single(editor.DuplicateSchedule()));
        s3.SelectedPackIndex = 0;
        s3.DurationText = "15";

        Assert.Equal((2700d, 30d), (editor.Timeline!.TotalDurationSeconds, editor.Timeline.FlowStepDurationSeconds));
        Assert.Equal("总时长：45m · 单次步骤时长 30s", editor.TimelineSummary);
        Assert.Equal((2, 1), (pack1.StageRefCount, pack2.StageRefCount));

        // 重命名参数包后，时序下拉、摘要与时间轴即时同步。
        pack1.Name = "低压工况";
        Assert.Equal("低压工况", s1.PackNames[0]);
        Assert.Equal("低压工况", editor.Timeline.Stages[0].PackName);

        // 被时序引用的参数包禁止删除。
        editor.SelectPack(pack1);
        Assert.False(editor.DeletePack());
        Assert.Contains("#1", editor.Message);

        // 上移/下移阶段顺序并保存落盘，核实参数包不含 wait 且 StepTimings 独立保存。
        editor.SelectSchedule(s2);
        Assert.True(editor.CanMoveScheduleUp);
        editor.MoveScheduleUp();
        Assert.Equal(new ScheduleNodeEdit[] { s2, s1, s3 }, editor.ScheduleRows);
        Assert.True(editor.Save());

        var reloaded = _recipeStore.Load(doc.FilePath).Recipe;
        Assert.Equal(["低压工况", "参数2"], reloaded.ParameterPacks.Select(p => p.Name));
        Assert.All(reloaded.ParameterPacks, p => Assert.False(p.StepParams.ContainsKey(hold.StepId)));
        Assert.Equal((30d, "s"), (reloaded.StepTimings[hold.StepId]["duration"].Number, reloaded.StepTimings[hold.StepId]["unit"].Text));
        Assert.Equal([(pack2.Id, 20d, "min", 1), (pack1.Id, 10d, "min", 1), (pack1.Id, 15d, "min", 1)],
            reloaded.Stages.OfType<RecipeStage>().Select(s => (s.PackId, s.Duration.Number!.Value, s.Unit, s.RepeatCount)));
    }

    [Fact]
    public void ScheduleLoops_StageRepeat_AndExternalTotalDuration_SupportGroupingValidationAndAutoClean()
    {
        var flowDir = Path.Combine(_root, "Flows");
        var recipeDir = Path.Combine(_root, "Recipes");
        var flow = new TestFlow(Guid.CreateVersion7(), "基础流程", new StepPlan([new PlanStep("power"), new PlanStep("power", true)]));
        _flowStore.Create(flowDir, "base", flow);

        var recipesVm = new RecipePageViewModel(_recipeStore, _flowStore, recipeDir, flowDir);
        var doc = recipesVm.Create("loop-recipe", "循环总时长", "PSU-L", flow.Id);
        recipesVm.Edit(recipesVm.Items.Single());
        var editor = recipesVm.Editor!;

        // 空时序设置外部总时长时必须拦截保存。
        editor.TotalDurationText = "60";
        Assert.True(editor.HasTotalDurationError);
        Assert.False(editor.Save());

        var pack1 = editor.AddPack();
        var pack2 = editor.AddPack();
        editor.SelectTab(RecipeEditorTab.Schedule);

        // 单段循环 5 次 × 10m = 50m；第二段 20m；组合为循环 × 2 = 140m。
        var s1 = editor.AddStage();
        s1.SelectedPackIndex = 0;
        s1.DurationText = "10";
        s1.RepeatText = "0";
        Assert.True(s1.IsRepeatInvalid);
        Assert.False(editor.Save());
        s1.RepeatText = "5";

        var s2 = editor.AddStage();
        s2.SelectedPackIndex = 1;
        s2.DurationText = "20";

        // Shift 连选两项并打包为循环，验证嵌套循环内参数包删除保护。
        editor.SelectSchedule(s1);
        editor.SelectSchedule(s2, extend: true);
        var loop = editor.GroupSchedule()!;
        Assert.Equal(2, loop.Count);
        Assert.Equal([loop, s1, s2], editor.ScheduleRows);
        Assert.Equal((0, 1, 1), (loop.Depth, s1.Depth, s2.Depth));
        Assert.Equal(8400d, editor.Timeline!.CycleDurationSeconds);

        // pack2 位于嵌套循环内，仍被保护不可删除。
        editor.SelectPack(pack2);
        Assert.False(editor.DeletePack());
        Assert.Contains("#2", editor.Message);

        // 外部总时长 200m（> 单轮 140m）自动回绕并截断，允许保存。
        editor.TotalDurationText = "200";
        Assert.False(editor.HasTotalDurationError);
        Assert.Equal(12000d, editor.Timeline.TotalDurationSeconds);
        Assert.Contains("单轮", editor.TimelineSummary);
        Assert.True(editor.Save());

        // 重开验证树形循环与总时长完整往返。
        recipesVm.CloseEditor();
        recipesVm.Edit(recipesVm.Items.Single());
        var reopened = recipesVm.Editor!;
        Assert.Equal("200", reopened.TotalDurationText);
        var reopenedLoop = Assert.IsType<TimingLoopEdit>(reopened.ScheduleRows[0]);
        Assert.Equal(2, reopenedLoop.Count);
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
    public void MissingFlowAndCrossPackOrphans_AreSurfaced_CleanedAcrossAllPacks_AndReboundSafely()
    {
        PlanStep powerOn = new("power"), removedLoad = new("load"), activeWait = new("wait"), removedWait = new("wait");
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
            [removedLoad.StepId] = new Dictionary<string, StepParamValue> { ["mode"] = StepParamValue.FromText("CC"), ["value"] = StepParamValue.FromNumber(4) }
        });
        var recipe = new BurnInRecipe("旧配方", "SP-Old")
        {
            FlowId = flowId,
            ParameterPacks = [p1, p2],
            StepTimings = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [activeWait.StepId] = new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(15), ["unit"] = StepParamValue.FromText("s") },
                [removedWait.StepId] = new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(5), ["unit"] = StepParamValue.FromText("s") }
            },
            Stages = [new RecipeStage(p1.Id, StepParamValue.FromNumber(10), "min")]
        };

        // 边界严格拦截：参数包禁止存放 wait 步骤，StepTimings 禁止存放模块步骤。
        var crossRecipe = new BurnInRecipe("错位", "SP-X")
        {
            FlowId = flowId,
            ParameterPacks = [new(Guid.CreateVersion7(), "参数1", new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [activeWait.StepId] = new Dictionary<string, StepParamValue> { ["duration"] = StepParamValue.FromNumber(5), ["unit"] = StepParamValue.FromText("s") }
            })],
            StepTimings = new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [powerOn.StepId] = new Dictionary<string, StepParamValue> { ["voltage"] = StepParamValue.FromNumber(12) }
            }
        };
        var crossAnalysis = RecipeParameterAnalysis.Run(crossRecipe, updatedFlow);
        Assert.Contains(crossAnalysis.Problems, p => p.PackId is not null && p.Message.Contains("时序编辑器"));
        Assert.Contains(crossAnalysis.Problems, p => p.PackId is null && p.StepId == powerOn.StepId && p.Message.Contains("参数编辑器"));

        // 流程缺失时拦截保存，重选流程并清理失效参数后保存成功。
        var doc1 = _recipeStore.Create(_root, "missing", recipe);
        var missingEditor = new RecipeEditorViewModel(doc1, [otherFlow], next => _recipeStore.Save(doc1.FilePath, next));
        Assert.True(missingEditor.IsFlowMissing);
        Assert.False(missingEditor.Save());
        missingEditor.SelectFlow(otherFlow.Id);
        Assert.False(missingEditor.IsFlowMissing);
        Assert.True(missingEditor.HasOrphanParams);
        missingEditor.ClearOrphanParams();
        Assert.False(missingEditor.HasOrphanParams);
        Assert.True(missingEditor.Save());

        // 流程删步骤后，ClearOrphanParams 一次性清理全部参数包与 StepTimings 中的孤立 StepId，同时保留有效配置。
        var doc2 = _recipeStore.Create(_root, "orphan", recipe);
        var orphanEditor = new RecipeEditorViewModel(doc2, [updatedFlow], next => _recipeStore.Save(doc2.FilePath, next));
        Assert.True(orphanEditor.HasOrphanParams);
        Assert.False(orphanEditor.Save());
        orphanEditor.ClearOrphanParams();
        Assert.False(orphanEditor.HasOrphanParams);
        Assert.True(orphanEditor.Save());

        var reloaded = _recipeStore.Load(doc2.FilePath).Recipe;
        Assert.Equal(12d, reloaded.ParameterPacks[0].StepParams[powerOn.StepId]["voltage"].Number);
        Assert.False(reloaded.ParameterPacks[0].StepParams.ContainsKey(removedLoad.StepId));
        Assert.Empty(reloaded.ParameterPacks[1].StepParams);
        Assert.Equal(15d, reloaded.StepTimings[activeWait.StepId]["duration"].Number);
        Assert.False(reloaded.StepTimings.ContainsKey(removedWait.StepId));
    }

    private sealed class NullSink : IBlackBoxSink
    {
        public ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default) => default;
        public ValueTask DisposeAsync() => default;
    }
}
