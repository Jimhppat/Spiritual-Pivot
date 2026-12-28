namespace SpiritualPivot.Kernel.Can;

/// <summary>不可变 CAN/CAN FD 帧，载荷按值语义比较。</summary>
public sealed class CanFrame : IEquatable<CanFrame>
{
    public const uint MaxStandardId = 0x7FF;
    public const uint MaxExtendedId = 0x1FFF_FFFF;
    public const int MaxClassicLength = 8;
    public const int MaxFdLength = 64;

    private readonly byte[] _payload;

    public CanFrame(
        uint arbitrationId,
        ReadOnlySpan<byte> payload,
        bool isExtended = false,
        bool isFd = false,
        bool isRemote = false)
    {
        var maxId = isExtended ? MaxExtendedId : MaxStandardId;
        if (arbitrationId > maxId)
            throw new ArgumentOutOfRangeException(
                nameof(arbitrationId), arbitrationId, $"CAN 帧标识超出上限 0x{maxId:X}。");
        if (isFd && isRemote)
            throw new ArgumentException("CAN FD 帧不支持远程请求位。", nameof(isRemote));
        if (!IsValidLength(payload.Length, isFd))
            throw new ArgumentOutOfRangeException(
                nameof(payload), payload.Length, isFd ? "CAN FD 帧长度无效。" : "经典 CAN 帧长度应为 0 至 8 字节。");
        if (isRemote && !payload.IsEmpty)
            throw new ArgumentException("远程帧载荷必须为空。", nameof(payload));

        ArbitrationId = arbitrationId;
        IsExtended = isExtended;
        IsFd = isFd;
        IsRemote = isRemote;
        _payload = payload.IsEmpty ? [] : payload.ToArray();
    }

    public uint ArbitrationId { get; }
    public bool IsExtended { get; }
    public bool IsFd { get; }
    public bool IsRemote { get; }
    public int Length => _payload.Length;
    public ReadOnlyMemory<byte> Payload => _payload;

    /// <summary>判断载荷长度是否符合经典 CAN 或 CAN FD 规范。</summary>
    public static bool IsValidLength(int length, bool isFd) => isFd
        ? length is (>= 0 and <= 8) or 12 or 16 or 20 or 24 or 32 or 48 or 64
        : length is >= 0 and <= MaxClassicLength;

    public bool Equals(CanFrame? other) =>
        other is not null
        && ArbitrationId == other.ArbitrationId
        && IsExtended == other.IsExtended
        && IsFd == other.IsFd
        && IsRemote == other.IsRemote
        && _payload.AsSpan().SequenceEqual(other._payload);

    public override bool Equals(object? obj) => obj is CanFrame other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ArbitrationId);
        hash.Add(IsExtended);
        hash.Add(IsFd);
        hash.Add(IsRemote);
        hash.AddBytes(_payload);
        return hash.ToHashCode();
    }

    public static bool operator ==(CanFrame? left, CanFrame? right) => Equals(left, right);
    public static bool operator !=(CanFrame? left, CanFrame? right) => !Equals(left, right);
}
