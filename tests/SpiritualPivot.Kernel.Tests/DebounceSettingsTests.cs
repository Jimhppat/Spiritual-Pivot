using System.Text.Json;
using SpiritualPivot.Desktop;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Kernel.Products;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>不良防抖参数的读取、保存与设置页草稿测试。</summary>
public sealed class DebounceSettingsTests : IDisposable
{
    private static readonly FailDebouncePolicy Custom = new(TimeSpan.FromSeconds(30), 7);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Debounce.");
    private string FilePath => Path.Combine(_directory.FullName, "settings.json");

    public void Dispose() => _directory.Delete(recursive: true);

    [Theory]
    [InlineData("""{"DefaultProjectPath":null}""", 5, 3)]
    [InlineData("""{"ContinuousFailSeconds":null,"ContinuousFailCount":null}""", 5, 3)]
    [InlineData("""{"ContinuousFailSeconds":60}""", 60, 3)]
    [InlineData("""{"ContinuousFailCount":9}""", 5, 9)]
    [InlineData("""{"ContinuousFailSeconds":3600,"ContinuousFailCount":100}""", 3600, 100)]
    public void MissingFields_UseTheirOwnDefaults(string json, int seconds, int count) =>
        Assert.Equal(new FailDebouncePolicy(TimeSpan.FromSeconds(seconds), count), Load(json).DebouncePolicy);

    [Theory]
    [InlineData("""{"ContinuousFailSeconds":0}""")]
    [InlineData("""{"ContinuousFailSeconds":3601}""")]
    [InlineData("""{"ContinuousFailSeconds":1.5}""")]
    [InlineData("""{"ContinuousFailSeconds":99999999999}""")]
    [InlineData("""{"ContinuousFailSeconds":"NaN"}""")]
    [InlineData("""{"ContinuousFailCount":0}""")]
    [InlineData("""{"ContinuousFailCount":101}""")]
    [InlineData("""{"ContinuousFailCount":-2147483648}""")]
    public void InvalidFile_IsRejected_AndNothingIsHalfApplied(string json)
    {
        File.WriteAllText(FilePath, json.Replace("{", $$"""{"RecipeDirectory":{{JsonSerializer.Serialize(_directory.FullName)}},"""));
        var settings = new StartupSettings(FilePath);

        Assert.Throws<InvalidDataException>(settings.Load);
        Assert.Equal((FailDebouncePolicy.Default, StartupSettings.DefaultRecipeDirectory), (settings.DebouncePolicy, settings.RecipeDirectory));
    }

    [Fact]
    public void Save_WritesIntegers_AndDirectoryOnlySavesKeepTheCustomValues()
    {
        var settings = new StartupSettings(FilePath);
        Save(settings, Custom);
        using (var json = JsonDocument.Parse(File.ReadAllText(FilePath)))
            Assert.Equal((30, 7), (json.RootElement.GetProperty("ContinuousFailSeconds").GetInt32(), json.RootElement.GetProperty("ContinuousFailCount").GetInt32()));

        var reloaded = Reload();
        Save(reloaded, null);
        Assert.Equal(Custom, reloaded.DebouncePolicy);
        Assert.Equal(Custom, Reload().DebouncePolicy);
    }

    [Fact]
    public void FailedSave_KeepsTheLivePolicy_AndLeavesNoTemporaryFile()
    {
        // 目标位置是文件夹，替换必然失败。
        Directory.CreateDirectory(FilePath);
        var settings = new StartupSettings(FilePath);

        Assert.ThrowsAny<Exception>(() => Save(settings, Custom));
        Assert.Equal(FailDebouncePolicy.Default, settings.DebouncePolicy);
        Assert.Empty(_directory.GetFiles());
    }

    [Fact]
    public async Task Editing_IsADraftUntilSaved()
    {
        var settings = new StartupSettings(FilePath);
        var editor = Edit(settings);
        Assert.Equal(("5", "3", false), (editor.FailSecondsText, editor.FailCountText, editor.CanResetDebounce));
        var changed = new List<string?>();
        editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        (editor.FailSecondsText, editor.FailCountText) = (" 30 ", "7");
        Assert.True(editor.CanResetDebounce);
        Assert.Equal(["FailSecondsText", "CanResetDebounce", "FailCountText", "CanResetDebounce"], changed);
        Assert.Equal(FailDebouncePolicy.Default, settings.DebouncePolicy);
        Assert.Null(await editor.SaveAsync());
        Assert.Equal((Custom, Custom), (settings.DebouncePolicy, Reload().DebouncePolicy));

        // 恢复默认后取消，已保存的值不变。
        var cancelled = Edit(settings);
        cancelled.ResetDebounce();
        Assert.Equal(("5", "3", false), (cancelled.FailSecondsText, cancelled.FailCountText, cancelled.CanResetDebounce));
        Assert.Equal((Custom, Custom), (settings.DebouncePolicy, Reload().DebouncePolicy));
        Assert.Equal("30", Edit(settings).FailSecondsText);
    }

    [Theory]
    [InlineData("", "3", "连续不良时间")]
    [InlineData(null, "3", "连续不良时间")]
    [InlineData("0", "3", "连续不良时间")]
    [InlineData("3601", "3", "连续不良时间")]
    [InlineData("1.5", "3", "连续不良时间")]
    [InlineData("5", "abc", "连续不良次数")]
    [InlineData("5", "101", "连续不良次数")]
    [InlineData("5", "-1", "连续不良次数")]
    public async Task InvalidDraft_IsReported_AndNothingIsSaved(string? seconds, string? count, string field)
    {
        var settings = new StartupSettings(FilePath);
        var editor = Edit(settings);
        (editor.FailSecondsText, editor.FailCountText) = (seconds, count);

        Assert.Contains(field, (await editor.SaveAsync())!.Value.Title);
        Assert.Equal(FailDebouncePolicy.Default, settings.DebouncePolicy);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task Save_MatchesDefaultDirectoriesCaseInsensitively_AndRejectsRelativePathsInViewModel()
    {
        var settings = new StartupSettings(FilePath);
        var upperDrivers = StartupSettings.DefaultDriverDirectory.ToUpperInvariant();
        var upperRecipes = StartupSettings.DefaultRecipeDirectory.ToUpperInvariant();
        settings.Save(_directory.FullName, null, upperDrivers, upperRecipes, Custom);

        if (OperatingSystem.IsWindows())
        {
            using var json = JsonDocument.Parse(File.ReadAllText(FilePath));
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("DriverDirectory").ValueKind);
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("RecipeDirectory").ValueKind);
        }

        // 相对路径的驱动目录与默认项目路径必须被 SettingsViewModel 拦截，防止下次启动锁死。
        var editor = Edit(settings);
        editor.DriverDirectory = @"relative\drivers";
        var driverErr = await editor.SaveAsync();
        Assert.NotNull(driverErr);
        Assert.Contains("驱动目录", driverErr.Value.Title);

        editor = Edit(settings);
        editor.SelectedPath = @"relative\demo.db";
        var pathErr = await editor.SaveAsync();
        Assert.NotNull(pathErr);
        Assert.Contains("默认打开项目", pathErr.Value.Title);
    }

    private static SettingsViewModel Edit(StartupSettings settings) => new(settings, null);

    private void Save(StartupSettings settings, FailDebouncePolicy? policy) =>
        settings.Save(_directory.FullName, null, StartupSettings.DefaultDriverDirectory, null, policy);

    private StartupSettings Load(string json)
    {
        File.WriteAllText(FilePath, json);
        return Reload();
    }

    private StartupSettings Reload()
    {
        var settings = new StartupSettings(FilePath);
        settings.Load();
        return settings;
    }
}
