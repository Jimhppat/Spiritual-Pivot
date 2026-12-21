using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace SpiritualPivot.Desktop.Views;

public partial class ProjectDialog : Window
{
    internal enum Choice { Cancel, Accept, Discard }

    internal static readonly string ProjectDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        "Spiritual Pivot", "Projects");

    public ProjectDialog() => InitializeComponent();

    private ProjectDialog(string title, string message, string action) : this()
    {
        Title = title;
        Message.Text = message;
        Accept.Content = action;
    }

    internal static async Task<string?> PickProjectAsync(Window owner, string title)
    {
        using var directory = Directory.Exists(ProjectDirectory)
            ? await owner.StorageProvider.TryGetFolderFromPathAsync(ProjectDirectory) : null;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [new FilePickerFileType("项目数据库") { Patterns = ["*.db"] }],
            SuggestedStartLocation = directory
        });
        if (files.Count == 0) return null;
        using var file = files[0];
        return file.TryGetLocalPath() ?? throw new IOException("请选择本地项目数据库文件。");
    }

    internal static async Task<string?> GetProjectNameAsync(Window owner)
    {
        var dialog = new ProjectDialog("新建项目", $"项目将保存在\n{ProjectDirectory}", "创建");
        dialog.ProjectName.IsVisible = true;
        dialog.Accept.IsEnabled = false;
        dialog.Accept.IsDefault = true;
        dialog.Opened += (_, _) => dialog.ProjectName.Focus();
        return await dialog.ShowDialog<Choice>(owner) == Choice.Accept ? dialog.ProjectName.Text!.Trim() : null;
    }

    internal static Task<Choice> AskToSaveAsync(Window owner, string name)
    {
        var dialog = new ProjectDialog("未保存的修改", $"是否保存对“{name}”的修改？", "保存");
        dialog.Discard.IsVisible = true;
        return dialog.ShowDialog<Choice>(owner);
    }

    internal static async Task<bool> ConfirmReductionAsync(Window owner, string message) =>
        await new ProjectDialog("确认缩减拓扑", message, "确认移除").ShowDialog<Choice>(owner) == Choice.Accept;

    internal static async Task<bool> ConfirmAsync(Window owner, string title, string message, string action) =>
        await new ProjectDialog(title, message, action).ShowDialog<Choice>(owner) == Choice.Accept;

    internal static Task ShowErrorAsync(Window owner, string title, Exception error)
    {
        var dialog = new ProjectDialog(title, error.Message, "确定");
        dialog.Cancel.IsVisible = false;
        dialog.Accept.IsDefault = true;
        return dialog.ShowDialog<Choice>(owner);
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e) =>
        Accept.IsEnabled = !string.IsNullOrWhiteSpace(ProjectName.Text);

    private void OnAccept(object? sender, RoutedEventArgs e) => Close(Choice.Accept);
    private void OnDiscard(object? sender, RoutedEventArgs e) => Close(Choice.Discard);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(Choice.Cancel);
}
