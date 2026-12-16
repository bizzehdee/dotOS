using DotKernel.Core.Debug;
using DotKernel.Hal;

namespace DotKernel.Core.Boot
{
    // Confirms the entry stub moved onto the kernel's own boot stack, and reports where it is.
    internal static unsafe class StackCheck
    {
        public static void Require(ImageLayout* layout)
        {
            var marker = 0;
            var here = (nuint)(&marker);

            KernelLog.Write("boot stack: ");
            KernelLog.WriteHex(layout->BootStackBase, 16);
            KernelLog.Write("-");
            KernelLog.WriteHex(layout->BootStackTop - 1, 16);
            KernelLog.Write(" ");
            KernelLog.WriteSize(layout->BootStackTop - layout->BootStackBase);
            KernelLog.WriteLine();

            if (here < layout->BootStackBase || here >= layout->BootStackTop)
                KernelStop.Fail("not on the boot stack");
        }
    }
}
