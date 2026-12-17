using System.Runtime.CompilerServices;

namespace DotKernel.Core.Syscalls
{
    /// <summary>
    /// The syscall number's clamp (#28), a Spectre v1 mitigation: a number at or above the table size becomes 0 (no
    /// call) without a branch, so even a mispredicted bounds check cannot carry an out-of-range number into the
    /// handler table. The mask is the sign of <c>number - count</c>, which is all ones only when the subtraction
    /// borrowed, that is when <c>number &lt; count</c>; numbers of 2^63 or more fail the second sign test.
    /// Pure: compiled into the kernel and into tests/Host. <c>LockCodeGenerationTests</c>-style checks keep it
    /// branch-free in the kernel's code.
    /// </summary>
    internal static class SyscallTable
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static ulong Clamp(ulong number, ulong count)
        {
            var inRange = (ulong)((long)(number - count) >> 63) & ~(ulong)((long)number >> 63);
            return number & inRange;
        }
    }
}
