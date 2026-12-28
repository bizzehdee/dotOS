#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What the machine sends to itself. It waits here, as it cannot be received while the sender is still at work.</summary>
    internal sealed class LoopbackLink : ILink
    {
        private const int Most = 256;

        private readonly PacketPool _packets;
        private readonly Queue<Packet> _waiting = new Queue<Packet>();

        public LoopbackLink(PacketPool packets) => _packets = packets;

        public bool IsEmpty => _waiting.Count == 0;

        public void Send(Packet packet)
        {
            if (_waiting.Count == Most)
                _packets.Return(packet);
            else
                _waiting.Enqueue(packet);
        }

        public bool TryTake(out Packet? packet) => _waiting.TryDequeue(out packet);
    }
}
