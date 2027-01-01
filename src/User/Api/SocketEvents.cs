using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// What happens at one socket, for the threads that wait for it: one that sends and one that receives (#252). The kernel wakes only one of them for each signal, which may
    /// not be the one that it is for, so that one tells the other. Once the socket was awaited, <see cref="SignalHub"/> waits for all of them instead (#251).
    /// </summary>
    internal sealed class SocketEvents
    {
        private readonly SocketSignal _signal;              // null for one that was awaited from the start
        private readonly bool _isShared;
        private readonly List<SocketWait> _waiting = new List<SocketWait>();
        private Lock _lock = new Lock();
        private int _happened;                              // until it was awaited
        private SignalSource _source;                       // null until then

        /// <param name="isShared">It is the app's, and may be that of other sockets too.</param>
        public SocketEvents(SocketSignal signal, bool isShared)
        {
            _signal = signal;
            _isShared = isShared;
        }

        /// <param name="source">It goes with this.</param>
        public SocketEvents(SignalSource source) => _source = source;

        /// <summary>How often something did.</summary>
        public int Happened
        {
            get
            {
                var source = Volatile.Read(ref _source);
                return Volatile.Read(ref _happened) + (source == null ? 0 : source.Happened);
            }
        }

        /// <summary>
        /// Before it is awaited. <see cref="Status.InvalidArgument"/> for a signal of the app's, which has to hear of everything itself; otherwise what
        /// <paramref name="watch"/> gives, which has the socket signal another notification.
        /// </summary>
        public Status PrepareToAwait(Func<Notification, Status> watch)
        {
            if (Volatile.Read(ref _source) != null)
                return Status.Ok;
            if (_isShared)
                return Status.InvalidArgument;
            var status = Status.Ok;
            _lock.Enter();
            if (_source == null)
            {
                var source = SignalHub.Add(isAlone: false, out status);
                if (source != null)
                {
                    var changed = source.ForSignalling(out status);
                    if (status == Status.Ok)
                        status = watch(changed);
                    changed.Close();
                    if (status == Status.Ok)
                    {
                        // Who waits at the one before hears of nothing there any more.
                        _happened++;
                        Volatile.Write(ref _source, source);
                        _signal.PassOn();
                    }
                    else
                    {
                        source.Close();
                    }
                }
            }

            _lock.Exit();
            return status;
        }

        /// <summary>As <see cref="Wait"/>, after <see cref="PrepareToAwait"/>.</summary>
        public async Task<Status> WaitAsync(SocketWait wait, CancellationToken token)
        {
            var status = await _source.WaitAsync(wait.Seen - _happened, wait.Limit, token).ConfigureAwait(false);
            wait.Seen = Happened;
            return status;
        }

        /// <summary>Until something happened that <paramref name="wait"/> has not seen.</summary>
        public Status Wait(SocketWait wait)
        {
            var status = Status.Ok;
            _lock.Enter();
            _waiting.Add(wait);
            while (wait.Seen == Happened)
            {
                var source = _source;
                _lock.Exit();
                if (source != null)
                {
                    status = source.WaitAsync(wait.Seen - _happened, wait.Limit, default).GetAwaiter().GetResult();
                    _lock.Enter();
                    if (status != Status.Ok)
                        break;
                    continue;
                }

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

            wait.Seen = Happened;
            _waiting.Remove(wait);
            _lock.Exit();
            return status;
        }

        private bool IsNewsForAnother(SocketWait than)
        {
            foreach (var each in _waiting)
            {
                if (each != than && each.Seen != Happened)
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
            Volatile.Read(ref _source)?.Close();
            if (!_isShared)
                _signal?.Close();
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

        /// <summary>The same for who awaits it.</summary>
        public Task<Status> NextAsync(CancellationToken token) => _events.WaitAsync(this, token);

        public void End() => _events.End(_hasTaken);
    }
}
