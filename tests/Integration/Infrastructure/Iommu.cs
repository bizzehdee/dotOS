using Xunit;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>Whether a machine has an IOMMU (#73), and which: its architecture's usual one, or AMD's in place of Intel's.</summary>
public enum IommuKind
{
    None,
    Usual,
    Amd,
}

/// <summary>Machines with an IOMMU (run.sh --iommu and --amd-iommu), for the tests that also run on one.</summary>
internal static class Iommu
{
    /// <summary>The architectures whose IOMMU the kernel has a driver for.</summary>
    private static readonly string[] Architectures = ["x64", "arm64", "riscv64"];

    /// <summary>Every architecture without one, and those that have one with it.</summary>
    public static TheoryData<string, IommuKind> WithAndWithout
    {
        get
        {
            var machines = new TheoryData<string, IommuKind>();
            foreach (var arch in (string[])["x64", "arm64", "riscv64"])
                machines.Add(arch, IommuKind.None);
            foreach (var arch in Architectures)
                machines.Add(arch, IommuKind.Usual);
            machines.Add("x64", IommuKind.Amd);
            return machines;
        }
    }

    public static TheoryData<string> With => [.. Architectures];

    /// <summary>QEMU's virtio devices go past the IOMMU unless they are told not to; all others go through it.</summary>
    public static string Device(string device, IommuKind iommu) =>
        iommu != IommuKind.None && device.StartsWith("virtio-", StringComparison.Ordinal) ? device + ",iommu_platform=on" : device;

    /// <summary>
    /// The kernel uses it, and refused no device anything. A test that kills drivers names the line before the first is killed in
    /// <paramref name="until"/>: a disk goes on with what it was asked for, and is refused the memory that its driver had.
    /// </summary>
    public static void AssertQuiet(string what, IommuKind iommu, string transcript, string? until = null)
    {
        var end = until is null ? transcript.Length : transcript.IndexOf(until, StringComparison.Ordinal);
        Assert.True(end >= 0, $"{what}: no line '{until}'.\n{transcript}");
        var lines = SerialOutput.Lines(transcript[..end]);
        Assert.True(SerialOutput.HasLine(lines, iommu == IommuKind.Amd ? "iommu: AMD-Vi, a device reaches only its driver's DMA memory" : iommu != IommuKind.None ? "iommu: .*, a device reaches only its driver's DMA memory" : "warning: no IOMMU: .*"),
            $"{what}: the kernel does not say whether there is an IOMMU.\n{transcript}");
        Assert.False(SerialOutput.HasLine(lines, "iommu: device .* was refused .*"), $"{what}: the IOMMU refused a driver's device.\n{transcript}");
    }
}
