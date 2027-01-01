using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// Waits for everything that is awaited (#251): one thread at one notification, of which each <see cref="SignalSource"/> has a bit. The thread is started for the first one, and
    /// ends when there was none for a while.
    /// </summary>
    internal static class SignalHub
    {
        // The low half is for what services signal by themselves.
        private const int FirstShared = 32;
        private const int FirstAlone = 48;
        private const int LastBit = 63;
        private const ulong ServiceBits = (1UL << FirstShared) - 1;
        private const ulong LookAgain = 1;
        private const ulong IdleNanoseconds = 5_000_000_000;

        private static readonly List<SignalSource> s_sources = new List<SignalSource>();
        private static Lock s_lock = new Lock();
        private static Notification s_signal;
        private static bool s_isRunning;

        /// <summary>A new one, which its owner closes; null with <see cref="Status.QuotaExceeded"/> when there are too many, or there can be no thread.</summary>
        /// <param name="isAlone">Nobody else has its bit. Otherwise it may be raised for another one, which is only good for who tries again then.</param>
        public static SignalSource Add(bool isAlone, out Status status)
        {
            s_lock.Enter();
            status = Status.Ok;
            if (!s_signal.IsValid)
                s_signal = Notification.Create(out status);
            var bit = FreeBit(isAlone);
            if (status == Status.Ok && bit < 0)
                status = Status.QuotaExceeded;
            SignalSource source = null;
            if (status == Status.Ok)
            {
                source = new SignalSource(s_signal, 1UL << bit);
                s_sources.Add(source);
                if (!s_isRunning && !AppPlatform.StartBackground(Run))
                {
                    s_sources.Remove(source);
                    source = null;
                    status = Status.QuotaExceeded;
                }

                s_isRunning |= source != null;
            }

            s_lock.Exit();
            return source;
        }

        public static void Remove(SignalSource source)
        {
            s_lock.Enter();
            var isLast = s_sources.Remove(source) && s_sources.Count == 0;
            s_lock.Exit();
            if (isLast)
                s_signal.Signal(LookAgain);                 // it waits for as long as it takes
        }

        // The one that the fewest have; -1 when there has to be one that nobody has.
        private static int FreeBit(bool isAlone)
        {
            var best = -1;
            var fewest = int.MaxValue;
            for (var bit = isAlone ? FirstAlone : FirstShared; bit <= (isAlone ? LastBit : FirstAlone - 1); bit++)
            {
                var count = 0;
                foreach (var each in s_sources)
                    count += each.Bit == 1UL << bit ? 1 : 0;
                if (count >= fewest || (isAlone && count != 0))
                    continue;
                fewest = count;
                best = bit;
            }

            return best;
        }

        private static void Run()
        {
            var raised = new List<SignalSource>();
            while (true)
            {
                s_lock.Enter();
                var isIdle = s_sources.Count == 0;
                s_lock.Exit();
                var status = s_signal.Wait(isIdle ? IdleNanoseconds : 0, out var bits);
                s_lock.Enter();
                if (status != Status.Ok && s_sources.Count == 0)
                {
                    s_isRunning = false;
                    s_lock.Exit();
                    return;
                }

                foreach (var each in s_sources)
                {
                    if ((bits & each.Bit) != 0)
                        raised.Add(each);
                }

                s_lock.Exit();
                // Not under the lock: without a thread in the pool what waits runs here.
                foreach (var each in raised)
                    each.Raise(bits & ServiceBits);
                raised.Clear();
            }
        }
    }

    /// <summary>Something that is awaited: how often it was signalled, and who waits for the next time.</summary>
    internal sealed class SignalSource
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly Notification _hub;
        private readonly List<TaskCompletionSource<Status>> _waiting = new List<TaskCompletionSource<Status>>();
        private Lock _lock = new Lock();
        private ulong _bits;
        private int _happened;
        private bool _isClosed;

        public SignalSource(Notification hub, ulong bit)
        {
            _hub = hub;
            Bit = bit;
        }

        public ulong Bit { get; }

        public int Happened => Volatile.Read(ref _happened);

        /// <summary>What a service gets.</summary>
        public Notification ForSignalling(out Status status) => _hub.ForSignalling(Bit, out status);

        /// <summary>What services have signalled since the last time.</summary>
        public ulong TakeBits()
        {
            _lock.Enter();
            var bits = _bits;
            _bits = 0;
            _lock.Exit();
            return bits;
        }

        /// <summary>
        /// Until it was signalled more than <paramref name="seen"/> times, or the time is over. <see cref="Status.InvalidHandle"/> once it is closed. Cancelled when
        /// <paramref name="token"/> is.
        /// </summary>
        public async Task<Status> WaitAsync(int seen, TimeLimit limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!limit.TryGet(out var left))
                return Status.TimedOut;
            var waiter = new TaskCompletionSource<Status>(TaskCreationOptions.RunContinuationsAsynchronously);
            _lock.Enter();
            var status = _isClosed ? Status.InvalidHandle : _happened != seen ? Status.Ok : Status.WouldBlock;
            if (status == Status.WouldBlock)
                _waiting.Add(waiter);
            _lock.Exit();
            if (status != Status.WouldBlock)
                return status;
            CancellationTokenSource timer = null;
            try
            {
                if (left != 0)
                {
                    // Longer than that it just waits again.
                    var milliseconds = ((left - 1) / NanosecondsPerMillisecond) + 1;
                    timer = new CancellationTokenSource(milliseconds > int.MaxValue ? int.MaxValue : (int)milliseconds);
                    timer.Token.Register(() => waiter.TrySetResult(Status.TimedOut));
                }

                using var cancelled = token.Register(() => waiter.TrySetCanceled(token));
                status = await waiter.Task.ConfigureAwait(false);
                return status == Status.TimedOut && limit.TryGet(out _) ? Status.Ok : status;
            }
            finally
            {
                timer?.Dispose();
                _lock.Enter();
                _waiting.Remove(waiter);
                _lock.Exit();
            }
        }

        public void Raise(ulong bits) => Complete(Status.Ok, bits);

        /// <summary>Who still waits gets <see cref="Status.InvalidHandle"/>.</summary>
        public void Close()
        {
            SignalHub.Remove(this);
            Complete(Status.InvalidHandle, 0);
        }

        private void Complete(Status status, ulong bits)
        {
            _lock.Enter();
            _bits |= bits;
            _happened++;
            _isClosed |= status != Status.Ok;
            var waiting = _waiting.ToArray();
            _waiting.Clear();
            _lock.Exit();
            foreach (var each in waiting)
                each.TrySetResult(status);
        }
    }
}
