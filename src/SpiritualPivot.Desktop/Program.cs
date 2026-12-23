using Avalonia;
using Serilog;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;

namespace SpiritualPivot.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppLog.Start(AppLog.DirectoryPath);
        AppBlackBox.Start();
        var version = typeof(Program).Assembly.GetName().Version?.ToString(3);
        var log = AppLog.For("程序");
        log.Information("程序启动，版本 {Version}", version);
        AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Info, "System.Start", $"程序启动（版本 {version}）");
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            log.Information("程序退出");
            AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Info, "System.Exit", "程序正常退出");
        }
        finally
        {
            AppBlackBox.Stop();
            Log.CloseAndFlush();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect();
}
