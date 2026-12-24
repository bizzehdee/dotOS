#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>The firmware's thermal zones and their fans (#67).</summary>
    [Driver("acpi-thermal", Version = "0.1.0")]
    [MatchBus("thermal-zone")]
    [Provides(typeof(IThermalZone))]
    [BootStart]
    [Requires(DriverResources.Firmware)]
    internal sealed class ThermalDriver : WatchedDriver
    {
        private static int Main() => DriverHost.Run(new ThermalDriver());

        protected override WatchedDevice? Create(DeviceContext device, IAcpiDevice? firmware) =>
            firmware == null ? null : new ThermalZone(device.Id, firmware);
    }
}
