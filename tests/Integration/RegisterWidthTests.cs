using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// A driver's register read reaches the device at the width asked for (#148). Inlined, the JIT narrows a volatile 32-bit
/// load to one byte when only that byte is used, so the accessors must stay functions of their own, each with a load of its
/// full width.
/// </summary>
public sealed class RegisterWidthTests
{
    [Theory]
    [InlineData("x64", "movzbl|movb", "movzwl|movw", "movl")]
    [InlineData("arm64", "ldarb|ldrb", "ldarh|ldrh", "ldar w|ldr w")]
    [InlineData("riscv64", "lbu|lb", "lhu|lh", "lwu|lw")]
    public async Task RegisterReadsKeepTheirWidth(string arch, string load8, string load16, string load32)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var driver = Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "virtio-console");
        foreach (var (bits, load) in new[] { (8, load8), (16, load16), (32, load32) })
        {
            // Inlined, the function would be gone, and this fails.
            var code = await KernelDisassembly.DisassembleAsync(arch, driver, $"DotKernel_Runtime_DotKernel_Hardware_RegisterWindow__Read{bits}");
            Assert.True(code.Any(line => load.Split('|').Any(start => line.StartsWith(start.Contains(' ') ? start : start + " ", StringComparison.Ordinal) && (line.Contains('(') || line.Contains('[')) && !line.Contains("(%rsp)") && !line.Contains("(%rbp)") && !line.Contains("[sp"))),
                $"{arch}: Read{bits} has no {bits}-bit load:\n{string.Join('\n', code)}");
        }
    }
}
