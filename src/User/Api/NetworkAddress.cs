using System;
using DotKernel.Interfaces;

namespace DotKernel.Api
{
    /// <summary>An IP address of either kind (#90).</summary>
    public readonly struct NetworkAddress : IEquatable<NetworkAddress>
    {
        /// <param name="high">The first eight bytes, the first the highest; an address of IPv4 is as IPv6 maps it, ::ffff:a.b.c.d.</param>
        public NetworkAddress(ulong high, ulong low)
        {
            High = high;
            Low = low;
        }

        public ulong High { get; }

        public ulong Low { get; }

        public bool IsV4 => AddressText.IsV4(High, Low);

        /// <summary>Such as 192.0.2.1 or 2001:db8::1.</summary>
        public static bool TryParse(string text, out NetworkAddress address)
        {
            var isAddress = AddressText.TryRead(text, out var high, out var low);
            address = new NetworkAddress(high, low);
            return isAddress;
        }

        /// <summary>4 bytes for IPv4, 16 for IPv6.</summary>
        internal byte[] ToBytes()
        {
            var bytes = new byte[IsV4 ? 4 : 16];
            for (var i = 0; i < bytes.Length; i++)
            {
                var fromEnd = bytes.Length - 1 - i;
                bytes[i] = (byte)(fromEnd < 8 ? Low >> (8 * fromEnd) : High >> (8 * (fromEnd - 8)));
            }

            return bytes;
        }

        public override string ToString() => AddressText.Write(High, Low);

        public bool Equals(NetworkAddress other) => High == other.High && Low == other.Low;

        public override bool Equals(object other) => other is NetworkAddress address && Equals(address);

        public override int GetHashCode() => (High ^ Low).GetHashCode();
    }
}
