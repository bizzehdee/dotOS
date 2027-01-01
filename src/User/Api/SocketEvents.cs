using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// What happens at one socket, for the threads that wait for it: one that sends and one that receives (#252). The kernel wakes only one of them for each signal, which may
    /// not be the one that it is for, so that one tells the other.
    /// </summary>
    internal sealed class SocketEvents
    {
        private readonly SocketSignal _signal;
        private readonly bool _isShared;
        private readonly List<SocketWait> _waiting = new List<SocketWait>();
        private Lock _lock = new Lock();
        private int _happened;

        /// <param name="isShared">It is the app's, and may be that of other sockets too.</param>
        public SocketEvents(SocketSignal signal, bool isShared)
        {
            _signal = signal;
            _isShared = isShared;
        }

        /// <summary>How often something did.</summary>
        public int Happened => Volatile.Read(ref _happened);

        /// <summary>Until something happened that <paramref name="wait"/> has not seen.</summary>
        public Status Wait(SocketWait wait)
        {
            var status = Status.Ok;
            _lock.Enter();
            _waiting.Add(wait);
            while (wait.Seen == _happened)
            {
                _lock.Exit();
                ulong bits = 0;
                status = wait.Limit.TryGet(out var left) ? _signal.Wait(left, out bits) : Status.TimedOut;
                _lock.Enter();
                if (status != Status.Ok)
                    break;
                if ((bits & ~SocketSignal.PassedOnBit) != 0)
                    _happened++;
                // Only for one that does not know yet: two that do would wake each other for ever.
                if (IsNewsForAnother(wait))
                    _signal.PassOn();
            }

            wait.Seen = _happened;
            _waiting.Remove(wait);
            _lock.Exit();
            return status;
        }

        private bool IsNewsForAnother(SocketWait than)
        {
            foreach (var each in _waiting)
            {
                if (each != than && each.Seen != _happened)
                    return true;
            }

            return false;
        }

        /// <summary>What was taken from a signal of the app's may have been for another socket.</summary>
        public void End(bool hasTaken)
        {
            if (_isShared && hasTaken)
                _signal.Raise();
        }

        public void Close()
        {
            if (!_isShared)
                _signal.Close();
        }
    }

    /// <summary>One call that waits until what it tries does not give <see cref="Status.WouldBlock"/> any more, or the time is over.</summary>
    internal sealed class SocketWait
    {
        private readonly SocketEvents _events;
        private bool _hasTaken;

        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public SocketWait(SocketEvents events, ulong timeoutNanoseconds)
        {
            _events = events;
            Limit = new TimeLimit(timeoutNanoseconds);
            Seen = events.Happened;
        }

        public TimeLimit Limit { get; }

        /// <summary>How much had happened before the last try.</summary>
        public int Seen { get; set; }

        /// <summary><see cref="Status.Ok"/> when it is worth trying again.</summary>
        public Status Next()
        {
            var status = _events.Wait(this);
            _hasTaken |= status == Status.Ok;
            return status;
        }

        public void End() => _events.End(_hasTaken);
    }
}
