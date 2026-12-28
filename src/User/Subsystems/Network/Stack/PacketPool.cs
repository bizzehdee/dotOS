#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The packets there may be at once, so that nobody on the network can have the memory used up.</summary>
    internal sealed class PacketPool
    {
        private const int Most = 512;

        private readonly Stack<Packet> _free = new Stack<Packet>();
        private int _made;

        /// <summary>Those that were taken and not given back.</summary>
        public int InUse => _made - _free.Count;

        /// <summary>An empty one, or null when all are in use: then what was to be sent is dropped, as any network may.</summary>
        public Packet? Take()
        {
            if (_free.Count == 0 && _made == Most)
                return null;
            Packet packet;
            if (_free.Count != 0)
            {
                packet = _free.Pop();
            }
            else
            {
                packet = new Packet();
                _made++;
            }

            packet.Clear();
            return packet;
        }

        public void Return(Packet packet) => _free.Push(packet);
    }
}
