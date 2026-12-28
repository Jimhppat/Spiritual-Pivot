using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制组可以选择的一个测试配方。</summary>
public sealed record ConsoleRecipeOption(string FilePath, BurnInRecipe Recipe, TestFlow? Flow)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Recipe.ProductName)
        ? Recipe.Name : $"{Recipe.Name} · {Recipe.ProductName}";
    public string FlowName => Recipe.FlowId is null ? "未绑定" : Flow?.Name ?? "流程已缺失";

    /// <summary>按流程、参数包与排程算出的总时长。</summary>
    public string DurationText
    {
        get
        {
            var timeline = RecipeTimeline.Build(Flow, Recipe.ParameterPacks, Recipe.ScheduleGroups, Recipe.TotalDuration);
            return timeline.IsOverflow ? "时长溢出"
                : timeline.TotalDurationSeconds > 0 ? StepParameters.FormatDuration(timeline.TotalDurationSeconds) : "未设时长";
        }
    }
}

/// <summary>控制台中的一个控制组，可绑定测试配方。</summary>
public sealed class ConsoleGroupItemViewModel : ConsoleItemViewModel
{
    private readonly ControlPlan _plan;
    private readonly ChannelRuntime? _runtime;

    /// <param name="recipe">该组选过的配方，没有时为空。</param>
    internal ConsoleGroupItemViewModel(ControlPlan plan, ChannelRuntime? runtime, ConsoleRecipeOption? recipe)
        : base(plan.Path, status: "", plan.CabinetIds)
    {
        (_plan, _runtime, Recipe) = (plan, runtime, recipe);
        Refresh();
    }

    public Guid GroupId => _plan.GroupId;
    public override bool CanChooseRecipe => true;
    public override string RecipeText => Recipe?.DisplayName ?? "选择配方";
    public override string BlockingError => _plan.Conflict ?? "";
    public ConsoleRecipeOption? Recipe { get; private set; }

    /// <summary>覆盖节点的条码数量之和。</summary>
    public override int BarcodeTotal => _plan.BarcodeTotal;

    /// <summary>换配方，为空时清除，不校验硬件。</summary>
    internal void UseRecipe(ConsoleRecipeOption? recipe)
    {
        Recipe = recipe;
        Notify(nameof(Recipe), nameof(RecipeText));
    }

    /// <summary>按通道的目标与回读更新状态，按钮按下不算运行。</summary>
    internal override void Refresh()
    {
        if (_runtime is not { } runtime || _plan.Channels.Count == 0)
        {
            Show(_plan.Conflict is not null ? "范围冲突" : _runtime is null ? "" : "无通道", canStart: false, canStop: false);
            return;
        }

        var (hasLost, hasRejected, hasMismatch, hasUnknown) = (false, false, false, false);
        var (hasPendingOn, hasPending, hasRunning, hasNonIdle, allStarted, multiplePhases) = (false, false, false, false, true, false);
        ChannelPhase? firstPhase = null;
        foreach (var id in _plan.Channels)
        {
            var phase = runtime.GetPhase(id);
            var targetOn = runtime[id].Target is { OutputOn: true };
            if (!targetOn) allStarted = false;
            if (firstPhase is null) firstPhase = phase;
            else if (phase != firstPhase.Value) multiplePhases = true;
            if (phase != ChannelPhase.Idle) hasNonIdle = true;
            switch (phase)
            {
                case ChannelPhase.Lost: hasLost = true; break;
                case ChannelPhase.Rejected: hasRejected = true; break;
                case ChannelPhase.Mismatch: hasMismatch = true; break;
                case ChannelPhase.Unknown: hasUnknown = true; break;
                case ChannelPhase.Pending: hasPending = true; if (targetOn) hasPendingOn = true; break;
                case ChannelPhase.Running: hasRunning = true; break;
            }
        }

        // 先报异常，全部通道一致时才报运行或停止。
        var status =
            hasLost ? "失联" :
            hasRejected ? "被拒绝" :
            hasMismatch ? "不一致" :
            hasUnknown ? "无数据" :
            hasPendingOn ? "启动中" :
            hasPending ? "停止中" :
            multiplePhases ? "部分运行" :
            hasRunning ? "运行中" : "已停止";
        // 只要不能确认全部输出已关闭，就允许停止。
        Show(_plan.Conflict is not null ? "范围冲突" : $"仿真 · {status}", !allStarted && _plan.Conflict is null, hasNonIdle);
    }

    internal override Task<string?> StartAsync() => Request(outputOn: true);

    internal override Task<string?> StopAsync() => Request(outputOn: false);

    // 只登记目标，结果由回读得出。
    private Task<string?> Request(bool outputOn)
    {
        if (_runtime is null) return Task.FromResult<string?>("控制组目前只能在仿真中启停。");
        Simulation.Request(_runtime, _plan, outputOn);
        var action = outputOn ? "开始" : "停止";
        AppLog.For("控制台").Information("{Group} 仿真{Action}，共 {Count} 个通道", Name, action, _plan.Channels.Count);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info,
            outputOn ? "Group.Start" : "Group.Stop", $"{Name} 仿真{action}（{_plan.Channels.Count} 个通道）", GroupId, Name);
        return Task.FromResult<string?>(null);
    }
}
