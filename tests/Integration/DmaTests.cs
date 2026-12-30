using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// What a device reaches on a machine with an IOMMU (#73). kernel-tests (DmaTests) has QEMU's edu copy to and from its own grant's memory,
/// which works, and to memory that is not its own, that was given back, or without a grant, which changes nothing. The kernel says each
/// time which device it was.
/// </summary>
public sealed class DmaTests
{
    private static readonly string[] Edu = ["-device", "edu,dma_mask=0xffffffffffffffff"];

    private const string Amd = "AMD";

    // Each architecture's as QEMU gives it, and the kinds that are driven differently.
    public static TheoryData<string, string> Machines
    {
        get
        {
            var machines = new TheoryData<string, string>
            {
                { "x64", "intel-iommu.aw-bits=39" },            // page tables of three levels
                { "x64", "intel-iommu.caching-mode=on" },       // it may keep what is absent
                { "x64", Amd },
            };
            foreach (var arch in Iommu.With)
                machines.Add(arch, "");
            return machines;
        }
    }

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task ADeviceReachesOnlyItsDriversMemory(string arch, string kind)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. Edu, .. kind is "" or Amd ? [] : (string[])["-global", kind]], scenario: "dma", iommu: kind == Amd ? IommuKind.Amd : IommuKind.Usual);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch}: the dma scenario did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: dma: every copy that had to work did, and no other"), $"{arch}: a copy went wrong.\n{result.Transcript}");

        foreach (var (when, isNamed) in new[]
        {
            ("before a grant", false), ("without memory", false), ("with memory", true), ("a page given back", true),
            ("the last page given back", false), ("with a second grant", true),
        })
        {
            // Without a context an IOMMU need not say the address, and AMD's does not say what was tried at a page that is not there; and a fault that is the last one again is not said again.
            var match = Regex.Match(result.StandardOutput, $"user kernel-tests: {when}\r?\n.*must be refused at ([0-9a-f]{{16}})(.*?)(?=user kernel-tests:)", RegexOptions.Singleline);
            Assert.True(match.Success, $"{arch}: nothing about '{when}'.\n{result.Transcript}");
            if (isNamed && kind != Amd)
            {
                Assert.True(Regex.IsMatch(match.Groups[2].Value, $"iommu: device 00:[0-9a-f]{{2}}\\.0 was refused (writing|an access) at 0x{match.Groups[1].Value}"),
                    $"{arch}: '{when}' was not reported.\n{result.Transcript}");
            }
        }

        // QEMU 10.2.1 loses the address of an event of AMD's IOMMU, so all of them are alike and said once. AmdViTests reads one with an address.
        if (kind == Amd)
            Assert.True(SerialOutput.HasLine(lines, "iommu: device 00:[0-9a-f]{2}\\.0 was refused an access at 0x[0-9a-f]{16} \\(cause 2\\)"), $"{arch}: no refusal was reported.\n{result.Transcript}");

        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
