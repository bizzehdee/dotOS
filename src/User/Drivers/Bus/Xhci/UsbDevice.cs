#nullable enable
using System.Collections.Generic;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>A device that has a slot (#81), and where it is: on one of the controller's ports, or behind hubs (#82).</summary>
    internal sealed class UsbDevice
    {
        /// <summary>Hubs in a row (USB 2.0 §4.1.1, xHCI 1.2c §8.9).</summary>
        public const int MostHubs = 5;

        private const uint HubBit = 1 << 26;
        private const uint MostRoutePort = 15;

        /// <param name="hub">Null on one of the controller's ports.</param>
        /// <param name="port">Of the hub or the controller.</param>
        public UsbDevice(uint slot, DmaBuffer context, RootPort root, UsbDevice? hub, uint port, UsbSpeed speed)
        {
            Slot = slot;
            Context = context;
            Root = root;
            Hub = hub;
            Port = port;
            Speed = speed;
            Name = hub == null ? port.ToString() : hub.Name + "." + port;
            if (hub == null)
                return;
            Depth = hub.Depth + 1;
            Route = hub.Route | (port < MostRoutePort ? port : MostRoutePort) << 4 * hub.Depth;
            if (speed is not (UsbSpeed.Low or UsbSpeed.Full))
                return;
            // Whoever talks to a slower device for the controller: the nearest hub that is itself fast.
            Translator = hub.Speed == UsbSpeed.High ? hub : hub.Translator;
            TranslatorPort = hub.Speed == UsbSpeed.High ? port : hub.TranslatorPort;
        }

        /// <summary>0 while the controller does not know it.</summary>
        public uint Slot { get; set; }

        /// <summary>The controller's own, while the slot is enabled.</summary>
        public DmaBuffer Context { get; }

        public RootPort Root { get; }

        public UsbDevice? Hub { get; }

        public uint Port { get; }

        public UsbSpeed Speed { get; }

        /// <summary>For people: the ports on the way to it.</summary>
        public string Name { get; }

        /// <summary>The hubs on the way to it.</summary>
        public int Depth { get; }

        public uint Route { get; }

        public UsbDevice? Translator { get; }

        public uint TranslatorPort { get; }

        /// <summary>By their place in its context; the default one is there from the start.</summary>
        public UsbPipe?[] Pipes { get; } = new UsbPipe?[32];

        /// <summary>The rings of its pipes, which go back with it.</summary>
        public List<DmaBuffer> Rings { get; } = new List<DmaBuffer>();

        public List<UsbSession> Sessions { get; } = new List<UsbSession>();

        /// <summary>What is on its ports, once it is a hub.</summary>
        public List<UsbDevice> Children { get; } = new List<UsbDevice>();

        /// <summary>0 until its driver says that it is a hub.</summary>
        public uint HubPorts { get; set; }

        public uint ThinkTime { get; set; }

        /// <summary>When something was last asked of it.</summary>
        public ulong UsedAt { get; set; }

        /// <summary>Its port is suspended, or about to be or to wake (#234).</summary>
        public bool IsAsleep { get; set; }

        public bool HasSlept { get; set; }

        /// <summary>
        /// The machine slept (#109), and the controller has forgotten the device. Its drivers know nothing of that, and what they ask of it waits until it is
        /// found again on its port.
        /// </summary>
        public bool IsLost { get; set; }

        /// <summary>Its device descriptor, which it has to give again to be the same after a sleep.</summary>
        public byte[] Identity { get; set; } = new byte[0];

        public UsbConfiguration? Configuration { get; set; }

        /// <summary>As the device gave it before the first sleep, in whatever language; null when it was not asked, and empty when it did not say.</summary>
        public byte[]? Serial { get; set; }

        /// <summary>Its slot is being given back, or was.</summary>
        public bool IsGone { get; set; }

        /// <summary>What every command that takes a slot context has in it (xHCI 1.2c §6.2.2).</summary>
        /// <param name="isNew">The controller is to know no more of it than the default pipe yet.</param>
        public void Describe(DmaBuffer input, int at, bool isNew = false)
        {
            var ports = isNew ? 0 : HubPorts;
            var last = UsbPipe.DefaultIndex;
            for (var i = 0; i < Pipes.Length && !isNew; i++)
                last = Pipes[i] == null ? last : i;
            input.Write32(at, Route | (uint)Speed << 20 | (ports != 0 ? HubBit : 0) | (uint)last << 27);
            input.Write32(at + 4, (uint)Root.Number << 16 | ports << 24);
            input.Write32(at + 8, (Translator?.Slot ?? 0) | TranslatorPort << 8 | (Speed == UsbSpeed.High ? ThinkTime : 0) << 16);
        }
    }
}
