using SpiritualPivot.Kernel.Steps;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Steps;

public sealed class StepPlanTests
{
    [Fact]
    public void Pairs_MayCross_AndEachHalfFindsItsPartner()
    {
        PlanStep a = Open(FlowFunctions.Power), b = Open(FlowFunctions.Load), c = Close(FlowFunctions.Power),
            d = Open(FlowFunctions.Power), e = Close(FlowFunctions.Load), f = Close(FlowFunctions.Power);
        var result = Run(a, b, c, d, e, f);
        Assert.Empty(result.Problems);
        Assert.Equal([(a, c), (b, e), (c, a), (d, f), (e, b), (f, d)], new[] { a, b, c, d, e, f }.Select(step => (step, result.Partners[step])));
        Assert.Equal(["", "开机", "开机拉载", "拉载", "开机拉载", "开机"], result.Moments.Select(moment => Names(moment.Before)));
        Assert.Equal(["开机", "开机拉载", "拉载", "开机拉载", "开机", ""], result.Moments.Select(moment => Names(moment.After)));
        Assert.Empty(result.Remaining);

        static string Names(IReadOnlySet<string> open) => string.Concat(FlowFunctions.All.Where(item => open.Contains(item.Code)).Select(item => item.Name));
    }

    [Fact]
    public void WrongOrder_AndUnknownCodes_AreExplainedAtTheStep()
    {
        Assert.Empty(Run().Problems);
        Expect("缺少“关机”。", Open(FlowFunctions.Power));
        Expect("前面没有“开机”。", Close(FlowFunctions.Power));
        Expect("前一次“开机”还没有“关机”。", Open(FlowFunctions.Power), Open(FlowFunctions.Power), Close(FlowFunctions.Power));
        Expect("前面没有“开机”。", Open(FlowFunctions.Power), Close(FlowFunctions.Power), Close(FlowFunctions.Power));
        Assert.Empty(Run(Open(FlowFunctions.Reset), Open(FlowFunctions.Power), Open(FlowFunctions.ZoneTemperature), Close(FlowFunctions.Power)).Problems);
        Expect("“复位”是单个功能，没有后一半。", Close(FlowFunctions.Reset));
        Expect("不支持的功能“fan_start”。", new PlanStep("fan_start"));

        var wrong = Open(FlowFunctions.Power);
        Assert.Same(wrong, Assert.Single(Run(Open(FlowFunctions.Power), wrong, Close(FlowFunctions.Power)).Problems).Item);
    }

    [Fact]
    public void ChargeAndDischarge_AreMutuallyExclusive_DirectAndAcrossLoops()
    {
        // 串行先充后放合法。
        Assert.Empty(Run(Open(FlowFunctions.Charge), Close(FlowFunctions.Charge), Open(FlowFunctions.Discharge), Close(FlowFunctions.Discharge)).Problems);
        // 充电开启中不能同时开始放电。
        var conflict = Open(FlowFunctions.Discharge);
        var problems = Run(Open(FlowFunctions.Charge), conflict, Close(FlowFunctions.Charge)).Problems;
        var problem = Assert.Single(problems);
        Assert.Same(conflict, problem.Item);
        Assert.Equal("“开始充电”尚未“停止充电”，不能同时“开始放电”。", problem.Message);

        // 反向与循环内同样拦截。
        Expect("“开始放电”尚未“停止放电”，不能同时“开始充电”。", Open(FlowFunctions.Discharge), Open(FlowFunctions.Charge), Close(FlowFunctions.Discharge));
        Expect("“开始充电”尚未“停止充电”，不能同时“开始放电”。",
            Open(FlowFunctions.Charge), new PlanLoop(2, [Open(FlowFunctions.Discharge), Close(FlowFunctions.Discharge)]), Close(FlowFunctions.Charge));
        // 循环内先停止充电再放电再恢复充电合法。
        Assert.Empty(Run(Open(FlowFunctions.Charge),
            new PlanLoop(2, [Close(FlowFunctions.Charge), Open(FlowFunctions.Discharge), Close(FlowFunctions.Discharge), Open(FlowFunctions.Charge)]),
            Close(FlowFunctions.Charge)).Problems);
    }

    [Fact]
    public void Loop_MustReturnToItsStartingState()
    {
        Assert.Empty(Run(new PlanLoop(3, [Open(FlowFunctions.Power), Close(FlowFunctions.Power)])).Problems);
        Assert.Empty(Run(Open(FlowFunctions.Power), new PlanLoop(3, [Close(FlowFunctions.Power), new PlanLoop(2, [Open(FlowFunctions.Load), Close(FlowFunctions.Load)]), Open(FlowFunctions.Power)]), Close(FlowFunctions.Power)).Problems);
        Assert.Empty(Run(new PlanLoop(1, [Open(FlowFunctions.Power)]), Close(FlowFunctions.Power)).Problems);
        Expect("循环里“开机”后没有“关机”，第二遍会重复。", new PlanLoop(2, [Open(FlowFunctions.Power)]), Close(FlowFunctions.Power));
        Expect("循环里只有“关机”，第二遍时还没有“开机”。", Open(FlowFunctions.Power), new PlanLoop(2, [Close(FlowFunctions.Power)]));
        Expect("循环次数应为正整数。", new PlanLoop(0, [Open(FlowFunctions.Power), Close(FlowFunctions.Power)]));
        Expect("循环中没有步骤。", new PlanLoop(2, []));

        PlanItem Nest(int depth) => depth == 0 ? Open(FlowFunctions.Reset) : new PlanLoop(2, [Nest(depth - 1)]);
        Assert.Empty(Run(Nest(StepPlanAnalysis.MaxDepth)).Problems);
        Expect("循环嵌套超过 10 层。", Nest(StepPlanAnalysis.MaxDepth + 1));
    }

    /// <summary>检查通过的编排，把循环展开执行同样满足成对与互斥规则。</summary>
    [Fact]
    public void AcceptedPlans_StayValid_WhenLoopsAreUnrolled()
    {
        FlowFunction[] functions = [FlowFunctions.Power, FlowFunctions.Charge, FlowFunctions.Discharge, FlowFunctions.Reset];
        var accepted = 0;
        for (var seed = 0; seed < 20_000; seed++)
        {
            var random = new Random(seed);
            PlanItem NewItem(int depth) => depth < 2 && random.Next(4) == 0
                ? new PlanLoop(random.Next(1, 4), [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => NewItem(depth + 1))])
                : functions[random.Next(functions.Length)] is var function && function.IsPair && random.Next(2) == 0 ? Close(function) : Open(function);
            PlanItem[] items = [.. Enumerable.Range(0, random.Next(1, 6)).Select(_ => NewItem(0))];
            var isValid = Run(items).Problems.Count == 0;
            Assert.Equal(CanExecute(items), isValid);
            if (isValid) accepted++;
        }
        Assert.InRange(accepted, 100, 19_000);

        static bool CanExecute(IReadOnlyList<PlanItem> items)
        {
            var open = new HashSet<string>(StringComparer.Ordinal);
            return Execute(items) && open.Count == 0;

            bool Execute(IReadOnlyList<PlanItem> list) => list.All(item => item is PlanLoop loop
                ? Enumerable.Range(0, loop.Count).All(_ => Execute(loop.Items))
                : StepOk((PlanStep)item));

            bool StepOk(PlanStep step)
            {
                var function = FlowFunctions.Find(step.FunctionCode)!;
                if (!FlowFunctions.CanInsert(function, step.IsEnd, open)) return false;
                if (!function.IsPair) return true;
                return step.IsEnd ? open.Remove(function.Code) : open.Add(function.Code);
            }
        }
    }

    [Fact]
    public void Unfinished_AreListedInOrder_AndUsageLooksInsideLoops()
    {
        PlanStep a = Open(FlowFunctions.Power), b = Open(FlowFunctions.Load);
        var result = Run(a, new PlanLoop(1, [b]));
        Assert.Equal([a, b], result.Unfinished);
        Assert.Equal(["power", "load"], result.Remaining.OrderBy(code => code == "power" ? 0 : 1));

        var plan = new StepPlan([Open(FlowFunctions.Power), new PlanLoop(2, [new PlanLoop(2, [Open(FlowFunctions.Reset)])]), Close(FlowFunctions.Power)]);
        Assert.Equal([true, false, true], new[] { "power", "load", "reset" }.Select(plan.Uses));
    }

    private static PlanStep Open(FlowFunction function) => new(function.Code);
    private static PlanStep Close(FlowFunction function) => new(function.Code, isEnd: true);
    private static StepPlanAnalysis Run(params PlanItem[] items) => StepPlanAnalysis.Run(new(items));
    private static void Expect(string message, params PlanItem[] items) => Assert.Contains(message, Run(items).Problems.Select(item => item.Message));
}
