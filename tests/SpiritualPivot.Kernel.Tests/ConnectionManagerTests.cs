using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Communication;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class ConnectionManagerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);
    private static BusDefinition Serial(int open = 2000, int read = 2000, int write = 2000) =>
        new(Guid.CreateVersion7(), "串口", new SerialEndpoint("COM3"), new BusTimeouts(open, read, write));

    [Fact]
    public async Task ConcurrentOpensShareOnePipe_OtherBusesStayIndependent_AndOldLeaseCannotCloseNewPipe()
    {
        var serial = Serial();
        var tcp = new BusDefinition(Guid.CreateVersion7(), "网关", new TcpClientEndpoint("::1", 502));
        var opened = new TaskCompletionSource<IBytePipe>(TaskCreationOptions.RunContinuationsAsynchronously);
        var port = new FakePipe();
        var network = new FakePipe();
        var opens = 0;
        var factory = new Factory((endpoint, _) => endpoint is SerialEndpoint
            ? Interlocked.Increment(ref opens) == 1 ? new(opened.Task) : new(new FakePipe())
            : new(network));
        await using var manager = new ConnectionManager(factory, [serial, tcp]);
        var attempt = manager.ConnectAsync(serial.Id);
        var second = manager.ConnectAsync(serial.Id);
        await manager.ConnectAsync(tcp.Id).WaitAsync(Limit);
        Assert.Equal(BusState.Connecting, manager.GetSnapshot(serial.Id).State);
        Assert.Equal(BusState.Connected, manager.GetSnapshot(tcp.Id).State);
        Assert.Equal(0, network.Writes);
        opened.SetResult(port);
        await Task.WhenAll(attempt, second).WaitAsync(Limit);
        Assert.Equal(1, opens);
        var old = manager.Acquire(serial.Id);
        Assert.Throws<InvalidOperationException>(() => manager.Acquire(serial.Id));
        var renamed = new BusDefinition(serial.Id, "改名", serial.Endpoint, serial.Timeouts);
        manager.ApplyDefinitions([renamed, tcp]);
        Assert.True(manager.GetSnapshot(serial.Id).IsAcquired);
        Assert.Throws<InvalidOperationException>(() => manager.ApplyDefinitions([tcp]));
        await Task.WhenAll(manager.DisconnectAsync(serial.Id), manager.DisconnectAsync(serial.Id)).WaitAsync(Limit);
        Assert.True(old.Closed.IsCancellationRequested);
        Assert.Equal(1, port.Closes);
        await manager.ConnectAsync(serial.Id);
        await old.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => old.WriteAsync(new byte[] { 1 }).AsTask());
        Assert.Equal(BusState.Connected, manager.GetSnapshot(serial.Id).State);
        Assert.Equal(0, network.Closes);
        await manager.DisposeAsync();
        Assert.Equal(1, network.Closes);
        Assert.Throws<ObjectDisposedException>(() => manager.Acquire(tcp.Id));
    }

    [Fact]
    public async Task LateOpenAfterTimeout_KeepsReservationAndDisposesReturnedHandle()
    {
        var bus = Serial(open: 200);
        var late = new TaskCompletionSource<IBytePipe>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var port = new FakePipe();
        await using var manager = new ConnectionManager(new Factory((_, _) =>
        {
            started.SetResult();
            return new(late.Task);
        }), [bus]);
        var open = manager.ConnectAsync(bus.Id);
        await started.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<TimeoutException>(() => open.WaitAsync(Limit));
        Assert.True(manager.GetSnapshot(bus.Id).ReleasePending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(bus.Id));
        late.SetResult(port);
        await manager.DisconnectAsync(bus.Id).WaitAsync(Limit);
        Assert.Equal(1, port.Closes);
        Assert.False(manager.GetSnapshot(bus.Id).ReleasePending);
    }

    [Fact]
    public async Task DisconnectDuringOpening_CancelsAndAwaitsCleanup()
    {
        var bus = Serial();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var manager = new ConnectionManager(new Factory(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new FakePipe();
        }), [bus]);
        var open = manager.ConnectAsync(bus.Id);
        await started.Task.WaitAsync(Limit);
        await manager.DisconnectAsync(bus.Id).WaitAsync(Limit);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        Assert.Equal(BusState.Disconnected, manager.GetSnapshot(bus.Id).State);
    }

    [Fact]
    public async Task OpenFailure_PreservesError_AndManualRetrySucceeds()
    {
        var bus = Serial();
        var calls = 0;
        await using var manager = new ConnectionManager(new Factory((_, _) => ++calls == 1
            ? throw new IOException("端口已占用") : new(new FakePipe())), [bus]);
        await Assert.ThrowsAsync<IOException>(() => manager.ConnectAsync(bus.Id));
        Assert.Equal(BusState.Faulted, manager.GetSnapshot(bus.Id).State);
        Assert.Equal("端口已占用", manager.GetSnapshot(bus.Id).LastError);
        await manager.ConnectAsync(bus.Id);
        Assert.Null(manager.GetSnapshot(bus.Id).LastError);
    }

    [Fact]
    public async Task TryConnect_MissingPortReportedWithoutThrow_ThenRechecksOnRetry()
    {
        var bus = Serial();
        var factory = new MissingOnceFactory();
        await using var manager = new ConnectionManager(factory, [bus]);
        var first = await manager.TryConnectAsync(bus.Id);
        Assert.False(first.Success);
        Assert.Equal(ConnectionErrorCode.PortNotFound, first.Failure!.Code);
        Assert.Contains("COM3", first.Failure.Message);
        Assert.Null(first.Failure.Cause);
        var state = manager.GetSnapshot(bus.Id);
        Assert.Equal(BusState.Faulted, state.State);
        Assert.Equal(first.Failure, state.Failure);
        Assert.False(state.ReleasePending);
        Assert.Throws<InvalidOperationException>(() => manager.Acquire(bus.Id));

        Assert.True((await manager.TryConnectAsync(bus.Id)).Success);
        Assert.Equal(2, factory.Attempts);
        Assert.Null(manager.GetSnapshot(bus.Id).Failure);
        await using var pipe = manager.Acquire(bus.Id);
        Assert.False(pipe.Closed.IsCancellationRequested);
    }

    [Fact]
    public async Task TryConnect_PortDisappearsOrBusy_RetainsOriginalExceptionAndReleasesReservation()
    {
        var bus = Serial();
        var errors = new Queue<Exception>([new FileNotFoundException("COM3"), new UnauthorizedAccessException("busy")]);
        await using var manager = new ConnectionManager(new Factory((_, _) => throw errors.Dequeue()), [bus]);
        var missing = await manager.TryConnectAsync(bus.Id);
        Assert.Equal(ConnectionErrorCode.PortNotFound, missing.Failure!.Code);
        Assert.IsType<FileNotFoundException>(missing.Failure.Cause);
        var busy = await manager.TryConnectAsync(bus.Id);
        Assert.Equal(ConnectionErrorCode.AccessDenied, busy.Failure!.Code);
        Assert.Contains("占用", busy.Failure.Message);
        Assert.IsType<UnauthorizedAccessException>(busy.Failure.Cause);
        Assert.False(manager.GetSnapshot(bus.Id).ReleasePending);
    }

    [Fact]
    public async Task TryConnect_RefusedTcp_ReturnsFailureAndLegacyMethodPreservesStack()
    {
        var bus = new BusDefinition(Guid.CreateVersion7(), "回环", new TcpClientEndpoint("127.0.0.1", 502));
        static ValueTask<IBytePipe> Refuse(BusEndpoint endpoint, CancellationToken token) =>
            throw new SocketException((int)SocketError.ConnectionRefused);
        await using var manager = new ConnectionManager(new Factory(Refuse), [bus]);
        var result = await manager.TryConnectAsync(bus.Id);
        Assert.Equal(ConnectionErrorCode.ConnectionRefused, result.Failure!.Code);
        Assert.Contains("拒绝", result.Failure.Message);
        var ex = await Assert.ThrowsAsync<SocketException>(() => manager.ConnectAsync(bus.Id));
        Assert.Contains(nameof(Refuse), ex.StackTrace);
    }

    [Fact]
    public async Task QueuedWriteCancellation_DoesNotSend_AndTimedOutWriteIsNeverReplayed()
    {
        var bus = Serial(write: 250);
        var port = new FakePipe { BlockWrites = true };
        await using var manager = new ConnectionManager(new Factory((_, _) => new(port)), [bus]);
        await manager.ConnectAsync(bus.Id);
        var pipe = manager.Acquire(bus.Id);
        var first = pipe.WriteAsync(new byte[] { 1 }).AsTask();
        using var cancel = new CancellationTokenSource();
        var queued = pipe.WriteAsync(new byte[] { 2 }, cancel.Token).AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        var failure = await Assert.ThrowsAsync<BusWriteException>(() => first.WaitAsync(Limit));
        Assert.IsType<TimeoutException>(failure.InnerException);
        Assert.Equal(1, port.Writes);
        await pipe.DisposeAsync();
        Assert.Equal(1, port.Closes);
        Assert.Equal(BusState.Faulted, manager.GetSnapshot(bus.Id).State);
    }

    [Fact]
    public async Task ReadTimeoutDoesNotDisconnect_ConcurrentReaderRejected_AndClosingReleasesBlockedRead()
    {
        var bus = Serial(read: 160);
        var port = new FakePipe();
        await using var manager = new ConnectionManager(new Factory((_, _) => new(port)), [bus]);
        await manager.ConnectAsync(bus.Id);
        var pipe = manager.Acquire(bus.Id);
        var read = pipe.ReadAsync(new byte[8]).AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipe.ReadAsync(new byte[8]).AsTask());
        await Assert.ThrowsAsync<TimeoutException>(() => read.WaitAsync(Limit));
        Assert.Equal(BusState.Connected, manager.GetSnapshot(bus.Id).State);
        var pending = pipe.ReadAsync(new byte[8]).AsTask();
        await manager.DisposeAsync().AsTask().WaitAsync(Limit);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, port.Closes);
    }

    [Fact]
    public async Task UnresponsiveRead_HoldsEndpointUntilLateCompletion_AndCannotModifyCallerMemory()
    {
        var bus = Serial(read: 50);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var port = new FakePipe { LateRead = late.Task };
        await using var manager = new ConnectionManager(new Factory((_, _) => new(port)), [bus]);
        await manager.ConnectAsync(bus.Id);
        var pipe = manager.Acquire(bus.Id);
        var buffer = new byte[] { 7 };
        await Assert.ThrowsAsync<TimeoutException>(() => pipe.ReadAsync(buffer).AsTask().WaitAsync(Limit));
        Assert.True(manager.GetSnapshot(bus.Id).ReleasePending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(bus.Id));
        late.SetResult();
        await pipe.DisposeAsync();
        Assert.Equal(7, buffer[0]);
        Assert.Equal(1, port.Closes);
        Assert.Equal(BusState.Faulted, manager.GetSnapshot(bus.Id).State);
    }

    [Fact]
    public async Task FailedShutdown_CanBeRetriedWithoutReopeningBusyEndpoint()
    {
        var bus = Serial();
        var port = new FakePipe { FailFirstClose = true };
        await using var manager = new ConnectionManager(new Factory((_, _) => new(port)), [bus]);
        await manager.ConnectAsync(bus.Id);
        await Assert.ThrowsAsync<IOException>(() => manager.DisposeAsync().AsTask());
        Assert.True(manager.GetSnapshot(bus.Id).ReleasePending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConnectAsync(bus.Id));
        manager.ApplyDefinitions([bus]);
        await manager.DisposeAsync();
        Assert.Equal(2, port.Closes);
        Assert.Equal(BusState.Disconnected, manager.GetSnapshot(bus.Id).State);
    }

    [Fact]
    public async Task TcpLoopback_BidirectionalBytesAndOrderlyEof()
    {
        using var deadline = new CancellationTokenSource(Limit);
        var token = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var bus = new BusDefinition(Guid.CreateVersion7(), "回环",
            new TcpClientEndpoint("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port));
        await using var manager = new ConnectionManager(new TransportFactory(), [bus]);
        await manager.ConnectAsync(bus.Id, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var stream = peer.GetStream();
        Assert.False(stream.DataAvailable);
        var pipe = manager.Acquire(bus.Id);
        await pipe.WriteAsync(new byte[] { 0, 1, 255 }, token);
        var bytes = new byte[3];
        await stream.ReadExactlyAsync(bytes, token);
        Assert.Equal(new byte[] { 0, 1, 255 }, bytes);
        await stream.WriteAsync(new byte[] { 42 }, token);
        Assert.Equal(1, await pipe.ReadAsync(bytes, token));
        Assert.Equal(42, bytes[0]);
        await stream.WriteAsync(new byte[] { 3, 2, 1 }, token);
        var offset = 0;
        while (offset < bytes.Length) offset += await pipe.ReadAsync(bytes.AsMemory(offset), token);
        Assert.Equal(new byte[] { 3, 2, 1 }, bytes);
        peer.Client.Shutdown(SocketShutdown.Send);
        await Assert.ThrowsAsync<EndOfStreamException>(() => pipe.ReadAsync(bytes, token).AsTask());
        await pipe.DisposeAsync();
        Assert.Equal(BusState.Faulted, manager.GetSnapshot(bus.Id).State);
    }

    [Fact]
    public async Task UnresponsiveWriteTimeout_KeepsBufferAndReleasePending_UntilLateWriteCompletes()
    {
        var bus = Serial(write: 80);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var port = new FakePipe { LateWrite = releaseWrite.Task, OnWriteBuffer = buf => started.TrySetResult(buf) };
        await using var manager = new ConnectionManager(new Factory((_, _) => new(port)), [bus]);
        await manager.ConnectAsync(bus.Id);
        var lease = manager.Acquire(bus.Id);

        byte[] payload = [0xAA, 0xBB, 0xCC, 0xDD];
        await Assert.ThrowsAsync<BusWriteException>(() => lease.WriteAsync(payload).AsTask());
        var activeBuffer = await started.Task.WaitAsync(Limit);
        Assert.True(manager.GetSnapshot(bus.Id).ReleasePending);

        // 在底层写入结束前，池化缓冲区不得归还复用。
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(payload.Length);
        try
        {
            Array.Fill(rented, (byte)0x55);
            Assert.Equal(payload, activeBuffer.ToArray());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(rented); }

        releaseWrite.SetResult();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (manager.GetSnapshot(bus.Id).ReleasePending && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.False(manager.GetSnapshot(bus.Id).ReleasePending);
        Assert.Equal(1, port.Closes);
    }

    [Fact]
    public async Task TransportFactory_TcpPipe_ConcurrentDisposeAndClosedTokenAfterDispose_DoNotThrow()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new TcpClientEndpoint("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        var factory = new TransportFactory();

        var acceptTask = listener.AcceptTcpClientAsync();
        var pipe = await factory.OpenAsync(endpoint, CancellationToken.None);
        using var peer = await acceptTask.WaitAsync(Limit);

        await Task.WhenAll(pipe.DisposeAsync().AsTask(), pipe.DisposeAsync().AsTask(), pipe.DisposeAsync().AsTask());
        Assert.True(pipe.Closed.IsCancellationRequested);
    }

    private sealed class MissingOnceFactory : ITransportFactory
    {
        public int Attempts { get; private set; }

        public ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) =>
            new(++Attempts == 1 ? new TransportOpenResult(ConnectionFailure.MissingPort((SerialEndpoint)endpoint))
                : new TransportOpenResult(new FakePipe()));

        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("不应绕过连接结果接口。");
    }

    private sealed class Factory(Func<BusEndpoint, CancellationToken, ValueTask<IBytePipe>> open) : ITransportFactory
    {
        public ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken) => open(endpoint, cancellationToken);
    }

    private sealed class FakePipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        public CancellationToken Closed => _closed.Token;
        public bool BlockWrites { get; init; }
        public Task? LateRead { get; init; }
        public Task? LateWrite { get; init; }
        public Action<ReadOnlyMemory<byte>>? OnWriteBuffer { get; init; }
        public bool FailFirstClose { get; init; }
        public int Writes;
        public int Closes;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (LateRead is not null)
            {
                await LateRead;
                buffer.Span[0] = 42;
                return 1;
            }
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Writes);
            OnWriteBuffer?.Invoke(data);
            if (LateWrite is not null) { await LateWrite; return; }
            if (BlockWrites) await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Increment(ref Closes) == 1 && FailFirstClose) throw new IOException("释放失败");
            _closed.Cancel();
            _closed.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
