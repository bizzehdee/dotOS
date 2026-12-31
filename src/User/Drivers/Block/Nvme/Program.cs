using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.Block.Nvme
{
    /// <summary>NVMe controllers (#70); each of a controller's namespaces is published as an <see cref="IBlockDevice"/>.</summary>
    [Driver("nvme", Version = "0.1.0")]
    [MatchPciClass(0x01, 0x08, 0x02)]
    [MatchBus("nvme-disk")]
    [Provides(typeof(IBlockDevice))]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class NvmeDriver : DiskControllerDriver
    {
        private const int RegistersBar = 0;

        private static int Main() => DriverHost.Run(new NvmeDriver());

        protected override string DiskKey => "bus:nvme-disk";

        protected override Status Open(DeviceContext device, out IDiskController controller, out Irq irq)
        {
            controller = null;
            irq = null;
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            // Until it is reset it may still have the queues of a driver that was killed, in memory that is somebody else's now (#169).
            config.Disable(PciCommand.BusMaster);
            config.Enable(PciCommand.MemorySpace);
            status = device.MapBar(config, RegistersBar, out var registers);
            if (status != Status.Ok)
                return status;
            irq = ControllerInterrupt.Open(device, config, registers, RegistersBar);
            var wait = new CompletionWait(irq == null ? null : irq.Wait);
            status = NvmeController.Open(registers, bytes => device.AllocateDma(bytes, out var buffer) == Status.Ok ? buffer : null, wait, irq != null, out var opened,
                () => config.Enable(PciCommand.BusMaster), config.CanTurnOff ? isOn => SetPower(config, isOn) : null);
            controller = opened;
            return status;
        }

        private static void SetPower(PciConfig config, bool isOn)
        {
            if (isOn)
            {
                config.TurnOn();
                return;
            }

            // It is given back when the controller was reset.
            config.Disable(PciCommand.BusMaster);
            config.TurnOff();
        }
    }
}
