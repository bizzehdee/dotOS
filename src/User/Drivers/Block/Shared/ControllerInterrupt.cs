using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Block
{
    /// <summary>A PCI controller's one interrupt (#70), by MSI-X or MSI.</summary>
    internal static class ControllerInterrupt
    {
        /// <summary>
        /// The controller's MSI, or null where the platform or the controller has none; it is then polled. Its wired line stays off
        /// either way: other devices share it, and would wait for this driver to acknowledge it.
        /// </summary>
        /// <param name="registers">The BAR already mapped, <paramref name="registersBar"/>, which can hold the MSI-X table too.</param>
        public static Irq Open(DeviceContext device, PciConfig config, RegisterBlock registers, int registersBar) =>
            Use(config, device, registers, registersBar, device.MessageInterrupt(out var irq) == Status.Ok ? irq : null);

        /// <summary>The same, arriving as <paramref name="bits"/> of the driver's own <paramref name="notification"/> (#82).</summary>
        public static Irq Open(DeviceContext device, PciConfig config, RegisterBlock registers, int registersBar, Notification notification, ulong bits) =>
            Use(config, device, registers, registersBar, device.MessageInterrupt(notification, bits, out var irq) == Status.Ok ? irq : null);

        private static Irq Use(PciConfig config, DeviceContext device, RegisterBlock registers, int registersBar, Irq irq)
        {
            config.Enable(PciCommand.InterruptDisable);
            if (irq == null)
                return null;
            if (config.TryFindMsiXTable(out var bar, out var offset, out _))
            {
                var table = bar == registersBar ? registers : device.MapBar(config, bar, out var block) == Status.Ok ? block : null;
                if (table != null && offset + 16 <= table.Length && config.EnableMsiX(table, 0, irq.MsiAddress, irq.MsiData) == Status.Ok)
                    return irq;
            }

            if (config.EnableMsi(irq.MsiAddress, irq.MsiData) == Status.Ok)
                return irq;
            irq.Close();
            return null;
        }
    }
}
