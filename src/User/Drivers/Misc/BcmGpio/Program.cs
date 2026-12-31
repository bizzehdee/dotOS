using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.BcmGpio
{
    /// <summary>The pins of the Raspberry Pi's header (#131), published as <see cref="IGpio"/>. In the initrd, since the board has no disk yet (#133).</summary>
    [Driver("bcm-gpio", Version = "0.1.0")]
    [MatchDeviceTree("brcm,bcm2835-gpio")]
    [Provides(typeof(IGpio))]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class BcmGpioDriver : IDriver, IResumableDriver
    {
        private const int SettleMilliseconds = 1;           // 150 cycles of a clock of at least 1 MHz would do

        private static int Main() => DriverHost.Run(new BcmGpioDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            var endpoint = Endpoint.Create(out status);
            if (status != Status.Ok)
                return status;
            var pins = new GpioPins(registers, () => Thread.Sleep(SettleMilliseconds));
            if (Thread.Start(() => IpcServer.Serve(endpoint, new GpioDispatcher(pins))) == null)
                return Status.QuotaExceeded;
            return device.Publish(endpoint);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        public Status Resume() => Status.Ok;
    }
}
