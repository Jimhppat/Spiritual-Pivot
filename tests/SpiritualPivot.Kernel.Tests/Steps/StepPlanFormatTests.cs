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
    private const string LoadOffIdText = "01950000-0000-7000-8000-000000000013";
    private const string PowerOffIdText = "01950000-0000-7000-8000-000000000014";
    private const string Pack1IdText = "01950000-0000-7000-8000-000000000101";
    private const string Pack2IdText = "01950000-0000-7000-8000-000000000102";

    private const string GoodFlow = $$"""
        {
          "version": 1,
          "id": "{{FlowIdText}}",
          "name": "标准上下电拉载",
          "steps": [
            {"id":"{{PowerOnIdText}}","function":"power"},
            {"repeat":3,"items":[{"id":"{{LoadOnIdText}}","function":"load"},{"id":"{{WaitIdText}}","function":"wait"},{"id":"{{LoadOffIdText}}","function":"load","end":true}]},
            {"id":"{{PowerOffIdText}}","function":"power","end":true}
          ]
        }
        """;

    private const string GoodRecipeV2 = $$"""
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
          "stepTimings": {"{{WaitIdText}}": {"duration":60,"unit":"s"} },
          "stages": [
            {"packId":"{{Pack1IdText}}","duration":10,"unit":"min"},
            {"packId":"{{Pack2IdText}}","duration":20,"unit":"min"},
            {"packId":"{{Pack1IdText}}","duration":15,"unit":"min"}
          ]
        }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.Formats.").FullName;
    private readonly TestFlowStore _flowStore = new();
    private readonly BurnInRecipeStore _recipeStore = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TestFlow_RoundTripsAsVersionOne()
    {
        var flow = LoadFlow(GoodFlow);
        Assert.Equal((Guid.Parse(FlowIdText), "标准上下电拉载"), (flow.Id, flow.Name));
        var (first, loop, last) = ((PlanStep)flow.Plan.Items[0], (PlanLoop)flow.Plan.Items[1], (PlanStep)flow.Plan.Items[2]);
        Assert.Equal((Guid.Parse(PowerOnIdText), "power", false), (first.StepId, first.FunctionCode, first.IsEnd));
        Assert.Equal((Guid.Parse(PowerOffIdText), "power", true), (last.StepId, last.FunctionCode, last.IsEnd));
        Assert.Equal((3, Guid.Parse(LoadOnIdText), "load"), (loop.Count, ((PlanStep)loop.Items[0]).StepId, ((PlanStep)loop.Items[0]).FunctionCode));

        var savedPath = _flowStore.Create(_root, "std", flow).FilePath;
        Assert.Equal(Compact(GoodFlow), Compact(File.ReadAllText(savedPath)));
    }

    [Fact]
    public void RecipeWithParameterPacksAndStages_RoundTripsAsVersionTwo()
    {
        var recipe = LoadRecipe(GoodRecipeV2);
        Assert.Equal(Guid.Parse(FlowIdText), recipe.FlowId);
        Assert.Equal(2, recipe.ParameterPacks.Count);
        Assert.Equal(3, recipe.Stages.Count);

        var p1 = recipe.ParameterPacks[0];
        var power = p1.StepParams[Guid.Parse(PowerOnIdText)];
        var load = p1.StepParams[Guid.Parse(LoadOnIdText)];
        var wait = recipe.StepTimings[Guid.Parse(WaitIdText)];
        Assert.Equal(("参数1", 12d, 5d, 11d, 13d, 0d, 6d), (
            p1.Name, power["voltage"].Number, power["currentLimit"].Number,
            power["voltageMin"].Number, power["voltageMax"].Number,
            power["currentMin"].Number, power["currentMax"].Number));
        Assert.Equal(("CC", 2.5d, 60d, "s"), (load["mode"].Text, load["value"].Number, wait["duration"].Number, wait["unit"].Text));
        Assert.Equal(
            [(Guid.Parse(Pack1IdText), 10d, "min", 1), (Guid.Parse(Pack2IdText), 20d, "min", 1), (Guid.Parse(Pack1IdText), 15d, "min", 1)],
            recipe.Stages.OfType<RecipeStage>().Select(s => (s.PackId, s.Duration.Number!.Value, s.Unit, s.RepeatCount)));

        var savedPath = _recipeStore.Create(_root, "r2", recipe).FilePath;
        Assert.Equal(Compact(GoodRecipeV2), Compact(File.ReadAllText(savedPath)));
    }

    [Fact]
    public void RecipeWithStageRepeatNestedLoopsAndTotalDuration_RoundTripsAndRejectsInvalidJson()
    {
        var pack1Id = Guid.Parse(Pack1IdText);
        var pack2Id = Guid.Parse(Pack2IdText);
        var recipe = new BurnInRecipe("循环总时长配方", "PSU-Loop")
        {
            FlowId = Guid.Parse(FlowIdText),
            ParameterPacks = [new(pack1Id, "参数1"), new(pack2Id, "参数2")],
            TotalDuration = new(StepParamValue.FromNumber(4), "h"),
            Stages =
            [
                new RecipeStage(pack1Id, StepParamValue.FromNumber(10), "min", RepeatCount: 5),
                new RecipeStageLoop(3, [
                    new RecipeStage(pack2Id, StepParamValue.FromNumber(20), "min"),
                    new RecipeStage(pack1Id, StepParamValue.FromNumber(5), "min", RepeatCount: 2)
                ])
            ]
        };

        var path = _recipeStore.Create(_root, "looped", recipe).FilePath;
        var text = File.ReadAllText(path);
        Assert.Contains("\"totalDuration\"", text);
        Assert.Contains("\"repeat\": 5", text);
        Assert.Contains("\"items\"", text);

        var loaded = _recipeStore.Load(path).Recipe;
        Assert.Equal((4d, "h"), (loaded.TotalDuration!.Duration.Number, loaded.TotalDuration.Unit));
        var first = Assert.IsType<RecipeStage>(loaded.Stages[0]);
        Assert.Equal((pack1Id, 10d, "min", 5), (first.PackId, first.Duration.Number, first.Unit, first.RepeatCount));
        var loop = Assert.IsType<RecipeStageLoop>(loaded.Stages[1]);
        Assert.Equal((3, 2), (loop.Count, loop.Items.Count));
        Assert.Equal(1, Assert.IsType<RecipeStage>(loop.Items[0]).RepeatCount);
        Assert.Equal(2, Assert.IsType<RecipeStage>(loop.Items[1]).RepeatCount);

        // 严格拒绝非法循环次数、小数 repeat、空 items、超深嵌套与非法总时长。
        Assert.Contains("正整数", Assert.Throws<InvalidDataException>(() => LoadRecipe(text.Replace("\"repeat\": 5", "\"repeat\": 0"))).Message);
        Assert.Contains("必须为整数", Assert.Throws<InvalidDataException>(() => LoadRecipe(text.Replace("\"repeat\": 5", "\"repeat\": 1.5"))).Message);
        Assert.Contains("正整数", Assert.Throws<InvalidDataException>(() => LoadRecipe(text.Replace("\"repeat\": 3", "\"repeat\": 0"))).Message);
        Assert.Contains("不能为空", Assert.Throws<InvalidDataException>(() => LoadRecipe(GoodRecipeV2.Replace(
            $"\"{Pack1IdText}\",\"duration\":10,\"unit\":\"min\"", $"\"{Pack1IdText}\",\"duration\":10,\"unit\":\"min\"").Replace(
            $"\"stages\": [", $"\"stages\": [{{\"repeat\":2,\"items\":[]}},"))).Message);
        Assert.Contains("总测试时长", Assert.Throws<InvalidDataException>(() => LoadRecipe(text.Replace("\"unit\": \"h\"", "\"unit\": \"ms\""))).Message);

        // 超过 10 层嵌套直接拒绝。
        var nested = "{\"packId\":\"" + Pack1IdText + "\",\"duration\":1,\"unit\":\"min\"}";
        for (var i = 0; i <= StepPlanAnalysis.MaxDepth; i++) nested = $"{{\"repeat\":2,\"items\":[{nested}]}}";
        var tooDeep = $$"""{"version":2,"name":"D","productName":"P","flowId":"{{FlowIdText}}","stages":[{{nested}}]}""";
        Assert.Contains("超过 10 层", Assert.Throws<InvalidDataException>(() => LoadRecipe(tooDeep)).Message);
    }

    [Fact]
    public void BoundRecipeWithoutPacksOrStages_OmitsOptionalArrays_AndUnboundStaysVersionOne()
    {
        var v1 = _recipeStore.Create(_root, "v1", new BurnInRecipe("配方", "产品"));
        var v1Text = File.ReadAllText(v1.FilePath);
        Assert.Contains("\"version\": 1", v1Text);
        Assert.Null(_recipeStore.Load(v1.FilePath).Recipe.FlowId);

        var flowId = Guid.Parse(FlowIdText);
        var v2Empty = _recipeStore.Create(_root, "v2empty", new BurnInRecipe("配方", "产品") { FlowId = flowId });
        var v2Text = File.ReadAllText(v2Empty.FilePath);
        Assert.Contains("\"version\": 2", v2Text);
        Assert.DoesNotContain("\"parameterPacks\"", v2Text);
        Assert.DoesNotContain("\"stepTimings\"", v2Text);
        Assert.DoesNotContain("\"stages\"", v2Text);
        var reloaded = _recipeStore.Load(v2Empty.FilePath).Recipe;
        Assert.Equal(flowId, reloaded.FlowId);
        Assert.Empty(reloaded.ParameterPacks);
        Assert.Empty(reloaded.StepTimings);
        Assert.Empty(reloaded.Stages);
    }

    /// <summary>未知功能码和顺序错误的流程文件照常打开，由内核校验标错。</summary>
    [Fact]
    public void UnknownCodeAndWrongOrderInFlow_StillOpen_AndAreReportedByKernel()
    {
        var edited = GoodFlow.Replace(",\"end\":true", "").Replace("\"repeat\":3", "\"repeat\":0")
            .Replace("\"function\":\"load\"", "\"function\":\"legacy_fan\"");
        var flow = LoadFlow(edited);
        Assert.Equal(
            ["循环次数应为正整数。", "不支持的功能“legacy_fan”。", "不支持的功能“legacy_fan”。", "前一次“上电”还没有“下电”。", "缺少“下电”。"],
            StepPlanAnalysis.Run(flow.Plan).Problems.Select(item => item.Message));
    }

    [Theory]
    [InlineData("\"function\":\"power\"", "\"function\":\"\"", "不能为空或包含控制字符")]
    [InlineData("\"function\":\"power\"", "\"function\":123", "必须为字符串")]
    [InlineData($"\"id\":\"{PowerOnIdText}\"", "\"id\":\"not-a-uuid\"", "必须为标准 UUID")]
    [InlineData("\"function\":\"power\"", "\"function\":\"power\",\"params\":{\"voltage\":12}", "步骤包含未知字段“params”")]
    [InlineData("\"end\":true", "\"end\":1", "必须为 true 或 false")]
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
    [InlineData("\"parameterPacks\": [", "\"stepParams\": {}, \"parameterPacks\": [", "未知字段“stepParams”")]
    [InlineData("\"parameterPacks\": [", "\"steps\": [], \"parameterPacks\": [", "未知字段“steps”")]
    [InlineData("\"parameterPacks\": [", "\"sealed\": true, \"parameterPacks\": [", "未知字段“sealed”")]
    [InlineData($"\"id\": \"{Pack2IdText}\"", $"\"id\": \"{Pack1IdText}\"", "重复的标识")]
    [InlineData("\"name\": \"参数2\"", "\"name\": \"  \"", "参数包名称不能为空")]
    [InlineData($"\"packId\":\"{Pack2IdText}\"", "\"packId\":\"not-a-uuid\"", "必须为标准 UUID")]
    [InlineData("\"duration\":20", "\"duration\":\"20\"", "必须为有限数值")]
    [InlineData("\"voltage\":12", "\"voltage\":true", "必须为有限数值或字符串")]
    [InlineData("\"voltage\":12,\"currentLimit\":5", "\"voltage\":12,\"voltage\":24", "重复的“voltage”")]
    [InlineData($"\"{PowerOnIdText}\":", "\"bad-step-id\":", "必须为非空标准 UUID")]
    [InlineData($"\"{WaitIdText}\":", "\"bad-wait-id\":", "必须为非空标准 UUID")]
    [InlineData($"\"stepTimings\": {{\"{WaitIdText}\": {{\"duration\":60,\"unit\":\"s\"}} }}", "\"stepTimings\": []", "必须为 JSON 对象")]
    [InlineData("\"version\": 2", "\"version\": 3", "升级软件")]
    public void HandwrittenRecipeV2Mistakes_AreExplained(string original, string changed, string reason)
    {
        Assert.Contains(original, GoodRecipeV2);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => LoadRecipe(GoodRecipeV2.Replace(original, changed))).Message);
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
