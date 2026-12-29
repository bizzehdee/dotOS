#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A server that a network named.</summary>
    internal sealed class NamedServer
    {
        public NamedServer(NetInterface through, ServerKind kind, IpAddress address)
        {
            Interface = through;
            Kind = kind;
            Address = address;
        }

        public NetInterface Interface { get; }

        public ServerKind Kind { get; }

        public IpAddress Address { get; }

        /// <summary>When it is not to be asked any more.</summary>
        public ulong Until { get; set; } = StackState.Never;
    }

    /// <summary>
    /// The servers that the networks named (#89): those of IPv4 came with a lease, those of IPv6 from a router (RFC 8106). Anybody on the cable
    /// can name some, as with routers.
    /// </summary>
    internal sealed class NamedServers
    {
        /// <summary>For each kind, interface and way.</summary>
        public const int Most = 3;

        private readonly List<NamedServer> _all = new List<NamedServer>();

        public IReadOnlyList<NamedServer> All => _all;

        /// <summary>Goes up when a server comes or goes.</summary>
        public ulong Changes { get; private set; }

        /// <summary>What a lease says, in place of what the last one did.</summary>
        /// <param name="addresses">Null for none.</param>
        public void SetLeased(StackState state, NetInterface through, ServerKind kind, IpAddress[]? addresses)
        {
            var count = addresses == null ? 0 : addresses.Length;
            var same = 0;
            var others = 0;
            foreach (var server in _all)
            {
                if (server.Interface != through || server.Kind != kind || !server.Address.IsV4)
                    continue;
                if (same < count && server.Address == addresses![same])
                    same++;
                else
                    others++;
            }

            if (same == count && others == 0)
                return;
            _all.RemoveAll(server => server.Interface == through && server.Kind == kind && server.Address.IsV4);
            for (var i = 0; i < count; i++)
                _all.Add(new NamedServer(through, kind, addresses![i]));
            Changed(state);
        }

        /// <summary>A router told of a server for names.</summary>
        /// <param name="until">Now or earlier to take it away.</param>
        public void Heard(StackState state, NetInterface through, IpAddress address, ulong until)
        {
            var known = _all.Find(server => server.Interface == through && server.Kind == ServerKind.Names && server.Address == address);
            if (until <= state.Now)
            {
                if (known != null && _all.Remove(known))
                    Changed(state);
            }
            else if (known != null)
            {
                known.Until = until;
            }
            else if (CountHeard(through) < Most)
            {
                _all.Add(new NamedServer(through, ServerKind.Names, address) { Until = until });
                Changed(state);
            }
        }

        /// <param name="isV4">Those of a lease, or those of routers.</param>
        public void Remove(StackState state, NetInterface through, bool isV4)
        {
            if (_all.RemoveAll(server => server.Interface == through && server.Address.IsV4 == isV4) != 0)
                Changed(state);
        }

        public void Tick(StackState state)
        {
            if (_all.RemoveAll(server => server.Until <= state.Now) != 0)
                Changed(state);
        }

        public ulong NextDeadline()
        {
            var next = StackState.Never;
            foreach (var server in _all)
                next = Math.Min(next, server.Until);
            return next;
        }

        private int CountHeard(NetInterface through)
        {
            var count = 0;
            foreach (var server in _all)
                count += server.Interface == through && !server.Address.IsV4 ? 1 : 0;
            return count;
        }

        private void Changed(StackState state)
        {
            Changes++;
            state.Changes++;
        }
    }
}
