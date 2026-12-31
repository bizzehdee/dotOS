#nullable enable
using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>Microchip's USB network chips on the Raspberry Pi 3B and 3B+ (#134), each published as an <see cref="INetDevice"/>.</summary>
    [Driver("microchip-net", Version = "0.1.0")]
    [MatchUsb(Vendor, Lan9500.Product)]
    [MatchUsb(Vendor, Lan7800.Product)]
    [Provides(typeof(INetDevice))]
    internal sealed class MicrochipNetDriver : UsbCardDriver
    {
        private const ushort Vendor = 0x0424;
        private const byte FromDevice = 0x80;
        private const byte GetDescriptor = 6;
        private const uint DeviceType = 1 << 8;
        private const int DescriptorBytes = 18;
        private const int ProductAt = 10;

        private static int Main() => DriverHost.Run(new MicrochipNetDriver());

        protected override Status Open(DeviceContext device, UsbLink link, out INetCard? card)
        {
            card = null;
            var status = link.Read(FromDevice, GetDescriptor, DeviceType, 0, DescriptorBytes, out var said);
            if (status != Status.Ok || said.Length != DescriptorBytes)
                return status == Status.Ok ? Status.DeviceError : status;
            device.TryDescribe(ResourceKind.NetworkAddress, 0, out var address, out _);
            // Nothing secret hangs on it: an address only has to be nobody else's.
            status = MicrochipCard.Open(link, (ushort)(said[ProductAt] | said[ProductAt + 1] << 8), address, Random, out var opened);
            card = opened;
            return status;
        }

        private static ulong Random() => CurrentProcess.RandomNumber(out var value) == Status.Ok ? value : Clock.MonotonicNanoseconds;
    }
}
