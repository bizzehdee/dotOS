using DotOS.Abi;
using DotOS.Hardware;
using DotOS.Ipc;

namespace DotOS.Drivers
{
    /// <summary>The real interrupt, arriving on a notification of its own. Not compiled into host tests.</summary>
    public abstract partial class Irq
    {
        private const ulong Bit = 1;
        private const ulong RemovedBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        /// <summary>A wired line: the Irq owns <paramref name="handler"/> from then on.</summary>
        public static Status FromLine(IrqHandler handler, out Irq irq) => Make(handler, false, 0, 0, out irq);

        /// <summary>The same, arriving as <paramref name="bits"/> of a notification that stays the caller's (#132).</summary>
        public static Status FromLine(IrqHandler handler, Notification notification, ulong bits, out Irq irq) => Bind(handler, notification, bits, false, 0, 0, out irq);

        /// <summary>
        /// A new MSI for the device <paramref name="grant"/> covers; <see cref="Status.NotImplemented"/> where the interrupt
        /// controller has none, <see cref="Status.QuotaExceeded"/> once the grant's MSIs are all taken.
        /// </summary>
        public static Status FromMsi(DeviceGrant grant, out Irq irq)
        {
            irq = null;
            var status = grant.CreateMsi(out var handler, out var address, out var data);
            return status == Status.Ok ? Make(handler, true, address, data, out irq) : status;
        }

        /// <summary>The same, arriving as <paramref name="bits"/> of a notification that stays the caller's (#72).</summary>
        public static Status FromMsi(DeviceGrant grant, Notification notification, ulong bits, out Irq irq)
        {
            irq = null;
            var status = grant.CreateMsi(out var handler, out var address, out var data);
            return status == Status.Ok ? Bind(handler, notification, bits, true, address, data, out irq) : status;
        }

        private static Status Bind(IrqHandler handler, Notification notification, ulong bits, bool isMsi, ulong address, uint data, out Irq irq)
        {
            irq = null;
            var status = handler.Bind(notification, bits);
            if (status == Status.Ok)
                irq = new Bound(handler, default, isMsi, address, data);
            else
                handler.Close();
            return status;
        }

        private static Status Make(IrqHandler handler, bool isMsi, ulong address, uint data, out Irq irq)
        {
            irq = null;
            var notification = Notification.Create(out var status);
            if (status != Status.Ok)
            {
                handler.Close();
                return status;
            }

            status = handler.Bind(notification, Bit);
            if (status != Status.Ok)
            {
                handler.Close();
                notification.Close();
                return status;
            }

            irq = new Bound(handler, notification, isMsi, address, data);
            return Status.Ok;
        }

        private sealed class Bound : Irq
        {
            private readonly IrqHandler _handler;
            private readonly Notification _notification;     // not valid when it arrives on the driver's
            private volatile bool _removed;

            public Bound(IrqHandler handler, Notification notification, bool isMsi, ulong address, uint data) : base(isMsi, address, data)
            {
                _handler = handler;
                _notification = notification;
            }

            public override Status Wait() => Take(0);

            public override Status Wait(ulong milliseconds) =>
                Take(milliseconds == 0 ? 1 : milliseconds > ulong.MaxValue / NanosecondsPerMillisecond ? ulong.MaxValue : milliseconds * NanosecondsPerMillisecond);

            public override Status Acknowledge() => _handler.Acknowledge();

            public override void Close()
            {
                _handler.Close();
                if (_notification.IsValid)
                    _notification.Close();
            }

            internal override void MarkRemoved()
            {
                _removed = true;
                if (_notification.IsValid)
                    _notification.Signal(RemovedBit);
            }

            private Status Take(ulong timeoutNanoseconds)
            {
                if (_removed)
                    return Status.DeviceRemoved;
                if (!_notification.IsValid)
                    return Status.InvalidHandle;
                var status = _notification.Wait(timeoutNanoseconds, out var bits);
                if (_removed || (status == Status.Ok && (bits & RemovedBit) != 0))
                    return Status.DeviceRemoved;
                return status == Status.Ok && (bits & Bit) == 0 ? Status.WouldBlock : status;
            }
        }
    }
}
