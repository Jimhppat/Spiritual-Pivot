using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels.Steps;

/// <summary>独立运行时间轴详情窗体 ViewModel：同步节点选择、完整参数与缩放控制。</summary>
public sealed class TimelineDetailViewModel : EditNode
{
    public string RecipeName { get; private set; } = "";
    public string ProductName { get; private set; } = "";
    public string HeaderTitle => ProductName.Length > 0 ? $"{RecipeName} · {ProductName}" : RecipeName;
    public string FlowName { get; private set; } = "未绑定流程";
    public RecipeTimeline? Timeline { get; private set; }
    public string TimelineSummary { get; private set; } = "";
    public bool HasContent => Timeline is { HasContent: true };
    public IReadOnlyList<TimelineNodeDetail> Nodes { get; private set; } = [];
    public bool HasNodes => Nodes.Count > 0;
    public int SelectedNodeIndex { get; private set; } = -1;
    public TimelineNodeDetail? SelectedNode => SelectedNodeIndex >= 0 && SelectedNodeIndex < Nodes.Count ? Nodes[SelectedNodeIndex] : null;
    public bool HasSelectedNode => SelectedNode is not null;
    public bool CanSelectPrevious => SelectedNodeIndex > 0;
    public bool CanSelectNext => SelectedNodeIndex >= 0 && SelectedNodeIndex < Nodes.Count - 1;
    public string PositionBadge => HasNodes && SelectedNodeIndex >= 0 ? $"{SelectedNodeIndex + 1} / {Nodes.Count}" : "0 / 0";
    public string EmptyMessage => HasNodes ? "请选择一个时间轴节点" : "暂无可展示的时间轴节点";

    public double ZoomScale { get; private set; } = 1.0;
    public bool IsZoom1x => Math.Abs(ZoomScale - 1.0) < 0.01;
    public bool IsZoom2x => Math.Abs(ZoomScale - 2.0) < 0.01;
    public bool IsZoom4x => Math.Abs(ZoomScale - 4.0) < 0.01;

    public void RefreshFrom(RecipeEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        RecipeParameterPack[] packs = [.. editor.ParameterPacks.Select(pack => pack.ToModel())];
        Refresh(
            editor.Name ?? "",
            editor.ProductName ?? "",
            editor.SelectedFlow,
            packs,
            editor.Timeline,
            editor.TimelineSummary);
    }

    public void Refresh(
        string recipeName,
        string productName,
        TestFlow? flow,
        IReadOnlyList<RecipeParameterPack> packs,
        RecipeTimeline? timeline,
        string timelineSummary)
    {
        RecipeName = string.IsNullOrWhiteSpace(recipeName) ? "未命名配方" : recipeName.Trim();
        ProductName = productName?.Trim() ?? "";
        FlowName = flow is not null ? flow.Name : "未绑定流程";
        Timeline = timeline;
        TimelineSummary = timelineSummary ?? "";
        Nodes = TimelineDetailBuilder.BuildNodes(flow, packs, timeline);

        var nextIndex = Nodes.Count == 0
            ? -1
            : SelectedNodeIndex < 0 ? 0 : Math.Clamp(SelectedNodeIndex, 0, Nodes.Count - 1);
        SelectedNodeIndex = nextIndex;
        SyncSelectionFlags();

        Notify(
            nameof(RecipeName), nameof(ProductName), nameof(HeaderTitle), nameof(FlowName),
            nameof(Timeline), nameof(TimelineSummary), nameof(HasContent),
            nameof(Nodes), nameof(HasNodes), nameof(EmptyMessage));
        NotifySelection();
    }

    public void SelectNode(int index)
    {
        if (Nodes.Count == 0)
        {
            if (SelectedNodeIndex == -1) return;
            SelectedNodeIndex = -1;
            NotifySelection();
            return;
        }
        var clamped = Math.Clamp(index, 0, Nodes.Count - 1);
        if (SelectedNodeIndex == clamped) return;
        SelectedNodeIndex = clamped;
        SyncSelectionFlags();
        NotifySelection();
    }

    public void SelectNode(TimelineNodeDetail? node)
    {
        if (node is null) return;
        SelectNode(node.OccurrenceIndex);
    }

    public void SelectPrevious()
    {
        if (CanSelectPrevious) SelectNode(SelectedNodeIndex - 1);
    }

    public void SelectNext()
    {
        if (CanSelectNext) SelectNode(SelectedNodeIndex + 1);
    }

    public void SetZoom(double scale)
    {
        var snapped = scale >= 3.0 ? 4.0 : scale >= 1.5 ? 2.0 : 1.0;
        if (Math.Abs(ZoomScale - snapped) < 0.01) return;
        ZoomScale = snapped;
        Notify(nameof(ZoomScale), nameof(IsZoom1x), nameof(IsZoom2x), nameof(IsZoom4x));
    }

    private void SyncSelectionFlags()
    {
        for (var i = 0; i < Nodes.Count; i++)
            Nodes[i].SetSelected(i == SelectedNodeIndex);
    }

    private void NotifySelection() => Notify(
        nameof(SelectedNodeIndex), nameof(SelectedNode), nameof(HasSelectedNode),
        nameof(CanSelectPrevious), nameof(CanSelectNext), nameof(PositionBadge), nameof(EmptyMessage));
}
