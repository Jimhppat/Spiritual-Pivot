using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class RegularTopologyViewModel : INotifyPropertyChanged
{
    private int _fixtureLevels;

    public RegularTopologyViewModel(string projectName, TopologyProfile profile)
    {
        ProjectName = projectName;
        Profile = profile;
        Counts = new LevelCountsViewModel(UpdatePreview);
        SetStructure(profile, Math.Min(profile.MaxFixtureLevels, 1));
    }

    public string ProjectName { get; }
    public TopologyProfile Profile { get; private set; }
    public LevelCountsViewModel Counts { get; }
    public RegularTopologyPlan? Plan { get; private set; }
    public bool CanGenerate => Plan is not null;
    public bool CanChooseFixtureLevels => Profile.AllowNestedFixtures;

    public int FixtureLevels
    {
        get => _fixtureLevels;
        set
        {
            if (_fixtureLevels != value) SetStructure(Profile, value);
        }
    }

    internal void SetStructure(TopologyProfile profile, int fixtureLevels)
    {
        Profile = profile;
        _fixtureLevels = fixtureLevels;
        Counts.Show(NodeType.Project, profile.PathWith(fixtureLevels));
        UpdatePreview();
        PropertyChanged?.Invoke(this, new(nameof(FixtureLevels)));
    }

    private void UpdatePreview()
    {
        Plan = Counts.Preview(
            counts => new RegularTopologyPlan(Profile, counts, FixtureLevels),
            plan => $"将新增 {plan.NodeCount:N0} 个节点，含 {plan.Totals[^1]:N0} 个产品位。");
        PropertyChanged?.Invoke(this, new(nameof(CanGenerate)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
