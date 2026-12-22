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
        private bool _carved;
        private bool _msi;
        private Hardware.DeviceGrant _grant;        // an MSI counted against a device's grant (#53)

        [KernelAllocates]
        public IrqHandler(IrqLine line) => Line = line;

        /// <summary>A handler for a wired line carved from the hardware root (#54); null when the kernel or another handler has it.</summary>
        [KernelAllocates]
        public static IrqHandler TryCarve(IrqLine line)
        {
            if (!Hardware.HardwareRegistry.TryTakeLine(line.Number))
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

            if (slot < 0)
            {
                SpinLock.Release(ref s_lock, state);
                return Status.QuotaExceeded;
            }

            notification.AddReference();
            _notification?.Release();
            _notification = notification;
            _bits = bits;
            s_bound[slot] = this;
            var registered = _registered;
            SpinLock.Release(ref s_lock, state);

            if (!registered)
            {
                if (!InterruptDispatcher.TryRegister(Line, &OnInterrupt))
                    return Status.InvalidArgument;
                _registered = true;
            }

            return Status.Ok;
        }

        /// <summary>Unmasks the line after its owner serviced the device.</summary>
        public Status Acknowledge()
        {
            if (!_registered)
                return Status.InvalidArgument;
            if (_msi)
                return Status.Ok;       // an MSI is edge-triggered and never masked
            var state = SpinLock.Acquire(ref s_lock);
            if (_masked != 0)
            {
                _masked = 0;
                HalIrq.TryEnable(Line);
            }

            SpinLock.Release(ref s_lock, state);
            return Status.Ok;
        }

        protected override void Unreferenced()
        {
            if (_registered)
                InterruptDispatcher.Unregister(Line.Number);
            var state = SpinLock.Acquire(ref s_lock);
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                if (s_bound[i] == this)
                    s_bound[i] = null;
            }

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
            IrqHandler handler = null;
            for (var i = 0; s_bound != null && i < MaxBound; i++)
            {
                if (s_bound[i] != null && s_bound[i].Line.Number == number)
                    handler = s_bound[i];
            }

            Notification notification = null;
            ulong bits = 0;
            if (handler != null)
            {
                // A level-triggered line stays masked until IrqAck. An edge does not repeat, so its line stays enabled:
                // the I/O APIC drops an edge that arrives while masked, and the device may never raise another (#155).
                if (handler.Line.Trigger == IrqTrigger.Level)
                {
                    HalIrq.Disable(number);
                    handler._masked = 1;
                }

                handler.Signals++;
                notification = handler._notification;
                bits = handler._bits;
                notification.AddReference();
            }

            SpinLock.Release(ref s_lock, state);
            if (notification != null)
            {
                notification.Signal(bits);
                notification.Release();
            }
        }
    }
}
