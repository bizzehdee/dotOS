using DotKernel.Core.Debug;
using DotKernel.Hal;

namespace DotKernel.Core.Boot
{
    // Confirms the entry stub moved onto the kernel's own boot stack, and reports how large it is.
    internal static unsafe class StackCheck
    {
        public static void Require(ImageLayout* layout)
        {
            var marker = 0;
            var here = (nuint)(&marker);

            KernelLog.Write("boot stack: ");
            KernelLog.WriteSize(layout->BootStackTop - layout->BootStackBase);
            KernelLog.WriteLine();
            // Not where it is: an app may be allowed to read this log (#105).
            KernelLog.WriteLine(layout->Slide != 0
                ? "kernel address: random"
                : "warning: the kernel is where it was linked, so its addresses are known (kaslr is off in limine.conf)");

            if (here < layout->BootStackBase || here >= layout->BootStackTop)
                KernelStop.Fail("not on the boot stack");
        }
    }
}
