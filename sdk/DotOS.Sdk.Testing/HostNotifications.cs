using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using DotOS.Abi;

namespace DotOS.Ipc
{
    /// <summary>
    /// Notifications on the host (#79), with the kernel's rules: signals gather in a word, a wait takes them all. A capability made with
    /// <see cref="ForSignalling"/> can signal and not wait.
    /// </summary>
    public readonly partial struct Notification
    {
        private const ulong FirstHandle = 0x4000_0000;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private static readonly ConcurrentDictionary<ulong, (Word Word, bool MayWait, ulong Always)> s_all = new();
        private static ulong s_next = FirstHandle;

        public static Notification Create(out Status status)
        {
            status = Status.Ok;
            return Add(new Word(), true, 0);
        }

        public Notification ForSignalling(out Status status) => ForSignalling(0, out status);

        public Notification ForSignalling(ulong always, out Status status)
        {
            var isKnown = s_all.TryGetValue(Handle, out var own);
            status = isKnown ? Status.Ok : Status.InvalidHandle;
            return isKnown ? Add(own.Word, false, always | own.Always) : default;
        }

        public Status Signal(ulong bits)
        {
            if (!s_all.TryGetValue(Handle, out var own))
                return Status.InvalidHandle;
            lock (own.Word)
            {
                own.Word.Bits |= bits | own.Always;
                Monitor.PulseAll(own.Word);
                // As the kernel says it: nobody can wait for them any more.
                return own.Word.Waiters == 0 ? Status.PeerDied : Status.Ok;
            }
        }

        public Status Wait(out ulong bits) => Wait(0, out bits);

        public Status Wait(ulong timeoutNanoseconds, out ulong bits) =>
            Take(timeoutNanoseconds == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds((double)timeoutNanoseconds / NanosecondsPerMillisecond), Status.TimedOut, out bits);

        public Status Poll(out ulong bits) => Take(TimeSpan.Zero, Status.WouldBlock, out bits);

        public Status Close()
        {
            if (!s_all.TryRemove(Handle, out var own))
                return Status.InvalidHandle;
            lock (own.Word)
                own.Word.Waiters -= own.MayWait ? 1 : 0;
            return Status.Ok;
        }

        private static Notification Add(Word word, bool mayWait, ulong always)
        {
            lock (word)
                word.Waiters += mayWait ? 1 : 0;
            var handle = Interlocked.Increment(ref s_next);
            s_all[handle] = (word, mayWait, always);
            return new Notification(handle);
        }

        private Status Take(TimeSpan patience, Status otherwise, out ulong bits)
        {
            bits = 0;
            if (!s_all.TryGetValue(Handle, out var own))
                return Status.InvalidHandle;
            if (!own.MayWait)
                return Status.MissingRights;
            var time = Stopwatch.StartNew();
            lock (own.Word)
            {
                while (own.Word.Bits == 0)
                {
                    var left = patience == Timeout.InfiniteTimeSpan ? patience : patience - time.Elapsed;
                    if (left != Timeout.InfiniteTimeSpan && left <= TimeSpan.Zero)
                        return otherwise;
                    Monitor.Wait(own.Word, left);
                }

                bits = own.Word.Bits;
                own.Word.Bits = 0;
                return Status.Ok;
            }
        }

        private sealed class Word
        {
            public ulong Bits { get; set; }

            public int Waiters { get; set; }
        }
    }
}
