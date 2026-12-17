using System.Runtime;

namespace DotKernel.Core.Rt
{
    internal static class FailFast
    {
        // DotKernel.Corlib's FailFast.Now() and ILC's own fail-fast paths call this: a bounds check that
        // failed, a null dereference ILC caught, anything the corlib cannot do yet.
        [RuntimeExport("RhpFallbackFailFast")]
        private static void Fail()
        {
            RuntimeFailure.Now("fail-fast");
        }
    }
}
