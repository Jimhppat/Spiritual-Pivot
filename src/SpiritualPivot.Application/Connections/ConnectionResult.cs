using System.Net.Sockets;
using System.Runtime.ExceptionServices;

namespace SpiritualPivot.Application.Connections;

public enum ConnectionErrorCode
{
    PortNotFound, AccessDenied, InvalidConfiguration, ConnectionRefused, Timeout, IoError, ConnectionLost, Unknown
}

/// <summary>界面只显示 Message。真实异常保留原始堆栈，交给宿主记录。</summary>
public sealed record ConnectionFailure(ConnectionErrorCode Code, string Message, Exception? Cause = null)
{
    /// <param name="available">电脑上现有的串口，不清楚时为 null。</param>
    public static ConnectionFailure MissingPort(SerialEndpoint port, Exception? cause = null, IReadOnlyList<string>? available = null) =>
        new(ConnectionErrorCode.PortNotFound, $"未找到串口 {port.PortName}，" + available switch
        {
            null => "请检查设备连接或修改串口号。",
            [] => "这台电脑现在没有任何串口。请检查转换器是否插好、驱动是否装好。",
            _ => $"这台电脑现在有 {string.Join("、", available)}。请检查设备连接或修改串口号。"
        }, cause);

    public static ConnectionFailure FromOpen(BusEndpoint endpoint, Exception error) => error switch
    {
        FileNotFoundException or DirectoryNotFoundException when endpoint is SerialEndpoint serial =>
            MissingPort(serial, error),
        UnauthorizedAccessException when endpoint is SerialEndpoint serial =>
            new(ConnectionErrorCode.AccessDenied, $"串口 {serial.PortName} 被占用或没有访问权限。", error),
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
            new(ConnectionErrorCode.ConnectionRefused, "远端拒绝连接，请检查设备和端口。", error),
        SocketException { SocketErrorCode: SocketError.TimedOut } or TimeoutException =>
            new(ConnectionErrorCode.Timeout, "打开总线超时。", error),
        ArgumentException => new(ConnectionErrorCode.InvalidConfiguration, "连接参数无效，请检查总线配置。", error),
        SocketException => new(ConnectionErrorCode.IoError, "TCP 连接失败，请检查网络和远端地址。", error),
        IOException => new(ConnectionErrorCode.IoError, error.Message, error),
        _ => new(ConnectionErrorCode.Unknown, "打开总线失败，请查看日志。", error)
    };

    // 保留原有 ConnectAsync / OpenAsync 的异常契约。正常的界面连接流程直接使用结果对象。
    public void Throw()
    {
        if (Cause is not null) ExceptionDispatchInfo.Throw(Cause);
        if (Code == ConnectionErrorCode.PortNotFound) throw new FileNotFoundException(Message);
        throw new IOException(Message);
    }
}

public readonly record struct ConnectionResult(ConnectionFailure? Failure)
{
    public bool Success => Failure is null;
}

public sealed class TransportOpenResult
{
    public TransportOpenResult(IBytePipe pipe) => Pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
    public TransportOpenResult(ConnectionFailure failure) => Failure = failure ?? throw new ArgumentNullException(nameof(failure));
    public IBytePipe? Pipe { get; }
    public ConnectionFailure? Failure { get; }
}
