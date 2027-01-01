using System;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace Internal.Runtime.Threading
{
    /// <summary>What tasks need of the user runtime (#231). The kernel has none of it, so that nothing there can use a task without failing to link.</summary>
    internal static class Host
    {
        /// <summary>On a thread that does not keep the program alive. False when there can be no more threads.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_start_background")]
        public static extern bool StartBackground(Action start);

        /// <summary>Sleeps while the word is <paramref name="expected"/>, until <see cref="Wake"/> or for so many nanoseconds; 0 is for ever. False when the time is over.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sleep_on")]
        public static extern bool SleepOn(ref int word, int expected, ulong nanoseconds);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_wake")]
        public static extern void Wake(ref int word, int threads);

        /// <summary>Nanoseconds since the machine started.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_now")]
        public static extern ulong Now();
    }
}
