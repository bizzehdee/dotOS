#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// What callers began, a ping or the search for a name, until they fetch what came of it or some seconds after they were told. Used with
    /// the stack's lock held.
    /// </summary>
    internal sealed class CallersRequests<T>
        where T : class, IRequest
    {
        private const ulong KeepNanoseconds = 10 * StackState.Second;

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Action<T> _end;
        private ulong _last;

        /// <param name="end">Has the stack forget one.</param>
        public CallersRequests(Action<T> end) => _end = end;

        /// <param name="done">Signalled when it can be fetched; from now on this one's.</param>
        /// <returns>What the caller knows it by.</returns>
        public ulong Add(T request, Notification done)
        {
            var added = new Entry(++_last, IpcServer.CallerBadge, request, done);
            _entries.Add(added);
            return added.Number;
        }

        public int CountOfCaller()
        {
            var badge = IpcServer.CallerBadge;
            var count = 0;
            for (var i = 0; i < _entries.Count; i++)
                count += _entries[i].Badge == badge ? 1 : 0;
            return count;
        }

        /// <summary><see cref="Status.WouldBlock"/> while it is waiting, <see cref="Status.NotFound"/> when the caller has none of that number.</summary>
        public Status TryTake(ulong number, out T? ended)
        {
            ended = null;
            var badge = IpcServer.CallerBadge;
            var index = _entries.FindIndex(each => each.Number == number && each.Badge == badge);
            if (index < 0)
                return Status.NotFound;
            if (_entries[index].Request.IsWaiting)
                return Status.WouldBlock;
            ended = _entries[index].Request;
            RemoveAt(index);
            return Status.Ok;
        }

        /// <summary>Tells those whose request has ended, and forgets what nobody fetched.</summary>
        public void Sweep(ulong now)
        {
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                var each = _entries[i];
                if (each.Request.IsWaiting)
                    continue;
                if (each.KeptUntil == 0)
                {
                    each.KeptUntil = now + KeepNanoseconds;
                    each.Done.Signal(INetwork.SignalBit);
                }
                else if (now >= each.KeptUntil)
                {
                    RemoveAt(i);
                }
            }
        }

        private void RemoveAt(int index)
        {
            _end(_entries[index].Request);
            _entries[index].Done.Close();
            _entries.RemoveAt(index);
        }

        private sealed class Entry
        {
            public Entry(ulong number, ulong badge, T request, Notification done)
            {
                Number = number;
                Badge = badge;
                Request = request;
                Done = done;
            }

            public ulong Number { get; }

            public ulong Badge { get; }

            public T Request { get; }

            public Notification Done { get; }

            /// <summary>0 until its caller was told that it has ended.</summary>
            public ulong KeptUntil { get; set; }
        }
    }
}
