using System;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>
    /// Tells that something happened at a socket (#90). Several sockets can share one, so that a single thread serves them all: after each
    /// <see cref="Wait"/> it tries every one of them (<see cref="TcpSocket.TryReceive"/> and so on) until that gives <see cref="Status.WouldBlock"/>.
    /// Its sockets go when it is closed.
    /// </summary>
    public sealed class SocketSignal
    {
        private readonly Notification _signal;
        private readonly AppSignal _app;                    // null for one to wait for

        private SocketSignal(Notification signal, AppSignal app = null)
        {
            _signal = signal;
            _app = app;
        }

        public static Status Create(out SocketSignal signal)
        {
            var made = Notification.Create(out var status);
            signal = status == Status.Ok ? new SocketSignal(made) : null;
            return status;
        }

        /// <summary>
        /// For an app that runs with <see cref="App.Run"/> (#218): <paramref name="changed"/> is called instead of a <see cref="Wait"/>, and tries every socket as above. The
        /// sockets' own calls that wait do not work with it. <see cref="Status.QuotaExceeded"/> when there are too many.
        /// </summary>
        public static Status Create(Action changed, out SocketSignal signal)
        {
            var watched = changed == null ? null : App.Watch(_ => changed());
            signal = watched == null ? null : new SocketSignal(watched.Notification, watched);
            return signal != null ? Status.Ok : changed == null ? Status.InvalidArgument : Status.QuotaExceeded;
        }

        /// <summary>Until something happened since the last time; <see cref="Status.TimedOut"/> when nothing did.</summary>
        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public Status Wait(ulong timeoutNanoseconds) => _signal.Wait(timeoutNanoseconds, out _);

        /// <summary>Wakes whoever waits, from another thread or for something other than a socket.</summary>
        public Status Raise() => _signal.Signal(1);

        public Status Close()
        {
            if (_app == null)
                return _signal.Close();
            _app.Close();
            return Status.Ok;
        }

        internal Notification ForSocket(out Status status) => _signal.ForSignalling(out status);
    }

    /// <summary>Waits until a call does not give <see cref="Status.WouldBlock"/> any more, or the time is over.</summary>
    internal struct SocketWait
    {
        private readonly SocketSignal _signal;
        private readonly bool _isShared;
        private readonly ulong _until;
        private bool _hasTaken;

        /// <param name="timeoutNanoseconds">0 for as long as it takes.</param>
        public SocketWait(SocketSignal signal, bool isShared, ulong timeoutNanoseconds)
        {
            var now = Clock.MonotonicNanoseconds;
            _signal = signal;
            _isShared = isShared;
            _hasTaken = false;
            _until = timeoutNanoseconds == 0 || timeoutNanoseconds > ulong.MaxValue - now ? ulong.MaxValue : now + timeoutNanoseconds;
        }

        /// <summary><see cref="Status.Ok"/> when it is worth trying again.</summary>
        public Status Next()
        {
            var now = Clock.MonotonicNanoseconds;
            if (now >= _until)
                return Status.TimedOut;
            var status = _signal.Wait(_until == ulong.MaxValue ? 0 : _until - now);
            _hasTaken |= status == Status.Ok;
            return status;
        }

        /// <summary>What was taken from the signal may have been for another socket.</summary>
        public void End()
        {
            if (_isShared && _hasTaken)
                _signal.Raise();
        }
    }
}
