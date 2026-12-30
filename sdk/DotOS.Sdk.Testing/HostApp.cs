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

        public static EventLoop Loop => s_loop.Value ??= new EventLoop(() => Clock.MonotonicNanoseconds);

        public static void Use(EventLoop loop) => s_loop.Value = loop;

        public static bool StartThread(Action work)
        {
            new Thread(() => work()) { IsBackground = true }.Start();
            return true;
        }
    }
}
