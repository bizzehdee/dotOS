#nullable disable
using DotKernel.Abi;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// One capability (#33): an object, the rights it carries and a badge, the table and slot that hold it, and its place in
    /// the derivation tree (#34): the capability it was derived from and those derived from it, in any process. The tree
    /// changes only under the derivation tree's lock. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal sealed class Capability
    {
        [KernelAllocates]
        public Capability(KernelObject target, Rights rights, ulong badge)
        {
            Object = target;
            Rights = rights;
            Badge = badge;
        }

        public KernelObject Object { get; }

        public Rights Rights { get; }

        /// <summary>A word the holder cannot change, delivered with what it sends: it tells a server which client called (#35).</summary>
        public ulong Badge { get; }

        /// <summary>The table and slot holding it; null and 0 while it is not in one.</summary>
        public CapabilityTable Table { get; internal set; }

        public uint Index { get; internal set; }

        public Capability Parent { get; internal set; }

        public Capability FirstChild { get; internal set; }

        public Capability NextSibling { get; internal set; }

        public Capability PreviousSibling { get; internal set; }
    }
}
