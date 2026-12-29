#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Gives an interface its IPv6 addresses and routes (RFC 4862): one for the cable, and in each network that a router tells of one that stays and
    /// one for a day (RFC 8981), from which connections go out. Each is used only once nobody else answered for it. Anybody on the cable
    /// can play the router, so what they can bring about has limits.
    /// </summary>
    internal sealed class Ipv6Configuration
    {
        private const ulong Second = StackState.Second;
        private const ulong Hour = 3600 * Second;
        private const ulong ProbeWait = Second;
        private const ulong SolicitationWait = 4 * Second;
        private const int MostSolicitations = 3;
        private const int MostAttempts = 3;
        private const int MostNetworks = 8;
        private const int MostRoutes = 16;
        private const int PrefixLength = 64;
        private const ulong LinkLocalPrefix = 0xFE80000000000000;
        private const uint Forever = uint.MaxValue;
        private const ulong TemporaryValid = 48 * Hour;
        private const ulong TemporaryPreferred = 24 * Hour;
        private const ulong MostDesync = TemporaryPreferred / 10 * 4;
        private const ulong RenewAhead = 5 * Second;
        private const ulong LeastValid = 2 * Hour;          // no stranger can take an address away sooner

        private const int SolicitationBytes = 16;
        private const int LifetimeAt = 6;
        private const int OptionsAt = 16;
        private const byte SourceLink = 1;
        private const byte PrefixOption = 3;
        private const byte MtuOption = 5;
        private const byte ServersOption = 25;              // RFC 8106 §5.1
        private const int ServersAt = 6;
        private const int PrefixValueBytes = 30;
        private const byte IsOnLink = 0x80;
        private const byte IsAutonomous = 0x40;

        private readonly StackState _state;
        private readonly Ipv6 _ip;
        private readonly NeighbourDiscovery _discovery;
        private readonly InterfaceIdentifier _identifier;
        private readonly List<Own> _own = new List<Own>();
        private int _solicitations;
        private ulong _solicitsAt = StackState.Never;

        public Ipv6Configuration(StackState state, Ipv6 ip, NeighbourDiscovery discovery, InterfaceIdentifier identifier, NetInterface through)
        {
            _state = state;
            _ip = ip;
            _discovery = discovery;
            _identifier = identifier;
            Interface = through;
            Groups = new GroupReports(state, ip, through);
        }

        public NetInterface Interface { get; }

        public GroupReports Groups { get; }

        public void Start()
        {
            _solicitations = 0;
            // Machines that were turned on together are not all to ask together.
            Add(LinkLocalPrefix, isTemporary: false, StackState.Never, StackState.Never, 0, _state.Random() % Second);
        }

        /// <summary>There is no cable, or no card: the next may lead elsewhere.</summary>
        public void Stop()
        {
            foreach (var own in _own)
                Interface.Remove(own.Address.Address);
            _own.Clear();
            _solicitsAt = StackState.Never;
            _state.Routes.RemoveAll(route => route.Interface == Interface && !route.Prefix.Address.IsV4);
            _state.Servers.Remove(_state, Interface, isV4: false);
            _state.Changes++;
            Interface.Mtu6 = Interface.Mtu;
            Groups.Clear();
        }

        public bool IsTrying(IpAddress address) => _own.Exists(own => own.Address.Address == address && own.Address.State == AddressState.Tentative);

        /// <summary>Somebody has an address that is being tried: another is, up to three times.</summary>
        public void IsTaken(IpAddress address)
        {
            var own = _own.Find(each => each.Address.Address == address)!;
            Remove(own);
            if (own.Attempt + 1 < MostAttempts)
                Add(own.Prefix, own.IsTemporary, own.PreferredUntil, own.ValidUntil, own.Attempt + 1, 0);
        }

        public ulong NextDeadline()
        {
            var next = Math.Min(_solicitsAt, Groups.NextDeadline);
            foreach (var own in _own)
                next = Math.Min(next, own.NextDeadline());
            return next;
        }

        public void Tick()
        {
            Groups.Tick();
            for (var i = _own.Count - 1; i >= 0; i--)
                Tick(_own[i]);
            if (_state.Now >= _solicitsAt)
                Solicit();
        }

        /// <summary>What a router says. Its hop limit and times are not taken, as they could only do harm.</summary>
        public void Receive(in Datagram datagram)
        {
            var message = datagram.Data;
            if (message.Length < OptionsAt || !AreOptionsGood(message.Slice(OptionsAt), datagram.HardwareSource))
                return;
            _solicitsAt = StackState.Never;
            SetRoute(new IpPrefix(IpAddress.Any6, 0), datagram.Source, Be.Read16(message.Slice(LifetimeAt)));
            var options = new NeighbourOptions(message.Slice(OptionsAt));
            while (options.TryNext(out var kind, out var value))
            {
                if (kind == SourceLink)
                    Interface.Neighbours6.Heard(_state, datagram.Source, datagram.HardwareSource, isNew: true);
                else if (kind == MtuOption)
                    TakeMtu(Be.Read32(value.Slice(2)));
                else if (kind == PrefixOption && value.Length == PrefixValueBytes)
                    TakePrefix(value);
                else if (kind == ServersOption)
                    TakeServers(value);
            }
        }

        private static bool AreOptionsGood(ReadOnlySpan<byte> all, ulong hardwareSource)
        {
            var options = new NeighbourOptions(all);
            while (options.TryNext(out var kind, out var value))
            {
                if (kind == SourceLink && Ethernet.ReadAddress(value) != hardwareSource)
                    return false;
            }

            return options.IsWellFormed;
        }

        private static ulong Later(ulong now, uint seconds) => seconds == Forever ? StackState.Never : now + (seconds * Second);

        private void TakeMtu(uint mtu)
        {
            if (mtu >= Ipv6.LeastMtu && mtu <= (uint)Interface.Mtu)
                Interface.Mtu6 = (int)mtu;
        }

        private void TakeServers(ReadOnlySpan<byte> value)
        {
            var until = Later(_state.Now, Be.Read32(value.Slice(2)));
            for (var at = ServersAt; at + IpAddress.V6Bytes <= value.Length; at += IpAddress.V6Bytes)
            {
                var server = IpAddress.ReadV6(value.Slice(at));
                if (server.CanBeAnother && !server.IsV4)
                    _state.Servers.Heard(_state, Interface, server, until);
            }
        }

        private void TakePrefix(ReadOnlySpan<byte> value)
        {
            var length = value[0];
            var valid = Be.Read32(value.Slice(2));
            var preferred = Be.Read32(value.Slice(6));
            var address = IpAddress.ReadV6(value.Slice(14));
            // Only what is given out to machines: no groups, nothing of the cable's or the machine's own.
            if (length > 128 || address.IsMulticast || address.IsLinkLocal || address.High == 0)
                return;
            if ((value[1] & IsOnLink) != 0 && length != 0)
                SetRoute(IpPrefix.OfV6(address, length), IpAddress.Any6, valid);
            if ((value[1] & IsAutonomous) != 0 && length == PrefixLength && preferred <= valid)
                TakeNetwork(address.High, Later(_state.Now, preferred), Later(_state.Now, valid));
        }

        // Until `seconds` from now; 0 takes it away.
        private void SetRoute(IpPrefix prefix, IpAddress gateway, uint seconds)
        {
            var known = _state.Routes.Find(route => route.Interface == Interface && route.Gateway == gateway && route.Prefix.Address == prefix.Address && route.Prefix.Bits == prefix.Bits && !route.Prefix.Address.IsV4);
            if (seconds == 0)
            {
                if (known != null)
                {
                    _state.Routes.RemoveAll(route => route == known);
                    _state.Changes++;
                }

                return;
            }

            if (known != null)
                known.Until = Later(_state.Now, seconds);
            else if (_state.Routes.CountOf(Interface) < MostRoutes
                && _state.Routes.TryAdd(new Route(prefix, Interface, gateway) { Until = Later(_state.Now, seconds) }))
                _state.Changes++;
        }

        private void TakeNetwork(ulong prefix, ulong preferredUntil, ulong validUntil)
        {
            var isKnown = false;
            foreach (var own in _own)
            {
                if (own.Prefix != prefix)
                    continue;
                isKnown = true;
                // RFC 4862 §5.5.3 (e): one that says it is over by now need not be right.
                if (validUntil > own.ValidUntil || validUntil > _state.Now + LeastValid)
                    own.ValidUntil = validUntil;
                else if (own.ValidUntil > _state.Now + LeastValid)
                    own.ValidUntil = _state.Now + LeastValid;
                own.PreferredUntil = Math.Min(preferredUntil, own.ValidUntil);
                own.Limit();
            }

            if (isKnown)
            {
                EnsureTemporary(prefix, preferredUntil, validUntil);
                return;
            }

            var networks = 0;
            foreach (var own in _own)
                networks += own.IsTemporary ? 0 : 1;
            if (validUntil <= _state.Now || networks > MostNetworks)
                return;
            Add(prefix, isTemporary: false, preferredUntil, validUntil, 0, 0);
            EnsureTemporary(prefix, preferredUntil, validUntil);
        }

        // One that will do for a while yet.
        private void EnsureTemporary(ulong prefix, ulong preferredUntil, ulong validUntil)
        {
            if (preferredUntil <= _state.Now + RenewAhead || _own.Exists(own => own.IsTemporary && own.Prefix == prefix && own.PreferredUntil > _state.Now + RenewAhead))
                return;
            Add(prefix, isTemporary: true, preferredUntil, validUntil, 0, 0);
        }

        private void Add(ulong prefix, bool isTemporary, ulong preferredUntil, ulong validUntil, int attempt, ulong delay)
        {
            ulong identifier;
            var stableAttempt = attempt;
            do
                identifier = isTemporary ? _state.Random() : _identifier.Stable(prefix, Interface.HardwareAddress, stableAttempt++);
            while (InterfaceIdentifier.IsReserved(identifier) || _own.Exists(each => each.Prefix == prefix && each.Address.Address.Low == identifier));

            var address = new IpAddress(prefix, identifier);
            var own = new Own(new InterfaceAddress(address, IpPrefix.OfV6(address, PrefixLength), AddressState.Tentative, isTemporary), prefix, attempt)
            {
                PreferredUntil = preferredUntil,
                ValidUntil = validUntil,
                StepAt = _state.Now + delay,
            };
            if (isTemporary)
            {
                own.MostPreferred = _state.Now + TemporaryPreferred - (_state.Random() % MostDesync);
                own.MostValid = _state.Now + TemporaryValid;
                own.Limit();
            }

            _own.Add(own);
            Interface.Add(own.Address);
            if (delay == 0)
                Tick(own);
        }

        private void Remove(Own own)
        {
            _own.Remove(own);
            Interface.Remove(own.Address.Address);
            Groups.Tell(own.Address.Address, isComing: false);
            _state.Changes++;
        }

        private void Tick(Own own)
        {
            var now = _state.Now;
            if (now >= own.ValidUntil)
            {
                Remove(own);
                return;
            }

            if (own.Address.State == AddressState.Tentative && now >= own.StepAt)
            {
                Groups.Tell(own.Address.Address, isComing: true);     // twice, as one can be lost
                if (!own.IsProbed)
                {
                    own.IsProbed = true;
                    own.StepAt = now + ProbeWait;
                    _discovery.Probe(Interface, own.Address.Address);
                }
                else
                {
                    own.Address.State = AddressState.Preferred;
                    _state.Changes++;
                    if (own.Prefix == LinkLocalPrefix)
                        BeginUsingCable();
                }
            }

            if (own.IsTemporary && !own.IsReplaced && own.Address.State == AddressState.Preferred && now + RenewAhead >= own.PreferredUntil)
            {
                own.IsReplaced = true;
                // The next lasts as long as the network's own address.
                if (_own.Find(each => !each.IsTemporary && each.Prefix == own.Prefix) is { } stable)
                    EnsureTemporary(own.Prefix, stable.PreferredUntil, stable.ValidUntil);
            }

            if (own.Address.State != AddressState.Tentative)
                own.Address.State = now >= own.PreferredUntil ? AddressState.Deprecated : AddressState.Preferred;
        }

        private void BeginUsingCable()
        {
            SetRoute(IpPrefix.OfV6(new IpAddress(LinkLocalPrefix, 0), PrefixLength), IpAddress.Any6, Forever);
            _solicitsAt = _state.Now;
        }

        private void Solicit()
        {
            _solicitsAt = ++_solicitations < MostSolicitations ? _state.Now + SolicitationWait : StackState.Never;
            if (!SourceChoice.TryChoose(Interface, IpAddress.AllRouters, out var source))
                return;
            var message = new byte[SolicitationBytes];
            message[0] = NeighbourDiscovery.RouterSolicitation;
            message[8] = SourceLink;
            message[9] = 1;
            Ethernet.WriteAddress(message.AsSpan(10), Interface.HardwareAddress);
            NeighbourDiscovery.Send(_ip, Interface, source, IpAddress.AllRouters, 0, message);
        }

        private sealed class Own
        {
            public Own(InterfaceAddress address, ulong prefix, int attempt)
            {
                Address = address;
                Prefix = prefix;
                Attempt = attempt;
            }

            public InterfaceAddress Address { get; }

            public ulong Prefix { get; }

            public bool IsTemporary => Address.IsTemporary;

            public int Attempt { get; }

            public bool IsProbed { get; set; }

            /// <summary>Whether a temporary address had its successor made.</summary>
            public bool IsReplaced { get; set; }

            /// <summary>When to go on while it is tried.</summary>
            public ulong StepAt { get; set; }

            public ulong PreferredUntil { get; set; }

            public ulong ValidUntil { get; set; }

            public ulong MostPreferred { get; set; } = StackState.Never;

            public ulong MostValid { get; set; } = StackState.Never;

            public void Limit()
            {
                PreferredUntil = Math.Min(PreferredUntil, MostPreferred);
                ValidUntil = Math.Min(ValidUntil, MostValid);
            }

            public ulong NextDeadline()
            {
                if (Address.State == AddressState.Tentative)
                    return Math.Min(StepAt, ValidUntil);
                if (Address.State == AddressState.Deprecated || PreferredUntil == StackState.Never)
                    return ValidUntil;
                return IsTemporary && !IsReplaced ? PreferredUntil - Math.Min(PreferredUntil, RenewAhead) : Math.Min(PreferredUntil, ValidUntil);
            }
        }
    }
}
