#nullable enable
using System;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Ethernet's header: whom a frame is for, who sent it, and what is in it.</summary>
    internal static class Ethernet
    {
        public const int HeaderBytes = 14;
        public const int AddressBytes = 6;
        public const ulong Broadcast = 0xFFFFFFFFFFFF;

        public const ushort Ipv4 = 0x0800;
        public const ushort Arp = 0x0806;
        public const ushort Ipv6 = 0x86DD;

        private const int SourceAt = 6;
        private const int TypeAt = 12;
        private const ulong GroupBit = 1;                   // of the first byte, which is the lowest

        public static bool IsGroup(ulong address) => (address & GroupBit) != 0;

        /// <summary>Whether a card may have it.</summary>
        public static bool IsStation(ulong address) => address != 0 && !IsGroup(address);

        public static ulong ReadAddress(ReadOnlySpan<byte> from)
        {
            ulong address = 0;
            for (var i = 0; i < AddressBytes; i++)
                address |= (ulong)from[i] << (8 * i);
            return address;
        }

        public static void WriteAddress(Span<byte> to, ulong address)
        {
            for (var i = 0; i < AddressBytes; i++)
                to[i] = (byte)(address >> (8 * i));
        }

        /// <summary>Where frames to a group of IPv6 go (RFC 2464 §7): 33:33 and the last four bytes of its address.</summary>
        public static ulong GroupOf(IpAddress group)
        {
            var low = (uint)group.Low;
            return 0x3333 | ((ulong)(low >> 24) << 16) | ((ulong)((low >> 16) & 0xFF) << 24) | ((ulong)((low >> 8) & 0xFF) << 32) | ((ulong)(low & 0xFF) << 40);
        }

        public static ulong DestinationOf(ReadOnlySpan<byte> frame) => ReadAddress(frame);

        public static ulong SourceOf(ReadOnlySpan<byte> frame) => ReadAddress(frame.Slice(SourceAt));

        public static ushort TypeOf(ReadOnlySpan<byte> frame) => Be.Read16(frame.Slice(TypeAt));

        /// <summary>Puts the header in front and sends the frame.</summary>
        public static void Send(NetInterface through, Packet packet, ulong destination, ushort type)
        {
            var header = packet.Prepend(HeaderBytes);
            WriteAddress(header, destination);
            WriteAddress(header.Slice(SourceAt), through.HardwareAddress);
            Be.Write16(header.Slice(TypeAt), type);
            if ((through.Link.Offloads & NetOffloads.SendChecksum) == 0)
                packet.FinishChecksum();
            through.Link.Send(packet);
        }
    }
}
