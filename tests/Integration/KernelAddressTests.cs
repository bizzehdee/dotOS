using System.Globalization;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>The kernel is at a random address at every boot (#105), and what a panic says still names the right functions.</summary>
public sealed partial class KernelAddressTests
{
    private const ulong Linked = 0xFFFF_FFFF_8000_0000;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryBootHasTheKernelSomewhereElse(string arch)
    {
        var first = await SlideOfAPanic(arch);
        var second = await SlideOfAPanic(arch);

        // The same twice, or none: once in 65,536 boots each.
        Assert.True(first != 0 && second != 0 && first != second, $"{arch}: the kernel was moved by 0x{first:x} and 0x{second:x}.");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheImageHasOnlyRelativeRelocations(string arch)
    {
        var readelf = await ExternalProcess.RunAsync("llvm-readelf", ["-rW", RepositoryLayout.KernelImage(arch)], RepositoryLayout.RepositoryRoot,
            TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        var kinds = Relocation().Matches(readelf.StandardOutput).Select(match => match.Groups["kind"].Value).Distinct().ToList();
        Assert.True(kinds.Count == 1 && kinds[0].EndsWith("_RELATIVE", StringComparison.Ordinal), $"{arch}: relocations {string.Join(", ", kinds)}.\n{readelf.StandardError}");
    }

    private static async Task<ulong> SlideOfAPanic(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "page-fault");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "kernel address: random"), $"{arch}: the kernel does not say that it was moved.\n{result.Transcript}");
        var moved = Moved().Match(result.StandardOutput);
        Assert.True(moved.Success, $"{arch}: the panic does not say where the kernel is.\n{result.Transcript}");
        var slide = ulong.Parse(moved.Groups["slide"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var caller = Caller().Match(result.StandardOutput);
        Assert.True(caller.Success, $"{arch}: the panic does not name kmain.\n{result.Transcript}");
        var address = ulong.Parse(caller.Groups["address"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        Assert.True(address >= Linked + slide, $"{arch}: kmain is at 0x{address:x}, below the kernel.\n{result.Transcript}");
        return slide;
    }

    [GeneratedRegex(@"^\S+\s+\S+\s+(?<kind>R_\S+)", RegexOptions.Multiline)]
    private static partial Regex Relocation();

    [GeneratedRegex(@"kernel moved by 0x(?<slide>[0-9a-f]{8})")]
    private static partial Regex Moved();

    [GeneratedRegex(@"#[0-9]+ 0x(?<address>[0-9a-f]{16}) \S*(KernelMain|kmain)\S*\+0x")]
    private static partial Regex Caller();
}
