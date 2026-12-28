#nullable enable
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

        public void RemoveAll(NetInterface through) => _routes.RemoveAll(route => route.Interface == through);

        public void RemoveV4(NetInterface through) => _routes.RemoveAll(route => route.Interface == through && route.Prefix.Address.IsV4);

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
