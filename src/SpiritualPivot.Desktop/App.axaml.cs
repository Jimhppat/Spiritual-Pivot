using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SpiritualPivot.Application.Auth;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Desktop.ViewModels;
using SpiritualPivot.Desktop.Views;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence.Auth;

namespace SpiritualPivot.Desktop;

public partial class App : Avalonia.Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartDesktop(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AuthSession auth;
        try
        {
            auth = new AuthSession(new SqliteUserStore(), new JsonLoginCache(), AppBlackBox.Recorder);
        }
        catch (Exception ex)
        {
            AppLog.Failure("认证", "初始化账号数据库失败", ex);
            AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Critical, "Auth.StoreFailed",
                $"初始化账号数据库失败：{ex.Message}");
            var dialog = CreateStartupErrorWindow(ex);
            dialog.Closed += (_, _) => desktop.Shutdown();
            desktop.MainWindow = dialog;
            return;
        }

        var login = new LoginWindow(new LoginViewModel(auth));
        login.Closed += (_, _) =>
        {
            if (auth.CurrentUser is null)
            {
                desktop.Shutdown();
                return;
            }

            var main = new MainWindow(auth);
            main.Closed += (_, _) => desktop.Shutdown();
            desktop.MainWindow = main;
            main.Show();
        };
        desktop.MainWindow = login;
    }

    private static Window CreateStartupErrorWindow(Exception error)
    {
        var dialog = new ProjectDialog
        {
            Title = "初始化账号系统失败",
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true
        };
        dialog.Message.Text = error.Message;
        dialog.Accept.Content = "退出";
        dialog.Accept.IsDefault = true;
        dialog.Cancel.IsVisible = false;
        return dialog;
    }
}
