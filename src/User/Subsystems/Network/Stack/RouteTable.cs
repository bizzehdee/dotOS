#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Which way an address is reached.</summary>
    internal sealed class Route
    {
        /// <param name="gateway">Unspecified when the addresses are on the cable themselves.</param>
        public Route(IpPrefix prefix, NetInterface through, IpAddress gateway)
        {
            Prefix = prefix;
            Interface = through;
            Gateway = gateway;
        }

        public IpPrefix Prefix { get; }

        public NetInterface Interface { get; }

        public IpAddress Gateway { get; }

        /// <summary>When it is no longer good.</summary>
        public ulong Until { get; set; } = StackState.Never;

        public IpAddress NextFor(IpAddress destination) => Gateway.IsUnspecified ? destination : Gateway;
    }

    internal sealed class RouteTable
    {
        private const int Most = 128;

        private readonly List<Route> _routes = new List<Route>();

        public IReadOnlyList<Route> All => _routes;

        /// <summary>False when there are too many: routers on the network can announce any number.</summary>
        public bool TryAdd(Route route)
        {
            if (_routes.Count == Most)
                return false;
            _routes.Add(route);
            return true;
        }

        public int RemoveAll(Predicate<Route> which) => _routes.RemoveAll(which);

        public Route? Find(Predicate<Route> which) => _routes.Find(which);

        public int CountOf(NetInterface through)
        {
            var count = 0;
            for (var i = 0; i < _routes.Count; i++)
                count += _routes[i].Interface == through ? 1 : 0;
            return count;
        }

        /// <summary>The first time that one of them ends.</summary>
        public ulong NextDeadline()
        {
            var next = StackState.Never;
            for (var i = 0; i < _routes.Count; i++)
                next = Math.Min(next, _routes[i].Until);
            return next;
        }

        /// <summary>The closest route through an interface that is up, of several the one that was first; null when there is none.</summary>
        public Route? Find(IpAddress destination)
        {
            Route? best = null;
            for (var i = 0; i < _routes.Count; i++)
            {
                var route = _routes[i];
                if (route.Interface.IsUp && route.Prefix.Contains(destination)
                    && (best == null || route.Prefix.Bits > best.Prefix.Bits))
                    best = route;
            }

            return best;
        }
    }
}
