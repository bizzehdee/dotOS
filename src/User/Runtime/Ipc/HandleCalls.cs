using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Ipc
{
    public readonly partial struct Endpoint
    {
        /// <summary>A new endpoint, with every right on it; <paramref name="status"/> says why not, when the handle is 0.</summary>
        public static Endpoint Create(out Status status)
        {
            status = Syscalls.EndpointCreate(out var handle);
            return new Endpoint(status == Status.Ok ? handle : 0);
        }

        /// <summary>
        /// A copy of this capability with at most <paramref name="rights"/> and no badge (#56: to hand a server its own
        /// endpoint through another service).
        /// </summary>
        public Endpoint Duplicate(Rights rights, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, rights, 0, out var duplicate);
            return new Endpoint(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>
        /// A capability to send to this endpoint, marked with <paramref name="badge"/>, which the server sees with each call
        /// made through it (<see cref="IpcServer.CallerBadge"/>). It carries Send and Transfer, so it can be passed on.
        /// </summary>
        public Endpoint ForSending(ulong badge, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, Rights.Send | Rights.Transfer, badge, out var duplicate);
            return new Endpoint(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>
        /// As <see cref="ForSending"/>, and with Duplicate too (#55): for a holder that hands copies on, as Device gives each
        /// driver a copy of its badged capabilities to Input, Time and Console. Copies keep the badge.
        /// </summary>
        public Endpoint ForSharing(ulong badge, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, Rights.Send | Rights.Transfer | Rights.Duplicate, badge, out var duplicate);
            return new Endpoint(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>
        /// As <see cref="ForSharing"/>, and with Revoke (#67): for a holder that hands copies on and takes them back, as Device does
        /// with a driver's resources. Needs Revoke on this one.
        /// </summary>
        public Endpoint ForLending(ulong badge, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, Rights.Send | Rights.Transfer | Rights.Duplicate | Rights.Revoke, badge, out var duplicate);
            return new Endpoint(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>
        /// The rights this capability carries (#48); <see cref="Status.WrongType"/> when the handle names something other
        /// than an endpoint.
        /// </summary>
        public Status GetRights(out Rights rights)
        {
            rights = Rights.None;
            var status = Syscalls.CapInfo(Handle, out var info);
            if (status != Status.Ok)
                return status;
            if ((ObjectType)(info & 0xFF) != ObjectType.Endpoint)
                return Status.WrongType;
            rights = (Rights)((info >> 8) & (ulong)Rights.All);
            return Status.Ok;
        }

        /// <summary>
        /// A second capability to the same endpoint with at most <paramref name="rights"/>, keeping this one's badge (#48).
        /// Needs Duplicate on this one.
        /// </summary>
        public Endpoint Narrow(Rights rights, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, rights, 0, out var duplicate);
            return new Endpoint(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>Removes every capability made from this one, in every process (#48: how Init stops a service). Needs Revoke.</summary>
        public Status Revoke() => Syscalls.CapRevoke(Handle);

        /// <summary>
        /// Closes the endpoint itself now (#57; needs Receive): every queued and later call on it, through any capability,
        /// completes with <paramref name="reason"/>, <see cref="Status.DeviceRemoved"/> or <see cref="Status.PeerDied"/>.
        /// </summary>
        public Status Shut(Status reason) => Syscalls.EndpointShut(Handle, (ulong)reason);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    public readonly partial struct Notification
    {
        public static Notification Create(out Status status)
        {
            status = Syscalls.NotificationCreate(out var handle);
            return new Notification(status == Status.Ok ? handle : 0);
        }

        /// <summary><see cref="Status.PeerDied"/> when nobody can wait for it any more. 0 asks only that, and wakes nobody.</summary>
        public Status Signal(ulong bits) => Syscalls.NotifySignal(Handle, bits);

        /// <summary>
        /// A capability that may only signal this notification, and be passed on (#56): what to give a service that reports
        /// back, while this one keeps waiting.
        /// </summary>
        public Notification ForSignalling(out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, Rights.Signal | Rights.Transfer, 0, out var duplicate);
            return new Notification(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>As <see cref="ForSignalling(out Status)"/>, with bits that each signal through it sets besides its own (#218): so whoever waits knows which one it was.</summary>
        public Notification ForSignalling(ulong always, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, Rights.Signal | Rights.Transfer | Rights.Duplicate, always, out var duplicate);
            return new Notification(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>Waits until a bit is set and takes every set bit.</summary>
        public Status Wait(out ulong bits) => Syscalls.NotifyWait(Handle, 0, out bits);

        /// <summary>
        /// As <see cref="Wait(out ulong)"/>, waiting at most <paramref name="timeoutNanoseconds"/> (0: for ever, #53), then
        /// <see cref="Status.TimedOut"/>.
        /// </summary>
        public Status Wait(ulong timeoutNanoseconds, out ulong bits) => Syscalls.NotifyWait(Handle, 0, timeoutNanoseconds, out bits);

        /// <summary>Takes every set bit without waiting: <see cref="Status.WouldBlock"/> when none is set.</summary>
        public Status Poll(out ulong bits) => Syscalls.NotifyWait(Handle, 1, out bits);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    public readonly partial struct Capability
    {
        /// <summary>A child of this capability with at most <paramref name="rights"/> (#51: what Device gives a driver).</summary>
        public Capability Duplicate(Rights rights, out Status status)
        {
            status = Syscalls.CapDuplicate(Handle, rights, 0, out var duplicate);
            return new Capability(status == Status.Ok ? duplicate : 0);
        }

        /// <summary>Removes every capability made from this one, in every process, keeping this one (#51). Needs Revoke.</summary>
        public Status Revoke() => Syscalls.CapRevoke(Handle);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    public readonly unsafe partial struct MemoryObject
    {
        /// <summary>
        /// A copy of every byte of the object (#52: a platform driver reads the firmware tables), mapped read-only for the
        /// copy and unmapped again; null, with the reason, when it cannot be mapped.
        /// </summary>
        public byte[] ReadAll(out Status status)
        {
            status = Syscalls.CapInfo(Handle, out var info);
            var pages = info >> 32;
            if (status == Status.Ok && ((info & 0xFF) != (ulong)ObjectType.MemoryObject || pages == 0 || pages > int.MaxValue / PageHeap.PageBytes))
                status = Status.WrongType;
            if (status != Status.Ok)
                return null;
            var address = PageHeap.Reserve(pages);
            status = address == 0 ? Status.QuotaExceeded : Syscalls.MemMap(Handle, address, Rights.Read);
            if (status != Status.Ok)
            {
                if (address != 0)
                    PageHeap.Unreserve(address, pages);
                return null;
            }

            var bytes = new byte[(int)(pages * PageHeap.PageBytes)];
            var source = (byte*)address;
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = source[i];
            Syscalls.MemUnmap(Handle);
            PageHeap.Unreserve(address, pages);
            return bytes;
        }

        public Status Close() => Syscalls.CapClose(Handle);
    }
}
