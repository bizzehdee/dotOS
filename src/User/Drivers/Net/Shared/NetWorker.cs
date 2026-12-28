#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.Drivers.Net
{
    /// <summary>
    /// The thread of a network card (#87): moves frames whenever the card or the client has something, and starts the card again when it breaks
    /// its rules, or does not send what it was given.
    /// </summary>
    internal sealed class NetWorker
    {
        private const int IdleMilliseconds = 500;
        private const int PolledMilliseconds = 2;
        private const int RetryMilliseconds = 1000;
        private const ulong StallMilliseconds = 5000;

        private readonly INetCard _card;
        private readonly NetSession _session;
        private readonly Func<int, bool> _wait;
        private readonly Func<ulong> _milliseconds;
        private readonly Action<string> _log;
        private readonly int _pause;
        private volatile bool _isStopping;

        /// <param name="wait">Until the card or the client has something, at most so many milliseconds; false once there is nothing to wait on.</param>
        public NetWorker(INetCard card, NetSession session, Func<int, bool> wait, bool hasInterrupt, Func<ulong> milliseconds, Action<string> log)
        {
            _card = card;
            _session = session;
            _wait = wait;
            _pause = hasInterrupt ? IdleMilliseconds : PolledMilliseconds;
            _milliseconds = milliseconds;
            _log = log;
        }

        /// <summary>From any thread; whoever calls it ends the wait too.</summary>
        public void Stop() => _isStopping = true;

        public void Run()
        {
            var unsent = 0;
            var since = _milliseconds();
            while (!_isStopping)
            {
                var progress = _card.Move(_session);
                var now = _milliseconds();
                if (_card.Unsent == 0 || _card.Unsent != unsent)
                    since = now;
                unsent = _card.Unsent;
                var isStalled = now - since > StallMilliseconds;
                if (progress == NetProgress.Broken || isStalled)
                {
                    _log(isStalled ? "the card does not send; starting it again" : "the card broke its rules; starting it again");
                    if (!Restart())
                        return;
                    since = _milliseconds();
                    unsent = 0;
                }
                else if (progress == NetProgress.Idle && !_wait(_pause))
                {
                    return;
                }
            }
        }

        // False when it is over.
        private bool Restart()
        {
            _session.SetLink(false, 0);
            for (var isFirst = true; !_isStopping; isFirst = false)
            {
                var status = _card.Restart();
                if (status == Status.Ok)
                    return true;
                if (isFirst)
                    _log("the card does not start: " + ((ulong)status).ToString() + "; still trying");
                if (status == Status.DeviceRemoved || !_wait(RetryMilliseconds))
                    return false;
            }

            return false;
        }
    }
}
