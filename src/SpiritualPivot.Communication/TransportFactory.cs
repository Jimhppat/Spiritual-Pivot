using System.Buffers;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using SpiritualPivot.Application.Connections;

namespace SpiritualPivot.Communication;

public sealed class TransportFactory : ITransportFactory
{
    public async ValueTask<IBytePipe> OpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken)
    {
        var result = await TryOpenAsync(endpoint, cancellationToken).ConfigureAwait(false);
        result.Failure?.Throw();
        return result.Pipe!;
    }

    public async ValueTask<TransportOpenResult> TryOpenAsync(BusEndpoint endpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (endpoint is SerialEndpoint serial)
            return await Task.Run(() => OpenSerial(serial, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (endpoint is not TcpClientEndpoint tcp) throw new ArgumentException("未知的总线类型。", nameof(endpoint));

        var address = IPAddress.Parse(tcp.Address);
        var client = new TcpClient(address.AddressFamily);
        try
        {
            await client.ConnectAsync(address, tcp.Port, cancellationToken).ConfigureAwait(false);
            return new TransportOpenResult(new TcpPipe(client));
        }
        catch (SocketException ex)
        {
            client.Dispose();
            return new TransportOpenResult(ConnectionFailure.FromOpen(tcp, ex));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern uint QueryDosDevice(string name, [Out] char[] target, uint length);

    private static TransportOpenResult OpenSerial(SerialEndpoint serial, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // 仅在 Windows 明确返回 ERROR_FILE_NOT_FOUND 时跳过打开。设备可能在检查之后拔出。
        if (OperatingSystem.IsWindows() && serial.PortName.StartsWith("COM", StringComparison.Ordinal)
            && QueryDosDevice(serial.PortName, new char[512], 512) == 0 && Marshal.GetLastWin32Error() == 2)
            return new TransportOpenResult(ConnectionFailure.MissingPort(serial, available:
                [.. SerialPort.GetPortNames().Distinct().OrderBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal)]));

        var port = new SerialPort(serial.PortName, serial.BaudRate, serial.Parity switch
        {
            SerialParity.None => Parity.None, SerialParity.Even => Parity.Even, SerialParity.Odd => Parity.Odd,
            _ => throw new ArgumentOutOfRangeException(nameof(serial))
        }, serial.DataBits, serial.StopBits == 1 ? StopBits.One : StopBits.Two);
        try
        {
            port.Handshake = serial.FlowControl switch
            {
                SerialFlowControl.None => Handshake.None, SerialFlowControl.Hardware => Handshake.RequestToSend,
                SerialFlowControl.Software => Handshake.XOnXOff, _ => throw new ArgumentOutOfRangeException(nameof(serial))
            };
            port.ReadTimeout = 50;
            token.ThrowIfCancellationRequested();
            port.Open();
            token.ThrowIfCancellationRequested();
            return new TransportOpenResult(new SerialPipe(port));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            port.Dispose();
            return new TransportOpenResult(ConnectionFailure.FromOpen(serial, ex));
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    private abstract class TransportPipe : IBytePipe
    {
        private readonly CancellationTokenSource _closed = new();
        private bool _disposed;
        public CancellationToken Closed => _closed.Token;
        public abstract ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
        public abstract ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
        protected abstract ValueTask CloseAsync();

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _closed.Cancel();
            await CloseAsync().ConfigureAwait(false);
            _disposed = true;
            _closed.Dispose();
        }
    }

    private sealed class TcpPipe(TcpClient client) : TransportPipe
    {
        private readonly NetworkStream _stream = client.GetStream();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            _stream.ReadAsync(buffer, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            _stream.WriteAsync(data, cancellationToken);
        protected override ValueTask CloseAsync()
        {
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SerialPipe(SerialPort port) : TransportPipe
    {
        // 用短时同步读检查取消，避免驱动挂起的异步读在超时后拿走下一帧。
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            new(Task.Run(() =>
            {
                var direct = MemoryMarshal.TryGetArray<byte>(buffer, out var segment);
                var bytes = direct ? segment.Array! : ArrayPool<byte>.Shared.Rent(buffer.Length);
                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var count = port.Read(bytes, direct ? segment.Offset : 0, buffer.Length);
                            if (!direct) bytes.AsMemory(0, count).CopyTo(buffer);
                            return count;
                        }
                        catch (TimeoutException) { cancellationToken.ThrowIfCancellationRequested(); }
                    }
                }
                finally { if (!direct) ArrayPool<byte>.Shared.Return(bytes); }
            }, cancellationToken));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            port.BaseStream.WriteAsync(data, cancellationToken);

        protected override ValueTask CloseAsync()
        {
            port.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
