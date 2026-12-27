#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.PowerSubsystem
{
    /// <summary>
    /// <see cref="IPower"/> (#79): the first reason to stop the machine counts, whether it is asked for at the shell, a button or a temperature.
    /// </summary>
    internal sealed class PowerService : IPower
    {
        private readonly Action<PowerRequest> _stop;
        private Lock _lock = new Lock();
        private bool _isStopping;

        /// <param name="stop">Tells Init. Called once.</param>
        public PowerService(Action<PowerRequest> stop) => _stop = stop;

        public Status Request(PowerRequest request)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            return request is PowerRequest.TurnOff or PowerRequest.Restart ? Stop(request, "asked for at the shell") : Status.InvalidArgument;
        }

        public void ButtonPressed() => Stop(PowerRequest.TurnOff, "the power button was pressed");

        public void BecameCritical(string zone) => Stop(PowerRequest.TurnOff, zone + " is critically hot");

        private Status Stop(PowerRequest request, string reason)
        {
            _lock.Enter();
            var isFirst = !_isStopping;
            _isStopping = true;
            _lock.Exit();
            if (!isFirst)
                return Status.AlreadyExists;
            Debug.Print((request == PowerRequest.Restart ? "restarting the machine: " : "turning the machine off: ") + reason);
            _stop(request);
            return Status.Ok;
        }
    }
}
