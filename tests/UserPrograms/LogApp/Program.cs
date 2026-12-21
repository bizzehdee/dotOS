using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.LogApp
{
    /// <summary>
    /// Log and Config from inside an app (#60). It writes "log-app: greeting is hello" through its own writer, then waits up
    /// to 30 s for Init to set its greeting, and writes "log-app: greeting changed to &lt;value&gt;". It also checks that its
    /// writer cannot mint and that a count that is no int is refused. Exits 0 when all of that holds.
    /// </summary>
    public static class Program
    {
        private const ulong WaitNanoseconds = 30_000_000_000;

        public static int Main()
        {
            if (NativeApi.Log(out var log) != Status.Ok || NativeApi.Config(out var config) != Status.Ok)
            {
                Debug.Print("log-app: no Log writer or Config section");
                return 1;
            }

            var ok = config.Get("greeting", out var greeting) == Status.Ok && greeting == "hello";
            ok &= config.Get("count", out var count) == Status.Ok && count == "3";
            ok &= config.Set("count", "three") == Status.InvalidArgument && config.Set("count", "4") == Status.Ok;
            ok &= log.Mint("app.other", 0, out _) == Status.MissingRights;
            var changed = Notification.Create(out _);
            ok &= config.Watch(changed.ForSignalling(out _)) == Status.Ok;
            log.Write(LogLevel.Info, "log-app: greeting is " + greeting);

            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            var now = greeting;
            while (now == greeting && Clock.MonotonicNanoseconds < deadline)
            {
                changed.Wait(1_000_000_000, out _);
                config.Get("greeting", out now);
            }

            ok &= now != greeting;
            log.Write(LogLevel.Info, "log-app: greeting changed to " + now);
            Debug.Print(ok ? "log-app: wrote through its own writer, and its settings and their changes came through" : "log-app: failed");
            return ok ? 0 : 1;
        }
    }
}
