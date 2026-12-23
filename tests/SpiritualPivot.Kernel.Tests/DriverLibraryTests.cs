using DeviceLibrary;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using SpiritualPivot.Drivers;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class DriverLibraryTests
{
    private static readonly Guid Bus = Guid.CreateVersion7();

    [Fact]
    public void Models_ComeFromDrivers_AndMissingOnesGetAPlaceholder()
    {
        var library = new DriverLibrary([new FakeDriver("psu", 32), new FakeDriver("scanner", null)]);
        Assert.Equal([new DeviceModel("psu", "psu", 32), new DeviceModel("scanner", "scanner", null)], library.Models);

        var known = Device("psu", "3");
        var missing = Device("gone", "9");
        Assert.False(library.ModelOf(known).IsMissing);
        Assert.Equal((true, "gone", "9"), (library.ModelOf(missing).IsMissing, library.ModelOf(missing).Id, library.ModelOf(missing).AddressOf(9)));
        Assert.Null(library.ModelOf(Device("gone", "")).MaxStation);
        Assert.Equal([known], library.Supported([known, missing]));
    }

    [Fact]
    public async Task Ping_AcceptsAnyMatchingAnswer_AndRejectsOtherDevices()
    {
        await PingAsync(_ => new(new Identification(Match.Confirmed, "")));
        await PingAsync(_ => new(new Identification(Match.Possible, "")));
        await PingAsync(_ => throw new DeviceLibrary.DeviceRejectedException("异常码 2"));
        Assert.Contains("应答的设备不是", (await Assert.ThrowsAsync<InvalidDataException>(() =>
            PingAsync(_ => new(new Identification(Match.None, ""))))).Message);
        await Assert.ThrowsAsync<TimeoutException>(() => PingAsync(_ => throw new TimeoutException()));
        // 驱动自己的超时不能被当成总线关闭。
        await Assert.ThrowsAsync<TimeoutException>(() => PingAsync(_ => throw new OperationCanceledException()));

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PingAsync(token => throw new OperationCanceledException(token), stop.Token));

        static Task PingAsync(Func<CancellationToken, ValueTask<Identification>> identify, CancellationToken token = default) =>
            new DriverLibrary([new FakeDriver("psu", 32, identify)]).PingAsync(new NoPipe(), Device("psu", "1"), token);
    }

    [Fact]
    public void MissingDirectory_GivesNoModels_AndAReason()
    {
        var library = DriverLibrary.Load(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        Assert.Empty(library.Models);
        Assert.Contains("不存在", Assert.Single(library.Failures));
    }

    private static DeviceDefinition Device(string model, string address) => new(Guid.CreateVersion7(), "模块", Bus, model, address);

    private sealed class FakeDriver(string id, int? maxAddress, Func<CancellationToken, ValueTask<Identification>>? identify = null) : PlcDriver
    {
        public override DriverInfo Info { get; } =
            new() { Id = id, Name = id, Vendor = "测试", Version = "1.0.0", Protocol = "fake", MaxAddress = maxAddress };
        public override PlcProfile Profile { get; } = new() { Areas = [new PlcArea("D", PointKind.Word, 1)] };

        public override ValueTask<Identification> IdentifyAsync(IByteChannel channel, string address, CancellationToken cancellationToken) =>
            identify!(cancellationToken);

        public override ValueTask<IPlcDevice> OpenAsync(
            IByteChannel channel, string address, DeviceSettings settings, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NoPipe : IBytePipe
    {
        public CancellationToken Closed => CancellationToken.None;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => default;
    }
}
