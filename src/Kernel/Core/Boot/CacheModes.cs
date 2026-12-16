using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The cache-modes test scenario (M2 #14): reports the cache mode the kernel's tables give the
    // framebuffer and a device mapping, and reads a device register with a known value through the
    // device mapping.
    internal static unsafe class CacheModes
    {
        public static void Run()
        {
            var framebuffer = KernelAddressSpace.FirstFramebuffer;
            KernelLog.Write("framebuffer: ");
            if (framebuffer.Value == 0)
            {
                KernelLog.WriteLine("none");
            }
            else
            {
                var address = new VirtAddr(PhysicalMemory.DirectMapOffset + framebuffer.Value);
                if (!HalMmu.Translate(KernelAddressSpace.Root, address, out _, out var flags, out _))
                    Fail("the framebuffer is not mapped");
                KernelLog.WriteLine(ModeName(flags));
            }

            var device = KernelAddressSpace.MapDevice(new PhysAddr(QemuTestRegister.Page), QemuTestRegister.Offset + 8);
            if (!HalMmu.Translate(KernelAddressSpace.Root, device, out _, out var deviceFlags, out _))
                Fail("the device mapping does not translate");
            var value = QemuTestRegister.Read(device.Value + QemuTestRegister.Offset);

            KernelLog.Write("device: ");
            KernelLog.Write(ModeName(deviceFlags));
            KernelLog.Write(", ");
            KernelLog.Write(QemuTestRegister.Name);
            KernelLog.Write(" ");
            KernelLog.WriteHex(value, 2);
            KernelLog.WriteLine();
            if (!QemuTestRegister.Matches(value))
                Fail("the device register does not hold its known value");
            KernelStop.Succeed();
        }

        private static string ModeName(PageFlags flags) => (flags & PageFlags.CacheModeMask) switch
        {
            PageFlags.CacheWriteCombining => "write-combining",
            PageFlags.CacheUncached => "uncached",
            PageFlags.CacheDevice => "device",
            _ => "write-back",
        };

        private static void Fail(string what)
        {
            KernelLog.Write("boot stopped: cache modes: ");
            KernelLog.WriteLine(what);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
