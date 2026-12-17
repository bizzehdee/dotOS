using DotKernel.User.Runtime;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// Where the shared runtime helpers (src/Kernel/Core/Rt) go when they cannot carry on, in a user program (#30): the
    /// reason is logged and the thread ends with <see cref="ExitCodes.RuntimeFailure"/>. The kernel's own version
    /// panics instead.
    /// </summary>
    internal static class RuntimeFailure
    {
        public static void Now(string reason)
        {
            Debug.Print(reason);
            Syscalls.ThreadExit(ExitCodes.RuntimeFailure);
        }

        public static void WithTypes(string reason, string firstLabel, ulong firstType, string secondLabel = null, ulong secondType = 0) =>
            Now(reason);
    }
}
