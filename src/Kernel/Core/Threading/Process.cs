using System.Threading;
using DotKernel.Core.Mm;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A process (#30): an id, a name, its address space and its threads. Its frames belong to
    /// <c>FrameOwner.Process(Id)</c> and to nothing else (P4). In M6 the kernel creates only Init's; #31 adds how a
    /// process ends and is reported, and M7 the rest (capabilities, supervision).
    /// </summary>
    internal sealed class Process
    {
        // Ids from 100: the user tests' address spaces use small owner numbers of their own.
        private static int s_lastId = 99;

        [KernelAllocates]
        private Process(uint id, string name, AddressSpace space)
        {
            Id = id;
            Name = name;
            Space = space;
        }

        public uint Id { get; }

        public string Name { get; }

        public AddressSpace Space { get; }

        /// <summary>The thread it started with.</summary>
        public KernelThread MainThread { get; internal set; }

        /// <summary>How it ended, for its supervisor (#31); <see cref="ProcessEnd.Running"/> until then.</summary>
        public ProcessExit Exit { get; internal set; }

        /// <summary>A process with an empty address space, or null when no frame is left for its root.</summary>
        [KernelAllocates]
        public static Process TryCreate(string name)
        {
            var id = (uint)Interlocked.Add(ref s_lastId, 1);
            var space = AddressSpace.TryCreate(id);
            return space == null ? null : new Process(id, name, space);
        }
    }
}
