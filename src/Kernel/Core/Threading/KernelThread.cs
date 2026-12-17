namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A kernel thread (#23): its own 16 KiB stack (Core/Mm/KernelStacks) and the stack pointer its last
    /// switch saved. Its FP/SIMD state lives on that stack (plan §21, 2026-12-17). Created, started, joined
    /// and freed through <see cref="Scheduler"/>, whose lock guards every field but the counters.
    /// </summary>
    internal sealed unsafe class KernelThread
    {
        // Written by HalContext.Switch through a pointer: a field, not a property.
        internal ulong SavedStackPointer;

        // The thread's log text up to its line end; CpuLocal.LogLine points here while it runs (#24).
        internal Debug.LogLine Line;

        public KernelThread(string name) => Name = name;

        public string Name { get; }

        public ThreadState State { get; internal set; }

        /// <summary>The lowest address of its stack; 0 for the boot thread (Hal/Common/BootStack.S) and once freed.</summary>
        public ulong StackBase { get; internal set; }

        public delegate*<nint, void> Start { get; internal set; }

        public nint Argument { get; internal set; }

        /// <summary>The next thread in the ready queue.</summary>
        internal KernelThread Next { get; set; }

        /// <summary>How many times the tick switched it out.</summary>
        public ulong Preemptions { get; internal set; }

        /// <summary>One bit per CPU it has run on (#24).</summary>
        public ulong CpusRunOn { get; internal set; }

        /// <summary>A CPU's idle thread: never queued, run when nothing else is ready.</summary>
        public bool IsIdle { get; internal set; }
    }
}
