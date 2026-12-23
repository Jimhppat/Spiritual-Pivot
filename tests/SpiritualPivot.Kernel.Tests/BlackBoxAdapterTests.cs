using System.Text;
using System.Text.Json;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Desktop.Logging;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Persistence.BlackBox;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BlackBoxAdapterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp-bba-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task QueryService_FlushesBeforeHistoryQuery_AndEscapesKeywordWildcards()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        await using var engine = new BlackBoxEngine(store, flushInterval: TimeSpan.FromSeconds(10));
        IBlackBoxQueryService service = new BlackBoxQueryService(engine, store, new FileBlackBoxExporter());

        engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Warning, "Device.PingFailed", "进度 100% 无应答", null, "电源_1");
        engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Info, "Bus.Connected", "普通连接成功", null, "总线A");

        // 不手动 Flush，QueryHistoryAsync 应先自动刷盘再检索。
        var percentMatches = await service.QueryHistoryAsync(new BlackBoxQueryFilter(Keyword: "100%"));
        var single = Assert.Single(percentMatches);
        Assert.Equal("Device.PingFailed", single.Action);

        var underscoreMatches = await service.QueryHistoryAsync(new BlackBoxQueryFilter(Keyword: "电源_1"));
        Assert.Single(underscoreMatches);

        // 单独查 "%" 不应作为通配符命中“普通连接成功”。
        var literalOnly = await service.QueryHistoryAsync(new BlackBoxQueryFilter(Keyword: "%"));
        Assert.Single(literalOnly);
    }

    [Fact]
    public async Task QueryService_RecordedEvent_NotifiesSubscribersAndIsolatesFailures()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        await using var engine = new BlackBoxEngine(store);
        IBlackBoxQueryService service = new BlackBoxQueryService(engine, store, new FileBlackBoxExporter());

        var received = new List<BlackBoxEvent>();
        service.Recorded += _ => throw new InvalidOperationException("订阅方异常");
        service.Recorded += ev => received.Add(ev);

        var ev = engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On", "开机");

        var notified = Assert.Single(received);
        Assert.Equal(ev.Sequence, notified.Sequence);
    }

    [Fact]
    public async Task Exporter_WritesReadableJsonAndExcelCsv_AndIncidentWindowAtomically()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        await using var engine = new BlackBoxEngine(store);
        IBlackBoxQueryService service = new BlackBoxQueryService(engine, store, new FileBlackBoxExporter());

        for (var i = 1; i <= 5; i++)
        {
            var summary = i == 3 ? "故障, \"双引号\"\n换行详情" : $"常规事件{i}";
            engine.Record(BlackBoxCategory.Bus, i == 3 ? BlackBoxSeverity.Fault : BlackBoxSeverity.Info,
                $"Event.{i}", summary, targetName: $"设备{i}");
        }

        var jsonPath = Path.Combine(_tempDir, "exports", "incident.json");
        var jsonResult = await service.ExportIncidentAsync(centerSequence: 3, before: 1, after: 1, jsonPath, BlackBoxExportFormat.Json);
        Assert.Equal(3, jsonResult.EventCount);
        Assert.True(File.Exists(jsonPath));

        var jsonBytes = await File.ReadAllBytesAsync(jsonPath);
        Assert.False(jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF);
        var jsonText = Encoding.UTF8.GetString(jsonBytes);
        Assert.Contains("故障", jsonText);
        using (var doc = JsonDocument.Parse(jsonText))
        {
            Assert.Equal(3, doc.RootElement.GetProperty("eventCount").GetInt32());
            var items = doc.RootElement.GetProperty("events");
            Assert.Equal([2L, 3L, 4L], items.EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64()));
            Assert.Equal("Fault", items[1].GetProperty("severity").GetString());
        }

        var csvPath = Path.Combine(_tempDir, "exports", "incident.csv");
        var csvResult = await service.ExportAsync(service.CaptureWindow(3, 1, 1), csvPath, BlackBoxExportFormat.Csv);
        Assert.Equal(3, csvResult.EventCount);
        var csvBytes = await File.ReadAllBytesAsync(csvPath);
        Assert.True(csvBytes.Length >= 3 && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF);
        var csvText = Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        Assert.Contains("\"故障, \"\"双引号\"\"\n换行详情\"", csvText);
        Assert.Empty(Directory.GetFiles(Path.Combine(_tempDir, "exports"), "*.tmp"));
    }

    [Fact]
    public async Task BusLatencyMonitor_RecordsOnlyEdgeTransitions_WithoutPollingSpam()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        await using var engine = new BlackBoxEngine(store, flushInterval: TimeSpan.FromMilliseconds(20));

        var bus = new BusDefinition(Guid.CreateVersion7(), "电源总线", new SerialEndpoint("COM9"));
        var device = new DeviceDefinition(Guid.CreateVersion7(), "模块1", bus.Id, "Easy302", "1");
        var round = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 轮次 1-2 健康，3-5 连续超时，6-7 恢复健康：应只记 1 次失联和 1 次恢复。
        Task PingAsync(IBytePipe pipe, DeviceDefinition dev, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref round);
            if (n is >= 3 and <= 5) throw new TimeoutException("应答超时");
            if (n >= 7) done.TrySetResult();
            return Task.CompletedTask;
        }

        await using (var comm = new BusCommunicationService(
            new FakeTransportFactory(), [bus], [device], PingAsync, TimeSpan.FromMilliseconds(10), engine))
        {
            var connected = await comm.ConnectAllAsync();
            Assert.True(connected.AllSucceeded);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        var deviceEvents = engine.GetByTarget(device.Id);
        Assert.Equal(["Device.PingFailed", "Device.PingRecovered"], deviceEvents.Select(e => e.Action));
        Assert.Equal(BlackBoxSeverity.Warning, deviceEvents[0].Severity);
        Assert.Equal(BlackBoxSeverity.Info, deviceEvents[1].Severity);
    }

    [Fact]
    public async Task AppBlackBox_Lifecycle_WiresQueryServiceAndExportsCleanly()
    {
        AppBlackBox.Start(_tempDir);
        try
        {
            AppBlackBox.SetContext(Guid.CreateVersion7(), isSimulated: false);
            AppBlackBox.Recorder.Record(BlackBoxCategory.System, BlackBoxSeverity.Info, "System.Start", "测试启动");

            var rows = await AppBlackBox.QueryService.QueryHistoryAsync(new BlackBoxQueryFilter(Keyword: "测试启动"));
            Assert.Single(rows);

            var exportPath = Path.Combine(_tempDir, "app-export.json");
            var exported = await AppBlackBox.QueryService.ExportAsync(rows, exportPath, BlackBoxExportFormat.Json);
            Assert.Equal(1, exported.EventCount);
            Assert.True(File.Exists(exportPath));
        }
        finally
        {
            AppBlackBox.Stop();
        }
    }

    private sealed class FakeTransportFactory : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken ct) =>
            ValueTask.FromResult<IBytePipe>(new SilentPipe());

        public ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken ct) =>
            ValueTask.FromResult(new TransportOpenResult(new SilentPipe()));
    }

    private sealed class SilentPipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public CancellationToken Closed => _closed.Token;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) => default;

        public ValueTask DisposeAsync()
        {
            _closed.Cancel();
            _closed.Dispose();
            return default;
        }
    }
}
