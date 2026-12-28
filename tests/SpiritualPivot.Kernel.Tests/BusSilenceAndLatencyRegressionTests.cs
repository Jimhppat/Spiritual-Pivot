using System.Collections.Concurrent;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>BusSilence 与 BusLatencyMonitor 并发断线、异常隔离与脏缓冲清理回归测试。</summary>
public sealed class BusSilenceAndLatencyRegressionTests
{
    [Fact]
    public async Task BusSilence_ThrowsObjectDisposedOnPipeClose_AndEndOfStreamOnZeroRead()
    {
        var closedPipe = new ScriptedPipe();
        var wait = BusSilence.WaitAsync(closedPipe, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None);
        await closedPipe.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await closedPipe.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wait.WaitAsync(TimeSpan.FromSeconds(2)));

        var eofPipe = new ScriptedPipe { ReturnZeroOnRead = true };
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            BusSilence.WaitAsync(eofPipe, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeProvider.System, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, eofPipe.Reads);
    }

    [Fact]
    public async Task LatencyMonitor_IsolatesUnlinkedPingCancel_AndNeverStrandsBusAcquired()
    {
        var bus = new BusDefinition(Guid.CreateVersion7(), "485", new SerialEndpoint("COM9"));
        var device = DeviceDefinition.CreateMany(bus.Id, TestDevices.Easy302, "PLC", station: 1, count: 1)[0];
        var attempts = 0;
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var service = new BusCommunicationService(
            new SingleFactory(() => new ScriptedPipe()),
            [bus], [device],
            (_, _, _) =>
            {
                // 首次抛出与连接令牌无关的 OperationCanceledException，应视为单从站失败而非整条总线停止。
                if (Interlocked.Increment(ref attempts) == 1) throw new OperationCanceledException("从站单次取消");
                recovered.TrySetResult();
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(20));

        await service.ConnectAllAsync();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(service.GetSnapshot().Buses[0].IsAcquired);
        Assert.Equal(BusState.Connected, service.GetSnapshot().Buses[0].State);
    }

    [Fact]
    public async Task LatencyMonitor_FlushesDirtyPipeBeforeRunExclusive_AndAvoidsStaleSessionOverwrite()
    {
        var bus = new BusDefinition(Guid.CreateVersion7(), "485", new SerialEndpoint("COM9"));
        var device = DeviceDefinition.CreateMany(bus.Id, TestDevices.Easy302, "PLC", station: 1, count: 1)[0];
        var pipes = new ConcurrentQueue<ScriptedPipe>();
        var staleByteQueued = new ScriptedPipe();
        var secondPipe = new ScriptedPipe();
        pipes.Enqueue(staleByteQueued);
        pipes.Enqueue(secondPipe);

        var pingFailedOnce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pingCount = 0;
        await using var service = new BusCommunicationService(
            new SingleFactory(() => pipes.TryDequeue(out var p) ? p : new ScriptedPipe()),
            [bus], [device],
            (pipe, _, _) =>
            {
                if (Interlocked.Increment(ref pingCount) == 1)
                {
                    staleByteQueued.Incoming.Enqueue([0xDE, 0xAD]);
                    pingFailedOnce.TrySetResult();
                    throw new TimeoutException("模拟 ping 超时残留字节");
                }
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(20));

        await service.ConnectAllAsync();
        await pingFailedOnce.Task.WaitAsync(TimeSpan.FromSeconds(3));
        // RunExclusiveAsync 执行前应已通过 BusSilence 排空残留字节。
        var remainingBeforeCaller = await service.RunExclusiveAsync(bus.Id, _ => Task.FromResult(staleByteQueued.Incoming.Count));
        Assert.Equal(0, remainingBeforeCaller);

        // 快速断开重连后，新会话结果保持有效且不被旧会话覆盖。
        await service.DisconnectAllAsync();
        await service.ConnectAllAsync();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (service.GetSnapshot().Buses[0].Latency is not { Responded: 1 } && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.Equal(1, service.GetSnapshot().Buses[0].Latency?.Responded);
    }

    private sealed class SingleFactory(Func<IBytePipe> make) : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) => new(make());
    }

    private sealed class ScriptedPipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public readonly TaskCompletionSource ReadEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentQueue<byte[]> Incoming = new();
        public bool ReturnZeroOnRead { get; init; }
        public int Reads;

        public CancellationToken Closed => _closed.Token;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Reads);
            ReadEntered.TrySetResult();
            if (ReturnZeroOnRead) return 0;
            if (Incoming.TryDequeue(out var chunk))
            {
                chunk.CopyTo(buffer);
                return chunk.Length;
            }
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => default;

        public ValueTask DisposeAsync()
        {
            _closed.Cancel();
            return ValueTask.CompletedTask;
        }
    }
}
