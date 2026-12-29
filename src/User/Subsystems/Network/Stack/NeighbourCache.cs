#nullable enable
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>How a neighbour is asked for its hardware address: ARP in IPv4, neighbour discovery in IPv6.</summary>
    internal interface INeighbourQuery
    {
        /// <param name="hardwareAddress">Whom to ask, to see whether it still has it; 0 to ask everybody.</param>
        void Ask(NetInterface through, IpAddress address, ulong hardwareAddress);
    }

    /// <summary>
    /// The hardware addresses of those on an interface's cable, with the states of RFC 4861 §7.3.2 for IPv4 too. Anybody on the cable can claim
    /// any address. So nobody can replace an entry that works: a claim only has the old one asked whether it is still there.
    /// </summary>
    internal sealed class NeighbourCache
    {
        private const int Most = 256;
        private const int MostWaiting = 3;                  // packets for each neighbour
        private const int MostTries = 3;
        private const ulong RetryNanoseconds = StackState.Second;
        private const ulong ReachableNanoseconds = 30 * StackState.Second;
        private const ulong DelayNanoseconds = 5 * StackState.Second;

        private readonly NetInterface _interface;
        private readonly INeighbourQuery _query;
        private readonly ushort _type;
        private readonly List<Neighbour> _neighbours = new List<Neighbour>();

        /// <param name="type">What frames to these neighbours have in them.</param>
        public NeighbourCache(NetInterface owner, INeighbourQuery query, ushort type)
        {
            _interface = owner;
            _query = query;
            _type = type;
        }

        private enum State
        {
            Incomplete,                                     // asked for, not known
            Reachable,
            Stale,                                          // known, perhaps no longer right
            Delay,                                          // used while stale: asked if nothing confirms it
            Probe,
        }

        public int Count => _neighbours.Count;

        /// <summary>Sends a packet to a neighbour, once its address is known; drops it when nobody answers.</summary>
        public void Send(StackState state, Packet packet, IpAddress address)
        {
            var neighbour = Find(address);
            if (neighbour == null)
            {
                neighbour = Add(state, address);
                BeginAsking(state, neighbour);
            }

            neighbour.LastUsed = state.Now;
            if (neighbour.State == State.Incomplete)
            {
                if (neighbour.Waiting.Count == MostWaiting)
                    state.Packets.Return(neighbour.Waiting.Dequeue());
                neighbour.Waiting.Enqueue(packet);
                return;
            }

            if (neighbour.State == State.Stale || (neighbour.State == State.Reachable && state.Now >= neighbour.Deadline))
            {
                neighbour.State = State.Delay;
                neighbour.Deadline = state.Now + DelayNanoseconds;
            }

            Ethernet.Send(_interface, packet, neighbour.HardwareAddress, _type);
        }

        /// <summary>An answer; one that nobody asked for changes nothing.</summary>
        public void Answered(StackState state, IpAddress address, ulong hardwareAddress)
        {
            var neighbour = Find(address);
            if (neighbour == null)
                return;
            if (neighbour.State != State.Incomplete && neighbour.HardwareAddress != hardwareAddress)
            {
                Doubt(state, neighbour);
                return;
            }

            if (neighbour.State is State.Reachable or State.Stale)
                return;
            neighbour.HardwareAddress = hardwareAddress;
            neighbour.State = State.Reachable;
            neighbour.Deadline = state.Now + ReachableNanoseconds;
            SendWaiting(neighbour);
        }

        /// <summary>
        /// What was sent through a neighbour arrived (RFC 4861 §7.3.1): it need not be asked. On a cable that is full, its answers could be lost.
        /// </summary>
        public void Confirm(StackState state, IpAddress address)
        {
            var neighbour = Find(address);
            if (neighbour == null || neighbour.State == State.Incomplete)
                return;
            neighbour.State = State.Reachable;
            neighbour.Deadline = state.Now + ReachableNanoseconds;
        }

        /// <summary>A neighbour asked for this machine and named itself; <paramref name="isNew"/>: worth an entry when it has none.</summary>
        public void Heard(StackState state, IpAddress address, ulong hardwareAddress, bool isNew)
        {
            var neighbour = Find(address);
            if (neighbour == null)
            {
                if (!isNew)
                    return;
                neighbour = Add(state, address);
                neighbour.HardwareAddress = hardwareAddress;
                neighbour.State = State.Stale;
            }
            else if (neighbour.State == State.Incomplete)
            {
                neighbour.HardwareAddress = hardwareAddress;
                neighbour.State = State.Delay;
                neighbour.Deadline = state.Now + DelayNanoseconds;
                SendWaiting(neighbour);
            }
            else if (neighbour.HardwareAddress != hardwareAddress)
            {
                Doubt(state, neighbour);
            }
        }

        public void Tick(StackState state)
        {
            for (var i = _neighbours.Count - 1; i >= 0; i--)
            {
                var neighbour = _neighbours[i];
                if (!neighbour.IsTimed || state.Now < neighbour.Deadline)
                    continue;
                if (neighbour.State == State.Delay)
                {
                    BeginProbing(state, neighbour);
                }
                else if (neighbour.Tries < MostTries)
                {
                    Ask(state, neighbour);
                }
                else if (neighbour.State == State.Probe)
                {
                    BeginAsking(state, neighbour);          // it is gone; perhaps another has its address
                }
                else
                {
                    neighbour.Drop(state);
                    _neighbours.RemoveAt(i);
                }
            }
        }

        public ulong NextDeadline()
        {
            var next = StackState.Never;
            for (var i = 0; i < _neighbours.Count; i++)
            {
                if (_neighbours[i].IsTimed && _neighbours[i].Deadline < next)
                    next = _neighbours[i].Deadline;
            }

            return next;
        }

        public void Clear(StackState state)
        {
            for (var i = 0; i < _neighbours.Count; i++)
                _neighbours[i].Drop(state);
            _neighbours.Clear();
        }

        private Neighbour? Find(IpAddress address)
        {
            for (var i = 0; i < _neighbours.Count; i++)
            {
                if (_neighbours[i].Address == address)
                    return _neighbours[i];
            }

            return null;
        }

        // In a full table the one that was not used for the longest time makes room: those that only named themselves never were.
        private Neighbour Add(StackState state, IpAddress address)
        {
            if (_neighbours.Count == Most)
            {
                var oldest = 0;
                for (var i = 1; i < _neighbours.Count; i++)
                {
                    if (_neighbours[i].LastUsed < _neighbours[oldest].LastUsed)
                        oldest = i;
                }

                _neighbours[oldest].Drop(state);
                _neighbours.RemoveAt(oldest);
            }

            var neighbour = new Neighbour(address);
            _neighbours.Add(neighbour);
            return neighbour;
        }

        private void Doubt(StackState state, Neighbour neighbour)
        {
            if (neighbour.State != State.Probe)
                BeginProbing(state, neighbour);
        }

        private void BeginProbing(StackState state, Neighbour neighbour)
        {
            neighbour.State = State.Probe;
            neighbour.Tries = 0;
            Ask(state, neighbour);
        }

        private void BeginAsking(StackState state, Neighbour neighbour)
        {
            neighbour.State = State.Incomplete;
            neighbour.HardwareAddress = 0;
            neighbour.Tries = 0;
            Ask(state, neighbour);
        }

        private void Ask(StackState state, Neighbour neighbour)
        {
            neighbour.Tries++;
            neighbour.Deadline = state.Now + RetryNanoseconds;
            _query.Ask(_interface, neighbour.Address, neighbour.HardwareAddress);
        }

        private void SendWaiting(Neighbour neighbour)
        {
            while (neighbour.Waiting.TryDequeue(out var packet))
                Ethernet.Send(_interface, packet, neighbour.HardwareAddress, _type);
        }

        private sealed class Neighbour
        {
            public Neighbour(IpAddress address) => Address = address;

            public IpAddress Address { get; }

            public Queue<Packet> Waiting { get; } = new Queue<Packet>();

            public ulong HardwareAddress { get; set; }

            public State State { get; set; }

            public ulong Deadline { get; set; }

            public int Tries { get; set; }

            public ulong LastUsed { get; set; }

            public bool IsTimed => State is State.Incomplete or State.Delay or State.Probe;

            public void Drop(StackState state)
            {
                while (Waiting.TryDequeue(out var packet))
                    state.Packets.Return(packet);
            }
        }
    }
}
