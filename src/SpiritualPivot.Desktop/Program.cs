using Avalonia;
using Serilog;
using SpiritualPivot.Desktop.Logging;

namespace SpiritualPivot.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppLog.Start(AppLog.DirectoryPath);
        var log = AppLog.For("程序");
        log.Information("程序启动，版本 {Version}", typeof(Program).Assembly.GetName().Version?.ToString(3));
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            log.Information("程序退出");
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect();
}
