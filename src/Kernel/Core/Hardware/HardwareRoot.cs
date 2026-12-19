using DotKernel.Abi;
using DotKernel.Core.Caps;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The root of hardware authority (#54, plan §8.2): MMIO regions, I/O port ranges, IRQ lines, MSIs and DMA memory are
    /// carved from it. One exists; the kernel grants it to Init alone, which passes it to the Device subsystem.
    /// </summary>
    internal sealed class HardwareRoot : KernelObject
    {
        private static HardwareRoot s_instance;

        [KernelAllocates]
        private HardwareRoot()
        {
        }

        public override ObjectType Type => ObjectType.HardwareRoot;

        /// <summary>The one root, made on first use; the kernel holds a reference for ever.</summary>
        [KernelAllocates]
        public static HardwareRoot Get() => s_instance ??= new HardwareRoot();

        protected override void Unreferenced()
        {
            // Never: the kernel's own reference keeps it.
        }
    }
}
