using System.ComponentModel;
using SpiritualPivot.Application.Topology;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class NewProjectViewModel : INotifyPropertyChanged
{
    private readonly RegularTopologyViewModel _topology = new("新建项目");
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

    public IReadOnlyList<RegularTopologyViewModel.Level> Levels => _topology.Levels;

    public RegularTopologyPlan? Plan => _topology.Plan;

    public string Summary => _topology.Summary;

    public bool CanCreate => !string.IsNullOrWhiteSpace(ProjectName) && _topology.CanGenerate;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnTopologyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RegularTopologyViewModel.Summary) or
            nameof(RegularTopologyViewModel.CanGenerate))
        {
            Notify(nameof(Summary), nameof(Plan), nameof(CanCreate));
        }
    }

    private void Notify(params string[] properties)
    {
        foreach (var property in properties)
            PropertyChanged?.Invoke(this, new(property));
    }
}
