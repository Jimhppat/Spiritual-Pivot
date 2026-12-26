using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

public sealed class StepPlanFormatTests : IDisposable
{
    private const string Good = """
        {
          "version": 2,
          "name": "A",
          "productName": "B",
          "steps": [
            {"function":"power"},
            {"repeat":3,"items":[{"function":"load"},{"function":"load","end":true}]},
            {"function":"power","end":true}
          ]
        }
        """;
    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.Steps.").FullName;
    private readonly BurnInRecipeStore _store = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Plan_RoundTrips_WithKernelFunctionCodes()
    {
        var plan = Load(Good).Plan!;
        var (first, loop, last) = ((PlanStep)plan.Items[0], (PlanLoop)plan.Items[1], (PlanStep)plan.Items[2]);
        Assert.Equal(("power", false), (first.FunctionCode, first.IsEnd));
        Assert.Equal(("power", true), (last.FunctionCode, last.IsEnd));
        Assert.Equal((3, "load"), (loop.Count, ((PlanStep)loop.Items[0]).FunctionCode));

        var text = File.ReadAllText(_store.Create(_root, "a", new("A", "B") { Plan = plan }).FilePath);
        Assert.Equal(text, File.ReadAllText(_store.Create(_root, "b", _store.Load(Path.Combine(_root, "a.burnin")).Recipe).FilePath));
        Assert.Equal(Compact(Good), Compact(text));

        static string Compact(string value) => string.Concat(value.Where(ch => !char.IsWhiteSpace(ch)));
    }

    [Fact]
    public void RecipeWithoutSteps_StaysReadableAsVersionOne()
    {
        var saved = _store.Create(_root, "a", new BurnInRecipe("配方", "产品"));
        Assert.Contains("\"version\": 1", File.ReadAllText(saved.FilePath));
        Assert.Null(_store.Load(saved.FilePath).Recipe.Plan);
    }

    /// <summary>未知功能码和顺序错误的文件照常打开，由内核校验标错。</summary>
    [Fact]
    public void UnknownCodeAndWrongOrder_StillOpen_AndAreReportedByKernel()
    {
        var edited = Good.Replace(",\"end\":true", "").Replace("\"repeat\":3", "\"repeat\":0").Replace("{\"function\":\"load\"}", "{\"function\":\"legacy_fan\"}");
        var plan = Load(edited).Plan!;
        Assert.Equal(
            ["循环次数应为正整数。", "不支持的功能“legacy_fan”。", "不支持的功能“legacy_fan”。", "前一次“上电”还没有“下电”。", "缺少“下电”。"],
            StepPlanAnalysis.Run(plan).Problems.Select(item => item.Message));
    }

    [Theory]
    [InlineData("\"function\":\"power\"", "\"function\":\"\"", "不能为空或包含控制字符")]
    [InlineData("\"function\":\"power\"", "\"function\":\"   \"", "不能为空或包含控制字符")]
    [InlineData("\"function\":\"power\"", "\"function\":\"bad\\ncode\"", "不能为空或包含控制字符")]
    [InlineData("\"function\":\"power\"", "\"function\":123", "必须为字符串")]
    [InlineData("\"function\":\"power\"", "\"function\":\"power\",\"name\":\"上电\"", "步骤包含未知字段“name”")]
    [InlineData("\"end\":true", "\"end\":1", "必须为 true 或 false")]
    [InlineData("\"end\":true", "\"end\":true,\"seconds\":5", "步骤包含未知字段“seconds”")]
    [InlineData("\"repeat\":3", "\"repeat\":1.5", "必须为整数")]
    [InlineData("\"repeat\":3,", "\"repeat\":3,\"repeat\":4,", "重复的“repeat”")]
    [InlineData("\"steps\": [", "\"objects\": [], \"steps\": [", "未知字段“objects”")]
    [InlineData("\"version\": 2", "\"version\": 1", "未知字段“steps”")]
    [InlineData("\"version\": 2", "\"version\": 3", "升级软件")]
    public void HandwrittenMistakes_AreExplained(string original, string changed, string reason)
    {
        Assert.Contains(original, Good);
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => Load(Good.Replace(original, changed))).Message);
    }

    private BurnInRecipe Load(string text)
    {
        var path = Path.Combine(_root, "x.burnin");
        File.WriteAllText(path, text);
        return _store.Load(path).Recipe;
    }
}
