using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// The status of each call the kernel refuses (#28; in C# since #114, the register check around it staying in
    /// Hal/&lt;Arch&gt;/UserTest.S): DebugPrint Ok; an unknown and an out-of-range number InvalidSyscall; MemClone
    /// NotImplemented; a kernel, a null and an unmapped pointer InvalidAddress; too long InvalidArgument.
    /// </summary>
    internal static unsafe class SyscallStatusTests
    {
        // The highest page of the kernel half on every architecture: a copy refuses it before translating it.
        private const ulong KernelAddress = 0xFFFF_FFFF_FFFF_F000;

        // Below Aslr.ImageLowest (4 MiB), where nothing of a user program is ever placed.
        private const ulong UnmappedAddress = 0x0020_0000;

        private const ulong UnknownNumber = 9;
        private const ulong FarNumber = 1UL << 63;
        private const ulong TooLong = 1000;

        public static int Run()
        {
            var text = "hello from user mode";
            var bytes = stackalloc byte[(int)TooLong];
            for (var i = 0; i < text.Length; i++)
                bytes[i] = (byte)text[i];

            var statuses = stackalloc Status[8];
            statuses[0] = Kernel.Call(SyscallNumber.DebugPrint, out _, (ulong)bytes, (ulong)text.Length);
            statuses[1] = Kernel.Call((SyscallNumber)UnknownNumber, out _);
            statuses[2] = Kernel.Call((SyscallNumber)FarNumber, out _);
            statuses[3] = Kernel.Call(SyscallNumber.MemClone, out _);
            statuses[4] = Kernel.Call(SyscallNumber.DebugPrint, out _, KernelAddress, 8);
            statuses[5] = Kernel.Call(SyscallNumber.DebugPrint, out _, 0, 8);
            statuses[6] = Kernel.Call(SyscallNumber.DebugPrint, out _, UnmappedAddress, 8);
            statuses[7] = Kernel.Call(SyscallNumber.DebugPrint, out _, (ulong)bytes, TooLong);

            var expected = stackalloc Status[]
            {
                Status.Ok, Status.InvalidSyscall, Status.InvalidSyscall, Status.NotImplemented,
                Status.InvalidAddress, Status.InvalidAddress, Status.InvalidAddress, Status.InvalidArgument,
            };
            var ok = true;
            var line = "syscalls: statuses";
            for (var i = 0; i < 8; i++)
            {
                line += " " + ((ulong)statuses[i]).ToString();
                ok &= statuses[i] == expected[i];
            }

            Debug.Print(line);
            return ok ? 0 : 1;
        }
    }
}
