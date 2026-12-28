using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>控制台下拉框中的测试配方选项。</summary>
public sealed record ConsoleRecipeOption(string? FilePath, string DisplayName, BurnInRecipe? Recipe, TestFlow? Flow)
{
    public static readonly ConsoleRecipeOption None = new(null, "未选择配方", null, null);
}

/// <summary>控制台中的一个控制组，支持绑定测试配方并预览本组接触器。</summary>
public sealed class ConsoleGroupItemViewModel : ConsoleItemViewModel
{
    private readonly ControlPlan _plan;
    private readonly IReadOnlyDictionary<Guid, string> _devices;
    private readonly HardwareRouteContext _hardware;
    private readonly ChannelRuntime? _runtime;
    private readonly Action<Guid, string?> _remember;
    private IReadOnlyList<ConsoleRecipeOption> _recipeOptions;
    private ConsoleRecipeOption _recipe = ConsoleRecipeOption.None;
    private string _preview = "";
    private string _blockingError = "";

    /// <param name="remember">用户换配方时记住该组的文件路径。</param>
    internal ConsoleGroupItemViewModel(
        ControlPlan plan,
        IReadOnlyDictionary<Guid, string> devices,
        HardwareRouteContext hardware,
        ChannelRuntime? runtime,
        IReadOnlyList<ConsoleRecipeOption> recipeOptions,
        ConsoleRecipeOption selectedRecipe,
        Action<Guid, string?> remember)
        : base(plan.Path, plan.Conflict is not null ? "范围冲突" : runtime is null ? "仅预览" : "无通道", plan.CabinetIds)
    {
        _plan = plan;
        _devices = devices;
        _hardware = hardware;
        _runtime = runtime;
        _remember = remember;
        _recipeOptions = recipeOptions;
        ApplyRecipe(selectedRecipe);
        Refresh();
    }

    public Guid GroupId => _plan.GroupId;
    public override bool HasNodes => true;
    public override string Preview => _preview;
    public override string BlockingError => _blockingError;
    public override IReadOnlyList<ConsoleRecipeOption> RecipeOptions => _recipeOptions;
    public GroupRecipePlan? RecipePlan { get; private set; }

    public override ConsoleRecipeOption? SelectedRecipe
    {
        get => _recipe;
        set
        {
            // 忽略下拉刷新写回的 null，避免清空已选配方。
            if (value is null || value == _recipe) return;
            _remember(GroupId, value.FilePath);
            SelectRecipe(value);
        }
    }

    /// <summary>覆盖的节点数，含各级子节点。</summary>
    public override int NodeCount => _plan.NodeCount;

    /// <summary>覆盖节点的条码数量之和。</summary>
    public override int BarcodeTotal => _plan.BarcodeTotal;

    /// <summary>换上重新读取的配方列表。</summary>
    internal void UseRecipes(IReadOnlyList<ConsoleRecipeOption> options, ConsoleRecipeOption selected)
    {
        _recipeOptions = options;
        Notify(nameof(RecipeOptions));
        SelectRecipe(selected);
    }

    private void SelectRecipe(ConsoleRecipeOption option)
    {
        ApplyRecipe(option);
        Notify(nameof(SelectedRecipe), nameof(RecipePlan), nameof(Preview), nameof(BlockingError), nameof(HasBlockingError));
        Refresh();
    }

    private void ApplyRecipe(ConsoleRecipeOption option)
    {
        _recipe = option;
        RecipePlan = option.Recipe is { } recipe
            ? GroupRecipePlanner.Resolve(_plan, recipe, option.Flow, _hardware)
            : null;
        _preview = RecipePlan is { } rp ? DescribeRecipe(_plan, rp, _devices) : Describe(_plan, _devices);
        _blockingError = RecipePlan is { IsReady: false } invalid
            ? string.Join(Environment.NewLine, invalid.Issues)
            : "";
    }

    private static string Describe(ControlPlan plan, IReadOnlyDictionary<Guid, string> devices)
    {
        if (plan.Conflict is not null) return plan.Conflict;
        var summary = $"仿真通道 {plan.Channels.Count}　PLC 命令预览 {plan.Commands.Count}";
        if (plan.Commands.Count == 0) return summary + "　未配置组控信号";
        return string.Join(Environment.NewLine, plan.Commands.Select(command =>
            FormatCommand(command, devices, "启动", "停止")).Prepend(summary));
    }

    private static string DescribeRecipe(ControlPlan plan, GroupRecipePlan rp, IReadOnlyDictionary<Guid, string> devices)
    {
        var flowText = rp.Flow is { } flow ? flow.Name : "流程缺失";
        var durationText = rp.IsDurationOverflow ? "时长溢出"
            : rp.TotalDurationSeconds > 0 ? StepParameters.FormatDuration(rp.TotalDurationSeconds) : "未设时长";
        var lines = new List<string> { $"配方：{rp.Recipe.Name}　流程：{flowText}　时长：{durationText}　{(rp.IsReady ? "就绪" : "未就绪")}" };

        if (rp.UsesPlc && rp.ContactorBindings.Count > 0)
        {
            foreach (var binding in rp.ContactorBindings)
            {
                lines.Add($"[{binding.Label}]（{binding.Commands.Count} 路）：");
                lines.AddRange(binding.Commands.Select(command => FormatCommand(command, devices, "吸合", "断开")));
            }
        }
        else if (!rp.UsesPlc)
        {
            lines.Add($"本流程不含 PLC 吸合/断开动作　仿真通道 {plan.Channels.Count}　基线 PLC 命令 {plan.Commands.Count}");
        }
        else if (HasNoConfiguredContactors(plan, rp.Flow))
        {
            lines.Add($"仿真通道 {plan.Channels.Count}　本组 PLC 接触器 0 路");
        }

        foreach (var group in rp.FunctionHardware)
        {
            var modeText = group.RequiredModes.Count > 0
                ? $"　模式：{string.Join(" / ", group.RequiredModes.Select(ChannelFunctions.TextOf))}"
                : "";
            lines.Add($"[{group.Category}]（{group.Targets.Count} 路{modeText}）：");
            lines.AddRange(group.Targets.Select(FormatHardwareTarget));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static bool HasNoConfiguredContactors(ControlPlan plan, TestFlow? flow) =>
        flow is not null && flow.Plan.UsedPlcContactors().All(ct =>
        {
            var res = plan.GetContactor(ct.Code);
            return res.Commands.Count == 0 && res.Conflict is null;
        });

    private static string FormatHardwareTarget(ResolvedChannelTarget target)
    {
        var module = target.Station.Length > 0 ? $"{target.DeviceName}({target.Station})" : target.DeviceName;
        return $"{target.NodePath} / {target.ChannelName} → {target.BusName} / {module} / 第 {target.Line} 路";
    }

    private static string FormatCommand(
        ControlCommand command, IReadOnlyDictionary<Guid, string> devices, string onLabel, string offLabel)
    {
        string Address(PlcPoint point) => $"{devices[point.DeviceId]} / {point.Address}";
        var feedback = command.Feedback is { } point ? $"反馈 {Address(point)}" : "未绑定运行反馈";
        return $"{command.Scope} → {Address(command.Point)}　{onLabel} {command.Start.Value}　{offLabel} {command.Stop.Value}　{feedback}";
    }

    /// <summary>按通道的目标与回读更新状态，按钮按下不算运行。</summary>
    internal override void Refresh()
    {
        var recipeBlocked = RecipePlan is { IsReady: false };
        if (_runtime is not { } runtime || _plan.Channels.Count == 0)
        {
            var idleLabel = _plan.Conflict is not null ? "范围冲突"
                : recipeBlocked ? "配方未就绪"
                : _runtime is null ? "仅预览" : "无通道";
            Show(idleLabel, canStart: false, canStop: false);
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
        var label = _plan.Conflict is not null ? "范围冲突"
            : recipeBlocked && !allStarted ? "配方未就绪"
            : $"仿真 · {status}";
        Show(label, !allStarted && _plan.Conflict is null && !recipeBlocked, hasNonIdle);
    }

    internal override Task<string?> StartAsync() =>
        RecipePlan is { IsReady: false } invalid
            ? Task.FromResult<string?>(invalid.BlockingReason)
            : Request(outputOn: true);

    internal override Task<string?> StopAsync() => Request(outputOn: false);

    // 只登记目标，结果由回读得出。
    private Task<string?> Request(bool outputOn)
    {
        if (_runtime is null) return Task.FromResult<string?>("控制组仅提供离线预览和通道仿真。");
        Simulation.Request(_runtime, _plan, outputOn);
        var action = outputOn ? "开始" : "停止";
        AppLog.For("控制台").Information("{Group} 仿真{Action}，共 {Count} 个通道", Name, action, _plan.Channels.Count);
        AppBlackBox.Recorder.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info,
            outputOn ? "Group.Start" : "Group.Stop", $"{Name} 仿真{action}（{_plan.Channels.Count} 个通道）", GroupId, Name);
        return Task.FromResult<string?>(null);
    }
}
