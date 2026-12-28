using SpiritualPivot.Kernel.Can;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Can;

/// <summary>Intel/Motorola 位域编解码、宽信号边界与非有限值校验测试。</summary>
public sealed class CanSignalCodecTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IntelAndMotorolaSawtooth_RoundTripGoldenVectorsWithUnextendedRawBits()
    {
        // Motorola 锯齿位序验证：StartBit=3, BitLength=12 -> 0xABC 落入 byte0 低4位=0x0A, byte1=0xBC。
        var motoSpec = new CanMessageSpec("Moto", 0x201, 8,
        [
            new CanSignalSpec("Flag", 7, 1, CanByteOrder.Motorola),
            new CanSignalSpec("Unaligned12", 3, 12, CanByteOrder.Motorola),
            new CanSignalSpec("Signed12", 23, 12, CanByteOrder.Motorola, CanSignalValueType.Signed),
            new CanSignalSpec("Intel13", 35, 13, CanByteOrder.Intel, CanSignalValueType.Unsigned, scale: 0.1, offset: -10, unit: "V"),
            new CanSignalSpec("State", 48, 4, CanByteOrder.Intel, valueTable: new Dictionary<long, string> { [3] = "Active" })
        ]);

        var frame = CanSignalCodec.Encode(motoSpec, new Dictionary<string, double>
        {
            ["Flag"] = 1,
            ["Unaligned12"] = 0xABC,
            ["Signed12"] = -1,
            ["Intel13"] = 123.4,
            ["State"] = 3
        });

        Assert.Equal((byte)0x8A, frame.Payload.Span[0]);
        Assert.Equal((byte)0xBC, frame.Payload.Span[1]);
        // Signed12 = -1 -> 12 位全 1（0xFFF），落入 byte2=0xFF, byte3 高4位=0xF0。
        Assert.Equal((byte)0xFF, frame.Payload.Span[2]);
        Assert.Equal((byte)0xF0, frame.Payload.Span[3]);

        var decoded = CanSignalCodec.Decode(motoSpec, frame, T0);
        Assert.Equal(T0, decoded.ReceivedAt);
        Assert.Equal(1d, decoded.Signals["Flag"].Value);
        Assert.Equal(0xABCUL, decoded.Signals["Unaligned12"].RawBits);
        Assert.Equal(-1d, decoded.Signals["Signed12"].Value);
        // RawBits 必须保持未符号扩展的 12 位原始值 0xFFF。
        Assert.Equal(0xFFFUL, decoded.Signals["Signed12"].RawBits);
        Assert.Equal(123.4, decoded.Signals["Intel13"].Value, precision: 6);
        Assert.Equal("V", decoded.Signals["Intel13"].Unit);
        Assert.Equal("Active", decoded.Signals["State"].Label);
    }

    [Fact]
    public void Float32Float64AndCanFd_RoundTripAccurately_AndRejectNonFiniteDecodedFloats()
    {
        var fdSpec = new CanMessageSpec("FdFloats", 0x300, 16,
        [
            new CanSignalSpec("F32", 0, 32, CanByteOrder.Intel, CanSignalValueType.Float32, unit: "A"),
            new CanSignalSpec("F64", 64, 64, CanByteOrder.Intel, CanSignalValueType.Float64, unit: "W")
        ], isFd: true);

        var frame = CanSignalCodec.Encode(fdSpec, new Dictionary<string, double> { ["F32"] = -12.5, ["F64"] = 987654.321 });
        var decoded = CanSignalCodec.Decode(fdSpec, frame, T0);
        Assert.Equal(-12.5, decoded.Signals["F32"].Value, precision: 5);
        Assert.Equal(987654.321, decoded.Signals["F64"].Value, precision: 9);

        // 解码出 NaN 或 Infinity 必须抛出 FormatException（内核禁止 System.IO.InvalidDataException）。
        var nanPayload = new byte[16];
        BitConverter.TryWriteBytes(nanPayload.AsSpan(0, 4), float.NaN);
        var nanFrame = new CanFrame(0x300, nanPayload, isFd: true);
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(fdSpec, nanFrame, T0));

        var infPayload = new byte[16];
        BitConverter.TryWriteBytes(infPayload.AsSpan(8, 8), double.PositiveInfinity);
        var infFrame = new CanFrame(0x300, infPayload, isFd: true);
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(fdSpec, infFrame, T0));
    }

    [Fact]
    public void Wide60BitSignals_EnforceStrictScaleBBoundsWithoutWraparound()
    {
        var wideUnsigned = new CanMessageSpec("U60", 0x400, 8, [new CanSignalSpec("U", 0, 60, valueType: CanSignalValueType.Unsigned)]);
        var maxValidUnsigned = Math.BitDecrement(Math.ScaleB(1.0, 60));
        var encodedU = CanSignalCodec.Encode(wideUnsigned, new Dictionary<string, double> { ["U"] = maxValidUnsigned });
        Assert.Equal(maxValidUnsigned, CanSignalCodec.Decode(wideUnsigned, encodedU, T0).Signals["U"].Value);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanSignalCodec.Encode(wideUnsigned, new Dictionary<string, double> { ["U"] = Math.ScaleB(1.0, 60) }));

        var wideSigned = new CanMessageSpec("S60", 0x401, 8, [new CanSignalSpec("S", 0, 60, valueType: CanSignalValueType.Signed)]);
        var minValidSigned = -Math.ScaleB(1.0, 59);
        var maxValidSigned = Math.BitDecrement(Math.ScaleB(1.0, 59));
        var encodedSMin = CanSignalCodec.Encode(wideSigned, new Dictionary<string, double> { ["S"] = minValidSigned });
        Assert.Equal(minValidSigned, CanSignalCodec.Decode(wideSigned, encodedSMin, T0).Signals["S"].Value);
        var encodedSMax = CanSignalCodec.Encode(wideSigned, new Dictionary<string, double> { ["S"] = maxValidSigned });
        Assert.Equal(maxValidSigned, CanSignalCodec.Decode(wideSigned, encodedSMax, T0).Signals["S"].Value);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanSignalCodec.Encode(wideSigned, new Dictionary<string, double> { ["S"] = Math.ScaleB(1.0, 59) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanSignalCodec.Encode(wideSigned, new Dictionary<string, double> { ["S"] = Math.BitDecrement(-Math.ScaleB(1.0, 59)) }));
    }

    [Fact]
    public void EncodeAndDecode_FailFastOnMissingUnknownOutOfRangeOrMalformedFrames()
    {
        var spec = new CanMessageSpec("Ctrl", 0x120, 8,
        [
            new CanSignalSpec("Voltage", 0, 16, min: 0, max: 60),
            new CanSignalSpec("Enable", 16, 1)
        ]);

        // 遗漏信号必须列出全部缺失信号名，禁止静默按 0 发送。
        var missingEx = Assert.Throws<ArgumentException>(() => CanSignalCodec.Encode(spec, new Dictionary<string, double>()));
        Assert.Contains("Voltage", missingEx.Message);
        Assert.Contains("Enable", missingEx.Message);

        Assert.Throws<ArgumentException>(() => CanSignalCodec.Encode(spec, new Dictionary<string, double>
        {
            ["Voltage"] = 12, ["Enable"] = 1, ["Unknown"] = 0
        }));
        Assert.Throws<ArgumentException>(() => CanSignalCodec.Encode(spec, new Dictionary<string, double>
        {
            ["Voltage"] = double.NaN, ["Enable"] = 1
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CanSignalCodec.Encode(spec, new Dictionary<string, double>
        {
            ["Voltage"] = 61, ["Enable"] = 1
        }));

        // 解码错误 ID、远程帧、短载荷与 Classic/FD 帧类型不匹配。
        Assert.Throws<ArgumentException>(() => CanSignalCodec.Decode(spec, new CanFrame(0x121, new byte[8]), T0));
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(spec, new CanFrame(0x120, [], isRemote: true), T0));
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(spec, new CanFrame(0x120, new byte[4]), T0));
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(spec, new CanFrame(0x120, new byte[8], isFd: true), T0));

        var fdSpec = new CanMessageSpec("FdCtrl", 0x122, 8, [new CanSignalSpec("Enable", 0, 1)], isFd: true);
        Assert.Throws<FormatException>(() => CanSignalCodec.Decode(fdSpec, new CanFrame(0x122, new byte[8], isFd: false), T0));
    }

    [Fact]
    public void Encode_StackallocMaxFdFrameAndFrozenSetValidation_PreservesParity()
    {
        var fd64 = new CanMessageSpec("Fd64", 0x555, 64,
        [
            new CanSignalSpec("Head", 0, 16),
            new CanSignalSpec("Tail", 496, 16)
        ], isFd: true);

        var frame = CanSignalCodec.Encode(fd64, new Dictionary<string, double> { ["Head"] = 0x1234, ["Tail"] = 0xABCD });
        Assert.Equal(64, frame.Length);
        var decoded = CanSignalCodec.Decode(fd64, frame, T0);
        Assert.Equal(((double)0x1234, (double)0xABCD), (decoded.Signals["Head"].Value, decoded.Signals["Tail"].Value));

        // 未知键优先于缺漏键报错，缺漏键完整列出。
        var unknownEx = Assert.Throws<ArgumentException>(() =>
            CanSignalCodec.Encode(fd64, new Dictionary<string, double> { ["Ghost"] = 1 }));
        Assert.Contains("Ghost", unknownEx.Message);
        var missingEx = Assert.Throws<ArgumentException>(() =>
            CanSignalCodec.Encode(fd64, new Dictionary<string, double> { ["Head"] = 1 }));
        Assert.Contains("Tail", missingEx.Message);
    }
}
