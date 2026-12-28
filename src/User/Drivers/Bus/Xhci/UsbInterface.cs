#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// One of the things that a device does (#82), in the setting that it starts with. One of the class for communication has the interface
    /// that its data goes through with it (#87): together they are one thing, with one driver.
    /// </summary>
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

        /// <summary>Of an interface for data that moves none in the setting that it starts with: the first that has endpoints. They are of that one.</summary>
        public byte Setting { get; set; }

        /// <summary>What <see cref="Join"/> added.</summary>
        public UsbInterface? Data { get; private set; }

        public List<UsbEndpoint> Endpoints { get; } = new List<UsbEndpoint>();

        /// <summary>Its descriptor and all that belong to it, as the device gave them: only their lengths were checked.</summary>
        public byte[] Descriptors { get; private set; } = new byte[0];

        public void Describe(ReadOnlySpan<byte> more)
        {
            var all = new byte[Descriptors.Length + more.Length];
            Descriptors.AsSpan().CopyTo(all);
            more.CopyTo(all.AsSpan(Descriptors.Length));
            Descriptors = all;
        }

        /// <summary>From now on it has the other's endpoints and descriptors too.</summary>
        public void Join(UsbInterface data)
        {
            Data = data;
            Endpoints.AddRange(data.Endpoints);
            Describe(data.Descriptors);
        }

        /// <summary>This one, or its <see cref="Data"/>; null when neither has the number.</summary>
        public UsbInterface? Part(byte number) => number == Number ? this : Data?.Number == number ? Data : null;
    }
}
