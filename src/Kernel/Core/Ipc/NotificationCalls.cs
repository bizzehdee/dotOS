using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;

namespace DotKernel.Core.Ipc
{
    /// <summary>The notification and IRQ calls (#36): NotificationCreate, NotifySignal, NotifyWait, IrqBind, IrqAck.</summary>
    internal static class NotificationCalls
    {
        private const Rights NotificationRights = Rights.Signal | Rights.Wait | Rights.Duplicate | Rights.Transfer | Rights.Revoke;

        [KernelAllocates]
        public static Status Create(KernelThread self, out ulong handle)
        {
            var quota = self.Process.Quota;
            if (quota != null && !quota.TryCharge(Charges.SmallObject, 0))
            {
                handle = 0;
                return Status.QuotaExceeded;
            }

            var notification = new Notification();
            if (quota != null)
                notification.AttachCharge(quota, Charges.SmallObject, 0);
            var status = CapabilityTree.Grant(self.Process.Capabilities, notification, NotificationRights, 0, out handle);
            notification.Release();
            return status;
        }

        /// <summary>
        /// ORs <paramref name="bits"/> and the capability's badge into the word. <see cref="Status.PeerDied"/> when nobody can wait for them any more (#184); a thread that
        /// waits already gets them all the same. With 0 it changes nothing, and only gives that answer.
        /// </summary>
        public static Status Signal(KernelThread self, ulong handle, ulong bits)
        {
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Notification, Rights.Signal, out var target, out _, out var badge);
            if (status != Status.Ok)
                return status;
            var notification = (Notification)target;
            // 0 only asks whether anybody is there, and wake nobody (#218).
            if (bits != 0)
                notification.Signal(bits | badge);
            status = notification.IsAbandoned ? Status.PeerDied : Status.Ok;
            target.Release();
            return status;
        }

        /// <summary>
        /// NotifyWait(handle, flags, timeout): bit 0 of <paramref name="flags"/> returns <see cref="Status.WouldBlock"/> instead
        /// of waiting; otherwise it waits at most <paramref name="timeout"/> nanoseconds (0: for ever, #53), then gives
        /// <see cref="Status.TimedOut"/>.
        /// </summary>
        public static Status Wait(KernelThread self, ulong handle, ulong flags, ulong timeout, out ulong word)
        {
            word = 0;
            if ((flags & ~WaitNonBlocking) != 0)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.Notification, Rights.Wait, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var deadline = timeout == 0 ? 0 : (long)Clock.Nanoseconds + (long)(timeout < MaxTimeout ? timeout : MaxTimeout);
            status = ((Notification)target).Wait(self, (flags & WaitNonBlocking) == 0, deadline, out word);
            target.Release();
            return status;
        }

        private const ulong WaitNonBlocking = 1;

        // As FutexWait's: far beyond any clock reading, so the deadline cannot overflow.
        private const ulong MaxTimeout = 1UL << 62;

        [KernelAllocates]
        public static Status Bind(KernelThread self, ulong irq, ulong notification, ulong bits)
        {
            var table = self.Process.Capabilities;
            var status = table.Lookup(irq, ObjectType.IrqHandler, Rights.Bind, out var handler, out _, out _);
            if (status != Status.Ok)
                return status;
            status = table.Lookup(notification, ObjectType.Notification, Rights.Signal, out var target, out _, out _);
            if (status == Status.Ok)
            {
                status = bits == 0 ? Status.InvalidArgument : ((IrqHandler)handler).Bind((Notification)target, bits);
                target.Release();
            }

            handler.Release();
            return status;
        }

        public static Status Acknowledge(KernelThread self, ulong irq)
        {
            var status = self.Process.Capabilities.Lookup(irq, ObjectType.IrqHandler, Rights.Bind, out var handler, out _, out _);
            if (status != Status.Ok)
                return status;
            status = ((IrqHandler)handler).Acknowledge();
            handler.Release();
            return status;
        }
    }
}
