using System.Collections.Concurrent;
using Dapper;
using Microsoft.Data.Sqlite;
using SpiritualPivot.Application.BlackBox;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Kernel.BlackBox;
using SpiritualPivot.Kernel.Channels;
using SpiritualPivot.Persistence.BlackBox;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BlackBoxTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp-bb-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Ring_OverwritesOldest_CapturesTailWindowAndTarget()
    {
        var runId = Guid.CreateVersion7();
        var targetA = Guid.CreateVersion7();
        var targetB = Guid.CreateVersion7();
        var ring = new BlackBoxRing(capacity: 5);

        for (long seq = 1; seq <= 7; seq++)
        {
            ring.Add(new BlackBoxEvent(seq, runId, DateTimeOffset.UtcNow, seq * 10, false, null,
                BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Act", $"事件{seq}",
                seq % 2 == 0 ? targetA : targetB));
        }

        Assert.Equal([3L, 4, 5, 6, 7], ring.Snapshot().Select(e => e.Sequence));
        Assert.Equal([6L, 7], ring.CaptureTail(2).Select(e => e.Sequence));
        Assert.Equal([4L, 5, 6], ring.CaptureWindow(5, before: 1, after: 1).Select(e => e.Sequence));
        Assert.Equal([4L, 6], ring.GetByTarget(targetA).Select(e => e.Sequence));
        Assert.Throws<InvalidOperationException>(() => ring.Add(new BlackBoxEvent(
            7, runId, DateTimeOffset.UtcNow, 80, false, null, BlackBoxCategory.System, BlackBoxSeverity.Info, "Dup", "重复")));
    }

    [Fact]
    public async Task NewestFirst_KeepsTheLatestEvents_AcrossDays()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        var runId = Guid.CreateVersion7();
        var midnight = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        await store.AppendBatchAsync([.. Enumerable.Range(1, 6).Select(i => new BlackBoxEvent(i, runId, midnight.AddMinutes(i * 10 - 35), i, false, null,
            BlackBoxCategory.System, BlackBoxSeverity.Info, "Act", $"事件{i}"))]);

        var latest = await store.QueryAsync(new BlackBoxQueryFilter(Limit: 4, NewestFirst: true));
        Assert.Equal([6L, 5, 4, 3], latest.Select(item => item.Sequence));
        var oldest = await store.QueryAsync(new BlackBoxQueryFilter(Limit: 4));
        Assert.Equal([1L, 2, 3, 4], oldest.Select(item => item.Sequence));
    }

    [Fact]
    public async Task Engine_PreservesPriorityEvents_AndAuditsDroppedNormalEventsUnderOverload()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new ControlledSink { OnBatch = async () => await gate.Task };

        await using var engine = new BlackBoxEngine(sink, ringCapacity: 50,
            normalQueueCapacity: 2, priorityQueueCapacity: 10, batchSize: 16,
            flushInterval: TimeSpan.FromMilliseconds(20));

        // 第一条触发落盘并阻塞在 Sink 中，随后塞入超量常规事件与关键操作事件。
        engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On", "开机");
        await sink.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        for (var i = 0; i < 6; i++)
            engine.Record(BlackBoxCategory.Control, BlackBoxSeverity.Info, "Normal.Tick", $"常规{i}");
        engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Group.Start", "关键启动");
        engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Fault, "Bus.Faulted", "关键故障");

        gate.SetResult();
        await engine.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));

        var actions = sink.Events.Select(e => e.Action).ToArray();
        Assert.Contains("Power.On", actions);
        Assert.Contains("Group.Start", actions);
        Assert.Contains("Bus.Faulted", actions);
        Assert.Contains("BlackBox.Dropped", actions);
        Assert.Equal(sink.Events.Select(e => e.Sequence).OrderBy(x => x), sink.Events.Select(e => e.Sequence));
    }

    [Fact]
    public async Task Engine_RecoversFromTransientSinkFailure_WithoutLosingPriorityEvents()
    {
        var failOnce = 1;
        var sink = new ControlledSink
        {
            OnBatch = () => Interlocked.Exchange(ref failOnce, 0) == 1
                ? throw new IOException("模拟磁盘临时异常")
                : Task.CompletedTask
        };

        var engine = new BlackBoxEngine(sink, batchSize: 8, flushInterval: TimeSpan.FromMilliseconds(20));
        engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.Off", "必须保住的关机操作");

        await engine.DisposeAsync();
        Assert.Contains(sink.Events, e => e.Action == "Power.Off");
    }

    [Fact]
    public async Task SqliteStore_SplitsByUtcDay_AndQueriesAcrossDaysWithFilters()
    {
        var clock = new StepTimeProvider(new DateTimeOffset(2026, 12, 23, 23, 59, 0, TimeSpan.Zero));
        var projectA = Guid.CreateVersion7();
        var projectB = Guid.CreateVersion7();
        var busId = Guid.CreateVersion7();

        await using (var store = new SqliteBlackBoxStore(_tempDir))
        await using (var engine = new BlackBoxEngine(store, flushInterval: TimeSpan.FromMilliseconds(20), timeProvider: clock))
        {
            engine.SetContext(projectA, isSimulated: false);
            engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On", "第一天开机", busId, "总线1");

            clock.Advance(TimeSpan.FromMinutes(5)); // 跨入 2026-12-24 UTC
            engine.Record(BlackBoxCategory.Bus, BlackBoxSeverity.Fault, "Bus.Faulted", "第二天断线", busId, "总线1");

            engine.SetContext(projectB, isSimulated: true);
            engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Group.Start", "仿真启动");
            await engine.FlushAsync();
        }

        Assert.True(File.Exists(Path.Combine(_tempDir, "2026-12-23.bb.db")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "2026-12-24.bb.db")));

        await using var reader = new SqliteBlackBoxStore(_tempDir);
        var all = await reader.QueryAsync(new BlackBoxQueryFilter());
        Assert.Equal(3, all.Count);
        Assert.Equal(["Power.On", "Bus.Faulted", "Group.Start"], all.Select(e => e.Action));

        var realBusFaults = await reader.QueryAsync(new BlackBoxQueryFilter(
            ProjectId: projectA, TargetId: busId, MinSeverity: BlackBoxSeverity.Fault, IsSimulated: false));
        var fault = Assert.Single(realBusFaults);
        Assert.Equal("Bus.Faulted", fault.Action);
        Assert.Equal("总线1", fault.TargetName);
        Assert.False(fault.IsSimulated);

        var day2Only = await reader.QueryAsync(new BlackBoxQueryFilter(
            FromUtc: new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(2, day2Only.Count);
    }

    [Fact]
    public async Task ChannelRuntime_RecordsTransitionsOnly_AndMarksUnconfirmedDisconnectCritical()
    {
        var sink = new ControlledSink();
        await using var blackBox = new BlackBoxEngine(sink, flushInterval: TimeSpan.FromMilliseconds(20));
        var channelId = Guid.CreateVersion7();

        await using (var runtime = Simulation.Start([channelId], blackBox))
        {
            // 等待至少一次空闲采样进入 Idle，再下发打开目标进入 Running。
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (runtime.GetPhase(channelId) != ChannelPhase.Idle && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            runtime.Request(new ChannelTarget(channelId, true, Simulation.Setpoints));
            while (runtime.GetPhase(channelId) != ChannelPhase.Running && DateTime.UtcNow < deadline)
                await Task.Delay(20);
        }

        await blackBox.FlushAsync();
        var events = blackBox.GetByTarget(channelId);
        Assert.Contains(events, e => e.Action == "Channel.TargetRequested");
        Assert.Contains(events, e => e.Action == "Channel.PhaseChanged" && e.Summary.Contains("Running"));
        // 输出打开期间结束运行导致断线且关断未确认，应记录为 Critical。
        Assert.Contains(events, e => e.Action == "Channel.PhaseChanged" && e.Severity == BlackBoxSeverity.Critical);
    }

    [Fact]
    public async Task Engine_ContinuousSinkFailure_DoesNotSpamDropNoticesIntoRing()
    {
        var sink = new ControlledSink { OnBatch = () => throw new IOException("磁盘持续不可用") };
        await using var engine = new BlackBoxEngine(sink, ringCapacity: 20, flushInterval: TimeSpan.FromMilliseconds(15));
        var recordedDrops = 0;
        engine.Recorded += ev => { if (ev.Action == "BlackBox.Dropped") Interlocked.Increment(ref recordedDrops); };

        engine.Record(BlackBoxCategory.Control, BlackBoxSeverity.Info, "Normal.One", "普通事件");
        engine.Record(BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Power.On", "高优事件");
        await Task.Delay(120);

        var recent = engine.GetRecent();
        Assert.Equal(0, recordedDrops);
        Assert.DoesNotContain(recent, e => e.Action == "BlackBox.Dropped");
        Assert.Contains(recent, e => e.Action == "Normal.One");
        Assert.Contains(recent, e => e.Action == "Power.On");
    }

    [Fact]
    public async Task Engine_ConcurrentDispose_AwaitsFullSinkDisposal()
    {
        var allowDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new ControlledSink { OnDispose = () => allowDispose.Task };
        var engine = new BlackBoxEngine(sink, flushInterval: TimeSpan.FromMilliseconds(15));

        var d1 = engine.DisposeAsync().AsTask();
        var d2 = engine.DisposeAsync().AsTask();
        await Task.Delay(50);
        Assert.False(d1.IsCompleted);
        Assert.False(d2.IsCompleted);

        allowDispose.SetResult();
        await Task.WhenAll(d1, d2).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, sink.DisposedCount);
    }

    [Fact]
    public async Task Store_CorruptDailyDbAndNonDateFile_DoNotBreakQueryAsync()
    {
        await using var store = new SqliteBlackBoxStore(_tempDir);
        var runId = Guid.CreateVersion7();
        var day1 = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        await store.AppendBatchAsync([new BlackBoxEvent(1, runId, day1, 10, false, null, BlackBoxCategory.System, BlackBoxSeverity.Info, "Act", "正常事件")]);

        // 同目录存在损坏日库和非日期后缀文件时，查询应跳过损坏库并返回有效事件。
        File.WriteAllBytes(Path.Combine(_tempDir, "2026-12-24.bb.db"), [0xFF, 0x00, 0xAA, 0x55, 0x13]);
        File.WriteAllText(Path.Combine(_tempDir, "notes.bb.db"), "not a sqlite database");

        var rows = await store.QueryAsync(new BlackBoxQueryFilter(Limit: 10));
        var item = Assert.Single(rows);
        Assert.Equal("正常事件", item.Summary);
    }

    [Fact]
    public void Ring_CaptureWindow_IntMaxValueBounds_DoNotOverflow()
    {
        var runId = Guid.CreateVersion7();
        var ring = new BlackBoxRing(capacity: 5);
        for (long seq = 1; seq <= 5; seq++)
        {
            ring.Add(new BlackBoxEvent(seq, runId, DateTimeOffset.UtcNow, seq * 10, false, null,
                BlackBoxCategory.Operation, BlackBoxSeverity.Info, "Act", $"事件{seq}"));
        }

        var window = ring.CaptureWindow(3, before: int.MaxValue, after: int.MaxValue);
        Assert.Equal([1L, 2, 3, 4, 5], window.Select(e => e.Sequence));
    }

    [Fact]
    public async Task Store_NewerSchemaUserVersion_ThrowsInvalidDataExceptionOnWrite()
    {
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "2026-12-25.bb.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ConnectionString))
        {
            conn.Open();
            conn.Execute("PRAGMA user_version = 99;");
        }

        await using var store = new SqliteBlackBoxStore(_tempDir);
        var ev = new BlackBoxEvent(1, Guid.CreateVersion7(), new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero),
            10, false, null, BlackBoxCategory.System, BlackBoxSeverity.Info, "Act", "新版本拦截");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.AppendBatchAsync([ev]).AsTask());
    }

    private sealed class ControlledSink : IBlackBoxSink
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentQueue<BlackBoxEvent> Events = new();
        public Func<Task>? OnBatch;
        public Func<Task>? OnDispose;
        public int DisposedCount;

        public async ValueTask AppendBatchAsync(IReadOnlyList<BlackBoxEvent> events, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            if (OnBatch is not null) await OnBatch().ConfigureAwait(false);
            foreach (var ev in events) Events.Enqueue(ev);
        }

        public async ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposedCount);
            if (OnDispose is not null) await OnDispose().ConfigureAwait(false);
        }
    }

    private sealed class StepTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        private long _ticks = 1000;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => Interlocked.Add(ref _ticks, 100);
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
