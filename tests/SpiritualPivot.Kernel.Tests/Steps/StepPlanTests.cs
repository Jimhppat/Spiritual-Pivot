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
        Assert.Equal(["", "上电", "上电拉载", "拉载", "上电拉载", "上电"], result.Moments.Select(moment => Names(moment.Before)));
        Assert.Equal(["上电", "上电拉载", "拉载", "上电拉载", "上电", ""], result.Moments.Select(moment => Names(moment.After)));
        Assert.Empty(result.Remaining);

        static string Names(IReadOnlySet<string> open) => string.Concat(FlowFunctions.All.Where(item => open.Contains(item.Code)).Select(item => item.Name));
    }

    [Fact]
    public void WrongOrder_AndUnknownCodes_AreExplainedAtTheStep()
    {
        Assert.Empty(Run().Problems);
        Expect("缺少“下电”。", Open(FlowFunctions.Power));
        Expect("前面没有“上电”。", Close(FlowFunctions.Power));
        Expect("前一次“上电”还没有“下电”。", Open(FlowFunctions.Power), Open(FlowFunctions.Power), Close(FlowFunctions.Power));
        Expect("前面没有“上电”。", Open(FlowFunctions.Power), Close(FlowFunctions.Power), Close(FlowFunctions.Power));
        Expect("不支持的功能“reset”。", new PlanStep("reset"));
        Expect("不支持的功能“fan_start”。", new PlanStep("fan_start"));

        var wrong = Open(FlowFunctions.Power);
        Assert.Same(wrong, Assert.Single(Run(Open(FlowFunctions.Power), wrong, Close(FlowFunctions.Power)).Problems).Item);
    }

    [Fact]
    public void Loop_MustReturnToItsStartingState()
    {
        Assert.Empty(Run(new PlanLoop(3, [Open(FlowFunctions.Power), Close(FlowFunctions.Power)])).Problems);
        Assert.Empty(Run(Open(FlowFunctions.Power), new PlanLoop(3, [Close(FlowFunctions.Power), new PlanLoop(2, [Open(FlowFunctions.Load), Close(FlowFunctions.Load)]), Open(FlowFunctions.Power)]), Close(FlowFunctions.Power)).Problems);
        Assert.Empty(Run(new PlanLoop(1, [Open(FlowFunctions.Power)]), Close(FlowFunctions.Power)).Problems);
        Expect("循环里“上电”后没有“下电”，第二遍会重复。", new PlanLoop(2, [Open(FlowFunctions.Power)]), Close(FlowFunctions.Power));
        Expect("循环里只有“下电”，第二遍时还没有“上电”。", Open(FlowFunctions.Power), new PlanLoop(2, [Close(FlowFunctions.Power)]));
        Expect("循环次数应为正整数。", new PlanLoop(0, [Open(FlowFunctions.Power), Close(FlowFunctions.Power)]));
        Expect("循环中没有步骤。", new PlanLoop(2, []));

        PlanItem Nest(int depth) => depth == 0 ? new PlanLoop(1, [Open(FlowFunctions.Load), Close(FlowFunctions.Load)]) : new PlanLoop(2, [Nest(depth - 1)]);
        Assert.Empty(Run(Nest(StepPlanAnalysis.MaxDepth - 1)).Problems);
        Expect("循环嵌套超过 10 层。", Nest(StepPlanAnalysis.MaxDepth));
    }

    /// <summary>检查通过的编排，把循环展开执行同样满足成对规则。</summary>
    [Fact]
    public void AcceptedPlans_StayValid_WhenLoopsAreUnrolled()
    {
        FlowFunction[] functions = [FlowFunctions.Power, FlowFunctions.Load, FlowFunctions.Plc];
        var accepted = 0;
        for (var seed = 0; seed < 20_000; seed++)
        {
            var random = new Random(seed);
            PlanItem NewItem(int depth) => depth < 2 && random.Next(4) == 0
                ? new PlanLoop(random.Next(1, 4), [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => NewItem(depth + 1))])
                : functions[random.Next(functions.Length)] is var function && random.Next(2) == 0 ? Close(function) : Open(function);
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
                var key = FlowFunctions.PairKey(step.FunctionCode, step.Contactor);
                return step.IsEnd ? open.Remove(key) : open.Add(key);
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

        var plan = new StepPlan([Open(FlowFunctions.Power), new PlanLoop(2, [new PlanLoop(2, [Open(FlowFunctions.Load), Close(FlowFunctions.Load)])]), Close(FlowFunctions.Power)]);
        Assert.Equal([true, true, false], new[] { "power", "load", "reset" }.Select(plan.Uses));
    }

    [Fact]
    public void StepIds_RejectEmptyAndDuplicate_AndParameterStepsFollowDisplayOrder()
    {
        var dupId = Guid.CreateVersion7();
        Expect("步骤标识不能为空。", new PlanStep(Guid.Empty, "power"), Close(FlowFunctions.Power));
        Expect("步骤标识重复。", new PlanStep(dupId, "power"), new PlanStep(dupId, "power", isEnd: true));

        // 无延时步骤的纯功能流程完全合法（延时步骤按需插入）。
        Assert.Empty(Run(Open(FlowFunctions.Power), Open(FlowFunctions.Load), Close(FlowFunctions.Load), Close(FlowFunctions.Power)).Problems);

        PlanStep p1 = Open(FlowFunctions.Power),
            w1 = new("wait", delay: new(StepParamValue.FromNumber(500), "ms")),
            l1 = Open(FlowFunctions.Load),
            w2 = new("wait", delay: new(StepParamValue.FromNumber(2), "s")),
            l2 = Close(FlowFunctions.Load), p2 = Close(FlowFunctions.Power);
        var plan = new StepPlan([p1, w1, new PlanLoop(3, [l1, w2, l2]), p2]);
        Assert.Empty(StepPlanAnalysis.Run(plan).Problems);

        // ParameterSteps 仅返回硬件模块步骤（不包含 wait，因为延时归测试流程直接持有）。
        var paramSteps = plan.ParameterSteps();
        Assert.Equal(
            [
                (p1.StepId, "1", "power", "上电"),
                (l1.StepId, "3", "load", "拉载")
            ],
            paramSteps.Select(item => (item.StepId, item.StepNumber, item.FunctionCode, item.DisplayName)));

        Expect("“延时”是单个功能，没有后一半。", new PlanStep("wait", isEnd: true));
        Expect("请填写延时时长。", new PlanStep("wait"));
        Expect("延时时长须为大于 0 的数值。", new PlanStep("wait", delay: new(StepParamValue.FromNumber(0), "ms")));
        Expect("延时时长须为大于 0 的数值。", new PlanStep("wait", delay: new(StepParamValue.FromNumber(-3), "s")));
        Expect("延时时长须为大于 0 的数值。", new PlanStep("wait", delay: new(StepParamValue.InvalidNumber("abc"), "ms")));
        Expect("不支持的时间单位“us”。", new PlanStep("wait", delay: new(StepParamValue.FromNumber(5), "us")));
        Expect("延时时长换算后超出可计算范围。", new PlanStep("wait", delay: new(StepParamValue.FromNumber(double.MaxValue), "h")));
        Expect("“上电”不能设置延时时长。", new PlanStep("power", delay: new(StepParamValue.FromNumber(500), "ms")), Close(FlowFunctions.Power));
    }

    [Fact]
    public void HoldAnchor_SplitsStartupHoldTeardown_AndEnforcesSingleTopLevelRule()
    {
        PlanStep pOn = Open(FlowFunctions.Power), d1 = new("wait", delay: StepDelay.Default),
            lOn = Open(FlowFunctions.Load), hold = Open(FlowFunctions.Hold),
            lOff = Close(FlowFunctions.Load), d2 = new("wait", delay: new(StepParamValue.FromNumber(200), "ms")),
            pOff = Close(FlowFunctions.Power);
        var plan = new StepPlan([pOn, d1, lOn, hold, lOff, d2, pOff]);
        Assert.Empty(StepPlanAnalysis.Run(plan).Problems);
        Assert.Equal([pOn.StepId, lOn.StepId], plan.ParameterSteps().Select(s => s.StepId));

        var phases = plan.SplitPhases();
        Assert.Equal([pOn, d1, lOn], phases.Startup);
        Assert.Same(hold, phases.Hold);
        Assert.Equal([lOff, d2, pOff], phases.Teardown);

        // 无保持运行锚点时返回 Hold = null 且全部项归于 Startup。
        var noHold = new StepPlan([pOn, pOff]);
        Assert.Empty(StepPlanAnalysis.Run(noHold).Problems);
        var noHoldPhases = noHold.SplitPhases();
        Assert.Null(noHoldPhases.Hold);
        Assert.Equal([pOn, pOff], noHoldPhases.Startup);
        Assert.Empty(noHoldPhases.Teardown);

        // 严格拦截重复、放进循环、isEnd 与携带延时。
        Expect("每个测试流程最多只能包含一个“保持运行”节点。", Open(FlowFunctions.Power), Open(FlowFunctions.Hold), Open(FlowFunctions.Hold), Close(FlowFunctions.Power));
        Expect("“保持运行”只能放在流程顶层，不能放入循环内。", Open(FlowFunctions.Power), new PlanLoop(2, [Open(FlowFunctions.Hold)]), Close(FlowFunctions.Power));
        Expect("“保持运行”是单个功能，没有后一半。", new PlanStep("hold", isEnd: true));
        Expect("“保持运行”不能设置延时时长。", new PlanStep("hold", delay: StepDelay.Default));
    }

    [Fact]
    public void PlcPair_SupportsInterleavingLoopsAndExcludesParameterSteps()
    {
        PlanStep plcOn = Open(FlowFunctions.Plc), pOn = Open(FlowFunctions.Power),
            plcOff = Close(FlowFunctions.Plc), pOff = Close(FlowFunctions.Power);
        var plan = new StepPlan([plcOn, new PlanLoop(2, [pOn, pOff]), plcOff]);
        Assert.Empty(StepPlanAnalysis.Run(plan).Problems);
        Assert.True(plan.Uses("plc"));
        Assert.Equal([pOn.StepId], plan.ParameterSteps().Select(s => s.StepId));

        Expect("缺少“断开 · 主电源接触器”。", Open(FlowFunctions.Plc));
        Expect("前面没有“吸合 · 主电源接触器”。", Close(FlowFunctions.Plc));
        Expect("前一次“吸合 · 主电源接触器”还没有“断开 · 主电源接触器”。", Open(FlowFunctions.Plc), Open(FlowFunctions.Plc), Close(FlowFunctions.Plc));
        Expect("循环里“吸合 · 主电源接触器”后没有“断开 · 主电源接触器”，第二遍会重复。", new PlanLoop(2, [Open(FlowFunctions.Plc)]), Close(FlowFunctions.Plc));
        Expect("“吸合”不能设置延时时长。", new PlanStep("plc", delay: StepDelay.Default), Close(FlowFunctions.Plc));
    }

    [Fact]
    public void TypedPlcContactors_PairIndependentlyAcrossLoopsAndRejectInvalidContactorFields()
    {
        PlanStep mainOn = new("plc", false, contactor: "main_power"),
            loadOn = new("plc", false, contactor: "load_output"),
            loadOff = new("plc", true, contactor: "load_output"),
            mainOff = new("plc", true, contactor: "main_power");
        var plan = new StepPlan([mainOn, new PlanLoop(2, [loadOn, loadOff]), mainOff]);
        var analysis = StepPlanAnalysis.Run(plan);
        Assert.Empty(analysis.Problems);
        Assert.Same(mainOff, analysis.Partners[mainOn]);
        Assert.Same(loadOff, analysis.Partners[loadOn]);
        Assert.Equal(["main_power", "load_output"], plan.UsedPlcContactors().Select(t => t.Code));

        // 同类型重复吸合、孤立断开、循环内单类型未闭合以及非法接触器字段均报错。
        Expect("前一次“吸合 · 负载输出接触器”还没有“断开 · 负载输出接触器”。", loadOn, new PlanStep("plc", false, contactor: "load_output"), loadOff);
        Expect("前面没有“吸合 · 负载输出接触器”。", mainOn, loadOff, mainOff);
        Expect("循环里“吸合 · 负载输出接触器”后没有“断开 · 负载输出接触器”，第二遍会重复。",
            mainOn, new PlanLoop(2, [loadOn]), loadOff, mainOff);
        Expect("不支持的接触器类型“bogus”。", new PlanStep("plc", false, contactor: "bogus"));
        Expect("“上电”不能设置接触器类型。", new PlanStep("power", false, contactor: "main_power"), Close(FlowFunctions.Power));
        Expect("“延时”不能设置接触器类型。", new PlanStep("wait", false, delay: StepDelay.Default, contactor: "main_power"));
    }

    [Fact]
    public void DeeplyNestedLoops_AndNullFunctionCode_StayBoundedAndNullSafe()
    {
        PlanItem deep = new PlanStep("power");
        for (var i = 0; i < 200; i++) deep = new PlanLoop(1, [deep]);
        var plan = new StepPlan([deep]);

        Assert.Empty(plan.ParameterSteps());
        Assert.Empty(plan.UsedPlcContactors());
        Assert.False(plan.Uses("power"));
        Assert.Contains("循环嵌套超过 10 层。", StepPlanAnalysis.Run(plan).Problems.Select(p => p.Message));

        var nullCodePlan = new StepPlan([new PlanStep(null!)]);
        Assert.NotEmpty(StepPlanAnalysis.Run(nullCodePlan).Problems);
    }

    private static PlanStep Open(FlowFunction function) => new(function.Code);
    private static PlanStep Close(FlowFunction function) => new(function.Code, isEnd: true);
    private static StepPlanAnalysis Run(params PlanItem[] items) => StepPlanAnalysis.Run(new(items));
    private static void Expect(string message, params PlanItem[] items) => Assert.Contains(message, Run(items).Problems.Select(item => item.Message));
}
