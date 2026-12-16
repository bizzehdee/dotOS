using DotKernel.Tests.Integration.Elf;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Fails when an ILC change alters the native symbols ILC demands. On failure, follow the refresh procedure
/// in docs/toolchain.md ("Runtime helpers") and update the list together with the helper table.
/// </summary>
public sealed class RequiredSymbolsTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public void TheProbeLeavesExactlyTheCheckedInSymbolsUndefined(string arch)
    {
        var expected = File.ReadAllLines(RepositoryLayout.NativeSymbolList(arch))
            .Where(line => line.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        var actual = ElfSymbolTable.ReadUndefinedNames(RepositoryLayout.ProbeObject(arch));

        var extra = actual.Except(expected).Order(StringComparer.Ordinal).ToList();
        var missing = expected.Except(actual).Order(StringComparer.Ordinal).ToList();

        Assert.True(extra.Count == 0 && missing.Count == 0,
            $"{arch}: ILC now demands [{string.Join(", ", extra)}] and no longer demands [{string.Join(", ", missing)}].");
    }
}
