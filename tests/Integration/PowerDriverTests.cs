using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The drivers for what the firmware's code runs (#67): a battery, an AC adapter, a lid and a thermal zone with a fan. QEMU has none
/// of them, so the test adds a table whose thermal zone gets hot and cool in turn each time its temperature was asked for a few
/// times, and tells the others then. Everything goes on after a driver, and after the ACPI subsystem, was killed.
/// </summary>
public sealed class PowerDriverTests
{
    private const string Button = "PNP0C0D";
    private const int HotTenths = 3800;
    private const int CoolTenths = 3000;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    // Each driver's line for the two states that take turns.
    private static readonly string[] Changes =
    [
        "user acpi-thermal: the thermal zone is critically hot: the machine should be shut down at 106.8 C, fan levels on: 1",
        "user acpi-thermal: the thermal zone is normal at 26.8 C, fan levels on: 0",
        @"user acpi: \\_SB_\.DKFN runs",
        @"user acpi: \\_SB_\.DKFN stands",
        "user acpi-button: the lid is closed",
        "user acpi-button: the lid is open",
        "user acpi-ac: the adapter gives no power",
        "user acpi-ac: the adapter gives power",
        "user acpi-battery: the battery is discharging",
        "user acpi-battery: the battery is charging",
    ];

    // What `power` says in either state.
    private static readonly string[] Shown =
    [
        "acpi-battery\\.0: 80%, 40.0 of 50.0 Wh, (dis)?charging at 12.0 W, 11.4 V, 37 cycles, DotKernel Test",
        "acpi-ac\\.0: (not )?plugged in",
        "acpi-button\\.[01]: lid (open|closed)",
        "acpi-button\\.[01]: power button, pressed [01] times?",
        "acpi-thermal\\.0: (26.8 C|106.8 C, critically hot), fan levels on: [01], limits: critical 96.8 C",
    ];

    [Fact]
    public async Task BatteryAdapterLidAndThermalZoneAreReadAndShown()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        var file = Path.Combine(Path.GetTempPath(), $"dk-ssdt-{Guid.NewGuid():N}.aml");
        await File.WriteAllBytesAsync(file, Firmware(), cancellation);
        try
        {
            await using var qemu = Qemu.StartTestImage("x64", qemuArguments: [.. CapabilityTests.FourCpus, "-acpitable", $"file={file}"], scenario: "shell", interactive: true);
            await See(qemu, "user init: the system is up", 1);
            await SeeAll(qemu, 1);
            foreach (var line in Shown)
                await Ask(qemu, "power", "(dk> )?" + line);

            // A driver that comes back gets its handle again.
            await Ask(qemu, "drv kill acpi-thermal", "user device: acpi-thermal ended unexpectedly; restarting it");
            await See(qemu, "user device: acpi-thermal added node .*", 2);
            await SeeAll(qemu, 1);

            // The shell's test mode restarts Console, then ACPI, once the shell has ended twice. The drivers keep their handles.
            for (var i = 1; i <= 2; i++)
            {
                await Ask(qemu, "exit", "user init: restarted shell");
            }

            await See(qemu, "user init: restarted acpi", 1);
            await See(qemu, "user acpi: reported 0 devices; Device had [1-9][0-9]* already", 1);
            await SeeAll(qemu, 1);
            await Ask(qemu, "power", "(dk> )?" + Shown[0]);
            Assert.Equal(1, qemu.CountLines("user device: acpi-battery added node .*"));
            Assert.False(qemu.HasExited, qemu.OutputSoFar);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // Each change once more than now.
    private static async Task SeeAll(ExternalProcess qemu, int more)
    {
        var before = Changes.Select(qemu.CountLines).ToArray();
        for (var i = 0; i < Changes.Length; i++)
            await See(qemu, Changes[i], before[i] + more);
    }

    private static async Task See(ExternalProcess qemu, string pattern, int count) =>
        Assert.True(await qemu.WaitForLinesAsync(pattern, count, StepTimeout, TestContext.Current.CancellationToken),
            $"not {count} lines of '{pattern}'.\n{qemu.OutputSoFar}");

    // Types a command until a new line matches: log lines share the port and can split one.
    private static async Task Ask(ExternalProcess qemu, string command, string pattern)
    {
        var before = qemu.CountLines(pattern);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await qemu.WriteInputAsync(command + "\r");
            if (await qemu.WaitForLinesAsync(pattern, before + 1, AnswerTimeout, TestContext.Current.CancellationToken))
                return;
        }

        Assert.Fail($"'{command}' never gave '{pattern}'.\n{qemu.OutputSoFar}");
    }

    private static byte[] Firmware()
    {
        byte[] Number(ulong value) => Int(value);
        byte[] Tell(string device) => Op(AmlOp.Notify, N(device), Number(0x80));
        // The state changes at every eighth question, one a second.
        var temperature = Method("_TMP", 0,
            Op(AmlOp.Increment, N("ASKD")),
            If(Op(AmlOp.LogicalEqual, N("ASKD"), Number(8)),
                Store(Zero, N("ASKD")),
                Op(AmlOp.Xor, N(@"\_SB.HOTS"), One, N(@"\_SB.HOTS")),
                Tell(@"\_SB.DKLD"), Tell(@"\_SB.DKAC"), Tell(@"\_SB.DKBA")),
            If(N(@"\_SB.HOTS"), Return(Number(HotTenths))),
            Return(Number(CoolTenths)));
        return Table("SSDT", 2, "DKPOWER",
            Scope(@"\_SB",
                Named("HOTS", Zero),
                Device("DKBA",
                    Named("_HID", Str("PNP0C0A")),
                    Named("_STA", Number(0x1F)),
                    Named("_BIX", Package(Zero, Zero, Number(60_000), Number(50_000), One, Number(11_400), Number(5_000), Number(2_000), Number(37),
                        Zero, Zero, Zero, Zero, Zero, Zero, Zero, Str("Test"), Str("SECRET-SERIAL"), Str("LION"), Str("DotKernel"))),
                    Method("_BST", 0, If(N("HOTS"), Return(Package(One, Number(12_000), Number(40_000), Number(11_400)))),
                        Return(Package(Number(2), Number(12_000), Number(40_000), Number(11_400))))),
                Device("DKAC", Named("_HID", Str("ACPI0003")), Method("_PSR", 0, Return(Op(AmlOp.LogicalNot, N("HOTS"))))),
                Device("DKLD", Named("_HID", Str(Button)), Method("_LID", 0, Return(Op(AmlOp.LogicalNot, N("HOTS"))))),
                Block(AmlOp.PowerResource, N("DKPR"), [0, 0, 0], Named("ISON", Zero), Method("_STA", 0, Return(N("ISON"))),
                    Method("_ON", 0, Store(One, N("ISON"))), Method("_OFF", 0, Store(Zero, N("ISON")))),
                Device("DKFN", Named("_HID", Str("PNP0C0B")), Named("_PR0", Package(N("DKPR"))))),
            Scope(@"\_TZ",
                Block(AmlOp.ThermalZone, N("DKTH"),
                    Named("ASKD", Zero),
                    Named("_TZP", Number(10)),
                    Named("_CRT", Number(3700)),
                    Named("_AC0", Number(3400)),
                    Named("_AL0", Package(N(@"\_SB.DKFN"))),
                    temperature)));
    }
}
