using DotKernel.Core.Caps;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// A kernel object whose pages an address space maps without owning them (#37, #54): a memory object, whose frames it
    /// frees itself, or an MMIO region, whose frames are device registers and never freed. The space keeps a list of these
    /// and unmaps their pages without freeing them before it destroys its tables, since FreeLeaf would free them, or panic on
    /// a device frame (.learnings/address-space-destroy-frees-mapped-objects.md).
    /// </summary>
    internal abstract class MappedObject : KernelObject
    {
        // The space's list of the objects mapped in it, and where this one starts there: under that space's lock.
        internal MappedObject SpaceNext;
        internal ulong SpaceAt;

        /// <summary>How many pages are really there, from the first: fewer than <see cref="Pages"/> after a mapping that failed half-way, 0 if none (#240).</summary>
        internal ulong SpacePages;

        /// <summary>How many 4 KiB pages it maps.</summary>
        public abstract ulong Pages { get; }
    }
}
