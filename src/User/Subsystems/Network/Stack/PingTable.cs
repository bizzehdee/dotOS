#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    internal enum PingState
    {
        Waiting,
        Answered,
        TimedOut,
        Failed,
    }

    /// <summary>A ping, from when it is sent until whoever asked for it has taken what came of it.</summary>
    internal sealed class Ping : IRequest
    {
        public Ping(ulong number, IpAddress destination, ulong sent, ulong deadline)
        {
            Number = number;
            Destination = destination;
            Sent = sent;
            Deadline = deadline;
        }

        /// <summary>What the echo is known by: so many random bits that nobody else can answer.</summary>
        public ulong Number { get; }

        public IpAddress Destination { get; }

        public ulong Sent { get; }

        public ulong Deadline { get; }

        public PingState State { get; set; }

        public bool IsWaiting => State == PingState.Waiting;

        /// <summary>When <see cref="PingState.Answered"/>: how long it took.</summary>
        public ulong Nanoseconds { get; set; }

        /// <summary>When <see cref="PingState.Failed"/>.</summary>
        public IpFailure Failure { get; set; }
    }

    /// <summary>The echoes that were asked for, of both kinds of IP.</summary>
    internal sealed class PingTable
    {
        public const int NumberBytes = 4;                   // the identifier and sequence number of ICMP

        public const int ContentBytes = 2 * NumberBytes;

        private const int Most = 32;

        private readonly List<Ping> _pings = new List<Ping>();

        /// <summary>Null when there are too many.</summary>
        public Ping? Begin(StackState state, IpAddress destination, ulong timeout)
        {
            if (_pings.Count == Most)
                return null;
            var ping = new Ping(state.Random(), destination, state.Now, state.Now + timeout);
            _pings.Add(ping);
            return ping;
        }

        public void End(Ping ping) => _pings.Remove(ping);

        /// <summary>What the echo of a ping carries: its number, the first four bytes in ICMP's own header.</summary>
        public static void WriteContent(Ping ping, Span<byte> to)
        {
            Be.Write32(to, (uint)(ping.Number >> 32));
            Be.Write32(to.Slice(NumberBytes), (uint)ping.Number);
        }

        public void Answered(StackState state, IpAddress source, ReadOnlySpan<byte> content)
        {
            var ping = content.Length < ContentBytes ? null : Find(source, content);
            if (ping == null)
                return;
            ping.State = PingState.Answered;
            ping.Nanoseconds = state.Now - ping.Sent;
        }

        /// <param name="content">As much of it as was quoted.</param>
        /// <returns>Whether there is such a ping.</returns>
        public bool Failed(IpAddress destination, ReadOnlySpan<byte> content, IpFailure failure)
        {
            var ping = Find(destination, content);
            if (ping == null)
                return false;
            ping.State = PingState.Failed;
            ping.Failure = failure;
            return true;
        }

        public void Tick(ulong now)
        {
            for (var i = 0; i < _pings.Count; i++)
            {
                if (_pings[i].State == PingState.Waiting && now >= _pings[i].Deadline)
                    _pings[i].State = PingState.TimedOut;
            }
        }

        public ulong NextDeadline()
        {
            var next = StackState.Never;
            for (var i = 0; i < _pings.Count; i++)
            {
                if (_pings[i].State == PingState.Waiting && _pings[i].Deadline < next)
                    next = _pings[i].Deadline;
            }

            return next;
        }

        // An error need not quote more than the first four bytes.
        private Ping? Find(IpAddress destination, ReadOnlySpan<byte> content)
        {
            for (var i = 0; i < _pings.Count; i++)
            {
                var ping = _pings[i];
                if (ping.State == PingState.Waiting && ping.Destination == destination && content.Length >= NumberBytes && Be.Read32(content) == (uint)(ping.Number >> 32)
                    && (content.Length < ContentBytes || Be.Read32(content.Slice(NumberBytes)) == (uint)ping.Number))
                    return ping;
            }

            return null;
        }
    }
}
