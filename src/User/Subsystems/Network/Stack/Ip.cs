#nullable enable
using System;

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

        /// <summary>Sends what fits into one packet, never in fragments.</summary>
        public bool SendWhole(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest) =>
            destination.IsV4 ? V4.SendWhole(protocol, source, destination, start, rest) : V6.Send(protocol, source, destination, start, rest);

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
