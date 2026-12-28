#nullable enable
namespace DotKernel.NetworkSubsystem
{
    internal enum AddressState
    {
        Preferred,

        /// <summary>IPv6: used by what uses it already, and by nothing new.</summary>
        Deprecated,

        /// <summary>IPv6: not this machine's until nobody else has answered for it.</summary>
        Tentative,
    }

    /// <summary>An address that an interface has, and those that are on its cable by it.</summary>
    internal sealed class InterfaceAddress
    {
        private const int LongestWithBroadcast = 126;       // a /31 or /32 of IPv4 has no address to spare

        public InterfaceAddress(IpAddress address, IpPrefix prefix, AddressState state = AddressState.Preferred, bool isTemporary = false)
        {
            State = state;
            IsTemporary = isTemporary;
            Address = address;
            Prefix = prefix;
        }

        public IpAddress Address { get; }

        public IpPrefix Prefix { get; }

        public AddressState State { get; set; }

        /// <summary>Another takes its place after a day.</summary>
        public bool IsTemporary { get; }

        public bool HasBroadcast => Address.IsV4 && Prefix.Bits <= LongestWithBroadcast;
    }
}
