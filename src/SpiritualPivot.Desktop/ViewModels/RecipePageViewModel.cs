using System.ComponentModel;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Recipes;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Desktop.ViewModels;

/// <summary>测试配方管理页视图模型。</summary>
public sealed class RecipePageViewModel : INotifyPropertyChanged
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IBurnInRecipeStore _store;
    private readonly IBlackBoxRecorder _blackBox;
    private readonly HashSet<string> _externalPaths = new(PathComparer);
    private List<RecipeRow> _allRows = [];

    public RecipePageViewModel(IBurnInRecipeStore store, string recipeDirectory, IBlackBoxRecorder? blackBox = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _blackBox = blackBox ?? AppBlackBox.Recorder;
        RecipeDirectory = recipeDirectory;
    }

    public string RecipeDirectory { get; private set; }
    public IReadOnlyList<RecipeRow> Items { get; private set; } = [];
    public bool HasItems => Items.Count > 0;
    public bool ShowEmptyActions => !HasItems && string.IsNullOrWhiteSpace(Filter);
    public string EmptyMessage => string.IsNullOrWhiteSpace(Filter) ? "暂无配方" : "没有符合的配方";
    public IReadOnlyList<string> Errors { get; private set; } = [];
    public bool HasErrors => Errors.Count > 0;
    public string Status { get; private set; } = "";
    public bool HasSelection => SelectedItem is not null;

    /// <summary>正在编辑的配方，为空时显示列表。</summary>
    public StepEditorViewModel? Editor { get; private set; }
    public bool IsEditing => Editor is not null;

    /// <summary>打开后，文件又被其他程序改过。</summary>
    public bool IsEditedFileChanged => Editor?.Document is { } document && File.Exists(document.FilePath) &&
        File.GetLastWriteTimeUtc(document.FilePath) != document.UpdatedAt.UtcDateTime;

    public RecipeRow? SelectedItem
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
        if (PathComparer.Equals(RecipeDirectory, directory)) return;
        RecipeDirectory = directory;
        Notify(nameof(RecipeDirectory));
        Reload();
    }

    public void Reload(string? selectFilePath = null)
    {
        var preferredPath = selectFilePath ?? SelectedItem?.FilePath;
        var catalog = _store.List(RecipeDirectory);
        var loadedPaths = new HashSet<string>(catalog.Items.Select(static item => item.FilePath), PathComparer);
        var rows = catalog.Items.Select(static doc => new RecipeRow(doc, IsExternal: false)).ToList();
        var errors = catalog.Failures.Select(static f => $"{f.FileName}：{f.Reason}").ToList();

        foreach (var externalPath in _externalPaths.OrderBy(static p => p, PathComparer).ToArray())
        {
            if (loadedPaths.Contains(externalPath) || IsInRecipeDirectory(externalPath))
            {
                _externalPaths.Remove(externalPath);
                continue;
            }

            if (!File.Exists(externalPath))
            {
                _externalPaths.Remove(externalPath);
                continue;
            }

            try
            {
                rows.Add(new RecipeRow(_store.Load(externalPath), IsExternal: true));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                _externalPaths.Remove(externalPath);
                errors.Add($"{Path.GetFileName(externalPath)}：{ex.Message}");
            }
        }

        _allRows = rows;
        Errors = errors;
        Notify(nameof(Errors), nameof(HasErrors));
        ApplyFilter(preferredPath);
    }

    public RecipeDocument Create(string fileName, string name, string productName)
    {
        var document = _store.Create(RecipeDirectory, fileName, new BurnInRecipe(name, productName));
        AppLog.For("配方").Information("新建配方“{Name}”（产品：{Product}，文件：{File}）",
            document.Recipe.Name, document.Recipe.ProductName, document.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Recipe.Created",
            $"新建配方“{document.Recipe.Name}”（产品：{document.Recipe.ProductName}，文件：{document.FileName}）",
            targetName: document.Recipe.Name);

        ClearFilterIfHidden(document);
        Reload(document.FilePath);
        return document;
    }

    /// <summary>重新读取配方后打开流程编辑。</summary>
    public void Edit(RecipeRow row)
    {
        var document = _store.Load(row.FilePath);
        SetEditor(new(document, recipe => Update(document.FilePath, recipe)));
    }

    /// <summary>回到列表，没有保存的修改会丢失。</summary>
    public void CloseEditor() => SetEditor(null);

    private void SetEditor(StepEditorViewModel? editor)
    {
        Editor = editor;
        Notify(nameof(Editor), nameof(IsEditing));
    }

    private RecipeDocument Update(string filePath, BurnInRecipe recipe)
    {
        var document = _store.Save(filePath, recipe);
        AppLog.For("配方").Information("保存配方“{Name}”（产品：{Product}，文件：{File}）",
            document.Recipe.Name, document.Recipe.ProductName, document.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Recipe.Updated",
            $"保存配方“{document.Recipe.Name}”（产品：{document.Recipe.ProductName}，文件：{document.FileName}）",
            targetName: document.Recipe.Name);

        ClearFilterIfHidden(document);
        Reload(document.FilePath);
        return document;
    }

    public void Delete(RecipeRow target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var index = -1;
        for (var i = 0; i < Items.Count; i++)
        {
            if (PathComparer.Equals(Items[i].FilePath, target.FilePath)) { index = i; break; }
        }

        var nextPath = index >= 0 && index + 1 < Items.Count ? Items[index + 1].FilePath
            : index > 0 ? Items[index - 1].FilePath : null;

        _store.Delete(target.FilePath);
        _externalPaths.Remove(target.FilePath);
        AppLog.For("配方").Information("删除配方“{Name}”（文件：{File}）", target.Name, target.FileName);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Recipe.Deleted",
            $"删除配方“{target.Name}”（文件：{target.FileName}）",
            targetName: target.Name);

        Reload(nextPath);
    }

    public RecipeDocument LoadScript(string filePath)
    {
        RecipeDocument document;
        try
        {
            document = _store.Load(filePath);
        }
        catch (Exception ex)
        {
            var fileName = string.IsNullOrWhiteSpace(filePath) ? "未知文件" : Path.GetFileName(filePath);
            _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Warning, "Recipe.LoadFailed",
                $"装载配方脚本“{fileName}”失败：{ex.Message}", targetName: fileName);
            throw;
        }

        if (!IsInRecipeDirectory(document.FilePath))
            _externalPaths.Add(document.FilePath);

        AppLog.For("配方").Information("装载配方“{Name}”（产品：{Product}，文件：{Path}）",
            document.Recipe.Name, document.Recipe.ProductName, document.FilePath);
        _blackBox.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Recipe.Loaded",
            $"装载配方“{document.Recipe.Name}”（产品：{document.Recipe.ProductName}，文件：{document.FileName}）",
            targetName: document.Recipe.Name);

        ClearFilterIfHidden(document);
        Reload(document.FilePath);
        return document;
    }

    private void ClearFilterIfHidden(RecipeDocument document)
    {
        if (!MatchesFilter(document, Filter))
        {
            Filter = "";
        }
    }

    private void ApplyFilter(string? preferredPath)
    {
        var keyword = Filter?.Trim();
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allRows
            : _allRows.Where(row => MatchesFilter(row.Document, keyword)).ToList();

        Items = filtered;
        Status = _allRows.Count == 0 ? ""
            : string.IsNullOrEmpty(keyword) ? $"共 {_allRows.Count} 个配方"
            : $"{filtered.Count} / {_allRows.Count} 个配方";

        Notify(nameof(Items), nameof(HasItems), nameof(EmptyMessage), nameof(ShowEmptyActions), nameof(Status));
        SelectedItem = (preferredPath is null
            ? null
            : filtered.FirstOrDefault(row => PathComparer.Equals(row.FilePath, preferredPath)))
            ?? filtered.FirstOrDefault();
    }

    private static bool MatchesFilter(RecipeDocument document, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return true;
        var term = keyword.Trim();
        return document.Recipe.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               document.Recipe.ProductName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               document.FileName.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsInRecipeDirectory(string filePath)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        return parent is not null &&
               PathComparer.Equals(
                   Path.TrimEndingDirectorySeparator(parent),
                   Path.TrimEndingDirectorySeparator(Path.GetFullPath(RecipeDirectory)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(params ReadOnlySpan<string> names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>界面展示的配方列表行。</summary>
public sealed record RecipeRow(RecipeDocument Document, bool IsExternal)
{
    public string FilePath => Document.FilePath;
    public string FileName => Document.FileName;
    public string Name => Document.Recipe.Name;
    public string ProductName => Document.Recipe.ProductName;
    public string Location => IsExternal ? Document.FilePath : Document.FileName;
    public string UpdatedText => Document.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}
