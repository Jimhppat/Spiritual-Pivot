using System.Diagnostics;
using Serilog;
using Serilog.Events;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.Connections;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class LoggingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("SpiritualPivot.Logging.").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static (LogBuffer Buffer, ILogger Logger) CreateMemoryLogger()
    {
        var buffer = new LogBuffer(100);
        return (buffer, new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(buffer).CreateLogger());
    }

    [Fact]
    public void Create_WritesFailureWithStackToFileAndMemory()
    {
        var buffer = new LogBuffer(10);
        using (var logger = AppLog.Create(_directory, buffer))
        {
            try { throw new IOException("磁盘已满"); }
            catch (IOException ex)
            {
                logger.ForContext("SourceContext", "界面").Error(ex, "{Title}：{Reason}", "保存项目失败", ex.Message);
            }
            logger.Verbose("逐次读写");
        }

        var entry = Assert.Single(buffer.ReadAfter(0).Entries);
        Assert.Equal(("界面", "保存项目失败：磁盘已满", "错误"), (entry.Source, entry.Message, entry.LevelText));
        Assert.Contains(nameof(Create_WritesFailureWithStackToFileAndMemory), entry.Detail);

        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory)));
        Assert.Contains("界面 保存项目失败：磁盘已满", text);
        Assert.Contains(nameof(Create_WritesFailureWithStackToFileAndMemory), text);
        Assert.DoesNotContain("逐次读写", text);
    }

    [Fact]
    public void Create_TwoInstancesShareOneFile()
    {
        using (var first = AppLog.Create(_directory, new LogBuffer(10)))
        using (var second = AppLog.Create(_directory, new LogBuffer(10)))
        {
            first.Information("实例一");
            second.Information("实例二");
            first.Information("实例一继续");
        }

        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(_directory)));
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void Buffer_DropsOldest_AndReadsIncrementally()
    {
        var buffer = new LogBuffer(3);
        using var logger = new LoggerConfiguration().WriteTo.Sink(buffer).CreateLogger();
        for (var i = 1; i <= 5; i++) logger.Information("第 {Index} 条", i);

        var (entries, oldest) = buffer.ReadAfter(0);
        Assert.Equal(["第 3 条", "第 4 条", "第 5 条"], entries.Select(entry => entry.Message));
        Assert.Equal(3, oldest);
        Assert.Equal("第 5 条", Assert.Single(buffer.ReadAfter(4).Entries).Message);
        Assert.Empty(buffer.ReadAfter(5).Entries);
    }

    [Fact]
    public void TraceBridge_KeepsLevels_AndIgnoresUnleveledOutput()
    {
        var (buffer, logger) = CreateMemoryLogger();
        using var bridge = new TraceBridge(logger);
        bridge.TraceEvent(null, "test", TraceEventType.Warning, 0, "[SpiritualPivot] 清理失败 {原样}\r\n   at 堆栈");
        bridge.TraceEvent(null, "test", TraceEventType.Error, 0, "通知失败：{0}", "原因");
        bridge.WriteLine("总线读取 8 字节");

        var entries = buffer.ReadAfter(0).Entries;
        Assert.Equal([LogEventLevel.Warning, LogEventLevel.Error], entries.Select(entry => entry.Level));
        Assert.Equal("清理失败 {原样}", entries[0].Summary);
        Assert.EndsWith("堆栈", entries[0].Detail);
        Assert.Equal("通知失败：原因", entries[1].Message);
    }

    [Fact]
    public async Task SerialOpenFailures_AreLoggedOncePerAttemptWithOriginalStack_EvenOnImmediateShutdown()
    {
        var bus = new BusDefinition(Guid.CreateVersion7(), "测试串口", new SerialEndpoint("COM3"));
        var buffer = new LogBuffer(10);
        using (var logger = AppLog.Create(_directory, buffer))
        {
            var states = new BusStateLogger(logger.ForContext("SourceContext", "连接"), [bus]);
            await using var manager = new ConnectionManager(new DeniedPort(), [bus]);
            manager.StateChanged += states.OnStateChanged;
            for (var i = 0; i < 2; i++)
            {
                var result = await manager.TryConnectAsync(bus.Id);
                Assert.Equal(ConnectionErrorCode.AccessDenied, result.Failure!.Code);
            }
        }

        var entries = buffer.ReadAfter(0).Entries;
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry =>
        {
            Assert.Equal(LogEventLevel.Warning, entry.Level);
            Assert.Equal("连接", entry.Source);
            Assert.Contains("串口 COM3 被占用或没有访问权限", entry.Message);
            Assert.Contains(nameof(DeniedPort.OpenAsync), entry.Exception);
        });
        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(_directory)));
        Assert.Equal(2, lines.Count(line => line.Contains("[WRN]") && line.Contains("测试串口")));
        Assert.Equal(2, lines.Count(line => line.Contains("DeniedPort.OpenAsync")));
        Assert.DoesNotContain(lines, line => line.Contains("[FTL]") || line.Contains("[ERR]"));
    }

    private sealed class DeniedPort : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) =>
            throw new UnauthorizedAccessException("Access denied");
    }

    [Fact]
    public void BusStates_SeparateLostConnectionFromFailedOpen_AndSkipRepeats()
    {
        var (buffer, logger) = CreateMemoryLogger();
        var bus = new BusDefinition(Guid.CreateVersion7(), "一号线", new TcpClientEndpoint("127.0.0.1", 502), new());
        var states = new BusStateLogger(logger, [bus]);
        BusSnapshot State(BusState state, long generation, string? error = null, bool acquired = false) =>
            new(bus.Id, state, acquired, generation, error, null, false);

        states.OnStateChanged(State(BusState.Connecting, 1));
        states.OnStateChanged(State(BusState.Connected, 1));
        states.OnStateChanged(State(BusState.Connected, 1, acquired: true));
        states.OnStateChanged(State(BusState.Disconnecting, 1, "远端已关闭连接。"));
        states.OnStateChanged(State(BusState.Faulted, 1, "远端已关闭连接。"));
        states.Rename([new BusDefinition(bus.Id, "二号线", bus.Endpoint, bus.Timeouts)]);
        states.OnStateChanged(State(BusState.Connecting, 2));
        states.OnStateChanged(State(BusState.Faulted, 2, "打开总线超时。"));

        Assert.Equal(
            [(LogEventLevel.Information, "总线“一号线”已连接"),
             (LogEventLevel.Error, "总线“一号线”故障：远端已关闭连接。"),
             (LogEventLevel.Warning, "总线“二号线”故障：打开总线超时。")],
            buffer.ReadAfter(0).Entries.Select(entry => (entry.Level, entry.Message)));
    }
}
