#nullable enable
using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Interfaces;

namespace DotOS.Drivers.Net.UsbNet
{
    /// <summary>USB network adapters of the standard classes ECM and NCM (#87), each published as an <see cref="INetDevice"/>.</summary>
    [Driver("usb-net", Version = "0.1.0")]
    [MatchUsbClass(2, 6, 0)]
    [MatchUsbClass(2, 0x0D, 0)]
    [MatchUsbClass(2, 0x0D, 0xFE)]
    [Provides(typeof(INetDevice))]
    internal sealed class UsbNetDriver : UsbCardDriver
    {
        private static int Main() => DriverHost.Run(new UsbNetDriver());

        protected override Status Open(DeviceContext device, UsbLink link, out INetCard? card)
        {
            var status = UsbNetCard.Open(link, out var opened);
            card = opened;
            return status;
        }
    }
}
