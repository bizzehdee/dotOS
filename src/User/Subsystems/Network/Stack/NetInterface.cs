#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A card, or the loopback interface, with the addresses that it has.</summary>
    internal sealed class NetInterface
    {
        private readonly List<InterfaceAddress> _addresses = new List<InterfaceAddress>();

        /// <param name="hardwareAddress">The first byte in the lowest, as cards have it.</param>
        public NetInterface(ulong number, string name, ulong hardwareAddress, int mtu, ILink link, bool isLoopback, INeighbourQuery arp, INeighbourQuery discovery)
        {
            Number = number;
            Name = name;
            HardwareAddress = hardwareAddress;
            Mtu = mtu;
            Link = link;
            IsLoopback = isLoopback;
            Neighbours4 = new NeighbourCache(this, arp, Ethernet.Ipv4);
            Neighbours6 = new NeighbourCache(this, discovery, Ethernet.Ipv6);
            Mtu6 = mtu;
        }

        /// <summary>Never used twice; the loopback interface has 1.</summary>
        public ulong Number { get; }

        public string Name { get; }

        public ulong HardwareAddress { get; }

        /// <summary>The most bytes in an IP packet.</summary>
        public int Mtu { get; }

        /// <summary>The same for IPv6, which a router can make less.</summary>
        public int Mtu6 { get; set; }

        public ILink Link { get; }

        public bool IsLoopback { get; }

        public bool IsUp { get; set; }

        /// <summary>An address that it is to get if nobody else has it.</summary>
        public IpAddress? Wanted { get; set; }

        /// <summary>Somebody has <see cref="Wanted"/>.</summary>
        public bool IsWantedTaken { get; set; }

        public NeighbourCache Neighbours4 { get; }

        public NeighbourCache Neighbours6 { get; }

        public IReadOnlyList<InterfaceAddress> Addresses => _addresses;

        public bool Has(IpAddress address) => _addresses.Exists(own => own.Address == address && own.State != AddressState.Tentative);

        /// <summary>IPv6: whether it is in a group, also for an address that it only tries.</summary>
        public bool ListensTo(IpAddress group) => group == IpAddress.AllNodes || _addresses.Exists(own => !own.Address.IsV4 && own.Address.SolicitedNode == group);

        /// <summary>Whether it is on the same cable, by an address of this interface.</summary>
        public bool IsNear(IpAddress address) => _addresses.Exists(own => own.Prefix.Contains(address));

        /// <summary>IPv4 only: everybody on the cable.</summary>
        public bool IsBroadcast(IpAddress address) =>
            address == IpAddress.Broadcast4 || (address.IsV4 && _addresses.Exists(own => own.HasBroadcast && own.Prefix.Last == address));

        public bool TryGetV4(out IpAddress address)
        {
            var index = _addresses.FindIndex(own => own.Address.IsV4);
            address = index < 0 ? default : _addresses[index].Address;
            return index >= 0;
        }

        public void Add(InterfaceAddress address) => _addresses.Add(address);

        public void Remove(IpAddress address) => _addresses.RemoveAll(own => own.Address == address);
    }
}
