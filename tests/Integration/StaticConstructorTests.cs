using DotKernel.Tests.Integration.Elf;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// No static constructor runs at run time in the kernel (plan §21, "Kernel static constructors"): one run
/// lazily could race on another CPU, run in interrupt context or allocate before the heap exists. ILC
/// leaves a `&lt;Type&gt;___cctor` function in the image for each type whose static constructor it could not
/// run at compile time, so the kernel's symbol table must have none.
/// </summary>
public sealed class StaticConstructorTests
{
    private const string Suffix = "___cctor";

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public void EveryKernelStaticIsPreinitialisedAtCompileTime(string arch)
    {
        // The probe keeps one on purpose (StaticWithConstructor): if ILC stops naming them this way, this
        // test would pass without checking anything, so it first proves the naming still holds.
        Assert.Contains("RuntimeHelperProbe_DotKernel_RuntimeHelperProbe_StaticWithConstructor",
            RunTimeConstructors(RepositoryLayout.ProbeObject(arch)));

        var constructors = RunTimeConstructors(RepositoryLayout.KernelImage(arch));
        Assert.True(constructors.Count == 0,
            $"{arch}: these types' static constructors run at run time; make their statics constants or literals ILC can preinitialise (docs/toolchain.md, \"Statics\"): {string.Join(", ", constructors)}");
    }

    // The types whose static constructor functions the file defines. Each has an exception-data symbol
    // (_lsda…) with the same ending, which is not counted.
    private static List<string> RunTimeConstructors(string path) => ElfSymbolTable.ReadDefinedNames(path)
        .Where(name => name.EndsWith(Suffix, StringComparison.Ordinal) && !name.StartsWith("_lsda", StringComparison.Ordinal))
        .Select(name => name[..^Suffix.Length])
        .Order(StringComparer.Ordinal)
        .ToList();
}
