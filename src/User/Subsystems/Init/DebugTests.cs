using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The debug scenario (#61): the Debug subsystem on the machine's virtio console, and debug-app for the GDB outside to
    /// attach to. On x64 the test types the owner's answer on the machine's keyboard; elsewhere, with no keyboard driver yet,
    /// Init types it as a keyboard would.
    /// </summary>
    internal static class DebugTests
    {
        private const ulong EndedBit = 1;
        private const ulong RestartWaitNanoseconds = 30_000_000_000;
        private const ulong OtherBadge = 99;                   // one no component has
        private const ulong RetypeNanoseconds = 1_000_000_000;
        private const ulong ToldMilliseconds = 3_000;          // Debug looks for the app's end every 200 ms, then tells GDB

        public static bool Run(ProcessServiceProxy process, NativeApiProxy api, Endpoint processEndpoint, Endpoint consoleEndpoint, Endpoint deviceEndpoint,
            Endpoint apiEndpoint, Endpoint inputEndpoint)
        {
            var line = new DebugLine(process, processEndpoint, consoleEndpoint, deviceEndpoint, apiEndpoint);
            if (api == null || !line.Start())
                return false;
            var debug = line.Service;
            var ended = Notification.Create(out _);
            if (api.StartApp("debug-app", string.Empty, ended, out var app) != Status.Ok)
            {
                Debug.Print("debug: debug-app did not start");
                return false;
            }

            var source = Platform.Architecture == "x64" ? null : new InputProxy(inputEndpoint.ForSending(ServiceRoles.Source, out _));
            ulong bits;
            Status status;
            do
            {
                status = ended.Wait(RetypeNanoseconds, out bits);
                if (source != null && status != Status.Ok)
                {
                    Type(source, KeyCode.Y);
                    Type(source, KeyCode.Enter);
                }
            }
            while (status != Status.Ok || (bits & EndedBit) == 0);

            var ok = api.AppExitStatus(app, out var code) == Status.Ok && code == ChildProcess.KilledExitCode;
            Debug.Print(ok ? "debug: debug-app ended by its fault" : "debug: debug-app was not ended by its fault");
            Thread.Sleep(ToldMilliseconds);
            ok &= ALostDebuggerEndsItsApps(process, api, processEndpoint, apiEndpoint, debug);
            ok &= line.Stop();
            return ok;
        }

        // Init as a debugger, in developer mode by now: Process lists and opens apps for Debug's badge alone, each once, and
        // when Debug is lost its restart ends the app that was open, which nobody would ever let go on.
        private static bool ALostDebuggerEndsItsApps(ProcessServiceProxy process, NativeApiProxy api, Endpoint processEndpoint, Endpoint apiEndpoint, Supervised debug)
        {
            var debugger = new ProcessServiceProxy(processEndpoint.ForSending(IProcessService.DebugBadge, out _));
            var other = new ProcessServiceProxy(processEndpoint.ForSending(OtherBadge, out _));
            var ended = Notification.Create(out _);
            if (api.StartApp("debug-app", string.Empty, ended, out var app) != Status.Ok)
                return Check(false, "debug-app did not start again");
            var ok = Check(debugger.DebugApp(0, out var id, out var name) == Status.Ok && name == "debug-app", "Process did not list debug-app");
            ok &= Check(debugger.DebugApp(1, out _, out _) == Status.NotFound, "Process listed something that is no app");
            ok &= Check(other.DebugApp(0, out _, out _) == Status.MissingRights && other.DebugOpen(id, out _, out var address, out _) == Status.MissingRights && address == 0
                && other.EnableDebugging() == Status.MissingRights && other.DebugClose(id) == Status.MissingRights, "Process debugged for another caller");
            ok &= Check(debugger.Prepare("debug-app", string.Empty, 1, 0, 1, 1, 1, string.Empty, out _) == Status.MissingRights, "the debugger may start programs");
            ok &= Check(debugger.Kill(id) != Status.Ok, "the debugger may kill an app it has not opened");
            ok &= Check(debugger.DebugOpen(debug.Run.Id, out _, out address, out _) == Status.NotFound && address == 0, "Process opened a subsystem");
            ok &= Check(debugger.DebugOpen(id, out var handle, out address, out var heldAt) == Status.Ok && handle.IsValid && address != 0 && heldAt == 0, "Process did not open debug-app");
            ok &= Check(debugger.DebugOpen(id, out _, out address, out _) == Status.AlreadyExists && address == 0, "Process opened debug-app twice");
            // One that was started for it and that it has not opened yet.
            var starter = new NativeApiProxy(apiEndpoint.ForSending(INativeApi.DebugBadge, out _));
            ok &= Check(api.StartForDebugging("debug-app", string.Empty, out _) == Status.MissingRights && debugger.DebugStart(id) == Status.MissingRights,
                "an app was started for the debugger by another caller");
            ok &= Check(starter.StartApp("debug-app", string.Empty, Notification.Create(out _), out _) == Status.MissingRights, "the debugger started an app that runs");
            ok &= Check(starter.StartForDebugging("no-such-app", string.Empty, out _) != Status.Ok, "the debugger started what is not there");
            ok &= Check(starter.StartForDebugging("debug-app", string.Empty, out var held) == Status.Ok && held != 0 && held != id, "the debugger could not start debug-app");
            ok &= Check(debugger.DebugApp(1, out var listed, out _) == Status.Ok && listed == held, "Process did not list the app that is held");
            ok &= Check(debug.Kill() == Status.Ok, "Debug was not killed");
            ulong bits;
            while (ended.Wait(out bits) == Status.Ok && (bits & EndedBit) == 0)
            {
            }

            ok &= Check(api.AppExitStatus(app, out var code) == Status.Ok && code == ChildProcess.KilledExitCode, "debug-app outlived the lost debugger");
            var deadline = Clock.MonotonicNanoseconds + RestartWaitNanoseconds;
            while (debug.Restarts == 0 && Clock.MonotonicNanoseconds < deadline)
                Thread.Sleep(50);
            ok &= Check(debug.Restarts == 1, "Debug was not restarted");
            ok &= Check(debugger.DebugApp(0, out _, out _) == Status.NotFound, "the app that was held outlived the lost debugger");
            if (ok)
                Debug.Print("debug: a lost debugger's app was ended, and nobody else may debug");
            return ok;
        }

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("debug: " + failure);
            return condition;
        }

        internal static void Type(InputProxy source, KeyCode key)
        {
            source.Key(key, true);
            source.Key(key, false);
        }
    }
}
