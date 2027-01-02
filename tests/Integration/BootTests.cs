using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

public sealed class BootTests
{
    // The CPU features each architecture's default QEMU CPU (run.sh) must report: -cpu max on x64,
    // cortex-a72 on arm64, which predates PAN, and rv64 on riscv64, whose ISA the device tree gives. Then
    // where the stack cookie came from: x64's RDSEED, the device tree seed QEMU gives riscv64, and on
    // arm64, which has neither RNDR nor a device tree under ACPI, counter jitter with a warning.
    public static TheoryData<string, string[], string[]> ExpectedFeatures => new()
    {
        {
            "x64",
            ["SSE4.2: (enabled|present)", "XSAVE: enabled", "NX: enabled", "WP: enabled", "SMEP: enabled", "SMAP: enabled", "RDRAND: present", "RDSEED: present"],
            ["stack cookie: RDSEED, counter jitter"]
        },
        {
            "arm64",
            ["FP: enabled", "AdvSIMD: enabled", "WXN: enabled", "PAN: absent", "RNDR: absent"],
            ["stack cookie: counter jitter", "warning: stack cookie from counter jitter only: no hardware random source or device tree seed"]
        },
        {
            "riscv64",
            ["FP: enabled", "C: present", "Zba: present", "V: absent", "SUM off: enabled", "Zkr: absent"],
            ["stack cookie: device tree seed, counter jitter"]
        },
    };

    /// <summary>A guest that is killed cleans up nothing, and its copy of the firmware's variables is gone all the same (#261).</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task AKilledGuestLeavesNoFirmwareVariablesBehind(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Path.Combine(RepositoryLayout.OutDirectory, arch);
        var before = Copies().ToHashSet();
        await using (var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true))
            Assert.True(await qemu.WaitForLineAsync("Hello from C#", Qemu.BootTimeout, cancellation), qemu.OutputSoFar);

        // Guests of other tests have theirs for a moment as they start.
        var left = Copies().Where(file => !before.Contains(file)).ToList();
        for (var i = 0; i < 100 && left.Count != 0; i++)
        {
            await Task.Delay(100, cancellation);
            left.RemoveAll(file => !File.Exists(file));
        }

        Assert.Empty(left);

        IEnumerable<string> Copies() => Directory.EnumerateFiles(directory, "efivars.*");
    }

    [Theory]
    [MemberData(nameof(ExpectedFeatures))]
    public async Task TheTestImageReportsTheMachineAndEndsQemu(string arch, string[] features, string[] cookie)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch);

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} did not finish booting within {Qemu.BootTimeout}.\n{result.Transcript}");
        string[] expected =
        [
            "Hello from C#",
            "firmware: UEFI",
            "boot stack: 16 KiB",
            "kernel address: random",
            "CPU: .+",
            "memory map: [1-9][0-9]* entries",
            "  0x[0-9a-f]{16}-0x[0-9a-f]{16} [0-9]+ (bytes|KiB|MiB|GiB) usable",
            "usable memory: [1-9][0-9]* (KiB|MiB|GiB)",
            "page tables: .+, kernel image [1-9][0-9]* pages, direct map [0-9]+ (MiB|GiB) in [0-9]+ 1 GiB \\+ [0-9]+ 2 MiB \\+ [0-9]+ 4 KiB pages, framebuffer [0-9]+ (KiB|MiB) write-combining",
            "frames: [1-9][0-9]* free of [1-9][0-9]* \\([0-9]+ (KiB|MiB|GiB)\\), 0 bytes reclaimable later",
            "heap: ready, large-object window 4 GiB",
            "frames: [1-9][0-9]* free of [1-9][0-9]* \\([0-9]+ (KiB|MiB|GiB)\\), [0-9]+ (bytes|KiB|MiB|GiB) reclaimable later",
            .. features.Select(feature => "  " + feature),
            .. cookie,
        ];
        foreach (var pattern in expected)
            Assert.True(SerialOutput.HasLine(lines, pattern), $"{arch}: no line matches '{pattern}'.\n{result.Transcript}");
        if (!cookie.Any(line => line.StartsWith("warning:", StringComparison.Ordinal)))
        {
            Assert.False(SerialOutput.HasLine(lines, "warning: stack cookie.*"),
                $"{arch}: warned that the stack cookie is weak.\n{result.Transcript}");
        }

        Assert.True(result.ExitCode == Qemu.SuccessExitCode,
            $"{arch}: expected QEMU exit status {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
