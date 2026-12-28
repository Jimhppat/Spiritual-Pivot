using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>独立测试流程管理页视图模型。</summary>
public sealed class FlowsPageViewModel : INotifyPropertyChanged
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ITestFlowStore _store;
    private readonly Func<Guid, IReadOnlyList<string>>? _referencedBy;
    private readonly IBlackBoxRecorder _blackBox;
    private List<FlowRow> _allRows = [];

    public FlowsPageViewModel(
        ITestFlowStore store,
        string flowDirectory,
        Func<Guid, IReadOnlyList<string>>? referencedBy = null,
        IBlackBoxRecorder? blackBox = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _referencedBy = referencedBy;
        _blackBox = blackBox ?? AppBlackBox.Recorder;
        FlowDirectory = flowDirectory;
    }

    /// <summary>流程目录已重新读取。</summary>
    internal event Action? Reloaded;

    public string FlowDirectory { get; private set; }
    public IReadOnlyList<FlowRow> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;
    public bool ShowEmptyActions => !HasItems && string.IsNullOrWhiteSpace(Filter);
    public string EmptyMessage => string.IsNullOrWhiteSpace(Filter) ? "暂无测试流程" : "没有符合的测试流程";
    public IReadOnlyList<string> Errors { get; private set; } = [];
    public bool HasErrors => Errors.Count > 0;
    public string Status { get; private set; } = "";
    public bool HasSelection => SelectedItem is not null;

    /// <summary>正在编辑的测试流程，为空时显示列表。</summary>
    public FlowEditorViewModel? Editor { get; private set; }
    public bool IsEditing => Editor is not null;

    /// <summary>打开后，文件又被其他程序改过。</summary>
    public bool IsEditedFileChanged => Editor?.Document is { } document && File.Exists(document.FilePath) &&
        File.GetLastWriteTimeUtc(document.FilePath) != document.UpdatedAt.UtcDateTime;

    public FlowRow? SelectedItem
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(SelectedItem), nameof(HasSelection));
        }
    }

    public string? Filter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Notify(nameof(Filter), nameof(EmptyMessage), nameof(ShowEmptyActions));
            ApplyFilter(SelectedItem?.FilePath);
        }
    } = "";

    public void SetDirectory(string directory)
    {
        if (PathComparer.Equals(FlowDirectory, directory)) return;
        FlowDirectory = directory;
        Notify(nameof(FlowDirectory));
        Reload();
    }

    public void Reload(string? selectFilePath = null)
    {
        var preferredPath = selectFilePath ?? SelectedItem?.FilePath;
        var catalog = _store.List(FlowDirectory);
        _allRows = [.. catalog.Items.Select(static doc => new FlowRow(doc))];
        Errors = [.. catalog.Failures.Select(static f => $"{f.FileName}：{f.Reason}")];
        Notify(nameof(Errors), nameof(HasErrors));
        ApplyFilter(preferredPath);
        Reloaded?.Invoke();
    }

    public FlowDocument Create(string fileName, string name)
    {
        var flow = new TestFlow(Guid.CreateVersion7(), name, new StepPlan([]));
        var document = _store.Create(FlowDirectory, fileName, flow);
        AppLog.For("流程").Information("新建测试流程“{Name}”（文件：{File}）", document.Flow.Name, document.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Flow.Created",
            $"新建测试流程“{document.Flow.Name}”（文件：{document.FileName}）", targetName: document.Flow.Name);

        ClearFilterIfHidden(document);
        Reload(document.FilePath);
        return document;
    }

    /// <summary>重新读取流程后打开搭积木编排页。</summary>
    public void Edit(FlowRow row)
    {
        var document = _store.Load(row.FilePath);
        SetEditor(new(document, flow => Update(document.FilePath, flow)));
    }

    /// <summary>回到列表，没有保存的修改会丢失。</summary>
    public void CloseEditor() => SetEditor(null);

    private void SetEditor(FlowEditorViewModel? editor)
    {
        Editor = editor;
        Notify(nameof(Editor), nameof(IsEditing));
    }

    private FlowDocument Update(string filePath, TestFlow flow)
    {
        var document = _store.Save(filePath, flow);
        AppLog.For("流程").Information("保存测试流程“{Name}”（文件：{File}）", document.Flow.Name, document.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Flow.Updated",
            $"保存测试流程“{document.Flow.Name}”（文件：{document.FileName}）", targetName: document.Flow.Name);

        ClearFilterIfHidden(document);
        Reload(document.FilePath);
        return document;
    }

    public void Delete(FlowRow target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_referencedBy?.Invoke(target.FlowId) is { Count: > 0 } refs)
            throw new InvalidOperationException($"测试流程“{target.Name}”正被以下配方引用，不能删除：{string.Join("、", refs)}。");

        var index = -1;
        for (var i = 0; i < Items.Count; i++)
        {
            if (PathComparer.Equals(Items[i].FilePath, target.FilePath)) { index = i; break; }
        }

        var nextPath = index >= 0 && index + 1 < Items.Count ? Items[index + 1].FilePath
            : index > 0 ? Items[index - 1].FilePath : null;

        _store.Delete(target.FilePath);
        AppLog.For("流程").Information("删除测试流程“{Name}”（文件：{File}）", target.Name, target.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Flow.Deleted",
            $"删除测试流程“{target.Name}”（文件：{target.FileName}）", targetName: target.Name);

        Reload(nextPath);
    }

    private void ClearFilterIfHidden(FlowDocument document)
    {
        if (!MatchesFilter(document, Filter)) Filter = "";
    }

    private void ApplyFilter(string? preferredPath)
    {
        var keyword = Filter?.Trim();
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allRows
            : _allRows.Where(row => MatchesFilter(row.Document, keyword)).ToList();

        Items = filtered;
        Status = _allRows.Count == 0 ? ""
            : string.IsNullOrEmpty(keyword) ? $"共 {_allRows.Count} 个流程"
            : $"{filtered.Count} / {_allRows.Count} 个流程";

        Notify(nameof(Items), nameof(HasItems), nameof(EmptyMessage), nameof(ShowEmptyActions), nameof(Status));
        SelectedItem = (preferredPath is null
            ? null
            : filtered.FirstOrDefault(row => PathComparer.Equals(row.FilePath, preferredPath)))
            ?? filtered.FirstOrDefault();
    }

    private static bool MatchesFilter(FlowDocument document, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return true;
        var term = keyword.Trim();
        return document.Flow.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               document.FileName.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>界面展示的测试流程列表行。</summary>
public sealed record FlowRow(FlowDocument Document)
{
    public Guid FlowId => Document.Flow.Id;
    public string FilePath => Document.FilePath;
    public string FileName => Document.FileName;
    public string Name => Document.Flow.Name;
    public int StepCount { get; } = CountSteps(Document.Flow.Plan.Items);
    public int ParamStepCount { get; } = Document.Flow.Plan.ParameterSteps().Count;
    public string Summary => $"{StepCount} 步 · {ParamStepCount} 项参数";
    public string UpdatedText => Document.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static int CountSteps(IReadOnlyList<PlanItem> items) =>
        items.Sum(item => item is PlanLoop loop ? CountSteps(loop.Items) : 1);
}
