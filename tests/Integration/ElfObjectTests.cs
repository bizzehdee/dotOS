using DotKernel.Tests.Integration.Elf;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

public sealed class ElfObjectTests
{
    [Theory]
    [InlineData("x64", ElfHeader.MachineX86_64)]
    [InlineData("arm64", ElfHeader.MachineAArch64)]
    [InlineData("riscv64", ElfHeader.MachineRiscV)]
    public void IlcEmitsA64BitLittleEndianRelocatableObjectForTheArchitecture(string arch, ushort expectedMachine)
    {
        var header = ElfHeader.Read(RepositoryLayout.KernelObject(arch));

        Assert.Equal(ElfHeader.Class64, header.Class);
        Assert.Equal(ElfHeader.LittleEndian, header.Data);
        Assert.Equal(ElfHeader.TypeRelocatable, header.Type);
        Assert.Equal(expectedMachine, header.Machine);
    }

    /// <summary>
    /// The runtime helper probe is compiled for every architecture ILC targets, riscv64 included before
    /// its kernel boots. riscv64 objects must also use compressed instructions and the double-float ABI,
    /// which the kernel's assembly and link have to match.
    /// </summary>
    [Theory]
    [InlineData("x64", ElfHeader.MachineX86_64, 0u)]
    [InlineData("arm64", ElfHeader.MachineAArch64, 0u)]
    [InlineData("riscv64", ElfHeader.MachineRiscV, ElfHeader.RiscVFlagCompressed | ElfHeader.RiscVFlagFloatAbiDouble)]
    public void IlcEmitsTheProbeForEachArchitecture(string arch, ushort expectedMachine, uint expectedFlags)
    {
        var header = ElfHeader.Read(RepositoryLayout.ProbeObject(arch));

        Assert.Equal(ElfHeader.Class64, header.Class);
        Assert.Equal(ElfHeader.LittleEndian, header.Data);
        Assert.Equal(ElfHeader.TypeRelocatable, header.Type);
        Assert.Equal(expectedMachine, header.Machine);
        Assert.Equal(expectedFlags, header.Flags);
    }
}
