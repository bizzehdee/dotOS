using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Security;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    // The syscall fuzzer's scenarios (#32), each running tests/UserPrograms/SyscallFuzzer from the initrd as a process.
    // syscall-fuzz: three fixed seeds, 20,000 calls each, one process after another: in build/test.sh on every change.
    // syscall-fuzz-random: one seed from KernelRandom, printed so a failure can be replayed, and 500,000 calls: the
    //   opt-in long run (DK_FUZZ_LONG=1).
    // Each fuzzer must exit with 0 (every status it saw was a defined one); the kernel must not panic.
    internal static unsafe class FuzzScenarios
    {
        private const ulong FixedCalls = 20_000;
        private const ulong RandomCalls = 500_000;

        public static void Fixed()
        {
            HalCpu.EnableInterrupts();
            for (ulong seed = 1; seed <= 3; seed++)
                Run(seed, FixedCalls);
            KernelLog.WriteLine("syscall-fuzz: 3 seeds, 60000 calls, kernel still running");
            KernelStop.Succeed();
        }

        public static void Random()
        {
            HalCpu.EnableInterrupts();
            var seed = KernelRandom.Next() & 0xFFFF_FFFF;
            KernelLog.Write("syscall-fuzz-random: seed ");
            KernelLog.WriteDecimal(seed);
            KernelLog.WriteLine();
            Run(seed, RandomCalls);
            KernelLog.WriteLine("syscall-fuzz-random: kernel still running");
            KernelStop.Succeed();
        }

        // Runs the fuzzer with "<seed> <calls>".
        private static void Run(ulong seed, ulong calls)
        {
            var arguments = stackalloc byte[48];
            var length = 0;
            AppendDecimal(arguments, ref length, seed);
            arguments[length++] = (byte)' ';
            AppendDecimal(arguments, ref length, calls);
            if (!UserProgram.Run("syscall-fuzzer", arguments, length, out var exit, out var error))
            {
                KernelLog.Write("syscall-fuzz: could not load the fuzzer: ");
                KernelLog.WriteLine(ElfLoadErrors.Describe(error));
                KernelStop.Fail("syscall-fuzz failed");
            }

            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
            {
                KernelLog.Write("syscall-fuzz: seed ");
                KernelLog.WriteDecimal(seed);
                KernelLog.Write(exit.End == ProcessEnd.Faulted ? " killed the fuzzer" : " ended the fuzzer with exit code ");
                if (exit.End != ProcessEnd.Faulted)
                    KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine();
                KernelStop.Fail("syscall-fuzz failed");
            }
        }

        private static void AppendDecimal(byte* text, ref int length, ulong value)
        {
            var digits = stackalloc byte[20];
            var count = 0;
            do
            {
                digits[count++] = (byte)('0' + value % 10);
                value /= 10;
            }
            while (value != 0);
            while (count > 0)
                text[length++] = digits[--count];
        }
    }
}
