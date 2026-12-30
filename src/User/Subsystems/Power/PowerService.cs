#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PowerSubsystem
{
    /// <summary>
    /// <see cref="IPower"/> (#79): the first reason to stop the machine counts, whether it is asked for at the shell, a button or a temperature.
    /// </summary>
    internal sealed class PowerService : IPower
    {
        // An answer that nobody fetched, or that Init never gave, is in nobody's way after this long.
        private const ulong OldNanoseconds = 15_000_000_000;

        private readonly Action<PowerRequest> _stop;
        private readonly Action<uint, CpuRequest> _askInit;
        private readonly Func<ulong> _clock;
        private Lock _lock = new Lock();
        private bool _isStopping;
        private CpuState _cpu;
        private Status _cpuResult;
        private bool _isCpuOnline;
        private ulong _askedAt;

        /// <param name="stop">Tells Init. Called once.</param>
        /// <param name="askInit">Has Init do something with a CPU (#101), which it answers with <see cref="CpuDone"/>.</param>
        /// <param name="clock">Nanoseconds since the machine started.</param>
        public PowerService(Action<PowerRequest> stop, Action<uint, CpuRequest> askInit, Func<ulong> clock)
        {
            _stop = stop;
            _askInit = askInit;
            _clock = clock;
        }

        private enum CpuState
        {
            None,
            Asked,
            Answered,
        }

        public Status AskCpu(uint cpu, CpuRequest request)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            if (request > CpuRequest.BringBack)
                return Status.InvalidArgument;
            if (cpu >= CpuRequestBits.MaxCpus)
                return Status.NotFound;
            _lock.Enter();
            var now = _clock();
            var isFree = _cpu == CpuState.None || now - _askedAt > OldNanoseconds;
            if (isFree)
            {
                _cpu = CpuState.Asked;
                _askedAt = now;
            }

            _lock.Exit();
            if (!isFree)
                return Status.WouldBlock;
            _askInit(cpu, request);
            return Status.Ok;
        }

        public Status CpuAnswer(out bool isOnline)
        {
            isOnline = false;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            _lock.Enter();
            var result = _cpu == CpuState.Answered ? _cpuResult : _cpu == CpuState.Asked ? Status.WouldBlock : Status.TimedOut;
            if (_cpu == CpuState.Answered)
            {
                isOnline = _isCpuOnline;
                _cpu = CpuState.None;
            }

            _lock.Exit();
            return result;
        }

        public Status CpuDone(Status result, bool isOnline)
        {
            if (IpcServer.CallerBadge != IPower.InitBadge)
                return Status.MissingRights;
            _lock.Enter();
            var isAsked = _cpu == CpuState.Asked;
            if (isAsked)
            {
                _cpu = CpuState.Answered;
                _cpuResult = result;
                _isCpuOnline = isOnline;
            }

            _lock.Exit();
            return isAsked ? Status.Ok : Status.NotFound;
        }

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
