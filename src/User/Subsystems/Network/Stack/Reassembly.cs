#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What the fragments of one packet have in common.</summary>
    internal readonly struct FragmentKey : IEquatable<FragmentKey>
    {
        private readonly NetInterface _interface;
        private readonly IpAddress _source;
        private readonly IpAddress _destination;
        private readonly uint _identification;
        private readonly byte _protocol;

        public FragmentKey(NetInterface through, IpAddress source, IpAddress destination, uint identification, byte protocol)
        {
            _interface = through;
            _source = source;
            _destination = destination;
            _identification = identification;
            _protocol = protocol;
        }

        public bool IsFrom(NetInterface through) => _interface == through;

        public bool IsFrom(in FragmentKey other) => _source == other._source;

        public bool Equals(FragmentKey other) => _interface == other._interface && _identification == other._identification && _protocol == other._protocol
            && _source == other._source && _destination == other._destination;

        public override bool Equals(object? other) => other is FragmentKey key && Equals(key);

        public override int GetHashCode() => (int)_identification;
    }

    /// <summary>
    /// Puts fragments together. A packet of which any two overlap is dropped whole, as only an attack makes those (RFC 5722, here for IPv4
    /// too); a fragment that comes twice is taken once. There are few packets at a time, and fewer from each sender.
    /// </summary>
    internal sealed class Reassembly
    {
        private const int Most = 8;
        private const int MostFromOne = 4;

        private readonly List<PartialPacket> _packets = new List<PartialPacket>();
        private readonly Stack<PartialPacket> _free = new Stack<PartialPacket>();

        public int Count => _packets.Count;

        /// <param name="header">Of the fragment. The packet gets the one of its first.</param>
        /// <returns>The packet when this was all that it lacked, to be given back with <see cref="Remove"/>; else null.</returns>
        public PartialPacket? Add(in FragmentKey key, bool isToMany, ulong now, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data, int offset, bool isLast)
        {
            var packet = Find(key);
            if (packet == null)
            {
                packet = Make(key);
                packet.Begin(key, isToMany, now);
                _packets.Add(packet);
            }

            packet.Add(header, data, offset, isLast);
            return packet.IsWhole ? packet : null;
        }

        public void Remove(PartialPacket packet)
        {
            _packets.Remove(packet);
            _free.Push(packet);
        }

        public void RemoveAll(NetInterface through)
        {
            for (var i = _packets.Count - 1; i >= 0; i--)
            {
                if (_packets[i].Key.IsFrom(through))
                    Remove(_packets[i]);
            }
        }

        /// <summary>One whose time is over, to be removed; null when there is none.</summary>
        public PartialPacket? FindExpired(ulong now) => _packets.Count != 0 && _packets[0].Deadline <= now ? _packets[0] : null;

        public ulong NextDeadline() => _packets.Count == 0 ? StackState.Never : _packets[0].Deadline;

        private PartialPacket? Find(in FragmentKey key)
        {
            for (var i = 0; i < _packets.Count; i++)
            {
                if (_packets[i].Key.Equals(key))
                    return _packets[i];
            }

            return null;
        }

        // The oldest makes room, of the same sender if that one has its share.
        private PartialPacket Make(in FragmentKey key)
        {
            var fromSame = 0;
            PartialPacket? oldestOfSame = null;
            for (var i = _packets.Count - 1; i >= 0; i--)
            {
                if (_packets[i].Key.IsFrom(key))
                {
                    fromSame++;
                    oldestOfSame = _packets[i];
                }
            }

            if (fromSame == MostFromOne)
                Remove(oldestOfSame!);
            else if (_packets.Count == Most)
                Remove(_packets[0]);
            return _free.Count != 0 ? _free.Pop() : new PartialPacket();
        }
    }
}
