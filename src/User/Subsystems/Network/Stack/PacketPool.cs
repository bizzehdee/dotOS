#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The packets there may be at once, so that nobody on the network can have the memory used up.</summary>
    internal sealed class PacketPool
    {
        private const int Most = 512;
        private const int MostLong = 8;

        private readonly Stack<Packet> _free = new Stack<Packet>();
        private readonly Stack<Packet> _freeLong = new Stack<Packet>();
        private int _made;
        private int _madeLong;

        /// <summary>Those that were taken and not given back.</summary>
        public int InUse => _made - _free.Count + _madeLong - _freeLong.Count;

        /// <summary>An empty one, or null when all are in use: then what was to be sent is dropped, as any network may.</summary>
        public Packet? Take() => Take(_free, ref _made, Most, isLong: false);

        /// <summary>One for a segment that the card cuts.</summary>
        public Packet? TakeLong() => Take(_freeLong, ref _madeLong, MostLong, isLong: true);

        public void Return(Packet packet) => (packet.IsLong ? _freeLong : _free).Push(packet);

        private static Packet? Take(Stack<Packet> free, ref int made, int most, bool isLong)
        {
            if (!free.TryPop(out var packet))
            {
                if (made == most)
                    return null;
                packet = new Packet(isLong);
                made++;
            }

            packet!.Clear();
            return packet;
        }
    }
}
