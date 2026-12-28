#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Which of an interface's IPv6 addresses a packet comes from (RFC 6724 §5): one of the same scope, not a deprecated one, of the same kind, a
    /// temporary one, which cannot be followed for long, and the one most like the destination.
    /// </summary>
    internal static class SourceChoice
    {
        private const int NotDeprecated = 1 << 10;
        private const int SameKind = 1 << 9;
        private const int Temporary = 1 << 8;               // above any number of common bits

        public static bool TryChoose(NetInterface through, IpAddress destination, out IpAddress source)
        {
            source = default;
            var best = -1;
            foreach (var own in through.Addresses)
            {
                if (own.Address.IsV4 || own.State == AddressState.Tentative || own.Address.IsLinkLocal != destination.IsLinkLocal)
                    continue;
                var score = (own.State == AddressState.Deprecated ? 0 : NotDeprecated) + (own.Address.IsUniqueLocal == destination.IsUniqueLocal ? SameKind : 0)
                    + (own.IsTemporary ? Temporary : 0) + CommonBits(own.Address, destination);
                if (score <= best)
                    continue;
                best = score;
                source = own.Address;
            }

            return best >= 0;
        }

        // Of the first 64: the rest says nothing of where an address is.
        private static int CommonBits(IpAddress left, IpAddress right)
        {
            var different = left.High ^ right.High;
            var bits = 0;
            while (bits < 64 && (different & (1UL << (63 - bits))) == 0)
                bits++;
            return bits;
        }
    }
}
