#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>The addresses that begin with the same bits.</summary>
    internal readonly struct IpPrefix
    {
        private const int V4Start = 96;                     // where an IPv4 address begins in an IpAddress

        private readonly ulong _highMask;
        private readonly ulong _lowMask;

        /// <param name="bits">Of the 128 of an <see cref="IpAddress"/>.</param>
        public IpPrefix(IpAddress address, int bits)
        {
            Bits = bits;
            _highMask = Mask(bits);
            _lowMask = Mask(bits - 64);
            Address = new IpAddress(address.High & _highMask, address.Low & _lowMask);
        }

        /// <summary>The lowest of them.</summary>
        public IpAddress Address { get; }

        /// <summary>Of the 128 of an <see cref="IpAddress"/>; the more, the closer the match.</summary>
        public int Bits { get; }

        /// <summary>As people write it: of the 32 of an IPv4 address, or of 128.</summary>
        public int Length => Address.IsV4 && Bits >= V4Start ? Bits - V4Start : Bits;

        /// <summary>The highest, which in IPv4 reaches them all.</summary>
        public IpAddress Last => new IpAddress(Address.High | ~_highMask, Address.Low | ~_lowMask);

        /// <param name="length">0 to 32.</param>
        public static IpPrefix OfV4(IpAddress address, int length) => new IpPrefix(address, V4Start + length);

        /// <param name="length">0 to 128.</param>
        public static IpPrefix OfV6(IpAddress address, int length) => new IpPrefix(address, length);

        public bool Contains(IpAddress address) => (address.High & _highMask) == Address.High && (address.Low & _lowMask) == Address.Low;

        private static ulong Mask(int bits) => bits <= 0 ? 0 : bits >= 64 ? ulong.MaxValue : ulong.MaxValue << (64 - bits);
    }
}
