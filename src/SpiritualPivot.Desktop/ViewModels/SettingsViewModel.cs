using System.ComponentModel;
using SpiritualPivot.Persistence;

namespace SpiritualPivot.Desktop.ViewModels;

internal sealed class SettingsViewModel(StartupSettings settings, string? currentProjectPath) : INotifyPropertyChanged
{
    public string? CurrentProjectPath => currentProjectPath;
    public bool HasSelection => SelectedPath is not null;
    public string ProjectName => Path.GetFileNameWithoutExtension(SelectedPath) ?? "未设置";
    public bool CanUseCurrent => currentProjectPath is not null && currentProjectPath != SelectedPath;

    public string? SelectedPath
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedPath)));
            PropertyChanged?.Invoke(this, new(nameof(HasSelection)));
            PropertyChanged?.Invoke(this, new(nameof(ProjectName)));
            PropertyChanged?.Invoke(this, new(nameof(CanUseCurrent)));
        }
    } = settings.DefaultProjectPath;

    public Task SaveAsync()
    {
        var path = SelectedPath;
        return Task.Run(() =>
        {
            // 复用项目打开流程校验数据库和配套的物理编号文件，不替换当前编辑会话。
            if (path is not null) TopologyProject.Open(path);
            settings.Save(path);
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
