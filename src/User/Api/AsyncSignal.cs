using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Api
{
    /// <summary>
    /// Something to await that a service signals (#251): give it <see cref="Notification"/>. However many an app has, one thread waits for all of them. Where
    /// <see cref="App.Run"/> runs, <see cref="App.Watch"/> does without a thread.
    /// </summary>
    public sealed class AsyncSignal
    {
        private readonly SignalSource _source;
        private int _seen;

        private AsyncSignal(SignalSource source, Notification notification)
        {
            _source = source;
            Notification = notification;
            _seen = source.Happened;
        }

        /// <summary>To signal, not to wait for: what a service gets a copy of.</summary>
        public Notification Notification { get; }

        /// <summary><see cref="Status.QuotaExceeded"/> when there are 16 already, or there is no room for a thread.</summary>
        public static Status Create(out AsyncSignal signal)
        {
            signal = null;
            var source = SignalHub.Add(isAlone: true, out var status);
            if (source == null)
                return status;
            var notification = source.ForSignalling(out status);
            if (status == Status.Ok)
                signal = new AsyncSignal(source, notification);
            else
                source.Close();
            return status;
        }

        /// <summary>
        /// Once it was signalled since the last time, with the bits that the service set; those that another service set at the same time can be among them. One at a time.
        /// <see cref="Status.TimedOut"/> when it was not, and <see cref="Status.InvalidHandle"/> once it is closed.
        /// </summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public async Task<(Status Status, ulong Bits)> WaitAsync(ulong timeoutNanoseconds = 0, CancellationToken token = default)
        {
            var limit = new TimeLimit(timeoutNanoseconds);
            Status status;
            // Ok without a signal is a timer that was early (#264).
            do
                status = await _source.WaitAsync(_seen, limit, token).ConfigureAwait(false);
            while (status == Status.Ok && _source.Happened == _seen);
            if (status != Status.Ok)
                return (status, 0);
            _seen = _source.Happened;
            return (status, _source.TakeBits());
        }

        public void Close()
        {
            Notification.Close();
            _source.Close();
        }
    }
}
