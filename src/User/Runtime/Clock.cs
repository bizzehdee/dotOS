using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>The kernel clock (#56), for any program: monotonic nanoseconds since boot (ClockGet).</summary>
    public static class Clock
    {
        public static ulong MonotonicNanoseconds => Syscalls.ClockGet(out var nanoseconds) == Status.Ok ? nanoseconds : 0;
    }
}
