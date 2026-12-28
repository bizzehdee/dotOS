#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What arrived at a port and was not fetched. There is room for so much; the rest is dropped, as UDP may.</summary>
    internal sealed class UdpInbox : IUdpReceiver
    {
        private const int MostBytes = 256 * 1024;
        private const int LeastArray = 64;                  // few sizes, as each takes 256 KiB of the heap for good

        private readonly Queue<UdpMessage> _messages = new Queue<UdpMessage>();
        private readonly Action _arrived;
        private int _bytes;

        /// <param name="arrived">Something came. It may not call the stack.</param>
        public UdpInbox(Action arrived) => _arrived = arrived;

        /// <summary>The next one; null when there is none.</summary>
        public UdpMessage? Next => _messages.Count == 0 ? null : _messages.Peek();

        public void Receive(in Datagram datagram, ushort sourcePort, ReadOnlySpan<byte> data)
        {
            var size = LeastArray;
            while (size < data.Length)
                size *= 2;
            if (_bytes + size > MostBytes)
                return;
            var bytes = new byte[size];
            data.CopyTo(bytes);
            _messages.Enqueue(new UdpMessage(datagram.Source, sourcePort, bytes, data.Length));
            _bytes += size;
            _arrived();
        }

        public void RemoveNext() => _bytes -= _messages.Dequeue().Size;
    }

    internal sealed class UdpMessage
    {
        private readonly byte[] _bytes;
        private readonly int _length;

        public UdpMessage(IpAddress source, ushort port, byte[] bytes, int length)
        {
            Source = source;
            Port = port;
            _bytes = bytes;
            _length = length;
        }

        public IpAddress Source { get; }

        public ushort Port { get; }

        public ReadOnlySpan<byte> Data => _bytes.AsSpan(0, _length);

        /// <summary>What it takes of the room.</summary>
        public int Size => _bytes.Length;
    }
}
