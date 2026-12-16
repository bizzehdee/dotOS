using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The cache-modes scenario reports the cache mode of the framebuffer and of a device mapping as the
/// kernel's own page tables decode them, and reads a device register with a known value through the
/// device mapping (src/Kernel/Core/Boot/CacheModes.cs). riscv64 can only choose a mode with Svpbmt,
/// which QEMU's default rv64 lacks: there everything is write-back to the page tables, and the platform's
/// attributes decide.
/// </summary>
public sealed class CacheModeTests
{
    [Theory]
    [InlineData("x64", null, "write-combining", "device", "HPET capabilities 0x8086[0-9a-f]{4}")]
    [InlineData("arm64", null, "write-combining", "device", "PL011 PeriphID0 0x11")]
    [InlineData("riscv64", null, "write-back", "write-back", "NS16550A LSR 0x[0-9a-f]*[6-9a-f][0-9a-f]")]
    [InlineData("riscv64", "rv64,svpbmt=true", "write-combining", "device", "NS16550A LSR 0x[0-9a-f]*[6-9a-f][0-9a-f]")]
    public async Task FramebufferAndDeviceMemoryGetTheirCacheModes(string arch, string? cpuModel, string framebuffer, string device, string register)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: cpuModel is null ? null : ["-cpu", cpuModel], scenario: "cache-modes");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} cache-modes did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        string[] expected = [$"framebuffer: {framebuffer}", $"device: {device}, {register}"];
        foreach (var pattern in expected)
            Assert.True(SerialOutput.HasLine(lines, pattern), $"{arch} ({cpuModel ?? "default CPU"}): no line matches '{pattern}'.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode,
            $"{arch}: expected QEMU exit status {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
