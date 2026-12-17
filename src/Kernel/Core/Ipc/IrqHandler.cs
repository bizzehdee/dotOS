using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Ipc
{
    /// <summary>
    /// One interrupt line delivered as a notification (#36). Bound (IrqBind), the line's interrupt masks the line and
    /// signals the bound bits; the owner services its device and acknowledges (IrqAck), which unmasks it, so a
    /// level-triggered device does not interrupt again for the same cause. The kernel creates these: in M9 the Device
    /// subsystem receives them; in M7 only kernel test scenarios hand them out. Its last reference disables the line.
    /// </summary>
    internal sealed unsafe class IrqHandler : KernelObject
    {
        private const int MaxBound = 16;

        // Bound handlers by slot, for the interrupt path (no allocation there), under s_lock; made at the first bind.
        private static IrqHandler[] s_bound;
        private static SpinLock s_lock;

        private Notification _notification;
        private ulong _bits;
        private bool _registered;
        private int _masked;

        [KernelAllocates]
        public IrqHandler(IrqLine line) => Line = line;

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
                HalIrq.Disable(number);
                handler._masked = 1;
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
