using DotKernel.Core.Rt;
using DotOS.Abi;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// The process this code runs in (#56). Returning from Main ends only the main thread, and a process lasts while any of
    /// its threads does; a program whose helper threads wait for ever (a subsystem's) ends with <see cref="Exit"/>, as a
    /// .NET program does with Environment.Exit.
    /// </summary>
    public static class CurrentProcess
    {
        /// <summary>Ends every thread of the process; its exit code is <paramref name="code"/>.</summary>
        public static void Exit(int code) => Syscalls.ProcessExit((ulong)(uint)code);

        /// <summary>How many capabilities the process holds, of its quota (#152): a count that keeps growing is a leak.</summary>
        public static unsafe Status CapabilitiesHeld(out ulong count)
        {
            QuotaInfo info;
            var status = Syscalls.QuotaGet(0, &info);
            count = status == Status.Ok ? info.CapabilitiesUsed : 0;
            return status;
        }

        /// <summary>A number that nobody can foresee, from the kernel (#88).</summary>
        public static Status RandomNumber(out ulong value) => Syscalls.RandomGet(out value);

        /// <summary>Its own quota (#215). The threads, capabilities and CPU weight that it gave to those it started are not in the limits any more.</summary>
        public static unsafe Status Quota(out QuotaInfo quota)
        {
            QuotaInfo info = default;
            var status = Syscalls.QuotaGet(0, &info);
            quota = info;
            return status;
        }

        /// <summary>Collects garbage now: for one that just let go of much, which others can then use.</summary>
        public static void CollectGarbage() => Allocation.Collect();

        /// <summary>How much more memory the process may use, or give to those it starts (#75).</summary>
        public static unsafe Status MemoryLeft(out ulong bytes)
        {
            QuotaInfo info;
            var status = Syscalls.QuotaGet(0, &info);
            bytes = status == Status.Ok ? info.MemoryAvailable : 0;
            return status;
        }
    }
}
