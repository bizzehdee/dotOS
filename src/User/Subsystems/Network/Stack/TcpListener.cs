#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A port where connections come in, and those that nobody took yet.</summary>
    internal sealed class TcpListener
    {
        private const int MostWaiting = 32;

        private readonly Queue<TcpConnection> _waiting = new Queue<TcpConnection>();
        private readonly Action _arrived;
        private readonly Func<IpAddress, bool>? _isWelcome;

        /// <param name="address">One of this machine's; unspecified for all.</param>
        /// <param name="arrived">A connection came. It may not call the stack.</param>
        /// <param name="isWelcome">Whether somebody at an address may connect; null for everybody.</param>
        public TcpListener(IpAddress address, ushort port, Action arrived, Func<IpAddress, bool>? isWelcome)
        {
            _isWelcome = isWelcome;
            Address = address;
            Port = port;
            _arrived = arrived;
        }

        public IpAddress Address { get; }

        public ushort Port { get; }

        /// <param name="from">For whom it is not there it is as if nobody listened.</param>
        public bool Takes(IpAddress address, ushort port, IpAddress from) =>
            Port == port && (Address.IsUnspecified || Address == address) && (_isWelcome == null || _isWelcome(from));

        /// <summary>One that is open now; false when there are too many.</summary>
        public bool TryAdd(TcpConnection connection)
        {
            if (_waiting.Count == MostWaiting)
                return false;
            _waiting.Enqueue(connection);
            _arrived();
            return true;
        }

        /// <summary>Null when there is none.</summary>
        public TcpConnection? Take() => _waiting.Count == 0 ? null : _waiting.Dequeue();
    }
}
