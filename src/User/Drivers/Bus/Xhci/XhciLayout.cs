#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>Where the controller's registers are, and what it has.</summary>
    internal sealed class XhciLayout
    {
        // Capability registers (§5.3).
        private const ulong LengthAt = 0x00;
        private const ulong Structure1At = 0x04;
        private const ulong Structure2At = 0x08;
        private const ulong Capabilities1At = 0x10;
        private const ulong DoorbellOffsetAt = 0x14;
        private const ulong RuntimeOffsetAt = 0x18;
        private const ulong LeastCapabilityBytes = 0x20;

        private const ulong PageSizeAt = 0x08;                  // after the operational registers' start
        private const uint Gone = uint.MaxValue;
        private const uint SupportedProtocol = 2;
        private const int MaxSlots = 32;                        // each device takes three pages at least, of the 256 that the driver may have
        private const int MaxExtended = 64;

        public ulong Operational { get; private set; }

        public ulong Runtime { get; private set; }

        public ulong Doorbells { get; private set; }

        public int ContextBytes { get; private set; }

        public bool Has64BitAddresses { get; private set; }

        public int Slots { get; private set; }

        public int Scratchpads { get; private set; }

        public List<RootPort> Ports { get; } = new List<RootPort>();

        public static Status Read(RegisterBlock registers, out XhciLayout? layout)
        {
            layout = null;
            if (registers.Length < LeastCapabilityBytes || registers.Read32(LengthAt) == Gone)
                return Status.InvalidArgument;
            var structure1 = registers.Read32(Structure1At);
            var structure2 = registers.Read32(Structure2At);
            var capabilities = registers.Read32(Capabilities1At);
            var slots = (int)(structure1 & 0xFF);
            var ports = structure1 >> 24;
            var found = new XhciLayout
            {
                Operational = registers.Read32(LengthAt) & 0xFF,
                Doorbells = registers.Read32(DoorbellOffsetAt) & ~3u,
                Runtime = registers.Read32(RuntimeOffsetAt) & ~0x1Fu,
                ContextBytes = (capabilities & 1 << 2) != 0 ? 64 : 32,
                Has64BitAddresses = (capabilities & 1) != 0,
                Slots = slots < MaxSlots ? slots : MaxSlots,
                Scratchpads = (int)((structure2 >> 21 & 0x1F) << 5 | structure2 >> 27),
            };
            if (slots == 0 || ports == 0 || found.Operational < LeastCapabilityBytes || found.Operational % 4 != 0 || found.Operational + XhciController.PortsAt + ports * XhciController.PortStride > registers.Length
                || found.Runtime + XhciController.RuntimeBytes > registers.Length || found.Doorbells + (ulong)(slots + 1) * 4 > registers.Length)
                return Status.InvalidArgument;
            if ((registers.Read32(found.Operational + PageSizeAt) & 1) == 0)
                return Status.NotImplemented;
            foreach (var at in Extended(registers))
            {
                var head = registers.Read32(at);
                if ((head & 0xFF) != SupportedProtocol || at + 16 > registers.Length)
                    continue;
                var range = registers.Read32(at + 8);
                var first = range & 0xFF;
                var count = range >> 8 & 0xFF;
                for (var number = first; number != 0 && number < first + count && number <= ports; number++)
                {
                    if (!found.Ports.Exists(port => port.Number == (int)number))
                        found.Ports.Add(new RootPort((int)number, head >> 24 >= 3, registers.Read32(at + 12) & 0x1F));
                }
            }

            layout = found;
            return found.Ports.Count == 0 ? Status.NotImplemented : Status.Ok;
        }

        /// <summary>Where each extended capability is (§7). The list is the controller's, and may lead anywhere.</summary>
        public static List<ulong> Extended(RegisterBlock registers)
        {
            var found = new List<ulong>();
            var at = (ulong)(registers.Read32(Capabilities1At) >> 16) * 4;
            while (at != 0 && at + 8 <= registers.Length && found.Count < MaxExtended)
            {
                found.Add(at);
                var next = (ulong)(registers.Read32(at) >> 8 & 0xFF) * 4;
                if (next == 0)
                    break;
                at += next;
            }

            return found;
        }
    }
}
