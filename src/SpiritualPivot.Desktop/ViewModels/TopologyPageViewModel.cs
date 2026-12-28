using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

public sealed class TopologyPageViewModel : INotifyPropertyChanged
{
    internal ITopologyProject? Project { get; private set; }
    internal Func<ITopologyProject, Task>? BeforeProjectChangeAsync { get; set; }
    internal event Action? ProjectSaved;
    private TopologyEditor? _editor;

    // 共用编辑会话，保存后会重新签出。
    internal TopologyEditor? Editor => _editor;
    internal TopologyProfile Profile => _editor?.Profile ?? TopologyProfile.Full;
    internal IReadOnlyList<NodeType> UsedLevels => _editor?.GetUsedLevels() ?? [];

    public IReadOnlyList<TopologyNodeViewModel> Roots { get; private set; } = [];
    public bool HasProject => Project is not null;
    public string ProjectName => _editor?.Root.Name ?? "未打开项目";
    internal Guid RootId => _editor?.Root.Id ?? Guid.Empty;
    public int MaximumCount => TopologyTree.MaxChildrenPerNode;
    public bool CanConfigure => SelectedNode?.ChildTypeName is not null;
    public bool HasFixtureHolders => Profile.AllowNestedFixtures && SelectedNode is { } node &&
        _editor!.EnumerateNodes(node.Id).Any(item => item.Type == Profile.FixtureHolder);
    public int CurrentCount => SelectedNode?.Children.Count ?? 0;
    public bool HasPendingCount => CanConfigure && TargetCount != CurrentCount;
    public int? TargetCount => int.TryParse(CountText, out var count) && count >= 0 && count <= MaximumCount
        ? count : null;
    public bool CanApply => HasPendingCount && TargetCount.HasValue;
    public bool CanGenerateTopology => !IsBusy && !HasPendingCount && _editor?.CanGenerateRegularTopology == true;
    public bool HasUnsavedChanges => _editor?.HasChanges == true || HasPendingCount;
    public bool CanSave => HasUnsavedChanges && (!HasPendingCount || CanApply) && !IsBarcodeTextInvalid && !IsBusy;
    public int MaximumBarcodeCount => TopologyTree.MaxBarcodesPerNode;
    public BarcodeDefaultProfile BarcodeDefaults => _editor?.BarcodeDefaults ?? BarcodeDefaultProfile.Empty;
    public bool CanConfigureBarcodes => SelectedNode is { Type: not NodeType.Project };
    public int CurrentBarcodeCount => CanConfigureBarcodes ? _editor!.GetNode(SelectedNode!.Id).BarcodeCount : 0;
    public bool IsBarcodeTextInvalid { get; private set; }
    public string Status => IsBusy ? "正在处理项目…" :
        IsBarcodeTextInvalid ? $"条码数量请输入 0 到 {MaximumBarcodeCount} 之间的整数" :
        HasPendingCount && !CanApply ? $"请输入 0 到 {MaximumCount} 之间的整数" :
        HasPendingCount ? "数量尚未应用" :
        _editor?.HasChanges == true ? "有未保存的修改" :
        HasProject ? "已保存" : string.Empty;

    public bool IsBusy
    {
        get;
        private set
        {
            field = value;
            Notify(nameof(IsBusy), nameof(CanSave), nameof(CanGenerateTopology), nameof(Status));
        }
    }

    public TopologyNodeViewModel? SelectedNode
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            CountText = CurrentCount.ToString();
            BarcodeText = CurrentBarcodeCount.ToString();
            Notify(nameof(SelectedNode), nameof(CanConfigure), nameof(CurrentCount), nameof(HasFixtureHolders),
                nameof(CanConfigureBarcodes), nameof(CurrentBarcodeCount));
        }
    }

    // 条码输入合法即写快照，随保存一起提交。
    public string? BarcodeText
    {
        get;
        set
        {
            field = value;
            IsBarcodeTextInvalid = false;
            if (CanConfigureBarcodes && _editor is not null)
            {
                if (int.TryParse(value, out var count) && count >= 0 && count <= MaximumBarcodeCount)
                    _editor.SetBarcodeCount(SelectedNode!.Id, count);
                else
                    IsBarcodeTextInvalid = true;
            }

            Notify(nameof(BarcodeText), nameof(IsBarcodeTextInvalid), nameof(CurrentBarcodeCount),
                nameof(HasUnsavedChanges), nameof(CanSave), nameof(Status));
        }
    }

    // 读输入原文，避免无效输入沿用旧 Value。
    public string? CountText
    {
        get;
        set
        {
            field = value;
            Notify(nameof(CountText), nameof(TargetCount), nameof(HasPendingCount), nameof(CanApply),
                nameof(HasUnsavedChanges), nameof(CanSave), nameof(CanGenerateTopology), nameof(Status));
        }
    }

    private TopologyNodeViewModel CreateRoot(TopologyEditor editor) =>
        new(editor.Root, id => _editor!.GetChildren(id), profile: editor.Profile,
            readChannelCount: id => _editor!.GetChannelCount(id)) { IsExpanded = true };

    /// <summary>执行一项不能与打开、保存项目同时进行的操作。</summary>
    internal async Task RunExclusiveAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        finally { IsBusy = false; }
    }

    public async Task LoadAsync(Func<ITopologyProject?> open)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            // 项目和快照都已成功加载后才替换界面，失败时仍可回到原项目。
            var (project, editor) = await Task.Run(() =>
            {
                var opened = open();
                return (opened, opened is null ? null : new TopologyEditor(opened));
            });
            if (editor is null) return;
            if (!ReferenceEquals(Project, project) && BeforeProjectChangeAsync is { } change)
                await change(project!);
            Project = project;
            _editor = editor;
            var root = CreateRoot(editor);
            Roots = [root];
            Notify(nameof(Roots), nameof(HasProject), nameof(ProjectName));
            SelectedNode = root;
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task GenerateTopologyAsync(RegularTopologyPlan plan, CancellationToken cancellationToken)
    {
        if (!CanGenerateTopology || _editor is not { } editor)
            throw new InvalidOperationException("请先打开空项目，并确认没有待应用的数量。");

        var project = Project ?? throw new InvalidOperationException("当前没有打开项目。");
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                editor.GenerateRegularTopology(plan, cancellationToken);
                editor.Save();
            }, cancellationToken);

            // 生成后立即提交并重新签出快照。
            _editor = await Task.Run(() => new TopologyEditor(project));
            ProjectSaved?.Invoke();
            var root = CreateRoot(_editor);
            Roots = [root];
            Notify(nameof(Roots), nameof(HasUnsavedChanges), nameof(CanSave),
                nameof(CanGenerateTopology), nameof(Status));
            SelectedNode = root;
            ShowCurrentCount();
        }
        catch
        {
            _editor = await Task.Run(() => new TopologyEditor(project));
            Notify(nameof(HasUnsavedChanges), nameof(CanSave), nameof(CanGenerateTopology), nameof(Status));
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ApplyAsync(Func<string, Task<bool>> confirmReduction)
    {
        if (IsBusy || !HasPendingCount || TargetCount is not int count ||
            SelectedNode is not { } node || _editor is null) return false;
        if (count < CurrentCount)
        {
            var (targets, descendants) = _editor.PreviewReduction(node.Id, count, out var channelCount, out var pointCount);
            var names = string.Join("、", targets.Select(target => target.Name));
            var message = $"{node.Path}\n{node.ChildTypeName}数量将从 {CurrentCount} 减至 {count}。\n\n" +
                          $"将移除以下 {targets.Count} 个节点及其 {descendants} 个下级节点。\n\n{names}";
            if (channelCount > 0) message += $"\n\n同时移除这些节点上的 {channelCount} 个通道及其映射。";
            if (pointCount > 0) message += $"\n\n保留 {pointCount} 个 PLC 点位，清除它们的物理归属和信号。";
            if (!await confirmReduction(message)) return false;
        }

        _editor.SetChildCount(node.Id, count, node.ChildKind?.Type);
        node.RefreshChildren();
        ShowCurrentCount();
        return true;
    }

    /// <summary>按方案重建选中范围的治具，保存项目后生效。</summary>
    internal void RebuildFixtures(RegularTopologyPlan plan)
    {
        if (IsBusy || HasPendingCount || SelectedNode is not { } node || _editor is null) return;
        _editor.RebuildFixtures(node.Id, plan);
        node.RefreshSubtree();
        ShowCurrentCount();
    }

    private void ShowCurrentCount()
    {
        CountText = CurrentCount.ToString();
        Notify(nameof(CurrentCount), nameof(HasFixtureHolders));
    }

    public async Task SaveAsync()
    {
        if (IsBusy || Project is null || _editor?.HasChanges != true) return;
        IsBusy = true;
        try
        {
            // 提交会结束当前编辑会话，继续编辑必须重新签出快照。
            _editor = await Task.Run(() =>
            {
                _editor.Save();
                return new TopologyEditor(Project);
            });
            ProjectSaved?.Invoke();
            Notify(nameof(BarcodeDefaults), nameof(HasUnsavedChanges), nameof(CanSave), nameof(Status));
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal int CountBarcodeTargets(Guid scopeNodeId, NodeType? targetType, int? desiredCount = null) =>
        _editor is null ? 0 : FindBarcodeTargets(_editor, scopeNodeId, targetType, desiredCount).Count();

    private static IEnumerable<TopologyNode> FindBarcodeTargets(
        TopologyEditor editor, Guid scopeNodeId, NodeType? targetType, int? desiredCount) =>
        editor.EnumerateNodes(scopeNodeId).Where(node => node.Type != NodeType.Project &&
                                                         (targetType is null || node.Type == targetType) &&
                                                         (desiredCount is null || node.BarcodeCount != desiredCount));

    internal Task ApplyBarcodeDefaultsAsync(BarcodeDefaultProfile defaults) =>
        CommitBarcodesAsync(editor => editor.SetBarcodeDefaults(defaults));

    internal async Task ApplyBarcodeBatchAsync(Guid scopeNodeId, NodeType? targetType, int barcodeCount)
    {
        if (CountBarcodeTargets(scopeNodeId, targetType, barcodeCount) == 0) return;
        await CommitBarcodesAsync(editor => editor.SetBarcodeCount(
            [.. FindBarcodeTargets(editor, scopeNodeId, targetType, barcodeCount).Select(node => node.Id)], barcodeCount));
    }

    private async Task CommitBarcodesAsync(Action<TopologyEditor> edit)
    {
        if (IsBusy || Project is not { } project || _editor is not { } editor)
            throw new InvalidOperationException("当前没有可编辑的项目。");

        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                edit(editor);
                editor.Save();
            });
            _editor = await Task.Run(() => new TopologyEditor(project));
            ProjectSaved?.Invoke();
            Notify(nameof(BarcodeDefaults), nameof(HasUnsavedChanges), nameof(CanSave), nameof(Status));
            BarcodeText = CurrentBarcodeCount.ToString();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // 其他页面直接修改编辑会话后，同步未保存状态与信息栏提示。
    internal void NotifyEdited() => Notify(nameof(HasUnsavedChanges), nameof(CanSave), nameof(Status));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
