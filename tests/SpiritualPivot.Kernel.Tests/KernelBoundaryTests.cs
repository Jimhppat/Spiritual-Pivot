using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using SpiritualPivot.Kernel.Topology;
using Xunit;

namespace SpiritualPivot.Kernel.Tests;

public sealed class KernelBoundaryTests
{
    /// <summary>内核只处理逻辑和数据。按编译结果检查，才能发现 File、Stream 这类随基础库自带的类型。</summary>
    [Fact]
    public void KernelUsesOnlyTheBaseLibrary_WithoutIoThreadingOrNativeCode()
    {
        var assembly = typeof(TopologyTree).Assembly;
        // 其他项目和厂商 SDK 都会出现在程序集引用里。
        Assert.All(assembly.GetReferencedAssemblies(), item => Assert.StartsWith("System.", item.Name));

        using var image = new PEReader(File.OpenRead(assembly.Location));
        var metadata = image.GetMetadataReader();
        var types = metadata.TypeReferences.Select(metadata.GetTypeReference)
            .Select(type => $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}").ToArray();
        Assert.Contains("System.Guid", types);
        Assert.DoesNotContain(types, name => name.StartsWith("System.IO.", StringComparison.Ordinal) ||
            name.StartsWith("System.Net.", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.", StringComparison.Ordinal));

        // 直接调用 DLL 会留下模块引用。
        Assert.Equal(0, metadata.GetTableRowCount(TableIndex.ModuleRef));
    }
}
