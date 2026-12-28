#nullable enable
using System;
using DotKernel.Crypto;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The last eight bytes of an IPv6 address.</summary>
    internal sealed class InterfaceIdentifier
    {
        private const int InputBytes = 8 + Ethernet.AddressBytes + 1;

        private readonly byte[] _secret;

        /// <param name="secret">This machine's alone, and always the same: whoever has it can tell where the machine has been.</param>
        public InterfaceIdentifier(byte[] secret) => _secret = secret;

        /// <summary>
        /// Always the same in a network, another in each, and nothing in it tells of the card (RFC 7217).
        /// </summary>
        /// <param name="attempt">Goes up when somebody has that address already.</param>
        public ulong Stable(ulong prefix, ulong hardwareAddress, int attempt)
        {
            var input = new byte[InputBytes];
            Be.Write32(input, (uint)(prefix >> 32));
            Be.Write32(input.AsSpan(4), (uint)prefix);
            Ethernet.WriteAddress(input.AsSpan(8), hardwareAddress);
            input[InputBytes - 1] = (byte)attempt;
            var tag = HmacSha256.Tag(_secret, input);
            return ((ulong)Be.Read32(tag) << 32) | Be.Read32(tag.AsSpan(4));
        }

        /// <summary>Whether it has another meaning (RFC 5453): any router, or a well-known service.</summary>
        public static bool IsReserved(ulong identifier) =>
            identifier == 0 || (identifier >= 0x02005EFFFE000000 && identifier <= 0x02005EFFFEFFFFFF) || (identifier >= 0xFDFFFFFFFFFFFF80 && identifier <= 0xFDFFFFFFFFFFFFFF);
    }
}
