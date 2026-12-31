#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// A device's configuration (#82; USB 2.0 §9.6.3). It is the device's word, and untrusted: lengths that do not fit make all of it
    /// worthless, while an endpoint that cannot be is left out, for the interface's driver to miss.
    /// </summary>
    internal sealed class UsbConfiguration
    {
        public const int HeadBytes = 9;
        public const int MaxInterfaces = 16;

        private const byte ConfigurationType = 2;
        private const byte InterfaceType = 4;
        private const byte EndpointType = 5;
        private const byte CompanionType = 0x30;
        private const byte FunctionalType = 0x24;
        private const byte UnionSubtype = 6;
        private const int LeastUnionBytes = 5;
        private const int InterfaceBytes = 9;
        private const byte CommunicationClass = 2;
        private const byte DataClass = 0x0A;
        private const byte MakersOwn = 0xFF;

        private UsbConfiguration(byte value) => Value = value;

        /// <summary>Which of the device's it is, from 0.</summary>
        public int Index { get; set; }

        /// <summary>As the device gave it.</summary>
        public byte[] Descriptors { get; set; } = new byte[0];

        /// <summary>What chooses it.</summary>
        public byte Value { get; }

        public List<UsbInterface> Interfaces { get; } = new List<UsbInterface>();

        /// <summary>
        /// It has nothing for a driver of a standard class: its first interface follows only its maker's rules, or it is a network adapter by
        /// Microsoft's (RNDIS). Such devices often have another configuration for everybody else.
        /// </summary>
        public bool IsMakersOwn => Interfaces.Count == 0 || Interfaces[0]
            is { Class: MakersOwn }
            or { Class: CommunicationClass, Subclass: 2, Protocol: MakersOwn }
            or { Class: 0xE0, Subclass: 1, Protocol: 3 }
            or { Class: 0xEF, Subclass: 4, Protocol: 1 };

        /// <summary>How long it is with everything in it, from its first <see cref="HeadBytes"/>; 0 when they are not a configuration's.</summary>
        public static int TotalBytes(ReadOnlySpan<byte> head)
        {
            if (head.Length < HeadBytes || head[0] < HeadBytes || head[1] != ConfigurationType)
                return 0;
            var total = head[2] | head[3] << 8;
            return total >= head[0] ? total : 0;
        }

        /// <summary>Null when the lengths do not fit, or it has no value that chooses it.</summary>
        public static UsbConfiguration? Read(ReadOnlySpan<byte> all, UsbSpeed speed)
        {
            var total = TotalBytes(all);
            if (total == 0 || total > all.Length || all[5] == 0)
                return null;
            var found = new UsbConfiguration(all[5]);
            UsbInterface? current = null;
            UsbEndpoint? last = null;
            var start = 0;
            var used = 0U;                                      // the endpoints' places in the context
            int at = all[0];
            while (at < total)
            {
                if (total - at < 2 || all[at] < 2 || all[at] > total - at)
                    return null;
                var descriptor = all.Slice(at, all[at]);
                var type = descriptor[1];
                if (type == InterfaceType)
                {
                    End(current, all.Slice(start, at - start));
                    current = found.Begin(descriptor);
                    start = at;
                    last = null;
                }
                else if (type == EndpointType)
                {
                    last = current == null ? null : UsbEndpoint.Read(descriptor, speed);
                    // Two of the same: the first counts.
                    if (last != null && (used & 1U << last.ContextIndex) != 0)
                        last = null;
                    if (last != null)
                    {
                        used |= 1U << last.ContextIndex;
                        current!.Endpoints.Add(last);
                    }
                }
                else if (type == CompanionType && speed >= UsbSpeed.Super)
                {
                    last?.ReadCompanion(descriptor);
                    last = null;
                }

                at += descriptor.Length;
            }

            End(current, all.Slice(start, total - start));
            found.JoinData();
            return found;
        }

        // Null for another setting of an interface, and for one that is there already. Only a data interface can begin without endpoints and get
        // them in another setting (CDC 1.2): of that the first one counts that has any.
        private UsbInterface? Begin(ReadOnlySpan<byte> descriptor)
        {
            if (descriptor.Length < InterfaceBytes)
                return null;
            foreach (var each in Interfaces)
            {
                if (each.Number != descriptor[2])
                    continue;
                if (descriptor[3] == 0 || each.Class != DataClass || descriptor[5] != DataClass || each.Endpoints.Count != 0)
                    return null;
                each.Setting = descriptor[3];
                return each;
            }

            if (descriptor[3] != 0 || Interfaces.Count == MaxInterfaces)
                return null;

            var begun = new UsbInterface(descriptor[2], descriptor[5], descriptor[6], descriptor[7]);
            Interfaces.Add(begun);
            return begun;
        }

        private static void End(UsbInterface? current, ReadOnlySpan<byte> descriptors)
        {
            current?.Describe(descriptors);
        }

        // An interface for communication names those that belong to it (CDC 1.2 §5.2.3.2). The first for data goes to it.
        private void JoinData()
        {
            foreach (var each in Interfaces)
            {
                if (each.Endpoints.Count == 0)
                    each.Setting = 0;
            }

            for (var i = 0; i < Interfaces.Count; i++)
            {
                var data = Interfaces[i].Class == CommunicationClass ? DataOf(Interfaces[i]) : null;
                if (data == null)
                    continue;
                Interfaces[i].Join(data);
                var at = Interfaces.IndexOf(data);
                Interfaces.RemoveAt(at);
                i -= at < i ? 1 : 0;
            }
        }

        private UsbInterface? DataOf(UsbInterface control)
        {
            var all = control.Descriptors;
            for (var at = 0; at < all.Length; at += all[at])
            {
                if (all[at + 1] != FunctionalType || all[at] < LeastUnionBytes || all[at + 2] != UnionSubtype || all[at + 3] != control.Number)
                    continue;
                for (var i = LeastUnionBytes - 1; i < all[at]; i++)
                {
                    foreach (var each in Interfaces)
                    {
                        if (each.Class == DataClass && each.Number == all[at + i])
                            return each;
                    }
                }
            }

            return null;
        }
    }
}
