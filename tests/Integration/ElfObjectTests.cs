using DotKernel.Tests.Integration.Elf;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

public sealed class ElfObjectTests
{
    [Theory]
    [InlineData("x64", ElfHeader.MachineX86_64)]
    [InlineData("arm64", ElfHeader.MachineAArch64)]
    public void IlcEmitsA64BitLittleEndianRelocatableObjectForTheArchitecture(string arch, ushort expectedMachine)
    {
        var header = ElfHeader.Read(RepositoryLayout.KernelObject(arch));

        Assert.Equal(ElfHeader.Class64, header.Class);
        Assert.Equal(ElfHeader.LittleEndian, header.Data);
        Assert.Equal(ElfHeader.TypeRelocatable, header.Type);
        Assert.Equal(expectedMachine, header.Machine);
    }
}
