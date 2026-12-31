#nullable enable
using DotOS.Drivers.Usb.Host;

namespace DotOS.Drivers.Usb.Dwc2
{
    internal enum Stage
    {
        Setup,
        Data,
        Status,
    }

    /// <summary>A pipe, and how far its transfer is (#132): the controller keeps nothing of that.</summary>
    internal sealed class Dwc2Pipe : UsbPipe
    {
        public Dwc2Pipe(UsbDevice device, UsbEndpoint? endpoint)
            : base(device.Slot, endpoint)
        {
            Device = device;
        }

        public UsbDevice Device { get; }

        public bool IsInterrupt => Endpoint is { IsInterrupt: true };

        /// <summary>The next packet is a DATA1.</summary>
        public bool IsOdd { get; set; }

        public Stage Stage { get; set; }

        /// <summary>The bytes of its data that are through.</summary>
        public int Done { get; set; }

        /// <summary>In a row.</summary>
        public int Errors { get; set; }

        /// <summary>Of a packet in two halves that the device did not want: in a row.</summary>
        public int Naks { get; set; }

        /// <summary>-1 while it has none.</summary>
        public int Channel { get; set; } = -1;

        /// <summary>What that was given to do.</summary>
        public int Bytes { get; set; }

        public int Packets { get; set; }

        /// <summary>Nothing is asked of the device before then.</summary>
        public ulong DueAt { get; set; }

        /// <summary>A fast device had no room: it is asked whether it has before it is sent anything.</summary>
        public bool NeedsPing { get; set; }

        /// <summary>The hub has the first half, and is to be asked for the result.</summary>
        public bool IsSecondHalf { get; set; }

        /// <summary>The frame of the first half.</summary>
        public uint StartedIn { get; set; }

        /// <summary>For an interrupt endpoint behind a fast hub: it waits for the right part of a frame.</summary>
        public bool WaitsForFrame { get; set; }

        /// <summary>The next is a transfer's beginning.</summary>
        public void Begin(UsbTransfer transfer)
        {
            Stage = transfer.IsRequest ? Stage.Setup : Stage.Data;
            Done = Errors = Naks = 0;
            DueAt = 0;
            IsSecondHalf = NeedsPing = WaitsForFrame = false;
        }
    }
}
