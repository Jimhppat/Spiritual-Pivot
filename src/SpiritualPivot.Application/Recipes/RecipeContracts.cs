using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Application.Recipes;

/// <summary>老化配方文件与目录读写接口。</summary>
public interface IBurnInRecipeStore
{
    const string Extension = ".burnin";

    /// <summary>读取目录中的全部配方，损坏文件单独列出。</summary>
    RecipeCatalog List(string directory);

    /// <summary>从指定 .burnin 文件装载配方。</summary>
    RecipeDocument Load(string filePath);

    /// <summary>在目录中新建配方文件，同名文件已存在时拒绝覆盖。</summary>
    RecipeDocument Create(string directory, string fileName, BurnInRecipe recipe);

    /// <summary>保存配方到指定 .burnin 文件。</summary>
    RecipeDocument Save(string filePath, BurnInRecipe recipe, bool overwrite = true);

    /// <summary>删除指定 .burnin 配方文件。</summary>
    void Delete(string filePath);
}

/// <summary>已落盘的配方文件快照。</summary>
public sealed record RecipeDocument(string FilePath, BurnInRecipe Recipe, DateTimeOffset UpdatedAt)
{
    public string FileName => Path.GetFileName(FilePath);
}

/// <summary>未能读取的配方文件及原因。</summary>
public sealed record RecipeFailure(string FilePath, string Reason)
{
    public string FileName => Path.GetFileName(FilePath);
}

/// <summary>配方目录扫描结果。</summary>
public sealed record RecipeCatalog(IReadOnlyList<RecipeDocument> Items, IReadOnlyList<RecipeFailure> Failures);

/// <summary>独立测试流程文件与目录读写接口。</summary>
public interface ITestFlowStore
{
    const string Extension = ".flow";

    /// <summary>读取目录中的全部测试流程，损坏文件单独列出。</summary>
    FlowCatalog List(string directory);

    /// <summary>从指定 .flow 文件装载测试流程。</summary>
    FlowDocument Load(string filePath);

    /// <summary>在目录中新建测试流程文件，同名文件已存在时拒绝覆盖。</summary>
    FlowDocument Create(string directory, string fileName, TestFlow flow);

    /// <summary>保存测试流程到指定 .flow 文件。</summary>
    FlowDocument Save(string filePath, TestFlow flow, bool overwrite = true);

    /// <summary>删除指定 .flow 文件。</summary>
    void Delete(string filePath);
}

/// <summary>已落盘的测试流程文件快照。</summary>
public sealed record FlowDocument(string FilePath, TestFlow Flow, DateTimeOffset UpdatedAt)
{
    public string FileName => Path.GetFileName(FilePath);
}

/// <summary>未能读取的测试流程文件及原因。</summary>
public sealed record FlowFailure(string FilePath, string Reason)
{
    public string FileName => Path.GetFileName(FilePath);
}

/// <summary>测试流程目录扫描结果。</summary>
public sealed record FlowCatalog(IReadOnlyList<FlowDocument> Items, IReadOnlyList<FlowFailure> Failures);
