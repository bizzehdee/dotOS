#nullable enable
using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Net
{
    /// <summary>What the drivers of USB network cards share (#87, #134): the way to the card, whose end is also the end of every wait.</summary>
    internal abstract class UsbCardDriver : NetDriver
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        /// <summary>Brings the card up.</summary>
        protected abstract Status Open(DeviceContext device, UsbLink link, out INetCard? card);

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
            status = Open(device, link!, out card);
            if (status == Status.Ok)
                signal = new LinkSignal(link!);
            else
                link!.Close();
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
