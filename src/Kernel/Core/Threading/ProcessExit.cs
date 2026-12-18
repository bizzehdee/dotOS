using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>How a process ended (#31).</summary>
    internal enum ProcessEnd
    {
        Running,

        /// <summary>Its last thread exited; <see cref="ProcessExit.Code"/> is the code it gave.</summary>
        Exited,

        /// <summary>A fault in user mode killed it; the trap is recorded.</summary>
        Faulted,

        /// <summary>The kernel killed it (#40; a kernel test scenario, until supervisors can).</summary>
        Killed,
    }

    /// <summary>
    /// The exit record a supervisor reads (#31): how a process ended, and for a fault, which trap at which pc and
    /// address. Until M7 brings IPC, the kernel is every process's supervisor and logs it.
    /// </summary>
    internal readonly struct ProcessExit
    {
        public ProcessExit(ProcessEnd end, ulong code, in TrapInfo trap)
        {
            End = end;
            Code = code;
            Trap = trap;
        }

        public ProcessEnd End { get; }

        public ulong Code { get; }

        /// <summary>The fault, when <see cref="End"/> is <see cref="ProcessEnd.Faulted"/>.</summary>
        public TrapInfo Trap { get; }
    }
}
