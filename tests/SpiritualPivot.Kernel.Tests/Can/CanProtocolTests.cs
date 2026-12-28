using System.Text;
using SpiritualPivot.Kernel.Can;
using SpiritualPivot.Persistence;
using Xunit;

namespace SpiritualPivot.Kernel.Tests.Can;

/// <summary>CAN 帧约束、协议位域校验与 .canproto v1 JSON 加载测试。</summary>
public sealed class CanProtocolTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("SpiritualPivot.CanProto.");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void CanFrame_ValidatesIdsLengthsRtrDefensiveCopyAndValueEquality()
    {
        byte[] raw = [0x11, 0x22, 0x33, 0x44];
        var f1 = new CanFrame(0x7FF, raw);
        raw[0] = 0xFF;
        Assert.Equal((byte)0x11, f1.Payload.Span[0]);
        Assert.Equal(4, f1.Length);

        var f2 = new CanFrame(0x7FF, [0x11, 0x22, 0x33, 0x44]);
        Assert.Equal(f1, f2);
        Assert.Equal(f1.GetHashCode(), f2.GetHashCode());
        Assert.True(f1 == f2);
        Assert.NotEqual(f1, new CanFrame(0x7FF, [0x11, 0x22, 0x33, 0x45]));

        // 29 位扩展帧、CAN FD 合法长度与经典 RTR。
        Assert.Equal(0x1FFF_FFFFu, new CanFrame(0x1FFF_FFFF, [], isExtended: true).ArbitrationId);
        Assert.Equal(16, new CanFrame(0x100, new byte[16], isFd: true).Length);
        Assert.True(new CanFrame(0x100, [], isRemote: true).IsRemote);

        // 非法 ID、长度与 RTR 组合直接拒绝。
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x800, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x2000_0000, [], isExtended: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x100, new byte[9]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x100, new byte[15], isFd: true));
        Assert.Throws<ArgumentException>(() => new CanFrame(0x100, [], isFd: true, isRemote: true));
        Assert.Throws<ArgumentException>(() => new CanFrame(0x100, [0x01], isRemote: true));
    }

    [Fact]
    public void CanProtocol_ValidatesOverlapBoundsDuplicates_AndSeparatesStandardFromExtendedIds()
    {
        // 标准帧与扩展帧允许共用同一数值 ID。
        var std = new CanMessageSpec("StdMsg", 0x100, 8, [new CanSignalSpec("V", 0, 16)]);
        var ext = new CanMessageSpec("ExtMsg", 0x100, 8, [new CanSignalSpec("I", 7, 12, CanByteOrder.Motorola)], isExtended: true);
        var proto = new CanProtocol("Demo", [std, ext]);
        Assert.Same(std, proto.FindById(0x100, isExtended: false));
        Assert.Same(ext, proto.FindById(0x100, isExtended: true));
        Assert.Same(ext, proto.FindByName("ExtMsg"));
        Assert.Null(proto.FindByName("Missing"));

        // Intel 重叠、Motorola 重叠与越界均拦截。
        Assert.Throws<ArgumentException>(() => new CanMessageSpec("OverlapI", 0x10, 8,
            [new CanSignalSpec("A", 0, 12), new CanSignalSpec("B", 8, 8)]));
        Assert.Throws<ArgumentException>(() => new CanMessageSpec("OverlapM", 0x11, 8,
            [new CanSignalSpec("A", 7, 12, CanByteOrder.Motorola), new CanSignalSpec("B", 15, 8, CanByteOrder.Motorola)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanMessageSpec("OobI", 0x12, 2,
            [new CanSignalSpec("A", 12, 8)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanMessageSpec("OobM", 0x13, 2,
            [new CanSignalSpec("A", 11, 8, CanByteOrder.Motorola)]));

        // 重复名称、重复 ID、无效浮点位宽、零比例与上下限倒置均拒绝。
        Assert.Throws<ArgumentException>(() => new CanProtocol("Dup", [std, new CanMessageSpec("StdMsg", 0x101, 8, [])]));
        Assert.Throws<ArgumentException>(() => new CanProtocol("DupId", [std, new CanMessageSpec("Other", 0x100, 8, [])]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanSignalSpec("F", 0, 16, valueType: CanSignalValueType.Float32));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanSignalSpec("D", 0, 32, valueType: CanSignalValueType.Float64));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanSignalSpec("Zero", 0, 8, scale: 0));
        Assert.Throws<ArgumentException>(() => new CanSignalSpec("BadLim", 0, 8, min: 10, max: 5));
    }

    [Fact]
    public void CanProtocolFormat_LoadsValidCanProtoFile_AndRejectsMalformedInput()
    {
        const string validJson = """
            {
              "version": 1,
              "name": "OBC 老化协议",
              "messages": [
                {
                  "name": "Telemetry",
                  "id": "0x18FF50E5",
                  "extended": true,
                  "length": 8,
                  "signals": [
                    { "name": "Voltage", "startBit": 0, "bitLength": 16, "scale": 0.1, "offset": 0, "unit": "V" },
                    { "name": "Temp", "startBit": 23, "bitLength": 12, "byteOrder": "motorola", "valueType": "signed", "scale": 0.5, "offset": -40, "min": -40, "max": 150, "unit": "℃" },
                    { "name": "Mode", "startBit": 32, "bitLength": 4, "valueTable": { "0": "Idle", "1": "Run" } }
                  ]
                },
                {
                  "name": "Command",
                  "id": 256,
                  "fd": true,
                  "length": 12,
                  "signals": [
                    { "name": "Enable", "startBit": 0, "bitLength": 1 }
                  ]
                }
              ]
            }
            """;

        var path = Path.Combine(_root.FullName, "obc.canproto");
        File.WriteAllText(path, validJson, Encoding.UTF8);
        var loaded = CanProtocolFormat.Load(path);
        Assert.Equal("OBC 老化协议", loaded.Name);
        Assert.Equal(2, loaded.Messages.Count);

        var telemetry = loaded.FindById(0x18FF50E5, isExtended: true)!;
        Assert.Equal("Telemetry", telemetry.Name);
        Assert.Equal(CanByteOrder.Motorola, telemetry.Signals[1].ByteOrder);
        Assert.Equal(CanSignalValueType.Signed, telemetry.Signals[1].ValueType);
        Assert.Equal("Run", telemetry.Signals[2].ValueTable[1]);

        var cmd = loaded.FindById(256, isExtended: false)!;
        Assert.True(cmd.IsFd);
        Assert.Equal(12, cmd.Length);

        // 非法后缀与缺失文件。
        Assert.Throws<ArgumentException>(() => CanProtocolFormat.Load(Path.Combine(_root.FullName, "bad.json")));
        Assert.Throws<FileNotFoundException>(() => CanProtocolFormat.Load(Path.Combine(_root.FullName, "missing.canproto")));

        // 各类畸形或非法 JSON 均 fail-fast 抛 InvalidDataException。
        string[] malformed =
        [
            "{ bad json",
            """{"version":2,"name":"V2","messages":[]}""",
            """{"version":1,"name":"X","extra":1,"messages":[]}""",
            """{"version":1,"name":"X","messages":[{"name":"M","id":"abc","length":8,"signals":[]}]}""",
            """{"version":1,"name":"X","messages":[{"name":"M","id":1,"length":8,"signals":[{"name":"A","startBit":0,"bitLength":8,"byteOrder":"weird"}]}]}""",
            """{"version":1,"name":"X","messages":[{"name":"M","id":1,"length":8,"signals":[{"name":"A","startBit":0,"bitLength":8,"valueTable":{"notInt":"ok"}}]}]}""",
            """{"version":1,"name":"X","messages":[{"name":"M","id":1,"length":2,"signals":[{"name":"A","startBit":12,"bitLength":8}]}]}"""
        ];
        foreach (var text in malformed)
            Assert.Throws<InvalidDataException>(() => CanProtocolFormat.Parse(Encoding.UTF8.GetBytes(text), "bad.canproto"));
    }

    [Fact]
    public void CanSignalSpecAndMessageSpec_ImplementStructuralValueEqualityAndHashCode()
    {
        var sigA = new CanSignalSpec("Mode", 0, 4, valueTable: new Dictionary<long, string> { [0] = "Idle", [1] = "Run" });
        var sigB = new CanSignalSpec("Mode", 0, 4, valueTable: new Dictionary<long, string> { [1] = "Run", [0] = "Idle" });
        var sigC = new CanSignalSpec("Mode", 0, 4, valueTable: new Dictionary<long, string> { [0] = "Idle", [1] = "Stop" });

        Assert.True(sigA == sigB);
        Assert.Equal(sigA, sigB);
        Assert.Equal(sigA.GetHashCode(), sigB.GetHashCode());
        Assert.NotEqual(sigA, sigC);

        const string json = """
            {
              "version": 1,
              "name": "EqProto",
              "messages": [
                {
                  "name": "Status",
                  "id": "0x200",
                  "length": 8,
                  "signals": [
                    { "name": "Mode", "startBit": 0, "bitLength": 4, "valueTable": { "0": "Idle", "1": "Run" } },
                    { "name": "Volts", "startBit": 8, "bitLength": 16, "scale": 0.1, "unit": "V" }
                  ]
                }
              ]
            }
            """;
        var p1 = CanProtocolFormat.Parse(Encoding.UTF8.GetBytes(json), "a.canproto");
        var p2 = CanProtocolFormat.Parse(Encoding.UTF8.GetBytes(json), "b.canproto");
        Assert.True(p1.Messages[0] == p2.Messages[0]);
        Assert.Equal(p1.Messages[0], p2.Messages[0]);
        Assert.Equal(p1.Messages[0].GetHashCode(), p2.Messages[0].GetHashCode());
        Assert.NotEqual(p1.Messages[0], new CanMessageSpec("Status", 0x200, 8, [sigC]));
    }
}
