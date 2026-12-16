using System.Runtime;
using DotKernel.Hal;

namespace DotKernel.Core.Rt
{
    internal static class FailFast
    {
        // DotKernel.Corlib's FailFast.Now() and ILC's own fail-fast paths call this. Until M1 brings
        // panic, it reports on the early console and halts.
        [RuntimeExport("RhpFallbackFailFast")]
        private static void Fail()
        {
            EarlyConsole.WriteLine("fail-fast");
            Platform.Halt();
        }
    }
}
