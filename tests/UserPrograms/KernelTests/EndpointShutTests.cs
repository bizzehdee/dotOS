using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// EndpointShut (#57), in one process:
    /// - it is refused through a capability without Receive, and with a reason other than DeviceRemoved or PeerDied;
    /// - a Send queued on the endpoint, and every later Send and Recv, complete with the reason;
    /// - closing the endpoint's last capability afterwards keeps that reason;
    /// - shutting with PeerDied gives PeerDied.
    /// </summary>
    internal static unsafe class EndpointShutTests
    {
        private static Status s_queued = Status.Ok;

        public static int Run()
        {
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var endpoint) == Status.Ok, "endpoint-shut: EndpointCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var sender, endpoint, (ulong)(Rights.Send | Rights.Transfer)) == Status.Ok,
                "endpoint-shut: CapDuplicate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointShut, out _, sender, (ulong)Status.DeviceRemoved) == Status.MissingRights,
                "endpoint-shut: a capability without Receive shut the endpoint");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointShut, out _, endpoint, (ulong)Status.InvalidArgument) == Status.InvalidArgument,
                "endpoint-shut: a reason other than DeviceRemoved or PeerDied was accepted");

            // A Send that waits for a receiver, then the shut.
            var waiter = Thread.Start(() => s_queued = Ipc.Send(sender, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0));
            Thread.Sleep(100);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointShut, out _, endpoint, (ulong)Status.DeviceRemoved) == Status.Ok, "endpoint-shut: the shut was refused");
            waiter.Join();
            ok &= Kernel.Check(s_queued == Status.DeviceRemoved, "endpoint-shut: the queued Send ended with " + ((ulong)s_queued).ToString());
            ok &= Kernel.Check(Ipc.Send(sender, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0) == Status.DeviceRemoved, "endpoint-shut: a later Send did not end with DeviceRemoved");
            ok &= Kernel.Check(Ipc.Receive(endpoint, out _) == Status.DeviceRemoved, "endpoint-shut: a later Recv did not end with DeviceRemoved");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, endpoint) == Status.Ok
                && Ipc.Send(sender, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0) == Status.DeviceRemoved, "endpoint-shut: closing the last Receive capability changed the reason");

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.EndpointCreate, out var second) == Status.Ok
                && Kernel.Call(SyscallNumber.EndpointShut, out _, second, (ulong)Status.PeerDied) == Status.Ok
                && Ipc.Send(second, MessageInfo.Make(1, 0, 0), 0, 0, 0, 0) == Status.PeerDied, "endpoint-shut: shutting with PeerDied did not give PeerDied");

            if (ok)
                Debug.Print("endpoint-shut: queued and later calls ended with the reason the server gave");
            return ok ? 0 : 1;
        }
    }
}
