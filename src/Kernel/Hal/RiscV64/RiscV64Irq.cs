using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    // Placeholder until #21 brings this architecture's interrupt controller: none is reported, so the
    // kernel never enables interrupts and nothing else here is called.
    internal sealed unsafe class RiscV64Irq : IHalIrq
    {
        private RiscV64Irq()
        {
        }

        public static bool Initialise(PlatformAccess* platform) => false;

        public static string ControllerName => "";

        public static uint InputCount => 0;

        public static string Notes => "";

        public static bool TryEnable(IrqLine line) => false;

        public static void Disable(uint number)
        {
        }

        public static InterruptSource Acknowledge(TrapFrame* frame) => new(InterruptKind.Spurious, 0);

        public static void Complete(InterruptSource source)
        {
        }
    }
}
