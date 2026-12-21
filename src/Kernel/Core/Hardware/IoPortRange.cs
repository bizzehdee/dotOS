using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// A range of x86 I/O ports carved from the hardware root (#54). <see cref="Grant"/> opens the ports in a process's I/O
    /// permission bitmap, which the CPU's TSS carries while that process runs. A grant lasts while the capability it was
    /// made through stays where it was: closing, revoking or transferring that capability closes the ports in that process
    /// on every CPU before the call that did it returns (<see cref="Process.SetPortAccess"/>). So do the range's last
    /// capability going, and the process ending.
    /// </summary>
    internal sealed class IoPortRange : KernelObject
    {
        private const int MaxProcesses = 8;

        private readonly Process[] _granted;
        private readonly Capability[] _through;      // compared, never read: each may be freed (CapabilityTree.Locate)
        private SpinLock _lock;

        [KernelAllocates]
        private IoPortRange(ushort first, uint count)
        {
            First = first;
            Count = count;
            _granted = new Process[MaxProcesses];
            _through = new Capability[MaxProcesses];
        }

        public override ObjectType Type => ObjectType.IoPortRange;

        public ushort First { get; }

        /// <summary>1 to 65,536 (#140: a ushort could not hold every port).</summary>
        public uint Count { get; }

        [KernelAllocates]
        public static IoPortRange TryCreate(ulong first, ulong count)
        {
            if (count == 0 || first + count > 0x1_0000 || !HardwareRegistry.TryTakePorts(first, count))
                return null;
            return new IoPortRange((ushort)first, (uint)count);
        }

        /// <summary>
        /// Opens the ports to <paramref name="process"/> for as long as <paramref name="through"/> stays where it is;
        /// QuotaExceeded when it has been granted to as many processes as it can track. Granted to the process already, the
        /// first grant's capability still decides.
        /// </summary>
        public Status Grant(Process process, Capability through)
        {
            var state = SpinLock.Acquire(ref _lock);
            var slot = -1;
            for (var i = 0; i < MaxProcesses; i++)
            {
                if (_granted[i] == process)
                {
                    SpinLock.Release(ref _lock, state);
                    return Status.Ok;
                }

                if (slot < 0 && _granted[i] == null)
                    slot = i;
            }

            if (slot >= 0)
            {
                process.AddReference();
                _granted[slot] = process;
                _through[slot] = through;
            }

            SpinLock.Release(ref _lock, state);
            if (slot < 0)
                return Status.QuotaExceeded;
            if (process.SetPortAccess(First, Count, open: true))
                return Status.Ok;
            Withdraw(through);
            return Status.QuotaExceeded;
        }

        /// <summary>Closes the ports in every process granted them through <paramref name="through"/> (every process when null). No lock may be held.</summary>
        public void Withdraw(Capability through)
        {
            for (var i = 0; i < MaxProcesses; i++)
            {
                var state = SpinLock.Acquire(ref _lock);
                var process = _granted[i];
                if (process == null || (through != null && _through[i] != through))
                {
                    SpinLock.Release(ref _lock, state);
                    continue;
                }

                _granted[i] = null;
                _through[i] = null;
                SpinLock.Release(ref _lock, state);
                process.SetPortAccess(First, Count, open: false);
                process.Release();
            }
        }

        public override void CapabilityRemoved(Capability capability) => Withdraw(capability);

        public override void CapabilityMoved(Capability capability) => Withdraw(capability);

        protected override void Unreferenced()
        {
            Withdraw(null);
            HardwareRegistry.ReleasePorts(First);
            Kernel.Free(_granted);
            Kernel.Free(_through);
            Kernel.Free(this);
        }
    }
}
