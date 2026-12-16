using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The frame-stress test scenario (M2 exit): takes every free frame, gives them all back, and checks
    // that nothing leaked. The frames taken are chained through their own first quadword, so the test
    // needs no memory but the frames themselves.
    internal static unsafe class FrameStress
    {
        // 512 frames aligned to 512: a 2 MiB run, the size of an x64 and arm64 large page.
        private const ulong RunFrames = 512;

        public static void Run()
        {
            var before = PhysicalMemory.FreeFrames;

            ulong taken = 0;
            ulong chain = 0;
            while (PhysicalMemory.TryAllocate(out var frame))
            {
                *PhysicalMemory.Map(frame) = chain;
                chain = frame.Value;
                taken++;
            }

            if (taken != before)
                Fail("took a different number of frames than were free");
            if (PhysicalMemory.FreeFrames != 0 || PhysicalMemory.TryAllocate(out _))
                Fail("an allocation succeeded with no frame free");

            while (chain != 0)
            {
                var frame = new PhysAddr(chain);
                chain = *PhysicalMemory.Map(frame);
                PhysicalMemory.Free(frame);
            }

            if (PhysicalMemory.FreeFrames != before)
                Fail("frames leaked after freeing every frame taken");

            var run = PhysicalMemory.AllocateContiguous(RunFrames, RunFrames);
            if (run.FrameNumber % RunFrames != 0)
                Fail("a contiguous run was not aligned");
            for (ulong i = 0; i < RunFrames; i++)
                PhysicalMemory.Free(PhysAddr.FromFrame(run.FrameNumber + i));
            if (PhysicalMemory.FreeFrames != before)
                Fail("frames leaked after a contiguous run");

            KernelLog.Write("frame stress: ");
            KernelLog.WriteDecimal(taken);
            KernelLog.WriteLine(" frames allocated and freed");
            KernelStop.Succeed();
        }

        private static void Fail(string what)
        {
            KernelLog.Write("boot stopped: frame stress: ");
            KernelLog.WriteLine(what);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
