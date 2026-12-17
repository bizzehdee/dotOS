using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    // The M7 scenarios that run tests/UserPrograms/KernelTests from the initrd, one test per argument (#33 on). Each test
    // prints what it checked and exits with 0 when everything held; the scenario ends boot with success only then.
    internal static unsafe class KernelTestScenarios
    {
        public static void Run(string test)
        {
            HalCpu.EnableInterrupts();
            var arguments = stackalloc byte[test.Length + 1];
            for (var i = 0; i < test.Length; i++)
                arguments[i] = (byte)test[i];
            if (!UserProgram.Run("kernel-tests", arguments, test.Length, out var exit, out var error))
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
            KernelStop.Succeed();
        }
    }
}
