namespace DotKernel.Core.Debug
{
    /// <summary>The kernel's panic, for dual-compiled code on the host: a panic throws instead of stopping.</summary>
    internal static class Panic
    {
        public static void Now(string reason) => throw new KernelPanicException(reason);
    }

    internal sealed class KernelPanicException(string reason) : Exception(reason);
}
