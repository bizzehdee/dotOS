#nullable disable
using System.Threading;
using DotOS.Abi;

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

        // What it is charged to (#38): refunded once it is freed.
        private Quota _chargedTo;
        private ulong _chargedBytes;
        private ulong _chargedThreads;

        public abstract ObjectType Type { get; }

        public int References => HalCpu.LoadAcquire(ref _references);

        public void AddReference() => Interlocked.Add(ref _references, 1);

        /// <summary>
        /// A reference for a holder that has none to go by, such as one that found the object on a list it leaves only as it is
        /// freed: false once the last reference has gone, when it must not be touched again.
        /// </summary>
        public bool TryAddReference()
        {
            var seen = HalCpu.LoadAcquire(ref _references);
            while (seen > 0)
            {
                var before = Interlocked.CompareExchange(ref _references, seen + 1, seen);
                if (before == seen)
                    return true;
                seen = before;
            }

            return false;
        }

        /// <summary>
        /// Drops a reference unless it is the last: false when it is, and the caller still holds it. For code that may not free
        /// the object where it runs.
        /// </summary>
        public bool TryReleaseShared()
        {
            var seen = HalCpu.LoadAcquire(ref _references);
            while (seen > 1)
            {
                var before = Interlocked.CompareExchange(ref _references, seen - 1, seen);
                if (before == seen)
                    return true;
                seen = before;
            }

            return false;
        }

        /// <summary>Drops a reference; the last one calls <see cref="Unreferenced"/>.</summary>
        public void Release()
        {
            if (Interlocked.Add(ref _references, -1) != 0)
                return;
            var quota = _chargedTo;
            var bytes = _chargedBytes;
            var threads = _chargedThreads;
            Unreferenced();
            quota?.Refund(bytes, threads);
        }

        /// <summary>
        /// Takes on a charge <paramref name="quota"/> has already accepted (<see cref="Quota.TryCharge"/>), to be refunded
        /// when the object is freed. At most one charge; <see cref="MoveCharge"/> changes whose it is.
        /// </summary>
        public void AttachCharge(Quota quota, ulong bytes, ulong threads)
        {
            _chargedTo = quota;
            _chargedBytes = bytes;
            _chargedThreads = threads;
        }

        public ulong ChargedBytes => _chargedBytes;

        /// <summary>
        /// Charges <paramref name="quota"/> what it costs, as the one who is to pay from now on: <see cref="MoveCharge"/> or a refund has
        /// to follow. It needs no room twice where the present payer has the same ancestors (#257).
        /// </summary>
        protected bool TryChargeNext(Quota quota) => quota.TryCharge(_chargedBytes, _chargedThreads, _chargedTo);

        /// <summary>
        /// Makes <paramref name="quota"/>, which has already accepted the same charge, pay instead of the present payer,
        /// which is refunded. The caller keeps the two from racing (a memory object's lock).
        /// </summary>
        public void MoveCharge(Quota quota)
        {
            var previous = _chargedTo;
            _chargedTo = quota;
            previous?.Refund(_chargedBytes, _chargedThreads);
        }

        /// <summary>
        /// A capability to it carrying <paramref name="rights"/> was made (granted or derived), under the derivation tree's lock
        /// (#40). Moving a capability between tables is neither an addition nor a removal.
        /// </summary>
        public virtual void CapabilityAdded(Rights rights)
        {
        }

        /// <summary>
        /// <paramref name="capability"/>, to it, is gone (closed or revoked), just before its reference is given back and the
        /// record freed; with no lock held (#40).
        /// </summary>
        public virtual void CapabilityRemoved(Capability capability)
        {
        }

        /// <summary>
        /// <paramref name="capability"/>, to it, moved to another table (#54), with no lock held. The record may already be
        /// closed in its new table and freed: compare it, never read it.
        /// </summary>
        public virtual void CapabilityMoved(Capability capability)
        {
        }

        /// <summary>No capability, lookup or kernel structure refers to the object any more: free what it holds.</summary>
        protected virtual void Unreferenced()
        {
        }
    }
}
