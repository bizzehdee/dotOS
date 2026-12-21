using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.AcpiPlatform
{
    /// <summary>
    /// The ACPI platform driver (#52, plan D11). Device gives it the platform node with the kernel's copy of the ACPI tables;
    /// it reports a <c>bus:pci-host</c> child per MCFG window (its ECAM window and bus range) and, on x86, the fixed devices
    /// the FADT says exist (ACPI 6.5 section 5.2.9.3, IAPC_BOOT_ARCH): the CMOS RTC unless it says there is none, the
    /// i8042 when it says there is one, and COM1 with the legacy devices. Their ports and lines are the PC's standard ones,
    /// until M10's AML interpreter reads them from the DSDT.
    /// </summary>
    [Driver("acpi-platform", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchBus("platform-acpi")]
    [BootStart]
    internal sealed class AcpiPlatform : IDriver
    {
        private const ulong BusBytes = 1UL << 20;

        private static int Main() => DriverHost.Run(new AcpiPlatform());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Firmware(out var copy);
            var tables = status == Status.Ok ? AcpiTableReader.Open(copy) : null;
            if (tables == null)
            {
                Debug.Print("acpi-platform: no ACPI tables");
                return status == Status.Ok ? Status.InvalidArgument : status;
            }

            foreach (var window in tables.EcamWindows())
            {
                var first = window.BaseAddress + (ulong)window.FirstBus * BusBytes;
                var bytes = (ulong)(window.LastBus - window.FirstBus + 1) * BusBytes;
                Report(device, "bus:pci-host\nacpi:PNP0A08", "a PCI host bridge, segment " + window.Segment, child =>
                    child.Mmio(first, bytes) == Status.Ok & child.BusRange(window.FirstBus, window.LastBus) == Status.Ok);
            }

            if (Platform.Architecture == "x64" && tables.TryBootArchitecture(out var flags))
            {
                if ((flags & AcpiTableReader.NoCmosRtc) == 0)
                    Report(device, "acpi:PNP0B00", "the CMOS RTC", child => child.Ports(0x70, 2) == Status.Ok & child.Irq(8, false, false) == Status.Ok);
                if ((flags & AcpiTableReader.I8042) != 0)
                {
                    Report(device, "acpi:PNP0303", "the i8042", child =>
                        child.Ports(0x60, 1) == Status.Ok & child.Ports(0x64, 1) == Status.Ok
                        & child.Irq(1, false, false) == Status.Ok & child.Irq(12, false, false) == Status.Ok);
                }

                if ((flags & AcpiTableReader.LegacyDevices) != 0)
                    Report(device, "acpi:PNP0501", "COM1", child => child.Ports(0x3F8, 8) == Status.Ok & child.Irq(4, false, false) == Status.Ok);
            }

            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        // A child with its resources; one Device refuses is logged, and the child is reported without it.
        private static void Report(DeviceContext device, string keys, string what, System.Func<ChildBuilder, bool> describe)
        {
            if (device.ReportChild(keys, out var child) != Status.Ok)
            {
                Debug.Print("acpi-platform: could not report " + what);
                return;
            }

            var whole = describe(child);
            child.Commit();
            Debug.Print("acpi-platform: reported " + what + (whole ? string.Empty : ", without a resource Device refused"));
        }
    }
}
