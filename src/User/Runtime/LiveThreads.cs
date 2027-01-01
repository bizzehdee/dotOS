using System.Threading;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// How many threads run (#231). A process ends with its last thread; when only background threads are left, as those that tasks run on, the last other one ends it, with the code that
    /// <c>Main</c> gave. Threads made with raw system calls are not counted.
    /// </summary>
    internal static class LiveThreads
    {
        private static int s_foreground = 1;            // Main's
        private static int s_background;
        private static ulong s_code;

        public static void Count(bool isBackground, int change)
        {
            if (isBackground)
                Interlocked.Add(ref s_background, change);
            else
                Interlocked.Add(ref s_foreground, change);
        }

        /// <summary><c>Main</c> has returned.</summary>
        public static void EndMain(ulong code)
        {
            s_code = code;
            End(isBackground: false);
        }

        /// <summary>The last thing that a thread does in managed code.</summary>
        public static void End(bool isBackground)
        {
            if (isBackground)
            {
                Interlocked.Add(ref s_background, -1);
                return;
            }

            // One that ends at the same moment may be counted still: ending the process is right then, too.
            if (Interlocked.Add(ref s_foreground, -1) == 0 && Volatile.Read(ref s_background) != 0)
                Syscalls.ProcessExit(s_code);
        }
    }
}
