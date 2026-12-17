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

        // All six argument registers from registers[1..6], the number from registers[0]; result registers 1-6 (the value, then
        // a received message's info and words, #35) come back in registers[1..6].
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_syscall6")]
        private static extern Status Call6(ulong* registers);

        /// <summary>Any number with any six arguments, for test programs (#32); the value comes back in <paramref name="registers"/>[1].</summary>
        public static Status Raw(ulong* registers) => Call6(registers);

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
