using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using DeviceLibrary.Runtime;
using SpiritualPivot.Application.Connections;
using SpiritualPivot.Application.Devices;
using IDriver = DeviceLibrary.IDeviceDriver;

namespace SpiritualPivot.Drivers;

/// <summary>从独立驱动库加载的型号与驱动。</summary>
public sealed class DriverLibrary
{
    private readonly Dictionary<string, IDriver> _drivers;
    private readonly Dictionary<string, DeviceModel> _modelsById;

    public DriverLibrary(IEnumerable<IDriver> drivers)
    {
        _drivers = drivers.ToDictionary(driver => driver.Info.Id);
        Models = [.. _drivers.Values.OrderBy(driver => driver.Profile.Category).Select(driver => new DeviceModel(
            driver.Info.Id, driver.Info.Name, driver.Profile.CategoryName, driver.MaxAddress,
            CanConfirm: driver.CanConfirm, LineCount: LinesOf(driver.Profile))
            { Modes = FunctionModes.Of(driver.Profile) })];
        _modelsById = Models.ToDictionary(model => model.Id);
    }

    private static int LinesOf(DeviceLibrary.DeviceProfile profile) => profile switch
    {
        DeviceLibrary.PowerSupplyProfile power => power.Lines,
        DeviceLibrary.LoadProfile load => load.Lines,
        DeviceLibrary.BidirectionalProfile both => both.Lines,
        _ => 0
    };

    /// <summary>尚未加载时使用。</summary>
    public static DriverLibrary Empty { get; } = new([]);

    /// <summary>可以选用的全部型号，同类型的排在一起。</summary>
    public IReadOnlyList<DeviceModel> Models { get; }

    /// <summary>没能加载的驱动及原因。</summary>
    public IReadOnlyList<string> Failures { get; private init; } = [];

    /// <summary>加载目录中的驱动，失败的记日志后跳过。</summary>
    public static DriverLibrary Load(string directory)
    {
        var catalog = DriverCatalog.Load(directory);
        var failures = new List<string>();
        foreach (var failure in catalog.Failures)
        {
            Trace.TraceWarning("[SpiritualPivot] 驱动没有加载：{0}，{1}", failure.Path, failure.Reason);
            failures.Add($"{Path.GetFileName(failure.Path)}：{failure.Reason}");
        }
        var unique = new List<IDriver>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var driver in catalog.Drivers)
        {
            if (seen.Add(driver.Info.Id)) { unique.Add(driver); continue; }
            Trace.TraceWarning("[SpiritualPivot] 忽略重复驱动型号：{0}", driver.Info.Id);
            failures.Add($"重复驱动型号“{driver.Info.Id}”，已跳过。");
        }
        var library = new DriverLibrary(unique) { Failures = [.. failures] };
        if (library.Models.Count > 0)
            Trace.TraceInformation("[SpiritualPivot] 已加载驱动：{0}", string.Join("、", library.Models.Select(model => model.Name)));
        return library;
    }

    /// <summary>缺少驱动时返回占位型号，模块仍可查看和删除。</summary>
    public DeviceModel ModelOf(DeviceDefinition device) =>
        _modelsById.GetValueOrDefault(device.Model) ??
        new DeviceModel(device.Model, $"缺少驱动 {device.Model}", "缺少驱动", device.IsExclusive ? null : int.MaxValue, IsMissing: true);

    /// <summary>有驱动的模块，只有它们能测延迟。</summary>
    public IEnumerable<DeviceDefinition> Supported(IEnumerable<DeviceDefinition> devices) =>
        devices.Where(device => _drivers.ContainsKey(device.Model));

    /// <summary>模块可读的点位区，不是 PLC 或缺少驱动时为空。</summary>
    public IReadOnlyList<PointArea> AreasOf(DeviceDefinition device) =>
        _drivers.GetValueOrDefault(device.Model)?.Profile is DeviceLibrary.PlcProfile plc
            ? [.. plc.Areas.Select(area => new PointArea(area.Name, area.Kind == DeviceLibrary.PointKind.Bit, area.Count, area.Step))] : [];

    internal async Task<DeviceLibrary.IPlcDevice> OpenPlcAsync(
        DeviceLibrary.IByteChannel channel, DeviceDefinition device, CancellationToken cancellationToken)
    {
        if (!_drivers.TryGetValue(device.Model, out var driver)) throw new ArgumentException($"缺少驱动“{device.Model}”。");
        var opened = await driver.OpenAsync(channel, device.Address, new DeviceLibrary.DeviceSettings(driver.Settings), cancellationToken);
        return opened as DeviceLibrary.IPlcDevice ?? throw new ArgumentException($"{driver.Info.Name} 不是 PLC，没有点位可读。");
    }

    /// <summary>逐个从站号用驱动识别设备，只读不写。</summary>
    /// <param name="exclusive">是否也找没有从站号的设备。</param>
    public async IAsyncEnumerable<ScannedAddress> ScanAsync(IBytePipe pipe, int from, int to, TimeSpan timeout, bool exclusive,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IDriver[] drivers = [.. _drivers.Values.Where(driver => exclusive || driver.MaxAddress is not null)];
        var options = new ScanOptions(from, to) { Timeout = timeout };
        await foreach (var result in BusScanner.ScanAsync(new Channel(pipe), drivers, options, cancellationToken).ConfigureAwait(false))
        {
            var state = result.Outcome switch
            {
                ScanOutcome.Confirmed => ScanState.Confirmed,
                ScanOutcome.Possible => ScanState.Possible,
                ScanOutcome.Unknown => ScanState.Unknown,
                ScanOutcome.Garbled => ScanState.Garbled,
                _ => ScanState.Silent
            };
            int? station = null;
            if (result.Address.Length > 0)
            {
                if (!int.TryParse(result.Address, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    Trace.TraceWarning("[SpiritualPivot] 忽略扫描到的非数字从站地址：{0}", result.Address);
                    continue;
                }
                station = parsed;
            }
            yield return new ScannedAddress(
                station, state,
                [.. result.Drivers.Select(info => _modelsById[info.Id])], result.Detail, result.Elapsed);
        }
    }

    /// <summary>用驱动的只读识别确认模块在线。</summary>
    public async Task PingAsync(IBytePipe pipe, DeviceDefinition device, CancellationToken cancellationToken)
    {
        if (!_drivers.TryGetValue(device.Model, out var driver)) throw new InvalidOperationException($"缺少驱动“{device.Model}”。");
        try
        {
            var identity = await driver.IdentifyAsync(new Channel(pipe), device.Address, cancellationToken).ConfigureAwait(false);
            if (identity.Match == DeviceLibrary.Match.None)
                throw new InvalidDataException($"应答的设备不是 {driver.Info.Name}。{identity.Detail}");
        }
        catch (DeviceLibrary.DeviceRejectedException ex)
        {
            Trace.WriteLine($"模块“{device.Name}”已应答，但拒绝识别请求：{ex.Message}");
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 驱动自己的等待到时，按没有应答处理。
            throw new TimeoutException("模块没有应答。", ex);
        }
    }

    private sealed class Channel(IBytePipe pipe) : DeviceLibrary.IByteChannel
    {
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => pipe.ReadAsync(buffer, cancellationToken);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => pipe.WriteAsync(data, cancellationToken);
    }
}
