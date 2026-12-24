#nullable enable
using System;
using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block
{
    /// <summary>
    /// Waits for a device to finish (#70): between looks it waits for its interrupt, or a millisecond when it has none. A lost
    /// interrupt only costs <see cref="SliceMilliseconds"/>.
    /// </summary>
    internal sealed class CompletionWait
    {
        private const int SliceMilliseconds = 100;

        private readonly Func<ulong, Status>? _interrupt;
        private volatile bool _cancelled;

        /// <param name="interrupt">Waits at most so many milliseconds, as <see cref="Irq.Wait(ulong)"/> does; null to poll.</param>
        public CompletionWait(Func<ulong, Status>? interrupt) => _interrupt = interrupt;

        /// <summary>From now on every wait ends with <see cref="Status.DeviceRemoved"/>.</summary>
        public void Cancel() => _cancelled = true;

        public bool IsCancelled => _cancelled;

        /// <summary>
        /// Until <paramref name="isDone"/>: Ok; <see cref="Status.TimedOut"/> after about <paramref name="milliseconds"/>;
        /// <see cref="Status.DeviceRemoved"/> when cancelled or the interrupt is gone.
        /// </summary>
        public Status Until(Func<bool> isDone, int milliseconds)
        {
            while (true)
            {
                if (_cancelled)
                    return Status.DeviceRemoved;
                if (isDone())
                    return Status.Ok;
                if (milliseconds <= 0)
                    return Status.TimedOut;
                if (_interrupt == null)
                {
                    Thread.Sleep(1);
                    milliseconds--;
                    continue;
                }

                var slice = milliseconds < SliceMilliseconds ? milliseconds : SliceMilliseconds;
                var status = _interrupt((ulong)slice);
                if (status != Status.Ok && status != Status.TimedOut && status != Status.WouldBlock)
                    return Status.DeviceRemoved;
                // An interrupt counts too, so a device that only ever interrupts does not hold the request for ever.
                milliseconds -= status == Status.TimedOut ? slice : 1;
            }
        }

        /// <summary>
        /// Between two looks at something that rarely changes: until the next interrupt, at most <paramref name="milliseconds"/>; false
        /// once it is cancelled or the interrupt is gone.
        /// </summary>
        public bool Idle(int milliseconds)
        {
            var status = Status.Ok;
            if (_interrupt != null && !_cancelled)
                status = _interrupt((ulong)milliseconds);
            for (var i = 0; _interrupt == null && i < milliseconds && !_cancelled; i += SliceMilliseconds)
                Thread.Sleep(SliceMilliseconds);
            return !_cancelled && status is (Status.Ok or Status.TimedOut or Status.WouldBlock);
        }

        /// <summary>For what no interrupt announces, such as a reset; ends early, with false, when cancelled.</summary>
        public bool Poll(Func<bool> isDone, int milliseconds) => Poll(isDone, milliseconds, () => _cancelled);

        /// <summary>The same for a device that is being stopped, when everything else is cancelled already.</summary>
        public static bool PollStopping(Func<bool> isDone, int milliseconds) => Poll(isDone, milliseconds, () => false);

        private static bool Poll(Func<bool> isDone, int milliseconds, Func<bool> isCancelled)
        {
            for (var i = 0; ; i++)
            {
                if (isDone())
                    return true;
                if (i >= milliseconds || isCancelled())
                    return false;
                Thread.Sleep(1);
            }
        }
    }
}
