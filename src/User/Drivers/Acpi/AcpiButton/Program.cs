#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>Power and sleep buttons, also those that are no devices of the namespace, and lids (#67).</summary>
    [Driver("acpi-button", Version = "0.1.0")]
    [MatchAcpi(PowerButton)]
    [MatchAcpi(SleepButton)]
    [MatchAcpi(Lid)]
    [MatchBus("fixed-power-button")]
    [MatchBus("fixed-sleep-button")]
    [Provides(typeof(IButton))]
    [BootStart]
    [Requires(DriverResources.Firmware)]
    internal sealed class ButtonDriver : WatchedDriver
    {
        private const string PowerButton = "PNP0C0C";
        private const string SleepButton = "PNP0C0E";
        private const string Lid = "PNP0C0D";

        private static int Main() => DriverHost.Run(new ButtonDriver());

        protected override WatchedDevice? Create(DeviceContext device, IAcpiDevice? firmware)
        {
            switch (device.MatchKey)
            {
                case "acpi:" + Lid:
                    return firmware == null ? null : new Button(device.Id, ButtonKind.Lid, firmware);
                case "acpi:" + SleepButton:
                case "bus:fixed-sleep-button":
                    return new Button(device.Id, ButtonKind.Sleep, null);
                default:
                    return new Button(device.Id, ButtonKind.Power, null);
            }
        }
    }
}
