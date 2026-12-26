using SpiritualPivot.Kernel.Recipes;

namespace SpiritualPivot.Persistence;

/// <summary>.burnin 配方 JSON 序列化与严格结构校验。</summary>
internal static class BurnInRecipeFormat
{
    private const string Label = "配方文件";

    // 没有步骤的配方仍写成版本 1，旧程序也能打开。
    private const int NamesVersion = 1;
    private const int StepsVersion = 2;
    private const string NameField = "name";
    private const string ProductNameField = "productName";

    public static byte[] Serialize(BurnInRecipe recipe) => StrictJson.Write(recipe.Plan is null ? NamesVersion : StepsVersion, writer =>
    {
        writer.WriteString(NameField, recipe.Name);
        writer.WriteString(ProductNameField, recipe.ProductName);
        if (recipe.Plan is { } plan) StepPlanFormat.Write(writer, plan);
    });

    public static BurnInRecipe Parse(ReadOnlySpan<byte> rawBytes, string fileName)
    {
        using var document = StrictJson.Parse(rawBytes, Label, fileName);
        var root = document.RootElement;
        var hasSteps = StrictJson.ReadVersion(root, Label, StepsVersion) >= StepsVersion;
        var fields = hasSteps ? StrictJson.Fields(root, Label, NameField, ProductNameField, StepPlanFormat.StepsField)
            : StrictJson.Fields(root, Label, NameField, ProductNameField);
        try
        {
            return new BurnInRecipe(fields.Text(NameField), fields.Text(ProductNameField))
            {
                Plan = hasSteps ? StepPlanFormat.Read(fields) : null
            };
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }
}
