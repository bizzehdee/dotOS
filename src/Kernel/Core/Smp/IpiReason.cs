using System;

namespace DotKernel.Core.Smp
{
    /// <summary>Why an IPI was sent (#24): bits in the target's <c>CpuLocal.PendingIpis</c>.</summary>
    [Flags]
    internal enum IpiReason
    {
        None = 0,

        /// <summary>A thread became ready: switch to it at the end of this interrupt, if idle.</summary>
        Reschedule = 1,

        /// <summary>Drop TLB entries for the pages <c>TlbShootdown</c> names, and say so.</summary>
        TlbShootdown = 2,

        /// <summary>Another CPU panicked: stop.</summary>
        Stop = 4,

        /// <summary>The smp test scenario: count it and answer.</summary>
        Ping = 8,

        /// <summary>There is a new power profile (#102).</summary>
        PowerProfile = 16,
    }
}
