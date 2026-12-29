#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What the protocols share. The stack has no threads and no clock of its own: whoever calls it says what time it is.</summary>
    internal sealed class StackState
    {
        public const ulong Never = ulong.MaxValue;
        public const ulong Millisecond = 1_000_000;
        public const ulong Second = 1000 * Millisecond;

        private readonly Func<ulong> _random;

        /// <param name="random">Numbers that nobody can foresee: they keep strangers from guessing what belongs to a conversation.</param>
        public StackState(Func<ulong> random, PacketPool packets, NetInterface loopback)
        {
            _random = random;
            Packets = packets;
            Loopback = loopback;
        }

        /// <summary>Nanoseconds since the system started.</summary>
        public ulong Now { get; set; }

        /// <summary>Goes up whenever an interface, an address, a route or a server comes or goes.</summary>
        public ulong Changes { get; set; }

        public PacketPool Packets { get; }

        public RouteTable Routes { get; } = new RouteTable();

        public List<NetInterface> Interfaces { get; } = new List<NetInterface>();

        public NamedServers Servers { get; } = new NamedServers();

        public PingTable Pings { get; } = new PingTable();

        /// <summary>Where what the machine sends to itself goes.</summary>
        public NetInterface Loopback { get; }

        public ulong Random() => _random();

        public bool IsOwn(IpAddress address) => Interfaces.Exists(one => one.Has(address));
    }
}
