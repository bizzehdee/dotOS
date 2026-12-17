using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// caps (#33): the three initial handles name this process, its address space and its main thread with every right;
    /// handles that name nothing (0, a wrong generation, an index past the table, random words) are InvalidHandle.
    /// </summary>
    internal static class CapabilityTests
    {
        public static int Run()
        {
            var ok = true;
            ok &= Expect(Kernel.InitialHandle(StartInfo.ProcessHandle), ObjectType.Process, "process");
            ok &= Expect(Kernel.InitialHandle(StartInfo.AddressSpaceHandle), ObjectType.AddressSpace, "address space");
            ok &= Expect(Kernel.InitialHandle(StartInfo.ThreadHandle), ObjectType.Thread, "thread");

            var process = Kernel.InitialHandle(StartInfo.ProcessHandle);
            ok &= Invalid(0, "handle 0");
            ok &= Invalid(process + (1UL << 24), "a handle with the next generation");
            ok &= Invalid(process ^ 0xFFFF_FF00_0000_0000, "a handle with a far generation");
            ok &= Invalid(1000, "an index past the table");
            ok &= Invalid((1UL << 24) - 1, "the highest index");
            ok &= Invalid(0x0123_4567_89AB_CDEF, "a random word");
            Debug.Print(ok ? "caps: initial handles named their objects with every right; bad handles refused" : "caps: failed");
            return ok ? 0 : 1;
        }

        // Strings are joined by printing them on two lines: concatenation would need the heap M8 brings.
        private static bool Expect(ulong handle, ObjectType type, string what)
        {
            var status = Kernel.Call(SyscallNumber.CapInfo, out var value, handle);
            var ok = status == Status.Ok && (ObjectType)(value & 0xFF) == type && (Rights)(value >> 8) == Rights.All;
            if (!ok)
            {
                Debug.Print("caps: this initial handle has the wrong type or rights, or CapInfo failed:");
                Debug.Print(what);
            }

            return ok;
        }

        private static bool Invalid(ulong handle, string what)
        {
            var ok = Kernel.Call(SyscallNumber.CapInfo, out _, handle) == Status.InvalidHandle;
            if (!ok)
            {
                Debug.Print("caps: this bad handle was not refused:");
                Debug.Print(what);
            }

            return ok;
        }
    }
}
