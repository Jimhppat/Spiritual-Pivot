using DeviceLibrary;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>测试共用的型号与驱动，不依赖驱动目录。</summary>
internal static class TestDevices
{
    public static readonly DeviceModel Easy302 = new("inovance-easy302", "汇川 Easy302", 247);
    public static readonly PointArea Words = new("D", IsBit: false, 8000);
    public static readonly PointArea Bits = new("M", IsBit: true, 8000);
    public static readonly DriverLibrary Drivers = new([new PlcStub()]);

    public static async Task PingAsync(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken) =>
        await new ModbusRtu(pipe, byte.Parse(device.Address)).ReadAsync(0, 1, cancellationToken);

    /// <summary>D 走功能码 3；M 借用寄存器，非 0 为 ON。</summary>
    private sealed class PlcStub : PlcDriver
    {
        public override DriverInfo Info { get; } = new()
            { Id = "inovance-easy302", Name = "汇川 Easy302", Vendor = "汇川", Version = "1.0.0", Protocol = "modbus-rtu", MaxAddress = 247 };
        public override PlcProfile Profile { get; } =
            new() { Areas = [new PlcArea("D", PointKind.Word, 8000), new PlcArea("M", PointKind.Bit, 8000)] };

        public override ValueTask<Identification> IdentifyAsync(IByteChannel channel, string address, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override ValueTask<IPlcDevice> OpenAsync(
            IByteChannel channel, string address, DeviceSettings settings, CancellationToken cancellationToken) =>
            new(new Device(new ModbusRtu(new Pipe(channel), byte.Parse(address))));
    }

    private sealed class Device(ModbusRtu modbus) : IPlcDevice
    {
        public async ValueTask<ushort[]> ReadWordsAsync(string area, int start, int count, CancellationToken cancellationToken)
        {
            try { return await modbus.ReadAsync((ushort)start, (ushort)count, cancellationToken); }
            catch (Application.Devices.DeviceRejectedException ex) { throw new DeviceLibrary.DeviceRejectedException(ex.Message); }
        }

        public async ValueTask<bool[]> ReadBitsAsync(string area, int start, int count, CancellationToken cancellationToken) =>
            [.. (await ReadWordsAsync(area, start, count, cancellationToken)).Select(value => value != 0)];

        public async ValueTask WriteWordsAsync(string area, int start, IReadOnlyList<ushort> values, CancellationToken cancellationToken)
        {
            try { await modbus.WriteAsync((ushort)start, values.Single(), cancellationToken); }
            catch (Application.Devices.DeviceRejectedException ex) { throw new DeviceLibrary.DeviceRejectedException(ex.Message); }
        }

        public ValueTask WriteBitsAsync(string area, int start, IReadOnlyList<bool> values, CancellationToken cancellationToken) =>
            WriteWordsAsync(area, start, [(ushort)(values.Single() ? 1 : 0)], cancellationToken);
    }

    private sealed class Pipe(IByteChannel channel) : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => channel.ReadAsync(buffer, cancellationToken);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => channel.WriteAsync(data, cancellationToken);
        public ValueTask DisposeAsync() => default;
    }
}
