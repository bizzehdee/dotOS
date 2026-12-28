#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>An address that an interface has, and those that are on its cable by it.</summary>
    internal sealed class InterfaceAddress
    {
        private const int LongestWithBroadcast = 126;       // a /31 or /32 of IPv4 has no address to spare

        public InterfaceAddress(IpAddress address, IpPrefix prefix)
        {
            Address = address;
            Prefix = prefix;
        }

        public IpAddress Address { get; }

        public IpPrefix Prefix { get; }

        public bool HasBroadcast => Address.IsV4 && Prefix.Bits <= LongestWithBroadcast;
    }
}
