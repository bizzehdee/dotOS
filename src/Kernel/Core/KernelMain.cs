using System.Runtime.InteropServices;

namespace DotKernel.Core
{
    internal static class KernelMain
    {
        [UnmanagedCallersOnly(EntryPoint = "kmain")]
        private static void Run()
        {
            while (true)
            {
            }
        }
    }
}
