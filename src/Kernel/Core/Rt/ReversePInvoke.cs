using System.Runtime;

namespace DotKernel.Core.Rt
{
    // ILC calls these on entry to and exit from every [UnmanagedCallersOnly] method, to move the thread
    // into and out of managed mode for the GC. The kernel has no GC to synchronise with (plan D4), so
    // they do nothing.
    internal static class ReversePInvoke
    {
        [RuntimeExport("RhpReversePInvoke")]
        private static void Enter(nint frame)
        {
        }

        [RuntimeExport("RhpReversePInvokeReturn")]
        private static void Return(nint frame)
        {
        }
    }
}
