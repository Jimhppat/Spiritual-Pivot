namespace SpiritualPivot.Kernel.Can;

/// <summary>解码后的 CAN 信号，RawBits 为未扩展原始位。</summary>
public sealed record CanDecodedSignal(string Name, ulong RawBits, double Value, string Unit, string? Label);

/// <summary>解码后的 CAN 报文快照，携带接收侧单调时间戳。</summary>
public sealed record CanDecodedMessage(
    string MessageName,
    uint ArbitrationId,
    bool IsExtended,
    DateTimeOffset ReceivedAt,
    IReadOnlyDictionary<string, CanDecodedSignal> Signals);

/// <summary>数据驱动的 CAN / CAN FD 通用位域编解码器。</summary>
public static class CanSignalCodec
{
    /// <summary>按报文规格解码帧载荷，非法帧或非有限浮点抛异常。</summary>
    public static CanDecodedMessage Decode(CanMessageSpec spec, CanFrame frame, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.ArbitrationId != spec.ArbitrationId || frame.IsExtended != spec.IsExtended)
            throw new ArgumentException($"帧标识 0x{frame.ArbitrationId:X} 与报文“{spec.Name}”不匹配。", nameof(frame));
        if (frame.IsFd != spec.IsFd)
            throw new FormatException($"报文“{spec.Name}”帧类型（经典/FD）与定义不匹配。");
        if (frame.IsRemote)
            throw new FormatException($"报文“{spec.Name}”收到远程帧，无法解码信号。");
        if (frame.Length < spec.Length)
            throw new FormatException($"报文“{spec.Name}”载荷长度 {frame.Length} 小于定义长度 {spec.Length}。");

        var signals = DecodePayload(spec, frame.Payload.Span);
        return new(spec.Name, frame.ArbitrationId, frame.IsExtended, receivedAt, signals);
    }

    /// <summary>按报文规格打包全部信号，缺漏、未知或越界均报错。</summary>
    public static CanFrame Encode(CanMessageSpec spec, IReadOnlyDictionary<string, double> values)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(values);

        ValidateEncodeKeys(spec, values);
        var buffer = new byte[spec.Length];
        foreach (var signal in spec.Signals)
        {
            var rawBits = EncodeSignalBits(signal, values[signal.Name]);
            WriteBits(buffer, signal, rawBits);
        }
        return new CanFrame(spec.ArbitrationId, buffer, spec.IsExtended, spec.IsFd, isRemote: false);
    }

    private static IReadOnlyDictionary<string, CanDecodedSignal> DecodePayload(CanMessageSpec spec, ReadOnlySpan<byte> payload)
    {
        var result = new Dictionary<string, CanDecodedSignal>(spec.Signals.Count, StringComparer.Ordinal);
        foreach (var signal in spec.Signals)
        {
            var rawBits = ReadBits(payload, signal);
            var (raw, enumKey) = InterpretRaw(rawBits, signal);
            var physical = raw * signal.Scale + signal.Offset;
            if (!double.IsFinite(raw) || !double.IsFinite(physical))
                throw new FormatException($"信号“{signal.Name}”解码出非有限数值。");

            var label = enumKey is { } key && signal.ValueTable.TryGetValue(key, out var text) ? text : null;
            result.Add(signal.Name, new(signal.Name, rawBits, physical, signal.Unit, label));
        }
        return result.AsReadOnly();
    }

    private static (double Raw, long? EnumKey) InterpretRaw(ulong rawBits, CanSignalSpec signal) => signal.ValueType switch
    {
        CanSignalValueType.Unsigned => (rawBits, rawBits <= long.MaxValue ? (long)rawBits : null),
        CanSignalValueType.Signed => InterpretSigned(rawBits, signal.BitLength),
        CanSignalValueType.Float32 => (BitConverter.UInt32BitsToSingle(unchecked((uint)rawBits)), null),
        CanSignalValueType.Float64 => (BitConverter.UInt64BitsToDouble(rawBits), null),
        _ => throw new ArgumentOutOfRangeException(nameof(signal), "不支持的信号值类型。")
    };

    private static (double Raw, long? EnumKey) InterpretSigned(ulong rawBits, int bitLength)
    {
        var extended = bitLength < 64 && ((rawBits >> (bitLength - 1)) & 1UL) != 0
            ? rawBits | (~0UL << bitLength)
            : rawBits;
        var signed = unchecked((long)extended);
        return (signed, signed);
    }

    private static void ValidateEncodeKeys(CanMessageSpec spec, IReadOnlyDictionary<string, double> values)
    {
        var known = new HashSet<string>(spec.Signals.Count, StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var signal in spec.Signals)
        {
            known.Add(signal.Name);
            if (!values.ContainsKey(signal.Name)) missing.Add(signal.Name);
        }
        foreach (var key in values.Keys)
        {
            if (!known.Contains(key))
                throw new ArgumentException($"报文“{spec.Name}”不存在信号“{key}”。", nameof(values));
        }
        if (missing.Count > 0)
            throw new ArgumentException($"报文“{spec.Name}”缺少信号：{string.Join("、", missing)}。", nameof(values));
    }

    private static ulong EncodeSignalBits(CanSignalSpec signal, double physical)
    {
        if (!double.IsFinite(physical))
            throw new ArgumentException($"信号“{signal.Name}”的值必须为有限数值。", nameof(physical));
        if ((signal.Min is { } min && physical < min) || (signal.Max is { } max && physical > max))
            throw new ArgumentOutOfRangeException(nameof(physical), physical, $"信号“{signal.Name}”超出范围。");

        var rawDouble = (physical - signal.Offset) / signal.Scale;
        if (!double.IsFinite(rawDouble))
            throw new ArgumentOutOfRangeException(nameof(physical), physical, $"信号“{signal.Name}”换算后溢出。");

        return signal.ValueType switch
        {
            CanSignalValueType.Unsigned => EncodeUnsigned(signal, rawDouble),
            CanSignalValueType.Signed => EncodeSigned(signal, rawDouble),
            CanSignalValueType.Float32 => EncodeFloat32(signal, rawDouble),
            CanSignalValueType.Float64 => BitConverter.DoubleToUInt64Bits(rawDouble),
            _ => throw new ArgumentOutOfRangeException(nameof(signal), "不支持的信号值类型。")
        };
    }

    private static ulong EncodeUnsigned(CanSignalSpec signal, double rawDouble)
    {
        var rounded = Math.Round(rawDouble, MidpointRounding.AwayFromZero);
        if (rounded < 0 || rounded >= Math.ScaleB(1.0, signal.BitLength))
            throw new ArgumentOutOfRangeException(nameof(rawDouble), rounded, $"无符号信号“{signal.Name}”超出 {signal.BitLength} 位范围。");
        return (ulong)rounded;
    }

    private static ulong EncodeSigned(CanSignalSpec signal, double rawDouble)
    {
        var rounded = Math.Round(rawDouble, MidpointRounding.AwayFromZero);
        var half = Math.ScaleB(1.0, signal.BitLength - 1);
        if (rounded < -half || rounded >= half)
            throw new ArgumentOutOfRangeException(nameof(rawDouble), rounded, $"有符号信号“{signal.Name}”超出 {signal.BitLength} 位范围。");
        var bits = unchecked((ulong)(long)rounded);
        return signal.BitLength < 64 ? bits & ((1UL << signal.BitLength) - 1UL) : bits;
    }

    private static ulong EncodeFloat32(CanSignalSpec signal, double rawDouble)
    {
        if (rawDouble < float.MinValue || rawDouble > float.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(rawDouble), rawDouble, $"单精度信号“{signal.Name}”超出 Float32 范围。");
        return BitConverter.SingleToUInt32Bits((float)rawDouble);
    }

    private static ulong ReadBits(ReadOnlySpan<byte> payload, CanSignalSpec signal)
    {
        ulong raw = 0;
        if (signal.ByteOrder == CanByteOrder.Intel)
        {
            for (var i = 0; i < signal.BitLength; i++)
            {
                var pos = signal.StartBit + i;
                if (((payload[pos >> 3] >> (pos & 7)) & 1) != 0) raw |= 1UL << i;
            }
            return raw;
        }

        var byteIdx = signal.StartBit >> 3;
        var bitInByte = signal.StartBit & 7;
        for (var i = signal.BitLength - 1; i >= 0; i--)
        {
            if (((payload[byteIdx] >> bitInByte) & 1) != 0) raw |= 1UL << i;
            if (bitInByte > 0) bitInByte--;
            else { byteIdx++; bitInByte = 7; }
        }
        return raw;
    }

    private static void WriteBits(Span<byte> buffer, CanSignalSpec signal, ulong rawBits)
    {
        if (signal.ByteOrder == CanByteOrder.Intel)
        {
            for (var i = 0; i < signal.BitLength; i++)
            {
                if (((rawBits >> i) & 1UL) == 0) continue;
                var pos = signal.StartBit + i;
                buffer[pos >> 3] |= (byte)(1 << (pos & 7));
            }
            return;
        }

        var byteIdx = signal.StartBit >> 3;
        var bitInByte = signal.StartBit & 7;
        for (var i = signal.BitLength - 1; i >= 0; i--)
        {
            if (((rawBits >> i) & 1UL) != 0) buffer[byteIdx] |= (byte)(1 << bitInByte);
            if (bitInByte > 0) bitInByte--;
            else { byteIdx++; bitInByte = 7; }
        }
    }
}
