#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Whom an app has written to from a socket (#90): nobody else can reach it. The one it did not write to for the longest time is forgotten first.</summary>
    internal sealed class UdpPeers
    {
        private const int Most = 32;

        private readonly List<Peer> _peers = new List<Peer>();     // the latest last

        public void Add(IpAddress address, ushort port)
        {
            var index = Find(address, port);
            if (index < 0 && _peers.Count == Most)
                index = 0;
            if (index >= 0)
                _peers.RemoveAt(index);
            _peers.Add(new Peer { Address = address, Port = port });
        }

        public bool Has(IpAddress address, ushort port) => Find(address, port) >= 0;

        private int Find(IpAddress address, ushort port)
        {
            for (var i = 0; i < _peers.Count; i++)
            {
                if (_peers[i].Port == port && _peers[i].Address == address)
                    return i;
            }

            return -1;
        }

        private struct Peer
        {
            public IpAddress Address;
            public ushort Port;
        }
    }
}
