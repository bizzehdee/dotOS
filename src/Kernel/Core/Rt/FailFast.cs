using Internal.Runtime.CompilerHelpers;
using System.Runtime;

namespace DotKernel.Core.Rt
{
    internal static class FailFast
    {
        // DotOS.Corlib's FailFast.Now() and ILC's own fail-fast paths call this: a bounds check that
        // failed, a null dereference ILC caught, anything the corlib cannot do yet.
        [RuntimeExport("RhpFallbackFailFast")]
        private static void Fail()
        {
            RuntimeFailure.Now("fail-fast");
        }

        // Where the corlib throws in a user program (#120).
        [RuntimeExport("dk_fail")]
        private static void Because(ExceptionKind kind, string reason)
        {
            RuntimeFailure.Throw(kind, reason ?? kind switch
            {
                ExceptionKind.IndexOutOfRange => "index out of range",
                ExceptionKind.NullReference => "null reference",
                ExceptionKind.Overflow => "overflow",
                ExceptionKind.DivideByZero => "division by zero",
                ExceptionKind.ArgumentOutOfRange => "argument out of range",
                _ => "fail-fast",
            });
        }
    }
}
