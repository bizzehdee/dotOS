using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// One interrupt line delivered as a notification (#36). Bound (IrqBind), the line's interrupt signals the bound bits.
    /// It also masks a level-triggered line, which the owner's acknowledge (IrqAck), after servicing its device, unmasks,
    /// so that the device does not interrupt again for the same cause. The kernel creates these: in M9 the Device
    /// subsystem receives them; in M7 only kernel test scenarios hand them out. Its last reference disables the line.
    /// Handlers can share a level-triggered line (#65): each is signalled, since any of their devices may have raised it, and
    /// the line is unmasked once each has acknowledged or gone.
    /// </summary>
    internal sealed unsafe class IrqHandler : KernelObject
    {
        private const int MaxBound = 16;

        // Bound handlers by slot, for the interrupt path (no allocation there), under s_lock; made at the first bind.
        private static IrqHandler[] s_bound;
        private static SpinLock s_lock;

        // MSIs are allocated and freed one at a time (#54), so no controller's allocator needs a lock of its own.
        private static SpinLock s_msiLock;

        private Notification _notification;
        private ulong _bits;
        private bool _registered;
        private int _masked;
        private bool _pending;                      // the interrupt being handled is still to be signalled
        private bool _carved;
        private bool _msi;
        private Hardware.DeviceGrant _grant;        // an MSI counted against a device's grant (#53)

        [KernelAllocates]
        public IrqHandler(IrqLine line) => Line = line;

        /// <summary>
        /// A handler for a wired line carved from the hardware root (#54); null when the kernel or another handler has it, unless
        /// both ask for a <paramref name="shared"/> line.
        /// </summary>
        [KernelAllocates]
        public static IrqHandler TryCarve(IrqLine line, bool shared)
        {
            if (!Hardware.HardwareRegistry.TryTakeLine(line.Number, line.Polarity == IrqPolarity.ActiveLow, shared))
                return null;
            return new IrqHandler(line) { _carved = true };
        }

        /// <summary>
        /// A handler for a new MSI (#54) for the device with requester id <paramref name="deviceId"/>, with the address and
        /// data it must write; null, with <paramref name="refused"/> saying why, where the controller has none to give
        /// (<see cref="Status.NotImplemented"/>) or <paramref name="grant"/>, when given, has no MSI left (#53,
        /// <see cref="Status.QuotaExceeded"/>).
        /// </summary>
        [KernelAllocates]
        public static IrqHandler TryCreateMsi(uint deviceId, Hardware.DeviceGrant grant, out ulong address, out uint data, out Status refused)
        {
            address = 0;
            data = 0;
            refused = Status.QuotaExceeded;
            if (grant != null && !grant.TryTakeMsi())
                return null;
            var state = SpinLock.Acquire(ref s_msiLock);
            var allocated = HalIrq.TryAllocateMsi(deviceId, out var number, out address, out data);
            SpinLock.Release(ref s_msiLock, state);
            if (allocated && grant != null && !grant.TryOpenForMsis(address))
            {
                state = SpinLock.Acquire(ref s_msiLock);
                HalIrq.FreeMsi(number);
                SpinLock.Release(ref s_msiLock, state);
                grant.ReturnMsi();
                return null;
            }

            if (!allocated)
            {
                grant?.ReturnMsi();
                refused = Status.NotImplemented;
                return null;
            }

            refused = Status.Ok;

            grant?.AddReference();
            return new IrqHandler(new IrqLine(number, IrqTrigger.Edge, IrqPolarity.ActiveHigh)) { _msi = true, _grant = grant };
        }

        public override ObjectType Type => ObjectType.IrqHandler;

        public IrqLine Line { get; }

        /// <summary>Interrupts delivered as signals.</summary>
        public long Signals;

        /// <summary>Binds the line to <paramref name="notification"/>'s <paramref name="bits"/>, replacing any earlier binding, and enables it.</summary>
        [KernelAllocates]
        public Status Bind(Notification notification, ulong bits)
        {
            var table = new IrqHandler[MaxBound];
            var state = SpinLock.Acquire(ref s_lock);
            if (s_bound == null)
                s_bound = table;
            else
                Kernel.Free(table);
            var slot = -1;
            for (var i = 0; i < MaxBound; i++)
            {
                if (s_bound[i] == this || (slot < 0 && s_bound[i] == null))
                    slot = i;
            }

            // Under the lock, so that of two handlers that bind to one line at once only the first registers it.
            var status = slot < 0 ? Status.QuotaExceeded
                : _registered || FindOther(Line.Number) != null || InterruptDispatcher.TryRegister(Line, &OnInterrupt) ? Status.Ok
                : Status.InvalidArgument;
            Notification replaced = null;
            if (status == Status.Ok)
            {
                notification.AddReference();
                replaced = _notification;
                _notification = notification;
                _bits = bits;
                _registered = true;
                s_bound[slot] = this;
            }

            SpinLock.Release(ref s_lock, state);
            replaced?.Release();
            return status;
        }

        // Under the lock: another bound handler of the line; with `masked`, one that has not acknowledged yet.
        private IrqHandler FindOther(uint number, bool masked = false)
        {
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                var other = s_bound[i];
                if (other != null && other != this && other.Line.Number == number && (!masked || other._masked != 0))
                    return other;
            }

            return null;
        }

        // Under the lock: this handler no longer holds the line back.
        private void Unmask()
        {
            if (_masked == 0)
                return;
            _masked = 0;
            if (FindOther(Line.Number, masked: true) == null)
                HalIrq.TryEnable(Line);
        }

        /// <summary>Unmasks the line after its owner serviced the device.</summary>
        public Status Acknowledge()
        {
            if (!_registered)
                return Status.InvalidArgument;
            if (_msi)
                return Status.Ok;       // an MSI is edge-triggered and never masked
            var state = SpinLock.Acquire(ref s_lock);
            Unmask();
            SpinLock.Release(ref s_lock, state);
            return Status.Ok;
        }

        protected override void Unreferenced()
        {
            var state = SpinLock.Acquire(ref s_lock);
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                if (s_bound[i] == this)
                    s_bound[i] = null;
            }

            // The others on the line go on; they no longer wait for this one's acknowledgement.
            if (_registered && FindOther(Line.Number) == null)
                InterruptDispatcher.Unregister(Line.Number);
            else if (_registered)
                Unmask();

            SpinLock.Release(ref s_lock, state);
            _notification?.Release();
            if (_msi)
            {
                state = SpinLock.Acquire(ref s_msiLock);
                HalIrq.FreeMsi(Line.Number);
                SpinLock.Release(ref s_msiLock, state);
            }

            if (_grant != null)
            {
                _grant.ReturnMsi();
                _grant.Release();
            }
            if (_carved)
                Hardware.HardwareRegistry.ReleaseLine(Line.Number);
            Kernel.Free(this);
        }

        // In interrupt context: mask the line, then signal, so a level-triggered line waits for IrqAck.
        private static void OnInterrupt(uint number)
        {
            var state = SpinLock.Acquire(ref s_lock);
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                var handler = s_bound[i];
                if (handler == null || handler.Line.Number != number)
                    continue;
                // A level-triggered line stays masked until IrqAck. An edge does not repeat, so its line stays enabled:
                // the I/O APIC drops an edge that arrives while masked, and the device may never raise another (#155).
                if (handler.Line.Trigger == IrqTrigger.Level)
                {
                    HalIrq.Disable(number);
                    handler._masked = 1;
                }

                handler._pending = true;
            }

            // Signalled one at a time without the lock; a handler that goes meanwhile takes its slot's pending signal with it.
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                var handler = s_bound[i];
                if (handler == null || !handler._pending || handler.Line.Number != number)
                    continue;
                handler._pending = false;
                handler.Signals++;
                var notification = handler._notification;
                var bits = handler._bits;
                notification.AddReference();
                SpinLock.Release(ref s_lock, state);
                notification.Signal(bits);
                notification.Release();
                state = SpinLock.Acquire(ref s_lock);
            }

            SpinLock.Release(ref s_lock, state);
        }
    }
}
