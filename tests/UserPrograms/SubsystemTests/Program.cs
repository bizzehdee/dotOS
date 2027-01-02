using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Tests.SubsystemTests
{
    /// <summary>
    /// The subsystem tests (#56). From Init: initial handles 3 Process, 4 Input (source, subscriber and admin), 5 Time
    /// (source), 6 Time (no role), 7 Console (admin), 8 and 9 Console as two apps have it. As Process's child: <c>child &lt;code&gt;</c> signals bit 2 of the
    /// notification it was granted and exits with that code; <c>wait</c> waits until killed; <c>crash</c> faults (#206);
    /// <c>hog</c> signals it once it has all the memory that it can get, and goes on trying.
    /// </summary>
    internal static class Program
    {
        private const ulong EndedBit = 1;
        private const ulong ChildBit = 2;
        private const ulong WaitNanoseconds = 3_000_000_000;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static string s_nothing = null;

        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "child")
            {
                new Notification(InitialHandles.Get(InitialHandles.FirstGrant)).Signal(ChildBit);
                return int.Parse(args[1]);
            }

            if (args.Length == 1 && args[0] == "hog")
                Hog(new Notification(InitialHandles.Get(InitialHandles.FirstGrant)));

            if (args.Length == 1 && args[0] == "crash")
                return s_nothing.Length;

            if (args.Length == 1 && args[0] == "wait")
            {
                var never = Notification.Create(out _);
                never.Wait(out _);
                return 1;
            }

            var process = new ProcessServiceProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            var input = new InputProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var time = new TimeProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var plainTime = new TimeProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3)));
            var console = new ConsoleProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 4)));

            var ok = ProcessTests.Run(process);
            ok &= InputTests.Run(input);
            ok &= TimeTests.Run(time, plainTime);
            ok &= ConsoleTests.Run(console, input);
            ok &= ConsoleTests.KeepsAppsApart(new ConsoleProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 5))),
                new ConsoleProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 6))), input);
            Debug.Print(ok ? "Process, Input, Time and Console all passed" : "failed");

            // The test device's thread serves for ever: end the whole process.
            CurrentProcess.Exit(ok ? 0 : 1);
            return 1;
        }

        // In ever smaller pieces, so that few capabilities hold all of it. Nothing on the heap: a program that cannot have an object ends.
        private static void Hog(Notification full)
        {
            const ulong largest = 16 * 1024;            // pages
            const ulong again = 16;
            const ulong pauseMilliseconds = 5;
            for (var pages = largest; pages > 0; pages /= 2)
            {
                while (Syscalls.MemCreate(pages, out _) == Status.Ok)
                {
                }
            }

            full.Signal(ChildBit);
            while (true)
            {
                if (Syscalls.MemCreate(again, out _) != Status.Ok)
                    Thread.Sleep(pauseMilliseconds);
            }
        }

        public static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("" + failure);
            return condition;
        }

        /// <summary>Waits up to 3 s for <paramref name="bit"/> of <paramref name="notification"/>.</summary>
        public static bool WaitFor(Notification notification, ulong bit)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (true)
            {
                var now = Clock.MonotonicNanoseconds;
                if (now >= deadline || notification.Wait(deadline - now, out var bits) != Status.Ok)
                    return false;
                if ((bits & bit) != 0)
                    return true;
            }
        }
    }

    internal static class ProcessTests
    {
        public static bool Run(ProcessServiceProxy process)
        {
            // A child given a notification signals it and exits with the code it was told.
            var signalled = Notification.Create(out _);
            var ok = Program.Check(Start(process, "child 3", signalled.ForSignalling(out _), out var id, out var ended) == Status.Ok, "Process could not start a child");
            ok &= Program.Check(Program.WaitFor(ended, 1), "the child's end was not signalled");
            ok &= Program.Check(process.ExitStatus(id, out var code) == Status.Ok && code == 3, "the child's exit code was not 3");
            ok &= Program.Check(signalled.Poll(out var bits) == Status.Ok && (bits & 2) != 0, "the child did not signal the notification it was granted");
            ok &= Program.Check(process.ExitStatus(id, out _) == Status.InvalidArgument, "a read exit status was kept");

            // A child that waits for ever is killed.
            ok &= Program.Check(Start(process, "wait", default, out var waiter, out var waiterEnded) == Status.Ok, "Process could not start a waiting child");
            ok &= Program.Check(process.Kill(waiter) == Status.Ok, "Process could not kill its child");
            ok &= Program.Check(Program.WaitFor(waiterEnded, 1), "the killed child's end was not signalled");
            ok &= Program.Check(process.ExitStatus(waiter, out var killed) == Status.Ok && killed == ChildProcess.KilledExitCode, "the killed child's code was not the killed code");

            // Refusals.
            ok &= Program.Check(process.Prepare("no-such-program", string.Empty, 0, 0, 0, 0, 0, string.Empty, out _) == Status.NotFound, "a missing program was prepared");
            ok &= Program.Check(process.Prepare("subsystem-tests", "child 0", 0, 0, 0, 0, 0, "posix", out var posix) == Status.Ok, "a start could not be prepared");
            var refused = Notification.Create(out _);
            ok &= Program.Check(process.Run(posix, refused.ForSignalling(out _), out _) != Status.Ok, "a native program was started as posix");
            ok &= Program.Check(process.ExitStatus(0x1_0001, out _) == Status.InvalidArgument, "another caller's or a made-up process was read");
            ok &= Program.Check(process.Kill(0x1_0001) == Status.InvalidArgument, "a made-up process was killed");
            // What programs use is for the shell alone (#215).
            ok &= Program.Check(process.Running(0, out _, out var seen) == Status.MissingRights && seen.Length == 0
                && process.Use(IProcessService.Pool, QuotaPart.Memory, out var limit, out _, out _) == Status.MissingRights && limit == 0, "a caller without the badge saw what programs use");
            if (ok)
                Debug.Print("Process started, granted to, waited for and killed children, and refused the rest");
            return ok;
        }

        // subsystem-tests again, with `arguments`, `grant` (if any) as its first handle, and `ended` signalled at its end.
        private static Status Start(ProcessServiceProxy process, string arguments, Notification grant, out ulong id, out Notification ended)
        {
            id = 0;
            ended = Notification.Create(out var status);
            ulong spawn = 0;
            if (status == Status.Ok)
                status = process.Prepare("subsystem-tests", arguments, 0, 0, 0, 0, 0, SubsystemNote.Native, out spawn);
            if (status == Status.Ok && grant.IsValid)
                status = process.Grant(spawn, new Capability(grant.Handle), Rights.Signal);
            if (status == Status.Ok)
                status = process.Run(spawn, ended.ForSignalling(out _), out id);
            return status;
        }
    }
}
