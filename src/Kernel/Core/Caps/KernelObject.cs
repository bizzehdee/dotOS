#nullable disable
using System.Threading;
using DotKernel.Abi;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// The base of every object a capability can name (#33): endpoints, notifications, memory objects, address spaces,
    /// threads, processes and the hardware objects. It counts its references: one per capability that names it, one per
    /// lookup in progress, and whatever the kernel itself holds. When the count reaches zero the object's own type decides
    /// what happens (<see cref="Unreferenced"/>), so no capability or syscall ever reaches a freed object. Pure: compiled
    /// into the kernel and into tests/Host.
    /// </summary>
    internal abstract class KernelObject
    {
        // Starts at 1: the creator's reference, which it gives up with Release.
        private int _references = 1;

        public abstract ObjectType Type { get; }

        public int References => HalCpu.LoadAcquire(ref _references);

        public void AddReference() => Interlocked.Add(ref _references, 1);

        /// <summary>Drops a reference; the last one calls <see cref="Unreferenced"/>.</summary>
        public void Release()
        {
            if (Interlocked.Add(ref _references, -1) == 0)
                Unreferenced();
        }

        /// <summary>No capability, lookup or kernel structure refers to the object any more: free what it holds.</summary>
        protected virtual void Unreferenced()
        {
        }
    }
}
