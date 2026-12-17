using System.Runtime.InteropServices;
using DotKernel.User.Runtime;

namespace DotKernel.Init
{
    /// <summary>
    /// Init (M6 #30): says it runs in user mode, then ends. With the argument <c>crash</c> (the <c>init-crash</c> test,
    /// #31) it dereferences null on purpose instead, which must end Init and leave the kernel running.
    /// </summary>
    internal static class Program
    {
        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static Holder s_nothing = null;

        [UnmanagedCallersOnly(EntryPoint = "dk_app_main")]
        private static int Main()
        {
            Debug.Print("hello from user mode");
            if (Arguments.Are("crash"))
            {
                Debug.Print("crashing on purpose");
                return s_nothing.Value;
            }

            return 0;
        }

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
