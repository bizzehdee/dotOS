using DotKernel.Core.Debug;
using DotKernel.Core.Security;
using DotKernel.Hal;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // Sets __security_cookie, the canary RyuJIT checks in every function with a stackalloc buffer, from the
    // best entropy available (plan §21, "Stack cookie"): the CPU's hardware random number generator, the
    // device tree's /chosen/rng-seed, and counter jitter, compressed by SipHash-2-4. Called once, before
    // any function with a stackalloc buffer runs (one already on the stack would fail its check on return)
    // and before the switch to the kernel's page tables, which map the cookie's page read-only.
    internal static unsafe class StackCookie
    {
        private const int HardwareReads = 2;
        private const int JitterSamples = 64;
        private const uint MaxSeedBytes = 512;
        private const ulong MaxDeviceTreeSize = 1024 * 1024;

        public static void Initialise(Requests* requests, ImageLayout* layout)
        {
            var hash = new SipHash24(0, 0);

            string hardwareSource = null;
            for (var i = 0; i < HardwareReads; i++)
            {
                if (!HalCpu.TryReadHardwareRandom(out var value, out var source))
                    break;
                hash.AppendUInt64(value);
                hardwareSource = source;
            }

            var deviceTreeSeed = AppendDeviceTreeSeed(requests, ref hash);

            for (var i = 0; i < JitterSamples; i++)
                hash.AppendUInt64(HalCpu.ReadCycleCounter());

            // Three outputs from the one state, kept apart by a domain byte: the cookie, and KernelRandom's key (#30),
            // drawn now because the device-tree seed is gone once it has been mixed in.
            var forCookie = hash;
            forCookie.AppendByte(0);
            var cookie = forCookie.Finish();
            *(ulong*)layout->SecurityCookie = cookie == 0 ? 1 : cookie;
            var forKey0 = hash;
            forKey0.AppendByte(1);
            var forKey1 = hash;
            forKey1.AppendByte(2);
            KernelRandom.Seed(forKey0.Finish(), forKey1.Finish());

            KernelLog.Write("stack cookie: ");
            if (hardwareSource != null)
            {
                KernelLog.Write(hardwareSource);
                KernelLog.Write(", ");
            }

            if (deviceTreeSeed)
                KernelLog.Write("device tree seed, ");
            KernelLog.WriteLine("counter jitter");
            if (hardwareSource == null && !deviceTreeSeed)
                KernelLog.WriteLine("warning: stack cookie from counter jitter only: no hardware random source or device tree seed");
        }

        private static bool AppendDeviceTreeSeed(Requests* requests, ref SipHash24 hash)
        {
            var dtb = requests->Dtb.Response;
            if (dtb == null || !FlattenedDeviceTree.TryOpen(dtb->Blob, MaxDeviceTreeSize, out var tree))
                return false;
            if (!tree.TryFindTopLevelNode("chosen", out var chosen)
                || !tree.TryGetProperty(chosen, "rng-seed", out var seed, out var length)
                || length == 0)
                return false;

            if (length > MaxSeedBytes)
                length = MaxSeedBytes;

            // The seed is secret: once mixed in, it is wiped from the device tree (Limine's direct map is
            // writable), so nothing that reads the tree later can learn or reuse it, as Linux does.
            for (uint i = 0; i < length; i++)
            {
                hash.AppendByte(seed[i]);
                seed[i] = 0;
            }

            return true;
        }
    }
}
