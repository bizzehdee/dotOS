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
        private readonly Func<PowerProfile, Status> _keep;
        private readonly Action _profileChanged;
        private readonly Action _suspend;
        private Lock _lock = new Lock();
        private bool _isStopping;
        private Progress _cpu;
        private Status _cpuResult;
        private bool _isCpuOnline;
        private ulong _askedAt;
        private PowerProfile _profile;
        private Progress _suspension;
        private Status _suspendResult;
        private string _refusedBy = string.Empty;

        /// <param name="stop">Tells Init. Called once.</param>
        /// <param name="askInit">Has Init do something with a CPU (#101), which it answers with <see cref="CpuDone"/>.</param>
        /// <param name="clock">Nanoseconds since the machine started.</param>
        /// <param name="keep">Writes a profile (#102) to the settings.</param>
        /// <param name="profileChanged">Tells Init, which asks for it with <see cref="GetProfile"/>.</param>
        /// <param name="suspend">Has Init suspend the machine (#109), which it answers with <see cref="SuspendDone"/>.</param>
        public PowerService(Action<PowerRequest> stop, Action<uint, CpuRequest> askInit, Func<ulong> clock, Func<PowerProfile, Status> keep, Action profileChanged,
            Action suspend)
        {
            _stop = stop;
            _askInit = askInit;
            _clock = clock;
            _keep = keep;
            _profileChanged = profileChanged;
            _suspend = suspend;
        }

        private enum Progress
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
            var isFree = _cpu == Progress.None || now - _askedAt > OldNanoseconds;
            if (isFree)
            {
                _cpu = Progress.Asked;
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
            var result = _cpu == Progress.Answered ? _cpuResult : _cpu == Progress.Asked ? Status.WouldBlock : Status.TimedOut;
            if (_cpu == Progress.Answered)
            {
                isOnline = _isCpuOnline;
                _cpu = Progress.None;
            }

            _lock.Exit();
            return result;
        }

        public Status CpuDone(Status result, bool isOnline)
        {
            if (IpcServer.CallerBadge != IPower.InitBadge)
                return Status.MissingRights;
            _lock.Enter();
            var isAsked = _cpu == Progress.Asked;
            if (isAsked)
            {
                _cpu = Progress.Answered;
                _cpuResult = result;
                _isCpuOnline = isOnline;
            }

            _lock.Exit();
            return isAsked ? Status.Ok : Status.NotFound;
        }

        public Status SetProfile(PowerProfile profile)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            if ((int)profile >= PowerProfiles.Count)
                return Status.InvalidArgument;
            // It holds until the machine stops even when it cannot be kept.
            UseProfile(profile);
            return _keep(profile);
        }

        public Status GetProfile(out PowerProfile profile)
        {
            profile = PowerProfile.Balanced;
            if (IpcServer.CallerBadge != IPower.InitBadge && !ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            _lock.Enter();
            profile = _profile;
            _lock.Exit();
            return Status.Ok;
        }

        /// <summary>As the settings have it, or as asked. The kernel starts with a balanced one.</summary>
        public void UseProfile(PowerProfile profile)
        {
            _lock.Enter();
            var isNew = _profile != profile;
            _profile = profile;
            _lock.Exit();
            if (isNew)
                _profileChanged();
        }

        public Status Suspend()
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            _lock.Enter();
            var status = _isStopping ? Status.AlreadyExists : _suspension == Progress.Asked ? Status.WouldBlock : Status.Ok;
            // An answer that nobody fetched is in nobody's way.
            if (status == Status.Ok)
                _suspension = Progress.Asked;
            _lock.Exit();
            if (status == Status.Ok)
                _suspend();
            return status;
        }

        public Status SuspendAnswer(out string refusedBy)
        {
            refusedBy = string.Empty;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            _lock.Enter();
            var result = _suspension == Progress.Answered ? _suspendResult : _suspension == Progress.Asked ? Status.WouldBlock : Status.TimedOut;
            if (_suspension == Progress.Answered)
            {
                refusedBy = _refusedBy;
                _suspension = Progress.None;
            }

            _lock.Exit();
            return result;
        }

        public Status SuspendDone(Status result, string refusedBy)
        {
            if (IpcServer.CallerBadge != IPower.InitBadge)
                return Status.MissingRights;
            _lock.Enter();
            var isAsked = _suspension == Progress.Asked;
            if (isAsked)
            {
                _suspension = Progress.Answered;
                _suspendResult = result;
                _refusedBy = refusedBy;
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
