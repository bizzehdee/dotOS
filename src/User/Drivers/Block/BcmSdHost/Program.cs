using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.BcmSdHost
{
    /// <summary>The microSD slot of a Raspberry Pi 3 or Zero 2 W (#133); the card in it is published as an <see cref="IBlockDevice"/>.</summary>
    [Driver("bcm-sdhost", Version = "0.1.0")]
    [MatchDeviceTree("brcm,bcm2835-sdhost")]
    [MatchBus("sd-card")]
    [Provides(typeof(IBlockDevice))]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class BcmSdHostDriver : DiskControllerDriver
    {
        private static int Main() => DriverHost.Run(new BcmSdHostDriver());

        protected override string DiskKey => "bus:sd-card";

        protected override Status Open(DeviceContext device, out IDiskController controller, out Irq irq)
        {
            controller = null;
            irq = null;
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            var id = device.Id;
            controller = new SdController(new SdHost(registers, () => Clock.MonotonicNanoseconds, milliseconds => Thread.Sleep((ulong)milliseconds)), new CompletionWait(null), milliseconds => Thread.Sleep((ulong)milliseconds),
                line => Debug.Print("device " + id + ": " + line));
            return Status.Ok;
        }
    }
}
