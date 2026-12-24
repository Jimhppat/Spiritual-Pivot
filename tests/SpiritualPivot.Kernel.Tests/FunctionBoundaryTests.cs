using System.Reflection;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class FunctionBoundaryTests
{
    /// <summary>功能库不认识驱动、通信、存储和界面。</summary>
    [Fact]
    public void FunctionsUseOnlyTheApplicationAndKernel()
    {
        Assert.Empty(Forbidden("SpiritualPivot.Functions"));
        // 同一条规则能查出越界的引用。
        Assert.Contains("DeviceLibrary.Abstractions", Forbidden("SpiritualPivot.Drivers"));
        Assert.Contains("System.IO.Ports", Forbidden("SpiritualPivot.Communication"));
    }

    private static string[] Forbidden(string assembly) =>
        [.. Assembly.Load(assembly).GetReferencedAssemblies().Select(item => item.Name!).Where(name => !IsAllowed(name))];

    private static bool IsAllowed(string name) => name is "SpiritualPivot.Application" or "SpiritualPivot.Kernel" ||
        name.StartsWith("System.", StringComparison.Ordinal) && name != "System.IO.Ports" &&
        !name.StartsWith("System.Net.", StringComparison.Ordinal);
}
