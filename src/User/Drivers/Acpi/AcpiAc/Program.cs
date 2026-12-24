#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>The AC adapters that the firmware describes (#67).</summary>
    [Driver("acpi-ac", Version = "0.1.0")]
    [MatchAcpi("ACPI0003")]
    [Provides(typeof(IAcAdapter))]
    [BootStart]
    [Requires(DriverResources.Firmware)]
    internal sealed class AcDriver : WatchedDriver
    {
        private static int Main() => DriverHost.Run(new AcDriver());

        protected override WatchedDevice? Create(DeviceContext device, IAcpiDevice? firmware) =>
            firmware == null ? null : new AcAdapter(device.Id, firmware);
    }
}
