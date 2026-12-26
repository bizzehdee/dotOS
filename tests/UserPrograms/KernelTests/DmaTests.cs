using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// <c>dma &lt;ecam&gt;</c>, on a machine with an IOMMU (#73): what QEMU's <c>edu</c> reaches with a grant of its own. That is its grant's
    /// memory while it is held, and never other memory, a page that was given back, or anything without a grant. Each address that must be
    /// refused is printed, for the test on the host to find in the kernel's log.
    /// </summary>
    internal static unsafe class DmaTests
    {
        private const uint ToDevice = 0;
        private const uint FromDevice = 2;
        private const int Bytes = 256;              // of one copy
        private const byte Foreign = 0x5A;

        public static int Run(string[] args)
        {
            var root = Kernel.InitialHandle(3);
            if (!HardwareTests.TryHex(args[1], out var ecam)
                || HardwareTests.Carve(root, HardwareKind.Mmio, ecam, HardwareTests.BusPages, 0, out var window) != Status.Ok)
                return Kernel.Check(false, "dma: no configuration window") ? 0 : 1;
            var config = HardwareTests.MapHere(window, HardwareTests.BusPages);
            if (config == 0 || !HardwareTests.TryFindEdu(config, out var function, out var deviceId))
                return Kernel.Check(false, "dma: no edu device") ? 0 : 1;
            HardwareTests.Write32(function + 4, HardwareTests.Read32(function + 4) | 0x6);
            var bar = HardwareTests.Read32(function + 0x10) & ~0xFUL;
            HardwareTests.Carve(root, HardwareKind.Mmio, bar, HardwareTests.EduBarPages, 0, out var registers);
            var edu = HardwareTests.MapHere(registers, HardwareTests.EduBarPages);
            var ok = Kernel.Check(edu != 0, "dma: edu's registers could not be mapped");

            // Memory that is nobody's grant's: what any other process's is to the device.
            ok &= TryAllocate(root, out var foreign, out var foreignPage, out _);
            if (!ok)
                return 1;
            for (var i = 0; i < 4096; i++)
                foreignPage[i] = Foreign;

            ok &= Refused(edu, "before a grant", foreign, foreignPage);
            ok &= Kernel.Check(HardwareTests.Carve(root, HardwareKind.Device, deviceId, 4, 0, out var grant) == Status.Ok, "dma: no grant");
            ok &= Refused(edu, "without memory", foreign, foreignPage);

            ok &= TryAllocate(grant, out var own, out var ownPage, out var ownHandle);
            ok &= TryAllocate(grant, out var other, out var otherPage, out var otherHandle);
            if (!ok)
                return 1;
            ok &= Copies(edu, own, ownPage) && Copies(edu, other, otherPage);
            ok &= Refused(edu, "with memory", foreign, foreignPage);

            // Reading it is refused too: nothing of it may come out again.
            HardwareTests.RunDma(edu, foreign, HardwareTests.EduBuffer, ToDevice);
            HardwareTests.RunDma(edu, HardwareTests.EduBuffer, own, FromDevice);
            for (var i = 0; i < Bytes; i++)
                ok &= Kernel.Check(ownPage[i] != Foreign, "dma: the device read memory that is not its own");

            // One page given back: closed at once, and the other still open.
            ok &= GiveBack(ownHandle);
            Print("a page given back", own);
            HardwareTests.RunDma(edu, HardwareTests.EduBuffer, own, FromDevice);
            ok &= Copies(edu, other, otherPage);

            // The grant goes, but its memory is still held: so is the device. Then that goes too, and the next grant starts with nothing.
            Kernel.Call(SyscallNumber.CapClose, out _, grant);
            ok &= Kernel.Check(HardwareTests.Carve(root, HardwareKind.Device, deviceId, 4, 0, out _) != Status.Ok, "dma: two grants of one device");
            ok &= GiveBack(otherHandle);
            Print("the last page given back", other);
            HardwareTests.RunDma(edu, HardwareTests.EduBuffer, other, FromDevice);
            ok &= Kernel.Check(HardwareTests.Carve(root, HardwareKind.Device, deviceId, 4, 0, out grant) == Status.Ok, "dma: no second grant");
            ok &= TryAllocate(grant, out own, out ownPage, out _) && Copies(edu, own, ownPage);
            ok &= Refused(edu, "with a second grant", foreign, foreignPage);
            if (ok)
                Debug.Print("dma: every copy that had to work did, and no other");
            return ok ? 0 : 1;
        }

        private static bool GiveBack(ulong handle) =>
            Kernel.Check(Kernel.Call(SyscallNumber.MemUnmap, out _, handle) == Status.Ok
                && Kernel.Call(SyscallNumber.CapClose, out _, handle) == Status.Ok, "dma: the page could not be given back");

        // Out of the page and back in, half a page further on.
        private static bool Copies(ulong edu, ulong at, byte* page)
        {
            for (var i = 0; i < Bytes; i++)
            {
                page[i] = (byte)(i * 5 + 1);
                page[2048 + i] = 0;
            }

            HardwareTests.RunDma(edu, at, HardwareTests.EduBuffer, ToDevice);
            HardwareTests.RunDma(edu, HardwareTests.EduBuffer, at + 2048, FromDevice);
            for (var i = 0; i < Bytes; i++)
            {
                if (page[2048 + i] != (byte)(i * 5 + 1))
                    return Kernel.Check(false, "dma: the device did not reach its own memory");
            }

            return true;
        }

        private static bool Refused(ulong edu, string when, ulong at, byte* page)
        {
            Print(when, at);
            HardwareTests.RunDma(edu, HardwareTests.EduBuffer, at, FromDevice);
            for (var i = 0; i < 4096; i++)
            {
                if (page[i] != Foreign)
                    return Kernel.Check(false, "dma: the device wrote memory that is not its own");
            }

            return true;
        }

        private static void Print(string when, ulong at)
        {
            Debug.Print(when);
            Kernel.PrintHex("dma: must be refused at", at);
        }

        private static bool TryAllocate(ulong from, out ulong physical, out byte* page, out ulong handle)
        {
            var info = default(DmaInfo);
            var status = Kernel.Call(SyscallNumber.DmaAlloc, out _, from, 1, 0, (ulong)&info);
            physical = info.Physical;
            handle = info.Handle;
            page = status == Status.Ok ? (byte*)HardwareTests.MapMemory(info.Handle) : null;
            return Kernel.Check(page != null, "dma: no DMA memory");
        }
    }
}
