#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Says which groups an interface listens to (MLDv2, RFC 3810): a switch may keep from it what it did not ask for, also the questions for its own
    /// addresses. The groups are those that belong to its addresses.
    /// </summary>
    internal sealed class GroupReports
    {
        public const byte Query = 130;

        private const byte Report = 143;
        private const byte IsListening = 2;                 // kinds of records
        private const byte StopsListening = 3;
        private const byte StartsListening = 4;
        private const byte HopByHop = 0;
        private const int HopByHopBytes = 8;
        private const int HeaderBytes = 8;
        private const int RecordBytes = 20;
        private const int MostGroups = 32;
        private const int QueryBytes = 24;
        private const ulong MostDelay = 10 * StackState.Second;

        private readonly StackState _state;
        private readonly Ipv6 _ip;
        private readonly NetInterface _interface;
        private readonly byte[] _message = new byte[HopByHopBytes + HeaderBytes + (MostGroups * RecordBytes)];

        public GroupReports(StackState state, Ipv6 ip, NetInterface through)
        {
            _state = state;
            _ip = ip;
            _interface = through;
        }

        public ulong NextDeadline { get; private set; } = StackState.Never;

        public void Clear() => NextDeadline = StackState.Never;

        /// <summary>For an address that comes or goes.</summary>
        public void Tell(IpAddress address, bool isComing)
        {
            Write(0, isComing ? StartsListening : StopsListening, address.SolicitedNode);
            Send(1);
        }

        /// <summary>A router wants to know. All groups are named, whichever it asked for.</summary>
        public void Asked(in Datagram datagram)
        {
            if (datagram.Data.Length < QueryBytes || datagram.HopLimit != 1 || !datagram.Source.IsLinkLocal)
                return;
            // Some time in what it gives, so that not everybody answers at once.
            var delay = Math.Min(Be.Read16(datagram.Data.Slice(4)) * StackState.Millisecond, MostDelay);
            NextDeadline = Math.Min(NextDeadline, _state.Now + (_state.Random() % (delay + 1)));
        }

        public void Tick()
        {
            if (_state.Now < NextDeadline)
                return;
            NextDeadline = StackState.Never;
            var told = new List<IpAddress>();
            foreach (var own in _interface.Addresses)
            {
                var group = own.Address.SolicitedNode;
                if (own.Address.IsV4 || told.Contains(group) || told.Count == MostGroups)
                    continue;
                Write(told.Count, IsListening, group);
                told.Add(group);
            }

            if (told.Count != 0)
                Send(told.Count);
        }

        private void Write(int index, byte kind, IpAddress group)
        {
            var record = _message.AsSpan(HopByHopBytes + HeaderBytes + (index * RecordBytes), RecordBytes);
            record.Clear();
            record[0] = kind;
            group.WriteV6(record.Slice(4));
        }

        private void Send(int records)
        {
            if (!SourceChoice.TryChoose(_interface, IpAddress.AllNodes, out var source))
                source = IpAddress.Any6;
            // Routers look at it though it is not for them (RFC 2711).
            var all = _message.AsSpan(0, HopByHopBytes + HeaderBytes + (records * RecordBytes));
            all.Slice(0, HopByHopBytes + HeaderBytes).Clear();
            all[0] = Icmp6.Protocol;
            all[2] = 5;
            all[3] = 2;
            all[6] = 1;
            var report = all.Slice(HopByHopBytes);
            report[0] = Report;
            Be.Write16(report.Slice(6), records);
            var sum = InternetChecksum.OfAddresses(source, IpAddress.GroupRouters, Icmp6.Protocol, report.Length);
            Be.Write16(report.Slice(2), InternetChecksum.Finish(InternetChecksum.Add(sum, report)));
            _ip.SendOnCable(_interface, HopByHop, 1, source, IpAddress.GroupRouters, 0, all);
        }
    }
}
