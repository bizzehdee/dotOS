#nullable enable
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>One endpoint of a device that is there (#82): its ring, and what is to go through it.</summary>
    internal sealed class UsbPipe
    {
        public const int DefaultIndex = 1;

        /// <param name="endpoint">Null for the default one, which takes the requests.</param>
        public UsbPipe(uint slot, UsbEndpoint? endpoint, ProducerRing ring)
        {
            Slot = slot;
            Endpoint = endpoint;
            Ring = ring;
            PacketBytes = endpoint?.PacketBytes ?? 0;
        }

        /// <summary>0 while the controller does not know the device.</summary>
        public uint Slot { get; set; }

        public UsbEndpoint? Endpoint { get; }

        /// <summary>Its place in the device's context, which is also its doorbell.</summary>
        public int Index => Endpoint?.ContextIndex ?? DefaultIndex;

        public ProducerRing Ring { get; }

        /// <summary>Of the default one, what is known so far.</summary>
        public int PacketBytes { get; set; }

        /// <summary>In the ring, in order.</summary>
        public List<UsbTransfer> Active { get; } = new List<UsbTransfer>();

        /// <summary>Not yet in the ring.</summary>
        public List<UsbTransfer> Waiting { get; } = new List<UsbTransfer>();

        /// <summary>The controller stopped it because of an error, and has to be told to go on.</summary>
        public bool IsHalted { get; set; }

        /// <summary>What every transfer ends with until its driver clears the halt; Ok when it works.</summary>
        public Status Refusal { get; set; }

        /// <summary>It is to be stopped and emptied before anything more goes into the ring.</summary>
        public bool IsRecovering { get; set; }

        /// <summary>Then the device is told to start afresh too.</summary>
        public bool IsClearing { get; set; }

        /// <summary>It has a new driver: it is cleared only when it turns out to be halted.</summary>
        public bool IsRestarting { get; set; }

        /// <summary>It may have more to do, or a halt to come, than is known.</summary>
        public bool WasUsed { get; set; }

        /// <summary>The device sleeps (#234): what is asked for waits.</summary>
        public bool IsAsleep { get; set; }

        /// <summary>The device is being set up again after the machine slept (#109): only what the bus itself asks for goes ahead.</summary>
        public bool IsForBus { get; set; }

        /// <summary>The device is gone.</summary>
        public bool IsGone { get; set; }
    }
}
