using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>Starting more threads of the test's own process (#40, #41), and mapping memory objects where they fit.</summary>
    internal static unsafe class TestThreads
    {
        public const ulong PageBytes = 4096;
        public const ulong StackPages = 4;
        public const ulong ReadWrite = (ulong)(Rights.Read | Rights.Write);
        public const ushort MachineX64 = 62;
        public const ushort MachineArm64 = 183;
        public const ushort MachineRiscV = 243;

        /// <summary>
        /// A thread of this process at <paramref name="entry"/>, on a stack of its own, sharing the main thread's TLS; its
        /// handle, or 0. <paramref name="low"/> and <paramref name="top"/> bound its stack.
        /// </summary>
        public static ulong Start(ulong entry, ulong argument, out ulong low, out ulong top)
        {
            top = 0;
            low = 0;
            if (Kernel.Call(SyscallNumber.MemCreate, out var stack, StackPages) != Status.Ok)
                return 0;
            low = MapSomewhere(stack, ReadWrite);
            if (low == 0)
                return 0;

            top = StackTop(low + StackPages * PageBytes);
            return Kernel.Call(SyscallNumber.ThreadCreate, out var thread, 0, entry, top, argument, DotKernel.User.Runtime.Start.Info->ThreadPointer) == Status.Ok
                && Kernel.Call(SyscallNumber.ThreadStart, out _, thread) == Status.Ok ? thread : 0;
        }

        public static bool Start(ulong entry, ulong argument) => Start(entry, argument, out _, out _) != 0;

        /// <summary>
        /// The stack pointer a function entered at a 16-byte-aligned <paramref name="top"/> expects: on x64 8 below it, as if
        /// called; arm64 and riscv64 keep sp 16-byte aligned.
        /// </summary>
        public static ulong StackTop(ulong top) => (top & ~15UL) - (Machine() == MachineX64 ? 8UL : 0);

        /// <summary>The ELF e_machine of this program (offset 18 of the header at the image base).</summary>
        public static ushort Machine() => *(ushort*)(DotKernel.User.Runtime.Start.Info->ImageBase + 18);

        /// <summary>The first of a range of addresses where the object fits in this process's space, or 0.</summary>
        public static ulong MapSomewhere(ulong memory, ulong protection)
        {
            for (ulong candidate = 0x0000_0000_2000_0000; candidate < 0x0000_0000_4000_0000; candidate += 0x0040_0000)
            {
                if (Kernel.Call(SyscallNumber.MemMap, out _, memory, candidate, protection) == Status.Ok)
                    return candidate;
            }

            return 0;
        }
    }
}
