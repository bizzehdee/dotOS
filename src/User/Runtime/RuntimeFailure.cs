using System;
using System.Collections.Generic;
using Internal.Runtime.CompilerHelpers;
using DotOS.User.Runtime;
using DotOS.User.Runtime.Exceptions;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// Where the shared runtime helpers (src/Kernel/Core/Rt) go when they cannot carry on, in a user program (#30): the
    /// reason is logged and the whole process ends with <see cref="ExitCodes.RuntimeFailure"/> (#44), as an unhandled
    /// exception ends a .NET process; its other threads may hold locks the failing one never let go. The kernel's own
    /// version panics instead.
    /// </summary>
    internal static class RuntimeFailure
    {
        public static void Now(string reason)
        {
            Debug.Print(reason);
            Syscalls.ProcessExit(ExitCodes.RuntimeFailure);
        }

        /// <summary>Throws the exception of that kind (#120). A reason of null leaves it its own message.</summary>
        public static void Throw(ExceptionKind kind, string reason, string firstLabel = null, ulong firstType = 0, string secondLabel = null, ulong secondType = 0)
        {
            if (kind == ExceptionKind.Fatal)
                Now(reason);
            throw Make(kind, reason);
        }

        private static Exception Make(ExceptionKind kind, string reason) => kind switch
        {
            ExceptionKind.Argument => new ArgumentException(reason),
            ExceptionKind.ArgumentNull => new ArgumentNullException(null, reason),
            ExceptionKind.ArgumentOutOfRange => new ArgumentOutOfRangeException(null, reason),
            ExceptionKind.InvalidOperation => new InvalidOperationException(reason),
            ExceptionKind.NotSupported => new NotSupportedException(reason),
            ExceptionKind.PlatformNotSupported => new PlatformNotSupportedException(reason),
            ExceptionKind.NotImplemented => new NotImplementedException(reason),
            ExceptionKind.IndexOutOfRange => new IndexOutOfRangeException(reason),
            ExceptionKind.Format => new FormatException(reason),
            ExceptionKind.Overflow => new OverflowException(reason),
            ExceptionKind.DivideByZero => new DivideByZeroException(reason),
            ExceptionKind.InvalidCast => new InvalidCastException(reason),
            ExceptionKind.ArrayTypeMismatch => new ArrayTypeMismatchException(reason),
            ExceptionKind.NullReference => new NullReferenceException(reason),
            ExceptionKind.OutOfMemory => ExceptionDispatch.OutOfMemory,
            ExceptionKind.KeyNotFound => new KeyNotFoundException(reason),
            _ => new Exception(reason),
        };

        public static void WithTypes(string reason, string firstLabel, ulong firstType, string secondLabel = null, ulong secondType = 0) =>
            Now(reason);
    }
}
