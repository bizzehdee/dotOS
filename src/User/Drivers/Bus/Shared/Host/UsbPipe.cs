#nullable enable
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>One endpoint of a device that is there (#82): what is to go through it, and what its controller's code adds.</summary>
    internal abstract class UsbPipe
    {
        public const int DefaultIndex = 1;

        /// <param name="endpoint">Null for the default one, which takes the requests.</param>
        protected UsbPipe(uint slot, UsbEndpoint? endpoint)
        {
            Slot = slot;
            Endpoint = endpoint;
            PacketBytes = endpoint?.PacketBytes ?? 0;
        }

        /// <summary>0 while the controller does not know the device.</summary>
        public uint Slot { get; set; }

        public UsbEndpoint? Endpoint { get; }

        /// <summary>Its place among the device's pipes.</summary>
        public int Index => Endpoint?.Index ?? DefaultIndex;

        /// <summary>Of the default one, what is known so far.</summary>
        public int PacketBytes { get; set; }

        /// <summary>The controller's, in order.</summary>
        public List<UsbTransfer> Active { get; } = new List<UsbTransfer>();

        /// <summary>Not yet the controller's.</summary>
        public List<UsbTransfer> Waiting { get; } = new List<UsbTransfer>();

        /// <summary>The controller stopped it because of an error, and has to be told to go on.</summary>
        public bool IsHalted { get; set; }

        /// <summary>What every transfer ends with until its driver clears the halt; Ok when it works.</summary>
        public Status Refusal { get; set; }

        /// <summary>It is to be stopped and emptied before the controller gets anything more.</summary>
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
