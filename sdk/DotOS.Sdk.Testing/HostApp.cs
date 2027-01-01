global using Lock = System.Threading.Lock;
using System;
using System.Threading;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>The app's loop on the host (#218). Each <see cref="DotOS.Sdk.Testing.HostApi"/> has one, and it follows the test, as <see cref="InitialHandles"/> does.</summary>
    internal static class AppPlatform
    {
        private static readonly AsyncLocal<EventLoop> s_loop = new();
        private static readonly AsyncLocal<ManualResetEventSlim> s_mayWork = new();

        public static EventLoop Loop => s_loop.Value ??= new EventLoop(() => Clock.MonotonicNanoseconds);

        /// <param name="mayWork">Background work begins once this is set.</param>
        public static void Use(EventLoop loop, ManualResetEventSlim mayWork)
        {
            s_loop.Value = loop;
            s_mayWork.Value = mayWork;
        }

        /// <summary>It serves every test, so that nothing of this one goes with it.</summary>
        public static bool StartBackground(Action work)
        {
            new Thread(() => work()) { IsBackground = true }.UnsafeStart();
            return true;
        }

        public static bool StartThread(Action work)
        {
            var mayWork = s_mayWork.Value;
            new Thread(() =>
            {
                mayWork?.Wait();
                work();
            }) { IsBackground = true }.Start();
            return true;
        }
    }
}
