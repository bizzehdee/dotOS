using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.SubsystemTests
{
    /// <summary>Time (#56): monotonic time advances; UTC is unset until a source sets it, then follows monotonic time.</summary>
    internal static class TimeTests
    {
        private const ulong SomeUtc = 1_800_000_000UL * 1_000_000_000;   // 2027-01-15T08:00:00Z
        private const ulong SleepNanoseconds = 20_000_000;

        public static bool Run(TimeProxy source, TimeProxy plain)
        {
            var ok = Program.Check(plain.Monotonic(out var first) == Status.Ok, "Monotonic failed");
            Thread.Sleep(20);
            ok &= Program.Check(plain.Monotonic(out var second) == Status.Ok && second - first >= SleepNanoseconds, "monotonic time did not advance by the sleep");
            ok &= Program.Check(plain.UtcNow(out _) == Status.WouldBlock, "UTC was known before any source set it");
            ok &= Program.Check(plain.SetUtc(SomeUtc) == Status.MissingRights, "a caller without the source role set UTC");
            ok &= Program.Check(source.SetUtc(SomeUtc) == Status.Ok, "a source could not set UTC");
            ok &= Program.Check(plain.UtcNow(out var set) == Status.Ok && set >= SomeUtc && set - SomeUtc < 60_000_000_000, "UTC did not read back as set");
            Thread.Sleep(20);
            ok &= Program.Check(plain.UtcNow(out var later) == Status.Ok && later - set >= SleepNanoseconds, "UTC did not follow monotonic time");
            if (ok)
                Debug.Print("subsystem-tests: Time kept monotonic time, and UTC once a source set it");
            return ok;
        }
    }
}
