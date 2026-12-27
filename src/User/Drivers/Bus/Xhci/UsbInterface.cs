#nullable enable
using System.Collections.Generic;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>One of the things that a device does (#82), in the setting that it starts with.</summary>
    internal sealed class UsbInterface
    {
        public UsbInterface(byte number, byte kind, byte subclass, byte protocol)
        {
            Number = number;
            Class = kind;
            Subclass = subclass;
            Protocol = protocol;
        }

        public byte Number { get; }

        public byte Class { get; }

        public byte Subclass { get; }

        public byte Protocol { get; }

        public List<UsbEndpoint> Endpoints { get; } = new List<UsbEndpoint>();

        /// <summary>Its descriptor and all that belong to it, as the device gave them: only their lengths were checked.</summary>
        public byte[] Descriptors { get; set; } = new byte[0];
    }
}
