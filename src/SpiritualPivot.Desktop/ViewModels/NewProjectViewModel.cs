using System.ComponentModel;
using SpiritualPivot.Application.Topology;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class NewProjectViewModel : INotifyPropertyChanged
{
    private readonly RegularTopologyViewModel _topology =
        new("新建项目", TopologyProfile.Full with { AllowNestedFixtures = true });
    private string? _projectName;

    public NewProjectViewModel()
    {
        _topology.PropertyChanged += OnTopologyPropertyChanged;
    }

    public string? ProjectName
    {
        get => _projectName;
        set
        {
            if (_projectName == value) return;
            _projectName = value;
            Notify(nameof(ProjectName), nameof(CanCreate));
        }
    }

    public LevelCountsViewModel Counts => _topology.Counts;

    public bool EnableLayer
    {
        get => _topology.Profile.EnableLayer;
        set => SetStructure(_topology.Profile with { EnableLayer = value }, FixtureLevels, nameof(EnableLayer));
    }

    public bool EnableSlot
    {
        get => _topology.Profile.EnableSlot;
        set => SetStructure(_topology.Profile with { EnableSlot = value }, FixtureLevels, nameof(EnableSlot));
    }

    /// <summary>选 0 时整个项目不用治具。</summary>
    public int FixtureLevels
    {
        get => _topology.FixtureLevels;
        set => SetStructure(
            _topology.Profile with { EnableFixture = value > 0, AllowNestedFixtures = value > 0 }, value, nameof(FixtureLevels));
    }

    public RegularTopologyPlan? Plan => _topology.Plan;

    public bool CanCreate => !string.IsNullOrWhiteSpace(ProjectName) && _topology.CanGenerate;

    private void SetStructure(TopologyProfile profile, int fixtureLevels, string property)
    {
        if (profile == _topology.Profile && fixtureLevels == FixtureLevels) return;
        _topology.SetStructure(profile, fixtureLevels);
        Notify(property);
    }

    private void OnTopologyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RegularTopologyViewModel.CanGenerate)) Notify(nameof(Plan), nameof(CanCreate));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var name in properties) PropertyChanged?.Invoke(this, new(name));
    }
}
