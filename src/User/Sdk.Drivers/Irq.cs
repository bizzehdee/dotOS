using DotKernel.Abi;
using DotKernel.Hardware;
using DotKernel.Ipc;

namespace DotKernel.Drivers
{
    /// <summary>
    /// One interrupt for a driver (#53), whichever controller delivers it: a wired line from an <see cref="IrqHandler"/>,
    /// or an MSI made through the device's <see cref="DeviceGrant"/>. It arrives on a notification of its own. A driver
    /// waits on it from a thread of its own (<see cref="Wait(ulong)"/>), services the device, then
    /// <see cref="Acknowledge"/>s, which unmasks a wired line.
    /// </summary>
    public sealed class Irq
    {
        private const ulong Bit = 1;
        private const ulong RemovedBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly IrqHandler _handler;
        private readonly Notification _notification;
        private volatile bool _removed;

        private Irq(IrqHandler handler, Notification notification, bool isMsi, ulong address, uint data)
        {
            _handler = handler;
            _notification = notification;
            IsMsi = isMsi;
            MsiAddress = address;
            MsiData = data;
        }

        public bool IsMsi { get; }

        /// <summary>For an MSI: what the device must write, and where (<see cref="PciConfig.EnableMsi"/>).</summary>
        public ulong MsiAddress { get; }

        public uint MsiData { get; }

        /// <summary>A wired line: the Irq owns <paramref name="handler"/> from then on.</summary>
        public static Status FromLine(IrqHandler handler, out Irq irq) => Make(handler, false, 0, 0, out irq);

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

        /// <summary>
        /// Waits for the interrupt: <see cref="Status.Ok"/> when it came; <see cref="Status.DeviceRemoved"/> once its device is
        /// being removed (#57), which wakes a thread already waiting; anything else means the Irq is gone.
        /// </summary>
        public Status Wait() => Take(0);

        /// <summary>As <see cref="Wait()"/>, for at most <paramref name="milliseconds"/> (at least 1), then <see cref="Status.TimedOut"/>.</summary>
        public Status Wait(ulong milliseconds) =>
            Take(milliseconds == 0 ? 1 : milliseconds > ulong.MaxValue / NanosecondsPerMillisecond ? ulong.MaxValue : milliseconds * NanosecondsPerMillisecond);

        /// <summary>After servicing the device: unmasks a wired line; nothing for an MSI.</summary>
        public Status Acknowledge() => _handler.Acknowledge();

        /// <summary>
        /// Its device is being removed (#57; the SDK calls this before <see cref="IDriver.RemoveDevice"/>): every wait, now
        /// and later, returns <see cref="Status.DeviceRemoved"/>.
        /// </summary>
        internal void MarkRemoved()
        {
            _removed = true;
            _notification.Signal(RemovedBit);
        }

        /// <summary>Gives the interrupt up: the line is disabled, or the MSI freed.</summary>
        public void Close()
        {
            _handler.Close();
            _notification.Close();
        }

        private Status Take(ulong timeoutNanoseconds)
        {
            if (_removed)
                return Status.DeviceRemoved;
            var status = _notification.Wait(timeoutNanoseconds, out var bits);
            if (_removed || (status == Status.Ok && (bits & RemovedBit) != 0))
                return Status.DeviceRemoved;
            return status == Status.Ok && (bits & Bit) == 0 ? Status.WouldBlock : status;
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

            irq = new Irq(handler, notification, isMsi, address, data);
            return Status.Ok;
        }
    }
}
