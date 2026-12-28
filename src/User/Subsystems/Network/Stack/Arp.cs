#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>ARP (RFC 826) for IPv4 over Ethernet.</summary>
    internal sealed class Arp : INeighbourQuery
    {
        private const int Bytes = 28;
        private const uint EthernetAndIpv4 = 0x00010800;    // kinds of hardware and protocol
        private const ushort AddressLengths = 0x0604;
        private const int OperationAt = 6;
        private const int SenderHardwareAt = 8;
        private const int SenderAt = 14;
        private const int TargetHardwareAt = 18;
        private const int TargetAt = 24;
        private const ushort Request = 1;
        private const ushort Reply = 2;

        private readonly StackState _state;

        public Arp(StackState state) => _state = state;

        public void Receive(NetInterface through, ReadOnlySpan<byte> frame)
        {
            var packet = frame.Slice(Ethernet.HeaderBytes);
            if (packet.Length < Bytes || Be.Read32(packet) != EthernetAndIpv4 || Be.Read16(packet.Slice(4)) != AddressLengths)
                return;
            var hardware = Ethernet.ReadAddress(packet.Slice(SenderHardwareAt));
            var sender = IpAddress.ReadV4(packet.Slice(SenderAt));
            var target = IpAddress.ReadV4(packet.Slice(TargetAt));
            // Whoever names another as the sender than the frame does has nothing good in mind.
            if (!Ethernet.IsStation(hardware) || hardware != Ethernet.SourceOf(frame))
                return;
            var isRequest = Be.Read16(packet.Slice(OperationAt)) == Request;
            // Also when another machine is just about to take the same address.
            if (hardware != through.HardwareAddress && through.Wanted is { } wanted && (sender == wanted || (isRequest && sender.IsUnspecified && target == wanted)))
                through.IsWantedTaken = true;
            var isUsable = !sender.IsUnspecified && !sender.IsMulticast && !through.Has(sender) && through.IsNear(sender) && !through.IsBroadcast(sender);
            switch (Be.Read16(packet.Slice(OperationAt)))
            {
                case Request:
                    var isForUs = through.Has(target);
                    if (isUsable)
                        through.Neighbours4.Heard(_state, sender, hardware, isForUs);
                    if (isForUs)
                        Send(through, Reply, target, hardware, hardware, sender);
                    break;
                case Reply:
                    if (isUsable && Ethernet.DestinationOf(frame) == through.HardwareAddress)
                        through.Neighbours4.Answered(_state, sender, hardware);
                    break;
            }
        }

        public void Ask(NetInterface through, IpAddress address, ulong hardwareAddress)
        {
            if (through.TryGetV4(out var own))
                Send(through, Request, own, hardwareAddress == 0 ? Ethernet.Broadcast : hardwareAddress, 0, address);
        }

        /// <summary>Asks whether anybody has an address that this machine is to get, without saying so.</summary>
        public void Probe(NetInterface through, IpAddress address) => Send(through, Request, IpAddress.Any4, Ethernet.Broadcast, 0, address);

        /// <summary>Tells everybody who has an address now.</summary>
        public void Announce(NetInterface through, IpAddress address) => Send(through, Request, address, Ethernet.Broadcast, 0, address);

        private void Send(NetInterface through, ushort operation, IpAddress sender, ulong destination, ulong targetHardware, IpAddress target)
        {
            var packet = _state.Packets.Take();
            if (packet == null)
                return;
            var arp = packet.Prepend(Bytes);
            Be.Write32(arp, EthernetAndIpv4);
            Be.Write16(arp.Slice(4), AddressLengths);
            Be.Write16(arp.Slice(OperationAt), operation);
            Ethernet.WriteAddress(arp.Slice(SenderHardwareAt), through.HardwareAddress);
            sender.WriteV4(arp.Slice(SenderAt));
            Ethernet.WriteAddress(arp.Slice(TargetHardwareAt), targetHardware);
            target.WriteV4(arp.Slice(TargetAt));
            Ethernet.Send(through, packet, destination, Ethernet.Arp);
        }
    }
}
