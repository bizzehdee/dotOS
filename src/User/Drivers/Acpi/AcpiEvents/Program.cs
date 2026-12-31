#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Acpi
{
    /// <summary>
    /// Holds the interrupts of the firmware's event devices (#69), so that the ACPI subsystem, which runs the firmware's code, holds none that
    /// this code named. What an event means the firmware's method says, and Device tells the driver concerned.
    /// </summary>
    [Driver("acpi-events", Version = "0.1.0")]
    [MatchAcpi("ACPI0013")]
    [Requires(DriverResources.Irq | DriverResources.Firmware)]
    internal sealed class EventsDriver : IDriver, IResumableDriver
    {
        // Far more than the driver has threads for.
        private const byte MostInterrupts = 32;

        private static int Main() => DriverHost.Run(new EventsDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.FirmwareObjects(out var firmware);
            if (status != Status.Ok)
                return status;
            var handled = 0;
            for (byte i = 0; i < MostInterrupts; i++)
            {
                // One that Device refused leaves a gap.
                if (device.LineInterrupt(i, out var irq) != Status.Ok)
                    continue;
                device.TryDescribe(ResourceKind.Irq, i, out var number, out _);
                var name = "interrupt " + number.ToString() + " of device " + device.Id.ToString();
                var line = new EventLine(name, i, firmware, irq, () => Clock.MonotonicNanoseconds);
                if (Thread.Start(line.Run) == null)
                {
                    irq.Close();
                    Debug.Print("no thread for " + name);
                    continue;
                }

                handled++;
            }

            Debug.Print("handles " + handled.ToString() + " interrupts of device " + device.Id.ToString());
            return handled == 0 ? Status.NotFound : Status.Ok;
        }

        // Each thread ends by itself: its interrupt is marked removed first.
        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        // The ACPI subsystem turns the events off and on again.
        public Status Resume() => Status.Ok;
    }
}
