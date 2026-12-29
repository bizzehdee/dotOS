#nullable enable
using System;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Both kinds of IP, for the protocols that work the same over either.</summary>
    internal sealed class Ip
    {
        public Ip(Ipv4 v4, Ipv6 v6)
        {
            V4 = v4;
            V6 = v6;
        }

        public Ipv4 V4 { get; }

        public Ipv6 V6 { get; }

        public void Register(byte protocol, ITransport transport)
        {
            V4.Register(protocol, transport);
            V6.Register(protocol, transport);
        }

        /// <summary>The address that this machine has towards another; false when there is no way to it.</summary>
        public bool TryFindSource(IpAddress destination, out IpAddress source) =>
            destination.IsV4 ? V4.TryFindSource(destination, out source) : V6.TryFindSource(destination, out source);

        /// <summary>Sends to one machine, in fragments when it is too long; false when there is no way to it.</summary>
        /// <param name="start">The head of the protocol's own data, with <paramref name="rest"/> behind it.</param>
        public bool Send(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest) =>
            source.IsV4 == destination.IsV4 && (destination.IsV4 ? V4.Send(protocol, source, destination, start, rest) : V6.Send(protocol, source, destination, start, rest));

        /// <summary>
        /// Sends a segment, never in fragments, with only the sum of the pseudo-header where the checksum goes. One that is too long for the way is
        /// dropped, as if on it.
        /// </summary>
        /// <param name="segmentBytes">The card is to cut <paramref name="data"/> into pieces of so much, which <see cref="CanSegment"/> says; 0 when not.</param>
        public bool SendSegment(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data, int checksumOffset, int segmentBytes)
        {
            NetInterface through;
            IpAddress next;
            if (!(destination.IsV4 ? V4.TryFindWay(destination, out through, out next) : V6.TryFindWay(destination, out through, out next)))
                return false;
            var most = destination.IsV4 ? through.Mtu - Ipv4.HeaderBytes : V6.MtuTo(destination, through) - Ipv6.HeaderBytes;
            var length = header.Length + (segmentBytes == 0 ? data.Length : segmentBytes);
            var packet = length > most ? null : segmentBytes == 0 ? V4.Packets.Take() : V4.Packets.TakeLong();
            if (packet == null)
                return true;
            packet.Append(header);
            packet.Append(data);
            packet.LeaveChecksum(checksumOffset, segmentBytes);
            if (destination.IsV4)
                V4.SendWhole(through, next, protocol, source, destination, packet);
            else
                V6.SendWhole(through, next, protocol, source, destination, packet);
            return true;
        }

        /// <summary>Whether the card towards a machine cuts long segments.</summary>
        public bool CanSegment(IpAddress destination) =>
            (V4.LinkTo(destination)?.Offloads & (destination.IsV4 ? NetOffloads.Segment4 : NetOffloads.Segment6)) is not (null or NetOffloads.None);

        /// <summary>The longest packet that is known to get to a machine; 0 when there is no way.</summary>
        public int MtuTo(IpAddress destination) => destination.IsV4 ? V4.MtuTo(destination) : V6.MtuTo(destination);

        /// <summary>What was sent to a machine arrived, so whoever takes packets for it on the cable is there.</summary>
        public void Confirm(StackState state, IpAddress destination)
        {
            if (state.Routes.Find(destination) is not { } route || route.Interface.IsLoopback)
                return;
            (destination.IsV4 ? route.Interface.Neighbours4 : route.Interface.Neighbours6).Confirm(state, route.NextFor(destination));
        }

        /// <summary>Tells the sender of a packet to this machine alone why it was not taken.</summary>
        public void SendError(in Datagram datagram, IpFailure failure)
        {
            if (datagram.Source.IsV4)
                V4.Icmp.SendError(datagram.Packet, failure);
            else
                V6.Icmp.SendError(datagram.Packet, failure);
        }
    }
}
