#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The checksum of RFC 1071 that IPv4, ICMP, UDP and TCP share.</summary>
    internal static class InternetChecksum
    {
        /// <summary>Adds to a sum; everything but the last part has to have an even length.</summary>
        public static ulong Add(ulong sum, ReadOnlySpan<byte> bytes)
        {
            var at = 0;
            for (; at + 4 <= bytes.Length; at += 4)
                sum += Be.Read32(bytes.Slice(at, 4));
            if (at + 2 <= bytes.Length)
            {
                sum += Be.Read16(bytes.Slice(at, 2));
                at += 2;
            }

            return at < bytes.Length ? sum + ((ulong)bytes[at] << 8) : sum;
        }

        /// <summary>What TCP and UDP put in front of theirs, so that a packet at the wrong address is noticed.</summary>
        public static ulong OfAddresses(IpAddress source, IpAddress destination, byte protocol, int length) =>
            (source.IsV4 ? (ulong)source.V4 + destination.V4 : Sum(source) + Sum(destination)) + protocol + (uint)length;

        /// <summary>What goes in the checksum's place; 0 when the sum had a right one in it.</summary>
        public static ushort Finish(ulong sum)
        {
            while (sum >> 16 != 0)
                sum = (sum & 0xFFFF) + (sum >> 16);
            return (ushort)~sum;
        }

        private static ulong Sum(IpAddress address) => (address.High >> 32) + (uint)address.High + (address.Low >> 32) + (uint)address.Low;

        public static ushort Of(ReadOnlySpan<byte> bytes) => Finish(Add(0, bytes));
    }
}
