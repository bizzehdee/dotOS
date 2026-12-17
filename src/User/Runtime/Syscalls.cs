using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>The kernel's calls (plan §7), through the architecture's stub (Runtime/&lt;Arch&gt;/Start.S).</summary>
    internal static unsafe class Syscalls
    {
        // Up to three arguments, as M6 needs; the status comes back, the value through `value` when it is not null.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_syscall")]
        private static extern Status Call(SyscallNumber number, ulong a0, ulong a1, ulong a2, ulong* value);

        public static Status DebugPrint(byte* text, ulong length) => Call(SyscallNumber.DebugPrint, (ulong)text, length, 0, null);

        public static Status Yield() => Call(SyscallNumber.Yield, 0, 0, 0, null);

        public static void ThreadExit(ulong code)
        {
            Call(SyscallNumber.ThreadExit, code, 0, 0, null);
            while (true)
            {
            }
        }
    }
}
