#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>
    /// Hands what a caller asks for to the thread that runs the firmware's code (#67), since only that one may walk the namespace, and waits
    /// for it. One request at a time, whichever endpoint it came through.
    /// </summary>
    internal sealed class FirmwareRequests
    {
        private const ulong DoneBit = 1;

        private readonly Notification _wake;
        private readonly ulong _wakeBit;
        private readonly Notification _done;
        private Lock _turn;
        private volatile bool _isReady;
        private volatile Func<Status>? _request;
        private Status _status;

        private FirmwareRequests(Notification wake, ulong wakeBit, Notification done)
        {
            _wake = wake;
            _wakeBit = wakeBit;
            _done = done;
        }

        /// <summary>Null when there is no room for it.</summary>
        public static FirmwareRequests? Create(Notification wake, ulong wakeBit)
        {
            var done = Notification.Create(out var status);
            return status == Status.Ok ? new FirmwareRequests(wake, wakeBit, done) : null;
        }

        /// <summary>The firmware is initialised, so requests can be answered from here on.</summary>
        public void Start() => _isReady = true;

        /// <summary><see cref="Status.WouldBlock"/> before <see cref="Start"/>.</summary>
        public Status Ask(Func<Status> request)
        {
            if (!_isReady)
                return Status.WouldBlock;
            _turn.Enter();
            _request = request;
            _wake.Signal(_wakeBit);
            var status = _done.Wait(out _);
            if (status == Status.Ok)
                status = _status;
            _turn.Exit();
            return status;
        }

        /// <summary>On the firmware's thread: the request that waits, if any.</summary>
        public void Run()
        {
            var request = _request;
            if (request == null)
                return;
            _request = null;
            _status = request();
            _done.Signal(DoneBit);
        }
    }
}
