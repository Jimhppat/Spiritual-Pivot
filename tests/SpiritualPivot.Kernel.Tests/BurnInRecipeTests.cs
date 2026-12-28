using System.Text;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Desktop;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Recipes;
using SpiritualPivot.Kernel.Steps;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BurnInRecipeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("SpiritualPivot.Recipes.").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void KernelModel_TrimsNames_AllowsSlashesAndColons_AndRejectsInvalidValues()
    {
        var recipe = new BurnInRecipe("  12V/2A:常温老化测试  ", "  SP-Module/A1  ");
        Assert.Equal("12V/2A:常温老化测试", recipe.Name);
        Assert.Equal("SP-Module/A1", recipe.ProductName);

        Assert.Throws<ArgumentException>(() => new BurnInRecipe("", "产品A"));
        Assert.Throws<ArgumentException>(() => new BurnInRecipe("   ", "产品A"));
        Assert.Throws<ArgumentException>(() => new BurnInRecipe("配方A", "  "));
        Assert.Throws<ArgumentException>(() => new BurnInRecipe("配方\n换行", "产品A"));
        Assert.Throws<ArgumentException>(() => new BurnInRecipe("配方A", "产品\t制表"));
        Assert.Throws<ArgumentException>(() => new BurnInRecipe(new string('A', BurnInRecipe.MaxNameLength + 1), "产品A"));
        Assert.Throws<ArgumentException>(() => recipe with { Name = "   " });
        Assert.Throws<ArgumentException>(() => recipe with { ProductName = "bad\0name" });
    }

    [Fact]
    public void Store_Create_Update_Load_AndDelete_RoundTripsReadableUtf8Json()
    {
        var store = new BurnInRecipeStore();
        var recipesDir = Path.Combine(_root, "library");

        var created = store.Create(recipesDir, "aging-12v", new BurnInRecipe("12V/2.5A 常温老化", "SP-Power-01"));
        Assert.Equal("aging-12v.burnin", created.FileName);
        Assert.True(File.Exists(created.FilePath));

        var rawText = File.ReadAllText(created.FilePath, Encoding.UTF8);
        Assert.Contains("\"version\": 1", rawText);
        Assert.Contains("12V/2.5A 常温老化", rawText);

        // 同名文件拒绝覆盖且原内容不受损。
        Assert.Throws<IOException>(() =>
            store.Create(recipesDir, "aging-12v.burnin", new BurnInRecipe("另一个配方", "另一个产品")));
        Assert.Equal("12V/2.5A 常温老化", store.Load(created.FilePath).Recipe.Name);

        // 修改内部配方名称与产品名称时，磁盘文件名保持解耦不变。
        var updated = store.Save(created.FilePath, new BurnInRecipe("24V/5A 高温满载老化", "SP-Power-02"));
        Assert.Equal(created.FilePath, updated.FilePath);
        var loaded = store.Load(created.FilePath);
        Assert.Equal("24V/5A 高温满载老化", loaded.Recipe.Name);
        Assert.Equal("SP-Power-02", loaded.Recipe.ProductName);

        store.Delete(created.FilePath);
        Assert.False(File.Exists(created.FilePath));
        Assert.Throws<FileNotFoundException>(() => store.Delete(created.FilePath));
    }

    [Fact]
    public void Store_Load_SupportsHandwrittenUtf8Bom_Comments_TrailingCommas_AndSharedOpenFile()
    {
        var store = new BurnInRecipeStore();
        var path = Path.Combine(_root, "handwritten.burnin");
        const string script = """
            // 工艺工程师手写老化脚本
            {
              "version": 1,
              "name": "48V 通信电源老化",
              /* 适用标准机架模块 */
              "productName": "SP-Telecom-48V",
            }
            """;

        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        using var externalEditorHandle = new FileStream(
            path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var loaded = store.Load(path);
        Assert.Equal("48V 通信电源老化", loaded.Recipe.Name);
        Assert.Equal("SP-Telecom-48V", loaded.Recipe.ProductName);
    }

    [Theory]
    [InlineData("""{"name":"A","productName":"B"}""", "version")]
    [InlineData("""{"version":1,"productName":"B"}""", "name")]
    [InlineData("""{"version":1,"name":"A"}""", "productName")]
    [InlineData("""{"version":0,"name":"A","productName":"B"}""", "版本")]
    [InlineData("""{"version":4,"name":"A","productName":"B","other":1}""", "升级软件")]
    [InlineData("""{"version":1,"name":"A","productName":"B","voltage":12}""", "未知字段")]
    [InlineData("[\n  1, 2\n]", "JSON 对象")]
    [InlineData("{\n  \"version\": 1,\n  \"name\": @invalid\n}", "第 3 行")]
    public void Store_Load_RejectsMalformedOrUnsupportedScriptsWithClearMessage(string content, string expectedMessagePart)
    {
        var store = new BurnInRecipeStore();
        var path = Path.Combine(_root, "invalid.burnin");
        File.WriteAllText(path, content, new UTF8Encoding(false));

        var error = Assert.Throws<InvalidDataException>(() => store.Load(path));
        Assert.Contains(expectedMessagePart, error.Message);
    }

    [Fact]
    public void Store_RejectsUtf16Encoding_WrongExtension_AndIllegalFileNames()
    {
        var store = new BurnInRecipeStore();
        var utf16Path = Path.Combine(_root, "utf16.burnin");
        File.WriteAllText(utf16Path, """{"version":1,"name":"A","productName":"B"}""", Encoding.Unicode);
        var encodingError = Assert.Throws<InvalidDataException>(() => store.Load(utf16Path));
        Assert.Contains("UTF-8", encodingError.Message);

        var jsonPath = Path.Combine(_root, "wrong.json");
        File.WriteAllText(jsonPath, """{"version":1,"name":"A","productName":"B"}""");
        Assert.Throws<ArgumentException>(() => store.Load(jsonPath));
        Assert.Throws<ArgumentException>(() => store.Delete(jsonPath));

        var recipe = new BurnInRecipe("测试", "产品");
        Assert.Throws<ArgumentException>(() => store.Create(_root, "../escape", recipe));
        Assert.Throws<ArgumentException>(() => store.Create(_root, "sub/file", recipe));
        Assert.Throws<ArgumentException>(() => store.Create(_root, "COM1", recipe));
        Assert.Throws<ArgumentException>(() => store.Create(_root, "   ", recipe));
    }

    [Fact]
    public void Store_List_IsolatesCorruptedFiles_WithoutBreakingValidRecipes()
    {
        var store = new BurnInRecipeStore();
        Assert.Empty(store.List(Path.Combine(_root, "not-created-yet")).Items);

        store.Create(_root, "b-second", new BurnInRecipe("配方二", "产品二"));
        store.Create(_root, "a-first", new BurnInRecipe("配方一", "产品一"));
        File.WriteAllText(Path.Combine(_root, "broken.burnin"), "{ bad json");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "ignored");

        var catalog = store.List(_root);
        Assert.Equal(["a-first.burnin", "b-second.burnin"], catalog.Items.Select(static i => i.FileName).ToArray());
        var failure = Assert.Single(catalog.Failures);
        Assert.Equal("broken.burnin", failure.FileName);
    }

    [Fact]
    public async Task ViewModel_SupportsCrud_Filtering_ExternalScriptLoading_AndBlackBoxAudit()
    {
        var sink = new MemorySink();
        await using var blackBox = new BlackBoxEngine(sink, flushInterval: TimeSpan.FromMilliseconds(20));
        var store = new BurnInRecipeStore();
        var libraryDir = Path.Combine(_root, "recipes");
        var externalDir = Path.Combine(_root, "external");
        Directory.CreateDirectory(externalDir);

        var externalPath = Path.Combine(externalDir, "ext-48v.burnin");
        store.Save(externalPath, new BurnInRecipe("外部48V脚本", "SP-Ext"));

        var flowStore = new TestFlowStore();
        var flowDir = Path.Combine(libraryDir, "Flows");
        var vm = new RecipePageViewModel(store, flowStore, libraryDir, flowDir, blackBox);
        vm.Reload();
        Assert.False(vm.HasItems);

        vm.Create("local-12v", "12V/3A老化", "SP-12V");
        Assert.Single(vm.Items);
        Assert.Equal("12V/3A老化", vm.SelectedItem?.Name);

        vm.LoadScript(externalPath);
        Assert.Equal(2, vm.Items.Count);
        Assert.True(vm.SelectedItem?.IsExternal);
        Assert.Equal(externalPath, vm.SelectedItem?.Location);

        vm.Filter = "SP-12V";
        Assert.Single(vm.Items);
        Assert.Equal("1 / 2 个配方", vm.Status);

        // 编辑后若不匹配原搜索词，自动清空搜索保持当前项可见。
        vm.Edit(vm.Items[0]);
        (vm.Editor!.Name, vm.Editor.ProductName) = ("24V老化", "SP-24V");
        Assert.False(vm.IsEditedFileChanged);
        Assert.True(vm.Editor.Save());
        Assert.False(vm.IsEditedFileChanged);
        File.SetLastWriteTimeUtc(vm.Editor.Document.FilePath, DateTime.UtcNow.AddMinutes(1));
        Assert.True(vm.IsEditedFileChanged);
        vm.CloseEditor();
        Assert.False(vm.IsEditing);
        Assert.Equal("", vm.Filter);
        Assert.Equal(2, vm.Items.Count);

        vm.Delete(vm.SelectedItem!);
        Assert.Single(vm.Items);

        var badExternal = Path.Combine(externalDir, "bad.burnin");
        File.WriteAllText(badExternal, "{ broken");
        Assert.Throws<InvalidDataException>(() => vm.LoadScript(badExternal));

        var actions = blackBox.GetRecent().Select(static e => e.Action).ToArray();
        Assert.Equal(["Recipe.Created", "Recipe.Loaded", "Recipe.Updated", "Recipe.Deleted", "Recipe.LoadFailed"], actions);
    }

    [Fact]
    public async Task ViewModel_BindsFlowAndSavesStepParams()
    {
        await using var blackBox = new BlackBoxEngine(new MemorySink(), flushInterval: TimeSpan.FromMilliseconds(20));
        var store = new BurnInRecipeStore();
        var flowStore = new TestFlowStore();
        var flowDir = Path.Combine(_root, "Flows");
        var powerOn = new PlanStep("power", isEnd: false);
        var flow = new TestFlow(Guid.CreateVersion7(), "标准上电", new StepPlan([powerOn, new PlanStep("power", isEnd: true)]));
        flowStore.Create(flowDir, "std", flow);

        var vm = new RecipePageViewModel(store, flowStore, _root, flowDir, blackBox);
        vm.Create("a", "配方甲", "产品", flow.Id);

        vm.Edit(vm.Items.Single());
        var pack = vm.Editor!.AddPack();
        var card = Assert.Single(vm.Editor.StepParamCards);
        card.Setpoints[0].ValueText = "12";
        card.VoltageMin!.ValueText = "11";
        card.VoltageMax!.ValueText = "13";
        var stage = vm.Editor.AddStage();
        stage.DurationText = "10";
        Assert.True(vm.Editor.Save());
        var path = vm.Editor.Document.FilePath;
        vm.CloseEditor();

        var saved = store.Load(path).Recipe;
        Assert.Equal(flow.Id, saved.FlowId);
        var savedPack = Assert.Single(saved.ParameterPacks);
        Assert.Equal((pack.Id, "参数1"), (savedPack.Id, savedPack.Name));
        Assert.Equal((12d, 11d, 13d), (
            savedPack.StepParams[powerOn.StepId]["voltage"].Number,
            savedPack.StepParams[powerOn.StepId]["voltageMin"].Number,
            savedPack.StepParams[powerOn.StepId]["voltageMax"].Number));
        var savedGroup = Assert.Single(saved.ScheduleGroups);
        Assert.Equal("时序组 1", savedGroup.Name);
        var savedStage = Assert.IsType<RecipeStage>(Assert.Single(savedGroup.Items));
        Assert.Equal((pack.Id, 10d, "min", 1), (savedStage.PackId, savedStage.Duration.Number!.Value, savedStage.Unit, savedStage.RepeatCount));
        Assert.Single(vm.Items);
        Assert.False(vm.HasErrors);
    }

    [Fact]
    public void StartupSettings_BackwardsCompatible_AndPersistsCustomRecipeDirectory()
    {
        var settingsPath = Path.Combine(_root, "settings.json");
        var legacyProjectDir = Path.Combine(_root, "Projects");
        File.WriteAllText(settingsPath, $$"""{"DefaultProjectPath":null,"ProjectDirectory":"{{legacyProjectDir.Replace("\\", "\\\\")}}"}""");

        var settings = new StartupSettings(settingsPath);
        settings.Load();
        Assert.Equal(StartupSettings.DefaultRecipeDirectory, settings.RecipeDirectory);

        var customRecipes = Path.Combine(_root, "CustomRecipes");
        settings.Save(legacyProjectDir, null, StartupSettings.DefaultDriverDirectory, customRecipes);

        var reloaded = new StartupSettings(settingsPath);
        reloaded.Load();
        Assert.Equal(customRecipes, reloaded.RecipeDirectory);
    }

    private sealed class MemorySink : IBlackBoxSink
    {
        public ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default) => default;
        public ValueTask DisposeAsync() => default;
    }
}
