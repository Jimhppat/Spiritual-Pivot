using System.Diagnostics;
using Serilog;
using Serilog.Core;

namespace SpiritualPivot.Desktop.Logging;

/// <summary>桌面端日志入口。写入当前用户目录下的按天文件，并在内存中保留最近记录供日志页面显示。</summary>
internal static class AppLog
{
    private const string FileTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] ({ProcessId}) {SourceContext} {Message:lj}{NewLine}{Exception}";

    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spiritual Pivot", "logs");

    public static LogBuffer Recent { get; } = new(1000);

    public static ILogger For(string source) => Log.ForContext(Constants.SourceContextPropertyName, source);

    public static Logger Create(string directory, LogBuffer recent) => new LoggerConfiguration()
        .MinimumLevel.Information()
        .Enrich.WithProperty("ProcessId", Environment.ProcessId)
        .WriteTo.Sink(recent)
        // 允许同时运行多个实例，因此共享写入同一文件。
        .WriteTo.File(Path.Combine(directory, "spiritual-pivot-.log"), outputTemplate: FileTemplate,
            rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 10 * 1024 * 1024, rollOnFileSizeLimit: true,
            retainedFileCountLimit: 50, retainedFileTimeLimit: TimeSpan.FromDays(14), shared: true)
        .CreateLogger();

    /// <summary>必须先于界面启动调用，确保启动阶段的异常也能留下记录。</summary>
    public static void Start(string directory)
    {
        Log.Logger = Create(directory, Recent);
        Trace.Listeners.Add(new TraceBridge(For("后台")));

        // 界面线程的异常同样会到达此处。只留下记录，不改变进程退出的行为。
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            For("程序").Fatal(e.ExceptionObject as Exception, "程序异常退出：{Reason}",
                (e.ExceptionObject as Exception)?.Message ?? e.ExceptionObject.ToString());
            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
            For("程序").Error(e.Exception, "后台任务异常未处理：{Reason}", e.Exception.GetBaseException().Message);
    }

    public static void Failure(string source, string title, Exception exception) =>
        For(source).Error(exception, "{Title}：{Reason}", title, exception.Message);
}
