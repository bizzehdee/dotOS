#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>The batteries that the firmware describes (#67).</summary>
    [Driver("acpi-battery", Version = "0.1.0")]
    [MatchAcpi("PNP0C0A")]
    [Provides(typeof(IBattery))]
    [BootStart]
    [Requires(DriverResources.Firmware)]
    internal sealed class BatteryDriver : WatchedDriver
    {
        private static int Main() => DriverHost.Run(new BatteryDriver());

        protected override WatchedDevice? Create(DeviceContext device, IAcpiDevice? firmware) =>
            firmware == null ? null : new Battery(device.Id, firmware);
    }
}
