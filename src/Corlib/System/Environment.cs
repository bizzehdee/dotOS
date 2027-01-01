using System.Runtime;
using System.Runtime.CompilerServices;

namespace System
{
    /// <summary>What a program can ask about the machine it runs on (#229).</summary>
    public static class Environment
    {
        /// <summary>
        /// How many threads can run at the same moment: the CPUs that were on when the program first asked. It stays the same while the
        /// program runs, as in .NET, so that what was sized by it still fits.
        /// </summary>
        public static int ProcessorCount => CountProcessors();

        // The user runtime's. The kernel has the corlib too, and never asks here.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_processor_count")]
        private static extern int CountProcessors();
    }
}
