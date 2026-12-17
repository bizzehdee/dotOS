namespace DotKernel.Hal.RiscV64
{
    // The RISC-V PLIC (PLIC specification 1.0.0), for one context: the boot hart's S-mode. Sources start
    // at priority 0, which never interrupts, and disabled; enabling one gives it priority 1.
    internal static class Plic
    {
        private const ulong PriorityBase = 0x000000;
        private const ulong EnableBase = 0x002000;
        private const ulong EnableStride = 0x80;
        private const ulong ContextBase = 0x200000;
        private const ulong ContextStride = 0x1000;
        private const ulong ContextThreshold = 0x0;
        private const ulong ContextClaim = 0x4;

        private static ulong s_mmio;
        private static ulong s_enable;
        private static ulong s_context;

        public static uint Sources { get; private set; }

        public static void Initialise(ulong mmio, uint context, uint sources)
        {
            s_mmio = mmio;
            s_enable = mmio + EnableBase + EnableStride * context;
            s_context = mmio + ContextBase + ContextStride * context;
            Sources = sources;
            for (uint source = 1; source <= sources; source++)
                Instructions.MmioWrite32(s_mmio + PriorityBase + 4 * source, 0);
            for (uint word = 0; word <= sources / 32; word++)
                Instructions.MmioWrite32(s_enable + 4 * word, 0);
            Instructions.MmioWrite32(s_context + ContextThreshold, 0);
        }

        public static void Enable(uint source)
        {
            Instructions.MmioWrite32(s_mmio + PriorityBase + 4 * source, 1);
            var word = s_enable + 4 * (source / 32);
            Instructions.MmioWrite32(word, Instructions.MmioRead32(word) | (1u << (int)(source % 32)));
        }

        public static void Disable(uint source)
        {
            var word = s_enable + 4 * (source / 32);
            Instructions.MmioWrite32(word, Instructions.MmioRead32(word) & ~(1u << (int)(source % 32)));
        }

        /// <summary>The highest-priority pending source, now claimed; 0 when none.</summary>
        public static uint Claim() => Instructions.MmioRead32(s_context + ContextClaim);

        public static void Complete(uint source) => Instructions.MmioWrite32(s_context + ContextClaim, source);
    }
}
