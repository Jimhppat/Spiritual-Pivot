using System.ComponentModel;
using System.Text;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>选中范围的治具层数和每级数量。</summary>
internal sealed class FixtureLayoutViewModel : INotifyPropertyChanged
{
    private readonly TopologyProfile _profile;
    private readonly RemovalImpact _removal;
    private readonly int _holders;

    public FixtureLayoutViewModel(TopologyEditor editor, TopologyNodeViewModel scope)
    {
        _profile = editor.Profile;
        _removal = editor.PreviewFixtureRebuild(scope.Id);
        var holders = editor.GetFixtureHolders(scope.Id);
        _holders = holders.Count;
        Scope = scope.Type == _profile.FixtureHolder ? scope.Path
            : $"{scope.Path}，{_holders} 个{NodeTypes.LabelOf(_profile.FixtureHolder)}";
        Counts = new LevelCountsViewModel(UpdatePreview);
        FixtureLevels = FillFrom(editor, holders[0]);
    }

    public string Scope { get; }
    public LevelCountsViewModel Counts { get; }
    public RegularTopologyPlan? Plan { get; private set; }
    public bool CanApply => Plan is not null;

    public int FixtureLevels
    {
        get;
        set
        {
            if (field == value && Counts.Levels.Count > 0) return;
            field = value;
            Counts.Show(_profile.FixtureHolder, _profile.FixturePath(value));
            UpdatePreview();
            PropertyChanged?.Invoke(this, new(nameof(FixtureLevels)));
        }
    }

    // 预填第一个节点现有的结构，没有下级时默认一层。
    private int FillFrom(TopologyEditor editor, TopologyNode holder)
    {
        var levels = 0;
        var children = editor.GetChildren(holder.Id);
        if (children.Count == 0) return 1;
        while (children.Count > 0)
        {
            Counts.Fill(children[0].Type, children.Count);
            levels = Math.Max(levels, children[0].Type.FixtureLevel());
            children = editor.GetChildren(children[0].Id);
        }

        return levels;
    }

    private void UpdatePreview()
    {
        Plan = Counts.Preview(
            counts => RegularTopologyPlan.ForFixtures(_profile, FixtureLevels, counts, _holders), Describe);
        PropertyChanged?.Invoke(this, new(nameof(CanApply)));
    }

    private string Describe(RegularTopologyPlan plan)
    {
        var text = new StringBuilder("将");
        if (_removal.Nodes > 0)
        {
            text.Append($"移除 {_removal.Nodes:N0} 个节点");
            if (_removal.Channels > 0) text.Append($"和上面的 {_removal.Channels:N0} 个通道及其映射");
            text.Append('，');
        }

        text.Append($"新增 {plan.NodeCount:N0} 个节点，含 {plan.Totals[^1]:N0} 个产品位。");
        if (_removal.GroupMembers > 0) text.Append($"\n将有 {_removal.GroupMembers:N0} 个节点移出控制组或温区。");
        if (_removal.Points > 0) text.Append($"\n保留 {_removal.Points:N0} 个 PLC 点位，清除它们的物理归属和信号。");
        return text.ToString();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
