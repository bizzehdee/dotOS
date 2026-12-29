#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>An app at the Network subsystem, and what it may do there (#91). With the lock around the stack held.</summary>
    internal sealed class NetworkApp
    {
        private readonly NetworkStack _stack;

        public NetworkApp(NetworkStack stack) => _stack = stack;

        public AppAccess Access { get; set; }

        /// <summary>As <see cref="ListenPorts"/> has them.</summary>
        public byte[] Ports { get; set; } = new byte[0];

        public bool MayTalkTo(IpAddress address) => (Access & Reach.Of(address, _stack)) != 0;

        public bool MayListen(byte protocol, ushort port) => (Access & AppAccess.Listen) != 0 && ListenPorts.Has(Ports, protocol, port);
    }
}
