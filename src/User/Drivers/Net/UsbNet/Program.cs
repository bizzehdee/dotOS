#nullable enable
using DotKernel.Abi;
using DotKernel.Drivers.Usb;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>USB network adapters of the standard classes ECM and NCM (#87), each published as an <see cref="INetDevice"/>.</summary>
    [Driver("usb-net", Version = "0.1.0")]
    [MatchUsbClass(2, 6, 0)]
    [MatchUsbClass(2, 0x0D, 0)]
    [MatchUsbClass(2, 0x0D, 0xFE)]
    [Provides(typeof(INetDevice))]
    internal sealed class UsbNetDriver : NetDriver
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private static int Main() => DriverHost.Run(new UsbNetDriver());

        protected override Status Open(DeviceContext device, out INetCard? card, out INetSignal? signal)
        {
            card = null;
            signal = null;
            UsbLink? link = null;
            var status = device.UsbInterface(out var usb);
            if (status == Status.Ok)
                status = UsbLink.Open(usb, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond, out link);
            if (status != Status.Ok)
                return status;
            status = UsbNetCard.Open(link!, out var opened);
            if (status == Status.Ok)
            {
                card = opened;
                signal = new LinkSignal(link!);
            }
            else
            {
                link!.Close();
            }

            return status;
        }

        private sealed class LinkSignal : INetSignal
        {
            private readonly UsbLink _link;

            public LinkSignal(UsbLink link) => _link = link;

            public bool HasInterrupt => true;

            public bool Wait(int milliseconds) => _link.Wait(milliseconds) == Status.Ok;

            public void Wake() => _link.Nudge();

            public void Cancel() => _link.Cancel();

            public void Close() => _link.Close();
        }
    }
}
