using System.Collections.Frozen;

namespace SpiritualPivot.Kernel.Can;

/// <summary>CAN 信号字节序（Intel 或 Motorola）。</summary>
public enum CanByteOrder { Intel, Motorola }

/// <summary>CAN 信号原始位域的数值解释方式。</summary>
public enum CanSignalValueType { Unsigned, Signed, Float32, Float64 }

/// <summary>单个 CAN 信号的位域布局、线性换算与取值约束。</summary>
public sealed record CanSignalSpec
{
    private static readonly IReadOnlyDictionary<long, string> EmptyTable = new Dictionary<long, string>().AsReadOnly();

    public CanSignalSpec(
        string name,
        int startBit,
        int bitLength,
        CanByteOrder byteOrder = CanByteOrder.Intel,
        CanSignalValueType valueType = CanSignalValueType.Unsigned,
        double scale = 1.0,
        double offset = 0.0,
        double? min = null,
        double? max = null,
        string unit = "",
        IReadOnlyDictionary<long, string>? valueTable = null)
    {
        Name = NormalizeRequired(name, "信号名称", nameof(name));
        if (startBit < 0) throw new ArgumentOutOfRangeException(nameof(startBit), startBit, "起始位不能为负数。");
        if (!Enum.IsDefined(byteOrder)) throw new ArgumentOutOfRangeException(nameof(byteOrder), "无效的字节序。");
        if (!Enum.IsDefined(valueType)) throw new ArgumentOutOfRangeException(nameof(valueType), "无效的信号值类型。");
        ValidateBitLength(bitLength, valueType);
        if (!double.IsFinite(scale) || scale == 0)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "比例因子必须为非零有限数值。");
        if (!double.IsFinite(offset))
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "偏移量必须为有限数值。");
        if (min is { } lo && !double.IsFinite(lo))
            throw new ArgumentOutOfRangeException(nameof(min), lo, "下限必须为有限数值。");
        if (max is { } hi && !double.IsFinite(hi))
            throw new ArgumentOutOfRangeException(nameof(max), hi, "上限必须为有限数值。");
        if (min is { } minV && max is { } maxV && minV > maxV)
            throw new ArgumentException("信号下限不能大于上限。", nameof(min));

        StartBit = startBit;
        BitLength = bitLength;
        ByteOrder = byteOrder;
        ValueType = valueType;
        Scale = scale;
        Offset = offset;
        Min = min;
        Max = max;
        Unit = NormalizeOptional(unit, "单位", nameof(unit));
        ValueTable = CopyValueTable(valueTable);
    }

    public string Name { get; }
    public int StartBit { get; }
    public int BitLength { get; }
    public CanByteOrder ByteOrder { get; }
    public CanSignalValueType ValueType { get; }
    public double Scale { get; }
    public double Offset { get; }
    public double? Min { get; }
    public double? Max { get; }
    public string Unit { get; }
    public IReadOnlyDictionary<long, string> ValueTable { get; }

    public bool Equals(CanSignalSpec? other) =>
        other is not null
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && StartBit == other.StartBit
        && BitLength == other.BitLength
        && ByteOrder == other.ByteOrder
        && ValueType == other.ValueType
        && Scale.Equals(other.Scale)
        && Offset.Equals(other.Offset)
        && Nullable.Equals(Min, other.Min)
        && Nullable.Equals(Max, other.Max)
        && string.Equals(Unit, other.Unit, StringComparison.Ordinal)
        && ValueTable.Count == other.ValueTable.Count
        && ValueTable.All(entry => other.ValueTable.TryGetValue(entry.Key, out var label)
            && string.Equals(entry.Value, label, StringComparison.Ordinal));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(StartBit);
        hash.Add(BitLength);
        hash.Add(ByteOrder);
        hash.Add(ValueType);
        hash.Add(Scale);
        hash.Add(Offset);
        hash.Add(Min);
        hash.Add(Max);
        hash.Add(Unit, StringComparer.Ordinal);
        var tableHash = 0;
        foreach (var (key, value) in ValueTable) tableHash ^= HashCode.Combine(key, StringComparer.Ordinal.GetHashCode(value));
        hash.Add(ValueTable.Count);
        hash.Add(tableHash);
        return hash.ToHashCode();
    }

    private static void ValidateBitLength(int bitLength, CanSignalValueType valueType)
    {
        var ok = valueType switch
        {
            CanSignalValueType.Unsigned or CanSignalValueType.Signed => bitLength is >= 1 and <= 64,
            CanSignalValueType.Float32 => bitLength == 32,
            CanSignalValueType.Float64 => bitLength == 64,
            _ => false
        };
        if (!ok) throw new ArgumentOutOfRangeException(nameof(bitLength), bitLength, $"值类型 {valueType} 不支持位宽 {bitLength}。");
    }

    private static IReadOnlyDictionary<long, string> CopyValueTable(IReadOnlyDictionary<long, string>? source)
    {
        if (source is null || source.Count == 0) return EmptyTable;
        var copy = new Dictionary<long, string>(source.Count);
        foreach (var (key, value) in source)
            copy[key] = NormalizeRequired(value, "枚举标签", nameof(source));
        return copy.AsReadOnly();
    }

    internal static string NormalizeRequired(string? text, string label, string paramName)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException($"{label}不能为空或纯空白。", paramName);
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsControl)) throw new ArgumentException($"{label}不能包含控制字符。", paramName);
        return trimmed;
    }

    private static string NormalizeOptional(string? text, string label, string paramName)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsControl)) throw new ArgumentException($"{label}不能包含控制字符。", paramName);
        return trimmed;
    }
}

/// <summary>单条 CAN 报文的标识、载荷长度与无重叠信号布局。</summary>
public sealed record CanMessageSpec
{
    public CanMessageSpec(
        string name,
        uint arbitrationId,
        int length,
        IReadOnlyList<CanSignalSpec> signals,
        bool isExtended = false,
        bool isFd = false)
    {
        Name = CanSignalSpec.NormalizeRequired(name, "报文名称", nameof(name));
        var maxId = isExtended ? CanFrame.MaxExtendedId : CanFrame.MaxStandardId;
        if (arbitrationId > maxId)
            throw new ArgumentOutOfRangeException(nameof(arbitrationId), arbitrationId, $"报文标识超出上限 0x{maxId:X}。");
        if (!CanFrame.IsValidLength(length, isFd))
            throw new ArgumentOutOfRangeException(nameof(length), length, isFd ? "CAN FD 报文长度无效。" : "经典 CAN 报文长度应为 0 至 8 字节。");
        ArgumentNullException.ThrowIfNull(signals);

        var copy = new CanSignalSpec[signals.Count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        var ownerByBit = new string?[length * 8];
        for (var i = 0; i < signals.Count; i++)
        {
            var sig = signals[i] ?? throw new ArgumentException("信号列表中不能包含空项。", nameof(signals));
            if (!names.Add(sig.Name)) throw new ArgumentException($"报文“{Name}”存在重复信号“{sig.Name}”。", nameof(signals));
            ClaimSignalBits(sig, length, ownerByBit);
            copy[i] = sig;
        }

        ArbitrationId = arbitrationId;
        IsExtended = isExtended;
        IsFd = isFd;
        Length = length;
        Signals = Array.AsReadOnly(copy);
        SignalNames = names.ToFrozenSet(StringComparer.Ordinal);
    }

    public string Name { get; }
    public uint ArbitrationId { get; }
    public bool IsExtended { get; }
    public bool IsFd { get; }
    public int Length { get; }
    public IReadOnlyList<CanSignalSpec> Signals { get; }
    internal FrozenSet<string> SignalNames { get; }

    public bool Equals(CanMessageSpec? other) =>
        other is not null
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && ArbitrationId == other.ArbitrationId
        && IsExtended == other.IsExtended
        && IsFd == other.IsFd
        && Length == other.Length
        && Signals.SequenceEqual(other.Signals);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(ArbitrationId);
        hash.Add(IsExtended);
        hash.Add(IsFd);
        hash.Add(Length);
        foreach (var signal in Signals) hash.Add(signal);
        return hash.ToHashCode();
    }

    private void ClaimSignalBits(CanSignalSpec signal, int length, string?[] ownerByBit)
    {
        if (signal.ByteOrder == CanByteOrder.Intel)
        {
            for (var i = 0; i < signal.BitLength; i++)
                ClaimBit(signal.StartBit + i, signal.Name, ownerByBit);
            return;
        }

        var byteIdx = signal.StartBit >> 3;
        var bitInByte = signal.StartBit & 7;
        for (var i = 0; i < signal.BitLength; i++)
        {
            if (byteIdx >= length)
                throw new ArgumentOutOfRangeException(nameof(signal), $"信号“{signal.Name}”超出报文长度 {length} 字节。");
            ClaimBit((byteIdx << 3) | bitInByte, signal.Name, ownerByBit);
            if (bitInByte > 0) bitInByte--;
            else { byteIdx++; bitInByte = 7; }
        }
    }

    private void ClaimBit(int bitIndex, string signalName, string?[] ownerByBit)
    {
        if (bitIndex < 0 || bitIndex >= ownerByBit.Length)
            throw new ArgumentOutOfRangeException(nameof(bitIndex), $"信号“{signalName}”超出报文位宽。");
        if (ownerByBit[bitIndex] is { } existing)
            throw new ArgumentException($"报文“{Name}”中信号“{signalName}”与“{existing}”在位 {bitIndex} 重叠。");
        ownerByBit[bitIndex] = signalName;
    }
}

/// <summary>不可变 CAN 协议表，提供 O(1) 索引查找。</summary>
public sealed class CanProtocol
{
    private readonly FrozenDictionary<(uint Id, bool IsExtended), CanMessageSpec> _byId;
    private readonly FrozenDictionary<string, CanMessageSpec> _byName;

    public CanProtocol(string name, IReadOnlyList<CanMessageSpec> messages)
    {
        Name = CanSignalSpec.NormalizeRequired(name, "协议名称", nameof(name));
        ArgumentNullException.ThrowIfNull(messages);

        var copy = new CanMessageSpec[messages.Count];
        var byId = new Dictionary<(uint, bool), CanMessageSpec>(messages.Count);
        var byName = new Dictionary<string, CanMessageSpec>(messages.Count, StringComparer.Ordinal);
        for (var i = 0; i < messages.Count; i++)
        {
            var msg = messages[i] ?? throw new ArgumentException("报文列表中不能包含空项。", nameof(messages));
            if (!byName.TryAdd(msg.Name, msg))
                throw new ArgumentException($"协议“{Name}”存在重复报文名“{msg.Name}”。", nameof(messages));
            if (!byId.TryAdd((msg.ArbitrationId, msg.IsExtended), msg))
                throw new ArgumentException($"协议“{Name}”存在重复报文标识 0x{msg.ArbitrationId:X}。", nameof(messages));
            copy[i] = msg;
        }

        Messages = Array.AsReadOnly(copy);
        _byId = byId.ToFrozenDictionary();
        _byName = byName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public string Name { get; }
    public IReadOnlyList<CanMessageSpec> Messages { get; }

    public CanMessageSpec? FindById(uint arbitrationId, bool isExtended) =>
        _byId.GetValueOrDefault((arbitrationId, isExtended));

    public CanMessageSpec? FindByName(string? name) =>
        name is not null ? _byName.GetValueOrDefault(name) : null;
}
