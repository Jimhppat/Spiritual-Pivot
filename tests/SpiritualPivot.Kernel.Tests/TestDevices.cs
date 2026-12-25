using DeviceLibrary;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;

namespace SpiritualPivot.Kernel.Tests;

/// <summary>测试共用的型号与驱动，不依赖驱动目录。</summary>
internal static class TestDevices
{
    public static readonly DeviceModel Easy302 = new("inovance-easy302", "汇川 Easy302", "PLC", 247);
    public static readonly PointArea Words = new("D", IsBit: false, 8000);
    public static readonly PointArea Bits = new("M", IsBit: true, 8000);
    public static readonly DeviceModel Smart = new("siemens-st60", "西门子 S7-200 SMART ST60", "PLC", 247);
    public static readonly PointArea Vw = new("VW", IsBit: false, 10240, Step: 2);
    public static readonly DriverLibrary Drivers = new(
    [
        new PlcStub(Easy302, new PlcArea("D", PointKind.Word, 8000), new PlcArea("M", PointKind.Bit, 8000)),
        new PlcStub(Smart, new PlcArea("VW", PointKind.Word, 10240) { Step = 2 })
    ]);

    public static async Task PingAsync(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken) =>
        await new ModbusRtu(pipe, byte.Parse(device.Address)).ReadAsync(0, 1, cancellationToken);

    public static DriverInfo Info(string id, string protocol, string? name = null) => new()
    {
        Id = id, Name = name ?? id, Vendor = "测试", Version = "1.0.0", Protocol = protocol,
        Notes = new() { Usage = "测试用", Requirements = [], Source = "无", Verification = "无" }
    };

    /// <summary>字走功能码 3；位借用寄存器，非 0 为 ON。</summary>
    private sealed class PlcStub(DeviceModel model, params PlcArea[] areas) : PlcDriver(Info(model.Id, "modbus-rtu", model.Name))
    {
        public override string Protocol => "modbus-rtu";
        public override int? MaxAddress => 247;
        public override PlcProfile Profile { get; } = new() { Areas = areas };

        public override ValueTask<Identification> IdentifyAsync(IByteChannel channel, string address, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override ValueTask<IPlcDevice> OpenAsync(
            IByteChannel channel, string address, DeviceSettings settings, CancellationToken cancellationToken) =>
            new(new Device(new ModbusRtu(new Pipe(channel), byte.Parse(address)), areas));
    }

    private sealed class Device(ModbusRtu modbus, PlcArea[] areas) : IPlcDevice
    {
        private ushort Register(string area, int number) => (ushort)(number / areas.Single(item => item.Name == area).Step);

        public async ValueTask<ushort[]> ReadWordsAsync(string area, int start, int count, CancellationToken cancellationToken)
        {
            try { return await modbus.ReadAsync(Register(area, start), (ushort)count, cancellationToken); }
            catch (Application.Devices.DeviceRejectedException ex) { throw new DeviceLibrary.DeviceRejectedException(ex.Message); }
        }

        public async ValueTask<bool[]> ReadBitsAsync(string area, int start, int count, CancellationToken cancellationToken) =>
            [.. (await ReadWordsAsync(area, start, count, cancellationToken)).Select(value => value != 0)];

        public async ValueTask WriteWordsAsync(string area, int start, IReadOnlyList<ushort> values, CancellationToken cancellationToken)
        {
            try { await modbus.WriteAsync(Register(area, start), values.Single(), cancellationToken); }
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
