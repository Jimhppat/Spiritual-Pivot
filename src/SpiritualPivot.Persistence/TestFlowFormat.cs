using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Persistence;

/// <summary>.flow 测试流程 JSON 序列化与严格结构校验。</summary>
internal static class TestFlowFormat
{
    private const string Label = "流程文件";
    private const int CurrentVersion = 1;
    private const string IdField = "id";
    private const string NameField = "name";

    public static byte[] Serialize(TestFlow flow) => StrictJson.Write(CurrentVersion, writer =>
    {
        writer.WriteString(IdField, flow.Id.ToString("D"));
        writer.WriteString(NameField, flow.Name);
        StepPlanFormat.Write(writer, flow.Plan);
    });

    public static TestFlow Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        StrictJson.ReadVersion(root, Label, CurrentVersion);
        var fields = StrictJson.Fields(root, Label, IdField, NameField, StepPlanFormat.StepsField);
        try
        {
            return new TestFlow(fields.Id(IdField), fields.Text(NameField), StepPlanFormat.Read(fields));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }
}
