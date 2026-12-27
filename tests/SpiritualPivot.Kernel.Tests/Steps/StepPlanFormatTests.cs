using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

public sealed class StepPlanFormatTests : IDisposable
{
    private const string FlowIdText = "01950000-0000-7000-8000-000000000001";
    private const string PowerOnIdText = "01950000-0000-7000-8000-000000000011";
    private const string LoadOnIdText = "01950000-0000-7000-8000-000000000012";
    private const string WaitIdText = "01950000-0000-7000-8000-000000000015";
    private const string HoldIdText = "01950000-0000-7000-8000-000000000016";
    private const string PlcOnIdText = "01950000-0000-7000-8000-000000000017";
    private const string PlcOffIdText = "01950000-0000-7000-8000-000000000018";
    private const string LoadOffIdText = "01950000-0000-7000-8000-000000000013";
    private const string PowerOffIdText = "01950000-0000-7000-8000-000000000014";
    private const string Pack1IdText = "01950000-0000-7000-8000-000000000101";
    private const string Pack2IdText = "01950000-0000-7000-8000-000000000102";
    private const string Group1IdText = "01950000-0000-7000-8000-000000000201";
    private const string Group2IdText = "01950000-0000-7000-8000-000000000202";

    private const string GoodFlow = $$"""
        {
          "version": 1,
          "id": "{{FlowIdText}}",
          "name": "标准上下电拉载",
          "steps": [
            {"id":"{{PlcOnIdText}}","function":"plc"},
            {"id":"{{PowerOnIdText}}","function":"power"},
            {"repeat":3,"items":[{"id":"{{LoadOnIdText}}","function":"load"},{"id":"{{WaitIdText}}","function":"wait","duration":500,"unit":"ms"},{"id":"{{LoadOffIdText}}","function":"load","end":true}]},
            {"id":"{{HoldIdText}}","function":"hold"},
            {"id":"{{PowerOffIdText}}","function":"power","end":true},
            {"id":"{{PlcOffIdText}}","function":"plc","end":true}
          ]
        }
        """;

    private const string LegacyRecipeV2 = $$"""
        {
          "version": 2,
          "name": "A",
          "productName": "B",
          "flowId": "{{FlowIdText}}",
          "parameterPacks": [
            {
              "id": "{{Pack1IdText}}",
              "name": "参数1",
              "stepParams": {
                "{{PowerOnIdText}}": {"voltage":12,"currentLimit":5}
              }
            }
          ],
          "stepTimings": {"{{WaitIdText}}": {"duration":60,"unit":"s"} },
          "totalDuration": {"duration":2,"unit":"h"},
          "stages": [
            {"packId":"{{Pack1IdText}}","duration":10,"unit":"min","repeat":2}
          ]
        }
        """;

    private const string GoodRecipeV3 = $$"""
        {
          "version": 3,
          "name": "A",
          "productName": "B",
          "flowId": "{{FlowIdText}}",
          "parameterPacks": [
            {
              "id": "{{Pack1IdText}}",
              "name": "参数1",
              "stepParams": {
                "{{PowerOnIdText}}": {"voltage":12,"currentLimit":5,"voltageMin":11,"voltageMax":13,"currentMin":0,"currentMax":6},
                "{{LoadOnIdText}}": {"mode":"CC","value":2.5,"voltageMin":10,"voltageMax":14,"currentMin":1,"currentMax":3}
              }
            },
            {
              "id": "{{Pack2IdText}}",
              "name": "参数2",
              "stepParams": {
                "{{PowerOnIdText}}": {"voltage":24,"currentLimit":8}
              }
            }
          ],
          "totalDuration": {"duration":4,"unit":"h"},
          "scheduleGroups": [
            {
              "id": "{{Group1IdText}}",
              "name": "预热组",
              "items": [
                {"packId":"{{Pack1IdText}}","duration":10,"unit":"min","repeat":2}
              ]
            },
            {
              "id": "{{Group2IdText}}",
              "name": "主老化组",
              "totalDuration": {"duration":60,"unit":"min"},
              "items": [
                {"repeat":3,"items":[{"packId":"{{Pack2IdText}}","duration":20,"unit":"min"},{"packId":"{{Pack1IdText}}","duration":5,"unit":"min"}]}
              ]
            }
          ]
        }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.Formats.").FullName;
    private readonly TestFlowStore _flowStore = new();
    private readonly BurnInRecipeStore _recipeStore = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TestFlow_RoundTripsDelayAsVersionOne_AndOpensLegacyWaitWithoutDelay()
    {
        var flow = LoadFlow(GoodFlow);
        Assert.Equal((Guid.Parse(FlowIdText), "标准上下电拉载"), (flow.Id, flow.Name));
        var (plcOn, first, loop, hold, last, plcOff) = (
            (PlanStep)flow.Plan.Items[0], (PlanStep)flow.Plan.Items[1], (PlanLoop)flow.Plan.Items[2],
            (PlanStep)flow.Plan.Items[3], (PlanStep)flow.Plan.Items[4], (PlanStep)flow.Plan.Items[5]);
        var wait = (PlanStep)loop.Items[1];
        Assert.Equal((Guid.Parse(PlcOnIdText), "plc", false, (StepDelay?)null), (plcOn.StepId, plcOn.FunctionCode, plcOn.IsEnd, plcOn.Delay));
        Assert.Equal((Guid.Parse(PowerOnIdText), "power", false, (StepDelay?)null), (first.StepId, first.FunctionCode, first.IsEnd, first.Delay));
        Assert.Equal((Guid.Parse(WaitIdText), "wait", 500d, "ms"), (wait.StepId, wait.FunctionCode, wait.Delay!.Duration.Number, wait.Delay.Unit));
        Assert.Equal((Guid.Parse(HoldIdText), "hold", false, (StepDelay?)null), (hold.StepId, hold.FunctionCode, hold.IsEnd, hold.Delay));
        Assert.Equal((Guid.Parse(PowerOffIdText), "power", true), (last.StepId, last.FunctionCode, last.IsEnd));
        Assert.Equal((Guid.Parse(PlcOffIdText), "plc", true), (plcOff.StepId, plcOff.FunctionCode, plcOff.IsEnd));

        var savedPath = _flowStore.Create(_root, "std", flow).FilePath;
        Assert.Equal(Compact(GoodFlow), Compact(File.ReadAllText(savedPath)));

        // 旧版不含 duration 的 wait 步骤仍可正常打开，交由内核校验提示填写。
        var legacyWait = LoadFlow(GoodFlow.Replace(",\"duration\":500,\"unit\":\"ms\"", ""));
        Assert.Null(((PlanStep)((PlanLoop)legacyWait.Plan.Items[2]).Items[1]).Delay);
        Assert.Contains("请填写延时时长。", StepPlanAnalysis.Run(legacyWait.Plan).Problems.Select(p => p.Message));

        // 仅填 duration 省略 unit 时默认按秒读取；支持 s 与旧版 min/h 单位。
        var defaultSec = LoadFlow(GoodFlow.Replace(",\"unit\":\"ms\"", ""));
        Assert.Equal((500d, "s"), (
            ((PlanStep)((PlanLoop)defaultSec.Plan.Items[2]).Items[1]).Delay!.Duration.Number,
            ((PlanStep)((PlanLoop)defaultSec.Plan.Items[2]).Items[1]).Delay!.Unit));
        var legacyMin = LoadFlow(GoodFlow.Replace("\"duration\":500,\"unit\":\"ms\"", "\"duration\":2,\"unit\":\"min\""));
        Assert.Equal((2d, "min"), (
            ((PlanStep)((PlanLoop)legacyMin.Plan.Items[2]).Items[1]).Delay!.Duration.Number,
            ((PlanStep)((PlanLoop)legacyMin.Plan.Items[2]).Items[1]).Delay!.Unit));
        // 显式非默认接触器类型往返保存，默认主电源接触器省略 contactor 字段以兼容旧版。
        var typedFlow = new TestFlow(Guid.Parse(FlowIdText), "双接触器流程", new StepPlan([
            new PlanStep("plc", false, contactor: "main_power"),
            new PlanStep("plc", false, contactor: "load_output"),
            new PlanStep("plc", true, contactor: "load_output"),
            new PlanStep("plc", true, contactor: "main_power")
        ]));
        var typedPath = _flowStore.Create(_root, "typed", typedFlow).FilePath;
        var typedJson = File.ReadAllText(typedPath);
        Assert.DoesNotContain("\"main_power\"", typedJson);
        Assert.Contains("\"contactor\": \"load_output\"", typedJson);
        var reloadedTyped = _flowStore.Load(typedPath).Flow;
        Assert.Equal(["main_power", "load_output"], reloadedTyped.Plan.UsedPlcContactors().Select(t => t.Code));
        Assert.Null(((PlanStep)reloadedTyped.Plan.Items[0]).Contactor);
        Assert.Equal("load_output", ((PlanStep)reloadedTyped.Plan.Items[1]).Contactor);
    }

    [Fact]
    public void RecipeV3ScheduleGroups_RoundTrips_AndLegacyV2LoadsIntoDefaultGroup()
    {
        var recipe = LoadRecipe(GoodRecipeV3);
        Assert.Equal((Guid.Parse(FlowIdText), 2, 2), (recipe.FlowId, recipe.ParameterPacks.Count, recipe.ScheduleGroups.Count));
        Assert.Equal((4d, "h"), (recipe.TotalDuration!.Duration.Number, recipe.TotalDuration.Unit));
        Assert.Equal(("预热组", (RecipeDuration?)null), (recipe.ScheduleGroups[0].Name, recipe.ScheduleGroups[0].TotalDuration));
        Assert.Equal(("主老化组", 60d, "min"), (
            recipe.ScheduleGroups[1].Name,
            recipe.ScheduleGroups[1].TotalDuration!.Duration.Number,
            recipe.ScheduleGroups[1].TotalDuration!.Unit));

        var savedPath = _recipeStore.Create(_root, "r3", recipe).FilePath;
        Assert.Equal(Compact(GoodRecipeV3), Compact(File.ReadAllText(savedPath)));

        // 兼容读取 v2：stages 自动装入“时序组 1”，校验并忽略旧 stepTimings，保留总时长。
        var legacy = LoadRecipe(LegacyRecipeV2);
        Assert.Equal((Guid.Parse(FlowIdText), 2d, "h"), (legacy.FlowId, legacy.TotalDuration!.Duration.Number, legacy.TotalDuration.Unit));
        var wrappedGroup = Assert.Single(legacy.ScheduleGroups);
        Assert.Equal("时序组 1", wrappedGroup.Name);
        var wrappedStage = Assert.IsType<RecipeStage>(Assert.Single(wrappedGroup.Items));
        Assert.Equal((Guid.Parse(Pack1IdText), 10d, "min", 2), (wrappedStage.PackId, wrappedStage.Duration.Number, wrappedStage.Unit, wrappedStage.RepeatCount));

        // v2 含损坏 stepTimings 仍 fail-fast 报错。
        Assert.Contains("必须为 JSON 对象", Assert.Throws<InvalidDataException>(() =>
            LoadRecipe(LegacyRecipeV2.Replace($"\"stepTimings\": {{\"{WaitIdText}\": {{\"duration\":60,\"unit\":\"s\"}} }}", "\"stepTimings\": []"))).Message);
    }

    [Fact]
    public void BoundRecipeWithoutPacksOrGroups_OmitsOptionalArrays_AndUnboundStaysVersionOne()
    {
        var v1 = _recipeStore.Create(_root, "v1", new BurnInRecipe("配方", "产品"));
        var v1Text = File.ReadAllText(v1.FilePath);
        Assert.Contains("\"version\": 1", v1Text);
        Assert.Null(_recipeStore.Load(v1.FilePath).Recipe.FlowId);

        var flowId = Guid.Parse(FlowIdText);
        var v3Empty = _recipeStore.Create(_root, "v3empty", new BurnInRecipe("配方", "产品") { FlowId = flowId });
        var v3Text = File.ReadAllText(v3Empty.FilePath);
        Assert.Contains("\"version\": 3", v3Text);
        Assert.DoesNotContain("\"parameterPacks\"", v3Text);
        Assert.DoesNotContain("\"scheduleGroups\"", v3Text);
        Assert.DoesNotContain("\"stepTimings\"", v3Text);
        var reloaded = _recipeStore.Load(v3Empty.FilePath).Recipe;
        Assert.Equal(flowId, reloaded.FlowId);
        Assert.Empty(reloaded.ParameterPacks);
        Assert.Empty(reloaded.ScheduleGroups);

        // 超过 10 层嵌套直接拒绝。
        var nested = "{\"packId\":\"" + Pack1IdText + "\",\"duration\":1,\"unit\":\"min\"}";
        for (var i = 0; i <= StepPlanAnalysis.MaxDepth; i++) nested = $"{{\"repeat\":2,\"items\":[{nested}]}}";
        var tooDeep = $$"""{"version":3,"name":"D","productName":"P","flowId":"{{FlowIdText}}","scheduleGroups":[{"id":"{{Group1IdText}}","name":"组1","items":[{{nested}}]}]}""";
        Assert.Contains("超过 10 层", Assert.Throws<InvalidDataException>(() => LoadRecipe(tooDeep)).Message);
    }

    [Fact]
    public void UnknownCodeAndWrongOrderInFlow_StillOpen_AndAreReportedByKernel()
    {
        var edited = GoodFlow.Replace(",\"end\":true", "")
            .Replace("\"function\":\"load\"", "\"function\":\"legacy_fan\"");
        var flow = LoadFlow(edited);
        Assert.Equal(
            ["不支持的功能“legacy_fan”。", "不支持的功能“legacy_fan”。", "前一次“上电”还没有“下电”。", "前一次“吸合 · 主电源接触器”还没有“断开 · 主电源接触器”。", "缺少“断开 · 主电源接触器”。", "缺少“下电”。"],
            StepPlanAnalysis.Run(flow.Plan).Problems.Select(item => item.Message));
    }

    [Theory]
    [InlineData("\"function\":\"power\"", "\"function\":\"\"", "不能为空或包含控制字符")]
    [InlineData("\"function\":\"power\"", "\"function\":123", "必须为字符串")]
    [InlineData($"\"id\":\"{PowerOnIdText}\"", "\"id\":\"not-a-uuid\"", "必须为标准 UUID")]
    [InlineData($"\"id\":\"{PowerOnIdText}\"", "\"id\":\"00000000-0000-0000-0000-000000000000\"", "步骤标识不能为空")]
    [InlineData("\"function\":\"power\"", "\"function\":\"power\",\"params\":{\"voltage\":12}", "步骤包含未知字段“params”")]
    [InlineData("\"function\":\"power\"", "\"function\":\"power\",\"duration\":500,\"unit\":\"ms\"", "不支持延时字段")]
    [InlineData("\"function\":\"wait\",\"duration\":500,\"unit\":\"ms\"", "\"function\":\"wait\",\"end\":true,\"duration\":500,\"unit\":\"ms\"", "不支持延时字段")]
    [InlineData("\"function\":\"plc\"", "\"function\":\"plc\",\"duration\":500,\"unit\":\"ms\"", "不支持延时字段")]
    [InlineData("\"function\":\"plc\"", "\"function\":\"plc\",\"contactor\":\"bogus\"", "不支持的接触器类型")]
    [InlineData("\"function\":\"power\"", "\"function\":\"power\",\"contactor\":\"main_power\"", "不支持接触器类型字段")]
    [InlineData("\"function\":\"hold\"", "\"function\":\"hold\",\"duration\":10,\"unit\":\"s\"", "不支持延时字段")]
    [InlineData("\"duration\":500", "\"duration\":\"500\"", "必须为有限数值")]
    [InlineData("\"duration\":500", "\"duration\":0", "必须大于 0")]
    [InlineData("\"unit\":\"ms\"", "\"unit\":\"us\"", "不支持的时间单位")]
    [InlineData("\"end\":true", "\"end\":1", "必须为 true 或 false")]
    [InlineData("\"repeat\":3", "\"repeat\":0", "循环次数必须为正整数")]
    [InlineData("\"repeat\":3", "\"repeat\":1.5", "必须为整数")]
    [InlineData("\"repeat\":3,", "\"repeat\":3,\"repeat\":4,", "重复的“repeat”")]
    [InlineData("\"version\": 1", "\"version\": 2", "升级软件")]
    public void HandwrittenFlowMistakes_AreExplained(string original, string changed, string reason)
    {
        Assert.Contains(original, GoodFlow);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => LoadFlow(GoodFlow.Replace(original, changed))).Message);
    }

    [Theory]
    [InlineData($"\"flowId\": \"{FlowIdText}\"", "\"flowId\": \"bad-id\"", "必须为标准 UUID")]
    [InlineData($"\"flowId\": \"{FlowIdText}\"", "\"flowId\": \"00000000-0000-0000-0000-000000000000\"", "测试流程标识不能为空")]
    [InlineData("\"parameterPacks\": [", "\"stepTimings\": {}, \"parameterPacks\": [", "未知字段“stepTimings”")]
    [InlineData("\"parameterPacks\": [", "\"stages\": [], \"parameterPacks\": [", "未知字段“stages”")]
    [InlineData("\"parameterPacks\": [", "\"stepParams\": {}, \"parameterPacks\": [", "未知字段“stepParams”")]
    [InlineData($"\"id\": \"{Pack2IdText}\"", $"\"id\": \"{Pack1IdText}\"", "重复的标识")]
    [InlineData($"\"id\": \"{Group2IdText}\"", $"\"id\": \"{Group1IdText}\"", "重复的标识")]
    [InlineData("\"name\": \"预热组\"", "\"name\": \"  \"", "时序组名称不能为空")]
    [InlineData("\"items\": [\n        {\"packId\":\"" + Pack1IdText + "\",\"duration\":10,\"unit\":\"min\",\"repeat\":2}\n      ]", "\"items\": []", "不能为空")]
    [InlineData("\"repeat\":2", "\"repeat\":0", "正整数")]
    [InlineData("\"repeat\":2", "\"repeat\":1.5", "必须为整数")]
    [InlineData("\"unit\":\"h\"", "\"unit\":\"ms\"", "总测试时长")]
    [InlineData("\"duration\":20", "\"duration\":\"20\"", "必须为有限数值")]
    [InlineData("\"voltage\":12", "\"voltage\":true", "必须为有限数值或字符串")]
    [InlineData("\"version\": 3", "\"version\": 4", "升级软件")]
    public void HandwrittenRecipeV3Mistakes_AreExplained(string original, string changed, string reason)
    {
        var source = GoodRecipeV3.ReplaceLineEndings("\n");
        Assert.Contains(original, source);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => LoadRecipe(source.Replace(original, changed))).Message);
    }

    [Fact]
    public void StageDurationOverflowInHours_ThrowsInvalidDataExceptionOnRead()
    {
        var overflow = GoodRecipeV3.Replace("\"duration\":20,\"unit\":\"min\"", "\"duration\":1e308,\"unit\":\"h\"");
        Assert.NotEqual(GoodRecipeV3, overflow);
        Assert.Contains("超出可计算范围", Assert.Throws<InvalidDataException>(() => LoadRecipe(overflow)).Message);
    }

    [Fact]
    public void WriteParamMap_RejectsBlankOrControlCharactersOnSave()
    {
        var flowId = Guid.Parse(FlowIdText);
        var stepId = Guid.Parse(PowerOnIdText);
        var badKeyPack = new RecipeParameterPack(Guid.CreateVersion7(), "坏键",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [stepId] = new Dictionary<string, StepParamValue> { ["bad\nkey"] = StepParamValue.FromNumber(1) }
            });
        var badValPack = new RecipeParameterPack(Guid.CreateVersion7(), "坏值",
            new Dictionary<Guid, IReadOnlyDictionary<string, StepParamValue>>
            {
                [stepId] = new Dictionary<string, StepParamValue> { ["mode"] = StepParamValue.FromText("CC\0") }
            });

        Assert.Throws<InvalidDataException>(() => _recipeStore.Create(_root, "bad-key",
            new BurnInRecipe("配方", "产品") { FlowId = flowId, ParameterPacks = [badKeyPack] }));
        Assert.Throws<InvalidDataException>(() => _recipeStore.Create(_root, "bad-val",
            new BurnInRecipe("配方", "产品") { FlowId = flowId, ParameterPacks = [badValPack] }));
    }

    private TestFlow LoadFlow(string text)
    {
        var path = Path.Combine(_root, "x.flow");
        File.WriteAllText(path, text);
        return _flowStore.Load(path).Flow;
    }

    private BurnInRecipe LoadRecipe(string text)
    {
        var path = Path.Combine(_root, "x.burnin");
        File.WriteAllText(path, text);
        return _recipeStore.Load(path).Recipe;
    }

    private static string Compact(string value) => string.Concat(value.Where(ch => !char.IsWhiteSpace(ch)));
}
