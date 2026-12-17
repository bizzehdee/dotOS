using System.Threading;
using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A process (#30): an id, a name, its address space and its threads. Its frames belong to
    /// <c>FrameOwner.Process(Id)</c> and to nothing else (P4). In M6 the kernel creates only Init's; #31 adds how a
    /// process ends and is reported, and M7 the rest (capabilities, supervision).
    /// </summary>
    internal sealed class Process : KernelObject
    {
        private const uint InitialCapabilitySlots = 16;
        private const uint CapabilityLimit = 4096;

        // Ids from 100: the user tests' address spaces use small owner numbers of their own.
        private static int s_lastId = 99;

        [KernelAllocates]
        private Process(uint id, string name, AddressSpace space)
        {
            Id = id;
            Name = name;
            Space = space;
            Capabilities = new CapabilityTable(InitialCapabilitySlots, CapabilityLimit);
        }

        public override ObjectType Type => ObjectType.Process;

        /// <summary>Its capabilities (#33): the only authority it has (plan P1).</summary>
        public CapabilityTable Capabilities { get; }

        public uint Id { get; }

        public string Name { get; }

        public AddressSpace Space { get; }

        /// <summary>The thread it started with.</summary>
        public KernelThread MainThread { get; internal set; }

        /// <summary>How it ended, for its supervisor (#31); <see cref="ProcessEnd.Running"/> until then.</summary>
        public ProcessExit Exit { get; internal set; }

        /// <summary>A process with an empty address space, or null when no frame is left for its root.</summary>
        // The last reference frees it and what it owns: its table and its (destroyed) address space object.
        protected override void Unreferenced()
        {
            Capabilities.Free();
            Space.Release();
            Kernel.Free(this);
        }

        /// <summary>
        /// Closes every capability it holds, giving back each object's reference (#33). Once it has no threads left; the
        /// derivation tree's handling arrives with #34.
        /// </summary>
        public void CloseAllCapabilities()
        {
            for (uint i = 1; i < Capabilities.Capacity; i++)
            {
                var capability = Capabilities.At(i);
                if (capability == null)
                    continue;
                Capabilities.Remove(capability);
                capability.Object.Release();
                Kernel.Free(capability);
            }
        }

        /// <summary>Puts a new capability to <paramref name="target"/> in its table, taking a reference on the object.</summary>
        [KernelAllocates]
        public Status Grant(KernelObject target, Rights rights, out ulong handle)
        {
            var capability = new Capability(target, rights, 0);
            target.AddReference();
            var status = Capabilities.Insert(capability, out handle);
            if (status != Status.Ok)
            {
                target.Release();
                Kernel.Free(capability);
            }

            return status;
        }

        [KernelAllocates]
        public static Process TryCreate(string name)
        {
            var id = (uint)Interlocked.Add(ref s_lastId, 1);
            var space = AddressSpace.TryCreate(id);
            return space == null ? null : new Process(id, name, space);
        }
    }
}
