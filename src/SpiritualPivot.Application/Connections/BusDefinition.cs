using System.Net;
using System.Net.Sockets;
using SpiritualPivot.Kernel.Topology;

namespace SpiritualPivot.Application.Connections;

public enum SerialParity { None, Odd, Even }
public enum SerialFlowControl { None, Software, Hardware }

public abstract record BusEndpoint
{
    private protected BusEndpoint() { }
}

public sealed record SerialEndpoint : BusEndpoint
{
    public SerialEndpoint(string portName, int baudRate = 9600, int dataBits = 8,
        SerialParity parity = SerialParity.None, int stopBits = 1, SerialFlowControl flowControl = SerialFlowControl.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        var name = portName.Trim();
        if (name.StartsWith(@"\\.\", StringComparison.Ordinal)) name = name[4..];
        if (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.AsSpan(3), System.Globalization.NumberStyles.None, null, out var number) && number > 0)
            name = $"COM{number}";
        else if (!name.StartsWith("/dev/", StringComparison.Ordinal) || name.Length == 5 ||
                 name.Contains("..", StringComparison.Ordinal) || name.Any(char.IsControl))
            throw new ArgumentException("请输入有效的串口名，例如 COM3。", nameof(portName));

        if (baudRate <= 0) throw new ArgumentOutOfRangeException(nameof(baudRate), "波特率必须为正整数。");
        if (dataBits is < 5 or > 8) throw new ArgumentOutOfRangeException(nameof(dataBits), "数据位应为 5 至 8。");
        if (stopBits is not (1 or 2) || (dataBits == 5 && stopBits == 2))
            throw new ArgumentException("停止位应为 1 或 2，5 个数据位时只能选 1。", nameof(stopBits));
        if (!Enum.IsDefined(parity) || !Enum.IsDefined(flowControl))
            throw new ArgumentException("串口校验或流控选项无效。");
        PortName = name;
        BaudRate = baudRate;
        DataBits = dataBits;
        Parity = parity;
        StopBits = stopBits;
        FlowControl = flowControl;
    }

    public string PortName { get; }
    public int BaudRate { get; }
    public int DataBits { get; }
    public SerialParity Parity { get; }
    public int StopBits { get; }
    public SerialFlowControl FlowControl { get; }
}

public sealed record TcpClientEndpoint : BusEndpoint
{
    public TcpClientEndpoint(string address, int port)
    {
        var input = address?.Trim();
        if (!IPAddress.TryParse(input, out var ip) ||
            (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != input))
            throw new ArgumentException("请输入有效的 IPv4 或 IPv6 地址。", nameof(address));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "端口范围为 1 至 65535。");
        Address = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
        Port = port;
    }

    public string Address { get; }
    public int Port { get; }
}

public sealed record BusTimeouts
{
    public BusTimeouts(int openMs = 5000, int readMs = 3000, int writeMs = 3000)
    {
        if (openMs <= 0 || readMs <= 0 || writeMs <= 0)
            throw new ArgumentException("连接、读取和写入超时必须为正整数，单位为毫秒。");
        OpenMs = openMs;
        ReadMs = readMs;
        WriteMs = writeMs;
    }

    public int OpenMs { get; }
    public int ReadMs { get; }
    public int WriteMs { get; }
}

/// <summary>项目级连接配置。标识独立于物理拓扑、显示名称与运行中的连接。</summary>
public sealed record BusDefinition
{
    public BusDefinition(Guid id, string name, BusEndpoint endpoint, BusTimeouts? timeouts = null)
    {
        if (!TopologyTree.IsValidNodeId(id)) throw new ArgumentException("总线标识必须是 UUID v7。", nameof(id));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("总线名称不能为空。", nameof(name));
        Id = id;
        Name = name.Trim();
        Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        Timeouts = timeouts ?? new BusTimeouts();
    }

    public Guid Id { get; }
    public string Name { get; }
    public BusEndpoint Endpoint { get; }
    public BusTimeouts Timeouts { get; }

    public bool HasSameConnection(BusDefinition other) =>
        Id == other.Id && Endpoint == other.Endpoint && Timeouts == other.Timeouts;

    public static void Validate(IEnumerable<BusDefinition> buses)
    {
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(TopologyTree.NameComparer);
        var serial = new HashSet<string>(StringComparer.Ordinal);
        var tcp = new HashSet<TcpClientEndpoint>();
        foreach (var bus in buses)
        {
            if (bus is null || !ids.Add(bus.Id)) throw new InvalidOperationException("总线为空或标识重复。");
            if (!names.Add(bus.Name)) throw new InvalidOperationException($"已存在同名总线“{bus.Name}”。");
            if (bus.Endpoint is SerialEndpoint s && !serial.Add(s.PortName))
                throw new InvalidOperationException($"串口 {s.PortName} 已用于其他总线。");
            if (bus.Endpoint is TcpClientEndpoint t && !tcp.Add(t))
                throw new InvalidOperationException("该 TCP 地址和端口已用于其他总线。");
        }
    }
}
