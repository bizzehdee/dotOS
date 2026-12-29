using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Time subsystem (#56, plan §2): monotonic time from the kernel clock, and wall-clock UTC once a clock source (an
    /// RTC driver, or a time server, #89) has set it. No time zones.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface ITime
    {
        public const ushort Protocol = 0x0005;

        /// <summary>Nanoseconds since boot.</summary>
        [IpcMethod(1)]
        Status Monotonic(out ulong nanoseconds);

        /// <summary>Nanoseconds since 1970-01-01T00:00:00Z; <see cref="Status.WouldBlock"/> until a source has set it.</summary>
        [IpcMethod(2)]
        Status UtcNow(out ulong unixNanoseconds);

        /// <summary>Source only (<see cref="ServiceRoles.Source"/>): UTC is <paramref name="unixNanoseconds"/> now.</summary>
        [IpcMethod(3)]
        Status SetUtc(ulong unixNanoseconds);

        /// <summary>
        /// Source only (#142): UTC is <paramref name="unixNanoseconds"/> now, unless a clock already set it with
        /// <see cref="SetUtc"/>, which then wins (<see cref="Status.AlreadyExists"/>). For a weak source such as the boot
        /// loader's date, which some firmware fakes.
        /// </summary>
        [IpcMethod(4)]
        Status SeedUtc(ulong unixNanoseconds);

        /// <summary>Where UTC came from (#142): none yet, a seed, a clock, or the network.</summary>
        [IpcMethod(5)]
        Status Source(out UtcSource source);
    }

    /// <summary>Where Time's UTC came from (#142).</summary>
    public enum UtcSource : byte
    {
        None = 0,

        /// <summary><see cref="ITime.SeedUtc"/>: the boot loader's date.</summary>
        Seed = 1,

        /// <summary><see cref="ITime.SetUtc"/>: a clock driver.</summary>
        Clock = 2,

        /// <summary>A time server (#89), whose answers anybody on the way can forge: within a day of the clock's, if there is one.</summary>
        Network = 3,
    }
}
