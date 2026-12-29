#nullable enable
using System;
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Gets an interface its IPv4 address from a server (RFC 2131 §4.4), and keeps it. Anybody on the cable can play the server; only
    /// what encrypts and checks whom it talks to is safe from that.
    /// </summary>
    internal sealed class DhcpClient : IUdpReceiver
    {
        private const ushort ServerPort = 67;
        private const ushort ClientPort = 68;
        private const ulong Second = StackState.Second;
        private const ulong FirstWait = 4 * Second;
        private const ulong LongestWait = 64 * Second;
        private const ulong Jitter = 2 * Second;            // each wait is up to a second longer or shorter
        private const ulong LeastWaitToRenew = 60 * Second;
        private const ulong PauseAfterDecline = 10 * Second;
        private const int MostRequests = 4;
        private const int Probes = 2;
        private const ulong ProbeWait = Second / 2;

        private readonly NetworkStack _stack;
        private readonly StackState _state;
        private readonly Udp _udp;
        private readonly Arp _arp;
        private readonly NetInterface _interface;
        private readonly byte[] _message = new byte[DhcpMessage.Bytes];
        private Step _step;
        private uint _transaction;
        private int _tries;
        private ulong _wait;
        private ulong _asked;                               // when the request was first sent: the lease counts from then
        private DhcpOffer _offer;
        private ulong _renewAt;
        private ulong _rebindAt;
        private ulong _endsAt;

        public DhcpClient(NetworkStack stack, StackState state, Udp udp, Arp arp, NetInterface through)
        {
            _stack = stack;
            _state = state;
            _udp = udp;
            _arp = arp;
            _interface = through;
            udp.Take(through, ClientPort, this);
        }

        private enum Step
        {
            Off,
            Selecting,                                      // asked who has an address
            Requesting,                                     // asked for the one that was offered
            Checking,                                       // it is this machine's, if nobody else uses it
            Paused,
            Bound,
            Renewing,                                       // asked the server
            Rebinding,                                      // asked every server
        }

        public ulong NextDeadline { get; private set; } = StackState.Never;

        public bool IsFor(NetInterface through) => _interface == through;

        public void Start()
        {
            _step = Step.Selecting;
            _tries = 0;
            NewTransaction();
            SendDiscover();
        }

        /// <summary>There is no cable, or no card.</summary>
        public void Stop()
        {
            Go(Step.Off, StackState.Never);
            _interface.Wanted = null;
            _stack.ClearAddress4(_interface);
        }

        /// <summary>Tells the server that the address is not used any more, and stops.</summary>
        public void Release()
        {
            if (_step is Step.Bound or Step.Renewing or Step.Rebinding)
            {
                NewTransaction();
                Write(DhcpKind.Release, _offer.Address, IpAddress.Any4, _offer.Server);
                _udp.Send(_offer.Address, ClientPort, _offer.Server, ServerPort, _message);
            }

            Stop();
        }

        public void Tick()
        {
            if (_state.Now < NextDeadline)
                return;
            switch (_step)
            {
                case Step.Selecting:
                    SendDiscover();
                    break;
                case Step.Requesting when _tries < MostRequests:
                    SendRequest();
                    break;
                case Step.Requesting:
                case Step.Paused:
                    Start();
                    break;
                case Step.Checking:
                    Check();
                    break;
                case Step.Bound:
                case Step.Renewing:
                case Step.Rebinding:
                    Extend();
                    break;
            }
        }

        public void Receive(in Datagram datagram, ushort sourcePort, ReadOnlySpan<byte> data)
        {
            if (sourcePort != ServerPort)
                return;
            var kind = DhcpMessage.Read(data, _transaction, _interface.HardwareAddress, out var offer);
            if (_step == Step.Selecting)
            {
                if (kind != DhcpKind.Offer || !offer.IsUsable)
                    return;
                _offer = offer;
                _step = Step.Requesting;
                _tries = 0;
                _asked = _state.Now;
                SendRequest();
                return;
            }

            var isExtending = _step is Step.Renewing or Step.Rebinding;
            // The server that was asked, or any if all were.
            if ((_step != Step.Requesting && !isExtending) || (_step != Step.Rebinding && offer.Server != _offer.Server))
                return;
            if (kind == DhcpKind.Nak)
            {
                if (isExtending)
                    _stack.ClearAddress4(_interface);
                Start();
            }
            else if (kind == DhcpKind.Ack && offer.IsUsable && offer.Address == _offer.Address)
            {
                var isSame = offer.PrefixLength == _offer.PrefixLength && offer.UsableGateway == _offer.UsableGateway;
                _offer = offer;
                if (!isExtending)
                {
                    _interface.IsWantedTaken = false;
                    _interface.Wanted = offer.Address;
                    _tries = 0;
                    _step = Step.Checking;
                    Check();
                }
                else if (isSame)
                {
                    Keep();
                }
                else
                {
                    Use();
                }
            }
        }

        private void Go(Step step, ulong deadline)
        {
            _step = step;
            NextDeadline = deadline;
        }

        private void NewTransaction() => _transaction = (uint)_state.Random();

        private void Write(DhcpKind kind, IpAddress own, IpAddress requested, IpAddress server) =>
            DhcpMessage.Write(_message, kind, _transaction, _interface.HardwareAddress, own, requested, server);

        private void SendToEverybody(IpAddress source) => _udp.SendToEverybody(_interface, source, ClientPort, ServerPort, _message);

        // RFC 2131 §4.1.
        private void WaitLonger()
        {
            _wait = _tries++ == 0 ? FirstWait : Math.Min(_wait * 2, LongestWait);
            NextDeadline = _state.Now + _wait - (Jitter / 2) + (_state.Random() % Jitter);
        }

        private void SendDiscover()
        {
            Write(DhcpKind.Discover, IpAddress.Any4, IpAddress.Any4, IpAddress.Any4);
            SendToEverybody(IpAddress.Any4);
            WaitLonger();
        }

        private void SendRequest()
        {
            Write(DhcpKind.Request, IpAddress.Any4, _offer.Address, _offer.Server);
            SendToEverybody(IpAddress.Any4);
            WaitLonger();
        }

        private void Check()
        {
            if (_interface.IsWantedTaken)
            {
                _interface.Wanted = null;
                Write(DhcpKind.Decline, IpAddress.Any4, _offer.Address, _offer.Server);
                SendToEverybody(IpAddress.Any4);
                Go(Step.Paused, _state.Now + PauseAfterDecline);
            }
            else if (_tries++ < Probes)
            {
                _arp.Probe(_interface, _offer.Address);
                NextDeadline = _state.Now + ProbeWait;
            }
            else
            {
                _interface.Wanted = null;
                Use();
                _arp.Announce(_interface, _offer.Address);
            }
        }

        private void Use()
        {
            if (_stack.SetAddress4(_interface, _offer.Address, _offer.PrefixLength, _offer.UsableGateway))
                Keep();
            else
                Go(Step.Paused, _state.Now + LongestWait);
        }

        // The address is in use: until when, and what servers came with it.
        private void Keep()
        {
            _state.Servers.SetLeased(_state, _interface, ServerKind.Names, _offer.NameServers);
            _state.Servers.SetLeased(_state, _interface, ServerKind.Time, _offer.TimeServers);
            if (_offer.LeaseSeconds == DhcpOffer.Forever)
            {
                _endsAt = _rebindAt = _renewAt = StackState.Never;
            }
            else
            {
                ulong lease = _offer.LeaseSeconds;
                ulong renewal = _offer.RenewalSeconds;
                ulong rebinding = _offer.RebindingSeconds;
                if (renewal == 0 || renewal >= rebinding || rebinding >= lease)
                {
                    renewal = lease / 2;
                    rebinding = lease * 7 / 8;
                }

                _endsAt = _asked + (lease * Second);
                _rebindAt = _asked + (rebinding * Second);
                // Machines that were turned on together are not all to ask together.
                _renewAt = _asked + (renewal * Second) - (_state.Random() % ((renewal * Second / 16) + 1));
            }

            Go(Step.Bound, _renewAt);
        }

        private void Extend()
        {
            var now = _state.Now;
            if (now >= _endsAt)
            {
                _stack.ClearAddress4(_interface);
                Start();
                return;
            }

            NewTransaction();                               // so that an answer belongs to this question, and the lease counts from now
            _asked = now;
            Write(DhcpKind.Request, _offer.Address, IpAddress.Any4, IpAddress.Any4);
            var isLate = now >= _rebindAt;
            if (isLate)
                SendToEverybody(_offer.Address);
            else
                _udp.Send(_offer.Address, ClientPort, _offer.Server, ServerPort, _message);
            var end = isLate ? _endsAt : _rebindAt;
            var wait = (end - now) / 2;
            Go(isLate ? Step.Rebinding : Step.Renewing, wait < LeastWaitToRenew ? Math.Min(end, now + LeastWaitToRenew) : now + wait);
        }
    }
}
