using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    // The M7 scenarios that run tests/UserPrograms/KernelTests from the initrd, one test per argument (#33 on). Each test
    // prints what it checked and exits with 0 when everything held; the scenario ends boot with success only then.
    internal static unsafe class KernelTestScenarios
    {
        // user-quota's root quota (#38): small, so runaway allocation reaches the limit quickly.
        private const ulong QuotaTestMemory = 16UL * 1024 * 1024;
        private const ulong QuotaTestThreads = 16;
        private const uint QuotaTestCapabilities = 256;

        public static void Run(string test)
        {
            HalCpu.EnableInterrupts();
            RunOne(test, 0, 0, 0);
            KernelStop.Succeed();
        }

        // user-quota (#38): the quota test twice, under a small root quota, with as many free frames after the second
        // round as after the first; then another test in a fresh process, to show the rest of the system is unaffected.
        public static void Quota()
        {
            HalCpu.EnableInterrupts();
            ulong freeAfterFirst = 0;
            for (var round = 0; round < 2; round++)
            {
                RunOne("quota", QuotaTestMemory, QuotaTestThreads, QuotaTestCapabilities);
                if (round == 0)
                    freeAfterFirst = Mm.PhysicalMemory.FreeFrames;
                else if (Mm.PhysicalMemory.FreeFrames != freeAfterFirst)
                    KernelStop.Fail("user-quota: frames leaked");
            }

            RunOne("caps", 0, 0, 0);
            KernelLog.WriteLine("user-quota: free frames equal after both rounds, and the next process ran");
            KernelStop.Succeed();
        }

        private static void RunOne(string test, ulong memory, ulong threads, uint capabilities)
        {
            var arguments = stackalloc byte[test.Length + 1];
            for (var i = 0; i < test.Length; i++)
                arguments[i] = (byte)test[i];
            if (!UserProgram.Run("kernel-tests", arguments, test.Length, memory, threads, capabilities, out var exit, out var error))
            {
                KernelLog.Write("kernel-tests: could not load: ");
                KernelLog.WriteLine(ElfLoader.Describe(error));
                KernelStop.Fail("kernel-tests failed");
            }

            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
            {
                KernelLog.Write("kernel-tests: ended with code ");
                KernelLog.WriteDecimal(exit.Code);
                KernelLog.WriteLine(exit.End == ProcessEnd.Faulted ? ", killed by a fault" : "");
                KernelStop.Fail("kernel-tests failed");
            }
        }
    }
}
