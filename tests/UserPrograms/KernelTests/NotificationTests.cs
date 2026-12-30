using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// Notifications (#36), between two copies of this program sharing the notification the kernel granted as initial
    /// handle 3, the signaller's badged 0x100; and an IRQ delivered as a notification.
    /// </summary>
    internal static class NotificationTests
    {
        private const ulong SignallerBadge = 0x100;
        private const int Shared = 3;

        public static int Waiter()
        {
            var notification = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotifySignal, out _, notification, 1) == Status.MissingRights,
                "notify-waiter: a signal without Signal was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, 0) == Status.InvalidHandle, "notify-waiter: a wait on handle 0 was accepted");

            // Bits 1, 2 and 4, then 8, each with the badge: however the signals and waits interleave.
            ulong seen = 0;
            while (ok && (seen & 0x10F) != 0x10F)
            {
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var word, notification) == Status.Ok, "notify-waiter: a wait failed");
                ok &= Kernel.Check((word & SignallerBadge) != 0, "notify-waiter: a signal came without the signaller's badge");
                seen |= word;
            }

            // A timed wait (#53): nothing pending times out, a pending bit is taken at once, and non-blocking still says so.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var own) == Status.Ok, "notify-waiter: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, own, 0, TimeoutNanoseconds) == Status.TimedOut,
                "notify-waiter: a timed wait with nothing pending did not time out");
            Kernel.Call(SyscallNumber.NotifySignal, out _, own, 4);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var pending, own, 0, TimeoutNanoseconds) == Status.Ok && pending == 4,
                "notify-waiter: a timed wait missed a pending bit");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, own, 1) == Status.WouldBlock, "notify-waiter: a non-blocking wait blocked");
            ok &= EndsWithItsLastWaiter() & AnEmptySignalWakesNobody();
            Debug.Print(ok ? "notify: every signal arrived with its badge" : "notify: failed");
            return ok ? 0 : 1;
        }

        private const ulong TimeoutNanoseconds = 20_000_000;

        private static ulong s_waited;
        private static ulong s_woken;

        // A service asks that way whether an app is still there, several times a second (#218).
        private static bool AnEmptySignalWakesNobody()
        {
            Kernel.Call(SyscallNumber.NotificationCreate, out s_waited);
            var waiter = Thread.Start(() => Kernel.Call(SyscallNumber.NotifyWait, out s_woken, s_waited));
            Thread.Sleep(50);
            var ok = Kernel.Check(waiter != null && Kernel.Call(SyscallNumber.NotifySignal, out _, s_waited, 0) == Status.Ok, "notify-waiter: an empty signal failed");
            Thread.Sleep(50);
            Kernel.Call(SyscallNumber.NotifySignal, out _, s_waited, 4);
            waiter?.Join();
            return ok & Kernel.Check(s_woken == 4, "notify-waiter: an empty signal woke a waiter");
        }

        // Whoever only signals learns that nobody can wait any more (#184): a service sweeps what belongs to those that ended by that.
        private static bool EndsWithItsLastWaiter()
        {
            Kernel.Call(SyscallNumber.NotificationCreate, out var first);
            Kernel.Call(SyscallNumber.CapDuplicate, out var second, first, (ulong)Rights.Wait);
            Kernel.Call(SyscallNumber.CapDuplicate, out var signaller, first, (ulong)Rights.Signal);
            var ok = Kernel.Check(second != 0 && signaller != 0, "notify-waiter: CapDuplicate failed");
            if (!ok)
                return false;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, first) == Status.Ok && Kernel.Call(SyscallNumber.NotifySignal, out _, signaller, 0) == Status.Ok,
                "notify-waiter: a signal failed though somebody could wait");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, second) == Status.Ok && Kernel.Call(SyscallNumber.NotifySignal, out _, signaller, 0) == Status.PeerDied,
                "notify-waiter: a signal nobody can wait for was accepted");
            return ok;
        }

        public static int Signaller()
        {
            var notification = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out _, notification) == Status.MissingRights,
                "notify-signaller: a wait without Wait was accepted");
            for (ulong bit = 1; bit <= 8; bit <<= 1)
            {
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifySignal, out _, notification, bit) == Status.Ok, "notify-signaller: a signal failed");
                Syscalls.Yield();
            }

            return ok ? 0 : 1;
        }

        // The kernel granted an IrqHandler for the serial port's receive interrupt; the test types once this prints.
        public static int Irq()
        {
            var irq = Kernel.InitialHandle(Shared);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var notification) == Status.Ok, "irq: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IrqAck, out _, notification) == Status.WrongType, "irq: IrqAck took a notification");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IrqBind, out _, irq, notification, 2) == Status.Ok, "irq: IrqBind failed");
            Debug.Print("irq: waiting");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var word, notification) == Status.Ok && word == 2,
                "irq: the wait did not return the bound bit");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IrqAck, out _, irq) == Status.Ok, "irq: IrqAck failed");
            Debug.Print(ok ? "irq: the interrupt arrived as notification bit 2" : "irq: failed");
            return ok ? 0 : 1;
        }
    }
}
