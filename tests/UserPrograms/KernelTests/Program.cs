using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The M7 kernel tests that run in user mode, one per argument (#33 on). Each prints what it checks and returns 0 when
    /// everything held, 1 otherwise; the kernel's scenario checks the exit code.
    /// </summary>
    internal static unsafe class Program
    {
        private static int Main(string[] args)
        {
#if DEBUG
            Debug.Print("this is a debug build");
#endif
            if (args.Length >= 1 && args[0] == "hardware")
                return HardwareTests.Run(args);
            if (args.Length == 2 && args[0] == "dma")
                return DmaTests.Run(args);
            if (Arguments.Are("ioports"))
                return IoPortTests.Run();
            if (args.Length >= 1 && args[0] == "driver-sdk")
                return DriverSdkTests.Run(args);
            if (args.Length >= 1 && args[0] == "hardware-withdrawn")
                return HardwareTests.Withdrawn(args);
            if (Arguments.Are("ioports-denied"))
                return IoPortTests.Denied();
            if (Arguments.Are("ioports-withdrawn"))
                return IoPortTests.Withdrawn();
            if (Arguments.Are("syscall-statuses"))
                return SyscallStatusTests.Run();
            if (Arguments.Are("endpoint-shut"))
                return EndpointShutTests.Run();
            if (Arguments.Are("debug-calls"))
                return DebugCallTests.Run();
            if (Arguments.Are("debug-write"))
                return DebugWriteTests.Run();
            if (Arguments.Are("debug-step"))
                return StepTests.Run();
            if (Arguments.Are("runtime alpha  beta"))
                return RuntimeTests.Run(args);
            if (Arguments.Are("runtime-overflow"))
                return RuntimeTests.Overflow();
            if (Arguments.Are("suspend-stress"))
                return ControlTests.SuspendStress();
            if (Arguments.Are("kill-suspended"))
                return ControlTests.KillWhileSuspending();
            if (Arguments.Are("ipcgen-server"))
                return GeneratedIpcTests.Server();
            if (Arguments.Are("ipcgen-client"))
                return GeneratedIpcTests.Client();
            if (Arguments.Are("bcl"))
                return BclTests.Run();
            if (Arguments.Are("crypto"))
                return BclTests.Crypto();
            if (Arguments.Are("bcl-hash"))
                return BclTests.Hash();
            if (Arguments.Are("exit-failure"))
                return BclTests.ExitOnFailure();
            if (Arguments.Are("exit-code"))
                return BclTests.ExitWithCode();
            if (Arguments.Are("tasks"))
                return TaskTests.Run();
            if (Arguments.Are("tasks-few"))
                return TaskTests.Few();
            if (Arguments.Are("tasks-left"))
                return TaskTests.LeftBehind();
            if (Arguments.Are("tasks-async-void"))
                return TaskTests.AsyncVoid();
            if (Arguments.Are("tasks-speed"))
                return TaskTests.Speed();
            if (Arguments.Are("exceptions"))
                return ExceptionTests.Run();
            if (Arguments.Are("exceptions-memory"))
                return ExceptionTests.OutOfMemory();
            if (args.Length == 2 && args[0] == "exceptions-unhandled")
                return ExceptionTests.Unhandled(args[1]);
            if (Arguments.Are("gc"))
                return GcTests.Run();
            if (Arguments.Are("gc-short"))
                return GcTests.RunShort();
            if (Arguments.Are("gc-interrupted"))
                return GcTests.Interrupted();
            if (Arguments.Are("gc-many"))
                return GcTests.Many();
            if (Arguments.Are("gc-speed"))
                return GcTests.Speed();
            if (Arguments.Are("gc-stress"))
                return GcTests.Stress();
            if (Arguments.Are("caps"))
                return CapabilityTests.Run();
            if (Arguments.Are("revoke"))
                return RevokeTests.Run();
            if (Arguments.Are("ipc-server"))
                return IpcTests.Server();
            if (Arguments.Are("ipc-client"))
                return IpcTests.Client();
            if (Arguments.Are("pingpong-server"))
                return IpcTests.PingServer();
            if (Arguments.Are("pingpong-client"))
                return IpcTests.PingClient();
            if (Arguments.Are("lend-server"))
                return LendingTests.Server();
            if (Arguments.Are("lend-client"))
                return LendingTests.Client();
            if (Arguments.Are("lend-exit-server"))
                return LendingTests.ExitServer();
            if (Arguments.Are("lend-exit-client"))
                return LendingTests.ExitClient();
            if (Arguments.Are("pd-server"))
                return DeathTests.PeerDiedServer();
            if (Arguments.Are("pd-client"))
                return DeathTests.PeerDiedClient();
            if (Arguments.Are("drop-server"))
                return DeathTests.DropServer();
            if (Arguments.Are("drop-client"))
                return DeathTests.DropClient();
            if (Arguments.Are("death-server"))
                return DeathTests.DeathServer();
            if (Arguments.Are("death-client"))
                return DeathTests.DeathClient();
            if (Arguments.Are("storm-server"))
                return DeathTests.StormServer();
            if (Arguments.Are("chain-server"))
                return DeathTests.ChainServer();
            if (Arguments.Are("storm-client"))
                return DeathTests.StormClient();
            if (Arguments.Are("exception"))
                return ControlTests.Exception();
            if (Arguments.Are("suspend"))
                return ControlTests.Suspend();
            if (Arguments.Are("futex"))
                return ControlTests.Futex();
            if (Arguments.Are("notify-waiter"))
                return NotificationTests.Waiter();
            if (Arguments.Are("notify-signaller"))
                return NotificationTests.Signaller();
            if (Arguments.Are("irq"))
                return NotificationTests.Irq();
            if (Arguments.Are("mem-sender"))
                return MemoryTests.Sender();
            if (Arguments.Are("mem-receiver"))
                return MemoryTests.Receiver();
            if (Arguments.Are("threads"))
                return ProcessTests.Threads();
            if (Arguments.Are("spawn"))
                return ProcessTests.Spawn();
            if (Arguments.Are("quota"))
                return QuotaTests.Run();
            Debug.Print("kernel-tests: unknown test");
            return 2;
        }
    }
}
