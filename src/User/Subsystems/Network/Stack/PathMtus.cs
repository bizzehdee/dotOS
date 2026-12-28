#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>How long packets to some machines may be, as routers on the way said (RFC 8201). Forgotten after ten minutes, as the way may change.</summary>
    internal sealed class PathMtus
    {
        private const int Most = 64;
        private const ulong LifeNanoseconds = 600 * StackState.Second;

        private readonly List<Path> _paths = new List<Path>();

        public int Find(IpAddress destination, int ofInterface, ulong now)
        {
            var index = _paths.FindIndex(path => path.Destination == destination);
            return index < 0 || now >= _paths[index].Until ? ofInterface : Math.Min(ofInterface, _paths[index].Mtu);
        }

        /// <summary>Only makes it shorter, and never shorter than every way has to allow.</summary>
        public void Learn(IpAddress destination, int mtu, int current, ulong now)
        {
            if (mtu < Ipv6.LeastMtu)
                mtu = Ipv6.LeastMtu;
            if (mtu >= current)
                return;
            _paths.RemoveAll(path => path.Destination == destination || now >= path.Until);
            if (_paths.Count == Most)
                _paths.RemoveAt(0);
            _paths.Add(new Path(destination, mtu, now + LifeNanoseconds));
        }

        private sealed class Path
        {
            public Path(IpAddress destination, int mtu, ulong until)
            {
                Destination = destination;
                Mtu = mtu;
                Until = until;
            }

            public IpAddress Destination { get; }

            public int Mtu { get; }

            public ulong Until { get; }
        }
    }
}
