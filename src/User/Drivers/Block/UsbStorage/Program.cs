using DotKernel.Abi;
using DotKernel.Drivers.Usb;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block.UsbStorage
{
    /// <summary>USB sticks, disks and card readers (#84); each medium is published as an <see cref="IBlockDevice"/>.</summary>
    [Driver("usb-storage", Version = "0.1.0")]
    [MatchUsbClass(8, 6, 0x50)]
    [MatchBus("usb-disk")]
    [Provides(typeof(IBlockDevice))]
    internal sealed class UsbStorageDriver : DiskControllerDriver
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private static int Main() => DriverHost.Run(new UsbStorageDriver());

        protected override string DiskKey => "bus:usb-disk";

        protected override Status Open(DeviceContext device, out IDiskController controller, out Irq irq)
        {
            controller = null;
            irq = null;
            UsbLink link = null;
            var status = device.UsbInterface(out var usb);
            if (status == Status.Ok)
                status = UsbLink.Open(usb, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond, out link);
            if (status != Status.Ok)
                return status;
            var id = device.Id;
            status = UsbDiskController.Open(link, line => Debug.Print("device " + id + ": " + line), DiskLimits.RequestMilliseconds, out var opened);
            controller = opened;
            if (status != Status.Ok)
                link.Close();
            return status;
        }
    }
}
