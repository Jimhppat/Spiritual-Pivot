using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Communication;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class BusCommunicationServiceTests
{
    private static BusDefinition Serial(string name, string port, int openMs = 500) =>
        new(Guid.CreateVersion7(), name, new SerialEndpoint(port), new BusTimeouts(openMs, 300, 300));

    [Fact]
    public async Task EmptyProject_ReportsNoBuses_AndOperationsSucceedGracefully()
    {
        await using var service = new BusCommunicationService(new FakeFactory(), []);
        var snapshot = service.GetSnapshot();
        Assert.Equal(CommunicationState.NoBuses, snapshot.State);
        Assert.False(snapshot.CanConnect);
        Assert.False(snapshot.CanDisconnect);

        var connectResult = await service.ConnectAllAsync();
        Assert.True(connectResult.AllSucceeded);
        Assert.Empty(connectResult.Outcomes);

        var disconnectResult = await service.DisconnectAllAsync();
        Assert.True(disconnectResult.AllSucceeded);
        Assert.Empty(disconnectResult.Outcomes);
    }

    [Fact]
    public async Task ConnectAll_And_DisconnectAll_TransitionAcrossAllConfiguredBuses()
    {
        var factory = new FakeFactory();
        var bus1 = Serial("串口总线1", "COM3");
        var bus2 = Serial("串口总线2", "COM4");
        var observed = new ConcurrentQueue<CommunicationState>();
        var reachedConnected = false;
        var disconnectedNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var service = new BusCommunicationService(factory, [bus1, bus2]);
        service.StateChanged += snap =>
        {
            observed.Enqueue(snap.State);
            if (snap.State == CommunicationState.Connected) Volatile.Write(ref reachedConnected, true);
            else if (Volatile.Read(ref reachedConnected) && snap.State == CommunicationState.Disconnected)
                disconnectedNotified.TrySetResult();
        };

        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
        Assert.True(service.GetSnapshot().CanConnect);
        Assert.False(service.GetSnapshot().CanDisconnect);

        var connected = await service.ConnectAllAsync();
        Assert.True(connected.AllSucceeded);
        Assert.Equal(2, connected.SucceededCount);
        Assert.Equal(CommunicationState.Connected, service.GetSnapshot().State);
        Assert.Equal(2, service.GetSnapshot().ConnectedCount);
        Assert.False(service.GetSnapshot().CanConnect);
        Assert.True(service.GetSnapshot().CanDisconnect);

        // 已连接时重复一键连接保持幂等，不重复打开底层通道。
        var second = await service.ConnectAllAsync();
        Assert.True(second.AllSucceeded);
        Assert.Equal(2, factory.OpenCount);

        var disconnected = await service.DisconnectAllAsync();
        Assert.True(disconnected.AllSucceeded);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
        Assert.Equal(0, service.GetSnapshot().ConnectedCount);
        await disconnectedNotified.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Contains(CommunicationState.Connecting, observed);
        Assert.Contains(CommunicationState.Connected, observed);
        Assert.Contains(CommunicationState.Disconnected, observed);
    }

    [Fact]
    public async Task SingleBusFailure_DoesNotBlockOtherBuses_AndRetryOnlyReopensFailedBus()
    {
        var failCom4 = true;
        var factory = new FakeFactory
        {
            OnOpen = (endpoint, _) => endpoint is SerialEndpoint { PortName: "COM4" } && Volatile.Read(ref failCom4)
                ? ValueTask.FromResult(new TransportOpenResult(
                    ConnectionFailure.MissingPort((SerialEndpoint)endpoint, available: ["COM3"])))
                : ValueTask.FromResult(new TransportOpenResult(new FakePipe()))
        };
        var bus1 = Serial("正常总线", "COM3");
        var bus2 = Serial("缺失串口", "COM4");

        await using var service = new BusCommunicationService(factory, [bus1, bus2]);
        var first = await service.ConnectAllAsync();

        Assert.False(first.AllSucceeded);
        Assert.Equal(1, first.SucceededCount);
        Assert.Equal(1, first.FailedCount);
        var snap = service.GetSnapshot();
        Assert.Equal(CommunicationState.PartiallyConnected, snap.State);
        Assert.True(snap.CanConnect);
        Assert.True(snap.CanDisconnect);
        Assert.Equal(BusState.Connected, snap.Buses.Single(b => b.BusId == bus1.Id).State);
        Assert.Equal(BusState.Faulted, snap.Buses.Single(b => b.BusId == bus2.Id).State);
        Assert.Equal(ConnectionErrorCode.PortNotFound, snap.Buses.Single(b => b.BusId == bus2.Id).Failure?.Code);

        // 修复 COM4 后再次点击一键连接：COM3 保持在线不重开，仅重连 COM4。
        Volatile.Write(ref failCom4, false);
        var retry = await service.ConnectAllAsync();
        Assert.True(retry.AllSucceeded);
        Assert.Equal(CommunicationState.Connected, service.GetSnapshot().State);
        Assert.Equal(3, factory.OpenCount);
    }

    [Fact]
    public async Task AllBusesFail_ReportsFaulted_AndDisconnectAllClearsFaultToDisconnected()
    {
        var factory = new FakeFactory
        {
            OnOpen = (endpoint, _) => ValueTask.FromResult(
                new TransportOpenResult(new ConnectionFailure(ConnectionErrorCode.ConnectionRefused, "远端拒绝连接")))
        };
        var bus1 = Serial("总线A", "COM5");
        var bus2 = Serial("总线B", "COM6");

        await using var service = new BusCommunicationService(factory, [bus1, bus2]);
        var result = await service.ConnectAllAsync();

        Assert.False(result.AllSucceeded);
        Assert.Equal(2, result.FailedCount);
        var faulted = service.GetSnapshot();
        Assert.Equal(CommunicationState.Faulted, faulted.State);
        Assert.True(faulted.CanConnect);
        Assert.True(faulted.CanDisconnect);

        var cleared = await service.DisconnectAllAsync();
        Assert.True(cleared.AllSucceeded);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task DisconnectAll_DuringConnectAll_CancelsInFlightConnectAndReleasesCleanly()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new FakeFactory
        {
            OnOpen = async (_, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return new TransportOpenResult(new FakePipe());
            }
        };
        var bus = Serial("慢速总线", "COM7", openMs: 5000);

        await using var service = new BusCommunicationService(factory, [bus]);
        var connecting = service.ConnectAllAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(CommunicationState.Connecting, service.GetSnapshot().State);

        var disconnected = await service.DisconnectAllAsync();
        var connectOutcome = await connecting;

        Assert.True(disconnected.AllSucceeded);
        Assert.False(connectOutcome.AllSucceeded);
        Assert.True(Assert.Single(connectOutcome.Outcomes).Canceled);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task FailedConnect_IsNotReportedAsCanceled()
    {
        var factory = new FakeFactory
        {
            OnOpen = (_, _) => ValueTask.FromResult(
                new TransportOpenResult(new ConnectionFailure(ConnectionErrorCode.ConnectionRefused, "远端拒绝连接")))
        };
        await using var service = new BusCommunicationService(factory, [Serial("总线A", "COM5")]);

        var outcome = Assert.Single((await service.ConnectAllAsync()).Outcomes);

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.Canceled);
    }

    [Fact]
    public async Task Dispose_WhenReleaseTimesOut_CanBeRetriedAndStillWaitsForHandle()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new FakeFactory
        {
            OnOpen = (_, _) => ValueTask.FromResult(new TransportOpenResult(new FakePipe { Release = release.Task }))
        };
        var service = new BusCommunicationService(factory, [Serial("卡住的总线", "COM9")]);
        Assert.True((await service.ConnectAllAsync()).AllSucceeded);

        await Assert.ThrowsAsync<TimeoutException>(() => service.DisposeAsync().AsTask());

        // 句柄仍未释放，再次释放必须继续等待而不是直接成功。
        var retry = service.DisposeAsync().AsTask();
        await Task.Delay(100);
        Assert.False(retry.IsCompleted);

        release.SetResult();
        await retry.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task ReloadBuses_UpdatesConfiguredList_AndWorksWithSingleBusConnectAndDisconnect()
    {
        var factory = new FakeFactory();
        var bus1 = Serial("旧总线", "COM3");
        var bus2 = Serial("新总线", "COM8");

        await using var service = new BusCommunicationService(factory, [bus1]);
        service.ReloadBuses([bus1, bus2]);
        Assert.Equal(2, service.GetSnapshot().TotalCount);

        var single = await service.ConnectBusAsync(bus2.Id);
        Assert.True(single.Success);
        Assert.Equal(CommunicationState.PartiallyConnected, service.GetSnapshot().State);

        await service.DisconnectBusAsync(bus2.Id);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task RealTcpLoopback_ConnectAll_CanAcquirePipe_AndDisconnectAllClosesSocket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = listener.AcceptTcpClientAsync();

        var tcpBus = new BusDefinition(Guid.CreateVersion7(), "本机网关", new TcpClientEndpoint("127.0.0.1", port));
        await using var service = new BusCommunicationService(new TransportFactory(), [tcpBus]);

        var result = await service.ConnectAllAsync();
        Assert.True(result.AllSucceeded);
        Assert.Equal(CommunicationState.Connected, service.GetSnapshot().State);

        using var server = await acceptTask.WaitAsync(TimeSpan.FromSeconds(2));
        await using (var pipe = service.Connections.Acquire(tcpBus.Id))
        {
            await pipe.WriteAsync(new byte[] { 0x01, 0x03 });
            var received = new byte[2];
            Assert.Equal(2, await server.GetStream().ReadAsync(received));
            Assert.Equal(new byte[] { 0x01, 0x03 }, received);
        }

        var closed = await service.DisconnectAllAsync();
        Assert.True(closed.AllSucceeded);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task GetSnapshot_ConcurrentWithReloadBusesRemoval_NeverThrowsKeyNotFound()
    {
        var factory = new FakeFactory();
        var bus1 = Serial("串口总线1", "COM3");
        var bus2 = Serial("串口总线2", "COM4");
        await using var service = new BusCommunicationService(factory, [bus1, bus2]);

        using var done = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                var snap = service.GetSnapshot();
                Assert.InRange(snap.TotalCount, 1, 2);
            }
        });

        for (var i = 0; i < 200; i++)
        {
            service.ReloadBuses([bus1]);
            service.ReloadBuses([bus1, bus2]);
        }

        done.Cancel();
        await reader.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task DisposeAsync_AwaitsInFlightDisconnectAll()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new FakeFactory { OnOpen = (_, _) => ValueTask.FromResult(new TransportOpenResult(new FakePipe { Release = release.Task })) };
        var bus = Serial("慢释放总线", "COM3");
        var service = new BusCommunicationService(factory, [bus]);

        Assert.True((await service.ConnectAllAsync()).AllSucceeded);
        var disconnecting = service.DisconnectAllAsync();
        await Task.Delay(30);
        var disposing = service.DisposeAsync().AsTask();
        await Task.Delay(30);
        Assert.False(disposing.IsCompleted);

        release.SetResult();
        var result = await disconnecting.WaitAsync(TimeSpan.FromSeconds(2));
        await disposing.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(result.AllSucceeded);
        Assert.Equal(CommunicationState.Disconnected, service.GetSnapshot().State);
    }

    [Fact]
    public async Task StateChanged_SerializesConcurrentPublications_WithoutReentrancy()
    {
        var factory = new FakeFactory();
        var bus1 = Serial("串口总线1", "COM3");
        var bus2 = Serial("串口总线2", "COM4");
        var service = new BusCommunicationService(factory, [bus1, bus2]);

        var active = 0;
        var maxConcurrent = 0;
        var lastState = CommunicationState.NoBuses;
        service.StateChanged += snap =>
        {
            var now = Interlocked.Increment(ref active);
            int prev;
            while (now > (prev = Volatile.Read(ref maxConcurrent)))
                Interlocked.CompareExchange(ref maxConcurrent, now, prev);
            Thread.SpinWait(5000);
            lastState = snap.State;
            Interlocked.Decrement(ref active);
        };

        var reloader = Task.Run(() =>
        {
            for (var i = 0; i < 30; i++) service.ReloadBuses([bus1, bus2]);
        });
        await service.ConnectAllAsync();
        await reloader;
        await service.DisconnectAllAsync();
        await service.DisposeAsync();

        Assert.Equal(1, maxConcurrent);
        Assert.Equal(CommunicationState.Disconnected, lastState);
    }

    private sealed class FakeFactory : ITransportFactory
    {
        private int _openCount;
        public int OpenCount => Volatile.Read(ref _openCount);
        public Func<BusEndpoint, CancellationToken, ValueTask<TransportOpenResult>>? OnOpen;

        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _openCount);
            return OnOpen is not null
                ? OnOpen(endpoint, cancellationToken)
                : ValueTask.FromResult(new TransportOpenResult(new FakePipe()));
        }
    }

    private sealed class FakePipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public CancellationToken Closed => _closed.Token;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => default;

        public Task Release { get; init; } = Task.CompletedTask;

        public async ValueTask DisposeAsync()
        {
            _closed.Cancel();
            await Release;
            _closed.Dispose();
        }
    }
}
