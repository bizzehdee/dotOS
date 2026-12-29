using System.Diagnostics;

namespace DotKernel.User.Runtime
{
    /// <summary>The clock on the host (#90), for the parts of <c>DotKernel.Api</c> that wait with a time limit.</summary>
    internal static class Clock
    {
        public static ulong MonotonicNanoseconds => (ulong)Stopwatch.GetElapsedTime(0).Ticks * 100;
    }
}
