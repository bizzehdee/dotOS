using System;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>What <see cref="EventLoop"/> needs of the system. The host tests have another (#218).</summary>
    internal static class AppPlatform
    {
        private static readonly EventLoop s_loop = new EventLoop(() => Clock.MonotonicNanoseconds);

        public static EventLoop Loop => s_loop;

        public static bool StartThread(Action work) => Thread.Start(work) != null;

        /// <summary>One that the app does not wait for when it ends.</summary>
        public static bool StartBackground(Action work) => Thread.StartBackground(work) != null;
    }
}
