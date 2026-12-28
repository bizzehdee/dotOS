#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Usb.Xhci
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
        private const int InterfaceBytes = 9;

        private UsbConfiguration(byte value) => Value = value;

        /// <summary>What chooses it.</summary>
        public byte Value { get; }

        public List<UsbInterface> Interfaces { get; } = new List<UsbInterface>();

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
            return found;
        }

        // Null for another setting of an interface, and for one that is there already.
        private UsbInterface? Begin(ReadOnlySpan<byte> descriptor)
        {
            if (descriptor.Length < InterfaceBytes || descriptor[3] != 0 || Interfaces.Count == MaxInterfaces)
                return null;
            foreach (var each in Interfaces)
            {
                if (each.Number == descriptor[2])
                    return null;
            }

            var begun = new UsbInterface(descriptor[2], descriptor[5], descriptor[6], descriptor[7]);
            Interfaces.Add(begun);
            return begun;
        }

        private static void End(UsbInterface? current, ReadOnlySpan<byte> descriptors)
        {
            if (current != null)
                current.Descriptors = descriptors.ToArray();
        }
    }
}
